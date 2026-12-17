# Le prove sulle regole contro lo stack di produzione in Docker. Invocazione
# sempre identica:
#
#   & C:\precursori\tools\regole-docker.ps1
#
# Accende game server, web API, Postgres e MinIO da produzione\docker-compose.yml,
# come andrebbero su un server Linux, ci fa girare sopra le stesse prove di
# regole.ps1 e poi spegne e butta via tutto.
#
# Lo stack e un progetto Docker a parte (precursori-prove-docker), con i suoi
# volumi: non tocca i container di sviluppo ne il mondo vero, e a ogni giro
# riparte da un mondo vuoto. Password e segreto si generano qui a caso e
# finiscono in un file temporaneo che si cancella alla fine.
#
# Usa le stesse porte del server vero (27015, 5080): come regole.ps1, ferma il
# server vero se e acceso e non lo riaccende.

$ErrorActionPreference = "Continue"
$root = "C:\precursori"
$prod = "$root\tools\produzione"
$log  = "$root\tools\logs"
New-Item -ItemType Directory -Force -Path $log | Out-Null

# Stesso lucchetto di regole.ps1: run.ps1 non deve accendere il server vero
# mentre le sonde girano.
$lucchetto = "$root\tools\regole.lock"
$io = Get-Process -Id $PID
Set-Content -Path $lucchetto -Value @($PID, $io.StartTime.ToString("o")) -Encoding ascii

$progetto = "precursori-prove-docker"
$envFile  = Join-Path $env:TEMP "precursori-prove-docker.env"
# I backup della prova: fuori da Docker, come in produzione, cosi sopravvivono
# al "down -v" della prova di ripristino. Si cancellano alla fine.
$backupDir = Join-Path $env:TEMP "precursori-prove-docker-backup"

function Hex([int]$byte) {
    $b = New-Object byte[] $byte
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    ($b | ForEach-Object { $_.ToString("x2") }) -join ""
}

