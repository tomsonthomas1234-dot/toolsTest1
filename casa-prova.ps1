# La prova di casa.ps1 e casa-stop.ps1 (compito S2). Invocazione sempre
# identica:
#
#   & C:\precursori\tools\casa-prova.ps1
#
# Accende e spegne due volte lo stack di produzione su questo PC, con un file
# di valori generato qui a caso (mai produzione\.env, quello vero) e in un
# progetto Docker a parte (precursori-prova-casa), coi suoi volumi: non tocca
# lo stack vero ne il mondo di sviluppo. Controlla che:
#   - casa.ps1 si rifiuti senza file di valori e con le prove in corso;
#   - accenda, risponda, e casa-stop.ps1 spenga tutto;
#   - salute.ps1 dica sano lo stack sano, e se ne accorga quando la web API,
#     il game server o il servizio di backup sono giu (A4b);
#   - il mondo e gli account restino fra le due accensioni;
#   - senza le righe DuckDNS lo stack parta senza il servizio duckdns, e con
#     un nome e un token finti (seconda accensione) il servizio parta, provi
#     l'aggiornamento (DuckDNS risponde KO) e scriva l'esito senza il token
#     (compito S3).
# Alla fine butta via i volumi della prova (solo quelli: il nome del progetto
# e scritto qui sotto, non viene da fuori).
#
# Usa le stesse porte del server vero (27015, 5080): se e acceso il server di
# run.ps1 o delle prove, casa.ps1 si rifiuta e la prova fallisce subito.

$ErrorActionPreference = "Continue"
$root = "C:\precursori"
$prod = "$root\tools\produzione"
$progetto = "precursori-prova-casa"
$envFile  = Join-Path $env:TEMP "precursori-prova-casa.env"
# I backup della prova in una cartella sua, svuotata a ogni giro: senza,
# finivano in produzione\backup (quella di ripiego dello stack vero) e un
# backup lasciato da un giro prima faceva fallire "backup appena fatto".
$backupProva = Join-Path $env:TEMP "precursori-prova-casa-backup"
$esito = 0

function Hex([int]$byte) {
    $b = New-Object byte[] $byte
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    ($b | ForEach-Object { $_.ToString("x2") }) -join ""
}

# casa.ps1 e casa-stop.ps1 in un PowerShell a parte, come li lancerebbe
# Tommaso: cosi il loro "exit" non chiude questa prova.
function Lancia([string]$script) {
    $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\tools\$script" 2>&1
    $codice = $LASTEXITCODE
    $out | ForEach-Object { "    | $_" } | Write-Host
    $script:uscita = ($out | Out-String)
    return $codice
}

# --profile casa: cosi anche il servizio duckdns finisce nel "down -v" e nei
# controlli.
function Compose {
    & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile --profile casa @args
}

function DuckAcceso {
    @(& docker ps -q --filter "label=com.docker.compose.project=$progetto" --filter "label=com.docker.compose.service=duckdns" 2>$null).Count -gt 0
}

function Accesi { @(& docker ps -q --filter "label=com.docker.compose.project=$progetto" 2>$null) }

function Controlla([bool]$ok, [string]$cosa) {
    if ($ok) { Write-Output "  OK: $cosa" } else { Write-Output "  FALLITA: $cosa"; $script:esito = 1 }
}

function Fine {
    Write-Output ""
    Write-Output "--- butto via lo stack di prova (solo '$progetto')"
    if (Test-Path $envFile) { Compose down -v --remove-orphans 2>&1 | Out-Null }
    Remove-Item $envFile -Force -ErrorAction SilentlyContinue
    Remove-Item $backupProva -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:\PRECURSORI_CASA_ENV, Env:\PRECURSORI_CASA_PROGETTO -ErrorAction SilentlyContinue
    if ($script:esito -eq 0) { Write-Output "PROVA DI CASA SUPERATA" } else { Write-Output "PROVA DI CASA FALLITA" }
    exit $script:esito
}

$env:PRECURSORI_CASA_PROGETTO = $progetto

# ---- i rifiuti ---------------------------------------------------------------
Write-Output "=== senza file di valori casa.ps1 si rifiuta"
$env:PRECURSORI_CASA_ENV = Join-Path $env:TEMP "precursori-prova-casa-che-non-c-e.env"
$c = Lancia "casa.ps1"
Controlla ($c -ne 0 -and (Accesi).Count -eq 0) "rifiutato (codice $c), nessun container acceso"

