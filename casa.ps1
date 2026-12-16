# Accende lo stack di produzione su questo PC, per giocare da casa con gli
# amici (fase 1 di decisioni/server.md). Invocazione sempre identica:
#
#   & C:\precursori\tools\casa.ps1
#
# Per spegnerlo: & C:\precursori\tools\casa-stop.ps1
#
# Non e run.ps1: quello accende il server di sviluppo, con le password di
# sviluppo, e aperto su internet chiunque potrebbe firmarsi un token da
# amministratore. Questo accende produzione\docker-compose.yml con i valori di
# produzione\.env (che prepara Tommaso, gli agenti non lo toccano), in un mondo
# suo, nei volumi Docker del progetto "precursori", separato dal mondo di
# sviluppo.
#
# Si rifiuta di partire:
#   - se manca produzione\.env;
#   - se Docker non risponde;
#   - se sta girando il server di run.ps1, di regole.ps1 o di bench.ps1, o
#     qualcos'altro tiene la porta del gioco: e la stessa, 27015.
#
# Non apre niente da solo: stampa l'indirizzo pubblico, il nome DuckDNS (se
# c'e in .env) e i comandi per il firewall di Windows, da lanciare a mano come
# amministratore.
#
# Se in .env ci sono DUCKDNS_DOMINIO e DUCKDNS_TOKEN accende anche il servizio
# "duckdns" (profilo "casa" del docker-compose.yml, compito S3), che tiene il
# nome aggiornato con l'indirizzo di casa ogni 5 minuti, e dice com'e andato il
# primo aggiornamento. Senza le due righe lo stack parte lo stesso, senza.
#
# Solo per casa-prova.ps1: con PRECURSORI_CASA_ENV e PRECURSORI_CASA_PROGETTO
# nell'ambiente usa un altro file di valori e un altro progetto Docker, cosi
# la prova non tocca mai il .env vero ne i volumi veri. A mano non servono.

$ErrorActionPreference = "Continue"
$root = "C:\precursori"
$prod = "$root\tools\produzione"
$log  = "$root\tools\logs"
New-Item -ItemType Directory -Force -Path $log | Out-Null

$envFile  = "$prod\.env"
$progetto = "precursori"
$prova    = $false
if ($env:PRECURSORI_CASA_ENV) {
    if (-not $env:PRECURSORI_CASA_PROGETTO -or $env:PRECURSORI_CASA_PROGETTO -eq "precursori") {
        Write-Output "PRECURSORI_CASA_ENV senza un PRECURSORI_CASA_PROGETTO diverso da 'precursori': non tocco lo stack vero. Mi fermo."
        exit 1
    }
    $envFile  = $env:PRECURSORI_CASA_ENV
    $progetto = $env:PRECURSORI_CASA_PROGETTO
    $prova    = $true
    Write-Output "(prova: progetto Docker '$progetto', valori da un file di prova)"
}

# $profili si decide piu sotto, letto il file dei valori: "--profile casa"
# solo se c'e DuckDNS.
$profili = @()
function Compose {
    & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile @script:profili @args
}

# Una riga del file dei valori, senza mai stampare le altre (ci sono le password).
function Valore([string]$nome, [string]$ripiego) {
    $riga = Get-Content $envFile -ErrorAction SilentlyContinue |
        Where-Object { $_ -match "^\s*$nome\s*=" } | Select-Object -Last 1
    if (-not $riga) { return $ripiego }
    $v = ($riga -replace "^\s*$nome\s*=", "").Trim().Trim('"')
    if ($v) { return $v } else { return $ripiego }
}

# ---- controlli prima di accendere ------------------------------------------
if (-not (Test-Path $envFile)) {
    Write-Output "Manca $envFile."
    Write-Output "Va preparato copiando produzione\.env.esempio e riempiendo ogni riga (passo 3 di"
    Write-Output "decisioni\server.md, 'Passi di Tommaso'). Non accendo niente."
    exit 1
}

& docker info --format "{{.ServerVersion}}" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Output "Docker non risponde: lancia tools\docker-sblocca.ps1 e riprova. Non accendo niente."
    exit 1
}

# Le prove in corso, come in run.ps1: il lucchetto ha il PID e l'ora in cui
# quel processo e nato, cosi un lucchetto rimasto da un giro interrotto non
# blocca per sempre.
foreach ($nome in @("regole", "bench")) {
    $lock = "$root\tools\$nome.lock"
    if (-not (Test-Path $lock)) { continue }
    $righe = @(Get-Content $lock -ErrorAction SilentlyContinue)
    if ($righe.Count -ge 2) {
        $p = Get-Process -Id ([int]$righe[0]) -ErrorAction SilentlyContinue
        if ($p -and $p.StartTime.ToString("o") -eq $righe[1]) {
            Write-Output "$nome.ps1 sta girando (PID $($righe[0])) e usa la stessa porta: non accendo niente."
            Write-Output "Riprova quando ha finito."
            exit 1
        }
    }
}

