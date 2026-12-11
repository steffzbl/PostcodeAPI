namespace PostcodeKern;

/// <summary>
/// Automatisch bijwerken van een database: wekelijks, maandelijks, per kwartaal of jaarlijks op een vast moment.
///   week      Dag = 1 (maandag) … 7 (zondag)
///   maand     Dag = dag van de maand (1–28, zodat elke maand hem heeft)
///   kwartaal  Dag van de maand in januari, april, juli en oktober
///   jaar      Dag van de maand in Maand (1–12)
/// Het tijdstip (Uur) is lokale tijd (TZ, standaard Europe/Amsterdam). Bijwerken laadt alleen als de bron nieuwer is.
/// </summary>
public sealed record Planning
{
    public const string Uit = "uit", Week = "week", Maand = "maand", Kwartaal = "kwartaal", Jaar = "jaar";
    public static readonly IReadOnlyList<string> Frequenties = [Uit, Week, Maand, Kwartaal, Jaar];

    public string Frequentie { get; init; } = Uit;
    public int Dag { get; init; } = 1;
    public int MaandVanJaar { get; init; } = 1;
    public int Uur { get; init; } = 3;

    /// <summary>Waarom deze planning niet kan, of null als hij goed is.</summary>
    public string? Probleem()
    {
        if (!Frequenties.Contains(Frequentie)) return "frequentie";
        if (Uur is < 0 or > 23) return "uur";
        if (Frequentie == Week && Dag is < 1 or > 7) return "dag";
        if (Frequentie is Maand or Kwartaal or Jaar && Dag is < 1 or > 28) return "dag";
        if (Frequentie == Jaar && MaandVanJaar is < 1 or > 12) return "maand";
        return null;
    }

    /// <summary>Het eerstvolgende moment na <paramref name="na"/>, of null als de planning uit staat.</summary>
    public DateTimeOffset? Volgende(DateTimeOffset na, TimeZoneInfo zone)
    {
        if (Frequentie == Uit || Probleem() is not null) return null;
        var lokaal = TimeZoneInfo.ConvertTime(na, zone).DateTime;
        var dag = lokaal.Date;
        // Hooguit iets meer dan een jaar vooruit kijken
        for (var i = 0; i <= 400; i++, dag = dag.AddDays(1))
        {
            if (!Past(dag)) continue;
            var moment = dag.AddHours(Uur);
            if (zone.IsInvalidTime(moment)) moment = moment.AddHours(1);            // zomertijd: dat uur bestaat niet
            var offset = zone.GetUtcOffset(moment);
            var kandidaat = new DateTimeOffset(DateTime.SpecifyKind(moment, DateTimeKind.Unspecified), offset);
            if (kandidaat > na) return kandidaat;
        }
        return null;
    }

    private bool Past(DateTime dag) => Frequentie switch
    {
        Week => ((int)dag.DayOfWeek + 6) % 7 + 1 == Dag,
        Maand => dag.Day == Dag,
        Kwartaal => dag.Day == Dag && dag.Month is 1 or 4 or 7 or 10,
        Jaar => dag.Day == Dag && dag.Month == MaandVanJaar,
        _ => false,
    };

    /// <summary>Tijdzone uit TZ (standaard Europe/Amsterdam); onbekend → UTC.</summary>
    public static TimeZoneInfo Zone()
    {
        var naam = Environment.GetEnvironmentVariable("TZ") is { Length: > 0 } tz ? tz : "Europe/Amsterdam";
        try { return TimeZoneInfo.FindSystemTimeZoneById(naam); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time"); }
            catch (Exception ex2) when (ex2 is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
        }
    }
}
