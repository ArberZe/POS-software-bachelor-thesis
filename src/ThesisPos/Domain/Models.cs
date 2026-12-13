using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace ThesisPos.Domain;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, Options) ?? throw new InvalidOperationException("Invalid stored data.");
}
public sealed record MerchantConfig
{
    public string LegalName { get; init; } = "";
    public string TradeName { get; init; } = "";
    public string Nui { get; init; } = "";
    public bool VatRegistered { get; init; }
    public string VatNumber { get; init; } = "";
    public string Address { get; init; } = "";
    public string BranchAddress { get; init; } = "";
    public string BranchId { get; init; } = "";
    public string PosId { get; init; } = "";
    public string ApplicationId { get; init; } = "";
    public string DeveloperName { get; init; } = "";
    public string DeveloperNui { get; init; } = "";
    public string MaintainerName { get; init; } = "";
    public string MaintainerId { get; init; } = "";
    public string SupportContact { get; init; } = "";
    public string PrinterName { get; init; } = "";
    public string SignatureFormat { get; init; } = "P1363";
    public string RegisterIdentifier => $"{BranchId}-{Nui}-{PosId}";
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(LegalName) || string.IsNullOrWhiteSpace(Address) || string.IsNullOrWhiteSpace(BranchAddress)) throw new RuleException("Plotësoni emrin dhe adresat / Unesite naziv i adrese.");
        foreach (var value in new[] { Nui, BranchId, PosId, ApplicationId })
            if (!ulong.TryParse(value, out var id) || id == 0 || value.Any(c => c < '0' || c > '9')) throw new RuleException("NUI, njësia, POS dhe aplikacioni duhet të jenë numra pozitivë.");
        if (VatRegistered && string.IsNullOrWhiteSpace(VatNumber)) throw new RuleException("Mungon numri i TVSH-së / Nedostaje PDV broj.");
        if (SignatureFormat is not ("P1363" or "DER")) throw new RuleException("Invalid signature format.");
        if (new[] { LegalName, TradeName, Address, BranchAddress, DeveloperName, MaintainerName, SupportContact }.Any(x => x.Length > 300)) throw new RuleException("Text is too long.");
    }
}
public sealed class RuleException(string message) : Exception(message);
public sealed class Product
{
    public int Id { get; set; }
    [MaxLength(80)] public string Barcode { get; set; } = "";
    [MaxLength(240)] public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public string Unit { get; set; } = "CP";
    public string Category { get; set; } = "TT";
    public string TaxCode { get; set; } = "E";
    public bool Active { get; set; } = true;
}
public sealed class Operator
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "Cashier";
    public string PasswordHash { get; set; } = "";
    public string? PinHash { get; set; }
    public bool Active { get; set; } = true;
    public int FailedLogins { get; set; }
    public long LockedUntil { get; set; }
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
}
public sealed class Setting
{
    public string Id { get; set; } = "";
    public string Value { get; set; } = "";
}
public sealed class Receipt
{
    public long Id { get; set; }
    public string CommandId { get; set; } = "";
    public string CommandHash { get; set; } = "";
    public string VerificationNo { get; set; } = "";
    public long IssuedUnix { get; set; }
    public string LocalDate { get; set; } = "";
    public long DailyNumber { get; set; }
    public int OperatorId { get; set; }
    public int Type { get; set; }
    public long? ReferenceId { get; set; }
    public long GrossCents { get; set; }
    public long TaxCents { get; set; }
    public string Snapshot { get; set; } = "";
    public string PosPayload { get; set; } = "";
    public string PosSignature { get; set; } = "";
    public string CitizenPayload { get; set; } = "";
    public string CitizenSignature { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string SnapshotMac { get; set; } = "";
    public string? PaperSerial { get; set; }
    public string? OrderId { get; set; }
}
public sealed class Delivery
{
    public long ReceiptId { get; set; }
    public string State { get; set; } = "Pending";
    public int Attempts { get; set; }
    public long NextAttemptUnix { get; set; }
    public string Response { get; set; } = "";
    public string TransactionNo { get; set; } = "";
    public long LastAttemptUnix { get; set; }
    public bool? OriginalOffline { get; set; }
    public string PrintState { get; set; } = "NotPrinted";
    public int PrintAttempts { get; set; }
}
public sealed class AuditEntry
{
    public long Id { get; set; }
    public long Time { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public string PreviousHash { get; set; } = "";
    public string Hash { get; set; } = "";
}
public sealed class OrderRecord
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "Advance";
    public string Description { get; set; } = "";
    public long ContractCents { get; set; }
    public string TaxCode { get; set; } = "A";
    public string CreatedConfig { get; set; } = "";
}
public sealed class Collection
{
    public long Id { get; set; }
    public string CommandId { get; set; } = "";
    public string OrderId { get; set; } = "";
    public long AmountCents { get; set; }
    public long Time { get; set; }
    public string Payment { get; set; } = "";
    public int OperatorId { get; set; }
}
public sealed record DraftLine(int ProductId, decimal Quantity, decimal DiscountPercent = 0);
public sealed record Tender(string Method, decimal Tendered, decimal Applied);
public sealed record CheckoutCommand(string CommandId, List<DraftLine> Lines, List<Tender> Payments,
    decimal SubtotalDiscountPercent = 0, bool Offline = false, string? PaperSerial = null,
    long? PaperIssuedUnix = null, string? OrderId = null, decimal? OrderAmount = null);
public sealed record CorrectionCommand(string CommandId, long OriginalId, int Type, string Reason,
    Dictionary<int, decimal> Quantities, string RefundMethod = "Cash", bool Offline = false);
public sealed record FiscalLine(int LineId, int ProductId, string Name, string Unit, string Category, string TaxCode,
    decimal Rate, decimal UnitPrice, decimal Quantity, decimal DiscountPercent, long BeforeCents, long GrossCents, long TaxCents);
public sealed record TaxTotal(string Code, decimal Rate, long GrossCents, long NetCents, long TaxCents);
public sealed record OriginalReceiptInfo(long CouponId, string VerificationNo, string LocalTime, List<FiscalLine> Lines, long GrossCents, long RemainingGrossCents);
public sealed record ReceiptSnapshot(int SchemaVersion, string BuildVersion, string Environment,
    MerchantConfig Merchant, long CouponId, string VerificationNo, long DailyNumber, long IssuedUnix,
    string LocalDate, string LocalTime, int Type, long? ReferenceId, string Reason, int OperatorId,
    string OperatorName, List<FiscalLine> Lines, List<Tender> Payments, List<TaxTotal> Taxes,
    long GrossCents, long NetCents, long TaxCents, long DiscountCents, decimal SubtotalDiscountPercent,
    bool Offline, string? PaperSerial, long? PaperIssuedUnix, string? OrderId, string Timing,
    string CodesVersion = "1045a55e2bab7d2a1f702305f8e6c90c59d6f51608004f23adc6c9f46d7ed35d", OriginalReceiptInfo? Original = null);
