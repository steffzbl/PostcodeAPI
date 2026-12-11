using PostcodeKern;

namespace PostcodeLader;

/// <summary>Doel van het laden: een database met per BAG-stand een eigen schema (bag_JJJJMMDDUUMM).</summary>
public interface IBagOpslag
{
    Task<Meta?> HaalMetaAsync(CancellationToken ct);
    Task ZetMetaAsync(Meta meta, CancellationToken ct);
    /// <summary>Alle aanwezige standen (schema's bag_…), ook resten van mislukte runs.</summary>
    Task<IReadOnlyList<string>> StandenAsync(CancellationToken ct);
    Task MaakStandAsync(string stand, CancellationToken ct);
    /// <summary>Schrijft alle adressen (al ontdubbeld: één per postcode + sleutel).</summary>
    Task SchrijfAdressenAsync(string stand, IEnumerable<Adres> adressen, CancellationToken ct);
    Task SchrijfPlaatsenAsync(string stand, IEnumerable<Plaats> plaatsen, CancellationToken ct);
    Task SchrijfStratenAsync(string stand, IEnumerable<Straat> straten, CancellationToken ct);
    /// <summary>Sleutels en indexen aanmaken (na het schrijven: sneller dan tijdens).</summary>
    Task IndexeerAsync(string stand, CancellationToken ct);
    Task<int> TelAsync(string stand, string postcode, int huisnummer, CancellationToken ct);
    /// <summary>Aantal adressen in een stand.</summary>
    Task<long> AantalAsync(string stand, CancellationToken ct);
    Task VerwijderStandAsync(string stand, CancellationToken ct);
}

public sealed record LaadOpties
{
    /// <summary>Last-Modified van het BAG-bestand, wordt in de metadata bewaard.</summary>
    public string? BronDatum { get; init; }
    /// <summary>Minder adressen dan dit = verdacht: de nieuwe stand wordt niet actief gemaakt.</summary>
    public long MinAantal { get; init; } = 9_000_000;
    /// <summary>Adressen die na het laden moeten bestaan, bijv. "2513AA-1".</summary>
    public IReadOnlyList<string> Steekproef { get; init; } = ["2513AA-1", "1012JS-1", "9901AD-6"];
    /// <summary>Minder woonplaatsen of straten dan dit = verdacht (zoeken op plaats en straat).</summary>
    public int MinPlaatsen { get; init; }
    public int MinStraten { get; init; }
}

public sealed record LaadResultaat(string Tabel, long Aantal, long Dubbel, long Partities, int Plaatsen = 0, int Straten = 0);

