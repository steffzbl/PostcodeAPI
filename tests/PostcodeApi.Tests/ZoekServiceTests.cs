using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PostcodeApi;
using PostcodeKern;

namespace PostcodeApi.Tests;

public class ZoekServiceTests
{
    private const string Tabel = "bag_202612010300";

    internal sealed class NepBron : IAdresBron
    {
        public List<Adres> Adressen { get; } = [];
        public List<Plaats> Plaatsen { get; } = [];
        public List<Straat> Straten { get; } = [];
        public List<string> GevraagdeTabellen { get; } = [];

        public Task<Meta> HaalMetaAsync(CancellationToken ct) => Task.FromResult(new Meta { ActieveTabel = Tabel });

        public Task<IReadOnlyList<Adres>> HaalAsync(string tabel, string postcode, int huisnummer, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Adres>>(Adressen.Where(a => a.Postcode == postcode && a.Huisnummer == huisnummer).ToList());

        public Task<IReadOnlyList<Plaats>> HaalPlaatsenAsync(string plaatsenTabel, CancellationToken ct)
        {
            GevraagdeTabellen.Add(plaatsenTabel);
            return Task.FromResult<IReadOnlyList<Plaats>>(Plaatsen);
        }

        public Task<IReadOnlyList<(string Sleutel, string Naam)>> HaalStraatnamenAsync(string stratenTabel, string plaatsCode, CancellationToken ct)
        {
            GevraagdeTabellen.Add(stratenTabel);
            return Task.FromResult<IReadOnlyList<(string, string)>>(
                Straten.Where(s => s.PlaatsCode == plaatsCode).Select(s => (s.Sleutel, s.Naam)).ToList());
        }

        public Task<Straat?> HaalStraatAsync(string stratenTabel, string plaatsCode, string sleutel, CancellationToken ct) =>
            Task.FromResult(Straten.FirstOrDefault(s => s.PlaatsCode == plaatsCode && s.Sleutel == sleutel));

        public Task<IReadOnlyList<(string Sleutel, string Naam, string PlaatsCode)>> HaalStraatnamenLandelijkAsync(
            string straatnamenTabel, string begin, int max, CancellationToken ct)
        {
            GevraagdeTabellen.Add(straatnamenTabel);
            return Task.FromResult<IReadOnlyList<(string, string, string)>>(Straten
                .Where(s => s.Sleutel.StartsWith(begin, StringComparison.Ordinal))
                .OrderBy(s => s.Sleutel, StringComparer.Ordinal).Take(max)
                .Select(s => (s.Sleutel, s.Naam, s.PlaatsCode)).ToList());
        }

        public Task<Adres?> HaalEersteAsync(string tabel, string postcode, CancellationToken ct) =>
            Task.FromResult(Adressen.FirstOrDefault(a => a.Postcode == postcode));
    }

    internal static NepBron Bron()
    {
        var b = new NepBron();
        b.Plaatsen.AddRange([
            new Plaats { Code = "3594", Naam = "'s-Gravenhage", Gemeente = "'s-Gravenhage", Provincie = "Zuid-Holland", Adressen = 290_000 },
            new Plaats { Code = "1001", Naam = "Bergen (NH)", Gemeente = "Bergen (NH)", Provincie = "Noord-Holland", Adressen = 15_000 },
            new Plaats { Code = "1002", Naam = "Bergen op Zoom", Gemeente = "Bergen op Zoom", Provincie = "Noord-Brabant", Adressen = 32_000 },
            new Plaats { Code = "1003", Naam = "Burgum", Gemeente = "Tytsjerksteradiel", Provincie = "Fryslân", Adressen = 4_500 },
            new Plaats { Code = "1004", Naam = "Den Ham", Gemeente = "Twenterand", Provincie = "Overijssel", Adressen = 2_800 },
        ]);
        b.Straten.AddRange([
            new Straat { PlaatsCode = "3594", Naam = "Binnenhof", Postcodes = new Dictionary<string, string> { ["2513AA"] = "1-23/2", ["2513AB"] = "2-30/2" } },
            new Straat { PlaatsCode = "3594", Naam = "Burgemeester Patijnlaan", Postcodes = new Dictionary<string, string> { ["2585BE"] = "1-10" } },
            new Straat { PlaatsCode = "3594", Naam = "Binckhorstlaan", Postcodes = new Dictionary<string, string> { ["2516BA"] = "1-5" } },
            new Straat { PlaatsCode = "3594", Naam = "Achter de Binnenhof", Postcodes = new Dictionary<string, string> { ["2513AD"] = "1" } },
            new Straat { PlaatsCode = "1003", Naam = "Hoofdstraat", Postcodes = new Dictionary<string, string> { ["9251AA"] = "1-40" } },
            new Straat { PlaatsCode = "1002", Naam = "Binnenhof", Postcodes = new Dictionary<string, string> { ["4611AA"] = "32-38/2" } },
        ]);
        b.Adressen.Add(new Adres
        {
            Postcode = "2513AB", Huisnummer = 14, Straat = "Binnenhof", Woonplaats = "'s-Gravenhage", Provincie = "Zuid-Holland",
            Gemeente = "'s-Gravenhage", Soort = "verblijfsobject",
        });
        return b;
    }