$suPc = @(Get-Process -Name "Precursori.GameServer", "Precursori.WebApi" -ErrorAction SilentlyContinue)
if ($suPc.Count -gt 0) {
    Write-Output "Sta girando il server sul PC (run.ps1 o le prove): $(($suPc | ForEach-Object { "$($_.ProcessName) PID $($_.Id)" }) -join ', ')."
    Write-Output "Usa le stesse porte. Chiudilo prima (o aspetta che finiscano le prove). Non accendo niente."
    exit 1
}

# DuckDNS (S3): servono tutte e due le righe.
$duck      = Valore "DUCKDNS_DOMINIO" ""
$duckToken = Valore "DUCKDNS_TOKEN" ""
$conDuck   = [bool]($duck -and $duckToken)
if ($conDuck) {
    $profili = @("--profile", "casa")
} else {
    # Tolte le righe da .env, il servizio acceso una volta prima non deve
    # restare a girare da solo.
    & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile --profile casa rm -s -f duckdns 2>&1 | Out-Null
}

$portaGioco = [int](Valore "GAME_PORT" "27015")
$portaWeb   = [int](Valore "WEBAPI_PORT" "5080")

# Se lo stack e gia acceso le porte sono sue: si rilancia "up", che non tocca
# quello che non e cambiato. Altrimenti le porte devono essere libere (puo
# tenerle per esempio lo stack di regole-docker.ps1).
$giaAcceso = @(Compose ps --status running --services 2>$null) -contains "gameserver"
if (-not $giaAcceso) {
    $udp = @(Get-NetUDPEndpoint -LocalPort $portaGioco -ErrorAction SilentlyContinue)
    $tcp = @(Get-NetTCPConnection -LocalPort $portaWeb -State Listen -ErrorAction SilentlyContinue)
    if ($udp.Count -gt 0 -or $tcp.Count -gt 0) {
        $chi = @($udp + $tcp | ForEach-Object { (Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName } | Sort-Object -Unique) -join ", "
        Write-Output "La porta $portaGioco (UDP) o $portaWeb (TCP) e gia occupata (da: $chi)."
        Write-Output "Forse girano le prove in Docker (regole-docker.ps1). Non accendo niente."
        exit 1
    }
}

# ---- accendere -------------------------------------------------------------
Write-Output "=== accendo lo stack di produzione (la prima volta compila: qualche minuto)"
$da = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
Compose up -d --build 2>&1 | Out-File "$log\casa-up.log" -Encoding utf8
if ($LASTEXITCODE -ne 0) {
    Get-Content "$log\casa-up.log" -Tail 8 | ForEach-Object { "  " + $_ }
    Write-Output "LO STACK NON PARTE (log completo: tools\logs\casa-up.log)."
    exit 1
}

# Docker apre la porta appena parte il container, prima che il server dentro
# sia pronto: si guarda il log, solo da quando l'abbiamo acceso.
function Log-Server { Compose logs --no-color --since $da gameserver 2>&1 }

$pronto = $false
$deadline = (Get-Date).AddSeconds(120)
while ((Get-Date) -lt $deadline) {
    if (Log-Server | Select-String -Quiet "UDP started on port") { $pronto = $true; break }
    Start-Sleep -Milliseconds 700
}

$web = $false
$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline) {
    try {
        $r = Invoke-WebRequest -Uri "http://127.0.0.1:$portaWeb/health" -UseBasicParsing -TimeoutSec 2
        if ($r.StatusCode -eq 200) { $web = $true; break }
    } catch { }
    Start-Sleep -Milliseconds 700
}

if (-not $pronto -or -not $web) {
    if (-not $pronto) { Write-Output "Il game server non si e messo in ascolto. Ultime righe:" }
    else { Write-Output "La web API non risponde su /health. Ultime righe del game server:" }
    Log-Server | Select-Object -Last 8 | ForEach-Object { "  " + $_ }
    Write-Output "Lo stack resta acceso per guardarci dentro; per spegnerlo: & C:\precursori\tools\casa-stop.ps1"
    exit 1
}

