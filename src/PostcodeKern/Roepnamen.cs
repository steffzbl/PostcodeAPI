namespace PostcodeKern;

/// <summary>
/// Plaats- en provincienamen in het Nederlands, met een eventuele alternatieve naam als tweede.
///
///   - Friese plaatsen die in de BAG alleen hun Friese naam hebben: de Nederlandse naam is de plaatsnaam,
///     de Friese (officiële BAG-)naam het alternatief. Burgum → city Bergum, cityAlternative Burgum.
///   - Een paar steden waarvan de officiële naam weinig gebruikt wordt: 's-Gravenhage blijft de plaatsnaam,
///     Den Haag is het alternatief (zelfde voor 's-Hertogenbosch / Den Bosch).
///   - BAG-namen met een achtervoegsel om gelijknamige plaatsen te onderscheiden: Bergen (NH) blijft de
///     plaatsnaam, Bergen is het alternatief.
///   - Provincie: Fryslân → province Friesland, provinceAlternative Fryslân.
///
/// Een officiële lijst bestaat niet; dit is een eigen lijst. Zonder vermelding is er geen alternatief (null).
/// </summary>
public static class Roepnamen
{
    /// <summary>BAG-naam → Nederlandse plaatsnaam (de BAG-naam wordt het alternatief).</summary>
    private static readonly Dictionary<string, string> Nederlands = new(StringComparer.Ordinal)
    {
        // Friese BAG-naam → Nederlandse naam
        // (101 woonplaatsen, stand december 2026; bron: Wikidata-aliassen, met de hand nagelopen).
        // Plaatsen waar de BAG al de Nederlandse naam gebruikt (Joure, Sneek, Lemmer) staan er niet in.
        // Dantumadiel
        ["Broeksterwâld"] = "Broeksterwoude",
        ["Damwâld"] = "Damwoude",
        ["De Falom"] = "De Valom",
        ["De Westereen"] = "Zwaagwesteinde",
        ["Driezum"] = "Driesum",
        ["Feanwâlden"] = "Veenwouden",
        ["Readtsjerk"] = "Roodkerk",
        ["Rinsumageast"] = "Rinsumageest",
        ["Sibrandahûs"] = "Sijbrandahuis",
        ["Wâlterswâld"] = "Wouterswoude",
        // Heerenveen
        ["Aldeboarn"] = "Oldeboorn",
        ["De Knipe"] = "De Knijpe",
        // Leeuwarden
        ["Alde Leie"] = "Oude Leije",
        ["Bears"] = "Beers",
        ["Eagum"] = "Aegum",
        ["Easterlittens"] = "Oosterlittens",
        ["Feinsum"] = "Finkum",
        ["Grou"] = "Grouw",
        ["Hilaard"] = "Hijlaard",
        ["Húns"] = "Huins",
        ["Idaerd"] = "Idaard",
        ["Jirnsum"] = "Irnsum",
        ["Jorwert"] = "Jorwerd",
        ["Koarnjum"] = "Cornjum",
        ["Leons"] = "Lions",
        ["Reduzum"] = "Roordahuizum",
        ["Warten"] = "Wartena",
        ["Wergea"] = "Warga",
        ["Wytgaard"] = "Wijtgaard",
        // Noardeast-Fryslân
        ["Aldwâld"] = "Oudwoude",
        ["Augsbuert-Lytsewâld"] = "Augsbuurt-Lutjewoude",
        ["Blije"] = "Blija",
        ["Boarnwert"] = "Bornwird",
        ["Burdaard"] = "Birdaard",
        ["De Trieme"] = "Triemen",
        ["Eanjum"] = "Anjum",
        ["Easternijtsjerk"] = "Oosternijkerk",
        ["Eastrum"] = "Oostrum",
        ["Feankleaster"] = "Veenklooster",
        ["Ferwert"] = "Ferwerd",
        ["Ginnum"] = "Genum",
        ["Hantumerútbuorren"] = "Hantumeruitburen",
        ["Hantumhuzen"] = "Hantumhuizen",
        ["Hegebeintum"] = "Hogebeintum",
        ["Ie"] = "Ee",
        ["Ingwierrum"] = "Engwierum",
        ["Jannum"] = "Janum",
        ["Kollumersweach"] = "Kollumerzwaag",
        ["Ljussens"] = "Lioessens",
        ["Mitselwier"] = "Metslawier",
        ["Moarre"] = "Morra",
        ["Nijewier"] = "Niawier",
        ["Peazens"] = "Paesens",
        ["Sweagerbosk"] = "Zwagerbosch",
        ["Westergeast"] = "Westergeest",
        ["Wetsens"] = "Wetzens",
        ["Wânswert"] = "Wanswerd",
        // Opsterland
        ["Jonkerslân"] = "Jonkersland",
        // Súdwest-Fryslân
        ["Boazum"] = "Bozum",
        ["Dearsum"] = "Deersum",
        ["Easterein"] = "Oosterend",
        ["Easterwierrum"] = "Oosterwierum",
        ["Hinnaard"] = "Hennaard",
        ["Iens"] = "Edens",
        ["It Heidenskip"] = "Heidenschap",
        ["Kûbaard"] = "Kubaard",
        ["Lytsewierrum"] = "Lutkewierum",
        ["Raerd"] = "Rauwerd",
        ["Reahûs"] = "Roodhuis",
        ["Sibrandabuorren"] = "Sijbrandaburen",
        ["Tersoal"] = "Terzool",
        ["Tirns"] = "Turns",
        ["Wiuwert"] = "Wieuwerd",
        // Tytsjerksteradiel
        ["Aldtsjerk"] = "Oudkerk",
        ["Burgum"] = "Bergum",
        ["Earnewâld"] = "Eernewoude",
        ["Eastermar"] = "Oostermeer",
        ["Garyp"] = "Garijp",
        ["Gytsjerk"] = "Giekerk",
        ["Hurdegaryp"] = "Hardegarijp",
        ["Jistrum"] = "Eestrum",
        ["Mûnein"] = "Molenend",
        ["Noardburgum"] = "Noordbergum",
        ["Oentsjerk"] = "Oenkerk",
        ["Ryptsjerk"] = "Rijperkerk",
        ["Sumar"] = "Suameer",
        ["Suwâld"] = "Suawoude",
        ["Tytsjerk"] = "Tietjerk",
        ["Wyns"] = "Wijns",
        // Waadhoeke
        ["Baaium"] = "Baijum",
        ["Berltsum"] = "Berlikum",
        ["Bitgum"] = "Beetgum",
        ["Bitgummole"] = "Beetgumermolen",
        ["Boksum"] = "Boxum",
        ["Dronryp"] = "Dronrijp",
        ["Firdgum"] = "Furdgum",
        ["Ingelum"] = "Engelum",
        ["Marsum"] = "Marssum",
        ["Menaam"] = "Menaldum",
        ["Skingen"] = "Schingen",
        ["Wjelsryp"] = "Welsrijp",
    };