/// <summary>
/// Laadt een volledige BAG-stand in een nieuw schema en maakt die pas actief als het aantal en de steekproef
/// kloppen. Daarna blijven alleen de nieuwe en de vorige stand bestaan (terugdraaien = verwijzing terugzetten).
/// </summary>
public sealed class Lader(IBagOpslag opslag, Action<string> log)
{
    public async Task<LaadResultaat> LaadAsync(IEnumerable<Adres> adressen, LaadOpties opties, CancellationToken ct)
    {
        var oud = await opslag.HaalMetaAsync(ct);
        await RuimOpAsync(oud?.ActieveTabel, oud?.VorigeTabel, ct);

        var stand = Meta.NieuweTabelnaam(DateTimeOffset.UtcNow);
        if (stand == oud?.ActieveTabel || stand == oud?.VorigeTabel)
            throw new InvalidOperationException($"Stand {stand} is in gebruik; probeer het over een minuut opnieuw.");
        await opslag.MaakStandAsync(stand, ct);
        log($"Laden in nieuwe stand {stand} (actief blijft voorlopig: {oud?.ActieveTabel ?? "geen"}).");

        async Task<InvalidOperationException> Afbreken(string melding)
        {
            await opslag.VerwijderStandAsync(stand, ct);
            return new InvalidOperationException($"{melding}; nieuwe stand verwijderd, {oud?.ActieveTabel ?? "niets"} blijft actief.");
        }

        long aantal = 0, dubbel = 0, partities = 0;
        var start = DateTimeOffset.UtcNow;
        var zoek = new ZoekOpbouw();

        // Adressen komen gesorteerd op postcode binnen; per postcode ontdubbelen.
        IEnumerable<Adres> Ontdubbeld()
        {
            string? huidige = null;
            var rijen = new Dictionary<string, Adres>(StringComparer.Ordinal);
            IEnumerable<Adres> Postcode()
            {
                partities++;
                foreach (var a in rijen.Values)
                {
                    zoek.Voeg(a);
                    aantal++;
                    if (aantal % 1_000_000 == 0)
                        log($"  {aantal:N0} adressen, {partities:N0} postcodes ({(DateTimeOffset.UtcNow - start).TotalMinutes:F1} min)");
                    yield return a;
                }
            }

            foreach (var adres in adressen)
            {
                ct.ThrowIfCancellationRequested();
                if (adres.Postcode != huidige)
                {
                    if (rijen.Count > 0) foreach (var a in Postcode()) yield return a;
                    rijen = new Dictionary<string, Adres>(StringComparer.Ordinal);
                    huidige = adres.Postcode;
                }
                // Hetzelfde adres kan bij twee objecten staan (±15.000x: bij verbouwing/splitsing het oude object
                // 'in gebruik' naast het nieuwe 'gevormd'; of alleen een verschil in hoofdletters). Eén rij per
                // adres: het object met de actueelste status gaat voor.
                if (rijen.TryGetValue(adres.RowKey, out var bestaand))
                {
                    dubbel++;
                    if (adres.StatusRang < bestaand.StatusRang) rijen[adres.RowKey] = adres;
                }
                else rijen[adres.RowKey] = adres;
            }
            if (rijen.Count > 0) foreach (var a in Postcode()) yield return a;
        }

        try
        {
            await opslag.SchrijfAdressenAsync(stand, Ontdubbeld(), ct);
        }
        catch
        {
            await opslag.VerwijderStandAsync(stand, CancellationToken.None);
            throw;
        }
        log($"Geschreven: {aantal:N0} adressen in {partities:N0} postcodes, {dubbel:N0} dubbel overgeslagen " +
            $"({(DateTimeOffset.UtcNow - start).TotalMinutes:F1} min).");

        // ---- Zoeken op plaats en straat
        var plaatsen = zoek.Plaatsen();
        await opslag.SchrijfPlaatsenAsync(stand, plaatsen, ct);
        var straten = 0;
        await opslag.SchrijfStratenAsync(stand, zoek.Straten().Select(s => { straten++; return s; }), ct);
        log($"Geschreven: {plaatsen.Count:N0} woonplaatsen en {straten:N0} straten ({(DateTimeOffset.UtcNow - start).TotalMinutes:F1} min).");
        await opslag.IndexeerAsync(stand, ct);
        log($"Indexen aangemaakt ({(DateTimeOffset.UtcNow - start).TotalMinutes:F1} min).");

        // ---- Controle vóór omschakelen
        if (aantal < opties.MinAantal)
            throw await Afbreken($"Maar {aantal:N0} adressen geladen (minimum {opties.MinAantal:N0})");
        if (plaatsen.Count < opties.MinPlaatsen)
            throw await Afbreken($"Maar {plaatsen.Count:N0} woonplaatsen (minimum {opties.MinPlaatsen:N0})");
        if (straten < opties.MinStraten)
            throw await Afbreken($"Maar {straten:N0} straten (minimum {opties.MinStraten:N0})");
        foreach (var s in opties.Steekproef)
        {
            var (pc, nr) = LeesSteekproef(s);
            if (await opslag.TelAsync(stand, pc, nr, ct) == 0)
                throw await Afbreken($"Steekproef {s} niet gevonden");
            if (opties.MinStraten > 0 && !zoek.VindtOpStraat(pc, nr))
                throw await Afbreken($"Steekproef {s} niet te vinden via plaats en straat");
        }

        // ---- Omschakelen en opruimen
        await opslag.ZetMetaAsync(new Meta
        {
            ActieveTabel = stand,
            VorigeTabel = oud?.ActieveTabel,
            BronDatum = opties.BronDatum,
            Aantal = aantal,
            GeladenOp = DateTimeOffset.UtcNow,
        }, ct);
        log($"Actief: {stand}. Vorige (voor terugdraaien): {oud?.ActieveTabel ?? "geen"}.");
        await RuimOpAsync(stand, oud?.ActieveTabel, ct);
        return new LaadResultaat(stand, aantal, dubbel, partities, plaatsen.Count, straten);
    }

    /// <summary>Zet de vorige stand weer actief (en de huidige als vorige).</summary>
    public async Task<Meta> TerugdraaienAsync(CancellationToken ct)
    {
        var meta = await opslag.HaalMetaAsync(ct) ?? throw new InvalidOperationException("Er is geen stand geladen.");
        if (meta.VorigeTabel is null || !(await opslag.StandenAsync(ct)).Contains(meta.VorigeTabel))
            throw new InvalidOperationException("Er is geen vorige stand om naar terug te gaan.");
        // De brondatum van de vorige stand is niet bewaard (null); het aantal wordt opnieuw geteld.
        var terug = meta with
        {
            ActieveTabel = meta.VorigeTabel, VorigeTabel = meta.ActieveTabel, BronDatum = null,
            Aantal = await opslag.AantalAsync(meta.VorigeTabel, ct), GeladenOp = DateTimeOffset.UtcNow,
        };
        await opslag.ZetMetaAsync(terug, ct);
        log($"Actief: {terug.ActieveTabel}. Vorige: {terug.VorigeTabel}.");
        return terug;
    }

    /// <summary>Verwijdert alle standen behalve de actieve en de vorige (ook resten van mislukte runs).</summary>
    private async Task RuimOpAsync(string? actief, string? vorige, CancellationToken ct)
    {
        foreach (var s in await opslag.StandenAsync(ct))
        {
            if (s == actief || s == vorige) continue;
            log($"Opruimen: stand {s}");
            await opslag.VerwijderStandAsync(s, ct);
        }
    }

    internal static (string Postcode, int Huisnummer) LeesSteekproef(string s)
    {
        var delen = s.Split('-', 2);
        var pc = Sleutels.Postcode(delen[0]);
        var nr = delen.Length == 2 ? Sleutels.Huisnummer(delen[1]) : null;
        if (pc is null || nr is null) throw new ArgumentException($"Ongeldige steekproef '{s}', verwacht bijv. 2513AA-1.");
        return (pc, nr.Value);
    }
}
