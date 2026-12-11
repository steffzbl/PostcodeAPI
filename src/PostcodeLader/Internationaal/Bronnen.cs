using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PostcodeKern;

namespace PostcodeLader.Internationaal;

/// <summary>Een bestand om te downloaden: van waar, en onder welke naam in de map van het land.</summary>
public sealed record BronBestand(string Url, string Naam);

/// <summary>Leest de adressen uit de gedownloade bestanden van een land (de bestanden zelf staan in landen.json).</summary>
public interface ILandBron
{
    /// <summary>De naam in landen.json ("lezer").</summary>
    string Lezer { get; }
    /// <summary>Alle adressen uit de gedownloade bestanden (in de volgorde van landen.json).</summary>
    IEnumerable<LandAdres> Lees(IReadOnlyList<string> paden, Action<string> log);
}

public static class Bronnen
{
    public static readonly IReadOnlyList<ILandBron> Alle =
        [new BelgieBron(), new FrankrijkBron(), new LuxemburgBron(), new OostenrijkBron(), new TsjechieBron(), new PolenBron()];

    public static ILandBron? Voor(Land land) => Alle.FirstOrDefault(b => b.Lezer == land.Lezer);

    /// <summary>
    /// De echte download-url's van de nieuwste stand: {peildatum:yyyyMMdd} = laatste dag van de vorige maand (of
    /// twee maanden terug als die er nog niet is); 'zoek' = de nieuwste resource van een udata-dataset.
    /// </summary>
    public static async Task<IReadOnlyList<BronBestand>> BestandenAsync(Land land, HttpClient http, CancellationToken ct)
    {
        var lijst = new List<BronBestand>();
        foreach (var b in land.Bestanden)
        {
            if (b.Zoek is not null)
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync(b.Zoek, ct));
                var url = doc.RootElement.GetProperty("resources").EnumerateArray()
                    .Select(r => r.TryGetProperty("url", out var u) ? u.GetString() : null)
                    .OfType<string>()
                    .Where(u => u.StartsWith("https://", StringComparison.Ordinal)
                                && (b.EindigtOp is null || u.EndsWith(b.EindigtOp, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(u => u, StringComparer.Ordinal)                  // tijdstempel in het pad: nieuwste eerst
                    .FirstOrDefault() ?? throw new InvalidOperationException($"Geen bestand '{b.EindigtOp}' gevonden in {b.Zoek}.");
                lijst.Add(new BronBestand(url, b.Naam));
            }
            else if (b.Url!.Contains("{peildatum:", StringComparison.Ordinal))
            {
                string? gevonden = null;
                var maand = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
                for (var i = 0; i < 3 && gevonden is null; i++, maand = maand.AddMonths(-1))
                {
                    var url = Peildatum(b.Url, maand.AddDays(-1));
                    using var kop = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct);
                    if (kop.IsSuccessStatusCode) gevonden = url;
                }
                lijst.Add(new BronBestand(gevonden ?? throw new InvalidOperationException($"Geen bestand gevonden voor {b.Url} (laatste drie maanden)."), b.Naam));
            }
            else lijst.Add(new BronBestand(b.Url, b.Naam));
        }
        return lijst;
    }

