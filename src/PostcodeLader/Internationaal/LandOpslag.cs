using Npgsql;
using NpgsqlTypes;
using PostcodeKern;

namespace PostcodeLader.Internationaal;

/// <summary>De geladen stand van een land (rij in public.landen).</summary>
public sealed record LandMeta(string Land, string Actief, string? Vorige, string? BronDatum, long Aantal, DateTimeOffset GeladenOp);

/// <summary>
/// Adressen van een ander land in PostgreSQL: per stand een schema xx_JJJJMMDDUUMM met de tabellen adressen en plaatsen.
/// De verwijzing naar de actieve stand staat in public.landen; de API leest nooit een half geladen stand.
/// </summary>
public sealed class LandOpslag(NpgsqlDataSource db)
{
    public static async Task InitAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using (var slot = new NpgsqlCommand($"SELECT pg_advisory_lock({DatabaseTabellen.Slot})", c)) await slot.ExecuteNonQueryAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand(DatabaseTabellen.Sql, c);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            await using var vrij = new NpgsqlCommand($"SELECT pg_advisory_unlock({DatabaseTabellen.Slot})", c);
            await vrij.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    public async Task<LandMeta?> MetaAsync(string land, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT actief, vorige, brondatum, aantal, geladen_op FROM public.landen WHERE land = $1");
        cmd.Parameters.Add(new() { Value = land });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct)
            ? new LandMeta(land, r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt64(3), r.GetFieldValue<DateTimeOffset>(4))
            : null;
    }

    public async Task ZetMetaAsync(LandMeta m, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            INSERT INTO public.landen (land, actief, vorige, brondatum, aantal, geladen_op) VALUES ($1, $2, $3, $4, $5, $6)
            ON CONFLICT (land) DO UPDATE SET actief = $2, vorige = $3, brondatum = $4, aantal = $5, geladen_op = $6
            """);
        cmd.Parameters.Add(new() { Value = m.Land });
        cmd.Parameters.Add(new() { Value = Stand(m.Actief) });
        cmd.Parameters.Add(new() { Value = (object?)m.Vorige ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = (object?)m.BronDatum ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = m.Aantal });
        cmd.Parameters.Add(new() { Value = m.GeladenOp.ToUniversalTime() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<string>> StandenAsync(string land, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT nspname FROM pg_namespace WHERE nspname LIKE $1 ORDER BY nspname");
        cmd.Parameters.Add(new() { Value = land + "\\_%" });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var lijst = new List<string>();
        while (await r.ReadAsync(ct))
            if (Landen.IsStand(r.GetString(0)) && r.GetString(0).StartsWith(land + "_", StringComparison.Ordinal)) lijst.Add(r.GetString(0));
        return lijst;
    }

    public Task MaakStandAsync(string stand, CancellationToken ct) => Voer($"""
        CREATE SCHEMA "{Stand(stand)}";
        CREATE TABLE "{stand}".adressen (
            postcode      text NOT NULL,
            huisnummer    int  NOT NULL,
            toevoeging    text NOT NULL,
            nummer2       int,
            nummertekst   text NOT NULL,
            straat        text NOT NULL,
            straat_alt    text,
            plaats        text NOT NULL,
            plaats_alt    text,
            gemeente      text,
            regio         text,
            lat           double precision,
            lon           double precision,
            straatsleutel text COLLATE "C" NOT NULL,   -- zoeksleutel van straat (kleine letters, zonder accenten)
            straatsleutel2 text COLLATE "C",           -- idem van straat_alt
            plaatssleutel text COLLATE "C" NOT NULL);
        """, ct);

    public async Task<long> SchrijfAsync(string stand, IEnumerable<LandAdres> adressen, Action<long> voortgang, CancellationToken ct)
    {
        await using var verbinding = await db.OpenConnectionAsync(ct);
        await using (var zet = new NpgsqlCommand("SET synchronous_commit = off", verbinding)) await zet.ExecuteNonQueryAsync(ct);
        await using var s = await verbinding.BeginBinaryImportAsync(
            $"COPY \"{Stand(stand)}\".adressen (postcode, huisnummer, toevoeging, nummer2, nummertekst, straat, straat_alt, plaats, plaats_alt, " +
            "gemeente, regio, lat, lon, straatsleutel, straatsleutel2, plaatssleutel) FROM STDIN (FORMAT BINARY)", ct);
        long n = 0;
        foreach (var a in adressen)
        {
            ct.ThrowIfCancellationRequested();
            await s.StartRowAsync(ct);
            await s.WriteAsync(a.Postcode, NpgsqlDbType.Text, ct);
            await s.WriteAsync(a.Huisnummer, NpgsqlDbType.Integer, ct);
            await s.WriteAsync(a.Toevoeging, NpgsqlDbType.Text, ct);
            if (a.Nummer2 is { } n2) await s.WriteAsync(n2, NpgsqlDbType.Integer, ct); else await s.WriteNullAsync(ct);
            await s.WriteAsync(a.NummerTekst, NpgsqlDbType.Text, ct);
            await s.WriteAsync(a.Straat, NpgsqlDbType.Text, ct);
            await Tekst(s, a.StraatAlt, ct);
            await s.WriteAsync(a.Plaats, NpgsqlDbType.Text, ct);
            await Tekst(s, a.PlaatsAlt, ct);
            await Tekst(s, a.Gemeente, ct);
            await Tekst(s, a.Regio, ct);
            if (a.Lat is { } lat) await s.WriteAsync(lat, NpgsqlDbType.Double, ct); else await s.WriteNullAsync(ct);
            if (a.Lon is { } lon) await s.WriteAsync(lon, NpgsqlDbType.Double, ct); else await s.WriteNullAsync(ct);
            await s.WriteAsync(Zoeken.Sleutel(a.Straat), NpgsqlDbType.Text, ct);
            await Tekst(s, a.StraatAlt is null ? null : Zoeken.Sleutel(a.StraatAlt), ct);
            await s.WriteAsync(Zoeken.Sleutel(a.Plaats), NpgsqlDbType.Text, ct);
            if (++n % 500_000 == 0) voortgang(n);
        }
        await s.CompleteAsync(ct);
        return n;
    }

    /// <summary>Indexen en de plaatsentabel (na het schrijven: sneller dan tijdens).</summary>
    public Task IndexeerAsync(string stand, CancellationToken ct) => Voer($"""
        SET maintenance_work_mem = '512MB';
        CREATE INDEX ON "{Stand(stand)}".adressen (postcode, huisnummer);
        CREATE INDEX ON "{stand}".adressen (nummer2) WHERE nummer2 IS NOT NULL;
        CREATE INDEX ON "{stand}".adressen (straatsleutel);
        CREATE INDEX ON "{stand}".adressen (straatsleutel2) WHERE straatsleutel2 IS NOT NULL;
        CREATE INDEX ON "{stand}".adressen (plaatssleutel, straatsleutel);
        CREATE TABLE "{stand}".plaatsen AS
            SELECT plaatssleutel AS sleutel, min(plaats) AS naam, min(plaats_alt) AS alt, min(gemeente) AS gemeente,
                   min(regio) AS regio, count(*) AS adressen
            FROM "{stand}".adressen GROUP BY plaatssleutel;
        CREATE INDEX ON "{stand}".plaatsen (sleutel);
        ANALYZE "{stand}".adressen;
        ANALYZE "{stand}".plaatsen;
        """, ct);

    public async Task<int> TelAsync(string stand, string postcode, int huisnummer, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand($"SELECT count(*) FROM \"{Stand(stand)}\".adressen WHERE postcode = $1 AND huisnummer = $2");
        cmd.Parameters.Add(new() { Value = postcode });
        cmd.Parameters.Add(new() { Value = huisnummer });
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public Task VerwijderStandAsync(string stand, CancellationToken ct) => Voer($"DROP SCHEMA IF EXISTS \"{Stand(stand)}\" CASCADE", ct);

    public async Task VerwijderMetaAsync(string land, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("DELETE FROM public.landen WHERE land = $1; ");
        cmd.Parameters.Add(new() { Value = land });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string Stand(string stand) =>
        Landen.IsStand(stand) ? stand : throw new InvalidOperationException($"Ongeldige standnaam '{stand}'.");

    private static Task Tekst(NpgsqlBinaryImporter s, string? waarde, CancellationToken ct) =>
        waarde is null ? s.WriteNullAsync(ct) : s.WriteAsync(waarde, NpgsqlDbType.Text, ct);

    private async Task Voer(string sql, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(sql);
        cmd.CommandTimeout = 0;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>
/// Laadt alle adressen van een land in een nieuwe stand en maakt die pas actief als het aantal klopt. Daarna blijven
/// alleen de nieuwe en de vorige stand bestaan; een kapotte of half geladen stand wordt verwijderd.
/// </summary>
public sealed class LandLader(LandOpslag opslag, Action<string> log)
{
    public async Task<LandMeta> LaadAsync(Land land, IEnumerable<LandAdres> adressen, string? bronDatum, long? minAantal, CancellationToken ct)
    {
        var oud = await opslag.MetaAsync(land.Code, ct);
        await RuimOpAsync(land.Code, oud?.Actief, oud?.Vorige, ct);
        var stand = Landen.NieuweStand(land.Code, DateTimeOffset.UtcNow);
        if (stand == oud?.Actief || stand == oud?.Vorige)
            throw new InvalidOperationException($"Stand {stand} is in gebruik; probeer het over een minuut opnieuw.");
        await opslag.MaakStandAsync(stand, ct);
        log($"Laden in nieuwe stand {stand} (actief blijft voorlopig: {oud?.Actief ?? "geen"}).");
        var klok = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var aantal = await opslag.SchrijfAsync(stand, adressen, n => log($"  {n:N0} adressen ({klok.Elapsed.TotalMinutes:F1} min)"), ct);
            log($"Geschreven: {aantal:N0} adressen ({klok.Elapsed.TotalMinutes:F1} min). Indexen maken…");
            var minimum = minAantal ?? land.MinAantal;
            if (aantal < minimum)
                throw new InvalidOperationException($"Maar {aantal:N0} adressen geladen (minimum {minimum:N0}); {oud?.Actief ?? "niets"} blijft actief.");
            await opslag.IndexeerAsync(stand, ct);
            log($"Indexen en plaatsen klaar ({klok.Elapsed.TotalMinutes:F1} min).");
            var meta = new LandMeta(land.Code, stand, oud?.Actief, bronDatum, aantal, DateTimeOffset.UtcNow);
            await opslag.ZetMetaAsync(meta, ct);
            log($"Actief: {stand}. Vorige (voor terugdraaien): {oud?.Actief ?? "geen"}.");
            await RuimOpAsync(land.Code, stand, oud?.Actief, ct);
            return meta;
        }
        catch
        {
            await opslag.VerwijderStandAsync(stand, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Alle standen van een land weg, en de verwijzing ook: de API meldt het land daarna als niet geladen.</summary>
    public async Task VerwijderAsync(string land, CancellationToken ct)
    {
        await opslag.VerwijderMetaAsync(land, ct);
        foreach (var s in await opslag.StandenAsync(land, ct))
        {
            log($"Verwijderen: {s}");
            await opslag.VerwijderStandAsync(s, ct);
        }
    }

    private async Task RuimOpAsync(string land, string? actief, string? vorige, CancellationToken ct)
    {
        foreach (var s in await opslag.StandenAsync(land, ct))
        {
            if (s == actief || s == vorige) continue;
            log($"Opruimen: stand {s}");
            await opslag.VerwijderStandAsync(s, ct);
        }
    }
}
