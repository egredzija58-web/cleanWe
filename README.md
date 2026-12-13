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
| Sustav | Performanse, Performanse aplikacija (GPU / štednja energije / prioritet), Izgled (Windows 10 izgled, klasični desni klik, bez efekata), Obavijesti, Driveri, System (SFC, DISM, čišćenje), Provjera sustava |
| Zaštita i vraćanje | Sigurnost (Defender, vatrozid, SmartScreen, UAC), Sesije i vraćanje, točke vraćanja sustava |

Pri svakom otvaranju kategorije cleanWe provjeri stanje na računalu. Uz svaku stavku piše stanje same stvari u Windowsu. Kad nešto isključite (npr. telemetriju), piše **Neaktivno**. Kad dodate nešto novo (npr. Start lijevo ili pravilo vatrozida), piše **Aktivno**. Za aplikacije piše **Instalirano** ili **Deinstalirano**, a **Djelomično** znači da je primijenjen samo dio promjene. Nakon svake primjene stanje se odmah ponovno provjeri. Kvačicu postavlja samo korisnik: klik na redak samo prikazuje objašnjenje.

### Driveri po hardware ID-ju
cleanWe popisuje uređaje s njihovim hardware ID-jem i statusom: nema drivera, generički driver ili radi ispravno. Za odabrani uređaj na **Microsoft Update Catalogu** i u lokalnoj mapi pronađe više verzija drivera, sam ih preuzme i instalira preko `pnputil`. Svaku instalaciju pamti, pa se jednim klikom možete vratiti na prethodnu verziju. Kod vraćanja na stariju verziju cleanWe prvo spremi kopiju trenutnog drivera.

### Sesije
Svaki klik na **Primijeni** zapisuje se kao sesija u `%ProgramData%\cleanWe\Sessions`. U kartici **Sesije i vraćanje** odaberete do koje sesije unazad želite ići. Ako odaberete sesiju 4, poništavaju se sesije 4, 3, 2 i 1, redom od najnovije.

### Čuvar postavki
Kad je čuvar uključen, cleanWe se pri prijavi pokreće u pozadini (`--guard`). Provjerava je li Windows nakon ažuriranja vratio postavke u registru, ponovno uključio servise ili ponovno instalirao uklonjene aplikacije. Ako jest, otvara prozor s popisom svega vraćenog i tipkom **Primijeni ponovno**.

## Preuzimanje i ažuriranje
Gotov `cleanWe.exe` nalazi se pod **Releases**. Program pri pokretanju traži administratorska prava (UAC) i sam provjerava postoji li novija verzija na GitHubu. Preuzetu datoteku provjerava SHA-256 hashom.

## Izrada nove verzije
GitHub Actions (`.github/workflows/build.yml`) kompajlira program pri svakom pushu. Za novu verziju povećajte `<Version>` u `src/CleanWe/CleanWe.csproj` (npr. `1.0.1`) i pošaljite promjenu u `main`. Workflow tada sam napravi Release `v1.0.1` s datotekama `cleanWe.exe` i `cleanWe.exe.sha256`, a postojeće instalacije cleanWea ponude ažuriranje.

## Dodavanje tweakova
Svi tweakovi nalaze se u `src/CleanWe/Data/tweaks.json`: registar, servisi, zakazani zadaci, Appx paketi, naredbe i pravila vatrozida. Prethodne vrijednosti cleanWe sam zapisuje, pa se svaka promjena može poništiti.

## Izrada na vlastitom računalu
Potreban je .NET 8 SDK:

```
dotnet publish src/CleanWe/CleanWe.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```
