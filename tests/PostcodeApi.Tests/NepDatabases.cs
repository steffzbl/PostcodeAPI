using PostcodeKern;

namespace PostcodeApi.Tests;

/// <summary>Databasebeheer (taken, planning, instellingen) in het geheugen.</summary>
internal sealed class NepDatabaseBeheer : IDatabaseBeheer
{
    private readonly object slot = new();
    private readonly Dictionary<string, string> instellingen = [];
    private readonly List<TaakRij> taken = [];
    private readonly Dictionary<string, PlanningRij> planning = [];
    public RuweStatus Basis { get; set; } = new();

    public Task InitAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<RuweStatus> StatusAsync(CancellationToken ct)
    {
        lock (slot)
            return Task.FromResult(Basis with
            {
                Planning = new Dictionary<string, PlanningRij>(planning),
                LaatsteTaak = taken.GroupBy(t => t.Land).ToDictionary(g => g.Key, g => g.Last()),
            });
    }

    public Task<long?> NieuweTaakAsync(string land, string soort, bool forceer, string door, CancellationToken ct)
    {
        lock (slot)
        {
            if (taken.Any(t => t.Land == land && t.Status is DatabaseTabellen.Wacht or DatabaseTabellen.Bezig or DatabaseTabellen.Annuleren))
                return Task.FromResult<long?>(null);
            var id = taken.Count + 1L;
            taken.Add(new TaakRij(id, land, soort, forceer, DatabaseTabellen.Wacht, door, DateTimeOffset.UtcNow, null, null, null));
            return Task.FromResult<long?>(id);
        }
    }

    public Task<bool> AnnuleerAsync(long id, CancellationToken ct)
    {
        lock (slot)
        {
            var i = taken.FindIndex(t => t.Id == id && t.Status is DatabaseTabellen.Wacht or DatabaseTabellen.Bezig);
            if (i < 0) return Task.FromResult(false);
            taken[i] = taken[i] with { Status = DatabaseTabellen.Geannuleerd };
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<TaakRij>> TakenAsync(int aantal, CancellationToken ct)
    {
        lock (slot) return Task.FromResult<IReadOnlyList<TaakRij>>(taken.AsEnumerable().Reverse().Take(aantal).ToList());
    }

    public Task<TaakRij?> TaakAsync(long id, CancellationToken ct)
    {
        lock (slot) return Task.FromResult(taken.FirstOrDefault(t => t.Id == id));
    }

    public Task<string?> TaakLogAsync(long id, CancellationToken ct)
    {
        lock (slot) return Task.FromResult(taken.Any(t => t.Id == id) ? "log" : null);
    }

    public Task ZetPlanningAsync(string land, Planning p, DateTimeOffset? volgende, CancellationToken ct)
    {
        lock (slot) planning[land] = new PlanningRij(p, volgende, null);
        return Task.CompletedTask;
    }

    public Task<string?> InstellingAsync(string sleutel, CancellationToken ct)
    {
        lock (slot) return Task.FromResult(instellingen.GetValueOrDefault(sleutel));
    }

    public Task ZetInstellingAsync(string sleutel, string? waarde, CancellationToken ct)
    {
        lock (slot)
        {
            if (waarde is null) instellingen.Remove(sleutel);
            else instellingen[sleutel] = waarde;
        }
        return Task.CompletedTask;
    }
}

/// <summary>Adressen van andere landen in het geheugen; zoekt zoals PgLandAdresBron (straatsleutel-prefix).</summary>
internal sealed class NepLandAdresBron : ILandAdresBron
{
    public List<LandStand> Standen { get; } = [];
    public Dictionary<string, List<LandAdres>> Adressen { get; } = [];

    public void Voeg(string land, params LandAdres[] adressen)
    {
        var stand = Standen.FirstOrDefault(s => s.Land == land)?.Stand ?? $"{land}_202612110000";
        if (Standen.All(s => s.Land != land)) Standen.Add(new LandStand(land, stand, "2026-12-01", 0, DateTimeOffset.UtcNow));
        if (!Adressen.TryGetValue(stand, out var lijst)) Adressen[stand] = lijst = [];
        lijst.AddRange(adressen);
        var i = Standen.FindIndex(s => s.Land == land);
        Standen[i] = Standen[i] with { Aantal = lijst.Count };
    }

    public Task<IReadOnlyList<LandStand>> StandenAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<LandStand>>(Standen.ToList());

    public Task<IReadOnlyList<LandAdres>> HaalAsync(string stand, string postcode, int huisnummer, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LandAdres>>(Lijst(stand).Where(a => a.Postcode == postcode && (a.Huisnummer == huisnummer || a.Nummer2 == huisnummer)).ToList());

    public Task<IReadOnlyList<LandPlaats>> PlaatsenAsync(string stand, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LandPlaats>>(Lijst(stand)
            .GroupBy(a => Zoeken.Sleutel(a.Plaats))
            .Select(g => new LandPlaats(g.Key, g.First().Plaats, g.First().PlaatsAlt, g.First().Gemeente, g.First().Regio, g.Count()))
            .ToList());

    public Task<IReadOnlyList<LandAdres>> ZoekAsync(string stand, string straatBegin, string? plaatsSleutel, string? postcode, int? huisnummer, int max,
        CancellationToken ct)
    {
        var rijen = Lijst(stand).Where(a =>
            (Zoeken.Sleutel(a.Straat).StartsWith(straatBegin, StringComparison.Ordinal)
             || (a.StraatAlt is not null && Zoeken.Sleutel(a.StraatAlt).StartsWith(straatBegin, StringComparison.Ordinal)))
            && (plaatsSleutel is null || Zoeken.Sleutel(a.Plaats) == plaatsSleutel)
            && (postcode is null || a.Postcode == postcode)
            && (huisnummer is null || a.Huisnummer == huisnummer || a.Nummer2 == huisnummer));
        if (huisnummer is null) rijen = rijen.DistinctBy(a => (a.Straat, a.Plaats, a.Postcode));
        return Task.FromResult<IReadOnlyList<LandAdres>>(rijen.Take(max).ToList());
    }

    private List<LandAdres> Lijst(string stand) => Adressen.GetValueOrDefault(stand) ?? [];
}
