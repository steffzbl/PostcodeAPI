using Npgsql;
using NpgsqlTypes;
using PostcodeKern;

namespace PostcodeLader;

/// <summary>
/// PostgreSQL: per stand een schema bag_JJJJMMDDUUMM met de tabellen adressen, plaatsen en straten; de verwijzing naar
/// de actieve stand staat in public.meta (één rij). Schrijven met COPY (binair), indexen pas na het schrijven.
/// </summary>
public sealed class PgOpslag(NpgsqlDataSource db) : IBagOpslag
{
    private const string MetaTabel = """
        CREATE TABLE IF NOT EXISTS public.meta (
            id         int PRIMARY KEY CHECK (id = 1),
            actief     text NOT NULL,
            vorige     text,
            brondatum  text,
            aantal     bigint NOT NULL,
            geladen_op timestamptz NOT NULL)
        """;

    public async Task<Meta?> HaalMetaAsync(CancellationToken ct)
    {
        await Voer(MetaTabel, ct);
        await using var cmd = db.CreateCommand("SELECT actief, vorige, brondatum, aantal, geladen_op FROM public.meta WHERE id = 1");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Meta
        {
            ActieveTabel = r.GetString(0), VorigeTabel = r.IsDBNull(1) ? null : r.GetString(1),
            BronDatum = r.IsDBNull(2) ? null : r.GetString(2), Aantal = r.GetInt64(3), GeladenOp = r.GetFieldValue<DateTimeOffset>(4),
        };
    }

