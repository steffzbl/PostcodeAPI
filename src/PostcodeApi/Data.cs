using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using PostcodeKern;

namespace PostcodeApi;

public sealed class OpslagOptions
{
    public const string Sectie = "Opslag";

    /// <summary>Hoe lang een opgezocht adres in het geheugen blijft. De BAG-stand wisselt hooguit maandelijks.</summary>
    public int CacheMinuten { get; set; } = 60;

    /// <summary>Hoe vaak de API kijkt of er een nieuwe stand actief is (na een laadrun of terugdraaien).</summary>
    public int MetaSeconden { get; set; } = 30;
}

/// <summary>Er is (nog) geen geladen BAG-stand: de lader heeft nooit gedraaid.</summary>
public sealed class GeenDataException(string melding) : Exception(melding);

/// <summary>De database gaf een fout.</summary>
public sealed class BronException(string melding, Exception binnen) : Exception(melding, binnen);

/// <summary>
/// Waar de adressen vandaan komen. Een interface, zodat AdresService
/// en ZoekService los van de opslag te testen zijn. 'tabel' is hier het schema van de stand (bag_JJJJMMDDUUMM) of
/// "schema.tabel" (bag_JJJJMMDDUUMM.plaatsen).
/// </summary>
public interface IAdresBron
{
    Task<Meta> HaalMetaAsync(CancellationToken ct);
    Task<IReadOnlyList<Adres>> HaalAsync(string tabel, string postcode, int huisnummer, CancellationToken ct);
    /// <summary>Alle woonplaatsen (± 2.500) uit de plaatsentabel.</summary>
    Task<IReadOnlyList<Plaats>> HaalPlaatsenAsync(string plaatsenTabel, CancellationToken ct);
    /// <summary>Alle straatnamen in een woonplaats (zoeksleutel en naam).</summary>
    Task<IReadOnlyList<(string Sleutel, string Naam)>> HaalStraatnamenAsync(string stratenTabel, string plaatsCode, CancellationToken ct);
    Task<Straat?> HaalStraatAsync(string stratenTabel, string plaatsCode, string sleutel, CancellationToken ct);
    /// <summary>Straten in heel Nederland waarvan de zoeksleutel met <paramref name="begin"/> begint (hooguit <paramref name="max"/>).</summary>
    Task<IReadOnlyList<(string Sleutel, string Naam, string PlaatsCode)>> HaalStraatnamenLandelijkAsync(string straatnamenTabel, string begin, int max, CancellationToken ct);
    /// <summary>Eén adres met deze postcode (voor zoeken op alleen een postcode), of null.</summary>
    Task<Adres?> HaalEersteAsync(string tabel, string postcode, CancellationToken ct);
}

/// <summary>Leest adressen uit PostgreSQL. Schemanamen komen alleen uit public.meta en worden gecontroleerd (bag_ + 12 cijfers).</summary>
public sealed class PgAdresBron(NpgsqlDataSource db, IMemoryCache cache, IOptions<OpslagOptions> opties) : IAdresBron
{
    private const string AdresKolommen =
        "postcode, huisnummer, huisletter, toevoeging, straat, woonplaats, woonplaatscode, gemeentecode, gemeente, provincie, " +
        "nummeraanduiding_id, object_id, soort, gebruiksdoel, oppervlakte, status";

