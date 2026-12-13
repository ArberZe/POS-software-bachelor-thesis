using ThesisPos.Domain;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Infrastructure;

public sealed class AuditTrail(SecretStore secrets, IFiscalClock clock)
{
    public async Task Add(FiscalDb db, string actor, string action, string detail)
    {
        var previous = db.Audit.Local.LastOrDefault() ?? await db.Audit.OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        var row = new AuditEntry { Time = clock.UtcNow.ToUnixTimeSeconds(), Actor = actor, Action = action, Detail = detail, PreviousHash = previous?.Hash ?? "GENESIS" };
        row.Hash = Hash(row); db.Audit.Add(row);
    }
    private string Hash(AuditEntry x) => secrets.Mac(Json.Write(new { x.Time, x.Actor, x.Action, x.Detail, x.PreviousHash }));
    public async Task<bool> Verify(FiscalDb db)
    {
        var previous = "GENESIS";
        await foreach (var x in db.Audit.OrderBy(x => x.Id).AsAsyncEnumerable())
        { if (x.PreviousHash != previous || x.Hash != Hash(x)) return false; previous = x.Hash; }
        return true;
    }
}
public sealed class Continuity(RuntimeOptions options, SecretStore secrets)
{
    private const string MissingAnchor = "Missing continuity anchor. Reconciliation is required.";
    private const string MismatchedAnchor = "Database / continuity mismatch. Restore or interrupted commit requires independent reconciliation.";
    public const string AnchorWriteFailure = "Receipt committed; continuity anchor could not be updated. Reconcile before further issuance.";
    public string? BlockReason { get; private set; }
    private string PathName => Path.Combine(options.DataPath, "continuity.anchor");
    public void Block(string reason) { BlockReason = reason; AtomicFile.Write(Path.Combine(options.DataPath, "recovery.lock"), System.Text.Encoding.UTF8.GetBytes(reason)); }
    public async Task Check(FiscalDb db)
    {
        if (File.Exists(Path.Combine(options.DataPath, "recovery.lock")))
        {
            var reason = File.ReadAllText(Path.Combine(options.DataPath, "recovery.lock"));
            // Only anchor-specific locks are bypassed. Restore and integrity locks remain active.
            if (options.ContinuityAnchorEnabled || reason is not (MissingAnchor or MismatchedAnchor or AnchorWriteFailure))
            {
                BlockReason = reason;
                return;
            }
        }
        if (!options.ContinuityAnchorEnabled) return;
        var last = await db.Receipts.OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        if (!File.Exists(PathName)) { if (last != null) Block(MissingAnchor); return; }
        if (File.ReadAllText(PathName) != Anchor(last)) Block(MismatchedAnchor);
    }
    private string Anchor(Receipt? r) { var value = $"{r?.Id ?? 0}|{r?.SnapshotMac ?? "GENESIS"}"; return value + "|" + secrets.Mac(value); }
    public void Advance(Receipt r)
    {
        if (!options.ContinuityAnchorEnabled) return;
        AtomicFile.Write(PathName, System.Text.Encoding.UTF8.GetBytes(Anchor(r)));
    }
}
