using System.Text;
using PostcodeKern;
using PostcodeLader.Internationaal;

namespace PostcodeApi.Tests;

/// <summary>Landen uit landen.json, postcodes, huisnummers, planning en de lezers per land (met kleine stukjes echte bronopmaak).</summary>
public sealed class LandenTests
{
    [Fact]
    public void Landen_json_is_geldig_en_compleet()
    {
        var codes = Landen.Alle.Select(l => l.Code).ToList();
        Assert.Equal(["nl", "be", "fr", "lu", "at", "cz", "pl"], codes);
        foreach (var l in Landen.Alle)
        {
            Assert.StartsWith("https://", l.BronUrl);
            Assert.NotNull(Bronnen.Voor(l) ?? (l.Code == Landen.Nederland ? (object)"bag" : null));   // elk land heeft een lezer
            Assert.NotEmpty(l.Naam("nl"));
            Assert.NotEmpty(l.Naam("en"));
            Assert.NotNull(l.NormaliseerPostcode(l.Voorbeeld?.Split(' ')[0]));                         // het voorbeeld is geldig
        }
        Assert.True(Landen.IsStand("be_202612110930"));
        Assert.False(Landen.IsStand("nl_202612110930"));
        Assert.False(Landen.IsStand("be_2026121109"));
        Assert.False(Landen.IsStand("be_202612110930; drop table x"));
    }

    [Theory]
    [InlineData("be", "1000", "1000")]
    [InlineData("be", "B-1000", "1000")]
    [InlineData("be", "b1000", "1000")]
    [InlineData("be", "100", null)]
    [InlineData("fr", "75 001", "75001")]
    [InlineData("fr", "F-75001", "75001")]
    [InlineData("lu", "L-1009", "1009")]
    [InlineData("at", "A-1010", "1010")]
    [InlineData("cz", "110 00", "11000")]
    [InlineData("cz", "CZ-11000", "11000")]
    [InlineData("pl", "00950", "00-950")]
    [InlineData("pl", "PL-00-950", "00-950")]
    [InlineData("pl", "0-950", null)]
    [InlineData("nl", "2513 aa", "2513AA")]
    public void Postcodes_per_land(string land, string invoer, string? verwacht) =>
        Assert.Equal(verwacht, Landen.Zoek(land)!.NormaliseerPostcode(invoer));

