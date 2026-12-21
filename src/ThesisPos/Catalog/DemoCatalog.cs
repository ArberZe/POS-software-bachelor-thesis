using System.Security.Cryptography;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Catalog;

public static class DemoCatalog
{
    public sealed record Document(string Title, List<Product> Products);
    public sealed record ImportResult(int Added, int Skipped, int Total, int Receipts);

    public static async Task<ImportResult> Import(string path, IServiceProvider services)
    {
        var runtime = services.GetRequiredService<RuntimeOptions>();
        if (!runtime.Simulation) throw new RuleException("Demo catalogs are allowed only in Simulation.");
        var resolved = ResolveCatalogPath(path);
        var text = await File.ReadAllTextAsync(resolved);
        var document = Json.Read<Document>(text);
        var codes = services.GetRequiredService<OfficialCodes>();
        if (document.Products is not { Count: > 0 and <= 1000 }) throw new RuleException("Invalid demo catalog size.");
        var barcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in document.Products)
        {
            if (p.Id != 0 || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 240 ||
                string.IsNullOrWhiteSpace(p.Barcode) || p.Barcode.Length > 80 || p.Price <= 0 ||
                decimal.Round(p.Price, 4) != p.Price || !p.Active ||
                !codes.Units.Any(x => x.Code == p.Unit) || !codes.Categories.Any(x => x.Code == p.Category) ||
                !barcodes.Add(p.Barcode.Trim()) || !names.Add(p.Name.Trim()))
                throw new RuleException("Invalid or duplicate demo product.");
            _ = Calculations.Rate(p.TaxCode);
        }
        var admin = services.GetRequiredService<Administration>();
        return await admin.Write("local-demo-import", "SimulationCatalogImported",
            new { document.Title, count = document.Products.Count, sha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))) }, async db =>
            {
                var existing = await db.Products.AsNoTracking().ToListAsync();
                var existingBarcodes = existing.Select(x => x.Barcode.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var existingNames = existing.Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var additions = document.Products.Where(p => !existingBarcodes.Contains(p.Barcode.Trim()) && !existingNames.Contains(p.Name.Trim())).ToList();
                if (await db.Merchant() == null)
                    await db.Put("merchant", Json.Write(Administration.SimulationMerchant()));
                db.Products.AddRange(additions);
                return new ImportResult(additions.Count, document.Products.Count - additions.Count, existing.Count + additions.Count, await db.Receipts.CountAsync());
            });
    }

    private static string ResolveCatalogPath(string path)
    {
        if (Path.IsPathRooted(path) && File.Exists(path)) return path;
        var direct = Path.GetFullPath(path);
        if (File.Exists(direct)) return direct;
        var name = Path.GetFileName(path);
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "data", name);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Demo catalog file was not found.", path);
    }
}
