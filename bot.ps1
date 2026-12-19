# Accende un server di prova coi bot e il client gia puntato li:
#
#   & C:\precursori\tools\bot.ps1
#
# I bot sono giocatori veri (loadtest\BotGiocatori.cs) e obbediscono a quello
# che scrivi in chat: "bot aiuto" dice cosa sanno fare. Sul server di prova
# sono amministratori loro e l'account Torak.
#
# Non tocca il server di casa e ci sta accanto: gioco sulla 27016 invece che
# sulla 27015, accesso sulla 5081 invece che sulla 5080, database di sviluppo,
# mondo a parte (precursori-bot). Si spegne con Ctrl+C in questa finestra;
# se la si chiude di colpo, il giro dopo ferma quello che era rimasto acceso.
#
#   -Quanti 5        quanti bot (da 1 a 8, di solito 3)
#   -Admin Nome      un altro account amministratore oltre a Torak
#   -SenzaClient     non apre il gioco
#   -Prova           la prova automatica dei bot: due minuti, esce con 0 o 1

param([int]$Quanti = 3, [string]$Admin = "", [switch]$SenzaClient, [switch]$Prova)

$ErrorActionPreference = "Continue"
$root = "C:\precursori"
$log  = "$root\tools\logs"
New-Item -ItemType Directory -Force -Path $log | Out-Null
$Quanti = [Math]::Max(1, [Math]::Min(8, $Quanti))

Get-CimInstance Win32_Process -Filter "Name='Precursori.GameServer.exe' or Name='Precursori.WebApi.exe'" |
    Where-Object { $_.CommandLine -match "--Prove=bot" } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

foreach ($c in "precursori-postgres", "precursori-minio") {
    if ((docker inspect -f "{{.State.Running}}" $c) -ne "true") {
        Write-Output "Il container $c non e' acceso: apri Docker Desktop e riprova."
        exit 1
    }
}

function Ultimo($cartella, $nome) {
    (Get-ChildItem "$cartella\bin" -Recurse -Filter $nome -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime | Select-Object -Last 1).FullName
}
$webDir  = "$root\bootstrap\05_webapi\src\Precursori.WebApi"
$srvDir  = "$root\bootstrap\02_gameserver\src\Precursori.GameServer"
$webExe  = Ultimo $webDir "Precursori.WebApi.exe"
$srvExe  = Ultimo $srvDir "Precursori.GameServer.exe"
$botExe  = Ultimo "$root\tools\loadtest" "LoadTest.exe"
if (-not ($webExe -and $srvExe -and $botExe)) { Write-Output "Manca la compilazione: lancia prima tools\build.ps1."; exit 1 }

$env:Porta = "5081"
$env:Server__Port = "27016"
$env:Persistence__MinioBucket = "precursori-bot"
$admins = @("Torak") + (1..8 | ForEach-Object { "bot-{0:D2}" -f $_ })
if ($Prova) { $admins += "sonda0000" }
if ($Admin) { $admins += $Admin }
for ($i = 0; $i -lt $admins.Count; $i++) { Set-Item "Env:\Server__Admins__$i" $admins[$i] }

$accesi = @()
$esito = 1
try {
    $accesi += Start-Process $webExe -ArgumentList "--Prove=bot" -WorkingDirectory $webDir -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput "$log\bot-webapi.log" -RedirectStandardError "$log\bot-webapi.err.log"
    $accesi += Start-Process $srvExe -ArgumentList "--Prove=bot" -WorkingDirectory $srvDir -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput "$log\bot-server.log" -RedirectStandardError "$log\bot-server.err.log"

    $pronto = $false
    $fine = (Get-Date).AddSeconds(60)
    while (-not $pronto -and (Get-Date) -lt $fine) {
        Start-Sleep -Milliseconds 400
        $udp = Get-NetUDPEndpoint -LocalPort 27016 -ErrorAction SilentlyContinue
        $web = $false
        try { $web = (Invoke-WebRequest "http://127.0.0.1:5081/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch { }
        $pronto = $udp -and $web
    }
    if (-not $pronto) { Write-Output "Il server di prova non e' partito: guarda $log\bot-server.log e bot-webapi.err.log"; exit 1 }
    Write-Output "Server di prova acceso (porta 27016)."

    if (-not $Prova -and -not $SenzaClient) {
        # Un secondo client che divide i file col primo: cambia solo server.txt,
        # cosi quello per il server di casa resta com'e'.
        $build  = "$root\client-unity\PersecutoriCLient\Build\Windows"
        $client = "$root\tools\distribuzione\client-bot"
        if (Test-Path "$build\Precursori.exe") {
            New-Item -ItemType Directory -Force -Path $client | Out-Null
            foreach ($f in Get-ChildItem $build) {
                if ($f.PSIsContainer) {
                    if (-not (Test-Path "$client\$($f.Name)")) {
                        New-Item -ItemType Junction -Path "$client\$($f.Name)" -Target $f.FullName | Out-Null
                    }
                }
                elseif ($f.Name -ne "server.txt") { Copy-Item $f.FullName $client -Force }
            }
            Set-Content "$client\server.txt" -Encoding ascii -Value "server  = 127.0.0.1", "porta   = 27016", "accesso = http://127.0.0.1:5081"
            Start-Process "$client\Precursori.exe" -WorkingDirectory $client
            Write-Output "Gioco aperto. Qui gli account sono quelli di sviluppo: se non ne hai uno, registrati."
        }
        else { Write-Output "Non trovo il gioco compilato: lancia tools\client-windows.ps1." }
    }

    if ($Prova) { & $botExe bot prova 127.0.0.1 27016 http://127.0.0.1:5081 }
    else {
        Write-Output "In chat: bot aiuto. Ctrl+C per spegnere tutto."
        & $botExe bot $Quanti 127.0.0.1 27016 http://127.0.0.1:5081
    }
    $esito = $LASTEXITCODE
}
finally {
    foreach ($p in $accesi) { if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } }
    Write-Output "Server di prova spento."
}
exit $esito
