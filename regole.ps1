# Prove sulle regole. Invocazione sempre identica:
#
#   & C:\precursori\tools\regole.ps1
#
# Verifica che il server dica di no quando deve, e che ricordi quando deve. Il
# banco di carico misura le prestazioni; questo misura le regole, che e' una
# domanda diversa e piu' facile da dimenticare: un rifiuto mancato non rallenta
# niente, si nota mesi dopo.
#
# Gira su un mondo separato, azzerato a ogni giro.

$ErrorActionPreference = "Continue"
$root = "C:\precursori"
$log  = "$root\tools\logs"
New-Item -ItemType Directory -Force -Path $log | Out-Null

# Segno che le prove stanno girando, per run.ps1: un suo avvio a meta' giro
# fermava il server delle prove e mandava le sonde sul mondo vero. Dentro, il
# PID di questo script e l'ora in cui e' nato, cosi' un lucchetto rimasto da un
# giro interrotto si riconosce. Lo stesso segno, --Prove, va nella riga di
# comando di ogni processo avviato qui: run.ps1 ferma solo quelli senza.
$lucchetto = "$root\tools\regole.lock"
$io = Get-Process -Id $PID
Set-Content -Path $lucchetto -Value @($PID, $io.StartTime.ToString("o")) -Encoding ascii

function Esci([int]$codice) {
    Remove-Item $lucchetto -Force -ErrorAction SilentlyContinue
    exit $codice
}

