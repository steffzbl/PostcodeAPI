using System.Net;

namespace PostcodeApi.Tests;

public class GeheimenTests
{
    [Fact]
    public void Wachtwoord_hash_klopt_alleen_met_het_juiste_wachtwoord()
    {
        var hash = Geheimen.HashWachtwoord("correct paard batterij");
        Assert.StartsWith("pbkdf2-sha256$600000$", hash);
        Assert.True(Geheimen.ControleerWachtwoord("correct paard batterij", hash));
        Assert.False(Geheimen.ControleerWachtwoord("correct paard batterij!", hash));
        Assert.NotEqual(hash, Geheimen.HashWachtwoord("correct paard batterij"));        // eigen zout per hash
        Assert.False(Geheimen.ControleerWachtwoord("wat dan ook", null));                 // onbekende gebruiker
        Assert.False(Geheimen.ControleerWachtwoord("x", "onzin"));
        Assert.False(Geheimen.ControleerWachtwoord("x", "pbkdf2-sha256$10$AAAA$AAAA"));  // te weinig iteraties
    }

    [Fact]
    public void Api_sleutels_zijn_lang_willekeurig_en_herkenbaar()
    {
        var a = Geheimen.NieuweApiSleutel();
        var b = Geheimen.NieuweApiSleutel();
        Assert.NotEqual(a, b);
        Assert.StartsWith("pc_", a);
        Assert.Equal(46, a.Length);                                   // pc_ + 43 tekens base64url (32 bytes)
        Assert.True(Geheimen.LijktOpApiSleutel(a));
        Assert.False(Geheimen.LijktOpApiSleutel("pc_kort"));
        Assert.False(Geheimen.LijktOpApiSleutel("abc" + a[3..]));
        Assert.Equal(64, Geheimen.Hash(a).Length);
        Assert.Equal(a[..10], Geheimen.Voorvoegsel(a));
    }

    [Fact]
    public void Instelcode_heeft_vier_groepen_en_normaliseert()
    {
        var code = Geheimen.NieuweInstelcode();
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", code);
        Assert.Equal(Geheimen.NormaliseerCode(code), Geheimen.NormaliseerCode(" " + code.ToLowerInvariant().Replace("-", " ")));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("kort", false)]
    [InlineData("aaaaaaaaaaaa", false)]          // te eenvoudig
    [InlineData("lang genoeg wachtwoord", true)]
    public void Wachtwoordeisen(string? wachtwoord, bool goed) => Assert.Equal(goed, Geheimen.WachtwoordProbleem(wachtwoord) is null);

    [Theory]
    [InlineData("stefan", true)]
    [InlineData("s.niemeijer@voorbeeld.nl", true)]
    [InlineData("a", false)]
    [InlineData("met spatie", false)]
    [InlineData("<script>", false)]
    public void Gebruikersnamen(string naam, bool goed) => Assert.Equal(goed, Geheimen.GeldigeGebruikersnaam(naam));

    [Theory]
    [InlineData("192.168.4.20", null, true)]
    [InlineData("192.168.4.20", "", true)]
    [InlineData("192.168.4.20", "192.168.4.20", true)]
    [InlineData("192.168.4.20", "10.0.0.1, 192.168.4.0/24", true)]
    [InlineData("192.168.5.20", "192.168.4.0/24", false)]
    [InlineData("::ffff:192.168.4.20", "192.168.4.0/24", true)]    // IPv4 via IPv6-socket
    [InlineData("192.168.4.20", "fd00::/8", false)]
    [InlineData("fd00::5", "fd00::/8", true)]
    public void Ip_toegestaan(string ip, string? lijst, bool goed) => Assert.Equal(goed, Geheimen.IpToegestaan(IPAddress.Parse(ip), lijst));

    [Fact]
    public void Ip_lijst_wordt_gecontroleerd()
    {
        Assert.Null(Geheimen.IpLijstProbleem("192.168.4.20 ,10.0.0.0/8", out var schoon));
        Assert.Equal("192.168.4.20, 10.0.0.0/8", schoon);
        Assert.NotNull(Geheimen.IpLijstProbleem("192.168.4", out _));
        Assert.NotNull(Geheimen.IpLijstProbleem("3232236548", out _));        // getal als IP: niet toegestaan
        Assert.NotNull(Geheimen.IpLijstProbleem("300.1.1.1", out _));
        Assert.False(Geheimen.IpToegestaan(IPAddress.Parse("192.168.0.4"), "192.168.4"));
        Assert.NotNull(Geheimen.IpLijstProbleem("10.0.0.0/40", out _));
        Assert.Null(Geheimen.IpLijstProbleem("192.168.4.5/24", out schoon));   // opgeslagen zoals het geldt
        Assert.Equal("192.168.4.0/24", schoon);
    }

    [Theory]
    [InlineData("2026-12-31T23:59:49.0000000Z", "2026-11-30T23:59:49.0000000Z", true)]
    [InlineData("2026-11-30T23:59:49.0000000Z", "2026-11-30T23:59:49.0000000Z", false)]
    [InlineData("2026-11-30T23:59:49.0000000Z", null, true)]
    [InlineData("2026-11-30T23:59:49.0000000Z", "testgegevens", true)]
    public void Nieuwere_bag_stand(string pdok, string? geladen, bool nieuwer) => Assert.Equal(nieuwer, UpdateControle.Nieuwer(pdok, geladen));
}
