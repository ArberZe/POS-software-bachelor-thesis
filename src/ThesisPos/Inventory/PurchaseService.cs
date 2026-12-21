using Microsoft.EntityFrameworkCore;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;

namespace ThesisPos.Inventory;

public sealed class PurchaseService(IDbContextFactory<FiscalDb> factory, Administration admin, IFiscalClock clock)
{
    public async Task<object> List()
    {
        await using var db = await factory.CreateDbContextAsync();
        var invoices = await db.PurchaseInvoices.AsNoTracking().OrderByDescending(x => x.CreatedUnix)
            .Select(x => new { x.Id, x.SupplierId, x.SupplierName, x.Number, x.IssueDate, x.DueDate, x.Status, x.TotalCents, x.DeclaredTotalCents }).ToListAsync();
        var payments = await db.SupplierPayments.AsNoTracking().ToListAsync();
        var suppliers = await db.Suppliers.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
        var today = KosovoTime.Local(clock.UtcNow).ToString("yyyy-MM-dd");
        return new
        {
            suppliers,
            invoices = invoices.Select(x => new
            {
                x.Id,
                x.SupplierId,
                supplier = x.SupplierName != "" ? x.SupplierName : suppliers.FirstOrDefault(s => s.Id == x.SupplierId)?.Name ?? "",
                x.Number,
                x.IssueDate,
                x.DueDate,
                x.Status,
                totalCents = x.Status == "Draft" ? x.DeclaredTotalCents : x.TotalCents,
                paidCents = payments.Where(p => p.InvoiceId == x.Id).Sum(p => p.AmountCents),
                overdue = x.Status == "Confirmed" && x.DueDate != "" && string.CompareOrdinal(x.DueDate, today) < 0 && payments.Where(p => p.InvoiceId == x.Id).Sum(p => p.AmountCents) < x.TotalCents
            })
        };
    }

    public async Task<object> Detail(string id)
    {
        await using var db = await factory.CreateDbContextAsync();
        var x = await db.PurchaseInvoices.FindAsync(id) ?? throw new RuleException("Invoice not found.");
        return new
        {
            x.Id,
            x.Revision,
            x.SupplierId,
            x.SupplierName,
            x.Number,
            x.IssueDate,
            x.DueDate,
            x.Status,
            x.Notes,
            x.DeclaredTotalCents,
            x.TotalCents,
            x.ConfirmedBy,
            x.ConfirmedUnix,
            x.FileName,
            x.MediaType,
            x.ExtractedText,
            hasDocument = x.Document != null,
            lines = Json.Read<List<PurchaseLine>>(x.LinesJson),
            payments = await db.SupplierPayments.Where(p => p.InvoiceId == id).OrderByDescending(p => p.Time).ToListAsync()
        };
    }

    public Task<int> SaveSupplier(Supplier supplier, string actor) => admin.Write(actor, "SupplierSaved", new
    {
        supplier.Id,
        supplier.Name
    }, async db =>
    {
        InventoryService.Text(supplier.Name, 1, 240);
        InventoryService.Text(supplier.BusinessNumber, 0, 80);
        InventoryService.Text(supplier.Contact, 0, 240);
        InventoryService.Text(supplier.Address, 0, 500);
        supplier.Name = supplier.Name.Trim();
        supplier.BusinessNumber = supplier.BusinessNumber.Trim();
        if (supplier.BusinessNumber != "" && await db.Suppliers.AnyAsync(x => x.Id != supplier.Id && x.BusinessNumber == supplier.BusinessNumber))
            throw new RuleException("A supplier with this business number already exists.");
        if (supplier.Id == 0)
            db.Suppliers.Add(supplier);
        else
            db.Entry(await db.Suppliers.FindAsync(supplier.Id) ?? throw new RuleException("Supplier not found.")).CurrentValues.SetValues(supplier);
        await db.SaveChangesAsync();
        return supplier.Id;
    });

