using Microsoft.Extensions.Options;

namespace PostcodeApi;

/// <summary>
/// Wie mag de API aanroepen:
///   - andere systemen alleen met een geldige API-sleutel in de header X-Api-Key (of Authorization: Bearer …),
///     binnen de toegestane IP-adressen en het maximum per minuut van die sleutel;
///   - de testpagina met de sessiecookie van een ingelogde gebruiker (HttpOnly, SameSite=Strict, alleen dezelfde herkomst).
/// Geen CORS: browsers op andere sites krijgen de antwoorden niet te zien.
/// </summary>
public static class Beveiliging
{
    /// <summary>De API-sleutel van deze aanvraag (in HttpContext.Items), als er met een sleutel is aangeroepen.</summary>
    public const string SleutelItem = "api-sleutel";

    public static TBuilder MetApiToegang<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (ctx, next) => await ControleerApiAsync(ctx.HttpContext) ?? await next(ctx));

    public static string IpVan(HttpContext http)
    {
        var ip = http.Connection.RemoteIpAddress;
        return ip is null ? "onbekend" : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }

    internal static async Task<IResult?> ControleerApiAsync(HttpContext http)
    {
        var toegang = http.RequestServices.GetRequiredService<Toegang>();
        var log = http.RequestServices.GetRequiredService<ILogger<Toegang>>();
        var req = http.Request;
        var ip = IpVan(http);

        if (req.Query.Keys.Any(k => k.Contains("key", StringComparison.OrdinalIgnoreCase) || k.Equals("token", StringComparison.OrdinalIgnoreCase)))
            return Api.Json(400, new Melding("Send the API key in the X-Api-Key header, not in the URL"));

        var sleutel = req.Headers["X-Api-Key"].ToString().Trim();
        var auth = req.Headers.Authorization.ToString();
        if (sleutel.Length == 0 && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) sleutel = auth[7..].Trim();

        if (sleutel.Length > 0)
        {
            var s = Geheimen.LijktOpApiSleutel(sleutel) ? await toegang.SleutelAsync(sleutel, http.RequestAborted) : null;
            if (s is null || s.Ingetrokken is not null || s.Verloopt <= DateTimeOffset.UtcNow)
            {
                log.LogWarning("Ongeldige, ingetrokken of verlopen API-sleutel ({Begin}…) vanaf {Ip}", Geheimen.Voorvoegsel(sleutel), ip);
                return Geweigerd(http, toegang, ip);
            }
            if (!Geheimen.IpToegestaan(http.Connection.RemoteIpAddress, s.ToegestaneIps))
            {
                log.LogWarning("API-sleutel {Naam} ({Id}) gebruikt vanaf niet-toegestaan adres {Ip}", s.Naam, s.Id, ip);
                return Api.Json(403, new Melding("API key not allowed from this address"));
            }
            if (!toegang.Binnen($"sleutel:{s.Id}", s.PerMinuut ?? toegang.Opties.SleutelPerMinuut)) return TeVeel(http);
            http.Items[SleutelItem] = s;
            toegang.Tel(s.Id);
            return null;
        }

        var gebruiker = await toegang.GebruikerAsync(http);
        if (gebruiker is not null)
        {
            // De cookie gaat door SameSite=Strict al niet mee vanaf andere sites; dit is een tweede slot.
            var site = req.Headers["Sec-Fetch-Site"].ToString();
            if (site.Length > 0 && site is not ("same-origin" or "none")) return Api.Json(403, new Melding("Cross-site request refused"));
            if (!toegang.Binnen($"sessie:{gebruiker.Id}", toegang.Opties.SessiePerMinuut)) return TeVeel(http);
            return null;
        }

        return Geweigerd(http, toegang, ip);
    }

    private static IResult Geweigerd(HttpContext http, Toegang toegang, string ip)
    {
        // Raden van sleutels afremmen: hooguit 30 geweigerde aanvragen per minuut per adres.
        if (!toegang.Binnen($"fout:{ip}", 30)) return TeVeel(http);
        http.Response.Headers.WWWAuthenticate = "ApiKey header=\"X-Api-Key\"";
        return Api.Json(401, new Melding("Unauthorized: an API key (header X-Api-Key) is required"));
    }

    internal static IResult TeVeel(HttpContext http)
    {
        http.Response.Headers.RetryAfter = "60";
        return Api.Json(429, new Melding("Too many requests"));
    }

    /// <summary>De vertrouwde proxy's uit de instelling (ongeldige adressen geven een fout bij de start).</summary>
    public static List<System.Net.IPAddress> Proxies(string? lijst) =>
        string.IsNullOrWhiteSpace(lijst) ? []
        : lijst.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => System.Net.IPAddress.TryParse(d, out var ip) ? ip
                : throw new InvalidOperationException($"Beveiliging__Proxies: ongeldig IP-adres '{d}'."))
            .ToList();

    /// <summary>
    /// Alleen https (na de proxy-headers): gewone http wordt geweigerd, zodat wachtwoorden, cookies en API-sleutels
    /// nooit onversleuteld over het netwerk gaan. /gezond blijft open voor de Docker-healthcheck.
    /// </summary>
    public static IApplicationBuilder UseAlleenHttps(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (http.Request.IsHttps || http.Request.Path.Equals("/gezond", StringComparison.OrdinalIgnoreCase))
        {
            await next(http);
            return;
        }
        http.Response.StatusCode = 403;
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsJsonAsync(new Melding("Use https"), JsonOpties.Standaard);
    });

    /// <summary>Beveiligingsheaders op elk antwoord. De pagina's laden geen scripts of stijlen van buiten en geen inline code.</summary>
    public static IApplicationBuilder UseBeveiligingsHeaders(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var h = http.Response.Headers;
        h.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; " +
                                  "font-src 'self'; manifest-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h.CacheControl = "no-store";
        if (http.Request.IsHttps)
        {
            h.StrictTransportSecurity = "max-age=31536000";
            h["Cross-Origin-Opener-Policy"] = "same-origin";     // browsers negeren deze header over http
        }
        await next(http);
    });
}
