using System.Text;

namespace PostcodeLader.Internationaal;

/// <summary>Eenvoudige, snelle CSV-lezer: scheidingsteken naar keuze, velden tussen dubbele aanhalingstekens ("" = ").</summary>
public static class Csv
{
    static Csv() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding Codering(int codepagina) => Encoding.GetEncoding(codepagina);

    /// <summary>Alle regels als velden; de eerste regel (kop) ook. Een veld tussen aanhalingstekens mag regeleinden bevatten.</summary>
    public static IEnumerable<string[]> Lees(TextReader lezer, char scheiding)
    {
        var velden = new List<string>(32);
        var veld = new StringBuilder(64);
        string? regel;
        while ((regel = lezer.ReadLine()) is not null)
        {
            if (regel.Length == 0) continue;
            velden.Clear();
            veld.Clear();
            var i = 0;
            var tussen = false;
            while (true)
            {
                if (i >= regel.Length)
                {
                    if (tussen)
                    {
                        // Regeleinde binnen aanhalingstekens: volgende regel erbij
                        var volgende = lezer.ReadLine();
                        if (volgende is null) break;
                        veld.Append('\n');
                        regel = volgende;
                        i = 0;
                        continue;
                    }
                    break;
                }
                var c = regel[i];
                if (tussen)
                {
                    if (c == '"')
                    {
                        if (i + 1 < regel.Length && regel[i + 1] == '"') { veld.Append('"'); i += 2; continue; }
                        tussen = false;
                    }
                    else veld.Append(c);
                }
                else if (c == '"' && veld.Length == 0) tussen = true;
                else if (c == scheiding) { velden.Add(veld.ToString()); veld.Clear(); }
                else veld.Append(c);
                i++;
            }
            velden.Add(veld.ToString());
            yield return velden.ToArray();
        }
    }

    /// <summary>Kop → index per kolomnaam (hoofdletterongevoelig, zonder BOM).</summary>
    public static Dictionary<string, int> Kop(string[] kop)
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < kop.Length; i++) d.TryAdd(kop[i].Trim().TrimStart('﻿'), i);
        return d;
    }

    public static int Kolom(Dictionary<string, int> kop, string naam) =>
        kop.TryGetValue(naam, out var i) ? i : throw new InvalidDataException($"Kolom '{naam}' ontbreekt in het bronbestand.");

    public static string Veld(string[] rij, int i) => i < rij.Length ? rij[i].Trim() : "";

    public static string? Leeg(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public static double? Getal(string s) =>
        double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
}
