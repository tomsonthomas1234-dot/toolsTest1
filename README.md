# Strumenti di Precursori

Script e banchi di prova per il server di gioco, il web API e il client Unity.
Tutti si invocano **sempre allo stesso modo, senza argomenti**: è una scelta, non
una limitazione. Un comando che cambia forma a ogni uso costringe ad autorizzarlo
ogni volta, e "consenti sempre" non serve a niente.

## Uso quotidiano

| comando | cosa fa |
|---|---|
| `build.ps1` | ferma il server, compila `shared`, game server e web API, e se Unity è chiuso lancia `BatchVerify` sul client; l ultima riga dice "client verificato", "CLIENT CON PROBLEMI" o "CLIENT NON VERIFICATO" (Unity aperto, Unity che non parte, client che non compila) |
| `run.ps1` | avvia web API e game server veri, fermando prima le istanze vere già attive; non fa niente se stanno girando le prove |
| `casa.ps1` | accende lo stack di produzione in Docker su questo PC, per giocare da casa con gli amici (`produzione/.env` obbligatorio), col servizio che aggiorna il nome DuckDNS se in `.env` ci sono le sue due righe; si rifiuta se girano `run.ps1` o le prove. Vedi `produzione/LEGGIMI.md`, "Giocare da casa" |
| `casa-stop.ps1` | lo spegne, lasciando mondo e account nei volumi (mai `down -v`) |
| `salute.ps1` | dice in una riga se lo stack di casa sta bene: gioco (tick che gira), accesso, ultimo backup; esce con 1 se qualcosa non va. Non accende né riavvia niente |
| `bot.ps1` | accende un server di prova a parte (gioco 27016, accesso 5081, mondo `precursori-bot`) con tre bot e apre il gioco già puntato lì, anche col server di casa acceso. I bot obbediscono alla chat: `bot aiuto`. Ctrl+C spegne tutto; `-Quanti 5`, `-Admin Nome`, `-SenzaClient`, `-Prova` (la prova automatica) |
| `client-windows.ps1` | con Unity chiuso, la build Windows del client in `client-unity/PersecutoriCLient/Build/Windows` (con `server.txt` su 127.0.0.1, per `run.ps1`) e lo zip da mandare agli amici in `distribuzione/Precursori-windows.zip`, con un `LEGGIMI.txt` e un `server.txt` che punta al nome DuckDNS di `produzione/.env` (`DUCKDNS_DOMINIO`), se c è. L indirizzo si cambia poi in `server.txt` accanto a `Precursori.exe`, senza rifare la build |
| `docker-sblocca.ps1` | quando Docker Desktop non parte ("Inference manager ... dockerInference: The file cannot be accessed by the system"): lo chiude, sposta da parte `%LOCALAPPDATA%\Docker\run` e `docker-secrets-engine` (rinominate `.bloccato-<data-ora>`, niente cancellato), lo riaccende, aspetta fino a 3 minuti e riaccende i container di sviluppo; se Docker risponde già riaccende solo i container. Mai reset né volumi toccati. Va lanciato da un PowerShell normale: dalla shell dell'app di Claude le cartelle rinominate le vedrebbe solo l'app |
| `ship.ps1` | committa e pusha i repository che hanno modifiche **e** un messaggio pronto in `msg/` |

`ship.ps1` legge i messaggi da `msg/<repo>.txt` e cancella il file a commit
riuscito: un messaggio esiste solo fra il momento in cui lo si scrive e quello in
cui parte.

### `run.ps1` e le prove

Server vero e server delle prove usano le stesse porte, quindi non possono
girare insieme. `regole.ps1` e `bench.ps1` scrivono, finché girano,
`regole.lock` o `bench.lock` con il loro PID: se `run.ps1` ne trova uno vivo
dice chi sta girando e non avvia niente. Un lucchetto rimasto da un giro
interrotto si riconosce (il PID è morto o è di un altro processo) e viene tolto.
In più i processi delle prove portano `--Prove=regole` o `--Prove=bench` nella
riga di comando, e `run.ps1` ferma solo quelli senza.

