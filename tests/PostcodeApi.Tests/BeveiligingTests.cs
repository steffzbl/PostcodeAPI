using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PostcodeKern;
using PostcodeLader;

namespace PostcodeApi.Tests;

/// <summary>De echte app via HTTP (Kestrel op een vrije poort), met de test-GeoPackage en beheergegevens in het geheugen.</summary>
public sealed class BeveiligingTests : EindTotEindBasis, IAsyncLifetime
{
    private WebApplication app = null!;
    private Uri basis = null!;
    private string gpkg = null!;
    private readonly NepBeheerOpslag beheer = new();
    private readonly NepDatabaseBeheer databases = new();
    private readonly NepLandAdresBron landen = new();

    public async Task InitializeAsync()
    {
        var (lezer, pad) = Lezer();
        gpkg = pad;
        var bron = new NepOpslag();
        await new Lader(bron, _ => { }).LaadAsync(lezer.Lees(), TestOpties, default);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Test" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["Updates:Aan"] = "false";
        builder.Configuration["Beveiliging:InlogPogingen"] = "3";
        app = PostcodeApp.Bouw(builder, s =>
        {
            s.AddSingleton<IAdresBron>(bron);
            s.AddSingleton<IBeheerOpslag>(beheer);
            s.AddSingleton<IDatabaseBeheer>(databases);
            s.AddSingleton<ILandAdresBron>(landen);
        });
        await app.StartAsync();
        basis = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    public async Task DisposeAsync()
    {
        await app.DisposeAsync();
        Opruimen(gpkg);
    }

    private HttpClient Client(CookieContainer? koekjes = null) =>
        new(new HttpClientHandler { CookieContainer = koekjes ?? new CookieContainer(), UseCookies = true, AllowAutoRedirect = false }) { BaseAddress = basis };

    private static HttpRequestMessage Beheer(HttpMethod methode, string pad, object? body = null)
    {
        var req = new HttpRequestMessage(methode, "/beheer/api" + pad);
        req.Headers.Add("X-Beheer", "1");
        if (body is not null) req.Content = JsonContent.Create(body);
        return req;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;

    private async Task<string> Instelcode()
    {
        var instelling = app.Services.GetRequiredService<Instelling>();
        for (var i = 0; i < 100 && instelling.Code is null; i++) await Task.Delay(50);
        return instelling.Code ?? throw new InvalidOperationException("Geen instelcode");
    }

    [Fact]
    public async Task Api_alleen_met_sleutel_of_sessie_en_beheer_werkt()
    {
        using var anoniem = Client();

        // ---- Zonder sleutel of sessie: 401, met beveiligingsheaders en zonder CORS
        var zonder = new HttpRequestMessage(HttpMethod.Get, "/postcode/2513AA/1");
        zonder.Headers.Add("Origin", "https://ergens-anders.example");
        var res = await anoniem.SendAsync(zonder);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Contains("X-Api-Key", res.Headers.WwwAuthenticate.ToString());
        Assert.False(res.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Contains("frame-ancestors 'none'", res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.False(res.Headers.Contains("Server"));
        foreach (var pad in new[] { "/status", "/places?q=den", "/suggest?q=binnenhof", "/streets?cityCode=1245", "/address?cityCode=1245&street=Binnenhof&houseNumber=1" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anoniem.GetAsync(pad)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await anoniem.GetAsync("/postcode/2513AA/1?api_key=pc_x")).StatusCode);
        var onzin = new HttpRequestMessage(HttpMethod.Get, "/postcode/2513AA/1");
        onzin.Headers.Add("X-Api-Key", Geheimen.NieuweApiSleutel());
        Assert.Equal(HttpStatusCode.Unauthorized, (await anoniem.SendAsync(onzin)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anoniem.GetAsync("/beheer/api/sleutels")).StatusCode);

        // ---- Eerste beheerder met de instelcode
        Assert.True((await Json(await anoniem.GetAsync("/beheer/api/start"))).GetProperty("instellen").GetBoolean());
        var code = await Instelcode();
        var koekjes = new CookieContainer();
        using var stefan = Client(koekjes);

        var zonderKop = new HttpRequestMessage(HttpMethod.Post, "/beheer/api/instellen") { Content = JsonContent.Create(new { code, naam = "stefan", wachtwoord = "lang genoeg wachtwoord" }) };
        Assert.Equal(HttpStatusCode.Forbidden, (await stefan.SendAsync(zonderKop)).StatusCode);       // geen X-Beheer
        Assert.Equal(HttpStatusCode.Forbidden, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellen",
            new { code = "AAAA-BBBB-CCCC-DDDD", naam = "stefan", wachtwoord = "lang genoeg wachtwoord" }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellen",
            new { code, naam = "stefan", wachtwoord = "kort" }))).StatusCode);
        res = await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellen", new { code = code.ToLowerInvariant(), naam = "stefan", wachtwoord = "lang genoeg wachtwoord" }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var cookie = res.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Null(app.Services.GetRequiredService<Instelling>().Code);                              // code is op
        Assert.Equal(HttpStatusCode.Conflict, (await anoniem.SendAsync(Beheer(HttpMethod.Post, "/instellen",
            new { code, naam = "tweede", wachtwoord = "lang genoeg wachtwoord" }))).StatusCode);

        // ---- De testpagina (ingelogd) mag de API gebruiken, maar niet vanaf een andere site
        res = await stefan.GetAsync("/postcode/2513AA/1");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("Binnenhof", (await Json(res)).GetProperty("street").GetString());
        var andereSite = new HttpRequestMessage(HttpMethod.Get, "/postcode/2513AA/1");
        andereSite.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await stefan.SendAsync(andereSite)).StatusCode);
        var vreemdeHerkomst = Beheer(HttpMethod.Post, "/sleutels", new { naam = "x" });
        vreemdeHerkomst.Headers.Add("Origin", "https://kwaadwillend.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await stefan.SendAsync(vreemdeHerkomst)).StatusCode);

        // ---- API-sleutels
        async Task<(int Id, string Sleutel)> MaakSleutel(object verzoek)
        {
            var r = await stefan.SendAsync(Beheer(HttpMethod.Post, "/sleutels", verzoek));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var j = await Json(r);
            return (j.GetProperty("id").GetInt32(), j.GetProperty("sleutel").GetString()!);
        }
        HttpRequestMessage MetSleutel(string sleutel, bool bearer = false)
        {
            var r = new HttpRequestMessage(HttpMethod.Get, "/postcode/2513AA/1");
            if (bearer) r.Headers.Authorization = new("Bearer", sleutel); else r.Headers.Add("X-Api-Key", sleutel);
            return r;
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/sleutels", new { naam = "x", toegestaneIps = "300.1.1.1" }))).StatusCode);
        var (id, sleutel) = await MaakSleutel(new { naam = "website", toegestaneIps = "127.0.0.1" });
        Assert.Equal(HttpStatusCode.OK, (await anoniem.SendAsync(MetSleutel(sleutel))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anoniem.SendAsync(MetSleutel(sleutel, bearer: true))).StatusCode);
        var lijst = await Json(await stefan.GetAsync("/beheer/api/sleutels"));
        Assert.DoesNotContain(sleutel, lijst.GetRawText());                                           // sleutel zelf nooit in de lijst
        Assert.Equal(sleutel[..10], lijst[0].GetProperty("voorvoegsel").GetString());

        var (_, andersVandaan) = await MaakSleutel(new { naam = "alleen kantoor", toegestaneIps = "10.0.0.0/8" });
        Assert.Equal(HttpStatusCode.Forbidden, (await anoniem.SendAsync(MetSleutel(andersVandaan))).StatusCode);

        var (_, zuinig) = await MaakSleutel(new { naam = "zuinig", perMinuut = 2 });
        Assert.Equal(HttpStatusCode.OK, (await anoniem.SendAsync(MetSleutel(zuinig))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anoniem.SendAsync(MetSleutel(zuinig))).StatusCode);
        res = await anoniem.SendAsync(MetSleutel(zuinig));
        Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        Assert.Equal("60", res.Headers.GetValues("Retry-After").Single());

        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, $"/sleutels/{id}/intrekken"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anoniem.SendAsync(MetSleutel(sleutel))).StatusCode);   // direct, ondanks cache

