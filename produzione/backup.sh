#!/bin/sh
# Backup e ripristino del mondo di produzione. Gira dentro il servizio
# "backup" di docker-compose.yml (immagine postgres:16, che ha gia pg_dump,
# pg_restore e tar), sia sul PC di casa sia su un server Linux.
#
#   ciclo       quello che fa il servizio da solo: un backup appena parte se
#               l'ultimo ha piu di un giorno, poi uno al giorno; tiene 7 giorni
#   adesso      un backup subito, fuori dal giro giornaliero
#   elenco      i backup che ci sono, dal piu vecchio al piu recente
#   ripristina [nome]
#               rimette il mondo com'era nel backup indicato (senza nome:
#               l'ultimo). Va fatto con game server, web API e MinIO FERMI e
#               Postgres acceso: vedi LEGGIMI.md, sezione "Backup e
#               ripristino".
#
# Un backup e una cartella /backup/precursori-AAAAMMGG-HHMMSS con dentro:
#   postgres.dump   il database intero (account e indice dei salvataggi)
#   minio.tar.gz    il contenuto di MinIO (i salvataggi del mondo)
#   FATTO           scritto per ultimo: senza, il backup e a meta e non vale
#
# L'ordine conta: prima Postgres, poi MinIO. L'indice in Postgres dice quale
# salvataggio caricare e il salvataggio sta in MinIO; preso in quest'ordine,
# ogni salvataggio nominato dall'indice c'e anche nell'archivio. Al contrario
# l'indice potrebbe nominare un salvataggio arrivato dopo l'archivio, e al
# ripristino il server troverebbe il mondo vuoto.

set -eu

DIR=/backup
GIORNI=7

ora() { date -u +%Y-%m-%dT%H:%M:%SZ; }

fai_backup() {
    nome="precursori-$(date -u +%Y%m%d-%H%M%S)"
    tmp="$DIR/.$nome"
    rm -rf "$tmp"
    mkdir -p "$tmp"
    echo "$(ora) backup $nome: inizio"
    # Ogni passo controllato a mano: chiamata dentro un "||", la funzione non
    # si fermerebbe da sola al primo errore (set -e li non vale) e segnerebbe
    # FATTO un backup a meta.
    pg_dump -Fc -f "$tmp/postgres.dump" || { echo "$(ora) pg_dump fallito"; return 1; }
    # Copia dei file di MinIO dal suo volume, montato qui. MinIO resta acceso:
    # un salvataggio scritto proprio in quel momento puo finire a meta
    # nell'archivio, ma l'indice gia copiato non lo nomina, quindi non conta.
    tar -czf "$tmp/minio.tar.gz" -C /minio-data . || { echo "$(ora) copia di MinIO fallita"; return 1; }
    date -u +%Y-%m-%dT%H:%M:%SZ > "$tmp/FATTO" || return 1
    mv "$tmp" "$DIR/$nome" || return 1
    echo "$(ora) backup $nome: fatto ($(du -sh "$DIR/$nome" | cut -f1))"
    pulisci
}

# Tiene i backup degli ultimi 7 giorni, ma mai meno dell'ultimo: se il servizio
# e rimasto spento a lungo, il backup piu recente e anche l'unico buono.
pulisci() {
    ultimo=$(ls -1d "$DIR"/precursori-* 2>/dev/null | sort | tail -n 1 || true)
    find "$DIR" -maxdepth 1 -type d -name 'precursori-*' -mtime +$((GIORNI - 1)) |
    while read -r vecchio; do
        [ "$vecchio" = "$ultimo" ] && continue
        rm -rf "$vecchio"
        echo "$(ora) tolto il backup vecchio $(basename "$vecchio")"
    done
    # Backup interrotti a meta (cartelle che iniziano col punto).
    find "$DIR" -maxdepth 1 -type d -name '.precursori-*' -mmin +120 -exec rm -rf {} +
}

ultimo_completo() {
    for d in $(ls -1d "$DIR"/precursori-* 2>/dev/null | sort -r); do
        [ -f "$d/FATTO" ] && { echo "$d"; return 0; }
    done
    return 1
}

aspetta_postgres() {
    n=0
    until pg_isready -q; do
        n=$((n + 1))
        [ $n -gt 60 ] && { echo "Postgres non risponde"; exit 1; }
        sleep 2
    done
}

case "${1:-ciclo}" in
ciclo)
    aspetta_postgres
    echo "$(ora) servizio di backup acceso: uno al giorno, tengo $GIORNI giorni, in $DIR"
    while true; do
        # Un backup se l'ultimo completo ha piu di 24 ore (o non c'e).
        recente=$(find "$DIR" -maxdepth 2 -name FATTO -path "$DIR/precursori-*" -mmin -1440 2>/dev/null | head -n 1)
        if [ -z "$recente" ]; then
            fai_backup || echo "$(ora) BACKUP FALLITO"
        fi
        sleep 3600
    done
    ;;
adesso)
    aspetta_postgres
    fai_backup
    ;;
elenco)
    for d in $(ls -1d "$DIR"/precursori-* 2>/dev/null | sort); do
        if [ -f "$d/FATTO" ]; then stato="completo"; else stato="A META, non usare"; fi
        echo "$(basename "$d")  $(du -sh "$d" | cut -f1)  $stato"
    done
    ;;
ripristina)
    if [ -n "${2:-}" ]; then
        scelto="$DIR/$2"
    else
        scelto=$(ultimo_completo) || { echo "Nessun backup completo in $DIR"; exit 1; }
    fi
    [ -f "$scelto/FATTO" ] || { echo "$scelto non e un backup completo"; exit 1; }
    aspetta_postgres
    echo "$(ora) ripristino da $(basename "$scelto")"
    # --clean --if-exists: le tabelle che il database ha gia (create al primo
    # avvio da sql/) si buttano e si ricreano come nel backup.
    pg_restore --clean --if-exists --no-owner -d "$PGDATABASE" "$scelto/postgres.dump"
    # MinIO va svuotato prima: un salvataggio piu recente del backup, rimasto
    # nei file, non deve sopravvivere. Si tolgono anche i file nascosti.
    find /minio-data -mindepth 1 -maxdepth 1 -exec rm -rf {} +
    tar -xzf "$scelto/minio.tar.gz" -C /minio-data
    echo "$(ora) ripristino fatto: ora si possono riaccendere game server e web API"
    ;;
*)
    echo "uso: backup.sh [ciclo | adesso | elenco | ripristina [nome]]"
    exit 2
    ;;
esac