    /// <summary>Plaatsnaam → alternatieve naam (roepnaam of naam zonder achtervoegsel).</summary>
    private static readonly Dictionary<string, string> Alternatief = new(StringComparer.Ordinal)
    {
        // Officiële naam, gangbare naam als alternatief
        ["'s-Gravenhage"] = "Den Haag",
        ["'s-Hertogenbosch"] = "Den Bosch",

        // BAG-namen met een achtervoegsel (stand november 2026: alle 16; de lader waarschuwt bij nieuwe)
        ["Afferden L"] = "Afferden",
        ["Beers NB"] = "Beers",
        ["Bergen (NH)"] = "Bergen",
        ["Bergen L"] = "Bergen",
        ["Beuningen Gld"] = "Beuningen",
        ["Driehuis NH"] = "Driehuis",
        ["Haren Gn"] = "Haren",
        ["Hengelo (Gld)"] = "Hengelo",
        ["Katwijk NB"] = "Katwijk",
        ["Loo Gld"] = "Loo",
        ["Noordeinde Gld"] = "Noordeinde",
        ["Oosterwolde Gld"] = "Oosterwolde",
        ["Rijswijk (GLD)"] = "Rijswijk",
        ["Rijswijk (NB)"] = "Rijswijk",
        ["Vianen NB"] = "Vianen",
        ["Well L"] = "Well",
    };

    /// <summary>Plaatsnaam in het Nederlands en de alternatieve naam (null als die er niet is).</summary>
    public static (string Naam, string? Alternatief) Plaats(string woonplaats)
    {
        if (Nederlands.TryGetValue(woonplaats, out var nl)) return (nl, woonplaats);
        return (woonplaats, Alternatief.TryGetValue(woonplaats, out var alt) ? alt : null);
    }

    private static readonly System.Text.RegularExpressions.Regex Achtervoegsel =
        new(@"(\s\([A-Za-z]{1,3}\)|\s(NH|ZH|NB|L|Gld|GLD|Gn|Ov|Fr|Dr|U|Z|Fl))$");

    /// <summary>Woonplaatsnaam met een provincie-achtervoegsel die (nog) niet in de lijst staat: lijst bijwerken.</summary>
    public static bool OntbreektInLijst(string woonplaats) =>
        Achtervoegsel.IsMatch(woonplaats) && !Alternatief.ContainsKey(woonplaats);

    /// <summary>
    /// Provincienaam in het Nederlands en de alternatieve naam. PDOK geeft de officiële naam Fryslân; de
    /// meeste systemen (bijv. Postcode.nl) gebruiken Friesland. De andere elf zijn Nederlands.
    /// </summary>
    public static (string? Naam, string? Alternatief) Provincie(string? provincie) =>
        provincie == "Fryslân" ? ("Friesland", provincie) : (provincie, null);
}
