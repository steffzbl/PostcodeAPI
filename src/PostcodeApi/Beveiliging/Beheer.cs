using Npgsql;

namespace PostcodeApi;

public sealed record InloggenVerzoek(string? Naam, string? Wachtwoord);
public sealed record InstellenVerzoek(string? Code, string? Naam, string? Wachtwoord);
public sealed record WachtwoordVerzoek(string? Huidig, string? Nieuw);
public sealed record SleutelVerzoek(string? Naam, DateTimeOffset? Verloopt, string? ToegestaneIps, int? PerMinuut);
public sealed record GebruikerVerzoek(string? Naam, string? Rol, string? Wachtwoord);
public sealed record NieuwWachtwoordVerzoek(string? Wachtwoord);

/// <summary>
/// Beheer-API onder /beheer/api voor de beheerpagina. Alles wat iets wijzigt is een POST/DELETE met de header
/// X-Beheer: 1 en dezelfde herkomst (tegen CSRF), naast de SameSite=Strict-cookie.
/// </summary>
public static class Beheer
{
    private static readonly SemaphoreSlim InstellenSlot = new(1, 1);

    public static void MapBeheer(this WebApplication app)
    {
        app.MapGet("/beheer", (IWebHostEnvironment env) =>
            env.WebRootFileProvider.GetFileInfo("beheer.html") is { Exists: true, PhysicalPath: { } pad }
                ? Results.File(pad, "text/html; charset=utf-8")
                : Results.NotFound());

        var g = app.MapGroup("/beheer/api").AddEndpointFilter(async (ctx, next) =>
        {
            if (Herkomst(ctx.HttpContext) is { } fout) return fout;
            try
            {
                return await next(ctx);
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                ctx.HttpContext.RequestServices.GetRequiredService<ILogger<Toegang>>().LogError(ex, "Beheer: database niet bruikbaar");
                return Fout(503, "De database is niet bereikbaar.");
            }
        });

        // ---- Zonder inloggen

        g.MapGet("/start", async (HttpContext http, Toegang toegang, IBeheerOpslag opslag, Taal taal, CancellationToken ct) =>
        {
            var ik = await toegang.GebruikerAsync(http);
            return Results.Ok(new
            {
                ingelogd = ik is not null,
                naam = ik?.Naam,
                rol = ik?.Rol,
                instellen = ik is null && await opslag.AantalGebruikersAsync(ct) == 0,
                taal = await taal.ActiefAsync(ct),
            });
        });

        g.MapPost("/instellen", async (InstellenVerzoek v, HttpContext http, Toegang toegang, IBeheerOpslag opslag, Instelling instelling, CancellationToken ct) =>
        {
            var ip = Beveiliging.IpVan(http);
            if (!toegang.Binnen($"instellen:{ip}", 10)) return Beveiliging.TeVeel(http);
            await InstellenSlot.WaitAsync(ct);
            try
            {
                if (instelling.Code is null || await opslag.AantalGebruikersAsync(ct) > 0) return Fout(409, "Er is al een beheerder.");
                if (!Geheimen.GelijkeTekst(Geheimen.NormaliseerCode(v.Code), Geheimen.NormaliseerCode(instelling.Code)))
                {
                    await opslag.LogAsync(null, ip, "instelcode onjuist", null, ct);
                    return Fout(403, "De instelcode klopt niet. Je vindt hem in het log van de API-container.");
                }
                var naam = v.Naam?.Trim();
                if (!Geheimen.GeldigeGebruikersnaam(naam)) return Fout(400, "Naam: 2–64 tekens, letters, cijfers en . _ - @");
                if (Geheimen.WachtwoordProbleem(v.Wachtwoord) is { } probleem) return Fout(400, probleem);
                var id = await opslag.MaakGebruikerAsync(naam!, Geheimen.HashWachtwoord(v.Wachtwoord!), Rollen.Beheerder, ct);
                if (id is null) return Fout(409, "Deze naam bestaat al.");
                instelling.Code = null;
                await opslag.LogAsync(naam, ip, "eerste beheerder aangemaakt", null, ct);
                await StartSessie(http, toegang, opslag, id.Value, naam!, ct);
                return Results.Ok(new { naam, rol = Rollen.Beheerder });
            }
            finally
            {
                InstellenSlot.Release();
            }
        });

        g.MapPost("/inloggen", async (InloggenVerzoek v, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            var ip = Beveiliging.IpVan(http);
            if (!toegang.Binnen($"inloggen:{ip}", 20)) return Beveiliging.TeVeel(http);
            var naam = (v.Naam ?? "").Trim();
            if (naam.Length is 0 or > 64 || string.IsNullOrEmpty(v.Wachtwoord) || v.Wachtwoord.Length > 200)
                return Fout(401, "Onjuiste naam of wachtwoord.");
            if (toegang.Geblokkeerd(naam))
            {
                await opslag.LogAsync(naam, ip, "inloggen geblokkeerd", null, ct);
                return Fout(429, $"Te veel mislukte pogingen. Probeer het over {toegang.Opties.BlokkeerMinuten} minuten opnieuw.");
            }
            var rij = await opslag.GebruikerMetWachtwoordAsync(naam, ct);
            if (!Geheimen.ControleerWachtwoord(v.Wachtwoord, rij?.Wachtwoord) || rij is null)
            {
                toegang.Mislukt(naam);
                await opslag.LogAsync(naam, ip, "inloggen mislukt", null, ct);
                return Fout(401, "Onjuiste naam of wachtwoord.");
            }
            toegang.Gelukt(naam);
            await StartSessie(http, toegang, opslag, rij.Value.Gebruiker.Id, rij.Value.Gebruiker.Naam, ct);
            return Results.Ok(new { naam = rij.Value.Gebruiker.Naam, rol = rij.Value.Gebruiker.Rol });
        });

        g.MapPost("/uitloggen", async (HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            if (http.Request.Cookies.TryGetValue(Toegang.SessieCookie, out var token) && token.Length < 100)
                await opslag.VerwijderSessieAsync(Geheimen.Hash(token), ct);
            http.Response.Cookies.Delete(Toegang.SessieCookie, toegang.CookieOpties(http, null));
            toegang.Vernieuw();
            return Results.Ok(new { });
        });

        // ---- Ingelogd (elke rol)

        g.MapPost("/wachtwoord", async (WachtwoordVerzoek v, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            if (await toegang.GebruikerAsync(http) is not { } ik) return Fout(401, "Niet ingelogd.");
            if (!toegang.Binnen($"wachtwoord:{ik.Id}", 5)) return Beveiliging.TeVeel(http);
            var rij = await opslag.GebruikerMetWachtwoordAsync(ik.Naam, ct);
            if (rij is null || !Geheimen.ControleerWachtwoord(v.Huidig ?? "", rij.Value.Wachtwoord)) return Fout(403, "Het huidige wachtwoord klopt niet.");
            if (Geheimen.WachtwoordProbleem(v.Nieuw) is { } probleem) return Fout(400, probleem);
            await opslag.ZetWachtwoordAsync(ik.Id, Geheimen.HashWachtwoord(v.Nieuw!), ct);     // ook alle sessies weg
            toegang.Vernieuw();
            await opslag.LogAsync(ik.Naam, Beveiliging.IpVan(http), "eigen wachtwoord gewijzigd", null, ct);
            await StartSessie(http, toegang, opslag, ik.Id, ik.Naam, ct);                         // deze sessie gaat door
            return Results.Ok(new { });
        });

        // ---- Alleen beheerders

        var b = g.MapGroup("").AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var ik = await http.RequestServices.GetRequiredService<Toegang>().GebruikerAsync(http);
            if (ik is null) return Fout(401, "Niet ingelogd.");
            if (ik.Rol != Rollen.Beheerder) return Fout(403, "Alleen voor beheerders.");
            return await next(ctx);
        });

        b.MapGet("/sleutels", async (IBeheerOpslag opslag, CancellationToken ct) => Results.Ok(await opslag.SleutelsAsync(ct)));

        b.MapPost("/sleutels", async (SleutelVerzoek v, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            var ik = (await toegang.GebruikerAsync(http))!;
            var naam = v.Naam?.Trim();
            if (string.IsNullOrEmpty(naam) || naam.Length > 80 || naam.Any(char.IsControl)) return Fout(400, "Geef de sleutel een naam (hooguit 80 tekens).");
            if (v.Verloopt is { } tot && tot <= DateTimeOffset.UtcNow) return Fout(400, "De verloopdatum ligt in het verleden.");
            if (v.PerMinuut is < 1 or > 100_000) return Fout(400, "Maximum per minuut: 1 – 100.000 (leeg = standaard).");
            if (Geheimen.IpLijstProbleem(v.ToegestaneIps, out var ips) is { } probleem) return Fout(400, probleem);
            var sleutel = Geheimen.NieuweApiSleutel();
            var id = await opslag.MaakSleutelAsync(naam, Geheimen.Voorvoegsel(sleutel), Geheimen.Hash(sleutel), ik.Naam, v.Verloopt, ips, v.PerMinuut, ct);
            await opslag.LogAsync(ik.Naam, Beveiliging.IpVan(http), "API-sleutel aangemaakt", $"{naam} (#{id}, {Geheimen.Voorvoegsel(sleutel)}…)", ct);
            return Results.Ok(new { id, sleutel });           // de enige keer dat de sleutel zelf te zien is
        });

        b.MapPost("/sleutels/{id:int}/intrekken", async (int id, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            if (!await opslag.TrekSleutelInAsync(id, ct)) return Fout(404, "Sleutel niet gevonden of al ingetrokken.");
            toegang.Vernieuw();
            await opslag.LogAsync((await toegang.GebruikerAsync(http))!.Naam, Beveiliging.IpVan(http), "API-sleutel ingetrokken", $"#{id}", ct);
            return Results.Ok(new { });
        });

        b.MapDelete("/sleutels/{id:int}", async (int id, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            if (!await opslag.VerwijderSleutelAsync(id, ct)) return Fout(404, "Sleutel niet gevonden.");
            toegang.Vernieuw();
            await opslag.LogAsync((await toegang.GebruikerAsync(http))!.Naam, Beveiliging.IpVan(http), "API-sleutel verwijderd", $"#{id}", ct);
            return Results.Ok(new { });
        });

        b.MapGet("/gebruikers", async (IBeheerOpslag opslag, CancellationToken ct) => Results.Ok(await opslag.GebruikersAsync(ct)));

        b.MapPost("/gebruikers", async (GebruikerVerzoek v, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            var naam = v.Naam?.Trim();
            if (!Geheimen.GeldigeGebruikersnaam(naam)) return Fout(400, "Naam: 2–64 tekens, letters, cijfers en . _ - @");
            if (!Rollen.Geldig(v.Rol)) return Fout(400, "Kies de rol beheerder of gebruiker.");
            if (Geheimen.WachtwoordProbleem(v.Wachtwoord) is { } probleem) return Fout(400, probleem);
            var id = await opslag.MaakGebruikerAsync(naam!, Geheimen.HashWachtwoord(v.Wachtwoord!), v.Rol!, ct);
            if (id is null) return Fout(409, "Deze naam bestaat al.");
            await opslag.LogAsync((await toegang.GebruikerAsync(http))!.Naam, Beveiliging.IpVan(http), "gebruiker aangemaakt", $"{naam} ({v.Rol})", ct);
            return Results.Ok(new { id });
        });

        b.MapPost("/gebruikers/{id:int}/wachtwoord", async (int id, NieuwWachtwoordVerzoek v, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            if (Geheimen.WachtwoordProbleem(v.Wachtwoord) is { } probleem) return Fout(400, probleem);
            var doel = (await opslag.GebruikersAsync(ct)).FirstOrDefault(x => x.Id == id);
            if (doel is null) return Fout(404, "Gebruiker niet gevonden.");
            await opslag.ZetWachtwoordAsync(id, Geheimen.HashWachtwoord(v.Wachtwoord!), ct);
            toegang.Vernieuw();
            var ik = (await toegang.GebruikerAsync(http))!;
            await opslag.LogAsync(ik.Naam, Beveiliging.IpVan(http), "wachtwoord ingesteld", doel.Naam, ct);
            if (id == ik.Id) await StartSessie(http, toegang, opslag, ik.Id, ik.Naam, ct);
            return Results.Ok(new { });
        });

        b.MapDelete("/gebruikers/{id:int}", async (int id, HttpContext http, Toegang toegang, IBeheerOpslag opslag, CancellationToken ct) =>
        {
            var ik = (await toegang.GebruikerAsync(http))!;
            if (id == ik.Id) return Fout(400, "Je kunt jezelf niet verwijderen.");
            var alle = await opslag.GebruikersAsync(ct);
            var doel = alle.FirstOrDefault(x => x.Id == id);
            if (doel is null) return Fout(404, "Gebruiker niet gevonden.");
            if (doel.Rol == Rollen.Beheerder && alle.Count(x => x.Rol == Rollen.Beheerder) <= 1) return Fout(400, "De laatste beheerder kan niet weg.");
            await opslag.VerwijderGebruikerAsync(id, ct);
            toegang.Vernieuw();
            await opslag.LogAsync(ik.Naam, Beveiliging.IpVan(http), "gebruiker verwijderd", doel.Naam, ct);
            return Results.Ok(new { });
        });

        b.MapGet("/logboek", async (IBeheerOpslag opslag, CancellationToken ct) => Results.Ok(await opslag.LogboekAsync(200, ct)));

        b.MapGet("/updates", (UpdateControle controle) => Results.Ok(new { status = controle.Laatste, versie = UpdateControle.Versie }));

        b.MapPost("/updates", async (HttpContext http, Toegang toegang, UpdateControle controle, CancellationToken ct) =>
        {
            if (!toegang.Binnen("updates-nu", 6)) return Beveiliging.TeVeel(http);
            return Results.Ok(new { status = await controle.ControleerAsync(ct), versie = UpdateControle.Versie });
        });

        b.MapDatabases();
    }

    private static async Task StartSessie(HttpContext http, Toegang toegang, IBeheerOpslag opslag, int gebruikerId, string naam, CancellationToken ct)
    {
        var token = Geheimen.NieuwToken();
        var verloopt = DateTimeOffset.UtcNow.AddHours(Math.Clamp(toegang.Opties.SessieUren, 1, 24 * 30));
        await opslag.MaakSessieAsync(Geheimen.Hash(token), gebruikerId, verloopt, Beveiliging.IpVan(http), ct);
        await opslag.ZetIngelogdAsync(gebruikerId, ct);
        await opslag.LogAsync(naam, Beveiliging.IpVan(http), "ingelogd", null, ct);
        http.Response.Cookies.Append(Toegang.SessieCookie, token, toegang.CookieOpties(http, verloopt));
    }

    /// <summary>Wijzigingen alleen vanaf de eigen pagina: eigen header (dwingt een CORS-preflight af) en dezelfde herkomst.</summary>
    private static IResult? Herkomst(HttpContext http)
    {
        var r = http.Request;
        if (HttpMethods.IsGet(r.Method) || HttpMethods.IsHead(r.Method)) return null;
        if (r.Headers["X-Beheer"] != "1") return Fout(403, "Verzoek geweigerd.");
        var site = r.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0 && site != "same-origin") return Fout(403, "Verzoek geweigerd.");
        var origin = r.Headers.Origin.ToString();
        if (origin.Length > 0 && (!Uri.TryCreate(origin, UriKind.Absolute, out var o) || !string.Equals(o.Authority, r.Host.Value, StringComparison.OrdinalIgnoreCase)))
            return Fout(403, "Verzoek geweigerd.");
        return null;
    }

    private static IResult Fout(int status, string melding) => Api.Json(status, new Melding(melding));
}
