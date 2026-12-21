using Microsoft.EntityFrameworkCore;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;

namespace ThesisPos.Inventory;

public sealed class InventoryService(IDbContextFactory<FiscalDb> factory, Administration admin, IFiscalClock clock)
{
    public async Task<object> Overview()
    {
        await using var db = await factory.CreateDbContextAsync();
        var products = await db.Products.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
        var items = await db.InventoryItems.AsNoTracking().ToDictionaryAsync(x => x.ProductId);
        var movements = await db.StockMovements.AsNoTracking().ToListAsync();
        var batches = await db.StockBatches.AsNoTracking().ToListAsync();
        var today = KosovoTime.Local(clock.UtcNow).ToString("yyyy-MM-dd");
        var soon = KosovoTime.Local(clock.UtcNow).AddDays(30).ToString("yyyy-MM-dd");
        return products.Select(p =>
        {
            var tracked = items.TryGetValue(p.Id, out var item);
            var quantity = movements.Where(x => x.ProductId == p.Id).Sum(x => x.Quantity);
            var lots = batches.Where(x => x.ProductId == p.Id && x.Remaining > 0).ToList();
            var expired = lots.Where(x => x.ExpiryDate != "" && string.CompareOrdinal(x.ExpiryDate, today) < 0).Sum(x => x.Remaining);
            return new
            {
                p.Id,
                p.Name,
                p.Barcode,
                p.Unit,
                p.Price,
                p.Active,
                tracked,
                quantity,
                lowStockLevel = item?.LowStockLevel ?? 0,
                lowStock = tracked && quantity - expired <= (item?.LowStockLevel ?? 0),
                expired,
                expiring = lots.Where(x => x.ExpiryDate != "" && string.CompareOrdinal(x.ExpiryDate, today) >= 0 && string.CompareOrdinal(x.ExpiryDate, soon) <= 0).Sum(x => x.Remaining),
                unbatched = movements.Where(x => x.ProductId == p.Id && x.BatchId == null).Sum(x => x.Quantity)
            };
        }).ToList();
    }

    public async Task<object> Detail(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        var product = await db.Products.FindAsync(id) ?? throw new RuleException("Product not found.");
        var movements = await db.StockMovements.AsNoTracking().Where(x => x.ProductId == id).OrderByDescending(x => x.Id).ToListAsync();
        var batches = await db.StockBatches.AsNoTracking().Where(x => x.ProductId == id).ToListAsync();
        var invoiceNumbers = await db.PurchaseInvoices.AsNoTracking().Select(x => new { x.Id, x.Number }).ToDictionaryAsync(x => x.Id, x => x.Number);
        var prices = await (from m in db.StockMovements.AsNoTracking()
                            join invoice in db.PurchaseInvoices on m.InvoiceId equals invoice.Id
                            where m.ProductId == id && m.Kind == "Purchase"
                            orderby m.Time descending
                            select new
                            {
                                m.Time,
                                m.UnitCost,
                                m.Quantity,
                                invoice.Number,
                                invoice.SupplierName,
                                invoice.Status
                            }).ToListAsync();
        return new
        {
            product,
            tracked = await db.InventoryItems.AnyAsync(x => x.ProductId == id),
            quantity = movements.Sum(x => x.Quantity),
            unbatched = movements.Where(x => x.BatchId == null).Sum(x => x.Quantity),
            batches,
            movements = movements.Take(200).Select(x => new { x.Time, x.Kind, x.Quantity, x.Actor, x.Reason, x.ReceiptId, invoiceNumber = x.InvoiceId == null ? null : invoiceNumbers.GetValueOrDefault(x.InvoiceId) }),
            prices
        };
    }

    public Task<bool> SetLevel(StockLevelRequest request, string actor) => admin.Write(actor, "StockLevelChanged", request, async db =>
    {
        Quantity(request.LowStockLevel);
        var item = await db.InventoryItems.FindAsync(request.ProductId) ?? throw new RuleException("Record an opening stock count or confirm a purchase first.");
        item.LowStockLevel = request.LowStockLevel;
        return true;
    });

