using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PostcodeKern;

namespace PostcodeApi;

public sealed record GeladenStand(string? BronDatum, long Aantal, DateTimeOffset GeladenOp);
public sealed record Bronstand(string? Nieuwste, DateTimeOffset Gecontroleerd, string? Fout);
public sealed record PlanningRij(Planning Planning, DateTimeOffset? Volgende, DateTimeOffset? Laatst);
public sealed record TaakRij(long Id, string Land, string Soort, bool Forceer, string Status, string? Door, DateTimeOffset Aangemaakt,
    DateTimeOffset? Gestart, DateTimeOffset? Klaar, string? Voortgang);
public sealed record LaderStatus(DateTimeOffset Bijgewerkt, long? SchijfTotaal, long? SchijfVrij, IReadOnlyDictionary<string, long> Downloads, string? Versie);

/// <summary>Alles wat de beheerpagina over de databases nodig heeft, zoals het in de database staat.</summary>
public sealed record RuweStatus
{
    public IReadOnlyDictionary<string, GeladenStand> Geladen { get; init; } = new Dictionary<string, GeladenStand>();
    public IReadOnlyDictionary<string, Bronstand> Bronstand { get; init; } = new Dictionary<string, Bronstand>();
    public IReadOnlyDictionary<string, PlanningRij> Planning { get; init; } = new Dictionary<string, PlanningRij>();
    public IReadOnlyDictionary<string, TaakRij> LaatsteTaak { get; init; } = new Dictionary<string, TaakRij>();
    /// <summary>Grootte in de database per land ("nl", "be", …) en "beheer" (schema public).</summary>
    public IReadOnlyDictionary<string, long> Groottes { get; init; } = new Dictionary<string, long>();
    public long DatabaseTotaal { get; init; }
    public LaderStatus? Lader { get; init; }
}

/// <summary>Databases, taken, planning en instellingen in PostgreSQL (de lader-dienst voert de taken uit).</summary>
public interface IDatabaseBeheer
{
    Task InitAsync(CancellationToken ct);
    Task<RuweStatus> StatusAsync(CancellationToken ct);
    /// <summary>Nieuwe taak; null als er voor dit land al een taak wacht of loopt.</summary>
    Task<long?> NieuweTaakAsync(string land, string soort, bool forceer, string door, CancellationToken ct);
    /// <summary>Wachtende taak annuleren of een lopende laten stoppen.</summary>
    Task<bool> AnnuleerAsync(long id, CancellationToken ct);
    Task<IReadOnlyList<TaakRij>> TakenAsync(int aantal, CancellationToken ct);
    Task<string?> TaakLogAsync(long id, CancellationToken ct);
    Task<TaakRij?> TaakAsync(long id, CancellationToken ct);
    Task ZetPlanningAsync(string land, Planning planning, DateTimeOffset? volgende, CancellationToken ct);
    Task<string?> InstellingAsync(string sleutel, CancellationToken ct);
    Task ZetInstellingAsync(string sleutel, string? waarde, CancellationToken ct);
}

public sealed class PgDatabaseBeheer(NpgsqlDataSource db) : IDatabaseBeheer
{
    public async Task InitAsync(CancellationToken ct)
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

    public async Task<RuweStatus> StatusAsync(CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);

        var geladen = new Dictionary<string, GeladenStand>();
        await Lees(c, "SELECT land, brondatum, aantal, geladen_op FROM public.landen", r =>
            geladen[r.GetString(0)] = new GeladenStand(Tekst(r, 1), r.GetInt64(2), r.GetFieldValue<DateTimeOffset>(3)), ct);
        if (await Bestaat(c, "public.meta", ct))
            await Lees(c, "SELECT brondatum, aantal, geladen_op FROM public.meta WHERE id = 1", r =>
                geladen[Landen.Nederland] = new GeladenStand(Tekst(r, 0), r.GetInt64(1), r.GetFieldValue<DateTimeOffset>(2)), ct);

        var bronstand = new Dictionary<string, Bronstand>();
        await Lees(c, "SELECT land, nieuwste, gecontroleerd, fout FROM public.bronstand", r =>
            bronstand[r.GetString(0)] = new Bronstand(Tekst(r, 1), r.GetFieldValue<DateTimeOffset>(2), Tekst(r, 3)), ct);

        var planning = new Dictionary<string, PlanningRij>();
        await Lees(c, "SELECT land, frequentie, dag, maand, uur, volgende, laatst FROM public.planning", r =>
            planning[r.GetString(0)] = new PlanningRij(
                new Planning { Frequentie = r.GetString(1), Dag = r.GetInt32(2), MaandVanJaar = r.GetInt32(3), Uur = r.GetInt32(4) },
                Tijd(r, 5), Tijd(r, 6)), ct);

        var taken = new Dictionary<string, TaakRij>();
        await Lees(c, $"SELECT DISTINCT ON (land) {TaakKolommen} FROM public.taken ORDER BY land, id DESC", r => taken[r.GetString(1)] = Taak(r), ct);

        var groottes = new Dictionary<string, long>();
        await Lees(c, """
            SELECT n.nspname, sum(pg_total_relation_size(c.oid))::bigint FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'm') AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast') GROUP BY n.nspname
            """, r =>
        {
            var schema = r.GetString(0);
            var sleutel = Meta.IsStand(schema) ? Landen.Nederland : Landen.IsStand(schema) ? schema[..2] : schema == "public" ? "beheer" : null;
            if (sleutel is not null) groottes[sleutel] = groottes.GetValueOrDefault(sleutel) + r.GetInt64(1);
        }, ct);

