# Rimette in piedi Docker Desktop quando non parte (compito P12). Invocazione
# sempre identica:
#
#   & C:\precursori\tools\docker-sblocca.ps1
#
# Il guasto: a ogni riavvio Docker Desktop puo fermarsi con "initializing
# Inference manager ... remove ...\Docker\run\dockerInference: The file cannot
# be accessed by the system". E un guasto di Windows: i socket AF_UNIX creati
# in %LOCALAPPDATA% poi non si cancellano piu (errore 1920), nemmeno dopo il
# riavvio del PC. Visto il 13, il 14 e il 16 dicembre.
#
# La cura, la stessa fatta a mano dal coordinatore il 14 dicembre:
#   1. chiude i processi di Docker Desktop;
#   2. rinomina, senza cancellare niente, %LOCALAPPDATA%\Docker\run e
#      %LOCALAPPDATA%\docker-secrets-engine in <nome>.bloccato-<data-ora>;
#   3. riaccende Docker Desktop, aspetta fino a 3 minuti che "docker version"
#      risponda e riaccende i container di sviluppo fermi;
#   4. dice in una riga com'e andata. Esce con 1 se Docker non riparte o un
#      container di sviluppo non si accende.
#
# Se Docker risponde gia non chiude niente: riaccende solo i container di
# sviluppo fermi. Cosi non spegne per sbaglio lo stack di casa.ps1 acceso.
#
# Mai "Reset to factory defaults", mai "down -v", mai volumi o immagini. Le
# cartelle .bloccato-* con piu di 7 giorni si tolgono solo se Windows lo
# permette; se dice no restano li.
#
# Va lanciato da una finestra di PowerShell normale (per un agente: dal
# terminale dell'app, non dalla sua shell). Da una shell dentro l'app di Claude
# le cartelle rinominate in %LOCALAPPDATA% le vede solo l'app, e Docker
# continuerebbe a trovare quelle vecchie.

$ErrorActionPreference = "Continue"

$container = @("precursori-postgres", "precursori-redis", "precursori-minio")
$cartelle  = @(
    (Join-Path $env:LOCALAPPDATA "Docker\run"),
    (Join-Path $env:LOCALAPPDATA "docker-secrets-engine")
)
$exe = Join-Path $env:ProgramFiles "Docker\Docker\Docker Desktop.exe"

# "docker version" con un tetto di tempo: col motore bloccato il comando puo
# restare appeso invece di sbagliare.
function Risponde([int]$secondi = 15) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "docker"
    $psi.Arguments = "version --format {{.Server.Version}}"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    try { $p = [System.Diagnostics.Process]::Start($psi) } catch { return $false }
    if (-not $p.WaitForExit($secondi * 1000)) {
        try { $p.Kill() } catch { }
        return $false
    }
    return ($p.ExitCode -eq 0)
}

# Riaccende i container di sviluppo fermi. Solo "docker start": se un container
# non esiste non lo crea (quello e compito di 00_infra\docker-compose.yml).
# Restituisce i nomi di quelli che non sono accesi alla fine.
function Accendi-Container {
    $male = @()
    foreach ($nome in $container) {
        $stato = (& docker inspect -f "{{.State.Running}}" $nome 2>&1) -join " "
        if ($LASTEXITCODE -ne 0) { $male += "$nome (non esiste)"; continue }
        if ($stato -eq "true") { continue }
        & docker start $nome 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { $male += $nome }
    }
    return ,$male
}

function Fine([string]$cosa) {
    $male = Accendi-Container
    if ($male.Count -gt 0) {
        Write-Output "DOCKER: $cosa, ma non si accendono: $($male -join ', ')."
        exit 1
    }
    Write-Output "DOCKER: $cosa, container di sviluppo accesi."
    exit 0
}

# ---- Docker risponde gia? --------------------------------------------------
if (Risponde) { Fine "rispondeva gia, non ho chiuso niente" }

# ---- 1. chiudo Docker Desktop ----------------------------------------------
$nomi = @("Docker Desktop", "com.docker.backend", "docker-ai", "docker")
Get-Process -Name $nomi -ErrorAction SilentlyContinue |
    ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
$limite = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $limite -and (Get-Process -Name $nomi -ErrorAction SilentlyContinue)) {
    Start-Sleep -Milliseconds 500
}
$restano = @(Get-Process -Name $nomi -ErrorAction SilentlyContinue | ForEach-Object { $_.ProcessName })
if ($restano.Count -gt 0) {
    Write-Output "DOCKER: NON RIPARTE, non riesco a chiudere: $(($restano | Sort-Object -Unique) -join ', '). Non ho spostato niente."
    exit 1
}

# ---- 2. sposto da parte le cartelle dei socket ------------------------------
$quando  = Get-Date -Format "yyyyMMdd-HHmmss"
$spostate = @()
foreach ($c in $cartelle) {
    if (-not (Test-Path -LiteralPath $c)) { continue }
    $nuovo = "$(Split-Path $c -Leaf).bloccato-$quando"
    try {
        Rename-Item -LiteralPath $c -NewName $nuovo -ErrorAction Stop
        $spostate += $nuovo
    } catch {
        Write-Output "DOCKER: NON RIPARTE, non riesco a spostare $c ($($_.Exception.Message))."
        exit 1
    }
}

# Facoltativo: le cartelle bloccate di piu di 7 giorni. I socket dentro spesso
# non si lasciano cancellare: in quel caso restano, senza errori.
foreach ($c in $cartelle) {
    $padre = Split-Path $c -Parent
    $base  = Split-Path $c -Leaf
    Get-ChildItem -LiteralPath $padre -Directory -Filter "$base.bloccato-*" -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-7) } |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
}

# ---- 3. riaccendo Docker Desktop -------------------------------------------
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Output "DOCKER: NON RIPARTE, non trovo $exe."
    exit 1
}
# Tramite explorer, cosi Docker Desktop non resta nel job di Windows di questa
# shell e non si chiude quando la shell finisce (vedi README, "Gli agenti e i
# server").
Start-Process -FilePath "explorer.exe" -ArgumentList "`"$exe`""

$limite = (Get-Date).AddMinutes(3)
$ok = $false
while ((Get-Date) -lt $limite) {
    Start-Sleep -Seconds 5
    if (Risponde 10) { $ok = $true; break }
}
$detto = if ($spostate.Count -gt 0) { "spostate $($spostate.Count) cartelle (.bloccato-$quando)" } else { "nessuna cartella da spostare" }
if (-not $ok) {
    Write-Output "DOCKER: NON RIPARTE dopo 3 minuti ($detto). Guarda la finestra di Docker Desktop; mai 'Reset to factory defaults'."
    exit 1
}
Fine "ripartito, $detto"
