// Prova di carico: N client veri, con account veri, che si muovono e
// raccolgono come farebbe della gente.
//
//   LoadTest.exe <numeroClient> <secondi> [host] [porta] [urlApi]
//
// Non simula il protocollo a mano: usa lo stesso Precursori.Shared del gioco,
// quindi se il protocollo cambia questa prova smette di compilare invece di
// mentire.
using System.Diagnostics;
using System.Net.Http.Json;
using LiteNetLib;
using LiteNetLib.Utils;
using Precursori.Shared.Net;

// Il Ctrl+C della prova di spegnimento (S4), in un processo a parte: chi lo
// manda perde la propria console. Prima di tutto il resto, niente account.
if (args.Length == 2 && args[0] == "ctrlc") return CtrlC.Manda(int.Parse(args[1]));

// I bot che giocano con te (BotGiocatori.cs): bot <quanti>|prova [host] [porta] [urlApi]
bool modoBot = args.Length > 0 && args[0] == "bot";
string[] argBot = modoBot ? args.Skip(1).ToArray() : Array.Empty<string>();
if (modoBot) args = Array.Empty<string>();

bool modoRegole = args.Length > 0 && args[0] == "regole";
if (modoRegole) args = args.Skip(1).ToArray();

// Sotto-modalita delle regole: le due meta della prova di persistenza girano in
// processi diversi, con in mezzo il server spento e riacceso.
string metaPersistenza = null;
// Lo stesso per lo spegnimento (S4): "spegnimento-prepara" spegne il server
// con Ctrl+C, "spegnimento-verifica" guarda dopo la riaccensione. In Docker
// (S4b) "spegnimento-docker" prepara e resta dentro mentre regole-docker.ps1
// ferma il container.
if (modoRegole && args.Length > 0 && (args[0] == "prepara" || args[0] == "verifica" ||
                                      args[0] == "spegnimento-prepara" || args[0] == "spegnimento-verifica" ||
                                      args[0] == "spegnimento-docker"))
{
    metaPersistenza = args[0];
    args = args.Skip(1).ToArray();
}

// Modalita amministratore: esegue le righe date e riporta cio che il server
// risponde nel proprio log. Serve a guardare e a correggere il mondo vero senza
// doverci entrare a giocare.
bool modoAdmin = args.Length > 0 && args[0] == "admin";
string[] righeAdmin = modoAdmin ? args.Skip(1).ToArray() : Array.Empty<string>();
if (modoAdmin) args = Array.Empty<string>();

int clients = args.Length > 0 ? int.Parse(args[0]) : 50;
int seconds = args.Length > 1 ? int.Parse(args[1]) : 60;
string host = args.Length > 2 ? args[2] : "127.0.0.1";
int port    = args.Length > 3 ? int.Parse(args[3]) : 27015;
string api  = args.Length > 4 ? args[4] : "http://127.0.0.1:5080";
if (modoBot) api = argBot.Length > 3 ? argBot[3] : "http://127.0.0.1:5081";

// Le prove sulle regole usano nomi propri: il banco le dichiara amministratrici
// per poter preparare gli scenari, e non si vuole che quel potere finisca su un
// account che serve anche ad altro.
string prefisso = modoRegole || modoAdmin ? "sonda" : "carico";
if (modoAdmin) { clients = 1; Console.WriteLine($"Modalita amministratore su {host}:{port}"); }
else if (modoRegole) { clients = 5; if (metaPersistenza == null) Console.WriteLine($"Prova sulle regole su {host}:{port}"); }
else if (!modoBot) Console.WriteLine($"Prova di carico: {clients} client per {seconds}s su {host}:{port}");

// ---- account -------------------------------------------------------------
// Servono token veri: l'autenticazione e obbligatoria e provarla senza
// significherebbe misurare un percorso che in produzione non esiste.
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
var tokens = new List<string>(clients);
if (modoBot) return BotInGioco.Vai(argBot, Accedi);

for (int i = 0; i < clients; i++)
{
    string name = $"{prefisso}{i:D4}";
    string token = await Accedi(name);
    if (token == null) { Console.WriteLine($"  {name}: autenticazione fallita"); continue; }
    tokens.Add(token);
    if ((i + 1) % 25 == 0) Console.WriteLine($"  autenticati {i + 1}/{clients}");
}
Console.WriteLine($"token ottenuti: {tokens.Count}/{clients}");