    internal static string Peildatum(string url, DateTime datum) =>
        System.Text.RegularExpressions.Regex.Replace(url, @"\{peildatum:([A-Za-z]+)\}",
            m => datum.ToString(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>
/// België: BeST-Address van FOD BOSA, per gewest een OpenAddress-CSV. Straat- en plaatsnaam in de taal van het
/// gewest (Vlaanderen Nederlands, Wallonië Frans of Duits, Brussel Frans), de andere taal als alternatief.
/// </summary>
public sealed class BelgieBron : ILandBron
{
    public string Lezer => "be-openaddress";

    public IEnumerable<LandAdres> Lees(IReadOnlyList<string> paden, Action<string> log)
    {
        foreach (var pad in paden)
        {
            using var zip = ZipFile.OpenRead(pad);
            foreach (var e in zip.Entries.Where(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)))
            {
                using var lezer = new StreamReader(e.Open(), Encoding.UTF8);
                foreach (var a in LeesCsv(lezer)) yield return a;
            }
        }
    }

    internal static IEnumerable<LandAdres> LeesCsv(TextReader lezer)
    {
        using var rijen = Csv.Lees(lezer, ',').GetEnumerator();
        if (!rijen.MoveNext()) yield break;
        var k = Csv.Kop(rijen.Current);
        int lat = Csv.Kolom(k, "EPSG:4326_lat"), lon = Csv.Kolom(k, "EPSG:4326_lon"), bus = Csv.Kolom(k, "box_number"),
            nr = Csv.Kolom(k, "house_number"), gemDe = Csv.Kolom(k, "municipality_name_de"), gemFr = Csv.Kolom(k, "municipality_name_fr"),
            gemNl = Csv.Kolom(k, "municipality_name_nl"), pc = Csv.Kolom(k, "postcode"), postFr = Csv.Kolom(k, "postname_fr"),
            postNl = Csv.Kolom(k, "postname_nl"), strDe = Csv.Kolom(k, "streetname_de"), strFr = Csv.Kolom(k, "streetname_fr"),
            strNl = Csv.Kolom(k, "streetname_nl"), gewest = Csv.Kolom(k, "region_code"), status = Csv.Kolom(k, "status");
        while (rijen.MoveNext())
        {
            var r = rijen.Current;
            if (!string.Equals(Csv.Veld(r, status), "current", StringComparison.OrdinalIgnoreCase)) continue;
            if (HuisnummerTekst.Splits(Csv.Veld(r, nr)) is not { } nummer) continue;
            var g = Csv.Veld(r, gewest);
            // Volgorde van de talen per gewest; Duitstalige gemeenten in Wallonië hebben een Duitse straatnaam.
            string?[] Talen(int nl, int fr, int de) => g switch
            {
                "BE-VLG" => [Csv.Leeg(Csv.Veld(r, nl)), Csv.Leeg(Csv.Veld(r, fr)), Csv.Leeg(Csv.Veld(r, de))],
                "BE-BRU" => [Csv.Leeg(Csv.Veld(r, fr)), Csv.Leeg(Csv.Veld(r, nl)), Csv.Leeg(Csv.Veld(r, de))],
                _ => [Csv.Leeg(Csv.Veld(r, de)), Csv.Leeg(Csv.Veld(r, fr)), Csv.Leeg(Csv.Veld(r, nl))],
            };
            var straten = Talen(strNl, strFr, strDe).OfType<string>().Distinct().ToList();
            var gemeenten = Talen(gemNl, gemFr, gemDe).OfType<string>().Distinct().ToList();
            var postnamen = Talen(postNl, postFr, postFr).OfType<string>().Distinct().ToList();
            var postcode = Csv.Veld(r, pc);
            if (straten.Count == 0 || gemeenten.Count == 0 || postcode.Length != 4) continue;
            var plaats = postnamen.FirstOrDefault() ?? gemeenten[0];
            var busnr = Csv.Leeg(Csv.Veld(r, bus));
            yield return new LandAdres
            {
                Postcode = postcode,
                Straat = straten[0],
                StraatAlt = straten.Count > 1 ? straten[1] : null,
                Huisnummer = nummer.Nummer,
                Toevoeging = HuisnummerTekst.Samen(nummer.Achter, busnr is null ? null : "bus " + busnr),
                NummerTekst = HuisnummerTekst.Samen(Csv.Veld(r, nr), busnr is null ? null : (g == "BE-VLG" ? "bus " : "bte ") + busnr),
                Plaats = plaats,
                PlaatsAlt = postnamen.Count > 1 ? postnamen[1] : !string.Equals(gemeenten[0], plaats, StringComparison.OrdinalIgnoreCase) ? gemeenten[0] : null,
                Gemeente = gemeenten[0],
                Regio = g switch { "BE-VLG" => "Vlaanderen", "BE-BRU" => "Brussel / Bruxelles", "BE-WAL" => "Wallonie", _ => null },
                Lat = Csv.Getal(Csv.Veld(r, lat)),
                Lon = Csv.Getal(Csv.Veld(r, lon)),
            };
        }
    }
}

/// <summary>Frankrijk: Base Adresse Nationale, één CSV (gzip) voor heel Frankrijk, met de departementen als regio.</summary>
public sealed class FrankrijkBron : ILandBron
{
    public string Lezer => "fr-ban";

    public IEnumerable<LandAdres> Lees(IReadOnlyList<string> paden, Action<string> log)
    {
        using var lezer = new StreamReader(new GZipStream(File.OpenRead(paden[0]), CompressionMode.Decompress), Encoding.UTF8, false, 1 << 20);
        foreach (var a in LeesCsv(lezer)) yield return a;
    }

    internal static IEnumerable<LandAdres> LeesCsv(TextReader lezer)
    {
        using var rijen = Csv.Lees(lezer, ';').GetEnumerator();
        if (!rijen.MoveNext()) yield break;
        var k = Csv.Kop(rijen.Current);
        int nr = Csv.Kolom(k, "numero"), rep = Csv.Kolom(k, "rep"), voie = Csv.Kolom(k, "nom_voie"), pc = Csv.Kolom(k, "code_postal"),
            insee = Csv.Kolom(k, "code_insee"), gem = Csv.Kolom(k, "nom_commune"), oud = Csv.Kolom(k, "nom_ancienne_commune"),
            lon = Csv.Kolom(k, "lon"), lat = Csv.Kolom(k, "lat");
        while (rijen.MoveNext())
        {
            var r = rijen.Current;
            if (!int.TryParse(Csv.Veld(r, nr), out var nummer) || nummer is < 1 or > 99_998) continue;   // 99999 = lieu-dit zonder nummer
            var straat = Csv.Veld(r, voie);
            var postcode = Csv.Veld(r, pc);
            var gemeente = Csv.Veld(r, gem);
            if (straat.Length == 0 || postcode.Length != 5 || gemeente.Length == 0) continue;
            var herhaling = Csv.Veld(r, rep);
            var oudeGemeente = Csv.Leeg(Csv.Veld(r, oud));
            yield return new LandAdres
            {
                Postcode = postcode,
                Straat = straat,
                Huisnummer = nummer,
                Toevoeging = herhaling,
                NummerTekst = HuisnummerTekst.Samen(nummer.ToString(), herhaling),
                Plaats = gemeente,
                PlaatsAlt = oudeGemeente is not null && !string.Equals(oudeGemeente, gemeente, StringComparison.OrdinalIgnoreCase) ? oudeGemeente : null,
                Gemeente = gemeente,
                Regio = Departementen.Naam(Csv.Veld(r, insee)),
                Lat = Csv.Getal(Csv.Veld(r, lat)),
                Lon = Csv.Getal(Csv.Veld(r, lon)),
            };
        }
    }
}

/// <summary>Luxemburg: BD-Adresses (ACT) via data.public.lu.</summary>
public sealed class LuxemburgBron : ILandBron
{
    public string Lezer => "lu-bdadresses";

    public IEnumerable<LandAdres> Lees(IReadOnlyList<string> paden, Action<string> log)
    {
        using var lezer = new StreamReader(paden[0], Encoding.UTF8);
        foreach (var a in LeesCsv(lezer)) yield return a;
    }

    internal static IEnumerable<LandAdres> LeesCsv(TextReader lezer)
    {
        using var rijen = Csv.Lees(lezer, ';').GetEnumerator();
        if (!rijen.MoveNext()) yield break;
        var k = Csv.Kop(rijen.Current);
        int rue = Csv.Kolom(k, "rue"), nr = Csv.Kolom(k, "numero"), loc = Csv.Kolom(k, "localite"), pc = Csv.Kolom(k, "code_postal"),
            lat = Csv.Kolom(k, "lat_wgs84"), lon = Csv.Kolom(k, "lon_wgs84"), gem = Csv.Kolom(k, "commune");
        while (rijen.MoveNext())
        {
            var r = rijen.Current;
            if (HuisnummerTekst.Splits(Csv.Veld(r, nr)) is not { } nummer) continue;
            var straat = Csv.Veld(r, rue);
            var plaats = Csv.Veld(r, loc);
            var postcode = Csv.Veld(r, pc);
            if (straat.Length == 0 || plaats.Length == 0 || postcode.Length != 4) continue;
            var gemeente = Csv.Leeg(Csv.Veld(r, gem));
            yield return new LandAdres
            {
                Postcode = postcode, Straat = straat, Huisnummer = nummer.Nummer, Toevoeging = nummer.Achter,
                NummerTekst = Csv.Veld(r, nr), Plaats = plaats, Gemeente = gemeente,
                PlaatsAlt = gemeente is not null && !string.Equals(gemeente, plaats, StringComparison.OrdinalIgnoreCase) ? gemeente : null,
                Lat = Csv.Getal(Csv.Veld(r, lat)), Lon = Csv.Getal(Csv.Veld(r, lon)),
            };
        }
    }
}

/// <summary>
/// Oostenrijk: BEV-adresregister (relationale tabellen, CSV in Windows-1252). Straat en bestelplaats uit STRASSE,
/// ortschaft uit ORTSCHAFT, gemeente uit GEMEINDE; de deelstaat volgt uit het eerste cijfer van de gemeentecode.
/// Coördinaten staan in Gauß-Krüger (MGI) en worden niet overgenomen.
/// </summary>
public sealed class OostenrijkBron : ILandBron
{
    public string Lezer => "at-bev";

    private static readonly string[] Deelstaten =
        ["", "Burgenland", "Kärnten", "Niederösterreich", "Oberösterreich", "Salzburg", "Steiermark", "Tirol", "Vorarlberg", "Wien"];

    public IEnumerable<LandAdres> Lees(IReadOnlyList<string> paden, Action<string> log)
    {
        using var zip = ZipFile.OpenRead(paden[0]);
        TextReader Open(string naam) => new StreamReader(
            (zip.Entries.FirstOrDefault(e => e.Name.Equals(naam, StringComparison.OrdinalIgnoreCase))
             ?? throw new InvalidDataException($"{naam} ontbreekt in het BEV-bestand.")).Open(), Csv.Codering(1252));
        using var gemeinde = Open("GEMEINDE.csv");
        using var ortschaft = Open("ORTSCHAFT.csv");
        using var strasse = Open("STRASSE.csv");
        using var adresse = Open("ADRESSE.csv");
        foreach (var a in LeesTabellen(gemeinde, ortschaft, strasse, adresse)) yield return a;
    }

    internal static IEnumerable<LandAdres> LeesTabellen(TextReader gemeinde, TextReader ortschaft, TextReader strasse, TextReader adresse)
    {
        var gemeenten = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (r, k) in MetKop(gemeinde)) gemeenten[Csv.Veld(r, k["GKZ"])] = Csv.Veld(r, k["GEMEINDENAME"]);
        var orte = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (r, k) in MetKop(ortschaft)) orte[Csv.Veld(r, k["GKZ"]) + "|" + Csv.Veld(r, k["OKZ"])] = Csv.Veld(r, k["ORTSNAME"]);
        var straten = new Dictionary<string, (string Naam, string? Zustellort)>(StringComparer.Ordinal);
        foreach (var (r, k) in MetKop(strasse))
            straten[Csv.Veld(r, k["SKZ"])] = (Csv.Veld(r, k["STRASSENNAME"]), Csv.Leeg(Csv.Veld(r, k["ZUSTELLORT"])));

        foreach (var (r, k) in MetKop(adresse))
        {
            var tekst = Csv.Veld(r, k["HNR_ADR_ZUSAMMEN"]);
            if (HuisnummerTekst.Splits(tekst) is not { } nummer) continue;
            var gkz = Csv.Veld(r, k["GKZ"]);
            var ort = orte.GetValueOrDefault(gkz + "|" + Csv.Veld(r, k["OKZ"]));
            var straat = straten.TryGetValue(Csv.Veld(r, k["SKZ"]), out var s) ? s : default;
            var straatnaam = Csv.Leeg(straat.Naam ?? "") ?? Csv.Leeg(Csv.Veld(r, k["HOFNAME"])) ?? ort;
            var plaats = straat.Zustellort ?? ort ?? gemeenten.GetValueOrDefault(gkz);
            var postcode = Csv.Veld(r, k["PLZ"]);
            if (straatnaam is null || plaats is null || postcode.Length != 4) continue;
            yield return new LandAdres
            {
                Postcode = postcode, Straat = straatnaam, Huisnummer = nummer.Nummer, Toevoeging = nummer.Achter, NummerTekst = tekst,
                Plaats = plaats,
                PlaatsAlt = ort is not null && !string.Equals(ort, plaats, StringComparison.OrdinalIgnoreCase) ? ort : null,
                Gemeente = gemeenten.GetValueOrDefault(gkz),
                Regio = gkz.Length == 5 && gkz[0] is >= '1' and <= '9' ? Deelstaten[gkz[0] - '0'] : null,
            };
        }
    }

