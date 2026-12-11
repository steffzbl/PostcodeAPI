using Npgsql;

namespace PostcodeApi;

public static class Rollen
{
    public const string Beheerder = "beheerder";
    /// <summary>Mag alleen de testpagina gebruiken (en het eigen wachtwoord wijzigen).</summary>
    public const string Gebruiker = "gebruiker";
    public static bool Geldig(string? rol) => rol is Beheerder or Gebruiker;
}

public sealed record Gebruiker(int Id, string Naam, string Rol, DateTimeOffset Aangemaakt, DateTimeOffset? LaatstIngelogd);

/// <summary>Een API-sleutel zonder de sleutel zelf (die staat alleen als hash in de database).</summary>
public sealed record ApiSleutel(
    int Id, string Naam, string Voorvoegsel, DateTimeOffset Aangemaakt, string? AangemaaktDoor, DateTimeOffset? Verloopt,
    DateTimeOffset? Ingetrokken, string? ToegestaneIps, int? PerMinuut, DateTimeOffset? LaatstGebruikt, long Aantal);

public sealed record LogRegel(DateTimeOffset Tijd, string? Wie, string? Ip, string Actie, string? Details);

/// <summary>Gebruikers, sessies, API-sleutels en het beheerlogboek.</summary>
public interface IBeheerOpslag
{
    Task InitAsync(CancellationToken ct);
    Task<int> AantalGebruikersAsync(CancellationToken ct);
    Task<(Gebruiker Gebruiker, string Wachtwoord)?> GebruikerMetWachtwoordAsync(string naam, CancellationToken ct);
    Task<IReadOnlyList<Gebruiker>> GebruikersAsync(CancellationToken ct);
    /// <summary>Het nieuwe id, of null als de naam al bestaat.</summary>
    Task<int?> MaakGebruikerAsync(string naam, string wachtwoordHash, string rol, CancellationToken ct);
    Task<bool> VerwijderGebruikerAsync(int id, CancellationToken ct);
    /// <summary>Nieuw wachtwoord; alle sessies van deze gebruiker vervallen.</summary>
    Task<bool> ZetWachtwoordAsync(int id, string wachtwoordHash, CancellationToken ct);
    Task ZetIngelogdAsync(int id, CancellationToken ct);
    Task MaakSessieAsync(string tokenHash, int gebruikerId, DateTimeOffset verloopt, string? ip, CancellationToken ct);
    Task<Gebruiker?> SessieAsync(string tokenHash, CancellationToken ct);
    Task VerwijderSessieAsync(string tokenHash, CancellationToken ct);
    Task<IReadOnlyList<ApiSleutel>> SleutelsAsync(CancellationToken ct);
    Task<ApiSleutel?> SleutelOpHashAsync(string hash, CancellationToken ct);
    Task<int> MaakSleutelAsync(string naam, string voorvoegsel, string hash, string? door, DateTimeOffset? verloopt,
        string? toegestaneIps, int? perMinuut, CancellationToken ct);
    Task<bool> TrekSleutelInAsync(int id, CancellationToken ct);
    Task<bool> VerwijderSleutelAsync(int id, CancellationToken ct);
    Task SchrijfGebruikAsync(IReadOnlyDictionary<int, (long Aantal, DateTimeOffset Laatst)> gebruik, CancellationToken ct);
    Task LogAsync(string? wie, string? ip, string actie, string? details, CancellationToken ct);
    Task<IReadOnlyList<LogRegel>> LogboekAsync(int max, CancellationToken ct);
}

/// <summary>De beheergegevens in PostgreSQL, in schema public (de lader verwijdert alleen bag_-schema's).</summary>
public sealed class PgBeheerOpslag(NpgsqlDataSource db) : IBeheerOpslag
{
    private const string GebruikerKolommen = "id, naam, rol, aangemaakt, laatst_ingelogd";
    private const string SleutelKolommen =
        "id, naam, voorvoegsel, aangemaakt, aangemaakt_door, verloopt, ingetrokken, toegestane_ips, per_minuut, laatst_gebruikt, aantal";