    internal static ZoekService Service(NepBron bron)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var opties = Options.Create(new OpslagOptions { CacheMinuten = 60 });
        return new ZoekService(bron, new AdresService(bron, cache, opties), cache, opties);
    }

    [Theory]
    [InlineData("den haag", "3594")]          // alternatieve naam
    [InlineData("s-gravenhage", "3594")]
    [InlineData("'s-Grav", "3594")]
    [InlineData("bergum", "1003")]            // Nederlandse naam van Burgum
    [InlineData("burgum", "1003")]            // Friese BAG-naam
    public async Task Plaats_wordt_gevonden_op_naam_en_alternatief(string q, string code)
    {
        var lijst = await Service(Bron()).PlaatsenAsync(q, null, default);
        Assert.Equal(code, lijst[0].CityCode);
    }

    [Fact]
    public async Task Plaatsen_eerst_op_treffer_dan_de_grootste()
    {
        var lijst = await Service(Bron()).PlaatsenAsync("berg", null, default);
        // Bergen (NH): alternatief "Bergen" begint met "berg"; Bergen op Zoom is groter; Bergum (Burgum) ook treffer
        Assert.Equal(["1002", "1001", "1003"], lijst.Select(p => p.CityCode));
        var bergum = lijst.Single(p => p.CityCode == "1003");
        Assert.Equal(("Bergum", "Burgum", "Friesland", "Fryslân"), (bergum.City, bergum.CityAlternative, bergum.Province, bergum.ProvinceAlternative));
    }

    [Fact]
    public async Task Straten_op_begin_daarna_woordbegin_en_deel()
    {
        var lijst = await Service(Bron()).StratenAsync("3594", "binn", null, default);
        Assert.Equal(["Binnenhof", "Achter de Binnenhof"], lijst!.Select(s => s.Street));

        var patijn = await Service(Bron()).StratenAsync("3594", "patijn", null, default);
        Assert.Equal(["Burgemeester Patijnlaan"], patijn!.Select(s => s.Street));

        var alles = await Service(Bron()).StratenAsync("3594", null, "2", default);
        Assert.Equal(["Achter de Binnenhof", "Binckhorstlaan"], alles!.Select(s => s.Street));
    }

    [Fact]
    public async Task Onbekende_plaats_geeft_null()
    {
        Assert.Null(await Service(Bron()).StratenAsync("9999", "x", null, default));
    }

    [Fact]
    public async Task Adres_via_plaats_en_straat_vindt_de_juiste_postcode()
    {
        var adres = await Service(Bron()).AdresAsync("3594", "binnenhof", "14", null, default);
        Assert.Equal(("2513AB", "Binnenhof", 14), (adres!.Postcode, adres.Street, adres.HouseNumber));

        Assert.Null(await Service(Bron()).AdresAsync("3594", "Binnenhof", "31", null, default));
        Assert.Null(await Service(Bron()).AdresAsync("3594", "Onbekende straat", "1", null, default));
    }

    [Fact]
    public async Task Zoekt_in_de_tabellen_van_de_actieve_stand()
    {
        var bron = Bron();
        await Service(bron).StratenAsync("3594", "b", null, default);
        Assert.Equal(["bag_202612010300.plaatsen", "bag_202612010300.straten"], bron.GevraagdeTabellen);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("berg", "0")]
    [InlineData("berg", "26")]
    [InlineData("berg", "x")]
    public async Task Ongeldige_plaatszoekvraag(string q, string? aantal) =>
        await Assert.ThrowsAsync<ValidatieException>(() => Service(Bron()).PlaatsenAsync(q, aantal, default));

    [Theory]
    [InlineData("359", "Binnenhof", "1")]
    [InlineData("3594", "", "1")]
    [InlineData("3594", "Binnenhof", "0")]
    public async Task Ongeldige_adreszoekvraag(string code, string straat, string nr) =>
        await Assert.ThrowsAsync<ValidatieException>(() => Service(Bron()).AdresAsync(code, straat, nr, null, default));
}

public class SuggestieTests
{
    private static async Task<IReadOnlyList<SuggestieAntwoord>> Zoek(string q)
    {
        var bron = ZoekServiceTests.Bron();
        return await ZoekServiceTests.Service(bron).SuggestAsync(q, null, default);
    }

    [Theory]
    [InlineData("binnenhof 14 den haag")]
    [InlineData("Den Haag Binnenhof 14")]
    [InlineData("binnenhof 14, 's-Gravenhage")]
    [InlineData("binnenhof 14 den ha")]          // plaats nog half getypt
    public async Task Heel_adres_in_willekeurige_volgorde(string q)
    {
        var s = (await Zoek(q))[0];
        Assert.Equal(("address", "Binnenhof", 14, "2513AB", "3594"), (s.Type, s.Street, s.HouseNumber, s.Postcode, s.CityCode));
        Assert.Equal("Binnenhof 14, 2513AB 's-Gravenhage", s.Label);
    }

