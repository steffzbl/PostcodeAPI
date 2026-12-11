using PostcodeKern;

namespace PostcodeApi;

public sealed record LadenVerzoek(bool Forceer);
public sealed record PlanningVerzoek(string? Frequentie, int? Dag, int? Maand, int? Uur);
public sealed record InstellingenVerzoek(string? Taal, bool? DownloadsVerwijderen, string? ApiDatabases);

/// <summary>
/// Beheer van de databases per land: laden/bijwerken, verwijderen, planning, taken en instellingen. Het echte werk
/// doet de lader-dienst (taken in public.taken); deze endpoints zetten alleen taken klaar en tonen de status.
/// </summary>
public static class BeheerDatabases
{
    /// <summary>De lader-dienst geldt als actief als hij in de laatste twee minuten iets gemeld heeft.</summary>
    public static readonly TimeSpan DienstStil = TimeSpan.FromMinutes(2);
    public const string AlleLanden = "*";

    public static void MapDatabases(this RouteGroupBuilder b)
    {
        b.MapGet("/databases", async (IDatabaseBeheer beheer, Taal taal, CancellationToken ct) =>
        {
            var status = await beheer.StatusAsync(ct);
            var t = await taal.ActiefAsync(ct);
            var weg = await beheer.InstellingAsync(DatabaseTabellen.InstellingDownloadsWeg, ct) != "nee";
            var gekozenTaal = await beheer.InstellingAsync(DatabaseTabellen.InstellingTaal, ct);
            var apiDatabases = await beheer.InstellingAsync(DatabaseTabellen.InstellingApiDatabases, ct) ?? DatabaseTabellen.ApiUit;
            return Results.Ok(new
            {
                databases = Overzicht(status, t, DateTimeOffset.UtcNow),
                schijf = Schijf(status, DateTimeOffset.UtcNow),
                instellingen = new
                {
                    taal = taal.Bestaat(gekozenTaal) ? gekozenTaal : null,
                    taalStandaard = taal.Standaard,
                    talen = taal.Talen(),
                    downloadsVerwijderen = weg,
                    apiDatabases,
                    tijdzone = Planning.Zone().Id,
                },
            });
        });

        b.MapPost("/databases/{land}/laden", (string land, LadenVerzoek? v, HttpContext http, CancellationToken ct) =>
            NieuweTaak(http, land, DatabaseTabellen.Laden, v?.Forceer ?? false, ct));

        b.MapPost("/databases/{land}/verwijderen", (string land, HttpContext http, CancellationToken ct) =>
            NieuweTaak(http, land, DatabaseTabellen.Verwijderen, false, ct));

        b.MapPost("/databases/controleren", (HttpContext http, CancellationToken ct) =>
            NieuweTaak(http, AlleLanden, DatabaseTabellen.Controleren, false, ct));

        b.MapPost("/databases/{land}/planning", async (string land, PlanningVerzoek v, HttpContext http, Toegang toegang, IDatabaseBeheer beheer,
            IBeheerOpslag opslag, CancellationToken ct) =>
        {
            if (Landen.Zoek(land) is not { } l) return Fout(404, "Onbekend land.");
            var p = new Planning { Frequentie = v.Frequentie ?? "", Dag = v.Dag ?? 1, MaandVanJaar = v.Maand ?? 1, Uur = v.Uur ?? 3 };
            if (p.Probleem() is not null) return Fout(400, "Ongeldige planning.");
            var volgende = p.Volgende(DateTimeOffset.UtcNow, Planning.Zone());
            await beheer.ZetPlanningAsync(l.Code, p, volgende, ct);
            await opslag.LogAsync((await toegang.GebruikerAsync(http))!.Naam, Beveiliging.IpVan(http), "planning gewijzigd",
                $"{l.Code}: {p.Frequentie}{(p.Frequentie == Planning.Uit ? "" : $" dag {p.Dag} maand {p.MaandVanJaar} {p.Uur}:00")}", ct);
            return Results.Ok(new { volgende });
        });

        b.MapGet("/taken", async (IDatabaseBeheer beheer, CancellationToken ct) => Results.Ok(await beheer.TakenAsync(30, ct)));

        b.MapGet("/taken/{id:long}/log", async (long id, IDatabaseBeheer beheer, CancellationToken ct) =>
            await beheer.TaakLogAsync(id, ct) is { } log ? Results.Ok(new { log }) : Fout(404, "Taak niet gevonden."));

        b.MapPost("/taken/{id:long}/annuleren", async (long id, HttpContext http, Toegang toegang, IDatabaseBeheer beheer, IBeheerOpslag opslag,
            CancellationToken ct) =>
        {
            if (!await beheer.AnnuleerAsync(id, ct)) return Fout(404, "Taak niet gevonden of al klaar.");
            await opslag.LogAsync((await toegang.GebruikerAsync(http))!.Naam, Beveiliging.IpVan(http), "taak geannuleerd", $"#{id}", ct);
            return Results.Ok(new { });
        });

        b.MapPost("/instellingen", async (InstellingenVerzoek v, HttpContext http, Toegang toegang, IDatabaseBeheer beheer, Taal taal,
            IBeheerOpslag opslag, CancellationToken ct) =>
        {
            var t = string.IsNullOrWhiteSpace(v.Taal) ? null : v.Taal.Trim().ToLowerInvariant();
            if (t is not null && !taal.Bestaat(t)) return Fout(400, "Onbekende taal.");
            if (v.ApiDatabases is not (null or DatabaseTabellen.ApiUit or DatabaseTabellen.ApiLezen or DatabaseTabellen.ApiBijwerken))
                return Fout(400, "Ongeldige keuze voor de API.");
            await beheer.ZetInstellingAsync(DatabaseTabellen.InstellingTaal, t, ct);
            if (v.DownloadsVerwijderen is { } weg) await beheer.ZetInstellingAsync(DatabaseTabellen.InstellingDownloadsWeg, weg ? "ja" : "nee", ct);
            if (v.ApiDatabases is { } api) await beheer.ZetInstellingAsync(DatabaseTabellen.InstellingApiDatabases, api, ct);
            taal.Vernieuw();
            await opslag.LogAsync((await toegang.GebruikerAsync(http))!.Naam, Beveiliging.IpVan(http), "instellingen gewijzigd",
                $"taal {t ?? "standaard"}, downloads verwijderen {(v.DownloadsVerwijderen is false ? "nee" : "ja")}, api {v.ApiDatabases ?? "ongewijzigd"}", ct);
            return Results.Ok(new { });
        });
    }

