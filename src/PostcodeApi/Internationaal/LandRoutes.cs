using PostcodeKern;

namespace PostcodeApi;

/// <summary>
/// Routes per land: /{country}/postcode/…, /{country}/suggest, /{country}/places, /{country}/status en /countries.
/// Voor nl zijn ze gelijk aan de bestaande routes zonder landcode (die blijven werken).
/// </summary>
public static class LandRoutes
{
    private const string Land = "{country:regex(^[a-zA-Z]{{2}}$)}";

    public static void MapLanden(this RouteGroupBuilder api)
    {
        api.MapGet("/countries", (HttpRequest req, LandService landen, Taal taal, ILogger<Program> log, CancellationToken ct) =>
            Uitvoeren(log, async () =>
            {
                var t = req.Query["lang"].ToString() is { Length: > 0 } gevraagd && taal.Bestaat(gevraagd) ? gevraagd : await taal.ActiefAsync(ct);
                return Api.Json(200, await landen.LandenAsync(t, ct));
            }));

        api.MapGet($"/{Land}/postcode/{{postcode}}/{{houseNumber}}/{{houseNumberAddition?}}",
            (string country, string postcode, string houseNumber, string? houseNumberAddition, AdresService nl, LandService landen,
                ILogger<Program> log, CancellationToken ct) =>
                Uitvoeren(log, async () =>
                {
                    object? adres = IsNl(country)
                        ? await nl.ZoekAsync(postcode, houseNumber, houseNumberAddition, ct)
                        : await landen.ZoekAsync(country.ToLowerInvariant(), postcode, houseNumber, houseNumberAddition, ct);
                    return adres is null ? Api.Json(404, new Melding("Address not found")) : Api.Json(200, adres);
                }));

        api.MapGet($"/{Land}/suggest", (string country, HttpRequest req, ZoekService nl, LandService landen, ILogger<Program> log, CancellationToken ct) =>
            Uitvoeren(log, async () => Api.Json(200, IsNl(country)
                ? await nl.SuggestAsync(req.Query["q"], req.Query["limit"], ct)
                : await landen.SuggestAsync(country.ToLowerInvariant(), req.Query["q"], req.Query["limit"], ct))));

        api.MapGet($"/{Land}/places", (string country, HttpRequest req, ZoekService nl, LandService landen, ILogger<Program> log, CancellationToken ct) =>
            Uitvoeren(log, async () => Api.Json(200, IsNl(country)
                ? await nl.PlaatsenAsync(req.Query["q"], req.Query["limit"], ct)
                : await landen.PlaatsenAsync(country.ToLowerInvariant(), req.Query["q"], req.Query["limit"], ct))));

        api.MapGet($"/{Land}/status", (string country, AdresService nl, LandService landen, ILogger<Program> log, CancellationToken ct) =>
            Uitvoeren(log, async () => Api.Json(200, IsNl(country)
                ? await nl.StatusAsync(ct)
                : await landen.StatusAsync(country.ToLowerInvariant(), ct))));
    }

    /// <summary>Talen van de pagina's: welke er zijn en welke geldt (zonder inloggen: ook het inlogscherm is vertaald).</summary>
    public static void MapTalen(this WebApplication app)
    {
        app.MapGet("/taal", async (Taal taal, CancellationToken ct) =>
            Results.Ok(new { taal = await taal.ActiefAsync(ct), talen = taal.Talen() }));

        app.MapGet("/talen/{code:regex(^[a-z-]{{2,8}}$)}.json", (string code, Taal taal) =>
            taal.Bestaat(code) ? Results.Ok(taal.Woorden(code)) : Results.NotFound());
    }

    private static bool IsNl(string country) => string.Equals(country, Landen.Nederland, StringComparison.OrdinalIgnoreCase);

    private static Task<IResult> Uitvoeren(ILogger log, Func<Task<IResult>> actie) => Api.Uitvoeren(log, async () =>
    {
        try
        {
            return await actie();
        }
        catch (LandOnbekendException ex)
        {
            return Api.Json(404, new Melding(ex.Message));
        }
    });
}
