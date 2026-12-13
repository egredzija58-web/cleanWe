# cleanWe

Debloater za Windows 10 i 11, nastao po uzoru na [Chris Titus Tech WinUtil](https://github.com/ChrisTitusTech/winutil) (MIT licenca). Sučelje je jednostavno i ima tri stupca.

- **Lijevi stupac:** glavne opcije.
- **Srednji stupac:** promjene koje nudi odabrana opcija. Željene promjene označite kvačicom.
- **Desni stupac:** objašnjenje što promjena radi i tipka **Primijeni**.

Prije primjene otvara se prozorčić s popisom svih odabranih promjena.

## Što cleanWe radi

| Grupa | Opcije |
|---|---|
| Čišćenje | Debloat (Appx aplikacije), Uninstall (instalirani programi), Pokretanje (isključi / odgodi / ukloni) |
| Privatnost | Telemetrija Windowsa, Edgea, Officea i NVIDIA-e; Mreža (vatrozid, DNS blokiranje) |
| Sustav | Performanse, Izgled (Windows 10 izgled, klasični desni klik, bez efekata), Driveri, System (SFC, DISM, čišćenje), Provjera sustava |
| Programi | Instalacija preko wingeta, Snaga po programu (GPU / štednja energije / prioritet) |
| Sigurnost | Sesije i vraćanje, točke vraćanja sustava |

### Driveri po hardware ID-ju
cleanWe popisuje uređaje s njihovim hardware ID-jem i statusom: nema drivera, generički driver ili radi ispravno. Za odabrani uređaj na **Microsoft Update Catalogu** i u lokalnoj mapi pronađe više verzija drivera, sam ih preuzme i instalira preko `pnputil`. Svaku instalaciju pamti, pa se jednim klikom možete vratiti na prethodnu verziju. Kod vraćanja na stariju verziju cleanWe prvo spremi kopiju trenutnog drivera.

### Sesije
Svaki klik na **Primijeni** zapisuje se kao sesija u `%ProgramData%\cleanWe\Sessions`. U kartici **Sesije i vraćanje** odaberete do koje sesije unazad želite ići. Ako odaberete sesiju 4, poništavaju se sesije 4, 3, 2 i 1, redom od najnovije.

### Čuvar postavki
Kad je čuvar uključen, cleanWe se pri prijavi pokreće u pozadini (`--guard`) i provjerava je li Windows nakon ažuriranja vratio neke postavke. Ako jest, nudi da ih ponovno primijenite.

## Preuzimanje i ažuriranje
Gotov `cleanWe.exe` nalazi se pod **Releases**. Program pri pokretanju traži administratorska prava (UAC) i sam provjerava postoji li novija verzija na GitHubu. Preuzetu datoteku provjerava SHA-256 hashom.

## Izrada nove verzije
GitHub Actions (`.github/workflows/build.yml`) kompajlira program pri svakom pushu. Za novu verziju povećajte `<Version>` u `src/CleanWe/CleanWe.csproj` (npr. `1.0.1`) i pošaljite promjenu u `main`. Workflow tada sam napravi Release `v1.0.1` s datotekama `cleanWe.exe` i `cleanWe.exe.sha256`, a postojeće instalacije cleanWea ponude ažuriranje.

## Dodavanje tweakova
Svi tweakovi nalaze se u `src/CleanWe/Data/tweaks.json`: registar, servisi, zakazani zadaci, Appx paketi, naredbe i pravila vatrozida. Prethodne vrijednosti cleanWe sam zapisuje, pa se svaka promjena može poništiti. Programi za instalaciju nalaze se u `src/CleanWe/Data/apps.json`.

## Izrada na vlastitom računalu
Potreban je .NET 8 SDK:

```
dotnet publish src/CleanWe/CleanWe.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```
