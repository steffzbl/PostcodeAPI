using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using PostcodeKern;

namespace PostcodeApi;

/// <summary>
/// Talen van de pagina's. Nederlands is de brontaal; elke andere taal is een bestand talen/xx.json naast de app met
/// "Nederlandse tekst": "vertaling" (en "_naam": "English"). Een eigen of extra taal: zet xx.json in /config/talen
/// (POSTCODEAPI_CONFIG); die gaat voor. De standaardtaal komt uit de compose (Taal=en), de beheerpagina kan hem
/// overschrijven (public.instellingen).
/// </summary>
public sealed class Taal(IConfiguration config, IServiceProvider diensten, IMemoryCache cache, ILogger<Taal> log)
{
    public const string Bron = "nl";

    public string Standaard
    {
        get
        {
            var t = (config["Taal"] ?? Bron).Trim().ToLowerInvariant();
            return Bestaat(t) ? t : Bron;
        }
    }

    /// <summary>Taalcode → naam ("nl" → "Nederlands"), uit de ingebouwde en de eigen bestanden.</summary>
    public IReadOnlyDictionary<string, string> Talen() => cache.GetOrCreate("talen", e =>
    {
        e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
        var talen = new SortedDictionary<string, string>(StringComparer.Ordinal) { [Bron] = "Nederlands" };
        foreach (var map in Mappen())
            foreach (var pad in Directory.GetFiles(map, "*.json"))
            {
                var code = Path.GetFileNameWithoutExtension(pad).ToLowerInvariant();
                if (!GeldigeCode(code)) continue;
                talen[code] = Lees(pad).GetValueOrDefault("_naam") ?? talen.GetValueOrDefault(code) ?? code;
            }
        return (IReadOnlyDictionary<string, string>)talen;
    })!;

    public bool Bestaat(string? code) => code is not null && Talen().ContainsKey(code);

    /// <summary>De vertalingen van een taal: ingebouwd, aangevuld of overschreven door het eigen bestand.</summary>
    public IReadOnlyDictionary<string, string> Woorden(string code) => cache.GetOrCreate("taal|" + code, e =>
    {
        e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
        var woorden = new Dictionary<string, string>(StringComparer.Ordinal);
        if (GeldigeCode(code))
            foreach (var map in Mappen())
                if (Path.Combine(map, code + ".json") is var pad && File.Exists(pad))
                    foreach (var (k, v) in Lees(pad)) woorden[k] = v;
        return (IReadOnlyDictionary<string, string>)woorden;
    })!;

    /// <summary>De taal die nu geldt: die uit het beheer, anders die uit de compose.</summary>
    public async Task<string> ActiefAsync(CancellationToken ct)
    {
        if (cache.TryGetValue("taal-actief", out string? t) && t is not null) return t;
        string? gekozen = null;
        try { gekozen = await diensten.GetRequiredService<IDatabaseBeheer>().InstellingAsync(DatabaseTabellen.InstellingTaal, ct); }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or TimeoutException) { }
        t = Bestaat(gekozen) ? gekozen! : Standaard;
        cache.Set("taal-actief", t, TimeSpan.FromSeconds(30));
        return t;
    }

    public void Vernieuw() => cache.Remove("taal-actief");

    private static bool GeldigeCode(string code) => code.Length is >= 2 and <= 8 && code.All(c => char.IsAsciiLetterLower(c) || c == '-');

    private static IEnumerable<string> Mappen()
    {
        var ingebouwd = Path.Combine(AppContext.BaseDirectory, "talen");
        if (Directory.Exists(ingebouwd)) yield return ingebouwd;
        var eigen = Path.Combine(Landen.ConfigMap(), "talen");
        if (Directory.Exists(eigen)) yield return eigen;
    }

    private Dictionary<string, string> Lees(string pad)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pad), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            log.LogWarning("Taalbestand {Pad} niet te lezen: {Fout}", pad, ex.Message);
            return [];
        }
    }
}
