# PostcodeAPI – eigen adressendatabase in Docker

**Nederlands** · [English below](#english)

Adres bij postcode en huisnummer, en zoeken zonder postcode, uit een **eigen kopie van officiële open
adressenbestanden**: de BAG voor Nederland en de landelijke registers van België, Frankrijk, Luxemburg, Oostenrijk,
Tsjechië en Polen. Een ASP.NET-API met PostgreSQL, een lader-dienst die de databases downloadt en volgens een
planning bijwerkt, een testpagina en een beheerpagina (Nederlands of Engels). Andere systemen roepen de API alleen
aan met een **API-sleutel**; de testpagina werkt na **inloggen**.

> Zet hem achter een https-proxy (bijv. Nginx Proxy Manager) met `Beveiliging__AlleenHttps=true` en
> `Beveiliging__Proxies=<IP van de proxy>`: dan gaan wachtwoorden en sleutels nooit onversleuteld over het netwerk,
> en ziet de API het echte IP-adres van de bezoeker (voor limieten, IP-beperkingen en het logboek).

## Snel starten (alleen compose, zonder git)

Nodig: Docker Engine met de compose-plugin (of Docker Desktop). Je hoeft de repo niet te klonen: zet
[`docker-compose.yml`](docker-compose.yml) in een lege map (of plak hem in de compose-plugin van je NAS) en start:

```bash
docker compose up -d                      # database, API met test- en beheerpagina, lader-dienst
```

Open daarna **http://localhost:8080/beheer** en maak de eerste beheerder aan. Daarvoor heb je de **instelcode** nodig
die de API bij de start in zijn log zet (geldig tot de volgende herstart):

```bash
docker compose logs api | grep -i instelcode
```

Kies in het blok **Databases** welke landen je wilt hebben en klik op *downloaden en laden*. De lader-dienst doet de
rest op de achtergrond; de voortgang en het log staan op de pagina. Daarna kom je via **http://localhost:8080** op de
testpagina (land kiezen, zoeken op postcode, via één zoekveld en voor Nederland ook stap voor stap).

De images komen kant-en-klaar van `ghcr.io/steffzbl/postcodeapi` en `ghcr.io/steffzbl/postcodelader` (gebouwd en
getest door GitHub Actions bij elke push naar `main`). Lukt het ophalen niet, dan bouwt compose ze zelf rechtstreeks
uit deze GitHub-repo; ook dan zijn er geen git-opdrachten nodig. Bijwerken naar de nieuwste versie:

```bash
docker compose pull && docker compose up -d
```

Instellingen (optioneel, in een `.env`-bestand naast `docker-compose.yml`): `API_POORT` (standaard 8080),
`DB_POORT` (5432, alleen op 127.0.0.1), `POSTGRES_PASSWORD` (standaard `postcode`), `VERSIE` (image-tag, standaard
`latest`), `TAAL` (`nl` of `en`, de standaardtaal van de pagina's) en `TZ` (tijdzone van de planning, standaard
`Europe/Amsterdam`).

### Zelf bouwen uit een kloon (ontwikkelen)

```bash
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d --build
```

Dan bouwt compose uit de lokale map in plaats van uit GitHub; de build draait ook alle tests.

## Landen en bronnen

Alleen bronnen die **gratis** zijn en het **hele land** dekken. Ze staan in
[`src/PostcodeKern/config/landen.json`](src/PostcodeKern/config/landen.json) (url's, licentie, postcodeformaat,
minimum aantal adressen); zie [Eigen configuratie](#eigen-configuratie) om dat aan te passen.

| Land | Bron | Licentie | Download | Database | Coördinaten |
|---|---|---|---|---|---|
| `nl` Nederland | BAG – Kadaster via PDOK (`bag-light.gpkg`) | CC0 1.0 | ± 7,3 GB | ± 3 GB | – |
| `be` België | BeST-Address – FOD BOSA (OpenAddress, per gewest) | CC0 1.0 | ± 220 MB | ± 1,5 GB | WGS84 |
| `fr` Frankrijk | Base Adresse Nationale (BAN) | Licence Ouverte 2.0 (Etalab) | ± 0,9 GB | ± 8,4 GB | WGS84 |
| `lu` Luxemburg | BD-Adresses – ACT via data.public.lu | CC0 1.0 | ± 27 MB | ± 70 MB | WGS84 |
| `at` Oostenrijk | Adressregister – BEV (Stichtagsdaten) | CC BY 4.0 (© BEV) | ± 113 MB | ± 1 GB | – |
| `cz` Tsjechië | RÚIAN – ČÚZK (adresní místa, CSV) | CC BY 4.0 (© ČÚZK) | ± 61 MB | ± 1,1 GB | – |
| `pl` Polen | PRG – punkty adresowe, GUGiK | open data (art. 40a Pgik) | ± 540 MB | ± 2,6 GB | – |

Database-groottes zijn schattingen per stand; tijdens het bijwerken staat er tijdelijk een tweede stand. Coördinaten
worden alleen overgenomen als de bron ze in WGS84 levert. Bij CC BY-bronnen (Oostenrijk, Tsjechië) hoort een
bronvermelding als je de gegevens verder verspreidt.

**Niet opgenomen** (geen gratis, volledige landelijke bron zonder registratie): Duitsland (per deelstaat, geen
landelijk bestand), Denemarken (Datafordeler vereist een account), Ierland (Eircode is betaald), Letland (download
geweigerd) en de overige EU-landen (geen open landelijk adressenbestand).

**Huisnummers per land**: België heeft busnummers (`toevoeging` `bus 2`, `houseNumberText` `16 bte 2` in Brussel en
Wallonië); Frankrijk `bis`/`ter`; Tsjechië heeft twee nummers per adres (číslo popisné en orientační): zoeken kan op
allebei, `houseNumberText` is dan `1234/12a`. Waar een bron geen straatnaam heeft (dorpen in Polen en Tsjechië) is
de plaatsnaam de straat.

## Beheerpagina

Op **`/beheer`**, alleen voor de rol *beheerder*:

- **Databases**: per land laden, bijwerken, opnieuw laden of verwijderen, met voortgang en log van de taak. Per land
  staat de datum van de geladen bron, de nieuwste datum bij de bron (de lader-dienst controleert elke 6 uur, of met
  *Bronnen nu controleren*) en een melding als er een update is.
- **Automatisch bijwerken** per database: uit, wekelijks (dag en uur), maandelijks (dag 1–28), elk kwartaal (januari,
  april, juli en oktober) of jaarlijks (dag en maand). Op het geplande moment downloadt de lader alleen als de bron
  nieuwer is dan wat er geladen is.
- **Schijfruimte**: totaal, in gebruik en vrij op de schijf van de lader, met de grootte van elke database (en van de
  bewaarde downloads).
- **Instellingen**: taal van de pagina's (overschrijft `Taal` uit de compose), downloads na het laden verwijderen of
  bewaren, en [databases via de API](#databases-via-de-api) (uit, alleen lezen, of lezen en bijwerken).
- **API-sleutels** aanmaken, intrekken en verwijderen. Per sleutel kun je een verloopdatum, toegestane IP-adressen
  of blokken (`192.168.4.20, 10.0.0.0/24`) en een eigen maximum per minuut instellen. De sleutel is alleen bij het
  aanmaken te zien; de database bewaart alleen een SHA-256-hash.
- **Gebruikers** met de rol *beheerder* of *gebruiker* (alleen de testpagina). Wachtwoorden: minstens 12 tekens,
  opgeslagen met PBKDF2-SHA256 (600.000 iteraties). De laatste beheerder kan niet worden verwijderd.
- **Logboek**: inloggen, mislukte pogingen, instelcode en alle wijzigingen (ook taken en planning), met IP-adres.
- **Updates**: meldt of er een nieuwere softwareversie is (laatste commit op GitHub tegenover de draaiende image).

De API zelf heeft geen toegang tot Docker. De **lader-dienst** (container `lader`, opdracht `dienst`) voert de taken
uit die de beheerpagina in de database zet, houdt de planning bij en meldt elke 30 seconden de schijfruimte. Draait
hij niet, dan zegt de pagina dat.

## Beveiliging

- **Andere systemen**: alleen met een API-sleutel in de header `X-Api-Key: pc_…` (of `Authorization: Bearer pc_…`).
  Een sleutel in de URL wordt geweigerd (`400`). Zonder of met een ongeldige, ingetrokken of verlopen sleutel: `401`.
- **De testpagina**: als ingelogde gebruiker. De sessiecookie is `HttpOnly` en `SameSite=Strict`.
- **Geen CORS**: scripts op andere websites krijgen de antwoorden niet te zien.
- Rate-limits: per API-sleutel (standaard 600 per minuut), per ingelogde gebruiker (300 per minuut), inloggen
  (20 per minuut per IP-adres, en na 5 mislukte pogingen 15 minuten blokkade van die naam), geweigerde aanvragen
  (30 per minuut per IP-adres), taken (20 per minuut per beheerder, 10 updates per minuut per API-sleutel). Daarboven
  `429` met `Retry-After`.
- Wijzigingen in het beheer vereisen de header `X-Beheer: 1` en dezelfde herkomst (tegen CSRF).
- Strikte beveiligingsheaders: Content-Security-Policy zonder inline scripts of stijlen, `X-Frame-Options: DENY`,
  `nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store`; geen `Server`-header.

| Variabele | Standaard | |
|---|---|---|
| `Taal` | `nl` | standaardtaal van de pagina's (`nl`, `en` of een eigen taal) |
| `TZ` | `Europe/Amsterdam` | tijdzone voor de planning |
| `POSTCODEAPI_CONFIG` | `/config` | map met eigen `landen.json` en `talen/*.json` |
| `Beveiliging__SessieUren` | `8` | hoe lang een inlogsessie geldig is |
| `Beveiliging__SleutelPerMinuut` | `600` | standaardmaximum per API-sleutel |
| `Beveiliging__SessiePerMinuut` | `300` | maximum voor de testpagina per gebruiker |
| `Beveiliging__InlogPogingen` / `Beveiliging__BlokkeerMinuten` | `5` / `15` | inlogblokkade per naam |
| `Beveiliging__AlleenHttps` | `false` | alleen https: cookie `Secure`, gewone http geweigerd (`403`, behalve `/gezond`) |
| `Beveiliging__Proxies` | – | IP-adres(sen) van de reverse proxy; alleen daarvan gelden `X-Forwarded-For`/`-Proto` |
| `Updates__Aan` / `Updates__Uren` | `true` / `6` | updatecontrole van de software |
| `Updates__Repo` / `Updates__Branch` | `steffzbl/PostcodeAPI` / `main` | waar de nieuwste versie staat |

Wachtwoord vergeten en geen andere beheerder? Verwijder de gebruikers in de database; bij de volgende start verschijnt
een nieuwe instelcode in het log:

```bash
docker compose exec db psql -U postcode -d postcode -c "DELETE FROM public.beheer_gebruikers"
docker compose restart api
```

## API

Basisadres: `http://localhost:8080`. Elke aanroep met de header `X-Api-Key`.

| | |
|---|---|
| `GET /countries` | landen met `loaded`, `count`, `sourceDate`, bron, licentie en een voorbeeld (`?lang=en` voor Engelse namen) |
| `GET /{land}/postcode/{postcode}/{houseNumber}[/{houseNumberAddition}]` | adres, bijv. `/be/postcode/1000/16`, `/pl/postcode/00-950/1` |
| `GET /{land}/suggest?q=…&limit=10` | één zoekveld: straat, huisnummer, postcode en plaats in willekeurige volgorde |
| `GET /{land}/places?q=…&limit=10` | plaatsen zoeken |
| `GET /{land}/status` | geladen stand: `{activeTable, sourceDate, count, loadedAt}` |
| `GET /postcode/…`, `/places`, `/streets`, `/address`, `/suggest`, `/status` | Nederland (zoals altijd; gelijk aan `/nl/…`) |
| `GET /databases`, `POST /databases/{land}/update`, `GET /databases/tasks/{id}` | [databases via de API](#databases-via-de-api) |
| `GET /` en `GET /beheer` | testpagina (na inloggen) en beheerpagina |

Een niet geladen of onbekend land geeft `404 {"message":"Country not loaded"}` / `"Country not supported"`.
Postcodes mogen met landvoorvoegsel en spaties (`B-1000`, `F-75001`, `110 00`, `00950`).

Antwoord voor Nederland:

```json
{
  "street": "Binnenhof",
  "houseNumber": 1,
  "houseNumberAddition": "",
  "city": "'s-Gravenhage",
  "province": "Zuid-Holland",

  "postcode": "2513AA",
  "cityAlternative": "Den Haag",
  "provinceAlternative": null,
  "municipality": "'s-Gravenhage",
  "houseNumberAdditions": ["", "A", "B", "D"],
  "bagNumberDesignationId": "0518200000625535",
  "bagAddressableObjectId": "0518010000...",
  "addressType": "building",
  "purposes": ["bijeenkomstfunctie"],
  "surfaceArea": 1234
}
```

Antwoord voor de andere landen (de eerste vijf velden zijn hetzelfde; `province` is de regio: gewest, departement,
deelstaat of woiwodschap, als de bron die heeft):

```json
{
  "street": "Rue de la Loi",
  "houseNumber": 16,
  "houseNumberAddition": "",
  "city": "Bruxelles",
  "province": "Brussel / Bruxelles",

  "postcode": "1000",
  "country": "BE",
  "houseNumberText": "16",
  "streetAlternative": "Wetstraat",
  "cityAlternative": "Brussel",
  "municipality": "Bruxelles",
  "houseNumberAdditions": ["", "bus 2"],
  "latitude": 50.846,
  "longitude": 4.367
}
```

Regels:

- De **eerste vijf velden** zijn het vaste basiscontract (zelfde volgorde); de rest zijn aanvullingen.
- `houseNumberAddition`: `""` als het kale huisnummer gevonden is; de gevonden toevoeging als die gevraagd en gevonden
  is; `null` als de gevraagde toevoeging niet bestaat, of (Nederland) als er geen gevraagd is terwijl alleen varianten
  met toevoeging bestaan. `houseNumberAdditions` noemt dan de geldige. Hoofdletters en scheidingstekens maken niet uit.
- Een toevoeging mag ook direct achter het huisnummer: `/fr/postcode/75001/12bis`.
- Fouten: `400 {"message":"Invalid postcode or housenumber"}` (of `Invalid search text`, …), `404
  {"message":"Address not found"}`, `503 {"message":"Service unavailable"}` (database onbereikbaar).
- Nederland: `addressType` is `building`, `house boat` of `mobile home`; Friese plaatsen met alleen een Friese BAG-naam
  krijgen de Nederlandse naam in `city` en de Friese in `cityAlternative` (`src/PostcodeKern/Roepnamen.cs`).
- **Zoeken** negeert hoofdletters, accenten en leestekens, en vindt straten en plaatsen ook in de tweede taal
  (België). Volgorde bij plaatsen: gelijk, begint ermee, een woord begint ermee, komt erin voor; daarna de grootste.
- `limit` 1–25, standaard 10.

```powershell
$h = @{ 'X-Api-Key' = 'pc_…' }
Invoke-RestMethod http://localhost:8080/postcode/2513AA/1 -Headers $h
Invoke-RestMethod http://localhost:8080/be/postcode/1000/16 -Headers $h
Invoke-RestMethod "http://localhost:8080/fr/suggest?q=rue de rivoli 12 paris" -Headers $h
Invoke-RestMethod http://localhost:8080/countries -Headers $h
```

### Databases via de API

Staat standaard **uit** (dan bestaan de routes niet: `404`). Zet het aan onder *Instellingen* op de beheerpagina:

- **alleen datums en status opvragen**: `GET /databases` geeft per land `loaded`, `count`, `sourceDate` (datum van de
  geladen bron), `loadedAt`, `latestSourceDate` (nieuwste bij de bron), `checkedAt`, `updateAvailable`,
  `nextScheduledUpdate` en `lastTask`.
- **status opvragen en bijwerken starten**: daarnaast `POST /databases/{land}/update` met `{"force": false}`. Dat geeft
  `202 {"taskId": 42}`; de lader-dienst werkt bij als de bron nieuwer is (met `force: true` altijd).
  `GET /databases/tasks/42` toont de status (`wacht`, `bezig`, `klaar`, `fout`, `geannuleerd`) en de voortgang.
  Bijwerken kan alleen met een API-sleutel (niet met een sessie van de testpagina); loopt er al een taak voor dat land,
  dan `409`. Elke update staat in het logboek met de naam van de sleutel.

```bash
curl -H "X-Api-Key: pc_…" http://localhost:8080/databases
curl -X POST -H "X-Api-Key: pc_…" -H "Content-Type: application/json" -d '{"force":false}' http://localhost:8080/databases/be/update
```

## Lader

De lader-dienst (`docker compose up -d` start hem, `restart: unless-stopped`) voert de taken van de beheerpagina en de
planning uit. Voor elk land:

1. Downloaden naar het volume `bagdata` (`/data`, voor andere landen `/data/{land}`); afgebroken downloads worden hervat.
2. Lezen en schrijven met `COPY` in een **nieuw schema** (`bag_JJJJMMDDUUMM` voor Nederland, `{land}_JJJJMMDDUUMM`
   voor de andere landen), daarna indexen.
3. **Controle**: een minimum aantal adressen per land (`minAantal` in `landen.json`, bijv. 9 miljoen voor Nederland en
   4 miljoen voor België); voor Nederland ook 2.000 woonplaatsen, 100.000 straten en een steekproef. Klopt iets niet,
   dan wordt het nieuwe schema verwijderd en blijft de oude stand actief.
4. **Omschakelen**: de API ziet de nieuwe stand binnen 30 seconden. Oude standen gaan daarna weg (Nederland bewaart de
   vorige stand, zodat je kunt terugdraaien).
5. De downloads worden verwijderd, tenzij je onder *Instellingen* kiest voor bewaren.

Opdrachten vanaf de opdrachtregel blijven werken (Nederland):

| Opdracht | Wat |
|---|---|
| `docker compose run --rm lader bijwerken` | downloaden en laden als PDOK een nieuwe stand heeft (`--forceer`: altijd; `--verwijder-na-laden`) |
| `docker compose run --rm lader test` | klein laden zonder download: test-GeoPackage met ± 230 adressen (geen echte BAG) |
| `docker compose run --rm lader laad --provincie Utrecht` | alleen één provincie uit het volle bestand |
| `docker compose run --rm lader status` / `terugdraaien` | actieve en vorige stand / vorige stand terugzetten |
| `docker compose run --rm lader lees lu /data/lu/addresses.csv` | een bronbestand van een ander land lezen zonder database (aantallen per regio) |

Een kleine lading (`test`, `--provincie`) vervangt een volle stand alleen met `--forceer`.

## Eigen configuratie

Zet bestanden in de map `./config` naast `docker-compose.yml` (in de containers `/config`, alleen lezen):

- **`config/landen.json`** vervangt de ingebouwde lijst van landen: kopieer
  [`src/PostcodeKern/config/landen.json`](src/PostcodeKern/config/landen.json) en pas url's of minimum-aantallen aan,
  of laat landen weg. Een url moet `https` zijn; `{peildatum:yyyyMMdd}` wordt de laatste dag van de vorige maand.
  Een nieuw land toevoegen kan alleen met een bestaande `lezer` (de code die het formaat leest).
- **`config/talen/xx.json`** voegt een taal toe of past een vertaling aan: kopieer
  [`src/PostcodeApi/talen/en.json`](src/PostcodeApi/talen/en.json), zet `_naam` en vertaal de waarden. De sleutels
  zijn de Nederlandse teksten; `{0}`, `{1}` zijn invulplekken. De taal is daarna te kiezen in de beheerpagina of met
  `TAAL=xx` in de compose. Een ontbrekende vertaling blijft Nederlands.

## Opbouw

```
afnemer (X-Api-Key) / browser (login) ──► api (ASP.NET, :8080, testpagina op /, beheer op /beheer) ──► db (PostgreSQL 17)
                                                                                                         ▲
                lader (dienst) ── downloads (volume bagdata) + bronnen per land ─────────────────────────┘
```

| Map | Inhoud |
|---|---|
| `src/PostcodeKern` | Gedeeld: normalisatie, adresmodel, roepnamen, landen (`config/landen.json`), planning, gedeelde tabellen |
| `src/PostcodeApi` | ASP.NET minimal API (`PostcodeApp.cs`), Nederland (`PgAdresBron`), andere landen (`Internationaal`), `talen`, `wwwroot` |
| `src/PostcodeApi/Beveiliging` | API-sleutels, sessies, wachtwoorden, rate-limits, headers, beheer-API, databasebeheer, updatecontrole |
| `src/PostcodeLader` | Console-app en dienst: downloaden, BAG laden, lezers per land (`Internationaal`), taken en planning |
| `tests/PostcodeApi.Tests` | Unit tests en eind-tot-eind-tests, optioneel tegen PostgreSQL |
| `Dockerfile` | Bouwt en test; targets `api` en `lader` |
| `docker-compose.yml` | `db`, `api`, `lader` en de volumes `pgdata` en `bagdata`; images van GHCR |

**Database**: per Nederlandse stand een schema `bag_JJJJMMDDUUMM` (`adressen`, `plaatsen`, `straten`) met
`public.meta`; per ander land een schema `{land}_JJJJMMDDUUMM` (`adressen`, `plaatsen`) met een rij in `public.landen`.
Verder in `public`: `taken`, `planning`, `bronstand`, `instellingen`, `lader_status` en de beheertabellen.

## Tests

```powershell
dotnet test PostcodeAPI-Docker.slnx
```

Unit tests (normalisatie, contract, toevoegingen, roepnamen, zoeken, planning, postcodes en huisnummers per land, de
lezers per land met stukjes echte bronopmaak, controle van `landen.json`), eind-tot-eind-tests (test-GeoPackage →
lader → API; de echte app via HTTP met sleutels, sessies, landen, databasebeheer, API-optie en taal) en een
PostgreSQL-test die alleen draait met `POSTGRES_TEST`. `docker compose build` draait de tests ook; faalt er een, dan
wordt er geen image gemaakt.

## Bekende beperkingen

- Nederland: alleen hoofdadressen (`bag-light.gpkg`), geen nevenadressen.
- Zo actueel als de laatste stand van elke bron.
- Geen coördinaten voor Nederland, Oostenrijk, Tsjechië en Polen (de bronnen gebruiken een nationaal stelsel).

---

<a id="english"></a>

# PostcodeAPI – your own address database in Docker

[Nederlands](#postcodeapi--eigen-adressendatabase-in-docker) · **English**

Address by postcode and house number, and search without a postcode, from **your own copy of official open address
files**: the BAG for the Netherlands and the national registers of Belgium, France, Luxembourg, Austria, Czechia and
Poland. An ASP.NET API with PostgreSQL, a loader service that downloads the databases and updates them on a schedule,
a test page and an admin page (Dutch or English). Other systems call the API only with an **API key**; the test page
works after **logging in**.

> Put it behind an https proxy (e.g. Nginx Proxy Manager) with `Beveiliging__AlleenHttps=true` and
> `Beveiliging__Proxies=<proxy IP>`: passwords and keys then never travel unencrypted, and the API sees the visitor's
> real IP address (for limits, IP restrictions and the log).

## Quick start (compose only, no git)

You need Docker Engine with the compose plugin (or Docker Desktop). No need to clone the repo: put
[`docker-compose.yml`](docker-compose.yml) in an empty folder (or paste it into your NAS's compose plugin) and run:

```bash
docker compose up -d                      # database, API with test and admin page, loader service
```

Then open **http://localhost:8080/beheer** and create the first administrator. You need the **setup code** that the
API writes to its log at startup (valid until the next restart):

```bash
docker compose logs api | grep -i instelcode
```

In the **Databases** section, pick the countries you want and click *download and load*. The loader service does the
rest in the background; progress and the log are shown on the page. **http://localhost:8080** is the test page
(choose a country, search by postcode, via a single field, and for the Netherlands also step by step).

The images come ready-made from `ghcr.io/steffzbl/postcodeapi` and `ghcr.io/steffzbl/postcodelader` (built and tested
by GitHub Actions on every push to `main`). If pulling fails, compose builds them straight from this GitHub repo, still
without any git commands. Update to the latest version:

```bash
docker compose pull && docker compose up -d
```

Settings (optional, in a `.env` file next to `docker-compose.yml`): `API_POORT` (default 8080), `DB_POORT` (5432, on
127.0.0.1 only), `POSTGRES_PASSWORD` (default `postcode`), `VERSIE` (image tag, default `latest`), `TAAL` (`nl` or
`en`, default language of the pages) and `TZ` (time zone of the schedules, default `Europe/Amsterdam`).

### Building from a clone (development)

```bash
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d --build
```

## Countries and sources

Only sources that are **free** and cover the **whole country**. They are listed in
[`src/PostcodeKern/config/landen.json`](src/PostcodeKern/config/landen.json) (URLs, licence, postcode format, minimum
number of addresses); see [Custom configuration](#custom-configuration) to change it.

| Country | Source | Licence | Download | Database | Coordinates |
|---|---|---|---|---|---|
| `nl` Netherlands | BAG – Kadaster via PDOK (`bag-light.gpkg`) | CC0 1.0 | ± 7.3 GB | ± 3 GB | – |
| `be` Belgium | BeST-Address – FPS BOSA (OpenAddress, per region) | CC0 1.0 | ± 220 MB | ± 1.5 GB | WGS84 |
| `fr` France | Base Adresse Nationale (BAN) | Licence Ouverte 2.0 (Etalab) | ± 0.9 GB | ± 8.4 GB | WGS84 |
| `lu` Luxembourg | BD-Adresses – ACT via data.public.lu | CC0 1.0 | ± 27 MB | ± 70 MB | WGS84 |
| `at` Austria | Adressregister – BEV (Stichtagsdaten) | CC BY 4.0 (© BEV) | ± 113 MB | ± 1 GB | – |
| `cz` Czechia | RÚIAN – ČÚZK (adresní místa, CSV) | CC BY 4.0 (© ČÚZK) | ± 61 MB | ± 1.1 GB | – |
| `pl` Poland | PRG – punkty adresowe, GUGiK | open data (art. 40a Pgik) | ± 540 MB | ± 2.6 GB | – |

Database sizes are estimates per version; during an update a second version exists temporarily. Coordinates are only
included where the source provides WGS84. CC BY sources (Austria, Czechia) require attribution when you redistribute
the data.

**Not included** (no free, complete national source without registration): Germany (per state, no national file),
Denmark (Datafordeler requires an account), Ireland (Eircode is paid), Latvia (download refused) and the other EU
countries (no open national address file).

**House numbers per country**: Belgium has box numbers (addition `bus 2`, `houseNumberText` `16 bte 2` in Brussels
and Wallonia); France `bis`/`ter`; Czech addresses have two numbers (číslo popisné and orientační): both can be
searched, `houseNumberText` is then `1234/12a`. Where a source has no street name (villages in Poland and Czechia),
the place name is used as the street.

## Admin page

At **`/beheer`**, for the *beheerder* (administrator) role only:

- **Databases**: load, update, reload or remove each country, with the task's progress and log. Each country shows the
  date of the loaded source, the latest date at the source (the loader service checks every 6 hours, or with *Check
  sources now*) and whether an update is available.
- **Automatic updates** per database: off, weekly (day and hour), monthly (day 1–28), quarterly (January, April, July
  and October) or yearly (day and month). At the scheduled time the loader only downloads if the source is newer than
  what is loaded.
- **Disk space**: total, used and free on the loader's disk, with the size of each database (and of kept downloads).
- **Settings**: language of the pages (overrides `Taal` from the compose file), delete or keep downloads after loading,
  and [databases via the API](#databases-via-the-api) (off, read only, or read and update).
- **API keys**: create, revoke and delete. Per key: expiry date, allowed IP addresses or ranges and a custom maximum per
  minute. A key is only shown when created; the database stores only a SHA-256 hash.
- **Users** with the role *beheerder* (administrator) or *gebruiker* (user: test page only). Passwords: at least 12
  characters, stored with PBKDF2-SHA256 (600,000 iterations). The last administrator cannot be deleted.
- **Log**: logins, failed attempts, setup code and all changes (including tasks and schedules), with IP address.
- **Updates**: whether a newer software version exists (latest commit on GitHub versus the running image).

The API itself has no access to Docker. The **loader service** (container `lader`, command `dienst`) runs the tasks
that the admin page puts in the database, keeps the schedules and reports disk space every 30 seconds. If it is not
running, the page says so.

## Security

- **Other systems**: only with an API key in the `X-Api-Key: pc_…` header (or `Authorization: Bearer pc_…`). A key in
  the URL is refused (`400`). Without a key, or with an invalid, revoked or expired one: `401`.
- **The test page**: as a logged-in user. The session cookie is `HttpOnly` and `SameSite=Strict`.
- **No CORS**: scripts on other websites cannot read the responses.
- Rate limits per API key (600 per minute by default), per logged-in user (300), logins (20 per minute per IP, and a
  15-minute block of the name after 5 failures), refused requests (30 per minute per IP), tasks (20 per minute per
  administrator, 10 updates per minute per API key); above that `429` with `Retry-After`.
- Admin changes require the `X-Beheer: 1` header and the same origin (against CSRF).
- Strict security headers: Content-Security-Policy without inline scripts or styles, `X-Frame-Options: DENY`,
  `nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store`; no `Server` header.

Environment variables (all optional) are listed in the [Dutch table above](#beveiliging): `Taal`, `TZ`,
`POSTCODEAPI_CONFIG` (default `/config`), `Beveiliging__*` (session hours, limits, login block, https only, proxies)
and `Updates__*` (software update check).

Forgot your password and no other administrator? Delete the users; the next start logs a new setup code:

```bash
docker compose exec db psql -U postcode -d postcode -c "DELETE FROM public.beheer_gebruikers"
docker compose restart api
```

## API

Base address: `http://localhost:8080`. Every request needs the `X-Api-Key` header.

| | |
|---|---|
| `GET /countries` | countries with `loaded`, `count`, `sourceDate`, source, licence and an example (`?lang=en` for English names) |
| `GET /{country}/postcode/{postcode}/{houseNumber}[/{houseNumberAddition}]` | address, e.g. `/be/postcode/1000/16`, `/pl/postcode/00-950/1` |
| `GET /{country}/suggest?q=…&limit=10` | single search field: street, house number, postcode and city in any order |
| `GET /{country}/places?q=…&limit=10` | search places |
| `GET /{country}/status` | loaded version: `{activeTable, sourceDate, count, loadedAt}` |
| `GET /postcode/…`, `/places`, `/streets`, `/address`, `/suggest`, `/status` | the Netherlands (as before; same as `/nl/…`) |
| `GET /databases`, `POST /databases/{country}/update`, `GET /databases/tasks/{id}` | [databases via the API](#databases-via-the-api) |
| `GET /` and `GET /beheer` | test page (after login) and admin page |

A country that is not loaded or not supported returns `404 {"message":"Country not loaded"}` / `"Country not
supported"`. Postcodes may include a country prefix and spaces (`B-1000`, `F-75001`, `110 00`, `00950`). The response
formats are shown [above](#api): the first five fields (`street`, `houseNumber`, `houseNumberAddition`, `city`,
`province`) are the fixed base contract for every country; other countries add `country`, `houseNumberText`,
`streetAlternative`, `cityAlternative`, `municipality`, `houseNumberAdditions`, `latitude` and `longitude`. `province`
is the region (Belgian region, French département, Austrian state, Polish voivodeship) where the source has one.

- `houseNumberAddition`: `""` when the plain house number was found; the addition when requested and found; `null`
  when the requested addition does not exist, or (Netherlands) when none was requested but only variants with an
  addition exist. `houseNumberAdditions` then lists the valid ones. Case and separators do not matter.
- An addition may also follow the house number directly: `/fr/postcode/75001/12bis`.
- Errors: `400 {"message":"Invalid postcode or housenumber"}`, `404 {"message":"Address not found"}`, `503
  {"message":"Service unavailable"}` (database unreachable).
- **Search** ignores case, accents and punctuation, and also finds streets and places in the second language
  (Belgium). `limit` 1–25, default 10.

### Databases via the API

**Off** by default (the routes then do not exist: `404`). Turn it on under *Settings* on the admin page:

- **read dates and status only**: `GET /databases` returns per country `loaded`, `count`, `sourceDate` (date of the
  loaded source), `loadedAt`, `latestSourceDate` (latest at the source), `checkedAt`, `updateAvailable`,
  `nextScheduledUpdate` and `lastTask`.
- **read status and start updates**: additionally `POST /databases/{country}/update` with `{"force": false}`. This
  returns `202 {"taskId": 42}`; the loader service updates if the source is newer (with `force: true` always).
  `GET /databases/tasks/42` shows the status (`wacht` waiting, `bezig` running, `klaar` done, `fout` failed,
  `geannuleerd` cancelled) and progress. Updating requires an API key (not a test page session); if a task for that
  country is already queued or running: `409`. Every update is logged with the key's name.

```bash
curl -H "X-Api-Key: pc_…" http://localhost:8080/databases
curl -X POST -H "X-Api-Key: pc_…" -H "Content-Type: application/json" -d '{"force":false}' http://localhost:8080/databases/be/update
```

## Loader

The loader service (started by `docker compose up -d`, `restart: unless-stopped`) runs the admin page's tasks and the
schedules. For each country it downloads to the `bagdata` volume (resuming interrupted downloads), writes with `COPY`
into a **new schema** (`bag_YYYYMMDDHHMM` for the Netherlands, `{country}_YYYYMMDDHHMM` for the others), builds
indexes, **checks** a minimum number of addresses (`minAantal` in `landen.json`; for the Netherlands also places,
streets and a sample), and only then **switches over**; the API sees the new version within 30 seconds. On failure
the new schema is dropped and the old version stays active. Downloads are deleted afterwards unless you choose to keep
them.

The command-line commands for the Netherlands still work: `bijwerken` (update if PDOK has a new version), `test`
(small test GeoPackage, ± 230 addresses), `laad --provincie Utrecht`, `status`, `terugdraaien` (roll back), and
`lees <country> <files>` reads a source file without a database (counts per region), e.g.
`docker compose run --rm lader lees lu /data/lu/addresses.csv`.

## Custom configuration

Put files in `./config` next to `docker-compose.yml` (`/config` in the containers, read-only):

- **`config/landen.json`** replaces the built-in list of countries: copy
  [`src/PostcodeKern/config/landen.json`](src/PostcodeKern/config/landen.json) and change URLs or minimum counts, or
  leave countries out. URLs must be `https`; `{peildatum:yyyyMMdd}` becomes the last day of the previous month. A new
  country needs an existing `lezer` (the code that reads the format).
- **`config/talen/xx.json`** adds a language or changes a translation: copy
  [`src/PostcodeApi/talen/en.json`](src/PostcodeApi/talen/en.json), set `_naam` and translate the values. The keys are
  the Dutch texts; `{0}`, `{1}` are placeholders. The language can then be chosen on the admin page or with `TAAL=xx`
  in the compose file. Missing translations stay Dutch.

## Tests

```powershell
dotnet test PostcodeAPI-Docker.slnx
```

Unit tests, end-to-end tests (test GeoPackage → loader → API; the real app over HTTP with keys, sessions, countries,
database management, the API option and languages) and a PostgreSQL test that only runs with `POSTGRES_TEST`.
`docker compose build` runs the tests too; if one fails, no image is built.

## Known limitations

- Netherlands: main addresses only (`bag-light.gpkg`), no secondary addresses.
- As current as the latest version of each source.
- No coordinates for the Netherlands, Austria, Czechia and Poland (the sources use a national reference system).
