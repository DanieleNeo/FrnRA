# Changelog

## 1.0.10

- Il pulsante **Reboot** arresta le sessioni AlterFRN e Frn.Net in esecuzione e gestite dal client Armbian prima di chiuderlo. Se una sessione non si arresta, il riavvio viene annullato.
- I processi FRN non gestiti dal client non vengono terminati. Le sessioni arrestate non ripartono automaticamente.
- Per applicare la correzione occorre aggiornare anche il client FrnRA su Armbian: l'aggiornamento dell'app Home Assistant da solo non basta.

## 1.0.9

- Aggiunta l'opzione `insecureTls` per i singoli archivi HTTPS ospitati su server interni con certificato autofirmato. Verifica TLS attiva per impostazione predefinita e cache separata per i download senza verifica.

## 1.0.8

- Aggiunto Frn.Net come alternativa ad AlterFRN, selezionabile per istanza. Il server sincronizza i file del client attivo e quelli comuni.
- Aggiunta la cache separata per backend e URL; resta leggibile la cache AlterFRN preesistente.

## 1.0.7

- Corretto lo switch **Logging**: usa un topic di stato distinto da quello del sensore Log, senza cambiare l'identificativo dell'entità.

## 1.0.6

- Migliorato il ripristino di configurazioni Discovery, disponibilità e stati MQTT dopo il riavvio di Home Assistant o del broker.