    public Task<bool> Count(StockCountRequest request, string actor) => admin.Write(actor, "StockCountRecorded", request, async db =>
    {
        Command(request.CommandId);
        Quantity(request.CountedQuantity);
        Quantity(request.ExpectedQuantity);
        Text(request.Reason, 3, 500);
        var source = "count:" + request.CommandId;
        if (await db.StockMovements.SingleOrDefaultAsync(x => x.Source == source) is { } old)
        {
            if (old.ProductId != request.ProductId || old.BatchId != request.BatchId || old.Quantity != request.CountedQuantity - request.ExpectedQuantity || old.Reason != request.Reason)
                throw new RuleException("This action was already saved with different details.");
            return true;
        }
        _ = await db.Products.FindAsync(request.ProductId) ?? throw new RuleException("Product not found.");
        var scope = await db.StockMovements.Where(x => x.ProductId == request.ProductId && x.BatchId == request.BatchId).ToListAsync();
        var current = scope.Sum(x => x.Quantity);
        if (current != request.ExpectedQuantity)
            throw new RuleException("Stock changed while you were counting. Refresh and check the quantity again.");
        if (request.BatchId is { } batchId)
        {
            var batch = await db.StockBatches.FindAsync(batchId) ?? throw new RuleException("Batch not found.");
            if (batch.ProductId != request.ProductId)
                throw new RuleException("Batch does not belong to this product.");
            if (request.CountedQuantity > current && await db.PurchaseInvoices.AnyAsync(x => x.Id == batch.InvoiceId && x.Status == "Cancelled"))
                throw new RuleException("Stock from a cancelled invoice cannot be increased.");
            batch.Remaining = request.CountedQuantity;
        }
        if (await db.InventoryItems.FindAsync(request.ProductId) == null)
            db.InventoryItems.Add(new()
            {
                ProductId = request.ProductId
            });
        db.StockMovements.Add(new()
        {
            Source = source,
            ProductId = request.ProductId,
            BatchId = request.BatchId,
            Quantity = request.CountedQuantity - current,
            Kind = "Count",
            Reason = request.Reason,
            Actor = actor,
            Time = clock.UtcNow.ToUnixTimeSeconds()
        });
        return true;
    });

