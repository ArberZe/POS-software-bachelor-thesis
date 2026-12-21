using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ThesisPos.Domain;

namespace ThesisPos.Inventory;

public sealed record InvoiceSuggestions(string Number, string Date, string DueDate, long Total, List<PurchaseLine> Lines, bool NeedsReview);

public static class InvoiceParser
{
    private sealed record Column(string Kind, double Left, double Right, bool IncludesVat = false);
    private const string NumberPattern = @"\d+(?:[.,]\d+)*";

    public static InvoiceSuggestions Parse(InvoiceReadResult document, List<Product> products)
    {
        string number = "", issueDate = "", dueDate = "", fallbackDate = "";
        long total = 0;
        var totalScore = 0;
        var lines = new List<PurchaseLine>();
        var uncertain = document.Confidence < 80;
        var receiptLayout = Regex.IsMatch(Fold(document.Text), @"kupon\s+fiskal|fiscal\s+receipt|para\s+te\s+gatshme|\bkusur\b|\bcash\b[\s\S]*\bchange\b");
        foreach (var rows in document.Pages)
        {
            if (receiptLayout) lines.AddRange(ReceiptLines(rows, products, ref uncertain));
            List<Column>? columns = null;
            foreach (var row in rows)
            {
                var text = row.Text;
                var lower = Fold(text);
                if (number == "")
                {
                    var match = Regex.Match(lower, @"\b(?:invoice|fatur(?:a|es|e))(?:\s*(?:number|no\.?|nr\.?|numri))?\s*[:#-]?\s*(?<id>[a-z0-9][a-z0-9/._-]*\d[a-z0-9/._-]*|\d+)\b");
                    if (receiptLayout) match = Regex.Match(lower, @"\b(?:kupon\s+fiskal|fiscal\s+receipt)\s*(?:nr\.?|no\.?|number)?\s*[:#]?\s*(?<id>\d[\d/.-]*)\b");
                    if (match.Success) number = match.Groups["id"].Value.ToUpperInvariant();
                }
                var date = ReadDate(text);
                if (date != "")
                {
                    var due = Regex.IsMatch(lower, @"\b(due|afati|afati i pageses|pagese deri|date of payment)\b");
                    if (due) dueDate = date;
                    else if (DateOnly.ParseExact(date, "yyyy-MM-dd") > DateOnly.FromDateTime(DateTime.Today).AddDays(1)) uncertain = true;
                    else if (issueDate == "" && Regex.IsMatch(lower, @"\b(data|date|issued|leshuar)\b") && !Regex.IsMatch(lower, @"\b(skaden|expiry|delivery|dorezim)")) issueDate = date;
                    else if (fallbackDate == "" && !Regex.IsMatch(lower, @"\b(skaden|expiry|delivery|dorezim)")) fallbackDate = date;
                }
                var header = Headers(row);
                if (header != null) { columns = header; continue; }
                var score = TotalScore(lower);
                if (score > 0)
                {
                    var valueMatch = Regex.Match(text, @"(?<![\p{L}\d.,])(?<amount>\d{1,3}(?:[ \u00a0]\d{3})+(?:[.,]\d{1,2})?|" + NumberPattern + @")\s*(?:€|EUR)?\s*$", RegexOptions.IgnoreCase);
                    if (valueMatch.Success && TryNumber(valueMatch.Groups["amount"].Value, out var value) && decimal.Round(value, 2) == value && score >= totalScore)
                    {
                        total = Calculations.Cents(value);
                        totalScore = score;
                    }
                    columns = null;
                    continue;
                }
                if (receiptLayout) continue;
                if (Regex.IsMatch(lower, @"^(?:subtotal|nentotal|tvsh\b|vat\b|tax\b|iban\b|bank\b|nui\b|tel\b|invoice\b|fatur[ae]\b|data\b|date\b)")) continue;
                var line = columns == null ? Fallback(text, products) : FromColumns(row, columns, products, ref uncertain);
                if (line != null)
                {
                    lines.Add(line);
                    if (columns == null) uncertain = true;
                }
                // Wrapped descriptions remain attached to their preceding article.
                else if (columns != null && lines.Count > 0)
                {
                    var cells = Cells(row, columns);
                    var description = cells.GetValueOrDefault("description", "");
                    if (description.Length > 0 && cells.Where(c => c.Key != "description").All(c => c.Value == "") &&
                        lines[^1].Description.Length + description.Length < 239)
                        lines[^1] = lines[^1] with { Description = lines[^1].Description + " " + description };
                    else if (text.Any(char.IsDigit)) uncertain = true;
                }
                if (lines.Count == 300) break;
            }
            if (lines.Count == 300) break;
        }
        if (lines.Count > 300) { lines = lines.Take(300).ToList(); uncertain = true; }
        if (receiptLayout)
        {
            var count = Regex.Match(Fold(document.Text), @"\b(?:artikujt|items)\s*:?\s*(\d+)\b");
            if (count.Success && int.TryParse(count.Groups[1].Value, out var expected) && expected != lines.Count) uncertain = true;
            var calculated = lines.Sum(l => {
                var net = Calculations.Cents(l.Quantity * l.BuyPrice);
                return net + Calculations.Cents(net / 100m * l.TaxRate / 100m);
            });
            if (total == 0 || total != calculated) uncertain = true;
        }
        var selectedDate = issueDate != "" ? issueDate : fallbackDate;
        return new(number, selectedDate, dueDate, total, lines, uncertain || lines.Count == 0 || number == "" || selectedDate == "" || total == 0);
    }

