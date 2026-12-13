using System.Text.Json;

namespace ThesisPos.Catalog;

public sealed record OfficialCode(string Id, string Code, string Name, string Description);
public sealed class OfficialCodes
{
    public const string Version = "sha256:1045a55e2bab7d2a1f702305f8e6c90c59d6f51608004f23adc6c9f46d7ed35d";
    public List<OfficialCode> Units { get; }
    public List<OfficialCode> Categories { get; }
    public OfficialCodes()
    {
        var tables = JsonSerializer.Deserialize<List<List<List<string>>>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Catalog", "official-codes.json")))!;
        Units = tables[0].Skip(1).Select(x => new OfficialCode(x[0], x[1], x[2], x[3])).ToList();
        // Preserve the published duplicate PM code, with distinct source IDs/descriptions; do not silently invent a replacement.
        Categories = tables[1].Skip(1).Select(x => new OfficialCode(x[0], x[3], x[2], x[1])).ToList();
    }
}
