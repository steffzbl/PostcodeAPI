// PostcodeLader – laadt de BAG (PDOK bag-light.gpkg) in PostgreSQL voor de PostcodeAPI (Docker-versie).
//
//   bijwerken [--forceer] [--verwijder-na-laden]
//       Maandelijks: downloadt bag-light.gpkg als PDOK een nieuwere stand heeft dan de geladen stand, en laadt die.
//   download [--url <url>] [--gpkg <pad>]
//       Alleen downloaden (± 7,8 GB; hervat een afgebroken download).
//   laad [--gpkg <pad>] [--provincie <naam>] [--bron-datum <tekst>] [--min-aantal 9000000]
//        [--steekproef 2513AA-1,1012JS-1,9901AD-6] [--min-plaatsen 2000] [--min-straten 100000] [--offline] [--forceer]
//       Laadt alle adressen in een nieuwe stand (schema) en maakt die actief na controle.
//       Met --provincie (bijv. Utrecht) alleen die provincie: klein laden zonder 9 miljoen-controle.
//   test [--gpkg <pad>] [--offline] [--forceer]
//       Maakt een klein test-GeoPackage (± 300 adressen) en laadt dat: de hele route zonder 7,8 GB.
//   maak-testgpkg [--gpkg <pad>]    tel [--gpkg <pad>] [--provincie <naam>]    status    terugdraaien
//   dienst
//       Vaste dienst voor de beheerpagina: laadt, werkt bij en verwijdert landen (taken in public.taken), voert de
//       planning uit, controleert elke 6 uur de bronnen en meldt de schijfruimte. Landen en bronnen: config/landen.json.
//   lees <land> <bestand> [<bestand> …]
//       Leest gedownloade bronbestanden van een land zonder database (controle van de lezer).
//
// Database: omgevingsvariabele ConnectionStrings__Postgres (of --db). Map voor downloads: BAG_MAP (standaard /data).
// --offline: gemeenten/provincies uit de ingebouwde testlijst in plaats van de PDOK Locatieserver (alleen voor test).

using System.Diagnostics;
using Npgsql;
using PostcodeKern;
using PostcodeLader;

var opdracht = args.FirstOrDefault();
var opties = LeesOpties(args.Skip(1).ToArray());
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
void Log(string s) => Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss}] {s}");

var map = Environment.GetEnvironmentVariable("BAG_MAP") is { Length: > 0 } m0 ? m0 : "/data";
var url = opties.GetValueOrDefault("url") ?? Environment.GetEnvironmentVariable("BAG_URL") ?? Downloader.StandaardUrl;
bool Vlag(string naam) => opties.ContainsKey(naam);

