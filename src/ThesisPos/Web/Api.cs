using ThesisPos.Security;
using System.Security.Claims;
using System.Text;
using ThesisPos.Catalog;
using ThesisPos.Domain;
using ThesisPos.Fiscal;
using ThesisPos.Infrastructure;
using ThesisPos.Printing;
using ThesisPos.Reports;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Web;

public static class Api
{
    private static int Id(ClaimsPrincipal u) => int.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static string Actor(ClaimsPrincipal u) => u.Identity!.Name!;
    public static void MapPosApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        api.MapGet("/receipts/recent", async (IDbContextFactory<FiscalDb> f) =>
        {
            await using var db = await f.CreateDbContextAsync();
            return await (from r in db.Receipts.AsNoTracking()
                          join d in db.Deliveries on r.Id equals d.ReceiptId
                          where r.Type == 1
                          orderby r.Id descending
                          select new
                          {
                              r.Id,
                              r.IssuedUnix,
                              r.GrossCents,
                              d.PrintAttempts,
                              d.PrintState,
                              d.State
                          }).Take(8).ToListAsync();
        }).RequireAuthorization("Sell");
        api.MapPost("/operators/{id:int}/pin", (int id, PinRequest r, Administration a, ClaimsPrincipal u) => a.ResetPin(id, r.Pin, Actor(u))).RequireAuthorization("Manage");
        api.MapPost("/pin", async (ChangePinRequest r, OperatorAccess access, ClaimsPrincipal u) =>
            await access.ChangePin(Id(u), r.Current ?? "", r.NewPin, Actor(u)) ? Results.Ok(true) : Results.BadRequest(new
            {
                error = UiText.T("pinLoginInvalid")
            }));
        api.MapGet("/session", (HttpContext c, IAntiforgery a, RuntimeOptions r) => new { token = a.GetAndStoreTokens(c).RequestToken, user = c.User.FindFirstValue(ClaimTypes.GivenName), role = c.User.FindFirstValue(ClaimTypes.Role), environment = r.Mode, r.Version, id = Id(c.User), features = new { splitPayments = r.SplitPaymentsEnabled } });
        api.MapGet("/state", async (IDbContextFactory<FiscalDb> f, Continuity continuity, RuntimeOptions r, CertificateStore certificates, IFiscalClock clock, ClaimsPrincipal u) =>
        {
            await using var db = await f.CreateDbContextAsync();
            var pending = await db.Deliveries.CountAsync(x => x.State != "Accepted" && x.State != "Simulated");
            var queueHead = await (from delivery in db.Deliveries.AsNoTracking()
                                   join receipt in db.Receipts on delivery.ReceiptId equals receipt.Id
                                   where delivery.State != "Accepted" && delivery.State != "Simulated"
                                   orderby delivery.ReceiptId
                                   select new
                                   {
                                       receipt.Id,
                                       receipt.IssuedUnix,
                                       delivery.State,
                                       delivery.NextAttemptUnix,
                                       delivery.Attempts
                                   }).FirstOrDefaultAsync();
            long? start = long.TryParse(await db.Value("outageStart"), out var n) ? n : null;
            var forceOffline = await db.Value("forceOffline") == "true";
            var merchant = await db.Merchant();
            object? visibleMerchant = u.IsInRole("Cashier") ? merchant == null ? null : new
            {
                merchant.LegalName,
                merchant.TradeName,
                merchant.RegisterIdentifier
            } : merchant;
            return new
            {
                environment = r.Mode,
                version = r.Version,
                merchant = visibleMerchant,
                pending,
                queueHead,
                offline = forceOffline || start != null,
                forceOffline,
                outageStart = start,
                deadline = start + 48 * 3600,
                now = clock.UtcNow.ToUnixTimeSeconds(),
                lastSuccess = await db.Value("lastSuccess"),
                blockReason = continuity.BlockReason,
                deactivated = await db.Value("deactivated") == "true",
                certificate = certificates.Identity is { } i ? new
                {
                    i.Environment,
                    i.Nui,
                    i.Branch,
                    i.Pos,
                    i.Provenance
                } : null,
                clockCheck = await db.Value("clockChecked")
            };
        });
        api.MapGet("/products", async (string? search, IDbContextFactory<FiscalDb> f) =>
        {
            await using var db = await f.CreateDbContextAsync();
            var q = db.Products.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var translatedNames = UiText.Catalog.Where(x => x.Key.StartsWith("content:", StringComparison.Ordinal) && x.Value[UiText.Language].Contains(search, StringComparison.OrdinalIgnoreCase)).Select(x => x.Key[8..]).ToArray();
                q = q.Where(x => x.Name.Contains(search) || x.Barcode.Contains(search) || translatedNames.Contains(x.Name));
            }
            return await q.OrderBy(x => x.Name).Take(1000).ToListAsync();
        });
        api.MapGet("/codes", (OfficialCodes c) => new { c.Units, c.Categories, version = OfficialCodes.Version });
        api.MapPost("/products", (Product p, Administration a, ClaimsPrincipal u) => a.Product(p, Actor(u))).RequireAuthorization("Manage");
        api.MapPost("/settings", (MerchantConfig c, Administration a, ClaimsPrincipal u) => a.Configure(c, Actor(u))).RequireAuthorization("Manage");
        api.MapPost("/seed", (Administration a, ClaimsPrincipal u) => a.Seed(Actor(u))).RequireAuthorization("Manage");
        api.MapPost("/offline", (OfflineRequest r, Administration a, ClaimsPrincipal u) => a.SetOffline(r.Offline, Actor(u))).RequireAuthorization("Connectivity");
        api.MapPost("/quote", async (CheckoutCommand c, IDbContextFactory<FiscalDb> f) => { await using var db = await f.CreateDbContextAsync(); var m = await db.Merchant() ?? throw new RuleException("Save merchant settings first."); var lines = Calculations.Lines(c.Lines, await db.Products.ToDictionaryAsync(x => x.Id), m.VatRegistered, c.SubtotalDiscountPercent); return new { lines, taxes = Calculations.Taxes(lines), grossCents = lines.Sum(x => x.GrossCents), taxCents = lines.Sum(x => x.TaxCents), discountCents = lines.Sum(x => x.BeforeCents - x.GrossCents) }; }).RequireAuthorization("Sell");
        api.MapPost("/checkout", async (CheckoutCommand c, Issuance s, DeliveryQueue q, ClaimsPrincipal u) => { var r = await s.Checkout(c, Id(u)); if (!c.Offline) await q.AttemptBeforePrint(r.Id); return new { r.Id, r.VerificationNo }; }).RequireAuthorization("Sell");
        api.MapGet("/commands/{command}", async (string command, IDbContextFactory<FiscalDb> f, WriteGate gate, ClaimsPrincipal u) =>
        {
            await gate.Mutex.WaitAsync();
            try
            {
                await using var db = await f.CreateDbContextAsync();
                var r = await db.Receipts.AsNoTracking().SingleOrDefaultAsync(x => x.CommandId == command && x.OperatorId == Id(u));
                return new
                {
                    found = r != null,
                    id = r?.Id
                };
            }
            finally { gate.Mutex.Release(); }
        }).RequireAuthorization("Sell");
        api.MapPost("/corrections", async (CorrectionCommand c, Issuance s, DeliveryQueue q, ClaimsPrincipal u) => { var r = await s.Correct(c, Id(u)); if (!c.Offline) await q.AttemptBeforePrint(r.Id); return new { r.Id, r.VerificationNo }; }).RequireAuthorization("Manage");
        api.MapGet("/receipts", async (int? page, IDbContextFactory<FiscalDb> f) => { await using var db = await f.CreateDbContextAsync(); return await (from r in db.Receipts join d in db.Deliveries on r.Id equals d.ReceiptId orderby r.Id descending select new { r.Id, r.Type, r.VerificationNo, r.LocalDate, r.GrossCents, r.OperatorId, r.ReferenceId, d.State, d.TransactionNo, d.PrintState, d.PrintAttempts, d.Attempts }).Skip(Math.Max(0, page ?? 0) * 50).Take(50).ToListAsync(); });
        api.MapGet("/receipts/{id:long}", async (long id, IDbContextFactory<FiscalDb> f, Administration a, ClaimsPrincipal u) =>
        {
            await using var db = await f.CreateDbContextAsync();
            var r = await db.Receipts.FindAsync(id) ?? throw new RuleException("Receipt not found.");
            await a.Log(Actor(u), "ReceiptViewed", new
            {
                id
            });
            var corrections = (await db.Receipts.Where(x => x.ReferenceId == id).ToListAsync()).Select(x => Json.Read<ReceiptSnapshot>(x.Snapshot));
            return new
            {
                snapshot = Json.Read<ReceiptSnapshot>(r.Snapshot),
                delivery = await db.Deliveries.FindAsync(id),
                qr = Convert.ToBase64String(ReceiptRenderer.QrPng(r)),
                returned = corrections.SelectMany(x => x.Lines).GroupBy(x => x.LineId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity))
            };
        });
        api.MapPost("/receipts/{id:long}/evidence", async (long id, Administration a, IDbContextFactory<FiscalDb> f, ClaimsPrincipal u) =>
        {
            await using var db = await f.CreateDbContextAsync();
            var r = await db.Receipts.FindAsync(id) ?? throw new RuleException("Receipt missing.");
            await a.Log(Actor(u), "ReceiptEvidenceExported", new
            {
                id
            });
            return Results.File(Encoding.UTF8.GetBytes(Json.Write(new
            {
                r.Id,
                r.Snapshot,
                r.PosPayload,
                r.PosSignature,
                r.CitizenPayload,
                r.CitizenSignature,
                r.PublicKey,
                delivery = await db.Deliveries.FindAsync(id),
                warning = "Contains merchant/operator identity. Local signature verification is not ATK acceptance."
            })), "application/json", "ThesisPOS-evidence-" + id + ".json");
        }).RequireAuthorization("Maintain");
        api.MapGet("/receipts/{id:long}/preview", async (long id, IDbContextFactory<FiscalDb> f, ReceiptRenderer renderer) => { await using var db = await f.CreateDbContextAsync(); var r = await db.Receipts.FindAsync(id) ?? throw new RuleException("Receipt missing."); var d = await db.Deliveries.FindAsync(id); return Results.Content(renderer.Html(r, true, d?.OriginalOffline ?? Json.Read<ReceiptSnapshot>(r.Snapshot).Offline), "text/html", Encoding.UTF8); });
        api.MapPost("/receipts/{id:long}/print", async (long id, PrintRequest r, PrintService p, ClaimsPrincipal u) => new { message = UiText.T("printSubmitted"), job = await p.Output(id, r.Copy, true, false, Actor(u)) }).RequireAuthorization("Sell");
        api.MapPost("/receipts/{id:long}/electronic", async (long id, PrintRequest r, PrintService p, ClaimsPrincipal u) => Results.File(Encoding.UTF8.GetBytes(await p.Output(id, r.Copy, false, r.Consent, Actor(u))), "text/html", "ThesisPOS-" + id + ".html")).RequireAuthorization("Sell");
        api.MapPost("/receipts/{id:long}/report-print-failure", (long id, PrintService p, ClaimsPrincipal u) => p.ReportFailure(id, Actor(u))).RequireAuthorization("Sell");
        api.MapPost("/queue/retry", async (DeliveryQueue q) => new { advanced = await q.SendNext() }).RequireAuthorization("Maintain");
        api.MapPost("/queue/resolve", (ResolveRequest r, Administration a, ClaimsPrincipal u) => a.Resolve(r.Id, r.Decision, r.Evidence, Actor(u))).RequireAuthorization("Maintain");
        api.MapGet("/reports", (string? from, string? to, int? operatorId, ReportService r) => r.Summary(from, to, operatorId)).RequireAuthorization("Manage");
        api.MapPost("/export", async (ExportRequest r, ReportService report, Administration a, ClaimsPrincipal u) =>
        {
            if (r.Unsent && string.IsNullOrWhiteSpace(r.OfficialRequest))
                throw new RuleException("Record the ATK/authority request reference before exporting unsent data.");
            if (r.Format is not ("csv" or "pdf"))
                throw new RuleException("Select CSV or PDF.");
            await a.Log(Actor(u), "AuthorizedExport", r);
            return Results.File(r.Format == "csv" ? await report.Csv(r.From, r.To, r.OperatorId, r.Unsent) : await report.Pdf(r.From, r.To, r.OperatorId, r.Unsent), r.Format == "csv" ? "text/csv; charset=utf-8" : "application/pdf", "ThesisPOS-" + (r.Unsent ? "unsent" : "report") + "." + r.Format);
        }).RequireAuthorization("Manage");
        api.MapGet("/operators", async (IDbContextFactory<FiscalDb> f) => { await using var db = await f.CreateDbContextAsync(); return await db.Operators.Select(x => new { x.Id, x.Username, x.Name, x.Role, x.Active, pinReady = x.PinHash != null }).ToListAsync(); }).RequireAuthorization("Manage");
        api.MapPost("/operators", (UserRequest r, Administration a, ClaimsPrincipal u) => a.UserWithPin(r.Username, r.Name, r.Role, r.Pin, Actor(u))).RequireAuthorization("Manage");
        api.MapPost("/operators/{id:int}/active", (int id, ActiveRequest r, Administration a, ClaimsPrincipal u) => a.Write(Actor(u), "OperatorStatusChanged", new { id, r.Active }, async db => { var user = await db.Operators.FindAsync(id) ?? throw new RuleException("Operator missing."); if (!r.Active && user.Role == "Manager" && !await db.Operators.AnyAsync(x => x.Id != id && x.Role == "Manager" && x.Active)) throw new RuleException("At least one active manager must remain."); user.Active = r.Active; user.SecurityStamp = Guid.NewGuid().ToString("N"); return true; })).RequireAuthorization("Manage");
        api.MapPost("/enroll", async (EnrollmentRequest r, Enrollment e, IDbContextFactory<FiscalDb> f, Administration a, ClaimsPrincipal u) => { await using var db = await f.CreateDbContextAsync(); var c = await db.Merchant() ?? throw new RuleException("Save identity settings first."); await a.Log(Actor(u), "EnrollmentRequested", new { environment = "TEST" }); var message = await e.Enroll(c, r.FiscalizationCode, CancellationToken.None); await a.Log(Actor(u), "EnrollmentCompleted", new { c.Nui, c.BranchId, c.PosId }); return new { message = UiText.T("enrolled") }; }).RequireAuthorization("Maintain");
        api.MapPost("/certificate/import", async (ImportRequest r, Enrollment e, IDbContextFactory<FiscalDb> f, Administration a, ClaimsPrincipal u) => { await using var db = await f.CreateDbContextAsync(); e.Import(await db.Merchant() ?? throw new RuleException("Save identity first."), r.KeyPem, r.CertificatePem, r.CaPem); await a.Log(Actor(u), "CertificateImported", new { environment = "TEST", r.Evidence }); return new { message = UiText.T("Certificate protected with Windows DPAPI.") }; }).RequireAuthorization("Maintain");
        api.MapPost("/clock", async (IHttpClientFactory clients, Administration a, ClaimsPrincipal u, IFiscalClock clock) => { var start = clock.UtcNow; using var response = await clients.CreateClient("atk").GetAsync("swagger/index.html"); var end = clock.UtcNow; if (!response.IsSuccessStatusCode || response.Headers.Date == null) throw new RuleException("ATK time reference unavailable. Verify Windows time service."); var offset = response.Headers.Date.Value - (start + (end - start) / 2); if (Math.Abs(offset.TotalSeconds) > 120) throw new RuleException("Clock exceeds the 120-second product tolerance. Synchronize Windows time."); await a.Write(Actor(u), "ClockReferenceChecked", new { offsetSeconds = offset.TotalSeconds }, async db => { await db.Put("clockChecked", Json.Write(new { utc = end, offsetSeconds = offset.TotalSeconds })); return true; }); return new { offsetSeconds = offset.TotalSeconds }; }).RequireAuthorization("Maintain");
        api.MapPost("/backup", async (BackupRequest r, BackupService b, ClaimsPrincipal u) => Results.File(await b.Create(r.Password, Actor(u)), "application/octet-stream", "ThesisPOS-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss") + ".sefbak")).RequireAuthorization("Maintain");
        api.MapGet("/audit", async (IDbContextFactory<FiscalDb> f, AuditTrail a) => { await using var db = await f.CreateDbContextAsync(); return new { valid = await a.Verify(db), rows = await db.Audit.OrderByDescending(x => x.Id).Take(300).AsNoTracking().ToListAsync() }; }).RequireAuthorization("Maintain");
        api.MapPost("/audit/export", async (ExportRequest r, IDbContextFactory<FiscalDb> f, Administration a, ClaimsPrincipal u) =>
        {
            await a.Log(Actor(u), "AuditExported", new
            {
                r.OfficialRequest,
                r.Format
            });
            await using var db = await f.CreateDbContextAsync();
            var rows = await db.Audit.OrderBy(x => x.Id).ToListAsync();
            if (r.Format == "pdf")
                return Results.File(PdfDocumentWriter.Create(rows.Select(x => $"{x.Id} | {DateTimeOffset.FromUnixTimeSeconds(x.Time):O} | {x.Actor} | {x.Action} | {x.Detail} | {x.Hash}")), "application/pdf", "ThesisPOS-audit.pdf");
            var csv = "Id,Time,Actor,Action,Detail,PreviousHash,Hash\r\n" + string.Join("\r\n", rows.Select(x => string.Join(",", new[] { x.Id.ToString(), x.Time.ToString(), x.Actor, x.Action, x.Detail, x.PreviousHash, x.Hash }.Select(ReportService.CsvCell))));
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", "ThesisPOS-audit.csv");
        }).RequireAuthorization("Maintain");
        api.MapPost("/maintenance", (NoteRequest r, Administration a, ClaimsPrincipal u) => { if (string.IsNullOrWhiteSpace(r.Note) || r.Note.Length > 4000) throw new RuleException("Enter an incident/intervention note (up to 4000 characters)."); return a.Log(Actor(u), "MaintenanceOrIncident", r); }).RequireAuthorization("Maintain");
        api.MapPost("/deactivate", (NoteRequest r, Administration a, ClaimsPrincipal u) => a.Write(Actor(u), "RegisterDeactivated", r, async db => { if (string.IsNullOrWhiteSpace(r.Note)) throw new RuleException("Record the ATK notification/reference and reason."); await db.Put("deactivated", "true"); return true; })).RequireAuthorization("Maintain");
        api.MapPost("/orders", (OrderRequest r, Administration a, ClaimsPrincipal u) => a.CreateOrder(r.Kind, r.Description, r.Amount, r.TaxCode, Actor(u))).RequireAuthorization("Manage");
        api.MapGet("/orders", async (IDbContextFactory<FiscalDb> f) => { await using var db = await f.CreateDbContextAsync(); return new { orders = await db.Orders.ToListAsync(), receipts = await db.Receipts.Where(x => x.OrderId != null).Select(x => new { x.Id, x.OrderId, x.GrossCents, x.Type }).ToListAsync(), collections = await db.Collections.ToListAsync() }; }).RequireAuthorization("Manage");
        api.MapPost("/orders/collect", (CollectionRequest r, Administration a, ClaimsPrincipal u) => a.Collect(r.CommandId, r.OrderId, r.Amount, r.Method, Id(u), Actor(u))).RequireAuthorization("Manage");
    }
}
public sealed record OfflineRequest(bool Offline);
public sealed record PrintRequest(bool Copy, bool Consent);
public sealed record NoteRequest(string Note);
public sealed record ResolveRequest(long Id, string Decision, string Evidence);
public sealed record ExportRequest(string Format, string? From, string? To, int? OperatorId, bool Unsent, string? OfficialRequest);
public sealed record UserRequest(string Username, string Name, string Role, string Pin);
public sealed record PinRequest(string Pin);
public sealed record ChangePinRequest(string Current, string NewPin);
public sealed record ActiveRequest(bool Active);
public sealed record EnrollmentRequest(string FiscalizationCode);
public sealed record ImportRequest(string KeyPem, string CertificatePem, string CaPem, string Evidence);
public sealed record BackupRequest(string Password);
public sealed record OrderRequest(string Kind, string Description, decimal Amount, string TaxCode);
public sealed record CollectionRequest(string CommandId, string OrderId, decimal Amount, string Method);
