# Build Windows del client e zip da mandare agli amici (compito A6, S1 in
# decisioni\server.md). Invocazione sempre identica:
#
#   & C:\precursori\tools\client-windows.ps1
#
# 1. Con Unity chiuso, fa la build Windows del client (BuildWindows.Esegui) in
#    client-unity\PersecutoriCLient\Build\Windows, ignorata da git.
# 2. Accanto a Precursori.exe mette server.txt col server di sviluppo
#    (127.0.0.1): quella cartella si prova su questo PC con run.ps1.
# 3. Prepara tools\distribuzione\Precursori-windows.zip (ignorata da git): la
#    stessa build, senza i file di debug, con un LEGGIMI.txt e un server.txt
#    che punta al nome DuckDNS, se e scritto in produzione\.env
#    (DUCKDNS_DOMINIO, insieme a GAME_PORT e WEBAPI_PORT). Del .env legge solo
#    queste tre righe, nessuna password. Senza il nome, lo zip punta a
#    127.0.0.1 e lo dice: cosi non va mandato.
#
# L'indirizzo si cambia poi a mano in server.txt, senza rifare la build.

$ErrorActionPreference = "Continue"
$root     = "C:\precursori"
$client   = "$root\client-unity\PersecutoriCLient"
$build    = "$client\Build\Windows"
$distrib  = "$root\tools\distribuzione"
$zip      = "$distrib\Precursori-windows.zip"
$envFile  = "$root\tools\produzione\.env"
$log      = "$root\tools\logs"
$ulog     = "$log\client-windows.log"
$unityExe = "C:\Program Files\Unity\Hub\Editor\6000.3.2f1\Editor\Unity.exe"
New-Item -ItemType Directory -Force -Path $log, $distrib | Out-Null

function Valore([string]$nome, [string]$ripiego) {
    $riga = Get-Content $envFile -ErrorAction SilentlyContinue |
        Where-Object { $_ -match "^\s*$nome\s*=" } | Select-Object -Last 1
    if (-not $riga) { return $ripiego }
    $v = ($riga -replace "^\s*$nome\s*=", "").Trim().Trim('"')
    if ($v) { return $v } else { return $ripiego }
}

function Scrivi-Server([string]$file, [string]$server, [int]$porta, [int]$portaWeb, [string]$nota) {
    $testo = @(
        "# Precursori: a quale server collegarsi. $nota",
        "# Si cambia qui, senza reinstallare: server e un nome o un indirizzo,",
        "# porta e quella del gioco (UDP), accesso e la web API per entrare.",
        "server  = $server",
        "porta   = $porta",
        "accesso = http://${server}:$portaWeb"
    )
    # Senza BOM e con a capo di Windows: si apre bene anche col Blocco note.
    [System.IO.File]::WriteAllLines($file, $testo, (New-Object System.Text.UTF8Encoding($false)))
}

# ---- 1. build ---------------------------------------------------------------
if (@(Get-Process Unity -ErrorAction SilentlyContinue).Count -gt 0) {
    Write-Output "Unity e aperto: la build da riga di comando non puo partire. Chiudilo e rilancia."
    exit 1
}
if (-not (Test-Path $unityExe)) { Write-Output "Unity non trovato in $unityExe"; exit 1 }
if (-not (Test-Path "$client\Assets\ProvaStile")) {
    Write-Output "Attenzione: manca Assets\ProvaStile (asset-esterni non collegati): la build"
    Write-Output "avrebbe i corpi di riserva. Lancia tools\grafica\collega-asset.ps1 e rilancia."
    exit 1
}

$primaDellaBuild = @(& git -C $client status --porcelain 2>$null)

Write-Output "=== build Windows (puo durare molti minuti) ==="
Remove-Item $ulog -Force -ErrorAction SilentlyContinue
$uargs = "-batchmode -quit -silent-crashes -projectPath `"$client`" " +
         "-buildTarget Win64 -executeMethod BuildWindows.Esegui -logFile `"$ulog`""
