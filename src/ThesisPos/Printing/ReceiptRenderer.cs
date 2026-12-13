using System.Globalization;
using System.Net;
using ThesisPos.Domain;
using ThesisPos.Web;
using static ThesisPos.Web.UiText;
using QRCoder;

namespace ThesisPos.Printing;

public sealed record ReceiptRow(string Left = "", string? Right = null, string Style = "body");

public sealed class ReceiptRenderer
{
    public static string Money(long cents) => Number(cents / 100m, "0.00");
    private static string Number(decimal value, string format = "0.####") => value.ToString(format, CultureInfo.InvariantCulture);
    public static string QrText(Receipt r) => r.CitizenPayload + "|" + r.CitizenSignature;
    public static byte[] QrPng(Receipt r, int pixels = 4)
    { using var data = QRCodeGenerator.GenerateQrCode(QrText(r), QRCodeGenerator.ECCLevel.M); using var code = new PngByteQRCode(data); return code.GetGraphic(pixels); }

    // Shared rows keep HTML delivery and physical output in the same order.
    public static List<ReceiptRow> Layout(ReceiptSnapshot s, bool copy, bool offline)
    {
        var rows = new List<ReceiptRow>();
        void Add(string left, string? right = null, string style = "body")
        { if (!string.IsNullOrWhiteSpace(left) || !string.IsNullOrWhiteSpace(right)) rows.Add(new(left, right, style)); }
        void Gap() => rows.Add(new(Style: "space"));
        Add(Content(s.Merchant.LegalName), style: "header");
        if (s.Merchant.TradeName != s.Merchant.LegalName) Add(Content(s.Merchant.TradeName), style: "center");
        Add(T("receiptBranch") + " " + s.Merchant.BranchId, style: "center");
        Add(Content(s.Merchant.Address), style: "center");
        if (s.Merchant.BranchAddress != s.Merchant.Address) Add(Content(s.Merchant.BranchAddress), style: "center");
        Add(T("receiptFiscalNumber"), s.Merchant.Nui);
        if (s.Merchant.VatRegistered) Add(T("receiptVatNumber"), Content(s.Merchant.VatNumber));
        Gap();
        Add(T(s.Environment == "Simulation" ? "SIMULIM — JO KUPON FISKAL" : "TEST — JO PËR SHITJE REALE"), style: "notice");
        Add(T(copy ? "KOPJE E KUPONIT" : "ORIGJINAL / ORIGINAL"), style: "notice");
        Add(T(s.Type == 1 ? "SHITJE / PRODAJA" : s.Type == 2 ? "ANULIM / STORNO" : "KTHIM MALLI / POVRAĆAJ"), style: "center");
        if (offline) Add(T("OFFLINE"), style: "notice");
        Gap();
        Add(s.OperatorId.ToString("D4", CultureInfo.InvariantCulture), T("receiptOperator"));
        Add("", Content(s.OperatorName));
        Gap();
        if (s.Original is { } original)
        {
            Add(T("Original receipt"), original.CouponId.ToString(CultureInfo.InvariantCulture));
            Add(original.LocalTime, style: "small");
            Add("NUIKF: " + original.VerificationNo, style: "small");
            if (s.Type == 3)
            {
                foreach (var item in original.Lines)
                {
                    Add(Content(item.Name), Money(item.GrossCents), "small");
                    Add($"{Number(item.Quantity)} {item.Unit} × {Number(item.UnitPrice, "0.00##")}", style: "small");
                }
                Add(T("Original total"), Money(original.GrossCents));
            }
            Add(T(s.Type == 3 ? "Returned items" : "Cancelled items"));
            Gap();
        }
        foreach (var item in s.Lines)
        {
            Add(Content(item.Name), Money(item.GrossCents) + " " + item.TaxCode);
            Add($"{Number(item.Quantity)} {item.Unit} × {Number(item.UnitPrice, "0.00##")}");
            if (item.DiscountPercent != 0) Add(T("Discount/surcharge"), Number(item.DiscountPercent) + "%", "small");
        }
        Gap();
        if (s.DiscountCents != 0 || s.SubtotalDiscountPercent != 0)
        {
            Add(T("Subtotal"), Money(s.Lines.Sum(x => x.BeforeCents)));
            if (s.SubtotalDiscountPercent != 0) Add(T("Subtotal adjustment"), Number(s.SubtotalDiscountPercent) + "%");
            Add(T("Discount/surcharge"), Money(-s.DiscountCents));
        }
        Add(T("receiptTotal"), Money(s.GrossCents), "total");
        Gap();
        foreach (var payment in s.Payments)
        {
            Add(T(payment.Method == "Cash" ? "receiptCash" : payment.Method), Number(payment.Applied, "0.00"));
            if (payment.Tendered != payment.Applied)
            {
                Add(T("tendered"), Number(payment.Tendered, "0.00"));
                Add(T("change"), Number(payment.Tendered - payment.Applied, "0.00"));
            }
        }
        foreach (var tax in s.Taxes)
        {
            Add($"{T("VAT")} {tax.Code} {Number(tax.Rate)}%", Money(tax.TaxCents));
            if (s.Taxes.Count > 1) Add(T("Baza") + " " + tax.Code, Money(tax.NetCents), "small");
        }
        if (s.Taxes.Count > 1) Add(T("VAT"), Money(s.TaxCents));
        Add(T("receiptNet"), Money(s.NetCents));
        if (s.Type == 3 && s.Original is { } origin) Add(T("Remaining total"), Money(origin.RemainingGrossCents));
        Gap();
        Add(s.CouponId.ToString("D8", CultureInfo.InvariantCulture), T("receiptItems") + " " + s.Lines.Count);
        if (DateTimeOffset.TryParse(s.LocalTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            Add(local.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture), local.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        else Add(s.LocalTime);
        Add("SEF", s.Merchant.RegisterIdentifier);
        Add("POS", s.Merchant.PosId);
        if (s.ReferenceId != null) Add(T("Reference"), s.ReferenceId.Value.ToString(CultureInfo.InvariantCulture));
        if (s.Reason != "") Add(T("reason") + ": " + s.Reason);
        if (s.OrderId != null) Add(T("Order") + ": " + s.OrderId + " " + T(s.Timing));
        if (s.PaperSerial != null) Add(T("Paper book") + ": " + s.PaperSerial + " " + DateTimeOffset.FromUnixTimeSeconds(s.PaperIssuedUnix!.Value).ToString("O"));
        Gap();
        Add(T("Application") + ": " + s.Merchant.ApplicationId, style: "small");
        Add(T("Developer") + ": " + Content(s.Merchant.DeveloperName) + " " + s.Merchant.DeveloperNui, style: "small");
        Add(T("maintenance") + ": " + Content(s.Merchant.MaintainerName) + " " + s.Merchant.MaintainerId, style: "small");
        Add(s.Merchant.SupportContact, style: "small");
        Add("ThesisPOS " + s.BuildVersion, style: "small");
        Gap();
        Add(T("Receipt") + " " + s.CouponId + " / " + T("Daily") + " " + s.DailyNumber, style: "center");
        Add("NUIKF: " + s.VerificationNo, style: "center");
        Add(T("e – kupon"), style: "center");
        return rows;
    }

    public static List<string> TextLines(ReceiptSnapshot s, bool copy, bool offline) =>
        Layout(s, copy, offline).Where(x => x.Style != "space").Select(x => x.Right == null ? x.Left : x.Left + "  " + x.Right).ToList();

    public string Html(Receipt r, bool copy, bool offline)
    {
        var s = Json.Read<ReceiptSnapshot>(r.Snapshot);
        var qr = QrPng(r);
        // PNG IHDR width, at the printer's eight dots per millimetre; keep modules crisp.
        var qrMillimetres = Number(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(qr.AsSpan(16, 4)) / 8m);
        var body = string.Concat(Layout(s, copy, offline).Select(row =>
            "<div class=\"" + "row " + row.Style + (row.Right == null ? "" : " pair") + "\"><span>" + WebUtility.HtmlEncode(row.Left) + "</span>" +
            (row.Right == null ? "" : "<span class=\"amount\">" + WebUtility.HtmlEncode(row.Right) + "</span>") + "</div>"));
        return "<!doctype html><html lang=\"" + UiText.Language + "\"><meta charset=\"utf-8\"><title>ThesisPOS — " + WebUtility.HtmlEncode(r.VerificationNo) + "</title>" +
            "<style>@page{size:80mm auto;margin:3mm}*{box-sizing:border-box}body{margin:12px auto;width:72mm;color:#000;background:#fff;font:11px/1.18 Consolas,'Courier New',monospace}.row{padding:1px 0;overflow-wrap:anywhere;white-space:pre-wrap}.pair{display:flex;justify-content:space-between;gap:8px;align-items:flex-start}.pair>span:first-child{min-width:0;flex:1}.amount{text-align:right;max-width:54%;flex-shrink:0}.center,.header,.notice{text-align:center}.header,.notice{font-weight:bold}.header{font-size:12px}.notice,.small{font-size:9px}.total{font-size:15px;font-weight:bold;padding:5px 0}.space{height:10px}img{display:block;max-width:68mm;height:auto;image-rendering:pixelated;margin:3mm auto}footer{font-size:9px;text-align:center;margin-top:3mm}@media print{body{margin:0;width:72mm}}</style><body>" + body +
            "<img alt=\"QR\" style=\"width:" + qrMillimetres + "mm\" src=\"data:image/png;base64," + Convert.ToBase64String(qr) + "\"><footer>" + WebUtility.HtmlEncode(T(s.Environment)) + " — " + WebUtility.HtmlEncode(T("Jo për shitje reale.")) + "</footer></body></html>";
    }
}