    public Task<string> SaveDraft(PurchaseDraft request, string actor) => admin.Write(actor, "PurchaseDraftSaved", new
    {
        request.Id,
        request.Revision
    }, async db =>
    {
        InventoryService.Command(request.Id);
        InventoryService.Text(request.Number, 0, 100);
        if (request.IssueDate != "")
            InventoryService.Date(request.IssueDate);
        if (request.DueDate != "")
        {
            InventoryService.Date(request.DueDate);
            if (request.IssueDate != "" && string.CompareOrdinal(request.DueDate, request.IssueDate) < 0)
                throw new RuleException("Due date cannot be before issue date.");
        }
        InventoryService.Text(request.Notes, 0, 2000);
        var supplierId = request.SupplierId is > 0 ? request.SupplierId : null;
        if (supplierId != null)
            _ = await db.Suppliers.FindAsync(supplierId) ?? throw new RuleException("Supplier not found.");
        var numberKey = request.Number.Trim().ToUpperInvariant();
        if (supplierId != null && numberKey != "" && await db.PurchaseInvoices.AnyAsync(x => x.Id != request.Id && x.SupplierId == supplierId && x.NumberKey == numberKey && x.Status != "Cancelled"))
            throw new RuleException("This supplier invoice is already recorded.");
        var total = ValidateLines(request.Lines, draft: true);
        var declared = InventoryService.Money(request.DeclaredTotal);
        var linesJson = Json.Write(request.Lines);
        var invoice = await db.PurchaseInvoices.FindAsync(request.Id);
        if (invoice == null)
        {
            if (request.Revision != 0)
                throw new RuleException("Invoice not found.");
            invoice = new()
            {
                Id = request.Id,
                CreatedUnix = clock.UtcNow.ToUnixTimeSeconds()
            };
            db.PurchaseInvoices.Add(invoice);
        }
        if (invoice.Status != "Draft")
            throw new RuleException("Only draft invoices can be edited.");
        // A saved response may be lost. Accept an unchanged retry without another revision.
        if (invoice.Revision == request.Revision + 1 && invoice.SupplierId == supplierId &&
            invoice.Number == request.Number.Trim() && invoice.IssueDate == request.IssueDate &&
            invoice.DueDate == request.DueDate && invoice.Notes == request.Notes &&
            invoice.DeclaredTotalCents == declared && invoice.LinesJson == linesJson)
            return invoice.Id;
        if (invoice.Revision != request.Revision)
            throw new RuleException("This draft changed. Reopen it before saving.");
        invoice.SupplierId = supplierId;
        invoice.Number = request.Number.Trim();
        invoice.NumberKey = numberKey;
        invoice.IssueDate = request.IssueDate;
        invoice.DueDate = request.DueDate;
        invoice.Notes = request.Notes;
        invoice.DeclaredTotalCents = declared;
        invoice.TotalCents = total;
        invoice.LinesJson = linesJson;
        invoice.Revision++;
        return invoice.Id;
    });

