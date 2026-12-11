using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PostcodeKern;
using PostcodeLader.Internationaal;

namespace PostcodeLader;

/// <summary>
/// De lader als vaste dienst (opdracht 'dienst'): voert de taken uit die de beheerpagina in public.taken zet
/// (laden/bijwerken, verwijderen, controleren), zet geplande updates klaar, controleert elke 6 uur of de bronnen een
/// nieuwere stand hebben en meldt elke halve minuut de schijfruimte. De API heeft zo geen toegang tot Docker nodig.
/// </summary>
public sealed class Dienst(NpgsqlDataSource db, string map, Action<string> log)
{
    private static readonly TimeSpan Wacht = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StatusElke = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ControleElke = TimeSpan.FromHours(6);
    private readonly TimeZoneInfo zone = Planning.Zone();

    public async Task DraaiAsync(CancellationToken ct)
    {
        for (var poging = 1; ; poging++)
        {
            try { await LandOpslag.InitAsync(db, ct); break; }
            catch (NpgsqlException ex) when (poging < 60)
            {
                log($"Database nog niet bruikbaar ({ex.Message}); opnieuw over 5 s.");
                await Task.Delay(5000, ct);
            }
        }
        await Voer("UPDATE public.taken SET status = 'fout', klaar = now(), voortgang = 'Onderbroken: de lader is herstart.' " +
                   "WHERE status IN ('bezig', 'annuleren')", ct);
        log($"Lader-dienst gestart (map {map}, tijdzone {zone.Id}).");

        var volgendeStatus = DateTimeOffset.MinValue;
        var volgendeControle = DateTimeOffset.UtcNow.AddMinutes(1);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (DateTimeOffset.UtcNow >= volgendeStatus)
                {
                    await SchrijfStatusAsync(ct);
                    volgendeStatus = DateTimeOffset.UtcNow + StatusElke;
                }
                await PlanningAsync(ct);
                if (DateTimeOffset.UtcNow >= volgendeControle)
                {
                    await ControleerAsync(null, ct);
                    volgendeControle = DateTimeOffset.UtcNow + ControleElke;
                }
                if (await PakTaakAsync(ct) is { } taak) await VoerUitAsync(taak, ct);
                else await Task.Delay(Wacht, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                log($"FOUT in de dienst: {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
    }

    private sealed record Taak(long Id, string Land, string Soort, bool Forceer);

    private async Task<Taak?> PakTaakAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            UPDATE public.taken SET status = 'bezig', gestart = now()
            WHERE id = (SELECT id FROM public.taken WHERE status = 'wacht' ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING id, land, soort, forceer
            """);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new Taak(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)) : null;
    }

    /// <summary>Voert één taak uit; het logboek en de voortgang gaan elke paar seconden naar de database.</summary>
    private async Task VoerUitAsync(Taak taak, CancellationToken ct)
    {
        using var annuleer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var regels = new List<string>();
        var slot = new object();
        void TaakLog(string s)
        {
            var regel = $"[{DateTime.UtcNow:HH:mm:ss}] {s}";
            log($"taak {taak.Id} ({taak.Soort} {taak.Land}): {s}");
            lock (slot)
            {
                regels.Add(regel);
                if (regels.Count > 300) regels.RemoveAt(0);
            }
        }
        async Task BewaarAsync(string? status)
        {
            string tekst, laatste;
            lock (slot) { tekst = string.Join('\n', regels); laatste = regels.LastOrDefault() ?? ""; }
            await using var cmd = db.CreateCommand(status is null
                ? "UPDATE public.taken SET log = $2, voortgang = $3 WHERE id = $1 RETURNING status"
                : "UPDATE public.taken SET log = $2, voortgang = $3, status = $4, klaar = now() WHERE id = $1 RETURNING status");
            cmd.Parameters.Add(new() { Value = taak.Id });
            cmd.Parameters.Add(new() { Value = tekst });
            cmd.Parameters.Add(new() { Value = laatste });
            if (status is not null) cmd.Parameters.Add(new() { Value = status });
            if (await cmd.ExecuteScalarAsync(CancellationToken.None) is DatabaseTabellen.Annuleren && status is null) annuleer.Cancel();
        }

        var bewaarder = Task.Run(async () =>
        {
            while (!annuleer.IsCancellationRequested)
            {
                try { await Task.Delay(3000, annuleer.Token); await BewaarAsync(null); }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { log($"Voortgang bewaren mislukt: {ex.Message}"); }
            }
        });

        string eind;
        try
        {
            switch (taak.Soort)
            {
                case DatabaseTabellen.Laden: await LaadAsync(taak.Land, taak.Forceer, TaakLog, annuleer.Token); break;
                case DatabaseTabellen.Verwijderen: await VerwijderAsync(taak.Land, TaakLog, annuleer.Token); break;
                case DatabaseTabellen.Controleren: await ControleerAsync(TaakLog, annuleer.Token); break;
                default: throw new InvalidOperationException($"Onbekende taak '{taak.Soort}'.");
            }
            eind = DatabaseTabellen.Klaar;
            TaakLog("Klaar.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            eind = DatabaseTabellen.Geannuleerd;
            TaakLog("Geannuleerd.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            eind = DatabaseTabellen.Fout;
            TaakLog($"FOUT: {ex.Message}");
        }
        await annuleer.CancelAsync();
        await bewaarder;
        await BewaarAsync(eind);
        await SchrijfStatusAsync(CancellationToken.None);
    }

    // ---- Laden / bijwerken

    private async Task LaadAsync(string code, bool forceer, Action<string> taakLog, CancellationToken ct)
    {
        var land = Landen.Zoek(code) ?? throw new InvalidOperationException($"Land '{code}' staat niet in landen.json.");
        using var http = Http();
        var downloader = new Downloader(http, taakLog);
        var bestanden = await Bronnen.BestandenAsync(land, http, ct);
        var datums = new List<string>();
        foreach (var b in bestanden) datums.Add((await downloader.KopAsync(b.Url, ct)).BronDatum);
        var bronDatum = datums.Max(StringComparer.Ordinal)!;
        await ZetBronstandAsync(code, bronDatum, null, ct);
        var geladen = await GeladenDatumAsync(code, ct);
        taakLog($"{land.Naam("nl")}: bron {bronDatum}, geladen {geladen ?? "niets"}.");
        if (geladen == bronDatum && !forceer)
        {
            taakLog("Al de nieuwste stand; niets te doen (kies 'opnieuw laden' om toch te laden).");
            return;
        }

        var landMap = code == Landen.Nederland ? map : Path.Combine(map, code);
        Directory.CreateDirectory(landMap);
        var paden = new List<string>();
        foreach (var b in bestanden) paden.Add((await downloader.HaalAsync(b.Url, Path.Combine(landMap, b.Naam), ct)).Pad);

        if (code == Landen.Nederland)
        {
            var gemeenten = await new PdokGemeenteBron(http).HaalAsync(ct);
            taakLog($"{gemeenten.Count} gemeenten met provincie opgehaald (PDOK Locatieserver).");
            var lezer = new GpkgLezer(paden[0], gemeenten);
            var r = await new Lader(new PgOpslag(db), taakLog).LaadAsync(lezer.Lees(), new LaadOpties
            {
                BronDatum = bronDatum, MinAantal = land.MinAantal, MinPlaatsen = 2_000, MinStraten = 100_000,
            }, ct);
            taakLog($"{r.Aantal:N0} adressen, {r.Plaatsen:N0} woonplaatsen, {r.Straten:N0} straten.");
        }
        else
        {
            var bron = Bronnen.Voor(land) ?? throw new InvalidOperationException($"Geen lezer '{land.Lezer}' voor {code}.");
            await new LandLader(new LandOpslag(db), taakLog).LaadAsync(land, bron.Lees(paden, taakLog), bronDatum, null, ct);
        }

        if (await DownloadsVerwijderenAsync(ct))
        {
            foreach (var p in paden)
            {
                File.Delete(p);
                File.Delete(p + ".bron");
            }
            taakLog("Gedownloade bestanden verwijderd (instelling in het beheer).");
        }
    }

    private async Task VerwijderAsync(string code, Action<string> taakLog, CancellationToken ct)
    {
        var land = Landen.Zoek(code) ?? throw new InvalidOperationException($"Land '{code}' staat niet in landen.json.");
        if (code == Landen.Nederland)
        {
            await Voer("DELETE FROM public.meta", ct, stil: true);
            var opslag = new PgOpslag(db);
            foreach (var s in await opslag.StandenAsync(ct))
            {
                taakLog($"Verwijderen: {s}");
                await opslag.VerwijderStandAsync(s, ct);
            }
            foreach (var f in Directory.Exists(map) ? Directory.GetFiles(map, "bag-light.gpkg*") : []) File.Delete(f);
        }
        else
        {
            await new LandLader(new LandOpslag(db), taakLog).VerwijderAsync(code, ct);
            var landMap = Path.Combine(map, code);
            if (Directory.Exists(landMap)) Directory.Delete(landMap, recursive: true);
        }
        await Voer($"DELETE FROM public.bronstand WHERE land = '{code}'", ct);
        taakLog($"{land.Naam("nl")} verwijderd.");
    }

    // ---- Controleren of de bronnen een nieuwere stand hebben (voor de melding op de beheerpagina)

    private async Task ControleerAsync(Action<string>? taakLog, CancellationToken ct)
    {
        using var http = Http(TimeSpan.FromMinutes(1));
        var downloader = new Downloader(http, _ => { });
        foreach (var land in Landen.Alle)
        {
            if (await GeladenDatumAsync(land.Code, ct) is null && !await GeladenAsync(land.Code, ct)) continue;
            try
            {
                var bestanden = await Bronnen.BestandenAsync(land, http, ct);
                var datums = new List<string>();
                foreach (var b in bestanden) datums.Add((await downloader.KopAsync(b.Url, ct)).BronDatum);
                var nieuwste = datums.Max(StringComparer.Ordinal)!;
                await ZetBronstandAsync(land.Code, nieuwste, null, ct);
                taakLog?.Invoke($"{land.Naam("nl")}: nieuwste stand bij de bron {nieuwste}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
            {
                await ZetBronstandAsync(land.Code, null, ex.Message, ct);
                taakLog?.Invoke($"{land.Naam("nl")}: controle mislukt ({ex.Message}).");
            }
        }
    }

    // ---- Planning: een taak klaarzetten als het moment voorbij is

    private async Task PlanningAsync(CancellationToken ct)
    {
        var lijst = new List<(string Land, Planning P, DateTimeOffset? Volgende)>();
        await using (var cmd = db.CreateCommand("SELECT land, frequentie, dag, maand, uur, volgende FROM public.planning WHERE frequentie <> 'uit'"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                lijst.Add((r.GetString(0), new Planning { Frequentie = r.GetString(1), Dag = r.GetInt32(2), MaandVanJaar = r.GetInt32(3), Uur = r.GetInt32(4) },
                    r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5)));

        var nu = DateTimeOffset.UtcNow;
        foreach (var (land, p, volgende) in lijst)
        {
            if (!Landen.IsLand(land)) continue;
            if (volgende is null || volgende > nu)
            {
                if (volgende is null) await ZetVolgendeAsync(land, p.Volgende(nu, zone), null, ct);
                continue;
            }
            await using (var cmd = db.CreateCommand("""
                INSERT INTO public.taken (land, soort, door)
                SELECT $1, 'laden', 'planning'
                WHERE NOT EXISTS (SELECT 1 FROM public.taken WHERE land = $1 AND status IN ('wacht', 'bezig'))
                """))
            {
                cmd.Parameters.Add(new() { Value = land });
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await ZetVolgendeAsync(land, p.Volgende(nu, zone), nu, ct);
            log($"Planning: bijwerken van {land} klaargezet.");
        }
    }

    private async Task ZetVolgendeAsync(string land, DateTimeOffset? volgende, DateTimeOffset? laatst, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("UPDATE public.planning SET volgende = $2, laatst = COALESCE($3, laatst) WHERE land = $1");
        cmd.Parameters.Add(new() { Value = land });
        cmd.Parameters.Add(new() { Value = (object?)volgende?.ToUniversalTime() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        cmd.Parameters.Add(new() { Value = (object?)laatst?.ToUniversalTime() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- Status: schijfruimte en grootte van de downloads per land

    private async Task SchrijfStatusAsync(CancellationToken ct)
    {
        long? totaal = null, vrij = null;
        try
        {
            Directory.CreateDirectory(map);
            var d = new DriveInfo(map);
            (totaal, vrij) = (d.TotalSize, d.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }

        var downloads = new Dictionary<string, long>();
        foreach (var land in Landen.Alle)
        {
            var bestanden = land.Code == Landen.Nederland
                ? (Directory.Exists(map) ? Directory.GetFiles(map, "bag-light.gpkg*") : [])
                : Directory.Exists(Path.Combine(map, land.Code)) ? Directory.GetFiles(Path.Combine(map, land.Code), "*", SearchOption.AllDirectories) : [];
            var som = bestanden.Sum(f => new FileInfo(f).Length);
            if (som > 0) downloads[land.Code] = som;
        }

        await using var cmd = db.CreateCommand("""
            INSERT INTO public.lader_status (id, bijgewerkt, schijf_totaal, schijf_vrij, downloads, versie) VALUES (1, now(), $1, $2, $3, $4)
            ON CONFLICT (id) DO UPDATE SET bijgewerkt = now(), schijf_totaal = $1, schijf_vrij = $2, downloads = $3, versie = $4
            """);
        cmd.Parameters.Add(new() { Value = (object?)totaal ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bigint });
        cmd.Parameters.Add(new() { Value = (object?)vrij ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bigint });
        cmd.Parameters.Add(new() { Value = JsonSerializer.Serialize(downloads) });
        cmd.Parameters.Add(new() { Value = Environment.GetEnvironmentVariable("POSTCODEAPI_VERSIE") ?? "onbekend" });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- Hulp

    private async Task<string?> GeladenDatumAsync(string land, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(land == Landen.Nederland
            ? "SELECT brondatum FROM public.meta WHERE id = 1"
            : "SELECT brondatum FROM public.landen WHERE land = $1");
        if (land != Landen.Nederland) cmd.Parameters.Add(new() { Value = land });
        try { return await cmd.ExecuteScalarAsync(ct) as string; }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable) { return null; }
    }

    private async Task<bool> GeladenAsync(string land, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(land == Landen.Nederland
            ? "SELECT count(*) FROM public.meta"
            : "SELECT count(*) FROM public.landen WHERE land = $1");
        if (land != Landen.Nederland) cmd.Parameters.Add(new() { Value = land });
        try { return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0; }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable) { return false; }
    }

    private async Task ZetBronstandAsync(string land, string? nieuwste, string? fout, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            INSERT INTO public.bronstand (land, nieuwste, gecontroleerd, fout) VALUES ($1, $2, now(), $3)
            ON CONFLICT (land) DO UPDATE SET nieuwste = COALESCE($2, public.bronstand.nieuwste), gecontroleerd = now(), fout = $3
            """);
        cmd.Parameters.Add(new() { Value = land });
        cmd.Parameters.Add(new() { Value = (object?)nieuwste ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = (object?)fout ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<bool> DownloadsVerwijderenAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT waarde FROM public.instellingen WHERE sleutel = $1");
        cmd.Parameters.Add(new() { Value = DatabaseTabellen.InstellingDownloadsWeg });
        return await cmd.ExecuteScalarAsync(ct) as string != "nee";
    }

    private async Task Voer(string sql, CancellationToken ct, bool stil = false)
    {
        try
        {
            await using var cmd = db.CreateCommand(sql);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (stil && ex.SqlState == PostgresErrorCodes.UndefinedTable) { }
    }

    private static HttpClient Http(TimeSpan? timeout = null)
    {
        var http = new HttpClient { Timeout = timeout ?? Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PostcodeLader/1.0 (+https://github.com/steffzbl/PostcodeAPI)");
        return http;
    }
}
