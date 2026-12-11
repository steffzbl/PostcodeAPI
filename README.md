# PostcodeAPI – eigen BAG-database in Docker

Adres bij postcode en huisnummer, en zoeken zonder postcode, uit een **eigen kopie van de BAG** (Kadaster via PDOK,
open data, CC0). Een ASP.NET-API met PostgreSQL, een lader die de BAG maandelijks bijwerkt, en een testpagina.
**Zonder beveiliging** (geen keys, CORS open).

> **Niet zomaar op internet zetten.** Er zit geen authenticatie en geen rate-limit op. Gebruik hem op een intern netwerk
> of zet er zelf een proxy met beveiliging voor.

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

Open daarna **http://localhost:8080**: de testpagina (zoeken op postcode, stap voor stap en via één zoekveld). Die test
altijd de API die hem serveert. Zolang er niets geladen is, geeft de API `503 {"message":"Service unavailable"}`.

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

Basisadres: `http://localhost:8080`. Geen key nodig; CORS staat open voor elke herkomst.

| | |
|---|---|
| `GET /postcode/{postcode}/{houseNumber}` | adres zonder toevoeging |
| `GET /postcode/{postcode}/{houseNumber}/{houseNumberAddition}` | adres met huisletter en/of toevoeging |
| `GET /places?q=berg&limit=10` | woonplaatsen zoeken |
| `GET /streets?cityCode=1245&q=binn&limit=10` | straten in een woonplaats (zonder `q`: alfabetisch) |
| `GET /address?cityCode=1245&street=Binnenhof&houseNumber=1[&houseNumberAddition=A]` | adres via plaats en straat |
| `GET /suggest?q=binnenhof 1 den haag&limit=10` | één zoekveld |
| `GET /status` | geladen stand: `{activeTable, sourceDate, count, loadedAt}` |
| `GET /` | testpagina |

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
curl.exe http://localhost:8080/postcode/2513AA/1
curl.exe http://localhost:8080/postcode/2513AA/1/a
curl.exe "http://localhost:8080/places?q=bergum"
curl.exe "http://localhost:8080/suggest?q=binnenhof%201%20den%20haag"
curl.exe http://localhost:8080/status
```

(In de testgegevens heeft `'s-Gravenhage` woonplaatscode `1245`; in de echte BAG zoek je de code op met `/places`.)

## Opbouw

```
browser / afnemer ──► api (ASP.NET, :8080, testpagina op /) ──► db (PostgreSQL 17, volume pgdata)
                                                                   ▲
           lader (op verzoek) ── bag-light.gpkg (PDOK, volume bagdata) + PDOK Locatieserver (provincies)
```

| Map | Inhoud |
|---|---|
| `src/PostcodeKern` | Gedeeld: sleutels/normalisatie, adresmodel, roepnamen, zoeksleutels en huisnummerreeksen |
| `src/PostcodeApi` | ASP.NET minimal API + `PgAdresBron` (PostgreSQL) + `wwwroot/index.html` (testpagina) |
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

`docker compose build` draait de tests ook; faalt er een, dan wordt er geen image gemaakt.

## Bekende beperkingen

- Alleen hoofdadressen (`bag-light.gpkg`), geen nevenadressen.
- Zo actueel als de laatste maandelijkse stand van PDOK.
- Friese plaatsnamen staan in het Nederlands vooraan, met de Friese naam als alternatief.