function Avvia-ServerDiProva([string]$logFile) {
    # Tetto basso ma non nullo: una prova lo riempie apposta, le altre devono
    # restare libere di costruire.
    $env:Server__MaxStructuresPerFaction = "3"
    # Le sonde sono amministratrici solo qui dentro, per poter preparare gli
    # scenari: piantare un muro, erigere uno stendardo, morire su richiesta.
    # Sono variabili d'ambiente di questo processo e non toccano la
    # configurazione vera.
    $env:Server__Admins__0 = "sonda0000"
    $env:Server__Admins__1 = "sonda0001"
    # sonda0002 resta fuori apposta: serve a verificare che senza il titolo i
    # comandi non funzionino. sonda0003 e' dedicata alla persistenza, cosi' il
    # suo zaino non dipende da cosa hanno fatto le altre prove.
    $env:Server__Admins__2 = "sonda0003"
    # Dalla sonda0005 alla sonda0015: le undici del santuario, che devono
    # potersi mettere in fazione e portarsi davanti all'ingresso da sole.
    for ($i = 5; $i -le 15; $i++) { Set-Item "Env:\Server__Admins__$($i - 2)" ("sonda{0:D4}" -f $i) }
    # sonda0004: quella del registro, che fa anche la prova "rituali e rischio"
    # e deve poter leggere e fissare il suo contatore dei rituali.
    $env:Server__Admins__14 = "sonda0004"
    # sonda0016: quella dello spegnimento (S4), solo per darsi il legno.
    $env:Server__Admins__15 = "sonda0016"
    # Mondo separato. Le prove piantano muri e stendardi: senza questo finiscono
    # nel mondo vero, ed e' gia' successo — uno stendardo di prova aveva
    # rivendicato un settore nella partita vera.
    $env:Persistence__MinioBucket = "precursori-prove"

    Start-Process -FilePath "dotnet" -ArgumentList "run","--no-build","--","--Prove=regole" `
        -WorkingDirectory "$root\bootstrap\02_gameserver\src\Precursori.GameServer" `
        -RedirectStandardOutput $logFile `
        -RedirectStandardError  "$log\regole-server.err.log" -WindowStyle Hidden

    Remove-Item Env:\Server__MaxStructuresPerFaction
    Remove-Item Env:\Server__Admins__0
    Remove-Item Env:\Server__Admins__1
    Remove-Item Env:\Server__Admins__2
    for ($i = 3; $i -le 13; $i++) { Remove-Item "Env:\Server__Admins__$i" }
    Remove-Item Env:\Server__Admins__14
    Remove-Item Env:\Server__Admins__15
    Remove-Item Env:\Persistence__MinioBucket

    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline -and
           ((Get-NetUDPEndpoint -LocalPort 27015 -ErrorAction SilentlyContinue | Measure-Object).Count -eq 0)) {
        Start-Sleep -Milliseconds 500
    }
}

function Ferma-Tutto {
    Get-Process -Name "Precursori.GameServer","Precursori.WebApi" -ErrorAction SilentlyContinue |
        ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 1200
}

function Ferma-SoloServer {
    Get-Process -Name "Precursori.GameServer" -ErrorAction SilentlyContinue |
        ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 1200
}

# ---- compilazione ----------------------------------------------------------
#
# Anche il server, non solo le prove.
#
# Il banco lo avvia con --no-build, quindi senza questo passaggio proverebbe il
# codice dell'ultima compilazione invece di quello appena scritto. E' gia
# costato due giri di indagine su un comando che "non funzionava" e che nel
# binario in esecuzione semplicemente non esisteva.
Write-Output "=== build server ==="
Get-Process -Name "Precursori.GameServer","Precursori.WebApi" -ErrorAction SilentlyContinue |
    ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 900
Push-Location "$root\bootstrap\02_gameserver\src\Precursori.GameServer"
$srvOut = dotnet build -v minimal --nologo 2>&1
$srvOk  = $LASTEXITCODE -eq 0
Pop-Location
$srvOut | Select-String -Pattern "error|Errori:|Compilazione" | Select-Object -First 4 |
    ForEach-Object { "  " + $_.Line }
if (-not $srvOk) { Write-Output "  SERVER NON COMPILATO: annullo."; Esci 1 }

Write-Output "=== build prove ==="
Push-Location "$root\tools\loadtest"
$buildOut = dotnet build -c Release -v minimal --nologo 2>&1
$buildOk  = $LASTEXITCODE -eq 0
Pop-Location
$buildOut | Select-String -Pattern "error|Errori:|Compilazione" | Select-Object -First 6 |
    ForEach-Object { "  " + $_.Line }
if (-not $buildOk) { Write-Output "  PROVE NON COMPILATE: annullo."; Esci 1 }

Ferma-Tutto

# Senza Docker non c'e Postgres ne MinIO: le prove fallirebbero tutte, una per
# una, per un motivo solo. Meglio dirlo subito e dire come si rimedia.
& docker info --format "{{.ServerVersion}}" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Output "  Docker non risponde: lancia tools\docker-sblocca.ps1 e riprova. Annullo."
    Esci 1
}

# Mondo di prova azzerato a ogni giro.
#
# Senza, le prove ereditano le strutture di quelle precedenti e smettono di
# essere ripetibili: e' gia' successo che una fazione arrivasse al tetto non per
# quello che faceva la prova, ma per quante volte l'avevamo lanciata. Un esito
# che dipende dalla storia non e' un esito.
#
# La cancellazione tocca SOLO le righe etichettate come mondo di prova. Quelle
# del mondo vero non sono raggiungibili da questa condizione.
docker exec precursori-postgres psql -U postgres -d precursori `
    -c "DELETE FROM world_snapshots WHERE bucket='precursori-prove';" | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Output "  attenzione: non ho potuto azzerare il mondo di prova" }

