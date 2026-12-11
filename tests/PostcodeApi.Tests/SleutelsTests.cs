using PostcodeKern;

namespace PostcodeApi.Tests;

public class SleutelsTests
{
    [Theory]
    [InlineData("2513AA", "2513AA")]
    [InlineData("2513 aa", "2513AA")]
    [InlineData(" 2513aa ", "2513AA")]
    [InlineData("0513AA", null)]
    [InlineData("2513A", null)]
    [InlineData("25133A", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Postcode_wordt_genormaliseerd_en_gecontroleerd(string? invoer, string? verwacht) =>
        Assert.Equal(verwacht, Sleutels.Postcode(invoer));

    [Theory]
    [InlineData("1", 1)]
    [InlineData("99999", 99999)]
    [InlineData("0", null)]
    [InlineData("100000", null)]
    [InlineData("12a", null)]
    [InlineData("-1", null)]
    [InlineData(null, null)]
    public void Huisnummer_wordt_gecontroleerd(string? invoer, int? verwacht) =>
        Assert.Equal(verwacht, Sleutels.Huisnummer(invoer));

    [Theory]
    [InlineData("A", "A")]
    [InlineData("a-1", "A1")]
    [InlineData("A 1", "A1")]
    [InlineData("ws1", "WS1")]
    [InlineData(null, "")]
    public void Vergelijkvorm_negeert_hoofdletters_en_scheidingstekens(string? invoer, string verwacht) =>
        Assert.Equal(verwacht, Sleutels.Vergelijk(invoer));

    [Theory]
    [InlineData("A", null, "A")]
    [InlineData(null, "1", "1")]
    [InlineData("A", "1", "A 1")]
    [InlineData(null, null, "")]
    public void Weergave_van_huisletter_en_toevoeging(string? letter, string? toevoeging, string verwacht) =>
        Assert.Equal(verwacht, Sleutels.Toevoeging(letter, toevoeging));

    [Fact]
    public void Toevoeging_met_vreemde_tekens_is_ongeldig()
    {
        Assert.True(Sleutels.IsGeldigeToevoeging("bis"));
        Assert.True(Sleutels.IsGeldigeToevoeging(null));
        Assert.False(Sleutels.IsGeldigeToevoeging("A'; drop"));
        Assert.False(Sleutels.IsGeldigeToevoeging("12345678901"));
    }

    [Fact]
    public void Bereik_bevat_alle_varianten_van_een_huisnummer_en_niets_anders()
    {
        var (van, tot) = Sleutels.Bereik(12);
        bool Binnen(string k) => string.CompareOrdinal(k, van) >= 0 && string.CompareOrdinal(k, tot) < 0;

        Assert.True(Binnen(Sleutels.RowKey(12, null, null)));
        Assert.True(Binnen(Sleutels.RowKey(12, "A", null)));
        Assert.True(Binnen(Sleutels.RowKey(12, "Z", "9999")));
        Assert.True(Binnen(Sleutels.RowKey(12, null, "WS1")));
        Assert.False(Binnen(Sleutels.RowKey(11, "Z", "ZZZZ")));
        Assert.False(Binnen(Sleutels.RowKey(13, null, null)));
        Assert.False(Binnen(Sleutels.RowKey(120, null, null)));
        Assert.False(Binnen(Sleutels.RowKey(1, null, null)));
    }
}