    private static List<PurchaseLine> ReceiptLines(List<InvoiceRow> rows, List<Product> products, ref bool uncertain)
    {
        var result = new List<PurchaseLine>();
        var quantityPrice = new Regex(@"^\s*(?<qty>" + NumberPattern + @")\s*[x×*]\s*(?<price>" + NumberPattern + @")(?=\s|$)", RegexOptions.IgnoreCase);
        var amountAtEnd = new Regex(@"(?<![\p{L}\d.,])(?<amount>\d+[.,]\d{2})\s*(?<code>[ACDE])?\s*$", RegexOptions.IgnoreCase);
        var pageText = Fold(string.Join("\n", rows.Select(r => r.Text)));
        var has8 = Regex.IsMatch(pageText, @"\b(?:tvsh|vat)\s*[:=]?\s*0?8(?:[.,]0+)?\s*%");
        var has18 = Regex.IsMatch(pageText, @"\b(?:tvsh|vat)\s*[:=]?\s*18(?:[.,]0+)?\s*%");
        for (var index = 0; index < rows.Count; index++)
        {
            var pair = quantityPrice.Match(rows[index].Text);
            if (!pair.Success) continue;
            if (!TryNumber(pair.Groups["qty"].Value, out var quantity) || quantity <= 0 || decimal.Round(quantity, 3) != quantity ||
                !TryNumber(pair.Groups["price"].Value, out var grossPrice) || decimal.Round(grossPrice, 4) != grossPrice) { uncertain = true; continue; }
            var expected = Calculations.Cents(quantity * grossPrice);
            // A corrupt OCR quantity must not become a huge stock entry.
            if (expected > 10000000000) { uncertain = true; continue; }
            var description = new List<string>();
            string taxCode = "";
            var amountFound = false;
            var last = index;
            for (var candidate = index; candidate < Math.Min(rows.Count, index + 4); candidate++)
            {
                var text = candidate == index ? rows[candidate].Text[pair.Length..].Trim() : rows[candidate].Text;
                if (candidate > index && (quantityPrice.IsMatch(text) || ReceiptSummary(text))) break;
                var amount = amountAtEnd.Match(text);
                if (amount.Success && TryNumber(amount.Groups["amount"].Value, out var gross) && Calculations.Cents(gross) == expected)
                {
                    amountFound = true;
                    taxCode = amount.Groups["code"].Value.ToUpperInvariant();
                    text = text[..amount.Index].Trim();
                }
                if (text.Any(char.IsLetter) && !ReceiptSummary(text)) description.Add(text);
                last = candidate;
                if (amountFound && description.Count > 0) break;
            }
            // Some receipts print the name just above their quantity × price line.
            if (description.Count == 0 && index > 0 && !ReceiptSummary(rows[index - 1].Text) &&
                !quantityPrice.IsMatch(rows[index - 1].Text) && rows[index - 1].Text.Count(char.IsLetter) >= 3)
                description.Add(rows[index - 1].Text);
            var name = string.Join(" ", description).Trim();
            if (!amountFound || name.Length is < 3 or > 240) { uncertain = true; continue; }
            decimal rate = taxCode switch { "D" when has8 => 8, "E" when has18 => 18, _ => 0 };
            if (rate == 0) uncertain = true;
            var netPrice = decimal.Round(grossPrice / (1 + rate / 100), 4, MidpointRounding.AwayFromZero);
            result.Add(new(MatchProduct(products, name, "")?.Id ?? 0, name, quantity, quantity, 1, netPrice, 0, rate, "", ""));
            index = last;
            if (result.Count == 300) break;
        }
        return result;
    }

