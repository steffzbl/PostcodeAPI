// PostcodeAPI (Docker) – adres bij postcode en huisnummer, en zoeken zonder postcode, uit een eigen kopie van de BAG
// in PostgreSQL. Geen beveiliging (geen keys) en CORS open: bedoeld voor een intern netwerk of achter een eigen proxy.
//
//   GET /postcode/{postcode}/{houseNumber}[/{houseNumberAddition}]
//   GET /places?q=&limit=            GET /streets?cityCode=&q=&limit=
//   GET /address?cityCode=&street=&houseNumber=&houseNumberAddition=
//   GET /suggest?q=&limit=           GET /status
//   GET /                            testpagina (wwwroot/index.html)

using Npgsql;
using PostcodeApi;

// Docker-healthcheck (het aspnet-image heeft geen curl): leeft de webserver? /status kan 503 geven zolang er niets geladen is.
if (args.Contains("--healthcheck"))
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    var poort = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080").Split(';', ',')[0];
    try { Environment.Exit((await http.GetAsync($"http://localhost:{poort}/")).IsSuccessStatusCode ? 0 : 1); }
    catch { Environment.Exit(1); }
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddMemoryCache();
builder.Services.Configure<OpslagOptions>(builder.Configuration.GetSection(OpslagOptions.Sectie));
builder.Services.AddSingleton(_ => new NpgsqlDataSourceBuilder(Api.ZonderKerberos(
        builder.Configuration.GetConnectionString("Postgres")
        ?? throw new InvalidOperationException("ConnectionStrings__Postgres ontbreekt.")))
    .Build());
builder.Services.AddSingleton<IAdresBron, PgAdresBron>();
builder.Services.AddSingleton<AdresService>();
builder.Services.AddSingleton<ZoekService>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

var app = builder.Build();

app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/postcode/{postcode}/{houseNumber}/{houseNumberAddition?}",
    (string postcode, string houseNumber, string? houseNumberAddition, AdresService service, ILogger<Program> log, CancellationToken ct) =>
        Api.Uitvoeren(log, async () => await service.ZoekAsync(postcode, houseNumber, houseNumberAddition, ct) is { } adres
            ? Api.Json(200, adres)
            : Api.Json(404, new Melding("Address not found"))));

app.MapGet("/places", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
    Api.Uitvoeren(log, async () => Api.Json(200, await zoek.PlaatsenAsync(req.Query["q"], req.Query["limit"], ct))));

app.MapGet("/streets", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
    Api.Uitvoeren(log, async () => await zoek.StratenAsync(req.Query["cityCode"], req.Query["q"], req.Query["limit"], ct) is { } straten
        ? Api.Json(200, straten)
        : Api.Json(404, new Melding("City not found"))));

app.MapGet("/address", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
    Api.Uitvoeren(log, async () => await zoek.AdresAsync(req.Query["cityCode"], req.Query["street"], req.Query["houseNumber"],
            req.Query["houseNumberAddition"], ct) is { } adres
        ? Api.Json(200, adres)
        : Api.Json(404, new Melding("Address not found"))));

app.MapGet("/suggest", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
    Api.Uitvoeren(log, async () => Api.Json(200, await zoek.SuggestAsync(req.Query["q"], req.Query["limit"], ct))));

app.MapGet("/status", (AdresService service, ILogger<Program> log, CancellationToken ct) =>
    Api.Uitvoeren(log, async () => Api.Json(200, await service.StatusAsync(ct))));

app.Run();

/// <summary>Foutafhandeling en JSON: 400/404/503 met {"message": …}.</summary>
internal static class Api
{
    // Npgsql probeert standaard GSSAPI/Kerberos; de .NET-images hebben libgssapi_krb5 niet en melden dat bij elke start.
    // Niet nodig voor wachtwoord-login: uitzetten, tenzij de verbindingstekst er zelf iets over zegt.
    public static string ZonderKerberos(string verbinding)
    {
        var b = new NpgsqlConnectionStringBuilder(verbinding);
        if (!verbinding.Contains("Gss", StringComparison.OrdinalIgnoreCase)) b.GssEncryptionMode = GssEncryptionMode.Disable;
        return b.ConnectionString;
    }

    public static IResult Json(int status, object inhoud) => Results.Json(inhoud, JsonOpties.Standaard, statusCode: status);

    public static async Task<IResult> Uitvoeren(ILogger log, Func<Task<IResult>> actie)
    {
        try
        {
            return await actie();
        }
        catch (ValidatieException ex)
        {
            return Json(400, new Melding(ex.Message));
        }
        catch (GeenDataException ex)
        {
            log.LogWarning("Geen BAG-stand: {Melding}", ex.Message);
            return Json(503, new Melding("Service unavailable"));
        }
        catch (BronException ex)
        {
            log.LogError(ex, "Database niet bruikbaar");
            return Json(503, new Melding("Service unavailable"));
        }
    }
}

public partial class Program;