        long totaal = 0;
        await Lees(c, "SELECT pg_database_size(current_database())", r => totaal = r.GetInt64(0), ct);

        LaderStatus? lader = null;
        await Lees(c, "SELECT bijgewerkt, schijf_totaal, schijf_vrij, downloads, versie FROM public.lader_status WHERE id = 1", r =>
        {
            Dictionary<string, long> downloads;
            try { downloads = JsonSerializer.Deserialize<Dictionary<string, long>>(Tekst(r, 3) ?? "{}") ?? []; }
            catch (JsonException) { downloads = []; }
            lader = new LaderStatus(r.GetFieldValue<DateTimeOffset>(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2),
                downloads, Tekst(r, 4));
        }, ct);

        return new RuweStatus
        {
            Geladen = geladen, Bronstand = bronstand, Planning = planning, LaatsteTaak = taken, Groottes = groottes, DatabaseTotaal = totaal, Lader = lader,
        };
    }

    public async Task<long?> NieuweTaakAsync(string land, string soort, bool forceer, string door, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            INSERT INTO public.taken (land, soort, forceer, door)
            SELECT $1, $2, $3, $4
            WHERE NOT EXISTS (SELECT 1 FROM public.taken WHERE land = $1 AND status IN ('wacht', 'bezig', 'annuleren'))
            RETURNING id
            """);
        cmd.Parameters.Add(new() { Value = land });
        cmd.Parameters.Add(new() { Value = soort });
        cmd.Parameters.Add(new() { Value = forceer });
        cmd.Parameters.Add(new() { Value = door });
        return await cmd.ExecuteScalarAsync(ct) is long id ? id : null;
    }

    public async Task<bool> AnnuleerAsync(long id, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            UPDATE public.taken SET status = CASE WHEN status = 'wacht' THEN 'geannuleerd' ELSE 'annuleren' END,
                                    klaar = CASE WHEN status = 'wacht' THEN now() ELSE klaar END
            WHERE id = $1 AND status IN ('wacht', 'bezig')
            """);
        cmd.Parameters.Add(new() { Value = id });
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<IReadOnlyList<TaakRij>> TakenAsync(int aantal, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var lijst = new List<TaakRij>();
        await Lees(c, $"SELECT {TaakKolommen} FROM public.taken ORDER BY id DESC LIMIT {Math.Clamp(aantal, 1, 500)}", r => lijst.Add(Taak(r)), ct);
        return lijst;
    }

    public async Task<TaakRij?> TaakAsync(long id, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        TaakRij? taak = null;
        await Lees(c, $"SELECT {TaakKolommen} FROM public.taken WHERE id = {id}", r => taak = Taak(r), ct);
        return taak;
    }

    public async Task<string?> TaakLogAsync(long id, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT log FROM public.taken WHERE id = $1");
        cmd.Parameters.Add(new() { Value = id });
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public async Task ZetPlanningAsync(string land, Planning p, DateTimeOffset? volgende, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            INSERT INTO public.planning (land, frequentie, dag, maand, uur, volgende) VALUES ($1, $2, $3, $4, $5, $6)
            ON CONFLICT (land) DO UPDATE SET frequentie = $2, dag = $3, maand = $4, uur = $5, volgende = $6
            """);
        cmd.Parameters.Add(new() { Value = land });
        cmd.Parameters.Add(new() { Value = p.Frequentie });
        cmd.Parameters.Add(new() { Value = p.Dag });
        cmd.Parameters.Add(new() { Value = p.MaandVanJaar });
        cmd.Parameters.Add(new() { Value = p.Uur });
        cmd.Parameters.Add(new() { Value = (object?)volgende?.ToUniversalTime() ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<string?> InstellingAsync(string sleutel, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT waarde FROM public.instellingen WHERE sleutel = $1");
        cmd.Parameters.Add(new() { Value = sleutel });
        try { return await cmd.ExecuteScalarAsync(ct) as string; }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable) { return null; }
    }

    public async Task ZetInstellingAsync(string sleutel, string? waarde, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(waarde is null
            ? "DELETE FROM public.instellingen WHERE sleutel = $1"
            : "INSERT INTO public.instellingen (sleutel, waarde) VALUES ($1, $2) ON CONFLICT (sleutel) DO UPDATE SET waarde = $2");
        cmd.Parameters.Add(new() { Value = sleutel });
        if (waarde is not null) cmd.Parameters.Add(new() { Value = waarde });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private const string TaakKolommen = "id, land, soort, forceer, status, door, aangemaakt, gestart, klaar, voortgang";

    private static TaakRij Taak(NpgsqlDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4),
        Tekst(r, 5), r.GetFieldValue<DateTimeOffset>(6), Tijd(r, 7), Tijd(r, 8), Tekst(r, 9));

    private static string? Tekst(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static DateTimeOffset? Tijd(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);

    private static async Task<bool> Bestaat(NpgsqlConnection c, string tabel, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT to_regclass($1) IS NOT NULL", c);
        cmd.Parameters.Add(new() { Value = tabel });
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    private static async Task Lees(NpgsqlConnection c, string sql, Action<NpgsqlDataReader> rij, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) rij(r);
    }
}