    private static IEnumerable<(string[] Rij, Dictionary<string, int> Kop)> MetKop(TextReader lezer)
    {
        Dictionary<string, int>? kop = null;
        foreach (var rij in Csv.Lees(lezer, ';'))
        {
            if (kop is null) { kop = Csv.Kop(rij); continue; }
            yield return (rij, kop);
        }
    }
}

/// <summary>
/// Tsjechië: RÚIAN (ČÚZK), alle adresní místa als CSV per gemeente in één zip (Windows-1250). Een adres heeft een číslo popisné (of evidenční) en vaak een
/// číslo orientační; zoeken kan op allebei. Coördinaten (S-JTSK) worden niet overgenomen.
/// </summary>
public sealed class TsjechieBron : ILandBron
{
    public string Lezer => "cz-ruian";

    public IEnumerable<LandAdres> Lees(IReadOnlyList<string> paden, Action<string> log)
    {
        using var zip = ZipFile.OpenRead(paden[0]);
        foreach (var e in zip.Entries.Where(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)))
        {
            using var lezer = new StreamReader(e.Open(), Csv.Codering(1250));
            foreach (var a in LeesCsv(lezer)) yield return a;
        }
    }

    internal static IEnumerable<LandAdres> LeesCsv(TextReader lezer)
    {
        using var rijen = Csv.Lees(lezer, ';').GetEnumerator();
        if (!rijen.MoveNext()) yield break;
        var k = Csv.Kop(rijen.Current);
        int obec = Csv.Kolom(k, "Název obce"), cast = Csv.Kolom(k, "Název části obce"), ulice = Csv.Kolom(k, "Název ulice"),
            typ = Csv.Kolom(k, "Typ SO"), domovni = Csv.Kolom(k, "Číslo domovní"), orient = Csv.Kolom(k, "Číslo orientační"),
            znak = Csv.Kolom(k, "Znak čísla orientačního"), psc = Csv.Kolom(k, "PSČ");
        while (rijen.MoveNext())
        {
            var r = rijen.Current;
            if (!int.TryParse(Csv.Veld(r, domovni), out var cp) || cp < 1) continue;
            var gemeente = Csv.Veld(r, obec);
            var deel = Csv.Leeg(Csv.Veld(r, cast));
            var straat = Csv.Leeg(Csv.Veld(r, ulice)) ?? deel ?? gemeente;
            var postcode = Csv.Veld(r, psc);
            if (gemeente.Length == 0 || postcode.Length != 5) continue;
            var evidencni = Csv.Veld(r, typ).Contains("ev", StringComparison.OrdinalIgnoreCase);
            var heeftCo = int.TryParse(Csv.Veld(r, orient), out var co) && co > 0;
            var letter = Csv.Veld(r, znak);
            yield return new LandAdres
            {
                Postcode = postcode,
                Straat = straat,
                Huisnummer = heeftCo ? co : cp,
                Toevoeging = heeftCo ? letter : "",
                Nummer2 = heeftCo ? cp : null,
                NummerTekst = heeftCo ? $"{cp}/{co}{letter}" : evidencni ? $"č.ev. {cp}" : cp.ToString(),
                Plaats = gemeente,
                PlaatsAlt = deel is not null && !string.Equals(deel, gemeente, StringComparison.OrdinalIgnoreCase) ? deel : null,
                Gemeente = gemeente,
            };
        }
    }
}