# Il server scrive "UDP started" prima di aver caricato il mondo (trovato in
# A4a): si aspetta ancora un poco la riga del mondo, per dire quale e.
$mondo = $null
$deadline = (Get-Date).AddSeconds(20)
while ((Get-Date) -lt $deadline) {
    $mondo = Log-Server | Select-String "Loaded world snapshot tick=(\d+)" | Select-Object -Last 1
    if ($mondo) { break }
    Start-Sleep -Milliseconds 700
}

Write-Output ""
Write-Output "Pronto. Gioco: porta $portaGioco (UDP). Accesso: porta $portaWeb (TCP)."
if ($mondo) { Write-Output "Mondo caricato dall'ultimo salvataggio (tick $($mondo.Matches[0].Groups[1].Value))." }
else { Write-Output "Nessun salvataggio caricato: e un mondo nuovo (o il caricamento ci mette piu del solito)." }

# ---- come arrivarci da fuori -----------------------------------------------
Write-Output ""
if ($prova) {
    Write-Output "Indirizzo pubblico: non chiesto (prova)."
} else {
    try {
        $ip = (Invoke-RestMethod -Uri "https://api.ipify.org" -TimeoutSec 5).ToString().Trim()
        Write-Output "Indirizzo pubblico di casa: $ip"
    } catch {
        Write-Output "Indirizzo pubblico: non trovato (internet assente o servizio giu)."
    }
}
if ($duck) {
    if ($duck -notmatch "\.") { $duck = "$duck.duckdns.org" }
    Write-Output "Nome: $duck  (controllo da telefono, wifi spento: http://${duck}:$portaWeb/health)"
}
if ($conDuck) {
    # Il primo aggiornamento parte appena acceso il container: si aspetta la
    # sua riga (il token nel log non c'e, lo toglie duckdns.sh). Senza
    # --since: se il container era gia acceso e non e cambiato, l'ultima riga
    # e l'esito dell'ultimo giro.
    $esitoDuck = $null
    $deadline = (Get-Date).AddSeconds(45)
    while ((Get-Date) -lt $deadline) {
        $esitoDuck = Compose logs --no-color duckdns 2>&1 |
            Select-String "\[DUCKDNS\] .*(aggiornato|RIFIUTATO|non raggiungibile|inattesa|non aggiorno)" |
            Select-Object -Last 1
        if ($esitoDuck) { break }
        Start-Sleep -Milliseconds 700
    }
    if ($esitoDuck) {
        Write-Output "DuckDNS: $($esitoDuck.Line -replace '^.*\[DUCKDNS\]\s*', '')"
    } else {
        Write-Output "DuckDNS: ancora nessuna risposta (piu tardi: docker compose -p $progetto logs duckdns)."
    }
    Write-Output "Il nome si aggiorna da solo ogni 5 minuti finche lo stack e acceso."
} elseif ($duck) {
    Write-Output "Manca DUCKDNS_TOKEN in .env: il nome NON si aggiorna da solo."
} else {
    Write-Output "Nome DuckDNS: non impostato (righe DUCKDNS_DOMINIO e DUCKDNS_TOKEN in .env, vedi .env.esempio)."
}

Write-Output ""
$regolaUdp = "Precursori gioco (UDP $portaGioco)"
$regolaTcp = "Precursori accesso (TCP $portaWeb)"
$mancano = @()
if (-not (Get-NetFirewallRule -DisplayName $regolaUdp -ErrorAction SilentlyContinue)) {
    $mancano += "New-NetFirewallRule -DisplayName `"$regolaUdp`" -Direction Inbound -Protocol UDP -LocalPort $portaGioco -Action Allow"
}
if (-not (Get-NetFirewallRule -DisplayName $regolaTcp -ErrorAction SilentlyContinue)) {
    $mancano += "New-NetFirewallRule -DisplayName `"$regolaTcp`" -Direction Inbound -Protocol TCP -LocalPort $portaWeb -Action Allow"
}
if ($mancano.Count -eq 0) {
    Write-Output "Firewall di Windows: le due porte sono gia permesse."
} else {
    Write-Output "Firewall di Windows: da lanciare una volta sola, in un PowerShell aperto come amministratore"
    Write-Output "(questo script non lo fa da solo):"
    $mancano | ForEach-Object { Write-Output "  $_" }
}
Write-Output "Sul router vanno aperte le stesse due porte verso questo PC (passo 4 di decisioni\server.md)."

Write-Output ""
Write-Output "Lo stack resta acceso anche chiudendo questa finestra, e riparte da solo se riparte Docker."
Write-Output "Per spegnerlo: & C:\precursori\tools\casa-stop.ps1"
exit 0