$inizio = Get-Date
$proc = Start-Process -FilePath $unityExe -ArgumentList $uargs -PassThru -NoNewWindow
$null = $proc.Handle
if (-not $proc.WaitForExit(3600000)) {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    Write-Output "  Unity non ha finito in un'ora, fermato. BUILD NON RIUSCITA"
    exit 1
}
Get-Process Unity -ErrorAction SilentlyContinue | Wait-Process -Timeout 120 -ErrorAction SilentlyContinue
$durata = [int]((Get-Date) - $inizio).TotalMinutes
if (Test-Path $ulog) {
    Select-String -Path $ulog -Pattern "error CS|PROBLEMA:|risultato:|esito:" |
        ForEach-Object { "  " + $_.Line.Trim() } | Select-Object -First 12
}
$esito = if (Test-Path $ulog) { Select-String -Path $ulog -Pattern "^esito:" | Select-Object -Last 1 } else { $null }
Write-Output "  codice d'uscita di Unity: $($proc.ExitCode), $durata minuti"
if ($proc.ExitCode -ne 0 -or -not $esito -or $esito.Line -notmatch "TUTTO OK" -or
    -not (Test-Path "$build\Precursori.exe")) {
    Write-Output "  BUILD NON RIUSCITA: vedi $ulog"
    exit 1
}

# La build riscrive da sola alcune impostazioni (URP, Unity Connect, batching
# per piattaforma): e rumore come PlayerAnimator.controller, non si committa.
$rumore = @(& git -C $client status --porcelain 2>$null | Where-Object { $primaDellaBuild -notcontains $_ })
if ($rumore.Count -gt 0) {
    Write-Output "  file riscritti dalla build (rumore, non committarli; si rimettono con git checkout):"
    $rumore | ForEach-Object { "    $_" }
}

# ---- 2. server.txt per questo PC ---------------------------------------------
Scrivi-Server "$build\server.txt" "127.0.0.1" 27015 5080 "Questa copia: il server di run.ps1 su questo PC."

# ---- 3. zip -------------------------------------------------------------------
$duck      = Valore "DUCKDNS_DOMINIO" ""
$portaGioco = [int](Valore "GAME_PORT" "27015")
$portaWeb   = [int](Valore "WEBAPI_PORT" "5080")
if ($duck -and $duck -notmatch "\.") { $duck = "$duck.duckdns.org" }

$tappa = Join-Path $env:TEMP "precursori-zip"
Remove-Item $tappa -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path "$tappa\Precursori" | Out-Null
# I simboli di debug di Burst e IL2CPP non servono a chi gioca.
Get-ChildItem $build | Where-Object { $_.Name -notmatch "DoNotShip$" } |
    ForEach-Object { Copy-Item $_.FullName "$tappa\Precursori" -Recurse -Force }

if ($duck) {
    Scrivi-Server "$tappa\Precursori\server.txt" $duck $portaGioco $portaWeb "Il server di casa di Tommaso."
} else {
    Scrivi-Server "$tappa\Precursori\server.txt" "127.0.0.1" 27015 5080 "DA CAMBIARE: questo e il PC stesso."
}

$leggimi = @(
    "Precursori - come si gioca",
    "",
    "1. Estrai tutta la cartella Precursori dove vuoi (per esempio sul Desktop).",
    "2. Apri Precursori.exe. Windows puo dire 'PC protetto' o 'app non riconosciuta':",
    "   e normale, il gioco non e firmato. Premi 'Ulteriori informazioni', poi",
    "   'Esegui comunque'.",
    "3. Scegli un nome e una password, premi 'Registrati' la prima volta, poi",
    "   'Entra' le volte dopo.",
    "",
    "Se dice che il server e irraggiungibile: forse e spento, chiedi a Tommaso.",
    "L'indirizzo del server sta in server.txt, qui accanto: si apre col Blocco",
    "note, e si cambia solo se te lo dice Tommaso."
)
[System.IO.File]::WriteAllLines("$tappa\Precursori\LEGGIMI.txt", $leggimi, (New-Object System.Text.UTF8Encoding($false)))

Remove-Item $zip -Force -ErrorAction SilentlyContinue
Compress-Archive -Path "$tappa\Precursori" -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $tappa -Recurse -Force -ErrorAction SilentlyContinue
if (-not (Test-Path $zip)) { Write-Output "  ZIP NON CREATO"; exit 1 }

$mb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Output ""
Write-Output "Build: $build\Precursori.exe (server.txt: 127.0.0.1, per run.ps1)"
Write-Output "Zip:   $zip ($mb MB)"
if ($duck) {
    Write-Output "Lo zip punta a ${duck}:$portaGioco (accesso http://${duck}:$portaWeb)."
} else {
    Write-Output "ATTENZIONE: nessun DUCKDNS_DOMINIO in produzione\.env, lo zip punta a 127.0.0.1."
    Write-Output "Cosi non funziona sugli altri PC: non mandarlo, o cambia server.txt dentro lo zip."
}
Write-Output "BUILD WINDOWS PRONTA"
exit 0