Set-Content -Path $envFile -Encoding ascii -Value @(
    "POSTGRES_PASSWORD=$(Hex 24)",
    "MINIO_USER=precursori",
    "MINIO_PASSWORD=$(Hex 24)",
    "AUTH_SECRET=$(Hex 32)",
    "ADMIN=Torak",
    "BACKUP_DIR=$backupProva"
)
$env:PRECURSORI_CASA_ENV = $envFile
Remove-Item $backupProva -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $backupProva | Out-Null

# Un giro interrotto puo aver lasciato la prova accesa.
Compose down -v --remove-orphans 2>&1 | Out-Null

Write-Output "=== con le prove in corso casa.ps1 si rifiuta"
$benchLock = "$root\tools\bench.lock"
if (Test-Path $benchLock) {
    Write-Output "  saltata: c'e gia un bench.lock (bench.ps1 sta girando?)"
} else {
    $io = Get-Process -Id $PID
    Set-Content -Path $benchLock -Value @($PID, $io.StartTime.ToString("o")) -Encoding ascii
    $c = Lancia "casa.ps1"
    Remove-Item $benchLock -Force -ErrorAction SilentlyContinue
    Controlla ($c -ne 0 -and (Accesi).Count -eq 0) "rifiutato (codice $c), nessun container acceso"
}

# ---- prima accensione --------------------------------------------------------
Write-Output "=== prima accensione"
$c = Lancia "casa.ps1"
Controlla ($c -eq 0) "casa.ps1 ha acceso (codice $c)"
if ($c -ne 0) { Fine }
Controlla (-not (DuckAcceso)) "senza le righe DuckDNS il servizio duckdns non parte"

$nome = "provacasa"
$parola = Hex 12
$corpo = @{ name = $nome; password = $parola } | ConvertTo-Json
$registrato = $false
try {
    Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:5080/auth/register" -ContentType "application/json" -Body $corpo -TimeoutSec 5 | Out-Null
    $registrato = $true
} catch { Write-Output "    registrazione: $($_.Exception.Message)" }
Controlla $registrato "account '$nome' registrato"

# Il mondo si salva ogni 5 secondi: se ne lasciano passare un paio.
Start-Sleep -Seconds 12

# ---- salute.ps1 (A4b) ----------------------------------------------------------
# Il controllo di salute di Docker gira ogni 15 secondi: si aspetta che dia
# tutto sano, poi si rompe qualcosa apposta e salute.ps1 se ne deve accorgere.
Write-Output "=== salute.ps1"
function Salute {
    $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\tools\salute.ps1" 2>&1
    $script:saluteCodice = $LASTEXITCODE
    $script:saluteRiga = "$($out | Select-Object -Last 1)"
    Write-Host "    | $script:saluteRiga"
}
$sano = $false
$deadline = (Get-Date).AddSeconds(150)
while ((Get-Date) -lt $deadline) {
    $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\tools\salute.ps1" 2>&1
    if ($LASTEXITCODE -eq 0) { $sano = $true; break }
    Start-Sleep -Seconds 5
}
Salute
Controlla ($sano -and $saluteRiga -match "^SALUTE OK: gioco ok \(tick \d+\), accesso ok, ultimo backup 0 h fa") "tutto sano: gioco col tick, accesso, backup appena fatto"

$fileVivo = "$(Compose exec -T gameserver cat /tmp/precursori-vivo 2>$null)".Trim()
Start-Sleep -Seconds 6
$fileVivo2 = "$(Compose exec -T gameserver cat /tmp/precursori-vivo 2>$null)".Trim()
Controlla ($fileVivo -match "^tick=\d+$" -and $fileVivo2 -match "^tick=\d+$" -and $fileVivo -ne $fileVivo2) "il segnale di vita avanza col tick ('$fileVivo', poi '$fileVivo2')"

Compose stop webapi 2>&1 | Out-Null
Salute
Controlla ($saluteCodice -eq 1 -and $saluteRiga -match "accesso (SPENTO|GIU)" -and $saluteRiga -match "gioco ok") "web API ferma: salute.ps1 lo dice e esce con 1"
Compose start webapi 2>&1 | Out-Null

