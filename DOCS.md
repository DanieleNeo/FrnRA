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
