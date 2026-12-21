using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using ThesisPos.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Fiscal;

public sealed class Issuance(IDbContextFactory<FiscalDb> factory, WriteGate gate, CouponSigner signer, AuditTrail audit, SecretStore secrets, RuntimeOptions runtime, IFiscalClock clock, Continuity continuity)
{
    public async Task<Receipt> Checkout(CheckoutCommand command, int operatorId)
    {
        await gate.Mutex.WaitAsync();
        try
        {
            await using var db = await factory.CreateDbContextAsync(); await using var tx = await db.Database.BeginTransactionAsync();
            var hash = Hash(command, operatorId); var existing = await Existing(db, command.CommandId, hash); if (existing != null) return existing;
            var (config, user) = await Ready(db, operatorId);
            if (!runtime.SplitPaymentsEnabled && command.Payments.Count > 1) throw new RuleException("splitDisabled");
            if (user.Role != "Manager" && (command.SubtotalDiscountPercent != 0 || command.Lines.Any(x => x.DiscountPercent != 0) || command.OrderId != null)) throw new RuleException("managerOnlyAction");
            var products = await db.Products.ToDictionaryAsync(x => x.Id);
            var timing = "Immediate";
            if (command.PaperSerial != null)
            {
                if (user.Role != "Manager") throw new RuleException("Only a manager can enter a fiscalized paper-book receipt.");
                if (!runtime.Simulation) throw new RuleException("Paper-book TEST mapping requires ATK clarification; local rehearsal is available in Simulation.");
                if (command.PaperSerial.Trim().Length < 3 || command.PaperSerial.Length > 100 || command.PaperIssuedUnix == null || command.PaperIssuedUnix <= 0 || command.PaperIssuedUnix > clock.UtcNow.ToUnixTimeSeconds()) throw new RuleException("Invalid paper-book serial/original timestamp.");
                if (await db.Receipts.AnyAsync(x => x.PaperSerial == command.PaperSerial)) throw new RuleException("Paper receipt was already recorded.");
                timing = "PaperBookRecovery";
            }
            var draft = command.Lines;
            if (command.OrderId != null)
            {
                if (!runtime.Simulation) throw new RuleException("Advance/deferred wire and VAT treatment are awaiting ATK confirmation. Simulation rehearsal only.");
                var order = await db.Orders.FindAsync(command.OrderId) ?? throw new RuleException("Order not found.");
                var prior = await db.Receipts.Where(r => r.OrderId == order.Id).ToListAsync();
                var remaining = order.ContractCents - prior.Sum(x => x.Type == 1 ? x.GrossCents : -x.GrossCents);
                var cents = Calculations.Cents(command.OrderAmount ?? 0);
                if (cents <= 0 || cents > remaining || (order.Kind == "Deferred" && (prior.Count != 0 || cents != order.ContractCents))) throw new RuleException("Invalid order payment/settlement amount.");
                config = Json.Read<MerchantConfig>(order.CreatedConfig);
                products[-1] = new Product { Id = -1, Name = order.Description, Barcode = order.Id, Unit = "M4", Category = "TT", TaxCode = order.TaxCode, Price = cents / 100m };
                draft = [new(-1, 1)]; timing = order.Kind == "Deferred" ? "DeferredSupply" : cents == remaining ? "AdvanceSettlement" : "AdvancePayment";
                if (command.SubtotalDiscountPercent != 0) throw new RuleException("No adjustments allowed on an agreed order amount.");
                if (order.Kind == "Deferred" && (command.Payments.Count != 1 || command.Payments[0].Method != "Deferred")) throw new RuleException("Deferred supply must record the full receivable once.");
            }
            var lines = Calculations.Lines(draft, products, config.VatRegistered, command.SubtotalDiscountPercent);
            Calculations.ValidatePayments(command.Payments, lines.Sum(x => x.GrossCents), timing == "DeferredSupply");
            var r = await Commit(db, command.CommandId, hash, config, user, lines, command.Payments, 1, null, "", command.SubtotalDiscountPercent, command.Offline, command.PaperSerial, command.PaperIssuedUnix, command.OrderId, timing);
            await tx.CommitAsync(); Advance(r); return r;
        }
        finally { gate.Mutex.Release(); }
    }
    public async Task<Receipt> Correct(CorrectionCommand command, int operatorId)
    {
        await gate.Mutex.WaitAsync();
        try
        {
            await using var db = await factory.CreateDbContextAsync(); await using var tx = await db.Database.BeginTransactionAsync();
            var hash = Hash(command, operatorId); var existing = await Existing(db, command.CommandId, hash); if (existing != null) return existing;
            var (_, user) = await Ready(db, operatorId);
            if (user.Role != "Manager") throw new RuleException("Korrigjimet kërkojnë menaxher");
            if (command.Type is not (2 or 3) || string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Length > 500) throw new RuleException("Choose cancellation/return and enter a reason.");
            var original = await db.Receipts.FindAsync(command.OriginalId) ?? throw new RuleException("Original receipt not found.");
            if (original.Type != 1 || original.OrderId != null) throw new RuleException("Only ordinary sales can be corrected here. Order correction requires a reviewed fiscal treatment.");
            var snapshot = Json.Read<ReceiptSnapshot>(original.Snapshot);
            var corrections = (await db.Receipts.Where(x => x.ReferenceId == original.Id).ToListAsync()).Select(x => Json.Read<ReceiptSnapshot>(x.Snapshot)).ToList();
            if (corrections.Any(x => x.Type == 2) || (command.Type == 2 && corrections.Count > 0)) throw new RuleException("This sale has already been reversed or partially returned.");
            if (command.Quantities.Keys.Any(k => !snapshot.Lines.Any(l => l.LineId == k))) throw new RuleException("Unknown original line.");
            var result = new List<FiscalLine>();
            foreach (var l in snapshot.Lines)
            {
                var used = corrections.SelectMany(x => x.Lines).Where(x => x.LineId == l.LineId).ToList();
                var returnedQty = used.Sum(x => x.Quantity); var q = command.Type == 2 ? l.Quantity : command.Quantities.GetValueOrDefault(l.LineId);
                if (q < 0 || decimal.Round(q, 3) != q || q + returnedQty > l.Quantity) throw new RuleException("Return quantity exceeds remaining sold quantity.");
                if (q == 0) continue;
                // Cumulative allocation makes the last partial return consume exact remaining cents and VAT.
                long Portion(long total, long already) => q + returnedQty == l.Quantity ? total - already : checked((long)decimal.Round(total * (q + returnedQty) / l.Quantity, 0, MidpointRounding.AwayFromZero)) - already;
                result.Add(l with { Quantity = q, BeforeCents = Portion(l.BeforeCents, used.Sum(x => x.BeforeCents)), GrossCents = Portion(l.GrossCents, used.Sum(x => x.GrossCents)), TaxCents = Portion(l.TaxCents, used.Sum(x => x.TaxCents)) });
            }
            if (result.Count == 0) throw new RuleException("Select at least one remaining item to return.");
            var gross = result.Sum(x => x.GrossCents); var payments = new List<Tender> { new(command.RefundMethod, gross / 100m, gross / 100m) };
            Calculations.ValidatePayments(payments, gross);
            var originalInfo = new OriginalReceiptInfo(original.Id, original.VerificationNo, snapshot.LocalTime, snapshot.Lines, original.GrossCents, original.GrossCents - corrections.Sum(x => x.GrossCents) - gross);
            var r = await Commit(db, command.CommandId, hash, snapshot.Merchant, user, result, payments, command.Type, original.Id, command.Reason.Trim(), snapshot.SubtotalDiscountPercent, command.Offline, null, null, null, "Correction", originalInfo, command.Restock);
            await tx.CommitAsync(); Advance(r); return r;
        }
        finally { gate.Mutex.Release(); }
    }
    private void Advance(Receipt r)
    {
        try { continuity.Advance(r); } catch { continuity.Block(Continuity.AnchorWriteFailure); throw; }
    }
    private async Task<(MerchantConfig, Operator)> Ready(FiscalDb db, int operatorId)
    {
        if (continuity.BlockReason != null) throw new RuleException(continuity.BlockReason);
        if (await db.Value("deactivated") == "true") throw new RuleException("Register is deactivated.");
        var user = await db.Operators.FindAsync(operatorId) ?? throw new RuleException("Operator missing.");
        if (!user.Active || user.Role is not ("Cashier" or "Manager")) throw new RuleException("Operator is not authorized to issue receipts.");
        var config = await db.Merchant() ?? throw new RuleException("Complete installation settings first."); config.Validate();
        var last = await db.Receipts.OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        if (last != null && clock.UtcNow.ToUnixTimeSeconds() < last.IssuedUnix) throw new RuleException("Clock moved backwards. Correct the clock before issuing.");
        if (!runtime.Simulation && await db.Value("clockChecked") is not { Length: > 0 }) throw new RuleException("Verify time against the ATK server from Settings before TEST issuance.");
        return (config, user);
    }
    private static string Hash<T>(T command, int actor)
    {
        // Preserve identifiers for correction requests saved before stock tracking was added.
        object? payload = command is CorrectionCommand { Restock: false } c
            ? new { c.CommandId, c.OriginalId, c.Type, c.Reason, c.Quantities, c.RefundMethod, c.Offline }
            : command;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json.Write(new { command = payload, actor }))));
    }
    private static async Task<Receipt?> Existing(FiscalDb db, string command, string hash)
    {
        if (!Guid.TryParse(command, out _)) throw new RuleException("A stable command UUID is required.");
        var old = await db.Receipts.SingleOrDefaultAsync(x => x.CommandId == command);
        if (old != null && old.CommandHash != hash) throw new RuleException("Command ID was already used with different contents.");
        return old;
    }
    private async Task<Receipt> Commit(FiscalDb db, string command, string commandHash, MerchantConfig config, Operator user, List<FiscalLine> lines, List<Tender> payments, int type, long? reference, string reason, decimal discount, bool offline, string? paper, long? paperTime, string? order, string timing, OriginalReceiptInfo? original = null, bool restock = false)
    {
        var now = clock.UtcNow; var local = KosovoTime.Local(now); var day = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var id = checked((await db.Receipts.MaxAsync(x => (long?)x.Id) ?? 0) + 1);
        var daily = checked((await db.Receipts.Where(x => x.LocalDate == day).MaxAsync(x => (long?)x.DailyNumber) ?? 0) + 1);
        var verification = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        var taxes = Calculations.Taxes(lines); var total = lines.Sum(x => x.GrossCents); var tax = lines.Sum(x => x.TaxCents);
        var s = new ReceiptSnapshot(1, runtime.Version, runtime.Mode, config, id, verification, daily, now.ToUnixTimeSeconds(), day, local.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture), type, reference, reason, user.Id, user.Name, lines, payments, taxes, total, total - tax, tax, lines.Sum(x => x.BeforeCents - x.GrossCents), discount, offline, paper, paperTime, order, timing);
        s = s with { Original = original };
        var signed = signer.Sign(s);
        var r = new Receipt { Id = id, CommandId = command, CommandHash = commandHash, VerificationNo = verification, IssuedUnix = s.IssuedUnix, LocalDate = day, DailyNumber = daily, OperatorId = user.Id, Type = type, ReferenceId = reference, GrossCents = total, TaxCents = tax, Snapshot = Json.Write(s), PosPayload = signed.PosPayload, PosSignature = signed.PosSignature, CitizenPayload = signed.CitizenPayload, CitizenSignature = signed.CitizenSignature, PublicKey = signed.PublicKey, PaperSerial = paper, OrderId = order };
        r.SnapshotMac = secrets.Mac(r.Snapshot + "|" + r.PosPayload + "|" + r.PosSignature + "|" + r.CitizenPayload + "|" + r.CitizenSignature);
        db.Receipts.Add(r); db.Deliveries.Add(new Delivery { ReceiptId = id, OriginalOffline = offline ? true : null });
        await InventoryService.ApplyReceipt(db, r, lines, restock, user.Username);
        await ShiftService.RecordReceipt(db, r, payments);
        if (offline && await db.Value("outageStart") == null) await db.Put("outageStart", now.ToUnixTimeSeconds().ToString());
        await audit.Add(db, user.Username, type == 1 ? "IssueSale" : type == 2 ? "Cancel" : "Return", Json.Write(new { id, reference, reason, total, timing, verification }));
        await db.SaveChangesAsync(); return r;
    }
}
