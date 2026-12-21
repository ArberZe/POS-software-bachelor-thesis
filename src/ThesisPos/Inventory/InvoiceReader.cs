using SkiaSharp;
using Tesseract;
using ThesisPos.Domain;
using UglyToad.PdfPig;

namespace ThesisPos.Inventory;

// Coordinates are retained so table columns are not confused with reading order.
public sealed record InvoiceWord(string Text, double Left, double Top, double Right, double Bottom, float Confidence = 100)
{
    public double Center => (Left + Right) / 2;
    public double Middle => (Top + Bottom) / 2;
    public double Height => Bottom - Top;
}
public sealed record InvoiceRow(List<InvoiceWord> Words)
{
    public string Text => string.Join(" ", Words.Select(w => w.Text));
}
public sealed record InvoiceReadResult(List<List<InvoiceRow>> Pages, float Confidence, bool UsedOcr)
{
    public string Text => string.Join("\n\n", Pages.Select(rows => string.Join("\n", rows.Select(row => row.Text))));
}

public static class InvoiceReader
{
    public static InvoiceReadResult Read(byte[] bytes, string mediaType, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Invoice scanning requires Windows.");
        var pages = new List<List<InvoiceRow>>();
        var confidences = new List<float>();
        TesseractEngine? engine = null;
        List<InvoiceWord> Recognize(SKBitmap bitmap, SKEncodedOrigin orientation = SKEncodedOrigin.TopLeft)
        {
            token.ThrowIfCancellationRequested();
            engine ??= new TesseractEngine(Path.Combine(AppContext.BaseDirectory, "Inventory", "tessdata"), "sqi+eng", EngineMode.LstmOnly);
            engine.SetVariable("user_defined_dpi", "300");
            engine.SetVariable("preserve_interword_spaces", "1");
            using var prepared = Prepare(bitmap, orientation);
            using var gray = prepared.ConvertRGBToGray();
            using var straight = gray.Deskew();
            var best = RecognizeWords(engine, straight, PageSegMode.Auto, token);
            // Narrow cash receipts often lose their item rows in automatic page segmentation.
            var receipt = System.Text.RegularExpressions.Regex.IsMatch(InvoiceParser.Fold(string.Join(" ", best.Select(w => w.Text))),
                @"kupon|fiskal|kusur|para\s+te\s+gatshme");
            if (receipt || Quality(best) < 80 || best.Count < 20)
            {
                var column = RecognizeWords(engine, straight, PageSegMode.SingleColumn, token);
                if (Score(column) > Score(best)) best = column;
            }
            // A second segmentation handles sparse invoices and widely spaced table cells.
            // Keep one whole result, rather than merging passes and duplicating articles.
            if ((Quality(best) < 80 || best.Count < 20) && straight.Width > 100 && straight.Height > 100)
            {
                using var threshold = straight.BinarizeSauvola(25, 0.35f, true);
                var alternative = RecognizeWords(engine, threshold, PageSegMode.SparseText, token);
                if (Score(alternative) > Score(best)) best = alternative;
            }
            confidences.Add(Quality(best));
            return best;
        }
        try
        {
            if (mediaType == "application/pdf")
            {
                PdfDocument? document = null;
                try { document = PdfDocument.Open(bytes); }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { /* Image-only/damaged text layers use OCR. */ }
                using (document)
                {
                    var count = document?.NumberOfPages ?? PDFtoImage.Conversion.GetPageCount(bytes);
                    if (count is < 1 or > 12)
                        throw new RuleException("Split invoices longer than 12 pages before importing.");
                    for (var index = 0; index < count; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        List<InvoiceWord> words = [];
                        if (document != null)
                        {
                            try
                            {
                                var page = document.GetPage(index + 1);
                                words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text))
                                    .Select(w => new InvoiceWord(w.Text, w.BoundingBox.Left, page.Height - w.BoundingBox.Top,
                                        w.BoundingBox.Right, page.Height - w.BoundingBox.Bottom)).ToList();
                            }
                            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { words = []; }
                        }
                        // Selectable PDF text avoids recognition errors entirely on that page.
                        if (words.Count < 15 || words.Sum(w => w.Text.Count(char.IsLetter)) < 40 || words.Any(w => w.Text.Contains('\uFFFD')))
                        {
                            var size = PDFtoImage.Conversion.GetPageSizes(bytes).ElementAt(index);
                            if (size.Width <= 0 || size.Height <= 0) throw new RuleException("The PDF page could not be read.");
                            var scale = Math.Min(300d / 72, Math.Min(2600d / size.Width, 3600d / size.Height));
                            using var bitmap = PDFtoImage.Conversion.ToImage(bytes, page: index,
                                options: new(Dpi: 300, Width: Math.Max(1, (int)(size.Width * scale)), Height: Math.Max(1, (int)(size.Height * scale))));
                            words = Recognize(bitmap);
                        }
                        pages.Add(Rows(words));
                    }
                }
            }
            else
            {
                using var data = SKData.CreateCopy(bytes);
                using var codec = SKCodec.Create(data) ?? throw new RuleException("The image could not be read.");
                if ((long)codec.Info.Width * codec.Info.Height > 40000000)
                    throw new RuleException("Choose an image smaller than 40 megapixels.");
                using var bitmap = SKBitmap.Decode(codec) ?? throw new RuleException("The image could not be read.");
                pages.Add(Rows(Recognize(bitmap, codec.EncodedOrigin)));
            }
            return new(pages, confidences.Count == 0 ? 100 : confidences.Min(), confidences.Count > 0);
        }
        finally { engine?.Dispose(); }
    }

    private static float Quality(List<InvoiceWord> words) => words.Count == 0 ? 0 : words.Average(w => w.Confidence);
    private static double Score(List<InvoiceWord> words)
    {
        var fields = InvoiceParser.Parse(new([Rows(words)], Quality(words), true), []);
        return Quality(words) * Math.Min(1, words.Count / 25d) + Math.Min(3, fields.Lines.Count) * 20 +
            (fields.Total > 0 ? 10 : 0) + (fields.Number != "" ? 5 : 0);
    }

    private static List<InvoiceWord> RecognizeWords(TesseractEngine engine, Pix image, PageSegMode mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var page = engine.Process(image, mode);
        using var iterator = page.GetIterator();
        var words = new List<InvoiceWord>();
        iterator.Begin();
        do
        {
            token.ThrowIfCancellationRequested();
            var text = iterator.GetText(PageIteratorLevel.Word)?.Trim();
            if (!string.IsNullOrWhiteSpace(text) && iterator.TryGetBoundingBox(PageIteratorLevel.Word, out var box))
                words.Add(new(text, box.X1, box.Y1, box.X2, box.Y2, iterator.GetConfidence(PageIteratorLevel.Word)));
            if (words.Count >= 12000) break;
        } while (iterator.Next(PageIteratorLevel.Word));
        return words;
    }

    private static Pix Prepare(SKBitmap bitmap, SKEncodedOrigin orientation)
    {
        var sideways = orientation is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var width = sideways ? bitmap.Height : bitmap.Width;
        var height = sideways ? bitmap.Width : bitmap.Height;
        var scale = Math.Min(Math.Min(2600d / width, 3600d / height), Math.Max(1, Math.Min(4, 1800d / width)));
        var size = new SKImageInfo((int)(width * scale) + 40, (int)(height * scale) + 40, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var surface = SKSurface.Create(size) ?? throw new RuleException("The image could not be read.");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        canvas.Translate(20, 20);
        canvas.Scale((float)scale);
        // Honour phone-camera EXIF orientation, including mirrored images.
        switch (orientation)
        {
            case SKEncodedOrigin.TopRight: canvas.Translate(width, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Translate(width, height); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft: canvas.Translate(0, height); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(width, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(width, height); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, height); canvas.RotateDegrees(-90); break;
        }
        using var source = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(source, new SKRect(0, 0, bitmap.Width, bitmap.Height), new SKSamplingOptions(SKFilterMode.Linear));
        using var normalized = surface.Snapshot();
        using var png = normalized.Encode(SKEncodedImageFormat.Png, 100);
        return Pix.LoadFromMemory(png.ToArray());
    }

    public static List<InvoiceRow> Rows(IEnumerable<InvoiceWord> words)
    {
        var rows = new List<InvoiceRow>();
        foreach (var word in words.Where(w => w.Height > 0).OrderBy(w => w.Middle).ThenBy(w => w.Left))
        {
            var row = rows.LastOrDefault(r => Math.Abs(r.Words.Average(w => w.Middle) - word.Middle) <= Math.Min(r.Words.Average(w => w.Height), word.Height) * 0.55);
            if (row == null) rows.Add(new([word]));
            else row.Words.Add(word);
        }
        foreach (var row in rows) row.Words.Sort((a, b) => a.Left.CompareTo(b.Left));
        return rows.OrderBy(r => r.Words.Average(w => w.Middle)).ToList();
    }
}
