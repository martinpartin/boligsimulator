# Boligsimulator (forenklet prototype)

Denne konsollappen simulerer et forenklet boligmarked i Oslo over tid, inkludert:

- Personer med alder, inntekt, sparing, livsfase, partner/barn
- Boliger med pris, soverom, eierskap og lån
- Markedsdynamikk: rente, byggekostindeks, nybygg, prisjusteringer
- Livshendelser: parforhold, barn, separasjon, pensjon
- Kjøp/salg basert på enkel kapital- og behovslogikk

## Kjøring

```powershell
# Bygg
dotnet build
# Kjør (fra prosjektmappe med .csproj)
dotnet run
```

Programmet kjører i standardoppsett en simulering på 480 måneder (40 år) og skriver årlige statistikker (måned = 1..N, print ved hvert 12.).

## Historiske baner (rente, inflasjon og arbeidsledighet)

Du kan legge inn en fil `historical_config.json` i rotmappen (den følger prosjektet allerede som eksempel) med struktur. Feltet `annualUnemployment` er valgfritt — dersom det utelates brukes den stokastiske arbeidsledighetsmodellen.

```json
{
  "startYear": 2000,
  "years": [
    { "year": 2000, "annualInterest": 0.065, "annualInflation": 0.030, "annualUnemployment": 0.035 },
    { "year": 2001, "annualInterest": 0.064, "annualInflation": 0.028, "annualUnemployment": 0.037 }
    // ... flere år ...
  ],
  "notes": "Valgfri dokumentasjon"
}
```

Ved oppstart:
1. Programmet forsøker å lese filen.
2. Hver `annualInterest` kopieres som flat månedlig nominell rente for de 12 månedene.
3. `annualInflation` konverteres til en tilnærmet jevn månedlig rate slik at `(1+monthly)^12 ≈ 1+annual`.
4. Etter siste år i filen går modellen tilbake til stochastisk generering (mean reversion) for rente, inflasjon og (hvis det ikke finnes verdi) arbeidsledighet.
5. `annualUnemployment` (hvis definert) kopieres flatt til 12 identiske måneder tilsvarende som for rente.

Dette gjør at du kan kalibrere første del av banen mot historikk og så la modellen projisere frem i tid.

### Kalibrering / datakilder

Per nå er `historical_config.json` oppdatert med omtrentlige norske tall (2000–2024) basert på:
* SSB – årlig KPI-vekst (avrundet)
* Norges Bank / gjennomsnittlige flytende boliglånsrenter (avrundet)
* SSB / AKU arbeidsledighet (avrundet) for `annualUnemployment`

Tallene er avrundet og bør verifiseres mot endelige publiserte serier før analyse. Oppdater ved å endre `annualInterest` og `annualInflation` for hvert år. Om du legger til 2025+ med prognoser vil modellen bruke disse før den går over til stochastisk generering.

## Inntektsmodell (refaktorert)

Inntekt per person beregnes nå deterministisk hver måned som:

```
MonthlyGross = TalentBase * AgeMultiplier * ProductivityIndex * CpiIndex
```

Hvor:
* `TalentBase` trekkes én gang (lognormal) og representerer real inntekt ved ca referansealder.
* `AgeMultiplier` følger en strukturert kurve (vekst til 40, flatt, svak nedgang, så pensjon ~55% av topp).
* `ProductivityIndex` vokser med en real produktivitetsrate (standard 1.5% p.a., månedlig akkumulert).
* `CpiIndex` gir nominell oppblåsing slik at real og nominell kan skilles i output.

Fordeler:
* Median reallønn stabiliseres (tidligere tilfeldig re-trekk ga drift nedover).
* Klar separasjon mellom real og nominell vekst.

## Output (årlig)

Eksempel på linje:

```
År 5: Pris snitt 5738225 (real 5160560), median 5853713 (real 5264422), CPI 1,112, inflasjon 0,18%, rente 3,16%, enheter 401, ledige 0, personer 500, snitt voksen mnd 64659, median voksen mnd 60383, real median voksen mnd 54304
```