    public async Task<Meta> HaalMetaAsync(CancellationToken ct)
    {
        if (cache.TryGetValue("meta", out Meta? meta) && meta is not null) return meta;
        meta = await Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand(
                "SELECT actief, vorige, brondatum, aantal, geladen_op FROM public.meta WHERE id = 1");
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct) || !Meta.IsStand(r.GetString(0)))
                throw new GeenDataException("Er is nog geen BAG-stand geladen.");
            return new Meta
            {
                ActieveTabel = r.GetString(0),
                VorigeTabel = r.IsDBNull(1) ? null : r.GetString(1),
                BronDatum = r.IsDBNull(2) ? null : r.GetString(2),
                Aantal = r.GetInt64(3),
                GeladenOp = r.GetFieldValue<DateTimeOffset>(4),
            };
        });
        cache.Set("meta", meta, TimeSpan.FromSeconds(Math.Max(1, opties.Value.MetaSeconden)));
        return meta;
    }

    public Task<IReadOnlyList<Adres>> HaalAsync(string tabel, string postcode, int huisnummer, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand(
                $"SELECT {AdresKolommen} FROM {Naam(tabel, Zoeken.AdressenTabel)} WHERE postcode = $1 AND huisnummer = $2");
            cmd.Parameters.Add(new() { Value = postcode });
            cmd.Parameters.Add(new() { Value = huisnummer });
            return (IReadOnlyList<Adres>)await LeesAdressen(cmd, ct);
        });

    public Task<Adres?> HaalEersteAsync(string tabel, string postcode, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand(
                $"SELECT {AdresKolommen} FROM {Naam(tabel, Zoeken.AdressenTabel)} WHERE postcode = $1 ORDER BY sleutel LIMIT 1");
            cmd.Parameters.Add(new() { Value = postcode });
            return (await LeesAdressen(cmd, ct)).FirstOrDefault();
        });

    public Task<IReadOnlyList<Plaats>> HaalPlaatsenAsync(string plaatsenTabel, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand(
                $"SELECT code, naam, gemeente, gemeentecode, provincie, adressen, straten FROM {Naam(plaatsenTabel, Zoeken.PlaatsenVoorvoegsel)} ORDER BY code");
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var lijst = new List<Plaats>();
            while (await r.ReadAsync(ct))
                lijst.Add(new Plaats
                {
                    Code = r.GetString(0), Naam = r.GetString(1), Gemeente = Tekst(r, 2), GemeenteCode = Tekst(r, 3),
                    Provincie = Tekst(r, 4), Adressen = r.GetInt64(5), Straten = r.GetInt64(6),
                });
            return (IReadOnlyList<Plaats>)lijst;
        });

    public Task<IReadOnlyList<(string Sleutel, string Naam)>> HaalStraatnamenAsync(string stratenTabel, string plaatsCode, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand(
                $"SELECT sleutel, naam FROM {Naam(stratenTabel, Zoeken.StratenVoorvoegsel)} WHERE plaatscode = $1 ORDER BY sleutel");
            cmd.Parameters.Add(new() { Value = plaatsCode });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var lijst = new List<(string, string)>();
            while (await r.ReadAsync(ct)) lijst.Add((r.GetString(0), r.GetString(1)));
            return (IReadOnlyList<(string, string)>)lijst;
        });

    public Task<Straat?> HaalStraatAsync(string stratenTabel, string plaatsCode, string sleutel, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            await using var cmd = db.CreateCommand(
                $"SELECT naam, nummers FROM {Naam(stratenTabel, Zoeken.StratenVoorvoegsel)} WHERE plaatscode = $1 AND sleutel = $2");
            cmd.Parameters.Add(new() { Value = plaatsCode });
            cmd.Parameters.Add(new() { Value = sleutel });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return null;
            return new Straat { PlaatsCode = plaatsCode, Naam = r.GetString(0), Postcodes = Straat.LeesNummers(Tekst(r, 1)) };
        });

    public Task<IReadOnlyList<(string Sleutel, string Naam, string PlaatsCode)>> HaalStraatnamenLandelijkAsync(
        string straatnamenTabel, string begin, int max, CancellationToken ct) =>
        Uitvoeren(async () =>
        {
            // Volgorde op "{sleutel}|{woonplaatscode}" (ordinaal); de sleutelkolom
            // heeft collatie "C", zodat de index het bereik [begin, begin~) kan gebruiken.
            await using var cmd = db.CreateCommand(
                $"SELECT sleutel, naam, plaatscode FROM {Naam(straatnamenTabel, Zoeken.StratenVoorvoegsel)} " +
                "WHERE sleutel >= $1 AND sleutel < $1 || '~' ORDER BY (sleutel || '|' || plaatscode) COLLATE \"C\" LIMIT $2");
            cmd.Parameters.Add(new() { Value = begin });
            cmd.Parameters.Add(new() { Value = max });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var lijst = new List<(string, string, string)>();
            while (await r.ReadAsync(ct)) lijst.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
            return (IReadOnlyList<(string, string, string)>)lijst;
        });

    /// <summary>"bag_…" of "bag_….plaatsen" → gecontroleerde, gequote tabelnaam.</summary>
    internal static string Naam(string tabel, string standaard)
    {
        var delen = Meta.IsStand(tabel) ? (tabel, standaard) : Zoeken.Splits(tabel)
            ?? throw new InvalidOperationException($"Ongeldige tabelnaam '{tabel}'.");
        return $"\"{delen.Item1}\".\"{delen.Item2}\"";
    }

    private static async Task<List<Adres>> LeesAdressen(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var lijst = new List<Adres>();
        while (await r.ReadAsync(ct))
            lijst.Add(new Adres
            {
                Postcode = r.GetString(0), Huisnummer = r.GetInt32(1), Huisletter = Tekst(r, 2), Toevoeging = Tekst(r, 3),
                Straat = r.GetString(4), Woonplaats = r.GetString(5), WoonplaatsCode = Tekst(r, 6), GemeenteCode = Tekst(r, 7),
                Gemeente = Tekst(r, 8), Provincie = Tekst(r, 9), NummeraanduidingId = Tekst(r, 10), ObjectId = Tekst(r, 11),
                Soort = r.GetString(12), Gebruiksdoel = Tekst(r, 13), Oppervlakte = r.IsDBNull(14) ? null : r.GetInt32(14),
                Status = Tekst(r, 15),
            });
        return lijst;
    }

    private static string? Tekst(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static async Task<T> Uitvoeren<T>(Func<Task<T>> opdracht)
    {
        try
        {
            return await opdracht();
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName)
        {
            // Geen meta-tabel (nog nooit geladen) of de stand is intussen opgeruimd
            throw new GeenDataException($"BAG-stand niet gevonden: {ex.MessageText}");
        }
        catch (NpgsqlException ex)
        {
            throw new BronException("Database niet bereikbaar.", ex);
        }
    }
}
