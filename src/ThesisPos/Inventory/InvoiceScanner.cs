using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;

namespace ThesisPos.Inventory;

// OCR is local. Its output is a suggestion, never an instruction to update stock.
public sealed class InvoiceScanner(IDbContextFactory<FiscalDb> factory, Administration admin, IFiscalClock clock, ILogger<InvoiceScanner> logger)
{
    private readonly SemaphoreSlim scanner = new(1, 1);
    public async Task<object> Import(byte[] bytes, string filename, string actor, CancellationToken token)
    {
        if (bytes.Length is < 8 or > 20 * 1024 * 1024)
            throw new RuleException("Choose a PDF, PNG or JPEG file up to 20 MB.");
        var mediaType = bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8) ? "application/pdf"
            : bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png"
            : bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255 ? "image/jpeg" : "";
        if (mediaType == "")
            throw new RuleException("Choose a PDF, PNG or JPEG file up to 20 MB.");
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        await using var db = await factory.CreateDbContextAsync(token);
        if (await db.PurchaseInvoices.AsNoTracking().Where(x => x.FileHash == hash && x.Status != "Cancelled").Select(x => x.Id).FirstOrDefaultAsync(token) is { } existing)
            return new
            {
                id = existing,
                existing = true,
                warning = ""
            };
        if (!await scanner.WaitAsync(0, token))
            throw new RuleException("Another invoice is being read. Try again shortly.");
        try
        {
            string text = "", warning = "";
            InvoiceReadResult? reading = null;
            try
            {
                reading = await Task.Run(() => InvoiceReader.Read(bytes, mediaType, token), token);
                text = reading.Text[..Math.Min(reading.Text.Length, 100000)];
            }
            catch (OperationCanceledException) { throw; }
            catch (RuleException ex) { warning = ex.Message; }
            catch (Exception ex)
            {
                logger.LogWarning("Invoice OCR failed with {Type}", ex.GetType().Name);
                warning = "The document was saved, but automatic reading failed. Enter or paste the details manually.";
            }
            token.ThrowIfCancellationRequested();
            var products = await db.Products.AsNoTracking().Where(x => x.Active).ToListAsync(token);
            var parsed = reading == null ? new InvoiceSuggestions("", "", "", 0, [], true) : InvoiceParser.Parse(reading, products);
            if (warning == "") warning = ReadingWarning(reading, parsed);
            var suppliers = await db.Suppliers.AsNoTracking().ToListAsync(token);
            var matchedSupplier = suppliers.FirstOrDefault(x => x.BusinessNumber.Length > 2 && Regex.IsMatch(text, @"(?<!\d)" + Regex.Escape(x.BusinessNumber) + @"(?!\d)"))
                ?? suppliers.FirstOrDefault(x => x.Name.Length > 3 && text.Contains(x.Name, StringComparison.OrdinalIgnoreCase));
            var id = Guid.NewGuid().ToString();
            var savedId = await admin.Write(actor, "PurchaseDocumentImported", new
            {
                id,
                filename
            }, async writeDb =>
            {
                // Recheck under the write lock so two uploads cannot create duplicate drafts.
                var duplicate = await writeDb.PurchaseInvoices.Where(x => x.FileHash == hash && x.Status != "Cancelled").Select(x => x.Id).FirstOrDefaultAsync();
                if (duplicate != null)
                    return duplicate;
                writeDb.PurchaseInvoices.Add(new()
                {
                    Id = id,
                    CreatedUnix = clock.UtcNow.ToUnixTimeSeconds(),
                    FileName = Path.GetFileName(filename)[..Math.Min(Path.GetFileName(filename).Length, 180)],
                    MediaType = mediaType,
                    Document = bytes,
                    FileHash = hash,
                    ExtractedText = text,
                    Number = parsed.Number,
                    SupplierId = matchedSupplier?.Id,
                    IssueDate = parsed.Date,
                    DueDate = parsed.DueDate,
                    DeclaredTotalCents = parsed.Total,
                    LinesJson = Json.Write(parsed.Lines)
                });
                return id;
            });
            return new
            {
                id = savedId,
                existing = savedId != id,
                warning
            };
        }
        finally { scanner.Release(); }
    }

    public async Task<object> ReadAgain(string id, RevisionRequest request, string actor, CancellationToken token)
    {
        if (!request.Reviewed)
            throw new RuleException("Confirm that reading again may replace the draft details.");
        await using var db = await factory.CreateDbContextAsync(token);
        var invoice = await db.PurchaseInvoices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new RuleException("Invoice not found.");
        if (invoice.Status != "Draft" || invoice.Revision != request.Revision)
            throw new RuleException("This draft changed. Reopen it before saving.");
        if (invoice.Document == null) throw new RuleException("No document attached.");
        if (!await scanner.WaitAsync(0, token))
            throw new RuleException("Another invoice is being read. Try again shortly.");
        try
        {
            InvoiceReadResult reading;
            try { reading = await Task.Run(() => InvoiceReader.Read(invoice.Document, invoice.MediaType, token), token); }
            catch (OperationCanceledException) { throw; }
            catch (RuleException) { throw; }
            catch (Exception ex)
            {
                logger.LogWarning("Invoice re-reading failed with {Type}", ex.GetType().Name);
                throw new RuleException("Reading failed. Your existing draft has not changed.");
            }
            var products = await db.Products.AsNoTracking().Where(x => x.Active).ToListAsync(token);
            var parsed = InvoiceParser.Parse(reading, products);
            if (parsed.Lines.Count == 0)
                return new { id, changed = false, warning = "No article rows could be read reliably. Your existing draft has not changed." };
            token.ThrowIfCancellationRequested();
            await admin.Write(actor, "PurchaseDocumentReadAgain", new { id, request.Revision }, async writeDb =>
            {
                var current = await writeDb.PurchaseInvoices.FindAsync(id) ?? throw new RuleException("Invoice not found.");
                if (current.Status != "Draft" || current.Revision != request.Revision)
                    throw new RuleException("This draft changed. Reopen it before saving.");
                current.ExtractedText = reading.Text[..Math.Min(reading.Text.Length, 100000)];
                if (parsed.Number != "") current.Number = parsed.Number;
                if (parsed.Date != "") current.IssueDate = parsed.Date;
                else if (DateOnly.TryParseExact(current.IssueDate, "yyyy-MM-dd", out var oldDate) && oldDate > DateOnly.FromDateTime(DateTime.Today).AddDays(1))
                    current.IssueDate = "";
                if (parsed.DueDate != "") current.DueDate = parsed.DueDate;
                if (parsed.Total > 0) current.DeclaredTotalCents = parsed.Total;
                // The next normal save validates supplier/number uniqueness and all values.
                // Do not change an existing invoice identity on a re-read.
                if (current.NumberKey != "") current.Number = invoice.Number;
                current.LinesJson = Json.Write(parsed.Lines);
                current.TotalCents = 0;
                current.Revision++;
                return true;
            });
            return new { id, changed = true, warning = ReadingWarning(reading, parsed) };
        }
        finally { scanner.Release(); }
    }

    private static string ReadingWarning(InvoiceReadResult? reading, InvoiceSuggestions parsed)
    {
        if (parsed.Lines.Count == 0)
            return "No article rows could be read reliably. Try a straight, well-lit image showing the whole invoice, or enter the lines manually.";
        if (parsed.NeedsReview || reading?.Confidence < 80)
            return "Some details are uncertain. Check every product, quantity, price and VAT rate against the original before confirming.";
        return "Invoice details were read. Check the suggestions and received quantities before confirming.";
    }
}
