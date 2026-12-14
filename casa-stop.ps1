# Spegne lo stack di produzione acceso da casa.ps1. Invocazione sempre
# identica:
#
#   & C:\precursori\tools\casa-stop.ps1
#
# Ferma i container e basta: i volumi (il mondo, gli account, i salvataggi)
# restano, e alla prossima accensione si riparte da li. Spenti cosi non
# ripartono da soli nemmeno se riparte Docker.
#
# MAI "docker compose down -v" sullo stack vero: cancella i volumi, cioe il
# mondo e gli account.
#
# Il game server ha 30 secondi per chiudere (stop_grace_period nel
# docker-compose.yml). Oggi non salva allo spegnimento (compito S4): si perde
# quello che e successo dopo l'ultimo salvataggio periodico, cioe al massimo
# qualche secondo.
#
# Solo per casa-prova.ps1: con PRECURSORI_CASA_ENV e PRECURSORI_CASA_PROGETTO
# nell'ambiente spegne un altro progetto Docker. A mano non servono.

$ErrorActionPreference = "Continue"
$prod = "C:\precursori\tools\produzione"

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

& docker info --format "{{.ServerVersion}}" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Output "Docker non risponde: se Docker e spento, lo stack e gia spento."
    exit 1
}

function Accesi {
    @(& docker ps -q --filter "label=com.docker.compose.project=$progetto" 2>$null)
}

if ((Accesi).Count -eq 0) {
    Write-Output "Lo stack '$progetto' e gia spento."
    exit 0
}

Write-Output "=== spengo lo stack '$progetto' (il game server puo metterci fino a 30 secondi)"
if (Test-Path $envFile) {
    & docker compose -p $progetto -f "$prod\docker-compose.yml" --env-file $envFile stop 2>&1 |
        ForEach-Object { "  " + $_ }
} else {
    # Senza il file dei valori docker compose non legge il docker-compose.yml
    # (le password sono obbligatorie): si fermano i container per etichetta.
    # Prima il gioco e l'accesso, poi i database.
    foreach ($s in @("gameserver", "webapi", "minio", "postgres")) {
        $id = @(& docker ps -q --filter "label=com.docker.compose.project=$progetto" --filter "label=com.docker.compose.service=$s" 2>$null)
        if ($id.Count -gt 0) { & docker stop -t 30 $id 2>&1 | Out-Null; Write-Output "  fermato $s" }
    }
}

$rimasti = Accesi
if ($rimasti.Count -gt 0) {
    Write-Output "NON TUTTO SPENTO: restano $($rimasti.Count) container del progetto '$progetto'."
    & docker ps --filter "label=com.docker.compose.project=$progetto" --format "  {{.Names}} {{.Status}}"
    exit 1
}
Write-Output "Spento. Il mondo resta nei volumi: alla prossima accensione (casa.ps1) si riparte da li."
exit 0