    public async Task InitAsync(CancellationToken ct)
    {
        await Voer("""
            CREATE TABLE IF NOT EXISTS public.beheer_gebruikers (
                id              serial PRIMARY KEY,
                naam            text NOT NULL,
                wachtwoord      text NOT NULL,
                rol             text NOT NULL CHECK (rol IN ('beheerder', 'gebruiker')),
                aangemaakt      timestamptz NOT NULL DEFAULT now(),
                laatst_ingelogd timestamptz);
            CREATE UNIQUE INDEX IF NOT EXISTS beheer_gebruikers_naam ON public.beheer_gebruikers (lower(naam));
            CREATE TABLE IF NOT EXISTS public.beheer_sessies (
                token_hash  text PRIMARY KEY,
                gebruiker   int NOT NULL REFERENCES public.beheer_gebruikers (id) ON DELETE CASCADE,
                aangemaakt  timestamptz NOT NULL DEFAULT now(),
                verloopt    timestamptz NOT NULL,
                ip          text);
            CREATE TABLE IF NOT EXISTS public.api_sleutels (
                id              serial PRIMARY KEY,
                naam            text NOT NULL,
                voorvoegsel     text NOT NULL,
                hash            text NOT NULL UNIQUE,
                aangemaakt      timestamptz NOT NULL DEFAULT now(),
                aangemaakt_door text,
                verloopt        timestamptz,
                ingetrokken     timestamptz,
                toegestane_ips  text,
                per_minuut      int,
                laatst_gebruikt timestamptz,
                aantal          bigint NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS public.beheer_log (
                id      bigserial PRIMARY KEY,
                tijd    timestamptz NOT NULL DEFAULT now(),
                wie     text,
                ip      text,
                actie   text NOT NULL,
                details text);
            DELETE FROM public.beheer_sessies WHERE verloopt < now();
            DELETE FROM public.beheer_log WHERE tijd < now() - interval '365 days';
            """, ct);
    }

    public async Task<int> AantalGebruikersAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT count(*) FROM public.beheer_gebruikers");
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<(Gebruiker Gebruiker, string Wachtwoord)?> GebruikerMetWachtwoordAsync(string naam, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(
            $"SELECT {GebruikerKolommen}, wachtwoord FROM public.beheer_gebruikers WHERE lower(naam) = lower($1)");
        cmd.Parameters.Add(new() { Value = naam });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (LeesGebruiker(r), r.GetString(5)) : null;
    }