# Un processo congelato: per Docker e ancora acceso, ma non e "running".
& docker pause "$(Compose ps -q gameserver)" 2>&1 | Out-Null
Salute
Controlla ($saluteCodice -eq 1 -and $saluteRiga -match "gioco GIU \(container paused\)") "game server congelato: salute.ps1 lo dice e esce con 1"
& docker unpause "$(Compose ps -q gameserver)" 2>&1 | Out-Null

Compose stop backup 2>&1 | Out-Null
Salute
Controlla ($saluteCodice -eq 1 -and $saluteRiga -match "backup SPENTO") "servizio di backup fermo: salute.ps1 lo dice"
Compose start backup 2>&1 | Out-Null

$sano = $false
$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\tools\salute.ps1" 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) { $sano = $true; break }
    Start-Sleep -Seconds 5
}
Salute
Controlla $sano "rimesso tutto a posto: di nuovo sano"

Write-Output "=== primo spegnimento"
$c = Lancia "casa-stop.ps1"
Controlla ($c -eq 0 -and (Accesi).Count -eq 0) "casa-stop.ps1 ha spento tutto (codice $c)"
$volumi = @(& docker volume ls -q --filter "label=com.docker.compose.project=$progetto" 2>$null)
Controlla ($volumi.Count -ge 2) "i volumi restano dopo lo spegnimento ($($volumi.Count))"

# ---- seconda accensione --------------------------------------------------------
# Con DuckDNS: un nome e un token finti, inventati qui (il token ha la forma di
# quelli veri). DuckDNS li rifiuta (KO), ed e quello che si controlla: il
# servizio parte, chiede, dice l'esito e il token non compare da nessuna parte.
$tokenFinto = [guid]::NewGuid().ToString()
$nomeFinto  = "precursori-prova-$(Hex 4)"
Add-Content -Path $envFile -Encoding ascii -Value @(
    "DUCKDNS_DOMINIO=$nomeFinto",
    "DUCKDNS_TOKEN=$tokenFinto"
)

Write-Output "=== seconda accensione, con DuckDNS (nome e token finti)"
$da = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
$c = Lancia "casa.ps1"
Controlla ($c -eq 0) "casa.ps1 ha riacceso (codice $c)"
if ($c -ne 0) { Fine }

Controlla (DuckAcceso) "con le due righe il servizio duckdns e acceso"
$logDuck = Compose logs --no-color duckdns 2>&1 | Out-String
$rigaDuck = ($logDuck -split "`n") | Where-Object { $_ -match "\[DUCKDNS\] $nomeFinto\.duckdns\.org: " } | Select-Object -Last 1
Controlla ([bool]$rigaDuck) "il servizio ha provato l'aggiornamento e scritto l'esito: $(($rigaDuck -replace '^.*\[DUCKDNS\]\s*', '').Trim())"
Controlla ($uscita -match "DuckDNS: ") "casa.ps1 dice com'e andato DuckDNS"
$tokenVisto = ($logDuck.Contains($tokenFinto)) -or ($uscita.Contains($tokenFinto)) -or
    ((Get-Content "$root\tools\logs\casa-up.log" -Raw -ErrorAction SilentlyContinue) -match [regex]::Escape($tokenFinto))
Controlla (-not $tokenVisto) "il token non compare nel log del servizio, nell'uscita di casa.ps1 ne in casa-up.log"
$argomenti = & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile --profile casa top duckdns 2>&1 | Out-String
Controlla (-not $argomenti.Contains($tokenFinto)) "il token non compare fra gli argomenti dei processi del container"

$riga = Compose logs --no-color --since $da gameserver 2>&1 | Select-String "Loaded world snapshot tick=(\d+)" | Select-Object -Last 1
$tick = if ($riga) { [int]$riga.Matches[0].Groups[1].Value } else { 0 }
Controlla ($tick -gt 0) "il mondo salvato e stato ricaricato (tick $tick)"

$entrato = $false
try {
    $r = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:5080/auth/login" -ContentType "application/json" -Body $corpo -TimeoutSec 5
    $entrato = [bool]$r
} catch { Write-Output "    accesso: $($_.Exception.Message)" }
Controlla $entrato "l'account '$nome' c'e ancora ed entra"

Write-Output "=== secondo spegnimento"
$c = Lancia "casa-stop.ps1"
Controlla ($c -eq 0 -and (Accesi).Count -eq 0) "casa-stop.ps1 ha spento tutto (codice $c)"

$c = Lancia "casa-stop.ps1"
Controlla ($c -eq 0) "spegnere uno stack gia spento non e un errore (codice $c)"

Fine
