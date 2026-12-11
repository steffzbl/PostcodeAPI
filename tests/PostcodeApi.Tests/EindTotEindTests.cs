using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using PostcodeKern;
using PostcodeLader;

namespace PostcodeApi.Tests;

/// <summary>Test-GeoPackage → GpkgLezer → Lader → opslag → AdresService/ZoekService: de hele route.</summary>
public abstract class EindTotEindBasis
{
    protected static readonly LaadOpties TestOpties = new()
    {
        MinAantal = 100, MinPlaatsen = 5, MinStraten = 10, Steekproef = ["2513AA-1", "1012JS-1", "9901AD-6"], BronDatum = "testgegevens",
    };

    protected static (GpkgLezer Lezer, string Pad) Lezer()
    {
        var pad = Path.Combine(Path.GetTempPath(), $"test-bag-{Guid.NewGuid():N}.gpkg");
        TestGpkg.Maak(pad);
        return (new GpkgLezer(pad, TestGpkg.Gemeenten), pad);
    }

    protected static void Opruimen(string pad)
    {
        SqliteConnection.ClearAllPools();
        File.Delete(pad);
    }

    protected static (AdresService Adressen, ZoekService Zoek) Services(IAdresBron bron)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var opties = Options.Create(new OpslagOptions { CacheMinuten = 60 });
        var adressen = new AdresService(bron, cache, opties);
        return (adressen, new ZoekService(bron, adressen, cache, opties));
    }

    /// <summary>Dezelfde vragen als de testpagina stelt, met het verwachte antwoord.</summary>
    protected static async Task ControleerApi(IAdresBron bron)
    {
        var (adressen, zoek) = Services(bron);

        var binnenhof = (await adressen.ZoekAsync("2513aa", "1", null, default))!;
        Assert.Equal(("Binnenhof", 1, "", "'s-Gravenhage", "Zuid-Holland"),
            (binnenhof.Street, binnenhof.HouseNumber, binnenhof.HouseNumberAddition, binnenhof.City, binnenhof.Province));
        Assert.Equal(("Den Haag", "'s-Gravenhage", "building"), (binnenhof.CityAlternative, binnenhof.Municipality, binnenhof.AddressType));
        Assert.Equal(["", "A", "B", "D"], binnenhof.HouseNumberAdditions);
        Assert.Equal(["bijeenkomstfunctie"], binnenhof.Purposes);
        Assert.Equal(1234, binnenhof.SurfaceArea);

        Assert.Equal("A", (await adressen.ZoekAsync("2513AA", "1", "a", default))!.HouseNumberAddition);
        var alleenVarianten = (await adressen.ZoekAsync("2513AA", "5", null, default))!;
        Assert.Null(alleenVarianten.HouseNumberAddition);
        Assert.Equal(["A", "B"], alleenVarianten.HouseNumberAdditions);
        Assert.Null(await adressen.ZoekAsync("2513AA", "2", null, default));

        var burgum = (await adressen.ZoekAsync("9251AA", "12", null, default))!;
        Assert.Equal(("Bergum", "Burgum", "Friesland", "Fryslân", "Tytsjerksteradiel"),
            (burgum.City, burgum.CityAlternative, burgum.Province, burgum.ProvinceAlternative, burgum.Municipality));
        Assert.Equal(("Bergen (NH)", "Bergen"), ((await adressen.ZoekAsync("1861GA", "1", null, default))!.City,
            (await adressen.ZoekAsync("1861GA", "1", null, default))!.CityAlternative));

        var woonboot = (await adressen.ZoekAsync("1015DV", "2", "ws-1", default))!;
        Assert.Equal(("house boat", "WS1"), (woonboot.AddressType, woonboot.HouseNumberAddition));
        Assert.Equal("mobile home", (await adressen.ZoekAsync("1095KR", "7", null, default))!.AddressType);
        Assert.Null(await adressen.ZoekAsync("1012JS", "99", null, default));                 // ingetrokken
        Assert.Equal("Verblijfsobject in gebruik", (await bron.HaalAsync((await bron.HaalMetaAsync(default)).ActieveTabel, "1017GA", 10, default)).Single().Status);

        // Plaats → straat → huisnummer
        Assert.Equal("1245", (await zoek.PlaatsenAsync("den haag", null, default))[0].CityCode);
        Assert.Equal("1046", (await zoek.PlaatsenAsync("bergum", null, default))[0].CityCode);
        Assert.Equal("1095", (await zoek.PlaatsenAsync("grouw", null, default))[0].CityCode);
        Assert.Equal(["Binnenhof"], (await zoek.StratenAsync("1245", "binn", null, default))!.Select(s => s.Street));
        Assert.Equal(["Burgemeester Patijnlaan"], (await zoek.StratenAsync("1245", "patijn", null, default))!.Select(s => s.Street));
        Assert.Null(await zoek.StratenAsync("9999", null, null, default));
        var viaStraat = (await zoek.AdresAsync("1245", "binnenhof", "14", "2", default))!;
        Assert.Equal(("2513AB", "2"), (viaStraat.Postcode, viaStraat.HouseNumberAddition));

        // Eén zoekveld
        foreach (var q in new[] { "binnenhof 1 den haag", "den haag binnenhof 1", "2513aa 1", "binnenhof 1 's-grav" })
        {
            var s = (await zoek.SuggestAsync(q, null, default))[0];
            Assert.Equal(("address", "Binnenhof", 1, "2513AA"), (s.Type, s.Street, s.HouseNumber, s.Postcode));
        }
        Assert.Equal("9251AA", (await zoek.SuggestAsync("burgum hoofdstr 12", null, default))[0].Postcode);
        var kerkstraten = await zoek.SuggestAsync("kerkstraat", null, default);
        Assert.Equal("1245", kerkstraten[0].CityCode);                                         // grootste plaats eerst
        Assert.Equal(4, kerkstraten.Count(s => s.Type == "street" && s.Street == "Kerkstraat"));
        Assert.Equal([("address", "2803", "4611AA")],
            (await zoek.SuggestAsync("binnenhof 34", null, default)).Select(s => (s.Type, s.CityCode, s.Postcode)));
        Assert.Equal(("street", "2513AB"), ((await zoek.SuggestAsync("2513ab", null, default))[0].Type, (await zoek.SuggestAsync("2513ab", null, default))[0].Postcode));

        var status = await adressen.StatusAsync(default);
        Assert.Equal("testgegevens", status.SourceDate);
        Assert.InRange(status.Count, 200, 300);
    }
}

