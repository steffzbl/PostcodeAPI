using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace PostcodeApi;

public sealed class UpdateOptions
{
    public const string Sectie = "Updates";

    public bool Aan { get; set; } = true;
    /// <summary>Hoe vaak er op de achtergrond gekeken wordt.</summary>
    public int Uren { get; set; } = 6;
    /// <summary>GitHub-repository ("eigenaar/naam") en branch waaruit de images gebouwd worden.</summary>
    public string Repo { get; set; } = "steffzbl/PostcodeAPI";
    public string Branch { get; set; } = "main";
    public string BagUrl { get; set; } = "https://service.pdok.nl/kadaster/bag/atom/downloads/bag-light.gpkg";
}

public sealed record SoftwareStatus(string Versie, string? Gebouwd, string? Nieuwste, string? NieuwsteBericht, DateTimeOffset? NieuwsteDatum,
    bool? UpdateBeschikbaar, string? Fout);

public sealed record DatabaseStatus(string? Geladen, DateTimeOffset? GeladenOp, long? Aantal, string? Nieuwste, bool? UpdateBeschikbaar, string? Fout);

public sealed record UpdateStatus(DateTimeOffset? Gecontroleerd, SoftwareStatus Software, DatabaseStatus Database);

/// <summary>
/// Kijkt of er een nieuwere softwareversie (laatste commit op GitHub) of een nieuwere BAG-stand (Last-Modified bij PDOK)
/// is. Alleen melden: bijwerken gebeurt buiten de API (compose Pull + Up, en de lader), zodat de API geen toegang tot
/// Docker nodig heeft.
/// </summary>
public sealed class UpdateControle(IHttpClientFactory http, IAdresBron bron, IOptions<UpdateOptions> opties, ILogger<UpdateControle> log)
{
    public const string Client = "updates";

    /// <summary>Commit waaruit deze image gebouwd is (build-argument VERSIE), of "onbekend".</summary>
    public static string Versie { get; } = Leeg(Environment.GetEnvironmentVariable("POSTCODEAPI_VERSIE")) ?? "onbekend";
    public static string? Gebouwd { get; } = Leeg(Environment.GetEnvironmentVariable("POSTCODEAPI_GEBOUWD"));

    private readonly SemaphoreSlim bezig = new(1, 1);
    private UpdateStatus? laatste;

    public UpdateStatus? Laatste => laatste;

    public async Task<UpdateStatus> ControleerAsync(CancellationToken ct)
    {
        await bezig.WaitAsync(ct);
        try
        {
            var software = await SoftwareAsync(ct);
            var database = await DatabaseAsync(ct);
            return laatste = new UpdateStatus(DateTimeOffset.UtcNow, software, database);
        }
        finally
        {
            bezig.Release();
        }
    }

    private async Task<SoftwareStatus> SoftwareAsync(CancellationToken ct)
    {
        var o = opties.Value;
        try
        {
            using var client = http.CreateClient(Client);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Uri.EscapeDataString(o.Repo.Split('/')[0])}/{Uri.EscapeDataString(o.Repo.Split('/')[^1])}/commits/{Uri.EscapeDataString(o.Branch)}");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return new(Versie, Gebouwd, null, null, null, null, $"GitHub antwoordde {(int)res.StatusCode}");
            using var json = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var sha = json.RootElement.GetProperty("sha").GetString();
            var commit = json.RootElement.GetProperty("commit");
            var bericht = commit.GetProperty("message").GetString()?.Split('\n')[0];
            var datum = commit.GetProperty("committer").GetProperty("date").GetDateTimeOffset();
            bool? nieuwer = Versie == "onbekend" || sha is null ? null : !sha.StartsWith(Versie, StringComparison.OrdinalIgnoreCase);
            return new(Versie, Gebouwd, sha, bericht, datum, nieuwer, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log.LogInformation("Softwareversie niet te controleren: {Fout}", ex.Message);
            return new(Versie, Gebouwd, null, null, null, null, "GitHub niet bereikbaar");
        }
    }

    private async Task<DatabaseStatus> DatabaseAsync(CancellationToken ct)
    {
        string? geladen = null;
        DateTimeOffset? geladenOp = null;
        long? aantal = null;
        try
        {
            var meta = await bron.HaalMetaAsync(ct);
            (geladen, geladenOp, aantal) = (meta.BronDatum, meta.GeladenOp, meta.Aantal);
        }
        catch (Exception ex) when (ex is GeenDataException or BronException)
        {
            // nog niets geladen of database niet bereikbaar: dan is elke stand bij PDOK nieuwer
        }

        try
        {
            using var client = http.CreateClient(Client);
            using var res = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, opties.Value.BagUrl), ct);
            res.EnsureSuccessStatusCode();
            var nieuwste = res.Content.Headers.LastModified?.UtcDateTime.ToString("O");
            if (nieuwste is null) return new(geladen, geladenOp, aantal, null, null, "PDOK gaf geen datum");
            return new(geladen, geladenOp, aantal, nieuwste, Nieuwer(nieuwste, geladen), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogInformation("BAG-stand niet te controleren: {Fout}", ex.Message);
            return new(geladen, geladenOp, aantal, null, null, "PDOK niet bereikbaar");
        }
    }

    /// <summary>Is de stand bij PDOK nieuwer dan de geladen stand? Onbekende of afwijkende geladen stand: ja.</summary>
    public static bool Nieuwer(string nieuwste, string? geladen)
    {
        if (!DateTimeOffset.TryParse(nieuwste, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var n)) return false;
        return geladen is null
               || !DateTimeOffset.TryParse(geladen, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var g)
               || n > g;
    }

    private static string? Leeg(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>Controleert bij de start en daarna elke <see cref="UpdateOptions.Uren"/> uur.</summary>
public sealed class UpdateWachter(UpdateControle controle, IOptions<UpdateOptions> opties) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!opties.Value.Aan) return;
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(Math.Max(1, opties.Value.Uren)));
        do
        {
            await controle.ControleerAsync(ct);
        }
        while (await timer.WaitForNextTickAsync(ct));
    }
}
