using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ThesisPos.Domain;
using ThesisPos.Fiscal;
using ThesisPos.Infrastructure;

namespace ThesisPos.Web;

public static class DemoApi
{
    public static void MapDemoApi(this WebApplication app)
    {
        var demo = app.MapGroup("/api/demo").RequireAuthorization("Manage");
        demo.MapGet("/queue", async (MockAtkService mock, IDbContextFactory<FiscalDb> factory, IFiscalClock clock) =>
        {
            mock.RequireSimulation();
            await using var db = await factory.CreateDbContextAsync();
            await using var snapshot = await db.Database.BeginTransactionAsync();
            var counts = await db.Deliveries.GroupBy(x => x.State).Select(g => new { state = g.Key, count = g.Count() }).ToListAsync();
            var head = await db.Deliveries.AsNoTracking().Where(x => x.State != "Accepted" && x.State != "Simulated").OrderBy(x => x.ReceiptId).FirstOrDefaultAsync();
            var waiting = await (from d in db.Deliveries.AsNoTracking()
                                 join r in db.Receipts on d.ReceiptId equals r.Id
                                 where d.State != "Accepted" && d.State != "Simulated"
                                 orderby d.ReceiptId
                                 select new
                                 {
                                     r.Id,
                                     r.GrossCents,
                                     r.IssuedUnix,
                                     d.State,
                                     d.Attempts,
                                     d.NextAttemptUnix,
                                     d.LastAttemptUnix,
                                     d.Response,
                                     d.TransactionNo
                                 }).Take(200).ToListAsync();
            var completed = await (from d in db.Deliveries.AsNoTracking()
                                   join r in db.Receipts on d.ReceiptId equals r.Id
                                   where d.State == "Accepted" || d.State == "Simulated"
                                   orderby d.ReceiptId descending
                                   select new
                                   {
                                       r.Id,
                                       r.GrossCents,
                                       r.IssuedUnix,
                                       d.State,
                                       d.Attempts,
                                       d.NextAttemptUnix,
                                       d.LastAttemptUnix,
                                       d.Response,
                                       d.TransactionNo
                                   }).Take(30).ToListAsync();
            var events = await db.Audit.AsNoTracking().Where(x => x.Action.StartsWith("Transmission") || x.Action.StartsWith("DemoAtk") || x.Action == "ConnectivityModeChanged")
                .OrderByDescending(x => x.Id).Take(60).Select(x => new { x.Id, x.Time, x.Actor, x.Action, x.Detail }).ToListAsync();
            var settings = await db.Value(MockAtkService.SettingsKey) is { } saved ? Json.Read<MockAtkSettings>(saved) : new();
            var forceOffline = await db.Value("forceOffline") == "true";
            return new
            {
                settings,
                forceOffline,
                now = clock.UtcNow.ToUnixTimeSeconds(),
                counts,
                head,
                waiting,
                completed,
                events
            };
        });
        demo.MapPost("/settings", (MockAtkSettings settings, MockAtkService mock, ClaimsPrincipal user) => mock.Configure(settings, user.Identity!.Name!));
        demo.MapPost("/preset", (MockScenarioRequest request, MockAtkService mock, ClaimsPrincipal user) => mock.SelectPreset(request.Scenario, user.Identity!.Name!));
        demo.MapPost("/check-result", (MockCheckRequest request, MockAtkService mock, ClaimsPrincipal user) => mock.CheckResult(request.Id, user.Identity!.Name!));
    }
}

public sealed record MockCheckRequest(long Id);
public sealed record MockScenarioRequest(string Scenario);
