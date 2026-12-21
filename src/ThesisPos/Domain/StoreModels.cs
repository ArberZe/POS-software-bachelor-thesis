namespace ThesisPos.Domain;

public sealed class Supplier
{
    public int Id
    {
        get; set;
    }
    public string Name { get; set; } = "";
    public string BusinessNumber { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Address { get; set; } = "";
}

public sealed class PurchaseInvoice
{
    public string Id { get; set; } = "";
    public int? SupplierId
    {
        get; set;
    }
    public string Number { get; set; } = "";
    public string NumberKey { get; set; } = "";
    public string IssueDate { get; set; } = "";
    public string DueDate { get; set; } = "";
    public string Status { get; set; } = "Draft";
    public int Revision
    {
        get; set;
    }
    public long CreatedUnix
    {
        get; set;
    }
    public long? ConfirmedUnix
    {
        get; set;
    }
    public string ConfirmedBy { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string Notes { get; set; } = "";
    public long DeclaredTotalCents
    {
        get; set;
    }
    public long TotalCents
    {
        get; set;
    }
    public string LinesJson { get; set; } = "[]";
    public string FileName { get; set; } = "";
    public string MediaType { get; set; } = "";
    public string FileHash { get; set; } = "";
    public byte[]? Document
    {
        get; set;
    }
    public string ExtractedText { get; set; } = "";
}

public sealed record PurchaseLine(int ProductId, string Description, decimal Quantity,
    decimal ReceivedQuantity, decimal UnitsPerPack, decimal BuyPrice, decimal DiscountPercent,
    decimal TaxRate, string Batch, string ExpiryDate);
public sealed record PurchaseDraft(string Id, int Revision, int? SupplierId, string Number,
    string IssueDate, string DueDate, decimal DeclaredTotal, string Notes, List<PurchaseLine> Lines);
public sealed record RevisionRequest(int Revision, string Reason = "", bool Reviewed = false);

public sealed class SupplierPayment
{
    public string Id { get; set; } = "";
    public string InvoiceId { get; set; } = "";
    public long AmountCents
    {
        get; set;
    }
    public string Method { get; set; } = "";
    public string Note { get; set; } = "";
    public string Actor { get; set; } = "";
    public long Time
    {
        get; set;
    }
}
public sealed record PaymentRequest(string CommandId, decimal Amount, string Method, string Note);

public sealed class InventoryItem
{
    public int ProductId
    {
        get; set;
    }
    public decimal LowStockLevel
    {
        get; set;
    }
}
public sealed class StockBatch
{
    public long Id
    {
        get; set;
    }
    public int ProductId
    {
        get; set;
    }
    public string InvoiceId { get; set; } = "";
    public string Label { get; set; } = "";
    public string ExpiryDate { get; set; } = "";
    public decimal Remaining
    {
        get; set;
    }
    public decimal UnitCost
    {
        get; set;
    }
}
public sealed class StockMovement
{
    public long Id
    {
        get; set;
    }
    public string Source { get; set; } = "";
    public int ProductId
    {
        get; set;
    }
    public long? BatchId
    {
        get; set;
    }
    public long? ReceiptId
    {
        get; set;
    }
    public string? InvoiceId
    {
        get; set;
    }
    public decimal Quantity
    {
        get; set;
    }
    public decimal UnitCost
    {
        get; set;
    }
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Actor { get; set; } = "";
    public long Time
    {
        get; set;
    }
}
public sealed record StockCountRequest(string CommandId, int ProductId, long? BatchId,
    decimal ExpectedQuantity, decimal CountedQuantity, string Reason);
public sealed record StockLevelRequest(int ProductId, decimal LowStockLevel);

public sealed class CashShift
{
    public string Id { get; set; } = "";
    public int OperatorId
    {
        get; set;
    }
    public long OpenedUnix
    {
        get; set;
    }
    public long? ClosedUnix
    {
        get; set;
    }
    public long OpeningCents
    {
        get; set;
    }
    public long? ExpectedCents
    {
        get; set;
    }
    public long? CountedCents
    {
        get; set;
    }
    public string Note { get; set; } = "";
}
public sealed class CashEntry
{
    public string Id { get; set; } = "";
    public string ShiftId { get; set; } = "";
    public long? ReceiptId
    {
        get; set;
    }
    public long AmountCents
    {
        get; set;
    }
    public string Kind { get; set; } = "";
    public string Note { get; set; } = "";
    public long Time
    {
        get; set;
    }
}
public sealed record OpenShiftRequest(string CommandId, decimal OpeningCash);
public sealed record CloseShiftRequest(decimal CountedCash, string Note, long? ExpectedCents = null);
public sealed record CashEntryRequest(string CommandId, decimal Amount, string Kind, string Note);
