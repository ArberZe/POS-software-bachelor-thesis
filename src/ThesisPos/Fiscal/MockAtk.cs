using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;

namespace ThesisPos.Fiscal;

public sealed record MockAtkSettings(bool Enabled = false, string Scenario = "Accept", int DelayMs = 1500);
public sealed record MockAcceptance(string PayloadHash, string TransactionNo);

// Local, persistent ATK stand-in. It never constructs an HTTP client or sends network traffic.
public sealed class MockAtkService(RuntimeOptions runtime, IDbContextFactory<FiscalDb> factory, Administration admin, IFiscalClock clock)
{
    public const string SettingsKey = "demo.atk.settings";
    private static string AcceptanceKey(long id) => "demo.atk.accepted." + id;
    public void RequireSimulation()
    {
        if (!runtime.Simulation)
            throw new RuleException("The ATK simulation is available only in Simulation.");
    }

    public async Task<MockAtkSettings> Settings()
    {
        RequireSimulation();
        await using var db = await factory.CreateDbContextAsync();
        return await db.Value(SettingsKey) is { } value ? Json.Read<MockAtkSettings>(value) : new();
    }

    public async Task<bool> SelectPreset(string scenario, string actor)
    {
        var current = await Settings();
        var offline = scenario == "Offline";
        var settings = current with
        {
            Enabled = true,
            Scenario = offline ? "Accept" : scenario
        };
        return await Configure(settings, actor, offline);
    }

    public Task<bool> Configure(MockAtkSettings settings, string actor, bool? offline = null)
    {
        RequireSimulation();
        if (settings.Scenario is not ("Accept" or "Reject" or "Unavailable" or "LostResponse" or "Http503") || settings.DelayMs is < 0 or > 5000)
            throw new RuleException("Invalid mock ATK scenario or response delay.");
        return admin.Write(actor, "DemoAtkConfigured", new
        {
            settings.Enabled,
            settings.Scenario,
            settings.DelayMs,
            offline
        }, async db =>
        {
            if (!settings.Enabled && await db.Value("forceOffline") == "true")
                throw new RuleException("Restore the simulated connection before ending the simulation.");
            if (!settings.Enabled && await db.Deliveries.AnyAsync(x => x.State != "Simulated" && x.State != "Accepted"))
                throw new RuleException("Finish the delivery queue before disabling the ATK simulation.");
            await db.Put(SettingsKey, Json.Write(settings));
            if (offline.HasValue)
                await admin.SetConnectivity(db, offline.Value);
            return true;
        });
    }

    public async Task<TransportResult> Send(Receipt receipt, CancellationToken token)
    {
        RequireSimulation();
        if (Json.Read<ReceiptSnapshot>(receipt.Snapshot).Environment != "Simulation")
            throw new RuleException("Only Simulation receipts can be sent to mock ATK.");
        var settings = await Settings();
        if (!settings.Enabled)
            return new("Simulated", "LOCAL SIMULATION: no request sent to ATK; no ATK acceptance response.");
        // Capture the scenario at the start: changing controls affects the next attempt.
        await Task.Delay(settings.DelayMs, token);
        if (settings.Scenario == "Unavailable")
            return new("Pending", "MOCK ATK: connection unavailable before delivery. No HTTP response; safe automatic retry.");
        if (settings.Scenario == "Http503")
            return AtkTransport.Parse(HttpStatusCode.ServiceUnavailable, "MOCK ATK: HTTP 503 Service Unavailable; acceptance is unconfirmed.");
        if (settings.Scenario == "Reject")
            return AtkTransport.Parse(HttpStatusCode.BadRequest, "MOCK ATK: HTTP 400 {\"error\":{\"code\":\"DEMO_VALIDATION\",\"message\":\"Receipt rejected by the selected simulation scenario\"}}");

        var hash = PayloadHash(receipt);
        var acknowledgement = await admin.Write("mock-atk", "DemoAtkReceived", new
        {
            receipt.Id,
            settings.Scenario
        }, async db =>
        {
            if (await db.Value(AcceptanceKey(receipt.Id)) is { } saved)
            {
                var previous = Json.Read<MockAcceptance>(saved);
                if (previous.PayloadHash != hash)
                    throw new RuleException("Mock ATK received different content for the same receipt.");
                return previous;
            }
            var accepted = new MockAcceptance(hash, receipt.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await db.Put(AcceptanceKey(receipt.Id), Json.Write(accepted));
            return accepted;
        });
        if (settings.Scenario == "LostResponse")
            return new("Ambiguous", "MOCK ATK: receipt received, but the response was lost. The POS cannot assume acceptance. Check the mock results.");
        var body = Json.Write(new
        {
            message = "Coupon received successfully",
            transaction_id = long.Parse(acknowledgement.TransactionNo)
        });
        var parsed = AtkTransport.Parse(HttpStatusCode.OK, body);
        // Exercise the real parser, but never record an official Accepted state for a mock response.
        return parsed with
        {
            State = parsed.State == "Accepted" ? "Simulated" : parsed.State,
            Response = "MOCK ATK: HTTP 200 " + body,
            TransactionNo = "MOCK-" + parsed.TransactionNo
        };
    }

    public Task<bool> CheckResult(long id, string actor)
    {
        RequireSimulation();
        return admin.Write(actor, "DemoAtkResultChecked", new
        {
            id,
            evidence = "Local mock results; no official ATK verification"
        }, async db =>
        {
            var settings = await db.Value(SettingsKey);
            if (settings == null || !Json.Read<MockAtkSettings>(settings).Enabled)
                throw new RuleException("Enable the ATK simulation first.");
            var job = await db.Deliveries.FindAsync(id) ?? throw new RuleException("Receipt missing.");
            if (job.State is not ("Rejected" or "Ambiguous") || !job.Response.Contains("MOCK ATK:", StringComparison.Ordinal))
                throw new RuleException("Only a blocked mock delivery can be checked here.");
            if (await db.Value(AcceptanceKey(id)) is { } saved)
            {
                var acknowledgement = Json.Read<MockAcceptance>(saved);
                var receipt = await db.Receipts.FindAsync(id) ?? throw new RuleException("Receipt missing.");
                if (acknowledgement.PayloadHash != PayloadHash(receipt))
                    throw new RuleException("Mock ATK received different content for the same receipt.");
                job.State = "Simulated";
                job.TransactionNo = "MOCK-" + acknowledgement.TransactionNo;
                job.Response = "MOCK ATK: acceptance confirmed in the mock results. No second delivery was sent.";
                job.NextAttemptUnix = 0;
                await db.Put("lastSuccess", clock.UtcNow.ToUnixTimeSeconds().ToString());
                if (!await db.Deliveries.AnyAsync(x => x.ReceiptId != id && x.State != "Accepted" && x.State != "Simulated") && await db.Value("forceOffline") != "true")
                {
                    var outage = await db.Settings.FindAsync("outageStart");
                    if (outage != null)
                        db.Settings.Remove(outage);
                }
            }
            else
            {
                job.State = "Pending";
                job.NextAttemptUnix = 0;
                job.Response = "MOCK ATK: no acceptance in the mock results. The saved receipt is ready to retry.";
            }
            return true;
        });
    }

    private static string PayloadHash(Receipt receipt) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(receipt.PosPayload + ":" + receipt.PosSignature)));
}
