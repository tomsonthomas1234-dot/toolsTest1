# Precursori su un server Linux

Questa cartella mette in piedi tutto quello che serve per giocare da fuori:
game server, web API, Postgres e MinIO, ognuno nel suo container. Redis non
c'è: oggi né il server né la web API lo usano.

| file | cosa fa |
|---|---|
| `docker-compose.yml` | lo stack di produzione |
| `.env.esempio` | i valori da scegliere: password, segreto, amministratore |
| `Dockerfile.gameserver`, `Dockerfile.webapi` | come si costruiscono i due programmi |
| `sql/` | le tabelle create al primo avvio (copia di `bootstrap/00_infra/sql`) |
| `backup.sh` | backup giornaliero e ripristino del mondo (servizio `backup`) |
| `docker-compose.prove.yml` | solo per `regole-docker.ps1`, mai in produzione |

È separato da `bootstrap/00_infra/docker-compose.yml`, quello di sviluppo:
lì le password sono scritte nel file e le porte dei database sono aperte a
tutti. Qui nessuna password ha un valore di ripiego, i database non sono
raggiungibili da fuori e il game server parte con `Server:ProductionChecks`
acceso, quindi si rifiuta di aprire col segreto di sviluppo.

## Passo passo

Su una macchina Linux appena noleggiata (Ubuntu o Debian), da un utente con
`sudo`.

### 1. Docker

Dalla guida ufficiale (docs.docker.com, "Install Docker Engine" per la propria
distribuzione), installare **Docker Engine** e il plugin **compose**. Poi
controllare:

```bash
docker --version
docker compose version
```

### 2. Il codice, con le stesse cartelle del PC

Il server e la web API puntano a `shared` per percorso relativo: i repository
vanno messi negli stessi posti che hanno in `C:\precursori`. Il client non
serve.

```bash
sudo mkdir -p /opt/precursori && sudo chown $USER /opt/precursori
cd /opt/precursori
git clone https://github.com/tomsonthomas1234-dot/sharedTest1.git bootstrap/01_shared/src/Precursori.Shared
git clone https://github.com/tomsonthomas1234-dot/serverTest1     bootstrap/02_gameserver/src/Precursori.GameServer
git clone https://github.com/tomsonthomas1234-dot/webapiTest1.git bootstrap/05_webapi/src/Precursori.WebApi
git clone https://github.com/tomsonthomas1234-dot/toolsTest1.git  tools
```

Se i repository sono privati, git chiede di autenticarsi: serve un token di
GitHub con accesso in sola lettura, o una chiave di deploy per ciascuno.

### 3. I valori di produzione

```bash
cd /opt/precursori/tools/produzione
cp .env.esempio .env
chmod 600 .env
nano .env
```

Riempire ogni riga. Per password e segreto:

```bash
openssl rand -hex 32
```

Il file `.env` non si committa mai (è in `.gitignore`) e resta solo su quella
macchina. Tenerne una copia in un posto sicuro: senza `POSTGRES_PASSWORD` e
`MINIO_PASSWORD` non si rientra nei dati.

### 4. Accendere

```bash
docker compose --env-file .env up -d --build
```

La prima volta scarica le immagini e compila: qualche minuto. Poi:

```bash
docker compose ps
docker compose logs -f gameserver
```

Il server è pronto quando nel log compare `UDP started on port 27015`. Se
invece compare `ProductionChecks e acceso ma la configurazione e ancora da
sviluppo`, il messaggio dice cosa manca.

I container ripartono da soli dopo un crash o un riavvio della macchina
(`restart: unless-stopped`).

Game server e web API hanno un controllo di salute: in `docker compose ps`
compaiono come `healthy` o `unhealthy`. Il game server è sano se il tick gira
(ogni 5 secondi riscrive un segnale di vita, `/tmp/precursori-vivo` nel
container); la web API se `/health` risponde. Docker riavvia un container
**morto**, non uno `unhealthy`: per questo il game server, se il tick resta
fermo per un minuto, esce da solo (nel log `[SALUTE] il tick e' fermo da N s
... esco`) e Docker lo riaccende dall'ultimo salvataggio. Si perde quello che
è successo dopo l'ultimo salvataggio (pochi secondi prima del blocco). Il
minuto si cambia con `Server__RiavvioTickFermoS` (0 lo spegne). La web API
bloccata invece resta lì finché qualcuno non la riavvia a mano; a mano si
può riavviare anche il game server:

```bash
docker compose --env-file .env restart gameserver
```

### 5. Aprire le porte

Solo queste due, nient'altro:

- **27015 UDP** — il gioco
- **5080 TCP** — accesso e registrazione (web API)