        Assert.True(app.Services.GetRequiredService<Toegang>().HaalGebruik()[id].Aantal >= 2);

        // ---- Gebruiker met alleen de testpagina; inlogblokkade
        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/gebruikers",
            new { naam = "tester", rol = "gebruiker", wachtwoord = "nog een lang wachtwoord" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/gebruikers",
            new { naam = "TESTER", rol = "gebruiker", wachtwoord = "nog een lang wachtwoord" }))).StatusCode);
        using var tester = Client();
        Assert.Equal(HttpStatusCode.OK, (await tester.SendAsync(Beheer(HttpMethod.Post, "/inloggen", new { naam = "tester", wachtwoord = "nog een lang wachtwoord" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tester.GetAsync("/postcode/2513AA/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tester.GetAsync("/beheer/api/sleutels")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tester.SendAsync(Beheer(HttpMethod.Post, "/gebruikers",
            new { naam = "inbreker", rol = "beheerder", wachtwoord = "lang genoeg wachtwoord" }))).StatusCode);

        using var raden = Client();
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await raden.SendAsync(Beheer(HttpMethod.Post, "/inloggen", new { naam = "stefan", wachtwoord = $"fout wachtwoord {i}" }))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests,                                                    // ook met het goede wachtwoord
            (await raden.SendAsync(Beheer(HttpMethod.Post, "/inloggen", new { naam = "stefan", wachtwoord = "lang genoeg wachtwoord" }))).StatusCode);
        Assert.Contains(beheer.Log, r => r.Actie == "inloggen mislukt" && r.Wie == "stefan");

        // ---- Wachtwoord van tester opnieuw instellen: diens sessie vervalt
        var testerId = (await Json(await stefan.GetAsync("/beheer/api/gebruikers"))).EnumerateArray().First(g => g.GetProperty("naam").GetString() == "tester").GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, $"/gebruikers/{testerId}/wachtwoord", new { wachtwoord = "heel ander wachtwoord" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tester.GetAsync("/postcode/2513AA/1")).StatusCode);

        // ---- Laatste beheerder blijft; uitloggen beëindigt de sessie
        Assert.Equal(HttpStatusCode.BadRequest, (await stefan.SendAsync(Beheer(HttpMethod.Delete, "/gebruikers/1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/uitloggen"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stefan.GetAsync("/postcode/2513AA/1")).StatusCode);
    }

    [Fact]
    public async Task Landen_databases_api_optie_en_taal()
    {
        landen.Voeg("be",
            new LandAdres { Postcode = "1000", Straat = "Wetstraat", StraatAlt = "Rue de la Loi", Huisnummer = 16, NummerTekst = "16",
                            Plaats = "Brussel", PlaatsAlt = "Bruxelles", Gemeente = "Brussel", Regio = "Brussel", Lat = 50.846, Lon = 4.367 },
            new LandAdres { Postcode = "1000", Straat = "Wetstraat", StraatAlt = "Rue de la Loi", Huisnummer = 16, Toevoeging = "bus 2", NummerTekst = "16 bus 2",
                            Plaats = "Brussel", PlaatsAlt = "Bruxelles", Gemeente = "Brussel", Regio = "Brussel" });

        // ---- Beheerder en een sessie
        var code = await Instelcode();
        using var stefan = Client();
        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellen",
            new { code, naam = "stefan", wachtwoord = "lang genoeg wachtwoord" }))).StatusCode);
        var r0 = await stefan.SendAsync(Beheer(HttpMethod.Post, "/sleutels", new { naam = "koppeling" }));
        var sleutel = (await Json(r0)).GetProperty("sleutel").GetString()!;
        using var anoniem = Client();
        HttpRequestMessage MetSleutel(HttpMethod m, string pad, object? body = null)
        {
            var r = new HttpRequestMessage(m, pad);
            r.Headers.Add("X-Api-Key", sleutel);
            if (body is not null) r.Content = JsonContent.Create(body);
            return r;
        }

        // ---- Landen: lijst, opzoeken (ook in de tweede taal), suggest, onbekend of niet geladen
        var lijst = await Json(await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/countries?lang=en")));
        var be = lijst.EnumerateArray().Single(l => l.GetProperty("code").GetString() == "be");
        Assert.True(be.GetProperty("loaded").GetBoolean());
        Assert.Equal("Belgium", be.GetProperty("name").GetString());
        Assert.False(lijst.EnumerateArray().Single(l => l.GetProperty("code").GetString() == "fr").GetProperty("loaded").GetBoolean());

        var res = await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/be/postcode/1000/16"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var adres = await Json(res);
        Assert.Equal("Wetstraat", adres.GetProperty("street").GetString());
        Assert.Equal("", adres.GetProperty("houseNumberAddition").GetString());                    // het adres zonder bus bestaat
        Assert.Equal(2, adres.GetProperty("houseNumberAdditions").GetArrayLength());
        adres = await Json(await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/BE/postcode/1000/16/bus%202")));
        Assert.Equal("16 bus 2", adres.GetProperty("houseNumberText").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/be/postcode/1000/99"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/be/postcode/10/16"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/fr/postcode/75001/1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/xx/postcode/1000/1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anoniem.GetAsync("/be/postcode/1000/16")).StatusCode);

        var sug = await Json(await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/be/suggest?q=rue%20de%20la%20loi%2016%20bruxelles")));
        Assert.Contains(sug.EnumerateArray(), s => s.GetProperty("type").GetString() == "address" && s.GetProperty("postcode").GetString() == "1000");
        var plaatsen = await Json(await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/be/places?q=bruxel")));
        Assert.Equal("Brussel", plaatsen[0].GetProperty("city").GetString());
        Assert.Equal(HttpStatusCode.OK, (await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/nl/postcode/2513AA/1"))).StatusCode);

        // ---- Databases via de API: standaard uit (404), dan lezen, dan bijwerken (alleen met sleutel)
        Assert.Equal(HttpStatusCode.NotFound, (await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/databases"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellingen", new { apiDatabases = "alles" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellingen", new { apiDatabases = "lezen" }))).StatusCode);
        var dbs = await Json(await anoniem.SendAsync(MetSleutel(HttpMethod.Get, "/databases")));
        Assert.Contains(dbs.EnumerateArray(), d => d.GetProperty("country").GetString() == "nl");
        Assert.Equal(HttpStatusCode.Forbidden, (await anoniem.SendAsync(MetSleutel(HttpMethod.Post, "/databases/nl/update", new { force = false }))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellingen", new { apiDatabases = "bijwerken" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stefan.PostAsJsonAsync("/databases/nl/update", new { force = false })).StatusCode);   // sessie: nee
        res = await anoniem.SendAsync(MetSleutel(HttpMethod.Post, "/databases/nl/update", new { force = false }));
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var taakId = (await Json(res)).GetProperty("taskId").GetInt64();
        Assert.Equal(HttpStatusCode.Conflict, (await anoniem.SendAsync(MetSleutel(HttpMethod.Post, "/databases/nl/update"))).StatusCode);
        var taak = await Json(await anoniem.SendAsync(MetSleutel(HttpMethod.Get, $"/databases/tasks/{taakId}")));
        Assert.Equal("wacht", taak.GetProperty("status").GetString());
        Assert.Equal("api: koppeling", taak.GetProperty("requestedBy").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await anoniem.SendAsync(MetSleutel(HttpMethod.Post, "/databases/xx/update"))).StatusCode);

        // ---- Beheer: overzicht, taak stoppen, planning
        var overzicht = await Json(await stefan.GetAsync("/beheer/api/databases"));
        Assert.Equal("bijwerken", overzicht.GetProperty("instellingen").GetProperty("apiDatabases").GetString());
        var nl = overzicht.GetProperty("databases").EnumerateArray().Single(d => d.GetProperty("code").GetString() == "nl");
        Assert.Equal("wacht", nl.GetProperty("taak").GetProperty("status").GetString());
        Assert.False(overzicht.GetProperty("schijf").GetProperty("dienstActief").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, $"/taken/{taakId}/annuleren"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stefan.SendAsync(Beheer(HttpMethod.Post, $"/taken/{taakId}/annuleren"))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/databases/be/planning",
            new { frequentie = "maand", dag = 31, uur = 3 }))).StatusCode);
        res = await stefan.SendAsync(Beheer(HttpMethod.Post, "/databases/be/planning", new { frequentie = "kwartaal", dag = 2, uur = 4 }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var volgende = (await Json(res)).GetProperty("volgende").GetDateTimeOffset();
        Assert.Contains(TimeZoneInfo.ConvertTime(volgende, Planning.Zone()).Month, new[] { 1, 4, 7, 10 });
        Assert.Contains(beheer.Log, l => l.Actie == "planning gewijzigd");

        // ---- Taal: standaard nl, na het instellen en
        Assert.Equal("nl", (await Json(await anoniem.GetAsync("/taal"))).GetProperty("taal").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellingen", new { taal = "xx" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stefan.SendAsync(Beheer(HttpMethod.Post, "/instellingen", new { taal = "en" }))).StatusCode);
        Assert.Equal("en", (await Json(await anoniem.GetAsync("/taal"))).GetProperty("taal").GetString());
        var en = await Json(await anoniem.GetAsync("/talen/en.json"));
        Assert.Equal("Log in", en.GetProperty("Inloggen").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await anoniem.GetAsync("/talen/xx.json")).StatusCode);
    }
}
