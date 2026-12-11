namespace PostcodeKern;

/// <summary>
/// Gedeelde tabellen in schema public voor de landen, de takenlijst van de lader-dienst, de planning, de stand bij
/// de bron, instellingen en de status van de lader (schijfruimte). API en lader maken ze allebei aan als ze ontbreken.
/// </summary>
public static class DatabaseTabellen
{
    /// <summary>Slotnummer voor pg_advisory_lock, zodat API en lader de tabellen niet tegelijk aanmaken.</summary>
    public const long Slot = 727_270_001;

    public const string Sql = """
        CREATE TABLE IF NOT EXISTS public.landen (
            land       text PRIMARY KEY,
            actief     text NOT NULL,
            vorige     text,
            brondatum  text,
            aantal     bigint NOT NULL,
            geladen_op timestamptz NOT NULL);
        CREATE TABLE IF NOT EXISTS public.taken (
            id         bigserial PRIMARY KEY,
            land       text NOT NULL,
            soort      text NOT NULL,                 -- laden, verwijderen, controleren
            forceer    boolean NOT NULL DEFAULT false,
            status     text NOT NULL DEFAULT 'wacht', -- wacht, bezig, annuleren, klaar, fout, geannuleerd
            door       text,
            aangemaakt timestamptz NOT NULL DEFAULT now(),
            gestart    timestamptz,
            klaar      timestamptz,
            voortgang  text,
            log        text);
        CREATE INDEX IF NOT EXISTS taken_status ON public.taken (status, id);
        CREATE TABLE IF NOT EXISTS public.planning (
            land       text PRIMARY KEY,
            frequentie text NOT NULL,
            dag        int NOT NULL,
            maand      int NOT NULL,
            uur        int NOT NULL,
            volgende   timestamptz,
            laatst     timestamptz);
        CREATE TABLE IF NOT EXISTS public.bronstand (
            land          text PRIMARY KEY,
            nieuwste      text,
            gecontroleerd timestamptz NOT NULL,
            fout          text);
        CREATE TABLE IF NOT EXISTS public.instellingen (
            sleutel text PRIMARY KEY,
            waarde  text);
        CREATE TABLE IF NOT EXISTS public.lader_status (
            id            int PRIMARY KEY CHECK (id = 1),
            bijgewerkt    timestamptz NOT NULL,
            schijf_totaal bigint,
            schijf_vrij   bigint,
            downloads     text,
            versie        text);
        """;

    /// <summary>Soorten taken en hun status.</summary>
    public const string Laden = "laden", Verwijderen = "verwijderen", Controleren = "controleren";
    public const string Wacht = "wacht", Bezig = "bezig", Annuleren = "annuleren", Klaar = "klaar", Fout = "fout", Geannuleerd = "geannuleerd";

    /// <summary>Instelling: gedownloade bronbestanden na een geslaagde lading verwijderen ("ja"/"nee", standaard ja).</summary>
    public const string InstellingDownloadsWeg = "downloads_verwijderen";
    /// <summary>Instelling: taal van de pagina's ("nl"/"en"; leeg = die uit de compose).</summary>
    public const string InstellingTaal = "taal";
    /// <summary>
    /// Instelling: databasestatus via de API (GET /databases) en bijwerken via de API (POST /databases/{land}/update):
    /// "uit" (standaard), "lezen" of "bijwerken".
    /// </summary>
    public const string InstellingApiDatabases = "api_databases";
    public const string ApiUit = "uit", ApiLezen = "lezen", ApiBijwerken = "bijwerken";
}
