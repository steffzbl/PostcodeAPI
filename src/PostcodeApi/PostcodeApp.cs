using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;

namespace PostcodeApi;

/// <summary>De hele app: diensten, beveiliging en routes. Program.cs start hem; de tests ook (met nep-opslag).</summary>
public static class PostcodeApp
{
    /// <param name="vervang">Laatste kans om diensten te vervangen (tests).</param>
    public static WebApplication Bouw(WebApplicationBuilder builder, Action<IServiceCollection>? vervang = null)
    {
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 64 * 1024;
            k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
        });

        var s = builder.Services;
        s.AddMemoryCache();
        s.Configure<OpslagOptions>(builder.Configuration.GetSection(OpslagOptions.Sectie));
        s.Configure<BeveiligingOptions>(builder.Configuration.GetSection(BeveiligingOptions.Sectie));
        s.Configure<UpdateOptions>(builder.Configuration.GetSection(UpdateOptions.Sectie));
        s.AddSingleton(_ => new NpgsqlDataSourceBuilder(Api.ZonderKerberos(
                builder.Configuration.GetConnectionString("Postgres")
                ?? throw new InvalidOperationException("ConnectionStrings__Postgres ontbreekt.")))
            .Build());
        s.AddSingleton<IAdresBron, PgAdresBron>();
        s.AddSingleton<IBeheerOpslag, PgBeheerOpslag>();
        s.AddSingleton<ILandAdresBron, PgLandAdresBron>();
        s.AddSingleton<IDatabaseBeheer, PgDatabaseBeheer>();
        s.AddSingleton<LandService>();
        s.AddSingleton<Taal>();
        s.AddSingleton<AdresService>();
        s.AddSingleton<ZoekService>();
        s.AddSingleton<Toegang>();
        s.AddSingleton<Instelling>();
        s.AddSingleton<UpdateControle>();
        s.AddHostedService<BeheerStart>();
        s.AddHostedService<UpdateWachter>();
        s.AddHttpClient(UpdateControle.Client, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(20);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("PostcodeAPI-updatecontrole");
        });
        vervang?.Invoke(s);

        var beveiliging = builder.Configuration.GetSection(BeveiligingOptions.Sectie).Get<BeveiligingOptions>() ?? new();
        var proxies = Beveiliging.Proxies(beveiliging.Proxies);
        s.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = 1;
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            foreach (var ip in proxies) o.KnownProxies.Add(ip);
        });

        var app = builder.Build();

        if (proxies.Count > 0) app.UseForwardedHeaders();
        app.MapGet("/gezond", () => Results.Text("ok"));               // healthcheck: altijd bereikbaar, verraadt niets
        if (beveiliging.AlleenHttps) app.UseAlleenHttps();
        app.UseBeveiligingsHeaders();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapTalen();
        app.MapBeheer();

        // Alleen met API-sleutel of als ingelogde gebruiker van de testpagina.
        var api = app.MapGroup("").MetApiToegang();

        api.MapGet("/postcode/{postcode}/{houseNumber}/{houseNumberAddition?}",
            (string postcode, string houseNumber, string? houseNumberAddition, AdresService service, ILogger<Program> log, CancellationToken ct) =>
                Api.Uitvoeren(log, async () => await service.ZoekAsync(postcode, houseNumber, houseNumberAddition, ct) is { } adres
                    ? Api.Json(200, adres)
                    : Api.Json(404, new Melding("Address not found"))));

        api.MapGet("/places", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
            Api.Uitvoeren(log, async () => Api.Json(200, await zoek.PlaatsenAsync(req.Query["q"], req.Query["limit"], ct))));

        api.MapGet("/streets", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
            Api.Uitvoeren(log, async () => await zoek.StratenAsync(req.Query["cityCode"], req.Query["q"], req.Query["limit"], ct) is { } straten
                ? Api.Json(200, straten)
                : Api.Json(404, new Melding("City not found"))));

        api.MapGet("/address", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
            Api.Uitvoeren(log, async () => await zoek.AdresAsync(req.Query["cityCode"], req.Query["street"], req.Query["houseNumber"],
                    req.Query["houseNumberAddition"], ct) is { } adres
                ? Api.Json(200, adres)
                : Api.Json(404, new Melding("Address not found"))));

        api.MapGet("/suggest", (HttpRequest req, ZoekService zoek, ILogger<Program> log, CancellationToken ct) =>
            Api.Uitvoeren(log, async () => Api.Json(200, await zoek.SuggestAsync(req.Query["q"], req.Query["limit"], ct))));

        api.MapGet("/status", (AdresService service, ILogger<Program> log, CancellationToken ct) =>
            Api.Uitvoeren(log, async () => Api.Json(200, await service.StatusAsync(ct))));

        api.MapLanden();
        api.MapApiDatabases();

        return app;
    }
}
