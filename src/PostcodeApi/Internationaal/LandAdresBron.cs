using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using PostcodeKern;

namespace PostcodeApi;

/// <summary>De actieve stand van een ander land (rij in public.landen).</summary>
public sealed record LandStand(string Land, string Stand, string? BronDatum, long Aantal, DateTimeOffset GeladenOp);

/// <summary>Een woonplaats in een ander land (tabel plaatsen in de stand).</summary>
public sealed record LandPlaats(string Sleutel, string Naam, string? Alt, string? Gemeente, string? Regio, long Adressen);

/// <summary>Adressen van andere landen (schema's xx_JJJJMMDDUUMM). Een interface, zodat LandService los te testen is.</summary>
public interface ILandAdresBron
{
    /// <summary>De geladen landen (niet Nederland).</summary>
    Task<IReadOnlyList<LandStand>> StandenAsync(CancellationToken ct);
    /// <summary>Adressen met deze postcode en dit huisnummer (of tweede nummer, zoals het Tsjechische číslo popisné).</summary>
    Task<IReadOnlyList<LandAdres>> HaalAsync(string stand, string postcode, int huisnummer, CancellationToken ct);
    Task<IReadOnlyList<LandPlaats>> PlaatsenAsync(string stand, CancellationToken ct);
    /// <summary>
    /// Adressen waarvan de straat (of de straat in de tweede taal) met <paramref name="straatBegin"/> begint (zoeksleutel),
    /// eventueel in één plaats, met één postcode of één huisnummer. Zonder huisnummer: één rij per straat, plaats en postcode.
    /// </summary>
    Task<IReadOnlyList<LandAdres>> ZoekAsync(string stand, string straatBegin, string? plaatsSleutel, string? postcode, int? huisnummer, int max, CancellationToken ct);
}

public sealed class PgLandAdresBron(NpgsqlDataSource db, IMemoryCache cache, IOptions<OpslagOptions> opties) : ILandAdresBron
{
    private const string Kolommen =
        "postcode, huisnummer, toevoeging, nummer2, nummertekst, straat, straat_alt, plaats, plaats_alt, gemeente, regio, lat, lon";