Sia nel firewall della macchina (per esempio `sudo ufw allow 27015/udp` e
`sudo ufw allow 5080/tcp`) sia, se c'è, nel pannello del fornitore.
Attenzione: Docker apre le porte pubblicate anche scavalcando `ufw`. Per
questo nel `docker-compose.yml` sono pubblicate solo queste due.

Controllo da fuori, dal PC:

```
curl http://<indirizzo-del-server>:5080/health
```

### 6. Aggiornare

```bash
cd /opt/precursori
for r in bootstrap/01_shared/src/Precursori.Shared bootstrap/02_gameserver/src/Precursori.GameServer bootstrap/05_webapi/src/Precursori.WebApi tools; do git -C $r pull --ff-only; done
cd tools/produzione
docker compose --env-file .env up -d --build
```

Ricostruisce solo quello che è cambiato e riavvia i container toccati.

## Da sapere

- **Il mondo si salva ogni 5 secondi e allo spegnimento** (S4). Con
  `docker compose stop` (o Ctrl+C sul PC) il server ferma il gioco, fa un
  ultimo salvataggio ed esce, dentro i 30 secondi di `stop_grace_period`; nel
  log compare `[SPEGNIMENTO] mondo salvato`. Un processo ucciso di colpo
  (`docker kill`, PC che si spegne senza preavviso) perde ancora fino a 5
  secondi.
- **Backup:** uno al giorno, da solo (vedi "Backup e ripristino" qui sotto).
  I dati stanno nei volumi Docker `precursori_pg_data` e
  `precursori_minio_data`: `docker compose down -v` **li cancella**, non
  usarlo mai qui.
- **MinIO** usa il suo utente principale anche come chiave del game server.
  Per una alpha chiusa basta; più avanti conviene un utente dedicato con
  accesso al solo secchio `precursori`.
- **Il traffico della web API è in chiaro (HTTP).** Le password viaggiano
  leggibili fino al server. Prima di aprire a chi non si conosce serve HTTPS
  (un proxy come Caddy davanti alla porta 5080, con un dominio).
- **Il segreto (`AUTH_SECRET`)** è lo stesso per web API e game server.
  Cambiarlo fa scadere tutti gli accessi.

## Backup e ripristino