    [Fact]
    public void Eigen_landen_json_wordt_gecontroleerd()
    {
        var pad = Path.Combine(Path.GetTempPath(), $"landen-{Guid.NewGuid():N}.json");
        try
        {
            string Land(string code, string url) => $$"""
                { "code": "{{code}}", "namen": { "nl": "X" }, "bron": "b", "bronUrl": "https://x.example", "licentie": "l", "lezer": "be-openaddress",
                  "postcode": "4", "bestanden": [ { "url": "{{url}}", "naam": "a.zip" } ], "downloadGrootte": 1000, "databaseGrootte": 1000, "minAantal": 1 }
                """;
            File.WriteAllText(pad, $"{{\"landen\": [{Land("be", "https://x.example/a.zip")}]}}");
            Assert.Single(Landen.Lees(pad));
            File.WriteAllText(pad, $"{{\"landen\": [{Land("be", "http://x.example/a.zip")}]}}");
            Assert.ThrowsAny<Exception>(() => Landen.Lees(pad));                                          // alleen https
            File.WriteAllText(pad, $"{{\"landen\": [{Land("be", "https://x.example/a.zip")}, {Land("be", "https://x.example/b.zip")}]}}");
            Assert.ThrowsAny<Exception>(() => Landen.Lees(pad));                                          // dubbel land
            File.WriteAllText(pad, $"{{\"landen\": [{Land("BEL", "https://x.example/a.zip")}]}}");
            Assert.ThrowsAny<Exception>(() => Landen.Lees(pad));                                          // geen code van 2 letters
        }
        finally { File.Delete(pad); }
    }

    [Theory]
    [InlineData("12", 12, "")]
    [InlineData("12a", 12, "a")]
    [InlineData(" 7 bis ", 7, "bis")]
    [InlineData("1234/12", 1234, "/12")]
    public void Huisnummers_splitsen(string tekst, int nummer, string achter) =>
        Assert.Equal((nummer, achter), HuisnummerTekst.Splits(tekst));

    [Theory]
    [InlineData("")]
    [InlineData("a12")]
    [InlineData("0")]
    [InlineData("1234567")]
    public void Ongeldige_huisnummers(string tekst) => Assert.Null(HuisnummerTekst.Splits(tekst));

    [Fact]
    public void Planning_volgende_moment()
    {
        var zone = Planning.Zone();                                                                       // Europe/Amsterdam
        var na = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(1));                     // vrijdag 11 december, 12:00

        DateTime Lokaal(Planning p) => TimeZoneInfo.ConvertTime(p.Volgende(na, zone)!.Value, zone).DateTime;

        Assert.Equal(new DateTime(2026, 12, 14, 3, 0, 0), Lokaal(new Planning { Frequentie = Planning.Week, Dag = 1, Uur = 3 }));          // maandag
        Assert.Equal(new DateTime(2026, 12, 11, 23, 0, 0), Lokaal(new Planning { Frequentie = Planning.Week, Dag = 5, Uur = 23 }));        // vandaag nog
        Assert.Equal(new DateTime(2027, 1, 1, 2, 0, 0), Lokaal(new Planning { Frequentie = Planning.Maand, Dag = 1, Uur = 2 }));
        Assert.Equal(new DateTime(2027, 1, 15, 4, 0, 0), Lokaal(new Planning { Frequentie = Planning.Kwartaal, Dag = 15, Uur = 4 }));
        Assert.Equal(new DateTime(2027, 3, 2, 3, 0, 0), Lokaal(new Planning { Frequentie = Planning.Jaar, Dag = 2, MaandVanJaar = 3, Uur = 3 }));
        // 29 maart 2026, 02:00 bestaat niet (zomertijd): dan het eerste moment erna
        var zomer = new Planning { Frequentie = Planning.Jaar, Dag = 28, MaandVanJaar = 3, Uur = 2 }.Volgende(new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero), zone);
        Assert.NotNull(zomer);

        Assert.Null(new Planning { Frequentie = Planning.Uit }.Volgende(na, zone));
        Assert.NotNull(new Planning { Frequentie = Planning.Maand, Dag = 29 }.Probleem());
        Assert.NotNull(new Planning { Frequentie = Planning.Week, Dag = 8 }.Probleem());
        Assert.NotNull(new Planning { Frequentie = "dagelijks" }.Probleem());
        Assert.NotNull(new Planning { Frequentie = Planning.Week, Dag = 1, Uur = 24 }.Probleem());
        Assert.Null(new Planning { Frequentie = Planning.Kwartaal, Dag = 28, Uur = 0 }.Probleem());
    }

    [Fact]
    public void Belgie_leest_talen_per_gewest_en_busnummers()
    {
        const string csv = """
            EPSG:31370_x,EPSG:31370_y,EPSG:4326_lat,EPSG:4326_lon,address_id,box_number,house_number,municipality_id,municipality_name_de,municipality_name_fr,municipality_name_nl,postcode,postname_fr,postname_nl,street_id,streetname_de,streetname_fr,streetname_nl,region_code,status
            1,1,50.846,4.367,1,,16,21004,,Bruxelles,Brussel,1000,Bruxelles,Brussel,1,,Rue de la Loi,Wetstraat,BE-BRU,current
            1,1,50.846,4.367,2,2,16,21004,,Bruxelles,Brussel,1000,Bruxelles,Brussel,1,,Rue de la Loi,Wetstraat,BE-BRU,current
            1,1,51.2,4.4,3,,"1A",11002,,Anvers,Antwerpen,2000,Anvers,Antwerpen,2,,,Meir,BE-VLG,current
            1,1,51.2,4.4,4,,3,11002,,Anvers,Antwerpen,2000,Anvers,Antwerpen,2,,,Meir,BE-VLG,retired
            """;
        var a = BelgieBron.LeesCsv(new StringReader(csv)).ToList();
        Assert.Equal(3, a.Count);                                                                         // 'retired' telt niet
        Assert.Equal(("Rue de la Loi", "Wetstraat", "Bruxelles"), (a[0].Straat, a[0].StraatAlt, a[0].Plaats));
        Assert.Equal(("bus 2", "16 bte 2"), (a[1].Toevoeging, a[1].NummerTekst));
        Assert.Equal(("Meir", 1, "A", "Antwerpen", "Vlaanderen"), (a[2].Straat, a[2].Huisnummer, a[2].Toevoeging, a[2].Plaats, a[2].Regio));
        Assert.Equal(50.846, a[0].Lat);
    }

    [Fact]
    public void Frankrijk_leest_ban()
    {
        const string csv = """
            id;id_fantoir;numero;rep;nom_voie;code_postal;code_insee;nom_commune;code_insee_ancienne_commune;nom_ancienne_commune;x;y;lon;lat
            75101_1;;12;bis;Rue de Rivoli;75001;75101;Paris 1er Arrondissement;;;1;1;2.34;48.86
            97101_1;;3;;Rue Schoelcher;97110;97120;Pointe-à-Pitre;;;1;1;-61.5;16.2
            75101_2;;99999;;Lieu-dit;75001;75101;Paris 1er Arrondissement;;;1;1;2.34;48.86
            """;
        var a = FrankrijkBron.LeesCsv(new StringReader(csv)).ToList();
        Assert.Equal(2, a.Count);
        Assert.Equal((12, "bis", "12 bis", "Paris"), (a[0].Huisnummer, a[0].Toevoeging, a[0].NummerTekst, a[0].Regio));
        Assert.Equal("Guadeloupe", a[1].Regio);
    }

    [Fact]
    public void Luxemburg_leest_bd_adresses()
    {
        const string csv = """
            id_caclr_bat;rue;numero;localite;code_postal;commune;lat_wgs84;lon_wgs84
            1;Rue du Fossé;4A;Luxembourg;1536;Luxembourg;49.61;6.13
            2;Rue Principale;12;Bettange-sur-Mess;4980;Dippach;49.58;5.98
            """;
        var a = LuxemburgBron.LeesCsv(new StringReader(csv)).ToList();
        Assert.Equal((4, "A", (string?)null), (a[0].Huisnummer, a[0].Toevoeging, a[0].PlaatsAlt));
        Assert.Equal(("Bettange-sur-Mess", "Dippach"), (a[1].Plaats, a[1].PlaatsAlt));
    }

    [Fact]
    public void Oostenrijk_koppelt_de_tabellen()
    {
        var a = OostenrijkBron.LeesTabellen(
            new StringReader("GKZ;GEMEINDENAME\n90001;Wien\n30101;St. Pölten\n"),
            new StringReader("GKZ;OKZ;ORTSNAME\n90001;17001;Innere Stadt\n30101;3001;St. Pölten\n"),
            new StringReader("SKZ;STRASSENNAME;ZUSTELLORT\n1;Stephansplatz;Wien\n2;Rathausplatz;\n"),
            new StringReader("ADRCD;GKZ;OKZ;PLZ;SKZ;HOFNAME;HNR_ADR_ZUSAMMEN\n1;90001;17001;1010;1;;1\n2;30101;3001;3100;2;;5a\n3;30101;3001;31;2;;7\n")).ToList();
        Assert.Equal(2, a.Count);                                                                         // postcode '31' valt af
        Assert.Equal(("Stephansplatz", "Wien", "Innere Stadt", "Wien"), (a[0].Straat, a[0].Plaats, a[0].PlaatsAlt, a[0].Regio));
        Assert.Equal(("Rathausplatz", 5, "a", "St. Pölten", "Niederösterreich"), (a[1].Straat, a[1].Huisnummer, a[1].Toevoeging, a[1].Plaats, a[1].Regio));
    }

    [Fact]
    public void Tsjechie_leest_cp1250_en_beide_nummers()
    {
        const string csv = """
            Kód ADM;Kód obce;Název obce;Kód MOMC;Název MOMC;Kód obvodu Prahy;Název obvodu Prahy;Kód části obce;Název části obce;Kód ulice;Název ulice;Typ SO;Číslo domovní;Číslo orientační;Znak čísla orientačního;PSČ;Souřadnice Y;Souřadnice X;Platí Od
            1;554782;Praha;;;;;490067;Staré Město;1;Karlova;č.p.;1234;12;a;11000;1;1;2024
            2;554782;Praha;;;;;490067;Staré Město;;;č.ev.;56;;;11000;1;1;2024
            """;
        var bytes = Csv.Codering(1250).GetBytes(csv);
        var a = TsjechieBron.LeesCsv(new StreamReader(new MemoryStream(bytes), Csv.Codering(1250))).ToList();
        Assert.Equal(2, a.Count);
        Assert.Equal(("Karlova", 12, "a", 1234, "1234/12a", "Staré Město"), (a[0].Straat, a[0].Huisnummer, a[0].Toevoeging, a[0].Nummer2, a[0].NummerTekst, a[0].PlaatsAlt));
        Assert.Equal(("Staré Město", 56, "č.ev. 56"), (a[1].Straat, a[1].Huisnummer, a[1].NummerTekst));
    }
}
