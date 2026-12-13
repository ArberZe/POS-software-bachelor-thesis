using System.Security.Cryptography;
using ThesisPos.Domain;
using ThesisPos.Fiscal;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Infrastructure;

public static class Startup
{
    public static async Task Initialize(IServiceProvider services)
    {
        var factory = services.GetRequiredService<IDbContextFactory<FiscalDb>>();
        var runtime = services.GetRequiredService<RuntimeOptions>(); var audit = services.GetRequiredService<AuditTrail>(); var continuity = services.GetRequiredService<Continuity>(); var secrets = services.GetRequiredService<SecretStore>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL;");
        var connection = db.Database.GetDbConnection(); await connection.OpenAsync();
        using (var cmd = connection.CreateCommand()) { cmd.CommandText = "PRAGMA cipher_version;"; if (string.IsNullOrWhiteSpace((await cmd.ExecuteScalarAsync())?.ToString())) throw new InvalidOperationException("SQLCipher encryption is unavailable; refusing unencrypted fiscal storage."); }
        await connection.CloseAsync();
        // Only hardcoded SQL identifiers are interpolated below.
#pragma warning disable EF1002
        foreach (var table in new[] { "Receipts", "Audit", "Collections", "Orders" })
            foreach (var op in new[] { "UPDATE", "DELETE" }) await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER IF NOT EXISTS immutable_{table}_{op} BEFORE {op} ON {table} BEGIN SELECT RAISE(ABORT, 'append-only fiscal record'); END;");
#pragma warning restore EF1002
        await continuity.Check(db);
        if (!await audit.Verify(db)) continuity.Block("Audit chain verification failed. Issuance disabled.");
        await foreach (var r in db.Receipts.AsAsyncEnumerable())
            if (r.SnapshotMac != secrets.Mac(r.Snapshot + "|" + r.PosPayload + "|" + r.PosSignature + "|" + r.CitizenPayload + "|" + r.CitizenSignature) || !CouponSigner.Verify(r)) { continuity.Block("Fiscal snapshot/signature integrity failed."); break; }
        if (!await db.Operators.AnyAsync())
        {
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)); var user = new Operator { Username = "admin", Name = "Administratori", Role = "Manager" };
            user.PasswordHash = new PasswordHasher<Operator>().HashPassword(user, password); db.Operators.Add(user);
            AtomicFile.Write(Path.Combine(runtime.DataPath, "initial-login.txt"), System.Text.Encoding.UTF8.GetBytes("ThesisPOS " + runtime.Mode + "\nUsername: admin\nPassword: " + password + "\nChange this password in Operators, then delete this file.\n"));
            await audit.Add(db, "system", "InitialAdministratorCreated", "Initial credential stored in the ACL-restricted data folder.");
        }
        foreach (var row in await db.Deliveries.Where(x => x.State == "Sending").ToListAsync()) { row.State = "Ambiguous"; row.Response = "Restart during transmission. Reconcile official receipt status before retry."; }
        foreach (var row in await db.Deliveries.Where(x => x.PrintState == "Printing").ToListAsync()) row.PrintState = "Uncertain";
        await audit.Add(db, "system", "ApplicationStarted", Json.Write(new { runtime.Version, runtime.Mode, os = Environment.OSVersion.ToString(), continuity.BlockReason }));
        await db.SaveChangesAsync();
    }
}