// Accesso, e registrazione solo se l'account non c'e' ancora (401). Un errore
// della web API (500, tempo scaduto) non vuol dire "account mancante": prima
// si provava a registrarsi lo stesso, la registrazione cadeva sul nome gia'
// preso e la sonda restava senza token, cioe' una prova fallita per un
// intoppo del database e non per le regole (P11). Ora si riprova un paio di
// volte, e se non va si scrive perche'.
async Task<string> Accedi(string name)
{
    string ultimo = null;
    for (int tentativo = 1; tentativo <= 3; tentativo++)
    {
        var (token, stato) = await Auth("login", name);
        if (token != null) return token;
        if (stato == 401)
        {
            (token, stato) = await Auth("register", name);
            if (token != null) return token;
        }
        ultimo = stato == 0 ? "nessuna risposta" : $"HTTP {stato}";
        if (stato == 400) break;
        await Task.Delay(1000 * tentativo);
    }
    Console.WriteLine($"  {name}: accesso non riuscito dopo i tentativi ({ultimo})");
    return null;
}

// Il token, oppure il codice HTTP del rifiuto (0 se la web API non ha risposto).
async Task<(string token, int stato)> Auth(string endpoint, string name)
{
    try
    {
        var r = await http.PostAsJsonAsync($"{api}/auth/{endpoint}",
                                           new { name, password = "caricocarico" });
        if (!r.IsSuccessStatusCode) return (null, (int)r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<AuthReply>();
        return (body?.token, 200);
    }
    catch { return (null, 0); }
}

// ---- modalita amministratore ---------------------------------------------
if (modoAdmin)
{
    if (tokens.Count == 0) { Console.WriteLine("nessun token: annullo"); return 1; }

    using var sonda = new Sonda(tokens[0], host, port);
    if (!sonda.Attendi(() => sonda.Pronta)) { Console.WriteLine("handshake non completato"); return 1; }

    foreach (var riga in righeAdmin)
    {
        Console.WriteLine($"  > {riga}");
        sonda.Admin(riga);
        // Le risposte dei comandi di amministrazione finiscono nel log del
        // server, non sulla rete: qui si aspetta solo che vengano eseguiti.
        sonda.Attendi(() => false, 0.8);
    }
    sonda.Attendi(() => false, 1.5);
    Console.WriteLine("eseguito; l'esito e nel log del server");
    return 0;
}

// ---- prova sulle regole --------------------------------------------------
if (modoRegole)
{
    if (tokens.Count < 5) { Console.WriteLine("servono cinque token: prova annullata"); return 1; }

    // Il bersaglio della moderazione: un account suo, non amministratore. Il
    // token si chiede ogni volta, perche' un bando non tocca l'account web.
    string TokenBersaglio() =>
        Accedi(Regole.Bersaglio).Result;

    // Le due sonde degli identificativi (P10): account loro, cosi' gli zaini
    // delle altre prove di persistenza non c'entrano. Si preparano dopo lo
    // zaino perche' i loro numeri devono essere i piu' alti, e non toccano il
    // mondo. Nel giro intero hanno gia' giocato nel santuario, quindi il
    // resoconto le conta gia'.
    string TokenSonda(int i)
    {
        var n = $"{prefisso}{i:D4}";
        return Accedi(n).Result;
    }

    // L'orda d'ufficio prima dello zaino, e dopo il riavvio lo zaino prima
    // dell'orda: la sonda che controlla lo zaino deve essere l'ultima a uscire
    // prima di spegnere e la prima a entrare dopo.
    //
    // La moderazione usa la prima sonda e non la quarta: prima di tutto,
    // e dopo il riavvio per ultima, cosi' non si mette in mezzo.
    // Lo spegnimento ha la sua sonda, amministratrice solo per darsi il legno:
    // lo zaino delle altre prove di persistenza non c'entra.
    if (metaPersistenza == "spegnimento-prepara")
        return ProvaSpegnimento.Prepara(TokenSonda(16), host, port) ? 0 : 1;
    if (metaPersistenza == "spegnimento-docker")
        return ProvaSpegnimento.PreparaDocker(TokenSonda(16), host, port) ? 0 : 1;
    if (metaPersistenza == "spegnimento-verifica")
        return ProvaSpegnimento.Verifica(TokenSonda(16), host, port) ? 0 : 1;

    if (metaPersistenza == "prepara")
        return Regole.CoviPrepara(tokens[1], host, port)
             & Regole.RadicatiPrepara(tokens[1], host, port)
             & Regole.VillaggiPrepara(tokens[1], host, port)
             & Regole.AffioramentoPrepara(tokens[1], host, port)
             & Regole.ModerazionePrepara(tokens[0], host, port)
             & Regole.OrdaPrepara(tokens[3], host, port)
             & Regole.ATerraPrepara(tokens[1], tokens[0], host, port)
             & Regole.ResocontoPrepara(tokens[4], host, port)
             & Regole.PersistenzaPrepara(tokens[3], host, port)
             & Regole.IdOggettiPrepara(TokenSonda(5), TokenSonda(6), host, port) ? 0 : 1;
    if (metaPersistenza == "verifica")
        return Regole.PersistenzaVerifica(tokens[3], host, port, "dopo il riavvio")
             & Regole.IdOggettiVerifica(TokenSonda(5), TokenSonda(6), host, port)
             & Regole.CoviVerifica(tokens[1], host, port)
             & Regole.ATerraVerifica(tokens[1], host, port)
             & Regole.OrdaVerifica(tokens[3], host, port)
             & Regole.RadicatiVerifica(tokens[1], host, port)
             & Regole.VillaggiVerifica(tokens[1], host, port)
             & Regole.AffioramentoVerifica(tokens[1], host, port)
             & Regole.ResocontoVerifica(tokens[4], host, port)
             & Regole.ModerazioneVerifica(tokens[0], TokenBersaglio, host, port) ? 0 : 1;

    // Il terzo account non e' fra gli amministratori: serve proprio a
    // verificare che senza quel titolo i comandi non funzionino.
    var prove = new (string Nome, Func<bool> Esegui)[]
    {
        ("tetto di strutture",      () => Regole.TettoStrutture(tokens[0], host, port)),
        ("palizzate",               () => Regole.Palizzate(tokens[0], tokens[1], host, port)),
        ("coste storte",            () => Regole.Coste(tokens[0], host, port)),
        ("rinascita allo stendardo",() => Regole.RinascitaAlloStendardo(tokens[0], host, port)),
        ("territorio",              () => Regole.Territorio(tokens[0], tokens[1], host, port)),
        ("riparazione stendardo",   () => Regole.RiparazioneStendardo(tokens[0], host, port)),
        ("amministrazione chiusa",  () => Regole.AmministrazioneChiusa(tokens[2], host, port)),
        ("catalogo ricette",        () => Regole.CatalogoRicette(tokens[1], host, port)),
        ("protocollo delle abilita",() => Regole.ProtocolloAbilita(tokens[2], host, port)),
        ("catalogo e stato abilita",() => Regole.CatalogoEStatoAbilita(tokens[1], host, port)),
        ("comandi di prova abilita",() => Regole.ComandiDiProvaAbilita(tokens[1], host, port)),
        ("bastone e scudo",         () => Regole.BastoneEScudo(tokens[1], host, port)),
        ("armature",                () => Regole.Armature(tokens[1], host, port)),
        ("armatura vista dagli altri", () => Regole.ArmaturaVistaDagliAltri(tokens[1], tokens[0], host, port)),
        ("arma vista dagli altri",  () => Regole.ArmaVistaDagliAltri(tokens[1], tokens[0], host, port)),
        ("doni visti dagli altri", () => Regole.DoniVistiDagliAltri(tokens[1], tokens[0], host, port)),
        // G15c: sonda0017, account suo e mai entrato, cosi' non ha ancora scelto
        // il corpo (la 16 e' il bersaglio della moderazione).
        ("corpo scelto",            () => Regole.CorpoScelto(TokenSonda(17), tokens[0], host, port)),
        // A7b: sonda0018, account suo e mai entrato, cosi' non ha ancora scelto
        // la fazione.
        ("fazione scelta",          () => Regole.FazioneScelta(TokenSonda(18), tokens[0], host, port)),
        ("mangiare cura",           () => Regole.MangiareCura(tokens[1], host, port)),
        ("bauli",                   () => Regole.Bauli(tokens[1], host, port)),
        ("agricoltura",             () => Regole.Agricoltura(tokens[1], host, port)),
        ("depositi",                () => Regole.Depositi(tokens[1], host, port)),
        ("combinazioni",            () => Regole.Combinazioni(tokens[1], host, port)),
        ("terra che si consuma",    () => Regole.TerraSiConsuma(tokens[1], host, port)),
        ("segno di prova",          () => Regole.SegnoDiProva(tokens[1], host, port)),
        ("riparare",                () => Regole.Riparare(tokens[1], host, port)),
        ("barca in acqua",          () => Regole.BarcaInAcqua(tokens[1], host, port)),
        ("fame e sete",             () => Regole.FameESete(tokens[1], host, port)),
        ("carcassa",                () => Regole.Carcassa(tokens[1], tokens[0], host, port)),
        ("morire costa",            () => Regole.MorireCosta(tokens[1], host, port)),
        ("a terra contro le creature", () => Regole.ATerraControLeCreature(tokens[1], tokens[0], host, port)),
        ("avvisi sugli unici",      () => Regole.AvvisiSugliUnici(tokens[1], tokens[0], host, port)),
        // Prima di ogni era rigogliosa: le vene si contano com'e' nato il mondo.
        ("vene di cristallo",       () => Regole.VeneDiCristallo(tokens[1], host, port)),
        ("radicati",                () => Regole.IRadicati(tokens[1], host, port)),
        ("villaggi",                () => Regole.IVillaggi(tokens[1], tokens[0], host, port)),
        ("covi",                    () => Regole.ICovi(tokens[1], tokens[0], host, port)),
        ("bottino dei radicati", () => Regole.BottinoDeiRadicati(tokens[1], host, port)),
        ("quest comuni",            () => Regole.QuestComuni(tokens[1], tokens[0], host, port)),
        ("quest rare",              () => Regole.QuestRare(tokens[1], tokens[0], host, port)),
        ("belva forte",             () => Regole.BelvaForte(tokens[1], tokens[0], host, port)),
        ("quest epiche",            () => Regole.QuestEpiche(tokens[1], tokens[0], host, port)),
        // Presto: per provare la soglia il mondo non deve essere gia' pieno di
        // Precursori lasciati dalle prove di dopo.
        ("tetto dei precursori",    () => Regole.TettoDeiPrecursori(tokens[1], tokens[0], host, port)),
        // Anche questa vuole il mondo lontano dal tetto (A9n).
        ("precursori nei covi",     () => Regole.PrecursoriNeiCovi(tokens[1], tokens[0], host, port)),
        ("carestia",                () => Regole.Carestia(tokens[1], tokens[0], host, port)),
        ("echi",                    () => Regole.Echi(tokens[1], tokens[0], host, port)),
        ("riparazione",             () => Regole.Riparazione(tokens[1], tokens[0], host, port)),
        ("era rigogliosa",          () => Regole.EraRigogliosa(tokens[1], host, port)),
        // Dalla sonda0005 alla sonda0015: il santuario vuole dieci giocatori in
        // due fazioni, piu' uno che esce prima. Si autenticano solo qui, e la
        // prova sta dopo l'era rigogliosa: quella conta i cristalli comparsi
        // dall'avvio, e i secondi spesi prima di lei la fanno partire col
        // mondo gia' pieno.
        ("santuario",               () =>
        {
            var st = Enumerable.Range(5, 11)
                .Select(i => Accedi($"{prefisso}{i:D4}").Result)
                .ToArray();
            if (st.Any(t => t == null)) { Console.WriteLine("  FALLITA: sonde del santuario non autenticate"); return false; }
            return Regole.Santuario(st, host, port);
        }),
        ("custode",                 () => Regole.Custode(tokens[1], host, port)),
        ("mosse del custode",       () => Regole.MosseDelCustode(tokens[1], tokens[0], host, port)),
        ("sonno del custode",       () => Regole.SonnoDelCustode(tokens[1], tokens[0], host, port)),
        ("bottino del custode",     () => Regole.BottinoDelCustode(tokens[1], tokens[0], host, port)),
        ("equipaggiamento dal custode", () => Regole.EquipaggiamentoDalCustode(tokens[1], host, port)),   // A14q
        ("registro di gioco",      () => Regole.RegistroDiGioco(tokens[1], tokens[4], host, port)),
        // La sonda0004 e' quella del registro: i doni e i conti del rituale
        // vero non devono finire addosso a chi raccoglie nelle prove di prima.
        ("rituali e rischio",       () => Regole.RitualiERischio(tokens[4], host, port)),
        ("altarini",                () => Regole.Altarini(tokens[4], host, port)),
        ("tiro nuovo",              () => Regole.TiroNuovo(tokens[4], host, port)),
        ("doni di torak",           () => Regole.DoniDiTorak(tokens[4], tokens[1], host, port)),
        ("conti nuovi",             () => Regole.ContiNuovi(tokens[4], tokens[0], host, port)),
        ("terra ferita",            () => Regole.TerraFerita(tokens[4], tokens[0], host, port)),
        // Dopo le prove che lasciano cicatrici: la riparazione riuscita le
        // cancella tutte (T3b).
        ("cicatrici e riparazione", () => Regole.CicatriciERiparazione(tokens[1], tokens[0], host, port)),
        // Dopo il santuario: controlla anche che i suoi riti siano nel resoconto.
        ("resoconto del mondo",     () => Regole.ResocontoDelMondo(tokens[4], host, port)),
        ("persistenza al rientro",  () => Regole.PersistenzaAlRientro(tokens[3], host, port)),
        // In fondo: l'era rigogliosa conta il tempo dall'avvio, e queste due
        // non devono spostarla.
        ("statistiche in partita",  () => Regole.StatisticheInPartita(tokens[1], tokens[0], host, port)),
        ("usura che rende meno",    () => Regole.UsuraCheRendeMeno(tokens[1], tokens[0], host, port)),
        ("abilita della spada",     () => Regole.AbilitaDellaSpada(tokens[1], tokens[0], tokens[4], host, port)),
        ("abilita viste partire",   () => Regole.AbilitaVistePartire(tokens[1], tokens[0], tokens[4], host, port)),
        ("effetti a tempo",         () => Regole.EffettiATempo(tokens[1], tokens[0], host, port)),
        ("stati visti dagli altri", () => Regole.StatiVistiDagliAltri(tokens[1], tokens[0], host, port)),
        ("resto della spada",       () => Regole.RestoDellaSpada(tokens[1], tokens[0], tokens[4], host, port)),
        ("lancia",                  () => Regole.Lancia(tokens[1], tokens[0], tokens[4], host, port)),
        ("arco",                    () => Regole.Arco(tokens[1], tokens[0], tokens[4], host, port)),
        ("bastone",                 () => Regole.Bastone(tokens[1], tokens[0], tokens[4], host, port)),
        ("abilita dei doni",        () => Regole.AbilitaDeiDoni(tokens[1], tokens[0], tokens[4], host, port)),
        ("un solo dono",            () => Regole.UnSoloDono(tokens[1], tokens[0], host, port)),
        ("stato dei doni",          () => Regole.StatoDeiDoni(tokens[1], tokens[0], host, port)),
        ("doni tolti",              () => Regole.DoniTolti(tokens[1], tokens[0], host, port)),
        ("abilita uniche",          () => Regole.AbilitaUniche(tokens[1], tokens[0], tokens[4], host, port)),
        ("stato delle uniche",      () => Regole.StatoDelleUniche(tokens[1], tokens[0], host, port)),
        ("effetti delle uniche",    () => Regole.UnicheA14o3(tokens[1], tokens[0], tokens[4], host, port)),
        ("altre uniche",            () => Regole.UnicheA14o4(tokens[1], tokens[0], tokens[4], host, port)),
        ("passiva dello scudo",     () => Regole.PassivaDelloScudo(tokens[1], host, port)),
        ("classi",                  () => Regole.Classi(tokens[1], tokens[0], host, port)),
        ("guerriero",               () => Regole.Guerriero(tokens[1], tokens[0], tokens[4], host, port)),
        ("passive del guerriero",   () => Regole.PassiveDelGuerriero(tokens[1], tokens[0], host, port)),
        ("sfida e provocazione",    () => Regole.SfidaEProvocazione(tokens[1], tokens[0], host, port)),
        ("provocazione sui giocatori", () => Regole.ProvocazioneSuiGiocatori(tokens[1], tokens[0], host, port)),
        ("cacciatore",              () => Regole.Cacciatore(tokens[1], tokens[0], host, port)),
        ("tagliola ed esca",        () => Regole.TagliolaEdEsca(tokens[1], tokens[0], host, port)),
        ("passive del cacciatore",  () => Regole.PassiveDelCacciatore(tokens[1], tokens[0], host, port)),
        ("invisibilita",            () => Regole.Invisibilita(tokens[1], tokens[0], tokens[4], host, port)),
        ("esploratore",             () => Regole.Esploratore(tokens[1], tokens[0], host, port)),
        ("fumo e sosia",            () => Regole.FumoESosia(tokens[1], tokens[0], host, port)),
        ("occhio d'aquila",         () => Regole.OcchioDAquila(tokens[1], tokens[0], host, port)),
        ("passive dell'esploratore", () => Regole.PassiveDellEsploratore(tokens[1], tokens[0], host, port)),
        ("mago",                    () => Regole.Mago(tokens[1], tokens[0], host, port)),
        ("discepolo",               () => Regole.Discepolo(tokens[1], tokens[0], host, port)),
        ("passive del discepolo",   () => Regole.PassiveDelDiscepolo(tokens[1], tokens[0], host, port)),
        ("accolito",                () => Regole.Accolito(tokens[1], tokens[0], host, port)),
        ("muro di cenere",          () => Regole.MuroDiCenere(tokens[1], tokens[0], host, port)),
        ("passive dell'accolito", () => Regole.PassiveDellAccolito(tokens[1], tokens[0], host, port)),
        ("punti e livelli",         () => Regole.PuntiELivelli(tokens[1], tokens[0], host, port)),
        ("adepto",                  () => Regole.Adepto(tokens[1], tokens[0], host, port)),
        ("fiamma persistente",      () => Regole.FiammaPersistente(tokens[1], tokens[0], host, port)),
        ("passive dell'adepto",     () => Regole.PassiveAdepto(tokens[1], tokens[0], host, port)),
        ("evoluzioni del mago",     () => Regole.EvoluzioniDelMago(tokens[1], tokens[0], host, port)),
        // Verso la fine: i due Doni che usa restano ai Radicati fino al giro dopo (T3e2).
        ("doni ai radicati",        () => Regole.DoniAiRadicati(tokens[1], tokens[0], host, port)),
        // Anche questa: il Dono consumato resta ai Radicati fino al giro dopo (T3d).
        ("usura ai radicati",       () => Regole.UsuraAiRadicati(tokens[1], host, port)),
        ("affioramento",            () => Regole.LAffioramento(tokens[1], tokens[0], host, port)),
        ("silenzio",                () => Regole.Silenzio(tokens[0], TokenBersaglio(), host, port)),
        ("bando",                   () => Regole.Bando(tokens[0], TokenBersaglio, host, port)),
        // T3g: per ultima, perche' guarda i testi raccolti da tutte le altre.
        ("testi dei doni di torak", () => Regole.TestiDeiDoni(tokens[1], host, port)),
    };

    // Le altre prove girano senza le guardie dei cristalli (A9d): stanno
    // sull'isola centrale, dove molte prove colpiscono e contano bersagli.
    // E senza l'Affioramento (A9f), che l'orologio spinto avanti farebbe spuntare.
    int falliti = Regole.TogliRadicati(tokens[1], host, port) ? 0 : 1;
    if (!Regole.SpegniAffioramento(tokens[1], host, port)) falliti++;
    // E senza gli abitanti dei villaggi (A9h).
    if (!Regole.TogliVillaggi(tokens[1], host, port)) falliti++;
    // E senza i covi dei Radicati (A9m).
    if (!Regole.TogliCovi(tokens[1], host, port)) falliti++;
    // Per cercare un guasto si puo' far girare solo qualche prova, coi nomi
    // separati da virgole in PRECURSORI_PROVE (P13): per esempio
    // $env:PRECURSORI_PROVE = "santuario". Vuota, girano tutte come sempre.
    var solo = (Environment.GetEnvironmentVariable("PRECURSORI_PROVE") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (solo.Length > 0)
    {
        prove = prove.Where(p => solo.Contains(p.Nome)).ToArray();
        Console.WriteLine($"solo le prove in PRECURSORI_PROVE: {string.Join(", ", prove.Select(p => p.Nome))}");
    }
    foreach (var (nome, esegui) in prove)
    {
        Console.WriteLine();
        bool ok;
        try { ok = esegui(); }
        catch (Exception ex) { Console.WriteLine($"  FALLITA con eccezione: {ex.Message}"); ok = false; }
        if (!ok) falliti++;
    }

    Console.WriteLine();
    Console.WriteLine($"prove: {prove.Length - falliti}/{prove.Length} superate");
    return falliti == 0 ? 0 : 1;
}

// ---- client --------------------------------------------------------------
var bots = new List<Bot>();
for (int i = 0; i < tokens.Count; i++) bots.Add(new Bot(tokens[i], host, port, i, tokens.Count));

Console.WriteLine($"i primi {Bot.DisperseSeconds:F0}s servono a sparpagliare i bot; " +
                  "poi restano perlopiu fermi, come gioca la gente.");

var sw = Stopwatch.StartNew();
uint seq = 0;
var rng = new Random(1234);

while (sw.Elapsed.TotalSeconds < seconds)
{
    foreach (var b in bots) b.Poll();

    // Input a 30 Hz come il client vero: e il messaggio piu frequente e quello
    // che decide il costo reale.
    if (sw.ElapsedMilliseconds % 33 < 5)
    {
        seq++;
        foreach (var b in bots) b.SendInput(seq, rng, sw.Elapsed.TotalSeconds);
    }

    Thread.Sleep(2);
}

// ---- risultati -----------------------------------------------------------
int connected = bots.Count(b => b.HandshakeOk);
long bytes    = bots.Sum(b => b.BytesIn);
long snaps    = bots.Sum(b => b.Snapshots);
double secs   = sw.Elapsed.TotalSeconds;

Console.WriteLine();
Console.WriteLine("===== ESITO =====");
Console.WriteLine($"client collegati      : {connected}/{tokens.Count}");
Console.WriteLine($"rifiutati o caduti    : {tokens.Count - connected}");
Console.WriteLine($"snapshot interi       : {snaps}  ({snaps / Math.Max(1, connected) / secs:F1}/s per client)");

long deltas = bots.Sum(b => b.Deltas);
if (deltas > 0)
{
    long conf = bots.Sum(b => b.Confronti);
    long div  = bots.Sum(b => b.Divergenze);
    long peggio = bots.Max(b => b.PeggiorDivergenza);
    Console.WriteLine($"differenziali         : {deltas}  ({deltas / Math.Max(1, connected) / secs:F1}/s per client)");
    Console.WriteLine($"verifica ricostruzione: {conf} confronti col fotogramma intero, " +
                      $"{div} entita fuori posto ({(double)div / Math.Max(1, conf):F2} per confronto, " +
                      $"peggior caso {peggio})");
}
Console.WriteLine($"traffico in ingresso  : {bytes / 1024.0 / 1024.0:F1} MB  " +
                  $"({bytes / secs / 1024.0:F0} KB/s totali, " +
                  $"{bytes / secs / 1024.0 / Math.Max(1, connected):F1} KB/s per client)");
Console.WriteLine($"durata                : {secs:F0}s");
Console.WriteLine("=================");

foreach (var b in bots) b.Stop();
return 0;

sealed class AuthReply { public string token { get; set; } public string name { get; set; } }

sealed class Bot
{
    readonly NetManager _net;
    NetPeer _peer;
    readonly string _token;

    public bool HandshakeOk;
    public long BytesIn;
    public long Snapshots;
    public long Deltas;

    // Mondo ricostruito applicando i differenziali, e quanto si scosta dai
    // fotogrammi interi.
    readonly HashSet<ulong> _mondo = new();
    public long Confronti, Divergenze, PeggiorDivergenza;

    // Ogni bot ha una direzione sua e una cadenza sua: e cosi che si sparpagliano
    // invece di restare tutti addosso ai quattro punti di comparsa.
    readonly float _headingX, _headingY;
    readonly double _phase;

    public Bot(string token, string host, int port, int index, int total)
    {
        _token = token;
        double a = Math.PI * 2 * index / Math.Max(1, total);
        _headingX = (float)Math.Cos(a);
        _headingY = (float)Math.Sin(a);
        _phase = (double)index / Math.Max(1, total);
        var listener = new EventBasedNetListener();

        listener.PeerConnectedEvent += p =>
        {
            _peer = p;
            Send(NetMsgType.HandshakeRequest, new HandshakeRequest
            {
                ClientBuild = "loadtest", AuthToken = _token,
            });
        };

        listener.NetworkReceiveEvent += (p, r, ch, d) =>
        {
            var raw = r.GetRemainingBytes();
            BytesIn += raw.Length;
            try
            {
                var env = MsgPack.UnpackEnvelope(raw);
                if (env.Type == NetMsgType.HandshakeOk) HandshakeOk = true;
                else if (env.Type == NetMsgType.WorldSnapshot)
                {
                    Snapshots++;
                    var full = MessagePack.MessagePackSerializer
                                   .Deserialize<WorldSnapshotMsg>(env.Payload);

                    // Il fotogramma intero e la verita. Se il mondo ricostruito
                    // dai delta non gli somiglia, i differenziali sono economici
                    // e sbagliati — che e peggio che costosi e giusti.
                    if (Deltas > 0)
                    {
                        var vero = new HashSet<ulong>(full.Entities.Select(e => e.EntityId));
                        int diff = vero.Except(_mondo).Count() + _mondo.Except(vero).Count();
                        Confronti++;
                        Divergenze += diff;
                        if (diff > PeggiorDivergenza) PeggiorDivergenza = diff;
                    }

                    _mondo.Clear();
                    foreach (var e in full.Entities) _mondo.Add(e.EntityId);
                }
                else if (env.Type == NetMsgType.DeltaSnapshot)
                {
                    Deltas++;
                    var delta = MessagePack.MessagePackSerializer
                                    .Deserialize<DeltaSnapshotMsg>(env.Payload);
                    foreach (var e in delta.Upserts)  _mondo.Add(e.EntityId);
                    foreach (var id in delta.Despawns) _mondo.Remove(id);
                }
            }
            catch { /* il conteggio dei byte vale comunque */ }
        };

        _net = new NetManager(listener) { AutoRecycle = true, DisconnectTimeout = 15_000 };
        _net.Start();
        _net.Connect(host, port, "precursori");
    }

    public void Poll() => _net.PollEvents();

    // Quanto dura la fase di sparpagliamento, in secondi.
    public const double DisperseSeconds = 30;

    public void SendInput(uint seq, Random rng, double elapsed)
    {
        if (_peer == null || !HandshakeOk) return;

        float mx, my;
        if (elapsed < DisperseSeconds)
        {
            // Fase 1: ognuno per la sua strada, per allontanarsi dai punti di
            // comparsa e occupare celle diverse della griglia.
            mx = _headingX; my = _headingY;
        }
        else
        {
            // Fase 2: come gioca la gente davvero. Si sta fermi a raccogliere o
            // costruire e ogni tanto ci si sposta di poco. Un giocatore che
            // scatta a caso trenta volte al secondo non esiste, e misurare quello
            // vuol dire misurare un carico che in partita non capita mai.
            double t = elapsed * 0.12 + _phase * 10;
            bool moving = (t % 1.0) < 0.25;          // in moto un quarto del tempo
            if (moving)
            {
                double dir = t * 2.7;
                mx = (float)Math.Cos(dir) * 0.6f;
                my = (float)Math.Sin(dir) * 0.6f;
            }
            else { mx = 0; my = 0; }
        }

        Send(NetMsgType.Input, new InputMsg { Seq = seq, MoveX = mx, MoveY = my },
             DeliveryMethod.Unreliable);
    }

    void Send<T>(NetMsgType type, T payload, DeliveryMethod how = DeliveryMethod.ReliableOrdered)
    {
        if (_peer == null) return;
        var env = new Envelope { Type = type, Payload = MessagePack.MessagePackSerializer.Serialize(payload) };
        var w = new NetDataWriter();
        w.Put(MessagePack.MessagePackSerializer.Serialize(env));
        _peer.Send(w, how);
    }

    public void Stop() => _net.Stop();
}
