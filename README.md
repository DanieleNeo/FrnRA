# FrnRA — FRN Remote Automation

FrnRA gestisce istanze remote di Free Radio Network (FRN) tramite MQTT. Il **server** osserva i file di configurazione FRN, sincronizza le istanze con i client e registra le entità tramite MQTT Discovery di Home Assistant. Il **client** gira su Armbian, avvia e monitora i processi FRN e pubblica stato e disponibilità. Può gestire anche audio, PTT e fotocamera quando configurati.

## Struttura

| Percorso | Contenuto |
| --- | --- |
| `FrnRA.sln` | Soluzione .NET 10 LTS da aprire in Visual Studio |
| `FrnRA.Server/`, `FrnRA.Client/` | Applicazioni server e client |
| `FrnRA.Comunication/`, `FrnRA.Messages/` | Trasporto MQTT e messaggi condivisi |
| `FrnRA.Common/`, `FrnRA.Utils/`, `Lzma/` | Tipi, utilità e compressione condivisi |
| `repository.yaml`, `config.json`, `Dockerfile`, `DOCS.md` | Repository dello Store, manifesto, build e opzioni del server Home Assistant |
| `icon.png`, `logo.png`, `assets/` | Grafica dello Store e immagini ad alta risoluzione (inclusa la variante per il web) |
| `Scripts/` | Pubblicazione Windows e updater del client Armbian |

Per compilare dalla radice con l'SDK .NET 10 o successivo:

```powershell
dotnet build .\FrnRA.sln -c Release
```

Se Visual Studio era aperto sul vecchio percorso, chiudi la soluzione e riapri `FrnRA.sln` dalla radice.

## Server: installazione dallo Store delle App di Home Assistant

