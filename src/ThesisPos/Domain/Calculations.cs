namespace ThesisPos.Domain;

public static class Calculations
{
    public static long Cents(decimal value) => checked((long)decimal.Round(value * 100m, 0, MidpointRounding.AwayFromZero));
    public static long PriceUnits(decimal value) => checked((long)(value * 10000m));
    public static decimal Rate(string code) => code switch { "A" or "C" => 0m, "D" => 8m, "E" => 18m, _ => throw new RuleException("Unknown VAT code.") };
    public static readonly string[] Methods = ["Cash", "CreditCard", "DebitCard", "BankTransfer", "Voucher", "Cheque", "SMS", "CryptoCurrency", "Other", "Deferred"];
    public static List<FiscalLine> Lines(List<DraftLine> draft, IReadOnlyDictionary<int, Product> products, bool vat, decimal subtotalDiscount)
    {
        if (draft.Count == 0) throw new RuleException("Shporta është bosh / Korpa je prazna.");
        ValidateDiscount(subtotalDiscount);
        var lines = new List<FiscalLine>();
        foreach (var group in draft.GroupBy(x => x.ProductId))
        {
            if (!products.TryGetValue(group.Key, out var p) || !p.Active) throw new RuleException("Artikulli nuk është aktiv / Artikal nije aktivan.");
            if (group.Any(x => x.Quantity <= 0 || decimal.Round(x.Quantity, 3) != x.Quantity)) throw new RuleException("Sasia duhet të jetë pozitive, deri 3 shifra dhjetore.");
            foreach (var line in group) ValidateDiscount(line.DiscountPercent);
            var quantity = group.Sum(x => x.Quantity);
            var weightedDiscount = group.Sum(x => x.Quantity * x.DiscountPercent) / quantity;
            // Protobuf defines float quantity. Reject quantities whose three-decimal representation cannot round-trip.
            if (decimal.Round((decimal)(float)quantity, 3) != quantity) throw new RuleException("Quantity exceeds protocol precision.");
            var code = vat ? p.TaxCode : "A";
            var before = Cents(p.Price * quantity);
            var gross = Cents(group.Sum(x => p.Price * x.Quantity * (1 - x.DiscountPercent / 100m)));
            lines.Add(new(lines.Count + 1, p.Id, p.Name, p.Unit, p.Category, code, Rate(code), p.Price, quantity, weightedDiscount, before, gross, 0));
        }
        // Subtotal discounts/surcharges use largest remainder allocation, so line cents equal basket cents.
        var adjusted = Allocate(lines.Select(x => x.GrossCents * (1 - subtotalDiscount / 100m)).ToList());
        lines = lines.Select((x, i) => x with { GrossCents = adjusted[i] }).ToList();
        foreach (var group in lines.GroupBy(x => x.TaxCode).ToList())
        {
            var parts = Allocate(group.Select(x => x.GrossCents * x.Rate / (100 + x.Rate)).ToList());
            foreach (var pair in group.Select((l, i) => (l, tax: parts[i])))
                lines[pair.l.LineId - 1] = pair.l with { TaxCents = pair.tax };
        }
        return lines;
    }
    public static void ValidateDiscount(decimal percent)
    {
        if (percent < -100 || percent > 100 || decimal.Round(percent, 4) != percent) throw new RuleException("Adjustment must be between -100% (surcharge) and 100% (discount).");
    }
    public static List<long> Allocate(List<decimal> exactCents)
    {
        var result = exactCents.Select(x => checked((long)decimal.Floor(x))).ToList();
        var target = checked((long)decimal.Round(exactCents.Sum(), 0, MidpointRounding.AwayFromZero));
        foreach (var i in Enumerable.Range(0, result.Count).OrderByDescending(i => exactCents[i] - result[i]).ThenBy(i => i).Take(checked((int)(target - result.Sum())))) result[i]++;
        return result;
    }
    public static List<TaxTotal> Taxes(IEnumerable<FiscalLine> lines) => lines.GroupBy(x => new { x.TaxCode, x.Rate }).Select(g => new TaxTotal(g.Key.TaxCode, g.Key.Rate, g.Sum(x => x.GrossCents), g.Sum(x => x.GrossCents - x.TaxCents), g.Sum(x => x.TaxCents))).OrderBy(x => x.Code).ToList();
    public static void ValidatePayments(List<Tender> payments, long gross, bool allowDeferred = false)
    {
        if (payments.Count == 0 || payments.Any(x => !Methods.Contains(x.Method) || (!allowDeferred && x.Method == "Deferred") || x.Applied < 0 || x.Tendered < x.Applied || decimal.Round(x.Applied, 2) != x.Applied || decimal.Round(x.Tendered, 2) != x.Tendered || (x.Method != "Cash" && x.Tendered != x.Applied))) throw new RuleException("Pagesa është e pavlefshme / Neispravna uplata.");
        if (payments.Sum(x => Cents(x.Applied)) != gross) throw new RuleException("Shuma e pagesave nuk përputhet / Zbir uplata se ne poklapa.");
    }
}