    public async Task ZetMetaAsync(Meta meta, CancellationToken ct)
    {
        await Voer(MetaTabel, ct);
        await using var cmd = db.CreateCommand("""
            INSERT INTO public.meta (id, actief, vorige, brondatum, aantal, geladen_op) VALUES (1, $1, $2, $3, $4, $5)
            ON CONFLICT (id) DO UPDATE SET actief = $1, vorige = $2, brondatum = $3, aantal = $4, geladen_op = $5
            """);
        cmd.Parameters.Add(new() { Value = Stand(meta.ActieveTabel) });
        cmd.Parameters.Add(new() { Value = (object?)meta.VorigeTabel ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = (object?)meta.BronDatum ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new() { Value = meta.Aantal });
        cmd.Parameters.Add(new() { Value = meta.GeladenOp.ToUniversalTime() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<string>> StandenAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT nspname FROM pg_namespace WHERE nspname LIKE 'bag\\_%' ORDER BY nspname");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var lijst = new List<string>();
        while (await r.ReadAsync(ct))
            if (Meta.IsStand(r.GetString(0))) lijst.Add(r.GetString(0));
        return lijst;
    }

    public Task MaakStandAsync(string stand, CancellationToken ct) => Voer($"""
        CREATE SCHEMA "{Stand(stand)}";
        CREATE TABLE "{stand}".adressen (
            postcode            text    NOT NULL,
            sleutel             text    COLLATE "C" NOT NULL,   -- 00001|A|1 (huisnummer|huisletter|toevoeging)
            huisnummer          int     NOT NULL,
            huisletter          text,
            toevoeging          text,
            straat              text    NOT NULL,
            woonplaats          text    NOT NULL,
            woonplaatscode      text,
            gemeentecode        text,
            gemeente            text,
            provincie           text,
            nummeraanduiding_id text,
            object_id           text,
            soort               text    NOT NULL,
            gebruiksdoel        text,
            oppervlakte         int,
            status              text);
        CREATE TABLE "{stand}".plaatsen (
            code         text   NOT NULL,
            naam         text   NOT NULL,
            gemeente     text,
            gemeentecode text,
            provincie    text,
            adressen     bigint NOT NULL,
            straten      bigint NOT NULL);
        CREATE TABLE "{stand}".straten (
            plaatscode text NOT NULL,
            sleutel    text COLLATE "C" NOT NULL,                -- zoeksleutel: kleine letters, zonder accenten
            naam       text NOT NULL,
            nummers    text NOT NULL);                           -- 2513AA=1-23/2;2513AB=2-30/2
        """, ct);

    public async Task SchrijfAdressenAsync(string stand, IEnumerable<Adres> adressen, CancellationToken ct)
    {
        await using var verbinding = await db.OpenConnectionAsync(ct);
        await using (var zet = new NpgsqlCommand("SET synchronous_commit = off", verbinding)) await zet.ExecuteNonQueryAsync(ct);
        await using var schrijver = await verbinding.BeginBinaryImportAsync(
            $"COPY \"{Stand(stand)}\".adressen (postcode, sleutel, huisnummer, huisletter, toevoeging, straat, woonplaats, woonplaatscode, " +
            "gemeentecode, gemeente, provincie, nummeraanduiding_id, object_id, soort, gebruiksdoel, oppervlakte, status) FROM STDIN (FORMAT BINARY)", ct);
        foreach (var a in adressen)
        {
            await schrijver.StartRowAsync(ct);
            await schrijver.WriteAsync(a.Postcode, NpgsqlDbType.Text, ct);
            await schrijver.WriteAsync(a.RowKey, NpgsqlDbType.Text, ct);
            await schrijver.WriteAsync(a.Huisnummer, NpgsqlDbType.Integer, ct);
            await Tekst(schrijver, a.Huisletter, ct);
            await Tekst(schrijver, a.Toevoeging, ct);
            await schrijver.WriteAsync(a.Straat, NpgsqlDbType.Text, ct);
            await schrijver.WriteAsync(a.Woonplaats, NpgsqlDbType.Text, ct);
            await Tekst(schrijver, a.WoonplaatsCode, ct);
            await Tekst(schrijver, a.GemeenteCode, ct);
            await Tekst(schrijver, a.Gemeente, ct);
            await Tekst(schrijver, a.Provincie, ct);
            await Tekst(schrijver, a.NummeraanduidingId, ct);
            await Tekst(schrijver, a.ObjectId, ct);
            await schrijver.WriteAsync(a.Soort, NpgsqlDbType.Text, ct);
            await Tekst(schrijver, a.Gebruiksdoel, ct);
            if (a.Oppervlakte is { } m) await schrijver.WriteAsync(m, NpgsqlDbType.Integer, ct); else await schrijver.WriteNullAsync(ct);
            await Tekst(schrijver, a.Status, ct);
        }
        await schrijver.CompleteAsync(ct);
    }

    public async Task SchrijfPlaatsenAsync(string stand, IEnumerable<Plaats> plaatsen, CancellationToken ct)
    {
        await using var verbinding = await db.OpenConnectionAsync(ct);
        await using var schrijver = await verbinding.BeginBinaryImportAsync(
            $"COPY \"{Stand(stand)}\".plaatsen (code, naam, gemeente, gemeentecode, provincie, adressen, straten) FROM STDIN (FORMAT BINARY)", ct);
        foreach (var p in plaatsen)
        {
            await schrijver.StartRowAsync(ct);
            await schrijver.WriteAsync(p.Code, NpgsqlDbType.Text, ct);
            await schrijver.WriteAsync(p.Naam, NpgsqlDbType.Text, ct);
            await Tekst(schrijver, p.Gemeente, ct);
            await Tekst(schrijver, p.GemeenteCode, ct);
            await Tekst(schrijver, p.Provincie, ct);
            await schrijver.WriteAsync(p.Adressen, NpgsqlDbType.Bigint, ct);
            await schrijver.WriteAsync(p.Straten, NpgsqlDbType.Bigint, ct);
        }
        await schrijver.CompleteAsync(ct);
    }

    public async Task SchrijfStratenAsync(string stand, IEnumerable<Straat> straten, CancellationToken ct)
    {
        await using var verbinding = await db.OpenConnectionAsync(ct);
        await using var schrijver = await verbinding.BeginBinaryImportAsync(
            $"COPY \"{Stand(stand)}\".straten (plaatscode, sleutel, naam, nummers) FROM STDIN (FORMAT BINARY)", ct);
        foreach (var s in straten)
        {
            await schrijver.StartRowAsync(ct);
            await schrijver.WriteAsync(s.PlaatsCode, NpgsqlDbType.Text, ct);
            await schrijver.WriteAsync(s.Sleutel, NpgsqlDbType.Text, ct);
            await schrijver.WriteAsync(s.Naam, NpgsqlDbType.Text, ct);
            await schrijver.WriteAsync(s.NummersTekst(), NpgsqlDbType.Text, ct);
        }
        await schrijver.CompleteAsync(ct);
    }

    public Task IndexeerAsync(string stand, CancellationToken ct) => Voer($"""
        SET maintenance_work_mem = '512MB';
        ALTER TABLE "{Stand(stand)}".adressen ADD PRIMARY KEY (postcode, sleutel);
        CREATE INDEX ON "{stand}".adressen (postcode, huisnummer);
        ALTER TABLE "{stand}".plaatsen ADD PRIMARY KEY (code);
        ALTER TABLE "{stand}".straten ADD PRIMARY KEY (plaatscode, sleutel);
        CREATE INDEX ON "{stand}".straten (sleutel);
        ANALYZE "{stand}".adressen;
        ANALYZE "{stand}".plaatsen;
        ANALYZE "{stand}".straten;
        """, ct, timeoutSeconden: 0);

    public async Task<int> TelAsync(string stand, string postcode, int huisnummer, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand($"SELECT count(*) FROM \"{Stand(stand)}\".adressen WHERE postcode = $1 AND huisnummer = $2");
        cmd.Parameters.Add(new() { Value = postcode });
        cmd.Parameters.Add(new() { Value = huisnummer });
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<long> AantalAsync(string stand, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand($"SELECT count(*) FROM \"{Stand(stand)}\".adressen");
        cmd.CommandTimeout = 0;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    public Task VerwijderStandAsync(string stand, CancellationToken ct) => Voer($"DROP SCHEMA IF EXISTS \"{Stand(stand)}\" CASCADE", ct);

    /// <summary>Alleen namen van de vorm bag_JJJJMMDDUUMM komen in SQL.</summary>
    private static string Stand(string stand) =>
        Meta.IsStand(stand) ? stand : throw new ArgumentException($"Ongeldige standnaam '{stand}'.");

    private async Task Voer(string sql, CancellationToken ct, int timeoutSeconden = 300)
    {
        await using var cmd = db.CreateCommand(sql);
        cmd.CommandTimeout = timeoutSeconden;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static Task Tekst(NpgsqlBinaryImporter schrijver, string? waarde, CancellationToken ct) =>
        waarde is null ? schrijver.WriteNullAsync(ct) : schrijver.WriteAsync(waarde, NpgsqlDbType.Text, ct);
}