    // Runs inside Issuance's existing transaction. ATK delivery never calls this method.
    public static async Task ApplyReceipt(FiscalDb db, Receipt receipt, List<FiscalLine> lines, bool restock, string actor)
    {
        var today = receipt.LocalDate;
        foreach (var line in lines.Where(x => x.ProductId > 0))
        {
            if (await db.InventoryItems.FindAsync(line.ProductId) == null)
                continue;
            if (receipt.Type != 1 && !restock)
                continue;
            var remaining = line.Quantity;
            if (receipt.Type != 1)
            {
                var originalLine = $"receipt:{receipt.ReferenceId}:{line.LineId}:";
                var sold = await db.StockMovements.Where(x => x.ReceiptId == receipt.ReferenceId && x.ProductId == line.ProductId && x.Kind == "Sale" && x.Source.StartsWith(originalLine)).OrderBy(x => x.Id).ToListAsync();
                if (sold.Count == 0)
                    throw new RuleException("The original sale did not track stock. Leave restock unchecked and record a separate stock count if needed.");
                var correctionIds = await db.Receipts.Where(x => x.ReferenceId == receipt.ReferenceId).Select(x => x.Id).ToListAsync();
                var returnLine = $":{line.LineId}:return:";
                var returned = await db.StockMovements.Where(x => x.ReceiptId != null && correctionIds.Contains(x.ReceiptId.Value) && x.ProductId == line.ProductId && x.Kind == "Return" && x.Source.Contains(returnLine)).ToListAsync();
                foreach (var allocation in sold.GroupBy(x => x.BatchId))
                {
                    var inThisReceipt = db.ChangeTracker.Entries<StockMovement>().Where(x => x.State == EntityState.Added && x.Entity.ReceiptId == receipt.Id && x.Entity.ProductId == line.ProductId && x.Entity.BatchId == allocation.Key && x.Entity.Source.Contains(returnLine)).Sum(x => x.Entity.Quantity);
                    var available = -allocation.Sum(x => x.Quantity) - returned.Where(x => x.BatchId == allocation.Key).Sum(x => x.Quantity) - inThisReceipt;
                    var restored = Math.Min(remaining, Math.Max(0, available));
                    if (restored == 0)
                        continue;
                    if (allocation.Key is { } batchId)
                    {
                        var batch = await db.StockBatches.FindAsync(batchId) ?? throw new RuleException("Batch not found.");
                        batch.Remaining += restored; // Preserve the original expiry; expired returns cannot be sold again.
                    }
                    db.StockMovements.Add(new()
                    {
                        Source = $"receipt:{receipt.Id}:{line.LineId}:return:{allocation.Key}",
                        ProductId = line.ProductId,
                        BatchId = allocation.Key,
                        ReceiptId = receipt.Id,
                        Quantity = restored,
                        UnitCost = allocation.First().UnitCost,
                        Kind = "Return",
                        Reason = "Restocked after receipt correction",
                        Actor = actor,
                        Time = receipt.IssuedUnix
                    });
                    remaining -= restored;
                    if (remaining == 0)
                        break;
                }
                if (remaining > 0)
                    throw new RuleException("Return stock exceeds the original stock allocation.");
                continue;
            }
            var saved = await db.StockMovements.Where(x => x.ProductId == line.ProductId && x.BatchId == null).ToListAsync();
            var pending = db.ChangeTracker.Entries<StockMovement>().Where(x => x.State == EntityState.Added && x.Entity.ProductId == line.ProductId && x.Entity.BatchId == null).Sum(x => x.Entity.Quantity);
            var loose = saved.Sum(x => x.Quantity) + pending;
            var batches = (await db.StockBatches.Where(x => x.ProductId == line.ProductId).ToListAsync())
                .Where(x => x.Remaining > 0 && (x.ExpiryDate == "" || string.CompareOrdinal(x.ExpiryDate, today) >= 0))
                .OrderBy(x => x.ExpiryDate == "" ? "9999-12-31" : x.ExpiryDate).ThenBy(x => x.Id).ToList();
            if (loose + batches.Sum(x => x.Remaining) < remaining)
                throw new RuleException("Not enough non-expired stock for: " + line.Name);
            foreach (var batch in batches)
            {
                var taken = Math.Min(remaining, batch.Remaining);
                batch.Remaining -= taken;
                db.StockMovements.Add(new()
                {
                    Source = $"receipt:{receipt.Id}:{line.LineId}:batch:{batch.Id}",
                    ProductId = line.ProductId,
                    BatchId = batch.Id,
                    ReceiptId = receipt.Id,
                    Quantity = -taken,
                    UnitCost = batch.UnitCost,
                    Kind = "Sale",
                    Actor = actor,
                    Time = receipt.IssuedUnix
                });
                remaining -= taken;
                if (remaining == 0)
                    break;
            }
            if (remaining > 0)
                db.StockMovements.Add(new()
                {
                    Source = $"receipt:{receipt.Id}:{line.LineId}:loose",
                    ProductId = line.ProductId,
                    ReceiptId = receipt.Id,
                    Quantity = -remaining,
                    Kind = "Sale",
                    Actor = actor,
                    Time = receipt.IssuedUnix
                });
        }
    }

    public static void Command(string id)
    {
        if (!Guid.TryParse(id, out _))
            throw new RuleException("A stable command UUID is required.");
    }
    public static void Quantity(decimal value)
    {
        if (value < 0 || value > 100000000 || decimal.Round(value, 3) != value)
            throw new RuleException("Quantity must be non-negative with at most three decimal places.");
    }
    public static void Text(string? value, int min, int max)
    {
        if (value == null || value.Trim().Length < min || value.Length > max)
            throw new RuleException($"Text must contain {min} to {max} characters.");
    }
    public static long Money(decimal value)
    {
        if (value < 0 || value > 100000000 || decimal.Round(value, 2) != value)
            throw new RuleException("Enter a non-negative amount with at most two decimal places.");
        return Calculations.Cents(value);
    }
    public static void Date(string value)
    {
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", out _))
            throw new RuleException("Enter a valid date.");
    }
}
