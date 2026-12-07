# FRN Remote Automation

L'app esegue il server FrnRA e mette in comunicazione Home Assistant e i nodi FRN su Armbian tramite un broker MQTT. Il broker e i client si configurano separatamente.

## Configurazione

1. Prepara la directory con i file di configurazione FRN nel filesystem di Home Assistant. Il percorso predefinito nell'app è `/config/FRN`.
2. Imposta `mqtt.host`, `mqtt.port`, `mqtt.use_tls` e, se richiesti dal broker, `mqtt.username` e `mqtt.password` nella scheda **Configurazione**. Configura i client perché usino lo stesso broker. Per le entità in Home Assistant serve l'integrazione MQTT con Discovery attiva.
3. Avvia l'app e controlla i registri per verificare la connessione e la lettura delle configurazioni FRN.

`filter` seleziona i file osservati, `include_subdirectories` abilita la scansione ricorsiva e `debounce_ms` accorpa le modifiche ravvicinate prima di elaborarle. Per installare e aggiornare il client su Armbian, consulta il [README del repository](https://github.com/DanieleNeo/FrnRA#client-pacchetto-e-installazione-su-armbian).

Al riavvio di Home Assistant, il server recupera la presenza MQTT dei client ancora online e ripubblica la configurazione delle entita. Se si riavvia anche il broker e perde i messaggi conservati, aggiorna anche il client Armbian: alla riconnessione ripubblica gli ultimi stati e disponibilita senza riavviare i processi FRN.

## Aggiornamento alla 1.0.7: switch Logging

Aggiorna sia l'add-on sia il client Armbian. Lo switch **Logging** ora riceve `ON` e `OFF` su `frnra/<istanza>/logging/state`, mentre il sensore **Log** continua a ricevere il JSON su `frnra/<istanza>/log/state`. L'ID dell'entità e il topic di comando `frnra/<istanza>/log/set` non cambiano: non serve ricreare lo switch in Home Assistant.

## Selezione del client FRN (1.0.8)

In `FRN/instances/<istanza>/frn.yaml` puoi dichiarare entrambi i client con i rispettivi URL, ma devi abilitarne esattamente uno. In questo esempio è attivo FrnNet:

```yaml
alterfrn:
  enabled: false
  url: "https://alterfrn.ucoz.ru/C7834/AFRNClient.Linux-armv7.r7834.tgz"
frnnet:
  enabled: true
  url: "https://example.org/Frn.Net-linux-arm.tar.gz"
camera:
  enabled: false
  device: "/dev/video0"
  width: 1280
  height: 720
```

- **AlterFRN:** rinomina `frnconsole.cfg.unix` in `alterfrn.config`. Per migrare senza interrompere le istanze, il vecchio nome è ancora accettato e il vecchio `url` al primo livello seleziona AlterFRN se non ci sono sezioni `alterfrn` o `frnnet`.
- **FrnNet:** aggiorna prima il client FrnRA su Armbian. Salva il YAML operativo di FrnNet come `frnnet.yaml` accanto al manifesto `frn.yaml` dell'istanza. Il file mantiene lo stesso nome sul nodo, che esegue `frn.sh gateway frnnet.yaml --hardware --allow-remote`. Il pacchetto deve contenere `install-frn.sh` alla radice; usa solo artefatti fidati perché lo script viene eseguito sul nodo. Il test PTT di Home Assistant resta disponibile solo per AlterFRN finché non viene definita la mappatura FrnNet.
- Le modifiche alla configurazione del client inattivo sono ignorate; i file comuni continuano a essere distribuiti. Se nessun client o entrambi sono abilitati esplicitamente, il server non distribuisce aggiornamenti per quell'istanza. Il blocco non arresta un processo già in esecuzione sul nodo.
- I pacchetti in cache sono separati per client e URL, sotto `FRN/cache/alterfrn` e `FRN/cache/frnnet`. Non vengono rimossi automaticamente: per distribuire un nuovo pacchetto usa di preferenza un URL versionato oppure cancella a mano la voce corrispondente.

## Archivi HTTPS interni (1.0.9)

Per un archivio su un server interno con certificato autofirmato o con un nome che non corrisponde all'host nell'URL, aggiungi `insecureTls: true` alla sezione del singolo pacchetto nel `frn.yaml` dell'istanza:

```yaml
frnnet:
  enabled: true
  url: "https://192.168.1.10:446/local/frn/Frn.Net-linux-arm.tar.gz"
  insecureTls: true
```

La stessa opzione vale nella sezione `alterfrn`. Di default la verifica TLS rimane attiva. Usa l'eccezione solo per un'origine fidata: senza verifica del certificato qualcuno sulla rete potrebbe sostituire l'archivio. Specifica l'URL finale, perché in questa modalità i redirect non vengono seguiti. La cache di questi download è separata, nella sottocartella `insecure-tls` della cache del client. L'opzione riguarda solo il download del pacchetto FRN da parte del server Home Assistant; non cambia MQTT né l'updater di Armbian.

## Pulsante Reboot

Il pulsante riavvia il client FrnRA su Armbian, non il dispositivo. Prima di chiudersi, il client arresta tutte le sessioni FRN che gestisce e che sono in esecuzione, anche se appartengono a istanze diverse da quella del pulsante. Non termina processi avviati fuori dal client. Se una sessione non si arresta, il client resta in esecuzione e registra l'errore.

Con il cron dell'updater attivo, il client viene rilanciato al giro successivo. Le sessioni fermate rimangono spente: per riavviarle, usa lo switch dell'istanza. Questo comportamento richiede il client Armbian aggiornato insieme alla versione 1.0.10.