[![Aggiungi il repository FrnRA a Home Assistant](https://my.home-assistant.io/badges/supervisor_add_addon_repository.svg)](https://my.home-assistant.io/redirect/supervisor_add_addon_repository/?repository_url=https%3A%2F%2Fgithub.com%2FDanieleNeo%2FFrnRA)

> Usa lo **Store delle App** (in precedenza Add-on), non il **Marketplace**. Se nella finestra **Aggiungi da un collegamento GitHub** leggi `holds apps, the Marketplace does not install apps`, chiudila e usa il pulsante qui sopra o segui il percorso sotto. Se non trovi la sezione **App**, verifica che l'installazione di Home Assistant includa Supervisor.

1. Usa il pulsante sopra oppure apri **Impostazioni → App → Installa app → ⋮ → Repository** e aggiungi `https://github.com/DanieleNeo/FrnRA`. È un repository aggiuntivo dello Store delle App, non un add-on del catalogo ufficiale.
2. Scegli **FRN Remote Automation** e premi **Installa**. Home Assistant Supervisor scarica i sorgenti dal repository e compila il server sul dispositivo: non serve copiare file in `addons`, né pubblicare un'immagine. La build richiede accesso a GitHub, alle immagini base .NET su `mcr.microsoft.com` e a NuGet e può richiedere qualche minuto.
3. Compila le [opzioni](DOCS.md), avvia l'add-on e controlla i registri. Il client Armbian non compare nello Store.

Per distribuire un aggiornamento, aumenta `version` in `config.json` e pubblica nello stesso push il manifesto e le modifiche ai sorgenti sul branch seguito dallo Store. Quando Home Assistant rileva la nuova versione, la build viene eseguita durante l'aggiornamento.

> Se usavi l'add-on locale, salva prima le sue opzioni e la directory FRN. L'installazione da repository ha un ID diverso: reinserisci le opzioni, ferma la vecchia istanza prima di avviare quella nuova e rimuovila solo quando hai verificato che il server funziona.

Per verificare la build Docker in sviluppo, dalla radice:

```powershell
docker build -t frnra-server:local .
```

## Client: pacchetto e installazione su Armbian

1. Su Windows installa l'SDK .NET 10 e 7-Zip, copia `Scripts\deploy.client.example.json` in `Scripts\deploy.client.local.json` se non esiste già e imposta `Destination`. Usa `linux-arm` per Armbian ARM a 32 bit (`armhf`), `linux-arm64` per ARM a 64 bit o `linux-x64` per `amd64`. `WhatIf: true` crea i pacchetti in `.artifacts\client` ma non li copia alla destinazione.
2. Con `WhatIf: false`, esegui `.\Scripts\publishClient.ps1`. Lo script copia in `Destination` gli archivi, i relativi file `.sha1` e `frnraclientupdater.sh` come file separato. Lascia `PublishLatest: true` e rendi disponibili `frnraclientupdater.sh`, `FrnRA.Client-latest.tar.gz` e `FrnRA.Client-latest.tar.gz.sha1` nella stessa directory HTTPS. Puoi usare `www/frn` di Home Assistant (servita da `/local/frn`) o un altro server HTTPS.
3. Dal Raspberry, sostituisci l'URL di esempio con quello della directory che hai pubblicato. Scarica lo script dal tuo server fidato e controllalo prima di eseguirlo con `sudo`:

   ```bash
	  base_url='https://ha.example.org/local/frn'
   wget -O frnraclientupdater.sh "$base_url/frnraclientupdater.sh"
   ```

	 **Prima installazione:** esegui il comando seguente e inserisci i parametri MQTT e l'ID del client quando richiesti.

   ```bash
   sudo env SERVER_BASE_URL="$base_url" bash ./frnraclientupdater.sh --init
   ```

   **Aggiornamento:** scarica di nuovo lo script per usare la versione pubblicata più recente ed eseguilo senza `--init`, così conserverà `Mqtt` e `Client`. Se il download fallisce, `&&` impedisce l'avvio:

   ```bash
   wget -O frnraclientupdater.sh "$base_url/frnraclientupdater.sh" &&
	 sudo env SERVER_BASE_URL="$base_url" bash ./frnraclientupdater.sh
   ```

   L'updater controlla versione e architettura del pacchetto prima di fermare il processo. Se manca .NET 10, lo installa in `/opt/dotnet` senza rimuovere .NET 8 o sostituire i link di sistema. Imposta `SelfContained: true` nel profilo per includere il runtime nel pacchetto. La verifica TLS è attiva per impostazione predefinita.

   **Feed privato:** se usi un IP che non compare nel certificato, preferisci il nome DNS riportato nel certificato. Se non è possibile, su una rete fidata puoi disattivare la verifica TLS per il download dello script e per il feed:

   ```bash
   url='https://ha.example.org/local/frn'; wget --no-check-certificate -O frnraclientupdater.sh "$url/frnraclientupdater.sh" && sudo env SERVER_BASE_URL="$url" bash ./frnraclientupdater.sh --insecure
   ```

   `--no-check-certificate` vale solo per `wget`. `--insecure` (oppure `CURL_INSECURE=true` passato a `sudo env`) vale per archivio e checksum; il download del runtime .NET continua a verificare TLS. Usa questa eccezione solo per il tuo feed privato: senza verifica TLS, anche il checksum può essere sostituito insieme al pacchetto.

In alternativa, `Scripts\publishClient.cmd utente@host:/percorso/client/ linux-arm64` esegue il deploy diretto via SCP senza sovrascrivere `appsettings.json` sul dispositivo. Usa il RID adatto al nodo; configura `appsettings.json` a partire dal modello e predisponi il runtime .NET 10 e i permessi di esecuzione di `start.sh`.

## Configurazioni e Git

- Per scegliere **AlterFRN** o **FrnNet** per ogni istanza, consulta la [configurazione delle istanze FRN](DOCS.md#selezione-del-client-frn-108). Aggiorna il client Armbian prima di attivare FrnNet.
- Il profilo reale `Scripts\deploy.client.local.json` e gli `appsettings.Local.json` sono ignorati da Git. Gli output `.artifacts`, `bin`, `obj` e `.vs` non vanno versionati.
- Per avviare da sorgente, usa come directory di lavoro quella del progetto. Il client legge `FrnRA.Client/appsettings.Local.json` se presente; il server può leggere `FrnRA.Server/appsettings.Local.json` con una sezione `Mqtt`. Nell'add-on imposta MQTT dalla UI, non nei sorgenti. I file locali non sono inclusi nei pacchetti o nell'immagine del server.
- Prima di pubblicare, ruota eventuali credenziali MQTT che erano già in chiaro e aggiornale su Home Assistant e sui nodi Armbian.