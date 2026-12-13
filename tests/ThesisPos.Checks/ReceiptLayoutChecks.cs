using System.Globalization;
using System.Drawing;
using System.Drawing.Imaging;
using ThesisPos.Domain;
using ThesisPos.Printing;

[System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
static class ReceiptLayoutChecks
{
    public static void Run(Receipt receipt, Action<string, bool> check)
    {
        var snapshot = Json.Read<ReceiptSnapshot>(receipt.Snapshot);
        var culture = CultureInfo.CurrentUICulture;
        var numberCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sq");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var rows = ReceiptRenderer.Layout(snapshot, false, false);
            check("Receipt total and line amounts use separate aligned columns", rows.Single(x => x.Style == "total").Right == "1.00" && rows.Any(x => x.Right == "1.00 E"));
            check("Receipt preserves simulation and copy/offline markings", rows.Any(x => x.Left.Contains("SIMULIM")) && ReceiptRenderer.Layout(snapshot, true, true).Any(x => x.Left.Contains("KOPJE")) && ReceiptRenderer.Layout(snapshot, true, true).Any(x => x.Left == "OFFLINE"));
            check("Receipt quantities and prices remain culture invariant", rows.Any(x => x.Left == "1 CP × 1.00"));
            check("Albanian receipt headings retain accented letters", rows.Single(x => x.Style == "total").Left == "TOTALI NË EURO" && rows.Any(x => x.Left == "PARA TË GATSHME"));
            var output = "artifacts/evidence/receipt-layout";
            Directory.CreateDirectory(output);
            using var bitmap = WindowsPrinter.RenderBitmap(receipt, false, false);
            bitmap.Save(Path.Combine(output, "receipt-preview.png"), ImageFormat.Png);
            File.WriteAllText(Path.Combine(output, "receipt-preview.html"), new ReceiptRenderer().Html(receipt, false, false));
            check("Printed receipt bitmap fits 576 dots and its QR decodes", bitmap.Width == 576 && Decode(bitmap) == ReceiptRenderer.QrText(receipt));
            var longReceipt = Json.Read<Receipt>(Json.Write(receipt));
            longReceipt.Snapshot = Json.Write(snapshot with
            {
                Merchant = snapshot.Merchant with { LegalName = new string('W', 120) + " ë ç č ć š ž đ", Address = "<script>alert('test')</script>" },
                Lines = snapshot.Lines.Select(x => x with { Name = string.Concat(Enumerable.Repeat("Artikull i gjatë ë ç č ć š ž đ ", 8)) }).ToList(),
                OperatorName = new string('W', 100)
            });
            using var longBitmap = WindowsPrinter.RenderBitmap(longReceipt, true, true);
            longBitmap.Save(Path.Combine(output, "receipt-long-text.png"), ImageFormat.Png);
            check("Long receipt text grows vertically without losing QR", longBitmap.Height > bitmap.Height && Decode(longBitmap) == ReceiptRenderer.QrText(receipt));
            var html = new ReceiptRenderer().Html(longReceipt, true, true);
            check("Receipt HTML escapes merchant content", !html.Contains("<script>") && html.Contains("&lt;script&gt;"));
            var bilingual = snapshot with { Lines = snapshot.Lines.Select(x => x with { Name = "Bukë / Hleb" }).ToList() };
            var saved = Json.Write(bilingual);
            var albanian = ReceiptRenderer.TextLines(bilingual, false, false);
            check("Albanian receipt shows only the Albanian product name", albanian.Any(x => x.StartsWith("Bukë  ")) && albanian.All(x => !x.Contains("Hleb")));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("sr");
            check("Receipt layout supports Serbian labels", ReceiptRenderer.Layout(snapshot, false, false).Single(x => x.Style == "total").Left == "UKUPNO U EUR");
            var serbian = ReceiptRenderer.TextLines(bilingual, false, false);
            check("Serbian receipt translates demo content and removes Albanian names", serbian.Any(x => x.StartsWith("Hleb  ")) && serbian.All(x => !x.Contains("Bukë") && !x.Contains("BIZNES DEMONSTRUES") && !x.Contains("Administratori")));
            check("Language rendering preserves stored receipt data and custom names", Json.Write(bilingual) == saved && ThesisPos.Web.UiText.Content("AC/DC Market / 24h") == "AC/DC Market / 24h");
        }
        finally { CultureInfo.CurrentUICulture = culture; CultureInfo.CurrentCulture = numberCulture; }
    }

    private static string? Decode(Bitmap bitmap)
    {
        var rgb = new byte[bitmap.Width * bitmap.Height * 3]; var offset = 0;
        for (var y = 0; y < bitmap.Height; y++) for (var x = 0; x < bitmap.Width; x++)
        { var p = bitmap.GetPixel(x, y); rgb[offset++] = p.R; rgb[offset++] = p.G; rgb[offset++] = p.B; }
        return new ZXing.BarcodeReaderGeneric().Decode(new ZXing.RGBLuminanceSource(rgb, bitmap.Width, bitmap.Height, ZXing.RGBLuminanceSource.BitmapFormat.RGB24))?.Text;
    }
}
