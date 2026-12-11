namespace PostcodeApi.Tests;

/// <summary>Beheergegevens in het geheugen, voor de HTTP-tests.</summary>
internal sealed class NepBeheerOpslag : IBeheerOpslag
{
    private readonly Lock slot = new();
    private readonly List<(Gebruiker G, string Wachtwoord)> gebruikers = [];
    private readonly Dictionary<string, (int Gebruiker, DateTimeOffset Verloopt)> sessies = [];
    private readonly List<(ApiSleutel S, string Hash)> sleutels = [];
    public List<LogRegel> Log { get; } = [];
    private int volgnummer;

    public Task InitAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<int> AantalGebruikersAsync(CancellationToken ct) { lock (slot) return Task.FromResult(gebruikers.Count); }

    public Task<(Gebruiker Gebruiker, string Wachtwoord)?> GebruikerMetWachtwoordAsync(string naam, CancellationToken ct)
    {
        lock (slot)
        {
            var i = gebruikers.FindIndex(x => string.Equals(x.G.Naam, naam, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult<(Gebruiker, string)?>(i < 0 ? null : gebruikers[i]);
        }
    }

    public Task<IReadOnlyList<Gebruiker>> GebruikersAsync(CancellationToken ct) { lock (slot) return Task.FromResult<IReadOnlyList<Gebruiker>>(gebruikers.Select(x => x.G).ToList()); }

    public Task<int?> MaakGebruikerAsync(string naam, string wachtwoordHash, string rol, CancellationToken ct)
    {
        lock (slot)
        {
            if (gebruikers.Any(x => string.Equals(x.G.Naam, naam, StringComparison.OrdinalIgnoreCase))) return Task.FromResult<int?>(null);
            var id = ++volgnummer;
            gebruikers.Add((new Gebruiker(id, naam, rol, DateTimeOffset.UtcNow, null), wachtwoordHash));
            return Task.FromResult<int?>(id);
        }
    }

    public Task<bool> VerwijderGebruikerAsync(int id, CancellationToken ct)
    {
        lock (slot)
        {
            foreach (var k in sessies.Where(s => s.Value.Gebruiker == id).Select(s => s.Key).ToList()) sessies.Remove(k);
            return Task.FromResult(gebruikers.RemoveAll(x => x.G.Id == id) > 0);
        }
    }

    public Task<bool> ZetWachtwoordAsync(int id, string wachtwoordHash, CancellationToken ct)
    {
        lock (slot)
        {
            var i = gebruikers.FindIndex(x => x.G.Id == id);
            if (i < 0) return Task.FromResult(false);
            gebruikers[i] = (gebruikers[i].G, wachtwoordHash);
            foreach (var k in sessies.Where(s => s.Value.Gebruiker == id).Select(s => s.Key).ToList()) sessies.Remove(k);
            return Task.FromResult(true);
        }
    }

    public Task ZetIngelogdAsync(int id, CancellationToken ct) => Task.CompletedTask;

    public Task MaakSessieAsync(string tokenHash, int gebruikerId, DateTimeOffset verloopt, string? ip, CancellationToken ct)
    {
        lock (slot) sessies[tokenHash] = (gebruikerId, verloopt);
        return Task.CompletedTask;
    }

    public Task<Gebruiker?> SessieAsync(string tokenHash, CancellationToken ct)
    {
        lock (slot)
            return Task.FromResult(sessies.TryGetValue(tokenHash, out var s) && s.Verloopt > DateTimeOffset.UtcNow
                ? gebruikers.Select(x => x.G).FirstOrDefault(g => g.Id == s.Gebruiker) : null);
    }

    public Task VerwijderSessieAsync(string tokenHash, CancellationToken ct) { lock (slot) sessies.Remove(tokenHash); return Task.CompletedTask; }

    public Task<IReadOnlyList<ApiSleutel>> SleutelsAsync(CancellationToken ct) { lock (slot) return Task.FromResult<IReadOnlyList<ApiSleutel>>(sleutels.Select(x => x.S).ToList()); }

    public Task<ApiSleutel?> SleutelOpHashAsync(string hash, CancellationToken ct) { lock (slot) return Task.FromResult<ApiSleutel?>(sleutels.FirstOrDefault(x => x.Hash == hash).S); }

    public Task<int> MaakSleutelAsync(string naam, string voorvoegsel, string hash, string? door, DateTimeOffset? verloopt, string? toegestaneIps, int? perMinuut, CancellationToken ct)
    {
        lock (slot)
        {
            var id = ++volgnummer;
            sleutels.Add((new ApiSleutel(id, naam, voorvoegsel, DateTimeOffset.UtcNow, door, verloopt, null, toegestaneIps, perMinuut, null, 0), hash));
            return Task.FromResult(id);
        }
    }

    public Task<bool> TrekSleutelInAsync(int id, CancellationToken ct)
    {
        lock (slot)
        {
            var i = sleutels.FindIndex(x => x.S.Id == id && x.S.Ingetrokken is null);
            if (i >= 0) sleutels[i] = (sleutels[i].S with { Ingetrokken = DateTimeOffset.UtcNow }, sleutels[i].Hash);
            return Task.FromResult(i >= 0);
        }
    }

    public Task<bool> VerwijderSleutelAsync(int id, CancellationToken ct) { lock (slot) return Task.FromResult(sleutels.RemoveAll(x => x.S.Id == id) > 0); }

    public Task SchrijfGebruikAsync(IReadOnlyDictionary<int, (long Aantal, DateTimeOffset Laatst)> gebruik, CancellationToken ct) => Task.CompletedTask;

    public Task LogAsync(string? wie, string? ip, string actie, string? details, CancellationToken ct)
    {
        lock (slot) Log.Add(new(DateTimeOffset.UtcNow, wie, ip, actie, details));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<LogRegel>> LogboekAsync(int max, CancellationToken ct) { lock (slot) return Task.FromResult<IReadOnlyList<LogRegel>>(Log.AsEnumerable().Reverse().Take(max).ToList()); }
}
