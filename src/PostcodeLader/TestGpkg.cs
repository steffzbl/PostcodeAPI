using Microsoft.Data.Sqlite;

namespace PostcodeLader;

/// <summary>
/// Een klein GeoPackage-achtig testbestand met dezelfde tabellen en kolommen als bag-light.gpkg (zonder geometrie),
/// zodat de hele laadroute te testen is zonder 7,8 GB te downloaden. De straten, postcodes en nummers zijn
/// TESTGEGEVENS: ze lijken op echte adressen, maar zijn niet nagekeken tegen de BAG.
/// Bevat bewust: de steekproefadressen (2513AA-1, 1012JS-1, 9901AD-6), huisletters/toevoegingen, een nummer met alleen
/// varianten (2513AA-5A/5B), een Friese plaats (Burgum), plaatsen met een achtervoegsel en roepnaam, een woonboot en
/// woonwagen, ingetrokken/niet gerealiseerde objecten en een dubbel adres (gevormd naast in gebruik).
/// </summary>
public static class TestGpkg
{
    /// <summary>Gemeenten van de testgegevens, voor laden zonder PDOK (--offline).</summary>
    public static readonly IReadOnlyDictionary<string, Gemeente> Gemeenten = new Dictionary<string, Gemeente>
    {
        ["0518"] = new("0518", "'s-Gravenhage", "Zuid-Holland"),
        ["0363"] = new("0363", "Amsterdam", "Noord-Holland"),
        ["1979"] = new("1979", "Eemsdelta", "Groningen"),
        ["0737"] = new("0737", "Tytsjerksteradiel", "Fryslân"),
        ["0080"] = new("0080", "Leeuwarden", "Fryslân"),
        ["0373"] = new("0373", "Bergen (NH)", "Noord-Holland"),
        ["0748"] = new("0748", "Bergen op Zoom", "Noord-Brabant"),
        ["0796"] = new("0796", "'s-Hertogenbosch", "Noord-Brabant"),
    };

    private sealed record Rij(string Tabel, string Status, string Straat, int Nr, string? Letter, string? Toev, string Postcode,
        string Plaats, string PlaatsCode, string Gemeente, string? Doel = null, int? Opp = null);

