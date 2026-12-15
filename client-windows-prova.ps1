# La prova della build Windows del client (compito A6). Invocazione sempre
# identica:
#
#   & C:\precursori\tools\client-windows-prova.ps1
#
# Prima va fatta la build con client-windows.ps1. Poi qui Precursori.exe parte
# da solo, senza finestra (-batchmode -nographics -provaconnessione, vedi
# ProvaConnessione.cs nel client), legge server.txt, chiede /health alla web
# API, entra con un account di prova e aspetta il si del game server:
#
#   1. contro web API e game server avviati qui come quelli di run.ps1, ma sul
#      mondo di prova (bucket precursori-prove) e col segno --Prove=client, con
#      server.txt su 127.0.0.1;
#   2. gli stessi, con server.txt su "localhost": un nome, come DuckDNS;
#   3. gli stessi, con una porta dove non ascolta nessuno: deve dire che il
#      server e irraggiungibile, non restare fermo;
#   4. contro lo stack di produzione di S2 (casa.ps1), in un progetto Docker a
#      parte (precursori-prova-client) con un file di valori generato qui a
#      caso, mai produzione\.env: alla fine i suoi volumi si buttano via.
#
# Si rifiuta se e gia acceso un game server o una web API, se girano
# regole.ps1 o bench.ps1, o se la porta 27015 e occupata (lo stack di casa).
# Spegne tutto quello che accende.

$ErrorActionPreference = "Continue"
$root    = "C:\precursori"
$log     = "$root\tools\logs"
$build   = "$root\client-unity\PersecutoriCLient\Build\Windows"
$exe     = "$build\Precursori.exe"
$prod    = "$root\tools\produzione"
$progetto = "precursori-prova-client"
$envFile  = Join-Path $env:TEMP "precursori-prova-client.env"
$esito = 0
New-Item -ItemType Directory -Force -Path $log | Out-Null

function Controlla([bool]$ok, [string]$cosa) {
    if ($ok) { Write-Output "  OK: $cosa" } else { Write-Output "  FALLITA: $cosa"; $script:esito = 1 }
}

function Hex([int]$byte) {
    $b = New-Object byte[] $byte
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    ($b | ForEach-Object { $_.ToString("x2") }) -join ""
}

function Server-Txt([string[]]$righe) {
    [System.IO.File]::WriteAllLines("$build\server.txt", $righe, (New-Object System.Text.UTF8Encoding($false)))
}

