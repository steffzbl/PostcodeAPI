using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PostcodeLader;

namespace PostcodeApi.Tests;

/// <summary>De echte app via HTTP (Kestrel op een vrije poort), met de test-GeoPackage en beheergegevens in het geheugen.</summary>
public sealed class BeveiligingTests : EindTotEindBasis, IAsyncLifetime
{
    private WebApplication app = null!;
    private Uri basis = null!;
    private string gpkg = null!;
    private readonly NepBeheerOpslag beheer = new();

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
}