Il servizio `backup` dello stack parte insieme agli altri e fa un backup
appena acceso (se l'ultimo ha più di un giorno), poi uno al giorno. Tiene gli
ultimi 7 giorni e cancella i più vecchi, ma mai l'ultimo. Lo script è
`backup.sh`, accanto a questo file.

Ogni backup è una cartella `precursori-AAAAMMGG-HHMMSS` (ora UTC) dentro
`BACKUP_DIR` (nel `.env`; senza, `produzione/backup`, ignorata da git), con il
database intero (account e indice dei salvataggi) e i file di MinIO (i
salvataggi del mondo). Su un server vero conviene copiarla anche altrove, su
un altro disco o un'altra macchina: un backup sullo stesso disco non salva da
un disco rotto.

Da questa cartella:

```bash
# un backup subito
docker compose --env-file .env exec backup sh /script/backup.sh adesso
# quelli che ci sono
docker compose --env-file .env exec backup sh /script/backup.sh elenco
```

Ripristinare (il mondo torna com'era al momento del backup; quello che è
successo dopo si perde). Game server, web API e MinIO vanno fermati prima,
Postgres resta acceso:

```bash
docker compose --env-file .env stop gameserver webapi backup minio
docker compose --env-file .env run --rm --no-deps backup ripristina
docker compose --env-file .env up -d
```

Senza nome ripristina l'ultimo backup completo; per uno preciso si aggiunge il
nome: `... backup ripristina precursori-20261214-030000`. Il ripristino
funziona anche su uno stack appena creato, coi volumi vuoti: si accende solo
Postgres (`up -d postgres`) e poi si ripristina come sopra.

Da sapere: i salvataggi del mondo in MinIO oggi non si cancellano mai, quindi
ogni backup è un po' più grande del precedente.

`regole-docker.ps1` lo prova a ogni giro: backup, stack buttato via coi suoi
volumi, ripristino, e le stesse verifiche della persistenza.

## Giocare da casa

Per la partita di prova (fase 1 di `decisioni/server.md`) lo stesso stack gira
sul PC di casa, con un mondo suo nei volumi Docker del progetto `precursori`,
separato dal mondo di sviluppo. Mai `run.ps1` per giocare con gli amici: ha le
password di sviluppo.

Prima volta: preparare `produzione\.env` copiando `.env.esempio` (passo 3 dei
"Passi di Tommaso"; per password e segreto, in PowerShell,
`-join ((1..32) | % { '{0:x2}' -f (Get-Random -Max 256) })`).

Accendere:

```
& C:\precursori\tools\casa.ps1
```

Si rifiuta se manca `.env`, se Docker è spento, se sta girando il server di
`run.ps1` o le prove (`regole.ps1`, `bench.ps1`, `regole-docker.ps1`): usano
le stesse porte. Aspetta che game server e web API rispondano, dice se ha
ricaricato il mondo salvato, e stampa l'indirizzo pubblico di casa, il nome
DuckDNS con l'esito del primo aggiornamento (vedi sotto) e i due comandi
`New-NetFirewallRule` per il firewall di Windows, **senza lanciarli**: vanno
lanciati una volta sola, a mano, in un PowerShell da amministratore.

Il nome DuckDNS: con le righe `DUCKDNS_DOMINIO` e `DUCKDNS_TOKEN` in `.env`
(vedi `.env.esempio`; il nome senza `.duckdns.org`, il token dalla pagina di
duckdns.org), `casa.ps1` accende anche il servizio `duckdns` (profilo `casa`
del `docker-compose.yml`), che dice a DuckDNS l'indirizzo di casa appena parte
e poi ogni 5 minuti. Senza le due righe lo stack parte lo stesso, senza nome.
Com'è andato l'ultimo aggiornamento:
`docker compose -p precursori -f C:\precursori\tools\produzione\docker-compose.yml --env-file C:\precursori\tools\produzione\.env --profile casa logs duckdns`.
"OK" va bene; "RIFIUTATO (KO)" vuol dire nome o token sbagliati in `.env`. Il
token non compare mai nel log. Sulla macchina remota (fase 2) il profilo non
si accende e il servizio non parte.

Spegnere:

```
& C:\precursori\tools\casa-stop.ps1
```

Ferma i container e lascia i volumi: alla prossima accensione il mondo e gli
account sono quelli di prima. **Mai `docker compose down -v`**: cancella il
mondo. Allo spegnimento il server salva il mondo (S4): si perdono al massimo
gli ultimi secondi solo se il PC si spegne di colpo.

Sta bene? Una riga, con gioco, accesso e ultimo backup:

```
& C:\precursori\tools\salute.ps1
```

Per esempio `SALUTE OK: gioco ok (tick 1338), accesso ok, ultimo backup 3 h fa (12K)`.
Se qualcosa non va la riga comincia con `SALUTE: n PROBLEMI` e dice cosa
(`gioco BLOCCATO` vuol dire acceso ma col tick fermo: entro un minuto esce e
riparte da solo; se resta così, riavviarlo a mano), ed esce con
codice 1, così si può usare anche da un'attività pianificata.

Da sapere:

- Acceso con `casa.ps1`, lo stack riparte da solo se riparte Docker (anche
  dopo un riavvio del PC), finché non lo si spegne con `casa-stop.ps1`. Mentre
  è acceso, `run.ps1` e le prove non trovano libera la porta 27015: prima di
  tornare a sviluppare, spegnerlo.
- La prova di questi due script è `& C:\precursori\tools\casa-prova.ps1`:
  accende e spegne due volte un progetto a parte (`precursori-prova-casa`) con
  valori generati a caso, mai il `.env` vero, e alla fine lo butta via.

Il client da mandare agli amici (compito A6), con Unity chiuso:

```
& C:\precursori\tools\client-windows.ps1
```

Fa la build Windows e prepara `tools\distribuzione\Precursori-windows.zip`,
con un `LEGGIMI.txt` per chi gioca e un `server.txt` che punta al nome
DuckDNS scritto in `.env` (`DUCKDNS_DOMINIO`, con `GAME_PORT` e
`WEBAPI_PORT`; nient'altro del `.env` viene letto). Senza il nome lo zip
punta a 127.0.0.1 e lo script avvisa: così non va mandato. Il gioco legge
`server.txt` (accanto a `Precursori.exe`) a ogni avvio: per cambiare server
basta cambiare la riga `server`, senza rifare la build. La prova è
`& C:\precursori\tools\client-windows-prova.ps1`.

## Provarlo su questo PC

```
& C:\precursori\tools\regole-docker.ps1
```

Costruisce e accende lo stesso stack come progetto Docker a parte, con
password generate a caso, fa girare le prove di `regole.ps1` contro quello
(compreso un riavvio del container, il salvataggio allo spegnimento con
`docker compose stop` e una sonda dentro, e il rifiuto del segreto di sviluppo), poi
spegne e cancella tutto. Non tocca i container di sviluppo né il mondo vero.
