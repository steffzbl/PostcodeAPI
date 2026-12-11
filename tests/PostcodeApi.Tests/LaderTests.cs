using Microsoft.Data.Sqlite;
using PostcodeKern;
using PostcodeLader;

namespace PostcodeApi.Tests;

public class LaderTests
{
    private static Adres A(string pc, int nr, string? letter = null) => new()
    {
        Postcode = pc, Huisnummer = nr, Huisletter = letter, Straat = "Straat", Woonplaats = "Plaats", Soort = "verblijfsobject",
    };

    private static IEnumerable<Adres> Reeks()
    {
        yield return A("1000AA", 1);
        for (var i = 1; i <= 250; i++) yield return A("2513AA", i);
        yield return A("2513AA", 1);                                    // dubbel
        yield return A("9999ZZ", 1, "A");
    }

    private static LaadOpties Opties(long min = 1) => new() { MinAantal = min, Steekproef = ["2513AA-1"] };

    [Fact]
    public async Task Laadt_alles_ontdubbeld_en_maakt_de_stand_actief()
    {
        var opslag = new NepOpslag();
        var resultaat = await new Lader(opslag, _ => { }).LaadAsync(Reeks(), Opties(), default);

        Assert.Equal(252, resultaat.Aantal);
        Assert.Equal(1, resultaat.Dubbel);
        Assert.Equal(3, resultaat.Partities);
        Assert.Matches("^bag_[0-9]{12}$", resultaat.Tabel);
        Assert.Equal(252, opslag.Standen[resultaat.Tabel].Adressen.Count);
        Assert.True(opslag.Standen[resultaat.Tabel].Geindexeerd);
        Assert.Equal(resultaat.Tabel, opslag.Meta!.ActieveTabel);
        Assert.Null(opslag.Meta.VorigeTabel);
        Assert.Equal(252, opslag.Meta.Aantal);
    }

    [Fact]
    public async Task Bij_dubbel_adres_wint_het_object_met_de_actueelste_status()
    {
        var opslag = new NepOpslag();
        Adres Obj(string id, string status, string? toev = "H") =>
            A("1011AX", 5) with { Toevoeging = toev, ObjectId = id, Status = status };

        await new Lader(opslag, _ => { }).LaadAsync(
            [
                Obj("nieuw", "Verblijfsobject gevormd"),
                Obj("oud", "Verblijfsobject in gebruik"),
                Obj("klein", "Verblijfsobject gevormd", "h"),   // alleen hoofdletterverschil: zelfde sleutel
            ],
            new LaadOpties { MinAantal = 1, Steekproef = ["1011AX-5"] }, default);

        var rij = Assert.Single(opslag.Standen[opslag.Meta!.ActieveTabel].Adressen);
        Assert.Equal("oud", rij.ObjectId);
        Assert.Equal("Verblijfsobject in gebruik", rij.Status);
    }

    [Fact]
    public async Task Te_weinig_adressen_laat_de_oude_stand_actief()
    {
        var opslag = new NepOpslag { Meta = new Meta { ActieveTabel = "bag_202601010000", Aantal = 9_500_000 } };
        opslag.Standen["bag_202601010000"] = new();

        var fout = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new Lader(opslag, _ => { }).LaadAsync(Reeks(), Opties(min: 1000), default));