/// <summary>
/// Polen: PRG-adrespunten (GUGiK) als shapefile in een zip (Deflate64); alleen de attributen (.dbf, UTF-8) worden
/// gelezen. Zonder straat (dorpen) is de plaatsnaam de straat. Het woiwodschap volgt uit de TERYT-code van de gemeente.
/// Coördinaten (PL-1992) worden niet overgenomen.
/// </summary>
public sealed class PolenBron : ILandBron
{
    public string Lezer => "pl-prg";

    private static readonly Dictionary<string, string> Woiwodschappen = new(StringComparer.Ordinal)
    {
        ["02"] = "dolnośląskie", ["04"] = "kujawsko-pomorskie", ["06"] = "lubelskie", ["08"] = "lubuskie", ["10"] = "łódzkie",
        ["12"] = "małopolskie", ["14"] = "mazowieckie", ["16"] = "opolskie", ["18"] = "podkarpackie", ["20"] = "podlaskie",
        ["22"] = "pomorskie", ["24"] = "śląskie", ["26"] = "świętokrzyskie", ["28"] = "warmińsko-mazurskie",
        ["30"] = "wielkopolskie", ["32"] = "zachodniopomorskie",
    };

    public IEnumerable<LandAdres> Lees(IReadOnlyList<string> paden, Action<string> log)
    {
        using var zip = ZipFile.OpenRead(paden[0]);
        var dbf = zip.Entries.FirstOrDefault(e => e.Name.Contains("PunktyAdresowe", StringComparison.OrdinalIgnoreCase)
                                                  && e.Name.EndsWith(".dbf", StringComparison.OrdinalIgnoreCase))
                  ?? throw new InvalidDataException("Geen PunktyAdresowe-.dbf in het PRG-bestand.");
        var cpg = zip.GetEntry(Path.ChangeExtension(dbf.FullName, ".cpg"));
        var codering = Dbf.CoderingUitCpg(cpg is null ? null : new StreamReader(cpg.Open()).ReadToEnd());
        using var stroom = dbf.Open();
        foreach (var a in LeesDbf(new Dbf(new BufferedStream(stroom, 1 << 20), codering))) yield return a;
    }

