using System.Threading.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace PostcodeApi;

public sealed class BeveiligingOptions
{
    public const string Sectie = "Beveiliging";

    /// <summary>Hoe lang een inlogsessie geldig is (vast, niet verlengd bij gebruik).</summary>
    public int SessieUren { get; set; } = 8;
    /// <summary>Standaard maximum aantal aanroepen per minuut per API-sleutel (per sleutel aan te passen).</summary>
    public int SleutelPerMinuut { get; set; } = 600;
    /// <summary>Maximum aantal aanroepen per minuut vanaf de testpagina, per ingelogde gebruiker.</summary>
    public int SessiePerMinuut { get; set; } = 300;
    /// <summary>Na zoveel mislukte inlogpogingen op een naam wordt die naam tijdelijk geblokkeerd.</summary>
    public int InlogPogingen { get; set; } = 5;
    public int BlokkeerMinuten { get; set; } = 15;
    /// <summary>
    /// Alleen https: de cookie gaat alleen over https, en aanvragen over gewoon http worden geweigerd (behalve /gezond
    /// voor de healthcheck). Zet aan als de API achter een https-proxy staat.
    /// </summary>
    public bool AlleenHttps { get; set; }
    /// <summary>
    /// IP-adressen van vertrouwde reverse proxy's (komma-gescheiden, bijv. 192.168.4.2). Alleen van hen worden
    /// X-Forwarded-For en X-Forwarded-Proto overgenomen, zodat het echte IP-adres en https bekend zijn.
    /// </summary>
    public string? Proxies { get; set; }
}

/// <summary>Eenmalige instelcode zolang er nog geen gebruiker is (staat alleen in het containerlog).</summary>
public sealed class Instelling
{
    public string? Code { get; set; }
}

/// <summary>Controle van API-sleutels en sessies, rate-limits, inlogblokkade en het bijhouden van sleutelgebruik.</summary>
public sealed class Toegang(IBeheerOpslag opslag, IMemoryCache cache, IOptions<BeveiligingOptions> opties)
{
    public const string SessieCookie = "pc_sessie";
    private const string GebruikerItem = "pc.gebruiker";

    private int versie;
    private readonly Lock slot = new();
    private Dictionary<int, (long Aantal, DateTimeOffset Laatst)> gebruik = [];

    private readonly PartitionedRateLimiter<string> limieten = PartitionedRateLimiter.Create<string, string>(sleutel =>
        RateLimitPartition.GetFixedWindowLimiter(sleutel, k => new FixedWindowRateLimiterOptions
        {
            PermitLimit = int.Parse(k[(k.LastIndexOf('|') + 1)..]),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));

    public BeveiligingOptions Opties => opties.Value;

    /// <summary>Na een wijziging aan sleutels, sessies of gebruikers: alles wat in het geheugen staat vervalt meteen.</summary>
    public void Vernieuw() => Interlocked.Increment(ref versie);

    /// <summary>Telt één aanroep voor <paramref name="wie"/>; false als het maximum per minuut bereikt is.</summary>
    public bool Binnen(string wie, int perMinuut)
    {
        using var lease = limieten.AttemptAcquire($"{wie}|{Math.Max(1, perMinuut)}");
        return lease.IsAcquired;
    }

    public async Task<ApiSleutel?> SleutelAsync(string sleutel, CancellationToken ct)
    {
        var hash = Geheimen.Hash(sleutel);
        var naam = $"sleutel:{Volatile.Read(ref versie)}:{hash}";
        if (cache.TryGetValue(naam, out ApiSleutel? gevonden)) return gevonden;
        gevonden = await opslag.SleutelOpHashAsync(hash, ct);
        if (gevonden is not null) cache.Set(naam, gevonden, TimeSpan.FromSeconds(30));    // onbekende sleutels niet onthouden
        return gevonden;
    }

    /// <summary>De ingelogde gebruiker bij deze aanvraag (sessiecookie), of null.</summary>
    public async Task<Gebruiker?> GebruikerAsync(HttpContext http)
    {
        if (http.Items.TryGetValue(GebruikerItem, out var bekend)) return bekend as Gebruiker;
        Gebruiker? gebruiker = null;
        if (http.Request.Cookies.TryGetValue(SessieCookie, out var token) && token is { Length: > 30 and < 100 })
        {
            var hash = Geheimen.Hash(token);
            var naam = $"sessie:{Volatile.Read(ref versie)}:{hash}";
            if (!cache.TryGetValue(naam, out gebruiker))
            {
                gebruiker = await opslag.SessieAsync(hash, http.RequestAborted);
                if (gebruiker is not null) cache.Set(naam, gebruiker, TimeSpan.FromSeconds(30));
            }
        }
        http.Items[GebruikerItem] = gebruiker;
        return gebruiker;
    }

    public void Tel(int sleutelId)
    {
        lock (slot)
        {
            gebruik.TryGetValue(sleutelId, out var oud);
            gebruik[sleutelId] = (oud.Aantal + 1, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>Het gebruik sinds de vorige keer, om weg te schrijven.</summary>
    public Dictionary<int, (long Aantal, DateTimeOffset Laatst)> HaalGebruik()
    {
        lock (slot)
        {
            var oud = gebruik;
            gebruik = [];
            return oud;
        }
    }

    // ---- Inlogblokkade per naam (naast de limiet per IP-adres)

    private static string BlokNaam(string naam) => "inlog:" + naam.Trim().ToLowerInvariant();

    public bool Geblokkeerd(string naam) =>
        cache.TryGetValue(BlokNaam(naam), out int fouten) && fouten >= opties.Value.InlogPogingen;

    public void Mislukt(string naam)
    {
        cache.TryGetValue(BlokNaam(naam), out int fouten);
        cache.Set(BlokNaam(naam), fouten + 1, TimeSpan.FromMinutes(opties.Value.BlokkeerMinuten));
    }

    public void Gelukt(string naam) => cache.Remove(BlokNaam(naam));

    public CookieOptions CookieOpties(HttpContext http, DateTimeOffset? verloopt) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = http.Request.IsHttps || opties.Value.AlleenHttps,
        Path = "/",
        Expires = verloopt,
        IsEssential = true,
    };
}

/// <summary>Maakt bij de start de tabellen aan, toont zo nodig de instelcode en schrijft het sleutelgebruik weg.</summary>
public sealed class BeheerStart(IBeheerOpslag opslag, IDatabaseBeheer databases, Instelling instelling, Toegang toegang, ILogger<BeheerStart> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await opslag.InitAsync(ct);
                await databases.InitAsync(ct);
                if (await opslag.AantalGebruikersAsync(ct) == 0)
                {
                    instelling.Code = Geheimen.NieuweInstelcode();
                    log.LogWarning("Er is nog geen beheerder. Open /beheer en gebruik instelcode {Code} (geldig tot de volgende herstart).",
                        instelling.Code);
                }
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Beheertabellen nog niet klaar ({Fout}); opnieuw over 5 s.", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(ct)) await SchrijfGebruik(ct);
        }
        catch (OperationCanceledException)
        {
            await SchrijfGebruik(CancellationToken.None);
        }
    }

    private async Task SchrijfGebruik(CancellationToken ct)
    {
        var gebruik = toegang.HaalGebruik();
        try
        {
            await opslag.SchrijfGebruikAsync(gebruik, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("Sleutelgebruik niet weggeschreven: {Fout}", ex.Message);
        }
    }
}