    public async Task<IReadOnlyList<LandStand>> StandenAsync(CancellationToken ct)
    {
        if (cache.TryGetValue("landen", out IReadOnlyList<LandStand>? lijst) && lijst is not null) return lijst;
        lijst = await Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand("SELECT land, actief, brondatum, aantal, geladen_op FROM public.landen ORDER BY land");
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var l = new List<LandStand>();
            while (await r.ReadAsync(ct))
                if (Landen.IsStand(r.GetString(1)) && r.GetString(1).StartsWith(r.GetString(0) + "_", StringComparison.Ordinal))
                    l.Add(new LandStand(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt64(3), r.GetFieldValue<DateTimeOffset>(4)));
            return (IReadOnlyList<LandStand>)l;
        }, leegBijOntbrekendeTabel: true);
        cache.Set("landen", lijst, TimeSpan.FromSeconds(Math.Max(1, opties.Value.MetaSeconden)));
        return lijst;
    }

    public Task<IReadOnlyList<LandAdres>> HaalAsync(string stand, string postcode, int huisnummer, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand(
                $"SELECT {Kolommen} FROM {Tabel(stand)} WHERE postcode = $1 AND (huisnummer = $2 OR nummer2 = $2) LIMIT 500");
            cmd.Parameters.Add(new() { Value = postcode });
            cmd.Parameters.Add(new() { Value = huisnummer });
            return await LeesAsync(cmd, ct);
        });

    public async Task<IReadOnlyList<LandPlaats>> PlaatsenAsync(string stand, CancellationToken ct)
    {
        if (cache.TryGetValue("plaatsen|" + stand, out IReadOnlyList<LandPlaats>? lijst) && lijst is not null) return lijst;
        lijst = await Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand($"SELECT sleutel, naam, alt, gemeente, regio, adressen FROM \"{Schema(stand)}\".plaatsen");
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var l = new List<LandPlaats>();
            while (await r.ReadAsync(ct))
                l.Add(new LandPlaats(r.GetString(0), r.GetString(1), Tekst(r, 2), Tekst(r, 3), Tekst(r, 4), r.GetInt64(5)));
            return (IReadOnlyList<LandPlaats>)l;
        });
        cache.Set("plaatsen|" + stand, lijst, TimeSpan.FromHours(6));
        return lijst;
    }

    public Task<IReadOnlyList<LandAdres>> ZoekAsync(string stand, string straatBegin, string? plaatsSleutel, string? postcode, int? huisnummer,
        int max, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            var waar = "(straatsleutel >= $1 AND straatsleutel < $1 || '~' OR straatsleutel2 >= $1 AND straatsleutel2 < $1 || '~')";
            if (plaatsSleutel is not null) waar += " AND plaatssleutel = $2";
            if (postcode is not null) waar += " AND postcode = $3";
            if (huisnummer is not null) waar += " AND (huisnummer = $4 OR nummer2 = $4)";
            // Zonder huisnummer: eerst een begrensde greep uit de index, dan één rij per straat/plaats/postcode
            var sql = huisnummer is not null
                ? $"SELECT {Kolommen} FROM {Tabel(stand)} WHERE {waar} ORDER BY straatsleutel, plaatssleutel, huisnummer, toevoeging LIMIT $5"
                : $"""
                   SELECT {Kolommen} FROM (
                       SELECT DISTINCT ON (straatsleutel, plaatssleutel, postcode) {Kolommen}, straatsleutel, plaatssleutel
                       FROM (SELECT * FROM {Tabel(stand)} WHERE {waar} ORDER BY straatsleutel LIMIT 20000) greep
                       ORDER BY straatsleutel, plaatssleutel, postcode, huisnummer) x
                   ORDER BY straatsleutel, plaatssleutel, postcode LIMIT $5
                   """;
            await using var cmd = db.CreateCommand(sql);
            cmd.Parameters.Add(new() { Value = straatBegin });
            cmd.Parameters.Add(new() { Value = plaatsSleutel ?? "" });
            cmd.Parameters.Add(new() { Value = postcode ?? "" });
            cmd.Parameters.Add(new() { Value = huisnummer ?? 0 });
            cmd.Parameters.Add(new() { Value = max });
            return await LeesAsync(cmd, ct);
        });

    private static string Schema(string stand) =>
        Landen.IsStand(stand) ? stand : throw new InvalidOperationException($"Ongeldige standnaam '{stand}'.");

    private static string Tabel(string stand) => $"\"{Schema(stand)}\".adressen";

    private static async Task<IReadOnlyList<LandAdres>> LeesAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var l = new List<LandAdres>();
        while (await r.ReadAsync(ct))
            l.Add(new LandAdres
            {
                Postcode = r.GetString(0), Huisnummer = r.GetInt32(1), Toevoeging = r.GetString(2), Nummer2 = r.IsDBNull(3) ? null : r.GetInt32(3),
                NummerTekst = r.GetString(4), Straat = r.GetString(5), StraatAlt = Tekst(r, 6), Plaats = r.GetString(7), PlaatsAlt = Tekst(r, 8),
                Gemeente = Tekst(r, 9), Regio = Tekst(r, 10), Lat = r.IsDBNull(11) ? null : r.GetDouble(11), Lon = r.IsDBNull(12) ? null : r.GetDouble(12),
            });
        return l;
    }

    private static string? Tekst(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static async Task<T> Uitvoeren<T>(Func<Task<T>> opdracht, bool leegBijOntbrekendeTabel = false) where T : class
    {
        try
        {
            return await opdracht();
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName)
        {
            if (leegBijOntbrekendeTabel && typeof(T) == typeof(IReadOnlyList<LandStand>)) return (T)(object)Array.Empty<LandStand>();
            throw new GeenDataException($"Stand niet gevonden: {ex.MessageText}");
        }
        catch (NpgsqlException ex)
        {
            throw new BronException("Database niet bereikbaar.", ex);
        }
    }
}
