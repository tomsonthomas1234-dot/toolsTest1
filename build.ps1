# Compila tutto. Invocazione sempre identica, cosi il permesso si puo dare
# una volta sola invece che a ogni variante del comando.
#
#   & C:\precursori\tools\build.ps1
#
# Ferma il game server se sta girando (tiene i DLL occupati), compila shared,
# game server e web API, e se Unity e chiuso lancia anche BatchVerify sul client.
# L ultima riga del client dice sempre com e andata: "client verificato",
# "CLIENT CON PROBLEMI" o "CLIENT NON VERIFICATO" (Unity aperto, uscito senza
# arrivare a BatchVerify, per esempio per la licenza, o client che non compila).

$ErrorActionPreference = "Continue"
$root = "C:\precursori"
$log  = "$root\tools\logs"
$unityExe = "C:\Program Files\Unity\Hub\Editor\6000.3.2f1\Editor\Unity.exe"
New-Item -ItemType Directory -Force -Path $log | Out-Null

Write-Output "=== server in esecuzione: fermo ==="
Get-Process -Name "Precursori.GameServer","Precursori.WebApi" -ErrorAction SilentlyContinue |
    ForEach-Object { Write-Output "  stop PID $($_.Id) $($_.ProcessName)"; Stop-Process -Id $_.Id -Force }
Start-Sleep -Milliseconds 900

foreach ($p in @(
    @{ Name = "GameServer"; Path = "$root\bootstrap\02_gameserver\src\Precursori.GameServer" },
    @{ Name = "WebApi";     Path = "$root\bootstrap\05_webapi\src\Precursori.WebApi" }
)) {
    Write-Output "=== build $($p.Name) ==="
    Push-Location $p.Path
    dotnet build -v minimal --nologo 2>&1 |
        Select-String -Pattern "error|Errori:|Compilazione" | Select-Object -First 6 |
        ForEach-Object { "  " + $_.Line }
    Pop-Location
}

$unity = (Get-Process Unity -ErrorAction SilentlyContinue | Measure-Object).Count
if ($unity -gt 0) {
    Write-Output "=== client: Unity aperto ($unity), compila lui al focus ==="
    Write-Output "  CLIENT NON VERIFICATO: Unity e aperto, BatchVerify non e partito"
} else {
    Write-Output "=== client: BatchVerify ==="
    $ulog = "$log\client.log"
    # Il log del giro prima va tolto: se Unity non parte, non deve sembrare buono.
    Remove-Item $ulog -Force -ErrorAction SilentlyContinue
    $code  = $null
    $causa = $null
    if (-not (Test-Path $unityExe)) {
        $causa = "Unity non trovato in $unityExe"
    } else {
        $uargs = "-batchmode -quit -nographics -silent-crashes " +
                 "-projectPath `"$root\client-unity\PersecutoriCLient`" " +
                 "-executeMethod BatchVerify.All -logFile `"$ulog`""
        $proc = Start-Process -FilePath $unityExe -ArgumentList $uargs -PassThru -NoNewWindow
        $null = $proc.Handle    # senza, ExitCode resta vuoto a processo finito
        if (-not $proc.WaitForExit(900000)) {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
            $causa = "Unity non ha finito in 15 minuti, fermato"
        } else {
            $code = $proc.ExitCode
        }
        Get-Process Unity -ErrorAction SilentlyContinue | Wait-Process -Timeout 120 -ErrorAction SilentlyContinue
    }

    $errs  = 0
    $esito = $null
    if (Test-Path $ulog) {
        $errs  = (Select-String -Path $ulog -Pattern "error CS" | Measure-Object).Count
        $esito = Select-String -Path $ulog -Pattern "esito:" | Select-Object -Last 1
        Select-String -Path $ulog -Pattern "error CS|PROBLEMA:|esito:" |
            ForEach-Object { "  " + $_.Line } | Select-Object -First 8
    }
    Write-Output "  codice d'uscita di Unity: $(if ($null -eq $code) { 'nessuno' } else { $code })"
    Write-Output "  errori CS: $errs"

    if ($causa) {
        # gia detto sopra
    } elseif (-not (Test-Path $ulog)) {
        $causa = "Unity non ha scritto il log"
    } elseif (-not $esito) {
        $causa = "manca la riga 'esito:' di BatchVerify"
        if ($errs -gt 0) { $causa += " (il client non compila)" }
    } elseif ($code -ne 0 -and $esito.Line -match "TUTTO OK") {
        $causa = "BatchVerify dice TUTTO OK ma Unity e uscito con codice $code"
    }

    if ($causa -and $code -eq 198) { $causa += " (codice 198: di solito la licenza di Unity)" }
    if ($causa) {
        Write-Output "  CLIENT NON VERIFICATO: $causa"
    } elseif ($esito.Line -match "TUTTO OK" -and $errs -eq 0) {
        Write-Output "  client verificato: TUTTO OK"
    } else {
        Write-Output "  CLIENT CON PROBLEMI: vedi le righe PROBLEMA sopra e $ulog"
    }
}