    [Fact]
    public async Task Huisnummer_met_toevoeging()
    {
        var s = (await Zoek("binnenhof 14-2 den haag"))[0];
        Assert.Equal((14, "2"), (s.HouseNumber, s.HouseNumberAddition));
        Assert.Equal("A", (await Zoek("binnenhof 14a den haag"))[0].HouseNumberAddition);
    }

    [Fact]
    public async Task Friese_plaats_op_Nederlandse_en_Friese_naam()
    {
        foreach (var q in new[] { "hoofdstraat 12 bergum", "burgum hoofdstr 12" })
        {
            var s = (await Zoek(q))[0];
            Assert.Equal(("9251AA", "Bergum", "Burgum"), (s.Postcode, s.City, s.CityAlternative));
        }
    }

    [Fact]
    public async Task Zonder_plaats_straten_in_heel_Nederland_grootste_plaats_eerst()
    {
        var lijst = await Zoek("binnenhof");
        Assert.Equal(["3594", "1002"], lijst.Where(s => s.Street == "Binnenhof").Select(s => s.CityCode));
        Assert.All(lijst, s => Assert.Equal("street", s.Type));
    }

    [Fact]
    public async Task Met_nummer_alleen_straten_waar_het_nummer_bestaat()
    {
        var lijst = await Zoek("binnenhof 34");
        Assert.Equal([("address", "1002", "4611AA")], lijst.Select(s => (s.Type, s.CityCode, s.Postcode)));
    }

    [Fact]
    public async Task Nummer_bestaat_niet_dan_de_straten()
    {
        var lijst = await Zoek("binnenhof 99 den haag");
        Assert.Equal("street", lijst[0].Type);
        Assert.Equal("Binnenhof, 's-Gravenhage", lijst[0].Label);
    }

    [Fact]
    public async Task Alleen_een_plaats_geeft_de_plaats()
    {
        var s = (await Zoek("den haag"))[0];
        Assert.Equal(("city", "3594"), (s.Type, s.CityCode));
    }

    [Fact]
    public async Task Postcode_met_en_zonder_huisnummer()
    {
        var met = (await Zoek("2513 ab 14"))[0];
        Assert.Equal(("address", "Binnenhof", 14), (met.Type, met.Street, met.HouseNumber));
        var zonder = (await Zoek("2513AB"))[0];
        Assert.Equal(("street", "Binnenhof", "2513AB"), (zonder.Type, zonder.Street, zonder.Postcode));
        Assert.Empty(await Zoek("9999ZZ 1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Lege_zoektekst_is_ongeldig(string q) =>
        await Assert.ThrowsAsync<ValidatieException>(() => Zoek(q));
}

public class ZoekenTests
{
    [Theory]
    [InlineData("'s-Gravenhage", "s gravenhage")]
    [InlineData("Damwâld", "damwald")]
    [InlineData("St.-Jansstraat", "st jansstraat")]
    [InlineData("  Bergen (NH) ", "bergen nh")]
    [InlineData("", "")]
    public void Sleutel(string tekst, string verwacht) => Assert.Equal(verwacht, Zoeken.Sleutel(tekst));

    [Theory]
    [InlineData(new[] { 1, 3, 5, 7 }, "1-7/2")]
    [InlineData(new[] { 1, 2, 3, 10 }, "1-3,10")]
    [InlineData(new[] { 1, 3 }, "1,3")]
    [InlineData(new[] { 5, 1, 3, 3, 4 }, "1,3-5")]
    [InlineData(new[] { 2, 4, 6, 7, 8 }, "2-6/2,7-8")]
    public void Nummers_coderen(int[] nummers, string verwacht)
    {
        var reeks = Nummers.Codeer(nummers);
        Assert.Equal(verwacht, reeks);
        foreach (var n in Enumerable.Range(0, 12))
            Assert.Equal(nummers.Contains(n), Nummers.Bevat(reeks, n));
    }

    [Fact]
    public void Nummers_van_een_straat_als_tekst_en_terug()
    {
        var postcodes = Enumerable.Range(0, 3000).ToDictionary(i => $"{1000 + i}AA", i => $"{i}-{i + 1000}/2");
        var straat = new Straat { PlaatsCode = "3594", Naam = "Lange Straat", Postcodes = postcodes };
        Assert.Equal(postcodes, Straat.LeesNummers(straat.NummersTekst()));
        Assert.Empty(Straat.LeesNummers(null));
    }

    [Theory]
    [InlineData("bag_202612101530.plaatsen", true)]
    [InlineData("bag_202612101530.straten", true)]
    [InlineData("bag_202612101530.adressen", true)]
    [InlineData("bag_202612101530.meta", false)]
    [InlineData("bag_2026.plaatsen", false)]
    [InlineData("bag_202612101530\".plaatsen", false)]
    [InlineData("public.plaatsen", false)]
    public void Alleen_geldige_tabelnamen(string naam, bool geldig) => Assert.Equal(geldig, Zoeken.Splits(naam) is not null);
}