function Compose {
    & docker compose -p $progetto -f "$prod\docker-compose.yml" -f "$prod\docker-compose.prove.yml" `
        --env-file $envFile @args
}

function Esci([int]$codice) {
    Write-Output ""
    Write-Output "--- spengo e butto via lo stack di prova"
    Compose logs --no-color gameserver 2>&1 | Out-File "$log\regole-docker-server.log" -Encoding utf8
    Compose logs --no-color webapi     2>&1 | Out-File "$log\regole-docker-webapi.log" -Encoding utf8
    Compose down -v --remove-orphans 2>&1 | Out-Null
    Remove-Item $envFile -Force -ErrorAction SilentlyContinue
    Remove-Item $backupDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $lucchetto -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:TEMP "precursori-prove-resoconto.txt.copia") -Force -ErrorAction SilentlyContinue
    Write-Output ""
    if ($codice -eq 0) { Write-Output "PROVE SUPERATE (stack in Docker)" } else { Write-Output "PROVE FALLITE (stack in Docker, codice $codice)" }
    Write-Output "Per tornare a giocare: & C:\precursori\tools\run.ps1"
    exit $codice
}

# Aspetta che il game server dica di essere in ascolto. Sul PC basta guardare
# la porta, qui no: Docker apre la porta appena parte il container, prima che
# il server dentro sia pronto.
function Aspetta-Server([int]$dopoRighe) {
    $deadline = (Get-Date).AddSeconds(120)
    while ((Get-Date) -lt $deadline) {
        $righe = @(Compose logs --no-color gameserver 2>&1 | Select-String "UDP started on port")
        if ($righe.Count -gt $dopoRighe) { return $true }
        Start-Sleep -Milliseconds 700
    }
    return $false
}

# Cosa c'e nel database: account, salvataggi del mondo e l'ultimo. Serve a
# dire se il ripristino ha rimesso proprio il mondo del backup.
function Stato-Mondo {
    $q = "select (select count(*) from accounts) || ' account, ' || count(*) || ' salvataggi, ultimo ' || coalesce(max(object_key), '-') from world_snapshots"
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        $r = (Compose exec -T postgres psql -U precursori -d precursori -tAc $q 2>$null) -join ""
        if ($LASTEXITCODE -eq 0 -and $r) { return $r.Trim() }
        Start-Sleep -Milliseconds 700
    }
    return ""
}

function Aspetta-WebApi {
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        try {
            $r = Invoke-WebRequest -Uri "http://127.0.0.1:5080/health" -UseBasicParsing -TimeoutSec 2
            if ($r.StatusCode -eq 200) { return $true }
        } catch { }
        Start-Sleep -Milliseconds 700
    }
    return $false
}

# ---- prima di accendere ----------------------------------------------------
& docker info --format "{{.ServerVersion}}" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Output "Docker non risponde: lancia tools\docker-sblocca.ps1 e riprova. Non accendo niente."
    Remove-Item $lucchetto -Force -ErrorAction SilentlyContinue
    exit 1
}

Write-Output "=== controllo: senza .env lo stack si rifiuta di partire"
$vuoto = Join-Path $env:TEMP "precursori-prove-docker-vuoto.env"
Set-Content -Path $vuoto -Value "" -Encoding ascii
$cfg = & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $vuoto config 2>&1
$rifiutato = $LASTEXITCODE -ne 0
Remove-Item $vuoto -Force -ErrorAction SilentlyContinue
$esito = 0
if ($rifiutato) {
    $cfg | Select-String "manca" | Select-Object -First 1 | ForEach-Object { "  " + $_.Line.Trim() }
    Write-Output "  OK: senza valori non parte"
} else {
    Write-Output "  FALLITA: e partito senza password"
    $esito = 1
}

Set-Content -Path $envFile -Encoding ascii -Value @(
    "POSTGRES_PASSWORD=$(Hex 24)",
    "MINIO_USER=precursori",
    "MINIO_PASSWORD=$(Hex 24)",
    "AUTH_SECRET=$(Hex 32)",
    "ADMIN=Torak",
    "BACKUP_DIR=$($backupDir -replace '\\', '/')"
)
Remove-Item $backupDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

Write-Output "=== fermo il server vero, se e acceso"
Get-Process -Name "Precursori.GameServer","Precursori.WebApi" -ErrorAction SilentlyContinue |
    ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 900

# Un giro interrotto puo aver lasciato lo stack acceso.
Compose down -v --remove-orphans 2>&1 | Out-Null

Write-Output "=== build prove"
Push-Location "$root\tools\loadtest"
$buildOut = dotnet build -c Release -v minimal --nologo 2>&1
$buildOk  = $LASTEXITCODE -eq 0
Pop-Location
if (-not $buildOk) {
    $buildOut | Select-String "error" | Select-Object -First 4 | ForEach-Object { "  " + $_.Line }
    Write-Output "  PROVE NON COMPILATE: annullo."
    Esci 1
}

Write-Output "=== costruisco e accendo lo stack (puo volerci qualche minuto la prima volta)"
Compose up -d --build 2>&1 | Out-File "$log\regole-docker-up.log" -Encoding utf8
if ($LASTEXITCODE -ne 0) {
    Get-Content "$log\regole-docker-up.log" -Tail 8 | ForEach-Object { "  " + $_ }
    Write-Output "  LO STACK NON PARTE: annullo."
    Esci 1
}
if (-not (Aspetta-WebApi))   { Write-Output "  la web API non risponde su /health"; Esci 1 }
if (-not (Aspetta-Server 0)) { Write-Output "  il game server non si e messo in ascolto"; Esci 1 }
Write-Output "  web API e game server pronti"

# ---- il grosso delle prove -------------------------------------------------
Push-Location "$root\tools\loadtest"
& dotnet run -c Release --no-build -- regole
if ($LASTEXITCODE -ne 0) { $esito = 1 }
Pop-Location

# ---- persistenza attraverso un riavvio del container -----------------------
Write-Output ""
Write-Output "--- persistenza attraverso un riavvio del container del game server"
Push-Location "$root\tools\loadtest"
& dotnet run -c Release --no-build -- regole prepara
$preparato = $LASTEXITCODE
# La verifica cancella il resoconto dopo averlo letto, e qui serve due volte
# (dopo il riavvio e dopo il ripristino): se ne tiene una copia.
$resoconto      = Join-Path $env:TEMP "precursori-prove-resoconto.txt"
$resocontoCopia = "$resoconto.copia"
if (Test-Path $resoconto) { Copy-Item $resoconto $resocontoCopia -Force }
Pop-Location

if ($preparato -ne 0) {
    Write-Output "  FALLITA: preparazione non riuscita"
    $esito = 1
}

# Come in regole.ps1: si aspetta almeno un salvataggio periodico.
Start-Sleep -Seconds 9

# Il riavvio e uno stop e uno start: in mezzo, a game server fermo (cosi non
# salva altro), si fa il backup del mondo appena preparato, che serve alla
# prova del backup qui sotto. Prima un backup finto di otto anni fa, che il
# giro deve togliere. Si fa anche se la preparazione e fallita: il backup non
# dipende da quella.
Compose stop gameserver 2>&1 | Out-Null
Compose exec -T backup sh -c "mkdir -p /backup/precursori-20180101-000000 && date > /backup/precursori-20180101-000000/FATTO && touch -d 2018-01-01 /backup/precursori-20180101-000000" 2>&1 | Out-Null
$backupOut = Compose exec -T backup sh /script/backup.sh adesso 2>&1
$backupOk  = $LASTEXITCODE -eq 0
$backupOut | ForEach-Object { "  backup: $_" }
$statoPrima = Stato-Mondo

Compose start gameserver 2>&1 | Out-Null
if (-not (Aspetta-Server 1)) { Write-Output "  il game server non e ripartito"; Esci 1 }

if ($preparato -eq 0) {
    Push-Location "$root\tools\loadtest"
    & dotnet run -c Release --no-build -- regole verifica
    $verificato = $LASTEXITCODE
    Pop-Location

    if ($verificato -ne 0) { Write-Output "  FALLITA"; $esito = 1 }
    else { Write-Output "  OK: lo zaino, la posizione e l'orda hanno superato il riavvio del container" }
}

# ---- il server bloccato riparte da solo (A4d) -------------------------------
# Il tick si blocca apposta ("bloccatick", solo col segno di prova): il thread
# del tick dorme come in un ciclo infinito, il processo resta vivo. Entro un
# minuto (piu i 5 s del segnale di vita) il server deve uscire da solo, Docker
# riaccenderlo (restart: unless-stopped) e il container tornare sano.
Write-Output ""
Write-Output "--- il server col tick bloccato esce da solo e Docker lo riaccende"
$idGs = "$(Compose ps -q gameserver)".Trim()
$riavviPrima = [int]"$(& docker inspect -f '{{.RestartCount}}' $idGs 2>$null)".Trim()
$udpPrima = @(Compose logs --no-color gameserver 2>&1 | Select-String "UDP started on port").Count
$daBlocco = Get-Date
Push-Location "$root\tools\loadtest"
& dotnet run -c Release --no-build -- admin "bloccatick 240" | Out-Null
Pop-Location

$bloccato = @(Compose logs --no-color gameserver 2>&1 | Select-String "blocco il tick per 240 s").Count -gt 0
if (-not $bloccato) {
    Write-Output "  FALLITA: il comando bloccatick non e arrivato al server"; $esito = 1
} else {
    # Fino a 3 minuti: 60 s di blocco, 5 s del segnale, la riaccensione e il
    # caricamento del mondo.
    $uscito = $false; $ripartito = $false; $riavvi = $riavviPrima
    $deadline = (Get-Date).AddSeconds(180)
    while ((Get-Date) -lt $deadline) {
        $righe = Compose logs --no-color gameserver 2>&1
        $uscito = @($righe | Select-String "il tick e' fermo da \d+ s \(tick \d+\): esco").Count -gt 0
        $riavvi = [int]"$(& docker inspect -f '{{.RestartCount}}' $idGs 2>$null)".Trim()
        $ripartito = @($righe | Select-String "UDP started on port").Count -gt $udpPrima
        if ($uscito -and $riavvi -gt $riavviPrima -and $ripartito) { break }
        Start-Sleep -Seconds 2
    }
    $dopo = [int]((Get-Date) - $daBlocco).TotalSeconds
    if (-not $uscito) {
        Write-Output "  FALLITA: dopo $dopo s il server non ha scritto di uscire col tick fermo"; $esito = 1
    } elseif ($riavvi -le $riavviPrima -or -not $ripartito) {
        Write-Output "  FALLITA: il server e uscito ma Docker non l'ha riacceso (riavvii $riavviPrima -> $riavvi)"; $esito = 1
    } else {
        Write-Output "  OK: uscito da solo e riacceso da Docker in $dopo s (riavvii $riavviPrima -> $riavvi)"
        # Il controllo di salute riparte da "starting": deve tornare sano.
        $salute = ""
        $deadline = (Get-Date).AddSeconds(150)
        while ((Get-Date) -lt $deadline) {
            $salute = "$(& docker inspect -f '{{.State.Health.Status}}' $idGs 2>$null)".Trim()
            if ($salute -eq "healthy") { break }
            Start-Sleep -Seconds 3
        }
        if ($salute -eq "healthy") { Write-Output "  OK: dopo la riaccensione il container e di nuovo sano" }
        else { Write-Output "  FALLITA: dopo la riaccensione il container e '$salute'"; $esito = 1 }
    }
}

# ---- backup e ripristino su uno stack buttato via --------------------------
Write-Output ""
Write-Output "--- backup: si butta via tutto (volumi compresi) e si ripristina dal backup"
if (-not $backupOk) {
    Write-Output "  FALLITA: il backup non e riuscito"
    $esito = 1
} else {
    $elenco = @(Compose exec -T backup sh /script/backup.sh elenco 2>&1)
    $elenco | ForEach-Object { "  elenco: $_" }
    $completi = @($elenco | Select-String "completo").Count
    if (@($elenco | Select-String "20180101").Count -gt 0) {
        Write-Output "  FALLITA: il backup di otto anni fa non e stato tolto"; $esito = 1
    }
    # Uno all'accensione del servizio, uno chiesto qui.
    if ($completi -lt 2) {
        Write-Output "  FALLITA: attesi almeno 2 backup completi (accensione e richiesto), trovati $completi"; $esito = 1
    }

    # Il mondo perso davvero: via container e volumi. Resta solo la cartella
    # dei backup, che e fuori da Docker.
    Compose down -v --remove-orphans 2>&1 | Out-Null
    Compose up -d postgres 2>&1 | Out-Null
    $ripOut = Compose run --rm --no-deps backup ripristina 2>&1
    $ripOk  = $LASTEXITCODE -eq 0
    $ripOut | ForEach-Object { "  ripristino: $_" }
    $statoDopo = Stato-Mondo
    Write-Output "  mondo nel backup:   $statoPrima"
    Write-Output "  mondo ripristinato: $statoDopo"
    if (-not $ripOk) {
        Write-Output "  FALLITA: il ripristino non e riuscito"; $esito = 1
    } elseif ($statoPrima -ne $statoDopo -or $statoPrima -notmatch "msgpack") {
        Write-Output "  FALLITA: il database ripristinato non e quello del backup"; $esito = 1
    } else {
        Compose up -d 2>&1 | Out-Null
        if (-not (Aspetta-WebApi))   { Write-Output "  la web API non risponde dopo il ripristino"; Esci 1 }
        if (-not (Aspetta-Server 0)) { Write-Output "  il game server non riparte dopo il ripristino"; Esci 1 }

        # Il server deve aver caricato proprio l'ultimo salvataggio del
        # backup: il suo nome finisce col tick (world/<data>_<tick>.msgpack).
        $tick = if ($statoPrima -match "_(\d+)\.msgpack") { $Matches[1] } else { "?" }
        # La riga arriva dopo "UDP started": il mondo si carica a server gia
        # in ascolto, e un mondo grande ci mette qualche secondo.
        $caricato = @()
        $deadline = (Get-Date).AddSeconds(90)
        while ($caricato.Count -eq 0 -and (Get-Date) -lt $deadline) {
            $caricato = @(Compose logs --no-color gameserver 2>&1 | Select-String "Loaded world snapshot tick=(\d+)")
            if ($caricato.Count -eq 0) { Start-Sleep -Milliseconds 700 }
        }
        $tickCaricato = if ($caricato.Count -gt 0) { $caricato[0].Matches[0].Groups[1].Value } else { "nessuno" }
        if ($tickCaricato -ne $tick) {
            Write-Output "  FALLITA: il server ha caricato il salvataggio del tick $tickCaricato invece del $tick"; $esito = 1
        } else {
            Write-Output "  OK: il database e quello del backup, account compresi, e il server ha caricato il mondo del tick $tick"
        }

        if ($preparato -eq 0) {
            Push-Location "$root\tools\loadtest"
            if (Test-Path $resocontoCopia) { Copy-Item $resocontoCopia $resoconto -Force }
            & dotnet run -c Release --no-build -- regole verifica
            $verificato = $LASTEXITCODE
            Pop-Location
            if ($verificato -ne 0) { Write-Output "  FALLITA la verifica dopo il ripristino"; $esito = 1 }
            else { Write-Output "  OK: dopo il ripristino lo zaino, la posizione e l'orda sono quelli del backup" }
        } else {
            Write-Output "  verifica delle sonde saltata: la preparazione era fallita"
        }
    }
}

# ---- rifiuto di aprire col segreto di sviluppo -----------------------------
Write-Output ""
Write-Output "--- apertura al pubblico: col segreto di sviluppo il container non parte"
# Staccato e guardato dopo un po': se per errore partisse, un "run" in primo
# piano resterebbe appeso per sempre.
$nome = "$progetto-apertura"
# Senza docker-compose.prove.yml: e lo stack vero, col controllo acceso e senza
# il segno di prova, a doversi rifiutare. Con l'aggiunta il controllo e spento
# e il container partirebbe.
& docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile `
    run -d --no-deps --name $nome -e "Auth__Secret=CAMBIAMI-segreto-di-sviluppo" gameserver 2>&1 | Out-Null
Start-Sleep -Seconds 15
$stato = (& docker inspect -f "{{.State.Running}} {{.State.ExitCode}}" $nome 2>&1) -join " "
& docker logs $nome 2>&1 | Select-String "ProductionChecks" | Select-Object -First 1 |
    ForEach-Object { "  " + $_.Line.Trim() }
& docker rm -f $nome 2>&1 | Out-Null
if ($stato -like "false *" -and $stato -notlike "false 0") {
    Write-Output "  OK: si e rifiutato (stato: $stato)"
} else {
    Write-Output "  FALLITA: stato del container '$stato'"
    $esito = 1
}

Esci $esito
