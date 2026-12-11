using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace PostcodeApi.Tests;

/// <summary>Achter een https-proxy: AlleenHttps en vertrouwde proxy (127.0.0.1 speelt hier de proxy).</summary>
public sealed class HttpsTests : IAsyncLifetime
{
    private WebApplication app = null!;
    private HttpClient client = null!;
    private readonly NepBeheerOpslag beheer = new();
    private readonly NepDatabaseBeheer databases = new();
    private readonly NepLandAdresBron landen = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Test" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["Updates:Aan"] = "false";
        builder.Configuration["Beveiliging:AlleenHttps"] = "true";
        builder.Configuration["Beveiliging:Proxies"] = "127.0.0.1";
        app = PostcodeApp.Bouw(builder, s =>
        {
            s.AddSingleton<IAdresBron>(new NepOpslag());
            s.AddSingleton<IBeheerOpslag>(beheer);
            s.AddSingleton<IDatabaseBeheer>(databases);
            s.AddSingleton<ILandAdresBron>(landen);
        });
        await app.StartAsync();
        var basis = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        client = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = basis };
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
    }

    private static HttpRequestMessage ViaProxy(HttpMethod methode, string pad, string clientIp = "203.0.113.7")
    {
        var req = new HttpRequestMessage(methode, pad);
        req.Headers.Add("X-Forwarded-Proto", "https");
        req.Headers.Add("X-Forwarded-For", clientIp);
        return req;
    }

    [Fact]
    public async Task Gewone_http_wordt_geweigerd_via_de_proxy_met_https_niet()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/beheer")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/beheer/api/start")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/postcode/2513AA/1")).StatusCode);
        var gezond = await client.GetAsync("/gezond");                                  // healthcheck blijft open
        Assert.Equal(HttpStatusCode.OK, gezond.StatusCode);
        Assert.Equal("ok", await gezond.Content.ReadAsStringAsync());

        // Via de proxy met https: normaal gedrag
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(ViaProxy(HttpMethod.Get, "/beheer/api/start"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(ViaProxy(HttpMethod.Get, "/postcode/2513AA/1"))).StatusCode);
        var hsts = await client.SendAsync(ViaProxy(HttpMethod.Get, "/beheer/api/start"));
        Assert.Contains("max-age", hsts.Headers.GetValues("Strict-Transport-Security").Single());

        // De cookie krijgt Secure, en het logboek ziet het echte IP-adres, niet dat van de proxy
        var instelling = app.Services.GetRequiredService<Instelling>();
        for (var i = 0; i < 100 && instelling.Code is null; i++) await Task.Delay(50);
        var req = ViaProxy(HttpMethod.Post, "/beheer/api/instellen");
        req.Headers.Add("X-Beheer", "1");
        req.Content = JsonContent.Create(new { code = instelling.Code, naam = "stefan", wachtwoord = "lang genoeg wachtwoord" });
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("secure", res.Headers.GetValues("Set-Cookie").Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(beheer.Log, r => r.Actie == "eerste beheerder aangemaakt" && r.Ip == "203.0.113.7");
    }

    [Fact]
    public void Ongeldige_proxy_geeft_een_duidelijke_fout()
    {
        Assert.Throws<InvalidOperationException>(() => Beveiliging.Proxies("192.168.4.2, geen-ip"));
        Assert.Equal(2, Beveiliging.Proxies("192.168.4.2, 10.0.0.1").Count);
        Assert.Empty(Beveiliging.Proxies(null));
    }
}
