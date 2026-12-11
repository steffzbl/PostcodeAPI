using PostcodeKern;

namespace PostcodeApi;

public sealed record DatabaseTaakAntwoord(long Id, string Type, string Status, bool Force, string? RequestedBy, DateTimeOffset Created,
    DateTimeOffset? Started, DateTimeOffset? Finished, string? Progress);

public sealed record DatabaseAntwoord
{
    public required string Country { get; init; }
    public required string Name { get; init; }
    public required bool Loaded { get; init; }
    public required long Count { get; init; }
    /// <summary>Datum van de geladen bron (zoals de bron hem noemt: JJJJ-MM-DD of de Last-Modified van het bestand).</summary>
    public required string? SourceDate { get; init; }
    public required DateTimeOffset? LoadedAt { get; init; }
    /// <summary>Nieuwste datum bij de bron, bij de laatste controle van de lader-dienst (elke 6 uur).</summary>
    public required string? LatestSourceDate { get; init; }
    public required DateTimeOffset? CheckedAt { get; init; }
    public required bool UpdateAvailable { get; init; }
    public required DateTimeOffset? NextScheduledUpdate { get; init; }
    public required DatabaseTaakAntwoord? LastTask { get; init; }
}

public sealed record UpdateVerzoek(bool Force);

/// <summary>
/// Databasestatus en bijwerken via de API, voor andere systemen met een API-sleutel. Staat standaard uit; de
/// beheerder zet het aan (alleen lezen, of lezen en bijwerken). Uit = 404, zodat niemand ziet dat het bestaat.
/// Bijwerken mag alleen met een API-sleutel (niet met de sessie van de testpagina) en levert een taak voor de
/// lader-dienst op; de voortgang staat in GET /databases/tasks/{id}.
/// </summary>
public static class ApiDatabases
{
    private const string Land = "{country:regex(^[a-zA-Z]{{2}}$)}";

    public static void MapApiDatabases(this RouteGroupBuilder api)
    {
        api.MapGet("/databases", async (HttpContext http, IDatabaseBeheer beheer, Taal taal, CancellationToken ct) =>
        {
            if (await Stand(beheer, ct) == DatabaseTabellen.ApiUit) return NietGevonden();
            var t = http.Request.Query["lang"].ToString() is { Length: > 0 } gevraagd && taal.Bestaat(gevraagd) ? gevraagd : await taal.ActiefAsync(ct);
            return Api.Json(200, Overzicht(await beheer.StatusAsync(ct), t));
        });

        api.MapGet("/databases/tasks/{id:long}", async (long id, IDatabaseBeheer beheer, CancellationToken ct) =>
        {
            if (await Stand(beheer, ct) == DatabaseTabellen.ApiUit) return NietGevonden();
            return await beheer.TaakAsync(id, ct) is { } taak ? Api.Json(200, Taak(taak)) : Api.Json(404, new Melding("Task not found"));
        });

        api.MapPost($"/databases/{Land}/update", async (string country, UpdateVerzoek? v, HttpContext http, IDatabaseBeheer beheer, Toegang toegang,
            IBeheerOpslag opslag, CancellationToken ct) =>
        {
            var stand = await Stand(beheer, ct);
            if (stand == DatabaseTabellen.ApiUit) return NietGevonden();
            if (stand != DatabaseTabellen.ApiBijwerken) return Api.Json(403, new Melding("Updating via the API is not enabled"));
            if (http.Items[Beveiliging.SleutelItem] is not ApiSleutel sleutel) return Api.Json(403, new Melding("Updating requires an API key"));
            if (Landen.Zoek(country) is not { } land) return Api.Json(404, new Melding("Country not supported"));
            if (!toegang.Binnen($"api-update:{sleutel.Id}", 10)) return Beveiliging.TeVeel(http);

            var door = $"api: {sleutel.Naam}";
            var id = await beheer.NieuweTaakAsync(land.Code, DatabaseTabellen.Laden, v?.Force ?? false, door, ct);
            if (id is null) return Api.Json(409, new Melding("A task for this database is already waiting or running"));
            await opslag.LogAsync(door, Beveiliging.IpVan(http), $"taak: {DatabaseTabellen.Laden}", $"{land.Code}{(v?.Force == true ? " (opnieuw)" : "")} #{id}", ct);
            http.Response.Headers.Location = $"/databases/tasks/{id}";
            return Api.Json(202, new { taskId = id, status = DatabaseTabellen.Wacht });
        });
    }

    public static IReadOnlyList<DatabaseAntwoord> Overzicht(RuweStatus s, string taal) => Landen.Alle.Select(l =>
    {
        var geladen = s.Geladen.GetValueOrDefault(l.Code);
        var bron = s.Bronstand.GetValueOrDefault(l.Code);
        var planning = s.Planning.GetValueOrDefault(l.Code);
        return new DatabaseAntwoord
        {
            Country = l.Code,
            Name = l.Naam(taal),
            Loaded = geladen is not null,
            Count = geladen?.Aantal ?? 0,
            SourceDate = geladen?.BronDatum,
            LoadedAt = geladen?.GeladenOp,
            LatestSourceDate = bron?.Nieuwste,
            CheckedAt = bron?.Gecontroleerd,
            UpdateAvailable = geladen is not null && bron?.Nieuwste is not null
                              && (geladen.BronDatum is null || string.CompareOrdinal(bron.Nieuwste, geladen.BronDatum) > 0),
            NextScheduledUpdate = planning?.Planning.Frequentie is null or Planning.Uit ? null : planning.Volgende,
            LastTask = s.LaatsteTaak.GetValueOrDefault(l.Code) is { } taak ? Taak(taak) : null,
        };
    }).ToList();

    private static DatabaseTaakAntwoord Taak(TaakRij t) =>
        new(t.Id, t.Soort, t.Status, t.Forceer, t.Door, t.Aangemaakt, t.Gestart, t.Klaar, t.Voortgang);

    private static async Task<string> Stand(IDatabaseBeheer beheer, CancellationToken ct)
    {
        var s = await beheer.InstellingAsync(DatabaseTabellen.InstellingApiDatabases, ct);
        return s is DatabaseTabellen.ApiLezen or DatabaseTabellen.ApiBijwerken ? s : DatabaseTabellen.ApiUit;
    }

    private static IResult NietGevonden() => Api.Json(404, new Melding("Not found"));
}
