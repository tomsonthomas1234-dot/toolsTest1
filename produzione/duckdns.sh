#!/bin/bash
# Tiene aggiornato il nome DuckDNS con l'indirizzo di casa (compito S3). Gira
# dentro il servizio "duckdns" di docker-compose.yml, profilo "casa": sulla
# macchina remota (fase 2) non parte. casa.ps1 accende il profilo solo se in
# .env ci sono DUCKDNS_DOMINIO e DUCKDNS_TOKEN.
#
#   ciclo   quello che fa il servizio da solo: un aggiornamento appena parte,
#           poi uno ogni 5 minuti (DUCKDNS_OGNI secondi, se c'e)
#   una     un aggiornamento solo, poi esce: 0 se DuckDNS ha detto OK
#
# Immagine minio/minio, la stessa di MinIO: ha gia curl e bash, cosi non si
# scarica niente di nuovo. Non ha sed ne grep: si usa solo bash.
#
# L'indirizzo non si manda: con "ip=" vuoto DuckDNS prende quello da cui
# arriva la richiesta, cioe quello di casa.
#
# Il token non deve mai finire nei log ne fra gli argomenti di un processo
# (si vedrebbero con docker top): l'indirizzo con il token va a curl dallo
# standard input (-K -), e ogni riga scritta passa da "pulisci", che lo
# sostituisce con *** se per caso ci fosse.

set -u

# Bash come primo processo del container ignora il SIGTERM di "docker compose
# stop" (che allora aspetta 10 secondi e lo uccide): si esce subito. Per questo
# le attese sono "sleep &" piu "wait", che il segnale interrompe.
trap 'exit 0' TERM INT

DOMINIO="${DUCKDNS_DOMINIO:-}"
TOKEN="${DUCKDNS_TOKEN:-}"
OGNI="${DUCKDNS_OGNI:-300}"

# Si accetta anche il nome intero: "precursori.duckdns.org" vale "precursori".
DOMINIO="${DOMINIO%.duckdns.org}"
DOMINIO="${DOMINIO,,}"

pulisci() {
    local riga="$1"
    if [ -n "$TOKEN" ]; then riga="${riga//"$TOKEN"/***}"; fi
    printf '%s\n' "$riga"
}

scrivi() {
    pulisci "$(date -u +%Y-%m-%dT%H:%M:%SZ) [DUCKDNS] $*"
}

# Solo lettere, cifre e trattini (piu nomi separati da virgole, come accetta
# DuckDNS): cosi niente puo uscire dall'indirizzo che si passa a curl.
valori_buoni() {
    [[ "$DOMINIO" =~ ^[a-z0-9-]+(,[a-z0-9-]+)*$ ]] || return 1
    [[ "$TOKEN" =~ ^[A-Za-z0-9-]+$ ]] || return 1
    [[ "$OGNI" =~ ^[0-9]+$ ]] && [ "$OGNI" -ge 60 ] || return 1
    return 0
}

# Un tentativo. Scrive l'esito e torna 0 solo se DuckDNS ha risposto OK.
aggiorna() {
    local risposta codice
    risposta="$(printf 'url = "https://www.duckdns.org/update?domains=%s&token=%s&ip="\n' "$DOMINIO" "$TOKEN" |
        curl -sS --max-time 30 -K - 2>&1)"
    codice=$?
    risposta="${risposta//$'\r'/}"
    risposta="${risposta//$'\n'/ }"
    if [ $codice -ne 0 ]; then
        scrivi "$DOMINIO.duckdns.org: DuckDNS non raggiungibile (curl $codice: $risposta). Riprovo fra ${OGNI} s."
        return 1
    fi
    case "$risposta" in
        OK*)
            scrivi "$DOMINIO.duckdns.org: aggiornato (OK)."
            return 0 ;;
        KO*)
            scrivi "$DOMINIO.duckdns.org: RIFIUTATO (KO): nome o token sbagliati in .env (DUCKDNS_DOMINIO, DUCKDNS_TOKEN)."
            return 2 ;;
        *)
            scrivi "$DOMINIO.duckdns.org: risposta inattesa da DuckDNS: ${risposta:0:80}"
            return 3 ;;
    esac
}

if [ -z "$DOMINIO" ] || [ -z "$TOKEN" ]; then
    scrivi "mancano DUCKDNS_DOMINIO o DUCKDNS_TOKEN in .env: non aggiorno niente."
    malfatto=1
elif ! valori_buoni; then
    scrivi "DUCKDNS_DOMINIO o DUCKDNS_TOKEN contengono caratteri strani (ammessi lettere, cifre, trattini): non aggiorno niente."
    malfatto=1
else
    malfatto=0
fi

case "${1:-ciclo}" in
    una)
        [ $malfatto -eq 0 ] || exit 1
        aggiorna
        exit $? ;;
    ciclo)
        if [ $malfatto -ne 0 ]; then
            # Si resta accesi senza fare niente: uscire farebbe ripartire il
            # container in continuazione (restart: unless-stopped), riempiendo
            # il log della stessa riga.
            while true; do sleep 3600 & wait $!; done
        fi
        scrivi "aggiorno $DOMINIO.duckdns.org ogni $OGNI s."
        while true; do
            aggiorna
            sleep "$OGNI" & wait $!
        done ;;
    *)
        echo "uso: duckdns.sh [ciclo|una]"
        exit 1 ;;
esac