# Lancia il gioco in prova e torna @(codice, righe "PROVA CONNESSIONE").
function Gioca([string]$nome, [string]$parola, [string]$logFile) {
    Remove-Item $logFile -Force -ErrorAction SilentlyContinue
    $a = "-batchmode -nographics -provaconnessione $nome $parola -logFile `"$logFile`""
    $p = Start-Process -FilePath $exe -ArgumentList $a -PassThru -WindowStyle Hidden
    $null = $p.Handle
    if (-not $p.WaitForExit(180000)) {
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        return @(-1, @("il gioco non si e chiuso in 3 minuti, fermato"))
    }
    $righe = @()
    if (Test-Path $logFile) {
        $righe = @(Select-String -Path $logFile -Pattern "PROVA CONNESSIONE" | ForEach-Object { $_.Line.Trim() })
    }
    $righe | ForEach-Object { "    | $_" } | Write-Host
    return @($p.ExitCode, $righe)
}

function Riuscita($r) { $r[0] -eq 0 -and (@($r[1]) -match "esito: TUTTO OK").Count -gt 0 }

function Ferma-Server {
    Get-Process -Name "Precursori.GameServer","Precursori.WebApi" -ErrorAction SilentlyContinue |
        ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 1200
}

function Compose {
    & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile @args
}

function Fine {
    Ferma-Server
    if (Test-Path $envFile) {
        Write-Output "--- butto via lo stack di prova (solo '$progetto')"
        Compose down -v --remove-orphans 2>&1 | Out-Null
    }
    Remove-Item $envFile -Force -ErrorAction SilentlyContinue
    Remove-Item Env:\PRECURSORI_CASA_ENV, Env:\PRECURSORI_CASA_PROGETTO -ErrorAction SilentlyContinue
    if (Test-Path $exe) {
        Server-Txt @("# Precursori: a quale server collegarsi. Questa copia: il server di run.ps1 su questo PC.",
                     "server  = 127.0.0.1", "porta   = 27015", "accesso = http://127.0.0.1:5080")
    }
    Write-Output ""
    if ($script:esito -eq 0) { Write-Output "PROVA DEL CLIENT SUPERATA" } else { Write-Output "PROVA DEL CLIENT FALLITA" }
    exit $script:esito
}

# ---- controlli prima di accendere ----------------------------------------------
if (-not (Test-Path $exe)) { Write-Output "Manca $exe : lancia prima client-windows.ps1."; exit 1 }
if (@(Get-Process -Name "Precursori.GameServer","Precursori.WebApi" -ErrorAction SilentlyContinue).Count -gt 0) {
    Write-Output "C'e gia un game server o una web API acceso (run.ps1?): non tocco niente."; exit 1
}
foreach ($l in @("regole.lock", "bench.lock")) {
    if (Test-Path "$root\tools\$l") { Write-Output "C'e $l : le prove stanno girando, rilancia dopo."; exit 1 }
}
if (@(Get-NetUDPEndpoint -LocalPort 27015 -ErrorAction SilentlyContinue).Count -gt 0) {
    Write-Output "La porta 27015 e occupata (lo stack di casa acceso?): non tocco niente."; exit 1
}

# ---- 1-3: server come run.ps1, sul mondo di prova ------------------------------
Write-Output "=== web API e game server sul mondo di prova"
foreach ($p in @(
    @{ Dir = "$root\bootstrap\05_webapi\src\Precursori.WebApi";       Log = "client-prova-webapi" },
    @{ Dir = "$root\bootstrap\02_gameserver\src\Precursori.GameServer"; Log = "client-prova-server" }
)) {
    Push-Location $p.Dir
    dotnet build -v quiet --nologo 2>&1 | Out-Null
    Pop-Location
    $env:Persistence__MinioBucket = "precursori-prove"
    Start-Process -FilePath "dotnet" -ArgumentList "run","--no-build","--","--Prove=client" `
        -WorkingDirectory $p.Dir -RedirectStandardOutput "$log\$($p.Log).log" `
        -RedirectStandardError "$log\$($p.Log).err.log" -WindowStyle Hidden
    Remove-Item Env:\Persistence__MinioBucket
}
$limite = (Get-Date).AddSeconds(90)
$pronto = $false
while ((Get-Date) -lt $limite -and -not $pronto) {
    Start-Sleep -Milliseconds 700
    $udp = @(Get-NetUDPEndpoint -LocalPort 27015 -ErrorAction SilentlyContinue).Count -gt 0
    $web = $false
    try { $web = (Invoke-WebRequest "http://127.0.0.1:5080/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch {}
    $pronto = $udp -and $web
}
Controlla $pronto "web API e game server pronti"
if (-not $pronto) { Fine }

# Un account solo per questa prova, con la password delle sonde.
$sonda = "sonda0099"; $parolaSonda = "caricocarico"

Write-Output "=== 1. server.txt con 127.0.0.1"
Server-Txt @("server = 127.0.0.1")
$r = Gioca $sonda $parolaSonda "$log\client-prova-1.log"
Controlla (Riuscita $r) "la build entra nel server di sviluppo"

Write-Output "=== 2. server.txt con un nome (localhost)"
Server-Txt @("# un nome invece di un numero, come sara DuckDNS", "server  = localhost", "accesso = http://localhost:5080")
$r = Gioca $sonda $parolaSonda "$log\client-prova-2.log"
Controlla (Riuscita $r) "la build entra passando da un nome"

Write-Output "=== 3. porta sbagliata"
Server-Txt @("server = 127.0.0.1", "porta = 27999", "accesso = http://127.0.0.1:5080")
$r = Gioca $sonda $parolaSonda "$log\client-prova-3.log"
Controlla ($r[0] -eq 1 -and (@($r[1]) -match "irraggiungibile").Count -gt 0) "senza server su quella porta dice 'irraggiungibile' ed esce"

Ferma-Server

# ---- 4: lo stack di casa (S2) ----------------------------------------------------
Write-Output "=== 4. stack di produzione di casa.ps1 (progetto $progetto)"
Set-Content -Path $envFile -Encoding ascii -Value @(
    "POSTGRES_PASSWORD=$(Hex 24)",
    "MINIO_USER=precursori",
    "MINIO_PASSWORD=$(Hex 24)",
    "AUTH_SECRET=$(Hex 32)",
    "ADMIN=Torak"
)
$env:PRECURSORI_CASA_ENV = $envFile
$env:PRECURSORI_CASA_PROGETTO = $progetto
Compose down -v --remove-orphans 2>&1 | Out-Null
$out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\tools\casa.ps1" 2>&1
$c = $LASTEXITCODE
$out | Select-Object -Last 6 | ForEach-Object { "    | $_" } | Write-Host
Controlla ($c -eq 0) "casa.ps1 ha acceso lo stack di prova (codice $c)"
if ($c -eq 0) {
    Server-Txt @("server = localhost")
    $r = Gioca "provaclient" (Hex 8) "$log\client-prova-4.log"
    Controlla (Riuscita $r) "la build entra nello stack di casa"
    $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\tools\casa-stop.ps1" 2>&1
    Controlla ($LASTEXITCODE -eq 0) "casa-stop.ps1 ha spento lo stack di prova"
}
Fine
