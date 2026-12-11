using System.Diagnostics;

namespace PostcodeLader;

/// <summary>
/// Downloadt bag-light.gpkg van PDOK (± 7,8 GB) naar een map. Slaat over als het lokale bestand al dezelfde
/// Last-Modified heeft, en hervat een afgebroken download (.part) als het bronbestand niet veranderd is.
/// Naast het bestand staat een .bron-bestand met de Last-Modified van PDOK.
/// </summary>
public sealed class Downloader(HttpClient http, Action<string> log)
{
    public const string StandaardUrl = "https://service.pdok.nl/kadaster/bag/atom/downloads/bag-light.gpkg";

    /// <summary>Last-Modified (ISO 8601) en grootte van het bronbestand.</summary>
    public async Task<(string BronDatum, long? Grootte)> KopAsync(string url, CancellationToken ct)
    {
        using var kop = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct);
        kop.EnsureSuccessStatusCode();
        var datum = kop.Content.Headers.LastModified?.UtcDateTime.ToString("O")
                    ?? throw new InvalidOperationException("Het BAG-bestand heeft geen Last-Modified.");
        return (datum, kop.Content.Headers.ContentLength);
    }

    /// <summary>
    /// Vrije ruimte op de schijf van een map. Op Linux moet het pad bestaan (een map, geen nog niet bestaand
    /// bestand). Lukt het niet, dan null: dan wordt niet vooraf gecontroleerd.
    /// </summary>
    private long? VrijeRuimte(string map)
    {
        try
        {
            return new DriveInfo(map).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            log($"Vrije schijfruimte niet te bepalen voor {map} ({ex.Message}); download gaat door zonder controle vooraf.");
            return null;
        }
    }

    public static string? LokaleBronDatum(string pad) =>
        File.Exists(pad) && File.Exists(pad + ".bron") ? File.ReadAllText(pad + ".bron").Trim() : null;

    public async Task<(string Pad, string BronDatum)> HaalAsync(string url, string pad, CancellationToken ct)
    {
        var (bronDatum, grootte) = await KopAsync(url, ct);
        if (LokaleBronDatum(pad) == bronDatum && (grootte is null || new FileInfo(pad).Length == grootte))
        {
            log($"{Path.GetFileName(pad)} is al de stand van {bronDatum}; niet opnieuw gedownload.");
            return (pad, bronDatum);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pad))!);
        var deel = pad + ".part";
        long begin = File.Exists(deel) && File.Exists(deel + ".bron") && File.ReadAllText(deel + ".bron").Trim() == bronDatum
            ? new FileInfo(deel).Length : 0;
        if (begin == 0) File.WriteAllText(deel + ".bron", bronDatum);

        if (grootte is not null && VrijeRuimte(Path.GetDirectoryName(Path.GetFullPath(pad))!) is { } vrij)
        {
            var nodig = grootte.Value - begin;
            if (vrij < nodig + 1_000_000_000)
                throw new InvalidOperationException($"Te weinig schijfruimte: {vrij / 1e9:F1} GB vrij, {nodig / 1e9:F1} GB nodig (+1 GB marge).");
        }

        log($"Downloaden {url} ({grootte / 1e9:F1} GB, stand {bronDatum}){(begin > 0 ? $", hervat vanaf {begin / 1e9:F1} GB" : "")}...");
        var vraag = new HttpRequestMessage(HttpMethod.Get, url);
        if (begin > 0) vraag.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(begin, null);
        using var antwoord = await http.SendAsync(vraag, HttpCompletionOption.ResponseHeadersRead, ct);
        antwoord.EnsureSuccessStatusCode();
        if (begin > 0 && antwoord.StatusCode != System.Net.HttpStatusCode.PartialContent)
        {
            log("Server hervat niet; opnieuw vanaf het begin.");
            begin = 0;
        }

        await using (var bron = await antwoord.Content.ReadAsStreamAsync(ct))
        await using (var doel = new FileStream(deel, begin > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
        {
            var buffer = new byte[1 << 20];
            long totaal = begin, gemeld = begin;
            var klok = Stopwatch.StartNew();
            int n;
            while ((n = await bron.ReadAsync(buffer, ct)) > 0)
            {
                await doel.WriteAsync(buffer.AsMemory(0, n), ct);
                totaal += n;
                if (totaal - gemeld >= 500_000_000)
                {
                    gemeld = totaal;
                    log($"  {totaal / 1e9:F1} GB ({(totaal - begin) / 1e6 / Math.Max(1, klok.Elapsed.TotalSeconds):F0} MB/s)");
                }
            }
        }
        if (grootte is not null && new FileInfo(deel).Length != grootte)
            throw new InvalidOperationException($"Download onvolledig: {new FileInfo(deel).Length:N0} van {grootte:N0} bytes. Opnieuw starten hervat.");

        File.Move(deel, pad, overwrite: true);
        File.Move(deel + ".bron", pad + ".bron", overwrite: true);
        log($"Gedownload: {pad}");
        return (pad, bronDatum);
    }
}