    internal static IEnumerable<LandAdres> LeesDbf(Dbf dbf)
    {
        int nr = -1, pc = -1, ulica = -1, gmina = -1, teryt = -1, plaats = -1;
        foreach (var r in dbf.Lees())
        {
            if (nr < 0)
            {
                var v = dbf.Velden.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.OrdinalIgnoreCase);
                int K(string naam) => v.TryGetValue(naam, out var i) ? i : throw new InvalidDataException($"Veld {naam} ontbreekt in het PRG-bestand.");
                (nr, pc, ulica, gmina, teryt, plaats) = (K("NUMER_PORZ"), K("KOD_POCZT"), K("NAZWA_ULC"), K("NAZWA_GMI"), K("TERYT_GMI"), K("NAZWA_MSC"));
            }
            var tekst = r[nr];
            if (HuisnummerTekst.Splits(tekst) is not { } nummer) continue;
            var postcode = r[pc];
            var miejscowosc = r[plaats];
            if (postcode.Length != 6 || miejscowosc.Length == 0) continue;
            var code = r[teryt];
            yield return new LandAdres
            {
                Postcode = postcode,
                Straat = Csv.Leeg(r[ulica]) ?? miejscowosc,
                Huisnummer = nummer.Nummer,
                Toevoeging = nummer.Achter,
                NummerTekst = tekst,
                Plaats = miejscowosc,
                Gemeente = Csv.Leeg(r[gmina]),
                Regio = code.Length >= 2 ? Woiwodschappen.GetValueOrDefault(code[..2]) : null,
            };
        }
    }
}
