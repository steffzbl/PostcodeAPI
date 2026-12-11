using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PostcodeKern;

namespace PostcodeApi.Tests;

public class AdresServiceTests
{
    private sealed class NepBron(params Adres[] adressen) : IAdresBron
    {
        public int Aanroepen { get; private set; }
        public Meta Meta { get; set; } = new() { ActieveTabel = "bag_202612010300", BronDatum = "2026-11-30T23:59:49Z", Aantal = 3 };

        public Task<Meta> HaalMetaAsync(CancellationToken ct) => Task.FromResult(Meta);

        public Task<IReadOnlyList<Adres>> HaalAsync(string tabel, string postcode, int huisnummer, CancellationToken ct)
        {
            Aanroepen++;
            IReadOnlyList<Adres> r = adressen.Where(a => a.Postcode == postcode && a.Huisnummer == huisnummer).Reverse().ToList();
            return Task.FromResult(r);
        }

        public Task<IReadOnlyList<Plaats>> HaalPlaatsenAsync(string plaatsenTabel, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string Sleutel, string Naam)>> HaalStraatnamenAsync(string stratenTabel, string plaatsCode, CancellationToken ct) => throw new NotSupportedException();
        public Task<Straat?> HaalStraatAsync(string stratenTabel, string plaatsCode, string sleutel, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string Sleutel, string Naam, string PlaatsCode)>> HaalStraatnamenLandelijkAsync(string straatnamenTabel, string begin, int max, CancellationToken ct) => throw new NotSupportedException();
        public Task<Adres?> HaalEersteAsync(string tabel, string postcode, CancellationToken ct) => throw new NotSupportedException();
    }

    private static Adres A(int nr, string? letter = null, string? toev = null, string soort = "verblijfsobject") => new()
    {
        Postcode = "2513AA", Huisnummer = nr, Huisletter = letter, Toevoeging = toev,
        Straat = "Binnenhof", Woonplaats = "'s-Gravenhage", WoonplaatsCode = "3594", GemeenteCode = "0518",
        Gemeente = "'s-Gravenhage", Provincie = "Zuid-Holland", NummeraanduidingId = $"05182000{nr:D5}{letter}{toev}",
        ObjectId = $"05180100{nr:D5}", Soort = soort, Gebruiksdoel = "kantoorfunctie,bijeenkomstfunctie", Oppervlakte = 120,
    };

    private static AdresService Service(NepBron bron) =>
        new(bron, new MemoryCache(new MemoryCacheOptions()), Options.Create(new OpslagOptions { CacheMinuten = 60 }));

    [Fact]
    public async Task Kaal_huisnummer_geeft_adres_met_lege_toevoeging()
    {
        var antwoord = await Service(new NepBron(A(1), A(1, "A"), A(1, "B"))).ZoekAsync("2513aa", "1", null, default);

        Assert.NotNull(antwoord);
        Assert.Equal("Binnenhof", antwoord.Street);
        Assert.Equal(1, antwoord.HouseNumber);
        Assert.Equal("", antwoord.HouseNumberAddition);
        Assert.Equal("'s-Gravenhage", antwoord.City);
        Assert.Equal("Zuid-Holland", antwoord.Province);
        Assert.Equal(["", "A", "B"], antwoord.HouseNumberAdditions);
        Assert.Equal(["kantoorfunctie", "bijeenkomstfunctie"], antwoord.Purposes);
        Assert.Equal("building", antwoord.AddressType);
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("a", "A")]
    [InlineData("A-1", "A 1")]
    [InlineData("a1", "A 1")]
    public async Task Toevoeging_wordt_gevonden_ongeacht_schrijfwijze(string gevraagd, string verwacht)
    {
        var antwoord = await Service(new NepBron(A(1), A(1, "A"), A(1, "A", "1"))).ZoekAsync("2513AA", "1", gevraagd, default);

        Assert.Equal(verwacht, antwoord!.HouseNumberAddition);
    }

    [Fact]
    public async Task Onbekende_toevoeging_geeft_straat_maar_geen_toevoeging()
    {
        var antwoord = await Service(new NepBron(A(1), A(1, "A"))).ZoekAsync("2513AA", "1", "Z", default);

        Assert.NotNull(antwoord);
        Assert.Equal("Binnenhof", antwoord.Street);
        Assert.Null(antwoord.HouseNumberAddition);
        Assert.Null(antwoord.BagNumberDesignationId);
        Assert.Equal(["", "A"], antwoord.HouseNumberAdditions);
    }

    [Fact]
    public async Task Zonder_toevoeging_terwijl_alleen_varianten_bestaan_geeft_null_toevoeging()
    {
        var antwoord = await Service(new NepBron(A(5, "A"), A(5, "B"))).ZoekAsync("2513AA", "5", null, default);

        Assert.Null(antwoord!.HouseNumberAddition);
        Assert.Equal(["A", "B"], antwoord.HouseNumberAdditions);
    }

