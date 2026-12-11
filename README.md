# PostcodeAPI – eigen BAG-database in Docker

Adres bij postcode en huisnummer, en zoeken zonder postcode, uit een **eigen kopie van de BAG** (Kadaster via PDOK,
open data, CC0). Een ASP.NET-API met PostgreSQL, een lader die de BAG maandelijks bijwerkt, een testpagina en een
beheerpagina. Andere systemen roepen de API alleen aan met een **API-sleutel**; de testpagina werkt na **inloggen**.

> Zet hem achter een https-proxy (bijv. Nginx Proxy Manager) met `Beveiliging__AlleenHttps=true` en
> `Beveiliging__Proxies=<IP van de proxy>`: dan gaan wachtwoorden en sleutels nooit onversleuteld over het netwerk,
> en ziet de API het echte IP-adres van de bezoeker (voor limieten, IP-beperkingen en het logboek).

## Snel starten (alleen compose, zonder git)

Nodig: Docker Engine met de compose-plugin (of Docker Desktop). Je hoeft de repo niet te klonen: zet
[`docker-compose.yml`](docker-compose.yml) in een lege map (of plak hem in de compose-plugin van je NAS) en start:

```bash
docker compose up -d                      # database + API met testpagina
docker compose run --rm lader test        # klein laden: ± 230 testadressen, binnen een minuut
```

De images komen kant-en-klaar van `ghcr.io/steffzbl/postcodeapi` en `ghcr.io/steffzbl/postcodelader` (gebouwd en
getest door GitHub Actions bij elke push naar `main`). Lukt het ophalen niet, dan bouwt compose ze zelf rechtstreeks
uit deze GitHub-repo; ook dan zijn er geen git-opdrachten nodig.

Bijwerken naar de nieuwste versie:

```bash
docker compose pull && docker compose up -d
```

Open daarna **http://localhost:8080/beheer** en maak de eerste beheerder aan. Daarvoor heb je de **instelcode** nodig
die de API bij de start in zijn log zet (geldig tot de volgende herstart):

```bash
docker compose logs api | grep -i instelcode
```

Daarna kom je via **http://localhost:8080** op de testpagina (zoeken op postcode, stap voor stap en via één zoekveld).
Die test altijd de API die hem serveert. Zolang er niets geladen is, geeft de API `503 {"message":"Service unavailable"}`.

Echte gegevens laden (± 9,6 miljoen adressen):

```powershell
docker compose run --rm lader bijwerken   # downloadt bag-light.gpkg (± 7,8 GB) als PDOK een nieuwe stand heeft, en laadt
```

Instellingen (optioneel, in een `.env`-bestand naast `docker-compose.yml`): `API_POORT` (standaard 8080),
`DB_POORT` (5432, alleen op 127.0.0.1), `POSTGRES_PASSWORD` (standaard `postcode`), `VERSIE` (image-tag, standaard
`latest`).

### Zelf bouwen uit een kloon (ontwikkelen)

```bash
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d --build
```

Dan bouwt compose uit de lokale map in plaats van uit GitHub; de build draait ook alle tests.

## Beveiliging en beheer

**Wie mag de API aanroepen**

- **Andere systemen**: alleen met een API-sleutel in de header `X-Api-Key: pc_…` (of `Authorization: Bearer pc_…`).
  Een sleutel in de URL wordt geweigerd (`400`), zodat hij niet in logs belandt. Zonder of met een ongeldige,
  ingetrokken of verlopen sleutel: `401`.
- **De testpagina**: als ingelogde gebruiker. De sessiecookie is `HttpOnly` en `SameSite=Strict` en werkt alleen
  vanaf dezelfde herkomst. Een gebruiker kan dus wel de pagina gebruiken, maar een ander systeem kan niet zomaar
  meeliften.
- **Geen CORS**: scripts op andere websites krijgen de antwoorden niet te zien.

**Beheerpagina (`/beheer`)**, alleen voor de rol *beheerder*:

- **API-sleutels** aanmaken, intrekken en verwijderen. Per sleutel kun je een verloopdatum, toegestane IP-adressen
  of blokken (`192.168.4.20, 10.0.0.0/24`) en een eigen maximum per minuut instellen. De sleutel is alleen bij het
  aanmaken te zien; de database bewaart alleen een SHA-256-hash. Gebruik (aantal en laatst gebruikt) wordt bijgehouden.