        Assert.Contains("minimum", fout.Message);
        Assert.Equal("bag_202601010000", opslag.Meta!.ActieveTabel);
        Assert.Equal(["bag_202601010000"], opslag.Standen.Keys);
    }

    [Fact]
    public async Task Ontbrekende_steekproef_laat_de_oude_stand_actief()
    {
        var opslag = new NepOpslag { Meta = new Meta { ActieveTabel = "bag_202601010000" } };
        opslag.Standen["bag_202601010000"] = new();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new Lader(opslag, _ => { }).LaadAsync([A("1000AA", 1)], Opties(), default));

        Assert.Equal("bag_202601010000", opslag.Meta!.ActieveTabel);
        Assert.Equal(["bag_202601010000"], opslag.Standen.Keys);
    }

    [Fact]
    public async Task Fout_tijdens_het_schrijven_ruimt_de_nieuwe_stand_op()
    {
        var opslag = new NepOpslag();
        IEnumerable<Adres> Kapot()
        {
            yield return A("1000AA", 1);
            throw new IOException("GeoPackage beschadigd");
        }

        await Assert.ThrowsAsync<IOException>(() => new Lader(opslag, _ => { }).LaadAsync(Kapot(), Opties(), default));
        Assert.Empty(opslag.Standen);
        Assert.Null(opslag.Meta);
    }

    [Fact]
    public async Task Bewaart_alleen_de_actieve_en_de_vorige_stand()
    {
        var opslag = new NepOpslag { Meta = new Meta { ActieveTabel = "bag_202602010000", VorigeTabel = "bag_202601010000" } };
        foreach (var t in new[] { "bag_202601010000", "bag_202602010000", "bag_202602150000" })
            opslag.Standen[t] = new();

        var resultaat = await new Lader(opslag, _ => { }).LaadAsync(Reeks(), Opties(), default);

        Assert.Equal("bag_202602010000", opslag.Meta!.VorigeTabel);
        Assert.Equal(new[] { "bag_202602010000", resultaat.Tabel }.Order(), opslag.Standen.Keys.Order());
    }

    [Fact]
    public async Task Terugdraaien_zet_de_vorige_stand_actief()
    {
        var opslag = new NepOpslag { Meta = new Meta { ActieveTabel = "bag_202602010000", VorigeTabel = "bag_202601010000", Aantal = 3 } };
        opslag.Standen["bag_202601010000"] = new();
        opslag.Standen["bag_202601010000"].Adressen.Add(A("1000AA", 1));
        opslag.Standen["bag_202602010000"] = new();

        var meta = await new Lader(opslag, _ => { }).TerugdraaienAsync(default);

        Assert.Equal(("bag_202601010000", "bag_202602010000", 1L), (meta.ActieveTabel, meta.VorigeTabel, meta.Aantal));
        Assert.Equal(meta, opslag.Meta);
    }

    [Fact]
    public async Task Terugdraaien_zonder_vorige_stand_is_een_fout()
    {
        var opslag = new NepOpslag { Meta = new Meta { ActieveTabel = "bag_202602010000", VorigeTabel = "bag_202601010000" } };
        opslag.Standen["bag_202602010000"] = new();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new Lader(opslag, _ => { }).TerugdraaienAsync(default));
    }

    private static Adres S(string pc, int nr, string straat, string plaats, string code, string? letter = null) => new()
    {
        Postcode = pc, Huisnummer = nr, Huisletter = letter, Straat = straat, Woonplaats = plaats, WoonplaatsCode = code,
        Gemeente = plaats, Provincie = "Zuid-Holland", Soort = "verblijfsobject",
    };

    [Fact]
    public async Task Vult_plaatsen_en_straten_voor_zoeken_zonder_postcode()
    {
        var opslag = new NepOpslag();
        IEnumerable<Adres> Adressen()
        {
            for (var i = 1; i <= 23; i += 2) yield return S("2513AA", i, "Binnenhof", "'s-Gravenhage", "3594");
            yield return S("2513AA", 1, "Binnenhof", "'s-Gravenhage", "3594", "A");
            for (var i = 2; i <= 30; i += 2) yield return S("2513AB", i, "Binnenhof", "'s-Gravenhage", "3594");
            yield return S("2513AC", 5, "Lange Poten", "'s-Gravenhage", "3594");
            yield return S("9251AA", 1, "Hoofdstraat", "Burgum", "1234");
        }

        var resultaat = await new Lader(opslag, _ => { }).LaadAsync(Adressen(),
            new LaadOpties { MinAantal = 1, MinPlaatsen = 2, MinStraten = 3, Steekproef = ["2513AA-1"] }, default);

        Assert.Equal((2, 3), (resultaat.Plaatsen, resultaat.Straten));
        var stand = opslag.Standen[resultaat.Tabel];
        var plaats = stand.Plaatsen.Single(p => p.Code == "3594");
        Assert.Equal(("'s-Gravenhage", 29L, 2L), (plaats.Naam, plaats.Adressen, plaats.Straten));

        var straat = stand.Straten.Single(s => s.PlaatsCode == "3594" && s.Sleutel == "binnenhof");
        Assert.Equal("1-23/2", straat.Postcodes["2513AA"]);
        Assert.Equal("2-30/2", straat.Postcodes["2513AB"]);
        Assert.Equal("2513AA=1-23/2;2513AB=2-30/2", straat.NummersTekst());
        Assert.Equal("2513AB", straat.PostcodeVoor(14));
        Assert.Null(straat.PostcodeVoor(31));
    }

    [Fact]
    public async Task Te_weinig_straten_houdt_de_oude_stand_actief()
    {
        var opslag = new NepOpslag();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new Lader(opslag, _ => { }).LaadAsync(
            [S("2513AA", 1, "Binnenhof", "'s-Gravenhage", "3594")],
            new LaadOpties { MinAantal = 1, MinStraten = 10, Steekproef = ["2513AA-1"] }, default));
        Assert.Null(opslag.Meta);
        Assert.Empty(opslag.Standen);
    }

    [Fact]
    public async Task GeoPackage_wordt_gelezen_gefilterd_en_gesorteerd()
    {
        var pad = Path.Combine(Path.GetTempPath(), $"bag-test-{Guid.NewGuid():N}.gpkg");
        try
        {
            using (var db = new SqliteConnection($"Data Source={pad}"))
            {
                db.Open();
                var cmd = db.CreateCommand();
                const string adresKolommen =
                    "identificatie TEXT, status TEXT, openbare_ruimte_naam TEXT, huisnummer INT, huisletter TEXT, toevoeging TEXT, " +
                    "postcode TEXT, woonplaats_naam TEXT, nummeraanduiding_hoofdadres_identificatie TEXT, woonplaats_identificatie TEXT, bronhouder_identificatie TEXT";
                cmd.CommandText =
                    $"CREATE TABLE verblijfsobject ({adresKolommen}, gebruiksdoel TEXT, oppervlakte INT);" +
                    $"CREATE TABLE ligplaats ({adresKolommen});" +
                    $"CREATE TABLE standplaats ({adresKolommen});" +
                    "INSERT INTO verblijfsobject VALUES ('v1','Verblijfsobject in gebruik','Kniestraat',6,NULL,NULL,'9901AD','Appingedam','n1','3386','1979','woonfunctie',153);" +
                    "INSERT INTO verblijfsobject VALUES ('v2','Verblijfsobject ingetrokken','Weg',1,NULL,NULL,'1000AA','X','n2','1','1979',NULL,NULL);" +
                    "INSERT INTO verblijfsobject VALUES ('v3','Niet gerealiseerd verblijfsobject','Weg',2,NULL,NULL,'1000AA','X','n3','1','1979',NULL,NULL);" +
                    "INSERT INTO verblijfsobject VALUES ('v4','Verblijfsobject gevormd','Binnenhof',1,'A',NULL,'2513AA','''s-Gravenhage','n4','3594','0518','kantoorfunctie',80);" +
                    "INSERT INTO verblijfsobject VALUES ('v5','Verblijfsobject in gebruik','Weg',3,NULL,NULL,NULL,'X','n5','1','1979',NULL,NULL);" +
                    "INSERT INTO ligplaats VALUES ('l1','Plaats aangewezen','Uiterweg',337,NULL,'ws1','1431AJ','Aalsmeer','n6','2571','0358');" +
                    "INSERT INTO standplaats VALUES ('s1','Plaats ingetrokken','Kamp',1,NULL,NULL,'1431AA','Aalsmeer','n7','2571','0358');";
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();

            var gemeenten = new Dictionary<string, Gemeente>
            {
                ["1979"] = new("1979", "Eemsdelta", "Groningen"),
                ["0518"] = new("0518", "'s-Gravenhage", "Zuid-Holland"),
            };
            var lezer = new GpkgLezer(pad, gemeenten);
            var adressen = lezer.Lees().ToList();
            SqliteConnection.ClearAllPools();

            Assert.Equal(["1431AJ", "2513AA", "9901AD"], adressen.Select(a => a.Postcode));
            Assert.Equal(3, lezer.Overgeslagen);
            Assert.Equal(1, lezer.OnbekendeGemeente);

            var woonboot = adressen[0];
            Assert.Equal("ligplaats", woonboot.Soort);
            Assert.Equal("ws1", woonboot.Toevoeging);
            Assert.Null(woonboot.Provincie);

            var binnenhof = adressen[1];
            Assert.Equal("A", binnenhof.Huisletter);
            Assert.Equal("Zuid-Holland", binnenhof.Provincie);
            Assert.Equal("'s-Gravenhage", binnenhof.Gemeente);
            Assert.Equal("n4", binnenhof.NummeraanduidingId);
            Assert.Equal("v4", binnenhof.ObjectId);
            Assert.Equal(80, binnenhof.Oppervlakte);
        }
        finally
        {
            File.Delete(pad);
        }
    }
}
