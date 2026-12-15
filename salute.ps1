# Dice in una riga se lo stack di produzione sta bene (compito A4b).
# Invocazione sempre identica:
#
#   & C:\precursori\tools\salute.ps1
#
# Guarda lo stack acceso con casa.ps1 (progetto Docker "precursori", valori in
# produzione\.env) e controlla tre cose:
#   - gioco:   il container del game server e acceso e "healthy", cioe il suo
#              segnale di vita e fresco (il tick gira: un server bloccato ma
#              vivo diventa "unhealthy", vedi docker-compose.yml);
#   - accesso: la web API e "healthy" e /health risponde 200 da qui;
#   - backup:  l'ultimo backup completo ha meno di 26 ore.
#
# Esce con 0 se va tutto bene, 1 altrimenti: si puo usare da un'attivita
# pianificata. Non accende, non spegne e non riavvia niente.
#
# Solo per casa-prova.ps1: con PRECURSORI_CASA_ENV e PRECURSORI_CASA_PROGETTO
# nell'ambiente guarda un altro progetto, come casa.ps1.

$ErrorActionPreference = "Continue"
$root = "C:\precursori"
$prod = "$root\tools\produzione"

$envFile  = "$prod\.env"
$progetto = "precursori"
if ($env:PRECURSORI_CASA_ENV) {
    if (-not $env:PRECURSORI_CASA_PROGETTO -or $env:PRECURSORI_CASA_PROGETTO -eq "precursori") {
        Write-Output "PRECURSORI_CASA_ENV senza un PRECURSORI_CASA_PROGETTO diverso da 'precursori': mi fermo."
        exit 1
    }
    $envFile  = $env:PRECURSORI_CASA_ENV
    $progetto = $env:PRECURSORI_CASA_PROGETTO
}

function Compose {
    & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile @args
}

# Una riga del file dei valori, senza mai stampare le altre (ci sono le password).
function Valore([string]$nome, [string]$ripiego) {
    $riga = Get-Content $envFile -ErrorAction SilentlyContinue |
        Where-Object { $_ -match "^\s*$nome\s*=" } | Select-Object -Last 1
    if (-not $riga) { return $ripiego }
    $v = ($riga -replace "^\s*$nome\s*=", "").Trim().Trim('"')
    if ($v) { return $v } else { return $ripiego }
}

function Ferma([string]$perche) {
    Write-Output "SALUTE: NON SO, $perche"
    exit 1
}

if (-not (Test-Path $envFile)) { Ferma "manca produzione\.env: lo stack di casa non e mai stato preparato" }

& docker info --format "{{.ServerVersion}}" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { Ferma "Docker non risponde (Docker Desktop e spento?)" }

# Stato e salute dei container. "docker inspect" e uguale su ogni versione di
# Docker, il json di "compose ps" no.
function Stato([string]$servizio) {
    $id = @(Compose ps -a -q $servizio 2>$null) | Select-Object -First 1
    if (-not $id) { return "assente" }
    $s = & docker inspect --format "{{.State.Status}} {{if .State.Health}}{{.State.Health.Status}}{{else}}-{{end}}" $id 2>$null
    if (-not $s) { return "assente" }
    $p = "$s".Trim() -split " "
    if ($p[0] -ne "running") { return $p[0] }      # exited, paused, restarting, created
    return $p[1]                                     # healthy, unhealthy, starting
}

$problemi = 0
$parti = @()

# ---- gioco -----------------------------------------------------------------
$g = Stato "gameserver"
switch ($g) {
    "healthy" {
        $vivo = "$(Compose exec -T gameserver cat /tmp/precursori-vivo 2>$null)".Trim()
        if ($vivo -match "tick=(\d+)") { $parti += "gioco ok (tick $($Matches[1]))" } else { $parti += "gioco ok" }
    }
    "starting"  { $parti += "gioco IN AVVIO (mondo in caricamento?)"; $problemi++ }
    "unhealthy" { $parti += "gioco BLOCCATO (acceso ma il tick non gira: vedi il log del gameserver)"; $problemi++ }
    "assente"   { $parti += "gioco SPENTO (stack non acceso: casa.ps1)"; $problemi++ }
    default     { $parti += "gioco GIU (container $g)"; $problemi++ }
}

# ---- accesso ---------------------------------------------------------------
$w = Stato "webapi"
$porta = [int](Valore "WEBAPI_PORT" "5080")
$risponde = $false
try {
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$porta/health" -UseBasicParsing -TimeoutSec 5
    $risponde = ($r.StatusCode -eq 200)
} catch { }
if ($w -eq "healthy" -and $risponde)      { $parti += "accesso ok" }
elseif ($w -eq "assente")                 { $parti += "accesso SPENTO"; $problemi++ }
elseif ($w -eq "starting" -and $risponde) { $parti += "accesso ok (controllo di Docker ancora in avvio)" }
elseif ($risponde)                        { $parti += "accesso STRANO (risponde da qui ma Docker lo dice $w)"; $problemi++ }
else                                      { $parti += "accesso GIU (container $w, /health non risponde sulla porta $porta)"; $problemi++ }

# ---- backup ----------------------------------------------------------------
$b = Stato "backup"
if ($b -eq "assente" -or $b -eq "exited") {
    $parti += "backup SPENTO"; $problemi++
} else {
    $ultimo = @(Compose exec -T backup sh /script/backup.sh elenco 2>$null) |
        Where-Object { $_ -match "^precursori-(\d{8}-\d{6})\s+(\S+)\s+completo" } | Select-Object -Last 1
    if (-not $ultimo) {
        $parti += "NESSUN backup completo"; $problemi++
    } else {
        $null = $ultimo -match "^precursori-(\d{8}-\d{6})\s+(\S+)"
        $quando = [datetime]::ParseExact($Matches[1], "yyyyMMdd-HHmmss", $null,
            [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal)
        $ore = [int][math]::Floor(((Get-Date).ToUniversalTime() - $quando).TotalHours)
        # Uno al giorno: 26 ore lasciano il margine del giro orario del servizio.
        if ($ore -lt 26) { $parti += "ultimo backup $ore h fa ($($Matches[2]))" }
        else             { $parti += "backup VECCHIO, l'ultimo e di $ore h fa"; $problemi++ }
    }
}

if ($problemi -eq 0) { Write-Output "SALUTE OK: $($parti -join ', ')"; exit 0 }
Write-Output "SALUTE: $problemi PROBLEMI: $($parti -join ', ')"
exit 1