- **Gebruikers** met de rol *beheerder* of *gebruiker* (alleen de testpagina). Wachtwoorden: minstens 12 tekens,
  opgeslagen met PBKDF2-SHA256 (600.000 iteraties). Een nieuw wachtwoord beëindigt de sessies van die gebruiker.
  De laatste beheerder kan niet worden verwijderd.
- **Logboek**: inloggen, mislukte pogingen, instelcode en alle wijzigingen, met IP-adres.
- **Updates**: meldt of er een nieuwere softwareversie is (laatste commit op GitHub tegenover de commit waaruit de
  draaiende image gebouwd is) en of PDOK een nieuwere BAG-stand heeft dan de geladen stand. Elke 6 uur en met de
  knop *Nu controleren*. De API werkt zelf niets bij (hij heeft geen toegang tot Docker); de pagina noemt de opdracht.

**Verder**

- Rate-limits: per API-sleutel (standaard 600 per minuut), per ingelogde gebruiker (300 per minuut), inloggen
  (20 per minuut per IP-adres, en na 5 mislukte pogingen 15 minuten blokkade van die naam) en geweigerde aanvragen
  (30 per minuut per IP-adres). Daarboven `429` met `Retry-After`.
- Wijzigingen in het beheer vereisen de header `X-Beheer: 1` en dezelfde herkomst (tegen CSRF).
- Strikte beveiligingsheaders: Content-Security-Policy zonder inline scripts, `X-Frame-Options: DENY`, `nosniff`,
  `Referrer-Policy: no-referrer`, `Cache-Control: no-store`; geen `Server`-header; aanvragen hooguit 64 KB.
- De beheergegevens staan in de tabellen `beheer_gebruikers`, `beheer_sessies`, `api_sleutels` en `beheer_log` in
  schema `public`. De lader raakt alleen de `bag_`-schema's.

Instellingen (omgevingsvariabelen, alle optioneel):

| Variabele | Standaard | |
|---|---|---|
| `Beveiliging__SessieUren` | `8` | hoe lang een inlogsessie geldig is |
| `Beveiliging__SleutelPerMinuut` | `600` | standaardmaximum per API-sleutel |
| `Beveiliging__SessiePerMinuut` | `300` | maximum voor de testpagina per gebruiker |
| `Beveiliging__InlogPogingen` / `Beveiliging__BlokkeerMinuten` | `5` / `15` | inlogblokkade per naam |
| `Beveiliging__AlleenHttps` | `false` | alleen https: cookie `Secure`, gewone http geweigerd (`403`, behalve `/gezond`) |
| `Beveiliging__Proxies` | – | IP-adres(sen) van de reverse proxy; alleen daarvan gelden `X-Forwarded-For`/`-Proto` |
| `Updates__Aan` / `Updates__Uren` | `true` / `6` | updatecontrole (GitHub en PDOK) |
| `Updates__Repo` / `Updates__Branch` | `steffzbl/PostcodeAPI` / `main` | waar de nieuwste versie staat |

Wachtwoord vergeten en geen andere beheerder? Verwijder de gebruikers in de database; bij de volgende start verschijnt
een nieuwe instelcode in het log:

```bash
docker compose exec db psql -U postcode -d postcode -c "DELETE FROM public.beheer_gebruikers"
docker compose restart api
```

## Laden

De lader is een aparte container (profiel `lader`): `docker compose up` start hem niet. Alle opdrachten:

| Opdracht | Wat |
|---|---|
| `docker compose run --rm lader bijwerken` | Maandelijks: kijkt naar `Last-Modified` bij PDOK; is die nieuwer dan de geladen stand, dan downloaden en laden. Met `--forceer` altijd; met `--verwijder-na-laden` gaat de 7,8 GB daarna weg. |
| `docker compose run --rm lader download` | Alleen downloaden naar volume `bagdata` (`/data/bag-light.gpkg`). Een afgebroken download wordt hervat. |
| `docker compose run --rm lader laad` | Laden uit `/data/bag-light.gpkg` (moet er al staan). |
| `docker compose run --rm lader laad --provincie Utrecht` | **Klein, met echte gegevens:** alleen één provincie (naam zoals in `province`, `Friesland` en `Fryslân` mogen allebei). Zonder 9 miljoen-controle en zonder steekproef (geef `--steekproef 3511AA-1` als je wilt). Vereist wel het volle bestand. |
| `docker compose run --rm lader test` | **Klein, zonder download:** maakt een test-GeoPackage (`/data/test-bag.gpkg`, testgegevens, niet de echte BAG) en laadt dat. Met `--offline` ook zonder PDOK Locatieserver. |
| `docker compose run --rm lader tel` | Droge run op `/data/bag-light.gpkg`: de hele laadroute en controles, maar niets naar de database. |
| `docker compose run --rm lader status` | Actieve en vorige stand, aantallen, lokaal bestand. |
| `docker compose run --rm lader terugdraaien` | Vorige stand weer actief maken (zie hieronder). |