    [Fact]
    public async Task Onbekend_adres_geeft_null() =>
        Assert.Null(await Service(new NepBron(A(1))).ZoekAsync("2513AA", "2", null, default));

    [Theory]
    [InlineData("2513A", "1", null)]
    [InlineData("2513AA", "x", null)]
    [InlineData("2513AA", "0", null)]
    [InlineData("2513AA", "1", "A'B")]
    public async Task Ongeldige_invoer_geeft_validatiefout(string pc, string nr, string? toev) =>
        await Assert.ThrowsAsync<ValidatieException>(() => Service(new NepBron()).ZoekAsync(pc, nr, toev, default));

    [Fact]
    public async Task Woonboot_en_woonwagen_krijgen_het_juiste_type()
    {
        var service = Service(new NepBron(A(7, soort: "ligplaats"), A(8, soort: "standplaats")));
        Assert.Equal("house boat", (await service.ZoekAsync("2513AA", "7", null, default))!.AddressType);
        Assert.Equal("mobile home", (await service.ZoekAsync("2513AA", "8", null, default))!.AddressType);
    }

    [Fact]
    public async Task Antwoord_wordt_gecachet_per_actieve_tabel()
    {
        var bron = new NepBron(A(1));
        var service = Service(bron);

        await service.ZoekAsync("2513AA", "1", null, default);
        await service.ZoekAsync("2513 aa", "1", "A", default);
        Assert.Equal(1, bron.Aanroepen);

        bron.Meta = bron.Meta with { ActieveTabel = "bag_202701010300" };
        await service.ZoekAsync("2513AA", "1", null, default);
        Assert.Equal(2, bron.Aanroepen);
    }

    [Fact]
    public async Task Json_heeft_de_veldnamen_van_de_huidige_postcodeapi_vooraan()
    {
        var antwoord = await Service(new NepBron(A(1))).ZoekAsync("2513AA", "1", null, default);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(antwoord, JsonOpties.Standaard));
        var namen = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        Assert.Equal(["street", "houseNumber", "houseNumberAddition", "city", "province"], namen.Take(5));
        Assert.Equal(
            ["postcode", "cityAlternative", "provinceAlternative", "municipality", "houseNumberAdditions", "bagNumberDesignationId", "bagAddressableObjectId",
             "addressType", "purposes", "surfaceArea"],
            namen.Skip(5));
    }

    [Fact]
    public async Task City_is_de_officiele_naam_en_cityAlternative_de_roepnaam()
    {
        var antwoord = await Service(new NepBron(A(1))).ZoekAsync("2513AA", "1", null, default);

        Assert.Equal("'s-Gravenhage", antwoord!.City);
        Assert.Equal("Den Haag", antwoord.CityAlternative);
        Assert.Null(antwoord.ProvinceAlternative);
    }

    [Theory]
    // Friese BAG-naam: Nederlandse naam vooraan, Friese naam als alternatief
    [InlineData("Burgum", "Bergum", "Burgum")]
    [InlineData("Grou", "Grouw", "Grou")]
    [InlineData("Damwâld", "Damwoude", "Damwâld")]
    [InlineData("Menaam", "Menaldum", "Menaam")]
    // Officiele Nederlandse naam met roepnaam of zonder achtervoegsel als alternatief
    [InlineData("'s-Gravenhage", "'s-Gravenhage", "Den Haag")]
    [InlineData("'s-Hertogenbosch", "'s-Hertogenbosch", "Den Bosch")]
    [InlineData("Bergen (NH)", "Bergen (NH)", "Bergen")]
    [InlineData("Rijswijk (GLD)", "Rijswijk (GLD)", "Rijswijk")]
    // Geen alternatief
    [InlineData("Joure", "Joure", null)]
    [InlineData("Amsterdam", "Amsterdam", null)]
    public void Plaatsnaam(string bag, string naam, string? alternatief) =>
        Assert.Equal((naam, alternatief), PostcodeKern.Roepnamen.Plaats(bag));

    [Theory]
    [InlineData("Fryslân", "Friesland", "Fryslân")]
    [InlineData("Zuid-Holland", "Zuid-Holland", null)]
    [InlineData(null, null, null)]
    public void Provincie_in_het_Nederlands(string? pdok, string? naam, string? alternatief) =>
        Assert.Equal((naam, alternatief), PostcodeKern.Roepnamen.Provincie(pdok));

    [Theory]
    [InlineData("Bergen (NH)", false)]   // staat in de lijst
    [InlineData("Nieuwdorp Gld", true)]  // nieuw achtervoegsel: lijst bijwerken
    [InlineData("Nieuwdorp (ZH)", true)]
    [InlineData("Den Haag", false)]
    [InlineData("Lage Zwaluwe", false)]
    public void Nieuwe_achtervoegsels_worden_gesignaleerd(string naam, bool verwacht) =>
        Assert.Equal(verwacht, PostcodeKern.Roepnamen.OntbreektInLijst(naam));
}