Start-Process -FilePath "dotnet" -ArgumentList "run","--no-build","--","--Prove=regole" `
    -WorkingDirectory "$root\bootstrap\05_webapi\src\Precursori.WebApi" `
    -RedirectStandardOutput "$log\regole-webapi.log" `
    -RedirectStandardError  "$log\regole-webapi.err.log" -WindowStyle Hidden

Avvia-ServerDiProva "$log\regole-server.log"

# ---- il grosso delle prove -------------------------------------------------
Push-Location "$root\tools\loadtest"
& dotnet run -c Release --no-build -- regole
$esito = $LASTEXITCODE
Pop-Location

# "oltre il limite": il server ha scartato in silenzio i messaggi di una sonda
# oltre i 30 al secondo (P3). Se compare, una prova fallita puo' venire da li'.
Select-String -Path "$log\regole-server.log" -Pattern "\[LIMITI\]|\[ADMIN\] rifiutato|oltre il limite|eccesso di messaggi" |
    Select-Object -Last 4 | ForEach-Object { "  log server: " + $_.Line }

# ---- persistenza attraverso un riavvio -------------------------------------
#
# Il rientro sullo stesso server prova che il giocatore viene messo da parte
# alla disconnessione. Questa prova e' un'altra cosa: che quel deposito arrivi
# fino al disco e torni indietro dopo che il processo e' morto. E' il percorso
# dove i difetti si sono gia' visti in partita, e l'unico modo di verificarlo e'
# spegnere davvero.
Write-Output ""
Write-Output "--- persistenza attraverso un riavvio del server"

Push-Location "$root\tools\loadtest"
& dotnet run -c Release --no-build -- regole prepara
$preparato = $LASTEXITCODE
Pop-Location

if ($preparato -ne 0) {
    Write-Output "  FALLITA: preparazione non riuscita"
    $esito = 1
} else {
    # Il giocatore viene messo da parte alla disconnessione, ma finisce su disco
    # col salvataggio periodico del mondo: si aspetta che ne passi almeno uno.
    Start-Sleep -Seconds 9
    Ferma-SoloServer
    Avvia-ServerDiProva "$log\regole-server2.log"

    Push-Location "$root\tools\loadtest"
    & dotnet run -c Release --no-build -- regole verifica
    $verificato = $LASTEXITCODE
    Pop-Location

    if ($verificato -ne 0) { Write-Output "  FALLITA"; $esito = 1 }
    else { Write-Output "  OK: lo zaino, la posizione, le abilita, l'orda, la roba a terra, il bando e il silenzio hanno superato il riavvio" }
}

# ---- salvataggio allo spegnimento (S4) --------------------------------------
#
# La prova qui sopra aspetta il salvataggio periodico e poi uccide il server.
# Questa spegne come si fa davvero, con Ctrl+C e una sonda ancora dentro, subito
# dopo averle dato del legno: il legno deve esserci dopo la riaccensione, e il
# mondo ricaricato dev'essere proprio quello salvato allo spegnimento (stesso
# tick nei due log), non un salvataggio periodico capitato in mezzo.
Write-Output ""
Write-Output "--- salvataggio allo spegnimento (Ctrl+C)"

Push-Location "$root\tools\loadtest"
& dotnet run -c Release --no-build -- regole spegnimento-prepara
$spento = $LASTEXITCODE
Pop-Location

if ($spento -ne 0) {
    Write-Output "  FALLITA: preparazione o spegnimento non riusciti"
    $esito = 1
    Ferma-SoloServer
} else {
    # Il `dotnet run` che lo aveva lanciato esce subito dopo il server.
    Start-Sleep -Milliseconds 1500
    $salvato = Select-String -Path "$log\regole-server2.log" -Pattern "\[SPEGNIMENTO\] mondo salvato tick=(\d+)" |
        Select-Object -Last 1
    Avvia-ServerDiProva "$log\regole-server3.log"

    Push-Location "$root\tools\loadtest"
    & dotnet run -c Release --no-build -- regole spegnimento-verifica
    $ritrovato = $LASTEXITCODE
    Pop-Location

    $caricato = Select-String -Path "$log\regole-server3.log" -Pattern "Loaded world snapshot tick=(\d+)" |
        Select-Object -First 1
    $tickSalvato  = if ($salvato)  { $salvato.Matches[0].Groups[1].Value }  else { "nessuno" }
    $tickCaricato = if ($caricato) { $caricato.Matches[0].Groups[1].Value } else { "nessuno" }
    Write-Output "  salvato allo spegnimento al tick $tickSalvato, ricaricato il tick $tickCaricato"

    if (-not $salvato) {
        Write-Output "  FALLITA: nel log del server non c'e' il salvataggio allo spegnimento"
        $esito = 1
    } elseif ($tickSalvato -ne $tickCaricato) {
        Write-Output "  FALLITA: il mondo ricaricato non e' quello salvato allo spegnimento"
        $esito = 1
    } elseif ($ritrovato -ne 0) {
        Write-Output "  FALLITA"
        $esito = 1
    } else {
        Write-Output "  OK: spento con Ctrl+C, il legno dato un attimo prima c'e' ancora"
    }
}

# ---- il resoconto del mondo (A1b) ------------------------------------------
#
# "--report" legge l'ultimo salvataggio senza avviare il gioco: qui sul mondo di
# prova, che a questo punto ha ingressi, rituali e carestie.
Write-Output ""
Write-Output "--- resoconto del mondo con --report"
$env:Persistence__MinioBucket = "precursori-prove"
Push-Location "$root\bootstrap\02_gameserver\src\Precursori.GameServer"
# Fino a tre tentativi, ma solo se il mondo non si e' potuto leggere: la
# connessione verso Docker ogni tanto resta appesa sotto il carico delle prove
# (P11, "The operation has timed out"). Un resoconto letto e sbagliato non si
# riprova: quello e' un difetto vero.
for ($tentativo = 1; $tentativo -le 3; $tentativo++) {
    $resoconto = dotnet run --no-build -- --report 2>&1 | Out-String
    $letto = $LASTEXITCODE
    if ($letto -eq 0 -or $resoconto -notmatch "Resoconto non leggibile") { break }
    Write-Output "  resoconto non leggibile al tentativo ${tentativo}: riprovo"
    Start-Sleep -Seconds 3
}
Pop-Location
Remove-Item Env:\Persistence__MinioBucket
Write-Output $resoconto
if ($letto -ne 0 -or $resoconto -notmatch "precursori-prove" -or $resoconto -notmatch "agli altarini [1-9]" -or
    $resoconto -notmatch "4\. Quando e arrivata la carestia" -or $resoconto -notmatch "settimana 1: \d+ giocatori") {
    Write-Output "  FALLITA: il resoconto non dice quello che deve"
    $esito = 1
} else {
    Write-Output "  OK: il resoconto si legge"
}

Ferma-Tutto

# ---- prova a parte: rifiuto di aprire con valori da sviluppo ----------------
#
# Non si puo' verificare da dentro il gioco: la prova e' che il gioco NON parta.
Write-Output ""
Write-Output "--- apertura al pubblico: rifiuta di partire con i valori di sviluppo"

$apLog = "$log\regole-apertura.log"
Remove-Item $apLog -ErrorAction SilentlyContinue
$env:Server__ProductionChecks = "true"
$p = Start-Process -FilePath "dotnet" -ArgumentList "run","--no-build","--","--Prove=regole" `
    -WorkingDirectory "$root\bootstrap\02_gameserver\src\Precursori.GameServer" `
    -RedirectStandardOutput $apLog -RedirectStandardError "$log\regole-apertura.err.log" `
    -WindowStyle Hidden -PassThru
Remove-Item Env:\Server__ProductionChecks

Start-Sleep -Seconds 12
$inAscolto = (Get-NetUDPEndpoint -LocalPort 27015 -ErrorAction SilentlyContinue | Measure-Object).Count -gt 0
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }

Select-String -Path "$log\regole-apertura.err.log","$apLog" -Pattern "APERTURA|ProductionChecks" -ErrorAction SilentlyContinue |
    Select-Object -First 3 | ForEach-Object { "  " + $_.Line.Trim() }

if ($inAscolto) {
    Write-Output "  FALLITA: il server e' partito lo stesso, con il segreto di sviluppo"
    $esito = 1
} else {
    Write-Output "  OK: non si e' aperto"
}

Write-Output ""
if ($esito -eq 0) { Write-Output "PROVE SUPERATE" } else { Write-Output "PROVE FALLITE (codice $esito)" }
Write-Output "Per tornare a giocare: & C:\precursori\tools\run.ps1"
Esci $esito
