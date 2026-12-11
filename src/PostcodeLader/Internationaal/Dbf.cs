using System.Text;

namespace PostcodeLader.Internationaal;

/// <summary>
/// Leest de attributen van een shapefile (.dbf, dBASE III): vaste recordlengte, velden als tekst.
/// Werkt op een stroom die alleen vooruit hoeft (ook rechtstreeks uit een zip).
/// </summary>
public sealed class Dbf(Stream stroom, Encoding codering)
{
    public IReadOnlyList<string> Velden { get; private set; } = [];

    public IEnumerable<string[]> Lees()
    {
        var kop = new byte[32];
        stroom.ReadExactly(kop);
        var aantal = BitConverter.ToUInt32(kop, 4);
        var kopLengte = BitConverter.ToUInt16(kop, 8);
        var recordLengte = BitConverter.ToUInt16(kop, 10);

        var beschrijving = new byte[kopLengte - 32];
        stroom.ReadExactly(beschrijving);
        var velden = new List<(string Naam, int Begin, int Lengte)>();
        var begin = 1;                                              // byte 0 van een record: '*' = verwijderd
        for (var p = 0; p + 32 <= beschrijving.Length && beschrijving[p] != 0x0D; p += 32)
        {
            var naam = Encoding.ASCII.GetString(beschrijving, p, 11).TrimEnd('\0', ' ');
            var lengte = beschrijving[p + 16];
            velden.Add((naam, begin, lengte));
            begin += lengte;
        }
        Velden = velden.Select(v => v.Naam).ToList();

        var record = new byte[recordLengte];
        for (long i = 0; i < aantal; i++)
        {
            var gelezen = stroom.ReadAtLeast(record, recordLengte, throwOnEndOfStream: false);
            if (gelezen < recordLengte || record[0] == 0x1A) yield break;
            if (record[0] == (byte)'*') continue;
            var rij = new string[velden.Count];
            for (var v = 0; v < velden.Count; v++)
                rij[v] = codering.GetString(record, velden[v].Begin, velden[v].Lengte).Trim().TrimEnd('\0');
            yield return rij;
        }
    }

    /// <summary>Codering uit het .cpg-bestand ("UTF-8", "1250", "CP1250", …); standaard UTF-8.</summary>
    public static Encoding CoderingUitCpg(string? cpg)
    {
        var t = (cpg ?? "").Trim().ToUpperInvariant().Replace("CP", "").Replace("WINDOWS-", "");
        if (t.Length == 0 || t.Contains("UTF")) return new UTF8Encoding(false);
        return int.TryParse(t, out var nr) ? Csv.Codering(nr) : new UTF8Encoding(false);
    }
}