    public async Task<IReadOnlyList<Gebruiker>> GebruikersAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand($"SELECT {GebruikerKolommen} FROM public.beheer_gebruikers ORDER BY lower(naam)");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var lijst = new List<Gebruiker>();
        while (await r.ReadAsync(ct)) lijst.Add(LeesGebruiker(r));
        return lijst;
    }

    public async Task<int?> MaakGebruikerAsync(string naam, string wachtwoordHash, string rol, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO public.beheer_gebruikers (naam, wachtwoord, rol) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING RETURNING id");
        cmd.Parameters.Add(new() { Value = naam });
        cmd.Parameters.Add(new() { Value = wachtwoordHash });
        cmd.Parameters.Add(new() { Value = rol });
        return await cmd.ExecuteScalarAsync(ct) is int id ? id : null;
    }

    public async Task<bool> VerwijderGebruikerAsync(int id, CancellationToken ct) =>
        await Voer("DELETE FROM public.beheer_gebruikers WHERE id = $1", ct, id) > 0;

    public async Task<bool> ZetWachtwoordAsync(int id, string wachtwoordHash, CancellationToken ct)
    {
        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new("UPDATE public.beheer_gebruikers SET wachtwoord = $2 WHERE id = $1") { Parameters = { new() { Value = id }, new() { Value = wachtwoordHash } } });
        batch.BatchCommands.Add(new("DELETE FROM public.beheer_sessies WHERE gebruiker = $1") { Parameters = { new() { Value = id } } });
        await batch.ExecuteNonQueryAsync(ct);
        return batch.BatchCommands[0].RecordsAffected > 0;
    }

    public Task ZetIngelogdAsync(int id, CancellationToken ct) =>
        Voer("UPDATE public.beheer_gebruikers SET laatst_ingelogd = now() WHERE id = $1", ct, id);

    public async Task MaakSessieAsync(string tokenHash, int gebruikerId, DateTimeOffset verloopt, string? ip, CancellationToken ct)
    {
        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new("DELETE FROM public.beheer_sessies WHERE verloopt < now()"));
        batch.BatchCommands.Add(new("INSERT INTO public.beheer_sessies (token_hash, gebruiker, verloopt, ip) VALUES ($1, $2, $3, $4)")
        {
            Parameters = { new() { Value = tokenHash }, new() { Value = gebruikerId }, new() { Value = verloopt }, new() { Value = (object?)ip ?? DBNull.Value } },
        });
        await batch.ExecuteNonQueryAsync(ct);
    }

    public async Task<Gebruiker?> SessieAsync(string tokenHash, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(
            "SELECT g.id, g.naam, g.rol, g.aangemaakt, g.laatst_ingelogd FROM public.beheer_sessies s " +
            "JOIN public.beheer_gebruikers g ON g.id = s.gebruiker WHERE s.token_hash = $1 AND s.verloopt > now()");
        cmd.Parameters.Add(new() { Value = tokenHash });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? LeesGebruiker(r) : null;
    }

    public Task VerwijderSessieAsync(string tokenHash, CancellationToken ct) =>
        Voer("DELETE FROM public.beheer_sessies WHERE token_hash = $1", ct, tokenHash);

    public async Task<IReadOnlyList<ApiSleutel>> SleutelsAsync(CancellationToken ct)
    {
        await using var cmd = db.CreateCommand($"SELECT {SleutelKolommen} FROM public.api_sleutels ORDER BY id DESC");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var lijst = new List<ApiSleutel>();
        while (await r.ReadAsync(ct)) lijst.Add(LeesSleutel(r));
        return lijst;
    }

    public async Task<ApiSleutel?> SleutelOpHashAsync(string hash, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand($"SELECT {SleutelKolommen} FROM public.api_sleutels WHERE hash = $1");
        cmd.Parameters.Add(new() { Value = hash });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? LeesSleutel(r) : null;
    }

    public async Task<int> MaakSleutelAsync(string naam, string voorvoegsel, string hash, string? door, DateTimeOffset? verloopt,
        string? toegestaneIps, int? perMinuut, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO public.api_sleutels (naam, voorvoegsel, hash, aangemaakt_door, verloopt, toegestane_ips, per_minuut) " +
            "VALUES ($1, $2, $3, $4, $5, $6, $7) RETURNING id");
        foreach (var w in new object?[] { naam, voorvoegsel, hash, door, verloopt, toegestaneIps, perMinuut })
            cmd.Parameters.Add(new() { Value = w ?? DBNull.Value });
        return (int)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task<bool> TrekSleutelInAsync(int id, CancellationToken ct) =>
        await Voer("UPDATE public.api_sleutels SET ingetrokken = now() WHERE id = $1 AND ingetrokken IS NULL", ct, id) > 0;

    public async Task<bool> VerwijderSleutelAsync(int id, CancellationToken ct) =>
        await Voer("DELETE FROM public.api_sleutels WHERE id = $1", ct, id) > 0;

    public async Task SchrijfGebruikAsync(IReadOnlyDictionary<int, (long Aantal, DateTimeOffset Laatst)> gebruik, CancellationToken ct)
    {
        if (gebruik.Count == 0) return;
        await using var batch = db.CreateBatch();
        foreach (var (id, (aantal, laatst)) in gebruik)
            batch.BatchCommands.Add(new(
                "UPDATE public.api_sleutels SET aantal = aantal + $2, laatst_gebruikt = greatest(coalesce(laatst_gebruikt, $3), $3) WHERE id = $1")
            { Parameters = { new() { Value = id }, new() { Value = aantal }, new() { Value = laatst } } });
        await batch.ExecuteNonQueryAsync(ct);
    }

    public Task LogAsync(string? wie, string? ip, string actie, string? details, CancellationToken ct) =>
        Voer("INSERT INTO public.beheer_log (wie, ip, actie, details) VALUES ($1, $2, $3, $4)", ct,
            (object?)Kort(wie, 100) ?? DBNull.Value, (object?)ip ?? DBNull.Value, actie, (object?)Kort(details, 500) ?? DBNull.Value);

    public async Task<IReadOnlyList<LogRegel>> LogboekAsync(int max, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT tijd, wie, ip, actie, details FROM public.beheer_log ORDER BY id DESC LIMIT $1");
        cmd.Parameters.Add(new() { Value = max });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var lijst = new List<LogRegel>();
        while (await r.ReadAsync(ct))
            lijst.Add(new(r.GetFieldValue<DateTimeOffset>(0), Tekst(r, 1), Tekst(r, 2), r.GetString(3), Tekst(r, 4)));
        return lijst;
    }

    private static string? Kort(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    private static string? Tekst(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static DateTimeOffset? Tijd(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);

    private static Gebruiker LeesGebruiker(NpgsqlDataReader r) =>
        new(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), Tijd(r, 4));

    private static ApiSleutel LeesSleutel(NpgsqlDataReader r) =>
        new(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), Tekst(r, 4), Tijd(r, 5), Tijd(r, 6),
            Tekst(r, 7), r.IsDBNull(8) ? null : r.GetInt32(8), Tijd(r, 9), r.GetInt64(10));

    private async Task<int> Voer(string sql, CancellationToken ct, params object[] waarden)
    {
        await using var cmd = db.CreateCommand(sql);
        foreach (var w in waarden) cmd.Parameters.Add(new() { Value = w });
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
