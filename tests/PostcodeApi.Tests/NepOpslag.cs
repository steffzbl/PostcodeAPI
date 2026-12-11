using PostcodeApi;
using PostcodeKern;
using PostcodeLader;

namespace PostcodeApi.Tests;

/// <summary>
/// Database in het geheugen: is zowel het doel van de lader (IBagOpslag) als de bron van de API (IAdresBron), zodat
/// de hele route GeoPackage → lader → API te testen is zonder PostgreSQL.
/// </summary>
internal sealed class NepOpslag : IBagOpslag, IAdresBron
{
    internal sealed class Stand
    {
        public List<Adres> Adressen { get; } = [];
        public List<Plaats> Plaatsen { get; } = [];
        public List<Straat> Straten { get; } = [];
        public bool Geindexeerd { get; set; }
    }

    public Meta? Meta { get; set; }
    public Dictionary<string, Stand> Standen { get; } = [];

    // ---- IBagOpslag
    public Task<Meta?> HaalMetaAsync(CancellationToken ct) => Task.FromResult(Meta);
    public Task ZetMetaAsync(Meta meta, CancellationToken ct) { Meta = meta; return Task.CompletedTask; }
    public Task<IReadOnlyList<string>> StandenAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Standen.Keys.Order().ToList());
    public Task MaakStandAsync(string stand, CancellationToken ct) { Standen.Add(stand, new Stand()); return Task.CompletedTask; }

    public Task SchrijfAdressenAsync(string stand, IEnumerable<Adres> adressen, CancellationToken ct)
    {
        var s = Standen[stand];
        foreach (var a in adressen)
        {
            if (s.Adressen.Any(b => b.Postcode == a.Postcode && b.RowKey == a.RowKey))
                throw new InvalidOperationException($"Dubbele sleutel {a.Postcode} {a.RowKey}");
            s.Adressen.Add(a);
        }
        return Task.CompletedTask;
    }

    public Task SchrijfPlaatsenAsync(string stand, IEnumerable<Plaats> plaatsen, CancellationToken ct) { Standen[stand].Plaatsen.AddRange(plaatsen); return Task.CompletedTask; }
    public Task SchrijfStratenAsync(string stand, IEnumerable<Straat> straten, CancellationToken ct) { Standen[stand].Straten.AddRange(straten); return Task.CompletedTask; }
    public Task IndexeerAsync(string stand, CancellationToken ct) { Standen[stand].Geindexeerd = true; return Task.CompletedTask; }
    public Task<int> TelAsync(string stand, string postcode, int huisnummer, CancellationToken ct) =>
        Task.FromResult(Standen[stand].Adressen.Count(a => a.Postcode == postcode && a.Huisnummer == huisnummer));
    public Task<long> AantalAsync(string stand, CancellationToken ct) => Task.FromResult((long)Standen[stand].Adressen.Count);
    public Task VerwijderStandAsync(string stand, CancellationToken ct) { Standen.Remove(stand); return Task.CompletedTask; }

    // ---- IAdresBron (zelfde semantiek als PgAdresBron)
    Task<Meta> IAdresBron.HaalMetaAsync(CancellationToken ct) =>
        Meta is null ? throw new GeenDataException("Niets geladen") : Task.FromResult(Meta);

    private Stand Van(string tabel) => Standen[tabel.Split('.')[0]];

    public Task<IReadOnlyList<Adres>> HaalAsync(string tabel, string postcode, int huisnummer, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Adres>>(Van(tabel).Adressen.Where(a => a.Postcode == postcode && a.Huisnummer == huisnummer).ToList());

    public Task<IReadOnlyList<Plaats>> HaalPlaatsenAsync(string plaatsenTabel, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Plaats>>(Van(plaatsenTabel).Plaatsen);

    public Task<IReadOnlyList<(string Sleutel, string Naam)>> HaalStraatnamenAsync(string stratenTabel, string plaatsCode, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(string, string)>>(Van(stratenTabel).Straten.Where(s => s.PlaatsCode == plaatsCode).Select(s => (s.Sleutel, s.Naam)).ToList());

    public Task<Straat?> HaalStraatAsync(string stratenTabel, string plaatsCode, string sleutel, CancellationToken ct) =>
        Task.FromResult(Van(stratenTabel).Straten.FirstOrDefault(s => s.PlaatsCode == plaatsCode && s.Sleutel == sleutel));

    public Task<IReadOnlyList<(string Sleutel, string Naam, string PlaatsCode)>> HaalStraatnamenLandelijkAsync(string straatnamenTabel, string begin, int max, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(string, string, string)>>(Van(straatnamenTabel).Straten
            .Where(s => s.Sleutel.StartsWith(begin, StringComparison.Ordinal))
            .OrderBy(s => s.Sleutel + "|" + s.PlaatsCode, StringComparer.Ordinal).Take(max)
            .Select(s => (s.Sleutel, s.Naam, s.PlaatsCode)).ToList());

    public Task<Adres?> HaalEersteAsync(string tabel, string postcode, CancellationToken ct) =>
        Task.FromResult(Van(tabel).Adressen.Where(a => a.Postcode == postcode).OrderBy(a => a.RowKey, StringComparer.Ordinal).FirstOrDefault());
}
