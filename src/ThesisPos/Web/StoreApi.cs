using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using ThesisPos.Inventory;

namespace ThesisPos.Web;

public static class StoreApi
{
    public static void MapStoreApi(this WebApplication app)
    {
        var store = app.MapGroup("/api/store").RequireAuthorization("Manage");
        store.MapGet("/purchases", (PurchaseService service) => service.List());
        store.MapGet("/purchases/{id}", (string id, PurchaseService service) => service.Detail(id));
        store.MapPost("/suppliers", (Supplier request, PurchaseService service, ClaimsPrincipal user) => service.SaveSupplier(request, user.Identity!.Name!));
        store.MapPost("/purchases", (PurchaseDraft request, PurchaseService service, ClaimsPrincipal user) => service.SaveDraft(request, user.Identity!.Name!));
        store.MapPost("/purchases/{id}/confirm", (string id, RevisionRequest request, PurchaseService service, ClaimsPrincipal user) => service.Confirm(id, request, user.Identity!.Name!));
        store.MapPost("/purchases/{id}/cancel", (string id, RevisionRequest request, PurchaseService service, ClaimsPrincipal user) => service.Cancel(id, request, user.Identity!.Name!));
        store.MapPost("/purchases/{id}/payments", (string id, PaymentRequest request, PurchaseService service, ClaimsPrincipal user) => service.Pay(id, request, user.Identity!.Name!));
        store.MapPost("/purchases/{id}/read", (string id, RevisionRequest request, InvoiceScanner scanner, ClaimsPrincipal user, CancellationToken token) => scanner.ReadAgain(id, request, user.Identity!.Name!, token));
        store.MapPost("/purchases/import", async (HttpRequest request, InvoiceScanner scanner, ClaimsPrincipal user, CancellationToken token) =>
        {
            var form = await request.ReadFormAsync(token);
            var file = form.Files.GetFile("file") ?? throw new RuleException("Choose an invoice file.");
            if (file.Length > 20 * 1024 * 1024)
                throw new RuleException("Choose a PDF, PNG or JPEG file up to 20 MB.");
            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, token);
            return await scanner.Import(stream.ToArray(), file.FileName, user.Identity!.Name!, token);
        });
        store.MapGet("/purchases/{id}/document", async (string id, IDbContextFactory<FiscalDb> factory) =>
        {
            await using var db = await factory.CreateDbContextAsync();
            var invoice = await db.PurchaseInvoices.FindAsync(id) ?? throw new RuleException("Invoice not found.");
            return invoice.Document == null ? Results.NotFound() : Results.File(invoice.Document, invoice.MediaType, enableRangeProcessing: true);
        });
        store.MapGet("/stock", (InventoryService service) => service.Overview());
        store.MapGet("/stock/{id:int}", (int id, InventoryService service) => service.Detail(id));
        store.MapPost("/stock/count", (StockCountRequest request, InventoryService service, ClaimsPrincipal user) => service.Count(request, user.Identity!.Name!));
        store.MapPost("/stock/level", (StockLevelRequest request, InventoryService service, ClaimsPrincipal user) => service.SetLevel(request, user.Identity!.Name!));

        var shifts = app.MapGroup("/api/shifts").RequireAuthorization("Sell");
        shifts.MapGet("/", (ShiftService service, ClaimsPrincipal user) => service.List(Id(user), user.IsInRole("Manager")));
        shifts.MapPost("/open", (OpenShiftRequest request, ShiftService service, ClaimsPrincipal user) => service.Open(request, Id(user), user.Identity!.Name!));
        shifts.MapPost("/{id}/close", (string id, CloseShiftRequest request, ShiftService service, ClaimsPrincipal user) => service.Close(id, request, Id(user), user.IsInRole("Manager"), user.Identity!.Name!));
        shifts.MapPost("/{id}/cash", (string id, CashEntryRequest request, ShiftService service, ClaimsPrincipal user) => service.MoveCash(id, request, Id(user), user.IsInRole("Manager"), user.Identity!.Name!));
    }
    private static int Id(ClaimsPrincipal user) => int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