    private static async Task<IResult> NieuweTaak(HttpContext http, string land, string soort, bool forceer, CancellationToken ct)
    {
        var d = http.RequestServices;
        if (land != AlleLanden && !Landen.IsLand(land)) return Fout(404, "Onbekend land.");
        var toegang = d.GetRequiredService<Toegang>();
        var ik = (await toegang.GebruikerAsync(http))!;
        if (!toegang.Binnen($"taak:{ik.Id}", 20)) return Beveiliging.TeVeel(http);
        var id = await d.GetRequiredService<IDatabaseBeheer>().NieuweTaakAsync(land, soort, forceer, ik.Naam, ct);
        if (id is null) return Fout(409, "Er loopt of wacht al een taak voor deze database.");
        await d.GetRequiredService<IBeheerOpslag>().LogAsync(ik.Naam, Beveiliging.IpVan(http), $"taak: {soort}",
            $"{land}{(forceer ? " (opnieuw)" : "")} #{id}", ct);
        return Results.Ok(new { id });
    }

    /// <summary>Eén rij per land uit landen.json, met wat er geladen is, wat de bron heeft, de planning en de laatste taak.</summary>
    public static IReadOnlyList<object> Overzicht(RuweStatus s, string taal, DateTimeOffset nu) => Landen.Alle.Select(l =>
    {
        var geladen = s.Geladen.GetValueOrDefault(l.Code);
        var bron = s.Bronstand.GetValueOrDefault(l.Code);
        var planning = s.Planning.GetValueOrDefault(l.Code);
        var nieuwer = geladen is not null && bron?.Nieuwste is not null
                      && (geladen.BronDatum is null || string.CompareOrdinal(bron.Nieuwste, geladen.BronDatum) > 0);
        return (object)new
        {
            code = l.Code,
            naam = l.Naam(taal),
            bron = l.Bron,
            bronUrl = l.BronUrl,
            licentie = l.Licentie,
            indicatieDownload = l.DownloadGrootte,
            indicatieDatabase = l.DatabaseGrootte,
            voorbeeld = l.Voorbeeld,
            geladen = geladen is not null,
            aantal = geladen?.Aantal ?? 0,
            bronDatum = geladen?.BronDatum,
            geladenOp = geladen?.GeladenOp,
            grootte = s.Groottes.GetValueOrDefault(l.Code),
            download = s.Lader?.Downloads.GetValueOrDefault(l.Code) ?? 0,
            nieuwste = bron?.Nieuwste,
            gecontroleerd = bron?.Gecontroleerd,
            controleFout = bron?.Fout,
            updateBeschikbaar = nieuwer,
            planning = new
            {
                frequentie = planning?.Planning.Frequentie ?? Planning.Uit,
                dag = planning?.Planning.Dag ?? 1,
                maand = planning?.Planning.MaandVanJaar ?? 1,
                uur = planning?.Planning.Uur ?? 3,
                volgende = planning?.Volgende,
                laatst = planning?.Laatst,
            },
            taak = s.LaatsteTaak.GetValueOrDefault(l.Code),
        };
    }).ToList();

    public static object Schijf(RuweStatus s, DateTimeOffset nu) => new
    {
        totaal = s.Lader?.SchijfTotaal,
        vrij = s.Lader?.SchijfVrij,
        gebruikt = s.Lader?.SchijfTotaal - s.Lader?.SchijfVrij,
        database = s.DatabaseTotaal,
        beheer = s.Groottes.GetValueOrDefault("beheer"),
        downloads = s.Lader?.Downloads.Values.Sum() ?? 0,
        bijgewerkt = s.Lader?.Bijgewerkt,
        dienstActief = s.Lader is not null && nu - s.Lader.Bijgewerkt < DienstStil,
        dienstVersie = s.Lader?.Versie,
        controleTaak = s.LaatsteTaak.GetValueOrDefault(AlleLanden),
    };

    private static IResult Fout(int status, string melding) => Api.Json(status, new Melding(melding));
}