public class EindTotEindTests : EindTotEindBasis
{
    [Fact]
    public async Task Test_GeoPackage_laden_en_opvragen_in_het_geheugen()
    {
        var (lezer, pad) = Lezer();
        try
        {
            var opslag = new NepOpslag();
            var resultaat = await new Lader(opslag, _ => { }).LaadAsync(lezer.Lees(), TestOpties, default);

            Assert.Equal(4, lezer.Overgeslagen);           // ingetrokken, niet gerealiseerd, ten onrechte, plaats ingetrokken
            Assert.Equal(0, lezer.OnbekendeGemeente);
            Assert.Equal(1, resultaat.Dubbel);             // Kerkstraat 10 Amsterdam: gevormd naast in gebruik
            Assert.Equal(8, resultaat.Plaatsen);
            await ControleerApi(opslag);
        }
        finally
        {
            Opruimen(pad);
        }
    }
}

/// <summary>Alleen als POSTGRES_TEST is gezet (verbinding met rechten om een database aan te maken), bijv. tegen de compose-database.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_TEST")))
            Skip = "Zet POSTGRES_TEST (bijv. Host=localhost;Username=postcode;Password=postcode;Database=postcode) voor de PostgreSQL-test.";
    }
}

public class PostgresTests : EindTotEindBasis
{
    [PostgresFact]
    public async Task Test_GeoPackage_laden_en_opvragen_in_PostgreSQL()
    {
        var basis = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("POSTGRES_TEST"));
        var naam = $"postcode_test_{Guid.NewGuid():N}"[..30];
        await using (var beheer = NpgsqlDataSource.Create(basis.ConnectionString))
            await beheer.CreateCommand($"CREATE DATABASE {naam}").ExecuteNonQueryAsync();
        var (lezer, pad) = Lezer();
        try
        {
            await using var db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(basis.ConnectionString) { Database = naam }.ConnectionString);
            var opslag = new PgOpslag(db);
            var bron = new PgAdresBron(db, new MemoryCache(new MemoryCacheOptions()), Options.Create(new OpslagOptions()));

            await Assert.ThrowsAsync<GeenDataException>(() => bron.HaalMetaAsync(default));     // nog niets geladen → 503

            var eerste = await new Lader(opslag, _ => { }).LaadAsync(lezer.Lees(), TestOpties, default);
            await ControleerApi(bron);

            // Tweede lading: vorige blijft bewaard, terugdraaien werkt
            await Task.Delay(TimeSpan.FromSeconds(61 - DateTime.UtcNow.Second));
            var tweede = await new Lader(opslag, _ => { }).LaadAsync(lezer.Lees(), TestOpties, default);
            Assert.Equal([eerste.Tabel, tweede.Tabel], await opslag.StandenAsync(default));
            var terug = await new Lader(opslag, _ => { }).TerugdraaienAsync(default);
            Assert.Equal((eerste.Tabel, eerste.Aantal), (terug.ActieveTabel, terug.Aantal));
        }
        finally
        {
            Opruimen(pad);
            NpgsqlConnection.ClearAllPools();
            await using var beheer = NpgsqlDataSource.Create(basis.ConnectionString);
            await beheer.CreateCommand($"DROP DATABASE IF EXISTS {naam} WITH (FORCE)").ExecuteNonQueryAsync();
        }
    }
}
