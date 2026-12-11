using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace PostcodeApi;

/// <summary>
/// API-sleutels, sessietokens, instelcodes en wachtwoorden. Alleen de ingebouwde cryptografie van .NET.
///   - API-sleutel: "pc_" + 32 willekeurige bytes (base64url). Opgeslagen als SHA-256 (de sleutel zelf is lang en
///     willekeurig, dus een trage hash is niet nodig); hij is alleen bij het aanmaken één keer te zien.
///   - Wachtwoord: PBKDF2-SHA256 met 600.000 iteraties en een eigen zout per wachtwoord.
/// </summary>
public static class Geheimen
{
    public const string SleutelVoorvoegsel = "pc_";
    private const int Iteraties = 600_000;
    private const string CodeAlfabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // zonder 0/O en 1/I

    public static string NieuweApiSleutel() => SleutelVoorvoegsel + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string NieuwToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Eenmalige code om de eerste beheerder aan te maken, bijv. "K7QX-M2PA-…" (16 tekens, 80 bits).</summary>
    public static string NieuweInstelcode() =>
        string.Join('-', RandomNumberGenerator.GetString(CodeAlfabet, 16).Chunk(4).Select(c => new string(c)));

    public static string NormaliseerCode(string? code) =>
        new((code ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static bool LijktOpApiSleutel(string? sleutel) =>
        sleutel is { Length: > 20 and < 100 } && sleutel.StartsWith(SleutelVoorvoegsel, StringComparison.Ordinal);

    /// <summary>Het zichtbare begin van een sleutel, om hem in de lijst te herkennen.</summary>
    public static string Voorvoegsel(string sleutel) => sleutel[..Math.Min(10, sleutel.Length)];

    public static string Hash(string waarde) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(waarde)));

    public static bool GelijkeTekst(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public static string HashWachtwoord(string wachtwoord)
    {
        var zout = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(wachtwoord, zout, Iteraties, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iteraties}${Convert.ToBase64String(zout)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>
    /// Controleert een wachtwoord. Zonder opgeslagen hash (onbekende gebruiker) wordt toch een even dure berekening
    /// gedaan, zodat de reactietijd niet verraadt of een naam bestaat.
    /// </summary>
    public static bool ControleerWachtwoord(string wachtwoord, string? opgeslagen)
    {
        var delen = (opgeslagen ?? NepHash).Split('$');
        if (delen.Length != 4 || delen[0] != "pbkdf2-sha256" || !int.TryParse(delen[1], out var n) || n < 100_000) return false;
        byte[] zout, verwacht;
        try
        {
            zout = Convert.FromBase64String(delen[2]);
            verwacht = Convert.FromBase64String(delen[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        var echt = Rfc2898DeriveBytes.Pbkdf2(wachtwoord, zout, n, HashAlgorithmName.SHA256, verwacht.Length);
        return CryptographicOperations.FixedTimeEquals(echt, verwacht) && opgeslagen is not null;
    }

    private static readonly string NepHash = HashWachtwoord(NieuwToken());

    public static string? WachtwoordProbleem(string? wachtwoord) =>
        string.IsNullOrEmpty(wachtwoord) || wachtwoord.Length < 12 ? "Het wachtwoord moet minstens 12 tekens hebben."
        : wachtwoord.Length > 200 ? "Het wachtwoord mag hooguit 200 tekens hebben."
        : wachtwoord.Distinct().Count() < 5 ? "Het wachtwoord is te eenvoudig."
        : null;

    public static bool GeldigeGebruikersnaam(string? naam) =>
        naam is { Length: >= 2 and <= 64 } && naam.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@');

    private static readonly char[] Scheiders = [',', ';', ' ', '\n', '\r', '\t'];

    private static IEnumerable<string> IpDelen(string lijst) =>
        lijst.Split(Scheiders, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Strikter dan IPAddress.TryParse, dat ook "192.168.4" (= 192.168.0.4) en "3232236548" goedkeurt: IPv4 alleen met
    /// vier delen, IPv6 alleen met dubbele punten.
    /// </summary>
    private static bool StrikteIp(string tekst, out IPAddress ip)
    {
        ip = IPAddress.None;
        var adres = tekst.Split('/')[0];
        var goedeVorm = adres.Contains(':') || (adres.Count(c => c == '.') == 3 && adres.All(c => char.IsAsciiDigit(c) || c == '.'));
        if (!goedeVorm || !IPAddress.TryParse(adres, out var gevonden)) return false;
        ip = gevonden;
        return true;
    }

    private static bool StriktNetwerk(string tekst, out IPNetwork net)
    {
        net = default;
        return StrikteIp(tekst, out _) && IPNetwork.TryParse(tekst, out net);
    }

    /// <summary>Komma-gescheiden IP-adressen of CIDR-blokken (192.168.4.0/24); leeg = vanaf elk adres.</summary>
    public static bool IpToegestaan(IPAddress? ip, string? lijst)
    {
        if (string.IsNullOrWhiteSpace(lijst)) return true;
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        foreach (var deel in IpDelen(lijst))
        {
            if (deel.Contains('/'))
            {
                if (StriktNetwerk(deel, out var net) && net.Contains(ip)) return true;
            }
            else if (StrikteIp(deel, out var los) && (los.IsIPv4MappedToIPv6 ? los.MapToIPv4() : los).Equals(ip))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Foutmelding voor een ongeldige IP-lijst, of null. Geeft ook de genormaliseerde lijst terug.</summary>
    public static string? IpLijstProbleem(string? lijst, out string? schoon)
    {
        schoon = null;
        if (string.IsNullOrWhiteSpace(lijst)) return null;
        var delen = IpDelen(lijst).ToList();
        if (delen.Count > 50) return "Hooguit 50 adressen of blokken.";
        var netjes = new List<string>();
        foreach (var deel in delen)
        {
            // Een blok wordt opgeslagen zoals het werkelijk geldt: 192.168.4.5/24 → 192.168.4.0/24.
            if (deel.Contains('/') ? StriktNetwerk(deel, out var net) && Voeg(net.ToString())
                                   : StrikteIp(deel, out var ip) && Voeg(ip.ToString()))
                continue;
            return $"Ongeldig adres of blok: {deel} (gebruik bijv. 192.168.4.20 of 192.168.4.0/24).";
        }
        schoon = string.Join(", ", netjes.Distinct());
        return null;

        bool Voeg(string s) { netjes.Add(s); return true; }
    }
}
