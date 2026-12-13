using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using ThesisPos.Printing;
using ThesisPos.Security;
using ThesisPos.Fiscal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

static class WorkflowChecks
{
    public static async Task Run(IServiceProvider services, Receipt receipt, TestClock clock, Action<string, bool> check)
    {
        var admin = services.GetRequiredService<Administration>();
        var factory = services.GetRequiredService<IDbContextFactory<FiscalDb>>();
        var access = new OperatorAccess(admin, clock);
        var id = await admin.UserWithPin("pin-check", "PIN Check", "Cashier", "628419", "test");
        await using (var db = await factory.CreateDbContextAsync())
        {
            var user = await db.Operators.FindAsync(id);
            check("PIN stored as a salted hash with no password fallback", user!.PinHash != null && !user.PinHash.Contains("628419") && user.PasswordHash == "");
        }
        check("Correct PIN authenticates the selected worker", (await access.AuthenticatePin("pin-check", "628419"))?.Id == id);
        for (var i = 0; i < 5; i++) await access.AuthenticatePin("pin-check", "000000");
        check("Five incorrect PINs lock out even the correct PIN", await access.AuthenticatePin("pin-check", "628419") == null);
        var originalTime = clock.UtcNow; clock.UtcNow = clock.UtcNow.AddMinutes(16);
        check("PIN lockout expires after fifteen minutes", await access.AuthenticatePin("pin-check", "628419") != null);
        clock.UtcNow = originalTime;
        var stamp = (await access.AuthenticatePin("pin-check", "628419"))!.SecurityStamp;
        await admin.ResetPin(id, "739258", "test");
        check("Manager PIN reset rejects old PIN and invalidates old session stamp", await access.AuthenticatePin("pin-check", "628419") == null && (await access.AuthenticatePin("pin-check", "739258"))!.SecurityStamp != stamp);
        check("Incorrect current PIN cannot change credential", !await access.ChangePin(id, "111111", "123456", "pin-check"));
        check("Worker can change their own PIN", await access.ChangePin(id, "739258", "682491", "pin-check") && await access.AuthenticatePin("pin-check", "682491") != null);
        var legacy = await admin.User("pin-legacy", "Legacy", "Cashier", "Migration-password-2026!", "test");
        check("Existing password enrolls a PIN once", (await access.EnrollPin("pin-legacy", "Migration-password-2026!", "821649"))?.Id == legacy);
        check("Password cannot authenticate or replace an enrolled PIN", await access.Authenticate("pin-legacy", "Migration-password-2026!") == null && await access.EnrollPin("pin-legacy", "Migration-password-2026!", "111111") == null);
        await using (var db = await factory.CreateDbContextAsync())
            check("PINs never enter the audit details", !(await db.Audit.Select(x => x.Detail).ToListAsync()).Any(x => x.Contains("628419") || x.Contains("739258") || x.Contains("821649")));
        var fake = new MemoryPrinter();
        var print = new PrintService(admin, services.GetRequiredService<DeliveryQueue>(), fake, new ReceiptRenderer());
        async Task<string> PrintState()
        {
            await using var db = await factory.CreateDbContextAsync();
            return (await db.Deliveries.FindAsync(receipt.Id))!.PrintState;
        }
        try { await print.ReportFailure(receipt.Id, "test"); check("Cannot report failure before a paper-print attempt", false); }
        catch (RuleException) { check("Cannot report failure before a paper-print attempt", true); }
        try { await print.Output(receipt.Id, true, true, false, "test"); check("Copy requires an original attempt", false); }
        catch (RuleException) { check("Copy requires an original attempt", true); }
        await print.Output(receipt.Id, false, true, false, "test");
        check("Printer acceptance assumes success without operator confirmation", await PrintState() == "AssumedPrinted");
        await print.ReportFailure(receipt.Id, "test-cashier");
        await print.ReportFailure(receipt.Id, "test-cashier");
        check("Operator can report failure without sending another print", await PrintState() == "OperatorReportedFailure" && fake.Copies.Count == 1);
        await using (var db = await factory.CreateDbContextAsync())
        {
            check("Failure report preserves the original fiscal receipt and print count", (await db.Receipts.FindAsync(receipt.Id))!.Snapshot == receipt.Snapshot && (await db.Deliveries.FindAsync(receipt.Id))!.PrintAttempts == 1);
            check("Operator-reported print failure is audited", await db.Audit.AnyAsync(x => x.Action == "PaperOutputReportedFailed" && x.Actor == "test-cashier"));
        }
        await print.Output(receipt.Id, true, true, false, "test");
        check("Successful copy clears reported failure", await PrintState() == "AssumedPrinted");
        check("Reprint uses the existing receipt and explicit copy flag", fake.Copies.SequenceEqual(new[] { false, true }) && fake.Ids.All(x => x == receipt.Id));
        try { await print.Output(receipt.Id, false, true, false, "test"); check("Repeated original printing is rejected", false); }
        catch (RuleException) { check("Repeated original printing is rejected", true); }
        fake.Fail = true;
        try { await print.Output(receipt.Id, true, true, false, "test"); check("Known printer failures are not assumed successful", false); }
        catch (IOException) { check("Known printer failures are not assumed successful", await PrintState() == "Uncertain"); }
        await print.ReportFailure(receipt.Id, "test");
        check("Operator can report an uncertain print", await PrintState() == "OperatorReportedFailure");
    }
    private sealed class MemoryPrinter : IReceiptPrinter
    {
        public List<bool> Copies { get; } = [];
        public List<long> Ids { get; } = [];
        public bool Fail { get; set; }
        public string Print(Receipt receipt, string name, bool copy, bool offline)
        { Copies.Add(copy); Ids.Add(receipt.Id); if (Fail) throw new IOException("Test printer failure"); return "In-memory test; no printer used."; }
    }
}