Overige opties van `laad`: `--min-aantal 9000000`, `--steekproef 2513AA-1,1012JS-1,9901AD-6`, `--min-plaatsen 2000`,
`--min-straten 100000`, `--bron-datum <tekst>`, `--gpkg <pad>`.

**Een kleine lading vervangt de actieve stand.** Staat er al een volle stand (≥ 1 miljoen adressen), dan weigeren
`test` en `laad --provincie` dat, tenzij je `--forceer` meegeeft. Daarna is de volle stand nog de 'vorige' en kun je
met `terugdraaien` terug.

### Wat de lader doet

1. **Gemeenten en provincies** ophalen bij de PDOK Locatieserver (± 342 gemeenten; minder dan 300 = stoppen). De BAG
   zelf kent alleen de gemeentecode.
2. **GeoPackage lezen**: `verblijfsobject`, `ligplaats` en `standplaats` met hun hoofdadres, gesorteerd op postcode.
   Overgeslagen: status *ingetrokken*, *ten onrechte opgevoerd* of *niet gerealiseerd*, en objecten zonder postcode.
3. **Ontdubbelen** per postcode + huisnummer + huisletter + toevoeging (hoofdletters en scheidingstekens tellen niet):
   bij ±15.000 dubbelen wint het object met de actueelste status (`in gebruik` vóór `gevormd`, zie `Adres.StatusRang`).
4. **Schrijven met `COPY`** in een **nieuw schema** `bag_JJJJMMDDUUMM` (tabellen `adressen`, `plaatsen`, `straten`),
   daarna pas sleutels en indexen.
5. **Controle**: minimaal 9 miljoen adressen, 2.000 woonplaatsen en 100.000 straten, en de steekproef `2513AA-1`,
   `1012JS-1`, `9901AD-6` moet bestaan (ook via plaats en straat). Klopt iets niet, dan wordt het nieuwe schema
   verwijderd en blijft de oude stand actief.
6. **Omschakelen**: de rij in `public.meta` wijst naar de nieuwe stand. De API ziet dat binnen 30 seconden. Daarna
   blijven alleen de actieve en de **vorige** stand bewaard; oudere standen en resten van mislukte runs gaan weg.
7. Waarschuwing als er een woonplaatsnaam met een provincie-achtervoegsel bij is gekomen die niet in `Roepnamen.cs` staat.

### Tijd en schijfruimte

| | |
|---|---|
| Download `bag-light.gpkg` | ± 7,8 GB; 10 – 30 min (afhankelijk van de verbinding) |
| Lezen + sorteren GeoPackage | ± 1,5 min |
| `COPY` + indexen in PostgreSQL | schatting 5 – 15 min (**niet gemeten**, zie onder) |
| Database per stand | schatting 3 – 4 GB (9,6 miljoen rijen + indexen); twee standen bewaard, tijdens het laden tijdelijk drie |
| Totaal schijf | reken op **± 25 GB** vrij: 7,8 GB bestand + tot ± 12 GB database tijdens het laden + images |
| Geheugen | de lader houdt plaatsen en straten in het geheugen (± 1 – 2 GB); geef Docker Desktop minstens 4 GB |
| Test (`lader test`) | < 1 min, een paar MB |

Na het laden mag `bag-light.gpkg` weg (`bijwerken --verwijder-na-laden`, of `docker volume rm postcodeapi_bagdata`).
Dan wordt het de volgende keer opnieuw gedownload.

### Maandelijks bijwerken

PDOK ververst `bag-light.gpkg` ongeveer maandelijks. Plan bijvoorbeeld op de 3e van de maand (Windows Taakplanner of
cron op de Docker-host), in deze map:

```powershell
docker compose run --rm lader bijwerken --verwijder-na-laden
```

Is er geen nieuwe stand, dan doet hij niets.

### Terugdraaien

```powershell
docker compose run --rm lader terugdraaien
```

