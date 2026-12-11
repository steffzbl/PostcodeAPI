using System.Text;
using System.Text.RegularExpressions;

namespace PostcodeKern;

/// <summary>
/// Normalisatie van invoer en de adressleutel.
///   postcode = zonder spatie, hoofdletters                                (2513AA)
///   sleutel  = huisnummer (5 cijfers) | huisletter | toevoeging, hoofdletters   (00001|A|)
/// Eén adres per (postcode, sleutel): hetzelfde adres met alleen een ander hoofdletter- of scheidingsteken valt samen.
/// </summary>
public static partial class Sleutels
{
    public const int MaxHuisnummer = 99999;

    [GeneratedRegex("^[1-9][0-9]{3}[A-Z]{2}$")]
    private static partial Regex PostcodePatroon();

    [GeneratedRegex("^[0-9]{1,5}$")]
    private static partial Regex HuisnummerPatroon();

    [GeneratedRegex("^[A-Za-z0-9 .-]{0,10}$")]
    private static partial Regex ToevoegingPatroon();

    /// <summary>"2513 aa" → "2513AA"; null als het geen geldige Nederlandse postcode is.</summary>
    public static string? Postcode(string? invoer)
    {
        if (invoer is null) return null;
        var pc = invoer.Replace(" ", "").Trim().ToUpperInvariant();
        return PostcodePatroon().IsMatch(pc) ? pc : null;
    }

    /// <summary>"12" → 12; null als het geen huisnummer van 1 t/m 99999 is.</summary>
    public static int? Huisnummer(string? invoer)
    {
        var s = invoer?.Trim();
        if (s is null || !HuisnummerPatroon().IsMatch(s)) return null;
        var nr = int.Parse(s);
        return nr is >= 1 and <= MaxHuisnummer ? nr : null;
    }

    /// <summary>Toevoeging zoals de gebruiker die typt ("a", "A-1", "bis") is geldig als die alleen letters, cijfers, spatie, punt of streepje bevat.</summary>
    public static bool IsGeldigeToevoeging(string? invoer) => invoer is null || ToevoegingPatroon().IsMatch(invoer.Trim());

    /// <summary>Vergelijkingsvorm van huisletter + toevoeging: alleen letters en cijfers, hoofdletters. "a-1" en "A 1" → "A1".</summary>
    public static string Vergelijk(string? huisletterEnToevoeging)
    {
        if (string.IsNullOrEmpty(huisletterEnToevoeging)) return "";
        var sb = new StringBuilder(huisletterEnToevoeging.Length);
        foreach (var c in huisletterEnToevoeging)
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
        return sb.ToString();
    }

    public static string Vergelijk(string? huisletter, string? toevoeging) => Vergelijk(huisletter) + Vergelijk(toevoeging);

    /// <summary>De weergave van huisletter + toevoeging in het veld houseNumberAddition: "A", "1", "A 1" of "".</summary>
    public static string Toevoeging(string? huisletter, string? toevoeging)
    {
        var l = huisletter?.Trim() ?? "";
        var t = toevoeging?.Trim() ?? "";
        return l.Length > 0 && t.Length > 0 ? $"{l} {t}" : l + t;
    }

    /// <summary>Unieke sleutel van een adres binnen een postcode.</summary>
    public static string RowKey(int huisnummer, string? huisletter, string? toevoeging) =>
        $"{huisnummer:D5}|{Vergelijk(huisletter)}|{Vergelijk(toevoeging)}";

    /// <summary>Bereik van sleutels voor alle adressen met dit huisnummer (ondergrens inclusief, bovengrens exclusief).</summary>
    public static (string Van, string Tot) Bereik(int huisnummer) => ($"{huisnummer:D5}|", $"{huisnummer:D5}}}");
}