try
{
    switch (opdracht)
    {
        case "download":
        {
            using var http = Http();
            await new Downloader(http, Log).HaalAsync(url, opties.GetValueOrDefault("gpkg") ?? Path.Combine(map, "bag-light.gpkg"), stop.Token);
            return 0;
        }
        case "bijwerken":
        {
            using var http = Http();
            var downloader = new Downloader(http, Log);
            var opslag = await Opslag();
            var meta = await opslag.HaalMetaAsync(stop.Token);
            var (bronDatum, grootte) = await downloader.KopAsync(url, stop.Token);
            Log($"BAG-bestand bij PDOK: {bronDatum} ({grootte / 1e9:F1} GB). Geladen: {meta?.BronDatum ?? "niets"}.");
            if (meta?.BronDatum == bronDatum && !Vlag("forceer"))
            {
                Log("Al geladen; niets te doen (gebruik --forceer om toch te laden).");
                return 0;
            }
            var pad = opties.GetValueOrDefault("gpkg") ?? Path.Combine(map, "bag-light.gpkg");
            (pad, bronDatum) = await downloader.HaalAsync(url, pad, stop.Token);
            await Laad(opslag, pad, bronDatum, provincie: null);
            if (Vlag("verwijder-na-laden"))
            {
                File.Delete(pad);
                File.Delete(pad + ".bron");
                Log($"{pad} verwijderd.");
            }
            return 0;
        }
        case "laad":
        {
            var pad = opties.GetValueOrDefault("gpkg") ?? Path.Combine(map, "bag-light.gpkg");
            await Laad(await Opslag(), pad, opties.GetValueOrDefault("bron-datum") ?? Downloader.LokaleBronDatum(pad), opties.GetValueOrDefault("provincie"));
            return 0;
        }
        case "maak-testgpkg":
        {
            var pad = opties.GetValueOrDefault("gpkg") ?? Path.Combine(map, "test-bag.gpkg");
            Log($"Test-GeoPackage {pad}: {TestGpkg.Maak(pad)} objecten.");
            return 0;
        }
        case "test":
        {
            var pad = opties.GetValueOrDefault("gpkg") ?? Path.Combine(map, "test-bag.gpkg");
            Log($"Test-GeoPackage {pad}: {TestGpkg.Maak(pad)} objecten (testgegevens, niet de echte BAG).");
            await Laad(await Opslag(), pad, "testgegevens", provincie: null, klein: true);
            return 0;
        }
        case "tel":
        {
            // Droge run: hele laadroute (lezen, ontdubbelen, zoektabellen, controles) zonder database
            var pad = opties.GetValueOrDefault("gpkg") ?? Path.Combine(map, "bag-light.gpkg");
            var provincie = opties.GetValueOrDefault("provincie");
            var lezer = new GpkgLezer(pad, await Gemeenten());
            var laadOpties = LaadOpties(klein: provincie is not null);
            var opslag = new DroogOpslag(laadOpties.Steekproef);
            var klok = Stopwatch.StartNew();
            var resultaat = await new Lader(opslag, Log).LaadAsync(Filter(lezer.Lees(), provincie), laadOpties, stop.Token);
            Log($"Droge run geslaagd: {resultaat.Aantal:N0} adressen, {resultaat.Partities:N0} postcodes, {resultaat.Plaatsen:N0} woonplaatsen, " +
                $"{resultaat.Straten:N0} straten, {resultaat.Dubbel:N0} dubbel, {lezer.Overgeslagen:N0} overgeslagen (status/ongeldig), " +
                $"{lezer.OnbekendeGemeente:N0} zonder provincie ({klok.Elapsed.TotalMinutes:F1} min).");
            return 0;
        }
        case "status":
        {
            var opslag = await Opslag();
            var meta = await opslag.HaalMetaAsync(stop.Token);
            Log(meta is null
                ? "Nog niets geladen."
                : $"Actief: {meta.ActieveTabel} ({meta.Aantal:N0} adressen, bron {meta.BronDatum ?? "onbekend"}, geladen {meta.GeladenOp:yyyy-MM-dd HH:mm} UTC). Vorige: {meta.VorigeTabel ?? "geen"}.");
            Log($"Standen in de database: {string.Join(", ", await opslag.StandenAsync(stop.Token))}");
            var lokaal = Path.Combine(map, "bag-light.gpkg");
            if (File.Exists(lokaal)) Log($"Lokaal bestand: {lokaal} ({new FileInfo(lokaal).Length / 1e9:F1} GB, stand {Downloader.LokaleBronDatum(lokaal) ?? "onbekend"}).");
            return 0;
        }
        case "dienst":
        {
            // Vaste dienst: taken van de beheerpagina, planning, controle van de bronnen en schijfruimte
            var verbinding = opties.GetValueOrDefault("db") ?? Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? throw new ArgumentException("Geen database: zet ConnectionStrings__Postgres of geef --db.");
            await using var db = new NpgsqlDataSourceBuilder(ZonderKerberos(verbinding)).Build();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();
            await new Dienst(db, map, Log).DraaiAsync(stop.Token);
            return 0;
        }
        case "lees":
        {
            // Controle van een lezer op gedownloade bestanden, zonder database: lees <land> <bestand> [<bestand> …]
            var land = PostcodeKern.Landen.Zoek(args.ElementAtOrDefault(1)) ?? throw new ArgumentException("Gebruik: lees <land> <bestand> [<bestand> …]");
            var bron = PostcodeLader.Internationaal.Bronnen.Voor(land) ?? throw new ArgumentException($"Geen lezer voor {land.Code}.");
            var klok = Stopwatch.StartNew();
            long n = 0;
            var regio = new Dictionary<string, long>();
            foreach (var a in bron.Lees(args.Skip(2).Where(x => !x.StartsWith("--")).ToList(), Log))
            {
                if (n++ < 5 || n % 1_000_000 == 0) Log($"{n:N0}: {a}");
                regio[a.Regio ?? "-"] = regio.GetValueOrDefault(a.Regio ?? "-") + 1;
            }
            Log($"{land.Code}: {n:N0} adressen in {klok.Elapsed.TotalMinutes:F1} min. Per regio: " +
                string.Join(", ", regio.OrderByDescending(x => x.Value).Take(20).Select(x => $"{x.Key} {x.Value:N0}")));
            return 0;
        }
        case "terugdraaien":
        {
            await new Lader(await Opslag(), Log).TerugdraaienAsync(stop.Token);
            Log("De API ziet de wijziging binnen een halve minuut (Opslag__MetaSeconden).");
            return 0;
        }
        default:
            Console.Error.WriteLine("Gebruik: PostcodeLader bijwerken|download|laad|test|maak-testgpkg|tel|status|terugdraaien|dienst|lees [opties] (zie README)");
            return 2;
    }
}
catch (Exception ex) when (ex is not OperationCanceledException)
{
    Console.Error.WriteLine($"FOUT: {ex.Message}");
    Console.Error.WriteLine(ex);
    return 1;
}

