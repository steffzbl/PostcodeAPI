// PostcodeAPI (Docker) – adres bij postcode en huisnummer, en zoeken zonder postcode, uit een eigen kopie van de BAG
// in PostgreSQL. Aanroepen alleen met een API-sleutel (header X-Api-Key) of als ingelogde gebruiker van de testpagina.
//
//   GET /postcode/{postcode}/{houseNumber}[/{houseNumberAddition}]
//   GET /places?q=&limit=            GET /streets?cityCode=&q=&limit=
//   GET /address?cityCode=&street=&houseNumber=&houseNumberAddition=
//   GET /suggest?q=&limit=           GET /status
//   GET /                            testpagina (wwwroot/index.html, na inloggen)
//   GET /beheer                      beheer: API-sleutels, gebruikers, logboek, updates (zie PostcodeApp en Beheer)

using Npgsql;
using PostcodeApi;

// Docker-healthcheck (het aspnet-image heeft geen curl): leeft de webserver? /gezond werkt ook zonder login en zonder https.
if (args.Contains("--healthcheck"))
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    var poort = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080").Split(';', ',')[0];
    try { Environment.Exit((await http.GetAsync($"http://localhost:{poort}/gezond")).IsSuccessStatusCode ? 0 : 1); }
    catch { Environment.Exit(1); }
}

PostcodeApp.Bouw(WebApplication.CreateBuilder(args)).Run();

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