    private static bool ReceiptSummary(string text) => Regex.IsMatch(Fold(text),
        @"\b(total|totali|tot\.?\s+pa|tvsh|vat|kusur|change|cash|para\s+te\s+gatshme|artikujt|items|kupon|fiskal|reklamacion|nr\.?\s+serik|nui|tel)\b");

    private static List<Column>? Headers(InvoiceRow row)
    {
        var columns = new List<Column>();
        for (var i = 0; i < row.Words.Count; i++)
        {
            var word = row.Words[i];
            var label = Regex.Replace(Fold(word.Text), @"\([^)]*\)", "").Trim('.', ':', '%', '#');
            var kind = label switch
            {
                "pershkrimi" or "pershkrim" or "emertimi" or "artikulli" or "artikujt" or "description" or "product" or "item" => "description",
                "sasia" or "sasi" or "qty" or "quantity" => "quantity",
                "cmimi" or "cmim" or "cmimi/njesi" or "price" or "unitprice" or "unit-price" => "price",
                "tvsh" or "vat" or "tax" => "vat",
                "rabat" or "rabati" or "rab" or "zbritja" or "zbritje" or "discount" or "disc" => "discount",
                "barkodi" or "barcode" or "kodi" or "code" or "sku" => "code",
                "vlera" or "vlere" or "shuma" or "amount" or "total" or "totali" => "total",
                "njesia" or "njesi" or "unit" or "nj" => "unit",
                "skadenca" or "skadimi" or "expiry" => "expiry",
                "seria" or "lot" or "batch" => "batch",
                "nr" or "no" => "index",
                _ => ""
            };
            if (kind == "") continue;
            var right = word.Right;
            if (kind == "unit" && i + 1 < row.Words.Count && Fold(row.Words[i + 1].Text) == "price")
            { kind = "price"; right = row.Words[++i].Right; }
            var includesVat = false;
            if (kind == "price" && i + 2 < row.Words.Count &&
                Regex.IsMatch(Fold(row.Words[i + 1].Text), @"^(me|pa|incl\.?|excl\.?|with|without)$") &&
                Regex.IsMatch(Fold(row.Words[i + 2].Text), @"^(tvsh|vat)$"))
            {
                includesVat = Regex.IsMatch(Fold(row.Words[i + 1].Text), @"^(me|incl\.?|with)$");
                right = row.Words[i + 2].Right;
                i += 2;
            }
            columns.Add(new(kind, word.Left, right, includesVat));
        }
        if (!columns.Any(c => c.Kind == "description") || !columns.Any(c => c.Kind == "quantity") || !columns.Any(c => c.Kind == "price")) return null;
        // Ambiguous duplicate columns are not silently assigned to the same field.
        return columns.GroupBy(c => c.Kind).Any(g => g.Count() > 1) ? null : columns;
    }

    private static Dictionary<string, string> Cells(InvoiceRow row, List<Column> columns)
    {
        var cells = columns.ToDictionary(c => c.Kind, _ => new List<string>());
        foreach (var word in row.Words)
        {
            var index = 0;
            while (index < columns.Count - 1 && word.Center > (columns[index].Right + columns[index + 1].Left) / 2) index++;
            cells[columns[index].Kind].Add(word.Text);
        }
        return cells.ToDictionary(c => c.Key, c => string.Join(" ", c.Value));
    }

    private static PurchaseLine? FromColumns(InvoiceRow row, List<Column> columns, List<Product> products, ref bool uncertain)
    {
        var cells = Cells(row, columns);
        var description = cells.GetValueOrDefault("description", "").Trim();
        if (description.Length == 0 || description.Length > 240 || !description.Any(char.IsLetter) ||
            !TryNumber(cells.GetValueOrDefault("quantity", ""), out var quantity) || quantity <= 0 || decimal.Round(quantity, 3) != quantity ||
            !TryNumber(cells.GetValueOrDefault("price", ""), out var price) || decimal.Round(price, 4) != price) return null;
        decimal tax = 0, discount = 0;
        var vat = cells.GetValueOrDefault("vat", "");
        if (vat == "" || !TryNumber(vat, out tax) || tax is not (0 or 8 or 18)) { tax = 0; uncertain = true; }
        if (cells.TryGetValue("discount", out var disc) &&
            (!TryNumber(disc, out discount) || discount > 100 || decimal.Round(discount, 2) != discount)) { discount = 0; uncertain = true; }
        if (columns.Any(c => c.Kind == "price" && c.IncludesVat))
        {
            if (vat == "" || tax == 0) uncertain = true;
            price = decimal.Round(price / (1 + tax / 100), 4, MidpointRounding.AwayFromZero);
        }
        var match = MatchProduct(products, description, cells.GetValueOrDefault("code", ""));
        if (cells.TryGetValue("total", out var amount) && TryNumber(amount, out var lineTotal))
        {
            var net = Calculations.Cents(quantity * price * (1 - discount / 100));
            var gross = net + Calculations.Cents(net / 100m * tax / 100);
            if (Math.Abs(Calculations.Cents(lineTotal) - net) > 2 && Math.Abs(Calculations.Cents(lineTotal) - gross) > 2) uncertain = true;
        }
        return new(match?.Id ?? 0, description, quantity, quantity, 1, price, discount, tax,
            cells.GetValueOrDefault("batch", "")[..Math.Min(cells.GetValueOrDefault("batch", "").Length, 100)], ReadDate(cells.GetValueOrDefault("expiry", "")));
    }

