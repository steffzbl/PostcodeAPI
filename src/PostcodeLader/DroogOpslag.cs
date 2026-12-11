using PostcodeKern;

namespace PostcodeLader;

/// <summary>
/// Opslag die niets wegschrijft, voor een droge run ('tel'): de hele laadroute (lezen, ontdubbelen, zoektabellen,
/// controles) zonder database. Onthoudt alleen de steekproefadressen.
/// </summary>
public sealed class DroogOpslag(IEnumerable<string> steekproef) : IBagOpslag
{
    private readonly HashSet<(string, int)> _gezocht = steekproef.Select(Lader.LeesSteekproef).ToHashSet();
    private readonly HashSet<(string, int)> _gevonden = [];
    private Meta? _meta;

    public long Adressen { get; private set; }

    public Task<Meta?> HaalMetaAsync(CancellationToken ct) => Task.FromResult(_meta);
    public Task ZetMetaAsync(Meta meta, CancellationToken ct) { _meta = meta; return Task.CompletedTask; }
    public Task<IReadOnlyList<string>> StandenAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
    public Task MaakStandAsync(string stand, CancellationToken ct) => Task.CompletedTask;

    public Task SchrijfAdressenAsync(string stand, IEnumerable<Adres> adressen, CancellationToken ct)
    {
        foreach (var a in adressen)
        {
            Adressen++;
            if (_gezocht.Contains((a.Postcode, a.Huisnummer))) _gevonden.Add((a.Postcode, a.Huisnummer));
        }
        return Task.CompletedTask;
    }

    public Task SchrijfPlaatsenAsync(string stand, IEnumerable<Plaats> plaatsen, CancellationToken ct) { _ = plaatsen.Count(); return Task.CompletedTask; }
    public Task SchrijfStratenAsync(string stand, IEnumerable<Straat> straten, CancellationToken ct) { _ = straten.Count(); return Task.CompletedTask; }
    public Task IndexeerAsync(string stand, CancellationToken ct) => Task.CompletedTask;
    public Task<int> TelAsync(string stand, string postcode, int huisnummer, CancellationToken ct) =>
        Task.FromResult(_gevonden.Contains((postcode, huisnummer)) ? 1 : 0);
    public Task<long> AantalAsync(string stand, CancellationToken ct) => Task.FromResult(Adressen);
    public Task VerwijderStandAsync(string stand, CancellationToken ct) => Task.CompletedTask;
}