    public static int Maak(string pad)
    {
        if (File.Exists(pad)) File.Delete(pad);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pad))!);
        var rijen = Rijen().ToList();
        using (var db = new SqliteConnection($"Data Source={pad}"))
        {
            db.Open();
            using var tx = db.BeginTransaction();
            var cmd = db.CreateCommand();
            const string kolommen =
                "identificatie TEXT, status TEXT, openbare_ruimte_naam TEXT, huisnummer INT, huisletter TEXT, toevoeging TEXT, " +
                "postcode TEXT, woonplaats_naam TEXT, nummeraanduiding_hoofdadres_identificatie TEXT, woonplaats_identificatie TEXT, bronhouder_identificatie TEXT";
            cmd.CommandText =
                $"CREATE TABLE verblijfsobject ({kolommen}, gebruiksdoel TEXT, oppervlakte INT);" +
                $"CREATE TABLE ligplaats ({kolommen});" +
                $"CREATE TABLE standplaats ({kolommen});";
            cmd.ExecuteNonQuery();
            var i = 0;
            foreach (var r in rijen)
            {
                i++;
                var c = db.CreateCommand();
                var vbo = r.Tabel == "verblijfsobject";
                c.CommandText = $"INSERT INTO {r.Tabel} VALUES ($id,$st,$str,$nr,$l,$t,$pc,$pl,$na,$plc,$gem{(vbo ? ",$doel,$opp" : "")})";
                c.Parameters.AddWithValue("$id", $"{r.Gemeente}01{i:D10}");
                c.Parameters.AddWithValue("$st", r.Status);
                c.Parameters.AddWithValue("$str", r.Straat);
                c.Parameters.AddWithValue("$nr", r.Nr);
                c.Parameters.AddWithValue("$l", (object?)r.Letter ?? DBNull.Value);
                c.Parameters.AddWithValue("$t", (object?)r.Toev ?? DBNull.Value);
                c.Parameters.AddWithValue("$pc", r.Postcode);
                c.Parameters.AddWithValue("$pl", r.Plaats);
                c.Parameters.AddWithValue("$na", $"{r.Gemeente}20{i:D10}");
                c.Parameters.AddWithValue("$plc", r.PlaatsCode);
                c.Parameters.AddWithValue("$gem", r.Gemeente);
                if (vbo)
                {
                    c.Parameters.AddWithValue("$doel", r.Doel ?? "woonfunctie");
                    c.Parameters.AddWithValue("$opp", r.Opp ?? 60 + i % 90);
                }
                c.ExecuteNonQuery();
            }
            tx.Commit();
        }
        SqliteConnection.ClearAllPools();
        return rijen.Count;
    }

    private static IEnumerable<Rij> Rijen()
    {
        const string inGebruik = "Verblijfsobject in gebruik";
        Rij V(string straat, int nr, string pc, string plaats, string code, string gem, string? letter = null, string? toev = null,
              string status = inGebruik, string? doel = null, int? opp = null) =>
            new("verblijfsobject", status, straat, nr, letter, toev, pc, plaats, code, gem, doel, opp);

        // 's-Gravenhage: Binnenhof (2513AA oneven met huisletters, 2513AB even), en 5A/5B zonder kaal nummer 5
        yield return V("Binnenhof", 1, "2513AA", "'s-Gravenhage", "1245", "0518", doel: "bijeenkomstfunctie", opp: 1234);
        foreach (var l in new[] { "A", "B", "D" })
            yield return V("Binnenhof", 1, "2513AA", "'s-Gravenhage", "1245", "0518", letter: l, doel: "kantoorfunctie");
        yield return V("Binnenhof", 5, "2513AA", "'s-Gravenhage", "1245", "0518", letter: "A");
        yield return V("Binnenhof", 5, "2513AA", "'s-Gravenhage", "1245", "0518", letter: "B");
        for (var n = 7; n <= 23; n += 2) yield return V("Binnenhof", n, "2513AA", "'s-Gravenhage", "1245", "0518", doel: "kantoorfunctie");
        for (var n = 2; n <= 30; n += 2) yield return V("Binnenhof", n, "2513AB", "'s-Gravenhage", "1245", "0518");
        yield return V("Binnenhof", 14, "2513AB", "'s-Gravenhage", "1245", "0518", toev: "2");
        for (var n = 1; n <= 12; n++) yield return V("Lange Poten", n, "2511CL", "'s-Gravenhage", "1245", "0518", doel: "winkelfunctie");
        for (var n = 1; n <= 10; n++) yield return V("Burgemeester Patijnlaan", n, "2585BE", "'s-Gravenhage", "1245", "0518");
        for (var n = 1; n <= 20; n++) yield return V("Kerkstraat", n, "2514KN", "'s-Gravenhage", "1245", "0518");

        // Amsterdam: Dam 1, Kerkstraat, een woonboot met toevoeging en een dubbel adres (nieuw object 'gevormd')
        for (var n = 1; n <= 6; n++) yield return V("Dam", n, "1012JS", "Amsterdam", "3594", "0363", doel: "winkelfunctie");
        for (var n = 1; n <= 40; n++) yield return V("Kerkstraat", n, "1017GA", "Amsterdam", "3594", "0363");
        yield return V("Kerkstraat", 10, "1017GA", "Amsterdam", "3594", "0363", status: "Verblijfsobject gevormd");
        yield return new Rij("ligplaats", "Plaats aangewezen", "Prinsengracht", 2, null, "WS1", "1015DV", "Amsterdam", "3594", "0363");
        yield return new Rij("standplaats", "Plaats aangewezen", "Zuiderzeeweg", 7, null, null, "1095KR", "Amsterdam", "3594", "0363");

        // Appingedam: Kniestraat 6
        for (var n = 1; n <= 12; n++) yield return V("Kniestraat", n, "9901AD", "Appingedam", "3386", "1979");

        // Friesland: Burgum (Nederlands Bergum) en Grou (Grouw)
        for (var n = 1; n <= 40; n++) yield return V("Hoofdstraat", n, "9251AA", "Burgum", "1046", "0737");
        for (var n = 1; n <= 8; n++) yield return V("Kerkstraat", n, "9251AB", "Burgum", "1046", "0737");
        for (var n = 1; n <= 10; n++) yield return V("Hoofdstraat", n, "9001AA", "Grou", "1095", "0080");

        // Plaatsen met achtervoegsel of roepnaam
        for (var n = 1; n <= 10; n++) yield return V("Breelaan", n, "1861GA", "Bergen (NH)", "2502", "0373");
        for (var n = 32; n <= 38; n += 2) yield return V("Binnenhof", n, "4611AA", "Bergen op Zoom", "2803", "0748");
        for (var n = 1; n <= 10; n++) yield return V("Kerkstraat", n, "4611NV", "Bergen op Zoom", "2803", "0748");
        for (var n = 1; n <= 10; n++) yield return V("Markt", n, "5211JV", "'s-Hertogenbosch", "1900", "0796");

        // Overgeslagen bij het laden
        yield return V("Dam", 99, "1012JS", "Amsterdam", "3594", "0363", status: "Verblijfsobject ingetrokken");
        yield return V("Dam", 98, "1012JS", "Amsterdam", "3594", "0363", status: "Niet gerealiseerd verblijfsobject");
        yield return V("Dam", 97, "1012JS", "Amsterdam", "3594", "0363", status: "Verblijfsobject ten onrechte opgevoerd");
        yield return new Rij("standplaats", "Plaats ingetrokken", "Zuiderzeeweg", 9, null, null, "1095KR", "Amsterdam", "3594", "0363");
    }
}