    private static PurchaseLine? Fallback(string text, List<Product> products)
    {
        // Without a table heading, accept only a simple row whose arithmetic agrees.
        var match = Regex.Match(text, @"^(?<name>.*\p{L}.*?)\s+(?<qty>" + NumberPattern + @")\s+(?:(?:kg|g|l|ltr|cop[eë]?|pcs|ea|cp)\.?\s+)?(?<price>" + NumberPattern + @")\s+(?<total>" + NumberPattern + @")\s*(?:€|EUR)?$", RegexOptions.IgnoreCase);
        if (!match.Success || !TryNumber(match.Groups["qty"].Value, out var quantity) || quantity <= 0 || decimal.Round(quantity, 3) != quantity ||
            !TryNumber(match.Groups["price"].Value, out var price) || decimal.Round(price, 4) != price ||
            !TryNumber(match.Groups["total"].Value, out var total) || Math.Abs(quantity * price - total) > 0.02m) return null;
        var description = Regex.Replace(match.Groups["name"].Value.Trim(), @"^\d{1,3}[.)]?\s+", "");
        if (description.Length > 240) return null;
        var product = MatchProduct(products, description, "");
        return new(product?.Id ?? 0, description, quantity, quantity, 1, price, 0, 0, "", "");
    }

    private static Product? MatchProduct(List<Product> products, string name, string code)
    {
        var exact = products.FirstOrDefault(p => code != "" && p.Barcode.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        var normalized = Fold(name);
        var matches = products.Where(p => Fold(p.Name) == normalized).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static int TotalScore(string text)
    {
        if (Regex.IsMatch(text, @"\b(subtotal|nentotal|pa tvsh|without vat|excl|zbritje|discount)\b")) return 0;
        if (Regex.IsMatch(text, @"\b(grand total|amount due|per pagese|per tu paguar|gjithsej per pagese)\b")) return 40;
        if (Regex.IsMatch(text, @"\b(total|totali|gjithsej)\b"))
            return Regex.IsMatch(text, @"\b(tvsh|vat|tax)\b") ? Regex.IsMatch(text, @"\b(me|incl|including|with)\b") ? 30 : 0 : 20;
        return 0;
    }

    public static string ReadDate(string text)
    {
        var match = Regex.Match(text, @"\b\d{1,2}[./-]\d{1,2}[./-]\d{4}\b|\b\d{4}-\d{2}-\d{2}\b");
        return match.Success && DateOnly.TryParseExact(match.Value, ["d.M.yyyy", "dd.MM.yyyy", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "yyyy-MM-dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year >= 1900 && date.Year <= DateTime.Today.Year + 100 ? date.ToString("yyyy-MM-dd") : "";
    }

    public static bool TryNumber(string text, out decimal value)
    {
        text = text.Trim().Replace("€", "").Replace("EUR", "", StringComparison.OrdinalIgnoreCase).Replace("%", "").Trim();
        if (Regex.IsMatch(text, @"^\d{1,3}(?:[ \u00a0]\d{3})+(?:[.,]\d{1,4})?$")) text = text.Replace(" ", "").Replace("\u00a0", "");
        var comma = text.LastIndexOf(',');
        var dot = text.LastIndexOf('.');
        if (comma >= 0 && dot >= 0)
        {
            var decimalMark = comma > dot ? ',' : '.';
            var thousands = decimalMark == ',' ? '.' : ',';
            var parts = text.Split(decimalMark);
            if (parts.Length != 2 || !Regex.IsMatch(parts[0], @"^\d{1,3}(?:" + Regex.Escape(thousands.ToString()) + @"\d{3})+$")) { value = 0; return false; }
            text = text.Replace(thousands.ToString(), "");
        }
        return decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value <= 100000000;
    }

    public static string Fold(string value) => Regex.Replace(new string(value.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant(), @"\s+", " ").Trim();
}