Nøkler:
* `Pris snitt/median` – nominelle.
* `(real ...)` – deflatert med CPI.
* `CPI` – kumulativ KPI-indeks (start 1.0).
* `inflasjon` – månedlig inflasjonsrate * 100.
* `rente` – nominell (før boliglån amortisering beregning).
* `arbled` – arbeidsledighet (% av ikke-pensjonerte voksne). Bruker historisk bane (`annualUnemployment`) hvis tilgjengelig for aktuelle måned, ellers mean-reversion + sjokk.
* Inntekter: nominell og real median voksne (>=18 år).

## Konfigurasjon fremover

For å legge til estimater etter siste historiske år kan du:
1. Forlenge `years` i JSON med dine prognoser.
2. Eller la modellen selv drive (den reverterer mot 3% rente / 2% inflasjon med stokastiske sjokk).

## Begrensninger / TODO

- Leieinntektsstrøm implementert: brutto leie trekkes fra leietakers sparing, eier mottar netto etter 8% vedlikehold.
- Tvangssalg: hvis en eier har negativ sparing under -150k i minst 6 sammenhengende måneder selges alle eide enheter og sparingen justeres med realisert egenkapital.
- Husholdningsobjekt ikke fullt integrert i beslutningslogikken.
- Barn flytter ikke ut ved 18 år (kan utvides for generasjonsdynamikk).
- Ingen eksplisitt arbeidsledighetssyklus (status forenklet).

## Videre forbedringer (idéer)

Se listen nedenfor for eksisterende idéer; nye punkter knyttet til refaktor:
* Leieinntekter til eiere
* Tvangssalg / gjeldsdynamikk
* Dynamisk konvertering mellom salg og utleie ved pris/inntekt-gap
* Mer detaljert demografi (utflytting av voksne barn)
* Skatte- og rentefradragsmodell
* Parameterfil for produktivitetsvekst og målrenter
* Finere arbeidsledighetsmodell (matching, friksjon, varighetsfordeling)

## Arbeidsledighet (historisk bane + stokastisk fallback)

To moduser:

1. Historisk override: Hvis `annualUnemployment` er satt for et år i konfigurasjonen brukes denne verdien direkte for alle tolv månedene det året.
2. Stokastisk: Når (eller hvis) historiske verdier ikke lenger finnes for en måned, mean-reverter modellen mot 4% med små sjokk (+/- ca 0.2pp) per måned.

Implementasjon:
* Etter at mål-raten er fastsatt justeres antall personer (ikke pensjonister) inn/ut av ledighet slik at faktisk andel matcher målet (tilfeldig utvalg).
* Ledige mottar 60% av beregnet nominell månedslønn (gulv 15k/mnd) i "trygd".
* Ingen varighetsmodell ennå (alle har lik sannsynlighet for overgang hver måned).
* Når en historisk serie slutter overlates prosessen til stokastisk generering automatisk.

Mulige videre utvidelser: varighetsavhengig hazard, konjunktur-/rente- kobling, differensiering mellom kort- og langtidsledighet, matchingsfunksjon.


## Videre forbedringer (idéer)

## Egenskaper og preferanser

Boliger har nå:

- `Bedrooms` – påvirker familiebehov
- `HasGarden` – viktigst for barnefamilier
- `HasParking` – moderat verdi for de fleste bortsett fra helt unge
- `DistanceToJobCenterKm` – lav verdi favorisert av unge og par
- `DistanceToKindergartenKm` – svært viktig for barnefamilier

Personers livsfaser vekter attributtene forskjellig gjennom en scoringsfunksjon før kjøp/oppgradering.

Prisjusteringer inkluderer små månedlige premiums for attraktive features og nærhet.

- Mer realistisk inntektsfordeling og karriereforløp
- Avdrag/rente påvirker husholdningens cashflow eksplisitt
- Skatt, inflasjon og realprisjustering
- Boligtyper (leilighet, rekkehus, enebolig)
- Lokasjonssoner med ulik prisdynamikk
- Husholdningsobjekt (i stedet for par/person fokus) og flytting av begge ved boligtransaksjon
- Utflyt av unge / innflytting (demografi)
- Dødelighet og arv
- Mer sofistikert matching av kjøpere/selgere og budrunder

## Lisens
Ingen eksplisitt lisens definert ennå.