    public Task<bool> Confirm(string id, RevisionRequest request, string actor) => admin.Write(actor, "PurchaseConfirmed", new
    {
        id,
        request.Revision
    }, async db =>
    {
        var invoice = await db.PurchaseInvoices.FindAsync(id) ?? throw new RuleException("Invoice not found.");
        if (invoice.Status == "Confirmed")
            return true;
        if (!request.Reviewed)
            throw new RuleException("Review the invoice and received goods before confirming.");
        if (invoice.Status != "Draft" || invoice.Revision != request.Revision)
            throw new RuleException("Reopen the current draft before confirming.");
        var supplier = invoice.SupplierId == null ? null : await db.Suppliers.FindAsync(invoice.SupplierId);
        if (supplier == null)
            throw new RuleException("Choose a supplier first.");
        var lines = Json.Read<List<PurchaseLine>>(invoice.LinesJson);
        var total = ValidateLines(lines);
        if (invoice.NumberKey == "" || invoice.IssueDate == "")
            throw new RuleException("Complete the invoice number and date first.");
        if (total != invoice.DeclaredTotalCents)
            throw new RuleException("Calculated total does not match the invoice total. Correct the lines before confirming.");
        var time = clock.UtcNow.ToUnixTimeSeconds();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var product = await db.Products.FindAsync(line.ProductId) ?? throw new RuleException("Match every line to a product before confirming.");
            if (!product.Active)
                throw new RuleException("An invoice line is linked to an inactive product.");
            var quantity = line.ReceivedQuantity * line.UnitsPerPack;
            if (quantity == 0)
                continue;
            if (await db.InventoryItems.FindAsync(line.ProductId) == null)
                db.InventoryItems.Add(new()
                {
                    ProductId = line.ProductId
                });
            var cost = decimal.Round(line.BuyPrice * (1 - line.DiscountPercent / 100m) / line.UnitsPerPack, 4, MidpointRounding.AwayFromZero);
            var batch = new StockBatch { ProductId = product.Id, InvoiceId = id, Label = line.Batch.Trim(), ExpiryDate = line.ExpiryDate, Remaining = quantity, UnitCost = cost };
            db.StockBatches.Add(batch);
            await db.SaveChangesAsync();
            db.StockMovements.Add(new()
            {
                Source = $"purchase:{id}:{i}",
                ProductId = product.Id,
                InvoiceId = id,
                BatchId = batch.Id,
                Quantity = quantity,
                UnitCost = cost,
                Kind = "Purchase",
                Actor = actor,
                Time = time
            });
        }
        invoice.Status = "Confirmed";
        invoice.ConfirmedUnix = time;
        invoice.ConfirmedBy = actor;
        invoice.SupplierName = supplier.Name;
        invoice.TotalCents = total;
        invoice.Revision++;
        return true;
    });

    public Task<bool> Cancel(string id, RevisionRequest request, string actor) => admin.Write(actor, "PurchaseCancelled", new
    {
        id,
        request.Reason
    }, async db =>
    {
        InventoryService.Text(request.Reason, 3, 500);
        var invoice = await db.PurchaseInvoices.FindAsync(id) ?? throw new RuleException("Invoice not found.");
        if (invoice.Status == "Cancelled")
            return true;
        if (invoice.Revision != request.Revision)
            throw new RuleException("Invoice changed. Reopen it first.");
        if (await db.SupplierPayments.AnyAsync(x => x.InvoiceId == id))
            throw new RuleException("This invoice has payments. Record a supplier credit separately instead of cancelling it.");
        if (invoice.Status == "Confirmed")
        {
            var additions = await db.StockMovements.Where(x => x.InvoiceId == id && x.Kind == "Purchase").ToListAsync();
            foreach (var addition in additions)
            {
                var batch = await db.StockBatches.FindAsync(addition.BatchId) ?? throw new RuleException("Batch not found.");
                if (await db.StockMovements.AnyAsync(x => x.BatchId == batch.Id && x.Kind != "Purchase"))
                    throw new RuleException("This stock has already moved. Use a stock adjustment instead of cancelling the invoice.");
                batch.Remaining = 0;
                db.StockMovements.Add(new()
                {
                    Source = "cancel:" + addition.Id,
                    InvoiceId = id,
                    ProductId = addition.ProductId,
                    BatchId = addition.BatchId,
                    Quantity = -addition.Quantity,
                    UnitCost = addition.UnitCost,
                    Kind = "PurchaseCancellation",
                    Reason = request.Reason,
                    Actor = actor,
                    Time = clock.UtcNow.ToUnixTimeSeconds()
                });
            }
        }
        invoice.Status = "Cancelled";
        invoice.Notes += "\nCancellation: " + request.Reason;
        invoice.Revision++;
        return true;
    });

    public Task<bool> Pay(string id, PaymentRequest request, string actor) => admin.Write(actor, "SupplierPaymentRecorded", new
    {
        id,
        request
    }, async db =>
    {
        InventoryService.Command(request.CommandId);
        var amount = InventoryService.Money(request.Amount);
        if (amount == 0 || request.Method is not ("Cash" or "BankTransfer" or "Other"))
            throw new RuleException("Enter a payment amount and method.");
        InventoryService.Text(request.Note, 0, 500);
        if (await db.SupplierPayments.FindAsync(request.CommandId) is { } old)
        {
            if (old.InvoiceId != id || old.AmountCents != amount || old.Method != request.Method || old.Note != request.Note)
                throw new RuleException("This action was already saved with different details.");
            return true;
        }
        var invoice = await db.PurchaseInvoices.FindAsync(id) ?? throw new RuleException("Invoice not found.");
        if (invoice.Status != "Confirmed")
            throw new RuleException("Confirm the invoice before recording payments.");
        var paid = await db.SupplierPayments.Where(x => x.InvoiceId == id).SumAsync(x => x.AmountCents);
        if (amount > invoice.TotalCents - paid)
            throw new RuleException("Payment exceeds the unpaid balance.");
        db.SupplierPayments.Add(new()
        {
            Id = request.CommandId,
            InvoiceId = id,
            AmountCents = amount,
            Method = request.Method,
            Note = request.Note,
            Actor = actor,
            Time = clock.UtcNow.ToUnixTimeSeconds()
        });
        return true;
    });

    public static long ValidateLines(List<PurchaseLine> lines, bool draft = false)
    {
        if (lines == null || lines.Count > 300 || (!draft && lines.Count == 0))
            throw new RuleException("Enter between 1 and 300 invoice lines.");
        long total = 0;
        foreach (var line in lines)
        {
            if (line == null)
                throw new RuleException("Complete the required fields.");
            InventoryService.Text(line.Description, draft ? 0 : 1, 240);
            InventoryService.Text(line.Batch, 0, 100);
            InventoryService.Quantity(line.Quantity);
            InventoryService.Quantity(line.ReceivedQuantity);
            InventoryService.Quantity(line.UnitsPerPack);
            if (!draft && (line.Quantity == 0 || line.UnitsPerPack == 0 || line.ReceivedQuantity > line.Quantity))
                throw new RuleException("Check invoiced quantity, received quantity and units per pack.");
            InventoryService.Quantity(line.ReceivedQuantity * line.UnitsPerPack);
            if (line.BuyPrice < 0 || line.BuyPrice > 100000000 || decimal.Round(line.BuyPrice, 4) != line.BuyPrice || line.DiscountPercent is < 0 or > 100 || decimal.Round(line.DiscountPercent, 2) != line.DiscountPercent || line.TaxRate is not (0 or 8 or 18))
                throw new RuleException("Check purchase price, discount and VAT (0%, 8% or 18%).");
            if (line.ExpiryDate != "")
                InventoryService.Date(line.ExpiryDate);
            var net = Calculations.Cents(line.Quantity * line.BuyPrice * (1 - line.DiscountPercent / 100m));
            if (net > 10000000000)
                throw new RuleException("Invoice total is too large.");
            total = checked(total + net + Calculations.Cents(net / 100m * line.TaxRate / 100m));
        }
        if (total > 10000000000)
            throw new RuleException("Invoice total is too large.");
        return total;
    }
}