Le prove, invece, fermano anche il server vero e non lo riaccendono: finito un
giro, per tornare a giocare si lancia `run.ps1`.

### Gli agenti e i server

Il server vero lo accende Tommaso quando vuole giocare. Gli agenti non lo
accendono e a fine giro non lasciano niente acceso: le prove (`regole.ps1`,
`bench.ps1`) avviano i loro server e li spengono da sole quando finiscono.

Un processo avviato da un agente con `Start-Process` resta nel *job* di
Windows della sua shell: quando il comando viene fermato, o la sessione
dell'agente si chiude, Windows lo chiude. Per questo il server acceso da un
agente "si spegneva da solo". Va bene così, ed è voluto (decisione del 4
novembre, notte).

## Prove

| comando | cosa misura |
|---|---|
| `regole.ps1` | che il server **dica di no quando deve e ricordi quando deve** — nove controlli |
| `regole-docker.ps1` | le stesse prove, contro lo stack di produzione in Docker (`produzione/`), acceso e buttato via a ogni giro; in più backup, stack buttato via coi volumi e ripristino |
| `casa-prova.ps1` | `casa.ps1` e `casa-stop.ps1` due volte di fila su un progetto Docker a parte con valori a caso: rifiuti, accensione, spegnimento, mondo e account che restano, `salute.ps1` sano e poi con web API, game server o backup giù, DuckDNS con nome e token finti (esito scritto, token mai nei log) |
| `client-windows-prova.ps1` | la build fatta da `client-windows.ps1` parte da sola (`-provaconnessione`), legge `server.txt` ed entra: nel server di sviluppo avviato lì sul mondo di prova (con un indirizzo e con un nome), con una porta sbagliata (deve dire "irraggiungibile") e nello stack di `casa.ps1` su un progetto Docker a parte. Si rifiuta se è acceso un server o girano le prove |
| `bench.ps1` | quanto costa il server sotto carico: 200 client, snapshot interi contro differenziali |
| `ispeziona.ps1` | cosa c'è costruito nel mondo vero, e chi possiede quali settori. Non modifica nulla |

`regole.ps1` gira su **un mondo separato**, azzerato a ogni giro. Serve a due
cose: non sporcare la partita vera — è già successo, uno stendardo di prova aveva
rivendicato un settore — e restare ripetibile, perché una prova che eredita lo
stato della precedente passa o fallisce a seconda di quante volte l'hai lanciata.

## Il resoconto del mondo

Il server raccoglie, dentro il salvataggio del mondo, chi si collega ogni giorno,
i rituali (e di chi era la terra), i riti del santuario e le carestie, senza nomi
di giocatori. Per leggerlo, con Docker acceso, dalla cartella del game server:

```
dotnet run --no-build -- --report
```

Legge l'ultimo salvataggio senza avviare il gioco. In gioco, il comando admin
`resoconto` dà i conti in una riga.

## Carico

`bench.ps1` misura le due modalità **di fila nella stessa sessione**. Due misure
prese in momenti diversi, con la macchina in stati diversi, non si confrontano: è
proprio questo che aveva reso sbagliata la prima conclusione sui differenziali.

## Amministrazione

`password.ps1 [nome]` imposta la password di un account. Va lanciato **da una
persona**: la password si digita e basta, non passa da argomenti — finirebbe
nella cronologia della shell — non compare a schermo e non finisce in nessun log.

## Se PowerShell rifiuta di eseguirli

Senza cambiare le impostazioni del sistema, per una singola esecuzione:

```
powershell -ExecutionPolicy Bypass -File C:\precursori\tools\build.ps1
```

I due progetti C# (`loadtest`, `password`) si possono anche lanciare
direttamente dal loro eseguibile, senza passare dagli script.

## Produzione

`produzione/` contiene lo stack per un server Linux: Dockerfile di game server e
web API, `docker-compose.yml` senza password di ripiego, `.env.esempio`, e il
servizio `backup` (`backup.sh`: un backup al giorno, tenuto 7 giorni, e il
ripristino).
Istruzioni passo passo in `produzione/LEGGIMI.md`.
