using System.Text.Json;

namespace PostcodeLader;

public interface IGemeenteBron
{
    Task<IReadOnlyDictionary<string, Gemeente>> HaalAsync(CancellationToken ct);
}

/// <summary>
/// Gemeentecode → gemeentenaam en provincie, uit de PDOK Locatieserver (type:gemeente, ±342 stuks).
/// De BAG-GeoPackage kent alleen de gemeentecode; de provincie staat niet in de BAG.
/// </summary>
public sealed class PdokGemeenteBron(HttpClient http) : IGemeenteBron
{
    // De Locatieserver geeft maximaal 100 rijen per vraag: ophalen per pagina
    public const string Url =
        "https://api.pdok.nl/bzk/locatieserver/search/v3_1/free?q=*:*&fq=type:gemeente&fl=gemeentecode,gemeentenaam,provincienaam&sort=gemeentecode%20asc&rows=100&start=";

    /// <summary>Minder gemeenten dan dit = verdacht antwoord: liever stoppen dan zonder provincies laden.</summary>
    public const int MinAantal = 300;

    public async Task<IReadOnlyDictionary<string, Gemeente>> HaalAsync(CancellationToken ct)
    {
        var lijst = new Dictionary<string, Gemeente>();
        for (int start = 0, totaal = 1; start < totaal && start < 2000; start += 100)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync(Url + start, ct));
            var antwoord = doc.RootElement.GetProperty("response");
            totaal = antwoord.GetProperty("numFound").GetInt32();
            foreach (var d in antwoord.GetProperty("docs").EnumerateArray())
            {
                var code = d.TryGetProperty("gemeentecode", out var c) ? c.GetString() : null;
                var naam = d.TryGetProperty("gemeentenaam", out var n) ? n.GetString() : null;
                var prov = d.TryGetProperty("provincienaam", out var p) ? p.GetString() : null;
                if (code is null || naam is null || prov is null) continue;
                lijst[code] = new Gemeente(code, naam, prov);
            }
        }
        if (lijst.Count < MinAantal)
            throw new InvalidOperationException($"PDOK gaf maar {lijst.Count} gemeenten terug (verwacht ≥ {MinAantal}).");
        return lijst;
    }
}
