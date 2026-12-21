using System.Globalization;
using System.Text;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using static ThesisPos.Web.UiText;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace ThesisPos.Reports;

public sealed record ReportRow(long Id, string Date, string Operator, int Type, string Nui, string Verification, long? Reference, long Gross, long Net, long Tax, string Delivery, string Transaction);
public sealed class ReportService(IDbContextFactory<FiscalDb> factory)
{
    public async Task<object> Summary(string? from, string? to, int? operatorId)
    {
        var (records, deliveries) = await Load(from, to, operatorId, false);
        long Sign(Receipt r) => r.Type == 1 ? 1 : -1;
        var rows = records.Select(r => { var s = Json.Read<ReceiptSnapshot>(r.Snapshot); var d = deliveries[r.Id]; return new ReportRow(r.Id, s.LocalTime, s.OperatorName, r.Type, s.Merchant.Nui, r.VerificationNo, r.ReferenceId, Sign(r) * r.GrossCents, Sign(r) * (r.GrossCents - r.TaxCents), Sign(r) * r.TaxCents, d.State, d.TransactionNo); }).ToList();
        var snapshots = records.Select(r => (sign: Sign(r), s: Json.Read<ReceiptSnapshot>(r.Snapshot))).ToList();
        return new { rows, count = rows.Count, grossCents = rows.Sum(x => x.Gross), taxCents = rows.Sum(x => x.Tax), netCents = rows.Sum(x => x.Net), taxes = snapshots.SelectMany(x => x.s.Taxes.Select(t => new { t.Code, gross = x.sign * t.GrossCents, net = x.sign * t.NetCents, tax = x.sign * t.TaxCents })).GroupBy(x => x.Code).Select(g => new { code = g.Key, grossCents = g.Sum(x => x.gross), netCents = g.Sum(x => x.net), taxCents = g.Sum(x => x.tax) }), tenders = snapshots.SelectMany(x => x.s.Payments.Select(p => new { p.Method, applied = x.sign * Calculations.Cents(p.Applied) })).GroupBy(x => x.Method).Select(g => new { method = g.Key, cents = g.Sum(x => x.applied) }) };
    }
    public async Task<(List<Receipt>, Dictionary<long,Delivery>)> Load(string? from, string? to, int? op, bool unsent)
    {
        foreach (var date in new[] { from, to }) if (!string.IsNullOrWhiteSpace(date) && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new RuleException("Invalid date filter.");
        await using var db = await factory.CreateDbContextAsync(); var q = db.Receipts.AsNoTracking();
        if (!string.IsNullOrEmpty(from)) q = q.Where(x => x.LocalDate.CompareTo(from) >= 0);
        if (!string.IsNullOrEmpty(to)) q = q.Where(x => x.LocalDate.CompareTo(to) <= 0);
        if (op != null) q = q.Where(x => x.OperatorId == op);
        if (unsent) q = q.Where(x => db.Deliveries.Any(d => d.ReceiptId == x.Id && d.State != "Accepted" && d.State != "Simulated"));
        var records = await q.OrderBy(x => x.Id).ToListAsync(); var ids = records.Select(x => x.Id).ToList();
        return (records, await db.Deliveries.Where(x => ids.Contains(x.ReceiptId)).AsNoTracking().ToDictionaryAsync(x => x.ReceiptId));
    }
    public async Task<byte[]> Csv(string? from, string? to, int? op, bool unsent)
    {
        var (records, deliveries) = await Load(from, to, op, unsent);
        var rows = new List<string> { "CouponId,NUIKF,Date,Operator,NUI,Branch,POS,Type,ReferenceNo,GrossEUR,NetEUR,VATEUR,Delivery,TransactionNo,PosPayload,PosSignature" };
        foreach (var r in records)
        {
            var s = Json.Read<ReceiptSnapshot>(r.Snapshot); var d = deliveries[r.Id]; var sign = r.Type == 1 ? 1 : -1;
            rows.Add(string.Join(",", new[] { r.Id.ToString(), r.VerificationNo, s.LocalTime, s.OperatorName, s.Merchant.Nui, s.Merchant.BranchId, s.Merchant.PosId, r.Type.ToString(), r.ReferenceId?.ToString() ?? "", (sign * r.GrossCents / 100m).ToString("0.00", CultureInfo.InvariantCulture), (sign * (r.GrossCents - r.TaxCents) / 100m).ToString("0.00", CultureInfo.InvariantCulture), (sign * r.TaxCents / 100m).ToString("0.00", CultureInfo.InvariantCulture), d.State, d.TransactionNo, r.PosPayload, r.PosSignature }.Select(CsvCell)));
        }
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(string.Join("\r\n", rows))).ToArray();
    }
    public static string CsvCell(string value) { if (value.Length > 0 && "=+-@\t\r\n".Contains(value[0])) value = "'" + value; return "\"" + value.Replace("\"", "\"\"") + "\""; }
    public async Task<byte[]> Pdf(string? from, string? to, int? op, bool unsent)
    {
        var (records, deliveries) = await Load(from, to, op, unsent);
        var lines = new List<string> { "ThesisPOS — " + T("Nonfiscal report"), T("TEST / SIMULATION") + " — " + T("candidate") + " 0.1.0", $"{T("Period")}: {from ?? "*"} — {to ?? "*"}; {T("Operator")}: {op?.ToString() ?? "*"}", "" };
        foreach (var r in records) { var s = Json.Read<ReceiptSnapshot>(r.Snapshot); var sign = r.Type == 1 ? 1 : -1; lines.Add($"#{r.Id} | {s.LocalTime} | {r.VerificationNo}"); lines.Add($"{Content(s.Merchant.LegalName)} | NUI {s.Merchant.Nui} | {Content(s.OperatorName)}"); lines.Add($"{T(r.Type == 1 ? "saleType" : r.Type == 2 ? "cancelType" : "returnType")} | {T("Reference")} {r.ReferenceId} | EUR {sign * r.GrossCents / 100m:0.00} | {T("VAT")} {sign * r.TaxCents / 100m:0.00}"); lines.Add($"ATK {T(deliveries[r.Id].State)} | {T("TransactionNo")} {deliveries[r.Id].TransactionNo}"); if (unsent) { lines.Add("SNAPSHOT: " + r.Snapshot); lines.Add("POS PAYLOAD: " + r.PosPayload); lines.Add("POS SIGNATURE: " + r.PosSignature); } lines.Add(""); }
        var snapshots = records.Select(r => (sign: r.Type == 1 ? 1L : -1L, s: Json.Read<ReceiptSnapshot>(r.Snapshot))).ToList();
        lines.Add($"{T("total")}: {records.Count} {T("receipts")}; EUR {snapshots.Sum(x => x.sign * x.s.GrossCents)/100m:0.00}");
        lines.Add($"{T("Net")} EUR {snapshots.Sum(x => x.sign * x.s.NetCents)/100m:0.00}; {T("VAT")} EUR {snapshots.Sum(x => x.sign * x.s.TaxCents)/100m:0.00}");
        foreach (var group in snapshots.SelectMany(x => x.s.Taxes.Select(t => new { t.Code, net = x.sign*t.NetCents, tax = x.sign*t.TaxCents })).GroupBy(x => x.Code)) lines.Add($"{group.Key}: {T("Baza")} {group.Sum(x => x.net)/100m:0.00}; {T("VAT")} {group.Sum(x => x.tax)/100m:0.00}");
        foreach (var group in snapshots.SelectMany(x => x.s.Payments.Select(p => new { p.Method, amount=x.sign*Calculations.Cents(p.Applied) })).GroupBy(x => x.Method)) lines.Add($"{T(group.Key)}: EUR {group.Sum(x => x.amount)/100m:0.00}");
        return PdfDocumentWriter.Create(lines);
    }
}
public sealed class WindowsFontResolver : IFontResolver
{
    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? "ArialBold" : "Arial");
    public byte[] GetFont(string faceName) => File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), faceName == "ArialBold" ? "arialbd.ttf" : "arial.ttf"));
}
public static class PdfDocumentWriter
{
    public static byte[] Create(IEnumerable<string> source)
    {
        using var doc = new PdfDocument(); doc.Info.Title = "ThesisPOS";
        XGraphics? graphics = null; double y = 0; var font = new XFont("Arial", 10, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        try
        {
            foreach (var line in source.SelectMany(s => Wrap(s, font)))
            {
                if (graphics == null || y > 780) { graphics?.Dispose(); var page = doc.AddPage(); page.Size = PdfSharp.PageSize.A4; graphics = XGraphics.FromPdfPage(page); y = 35; }
                graphics.DrawString(line, font, XBrushes.Black, new XPoint(32, y)); y += 15;
            }
        }
        finally { graphics?.Dispose(); }
        using var stream = new MemoryStream(); doc.Save(stream, false); return stream.ToArray();
    }
    private static IEnumerable<string> Wrap(string s, XFont font)
    {
        using var measure = XGraphics.CreateMeasureContext(new XSize(595,842), XGraphicsUnit.Point, XPageDirection.Downwards);
        if (s.Length == 0) yield return " ";
        var start = 0;
        while (start < s.Length) { var length = Math.Min(95,s.Length-start); while (length > 1 && measure.MeasureString(s.Substring(start,length),font).Width > 530) length--; yield return s.Substring(start,length); start += length; }
    }
}