async Task Laad(IBagOpslag opslag, string pad, string? bronDatum, string? provincie, bool klein = false)
{
    if (!File.Exists(pad)) throw new FileNotFoundException($"GeoPackage {pad} niet gevonden. Eerst 'download' (vol) of 'test' (klein).");
    klein |= provincie is not null;
    if (klein && !Vlag("forceer") && await opslag.HaalMetaAsync(stop.Token) is { Aantal: >= 1_000_000 } actief)
        throw new InvalidOperationException(
            $"De actieve stand {actief.ActieveTabel} heeft {actief.Aantal:N0} adressen; een kleine lading zou die vervangen. Gebruik --forceer als dat de bedoeling is.");

    var lezer = new GpkgLezer(pad, await Gemeenten());
    var laadOpties = LaadOpties(klein) with { BronDatum = provincie is null ? bronDatum : $"{bronDatum} (alleen {provincie})" };
    var klok = Stopwatch.StartNew();
    var resultaat = await new Lader(opslag, Log).LaadAsync(Filter(lezer.Lees(), provincie), laadOpties, stop.Token);
    Log($"Klaar in {klok.Elapsed.TotalMinutes:F1} min: {resultaat.Aantal:N0} adressen in {resultaat.Tabel}, {resultaat.Plaatsen:N0} woonplaatsen, " +
        $"{resultaat.Straten:N0} straten, {resultaat.Dubbel:N0} dubbel. Overgeslagen (status/ongeldig): {lezer.Overgeslagen:N0}. " +
        $"Zonder gemeente/provincie: {lezer.OnbekendeGemeente:N0}.");
    if (lezer.OnbekendeGemeente > 0)
        Log($"WAARSCHUWING: {lezer.OnbekendeGemeente:N0} adressen zonder provincie (gemeentecode onbekend bij PDOK).");
    if (lezer.NieuweAchtervoegsels.Count > 0)
        Log($"WAARSCHUWING: woonplaatsen met achtervoegsel zonder roepnaam (vul Roepnamen.cs aan): {string.Join(", ", lezer.NieuweAchtervoegsels)}");
}

LaadOpties LaadOpties(bool klein) => new()
{
    MinAantal = opties.TryGetValue("min-aantal", out var a) ? long.Parse(a) : klein ? 1 : 9_000_000,
    Steekproef = opties.TryGetValue("steekproef", out var s)
        ? s.Split(',', StringSplitOptions.RemoveEmptyEntries)
        : klein && opdracht != "test" ? [] : ["2513AA-1", "1012JS-1", "9901AD-6"],
    MinPlaatsen = opties.TryGetValue("min-plaatsen", out var p) ? int.Parse(p) : klein ? 1 : 2_000,
    MinStraten = opties.TryGetValue("min-straten", out var st) ? int.Parse(st) : klein ? 1 : 100_000,
};

static IEnumerable<Adres> Filter(IEnumerable<Adres> adressen, string? provincie) =>
    provincie is null
        ? adressen
        : adressen.Where(a => string.Equals(a.Provincie, provincie, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(Roepnamen.Provincie(a.Provincie).Naam, provincie, StringComparison.OrdinalIgnoreCase));

async Task<IReadOnlyDictionary<string, Gemeente>> Gemeenten()
{
    if (Vlag("offline"))
    {
        Log($"Offline: {TestGpkg.Gemeenten.Count} gemeenten uit de ingebouwde testlijst.");
        return TestGpkg.Gemeenten;
    }
    using var http = Http(TimeSpan.FromMinutes(1));
    var gemeenten = await new PdokGemeenteBron(http).HaalAsync(stop.Token);
    Log($"{gemeenten.Count} gemeenten met provincie opgehaald (PDOK Locatieserver).");
    return gemeenten;
}

async Task<PgOpslag> Opslag()
{
    var verbinding = opties.GetValueOrDefault("db") ?? Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
        ?? throw new ArgumentException("Geen database: zet ConnectionStrings__Postgres of geef --db.");
    var db = new NpgsqlDataSourceBuilder(ZonderKerberos(verbinding)).Build();
    // De database kan net gestart zijn (docker compose): even wachten
    for (var poging = 1; ; poging++)
    {
        try
        {
            await using var c = await db.OpenConnectionAsync(stop.Token);
            return new PgOpslag(db);
        }
        catch (NpgsqlException) when (poging < 30)
        {
            Log("Database nog niet bereikbaar, opnieuw over 2 s...");
            await Task.Delay(2000, stop.Token);
        }
    }
}

static HttpClient Http(TimeSpan? timeout = null)
{
    var http = new HttpClient { Timeout = timeout ?? Timeout.InfiniteTimeSpan };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("PostcodeLader/1.0");
    return http;
}

static Dictionary<string, string> LeesOpties(string[] a)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < a.Length; i++)
    {
        if (!a[i].StartsWith("--")) continue;
        var naam = a[i][2..];
        d[naam] = i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[++i] : "true";
    }
    return d;
}

// Npgsql probeert standaard GSSAPI/Kerberos; de .NET-images hebben libgssapi_krb5 niet en melden dat bij elke start.
// Niet nodig voor wachtwoord-login: uitzetten, tenzij de verbindingstekst er zelf iets over zegt.
static string ZonderKerberos(string verbinding)
{
    var b = new NpgsqlConnectionStringBuilder(verbinding);
    if (!verbinding.Contains("Gss", StringComparison.OrdinalIgnoreCase)) b.GssEncryptionMode = GssEncryptionMode.Disable;
    return b.ConnectionString;
}
