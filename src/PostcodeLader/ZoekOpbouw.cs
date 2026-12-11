using PostcodeKern;

namespace PostcodeLader;

/// <summary>
/// Verzamelt tijdens het laden de woonplaatsen en per straat de huisnummers per postcode, voor zoeken op
/// plaats → straat → huisnummer. Alles in het geheugen (± 2.500 plaatsen, ± 250.000 straten).
/// </summary>
public sealed class ZoekOpbouw
{
    private sealed class PlaatsTeller
    {
        public required string Naam;
        public string? Gemeente, GemeenteCode, Provincie;
        public long Adressen;
        public int Straten;
    }

    private sealed class StraatTeller
    {
        public required string Naam;
        public readonly Dictionary<string, List<int>> Postcodes = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, PlaatsTeller> _plaatsen = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Plaats, string Sleutel), StraatTeller> _straten = new();

    public void Voeg(Adres a)
    {
        if (string.IsNullOrEmpty(a.WoonplaatsCode)) return;
        if (!_plaatsen.TryGetValue(a.WoonplaatsCode, out var plaats))
            _plaatsen[a.WoonplaatsCode] = plaats = new PlaatsTeller
            {
                Naam = a.Woonplaats, Gemeente = a.Gemeente, GemeenteCode = a.GemeenteCode, Provincie = a.Provincie,
            };
        plaats.Adressen++;

        var sleutel = Zoeken.Sleutel(a.Straat) is { Length: > 0 } s ? s : "_";
        if (!_straten.TryGetValue((a.WoonplaatsCode, sleutel), out var straat))
        {
            _straten[(a.WoonplaatsCode, sleutel)] = straat = new StraatTeller { Naam = a.Straat };
            plaats.Straten++;
        }
        if (!straat.Postcodes.TryGetValue(a.Postcode, out var nummers))
            straat.Postcodes[a.Postcode] = nummers = [];
        if (nummers.Count == 0 || nummers[^1] != a.Huisnummer) nummers.Add(a.Huisnummer);
    }

    public IReadOnlyList<Plaats> Plaatsen() =>
        _plaatsen.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new Plaats
        {
            Code = p.Key, Naam = p.Value.Naam, Gemeente = p.Value.Gemeente, GemeenteCode = p.Value.GemeenteCode,
            Provincie = p.Value.Provincie, Adressen = p.Value.Adressen, Straten = p.Value.Straten,
        }).ToList();

    /// <summary>Straten gesorteerd op plaats en zoeksleutel.</summary>
    public IEnumerable<Straat> Straten() =>
        _straten.OrderBy(s => s.Key.Plaats, StringComparer.Ordinal).ThenBy(s => s.Key.Sleutel, StringComparer.Ordinal)
            .Select(s => new Straat
            {
                PlaatsCode = s.Key.Plaats, Naam = s.Value.Naam,
                Postcodes = s.Value.Postcodes.ToDictionary(p => p.Key, p => Nummers.Codeer(p.Value), StringComparer.Ordinal),
            });

    /// <summary>Is dit adres te vinden via een straat (controle na het laden)?</summary>
    public bool VindtOpStraat(string postcode, int huisnummer) =>
        _straten.Values.Any(s => s.Postcodes.TryGetValue(postcode, out var n) && n.Contains(huisnummer));
}