Wisselt de actieve en vorige stand om (de brondatum van de teruggezette stand is daarna onbekend). Handmatig kan
ook: `UPDATE public.meta SET actief = '<vorige>', vorige = '<huidige>' WHERE id = 1;`.

## API

Basisadres: `http://localhost:8080`. Elke aanroep met de header `X-Api-Key` (zie [Beveiliging en beheer](#beveiliging-en-beheer)).

| | |
|---|---|
| `GET /postcode/{postcode}/{houseNumber}` | adres zonder toevoeging |
| `GET /postcode/{postcode}/{houseNumber}/{houseNumberAddition}` | adres met huisletter en/of toevoeging |
| `GET /places?q=berg&limit=10` | woonplaatsen zoeken |
| `GET /streets?cityCode=1245&q=binn&limit=10` | straten in een woonplaats (zonder `q`: alfabetisch) |
| `GET /address?cityCode=1245&street=Binnenhof&houseNumber=1[&houseNumberAddition=A]` | adres via plaats en straat |
| `GET /suggest?q=binnenhof 1 den haag&limit=10` | één zoekveld |
| `GET /status` | geladen stand: `{activeTable, sourceDate, count, loadedAt}` |
| `GET /` | testpagina (na inloggen) |
| `GET /beheer` | beheerpagina |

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

Regels:

- De **eerste vijf velden** zijn het vaste basiscontract (zelfde volgorde); de rest zijn aanvullingen met de
  gangbare namen (zoals bij Postcode.nl).
- `houseNumberAddition`: `""` als het kale huisnummer gevonden is; de gevonden toevoeging (`"A"`, `"1"`, `"A 1"`) als
  die gevraagd en gevonden is; `null` als de gevraagde toevoeging niet bestaat, of als er geen gevraagd is terwijl
  alleen varianten met toevoeging bestaan. `houseNumberAdditions` noemt dan de geldige.
- Hoofdletters en scheidingstekens in de toevoeging maken niet uit: `a-1`, `A 1` en `A1` geven hetzelfde adres.
- Fouten: `400 {"message":"Invalid postcode or housenumber"}` (of `Invalid search text`, `Invalid cityCode`, …),
  `404 {"message":"Address not found"}` / `{"message":"City not found"}`, `503 {"message":"Service unavailable"}`
  (nog niets geladen of database onbereikbaar).
- `addressType`: `building` (verblijfsobject), `house boat` (ligplaats), `mobile home` (standplaats).
- **Nederlandse namen vooraan** (`src/PostcodeKern/Roepnamen.cs`): 101 Friese plaatsen met alleen een
  Friese BAG-naam krijgen de Nederlandse naam in `city` (Burgum → `Bergum`, `cityAlternative` `Burgum`);
  `'s-Gravenhage` blijft `city` met `Den Haag` als alternatief (zo ook `'s-Hertogenbosch` / `Den Bosch`); BAG-namen
  met achtervoegsel houden dat, met de kale naam als alternatief (`Bergen (NH)` → `Bergen`); provincie `Friesland`
  met `provinceAlternative` `Fryslân`.
- **Zoeken** negeert hoofdletters, accenten en leestekens, en vindt plaatsen op de Nederlandse naam én het
  alternatief. Volgorde: gelijk, begint ermee, een woord begint ermee, komt erin voor; bij plaatsen daarna de grootste.
- **`/suggest`** herkent een postcode, het laatste losse nummer (met toevoeging: `12a`, `12-2`) als huisnummer, en een
  plaatsnaam aan het begin of eind (aan het eind ook half getypt); de rest is de straat. Zonder plaats: straten in
  heel Nederland die met de tekst beginnen, grootste plaats eerst. `type` is `address`, `street` of `city`.
- `limit` 1–25, standaard 10.

Voorbeelden:

```powershell
$h = @{ 'X-Api-Key' = 'pc_…' }
Invoke-RestMethod http://localhost:8080/postcode/2513AA/1 -Headers $h
Invoke-RestMethod http://localhost:8080/postcode/2513AA/1/a -Headers $h
Invoke-RestMethod "http://localhost:8080/places?q=bergum" -Headers $h
Invoke-RestMethod "http://localhost:8080/suggest?q=binnenhof 1 den haag" -Headers $h
```

```bash
curl -H "X-Api-Key: pc_…" http://localhost:8080/status
```

(In de testgegevens heeft `'s-Gravenhage` woonplaatscode `1245`; in de echte BAG zoek je de code op met `/places`.)

## Opbouw

```
afnemer (X-Api-Key) / browser (login) ──► api (ASP.NET, :8080, testpagina op /, beheer op /beheer) ──► db (PostgreSQL 17)
                                                                   ▲
           lader (op verzoek) ── bag-light.gpkg (PDOK, volume bagdata) + PDOK Locatieserver (provincies)
```

| Map | Inhoud |
|---|---|
| `src/PostcodeKern` | Gedeeld: sleutels/normalisatie, adresmodel, roepnamen, zoeksleutels en huisnummerreeksen |
| `src/PostcodeApi` | ASP.NET minimal API (`PostcodeApp.cs`) + `PgAdresBron` (PostgreSQL) + `wwwroot` (testpagina en beheer) |
| `src/PostcodeApi/Beveiliging` | API-sleutels, sessies, wachtwoorden, rate-limits, headers, beheer-API, updatecontrole |
| `src/PostcodeLader` | Console-app: downloaden, GeoPackage lezen, laden met `COPY`, test-GeoPackage, terugdraaien |
| `tests/PostcodeApi.Tests` | Unit tests en een eind-tot-eind-test (test-GeoPackage → lader → API), optioneel tegen PostgreSQL |
| `Dockerfile` | Bouwt en test; targets `api` en `lader` |
| `docker-compose.yml` | `db`, `api`, `lader` (profiel) en de volumes `pgdata` en `bagdata`; images van GHCR |
| `docker-compose.dev.yml` | Aanvulling om uit de lokale map te bouwen |
| `.github/workflows/images.yml` | Bouwt en test bij elke push naar `main` en zet de images op GHCR |

### Database

Per stand een schema `bag_JJJJMMDDUUMM`:

- `adressen` – sleutel (`postcode`, `sleutel`), met `sleutel` = `00001|A|1` (huisnummer|huisletter|toevoeging) en een index op (`postcode`, `huisnummer`).
- `plaatsen` – één rij per woonplaats (± 2.500) met aantal adressen en straten.
- `straten` – sleutel (`plaatscode`, `sleutel`), met per postcode de huisnummers als reeks (`2513AA=1-23/2;2513AB=2-30/2`)
  en een index op `sleutel` (collatie `C`) voor zoeken op het begin van een straatnaam in heel Nederland.

`public.meta` (één rij) wijst naar de actieve en vorige stand. Zoeksleutels (kleine letters, zonder accenten) worden
bij het laden berekend met dezelfde code als in de API, dus `pg_trgm`/`unaccent` zijn niet nodig: plaatsen en de
straten per plaats houdt de API in het geheugen (cache), en landelijk zoeken is een bereikvraag op de index.

## Tests

```powershell
dotnet test PostcodeAPI-Docker.slnx
```

- Unit tests: normalisatie, contract en veldvolgorde, `houseNumberAddition`-regels, roepnamen,
  plaats/straat/`/suggest`, ontdubbelen, controles vóór omschakelen, GeoPackage lezen.
- Eind-tot-eind: test-GeoPackage → lader → API in het geheugen (dezelfde vragen als de testpagina), terugdraaien, en een
  **PostgreSQL-test** die hetzelfde tegen een echte database doet. Die draait alleen met `POSTGRES_TEST` (hij maakt
  en verwijdert een eigen tijdelijke database):

  ```powershell
  $env:POSTGRES_TEST = "Host=localhost;Username=postcode;Password=postcode;Database=postcode"
  dotnet test PostcodeAPI-Docker.slnx
  ```

- Beveiliging: wachtwoord-hashes, sleutels, IP-lijsten, en een HTTP-test die de echte app start (Kestrel op een vrije
  poort, beheergegevens in het geheugen): zonder sleutel `401`, sleutel in URL `400`, IP-beperking `403`, maximum per
  minuut `429`, intrekken werkt direct, instelcode, rollen, inlogblokkade, CSRF-controle, beveiligingsheaders en geen CORS.

`docker compose build` draait de tests ook; faalt er een, dan wordt er geen image gemaakt.

## Bekende beperkingen

- Alleen hoofdadressen (`bag-light.gpkg`), geen nevenadressen.
- Zo actueel als de laatste maandelijkse stand van PDOK.
- Friese plaatsnamen staan in het Nederlands vooraan, met de Friese naam als alternatief.
