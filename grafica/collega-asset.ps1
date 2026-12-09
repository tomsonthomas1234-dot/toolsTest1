# Collega gli asset grafici scaricati e generati (circa 3 GB) dentro il client.
#
# Texture e modelli di Poly Haven, personaggi MakeHuman, animazioni Mixamo,
# alberi e armi non stanno in git: sono troppo grandi (lo spazio LFS gratuito di
# GitHub finisce presto e oltre si paga). Vivono in
# C:\precursori\asset-esterni\unity\ProvaStile e qui si collegano con una
# giunzione in Assets\ProvaStile, che il client ignora (.gitignore).
# Si può lanciare quante volte si vuole: se il collegamento c'è già non fa niente.
$ErrorActionPreference = "Stop"
$fonte = "C:\precursori\asset-esterni\unity\ProvaStile"
$client = "C:\precursori\client-unity\PersecutoriCLient\Assets"
$link = Join-Path $client "ProvaStile"

if (-not (Test-Path $fonte)) { throw "Mancano gli asset in $fonte" }
if (Test-Path $link) {
    $it = Get-Item $link
    if ($it.LinkType -eq "Junction") { Write-Host "Già collegato: $link -> $($it.Target)"; exit 0 }
    throw "$link esiste ma non è un collegamento: guardalo prima di toccarlo"
}
New-Item -ItemType Junction -Path $link -Target $fonte | Out-Null
Copy-Item "$fonte.meta" "$link.meta" -ErrorAction SilentlyContinue
Write-Host "Collegato: $link -> $fonte"
