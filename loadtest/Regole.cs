// Prove sulle regole, non sulle prestazioni.
//
// Il banco di carico misura quanto costa il server. Questo verifica che dica di
// no quando deve e che porti la gente dove deve. Sono due domande diverse e la
// seconda si dimentica piu' facilmente, perche' una regola sbagliata non
// rallenta niente: si nota mesi dopo, quando qualcuno attraversa un muro.
using LiteNetLib;
using LiteNetLib.Utils;
using Precursori.Shared.Net;

/// <summary>
/// Un client di prova che sa dov'e'. Serve la posizione, perche' le regole da
/// verificare qui — un muro che ferma, una rinascita che porta a casa — si
/// vedono solo guardando dove il giocatore finisce davvero.
/// </summary>
sealed class Sonda : IDisposable
{
    readonly NetManager _net;
    NetPeer _peer;
    ulong _playerId;

    public bool Pronta;
    public float X, Y, Z;

    /// L'id con cui il server ci mostra a noi stessi.
    public ulong Id => _playerId;
    public bool Vista;                 // vero appena il server ci ha mostrato a noi stessi
    public CraftResultMsg UltimoCraft;
    public RepairResultMsg UltimaRiparazione;

    /// Il catalogo ricevuto all'ingresso. La posizione nell'elenco e' anche
    /// l'identificatore con cui si chiede di creare una ricetta precisa.
    public RecipeInfo[] Ricette = Array.Empty<RecipeInfo>();

    public int IndiceRicetta(string nome)
    {
        for (int i = 0; i < Ricette.Length; i++)
            if (string.Equals(Ricette[i].ResultName, nome, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    public ConsumeResultMsg UltimoConsumo;
    public ChestContentsMsg UltimoBaule;
    public WorldVitalityMapMsg UltimaVitalita;
    public MatchStateMsg UltimaPartita;
    public RitualResultMsg UltimoRituale;
    public SanctuaryStateMsg UltimoSantuario;
    public OutcropStateMsg UltimoAffioramento;   // A9f
    public volatile VillageTalkMsg UltimaParola;   // A9h
    public volatile VillageAlertMsg UltimaAllerta;   // A9k
    public volatile DenInteriorMsg UltimoInterno;    // A9m2

    /// Le cicatrici del terreno come le tiene il client (T3b): un elenco
    /// completo le sostituisce, uno parziale le aggiunge. Sotto lock
    /// (Cicatrici); ElenchiCicatrici conta gli elenchi completi arrivati.
    public readonly List<TerrainScar> Cicatrici = new();
    public int ElenchiCicatrici;

    public int QuanteCicatrici()
    {
        lock (Cicatrici) return Cicatrici.Count;
    }

    /// Lo stato dell'Affioramento secondo il server (comando admin
    /// "affioramento", piu' eventuali argomenti).
    public Dictionary<string, string> StatoAffioramento(string argomenti = "") =>
        StatoAdmin("affioramento", argomenti);

    /// Le ultime statistiche mandate dal server, e l'armatura indossata
    /// (A14e1), con quanti ne sono arrivati.
    public volatile PlayerStatsMsg Statistiche;
    public int StatisticheRicevute;
    public volatile EquipmentStateMsg Indossati;
    public int IndossatiRicevuti;

    /// Indossare un esemplare dello zaino (l'esito si legge con Esito(113)).
    public void Indossa(ulong istanza) =>
        Comando(113, CommandType.Equip,
            MessagePack.MessagePackSerializer.Serialize(new EquipCommand { InstanceId = istanza }));

    /// Togliere il pezzo di uno slot (l'esito si legge con Esito(113)).
    public void Togli(EquipSlot slot) =>
        Comando(113, CommandType.Equip,
            MessagePack.MessagePackSerializer.Serialize(new EquipCommand { Slot = slot, InstanceId = 0 }));

    /// Gli eventi del mondo ricevuti, in ordine di arrivo.
    public readonly List<WorldEventMsg> Eventi = new();

    public bool HaEvento(WorldEventKind tipo)
    {
        lock (Eventi) return Eventi.Exists(e => e.Kind == tipo);
    }

    /// I messaggi di chat ricevuti, solo il testo, in ordine di arrivo.
    public readonly List<string> Chat = new();

    /// T3g: i testi che il server manda ai giocatori, raccolti da tutte le
    /// sonde del giro e senza doppioni: chat (tranne le risposte "admin"),
    /// avvisi e registro, esiti dei rituali, parole dei villaggi, origine dei
    /// modificatori. L'ultima prova ci cerca "Precursore".
    public static readonly HashSet<string> TestiPerGiocatori = new();

    static void Testo(string t)
    {
        if (!string.IsNullOrEmpty(t)) lock (TestiPerGiocatori) TestiPerGiocatori.Add(t);
    }

    /// <summary>
    /// Quanti cristalli ci sono a terra in tutto il mondo, secondo il server
    /// (comando admin "contacristalli"). -1 se la risposta non arriva.
    /// </summary>
    public int ContaCristalli()
    {
        const string Testa = "cristalli a terra: ";
        int gia;
        lock (Chat) gia = Chat.Count;
        Admin("contacristalli");
        string riga = null;
        Attendi(() => { lock (Chat) riga = Chat.Skip(gia).LastOrDefault(t => t.StartsWith(Testa)); return riga != null; }, 5);
        return riga != null && int.TryParse(riga.Substring(Testa.Length), out int n) ? n : -1;
    }

    /// <summary>
    /// Manda un comando admin e aspetta la riga di chat locale che comincia con
    /// <paramref name="testa"/>; ne restituisce il resto, o null se non arriva.
    /// </summary>
    public string ChiediAdmin(string comando, string testa)
    {
        int gia;
        lock (Chat) gia = Chat.Count;
        Admin(comando);
        string riga = null;
        Attendi(() => { lock (Chat) riga = Chat.Skip(gia).LastOrDefault(t => t.StartsWith(testa)); return riga != null; }, 5);
        return riga?.Substring(testa.Length);
    }

    /// Quanti rituali con esito ha alle spalle questa sonda, secondo il server
    /// (comando admin "rituali"); con <paramref name="fissa"/>, prima li fissa.
    /// -1 se la risposta non arriva.
    public int RitualiFatti(int? fissa = null)
    {
        var r = ChiediAdmin(fissa is int n ? $"rituali {n}" : "rituali", "rituali fatti: ");
        return r != null && int.TryParse(r, out int v) ? v : -1;
    }

    /// <summary>
    /// Lo stato del santuario e dell'orda secondo il server (comando admin
    /// "santuario", piu' eventuali argomenti): "stato", "orda", "capi",
    /// "sparsa", "in attesa", "tornati", "cristalli alti a terra". Vuoto se la
    /// risposta non arriva.
    /// </summary>
    public Dictionary<string, string> StatoSantuario(string argomenti = "") => StatoAdmin("santuario", argomenti);

    /// <summary>
    /// Gli Echi secondo il server (comando admin "echi", piu' eventuali
    /// argomenti): "eco", "vaganti", "divoratori", "araldi", "con cristallo",
    /// "a caccia", "da ricreare", "cristalli alti a terra".
    /// </summary>
    public Dictionary<string, string> StatoEchi(string argomenti = "") => StatoAdmin("echi", argomenti);

    /// Un numero dallo stato, -1 se manca.
    public static int Numero(Dictionary<string, string> stato, string chiave) =>
        stato.TryGetValue(chiave, out var v) && int.TryParse(v, out int n) ? n : -1;

    /// Il tetto e il conto dei Precursori secondo il server (comando admin
    /// "precursori", A9c).
    public Dictionary<string, string> StatoPrecursori() => StatoAdmin("precursori", "");

    Dictionary<string, string> StatoAdmin(string comando, string argomenti)
    {
        string Testa = comando + ": ";
        int gia;
        lock (Chat) gia = Chat.Count;
        Admin((comando + " " + argomenti).Trim());
        string riga = null;
        Attendi(() => { lock (Chat) riga = Chat.Skip(gia).LastOrDefault(t => t.StartsWith(Testa)); return riga != null; }, 5);
        var stato = new Dictionary<string, string>();
        if (riga == null) return stato;
        foreach (var voce in riga.Substring(Testa.Length).Split(", "))
        {
            int sp = voce.LastIndexOf(' ');
            if (sp > 0) stato[voce[..sp]] = voce[(sp + 1)..];
        }
        return stato;
    }

    public static string Descrivi(Dictionary<string, string> stato) =>
        stato.Count == 0 ? "(nessuna risposta)" : string.Join(", ", stato.Select(kv => $"{kv.Key} {kv.Value}"));

    /// Il registro di gioco come lo vedrebbe il client: sostituito da ogni
    /// WorldJournal, allungato da ogni WorldEvent.
    public readonly List<WorldEventMsg> Registro = new();
    public int RegistriRicevuti;

    /// L'ultimo stato delle abilita mandato dal server (A14b), e quanti ne sono
    /// arrivati.
    public volatile AbilityStateMsg Abilita;
    public int AbilitaRicevute;

    /// L'ultimo stato dei Doni di Torak mandato dal server (A14n4), e quanti
    /// ne sono arrivati.
    public volatile UniquesStateMsg Doni;
    public int DoniRicevuti;

    /// Le abilita viste partire (AbilityCast, A14r4a), in ordine di arrivo.
    /// Sotto lock (Lanci).
    public readonly List<AbilityCastMsg> Lanci = new();

    /// Lo stato delle abilita in una riga secondo il server (comando admin
    /// "abilita", piu' eventuali argomenti); null se la risposta non arriva.
    public string AbilitaInRiga(string argomenti = "") =>
        ChiediAdmin(("abilita " + argomenti).Trim(), "abilita: ");

    /// Il registro in una riga, "id:tipo" separati da virgole: si confronta e si
    /// annota su file.
    public string RegistroInRiga()
    {
        lock (Registro) return string.Join(",", Registro.Select(v => $"{v.EntryId}:{v.Kind}"));
    }

    public void CancellaVoce(uint id) =>
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 10,
            Type      = CommandType.DeleteJournalEntry,
            Payload   = MessagePack.MessagePackSerializer.Serialize(
                            new DeleteJournalEntryCommand { EntryId = id }),
        });

    /// oggetto: l'esemplare su cui si celebra (A14l), 0 per il solo cristallo.
    public void Rituale(ulong sito, CrystalType grado, ulong oggetto = 0)
    {
        UltimoRituale = null;
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 9,
            Type      = CommandType.Ritual,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new RitualCommand
            { SiteId = sito, Tier = grado, ItemInstanceId = oggetto }),
        });
    }

    public int Cristalli(CrystalType grado)
    {
        lock (Zaino) return Zaino.TryGetValue((ItemType.Crystal, (byte)grado), out int n) ? n : 0;
    }

    /// Somma della vitalita di tutti i chunk: basta per dire se e scesa.
    public long VitalitaTotale()
    {
        var v = UltimaVitalita?.Vitality;
        if (v == null) return -1;
        long s = 0;
        foreach (var b in v) s += b;
        return s;
    }

    public void Combina(EntityType risultato, float px, float pz) =>
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 8,
            Type      = CommandType.CombineStructures,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new CombineCommand
            { TargetBuilding = risultato, PlacementX = px, PlacementZ = pz }),
        });

    public void Raccogli(ulong bersaglio) =>
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 7,
            Type      = CommandType.Gather,
            Payload   = MessagePack.MessagePackSerializer.Serialize(
                            new GatherCommand { TargetEntityId = bersaglio }),
        });

    public void ApriBaule(ulong id)
    {
        UltimoBaule = null;
        MandaBaule(new ChestTransferCommand { ChestId = id, PeekOnly = true });
    }

    public void SpostaNelBaule(ulong id, ItemType tipo, int quanti, ulong istanza, bool deposita,
                               byte sottotipo = 0)
    {
        UltimoBaule = null;
        MandaBaule(new ChestTransferCommand
        {
            ChestId = id, Type = tipo, Subtype = sottotipo, Count = quanti,
            InstanceId = istanza, Deposit = deposita,
        });
    }

    /// Le armi e lo scudo che la sonda dice di portare (backlog B1: andare a
    /// terra consuma cio' che si impugna).
    public void Dotazione(ItemType arma1, ItemType arma2, SideItemType fianco) =>
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 8,
            Type      = CommandType.ConfigureLoadout,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new ConfigureLoadoutCommand
            {
                Weapon1 = arma1, Weapon2 = arma2, Side = fianco,
            }),
        });

    /// La posizione di combattimento (0 arma1, 1 arma1 e mano libera, 2 arma2,
    /// 3 arma2 e mano libera, 4 solo mano libera), per la regola dello scudo
    /// (A14d).
    /// L'esito si legge con Esito(112).
    public void Posizione(byte posizione) =>
        Comando(112, CommandType.SwitchStance,
            MessagePack.MessagePackSerializer.Serialize(new SwitchStanceCommand { Stance = posizione }));

    /// Lo stato di un giocatore visto da questa sonda: vita, a terra, morto.
    /// Vita -1 se non lo vede.
    public (float Vita, bool ATerra, bool Morto, float Secondi) Stato(ulong id)
    {
        lock (Mondo)
            return Mondo.TryGetValue(id, out var e)
                ? (e.Extra0, (e.Flags & PlayerFlags.Downed) != 0, (e.Flags & PlayerFlags.Dead) != 0, e.Extra2)
                : (-1f, false, false, 0f);
    }

    void MandaBaule(ChestTransferCommand cmd) =>
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 6,
            Type      = CommandType.ChestTransfer,
            Payload   = MessagePack.MessagePackSerializer.Serialize(cmd),
        });

    /// L'ultima risposta ricevuta per ogni CommandId. Gli altri comandi della
    /// sonda usano numeri sotto 100: chi vuole leggere la risposta di un comando
    /// preciso usa un numero suo da 100 in su (A14a).
    public readonly Dictionary<uint, CommandResultMsg> Esiti = new();

    public void Comando(uint id, CommandType tipo, byte[] contenuto)
    {
        lock (Esiti) Esiti.Remove(id);
        Manda(NetMsgType.Command, new CommandMsg { CommandId = id, Type = tipo, Payload = contenuto });
    }

    public CommandResultMsg Esito(uint id)
    {
        lock (Esiti) return Esiti.TryGetValue(id, out var r) ? r : null;
    }

    public void Mangia(ItemType cosa)
    {
        UltimoConsumo = null;
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 5,
            Type      = CommandType.Consume,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new ConsumeCommand { Type = cosa }),
        });
    }

    public void ChiediRicetta(int indice, float px, float pz)
    {
        UltimoCraft = null;
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 4,
            Type      = CommandType.Craft,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new CraftCommand
            {
                RecipeIndex = indice,
                Ingredients = Array.Empty<IngredientSlot>(),
                PlacementX  = px,
                PlacementZ  = pz,
            }),
        });
    }

    /// Tutto cio' che il server ci ha mostrato, per id. Serve per ritrovare una
    /// struttura appena piantata: l'amministratore ne conosce le coordinate ma
    /// non l'identificativo, e i comandi che agiscono su una struttura vogliono
    /// quello.
    public readonly Dictionary<ulong, EntityState> Mondo = new();

    /// Gli id che il server ha tolto con un differenziale dopo l'ultima volta
    /// che li ha mandati (A14j4). Mondo li tiene fino al prossimo fotogramma
    /// intero, come sempre, per non cambiare le altre prove; chi vuole sapere
    /// se un'entita e ancora visibile guarda Vede(). Sotto lock (Mondo).
    public readonly HashSet<ulong> Spariti = new();

    /// Il server ci sta mandando questa entita adesso? Vero se e in Mondo e
    /// nessun differenziale l'ha tolta dopo.
    public bool Vede(ulong id)
    {
        lock (Mondo) return Mondo.ContainsKey(id) && !Spariti.Contains(id);
    }

    /// Lo stato di un'entita che vediamo adesso, o null.
    public EntityState Visto(ulong id)
    {
        lock (Mondo) return Mondo.TryGetValue(id, out var e) && !Spariti.Contains(id) ? e : null;
    }

    /// Tutti i bit visti nei Flags del Custode da quando si e azzerato
    /// (backlog B7: le mosse, vedi KeeperState). Si legge e si azzera sotto
    /// lock (Mondo).
    public uint BitDelCustodeVisti;

    /// Quanto abbiamo di ciascun oggetto, secondo il server.
    public readonly Dictionary<(ItemType, byte), int> Zaino = new();

    /// Gli esemplari con identita' propria, per identificativo.
    public readonly Dictionary<ulong, (ItemType Tipo, int Usura)> Istanze = new();

    /// Il grado di ogni esemplare, per identificativo (A14c). Sotto lo stesso
    /// lucchetto dello zaino.
    public readonly Dictionary<ulong, byte> GradiIstanze = new();

    /// Il motivo del rifiuto all'ingresso, se il server ne ha dato uno.
    public ErrorCode? ErroreIngresso;

    /// Vero quando il server ci ha chiuso la porta (espulsione, bando).
    public bool Disconnessa;

    /// Scrive in chat, nel canale locale.
    public void Scrivi(string testo) =>
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 11,
            Type      = CommandType.Chat,
            Payload   = MessagePack.MessagePackSerializer.Serialize(
                            new ChatCommand { Channel = ChatChannel.Local, Text = testo }),
        });

    /// Vero se fra i messaggi di chat ce n'e' uno che contiene il testo.
    public bool HaLetto(string pezzo)
    {
        lock (Chat) return Chat.Exists(t => t.Contains(pezzo));
    }

    public Sonda(string token, string host, int port)
    {
        var listener = new EventBasedNetListener();

        listener.PeerConnectedEvent += p =>
        {
            _peer = p;
            Manda(NetMsgType.HandshakeRequest,
                  new HandshakeRequest { ClientBuild = "regole", AuthToken = token });
        };

        listener.PeerDisconnectedEvent += (p, info) => Disconnessa = true;

        listener.NetworkReceiveEvent += (p, r, ch, metodo) =>
        {
            try
            {
                var env = MsgPack.UnpackEnvelope(r.GetRemainingBytes());
                switch (env.Type)
                {
                    case NetMsgType.HandshakeOk:
                        _playerId = MessagePack.MessagePackSerializer
                                        .Deserialize<HandshakeOk>(env.Payload).PlayerId;
                        Pronta = true;
                        break;

                    case NetMsgType.HandshakeError:
                        ErroreIngresso = MessagePack.MessagePackSerializer
                                             .Deserialize<HandshakeError>(env.Payload).Code;
                        break;

                    case NetMsgType.WorldSnapshot:
                        // Il fotogramma intero e' la verita': si ricostruisce da
                        // capo invece di aggiungere soltanto. Senza, le entita'
                        // sparite restavano nella vista della sonda per sempre —
                        // e una prova che chiede "e' stato consumato?" avrebbe
                        // risposto sempre di no.
                        Aggiorna(MessagePack.MessagePackSerializer
                                     .Deserialize<WorldSnapshotMsg>(env.Payload).Entities,
                                 sostituisci: true);
                        break;

                    case NetMsgType.DeltaSnapshot:
                    {
                        var delta = MessagePack.MessagePackSerializer.Deserialize<DeltaSnapshotMsg>(env.Payload);
                        Aggiorna(delta.Upserts);
                        if (delta.Despawns != null)
                            lock (Mondo) foreach (var id in delta.Despawns) Spariti.Add(id);
                        break;
                    }

                    case NetMsgType.CraftResult:
                        UltimoCraft ??= MessagePack.MessagePackSerializer
                                            .Deserialize<CraftResultMsg>(env.Payload);
                        break;

                    case NetMsgType.WorldVitalityMap:
                        UltimaVitalita = MessagePack.MessagePackSerializer
                                             .Deserialize<WorldVitalityMapMsg>(env.Payload);
                        break;

                    case NetMsgType.ChestContents:
                        UltimoBaule = MessagePack.MessagePackSerializer
                                          .Deserialize<ChestContentsMsg>(env.Payload);
                        break;

                    case NetMsgType.MatchState:
                        UltimaPartita = MessagePack.MessagePackSerializer
                                            .Deserialize<MatchStateMsg>(env.Payload);
                        break;

                    case NetMsgType.RitualResult:
                        UltimoRituale = MessagePack.MessagePackSerializer
                                            .Deserialize<RitualResultMsg>(env.Payload);
                        Testo(UltimoRituale.Boon); Testo(UltimoRituale.Bane);
                        Testo(UltimoRituale.UniqueName); Testo(UltimoRituale.Refusal);
                        break;

                    case NetMsgType.SanctuaryState:
                        UltimoSantuario = MessagePack.MessagePackSerializer
                                              .Deserialize<SanctuaryStateMsg>(env.Payload);
                        break;

                    case NetMsgType.OutcropState:
                        UltimoAffioramento = MessagePack.MessagePackSerializer
                                                 .Deserialize<OutcropStateMsg>(env.Payload);
                        break;

                    case NetMsgType.VillageTalk:
                        UltimaParola = MessagePack.MessagePackSerializer
                                           .Deserialize<VillageTalkMsg>(env.Payload);
                        Testo(UltimaParola.Text);
                        break;

                    case NetMsgType.DenInterior:
                        UltimoInterno = MessagePack.MessagePackSerializer
                                            .Deserialize<DenInteriorMsg>(env.Payload);
                        break;

                    case NetMsgType.VillageAlert:
                        UltimaAllerta = MessagePack.MessagePackSerializer
                                            .Deserialize<VillageAlertMsg>(env.Payload);
                        break;

                    case NetMsgType.TerrainScars:
                    {
                        var ts = MessagePack.MessagePackSerializer.Deserialize<TerrainScarsMsg>(env.Payload);
                        lock (Cicatrici)
                        {
                            if (ts.Full) { Cicatrici.Clear(); ElenchiCicatrici++; }
                            foreach (var sc in ts.Scars ?? Array.Empty<TerrainScar>())
                            {
                                Cicatrici.RemoveAll(c => c.Id == sc.Id);
                                Cicatrici.Add(sc);
                            }
                        }
                        break;
                    }

                    case NetMsgType.Chat:
                    {
                        var c = MessagePack.MessagePackSerializer.Deserialize<ChatMsg>(env.Payload);
                        lock (Chat) Chat.Add(c.Text ?? "");
                        if (c.SenderName != "admin") Testo(c.Text);
                        break;
                    }

                    case NetMsgType.WorldEvent:
                    {
                        var ev = MessagePack.MessagePackSerializer
                                     .Deserialize<WorldEventMsg>(env.Payload);
                        lock (Eventi) Eventi.Add(ev);
                        lock (Registro) Registro.Add(ev);
                        Testo(ev.Text);
                        break;
                    }

                    case NetMsgType.WorldJournal:
                    {
                        var j = MessagePack.MessagePackSerializer
                                    .Deserialize<WorldJournalMsg>(env.Payload);
                        lock (Registro) { Registro.Clear(); Registro.AddRange(j.Entries); }
                        foreach (var voce in j.Entries) Testo(voce.Text);
                        RegistriRicevuti++;
                        break;
                    }

                    case NetMsgType.AbilityState:
                        Abilita = MessagePack.MessagePackSerializer.Deserialize<AbilityStateMsg>(env.Payload);
                        Interlocked.Increment(ref AbilitaRicevute);
                        break;

                    case NetMsgType.PlayerStats:
                        Statistiche = MessagePack.MessagePackSerializer.Deserialize<PlayerStatsMsg>(env.Payload);
                        Interlocked.Increment(ref StatisticheRicevute);
                        foreach (var m in Statistiche.Modifiers ?? Array.Empty<StatModifierInfo>()) Testo(m.Origin);
                        break;

                    case NetMsgType.UniquesState:
                        Doni = MessagePack.MessagePackSerializer.Deserialize<UniquesStateMsg>(env.Payload);
                        Interlocked.Increment(ref DoniRicevuti);
                        break;

                    case NetMsgType.EquipmentState:
                        Indossati = MessagePack.MessagePackSerializer.Deserialize<EquipmentStateMsg>(env.Payload);
                        Interlocked.Increment(ref IndossatiRicevuti);
                        break;

                    case NetMsgType.AbilityCast:
                    {
                        var l = MessagePack.MessagePackSerializer.Deserialize<AbilityCastMsg>(env.Payload);
                        lock (Lanci) Lanci.Add(l);
                        break;
                    }

                    case NetMsgType.ConsumeResult:
                        UltimoConsumo = MessagePack.MessagePackSerializer
                                            .Deserialize<ConsumeResultMsg>(env.Payload);
                        break;

                    case NetMsgType.CommandResult:
                    {
                        var cr = MessagePack.MessagePackSerializer
                                     .Deserialize<CommandResultMsg>(env.Payload);
                        lock (Esiti) Esiti[cr.CommandId] = cr;
                        break;
                    }

                    case NetMsgType.RecipeList:
                        Ricette = MessagePack.MessagePackSerializer
                                      .Deserialize<RecipeListMsg>(env.Payload).Recipes;
                        break;

                    case NetMsgType.RepairResult:
                        UltimaRiparazione ??= MessagePack.MessagePackSerializer
                                                  .Deserialize<RepairResultMsg>(env.Payload);
                        break;

                    case NetMsgType.InventoryDelta:
                    {
                        var d = MessagePack.MessagePackSerializer
                                    .Deserialize<InventoryDeltaMsg>(env.Payload);
                        lock (Zaino)
                            foreach (var it in d.Items)
                            {
                                Zaino[(it.Type, it.Subtype)] = it.Count;
                                // Gli oggetti con identita' si tengono da parte:
                                // per loro il conteggio non dice niente, conta
                                // che torni indietro LO STESSO esemplare.
                                // Quantita' zero vuol dire che non c'e' piu'.
                                if (it.InstanceId == 0) continue;
                                if (it.Count == 0) { Istanze.Remove(it.InstanceId); GradiIstanze.Remove(it.InstanceId); }
                                else { Istanze[it.InstanceId] = (it.Type, it.Durability); GradiIstanze[it.InstanceId] = it.Level; }
                            }
                        break;
                    }
                }
            }
            catch { /* i messaggi che non ci interessano non sono un errore */ }
        };

        _net = new NetManager(listener) { AutoRecycle = true, DisconnectTimeout = 15_000 };
        _net.Start();
        _net.Connect(host, port, "precursori");
    }

    void Aggiorna(EntityState[] entita, bool sostituisci = false)
    {
        lock (Mondo)
        {
            if (sostituisci) { Mondo.Clear(); Spariti.Clear(); }
            foreach (var e in entita)
            {
                Mondo[e.EntityId] = e;
                Spariti.Remove(e.EntityId);
                // I bit delle mosse durano un secondo o meno: tra un controllo
                // e l'altro si perderebbero, quindi si tengono qui (B7).
                if (e.Type == EntityType.Keeper) BitDelCustodeVisti |= e.Flags;
                if (e.EntityId != _playerId) continue;
                X = e.X; Y = e.Y; Z = e.Z;
                Vista = true;
            }
        }
    }

    /// <summary>L'entita di quel tipo piu vicina al punto, fra quelle viste.</summary>
    public EntityState PiuVicina(EntityType tipo, float x, float z)
    {
        EntityState best = null;
        float bestD = float.MaxValue;
        lock (Mondo)
            foreach (var e in Mondo.Values)
            {
                if (e.Type != tipo) continue;
                float d = Regole.Dist(e.X, e.Z, x, z);
                if (d < bestD) { bestD = d; best = e; }
            }
        return best;
    }

    /// <summary>
    /// La piu vicina al punto fra quelle di quel tipo che non stanno in
    /// "tranne". Serve a riconoscere la belva appena fatta nascere con
    /// "spawn wolf": nasce a due metri dalla sonda, proprio dove una belva di
    /// prima (morta, o rinata alla sua tana) puo stare ancora, e prendere la
    /// piu vicina a volte dava quella vecchia. La nuova restava nel mondo di
    /// prova, non tolta, e rubava i colpi alle prove dopo (backlog P6).
    /// </summary>
    public EntityState PiuVicina(EntityType tipo, float x, float z, ICollection<ulong> tranne)
    {
        EntityState best = null;
        float bestD = float.MaxValue;
        lock (Mondo)
            foreach (var e in Mondo.Values)
            {
                if (e.Type != tipo || tranne.Contains(e.EntityId)) continue;
                float d = Regole.Dist(e.X, e.Z, x, z);
                if (d < bestD) { bestD = d; best = e; }
            }
        return best;
    }

    /// <summary>Gli id delle entita di quel tipo viste finora (backlog P6).</summary>
    public HashSet<ulong> IdVisti(EntityType tipo)
    {
        lock (Mondo) return Mondo.Values.Where(e => e.Type == tipo).Select(e => e.EntityId).ToHashSet();
    }

    public int Quanti(ItemType t)
    {
        lock (Zaino) return Zaino.TryGetValue((t, (byte)0), out int n) ? n : 0;
    }

    public void Poll() => _net.PollEvents();

    /// <summary>Aspetta che si avveri qualcosa, girando la rete nel frattempo.</summary>
    public bool Attendi(Func<bool> cosa, double secondi = 15)
    {
        var fine = DateTime.UtcNow.AddSeconds(secondi);
        while (DateTime.UtcNow < fine)
        {
            Poll();
            if (cosa()) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    public bool AttendiPronta() => Attendi(() => Pronta && Vista);

    public void Admin(string riga) =>
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 1,
            Type      = CommandType.Admin,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new AdminCommand { Line = riga }),
        });

    public void ChiediCostruzione(float px, float pz, params (ItemType Tipo, int Quanti)[] ingredienti)
    {
        UltimoCraft = null;
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 2,
            Type      = CommandType.Craft,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new CraftCommand
            {
                Category    = CraftCategory.Building,
                PlacementX  = px,
                PlacementZ  = pz,
                Ingredients = ingredienti
                    .Select(i => new IngredientSlot { Type = i.Tipo, Subtype = 0, Count = i.Quanti })
                    .ToArray(),
            }),
        });
    }

    public void ChiediRiparazione(ulong bersaglio)
    {
        UltimaRiparazione = null;
        Manda(NetMsgType.Command, new CommandMsg
        {
            CommandId = 3,
            Type      = CommandType.Repair,
            Payload   = MessagePack.MessagePackSerializer.Serialize(new RepairCommand
            {
                TargetEntityId = bersaglio,
            }),
        });
    }

    /// <summary>
    /// Cammina nella direzione data per il tempo dato, mandando input a 30 Hz
    /// come il client vero. Il server e' autoritativo sul movimento: qui si
    /// chiede soltanto, e si guarda dove si finisce.
    /// </summary>
    public void Cammina(float dx, float dz, double secondi)
    {
        uint seq = 0;
        var fine = DateTime.UtcNow.AddSeconds(secondi);
        var prossimo = DateTime.UtcNow;
        while (DateTime.UtcNow < fine)
        {
            Poll();
            if (DateTime.UtcNow >= prossimo)
            {
                Manda(NetMsgType.Input, new InputMsg { Seq = ++seq, MoveX = dx, MoveY = dz },
                      DeliveryMethod.Unreliable);
                prossimo = DateTime.UtcNow.AddMilliseconds(33);
            }
            Thread.Sleep(4);
        }
        // Fermarsi davvero: un input di movimento resta valido finche' non ne
        // arriva un altro, e senza questo la sonda continuerebbe a camminare
        // mentre si misura dove si e' fermata.
        //
        // L'arresto si ripete per mezzo secondo: viaggia inaffidabile come il
        // resto, e un arresto solo a volte si perdeva o arrivava prima
        // dell'ultimo passo. Nella prova del santuario due sonde hanno
        // camminato cosi' per 200 metri mentre entravano le altre (backlog P0).
        var stop = DateTime.UtcNow.AddSeconds(0.5);
        while (DateTime.UtcNow < stop)
        {
            Manda(NetMsgType.Input, new InputMsg { Seq = ++seq, MoveX = 0, MoveY = 0 },
                  DeliveryMethod.Unreliable);
            Attendi(() => false, 0.05);
        }
    }

    /// <summary>
    /// Tiene premuto l'attacco per il tempo dato, ferma, come il client vero a
    /// 30 Hz. Il colpo da vicino prende il piu' vicino a portata: a mani nude
    /// un metro e mezzo. Serve a battere il Custode (backlog B4).
    /// </summary>
    public void Colpisci(double secondi)
    {
        uint seq = 1000;
        var fine = DateTime.UtcNow.AddSeconds(secondi);
        var prossimo = DateTime.UtcNow;
        while (DateTime.UtcNow < fine)
        {
            Poll();
            if (DateTime.UtcNow >= prossimo)
            {
                Manda(NetMsgType.Input, new InputMsg { Seq = ++seq, Buttons = 1u }, DeliveryMethod.Unreliable);
                prossimo = DateTime.UtcNow.AddMilliseconds(33);
            }
            Thread.Sleep(4);
        }
        var stop = DateTime.UtcNow.AddSeconds(0.3);
        while (DateTime.UtcNow < stop)
        {
            Manda(NetMsgType.Input, new InputMsg { Seq = ++seq }, DeliveryMethod.Unreliable);
            Attendi(() => false, 0.05);
        }
    }

    /// Tende l'arco a carica piena e scocca, come il client vero: il tasto
    /// tenuto per due secondi e poi lasciato.
    public void Scocca()
    {
        uint seq = 5000;
        var fine = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < fine)
        {
            Manda(NetMsgType.Input, new InputMsg { Seq = ++seq, Buttons = 2u }, DeliveryMethod.Unreliable);
            Attendi(() => false, 0.033);
        }
        for (int i = 0; i < 4; i++)
        {
            Manda(NetMsgType.Input, new InputMsg { Seq = ++seq, Buttons = 4u }, DeliveryMethod.Unreliable);
            Attendi(() => false, 0.033);
        }
        Manda(NetMsgType.Input, new InputMsg { Seq = ++seq }, DeliveryMethod.Unreliable);
    }

    void Manda<T>(NetMsgType tipo, T carico, DeliveryMethod come = DeliveryMethod.ReliableOrdered)
    {
        if (_peer == null) return;
        var env = new Envelope { Type = tipo, Payload = MessagePack.MessagePackSerializer.Serialize(carico) };
        var w = new NetDataWriter();
        w.Put(MessagePack.MessagePackSerializer.Serialize(env));
        _peer.Send(w, come);
    }

    /// <summary>
    /// Se ne va salutando.
    ///
    /// Spegnere e basta il gestore di rete non avvisa il server, che se ne
    /// accorge solo allo scadere del tempo di attesa — quindici secondi. Per la
    /// prova di persistenza e' decisivo: il giocatore viene messo da parte
    /// proprio alla disconnessione, e rientrando prima che il server l'abbia
    /// notata si ottiene un personaggio nuovo invece di quello di prima. E'
    /// esattamente il difetto che si stava cercando, simulato per sbaglio dal
    /// banco.
    /// </summary>
    public void Dispose()
    {
        _net.DisconnectAll();
        var fine = DateTime.UtcNow.AddMilliseconds(600);
        while (DateTime.UtcNow < fine) { _net.PollEvents(); Thread.Sleep(10); }
        _net.Stop();
    }
}

static class Regole
{
    public static float Dist(float ax, float az, float bx, float bz)
    {
        float dx = ax - bx, dz = az - bz;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    // ---- 1. tetto di strutture ------------------------------------------------

    /// Il tetto usato dal banco. Non zero: le altre prove devono poter
    /// costruire, e un tetto a zero le bloccherebbe tutte.
    public const int Tetto = 3;

    public static bool TettoStrutture(string token, string host, int port)
    {
        Console.WriteLine($"--- tetto di strutture per fazione (tetto = {Tetto})");
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: handshake non completato"); return false; }

        // Fazione 4: e' la sola che riempiamo fino al tetto, cosi' le altre
        // prove restano libere di costruire.
        s.Admin("setfaction 4");
        s.Admin("tp 300 -420");
        s.Attendi(() => Dist(s.X, s.Z, 300f, -420f) < 2f, 6);
        for (int i = 0; i < Tetto; i++)
            s.Admin($"build Campfire {300 + i * 3} -420");
        s.Attendi(() => false, 1.2);

        // Un falo': tre legni grezzi. Che la sonda non li abbia non importa — il
        // tetto si controlla prima degli ingredienti, di proposito: se la
        // fazione e' al limite, dirlo subito risparmia al giocatore di andare a
        // raccogliere roba che non potra' comunque usare.
        s.ChiediCostruzione(300f, -420f, (ItemType.RawWood, 3));
        if (!s.Attendi(() => s.UltimoCraft != null))
        {
            Console.WriteLine("  FALLITA: nessuna risposta alla richiesta di costruzione");
            return false;
        }

        var esito = s.UltimoCraft;
        Console.WriteLine($"  risposta: Success={esito.Success}  \"{esito.ResultName}\"");

        if (esito.Success) { Console.WriteLine("  FALLITA: costruzione accettata nonostante il tetto"); return false; }
        if (!esito.ResultName.Contains("tetto", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("  FALLITA: rifiutata ma senza dire perche'");
            return false;
        }
        Console.WriteLine("  OK: rifiutata e spiegata");
        return true;
    }

    // ---- coste storte (G13c) ---------------------------------------------------

    /// La terra esce dal quadrato dei chunk con la costa di Costa (shared), la
    /// stessa che il client disegna. Dove il client mostra terra si cammina,
    /// dove mostra acqua si nuota: anche dentro un chunk che per il server e
    /// "mare". Lato sud dell'isola della fazione 1 (chunk 1..5, bordo a z=-320),
    /// a meta lato, dove la terra esce di piu.
    public static bool Coste(string token, string host, int port)
    {
        Console.WriteLine("--- coste storte: sulla spiaggia nuova si cammina, al largo si nuota");
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: handshake non completato"); return false; }

        const float X = -400f, Bordo = -320f, Tratto = 9f;
        float costa = Bordo;
        while (Precursori.Shared.World.Costa.Terra(X, costa + 0.25f) && costa < Bordo + 40f) costa += 0.25f;
        float sporge = costa - Bordo;
        Console.WriteLine($"  la costa esce di {sporge:F1} m dal bordo del chunk");
        if (sporge < Precursori.Shared.World.Costa.SporgenzaMin)
        { Console.WriteLine("  FALLITA: la terra non esce dal quadrato"); return false; }

        // un tratto verso +X tutto terra (o tutto mare) secondo Costa
        bool Tutto(float z, bool terra)
        {
            for (float dx = -1f; dx <= Tratto + 1f; dx += 0.5f)
                if (Precursori.Shared.World.Costa.Terra(X + dx, z) != terra) return false;
            return true;
        }
        float zTerra = Bordo + sporge * 0.5f;     // dentro il chunk di mare, ma terra
        float zMare  = costa + 14f;               // al largo
        if (!Tutto(zTerra, true) || !Tutto(zMare, false))
        { Console.WriteLine("  FALLITA: la prova non trova un tratto pulito di spiaggia e di mare"); return false; }

        float Passo(float z)
        {
            s.Admin($"tp {X.ToString(Inv)} {z.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, X, z) < 1.5f, 6);
            s.Attendi(() => false, 0.4);
            float x0 = s.X, z0 = s.Z;
            s.Cammina(1f, 0f, 1.5);
            s.Attendi(() => false, 0.4);
            return Dist(s.X, s.Z, x0, z0);
        }
        float dTerra = Passo(zTerra);
        float dMare  = Passo(zMare);
        Console.WriteLine($"  1,5 s di cammino: {dTerra:F1} m sulla spiaggia nuova (z={zTerra:F1}), {dMare:F1} m al largo (z={zMare:F1})");
        if (dTerra < 5f)  { Console.WriteLine("  FALLITA: sulla spiaggia nuova si nuota, ma il client la mostra come terra"); return false; }
        if (dMare > 3f)   { Console.WriteLine("  FALLITA: al largo si cammina, ma il client mostra acqua"); return false; }
        if (dTerra < dMare * 3f) { Console.WriteLine("  FALLITA: fra spiaggia e mare il passo non cambia"); return false; }
        Console.WriteLine("  OK: si cammina dove c'e terra e si nuota dove c'e acqua");
        return true;
    }

    // ---- 2. palizzate ---------------------------------------------------------

    public static bool Palizzate(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- palizzate: fermano gli altri, non i propri");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        {
            Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco");
            return false;
        }

        // Un punto lontano dai luoghi di comparsa, per non trovarci in mezzo
        // costruzioni di sessioni precedenti.
        const float MX = 420f, MZ = 420f;

        a.Admin("setfaction 1");
        a.Admin($"tp {MX.ToString(Inv)} {MZ.ToString(Inv)}");
        a.Attendi(() => Dist(a.X, a.Z, MX, MZ) < 2f, 6);
        a.Admin($"build Palisade {MX.ToString(Inv)} {MZ.ToString(Inv)}");
        a.Attendi(() => false, 1.0);

        // --- l'estraneo non passa
        b.Admin("setfaction 2");
        b.Admin($"tp {(MX - 5f).ToString(Inv)} {MZ.ToString(Inv)}");
        if (!b.Attendi(() => Dist(b.X, b.Z, MX - 5f, MZ) < 2f, 6))
        {
            Console.WriteLine($"  FALLITA: la sonda estranea non e' arrivata al punto di partenza (e' in {b.X:F1},{b.Z:F1})");
            return false;
        }
        b.Cammina(1f, 0f, 3.0);
        float superatoB = b.X - MX;
        Console.WriteLine($"  estraneo (fazione 2): fermo a x={b.X:F2}, muro a x={MX:F2}  → scarto {superatoB:F2}");

        // --- il padrone passa
        a.Admin($"tp {(MX - 5f).ToString(Inv)} {MZ.ToString(Inv)}");
        if (!a.Attendi(() => Dist(a.X, a.Z, MX - 5f, MZ) < 2f, 6))
        {
            Console.WriteLine($"  FALLITA: la sonda padrona non e' arrivata al punto di partenza (e' in {a.X:F1},{a.Z:F1})");
            return false;
        }
        a.Cammina(1f, 0f, 3.0);
        float superatoA = a.X - MX;
        Console.WriteLine($"  padrone  (fazione 1): fermo a x={a.X:F2}, muro a x={MX:F2}  → scarto {superatoA:F2}");

        bool fermato = superatoB < 0f;   // non ha raggiunto il muro
        bool passato = superatoA > 1f;   // l'ha oltrepassato

        if (fermato && passato) { Console.WriteLine("  OK: ferma l'estraneo e lascia passare il padrone"); return true; }
        if (!fermato) Console.WriteLine("  FALLITA: l'estraneo ha attraversato la palizzata");
        if (!passato) Console.WriteLine("  FALLITA: il padrone e' rimasto bloccato dalla propria palizzata");
        return false;
    }

    // ---- 3. rinascita allo stendardo ------------------------------------------

    public static bool RinascitaAlloStendardo(string token, string host, int port)
    {
        Console.WriteLine("--- rinascita: si torna allo stendardo, non allo spawn");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float SX = -380f, SZ = 300f;   // dove pianteremo lo stendardo
        const float MX = -355f, MZ = 300f;   // dove andremo a morire, 25 unita' piu' in la'

        s.Admin("setfaction 3");
        s.Admin($"tp {SX.ToString(Inv)} {SZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, SX, SZ) < 2f, 6))
        {
            Console.WriteLine($"  FALLITA: non arrivata dove piantare lo stendardo (e' in {s.X:F1},{s.Z:F1})");
            return false;
        }
        s.Admin($"build Banner {SX.ToString(Inv)} {SZ.ToString(Inv)}");
        s.Attendi(() => false, 0.6);

        s.Admin($"tp {MX.ToString(Inv)} {MZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, MX, MZ) < 2f, 6))
        {
            Console.WriteLine($"  FALLITA: non arrivata dove morire (e' in {s.X:F1},{s.Z:F1})");
            return false;
        }

        s.Admin("kill");
        // La rinascita e' a tre secondi dalla morte; si aspetta di vedersi
        // spostati invece di contare il tempo, che dipende dal carico.
        bool tornata = s.Attendi(() => Dist(s.X, s.Z, MX, MZ) > 5f, 20);

        float dalloStendardo = Dist(s.X, s.Z, SX, SZ);
        Console.WriteLine($"  rinata in ({s.X:F1}, {s.Z:F1}); stendardo in ({SX:F0}, {SZ:F0}) → distanza {dalloStendardo:F1}");

        if (!tornata) { Console.WriteLine("  FALLITA: non e' mai rinata"); return false; }
        if (dalloStendardo > 6f)
        {
            Console.WriteLine("  FALLITA: rinata lontano dallo stendardo (forse allo spawn della fazione)");
            return false;
        }
        Console.WriteLine("  OK: rinata allo stendardo");
        return true;
    }

    // ---- 4. territorio --------------------------------------------------------

    public static bool Territorio(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- territorio: la produzione e' di chi possiede il settore");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        {
            Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco");
            return false;
        }

        const float TX = 120f, TZ = -150f;

        a.Admin("setfaction 1");
        a.Admin($"tp {TX.ToString(Inv)} {TZ.ToString(Inv)}");
        if (!a.Attendi(() => Dist(a.X, a.Z, TX, TZ) < 2f, 6))
        {
            Console.WriteLine($"  FALLITA: la sonda padrona non e' arrivata (e' in {a.X:F1},{a.Z:F1})");
            return false;
        }
        a.Admin($"build Banner {TX.ToString(Inv)} {TZ.ToString(Inv)}");
        a.Attendi(() => false, 1.0);

        // --- l'estraneo non puo' impiantare produzione
        b.Admin("setfaction 2");
        b.Admin($"tp {(TX + 6f).ToString(Inv)} {TZ.ToString(Inv)}");
        b.Attendi(() => Dist(b.X, b.Z, TX + 6f, TZ) < 3f, 6);
        b.Admin("give Crop 4");
        b.Admin("give RawWood 4");
        b.Attendi(() => b.Quanti(ItemType.Crop) >= 2, 6);

        b.ChiediCostruzione(TX + 6f, TZ, (ItemType.Crop, 2), (ItemType.RawWood, 1));
        if (!b.Attendi(() => b.UltimoCraft != null, 10))
        {
            Console.WriteLine("  FALLITA: nessuna risposta all'estraneo");
            return false;
        }
        var rispB = b.UltimoCraft;
        Console.WriteLine($"  estraneo (fazione 2): Success={rispB.Success}  \"{rispB.ResultName}\"");

        // --- il padrone si'
        a.Admin("give Crop 4");
        a.Admin("give RawWood 4");
        a.Attendi(() => a.Quanti(ItemType.Crop) >= 2, 6);

        a.ChiediCostruzione(TX, TZ, (ItemType.Crop, 2), (ItemType.RawWood, 1));
        if (!a.Attendi(() => a.UltimoCraft != null, 10))
        {
            Console.WriteLine("  FALLITA: nessuna risposta al padrone");
            return false;
        }
        var rispA = a.UltimoCraft;
        Console.WriteLine($"  padrone  (fazione 1): Success={rispA.Success} Pending={rispA.Pending}  \"{rispA.ResultName}\"");

        bool estraneoFermato = !rispB.Success &&
                               rispB.ResultName.Contains("settore", StringComparison.OrdinalIgnoreCase);
        bool padroneAmmesso  = rispA.Pending || rispA.Success;

        if (estraneoFermato && padroneAmmesso)
        {
            Console.WriteLine("  OK: ferma l'estraneo e lascia costruire il padrone");
            return true;
        }
        if (!estraneoFermato) Console.WriteLine("  FALLITA: l'estraneo ha potuto impiantare produzione in casa d'altri");
        if (!padroneAmmesso)  Console.WriteLine("  FALLITA: il padrone non puo' costruire nel proprio settore");
        return false;
    }

    // ---- 5. riparazione dello stendardo ---------------------------------------

    public static bool RiparazioneStendardo(string token, string host, int port)
    {
        Console.WriteLine("--- assedio: lo stendardo si ripara, a rate, e solo dal padrone");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float RX = 200f, RZ = 200f;
        const int MaxHp = 2000, PerVolta = 150;

        s.Admin("setfaction 1");
        s.Admin($"tp {RX.ToString(Inv)} {RZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, RX, RZ) < 2f, 6))
        {
            Console.WriteLine($"  FALLITA: non arrivata (e' in {s.X:F1},{s.Z:F1})");
            return false;
        }
        s.Admin($"build Banner {RX.ToString(Inv)} {RZ.ToString(Inv)}");

        EntityState stendardo = null;
        if (!s.Attendi(() => (stendardo = s.PiuVicina(EntityType.Banner, RX, RZ)) != null &&
                             Dist(stendardo.X, stendardo.Z, RX, RZ) < 3f, 10))
        {
            Console.WriteLine("  FALLITA: lo stendardo non si e' visto negli snapshot");
            return false;
        }

        s.Admin("give Wood 10");
        s.Admin("give Stone 10");
        s.Attendi(() => s.Quanti(ItemType.Wood) >= 2 && s.Quanti(ItemType.Stone) >= 2, 8);

        // Intatto: la riparazione non ha senso e deve dirlo.
        s.ChiediRiparazione(stendardo.EntityId);
        if (!s.Attendi(() => s.UltimaRiparazione != null, 8))
        {
            Console.WriteLine("  FALLITA: nessuna risposta alla riparazione di uno stendardo intatto");
            return false;
        }
        var intatto = s.UltimaRiparazione;
        Console.WriteLine($"  intatto:  Success={intatto.Success}  \"{intatto.Message}\"");

        // Ammaccato: si ripara di quanto previsto, non di piu'.
        s.Admin($"damage {stendardo.EntityId} 600");
        s.Attendi(() => false, 0.8);

        s.ChiediRiparazione(stendardo.EntityId);
        if (!s.Attendi(() => s.UltimaRiparazione != null, 8))
        {
            Console.WriteLine("  FALLITA: nessuna risposta alla riparazione");
            return false;
        }
        var riparato = s.UltimaRiparazione;
        int atteso = MaxHp - 600 + PerVolta;
        Console.WriteLine($"  riparato: Success={riparato.Success} punti vita={riparato.Durability} (atteso {atteso})");

        bool intattoRifiutato = !intatto.Success;
        bool riparatoBene     = riparato.Success && riparato.Durability == atteso;

        if (intattoRifiutato && riparatoBene)
        {
            Console.WriteLine("  OK: rifiuta se intatto, e ripara a rate");
            return true;
        }
        if (!intattoRifiutato) Console.WriteLine("  FALLITA: ha 'riparato' uno stendardo gia' intatto");
        if (!riparatoBene)     Console.WriteLine("  FALLITA: la riparazione non ha reso i punti vita previsti");
        return false;
    }

    // ---- 6. i comandi di amministrazione sono chiusi --------------------------

    public static bool AmministrazioneChiusa(string token, string host, int port)
    {
        Console.WriteLine("--- amministrazione: chiusa a chi non e' amministratore");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        float partenzaX = s.X, partenzaZ = s.Z;
        s.Admin("tp 0 0");
        s.Attendi(() => false, 2.0);

        float spostamento = Dist(s.X, s.Z, partenzaX, partenzaZ);
        Console.WriteLine($"  dopo un 'tp 0 0' non autorizzato si e' spostata di {spostamento:F2}");

        if (spostamento < 3f) { Console.WriteLine("  OK: il comando e' stato ignorato"); return true; }
        Console.WriteLine("  FALLITA: un client qualunque puo' teletrasportarsi");
        return false;
    }

    // ---- 6b. moderazione: silenzio a tempo e bando ----------------------------
    //
    // Il bersaglio e' un account a parte, fuori dagli amministratori: le prove
    // non devono bandire una sonda che serve anche ad altro, e un giro andato
    // storto non deve lasciarne una fuori dalla porta (si toglie tutto alla
    // fine, comunque vada).

    public const string Bersaglio = "sonda0016";

    /// Manda un comando e aspetta la risposta dell'amministrazione in chat.
    static bool Risposta(Sonda a, string comando, string attesa)
    {
        a.Admin(comando);
        return a.Attendi(() => a.HaLetto(attesa), 5);
    }

    /// L'amministratore va dove sta il bersaglio, entro il raggio della chat.
    static bool Avvicina(Sonda a, Sonda b)
    {
        a.Admin($"tp {b.X.ToString(Inv)} {b.Z.ToString(Inv)}");
        return a.Attendi(() => Dist(a.X, a.Z, b.X, b.Z) < 3f, 6);
    }

    /// Scrive una riga unica e dice se l'altro l'ha letta entro qualche secondo.
    static bool Arriva(Sonda da, Sonda a, string etichetta, double secondi = 3)
    {
        string riga = $"{etichetta}-{Guid.NewGuid():N}"[..24];
        da.Scrivi(riga);
        return a.Attendi(() => a.HaLetto(riga), secondi);
    }

    public static bool Silenzio(string tokenAdmin, string tokenBersaglio, string host, int port)
    {
        Console.WriteLine("--- moderazione: chi e' silenziato non arriva a nessuno, e poi torna a parlare");
        using var a = new Sonda(tokenAdmin, host, port);
        using var b = new Sonda(tokenBersaglio, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }
        try
        {
            if (!Avvicina(a, b)) { Console.WriteLine("  FALLITA: l'amministratore non e' arrivato vicino"); return false; }

            // Senza questo, un silenzio "riuscito" potrebbe essere solo una
            // chat che non arriva per altri motivi.
            if (!Arriva(b, a, "prima")) { Console.WriteLine("  FALLITA: la chat non arriva nemmeno senza silenzio"); return false; }
            Console.WriteLine("  senza silenzio la chat arriva");

            if (!Risposta(a, $"mute {Bersaglio} 5", $"silenziato: {Bersaglio}"))
            { Console.WriteLine("  FALLITA: nessuna conferma del silenzio"); return false; }
            bool avvisato = b.Attendi(() => b.HaLetto("Sei stato silenziato"), 3);

            bool passa = Arriva(b, a, "muto");
            bool saDiEssere = b.Attendi(() => b.HaLetto("Sei silenziato: ancora"), 3);
            Console.WriteLine($"  silenziato: avvisato {avvisato}, la chat arriva {passa}, glielo si ricorda {saDiEssere}");
            if (passa || !avvisato || !saDiEssere) { Console.WriteLine("  FALLITA: il silenzio non regge"); return false; }

            if (!Risposta(a, $"unmute {Bersaglio}", $"silenzio tolto: {Bersaglio}"))
            { Console.WriteLine("  FALLITA: nessuna conferma della fine del silenzio"); return false; }
            if (!Arriva(b, a, "dopo")) { Console.WriteLine("  FALLITA: tolto il silenzio, la chat non arriva"); return false; }
            Console.WriteLine("  OK: silenziato non scrive, tolto il silenzio torna a scrivere");
            return true;
        }
        finally { a.Admin($"unmute {Bersaglio}"); a.Attendi(() => false, 0.5); }
    }

    public static bool Bando(string tokenAdmin, Func<string> tokenBersaglio, string host, int port)
    {
        Console.WriteLine("--- moderazione: il bandito esce, non rientra e sa perche'");
        using var a = new Sonda(tokenAdmin, host, port);
        if (!a.AttendiPronta()) { Console.WriteLine("  FALLITA: l'amministratore non e' entrato in gioco"); return false; }
        try
        {
            using (var b = new Sonda(tokenBersaglio(), host, port))
            {
                if (!b.AttendiPronta()) { Console.WriteLine("  FALLITA: il bersaglio non e' entrato prima del bando"); return false; }
                if (!Risposta(a, $"ban {Bersaglio}", $"bandito: {Bersaglio}"))
                { Console.WriteLine("  FALLITA: nessuna conferma del bando"); return false; }
                bool fuori = b.Attendi(() => b.Disconnessa, 6);
                Console.WriteLine($"  bandito in gioco: messo fuori {fuori}, avvisato {b.HaLetto("bandito")}");
                if (!fuori) { Console.WriteLine("  FALLITA: il bandito e' rimasto in gioco"); return false; }
            }

            if (!BanditoRespinto(tokenBersaglio(), host, port)) return false;

            if (!Risposta(a, $"unban {Bersaglio}", $"bando tolto: {Bersaglio}"))
            { Console.WriteLine("  FALLITA: nessuna conferma della revoca"); return false; }
            using (var d = new Sonda(tokenBersaglio(), host, port))
                if (!d.AttendiPronta()) { Console.WriteLine("  FALLITA: tolto il bando, non rientra"); return false; }
            Console.WriteLine("  OK: bandito fuori e respinto con il motivo; tolto il bando rientra");
            return true;
        }
        finally { a.Admin($"unban {Bersaglio}"); a.Attendi(() => false, 0.5); }
    }

    /// Un bandito che prova a entrare: respinto, col codice del bando e non
    /// con "credenziali rifiutate".
    static bool BanditoRespinto(string token, string host, int port)
    {
        using var c = new Sonda(token, host, port);
        c.Attendi(() => c.ErroreIngresso != null || c.Pronta, 10);
        Console.WriteLine($"  il bandito riprova: entrato {c.Pronta}, motivo {c.ErroreIngresso?.ToString() ?? "nessuno"}");
        if (c.Pronta) { Console.WriteLine("  FALLITA: il bandito e' rientrato"); return false; }
        if (c.ErroreIngresso != ErrorCode.Banned) { Console.WriteLine("  FALLITA: respinto senza dire che e' bandito"); return false; }
        return true;
    }

    /// Prima del riavvio: il bersaglio, che non e' collegato, viene silenziato
    /// e bandito per nome. Dopo il riavvio i due provvedimenti devono esserci
    /// ancora.
    public static bool ModerazionePrepara(string tokenAdmin, string host, int port)
    {
        using var a = new Sonda(tokenAdmin, host, port);
        if (!a.AttendiPronta()) { Console.WriteLine("  FALLITA: l'amministratore non e' entrato in gioco"); return false; }
        bool ok = Risposta(a, $"mute {Bersaglio} 30", $"silenziato: {Bersaglio}")
                & Risposta(a, $"ban {Bersaglio}", $"bandito: {Bersaglio}");
        if (!ok) Console.WriteLine("  FALLITA: silenzio o bando di chi non e' collegato non confermato");
        else Console.WriteLine($"  {Bersaglio}, non collegato, silenziato e bandito per nome");
        return ok;
    }

    public static bool ModerazioneVerifica(string tokenAdmin, Func<string> tokenBersaglio, string host, int port)
    {
        using var a = new Sonda(tokenAdmin, host, port);
        if (!a.AttendiPronta()) { Console.WriteLine("  FALLITA: l'amministratore non e' entrato in gioco"); return false; }
        try
        {
            if (!BanditoRespinto(tokenBersaglio(), host, port))
            { Console.WriteLine("  FALLITA: il bando non ha superato il riavvio"); return false; }

            if (!Risposta(a, $"unban {Bersaglio}", $"bando tolto: {Bersaglio}"))
            { Console.WriteLine("  FALLITA: nessuna conferma della revoca"); return false; }
            using var b = new Sonda(tokenBersaglio(), host, port);
            if (!b.AttendiPronta()) { Console.WriteLine("  FALLITA: tolto il bando, non rientra"); return false; }
            if (!Avvicina(a, b)) { Console.WriteLine("  FALLITA: l'amministratore non e' arrivato vicino"); return false; }
            if (Arriva(b, a, "riavvio")) { Console.WriteLine("  FALLITA: il silenzio non ha superato il riavvio"); return false; }
            Console.WriteLine("  OK: bando e silenzio hanno superato il riavvio");
            return true;
        }
        finally
        {
            a.Admin($"unban {Bersaglio}");
            a.Admin($"unmute {Bersaglio}");
            a.Attendi(() => false, 0.5);
        }
    }

    // ---- resoconto del mondo --------------------------------------------------
    //
    // A1b: il server raccoglie chi si collega, i rituali (e di chi era la terra),
    // i riti del santuario e le carestie, e li salva col mondo. Si legge con
    // "--report" o, in una riga, col comando admin "resoconto".

    static Dictionary<string, string> LeggiResoconto(Sonda s)
    {
        var riga = s.ChiediAdmin("resoconto", "resoconto: ");
        return riga == null
            ? new Dictionary<string, string>()
            : riga.Split(' ').Select(p => p.Split('=')).Where(p => p.Length == 2)
                  .ToDictionary(p => p[0], p => p[1]);
    }

    public static bool ResocontoDelMondo(string token, string host, int port)
    {
        Console.WriteLine("--- resoconto del mondo: ingressi, rituali e di chi era la terra, santuario, carestie");

        bool ok = true;
        void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
        int N(Dictionary<string, string> r, string k) => Sonda.Numero(r, k);

        Dictionary<string, string> prima;
        using (var s = new Sonda(token, host, port))
        {
            if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
            void Pausa(double secondi) => s.Attendi(() => false, secondi);

            var r0 = LeggiResoconto(s);
            if (r0.Count == 0) { Console.WriteLine("  FALLITA: il comando resoconto non risponde"); return false; }
            Console.WriteLine("  all'inizio: " + string.Join(" ", r0.Select(kv => $"{kv.Key}={kv.Value}")));
            if (N(r0, "giocatori") < 1 || N(r0, "ingressi") < N(r0, "giocatori"))
                Male("ingressi e giocatori di oggi non tornano");
            if (N(r0, "rituali") < 1) Male("i rituali delle prove di prima non sono stati contati");
            foreach (var esito in new[] { "riparazioni", "orde", "incompleti", "senzaofferte" })
                if (N(r0, esito) < 1) Male($"la prova del santuario non ha lasciato traccia: {esito}={N(r0, esito)}");

            // Altarino 20003, sulle paludi: in quel settore le altre prove non
            // piantano stendardi.
            const ulong Sito = 20_003;
            const float AX = -222f, AZ = 224f, SX = -214f, SZ = 236f;
            s.Admin("setvitality 1");
            s.Admin("setfaction 1");
            s.Admin($"tp {AX.ToString(Inv)} {AZ.ToString(Inv)}");
            if (!s.Attendi(() => Dist(s.X, s.Z, AX, AZ) < 3f, 10)) { Male("teletrasporto all'altarino non riuscito"); return false; }
            if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6))
            { Male("il mondo di prova e' in carestia"); return false; }

            bool Rito(string cosa)
            {
                int c = s.Cristalli(CrystalType.Common);
                s.Admin("give Crystal 1 Common");
                s.Attendi(() => s.Cristalli(CrystalType.Common) > c, 5);
                s.Rituale(Sito, CrystalType.Common);
                if (!s.Attendi(() => s.UltimoRituale != null, 6) || !s.UltimoRituale.Accepted)
                { Male($"{cosa}: rituale senza risposta o rifiutato"); return false; }
                Pausa(0.3);
                return true;
            }
            // Un rituale: quali contatori devono salire di uno, e nessun altro.
            void UnRito(string cosa, string terra, params string[] salgono)
            {
                var a = LeggiResoconto(s);
                if (!Rito(cosa)) return;
                var b = LeggiResoconto(s);
                foreach (var k in new[] { "rituali", "casa", "nessuno", "altrui", "doni", "conti", "incarestia" })
                {
                    int atteso = N(a, k) + (salgono.Contains(k) ? 1 : 0);
                    if (N(b, k) != atteso) Male($"{cosa}: {k}={N(b, k)}, atteso {atteso}");
                }
                if (b.GetValueOrDefault("ultimoterra") != terra)
                    Male($"{cosa}: terra '{b.GetValueOrDefault("ultimoterra")}', attesa '{terra}'");
                Console.WriteLine($"  {cosa}: rituali={N(b, "rituali")} terra={b.GetValueOrDefault("ultimoterra")} " +
                                  $"conti={N(b, "conti")} incarestia={N(b, "incarestia")}");
            }

            ulong stendardo = 0;
            try
            {
                s.ChiediAdmin("tirorituale niente caso", "tirorituale: ");
                UnRito("su terra di nessuno", "NeutralLand", "rituali", "nessuno");

                s.Admin($"build Banner {SX.ToString(Inv)} {SZ.ToString(Inv)}");
                if (!s.Attendi(() =>
                {
                    lock (s.Mondo)
                        stendardo = s.Mondo.Where(kv => kv.Value.Type == EntityType.Banner &&
                                                        Dist(kv.Value.X, kv.Value.Z, SX, SZ) < 1f)
                                           .Select(kv => kv.Key).FirstOrDefault();
                    return stendardo != 0;
                }, 6)) Male("lo stendardo di prova non si vede");

                UnRito("nel settore della propria fazione", "OwnLand", "rituali", "casa");
                s.Admin("setfaction 2");
                Pausa(0.3);
                UnRito("nel settore di un'altra fazione", "EnemyLand", "rituali", "altrui");

                s.ChiediAdmin("tirorituale conto caso", "tirorituale: ");
                UnRito("col conto", "EnemyLand", "rituali", "altrui", "conti");

                // La carestia: si apre, ci si celebra dentro, si chiude.
                var c0 = LeggiResoconto(s);
                s.Admin("setvitality 0.02");
                if (!s.Attendi(() => s.UltimaPartita != null && s.UltimaPartita.InFamine, 8)) Male("la carestia non e' cominciata");
                var c1 = LeggiResoconto(s);
                if (N(c1, "carestie") != N(c0, "carestie") + 1 || N(c1, "aperte") != 1 || N(c1, "collegati") < 1)
                    Male($"carestia: carestie {N(c0, "carestie")} -> {N(c1, "carestie")}, aperte={N(c1, "aperte")}, collegati={N(c1, "collegati")}");
                UnRito("in carestia", "EnemyLand", "rituali", "altrui", "incarestia");
                s.Admin("echi uccidi");
                s.Admin("setvitality 1");
                if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 8)) Male("la carestia non e' finita");
                var c2 = LeggiResoconto(s);
                if (N(c2, "aperte") != 0 || N(c2, "carestie") != N(c1, "carestie"))
                    Male($"fine carestia: carestie={N(c2, "carestie")}, aperte={N(c2, "aperte")}");
                Console.WriteLine($"  carestie={N(c2, "carestie")} aperte={N(c2, "aperte")}");
            }
            finally
            {
                s.ChiediAdmin("tirorituale caso caso caso", "tirorituale: ");
                if (stendardo != 0) s.Admin($"remove {stendardo}");
                s.Admin("echi uccidi");
                s.Admin("setvitality 1");
                s.Admin("setfaction 1");
                s.Admin("malus azzera");
                s.Admin("clearinv");
                Pausa(0.8);
            }
            prima = LeggiResoconto(s);
        }

        // Chi rientra lo stesso giorno e' un ingresso in piu', non un giocatore in piu'.
        using (var s = new Sonda(token, host, port))
        {
            if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' rientrata"); return false; }
            var dopo = LeggiResoconto(s);
            Console.WriteLine($"  al rientro: giocatori {N(prima, "giocatori")} -> {N(dopo, "giocatori")}, " +
                              $"ingressi {N(prima, "ingressi")} -> {N(dopo, "ingressi")}");
            if (dopo.GetValueOrDefault("giorno") == prima.GetValueOrDefault("giorno") &&
                (N(dopo, "giocatori") != N(prima, "giocatori") || N(dopo, "ingressi") != N(prima, "ingressi") + 1))
                Male("il rientro doveva contare un ingresso e nessun giocatore nuovo");
        }

        if (ok) Console.WriteLine("  OK: il resoconto conta ingressi, rituali per terra, santuario e carestie");
        return ok;
    }

    static string FileResoconto => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "precursori-prove-resoconto.txt");

    public static bool ResocontoPrepara(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        var r = LeggiResoconto(s);
        if (r.Count == 0) { Console.WriteLine("  FALLITA: il comando resoconto non risponde"); return false; }
        System.IO.File.WriteAllLines(FileResoconto, r.Select(kv => $"{kv.Key}={kv.Value}"));
        Console.WriteLine($"  resoconto prima del riavvio: rituali={r["rituali"]} santuario={r["santuario"]} " +
                          $"carestie={r["carestie"]} giocatori={r["giocatori"]} ingressi={r["ingressi"]}");
        return true;
    }

    public static bool ResocontoVerifica(string token, string host, int port)
    {
        if (!System.IO.File.Exists(FileResoconto)) { Console.WriteLine("  FALLITA: manca il resoconto di prima del riavvio"); return false; }
        var prima = System.IO.File.ReadAllLines(FileResoconto).Select(l => l.Split('=')).ToDictionary(p => p[0], p => p[1]);
        System.IO.File.Delete(FileResoconto);

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        var r = LeggiResoconto(s);
        if (r.Count == 0) { Console.WriteLine("  FALLITA: il comando resoconto non risponde"); return false; }
        Console.WriteLine($"  resoconto dopo il riavvio: rituali={r["rituali"]} santuario={r["santuario"]} " +
                          $"carestie={r["carestie"]} giocatori={r["giocatori"]} ingressi={r["ingressi"]}");

        bool ok = true;
        void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
        int Era(string k) => Sonda.Numero(prima, k);
        int E(string k) => Sonda.Numero(r, k);

        foreach (var k in new[] { "rituali", "casa", "nessuno", "altrui", "santuario" })
            if (E(k) != Era(k)) Male($"{k} cambiato col riavvio: {Era(k)} -> {E(k)}");
        if (E("carestie") < Era("carestie")) Male("si sono perse delle carestie");
        // Dopo il riavvio rientrano solo sonde gia' viste oggi: nessun doppione.
        if (r["giorno"] == prima["giorno"] && (E("giocatori") != Era("giocatori") || E("ingressi") <= Era("ingressi")))
            Male($"giocatori {Era("giocatori")} -> {E("giocatori")}, ingressi {Era("ingressi")} -> {E("ingressi")}");
        return ok;
    }

    // ---- 7. catalogo: si ottiene la ricetta che si e' chiesta -----------------
    //
    // E' la ragione per cui la scelta viaggia come indice e non come lista di
    // ingredienti. Banco da lavoro, abbeveratoio e distributore d'acqua chiedono
    // tutti Legno x3 e Pietra x2: dagli ingredienti sono indistinguibili, e
    // scegliere dal catalogo resterebbe un terno al lotto.

    public static bool CatalogoRicette(string token, string host, int port)
    {
        Console.WriteLine("--- catalogo: due ricette con gli stessi ingredienti restano distinte");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        if (!s.Attendi(() => s.Ricette.Length > 0, 10))
        {
            Console.WriteLine("  FALLITA: il catalogo non e' arrivato");
            return false;
        }

        int iTrough = s.IndiceRicetta("Water Trough");
        int iBench  = s.IndiceRicetta("Workbench");
        if (iTrough < 0 || iBench < 0)
        {
            Console.WriteLine($"  FALLITA: ricette non trovate nel catalogo ({s.Ricette.Length} presenti)");
            return false;
        }

        // Stessi ingredienti: e' proprio il caso che rende necessario l'indice.
        string IngDi(int i) => string.Join("+", s.Ricette[i].Ingredients
            .Select(g => $"{(g.Count <= 0 ? 1 : g.Count)}x{g.Type}"));
        Console.WriteLine($"  Workbench     = {IngDi(iBench)}");
        Console.WriteLine($"  Water Trough  = {IngDi(iTrough)}");

        const float CX = -120f, CZ = 260f;
        s.Admin("setfaction 3");
        s.Admin($"tp {CX.ToString(Inv)} {CZ.ToString(Inv)}");
        s.Admin("clearinv");
        s.Admin("give Wood 20");
        s.Admin("give Stone 20");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) >= 3 && s.Quanti(ItemType.Stone) >= 2 &&
                             Dist(s.X, s.Z, CX, CZ) < 2f, 12))
        {
            Console.WriteLine("  FALLITA: preparazione non riuscita");
            return false;
        }

        // Si chiede l'abbeveratoio, non il banco.
        s.ChiediRicetta(iTrough, CX + 2f, CZ);

        EntityState nato = null;
        bool comparso = s.Attendi(() =>
            (nato = s.PiuVicina(EntityType.WaterTrough, CX, CZ)) != null &&
            Dist(nato.X, nato.Z, CX, CZ) < 8f, 20);

        var bancoIndesiderato = s.PiuVicina(EntityType.Workbench, CX, CZ);
        bool bancoSpurio = bancoIndesiderato != null &&
                           Dist(bancoIndesiderato.X, bancoIndesiderato.Z, CX, CZ) < 8f;

        Console.WriteLine($"  chiesto Water Trough → comparso: {(comparso ? "Water Trough" : "niente")}" +
                          (bancoSpurio ? ", ma c'e' anche un Workbench" : ""));

        if (comparso && !bancoSpurio) { Console.WriteLine("  OK: e' arrivata la ricetta chiesta"); return true; }
        if (!comparso)   Console.WriteLine("  FALLITA: l'abbeveratoio non e' comparso");
        if (bancoSpurio) Console.WriteLine("  FALLITA: e' stato costruito un banco al posto suo");
        return false;
    }

    // ---- protocollo delle abilita (A14a) ---------------------------------------
    //
    // Solo il protocollo: i numeri delle abilita devono dire famiglia, classe e
    // grado giusti, nelle quantita decise (decisioni/abilita.md); i messaggi
    // nuovi devono fare andata e ritorno; il server deve riconoscere i comandi
    // nuovi e dire di no, non "riuscito" come per un tipo sconosciuto.

    public static bool ProtocolloAbilita(string token, string host, int port)
    {
        Console.WriteLine("--- protocollo delle abilita: numeri, messaggi, comandi rifiutati");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        var tutte = Enum.GetValues<AbilityId>().Where(a => a != AbilityId.None).ToArray();
        Console.WriteLine($"  abilita nel protocollo: {tutte.Length}");
        if (tutte.Length != 175) Male($"ne servono 175 (4 armi da 13, 6 classi da 19, Mago 9), sono {tutte.Length}");

        // Quante per grado: attive base, Comuni, Rare, Epiche, Dono di Torak;
        // poi passive base, Comuni, Rare, Epiche.
        string Conta(IEnumerable<AbilityId> ab)
        {
            var att = ab.Where(a => !AbilityIds.IsPassive(a)).ToArray();
            var pas = ab.Where(a =>  AbilityIds.IsPassive(a)).ToArray();
            string g(AbilityId[] v, int n) => string.Join("/", Enumerable.Range(0, n)
                .Select(i => v.Count(a => (int)AbilityIds.GradeOf(a) == i)));
            return $"{g(att, 5)} + {g(pas, 4)}";
        }

        foreach (var f in new[] { WeaponFamily.Sword, WeaponFamily.Spear, WeaponFamily.Bow, WeaponFamily.Staff })
        {
            var ab = tutte.Where(a => AbilityIds.FamilyOf(a) == f).ToArray();
            string c = Conta(ab);
            Console.WriteLine($"  {f,-14} {c}");
            if (c != "4/3/3/2/1 + 0/0/0/0") Male($"{f}: atteso 4/3/3/2/1 + 0/0/0/0");
            if (ab.Any(a => AbilityIds.ClassOf(a) != ClassId.None)) Male($"{f}: un'abilita d'arma risulta di una classe");
        }
        foreach (var k in Enum.GetValues<ClassId>().Where(k => k != ClassId.None))
        {
            var ab = tutte.Where(a => AbilityIds.ClassOf(a) == k).ToArray();
            string c = Conta(ab);
            string atteso = k == ClassId.Mage ? "2/3/0/0/0 + 2/2/0/0" : "2/3/3/2/1 + 2/2/2/2";
            Console.WriteLine($"  {k,-14} {c}");
            if (c != atteso) Male($"{k}: atteso {atteso}");
            if (ab.Any(a => AbilityIds.FamilyOf(a) != WeaponFamily.None)) Male($"{k}: un'abilita di classe risulta d'arma");
        }
        if (tutte.Any(a => AbilityIds.FamilyOf(a) == WeaponFamily.None && AbilityIds.ClassOf(a) == ClassId.None))
            Male("c'e un'abilita che non e ne d'arma ne di classe");

        // Armature: nove pezzi, tre per tipo, testa busto gambe.
        var armi = Enum.GetValues<ItemType>().Where(AbilityIds.IsArmor).ToArray();
        string arm = string.Join(" ", armi.Select(t => $"{AbilityIds.ArmorKindOf(t)}.{AbilityIds.SlotOf(t)}"));
        Console.WriteLine($"  armature: {arm}");
        if (arm != "Leather.Head Leather.Body Leather.Legs Iron.Head Iron.Body Iron.Legs Bone.Head Bone.Body Bone.Legs")
            Male("tipi o slot delle armature sbagliati");
        if (AbilityIds.FamilyOf(ItemType.Staff) != WeaponFamily.Staff || AbilityIds.FamilyOf(ItemType.WoodJavelin) != WeaponFamily.None
            || AbilityIds.FamilyOf(ItemType.IronSword) != WeaponFamily.Sword || AbilityIds.IsArmor(ItemType.Shield))
            Male("famiglie delle armi sbagliate");

        // Andata e ritorno dei messaggi nuovi.
        var st = new AbilityStateMsg
        {
            Unlocked          = new[] { new AbilityProgress { Id = AbilityId.SwordLunge, Level = 2 } },
            WeaponSlots       = new[] { new WeaponSlotSet { Family = WeaponFamily.Sword,
                                         Abilities = new[] { AbilityId.SwordLunge, AbilityId.None, AbilityId.SwordParry } } },
            ClassActiveSlots  = new[] { AbilityId.WarriorChallenge, AbilityId.None, AbilityId.MageMagicBolt },
            ClassPassiveSlots = new[] { AbilityId.WarriorSturdy, AbilityId.MageArcane },
            MainClass = ClassId.Warrior, SecondaryClass = ClassId.Mage,
            Classes      = new[] { new ClassProgress { Class = ClassId.Warrior, Unlocked = true, Kills = 7, Points = 1 } },
            WeaponPoints = new[] { new WeaponPoints { Family = WeaponFamily.Sword, Grade = Grade.Rare, Points = 2, Kills = 13 } },
            Cooldowns    = new[] { new AbilityCooldown { Id = AbilityId.SwordLunge, MsLeft = 4500 } },
        };
        var st2 = MessagePack.MessagePackSerializer.Deserialize<AbilityStateMsg>(MessagePack.MessagePackSerializer.Serialize(st));
        bool andata = st2.Unlocked[0].Level == 2 && st2.WeaponSlots[0].Abilities[2] == AbilityId.SwordParry
                      && st2.ClassPassiveSlots[1] == AbilityId.MageArcane && st2.SecondaryClass == ClassId.Mage
                      && st2.WeaponPoints[0].Grade == Grade.Rare && st2.Cooldowns[0].MsLeft == 4500
                      && st2.Classes[0].Kills == 7;
        var eq = new EquipmentStateMsg { Worn = new[]
        {
            new InventoryItem { Type = ItemType.IronHelm, Count = 1, InstanceId = 42, Level = 3 },
            new InventoryItem(), new InventoryItem { Type = ItemType.BoneGreaves, Count = 1 },
        } };
        var eq2 = MessagePack.MessagePackSerializer.Deserialize<EquipmentStateMsg>(MessagePack.MessagePackSerializer.Serialize(eq));
        andata &= eq2.Worn.Length == 3 && eq2.Worn[0].Level == 3 && eq2.Worn[1].Type == ItemType.None
                  && eq2.Worn[2].Type == ItemType.BoneGreaves;
        var ps = MessagePack.MessagePackSerializer.Deserialize<PlayerStatsMsg>(MessagePack.MessagePackSerializer.Serialize(
            new PlayerStatsMsg { DefensePercent = 5, AttackSpeedPercent = 6, CooldownReductionPercent = -4, CombatRegenPerMille = 3 }));
        andata &= ps.DefensePercent == 5 && ps.AttackSpeedPercent == 6 && ps.CooldownReductionPercent == -4 && ps.CombatRegenPerMille == 3;
        Console.WriteLine($"  andata e ritorno dei messaggi: {(andata ? "si" : "no")}");
        if (!andata) Male("un messaggio nuovo non torna uguale");

        // Il server: i sei comandi nuovi si riconoscono e, per questa sonda che
        // non ha niente, si rifiutano.
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        var comandi = new (uint Id, CommandType Tipo, byte[] Contenuto)[]
        {
            (101, CommandType.UseAbility,     P(new UseAbilityCommand { Ability = AbilityId.SwordHeavySlash, Yaw = 1f })),
            (102, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Sword, Slot = 0, Ability = AbilityId.SwordParry })),
            // Da A14i la scelta della classe c'e' davvero: una secondaria senza
            // principale resta NotAllowed.
            (103, CommandType.ChooseClass,    P(new ChooseClassCommand { Class = ClassId.Warrior, Secondary = true })),
            (104, CommandType.Evolve,         P(new EvolveCommand { Into = ClassId.CrystalAdept })),
            (105, CommandType.SpendPoint,     P(new SpendPointCommand { Ability = AbilityId.SwordLunge })),
            (106, CommandType.Equip,          P(new EquipCommand { Slot = EquipSlot.Body, InstanceId = 0 })),
            // Contenuto rotto: dev'essere InvalidCommand, non NotAllowed.
            (107, CommandType.UseAbility,     new byte[] { 0xC1 }),
        };
        foreach (var c in comandi) s.Comando(c.Id, c.Tipo, c.Contenuto);
        s.Attendi(() => comandi.All(c => s.Esito(c.Id) != null), 8);
        foreach (var c in comandi)
        {
            var r = s.Esito(c.Id);
            // Da A14g1 uso e slot ci sono davvero: senza spada e senza abilita
            // sbloccate la sonda riceve "non usabile". Gli altri restano NotAllowed
            // (da A14k SpendPoint c'e davvero: Affondo non sbloccato e NotAllowed).
            var atteso = c.Id == 107 ? ErrorCode.InvalidCommand
                       : c.Id is 101 or 102 ? ErrorCode.AbilityNotUsable : ErrorCode.NotAllowed;
            string visto = r == null ? "nessuna risposta" : $"{(r.Success ? "riuscito" : "rifiutato")} {r.ErrorCode}";
            Console.WriteLine($"  {c.Tipo,-15}{(c.Id == 107 ? " (rotto)" : "        ")} → {visto}");
            if (r == null || r.Success || r.ErrorCode != atteso) Male($"{c.Tipo}: atteso rifiutato {atteso}");
        }

        if (ok) Console.WriteLine("  OK: numeri, messaggi e comandi del protocollo delle abilita come deciso");
        return ok;
    }

    // ---- catalogo e stato delle abilita (A14b) ---------------------------------
    //
    // Il catalogo del server deve avere una riga per ogni abilita del protocollo,
    // coi numeri che hanno senso; lo stato del giocatore deve arrivare al client
    // all'ingresso e a ogni cambio, e chi lo carica deve scartare cio che non ha
    // senso. Che superi un riavvio lo controlla la prova di persistenza.

    /// Lo stato fisso di "abilita esempio" dopo la pulizia, come lo scrive il
    /// server: sette voci scartate, il livello 9 diventato 3.
    public const string AbilitaEsempioPulita =
        "sbloccate=101:3,102:2,201:1,1000:1,1001:1,1050:1,1300:1,1301:1 arma=Sword:102/-/101 " +
        "attivi=1000/1300/- passivi=-/- principale=Warrior secondaria=Mage " +
        "classi=Warrior:1:7:1,Mage:0:3:0 punti=Sword.Rare:2:13";

    /// La riga senza le ricariche, che col passare del tempo finiscono.
    public static string SenzaRicariche(string riga)
    {
        if (riga == null) return null;
        int i = riga.IndexOf(" ricariche=", StringComparison.Ordinal);
        return i < 0 ? riga : riga[..i];
    }

    public static string Ricariche(string riga)
    {
        if (riga == null) return "";
        int i = riga.IndexOf(" ricariche=", StringComparison.Ordinal);
        return i < 0 ? "" : riga[(i + " ricariche=".Length)..];
    }

    public static bool CatalogoEStatoAbilita(string token, string host, int port)
    {
        Console.WriteLine("--- catalogo e stato delle abilita: ogni abilita ha la sua riga, lo stato arriva e si pulisce");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        // All'ingresso arriva lo stato, qualunque sia.
        bool arrivato = s.Attendi(() => s.AbilitaRicevute > 0, 6);
        Console.WriteLine($"  stato delle abilita all'ingresso: {(arrivato ? "arrivato" : "non arrivato")}");
        if (!arrivato) Male("all'ingresso il server non manda lo stato delle abilita");

        // Il catalogo: 175 righe, 123 attive (4 armi da 13, 6 classi da 11,
        // Mago 5) e 52 passive, 6 uniche e 4 sull'oggetto, nessun problema.
        var cat = s.ChiediAdmin("abilita catalogo", "catalogo abilita: ");
        Console.WriteLine($"  catalogo: {cat ?? "(nessuna risposta)"}");
        if (cat != "totale=175 attive=123 passive=52 uniche=6 sull'oggetto=4 problemi=0")
            Male("il catalogo non torna col protocollo");

        // Lo stato d'esempio: dopo la pulizia dev'essere esattamente questo.
        int prima = s.AbilitaRicevute;
        var riga = s.AbilitaInRiga("esempio");
        Console.WriteLine($"  esempio: {riga ?? "(nessuna risposta)"}");
        if (riga == null || !riga.StartsWith("scartate=7 "))
            Male("le voci senza senso scartate non sono sette");
        else if (SenzaRicariche(riga["scartate=7 ".Length..]) != AbilitaEsempioPulita)
            Male("lo stato pulito non e' quello atteso: " + AbilitaEsempioPulita);
        if (Ricariche(riga) != "102,112") Male($"ricariche attese 102,112, sono {Ricariche(riga)}");

        // Il cambio arriva anche al client, nella stessa forma.
        if (!s.Attendi(() => s.AbilitaRicevute > prima, 6)) Male("dopo il cambio lo stato non e' arrivato al client");
        else
        {
            var m = s.Abilita;
            var affondo = m.Cooldowns.FirstOrDefault(c => c.Id == AbilityId.SwordLunge);
            bool forma = m.Unlocked.Length == 8
                         && m.Unlocked.Any(u => u.Id == AbilityId.SwordParry && u.Level == 3)
                         && m.WeaponSlots.Length == 1 && m.WeaponSlots[0].Family == WeaponFamily.Sword
                         && m.WeaponSlots[0].Abilities.SequenceEqual(new[] { AbilityId.SwordLunge, AbilityId.None, AbilityId.SwordParry })
                         && m.ClassActiveSlots.SequenceEqual(new[] { AbilityId.WarriorChallenge, AbilityId.MageMagicBolt, AbilityId.None })
                         && m.ClassPassiveSlots.All(a => a == AbilityId.None)
                         && m.MainClass == ClassId.Warrior && m.SecondaryClass == ClassId.Mage
                         && m.WeaponPoints.Length == 1 && m.WeaponPoints[0].Grade == Grade.Rare && m.WeaponPoints[0].Points == 2
                         // Dieci minuti chiesti, ricarica vera 10 secondi: non di piu',
                         // salvo un tick di arrotondamento (33 ms).
                         && affondo != null && affondo.MsLeft > 0 && affondo.MsLeft <= 10_000 + 34;
            Console.WriteLine($"  messaggio al client: {m.Unlocked.Length} sbloccate, ricarica dell'Affondo {affondo?.MsLeft ?? 0} ms, forma {(forma ? "giusta" : "sbagliata")}");
            if (!forma) Male("il messaggio al client non e' lo stato pulito");
        }

        // Rileggendolo, lo stato e' rimasto quello.
        var ancora = s.AbilitaInRiga();
        if (SenzaRicariche(ancora) != AbilitaEsempioPulita) Male($"riletto, lo stato e' cambiato: {ancora}");

        if (ok) Console.WriteLine("  OK: catalogo completo, stato mandato al client e ripulito al caricamento");
        return ok;
    }

    // ---- comandi di prova delle abilita (A14c) ---------------------------------
    //
    // I comandi con cui Tommaso prova armi e abilita senza fare il percorso
    // (decisioni/abilita.md, sezione 10): ognuno deve fare quello che dice,
    // rifiutare quello che non ha senso (l'abilita che sta sull'oggetto, il
    // grado Dono di Torak, un'evoluzione scelta senza evolvere), lasciare uno
    // stato pulito e mandarlo al client.

    public static bool ComandiDiProvaAbilita(string token, string host, int port)
    {
        Console.WriteLine("--- comandi di prova delle abilita: dai, sblocca, livello, classe, evolvi, punti, ricarica");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        // Ogni comando risponde con il suo nome davanti; "errore" se non ha fatto niente.
        string Chiedi(string comando, string testa)
        {
            var r = s.ChiediAdmin(comando, testa + ": ");
            Console.WriteLine($"  {comando} -> {r ?? "(nessuna risposta)"}");
            return r ?? "(nessuna risposta)";
        }
        void Atteso(string comando, string testa, string atteso)
        {
            var r = Chiedi(comando, testa);
            if (r != atteso) Male($"'{comando}' doveva rispondere '{atteso}'");
        }
        void Rifiutato(string comando, string testa)
        {
            if (!Chiedi(comando, testa).StartsWith("errore")) Male($"'{comando}' doveva essere rifiutato");
        }
        void Stato(string atteso, string quando)
        {
            var r = SenzaRicariche(s.AbilitaInRiga());
            if (r != atteso) Male($"{quando}: lo stato e' [{r}], atteso [{atteso}]");
        }

        // ricarica, e il cambio di classe che svuota gli slot della classe
        // lasciata: si parte dallo stato d'esempio, che ha due ricariche e
        // uno slot del Guerriero.
        s.AbilitaInRiga("esempio");
        Atteso("ricarica", "ricarica", "azzerate 2");
        if (Ricariche(s.AbilitaInRiga()) != "") Male("dopo 'ricarica' restano ricariche in corso");
        Atteso("classe cacciatore", "classe", "principale=Hunter secondaria=Mage slot svuotati=1");
        Stato("sbloccate=101:3,102:2,201:1,1000:1,1001:1,1050:1,1300:1,1301:1 arma=Sword:102/-/101 " +
              "attivi=-/1300/- passivi=-/- principale=Hunter secondaria=Mage " +
              "classi=Warrior:1:7:1,Hunter:0:0:0,Mage:0:3:0 punti=Sword.Rare:2:13", "dopo il cambio di classe");

        // azzera e sblocca.
        Atteso("abilita azzera", "abilita azzera", "ok");
        const string Vuoto = "sbloccate= arma= attivi=-/-/- passivi=-/- principale=None secondaria=None classi= punti=";
        Stato(Vuoto, "dopo 'abilita azzera'");
        Atteso("abilita sblocca spada", "abilita sblocca", "sbloccate 12 nuove, saltate 1, in tutto 12");
        Rifiutato("abilita sblocca 140", "abilita sblocca");            // Tempesta di lame, sull'oggetto
        Rifiutato("abilita sblocca nienteditale", "abilita sblocca");
        Atteso("abilita sblocca guerriero", "abilita sblocca", "sbloccate 18 nuove, saltate 1, in tutto 30");
        Atteso("abilita sblocca 1040", "abilita sblocca", "sbloccate 1 nuove, saltate 0, in tutto 31"); // l'unica, solo per numero
        // Tutte: 175 meno le 4 sull'oggetto e le 6 uniche, piu' l'unica gia' presa.
        Atteso("abilita sblocca tutte", "abilita sblocca", "sbloccate 135 nuove, saltate 10, in tutto 166");

        // livello, per nome e per numero.
        Atteso("abilita livello Affondo 3", "abilita livello", "102 Affondo al livello 3");
        Atteso("abilita livello 1310 2", "abilita livello", "1310 Scudo magico al livello 2");
        Rifiutato("abilita livello 102 4", "abilita livello");
        Rifiutato("abilita livello 240 1", "abilita livello");           // Lancia del cielo, sull'oggetto

        // classe, sblocca, punti.
        Rifiutato("classe adepto", "classe");                            // un'evoluzione si raggiunge evolvendo
        Rifiutato("classe guerriero secondaria guerriero", "classe");
        Atteso("classe guerriero secondaria mago", "classe", "principale=Warrior secondaria=Mage slot svuotati=0");
        Atteso("classe sblocca", "classe", "sbloccate Warrior e Mage, abilita base nuove=0");
        Atteso("punti classe 4", "punti", "punti di classe Warrior=4");
        Atteso("punti arma raro 2 lancia", "punti", "punti d'arma Rare=2 per Spear");
        Rifiutato("punti arma leggendario 2 lancia", "punti");
        var r = SenzaRicariche(s.AbilitaInRiga());
        if (r == null || !r.Contains(" principale=Warrior secondaria=Mage classi=Warrior:1:0:4,Mage:1:0:0 punti=Spear.Rare:2:0"))
            Male($"classi e punti non sono quelli chiesti: {r}");

        // evolvi: l'evoluzione diventa la principale; dopo, ci si puo' tornare
        // col comando classe.
        Atteso("evolvi accolito", "evolvi", "principale=EchoAcolyte secondaria=Mage abilita base nuove=0 slot svuotati=0");
        Rifiutato("evolvi guerriero", "evolvi");
        Atteso("classe mago", "classe", "principale=Mage secondaria=None slot svuotati=0");
        Atteso("classe accolito", "classe", "principale=EchoAcolyte secondaria=None slot svuotati=0");

        // Il client riceve lo stato dopo un cambio.
        int prima = s.AbilitaRicevute;
        Atteso("classe cacciatore secondaria accolito", "classe", "principale=Hunter secondaria=EchoAcolyte slot svuotati=0");
        if (!s.Attendi(() => s.AbilitaRicevute > prima && s.Abilita?.MainClass == ClassId.Hunter
                             && s.Abilita.SecondaryClass == ClassId.EchoAcolyte, 6))
            Male("dopo il cambio di classe lo stato non e' arrivato al client");
        else if (s.Abilita.Unlocked.Length != 166 || !s.Abilita.Unlocked.Any(u => u.Id == AbilityId.SwordLunge && u.Level == 3))
            Male($"al client sono arrivate {s.Abilita.Unlocked.Length} sbloccate, non 166 con l'Affondo al 3");

        // dai: esemplari col grado.
        ulong Id(string risposta) =>
            ulong.TryParse(risposta.Split("id=").LastOrDefault()?.Split(',')[0], out var n) ? n : 0;
        byte? Grado(ulong id)
        {
            byte g = 0;
            bool c = s.Attendi(() => { lock (s.Zaino) return s.GradiIstanze.TryGetValue(id, out g); }, 5);
            return c ? g : null;
        }
        var spada = Chiedi("dai IronSword raro", "dai");
        if (!spada.StartsWith("1x IronSword Rare id=")) Male("'dai IronSword raro' non ha dato una spada di ferro rara");
        else if (Grado(Id(spada)) != (byte)Grade.Rare) Male("la spada data non e' arrivata nello zaino come Rara");
        var scudi = Chiedi("dai Shield epico 2", "dai");
        if (!scudi.StartsWith("2x Shield Epic id=")) Male("'dai Shield epico 2' non ha dato due scudi epici");
        else if (Grado(Id(scudi)) != (byte)Grade.Epic) Male("lo scudo dato non e' arrivato nello zaino come Epico");
        Rifiutato("dai IronSword torak", "dai");                          // uno al mondo: passa dal registro
        Rifiutato("dai Wood comune", "dai");                              // non ha gradi
        // Le armature sono esemplari da A14e1: ora si danno.
        var cappuccio = Chiedi("dai LeatherHood comune", "dai");
        if (!cappuccio.StartsWith("1x LeatherHood Common id=")) Male("'dai LeatherHood comune' non ha dato un cappuccio di cuoio Comune");
        else if (Grado(Id(cappuccio)) != (byte)Grade.Common) Male("il cappuccio dato non e' arrivato nello zaino come Comune");
        Rifiutato("dai IronSword leggendario", "dai");

        // Si lascia l'account pulito per chi viene dopo.
        s.ChiediAdmin("abilita azzera", "abilita azzera: ");
        s.Admin("clearinv");

        if (ok) Console.WriteLine("  OK: i comandi di prova fanno quello che dicono e rifiutano quello che non ha senso");
        return ok;
    }

    // ---- bastone e regola dello scudo (A14d) -----------------------------------
    //
    // Il bastone e' un'arma vera: ricetta di 3 legno e 1 cuoio senza stazione,
    // un esemplare con usura, si puo' dare col suo grado. Lo scudo nella mano
    // libera vale solo con spada o bastone, o a mani vuote: con lancia, arco,
    // giavellotto o attrezzi resta appeso (decisioni/abilita.md sezione 3).
    public static bool BastoneEScudo(string token, string host, int port)
    {
        Console.WriteLine("--- bastone e scudo: il bastone si crea senza stazione, lo scudo solo con spada o bastone");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        if (!s.Attendi(() => s.Ricette.Length > 0, 10)) { Console.WriteLine("  FALLITA: il catalogo non e' arrivato"); return false; }

        // La ricetta, come la vede il client.
        int iStaff = s.IndiceRicetta("Staff");
        if (iStaff < 0) { Console.WriteLine("  FALLITA: nel catalogo non c'e' il bastone"); return false; }
        var ric = s.Ricette[iStaff];
        string ing = string.Join("+", ric.Ingredients.OrderBy(g => g.Type)
            .Select(g => $"{(g.Count <= 0 ? 1 : g.Count)}x{g.Type}"));
        Console.WriteLine($"  Staff = {ing}, stazioni: banco={ric.RequiresWorkbench} costruttore={ric.RequiresConstructorTable} fornace={ric.RequiresFurnace}");
        if (ric.ResultType != ItemType.Staff || ric.Category != CraftCategory.Weapon)
            Male($"la ricetta 'Staff' da {ric.ResultType} ({ric.Category}), non un bastone fra le armi");
        if (ing != "3xWood+1xLeather") Male($"ingredienti {ing}, attesi 3 legno e 1 cuoio");
        if (ric.RequiresWorkbench || ric.RequiresConstructorTable || ric.RequiresFurnace)
            Male("il bastone non deve chiedere stazioni");

        // Crearlo davvero, lontano da ogni stazione.
        const float CX = -140f, CZ = 250f;
        s.Admin("setfaction 3");
        s.Admin($"tp {CX.ToString(Inv)} {CZ.ToString(Inv)}");
        s.Admin("clearinv");
        s.Admin("give Wood 3");
        s.Admin("give Leather 1");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == 3 && s.Quanti(ItemType.Leather) == 1 &&
                             Dist(s.X, s.Z, CX, CZ) < 2f, 12))
        {
            Console.WriteLine("  FALLITA: preparazione non riuscita");
            return false;
        }
        s.ChiediRicetta(iStaff, CX, CZ);
        bool creato = s.Attendi(() => s.Quanti(ItemType.Staff) >= 1 && s.Quanti(ItemType.Wood) == 0 &&
                                      s.Quanti(ItemType.Leather) == 0, 15);
        // Il messaggio che chiude la creazione porta il conteggio, non
        // l'identita' dell'esemplare: l'esemplare si vede con "dai" qui sotto.
        Console.WriteLine($"  creato: bastoni={s.Quanti(ItemType.Staff)} legno={s.Quanti(ItemType.Wood)} cuoio={s.Quanti(ItemType.Leather)}");
        if (!creato) Male("il bastone non e' stato creato, o gli ingredienti non sono stati consumati");

        // Col suo grado, dal comando di prova.
        var dato = s.ChiediAdmin("dai Staff comune", "dai: ");
        Console.WriteLine($"  dai Staff comune -> {dato ?? "(nessuna risposta)"}");
        if (dato == null || !dato.StartsWith("1x Staff Common id=")) Male("'dai Staff comune' non ha dato un bastone Comune");
        else
        {
            ulong idDato = ulong.TryParse(dato.Split("id=").Last(), out var n) ? n : 0;
            (ItemType Tipo, int Usura) es = default;
            byte grado = 0;
            bool arrivato = s.Attendi(() => { lock (s.Zaino) return s.Istanze.TryGetValue(idDato, out es) && s.GradiIstanze.TryGetValue(idDato, out grado); }, 5);
            Console.WriteLine($"  esemplare {idDato}: {es.Tipo} usura={es.Usura} grado={grado}");
            if (!arrivato || es.Tipo != ItemType.Staff || es.Usura != 60 || grado != (byte)Grade.Common)
                Male("il bastone dato non e' arrivato come esemplare Comune con usura 60");
        }

        // La regola dello scudo, arma per arma, nella posizione "arma 1 e mano
        // libera"; e a mani vuote nella posizione 4.
        s.Admin("give Shield 1");
        if (!s.Attendi(() => s.Quanti(ItemType.Shield) >= 1, 8)) { Male("lo scudo non e' arrivato"); }
        var casi = new (ItemType Arma, bool ConScudo)[]
        {
            (ItemType.StoneSword, true), (ItemType.IronSword, true), (ItemType.Staff, true),
            (ItemType.WoodSpear, false), (ItemType.IronSpear, false), (ItemType.Bow, false),
            (ItemType.WoodJavelin, false), (ItemType.Axe, false), (ItemType.RudimentaryKnife, false),
        };
        string Mano(ItemType arma, byte posizione)
        {
            // Tre comandi per arma, dieci armi di fila: senza una pausa si
            // arriva a 30 comandi in due terzi di secondo, e il server scarta
            // in silenzio dal 31esimo nella stessa finestra (MaxCommandsPerSecond).
            // E' quello che e' successo al giro 1 di A14d con la posizione 4,
            // non il numero del comando (P3, riprodotto il 6 novembre).
            s.Attendi(() => false, 0.15);
            s.Dotazione(arma, ItemType.None, SideItemType.Shield);
            s.Posizione(posizione);
            CommandResultMsg esito = null;
            s.Attendi(() => (esito = s.Esito(112)) != null, 4);
            if (esito == null || !esito.Success)
                Console.WriteLine($"  cambio di posizione {posizione}: {(esito == null ? "nessun esito" : $"rifiutato {esito.ErrorCode}")}");
            string atteso = $"arma1={arma} arma2=None fianco=Shield posizione={posizione} ";
            string r = null;
            s.Attendi(() => (r = s.ChiediAdmin("dotazione", "dotazione: ")) != null && r.StartsWith(atteso), 6);
            Console.WriteLine($"  {arma,-16} posizione {posizione}: {r ?? "(nessuna risposta)"}");
            if (r == null || !r.StartsWith(atteso)) return null;
            return r.Split(' ').FirstOrDefault(p => p.StartsWith("mano="))?.Substring(5);
        }
        foreach (var (arma, conScudo) in casi)
        {
            var mano = Mano(arma, 1);
            string attesa = conScudo ? "Shield" : "None";
            if (mano != attesa) Male($"con {arma} la mano libera e' '{mano ?? "?"}', attesa {attesa}");
        }
        if (Mano(ItemType.Staff, 4) != "Shield") Male("a mani vuote (posizione 4) lo scudo deve restare");

        // Si lascia l'account pulito per chi viene dopo.
        s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        s.Posizione(0);
        s.Admin("clearinv");

        if (ok) Console.WriteLine("  OK: il bastone si crea e si da, lo scudo vale solo con spada, bastone o a mani vuote");
        return ok;
    }

    // ---- armature (A14e1) --------------------------------------------------------
    //
    // Nove pezzi (cuoio, ferro, osso; testa, busto, gambe), ricette al banco da
    // lavoro, esemplari con grado e usura. Si indossano col comando Equip: il
    // pezzo esce dallo zaino, quello che c'era nello slot ci torna. I bonus
    // vanno nelle statistiche mandate al client, col moltiplicatore del grado
    // (decisioni/abilita.md sezione 4). Morendo l'armatura segue lo zaino.
    // Che le statistiche cambino davvero la partita lo prova "statistiche in
    // partita" (A14e2).
    public static bool Armature(string token, string host, int port)
    {
        Console.WriteLine("--- armature: si creano al banco, si indossano, danno bonus col grado");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        if (!s.Attendi(() => s.Ricette.Length > 0 && s.StatisticheRicevute > 0 && s.IndossatiRicevuti > 0, 10))
        { Console.WriteLine("  FALLITA: all'ingresso non sono arrivati catalogo, statistiche e armatura indossata"); return false; }

        // Da zero: niente indosso, zaino vuoto.
        foreach (var slot in new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs })
        { s.Togli(slot); s.Attendi(() => s.Esito(113) != null, 3); }
        s.Admin("clearinv");
        s.Attendi(() => false, 0.5);
        if (!s.Attendi(() => s.Indossati?.Worn.Length == 3 && s.Indossati.Worn.All(w => w.Type == ItemType.None), 5))
        { Console.WriteLine("  FALLITA: non sono riuscito a togliermi tutto"); return false; }

        // 1. il catalogo.
        var attese = new Dictionary<ItemType, string>
        {
            [ItemType.LeatherHood] = "3xLeather", [ItemType.LeatherBoots] = "4xLeather", [ItemType.LeatherJacket] = "6xLeather",
            [ItemType.IronHelm] = "2xIronIngot+1xLeather", [ItemType.IronGreaves] = "3xIronIngot+1xLeather", [ItemType.IronCuirass] = "4xIronIngot+2xLeather",
            [ItemType.BoneHood] = "3xBone+1xLeather", [ItemType.BoneGreaves] = "4xBone+1xLeather", [ItemType.BoneCuirass] = "6xBone+2xLeather",
        };
        foreach (var (tipo, ingAtt) in attese)
        {
            var ric = s.Ricette.FirstOrDefault(r => r.ResultType == tipo);
            if (ric == null) { Male($"nel catalogo non c'e' {tipo}"); continue; }
            string ing = string.Join("+", ric.Ingredients.OrderBy(g => g.Type).Select(g => $"{(g.Count <= 0 ? 1 : g.Count)}x{g.Type}"));
            if (ing != ingAtt) Male($"{tipo}: ingredienti {ing}, attesi {ingAtt}");
            if (!ric.RequiresWorkbench || ric.RequiresConstructorTable || ric.RequiresFurnace)
                Male($"{tipo}: deve chiedere il banco da lavoro e basta");
            if (ric.Category != CraftCategory.Weapon) Male($"{tipo}: categoria {ric.Category}, attesa Weapon");
        }
        Console.WriteLine($"  catalogo: {attese.Count(a => s.Ricette.Any(r => r.ResultType == a.Key))}/9 armature");

        // 2. creare: lontano dal banco no, accanto si', e gli ingredienti si consumano.
        int iHood = s.Ricette.ToList().FindIndex(r => r.ResultType == ItemType.LeatherHood);
        const float LX = -140f, LZ = 250f;   // lontano da ogni stazione (vedi bastone e scudo)
        const float BX = -140f, BZ = 280f;   // qui si mette un banco
        s.Admin("setfaction 3");
        s.Admin($"tp {LX.ToString(Inv)} {LZ.ToString(Inv)}");
        s.Admin("give Leather 3");
        if (!s.Attendi(() => s.Quanti(ItemType.Leather) == 3 && Dist(s.X, s.Z, LX, LZ) < 2f, 10))
        { Console.WriteLine("  FALLITA: preparazione non riuscita"); return false; }
        s.ChiediRicetta(iHood, LX, LZ);
        s.Attendi(() => s.UltimoCraft != null, 6);
        Console.WriteLine($"  lontano dal banco: {(s.UltimoCraft == null ? "nessuna risposta" : $"Success={s.UltimoCraft.Success} \"{s.UltimoCraft.ResultName}\"")}");
        if (s.UltimoCraft == null || s.UltimoCraft.Success) Male("lontano dal banco il cappuccio non si deve poter creare");

        s.Admin($"build Workbench {(BX + 2f).ToString(Inv)} {BZ.ToString(Inv)}");
        s.Admin($"tp {BX.ToString(Inv)} {BZ.ToString(Inv)}");
        s.Attendi(() => Dist(s.X, s.Z, BX, BZ) < 2f, 6);
        s.Attendi(() => false, 0.5);
        s.ChiediRicetta(iHood, BX, BZ);
        bool creato = s.Attendi(() => s.Quanti(ItemType.LeatherHood) >= 1 && s.Quanti(ItemType.Leather) == 0, 15);
        Console.WriteLine($"  accanto al banco: cappucci={s.Quanti(ItemType.LeatherHood)} cuoio={s.Quanti(ItemType.Leather)}");
        if (!creato) Male("accanto al banco il cappuccio non e' stato creato, o il cuoio non e' stato consumato");

        // Il pezzo creato arriva col suo id d'esemplare e intero, e si indossa
        // subito, senza rientrare (A14r3a: e quello che fa il client dallo zaino).
        ulong creatoId = 0; int creatoUsura = 0;
        s.Attendi(() =>
        {
            lock (s.Zaino)
                foreach (var kv in s.Istanze)
                    if (kv.Value.Tipo == ItemType.LeatherHood) { creatoId = kv.Key; creatoUsura = kv.Value.Usura; return true; }
            return false;
        }, 5);
        Console.WriteLine($"  cappuccio creato: id={creatoId} usura={creatoUsura}");
        if (creatoId == 0) Male("il cappuccio creato al banco non e' arrivato col suo id d'esemplare");
        else
        {
            if (creatoUsura != 70) Male($"il cappuccio creato ha usura {creatoUsura}, atteso intero (70)");
            if (!Equip(creatoId)) Male("il cappuccio appena creato non si indossa");
            else if (!s.Attendi(() => s.Indossati?.Worn.Length == 3 && s.Indossati.Worn[0].InstanceId == creatoId, 5))
                Male($"il cappuccio creato non e' in testa: [{Indosso()}]");
            if (!Equip(0, EquipSlot.Head)) Male("togliere il cappuccio creato e' stato rifiutato");
        }

        // 3. esemplari col grado, dal comando di prova.
        ulong Dai(string riga, ItemType tipo, Grade grado)
        {
            s.Attendi(() => false, 0.15);
            var r = s.ChiediAdmin(riga, "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            byte g = 0;
            (ItemType Tipo, int Usura) es = default;
            bool arrivato = id != 0 && s.Attendi(() => { lock (s.Zaino) return s.Istanze.TryGetValue(id, out es) && s.GradiIstanze.TryGetValue(id, out g); }, 5);
            Console.WriteLine($"  {riga} -> {r ?? "(nessuna risposta)"} usura={es.Usura}");
            if (!arrivato || es.Tipo != tipo || g != (byte)grado) { Male($"'{riga}' non ha dato un {tipo} {grado}"); return 0; }
            return id;
        }
        ulong hood    = Dai("dai LeatherHood base", ItemType.LeatherHood, Grade.Base);
        ulong jacket  = Dai("dai LeatherJacket comune", ItemType.LeatherJacket, Grade.Common);
        ulong greaves = Dai("dai BoneGreaves epico", ItemType.BoneGreaves, Grade.Epic);
        ulong helm    = Dai("dai IronHelm raro", ItemType.IronHelm, Grade.Rare);
        ulong staff   = Dai("dai Staff base", ItemType.Staff, Grade.Base);
        if (!ok) return false;

        // Le statistiche di partenza: tutto quello che cambia, cambia da qui.
        var b = s.Statistiche;
        int hpPct = b.Modifiers.Where(m => m.Stat == StatKind.MaxHp).Sum(m => m.Percent);
        Console.WriteLine($"  di partenza: vita={b.MaxHp} danno={b.DamagePercent} movimento={b.MoveSpeedPercent} " +
                          $"attacco={b.AttackSpeedPercent} ricariche={b.CooldownReductionPercent} rigenerazione={b.CombatRegenPerMille}");

        bool Equip(ulong id, EquipSlot? togli = null)
        {
            s.Attendi(() => false, 0.15);
            if (togli is EquipSlot sl) s.Togli(sl); else s.Indossa(id);
            CommandResultMsg e = null;
            s.Attendi(() => (e = s.Esito(113)) != null, 5);
            return e != null && e.Success;
        }
        string Indosso() => s.Indossati == null ? "?" : string.Join(",", s.Indossati.Worn.Select(w => w.Type == ItemType.None ? "-" : $"{w.Type}:{w.InstanceId}"));
        bool NelloZaino(ulong id) { lock (s.Zaino) return s.Istanze.ContainsKey(id); }
        void Statistiche(string quando, int vita, int danno, int movimento, int attacco, int ricariche, int rigenerazione)
        {
            int vitaAtt = Math.Max(10, (int)Math.Round(100 * (1 + (hpPct + vita) / 100.0)));
            bool giuste = s.Attendi(() =>
            {
                var t = s.Statistiche;
                return t.MaxHp == vitaAtt && t.DamagePercent == b.DamagePercent + danno
                    && t.MoveSpeedPercent == b.MoveSpeedPercent + movimento
                    && t.AttackSpeedPercent == b.AttackSpeedPercent + attacco
                    && t.CooldownReductionPercent == b.CooldownReductionPercent + ricariche
                    && t.CombatRegenPerMille == b.CombatRegenPerMille + rigenerazione;
            }, 5);
            var t = s.Statistiche;
            Console.WriteLine($"  {quando}: indosso [{Indosso()}] vita={t.MaxHp} danno={t.DamagePercent} movimento={t.MoveSpeedPercent} " +
                              $"attacco={t.AttackSpeedPercent} ricariche={t.CooldownReductionPercent} rigenerazione={t.CombatRegenPerMille}");
            if (!giuste) Male($"{quando}: attese vita {vitaAtt}, danno +{danno}, movimento {movimento:+0;-0}, attacco +{attacco}, ricariche +{ricariche}, rigenerazione +{rigenerazione}");
        }

        // 4. indossare. Cuoio Base in testa (+2 movimento e attacco), cuoio
        // Comune sul busto (+3 x1,5), osso Epico alle gambe (+2 x3 danno e
        // ricariche). Movimento e attacco 2 + 4,5 = 6,5 -> 7.
        if (!Equip(hood) || !Equip(jacket) || !Equip(greaves)) Male("indossare tre pezzi dello zaino e' stato rifiutato");
        if (NelloZaino(hood) || NelloZaino(jacket) || NelloZaino(greaves)) Male("un pezzo indossato e' rimasto nello zaino");
        if (Indosso() != $"LeatherHood:{hood},LeatherJacket:{jacket},BoneGreaves:{greaves}") Male($"indossati [{Indosso()}], non i tre pezzi nei loro slot");
        Statistiche("cuoio base, cuoio comune, osso epico", 0, 6, 7, 7, 6, 0);

        // Il ferro Raro in testa al posto del cuoio: il cuoio torna nello
        // zaino, lo stesso esemplare. Vita +4 x2, rigenerazione 1 x2, e -2 di
        // movimento che non sale col grado: movimento 4,5 - 2 = 2,5 -> 3.
        if (!Equip(helm)) Male("indossare l'elmo sopra il cappuccio e' stato rifiutato");
        if (!s.Attendi(() => NelloZaino(hood), 5)) Male("il cappuccio tolto dalla testa non e' tornato nello zaino");
        Statistiche("ferro raro al posto del cuoio", 8, 6, 3, 5, 6, 2);

        // Togliere le gambe.
        if (!Equip(0, EquipSlot.Legs)) Male("togliere i gambali e' stato rifiutato");
        if (!s.Attendi(() => NelloZaino(greaves), 5)) Male("i gambali tolti non sono tornati nello zaino");
        else if (!s.GradiIstanze.TryGetValue(greaves, out var gg) || gg != (byte)Grade.Epic) Male("i gambali sono tornati senza il loro grado");
        Statistiche("tolti i gambali", 8, 0, 3, 5, 0, 2);

        // Quello che non si fa.
        if (Equip(staff)) Male("un bastone non si indossa");
        if (Equip(987654321)) Male("un esemplare che non c'e' non si indossa");
        if (Equip(0, EquipSlot.Legs)) Male("togliere da uno slot vuoto deve essere rifiutato");

        // Il comando admin.
        var riga = s.ChiediAdmin("armatura", "armatura: ");
        Console.WriteLine($"  armatura -> {riga ?? "(nessuna risposta)"}");
        if (riga == null || !riga.StartsWith($"testa=IronHelm:Rare:{helm}:") || !riga.Contains($" busto=LeatherJacket:Common:{jacket}:")
            || !riga.Contains(" gambe=vuoto ") || !riga.EndsWith("bonus=MaxHp+8,MoveSpeed+3,AttackSpeed+5,CombatRegen+2"))
            Male("il comando 'armatura' non dice quello che si indossa");

        // 5. morendo l'armatura segue lo zaino: non resta indosso, e lo zaino si perde.
        int prima = s.IndossatiRicevuti;
        s.Admin("kill");
        bool svestito = s.Attendi(() => s.IndossatiRicevuti > prima && s.Indossati.Worn.All(w => w.Type == ItemType.None), 8);
        s.Attendi(() => false, 1.0);
        Console.WriteLine($"  dopo la morte: indosso [{Indosso()}], elmo nello zaino={NelloZaino(helm)}, giacca={NelloZaino(jacket)}");
        if (!svestito) Male("morendo l'armatura e' rimasta indosso");
        if (NelloZaino(helm) || NelloZaino(jacket)) Male("morendo l'armatura e' tornata nello zaino invece di perdersi con lui");
        Statistiche("dopo la morte", 0, 0, 0, 0, 0, 0);

        // Si lascia l'account pulito per chi viene dopo.
        s.Attendi(() => false, 4);
        s.Admin("clearinv");

        if (ok) Console.WriteLine("  OK: le armature si creano al banco, si indossano e si tolgono, danno i bonus del loro grado");
        return ok;
    }

    // ---- armatura vista dagli altri (A14r3b) ------------------------------------
    //
    // Quello che uno indossa lo vedono tutti: nello stato del giocatore che va
    // agli altri (EntityState.Extra3) ci sono tipo e grado di ogni slot
    // (PlayerArmorLook in shared). A indossa e toglie; B, nemico accanto a lui,
    // deve leggere ogni volta il numero giusto, e A lo stesso nel proprio stato.
    public static bool ArmaturaVistaDagliAltri(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- armatura vista dagli altri: tipo e grado di ogni pezzo arrivano a chi guarda");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);

        const float PX = -146f, PZ = 262f;   // vicino al punto delle prove delle armi, ma non sopra
        a.Admin("setfaction 1");
        b.Admin("setfaction 2");
        a.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        b.Admin($"tp {(PX + 3f).ToString(Inv)} {PZ.ToString(Inv)}");
        if (!Aspetta(() => Dist(a.X, a.Z, PX, PZ) < 1f && Dist(b.X, b.Z, PX + 3f, PZ) < 1f, 8))
        { Console.WriteLine("  FALLITA: le sonde non sono arrivate al punto"); return false; }

        // Da zero: A senza niente addosso.
        foreach (var slot in new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs })
        { a.Togli(slot); Aspetta(() => a.Esito(113) != null, 3); }
        a.Admin("clearinv");
        Pausa(0.5);

        int? Visto(Sonda chi) => chi.Visto(a.Id) is EntityState e ? e.Extra3 : null;
        static string Leggi(int? look) => look is not int l ? "non visto" : l == 0 ? "niente" :
            string.Join(" ", new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs }
                .Select(s => $"{s}={PlayerArmorLook.KindOf(l, s)}:{PlayerArmorLook.GradeOf(l, s)}"));
        void Controlla(string quando, int atteso)
        {
            bool giusto = Aspetta(() => Visto(b) == atteso && Visto(a) == atteso, 5);
            Console.WriteLine($"  {quando}: B vede [{Leggi(Visto(b))}], A si vede [{Leggi(Visto(a))}]");
            if (!giusto) Male($"{quando}: atteso [{Leggi(atteso)}]");
        }
        Controlla("senza armatura", 0);

        ulong Dai(string riga)
        {
            Pausa(0.15);
            var r = a.ChiediAdmin(riga, "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            if (id == 0 || !Aspetta(() => { lock (a.Zaino) return a.Istanze.ContainsKey(id); }, 5))
            { Male($"'{riga}' non ha dato il pezzo ({r ?? "nessuna risposta"})"); return 0; }
            return id;
        }
        bool Equip(ulong id, EquipSlot? togli = null)
        {
            Pausa(0.15);
            if (togli is EquipSlot sl) a.Togli(sl); else a.Indossa(id);
            CommandResultMsg e = null;
            Aspetta(() => (e = a.Esito(113)) != null, 5);
            return e != null && e.Success;
        }

        ulong helm    = Dai("dai IronHelm raro");
        ulong jacket  = Dai("dai LeatherJacket comune");
        ulong greaves = Dai("dai BoneGreaves epico");
        if (!ok) return false;

        int testa = PlayerArmorLook.Pack(EquipSlot.Head, ArmorKind.Iron,    (byte)Grade.Rare);
        int busto = PlayerArmorLook.Pack(EquipSlot.Body, ArmorKind.Leather, (byte)Grade.Common);
        int gambe = PlayerArmorLook.Pack(EquipSlot.Legs, ArmorKind.Bone,    (byte)Grade.Epic);

        if (!Equip(helm)) Male("indossare l'elmo e' stato rifiutato");
        Controlla("con l'elmo di ferro raro", testa);
        if (!Equip(jacket) || !Equip(greaves)) Male("indossare giacca e gambali e' stato rifiutato");
        Controlla("con elmo, giacca e gambali", testa | busto | gambe);
        if (!Equip(0, EquipSlot.Head)) Male("togliere l'elmo e' stato rifiutato");
        Controlla("tolto l'elmo", busto | gambe);
        if (!Equip(0, EquipSlot.Body) || !Equip(0, EquipSlot.Legs)) Male("togliere giacca e gambali e' stato rifiutato");
        Controlla("tolto tutto", 0);

        // Si lascia l'account pulito per chi viene dopo.
        a.Admin("clearinv");
        Pausa(0.3);

        if (ok) Console.WriteLine("  OK: chi guarda vede tipo e grado di ogni pezzo indossato, e il cambio quando si toglie");
        return ok;
    }

    // ---- il corpo scelto dal giocatore (G15c) -----------------------------------
    //
    // Uomo o donna lo sceglie il giocatore al primo accesso, una volta sola. A
    // e' una sonda nuova, mai entrata in questo mondo (azzerato a ogni giro):
    // all'ingresso il suo stato porta BodyUnchosen, che B non vede. "Nessuno"
    // non e' una scelta; dopo "donna" A si vede donna e B la vede donna, e un
    // secondo cambio e' rifiutato. Uscire e rientrare non lo cambia. Il
    // riavvio lo prova la persistenza, con sonda0003.

    /// I bit del corpo nello stato di un giocatore, come li vede chi guarda.
    static string CorpoVisto(Sonda chi, ulong id)
    {
        if (chi.Visto(id) is not EntityState e) return "non visto";
        var bit = new List<string>();
        if ((e.Flags & PlayerFlags.Female) != 0) bit.Add("donna");
        if ((e.Flags & PlayerFlags.BodyUnchosen) != 0) bit.Add("da scegliere");
        return bit.Count == 0 ? "uomo" : string.Join("+", bit);
    }

    public static bool CorpoScelto(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- corpo scelto: uomo o donna una volta sola, visto da tutti, ricordato");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        const uint IdComando = 251;

        ulong idA;
        using (var a = new Sonda(tokenA, host, port))
        using (var b = new Sonda(tokenB, host, port))
        {
            if (!a.AttendiPronta() || !b.AttendiPronta())
            { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }
            idA = a.Id;

            bool Aspetta(Func<bool> cosa, double secondi) =>
                a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);

            b.Admin($"tp {(a.X + 2f).ToString(Inv)} {a.Z.ToString(Inv)}");
            if (!Aspetta(() => b.Visto(a.Id) != null && a.Visto(a.Id) != null, 8))
            { Console.WriteLine("  FALLITA: B non vede A"); return false; }

            void Controlla(string quando, string perA, string perB)
            {
                bool giusto = Aspetta(() => CorpoVisto(a, a.Id) == perA && CorpoVisto(b, a.Id) == perB, 5);
                Console.WriteLine($"  {quando}: A si vede [{CorpoVisto(a, a.Id)}], B lo vede [{CorpoVisto(b, a.Id)}]");
                if (!giusto) Male($"{quando}: attesi A [{perA}] e B [{perB}]");
            }
            CommandResultMsg Scegli(BodyKind corpo)
            {
                a.Comando(IdComando, CommandType.ChooseBody,
                    MessagePack.MessagePackSerializer.Serialize(new ChooseBodyCommand { Body = corpo }));
                CommandResultMsg e = null;
                Aspetta(() => (e = a.Esito(IdComando)) != null, 5);
                return e;
            }

            Controlla("al primo ingresso", "da scegliere", "uomo");

            var r = Scegli(BodyKind.Unchosen);
            if (r == null || r.Success) Male($"'nessuno' non e' una scelta, eppure ({(r == null ? "nessuna risposta" : "accettato")})");
            r = Scegli(BodyKind.Female);
            if (r == null || !r.Success) Male($"scegliere donna e' stato rifiutato ({r?.ErrorCode.ToString() ?? "nessuna risposta"})");
            Controlla("scelto donna", "donna", "donna");

            r = Scegli(BodyKind.Male);
            if (r == null || r.Success || r.ErrorCode != ErrorCode.NotAllowed)
                Male($"un secondo cambio doveva essere rifiutato ({(r == null ? "nessuna risposta" : r.Success ? "accettato" : r.ErrorCode.ToString())})");
            Controlla("chiesto uomo dopo", "donna", "donna");
        }

        // Il giocatore viene messo da parte all'uscita: si lascia il tempo.
        Thread.Sleep(2500);
        using (var a = new Sonda(tokenA, host, port))
        {
            if (!a.AttendiPronta()) { Console.WriteLine("  FALLITA: A non e' rientrata"); return false; }
            bool giusto = a.Attendi(() => CorpoVisto(a, a.Id) == "donna", 5);
            Console.WriteLine($"  al rientro: A si vede [{CorpoVisto(a, a.Id)}]");
            if (!giusto) Male("al rientro la scelta non c'e' piu'");
        }

        if (ok) Console.WriteLine("  OK: il corpo si sceglie una volta, lo vedono tutti e resta");
        return ok;
    }

    // ---- stati visti dagli altri (A14r4d) ---------------------------------------
    //
    // Chi guarda deve vedere se un giocatore e stordito, rallentato, immobile,
    // ha una barriera, dorme o e in prigione: sei bit nei Flags del suo stato
    // (PlayerFlags in shared). A (fazione 1) subisce gli stati col comando
    // "effetto"; B, nemico accanto a lui, e A stesso devono leggere ogni volta
    // i bit giusti e solo quelli, e vederli sparire quando lo stato finisce:
    // da solo, con "azzera", o per un pugno di B (barriera consumata, sveglia).
    public static bool StatiVistiDagliAltri(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- stati visti dagli altri: stordito, rallentato, immobile, barriera, sonno, prigione");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);

        const float PX = -178f, PZ = 262f;   // lontano dalle altre prove delle armi
        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b })
        {
            s.Admin("clearinv");
            s.Admin("effetto azzera");
            s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        }
        a.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        b.Admin($"tp {(PX + 1f).ToString(Inv)} {PZ.ToString(Inv)}");
        if (!Aspetta(() => Dist(a.X, a.Z, PX, PZ) < 0.5f && Dist(b.X, b.Z, PX + 1f, PZ) < 0.5f, 8))
        { Console.WriteLine("  FALLITA: le sonde non sono arrivate al punto"); return false; }

        const uint Tutti = PlayerFlags.Stunned | PlayerFlags.Slowed | PlayerFlags.Rooted |
                           PlayerFlags.Barrier | PlayerFlags.Asleep | PlayerFlags.Imprisoned;
        static string Leggi(uint? f) => f is not uint v ? "non visto" : v == 0 ? "niente" : string.Join("+", new[]
            {
                (PlayerFlags.Stunned, "stordito"), (PlayerFlags.Slowed, "rallentato"), (PlayerFlags.Rooted, "immobile"),
                (PlayerFlags.Barrier, "barriera"), (PlayerFlags.Asleep, "sonno"), (PlayerFlags.Imprisoned, "prigione"),
            }.Where(x => (v & x.Item1) != 0).Select(x => x.Item2));
        uint? Visti(Sonda chi) => chi.Visto(a.Id) is EntityState e ? e.Flags & Tutti : null;
        void Controlla(string quando, uint atteso, double entro = 3)
        {
            bool giusto = Aspetta(() => Visti(b) == atteso && Visti(a) == atteso, entro);
            Console.WriteLine($"  {quando}: B vede [{Leggi(Visti(b))}], A si vede [{Leggi(Visti(a))}]");
            if (!giusto) Male($"{quando}: atteso [{Leggi(atteso)}]");
        }
        void Effetto(string riga)
        {
            Pausa(0.15);
            var r = a.ChiediAdmin("effetto " + riga, "effetto: ");
            if (r == null || r.Contains("errore")) Male($"'effetto {riga}' non e' riuscito ({r ?? "nessuna risposta"})");
        }
        // Un pugno solo o due: basta a consumare 1 punto di barriera o a svegliare.
        void Pugno() { b.Colpisci(0.4); Pausa(0.3); }
        float VitaA() => b.Stato(a.Id).Vita;

        Controlla("all'inizio", 0);

        // Stordito, e finisce da solo.
        Effetto("stordisci 2");
        Controlla("stordito per 2 s", PlayerFlags.Stunned, 1.5);
        Controlla("passati i 2 s", 0, 4);

        // Immobile e rallentato insieme; "azzera" li toglie.
        Effetto("immobile 30");
        Effetto("rallenta 40 30");
        Controlla("immobile e rallentato", PlayerFlags.Rooted | PlayerFlags.Slowed);
        Effetto("azzera");
        Controlla("dopo azzera", 0);

        // La barriera grossa regge il pugno, quella da 1 punto si rompe.
        Effetto("barriera 500 30");
        Controlla("con una barriera da 500", PlayerFlags.Barrier);
        Pugno();
        Controlla("barriera da 500 dopo un pugno", PlayerFlags.Barrier);
        Effetto("azzera");
        Effetto("barriera 1 30");
        Controlla("con una barriera da 1", PlayerFlags.Barrier);
        Pugno();
        Controlla("barriera da 1 dopo un pugno", 0);

        // Chi dorme e anche stordito; il colpo lo sveglia e toglie i due bit.
        Effetto("sonno 30");
        Controlla("addormentato", PlayerFlags.Asleep | PlayerFlags.Stunned);
        Pugno();
        Controlla("svegliato da un pugno", 0);

        // In prigione: il pugno non toglie niente e il bit resta fino alla fine.
        Effetto("prigione 4");
        Controlla("in prigione per 4 s", PlayerFlags.Imprisoned | PlayerFlags.Stunned, 1.5);
        float prima = VitaA();
        Pugno();
        float dopo = VitaA();
        Console.WriteLine($"  pugno a chi e in prigione: vita {prima} -> {dopo}");
        if (dopo < prima) Male("chi e in prigione ha preso danno");
        if (Visti(b) != (PlayerFlags.Imprisoned | PlayerFlags.Stunned)) Male("il pugno non doveva togliere la prigione");
        Controlla("finita la prigione", 0, 6);

        // Si lascia tutto pulito per chi viene dopo.
        a.Admin("effetto azzera");
        Pausa(0.3);

        if (ok) Console.WriteLine("  OK: chi guarda vede i sei stati quando ci sono e li vede sparire quando finiscono");
        return ok;
    }

    // ---- abilita viste partire (A14r4a) -----------------------------------------
    //
    // Per gli effetti visivi il client deve sapere quando un giocatore usa
    // un'abilita: il messaggio AbilityCast. A (fazione 1, spada) usa le
    // abilita; B, nemico a 3 m, deve vederle partire; C, alleato, prima sta
    // lontano (non deve ricevere niente) e poi accanto. Un uso rifiutato non
    // manda niente. Da invisibile, A non si tradisce col nemico B, ma l'alleato
    // C lo vede ancora. Dopo l'Affondo la posizione nel messaggio e quella
    // d'arrivo.
    public static bool AbilitaVistePartire(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- abilita viste partire: chi vede chi la usa lo sa, solo se parte davvero");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        CommandResultMsg Usa(AbilityId id, float yaw)
        {
            Pausa(0.15);
            a.Comando(114, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(114)) != null, 5);
            return r;
        }
        static string Esito(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        List<AbilityCastMsg> Di(Sonda s) { lock (s.Lanci) return s.Lanci.ToList(); }
        void Svuota() { foreach (var s in new[] { a, b, c }) lock (s.Lanci) s.Lanci.Clear(); }
        string Leggi(Sonda s) => string.Join(" ", Di(s).Select(l =>
            $"{l.Ability}(di {(l.CasterId == a.Id ? "A" : l.CasterId.ToString())}, liv {l.Level}, " +
            $"{l.X.ToString("F1", Inv)};{l.Z.ToString("F1", Inv)}, yaw {l.Yaw.ToString("F0", Inv)})")) is var t && t.Length > 0 ? t : "niente";

        // Lontano dalle altre prove delle armi.
        const float PX = -160f, PZ = 240f, LontanoX = -400f;
        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 1");
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("effetto azzera"); }
        a.Admin("abilita azzera");
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 3f, PZ); Tp(c, LontanoX, PZ);
        a.Admin("give StoneSword 1");
        Aspetta(() => a.Quanti(ItemType.StoneSword) >= 1 || a.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
        a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        a.Posizione(0);
        Pausa(0.5);
        Svuota();

        // 1. Parata verso B: la vedono A e B, non C che sta a 240 m.
        var r1 = Usa(AbilityId.SwordParry, 90f);
        Console.WriteLine($"  Parata: {Esito(r1)}");
        if (r1 == null || !r1.Success) { Male("la Parata e' stata rifiutata"); return false; }
        bool giusto(AbilityCastMsg l, AbilityId id, float x, float z, float yaw) =>
            l.CasterId == a.Id && l.Ability == id && l.Level == 1 && Dist(l.X, l.Z, x, z) < 1f && MathF.Abs(l.Yaw - yaw) < 0.5f;
        bool arrivati = Aspetta(() => Di(a).Count >= 1 && Di(b).Count >= 1, 3);
        Pausa(0.8);
        Console.WriteLine($"  A vede [{Leggi(a)}]; B vede [{Leggi(b)}]; C lontano vede [{Leggi(c)}]");
        if (!arrivati) Male("la Parata non e' arrivata ad A e a B");
        if (Di(a).Count != 1 || !giusto(Di(a)[0], AbilityId.SwordParry, PX, PZ, 90f)) Male("ad A doveva arrivare una Parata sola, sua, livello 1, da dov'e' e verso 90 gradi");
        if (Di(b).Count != 1 || !giusto(Di(b)[0], AbilityId.SwordParry, PX, PZ, 90f)) Male("a B doveva arrivare la stessa Parata");
        if (Di(c).Count != 0) Male("a C, lontano 240 m, non doveva arrivare niente");

        // 2. Usi rifiutati: niente a nessuno.
        Svuota();
        var r2 = Usa(AbilityId.SwordWideCut, 90f);
        var r3 = Usa(AbilityId.SwordParry, 90f);
        Console.WriteLine($"  Taglio largo fuori dagli slot: {Esito(r2)}; Parata di nuovo: {Esito(r3)}");
        if (r2 == null || r2.Success || r3 == null || r3.Success) Male("i due usi dovevano essere rifiutati");
        Pausa(1.0);
        Console.WriteLine($"  dopo i rifiuti: A [{Leggi(a)}], B [{Leggi(b)}]");
        if (Di(a).Count + Di(b).Count + Di(c).Count != 0) Male("un uso rifiutato ha mandato il messaggio");

        // 3. Da invisibile: A fa l'Affondo lontano da B (4 m verso ovest, non
        //    colpisce nessuno e resta invisibile). C, alleato, ora accanto.
        Tp(c, PX, PZ + 3f);
        a.Admin("effetto invisibile 10");
        bool nascosto = Aspetta(() => !b.Vede(a.Id) && c.Vede(a.Id), 4);
        Console.WriteLine($"  A invisibile: B lo vede={b.Vede(a.Id)}, C lo vede={c.Vede(a.Id)}");
        if (!nascosto) Male("A invisibile doveva sparire per B e restare per C");
        Svuota();
        var r4 = Usa(AbilityId.SwordLunge, 270f);
        Console.WriteLine($"  Affondo da invisibile: {Esito(r4)}");
        if (r4 == null || !r4.Success) Male("l'Affondo e' stato rifiutato");
        Aspetta(() => Di(a).Count >= 1 && Di(c).Count >= 1, 3);
        Pausa(0.8);
        Console.WriteLine($"  A vede [{Leggi(a)}]; B nemico vede [{Leggi(b)}]; C alleato vede [{Leggi(c)}]; A ora a {a.X.ToString("F1", Inv)};{a.Z.ToString("F1", Inv)}");
        if (Di(a).Count != 1 || !giusto(Di(a)[0], AbilityId.SwordLunge, PX - 4f, PZ, 270f)) Male("ad A doveva arrivare il suo Affondo, con la posizione d'arrivo (4 m a ovest)");
        if (Di(c).Count != 1 || !giusto(Di(c)[0], AbilityId.SwordLunge, PX - 4f, PZ, 270f)) Male("a C, alleato, doveva arrivare lo stesso Affondo");
        if (Di(b).Count != 0) Male("a B, nemico, l'abilita di un invisibile non doveva arrivare");

        // Si lascia tutto pulito per chi viene dopo.
        foreach (var s in new[] { a, b, c }) s.Admin("effetto azzera");
        a.Admin("abilita azzera");
        a.Admin("clearinv");
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.3);

        if (ok) Console.WriteLine("  OK: l'abilita arriva a chi la vede partire, non ai lontani, non se rifiutata, e un invisibile non si tradisce");
        return ok;
    }

    // ---- statistiche in partita (A14e2) ----------------------------------------------
    //
    // Le statistiche dell'armatura (e dei rituali) ora cambiano la partita:
    // vita massima, danno, velocita d'attacco, rigenerazione in combattimento.
    // Si misurano sui fatti, con due sonde di fazioni diverse: la vita vista
    // nell'istantanea, i colpi che una da all'altra. Il comando "statistiche"
    // dice i numeri che il server usa, per confrontarli.
    //
    // Numeri attesi (decisioni/abilita.md sezione 4, grado Epico x3): tre
    // pezzi di ferro, vita +42% e rigenerazione 9 millesimi al secondo; tre
    // d'osso, danno +21%; tre di cuoio, velocita d'attacco +21%.
    public static bool StatisticheInPartita(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- statistiche in partita: l'armatura cambia vita, danno, colpi, rigenerazione e passo");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }
        if (!a.Attendi(() => a.Statistiche != null && a.Indossati != null, 10))
        { Console.WriteLine("  FALLITA: all'ingresso non sono arrivate statistiche e armatura"); return false; }

        Dictionary<string, string> Stat()
        {
            a.Attendi(() => false, 0.15);
            var r = a.ChiediAdmin("statistiche", "statistiche: ");
            var d = new Dictionary<string, string>();
            if (r == null) return d;
            foreach (var p in r.Split(' ')) { int i = p.IndexOf('='); if (i > 0) d[p[..i]] = p[(i + 1)..]; }
            d["riga"] = r;
            return d;
        }
        int VitaMax(Dictionary<string, string> d) => d.TryGetValue("vita", out var v) && int.TryParse(v.Split('/').Last(), out int n) ? n : -1;
        double Molt(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) && double.TryParse(v.TrimStart('x'), System.Globalization.NumberStyles.Float, Inv, out double x) ? x : -1;
        int Pausa(Dictionary<string, string> d) => d.TryGetValue("pausa", out var v) && int.TryParse(v.Split("->").Last(), out int n) ? n : -1;
        float VitaB() => a.Stato(b.Id).Vita;
        float VitaA() => a.Stato(a.Id).Vita;
        // Dopo "sethp" su B si aspetta che A veda B a vita piena, ascoltando
        // tutte e due: aspettando solo su B, A non legge la rete e la vita di B
        // che vede resta quella vecchia (giro 1: un colpo da 27 misurato 5).
        void Piena()
        {
            a.Attendi(() => { b.Attendi(() => true, 0.01); return VitaB() >= 100f; }, 3);
            a.Attendi(() => { b.Attendi(() => true, 0.01); return false; }, 0.3);
        }

        ulong Dai(string riga)
        {
            a.Attendi(() => false, 0.15);
            var r = a.ChiediAdmin(riga, "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            bool arrivato = id != 0 && a.Attendi(() => { lock (a.Zaino) return a.Istanze.ContainsKey(id); }, 5);
            if (!arrivato) Male($"'{riga}' non ha dato il pezzo ({r ?? "nessuna risposta"})");
            return id;
        }
        bool Equip(ulong id, EquipSlot? togli = null)
        {
            a.Attendi(() => false, 0.15);
            if (togli is EquipSlot sl) a.Togli(sl); else a.Indossa(id);
            CommandResultMsg e = null;
            a.Attendi(() => (e = a.Esito(113)) != null, 5);
            return e != null && e.Success;
        }
        void SvestiA()
        {
            foreach (var slot in new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs })
                if (a.Indossati.Worn[(int)slot].Type != ItemType.None) Equip(0, slot);
        }

        // Le due sonde una accanto all'altra, lontane da tutto, in fazioni diverse.
        const float PX = -150f, PZ = 250f;
        a.Admin("setfaction 1");
        b.Admin("setfaction 2");
        SvestiA();
        a.Admin("clearinv");
        b.Admin("clearinv");
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        a.Posizione(0);
        a.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        b.Admin($"tp {(PX + 1f).ToString(Inv)} {PZ.ToString(Inv)}");
        if (!a.Attendi(() => Dist(a.X, a.Z, PX, PZ) < 2f, 8) || !b.Attendi(() => Dist(b.X, b.Z, PX + 1f, PZ) < 2f, 8))
        { Console.WriteLine("  FALLITA: le sonde non sono arrivate al punto della prova"); return false; }
        a.Cammina(0f, 0f, 0.1);
        b.Cammina(0f, 0f, 0.1);

        var s0 = Stat();
        int vita0 = VitaMax(s0);
        double danno0 = Molt(s0, "danno"), attacco0 = Molt(s0, "attacco");
        Console.WriteLine($"  di partenza: {(s0.TryGetValue("riga", out var r0) ? r0 : "(nessuna risposta)")}");
        if (vita0 <= 0 || danno0 <= 0 || attacco0 <= 0) { Console.WriteLine("  FALLITA: il comando 'statistiche' non risponde"); return false; }

        // 1. vita massima: col ferro Epico addosso si sale oltre la vita di
        //    prima, e l'istantanea lo vede.
        ulong elmo = Dai("dai IronHelm epico"), corazza = Dai("dai IronCuirass epico"), gambali = Dai("dai IronGreaves epico");
        if (!ok) return false;
        if (!Equip(elmo) || !Equip(corazza) || !Equip(gambali)) Male("indossare il ferro e' stato rifiutato");
        var sF = Stat();
        int vitaF = VitaMax(sF);
        Console.WriteLine($"  col ferro epico: {(sF.TryGetValue("riga", out var rF) ? rF : "?")}");
        if (sF.GetValueOrDefault("rigenerazione") != "9") Male("col ferro epico la rigenerazione deve essere 9 millesimi al secondo");
        if (vitaF <= vita0) Male($"col ferro la vita massima non e' salita ({vita0} -> {vitaF})");
        a.Admin("sethp 1000");
        bool piena = a.Attendi(() => VitaA() == vitaF, 4);
        Console.WriteLine($"  'sethp 1000' col ferro: vita vista {VitaA()}, massima {vitaF}");
        if (!piena) Male($"la vita non arriva alla massima nuova ({vitaF})");

        // 2. rigenerazione in combattimento: senza mangiare, circa 1,3 punti
        //    al secondo su 142. In cinque secondi almeno quattro punti.
        //    Le sonde nascono con la rigenerazione ferma (P4): prima si guarda
        //    che ferma lo sia davvero, poi la si accende per la misura e la si
        //    spegne di nuovo, per le parti dopo che leggono la vita esatta.
        if (a.ChiediAdmin("rigenerazione", "rigenerazione: ") != "no") Male("la sonda non nasce con la rigenerazione ferma");
        a.Admin("sethp 50");
        a.Attendi(() => VitaA() == 50f, 3);
        float ferma0 = VitaA();
        a.Attendi(() => false, 3.2);
        float ferma1 = VitaA();
        Console.WriteLine($"  rigenerazione ferma: vita {ferma0} -> {ferma1} in 3 secondi col ferro");
        if (ferma1 != ferma0) Male("con la rigenerazione ferma la vita e' salita lo stesso");
        if (a.ChiediAdmin("rigenerazione si", "rigenerazione: ") != "si") Male("'rigenerazione si' non accende la rigenerazione");
        float da = VitaA();
        a.Attendi(() => false, 5.2);
        float poi = VitaA();
        if (a.ChiediAdmin("rigenerazione no", "rigenerazione: ") != "no") Male("'rigenerazione no' non ferma la rigenerazione");
        Console.WriteLine($"  rigenerazione: vita {da} -> {poi} in 5 secondi (attesi circa {vitaF * 9 / 1000.0 * 5:F1} punti)");
        if (poi - da < 4f || poi - da > 9f) Male("la rigenerazione del ferro non ha reso quello che deve");

        // 3. togliendo la corazza la vita massima scende, e la vita con lei.
        a.Admin("sethp 1000");
        a.Attendi(() => VitaA() == vitaF, 3);
        if (!Equip(0, EquipSlot.Body)) Male("togliere la corazza e' stato rifiutato");
        var sT = Stat();
        int vitaT = VitaMax(sT);
        bool scesa = a.Attendi(() => VitaA() == vitaT, 3);
        Console.WriteLine($"  tolta la corazza: vita massima {vitaF} -> {vitaT}, vita vista {VitaA()}");
        if (vitaT >= vitaF || !scesa) Male("tolta la corazza la vita non e' scesa alla massima nuova");
        SvestiA();

        // 4. danno: un colpo di spada di pietra (22, senza scudo) prima e dopo
        //    l'osso Epico. La differenza e quella del moltiplicatore.
        a.Admin("give StoneSword 1");
        a.Attendi(() => a.Quanti(ItemType.StoneSword) >= 1, 5);
        a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        a.Posizione(0);
        a.Attendi(() => false, 0.4);
        float UnColpo()
        {
            b.Admin("sethp 1000");
            Piena();
            float prima = VitaB();
            a.Colpisci(0.2);
            a.Attendi(() => VitaB() < prima, 2);
            a.Attendi(() => false, 0.4);
            return prima - VitaB();
        }
        float colpo0 = UnColpo();
        ulong cOsso = Dai("dai BoneHood epico"), kOsso = Dai("dai BoneCuirass epico"), gOsso = Dai("dai BoneGreaves epico");
        if (!Equip(cOsso) || !Equip(kOsso) || !Equip(gOsso)) Male("indossare l'osso e' stato rifiutato");
        var sO = Stat();
        double dannoO = Molt(sO, "danno");
        float colpoO = UnColpo();
        int attesa = (int)Math.Round(22 * dannoO, MidpointRounding.AwayFromZero) - (int)Math.Round(22 * danno0, MidpointRounding.AwayFromZero);
        Console.WriteLine($"  danno: x{danno0:F2} -> x{dannoO:F2}, colpo di spada {colpo0} -> {colpoO} (differenza attesa {attesa})");
        if (Math.Abs(dannoO - danno0 - 0.21) > 0.011) Male("con tre pezzi d'osso epici il danno deve salire del 21%");
        if (colpo0 <= 0f || colpoO - colpo0 != attesa) Male("il colpo di spada non e' cresciuto come il moltiplicatore del danno");
        SvestiA();

        // 5. velocita d'attacco: a mani nude (pausa 20 tick) per sei secondi,
        //    prima e col cuoio Epico (+21%, pausa 17). Si contano i colpi dalla
        //    vita persa da B, colpo per colpo dello stesso valore.
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        a.Posizione(0);
        a.Attendi(() => false, 0.4);
        int Colpi(double secondi)
        {
            b.Admin("sethp 1000");
            Piena();
            float prima = VitaB();
            a.Colpisci(0.2);   // un colpo solo, per sapere quanto vale
            a.Attendi(() => VitaB() < prima, 2);
            a.Attendi(() => false, 0.8);
            float uno = prima - VitaB();
            b.Admin("sethp 1000");
            Piena();
            prima = VitaB();
            a.Colpisci(secondi);
            a.Attendi(() => false, 0.5);
            float persa = prima - VitaB();
            return uno > 0f ? (int)Math.Round(persa / uno) : -1;
        }
        var sN = Stat();
        int colpiN = Colpi(6.0);
        ulong cCuoio = Dai("dai LeatherHood epico"), kCuoio = Dai("dai LeatherJacket epico"), gCuoio = Dai("dai LeatherBoots epico");
        if (!Equip(cCuoio) || !Equip(kCuoio) || !Equip(gCuoio)) Male("indossare il cuoio e' stato rifiutato");
        var sC = Stat();
        int colpiC = Colpi(6.0);
        Console.WriteLine($"  velocita d'attacco: x{Molt(sN, "attacco"):F2} pausa {Pausa(sN)} -> x{Molt(sC, "attacco"):F2} pausa {Pausa(sC)}; " +
                          $"colpi in 6 secondi {colpiN} -> {colpiC}");
        if (Math.Abs(Molt(sC, "attacco") - Molt(sN, "attacco") - 0.21) > 0.011) Male("con tre pezzi di cuoio epici la velocita d'attacco deve salire del 21%");
        if (Pausa(sC) >= Pausa(sN)) Male("col cuoio la pausa fra due colpi non si e' accorciata");
        if (colpiN <= 0 || colpiC <= colpiN) Male("col cuoio non si danno piu' colpi nello stesso tempo");

        // 6. velocita di movimento (A14e3): quattro secondi di cammino verso
        //    nord, misurati sulle istantanee, e ritorno al punto di partenza.
        //    Col cuoio Epico addosso +21%, senza niente il passo di base, col
        //    ferro Epico -6% (il malus del ferro non sale col grado). Il tempo
        //    del cammino lo decide la sonda, quindi le distanze ballano di un
        //    tick o due: si confrontano i rapporti con un margine.
        //    Si cammina sullo spawn della fazione 1, terra di sicuro: il punto
        //    della prova e' in mare (giro 1: 4 metri a nuoto invece di 20).
        double Passo(Dictionary<string, string> d) => Molt(d, "passo");
        const float CX = -400f, CZ = -400f;
        float Cammino()
        {
            a.Admin($"tp {CX.ToString(Inv)} {CZ.ToString(Inv)}");
            a.Attendi(() => Dist(a.X, a.Z, CX, CZ) < 2f, 5);
            a.Attendi(() => false, 0.3);
            float x0 = a.X, z0 = a.Z;
            a.Cammina(0f, 1f, 4.0);
            a.Attendi(() => false, 0.4);
            return Dist(a.X, a.Z, x0, z0);
        }
        var sMC = Stat();
        float mCuoio = Cammino();
        SvestiA();
        var sMN = Stat();
        float mNudo = Cammino();
        if (!Equip(elmo) || !Equip(corazza) || !Equip(gambali)) Male("indossare di nuovo il ferro e' stato rifiutato");
        var sMF = Stat();
        float mFerro = Cammino();
        double rCuoio = mNudo > 0f ? mCuoio / mNudo : 0, rFerro = mNudo > 0f ? mFerro / mNudo : 0;
        Console.WriteLine($"  movimento: nudo x{Molt(sMN, "movimento"):F2} passo {Passo(sMN):F2} -> {mNudo:F1} m; " +
                          $"cuoio x{Molt(sMC, "movimento"):F2} -> {mCuoio:F1} m (x{rCuoio:F2}); " +
                          $"ferro x{Molt(sMF, "movimento"):F2} -> {mFerro:F1} m (x{rFerro:F2}) in 4 secondi");
        if (Math.Abs(Molt(sMC, "movimento") - Molt(sMN, "movimento") - 0.21) > 0.011) Male("con tre pezzi di cuoio epici il movimento deve salire del 21%");
        if (Math.Abs(Molt(sMF, "movimento") - Molt(sMN, "movimento") + 0.06) > 0.011) Male("con tre pezzi di ferro il movimento deve scendere del 6%");
        if (mNudo < 15f || mNudo > 25f) Male($"in 4 secondi a passo pieno si fanno circa 20 metri, non {mNudo:F1}");
        if (rCuoio < 1.12 || rCuoio > 1.30) Male("col cuoio epico non si cammina il 21% piu' lontano");
        if (rFerro < 0.86 || rFerro > 0.99) Male("col ferro non si cammina un po' meno lontano");
        a.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        a.Attendi(() => Dist(a.X, a.Z, PX, PZ) < 2f, 5);

        // Si lascia tutto pulito.
        SvestiA();
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        a.Admin("clearinv");
        a.Admin("sethp 1000");
        b.Admin("sethp 1000");
        a.Attendi(() => false, 0.5);

        if (ok) Console.WriteLine("  OK: vita massima, rigenerazione, danno, velocita d'attacco e passo dell'armatura contano in partita");
        return ok;
    }

    // ---- usura che rende meno (A14f) ---------------------------------------------------
    //
    // Sopra la meta dell'usura un oggetto rende pieno; sotto, danno dell'arma e
    // bonus dell'armatura calano in linea retta fino al 70% vicino a zero
    // (decisioni/abilita.md sezione 5). Il comando "usura N" porta armi e
    // armatura di chi lo chiede a N% della loro usura massima. I colpi
    // ricevuti consumano un uso di ogni pezzo indossato.
    //
    // Numeri attesi con la spada di pietra senza scudo (22) e la sua usura 55:
    // al 60% (33) colpo pieno 22; al 25% (13) resa 0,84 e colpo 19; a 1 resa
    // 0,71 e colpo 16. Tre pezzi d'osso Epici al 25%: danno +21% -> +18%.
    static double ResaAttesa(int dur, int max)
    {
        double f = Math.Clamp((double)dur / max, 0, 1);
        return f >= 0.5 ? 1.0 : 0.7 + 0.3 * (f / 0.5);
    }

    public static bool UsuraCheRendeMeno(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- usura che rende meno: sotto la meta l'arma colpisce meno e l'armatura da meno");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }
        if (!a.Attendi(() => a.Indossati != null, 10) || !b.Attendi(() => b.Indossati != null, 10))
        { Console.WriteLine("  FALLITA: all'ingresso non e' arrivata l'armatura"); return false; }

        Dictionary<string, string> Righe(Sonda s, string comando, string testa)
        {
            s.Attendi(() => false, 0.15);
            var r = s.ChiediAdmin(comando, testa);
            var d = new Dictionary<string, string>();
            if (r == null) return d;
            foreach (var p in r.Split(' ')) { int i = p.IndexOf('='); if (i > 0) d[p[..i]] = p[(i + 1)..]; }
            d["riga"] = r;
            return d;
        }
        // "StoneSword=13/55:x0.84" -> (13, 55)
        (int Dur, int Max) Usura(Dictionary<string, string> d, string tipo)
        {
            if (!d.TryGetValue(tipo, out var v)) return (-1, -1);
            var parti = v.Split(':')[0].Split('/');
            return parti.Length == 2 && int.TryParse(parti[0], out int u) && int.TryParse(parti[1], out int m) ? (u, m) : (-1, -1);
        }
        double Molt(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) && double.TryParse(v.TrimStart('x'), System.Globalization.NumberStyles.Float, Inv, out double x) ? x : -1;
        float VitaB() => a.Stato(b.Id).Vita;
        void Piena()
        {
            a.Attendi(() => { b.Attendi(() => true, 0.01); return VitaB() >= 100f; }, 3);
            a.Attendi(() => { b.Attendi(() => true, 0.01); return false; }, 0.3);
        }
        float UnColpo()
        {
            b.Admin("sethp 1000");
            Piena();
            float prima = VitaB();
            a.Colpisci(0.2);
            a.Attendi(() => { b.Attendi(() => true, 0.01); return VitaB() < prima; }, 2);
            a.Attendi(() => { b.Attendi(() => true, 0.01); return false; }, 0.4);
            return prima - VitaB();
        }
        ulong Dai(Sonda s, string riga)
        {
            s.Attendi(() => false, 0.15);
            var r = s.ChiediAdmin(riga, "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            bool arrivato = id != 0 && s.Attendi(() => { lock (s.Zaino) return s.Istanze.ContainsKey(id); }, 5);
            if (!arrivato) Male($"'{riga}' non ha dato il pezzo ({r ?? "nessuna risposta"})");
            return id;
        }
        bool Equip(Sonda s, ulong id, EquipSlot? togli = null)
        {
            s.Attendi(() => false, 0.15);
            if (togli is EquipSlot sl) s.Togli(sl); else s.Indossa(id);
            CommandResultMsg e = null;
            s.Attendi(() => (e = s.Esito(113)) != null, 5);
            return e != null && e.Success;
        }
        void Svesti(Sonda s)
        {
            foreach (var slot in new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs })
                if (s.Indossati.Worn[(int)slot].Type != ItemType.None) Equip(s, 0, slot);
        }

        // Le due sonde una accanto all'altra, lontane da tutto, in fazioni diverse.
        const float PX = -150f, PZ = 250f;
        a.Admin("setfaction 1");
        b.Admin("setfaction 2");
        Svesti(a); Svesti(b);
        a.Admin("clearinv");
        b.Admin("clearinv");
        a.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        b.Admin($"tp {(PX + 1f).ToString(Inv)} {PZ.ToString(Inv)}");
        if (!a.Attendi(() => Dist(a.X, a.Z, PX, PZ) < 2f, 8) || !b.Attendi(() => Dist(b.X, b.Z, PX + 1f, PZ) < 2f, 8))
        { Console.WriteLine("  FALLITA: le sonde non sono arrivate al punto della prova"); return false; }
        a.Cammina(0f, 0f, 0.1);
        b.Cammina(0f, 0f, 0.1);

        a.Admin("give StoneSword 1");
        a.Attendi(() => a.Quanti(ItemType.StoneSword) >= 1, 5);
        a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        a.Posizione(0);
        a.Attendi(() => false, 0.4);

        // 1. l'arma: piena, al 60% ancora piena, al 25% e a 1 meno.
        float colpoPieno = UnColpo();
        double danno0 = Molt(Righe(a, "statistiche", "statistiche: "), "danno");
        Console.WriteLine($"  spada nuova: colpo {colpoPieno} (danno x{danno0:F2})");
        if (colpoPieno <= 0f || danno0 <= 0) { Console.WriteLine("  FALLITA: il colpo di prova non e' arrivato"); return false; }
        foreach (int perc in new[] { 60, 25, 0 })
        {
            var u = Righe(a, $"usura {perc}", "usura: ");
            var (dur, max) = Usura(u, "StoneSword");
            double resaServer = Molt(Righe(a, "statistiche", "statistiche: "), "resa");
            double resa = ResaAttesa(dur, max);
            float colpo = UnColpo();
            int atteso = Math.Max(1, (int)Math.Round(22 * danno0 * resa, MidpointRounding.AwayFromZero));
            Console.WriteLine($"  'usura {perc}': spada {dur}/{max}, resa x{resaServer:F2} (attesa x{resa:F2}), colpo {colpo} (atteso {atteso})");
            if (dur < 0) { Male($"'usura {perc}' non dice l'usura della spada ({u.GetValueOrDefault("riga", "nessuna risposta")})"); continue; }
            if (Math.Abs(resaServer - resa) > 0.011) Male($"al {perc}% la resa della spada deve essere x{resa:F2}");
            if (colpo != atteso) Male($"al {perc}% il colpo di spada deve fare {atteso}");
        }

        // 2. l'armatura: tre pezzi d'osso Epici danno +21% di danno; al 25%
        //    della loro usura +18% (21 x 0,85 = 17,85). La spada torna nuova.
        a.Admin("usura 100");
        ulong cOsso = Dai(a, "dai BoneHood epico"), kOsso = Dai(a, "dai BoneCuirass epico"), gOsso = Dai(a, "dai BoneGreaves epico");
        if (!ok) return false;
        if (!Equip(a, cOsso) || !Equip(a, kOsso) || !Equip(a, gOsso)) Male("indossare l'osso e' stato rifiutato");
        var arm0 = Righe(a, "armatura", "armatura: ");
        double dannoOsso = Molt(Righe(a, "statistiche", "statistiche: "), "danno");
        a.Admin("usura 25");
        var arm1 = Righe(a, "armatura", "armatura: ");
        double dannoLogoro = Molt(Righe(a, "statistiche", "statistiche: "), "danno");
        Console.WriteLine($"  osso epico nuovo: {arm0.GetValueOrDefault("bonus", "?")} danno x{dannoOsso:F2}; " +
                          $"al 25%: {arm1.GetValueOrDefault("bonus", "?")} danno x{dannoLogoro:F2}");
        if (!arm0.GetValueOrDefault("bonus", "").Contains("Damage+21")) Male("tre pezzi d'osso epici nuovi devono dare Damage+21");
        if (!arm1.GetValueOrDefault("bonus", "").Contains("Damage+18")) Male("tre pezzi d'osso epici al 25% devono dare Damage+18");
        if (Math.Abs(dannoOsso - danno0 - 0.21) > 0.011 || Math.Abs(dannoLogoro - danno0 - 0.18) > 0.011)
            Male("il moltiplicatore del danno non segue i bonus dell'armatura logora");
        // il colpo con spada e osso al 25%: un arrotondamento solo, alla fine.
        var uS = Usura(Righe(a, "usura", "usura: "), "StoneSword");
        float colpoLogoro = UnColpo();
        int attesoLogoro = Math.Max(1, (int)Math.Round(22 * dannoLogoro * ResaAttesa(uS.Dur, uS.Max), MidpointRounding.AwayFromZero));
        Console.WriteLine($"  spada e osso al 25%: colpo {colpoLogoro} (atteso {attesoLogoro})");
        if (colpoLogoro != attesoLogoro) Male($"con spada e osso al 25% il colpo deve fare {attesoLogoro}");
        a.Admin("usura 100");
        var arm2 = Righe(a, "armatura", "armatura: ");
        if (!arm2.GetValueOrDefault("bonus", "").Contains("Damage+21")) Male("riportata l'usura piena, l'osso deve tornare a Damage+21");
        Svesti(a);

        // 3. un colpo ricevuto consuma un uso di ogni pezzo indossato.
        ulong elmo = Dai(b, "dai IronHelm comune"), gamb = Dai(b, "dai LeatherBoots comune");
        if (!ok) return false;
        if (!Equip(b, elmo) || !Equip(b, gamb)) Male("indossare elmo e stivali su B e' stato rifiutato");
        var ub0 = Righe(b, "usura", "usura: ");
        UnColpo();
        var ub1 = Righe(b, "usura", "usura: ");
        var (e0, _) = Usura(ub0, "IronHelm"); var (e1, _) = Usura(ub1, "IronHelm");
        var (s0, _) = Usura(ub0, "LeatherBoots"); var (s1, _) = Usura(ub1, "LeatherBoots");
        Console.WriteLine($"  un colpo ricevuto: elmo {e0} -> {e1}, stivali {s0} -> {s1}");
        if (e0 <= 0 || e1 != e0 - 1 || s0 <= 0 || s1 != s0 - 1) Male("un colpo ricevuto deve consumare un uso di ogni pezzo indossato");

        // Si lascia tutto pulito.
        Svesti(a); Svesti(b);
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        a.Admin("clearinv");
        b.Admin("clearinv");
        a.Admin("sethp 1000");
        b.Admin("sethp 1000");
        a.Attendi(() => false, 0.5);

        if (ok) Console.WriteLine("  OK: sotto la meta dell'usura arma e armatura rendono meno, fino al 70%, e i colpi ricevuti consumano l'armatura");
        return ok;
    }

    // ---- abilita della spada (A14g1) -------------------------------------------
    //
    // Il comando UseAbility nel tick, coi suoi controlli (sbloccata, nello
    // slot, famiglia e grado dell'arma, ricarica), la ricarica accorciata dal
    // livello e dall'osso, SetAbilitySlot, e le quattro base della spada:
    // Fendente pesante (+50%), Taglio largo (tutti davanti entro 2,5 m), Affondo
    // (4 m avanti e colpo), Parata (il prossimo colpo da davanti non fa niente).
    // Tre sonde: A con la spada in fazione 1, B e C in fazione 2.

    public static bool AbilitaDellaSpada(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- abilita della spada: uso, slot, ricariche e le quattro base");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }
        a.Attendi(() => a.Indossati != null, 10);

        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;

        CommandResultMsg Usa(Sonda s, AbilityId id, float yaw)
        {
            Pausa(0.15);
            s.Comando(114, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(114)) != null, 5);
            return r;
        }
        CommandResultMsg Slot(Sonda s, WeaponFamily f, byte slot, AbilityId id)
        {
            Pausa(0.15);
            s.Comando(115, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.Weapon, Family = f, Slot = slot, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(115)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        string Stato(Sonda s) { Pausa(0.15); return SenzaRicariche(s.AbilitaInRiga()) ?? "(nessuna risposta)"; }
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        /// Quanto ha perso chi, aspettando che il colpo si veda.
        float Perso(Sonda chi, float prima, double secondi = 1.5)
        {
            Aspetta(() => Vita(chi) < prima, secondi);
            Pausa(0.3);
            return prima - Vita(chi);
        }
        /// I millisecondi di ricarica che lo stato mandato dice per id.
        int MsRicarica(AbilityId id)
        {
            var st = a.Abilita;
            return st?.Cooldowns?.FirstOrDefault(x => x.Id == id)?.MsLeft ?? -1;
        }
        double Danno()
        {
            Pausa(0.15);
            var r = a.ChiediAdmin("statistiche", "statistiche: ") ?? "";
            foreach (var p in r.Split(' '))
                if (p.StartsWith("danno=") && double.TryParse(p[6..].TrimStart('x'), System.Globalization.NumberStyles.Float, Inv, out double x)) return x;
            return -1;
        }
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        bool Equip(ulong id, EquipSlot? togli = null)
        {
            Pausa(0.15);
            if (togli is EquipSlot sl) a.Togli(sl); else a.Indossa(id);
            CommandResultMsg e = null;
            Aspetta(() => (e = a.Esito(113)) != null, 5);
            return e != null && e.Success;
        }
        void Svesti()
        {
            if (a.Indossati == null) return;
            foreach (var sl in new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs })
                if (a.Indossati.Worn[(int)sl].Type != ItemType.None) Equip(0, sl);
        }
        ulong Dai(string riga)
        {
            Pausa(0.15);
            var r = a.ChiediAdmin(riga, "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            if (id == 0 || !Aspetta(() => { lock (a.Zaino) return a.Istanze.ContainsKey(id); }, 5))
                Male($"'{riga}' non ha dato il pezzo ({r ?? "nessuna risposta"})");
            return id;
        }

        // Lontano da tutto: lo stesso punto delle prove dell'armatura. C sta
        // lontano finche' non serve, cosi' il colpo singolo prende sempre B.
        const float PX = -150f, PZ = 250f;
        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 2");
        Svesti();
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 1f, PZ); Tp(c, PX - 8f, PZ);
        a.Admin("give StoneSword 1");
        Aspetta(() => a.Quanti(ItemType.StoneSword) >= 1 || a.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
        a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        a.Posizione(0);
        Pausa(0.4);
        Piena(b, c);

        // 1. i rifiuti, e le quattro base che si sbloccano alla prima prova.
        Atteso("Ferita (Comune) con una spada Base", Usa(a, AbilityId.SwordWound, 90f), ErrorCode.AbilityNotUsable);
        string st1 = Stato(a);
        Console.WriteLine($"  stato dopo il primo uso: {st1}");
        if (!st1.StartsWith("sbloccate=100:1,101:1,102:1,103:1 arma=Sword:100/101/102 "))
            Male("alla prima prova con la spada si devono sbloccare le quattro base, le prime tre negli slot");
        Atteso("Lancio (lancia) con la spada", Usa(a, AbilityId.SpearThrow, 90f), ErrorCode.AbilityNotUsable);
        Atteso("Taglio largo fuori dagli slot", Usa(a, AbilityId.SwordWideCut, 90f), ErrorCode.AbilityNotUsable);
        if (Vita(b) < 100f) Male("un'abilita rifiutata ha fatto danno");

        // 2. gli slot.
        Atteso("Taglio largo nello slot 0", Slot(a, WeaponFamily.Sword, 0, AbilityId.SwordWideCut), ErrorCode.None);
        Atteso("Fendente nello slot 1", Slot(a, WeaponFamily.Sword, 1, AbilityId.SwordHeavySlash), ErrorCode.None);
        Atteso("Parata negli slot della lancia", Slot(a, WeaponFamily.Spear, 0, AbilityId.SwordParry), ErrorCode.AbilityNotUsable);
        Atteso("slot numero 5", Slot(a, WeaponFamily.Sword, 5, AbilityId.SwordParry), ErrorCode.InvalidCommand);
        Atteso("Fendente nello slot 2 (lascia l'1)", Slot(a, WeaponFamily.Sword, 2, AbilityId.SwordHeavySlash), ErrorCode.None);
        Atteso("Affondo nello slot 1", Slot(a, WeaponFamily.Sword, 1, AbilityId.SwordLunge), ErrorCode.None);
        string st2 = Stato(a);
        Console.WriteLine($"  slot: {st2}");
        if (!st2.Contains(" arma=Sword:103/102/100 ")) Male("gli slot della spada devono essere 103/102/100");
        bool statoArrivato = Aspetta(() => a.Abilita?.WeaponSlots?.Any(w => w.Family == WeaponFamily.Sword
            && w.Abilities.SequenceEqual(new[] { AbilityId.SwordWideCut, AbilityId.SwordLunge, AbilityId.SwordHeavySlash })) == true, 3);
        if (!statoArrivato) Male("lo stato mandato al client non ha gli slot nuovi");

        // 3. Fendente pesante: +50%, 22 -> 33; poi in ricarica 6 s.
        Piena(b);
        float prima = Vita(b);
        Atteso("Fendente pesante su B", Usa(a, AbilityId.SwordHeavySlash, 90f), ErrorCode.None);
        float f1 = Perso(b, prima);
        int ms1 = -1; Aspetta(() => (ms1 = MsRicarica(AbilityId.SwordHeavySlash)) > 0, 2);
        Console.WriteLine($"  Fendente livello 1: B perde {f1} (atteso 33), ricarica {ms1} ms (attesi 6000)");
        if (f1 != 33f) Male("il Fendente pesante deve fare 33 (22 +50%)");
        if (Math.Abs(ms1 - 6000) > 100) Male("la ricarica del Fendente al livello 1 deve essere 6 s");
        Atteso("Fendente ancora in ricarica", Usa(a, AbilityId.SwordHeavySlash, 90f), ErrorCode.AbilityOnCooldown);

        // 4. livello 3: +50% x1,3 = +65%, 22 -> 36; ricarica -20%, 4,8 s.
        Pausa(0.15); a.Admin("abilita livello 100 3"); Pausa(0.15); a.Admin("ricarica");
        Piena(b); prima = Vita(b);
        Atteso("Fendente livello 3", Usa(a, AbilityId.SwordHeavySlash, 90f), ErrorCode.None);
        float f3 = Perso(b, prima);
        int ms3 = -1; Aspetta(() => (ms3 = MsRicarica(AbilityId.SwordHeavySlash)) is > 0 and < 5500, 2);
        Console.WriteLine($"  Fendente livello 3: B perde {f3} (atteso 36), ricarica {ms3} ms (attesi 4800)");
        if (f3 != 36f) Male("il Fendente al livello 3 deve fare 36 (22 +65%)");
        if (Math.Abs(ms3 - 4800) > 100) Male("la ricarica del Fendente al livello 3 deve essere 4,8 s");

        // 5. l'osso Epico: danno +21% e ricariche -21%. Livello 1: 6 x 0,79 = 4,74 s.
        Pausa(0.15); a.Admin("abilita livello 100 1"); Pausa(0.15); a.Admin("ricarica");
        ulong o1 = Dai("dai BoneHood epico"), o2 = Dai("dai BoneCuirass epico"), o3 = Dai("dai BoneGreaves epico");
        if (!Equip(o1) || !Equip(o2) || !Equip(o3)) Male("indossare l'osso e' stato rifiutato");
        bool cdr = Aspetta(() => a.Statistiche?.CooldownReductionPercent == 21, 3);
        double molt = Danno();
        Piena(b); prima = Vita(b);
        Atteso("Fendente con l'osso", Usa(a, AbilityId.SwordHeavySlash, 90f), ErrorCode.None);
        float fo = Perso(b, prima);
        int mso = -1; Aspetta(() => (mso = MsRicarica(AbilityId.SwordHeavySlash)) is > 0 and < 5500, 2);
        int attesoOsso = (int)Math.Round(22 * molt * 1.5, MidpointRounding.AwayFromZero);
        Console.WriteLine($"  con l'osso epico (ricariche {a.Statistiche?.CooldownReductionPercent}%, danno x{molt:F2}): " +
                          $"B perde {fo} (atteso {attesoOsso}), ricarica {mso} ms (attesi 4740)");
        if (!cdr) Male("tre pezzi d'osso epici devono dare ricariche -21%");
        if (fo != attesoOsso) Male($"il Fendente con l'osso deve fare {attesoOsso}");
        if (Math.Abs(mso - 4740) > 100) Male("con l'osso epico la ricarica del Fendente deve essere 4,74 s");
        Svesti();
        Aspetta(() => a.Statistiche?.CooldownReductionPercent == 0, 3);

        // 6. Taglio largo: B davanti a 1 m e C dietro a 1 m. Solo B, 22.
        Tp(c, PX - 1f, PZ);
        Piena(b, c);
        float pb = Vita(b), pc = Vita(c);
        Atteso("Taglio largo verso B", Usa(a, AbilityId.SwordWideCut, 90f), ErrorCode.None);
        float tb = Perso(b, pb), tc = pc - Vita(c);
        Console.WriteLine($"  Taglio largo: B davanti perde {tb} (atteso 22), C dietro perde {tc} (atteso 0)");
        if (tb != 22f) Male("il Taglio largo deve fare 22 a chi sta davanti");
        if (tc != 0f) Male("il Taglio largo non deve prendere chi sta dietro");
        // ...e girandosi prende C e non B.
        Pausa(0.15); a.Admin("ricarica");
        Piena(b, c); pb = Vita(b); pc = Vita(c);
        Atteso("Taglio largo verso C", Usa(a, AbilityId.SwordWideCut, 270f), ErrorCode.None);
        tc = Perso(c, pc); tb = pb - Vita(b);
        Console.WriteLine($"  Taglio largo girato: C perde {tc} (atteso 22), B perde {tb} (atteso 0)");
        if (tc != 22f || tb != 0f) Male("il Taglio largo girato deve prendere C e non B");

        // 7. Affondo: B a 5 m, A scatta di 4 m e lo colpisce. C resta dietro.
        Tp(c, PX - 8f, PZ);
        Tp(b, PX + 5f, PZ);
        Piena(b); pb = Vita(b);
        Atteso("Affondo verso B", Usa(a, AbilityId.SwordLunge, 90f), ErrorCode.None);
        float lb = Perso(b, pb);
        Aspetta(() => Dist(a.X, a.Z, PX + 4f, PZ) < 0.3f, 2);
        Console.WriteLine($"  Affondo: A arriva a ({a.X:F2}, {a.Z:F2}) (attesa {PX + 4f}), B perde {lb} (atteso 22)");
        if (Dist(a.X, a.Z, PX + 4f, PZ) >= 0.3f) Male("l'Affondo deve portare A 4 m avanti");
        if (lb != 22f) Male("l'Affondo deve colpire B per 22");

        // 8. Parata: B con la spada para il primo colpo di A, non il secondo; e
        //    non para un colpo da dietro.
        b.Admin("give StoneSword 1");
        Aspetta(() => b.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
        b.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        b.Posizione(0);
        Pausa(0.4);
        Piena(b); pb = Vita(b);
        Atteso("Parata di B verso A", Usa(b, AbilityId.SwordParry, 270f), ErrorCode.None);
        a.Colpisci(0.2);
        Pausa(0.2);
        float p1 = pb - Vita(b);
        float dopoParata = Vita(b);   // prima del secondo colpo: Colpisci aspetta mezzo secondo
        a.Colpisci(0.2);
        float p2 = Perso(b, dopoParata);
        Console.WriteLine($"  Parata: primo colpo di A toglie {p1} (atteso 0), il secondo {p2} (atteso 22)");
        if (p1 != 0f) Male("la Parata deve fermare il primo colpo da davanti");
        if (p2 != 22f) Male("la Parata ferma un colpo solo: il secondo deve fare 22");
        Pausa(0.15); b.Admin("ricarica");
        Piena(b); pb = Vita(b);
        Atteso("Parata di B girato di spalle", Usa(b, AbilityId.SwordParry, 90f), ErrorCode.None);
        a.Colpisci(0.2);
        float p3 = Perso(b, pb);
        Console.WriteLine($"  Parata di spalle: il colpo di A toglie {p3} (atteso 22)");
        if (p3 != 22f) Male("la Parata non deve fermare un colpo da dietro");

        // Si lascia tutto pulito.
        foreach (var s in new[] { a, b, c }) { s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: abilita della spada usate nel tick, coi controlli, gli slot e le ricariche; Fendente, Taglio largo, Affondo e Parata fanno cio' che devono");
        return ok;
    }

    // ---- effetti a tempo (A14g1b) ----------------------------------------------
    //
    // Gli effetti che le abilita lasceranno sui bersagli, messi col comando di
    // prova "effetto": stordimento (fermo, niente colpi ne abilita),
    // immobilita (fermo ma colpisce), rallentamento (vale il piu' forte),
    // danno nel tempo (un colpo al secondo, uccide come il colpo di chi l'ha
    // inflitto), statistica a tempo (entra nei totali e va al client), danno
    // subito a tempo; e su una creatura stordimento, rallentamento e danno nel
    // tempo che uccide e da' il bottino a chi l'ha inflitto. A in fazione 1 con
    // la spada di pietra (22 a colpo), B in fazione 2.

    public static bool EffettiATempo(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- effetti a tempo: stordimento, immobilita, rallentamento, danno nel tempo, statistiche e danno subito");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        // Lontano da tutto, come le prove dell'armatura (e' mare: per misurare
        // il passo si va a terra, vedi Passo).
        const float PX = -150f, PZ = 250f;
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        float Perso(Sonda chi, float prima, double secondi = 1.5)
        {
            Aspetta(() => Vita(chi) < prima, secondi);
            Pausa(0.3);
            return prima - Vita(chi);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static string Campo(string riga, string nome)
        {
            int i = riga.IndexOf(nome + "=", StringComparison.Ordinal);
            if (i < 0) return null;
            int f = riga.IndexOf(' ', i);
            return f < 0 ? riga[(i + nome.Length + 1)..] : riga[(i + nome.Length + 1)..f];
        }
        static (float X, float Z) Pos(string riga)
        {
            var p = Campo(riga, "pos")?.Split(',');
            return p != null && p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        /// Quanto si sposta s camminando verso +Z per un secondo. Si cammina
        /// sullo spawn della fazione 1, terra di sicuro (il punto della prova
        /// e' in mare: si nuoterebbe a 1 m/s), poi si torna al punto.
        float Passo(Sonda s)
        {
            Tp(s, -400f, -400f);
            float x0 = s.X, z0 = s.Z;
            s.Cammina(0f, 1f, 1.0);
            Pausa(0.3);
            float d = Dist(s.X, s.Z, x0, z0);
            Tp(s, PX, PZ);
            return d;
        }
        CommandResultMsg Usa(Sonda s, AbilityId id, float yaw)
        {
            Pausa(0.15);
            s.Comando(116, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(116)) != null, 5);
            return r;
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 1f, PZ);
        a.Admin("give StoneSword 1");
        Aspetta(() => a.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
        a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        a.Posizione(0);
        Pausa(0.4);
        Piena(a, b);

        // 0. il passo normale, come riferimento (avanti e indietro).
        float normale = Passo(a);
        Console.WriteLine($"  passo normale in un secondo: {normale:F2} m");
        if (normale < 3f) Male("il passo normale misurato e' troppo corto per la prova");

        // 1. stordimento: fermo, niente colpi ne abilita; dopo, tutto torna.
        // 6 s: abilita, colpo e passo (col viaggio a terra) ci devono stare dentro tutti e tre (con
        // 2,5 s il Fendente arrivava a stordimento finito).
        string st = Effetto(a, "stordisci 6");
        Console.WriteLine($"  stordisci: {st}");
        if (!st.StartsWith("ok ") || !st.Contains("stordito")) Male("'effetto stordisci' non ha stordito A");
        var usoStordito = Usa(a, AbilityId.SwordHeavySlash, 90f);
        float prima = Vita(b);
        a.Colpisci(0.3);
        Pausa(0.3);
        float colpoStordito = prima - Vita(b);
        float fermo = Passo(a);
        Console.WriteLine($"  da stordito: passo {fermo:F2} m (atteso 0), colpo su B {colpoStordito} (atteso 0), " +
                          $"Fendente {(usoStordito == null ? "nessuna risposta" : usoStordito.Success ? "riuscito" : "rifiutato " + usoStordito.ErrorCode)} (atteso AbilityNotUsable)");
        if (fermo > 0.2f) Male("chi e' stordito non deve muoversi");
        if (colpoStordito != 0f) Male("chi e' stordito non deve colpire");
        if (usoStordito == null || usoStordito.Success || usoStordito.ErrorCode != ErrorCode.AbilityNotUsable)
            Male("chi e' stordito non deve usare abilita");
        Aspetta(() => !(Effetto(a, "stato")).Contains("stordito"), 7);
        Tp(a, PX, PZ);
        prima = Vita(b);
        a.Colpisci(0.2);
        float colpoDopo = Perso(b, prima);
        Console.WriteLine($"  finito lo stordimento: colpo su B {colpoDopo} (atteso 22)");
        if (colpoDopo != 22f) Male("finito lo stordimento il colpo deve tornare a 22");

        // 2. immobilita: fermo ma colpisce.
        Piena(b);
        st = Effetto(a, "immobile 4");
        float immobile = Passo(a);
        prima = Vita(b);
        a.Colpisci(0.2);
        float colpoImmobile = Perso(b, prima);
        Console.WriteLine($"  immobile: {st}; passo {immobile:F2} m (atteso 0), colpo su B {colpoImmobile} (atteso 22)");
        if (immobile > 0.2f) Male("chi e' immobile non deve muoversi");
        if (colpoImmobile != 22f) Male("chi e' immobile deve poter colpire");
        Aspetta(() => !(Effetto(a, "stato")).Contains("immobile"), 5);
        Tp(a, PX, PZ);

        // 3. rallentamento: 50% e 30% insieme, vale il 50%.
        Effetto(a, "rallenta 30 4");
        st = Effetto(a, "rallenta 50 4");
        float lento = Passo(a);
        double rapporto = lento / normale;
        Console.WriteLine($"  rallentato 50% e 30%: {st}; passo {lento:F2} m, {rapporto:P0} del normale (atteso circa 50%)");
        if (rapporto < 0.35 || rapporto > 0.65) Male("con un rallentamento del 50% e uno del 30% il passo deve essere circa la meta'");
        Effetto(a, "azzera");
        Tp(a, PX, PZ);

        // 4. danno nel tempo da A su B: 30 in 6 s, 5 al secondo.
        Piena(b);
        prima = Vita(b);
        st = Effetto(a, $"sanguina 30 6 {b.Id}");
        Pausa(1.4);
        float dopoUno = prima - Vita(b);
        Aspetta(() => prima - Vita(b) >= 30f, 7);
        Pausa(1.3);
        float dopoTutto = prima - Vita(b);
        string stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  sanguina 30 in 6 s: {st}; dopo un secondo e poco B ha perso {dopoUno} (atteso 5), alla fine {dopoTutto} (atteso 30); poi: {stB}");
        if (dopoUno != 5f) Male("il danno nel tempo deve togliere 5 al primo secondo");
        if (dopoTutto != 30f) Male("il danno nel tempo deve togliere 30 in tutto, non di piu'");
        if (!stB.Contains("effetti=nessuno")) Male("finito il danno nel tempo non deve restare niente");

        // 5. un danno nel tempo uccide come il colpo di chi l'ha inflitto, e la
        //    morte toglie gli effetti.
        b.Admin("sethp 8");
        Aspetta(() => Vita(b) is > 0f and <= 8f, 3);
        Effetto(a, $"stordisci 10 {b.Id}");
        Effetto(a, $"sanguina 20 2 {b.Id}");
        bool morto = Aspetta(() => a.Stato(b.Id).Morto, 4);
        Console.WriteLine($"  B con 8 di vita e 20 da perdere in 2 s: {(morto ? "morto" : "vivo")} (atteso morto)");
        if (!morto) Male("il danno nel tempo deve poter uccidere");
        // Rinasce allo stendardo, magari fuori dalla vista di A: si guarda con
        // gli occhi di B.
        Aspetta(() => { var v = b.Stato(b.Id); return !v.Morto && v.Vita > 0f; }, 6);
        Pausa(0.5);
        stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  B rinato: {stB}");
        if (!stB.Contains("effetti=nessuno")) Male("morendo gli effetti devono andare via (lo stordimento di 10 s compreso)");
        Tp(b, PX + 1f, PZ);

        // 6. statistica a tempo: danno +15% per 2 s, 22 -> 25, al client
        //    nell'elenco dei modificatori; poi torna 22.
        Piena(b);
        st = Effetto(a, "stat Damage 15 2");
        bool alClient = Aspetta(() => a.Statistiche?.DamagePercent == 15
            && a.Statistiche.Modifiers?.Any(m => m.Origin == "prova" && m.Stat == StatKind.Damage && m.SecondsLeft is >= 1 and <= 2) == true, 3);
        prima = Vita(b);
        a.Colpisci(0.2);
        float conBuff = Perso(b, prima);
        bool scaduto = Aspetta(() => a.Statistiche?.DamagePercent == 0
            && a.Statistiche.Modifiers?.Any(m => m.Origin == "prova") != true, 4);
        Pausa(0.3);
        prima = Vita(b);
        a.Colpisci(0.2);
        float senzaBuff = Perso(b, prima);
        Console.WriteLine($"  danno +15% per 2 s: {st}; al client {(alClient ? "si" : "no")}, colpo {conBuff} (atteso 25), " +
                          $"scaduto {(scaduto ? "si" : "no")}, colpo dopo {senzaBuff} (atteso 22)");
        if (!alClient) Male("la statistica a tempo deve arrivare al client, nei totali e nell'elenco con i secondi");
        if (conBuff != 25f) Male("con danno +15% la spada di pietra deve fare 25");
        if (!scaduto) Male("la statistica a tempo deve scadere e il client saperlo");
        if (senzaBuff != 22f) Male("scaduta la statistica il colpo deve tornare a 22");

        // 7. danno subito a tempo: B +50% per 3 s, 22 -> 33; azzerato, 22.
        Piena(b);
        st = Effetto(b, "subito 50 3");
        prima = Vita(b);
        a.Colpisci(0.2);
        float subito = Perso(b, prima);
        Effetto(b, "azzera");
        Pausa(0.3);
        prima = Vita(b);
        a.Colpisci(0.2);
        float azzerato = Perso(b, prima);
        Console.WriteLine($"  B prende +50%: {st}; colpo {subito} (atteso 33), dopo 'azzera' {azzerato} (atteso 22)");
        if (subito != 33f) Male("con danno subito +50% il colpo da 22 deve fare 33");
        if (azzerato != 22f) Male("'effetto azzera' deve togliere il danno subito");

        // 8. su una creatura: un lupo stordito non si muove e non morde; un
        //    lupo rallentato del 90% quasi non si muove; un danno nel tempo
        //    inflitto da A lo uccide e il bottino va ad A.
        Tp(b, PX + 40f, PZ);
        Piena(a);
        a.Admin("spawn wolf");
        Pausa(0.5);
        string lupo = Effetto(a, "stato vicino");
        string idLupo = Campo(lupo, "id");
        Console.WriteLine($"  il lupo: {lupo}");
        if (Campo(lupo, "tipo") != "Wolf" || idLupo == null) { Male("il lupo fatto nascere non si trova"); idLupo = "0"; }
        a.ChiediAdmin("segnoprova no", "segno di prova: ");
        st = Effetto(a, $"stordisci 3 {idLupo}");
        var l0 = Pos(Effetto(a, $"stato {idLupo}"));
        prima = Vita(a);
        Pausa(2.0);
        var l1 = Pos(Effetto(a, $"stato {idLupo}"));
        float morsoStordito = prima - Vita(a);
        float spostoStordito = Dist(l0.X, l0.Z, l1.X, l1.Z);
        Console.WriteLine($"  lupo stordito 3 s: {st}; in 2 s si sposta {spostoStordito:F2} m (atteso 0), A perde {morsoStordito} (atteso 0)");
        if (!(spostoStordito < 0.05f)) Male("un lupo stordito non deve muoversi");
        if (morsoStordito != 0f) Male("un lupo stordito non deve mordere");
        bool morde = Aspetta(() => Vita(a) < prima, 5);
        Console.WriteLine($"  finito lo stordimento il lupo morde: {(morde ? "si" : "no")}");
        if (!morde) Male("finito lo stordimento il lupo deve tornare a mordere");

        // rallentato: A si allontana di 10 m, il lupo la insegue.
        Piena(a);
        Tp(a, l1.X + 10f, l1.Z);
        Effetto(a, $"rallenta 90 3 {idLupo}");
        var r0 = Pos(Effetto(a, $"stato {idLupo}"));
        Pausa(1.0);
        var r1 = Pos(Effetto(a, $"stato {idLupo}"));
        float spostoLento = Dist(r0.X, r0.Z, r1.X, r1.Z);
        Aspetta(() => !Effetto(a, $"stato {idLupo}").Contains("rallentato"), 4);
        Tp(a, r1.X + 10f, r1.Z);
        var n0 = Pos(Effetto(a, $"stato {idLupo}"));
        Pausa(1.0);
        var n1 = Pos(Effetto(a, $"stato {idLupo}"));
        float spostoNormale = Dist(n0.X, n0.Z, n1.X, n1.Z);
        Console.WriteLine($"  lupo rallentato del 90%: in un secondo circa {spostoLento:F2} m; senza rallentamento {spostoNormale:F2} m");
        if (!(spostoLento < 1.5f)) Male("un lupo rallentato del 90% deve muoversi appena");
        if (!(spostoNormale > 2.5f)) Male("finito il rallentamento il lupo deve tornare al suo passo");

        // danno nel tempo che uccide: il bottino del lupo va ad A.
        a.ChiediAdmin("segnoprova si", "segno di prova: ");
        int pelliPrima = a.Quanti(ItemType.RawHide);
        Effetto(a, $"sanguina 1000 2 {idLupo}");
        bool lupoMorto = Aspetta(() => Effetto(a, $"stato {idLupo}").StartsWith("errore"), 4);
        bool pelli = Aspetta(() => a.Quanti(ItemType.RawHide) > pelliPrima, 3);
        Console.WriteLine($"  lupo con 1000 da perdere: {(lupoMorto ? "morto" : "vivo")} (atteso morto), pelli ad A {pelliPrima} -> {a.Quanti(ItemType.RawHide)}");
        if (!lupoMorto) Male("il danno nel tempo deve poter uccidere una creatura");
        if (!pelli) Male("il bottino della creatura uccisa dal danno nel tempo deve andare a chi l'ha inflitto");
        if (idLupo != "0") a.Admin($"remove {idLupo}");   // vivo o morto, non resta nel mondo di prova

        // Si lascia tutto pulito.
        foreach (var s in new[] { a, b }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: stordimento, immobilita, rallentamento, danno nel tempo, statistiche e danno subito a tempo fanno cio' che devono, su giocatori e creature");
        return ok;
    }

    // ---- il resto della spada (A14g2) ------------------------------------------
    //
    // Le tre Comuni, le tre Rare e le due Epiche della spada, con una spada di
    // pietra Epica (22 a colpo, il grado non cambia il danno): Grido di
    // battaglia (+15% danno), Ferita (colpo e sanguinamento del 30%), Colpo di
    // pomo (colpo e stordimento), Spinta (3 m indietro e rallentato del 50%),
    // Vortice (tre colpi a tutti attorno), Contrattacco (chi colpisce prende
    // il doppio), Esecuzione (solo sotto il 30% di vita, triplo danno), Lama
    // assetata (cura del 25% del danno inflitto). A in fazione 1, B e C in 2.

    public static bool RestoDellaSpada(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- resto della spada: Comuni, Rare ed Epiche");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle altre prove della spada
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        float Perso(Sonda chi, float prima, double secondi = 1.5)
        {
            Aspetta(() => Vita(chi) < prima, secondi);
            Pausa(0.3);
            return prima - Vita(chi);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        CommandResultMsg Usa(Sonda s, AbilityId id, float yaw)
        {
            Pausa(0.15);
            s.Comando(117, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(117)) != null, 5);
            return r;
        }
        /// Mette id nello slot 0 della spada di s, azzera le ricariche, e lo usa.
        CommandResultMsg Prova(Sonda s, AbilityId id, float yaw)
        {
            Pausa(0.15);
            s.Comando(118, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Sword, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(118)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); s.Admin("ricarica");
            return Usa(s, id, yaw);
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Spada(Sonda s, string grado)
        {
            Pausa(0.15);
            var r = s.ChiediAdmin($"dai StoneSword {grado}", "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            if (id == 0 || !Aspetta(() => { lock (s.Zaino) return s.Istanze.ContainsKey(id); }, 5))
                Male($"'dai StoneSword {grado}' non ha dato la spada ({r ?? "nessuna risposta"})");
            s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            s.Posizione(0);
            Pausa(0.15); s.Admin("abilita sblocca spada");
            Pausa(0.4);
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 2");
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 1f, PZ); Tp(c, PX - 8f, PZ);
        Spada(a, "epico");
        Piena(a, b, c);

        // 1. Grido di battaglia: +15% danno per 8 s, il colpo normale 22 -> 25.
        Atteso("Grido di battaglia", Prova(a, AbilityId.SwordBattleCry, 90f), ErrorCode.None);
        bool grido = Aspetta(() => a.Statistiche?.DamagePercent == 15, 3);
        float prima = Vita(b);
        a.Colpisci(0.2);
        float conGrido = Perso(b, prima);
        Console.WriteLine($"  Grido: danno al client {(grido ? "+15%" : "non arrivato")}, colpo su B {conGrido} (atteso 25)");
        if (!grido) Male("il Grido di battaglia deve dare +15% danno, e il client saperlo");
        if (conGrido != 25f) Male("col Grido di battaglia la spada di pietra deve fare 25");
        Effetto(a, "azzera");
        Aspetta(() => a.Statistiche?.DamagePercent == 0, 3);

        // 2. Ferita: 22 subito, poi il 30% di 22 (7) in 6 s.
        Piena(b);
        prima = Vita(b);
        Atteso("Ferita su B", Prova(a, AbilityId.SwordWound, 90f), ErrorCode.None);
        float ferita = Perso(b, prima, 1.0);
        string stB = Effetto(a, $"stato {b.Id}");
        Aspetta(() => prima - Vita(b) >= 29f, 8);
        Pausa(1.3);
        float feritaTutto = prima - Vita(b);
        Console.WriteLine($"  Ferita: B perde {ferita} subito (atteso 22), {feritaTutto} in tutto (atteso 29); {stB}");
        if (ferita != 22f) Male("la Ferita deve colpire per 22");
        if (!stB.Contains("Ferita")) Male("la Ferita deve far sanguinare");
        if (feritaTutto != 29f) Male("la Ferita deve togliere 22 + 7 di sanguinamento");

        // 3. Colpo di pomo: 22 e B stordito.
        Piena(b);
        prima = Vita(b);
        Atteso("Colpo di pomo su B", Prova(a, AbilityId.SwordPommelStrike, 90f), ErrorCode.None);
        float pomo = Perso(b, prima, 1.0);
        stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Colpo di pomo: B perde {pomo} (atteso 22); {stB}");
        if (pomo != 22f) Male("il Colpo di pomo deve colpire per 22");
        if (!stB.Contains("stordito")) Male("il Colpo di pomo deve stordire");
        Effetto(a, $"azzera {b.Id}");

        // 4. Spinta: B da 1 m a 4 m, rallentato del 50%, senza danno.
        Tp(b, PX + 1f, PZ);
        Piena(b);
        prima = Vita(b);
        Atteso("Spinta su B", Prova(a, AbilityId.SwordShove, 90f), ErrorCode.None);
        Pausa(0.3);
        stB = Effetto(a, $"stato {b.Id}");
        var (sx, sz) = Pos(stB);
        Console.WriteLine($"  Spinta: B a ({sx:F2}, {sz:F2}) (atteso {PX + 4f}, {PZ}), perde {prima - Vita(b)} (atteso 0); {stB}");
        if (float.IsNaN(sx) || Dist(sx, sz, PX + 4f, PZ) > 0.4f) Male("la Spinta deve portare B 3 m piu' in la'");
        if (!stB.Contains("rallentato 50%")) Male("la Spinta deve rallentare del 50%");
        if (Vita(b) != prima) Male("la Spinta non deve fare danno");
        Effetto(a, $"azzera {b.Id}");

        // 5. Vortice: tre colpi da 22 a B davanti e a C dietro, entro 3 m.
        Tp(b, PX + 1f, PZ); Tp(c, PX - 1.5f, PZ);
        Piena(b, c);
        float pb = Vita(b), pc = Vita(c);
        Atteso("Vortice", Prova(a, AbilityId.SwordWhirlwind, 90f), ErrorCode.None);
        Aspetta(() => pb - Vita(b) >= 66f && pc - Vita(c) >= 66f, 3);
        Pausa(0.6);
        float vb = pb - Vita(b), vc = pc - Vita(c);
        Console.WriteLine($"  Vortice: B perde {vb}, C perde {vc} (attesi 66 e 66)");
        if (vb != 66f || vc != 66f) Male("il Vortice deve dare tre colpi da 22 a tutti entro 3 m");
        Tp(c, PX - 8f, PZ);

        // 6. Contrattacco di B: A colpisce B per 22 e perde 44; finito, niente.
        Spada(b, "raro");
        Piena(a, b);
        Atteso("Contrattacco di B", Prova(b, AbilityId.SwordRiposte, 270f), ErrorCode.None);
        float pa = Vita(a); pb = Vita(b);
        a.Colpisci(0.2);
        float cb = Perso(b, pb, 1.0), ca = Perso(a, pa, 1.0);
        Console.WriteLine($"  Contrattacco: B perde {cb} (atteso 22), A perde {ca} (atteso 44)");
        if (cb != 22f) Male("col Contrattacco B prende lo stesso il colpo");
        if (ca != 44f) Male("col Contrattacco chi colpisce deve prendere il doppio");
        Pausa(2.2);
        Piena(a, b);
        pa = Vita(a); pb = Vita(b);
        a.Colpisci(0.2);
        cb = Perso(b, pb, 1.0); ca = pa - Vita(a);
        Console.WriteLine($"  dopo 2 s: B perde {cb} (atteso 22), A perde {ca} (atteso 0)");
        if (ca != 0f) Male("finito il Contrattacco non si rimanda piu' niente");
        b.Admin("abilita azzera"); b.Admin("clearinv");
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.3);

        // 7. Esecuzione: B a 50 no; B a 25 si', triplo danno (66), con danno
        //    subito -75% perche' non muoia: 17.
        Piena(b);
        b.Admin("sethp 50");
        Aspetta(() => Vita(b) is > 0f and <= 50f, 3);
        Atteso("Esecuzione su B a 50", Prova(a, AbilityId.SwordExecution, 90f), ErrorCode.AbilityNotUsable);
        b.Admin("sethp 25");
        Aspetta(() => Vita(b) is > 0f and <= 25f, 3);
        Effetto(b, "subito -75 6");
        prima = Vita(b);
        Atteso("Esecuzione su B a 25", Prova(a, AbilityId.SwordExecution, 90f), ErrorCode.None);
        float es = Perso(b, prima, 1.0);
        Console.WriteLine($"  Esecuzione: B a 25 perde {es} (atteso 17: 66 con -75%)");
        if (es != 17f) Male("l'Esecuzione deve fare il triplo del danno sotto il 30% di vita");
        Effetto(b, "azzera");

        // 8. Lama assetata: A a 50, colpisce B per 22 e torna a 56.
        Piena(b);
        a.Admin("sethp 50");
        Aspetta(() => Vita(a) is > 0f and <= 50f, 3);
        Atteso("Lama assetata", Prova(a, AbilityId.SwordThirstyBlade, 90f), ErrorCode.None);
        pa = Vita(a); pb = Vita(b);
        a.Colpisci(0.2);
        float lb = Perso(b, pb, 1.0);
        Aspetta(() => Vita(a) > pa, 1.5);
        Pausa(0.2);
        float la = Vita(a) - pa;
        Console.WriteLine($"  Lama assetata: B perde {lb} (atteso 22), A guadagna {la} (atteso 6)");
        if (lb != 22f || la != 6f) Male("con la Lama assetata un colpo da 22 deve curare 6");

        // Si lascia tutto pulito.
        foreach (var s in new[] { a, b, c }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: Grido di battaglia, Ferita, Colpo di pomo, Spinta, Vortice, Contrattacco, Esecuzione e Lama assetata fanno cio' che devono");
        return ok;
    }

    // ---- la lancia (A14g3) -----------------------------------------------------
    //
    // Le dodici abilita della lancia, con una lancia di legno Epica (20 a
    // colpo, portata 2,5 m), sguardo verso +X. A in fazione 1, B e C in 2; per
    // la Falange C passa per un momento in fazione 1.

    public static bool Lancia(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- lancia: base, Comuni, Rare ed Epiche");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove della spada
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        float Perso(Sonda chi, float prima, double secondi = 1.5)
        {
            Aspetta(() => Vita(chi) < prima, secondi);
            Pausa(0.3);
            return prima - Vita(chi);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        CommandResultMsg Prova(Sonda s, AbilityId id, float yaw = 90f)
        {
            Pausa(0.15);
            s.Comando(118, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Spear, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(118)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); s.Admin("ricarica");
            Pausa(0.15);
            s.Comando(117, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = s.Esito(117)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 2");
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 6f, PZ); Tp(c, PX - 20f, PZ);
        {
            Pausa(0.15);
            var r = a.ChiediAdmin("dai WoodSpear epico", "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            if (id == 0 || !Aspetta(() => { lock (a.Zaino) return a.Istanze.ContainsKey(id); }, 5))
                Male($"'dai WoodSpear epico' non ha dato la lancia ({r ?? "nessuna risposta"})");
            a.Dotazione(ItemType.WoodSpear, ItemType.None, SideItemType.None);
            a.Posizione(0);
            Pausa(0.15); a.Admin("abilita sblocca lancia");
            Pausa(0.4);
        }
        Piena(a, b, c);

        // 1. Stoccata lunga: B a 6 m no, a 3,5 m (oltre la portata della lancia) 20.
        Atteso("Stoccata lunga su B a 6 m", Prova(a, AbilityId.SpearLongThrust), ErrorCode.AbilityNotUsable);
        Tp(b, PX + 3.5f, PZ);
        float prima = Vita(b);
        Atteso("Stoccata lunga su B a 3,5 m", Prova(a, AbilityId.SpearLongThrust), ErrorCode.None);
        Controlla("Stoccata lunga, B perde", Perso(b, prima, 1.0), 20f);

        // 2. Lancio: B a 10 m, 150% = 30.
        Tp(b, PX + 10f, PZ);
        prima = Vita(b);
        Atteso("Lancio su B a 10 m", Prova(a, AbilityId.SpearThrow), ErrorCode.None);
        Controlla("Lancio, B perde", Perso(b, prima, 1.0), 30f);

        // 3. Balzo indietro: A da PX a PX - 4.
        Atteso("Balzo indietro", Prova(a, AbilityId.SpearBackstep), ErrorCode.None);
        Pausa(0.2);
        var (ax, az) = Pos(Effetto(a, "stato"));
        Console.WriteLine($"  Balzo indietro: A a ({ax:F2}, {az:F2}) (atteso {PX - 4f}, {PZ})");
        if (float.IsNaN(ax) || Dist(ax, az, PX - 4f, PZ) > 0.4f) Male("il Balzo indietro deve portare A 4 m indietro");
        Tp(a, PX, PZ);

        // 4. Tenere a distanza: B a 1,5 m prende 10 (meta' di 20) e va oltre i 2 m.
        Tp(b, PX + 1.5f, PZ);
        Piena(b);
        prima = Vita(b);
        Atteso("Tenere a distanza", Prova(a, AbilityId.SpearKeepAtBay), ErrorCode.None);
        float tenere = Perso(b, prima, 1.0);
        var (bx, bz) = Pos(Effetto(a, $"stato {b.Id}"));
        Controlla("Tenere a distanza, B perde", tenere, 10f);
        Console.WriteLine($"  Tenere a distanza: B a ({bx:F2}, {bz:F2}) (atteso {PX + 3.5f}, {PZ})");
        if (float.IsNaN(bx) || Dist(bx, bz, PX + 3.5f, PZ) > 0.4f) Male("Tenere a distanza deve spingere B di 2 m");
        Pausa(3.2);

        // 5. Perforare: B a 1,5 m e C dietro a 3 m, 20 a tutti e due.
        Tp(b, PX + 1.5f, PZ); Tp(c, PX + 3f, PZ);
        Piena(b, c);
        float pb = Vita(b), pc = Vita(c);
        Atteso("Perforare", Prova(a, AbilityId.SpearPierce), ErrorCode.None);
        Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
        Pausa(0.3);
        Controlla("Perforare, B perde", pb - Vita(b), 20f);
        Controlla("Perforare, C dietro perde", pc - Vita(c), 20f);
        Tp(c, PX - 20f, PZ);

        // 6. Inchiodare: B perde 20 ed e' rallentato del 70%.
        Piena(b);
        prima = Vita(b);
        Atteso("Inchiodare", Prova(a, AbilityId.SpearPinDown), ErrorCode.None);
        Controlla("Inchiodare, B perde", Perso(b, prima, 1.0), 20f);
        string stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Inchiodare: {stB}");
        if (!stB.Contains("rallentato 70%")) Male("Inchiodare deve rallentare del 70%");
        Pulisci(b);

        // 7. Carica: B a 6 m, A corre fino a 1,5 m da lui, B perde 40 ed e' stordito.
        Tp(b, PX + 6f, PZ);
        Piena(b);
        prima = Vita(b);
        Atteso("Carica", Prova(a, AbilityId.SpearCharge), ErrorCode.None);
        Controlla("Carica, B perde", Perso(b, prima, 1.0), 40f);
        stB = Effetto(a, $"stato {b.Id}");
        (ax, az) = Pos(Effetto(a, "stato"));
        Console.WriteLine($"  Carica: A a ({ax:F2}, {az:F2}) (atteso fra {PX + 4.2f} e {PX + 4.8f}); {stB}");
        if (float.IsNaN(ax) || ax < PX + 4.2f || ax > PX + 4.8f) Male("la Carica deve fermarsi a 1,5 m da B");
        if (!stB.Contains("stordito")) Male("la Carica deve stordire chi prende");
        Pulisci(b);
        Tp(a, PX, PZ);

        // 8. Raffica: tre stoccate da 20 su B.
        Tp(b, PX + 1.5f, PZ);
        Piena(b);
        prima = Vita(b);
        Atteso("Raffica", Prova(a, AbilityId.SpearFlurry), ErrorCode.None);
        Aspetta(() => prima - Vita(b) >= 60f, 3);
        Pausa(0.5);
        Controlla("Raffica, B perde", prima - Vita(b), 60f);

        // 9. Spazzata: B davanti e C dietro a 3 m, 20 e stordimento a tutti e due.
        Tp(c, PX - 3f, PZ);
        Piena(b, c);
        pb = Vita(b); pc = Vita(c);
        Atteso("Spazzata", Prova(a, AbilityId.SpearSweep), ErrorCode.None);
        Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
        Pausa(0.1);
        string stC = Effetto(a, $"stato {c.Id}");
        stB = Effetto(a, $"stato {b.Id}");
        Controlla("Spazzata, B perde", pb - Vita(b), 20f);
        Controlla("Spazzata, C perde", pc - Vita(c), 20f);
        if (!stB.Contains("stordito") || !stC.Contains("stordito")) Male($"la Spazzata deve stordire tutti e due ({stB} / {stC})");
        Pulisci(b, c);

        // 10. Lancio passante: B a 5 m e C a 12 m sulla linea, 20 a tutti e due.
        Tp(b, PX + 5f, PZ); Tp(c, PX + 12f, PZ);
        Piena(b, c);
        pb = Vita(b); pc = Vita(c);
        Atteso("Lancio passante", Prova(a, AbilityId.SpearPiercingThrow), ErrorCode.None);
        Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
        Pausa(0.3);
        Controlla("Lancio passante, B perde", pb - Vita(b), 20f);
        Controlla("Lancio passante, C perde", pc - Vita(c), 20f);
        Tp(c, PX - 20f, PZ);

        // 11. Impalare: B perde 20, immobile, poi 8 di sanguinamento (40%) in 3 s.
        Tp(b, PX + 1.5f, PZ);
        Piena(b);
        prima = Vita(b);
        Atteso("Impalare", Prova(a, AbilityId.SpearImpale), ErrorCode.None);
        float impala = Perso(b, prima, 1.0);
        stB = Effetto(a, $"stato {b.Id}");
        Aspetta(() => prima - Vita(b) >= 28f, 5);
        Pausa(1.3);
        Controlla("Impalare, B perde subito", impala, 20f);
        Controlla("Impalare, B perde in tutto", prima - Vita(b), 28f);
        Console.WriteLine($"  Impalare: {stB}");
        if (!stB.Contains("immobile")) Male("Impalare deve immobilizzare");
        Pulisci(b);

        // 12. Falange: A e C (passata in fazione 1, a 3 m) a -25% danno subito,
        //     B nemico a 1,5 m no.
        c.Admin("setfaction 1");
        Tp(c, PX - 3f, PZ);
        Pausa(0.3);
        Atteso("Falange", Prova(a, AbilityId.SpearPhalanx), ErrorCode.None);
        string stA = Effetto(a, "stato");
        stC = Effetto(a, $"stato {c.Id}");
        stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Falange: A {stA}; C {stC}; B {stB}");
        if (!stA.Contains("danno subito -25%") || !stC.Contains("danno subito -25%")) Male("la Falange deve dare -25% danno subito a chi la usa e agli alleati vicini");
        if (stB.Contains("Falange")) Male("la Falange non deve andare ai nemici");

        // Si lascia tutto pulito.
        c.Admin("setfaction 2");
        foreach (var s in new[] { a, b, c }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: le dodici abilita della lancia fanno cio' che devono");
        return ok;
    }

    // ---- l'arco (A14g4) --------------------------------------------------------
    //
    // Le dodici abilita dell'arco, con un arco Epico, sguardo verso +X. Una
    // freccia d'abilita vale il tiro pieno di oggi: 40. A in fazione 1, B e C
    // in 2. Ogni freccia tirata consuma una freccia vera dello zaino di A.

    public static bool Arco(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- arco: base, Comuni, Rare ed Epiche");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove della spada
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        float Perso(Sonda chi, float prima, double secondi = 1.5)
        {
            Aspetta(() => Vita(chi) < prima, secondi);
            Pausa(0.3);
            return prima - Vita(chi);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        CommandResultMsg Prova(Sonda s, AbilityId id, float yaw = 90f)
        {
            Pausa(0.15);
            s.Comando(118, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Bow, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(118)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); s.Admin("ricarica");
            Pausa(0.15);
            s.Comando(117, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = s.Esito(117)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        int Frecce() { Pausa(0.2); return a.Quanti(ItemType.Arrow); }

        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 2");
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 10f, PZ); Tp(c, PX - 20f, PZ);
        {
            Pausa(0.15);
            var r = a.ChiediAdmin("dai Bow epico", "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            if (id == 0 || !Aspetta(() => { lock (a.Zaino) return a.Istanze.ContainsKey(id); }, 5))
                Male($"'dai Bow epico' non ha dato l'arco ({r ?? "nessuna risposta"})");
            a.Dotazione(ItemType.Bow, ItemType.None, SideItemType.None);
            a.Posizione(0);
            Pausa(0.15); a.Admin("abilita sblocca arco");
            Pausa(0.4);
        }
        Piena(a, b, c);

        // 1. Tiro mirato: senza frecce non parte; con le frecce 64 (+60%) e una freccia in meno.
        Atteso("Tiro mirato senza frecce", Prova(a, AbilityId.BowAimedShot), ErrorCode.AbilityNotUsable);
        a.Admin("give Arrow 60");
        Aspetta(() => a.Quanti(ItemType.Arrow) == 60, 3);
        int frecce = Frecce();
        float prima = Vita(b);
        Atteso("Tiro mirato su B a 10 m", Prova(a, AbilityId.BowAimedShot), ErrorCode.None);
        Controlla("Tiro mirato, B perde", Perso(b, prima, 1.0), 64f);
        Controlla("Tiro mirato, frecce usate", frecce - Frecce(), 1f);

        // 2. Doppia freccia: due da 40.
        Piena(b);
        prima = Vita(b);
        Atteso("Doppia freccia", Prova(a, AbilityId.BowDoubleArrow), ErrorCode.None);
        Aspetta(() => prima - Vita(b) >= 80f, 2);
        Pausa(0.4);
        Controlla("Doppia freccia, B perde", prima - Vita(b), 80f);

        // 3. Freccia azzoppante: 40 e rallentato del 40%.
        Piena(b);
        prima = Vita(b);
        Atteso("Freccia azzoppante", Prova(a, AbilityId.BowCripplingArrow), ErrorCode.None);
        Controlla("Freccia azzoppante, B perde", Perso(b, prima, 1.0), 40f);
        string stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Freccia azzoppante: {stB}");
        if (!stB.Contains("rallentato 40%")) Male("la Freccia azzoppante deve rallentare del 40%");
        Pulisci(b);

        // 4. Freccia infuocata: 40 subito, poi 12 (30%) in 5 s.
        Piena(b);
        prima = Vita(b);
        Atteso("Freccia infuocata", Prova(a, AbilityId.BowFireArrow), ErrorCode.None);
        float subito = Perso(b, prima, 1.0);
        Aspetta(() => prima - Vita(b) >= 52f, 7);
        Pausa(1.3);
        Controlla("Freccia infuocata, B perde subito", subito, 40f);
        Controlla("Freccia infuocata, B perde in tutto", prima - Vita(b), 52f);
        Pulisci(b);

        // 5. Ventaglio: B dritto a 5 m e C a 5 m, 30 gradi a destra (verso -Z):
        //    una freccia ciascuno, 40 a tutti e due, cinque frecce usate.
        Tp(b, PX + 5f, PZ); Tp(c, PX + 4.33f, PZ - 2.5f);
        Piena(b, c);
        float pb = Vita(b), pc = Vita(c);
        frecce = Frecce();
        Atteso("Ventaglio", Prova(a, AbilityId.BowArrowFan), ErrorCode.None);
        Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
        Pausa(0.3);
        Controlla("Ventaglio, B perde", pb - Vita(b), 40f);
        Controlla("Ventaglio, C perde", pc - Vita(c), 40f);
        Controlla("Ventaglio, frecce usate", frecce - Frecce(), 5f);
        Tp(c, PX - 20f, PZ);

        // 6. Freccia stordente: 40 e stordito.
        Tp(b, PX + 10f, PZ);
        Piena(b);
        prima = Vita(b);
        Atteso("Freccia stordente", Prova(a, AbilityId.BowStunningArrow), ErrorCode.None);
        Controlla("Freccia stordente, B perde", Perso(b, prima, 1.0), 40f);
        stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Freccia stordente: {stB}");
        if (!stB.Contains("stordito")) Male("la Freccia stordente deve stordire");
        Pulisci(b);

        // 7. Pioggia di frecce: B a 15 m, C a 17 m; sei ondate da 10 a tutti e
        //    due, sei frecce usate.
        Tp(b, PX + 15f, PZ); Tp(c, PX + 17f, PZ);
        Piena(b, c);
        pb = Vita(b); pc = Vita(c);
        frecce = Frecce();
        Atteso("Pioggia di frecce", Prova(a, AbilityId.BowArrowRain), ErrorCode.None);
        Aspetta(() => pb - Vita(b) >= 60f && pc - Vita(c) >= 60f, 5);
        Pausa(0.8);
        Controlla("Pioggia di frecce, B perde", pb - Vita(b), 60f);
        Controlla("Pioggia di frecce, C perde", pc - Vita(c), 60f);
        Controlla("Pioggia di frecce, frecce usate", frecce - Frecce(), 6f);
        Tp(c, PX - 20f, PZ);

        // 8. Tiro in fuga: B a 3 m; A salta 5 m indietro e B prende 40.
        Tp(b, PX + 3f, PZ);
        Piena(b);
        prima = Vita(b);
        Atteso("Tiro in fuga", Prova(a, AbilityId.BowRetreatShot), ErrorCode.None);
        Controlla("Tiro in fuga, B perde", Perso(b, prima, 1.0), 40f);
        var (ax, az) = Pos(Effetto(a, "stato"));
        Console.WriteLine($"  Tiro in fuga: A a ({ax:F2}, {az:F2}) (atteso {PX - 5f}, {PZ})");
        if (float.IsNaN(ax) || Dist(ax, az, PX - 5f, PZ) > 0.4f) Male("il Tiro in fuga deve portare A 5 m indietro");
        Tp(a, PX, PZ);

        // 9. Freccia perforante: B a 10 m e C a 30 m sulla linea, 80 a tutti e due.
        Tp(b, PX + 10f, PZ); Tp(c, PX + 30f, PZ);
        Piena(b, c);
        pb = Vita(b); pc = Vita(c);
        Atteso("Freccia perforante", Prova(a, AbilityId.BowPiercingArrow), ErrorCode.None);
        Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
        Pausa(0.3);
        Controlla("Freccia perforante, B perde", pb - Vita(b), 80f);
        Controlla("Freccia perforante, C perde", pc - Vita(c), 80f);
        Tp(c, PX - 20f, PZ);

        // 10. Marchio del cacciatore: niente danno, B a +25% danno subito.
        Piena(b);
        prima = Vita(b);
        Atteso("Marchio del cacciatore", Prova(a, AbilityId.BowHuntersMark), ErrorCode.None);
        stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Marchio del cacciatore: {stB}");
        if (!stB.Contains("danno subito +25%")) Male("il Marchio deve dare +25% di danno subito");
        Controlla("Marchio del cacciatore, B perde", prima - Vita(b), 0f);
        Pulisci(b);

        // 11. Tiro rapido: senza, premere l'attacco con l'arco non tira niente
        //     (si tira rilasciando la carica); con, ogni 3/4 di secondo un tiro
        //     pieno da 40: due in 1,3 s.
        Piena(b);
        prima = Vita(b);
        a.Colpisci(1.0);
        Pausa(0.3);
        Controlla("Senza Tiro rapido, premere l'attacco: B perde", prima - Vita(b), 0f);
        frecce = Frecce();
        Atteso("Tiro rapido", Prova(a, AbilityId.BowRapidFire), ErrorCode.None);
        a.Colpisci(1.3);
        Pausa(0.3);
        int tirate = frecce - Frecce();
        Controlla("Tiro rapido, frecce tirate in 1,3 s", tirate, 2f);
        Controlla("Tiro rapido, B perde", prima - Vita(b), 80f);
        Pausa(3.0);   // il Tiro rapido finisce

        // 12. Occhio di falco: B a 25 m, oltre la gittata: l'Azzoppante non
        //     parte; con l'Occhio (+50% gittata, +10% danno) parte e fa 44.
        Tp(b, PX + 25f, PZ);
        Piena(b);
        Atteso("Freccia azzoppante su B a 25 m", Prova(a, AbilityId.BowCripplingArrow), ErrorCode.AbilityNotUsable);
        Atteso("Occhio di falco", Prova(a, AbilityId.BowHawkEye), ErrorCode.None);
        prima = Vita(b);
        Atteso("Freccia azzoppante su B a 25 m con l'Occhio", Prova(a, AbilityId.BowCripplingArrow), ErrorCode.None);
        Controlla("Con l'Occhio di falco, B perde", Perso(b, prima, 1.0), 44f);

        // Si lascia tutto pulito.
        foreach (var s in new[] { a, b, c }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: le dodici abilita dell'arco fanno cio' che devono");
        return ok;
    }

    // ---- il bastone (A14g5) ----------------------------------------------------
    //
    // Le dodici abilita del bastone, con un bastone Epico (12 a colpo, portata
    // 2,5 m), sguardo verso +X. A in fazione 1, B e C in 2; per il Vento alle
    // spalle C passa per un momento in fazione 1. B colpisce a mani nude per
    // provare Schivata e Danza.

    public static bool Bastone(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- bastone: base, Comuni, Rare ed Epiche");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove della spada
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        float Perso(Sonda chi, float prima, double secondi = 1.5)
        {
            Aspetta(() => Vita(chi) < prima, secondi);
            Pausa(0.3);
            return prima - Vita(chi);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        (float X, float Z) Dove(Sonda s) => Pos(Effetto(a, s == a ? "stato" : $"stato {s.Id}"));
        void Vicino(string cosa, Sonda s, float x, float z, float tolleranza = 0.4f)
        {
            var (vx, vz) = Dove(s);
            Console.WriteLine($"  {cosa}: ({vx:F2}, {vz:F2}) (atteso {x}, {z})");
            if (float.IsNaN(vx) || Dist(vx, vz, x, z) > tolleranza) Male($"{cosa}: ({vx:F2}, {vz:F2}) invece di ({x}, {z})");
        }
        CommandResultMsg Prova(Sonda s, AbilityId id, float yaw = 90f)
        {
            Pausa(0.15);
            s.Comando(118, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Staff, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(118)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); s.Admin("ricarica");
            Pausa(0.15);
            s.Comando(117, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = s.Esito(117)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        // B tira un pugno ad A (il colpo normale, a mani nude) e dice quanto ha tolto.
        float Pugno()
        {
            float prima = Vita(a);
            b.Colpisci(0.1);
            return Perso(a, prima, 0.6);
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 2");
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ); Tp(c, PX - 1.5f, PZ);
        {
            Pausa(0.15);
            var r = a.ChiediAdmin("dai Staff epico", "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            if (id == 0 || !Aspetta(() => { lock (a.Zaino) return a.Istanze.ContainsKey(id); }, 5))
                Male($"'dai Staff epico' non ha dato il bastone ({r ?? "nessuna risposta"})");
            a.Dotazione(ItemType.Staff, ItemType.None, SideItemType.None);
            a.Posizione(0);
            Pausa(0.15); a.Admin("abilita sblocca bastone");
            Pausa(0.4);
        }
        Piena(a, b, c);

        // 1. Colpo rotante: B davanti e C dietro a 1,5 m, 12 a tutti e due e
        //    spinti via di 1 m.
        float pb = Vita(b), pc = Vita(c);
        Atteso("Colpo rotante", Prova(a, AbilityId.StaffSpinStrike), ErrorCode.None);
        Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
        Pausa(0.3);
        Controlla("Colpo rotante, B perde", pb - Vita(b), 12f);
        Controlla("Colpo rotante, C perde", pc - Vita(c), 12f);
        Vicino("Colpo rotante, B spinto a", b, PX + 2.5f, PZ);
        Vicino("Colpo rotante, C spinto a", c, PX - 2.5f, PZ);
        Tp(c, PX - 20f, PZ);

        // 2. Sgambetto: senza nessuno a portata non parte; B a 1,5 m perde 12
        //    ed e' stordito.
        Tp(b, PX + 6f, PZ);
        Atteso("Sgambetto su B a 6 m", Prova(a, AbilityId.StaffTrip), ErrorCode.AbilityNotUsable);
        Tp(b, PX + 1.5f, PZ);
        Piena(b);
        float prima = Vita(b);
        Atteso("Sgambetto su B a 1,5 m", Prova(a, AbilityId.StaffTrip), ErrorCode.None);
        Controlla("Sgambetto, B perde", Perso(b, prima, 1.0), 12f);
        string stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Sgambetto: {stB}");
        if (!stB.Contains("stordito")) Male("lo Sgambetto deve stordire");
        Pulisci(b);

        // 3. Scatto: A 6 m avanti. Salto con l'asta: 8 m avanti.
        Tp(b, PX + 1.5f, PZ + 10f);
        Atteso("Scatto", Prova(a, AbilityId.StaffDash), ErrorCode.None);
        Pausa(0.2);
        Vicino("Scatto, A a", a, PX + 6f, PZ);
        Tp(a, PX, PZ);
        Atteso("Salto con l'asta", Prova(a, AbilityId.StaffPoleVault), ErrorCode.None);
        Pausa(0.2);
        Vicino("Salto con l'asta, A a", a, PX + 8f, PZ);
        Tp(a, PX, PZ);

        // 4. Passo leggero: A +30% velocita'. Vento alle spalle: A e C (passata
        //    in fazione 1, a 3 m) +20%, B nemico a 1,5 m no.
        Atteso("Passo leggero", Prova(a, AbilityId.StaffLightStep), ErrorCode.None);
        string stA = Effetto(a, "stato");
        Console.WriteLine($"  Passo leggero: {stA}");
        if (!stA.Contains("MoveSpeed +30%")) Male("il Passo leggero deve dare +30% di velocita'");
        Pulisci(a);
        c.Admin("setfaction 1");
        Tp(c, PX - 3f, PZ); Tp(b, PX + 1.5f, PZ);
        Pausa(0.3);
        Atteso("Vento alle spalle", Prova(a, AbilityId.StaffTailwind), ErrorCode.None);
        stA = Effetto(a, "stato");
        string stC = Effetto(a, $"stato {c.Id}");
        stB = Effetto(a, $"stato {b.Id}");
        Console.WriteLine($"  Vento alle spalle: A {stA}; C {stC}; B {stB}");
        if (!stA.Contains("MoveSpeed +20%") || !stC.Contains("MoveSpeed +20%")) Male("il Vento alle spalle deve dare +20% di velocita' a chi lo usa e agli alleati vicini");
        if (stB.Contains("Vento")) Male("il Vento alle spalle non deve andare ai nemici");
        c.Admin("setfaction 2");
        Pulisci(a, b, c);
        Tp(c, PX - 20f, PZ);

        // 5. Schivata: sguardo verso +X, A salta 3 m a destra (verso -Z); B le
        //    sta gia' a un metro dal punto d'arrivo e tira un pugno: manca. Dopo
        //    il secondo il pugno prende.
        Tp(b, PX + 1f, PZ - 3f);
        Piena(a);
        Atteso("Schivata", Prova(a, AbilityId.StaffDodge), ErrorCode.None);
        float schivato = Pugno();
        Vicino("Schivata, A a", a, PX, PZ - 3f);
        Controlla("Schivata, il pugno di B entro un secondo toglie", schivato, 0f);
        Pausa(0.6);
        float preso = Pugno();
        Console.WriteLine($"  Dopo la Schivata il pugno di B toglie {preso}");
        if (preso <= 0f) Male("finita la Schivata il pugno deve prendere");

        // 6. Danza: con l'esito fissato a "manca" il pugno non toglie niente,
        //    a "prende" si'. Il 50% vero non lo prova nessuno: e' un dado.
        Piena(a);
        Atteso("Danza", Prova(a, AbilityId.StaffDance), ErrorCode.None);
        string danza = a.ChiediAdmin("danza si", "danza: ") ?? "(nessuna risposta)";
        if (!danza.Contains("si")) Male($"'danza si' non risponde ({danza})");
        Pausa(0.5);
        Controlla("Danza che manca, il pugno di B toglie", Pugno(), 0f);
        a.ChiediAdmin("danza no", "danza: ");
        Pausa(0.5);
        preso = Pugno();
        Console.WriteLine($"  Danza che prende, il pugno di B toglie {preso}");
        if (preso <= 0f) Male("con la Danza a 'prende' il pugno deve prendere");
        a.ChiediAdmin("danza caso", "danza: ");
        Pausa(3.5);   // la Danza finisce

        // 7. Rimbalzo: B a 4 m e C a 7 m, 12 a tutti e due; A finisce accanto a C.
        Tp(a, PX, PZ); Tp(b, PX + 4f, PZ); Tp(c, PX + 7f, PZ);
        Piena(b, c);
        pb = Vita(b); pc = Vita(c);
        Atteso("Rimbalzo", Prova(a, AbilityId.StaffRicochet), ErrorCode.None);
        Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
        Pausa(0.3);
        Controlla("Rimbalzo, B perde", pb - Vita(b), 12f);
        Controlla("Rimbalzo, C perde", pc - Vita(c), 12f);
        Vicino("Rimbalzo, A finisce a", a, PX + 6f, PZ, 0.6f);
        Tp(c, PX - 20f, PZ);

        // 8. Folata: B a 2 m davanti e C a 3 m dietro, spinti via di 6 m, senza danno.
        Tp(a, PX, PZ); Tp(b, PX + 2f, PZ); Tp(c, PX - 3f, PZ);
        Piena(b, c);
        pb = Vita(b); pc = Vita(c);
        Atteso("Folata", Prova(a, AbilityId.StaffGust), ErrorCode.None);
        Pausa(0.3);
        Vicino("Folata, B spinto a", b, PX + 8f, PZ);
        Vicino("Folata, C spinto a", c, PX - 9f, PZ);
        Controlla("Folata, B perde", pb - Vita(b), 0f);
        Tp(c, PX - 20f, PZ);

        // 9. Passo d'ombra: nessuno davanti, non parte; B a 10 m: A arriva a un
        //    metro dietro di lui, e il colpo dopo fa 24 (doppio); quello dopo 12.
        Tp(b, PX, PZ + 10f);
        Atteso("Passo d'ombra senza nessuno davanti", Prova(a, AbilityId.StaffShadowStep), ErrorCode.AbilityNotUsable);
        Tp(b, PX + 10f, PZ);
        Piena(b);
        Atteso("Passo d'ombra", Prova(a, AbilityId.StaffShadowStep), ErrorCode.None);
        Pausa(0.2);
        Vicino("Passo d'ombra, A a", a, PX + 11f, PZ);
        prima = Vita(b);
        a.Colpisci(0.1);
        Controlla("Dopo il Passo d'ombra il colpo toglie", Perso(b, prima, 1.0), 24f);
        Pausa(0.6);
        prima = Vita(b);
        a.Colpisci(0.1);
        Controlla("Il colpo dopo ancora toglie", Perso(b, prima, 1.0), 12f);

        // 10. Ritorno: A ferma 5,5 s, poi lo Scatto di 6 m; il Ritorno la riporta
        //     dov'era 5 s prima.
        Tp(b, PX + 1.5f, PZ + 10f);
        Tp(a, PX, PZ);
        Pausa(5.5);
        Atteso("Scatto prima del Ritorno", Prova(a, AbilityId.StaffDash), ErrorCode.None);
        Pausa(0.2);
        Vicino("Scatto, A a", a, PX + 6f, PZ);
        Atteso("Ritorno", Prova(a, AbilityId.StaffRecall), ErrorCode.None);
        Pausa(0.2);
        Vicino("Ritorno, A torna a", a, PX, PZ);

        // Si lascia tutto pulito.
        foreach (var s in new[] { a, b, c }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: le dodici abilita del bastone fanno cio' che devono");
        return ok;
    }

    // ---- 8. mangiare cura ------------------------------------------------------

    public static bool MangiareCura(string token, string host, int port)
    {
        Console.WriteLine("--- cibo: mangiare restituisce vita, e da sazi si rifiuta");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        s.Admin("clearinv");
        s.Admin("give Meat 5");
        if (!s.Attendi(() => s.Quanti(ItemType.Meat) >= 2, 10))
        {
            Console.WriteLine("  FALLITA: non sono riuscito a procurare il cibo");
            return false;
        }

        // Da integri il cibo non va sprecato: deve rifiutare.
        s.Mangia(ItemType.Meat);
        if (!s.Attendi(() => s.UltimoConsumo != null, 8))
        {
            Console.WriteLine("  FALLITA: nessuna risposta al primo tentativo");
            return false;
        }
        var daIntegro = s.UltimoConsumo;
        Console.WriteLine($"  da integro:  Success={daIntegro.Success}  \"{daIntegro.Message}\"");

        // Ora ferito: si scende a 40 con un danno, poi si mangia.
        s.Admin("sethp 40");
        if (!s.Attendi(() => false, 1.5)) { }

        int carnePrima = s.Quanti(ItemType.Meat);
        s.Mangia(ItemType.Meat);
        if (!s.Attendi(() => s.UltimoConsumo != null && s.UltimoConsumo != daIntegro, 8))
        {
            Console.WriteLine("  FALLITA: nessuna risposta al secondo tentativo");
            return false;
        }
        var daFerito = s.UltimoConsumo;
        s.Attendi(() => s.Quanti(ItemType.Meat) < carnePrima, 6);

        Console.WriteLine($"  da ferito:   Success={daFerito.Success}  \"{daFerito.Message}\"  vita={daFerito.Hp}" +
                          $"  carne {carnePrima} → {s.Quanti(ItemType.Meat)}");

        bool rifiutaDaIntegro = !daIntegro.Success;
        // 40 + 25 della carne, esatti: le sonde nascono con la rigenerazione
        // ferma (P4), che prima poteva cadere fra "sethp 40" e il pasto e dare
        // 66 (P2, log a14c-giro-1).
        bool curaDaFerito     = daFerito.Success && daFerito.Message == "+25 vita"
                                && daFerito.Hp == 65;
        bool consumata        = s.Quanti(ItemType.Meat) == carnePrima - 1;

        if (rifiutaDaIntegro && curaDaFerito && consumata)
        {
            Console.WriteLine("  OK: cura di quanto previsto e consuma una unita");
            return true;
        }
        if (!rifiutaDaIntegro) Console.WriteLine("  FALLITA: ha sprecato cibo su chi era gia in forze");
        if (!curaDaFerito)     Console.WriteLine("  FALLITA: la vita non e' salita di 25 come previsto");
        if (!consumata)        Console.WriteLine("  FALLITA: il cibo non e' stato consumato");
        return false;
    }

    // ---- 9. bauli: l'esemplare resta lo stesso ---------------------------------
    //
    // Il baule e' il primo posto dove un attrezzo passa di mano, ed e' li' che
    // rischia di tornare una riga qualunque d'inventario: dentro con la sua
    // usura, fuori nuovo di zecca. Con un pezzo unico sarebbe peggio — smetterebbe
    // di essere unico senza che nessuno se ne accorga.

    public static bool Bauli(string token, string host, int port)
    {
        Console.WriteLine("--- bauli: un'ascia usata esce com'e' entrata");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float BX = 60f, BZ = -300f;
        s.Admin("setfaction 2");
        s.Admin($"tp {BX.ToString(Inv)} {BZ.ToString(Inv)}");
        s.Admin("clearinv");
        s.Admin($"build Chest {BX.ToString(Inv)} {BZ.ToString(Inv)}");
        s.Admin("give Axe 1");
        s.Admin("give Stone 8");

        EntityState baule = null;
        if (!s.Attendi(() => (baule = s.PiuVicina(EntityType.Chest, BX, BZ)) != null &&
                             Dist(baule.X, baule.Z, BX, BZ) < 4f &&
                             s.Istanze.Values.Any(i => i.Tipo == ItemType.Axe) &&
                             s.Quanti(ItemType.Stone) == 8, 15))
        {
            Console.WriteLine("  FALLITA: preparazione non riuscita");
            return false;
        }

        var ascia = s.Istanze.First(i => i.Value.Tipo == ItemType.Axe);
        ulong idAscia = ascia.Key;
        int usuraPrima = ascia.Value.Usura;
        Console.WriteLine($"  ascia id={idAscia} usura {usuraPrima}");

        // --- deposito dell'esemplare
        s.SpostaNelBaule(baule.EntityId, ItemType.Axe, 1, idAscia, deposita: true);
        if (!s.Attendi(() => s.UltimoBaule != null, 10))
        { Console.WriteLine("  FALLITA: nessuna risposta al deposito"); return false; }

        var dentro = s.UltimoBaule.Items.FirstOrDefault(i => i.InstanceId == idAscia);
        bool uscitaDalloZaino = !s.Istanze.ContainsKey(idAscia);
        Console.WriteLine($"  dopo il deposito: nel baule {(dentro != null ? $"id={dentro.InstanceId} usura {dentro.Durability}" : "NON c'e'")}" +
                          $", nello zaino {(uscitaDalloZaino ? "non c'e' piu'" : "c'e' ancora")}");

        // --- deposito di una pila
        s.SpostaNelBaule(baule.EntityId, ItemType.Stone, 8, 0, deposita: true);
        s.Attendi(() => s.UltimoBaule != null && s.UltimoBaule.Items.Any(i => i.Type == ItemType.Stone), 10);
        var pietre = s.UltimoBaule?.Items.FirstOrDefault(i => i.Type == ItemType.Stone);

        // --- ripresa dell'esemplare
        s.SpostaNelBaule(baule.EntityId, ItemType.Axe, 1, idAscia, deposita: false);
        if (!s.Attendi(() => s.Istanze.ContainsKey(idAscia), 10))
        { Console.WriteLine("  FALLITA: l'ascia non e' tornata nello zaino"); return false; }

        int usuraDopo = s.Istanze[idAscia].Usura;
        Console.WriteLine($"  ripresa:  id={idAscia} usura {usuraDopo} (era {usuraPrima}); pietre nel baule: {pietre?.Count ?? 0}");

        bool depositata  = dentro != null && dentro.Durability == usuraPrima;
        bool stessaAscia = usuraDopo == usuraPrima;
        bool pilaOk      = pietre != null && pietre.Count == 8;

        if (depositata && uscitaDalloZaino && stessaAscia && pilaOk)
        {
            Console.WriteLine("  OK: stesso esemplare all'andata e al ritorno, e le pile si spostano intere");
            return true;
        }
        if (!depositata)       Console.WriteLine("  FALLITA: l'ascia non e' entrata nel baule con la sua usura");
        if (!uscitaDalloZaino) Console.WriteLine("  FALLITA: l'ascia risulta ancora nello zaino: duplicata");
        if (!stessaAscia)      Console.WriteLine("  FALLITA: e' tornata un'ascia diversa");
        if (!pilaOk)           Console.WriteLine("  FALLITA: la pila di pietre non si e' spostata intera");
        return false;
    }

    // ---- 10. l'orto si semina e si esaurisce ----------------------------------
    //
    // Il seme era un vicolo cieco: due punti del codice lo davano, zero lo
    // usavano. Un oggetto che si accumula e non serve a niente non e un premio.

    public static bool Agricoltura(string token, string host, int port)
    {
        Console.WriteLine("--- orto: si semina, rende, e si esaurisce");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        if (!s.Attendi(() => s.Ricette.Length > 0, 10))
        { Console.WriteLine("  FALLITA: catalogo non arrivato"); return false; }

        const float OX = -60f, OZ = -320f;
        s.Admin("setfaction 2");
        s.Admin($"tp {OX.ToString(Inv)} {OZ.ToString(Inv)}");
        s.Admin("clearinv");
        s.Admin($"build FarmPlot {OX.ToString(Inv)} {OZ.ToString(Inv)}");

        EntityState orto = null;
        if (!s.Attendi(() => (orto = s.PiuVicina(EntityType.FarmPlot, OX, OZ)) != null &&
                             Dist(orto.X, orto.Z, OX, OZ) < 4f, 12))
        { Console.WriteLine("  FALLITA: l'orto non e' comparso"); return false; }

        // Un orto piantato d'ufficio non passa dalla ricetta, quindi nasce senza
        // semine: e' esattamente il caso "a riposo" che vogliamo provare.
        int semineIniziali = (int)orto.Extra2;
        Console.WriteLine($"  orto creato: semine {semineIniziali}");

        // A10: un orto a riposo non rende. La quota alla fazione va a zero, cosi'
        // un raccolto sbagliato resterebbe nell'orto, dove la sonda lo vede,
        // invece di finire a caso nel granaio.
        s.Comando(120, CommandType.SetSplit, MessagePack.MessagePackSerializer.Serialize(
            new SetSplitCommand { EntityId = orto.EntityId, FactionPercent = 0 }));
        if (!s.Attendi(() => { var o = s.PiuVicina(EntityType.FarmPlot, OX, OZ); return o != null && (int)o.Extra3 == 0; }, 8))
        { Console.WriteLine("  FALLITA: la quota alla fazione dell'orto non e' scesa a zero"); return false; }
        for (int i = 0; i < 3; i++)
        {
            s.Admin("produci");
            s.Attendi(() => false, 1.0);
        }
        var riposo = s.PiuVicina(EntityType.FarmPlot, OX, OZ);
        int resoARiposo = riposo != null ? (int)riposo.Extra1 : -1;
        Console.WriteLine($"  a riposo, dopo tre giri di produzione: raccolti {resoARiposo} (atteso 0)");
        if (semineIniziali == 0 && resoARiposo != 0)
        { Console.WriteLine("  FALLITA: un orto senza semina ha prodotto"); return false; }

        s.Admin("give Crop 4");
        if (!s.Attendi(() => s.Quanti(ItemType.Crop) == 4, 10))
        { Console.WriteLine("  FALLITA: non ho ottenuto i raccolti da seminare"); return false; }

        // Semina: il gather su un orto a riposo semina invece di raccogliere.
        s.Raccogli(orto.EntityId);

        // Un orto rimasto a riposo ha il tempo gia' scaduto: appena seminato
        // rende subito, al tick dopo, e una semina si trasforma in raccolto.
        // Per questo si contano le semine piu' il raccolto maturo.
        bool seminato = s.Attendi(() =>
        {
            var o = s.PiuVicina(EntityType.FarmPlot, OX, OZ);
            return o != null && (int)o.Extra2 + (int)o.Extra1 >= 4;
        }, 15);

        var dopo = s.PiuVicina(EntityType.FarmPlot, OX, OZ);
        int semineDopo = dopo != null ? (int)dopo.Extra2 + (int)dopo.Extra1 : -1;
        int raccoltiRimasti = s.Quanti(ItemType.Crop);

        Console.WriteLine($"  dopo la semina: semine {(dopo != null ? (int)dopo.Extra2 : -1)} e raccolti maturi {(dopo != null ? (int)dopo.Extra1 : -1)}, raccolti in zaino {raccoltiRimasti}");

        bool semineSalite = semineDopo >= 4;
        bool raccoltiSpesi = raccoltiRimasti == 0;

        // Seminato, invece, rende: un raccolto al giro, che costa una semina.
        // E' anche la controprova che il "produci" di sopra funzionava.
        s.Admin("produci");
        bool rende = s.Attendi(() =>
        {
            var o = s.PiuVicina(EntityType.FarmPlot, OX, OZ);
            return o != null && (int)o.Extra1 >= 1 && (int)o.Extra2 == semineDopo - 1;
        }, 8);
        var reso = s.PiuVicina(EntityType.FarmPlot, OX, OZ);
        Console.WriteLine($"  seminato, dopo un giro: raccolti {(reso != null ? (int)reso.Extra1 : -1)}, semine {(reso != null ? (int)reso.Extra2 : -1)}");

        if (seminato && semineSalite && raccoltiSpesi && rende)
        {
            Console.WriteLine("  OK: a riposo non rende, seminato si' e consuma una semina");
            return true;
        }
        if (!semineSalite)  Console.WriteLine("  FALLITA: le semine non sono aumentate");
        if (!raccoltiSpesi) Console.WriteLine("  FALLITA: i raccolti non sono stati consumati");
        if (!rende)         Console.WriteLine("  FALLITA: l'orto seminato non ha reso, o non ha consumato una semina");
        return false;
    }

    // ---- 11. i depositi accettano solo cio che gli spetta ----------------------

    public static bool Depositi(string token, string host, int port)
    {
        Console.WriteLine("--- depositi: nel granaio il cibo, nella torre l'acqua");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float DX = 140f, DZ = 340f;
        s.Admin("setfaction 2");
        s.Admin($"tp {DX.ToString(Inv)} {DZ.ToString(Inv)}");
        s.Admin("clearinv");
        s.Admin($"build Granary {DX.ToString(Inv)} {DZ.ToString(Inv)}");
        s.Admin("give Meat 6");
        s.Admin("give Stone 6");

        EntityState granaio = null;
        if (!s.Attendi(() => (granaio = s.PiuVicina(EntityType.Granary, DX, DZ)) != null &&
                             Dist(granaio.X, granaio.Z, DX, DZ) < 4f &&
                             s.Quanti(ItemType.Meat) == 6 && s.Quanti(ItemType.Stone) == 6, 15))
        { Console.WriteLine("  FALLITA: preparazione non riuscita"); return false; }

        // La pietra non e cibo: deve essere rifiutata, e con una spiegazione.
        s.SpostaNelBaule(granaio.EntityId, ItemType.Stone, 6, 0, deposita: true);
        if (!s.Attendi(() => s.UltimoBaule != null, 10))
        { Console.WriteLine("  FALLITA: nessuna risposta al deposito sbagliato"); return false; }
        var rifiuto = s.UltimoBaule;
        Console.WriteLine($"  pietra nel granaio: \"{rifiuto.Message}\"  (pietre in zaino {s.Quanti(ItemType.Stone)})");

        // La carne si.
        s.SpostaNelBaule(granaio.EntityId, ItemType.Meat, 4, 0, deposita: true);
        if (!s.Attendi(() => s.UltimoBaule != null && s.UltimoBaule.Items.Any(i => i.Type == ItemType.Meat), 10))
        { Console.WriteLine("  FALLITA: la carne non e' entrata"); return false; }
        var carneDentro = s.UltimoBaule.Items.First(i => i.Type == ItemType.Meat);
        Console.WriteLine($"  carne nel granaio: {carneDentro.Count}  (in zaino {s.Quanti(ItemType.Meat)})");

        // E si riprende.
        s.SpostaNelBaule(granaio.EntityId, ItemType.Meat, 2, 0, deposita: false);
        s.Attendi(() => s.Quanti(ItemType.Meat) >= 4, 10);
        Console.WriteLine($"  dopo il prelievo di 2: in zaino {s.Quanti(ItemType.Meat)}");

        bool pietraRespinta = s.Quanti(ItemType.Stone) == 6 &&
                              !string.IsNullOrEmpty(rifiuto.Message);
        bool carneEntrata   = carneDentro.Count == 4 && s.Quanti(ItemType.Meat) >= 4;

        if (pietraRespinta && carneEntrata)
        {
            Console.WriteLine("  OK: accetta il cibo, respinge il resto, e restituisce");
            return true;
        }
        if (!pietraRespinta) Console.WriteLine("  FALLITA: ha accettato la pietra nel granaio");
        if (!carneEntrata)   Console.WriteLine("  FALLITA: la carne non ha fatto andata e ritorno");
        return false;
    }

    // ---- 12. costruzioni per combinazione --------------------------------------

    public static bool Combinazioni(string token, string host, int port)
    {
        Console.WriteLine("--- combinazioni: due banchi diventano un tavolo da costruzione");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float CX = 320f, CZ = 120f;
        s.Admin("setfaction 2");
        s.Admin($"tp {CX.ToString(Inv)} {CZ.ToString(Inv)}");
        s.Admin($"build Workbench {(CX + 2f).ToString(Inv)} {CZ.ToString(Inv)}");
        s.Admin($"build Workbench {(CX - 2f).ToString(Inv)} {CZ.ToString(Inv)}");
        s.Attendi(() => false, 0.8);

        if (!s.Attendi(() => s.Mondo.Values.Count(e => e.Type == EntityType.Workbench &&
                                                       Dist(e.X, e.Z, CX, CZ) < 6f) >= 2, 15))
        { Console.WriteLine("  FALLITA: i due banchi non sono comparsi"); return false; }

        Console.WriteLine("  due banchi in posizione");
        s.Combina(EntityType.ConstructorTable, CX, CZ);

        EntityState tavolo = null;
        bool nato = s.Attendi(() => (tavolo = s.PiuVicina(EntityType.ConstructorTable, CX, CZ)) != null &&
                                    Dist(tavolo.X, tavolo.Z, CX, CZ) < 16f, 20);

        int banchiRimasti = s.Mondo.Values.Count(e => e.Type == EntityType.Workbench &&
                                                      Dist(e.X, e.Z, CX, CZ) < 6f);
        Console.WriteLine($"  esito: tavolo {(nato ? "creato" : "NON creato")}, banchi rimasti li' {banchiRimasti}");

        // I banchi devono sparire: una combinazione che non consuma gli
        // ingredienti sarebbe un modo di fabbricare tavoli dal nulla.
        if (!(nato && banchiRimasti == 0))
        {
            if (!nato)             Console.WriteLine("  FALLITA: la combinazione non ha prodotto niente");
            if (banchiRimasti > 0) Console.WriteLine("  FALLITA: i banchi non sono stati consumati");
            return false;
        }
        Console.WriteLine("  il tavolo c'e' e i banchi sono stati consumati");

        // --- quattro orti fanno una fattoria, e la fattoria e' un'altra cosa
        const float FX = 260f, FZ = 200f;
        s.Admin($"tp {FX.ToString(Inv)} {FZ.ToString(Inv)}");
        for (int i = 0; i < 4; i++)
            s.Admin($"build FarmPlot {(FX + i * 2f).ToString(Inv)} {FZ.ToString(Inv)}");
        s.Attendi(() => false, 1.2);

        if (!s.Attendi(() => s.Mondo.Values.Count(e => e.Type == EntityType.FarmPlot &&
                                                       Dist(e.X, e.Z, FX, FZ) < 10f) >= 4, 15))
        { Console.WriteLine("  FALLITA: i quattro orti non sono comparsi"); return false; }

        s.Combina(EntityType.Farm, FX, FZ);

        EntityState fattoria = null;
        bool fatta = s.Attendi(() => (fattoria = s.PiuVicina(EntityType.Farm, FX, FZ)) != null &&
                                     Dist(fattoria.X, fattoria.Z, FX, FZ) < 16f, 20);
        int ortiRimasti = s.Mondo.Values.Count(e => e.Type == EntityType.FarmPlot &&
                                                    Dist(e.X, e.Z, FX, FZ) < 10f);

        Console.WriteLine($"  quattro orti → fattoria: {(fatta ? "creata" : "NON creata")}, orti rimasti {ortiRimasti}");

        if (fatta && ortiRimasti == 0)
        { Console.WriteLine("  OK: entrambe le combinazioni funzionano"); return true; }
        if (!fatta)            Console.WriteLine("  FALLITA: la fattoria non e' stata creata");
        if (ortiRimasti > 0)   Console.WriteLine("  FALLITA: gli orti non sono stati consumati");
        return false;
    }

    // ---- 13. la terra si consuma e se lo ricorda -------------------------------
    //
    // Portato dal ramo phase0-persistence. La cicatrice si vedeva ma non costava
    // niente: il terreno cambiava forma e il mondo restava ricco come prima.

    public static bool TerraSiConsuma(string token, string host, int port)
    {
        Console.WriteLine("--- terra: inaridirla la impoverisce, e il mondo se lo ricorda");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        if (!s.Attendi(() => s.UltimaVitalita != null, 12))
        { Console.WriteLine("  FALLITA: la mappa di vitalita' non e' arrivata all'ingresso"); return false; }

        long prima = s.VitalitaTotale();
        int chunk = s.UltimaVitalita.Vitality.Length;
        Console.WriteLine($"  all'ingresso: {chunk} chunk, vitalita' totale {prima}");

        // Lo spawn della fazione 1: terra per definizione, dato che i giocatori
        // ci compaiono. Un punto scelto a caso sarebbe quasi sempre oceano —
        // 840 chunk su 1024 sono acqua — e l'oceano non si inaridisce, quindi la
        // prova fallirebbe senza che ci sia niente di rotto.
        const float TX = -400f, TZ = -400f;
        s.Admin($"tp {TX.ToString(Inv)} {TZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, TX, TZ) < 3f, 8))
        { Console.WriteLine("  FALLITA: non arrivata sul punto"); return false; }

        s.Admin("blight 80 0.5");
        bool scesa = s.Attendi(() => s.VitalitaTotale() < prima, 12);
        long dopo = s.VitalitaTotale();

        Console.WriteLine($"  dopo l'inaridimento: {dopo}  (differenza {dopo - prima})");

        if (!scesa)
        {
            Console.WriteLine("  FALLITA: la vitalita' non e' scesa");
            return false;
        }
        if (chunk != 1024)
        {
            Console.WriteLine($"  FALLITA: attesi 1024 chunk, ricevuti {chunk}");
            return false;
        }
        Console.WriteLine("  OK: la terra si consuma e il mondo lo comunica");
        return true;
    }

    // ---- 14. morire costa ------------------------------------------------------
    //
    // Fino a ieri si rinasceva con lo zaino intatto. In un gioco dove il PvP e'
    // conquista era la scelta piu' forte del progetto, presa senza volerlo.

    // ---- segno di prova --------------------------------------------------------
    //
    // Sul server delle prove ogni sonda nasce col segno di prova: lupi e
    // cinghiali normali non la vedono. Prima le belve dell'isola centrale
    // uccidevano le sonde a caso, e le prove fallivano per i lupi invece che
    // per la regola (backlog P1 e P1b). Qui si controlla che il segno ci sia e
    // che funzioni, e che togliendolo un lupo torni ad attaccare: altrimenti
    // le prove che vogliono una belva vera (B1, prima A12) non potrebbero farlo.

    public static bool SegnoDiProva(string token, string host, int port)
    {
        Console.WriteLine("--- segno di prova: le belve normali non vedono le sonde, finche' il segno c'e'");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        float Vita() { lock (s.Mondo) return s.Mondo.TryGetValue(s.Id, out var e) ? e.Extra0 : -1f; }

        const float PX = 310f, PZ = -290f;
        s.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, PX, PZ) < 2f, 8))
        { Console.WriteLine("  FALLITA: teletrasporto non arrivato"); return false; }
        s.Cammina(0f, 0f, 0.1);

        string segno = s.ChiediAdmin("segnoprova", "segno di prova: ");
        if (segno != "si") { Console.WriteLine($"  FALLITA: la sonda non nasce col segno (risposta: {segno ?? "nessuna"})"); return false; }

        s.Admin("sethp 1000");
        s.Attendi(() => false, 0.5);
        float piena = Vita();

        s.Admin("spawn wolf");
        EntityState lupo = null;
        s.Attendi(() =>
        {
            lupo = s.PiuVicina(EntityType.Wolf, s.X + 2f, s.Z);
            return lupo != null && Dist(lupo.X, lupo.Z, s.X + 2f, s.Z) < 1f;
        }, 5);
        if (lupo == null || Dist(lupo.X, lupo.Z, s.X + 2f, s.Z) >= 1f)
        { Console.WriteLine("  FALLITA: il lupo d'ufficio non e' comparso accanto alla sonda"); return false; }
        ulong idLupo = lupo.EntityId;

        bool ok = true;
        try
        {
            // Col segno: dieci secondi accanto a un lupo, nessun morso. Il lupo
            // vaga: ogni due secondi la sonda gli si rimette a un metro, se no
            // "nessun morso" passerebbe anche perche' se n'e' andato.
            float minima = piena, lontano = 0f;
            for (int i = 0; i < 5; i++)
            {
                EntityState l;
                lock (s.Mondo) s.Mondo.TryGetValue(idLupo, out l);
                if (l != null)
                {
                    lontano = MathF.Max(lontano, Dist(l.X, l.Z, s.X, s.Z));
                    s.Admin($"tp {(l.X + 1f).ToString(Inv)} {l.Z.ToString(Inv)}");
                }
                s.Attendi(() => { minima = MathF.Min(minima, Vita()); return false; }, 2);
            }
            Console.WriteLine($"  col segno: vita {piena} -> minima {minima} in 10 secondi accanto al lupo " +
                              $"(al piu' {lontano:F1} m prima di riavvicinarsi)");
            if (minima < piena) { Console.WriteLine("  FALLITA: il lupo ha morso una sonda col segno"); ok = false; }

            // Senza segno: il lupo deve attaccare. In quei dieci secondi il lupo
            // ha vagato per la sua tana (fino a 32 metri, oltre i 15 della
            // caccia): la sonda gli si rimette accanto (giro 2 del 5 novembre).
            if (s.ChiediAdmin("segnoprova no", "segno di prova: ") != "no")
            { Console.WriteLine("  FALLITA: il segno non si toglie"); return false; }
            EntityState oraLupo;
            lock (s.Mondo) s.Mondo.TryGetValue(idLupo, out oraLupo);
            if (oraLupo != null)
            {
                Console.WriteLine($"  il lupo ora e' a {Dist(oraLupo.X, oraLupo.Z, s.X, s.Z):F1} m: la sonda gli va accanto");
                s.Admin($"tp {(oraLupo.X + 1f).ToString(Inv)} {oraLupo.Z.ToString(Inv)}");
            }
            bool morsa = s.Attendi(() => Vita() < piena, 10);
            Console.WriteLine($"  senza segno: vita {Vita()}");
            if (!morsa) { Console.WriteLine("  FALLITA: senza segno il lupo non ha attaccato"); ok = false; }
        }
        finally
        {
            s.ChiediAdmin("segnoprova si", "segno di prova: ");
            s.Admin($"remove {idLupo}");
            s.Admin("sethp 1000");
            s.Attendi(() => false, 0.5);
        }

        if (ok) Console.WriteLine("  OK: col segno il lupo lascia stare la sonda, senza la morde");
        return ok;
    }

    public static bool MorireCosta(string token, string host, int port)
    {
        Console.WriteLine("--- morte: si perde quello che si porta");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float MX = 300f, MZ = -300f;
        s.Admin("setfaction 4");
        s.Admin($"tp {MX.ToString(Inv)} {MZ.ToString(Inv)}");
        s.Admin("clearinv");
        s.Admin("give Wood 30");
        s.Admin("give Stone 30");
        s.Admin("give Axe 1");

        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == 30 && s.Quanti(ItemType.Stone) == 30 &&
                             s.Istanze.Values.Any(i => i.Tipo == ItemType.Axe) &&
                             Dist(s.X, s.Z, MX, MZ) < 3f, 15))
        { Console.WriteLine("  FALLITA: preparazione non riuscita"); return false; }

        Console.WriteLine($"  prima: legno {s.Quanti(ItemType.Wood)}, pietra {s.Quanti(ItemType.Stone)}, " +
                          $"asce {s.Istanze.Values.Count(i => i.Tipo == ItemType.Axe)}");

        s.Admin("kill");

        bool svuotato = s.Attendi(() => s.Quanti(ItemType.Wood) == 0 &&
                                        s.Quanti(ItemType.Stone) == 0 &&
                                        !s.Istanze.Values.Any(i => i.Tipo == ItemType.Axe), 20);

        Console.WriteLine($"  dopo:  legno {s.Quanti(ItemType.Wood)}, pietra {s.Quanti(ItemType.Stone)}, " +
                          $"asce {s.Istanze.Values.Count(i => i.Tipo == ItemType.Axe)}");

        // Parte della roba deve essere finita a terra, non essere sparita tutta:
        // "non e' detto che caschi" non vuol dire "non casca mai".
        int aTerra = s.Mondo.Values.Count(e => e.Type == EntityType.DroppedItem &&
                                               Dist(e.X, e.Z, MX, MZ) < 12f);
        Console.WriteLine($"  oggetti a terra vicino al punto di morte: {aTerra}");

        if (!svuotato)
        {
            Console.WriteLine("  FALLITA: lo zaino non si e' svuotato morendo");
            return false;
        }
        Console.WriteLine("  OK: morire svuota lo zaino" +
                          (aTerra > 0 ? " e qualcosa resta a terra" : " (stavolta non e' caduto niente: e' possibile)"));
        return true;
    }

    // ---- avvisi sugli unici --------------------------------------------------
    //
    // Decisione di Tommaso (5 novembre, backlog A13): quando un unico si
    // ottiene, si perde, passa di mano o va distrutto, tutti i collegati lo
    // trovano nel registro. Due sonde: chi lo ottiene e lo butta, e l'altra che
    // lo raccoglie e lo distrugge; ognuna deve ricevere ogni avviso, anche
    // quelli che non la riguardano. In fondo l'unico distrutto si riottiene: e
    // la promessa scritta nell'avviso.
    //
    // Gli unici si danno e si buttano col comando admin "unico": il rituale li
    // da a caso, e la morte li butta a terra o li distrugge a caso.

    public static bool AvvisiSugliUnici(string token, string tokenAltro, string host, int port)
    {
        Console.WriteLine("--- avvisi sugli unici: ottenuto, perso, passato di mano, distrutto, a tutti");

        using var s = new Sonda(token, host, port);
        using var o = new Sonda(tokenAltro, host, port);
        if (!s.AttendiPronta() || !o.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = 360f, PZ = -300f;
        s.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        o.Admin($"tp {(PX + 12f).ToString(Inv)} {PZ.ToString(Inv)}");
        if (!s.Attendi(() => { o.Poll(); return Dist(s.X, s.Z, PX, PZ) < 2f && Dist(o.X, o.Z, PX + 12f, PZ) < 2f; }, 8))
        { Console.WriteLine("  FALLITA: teletrasporto non arrivato"); return false; }
        s.Cammina(0f, 0f, 0.1);
        s.Admin("clearinv");
        o.Admin("clearinv");
        s.Attendi(() => { o.Poll(); return false; }, 0.5);

        int Conta(Sonda x, WorldEventKind k) { lock (x.Eventi) return x.Eventi.Count(e => e.Kind == k); }
        bool ok = true;

        // I nomi con cui il server chiama le due sonde (backlog A13b): negli
        // avvisi "ottenuto" e "passato di mano" ci va quello di chi lo ottiene,
        // e mai quello di chi l'aveva prima.
        string nomeS = s.ChiediAdmin("unico chi", "unico: ");
        string nomeO = o.ChiediAdmin("unico chi", "unico: ");
        if (string.IsNullOrWhiteSpace(nomeS) || string.IsNullOrWhiteSpace(nomeO) || nomeS == nomeO)
        { Console.WriteLine($"  FALLITA: nomi delle sonde non validi ('{nomeS}', '{nomeO}')"); return false; }
        Console.WriteLine($"  sonde: '{nomeS}' e '{nomeO}'");

        // Aspetta che il conteggio di quel tipo cresca per tutte e due, e dice
        // il testo arrivato. Con <deve> il testo deve contenere quel nome; ogni
        // nome di <maiNomi> non deve esserci (se non e' parte del nome atteso).
        bool ArrivatoATutti(string passo, WorldEventKind k, int primaS, int primaO,
                            string deve = null, params string[] maiNomi)
        {
            bool arrivato = s.Attendi(() => { o.Poll(); return Conta(s, k) > primaS && Conta(o, k) > primaO; }, 6);
            string testo, testoO;
            lock (s.Eventi) testo = s.Eventi.LastOrDefault(e => e.Kind == k)?.Text ?? "(niente)";
            lock (o.Eventi) testoO = o.Eventi.LastOrDefault(e => e.Kind == k)?.Text ?? "(niente)";
            Console.WriteLine($"  {passo}: {k} a chi lo fa={Conta(s, k) > primaS}, all'altro={Conta(o, k) > primaO} — \"{testo}\"");
            if (!arrivato) { Console.WriteLine($"  FALLITA ({passo}): l'avviso non e' arrivato a tutti"); return false; }
            bool bene = true;
            if (testo != testoO)
            { Console.WriteLine($"  FALLITA ({passo}): le due sonde hanno letto testi diversi (\"{testoO}\")"); bene = false; }
            if (deve != null && !testo.Contains(deve))
            { Console.WriteLine($"  FALLITA ({passo}): manca il nome di chi lo ottiene, '{deve}'"); bene = false; }
            foreach (var n in maiNomi)
                if ((deve == null || !deve.Contains(n)) && testo.Contains(n))
                { Console.WriteLine($"  FALLITA ({passo}): c'e' il nome '{n}', che non ci deve essere"); bene = false; }
            return bene;
        }

        // 1. ottenuto
        int os0 = Conta(s, WorldEventKind.UniqueObtained), oo0 = Conta(o, WorldEventKind.UniqueObtained);
        var dato = s.ChiediAdmin("unico dai", "unico: ");
        if (dato == null || dato == "nessuno")
        { Console.WriteLine($"  FALLITA: nessun unico libero da dare (risposta '{dato}')"); return false; }
        string id = dato.Split(' ')[0];
        Console.WriteLine($"  dato l'unico {dato}");
        ok &= ArrivatoATutti("ottenuto", WorldEventKind.UniqueObtained, os0, oo0, nomeS, nomeO);
        string diS = s.ChiediAdmin($"unico stato {id}", "unico: ");

        // 2. perso: a terra, a quattro metri dalla sonda
        int ls0 = Conta(s, WorldEventKind.UniqueLost), lo0 = Conta(o, WorldEventKind.UniqueLost);
        var aTerra = s.ChiediAdmin("unico butta", "unico: ");
        var pezzi = aTerra?.Split(' ');
        // "a terra <entita> <x> <z>"
        if (pezzi == null || pezzi.Length < 5 || pezzi[0] != "a")
        { Console.WriteLine($"  FALLITA: l'unico non e' stato buttato (risposta '{aTerra}')"); return false; }
        float bx = float.Parse(pezzi[3], Inv), bz = float.Parse(pezzi[4], Inv);
        ok &= ArrivatoATutti("perso", WorldEventKind.UniqueLost, ls0, lo0, null, nomeS, nomeO);

        // 3. passato di mano: l'altra sonda ci passa sopra e lo raccoglie
        int hs0 = Conta(s, WorldEventKind.UniqueChangedHands), ho0 = Conta(o, WorldEventKind.UniqueChangedHands);
        o.Admin($"tp {bx.ToString(Inv)} {bz.ToString(Inv)}");
        ok &= ArrivatoATutti("passato di mano", WorldEventKind.UniqueChangedHands, hs0, ho0, nomeO, nomeS);
        string diO = o.ChiediAdmin($"unico stato {id}", "unico: ");
        if (diO == null || diO == "libero" || diO == diS)
        {
            Console.WriteLine($"  FALLITA: nel registro l'unico non e' passato all'altra (prima '{diS}', ora '{diO}')");
            ok = false;
        }

        // 4. distrutto: l'altra si svuota lo zaino
        int ds0 = Conta(s, WorldEventKind.UniqueDestroyed), do0 = Conta(o, WorldEventKind.UniqueDestroyed);
        o.Admin("clearinv");
        ok &= ArrivatoATutti("distrutto", WorldEventKind.UniqueDestroyed, ds0, do0, null, nomeS, nomeO);
        string dopo = s.ChiediAdmin($"unico stato {id}", "unico: ");
        if (dopo != "libero")
        { Console.WriteLine($"  FALLITA: distrutto ma non e' tornato libero ('{dopo}')"); ok = false; }

        // 5. e ora si riottiene, proprio quello
        int rs0 = Conta(s, WorldEventKind.UniqueObtained), ro0 = Conta(o, WorldEventKind.UniqueObtained);
        var ridato = s.ChiediAdmin($"unico dai {id}", "unico: ");
        if (ridato == null || !ridato.StartsWith(id + " "))
        { Console.WriteLine($"  FALLITA: l'unico distrutto non si riottiene (risposta '{ridato}')"); ok = false; }
        else ok &= ArrivatoATutti("riottenuto", WorldEventKind.UniqueObtained, rs0, ro0, nomeS, nomeO);

        // Pulizia: le prove dopo trovano il catalogo libero come all'inizio.
        s.Admin("clearinv");
        s.Attendi(() => { o.Poll(); return false; }, 0.5);

        if (ok) Console.WriteLine("  OK: ogni passaggio dell'unico arriva a tutti col nome giusto, e il distrutto torna disponibile");
        return ok;
    }

    // ---- a terra contro le creature ---------------------------------------------
    //
    // Decisione di Tommaso (5 novembre, backlog B1, che annulla A12): contro
    // qualunque creatura non si muore, si va a terra 30 secondi e ci si rialza
    // con meta' vita dove si e' caduti. Lo zaino resta sempre: anche sull'isola
    // centrale, anche per l'orda e per gli Echi, dove con A12 si perdeva. Il
    // costo e' il 10% della durabilita' massima di cio' che si impugna: la
    // spada di pietra (55 usi) ne perde 6, lo scudo (80) ne perde 8.
    //
    // Quattro cadute, ognuna in un punto suo, come la prova di A12 che
    // sostituisce. Nella prima c'e' anche un'altra sonda accanto: il lupo,
    // mandata a terra la prima, passa a lei. E nella prima si aspetta che la
    // sonda si rialzi da sola; nelle altre la si rialza d'ufficio.
    //
    // La sonda ha un punto di vita, cosi' va a terra al primo colpo. Il segno di
    // prova si toglie solo per le belve normali: l'orda e gli Echi lo ignorano.

    public static bool ATerraControLeCreature(string token, string tokenAltro, string host, int port)
    {
        Console.WriteLine("--- a terra contro le creature: niente morte, zaino intatto, usura, e ci si rialza");

        using var s = new Sonda(token, host, port);
        using var o = new Sonda(tokenAltro, host, port);
        if (!s.AttendiPronta() || !o.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        ok &= ATerraPerUnaCreatura(s, o,    "lupo fuori dall'isola",          320f, -270f, "lupo");
        ok &= ATerraPerUnaCreatura(s, null, "lupo sull'isola centrale",       -25f,  -35f, "lupo");
        ok &= ATerraPerUnaCreatura(s, null, "Eco dell'orda fuori dall'isola", 335f, -285f, "orda");
        ok &= ATerraPerUnaCreatura(s, null, "Echi fuori dall'isola",          305f, -275f, "echi");
        if (ok) Console.WriteLine("  OK: contro le creature si va a terra, lo zaino resta, si paga in usura e ci si rialza");
        return ok;
    }

    /// Con <paramref name="altra"/> si prova anche che la belva passa a lei e
    /// che ci si rialza da soli dopo 30 secondi.
    static bool ATerraPerUnaCreatura(Sonda s, Sonda altra, string nome, float px, float pz, string chi)
    {
        void Gira() => altra?.Poll();

        s.Admin($"tp {px.ToString(Inv)} {pz.ToString(Inv)}");
        altra?.Admin($"tp {(px - 5f).ToString(Inv)} {pz.ToString(Inv)}");
        if (!s.Attendi(() => { Gira(); return Dist(s.X, s.Z, px, pz) < 2f && (altra == null || Dist(altra.X, altra.Z, px - 5f, pz) < 2f); }, 8))
        { Console.WriteLine($"  FALLITA ({nome}): teletrasporto non arrivato"); return false; }
        s.Cammina(0f, 0f, 0.1);
        altra?.Cammina(0f, 0f, 0.1);
        s.Admin("clearinv");
        s.Admin("give Wood 20");
        s.Admin("give StoneSword 1");
        s.Admin("give Shield 1");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == 20 && s.Quanti(ItemType.Shield) == 1 && s.Quanti(ItemType.StoneSword) == 1, 8))
        { Console.WriteLine($"  FALLITA ({nome}): preparazione dello zaino non riuscita (legno {s.Quanti(ItemType.Wood)})"); return false; }
        s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.Shield);
        s.Attendi(() => false, 0.3);
        string usuraPrima = s.ChiediAdmin("aterra usura", "a terra: ");
        if (usuraPrima != "usura StoneSword=55/55 Shield=80/80")
        { Console.WriteLine($"  FALLITA ({nome}): dotazione non pronta ('{usuraPrima}')"); return false; }
        s.Admin("sethp 1");
        s.Attendi(() => { Gira(); return false; }, 0.5);
        float cadeX = s.X, cadeZ = s.Z;

        ulong idBelva = 0;
        if (chi == "lupo" && s.ChiediAdmin("segnoprova no", "segno di prova: ") != "no")
        { Console.WriteLine($"  FALLITA ({nome}): il segno non si toglie"); return false; }

        bool ok = true;
        try
        {
            if (chi == "echi") s.Admin("echi evoca Common");
            else
            {
                // L'orda del santuario e' fatta di Echi (A1a4a2): "spawn orda"
                // fa nascere un Eco dell'orda.
                s.Admin(chi == "orda" ? "spawn orda" : "spawn wolf");
                var tipo = chi == "orda" ? EntityType.Echo : EntityType.Wolf;
                EntityState lupo = null;
                s.Attendi(() =>
                {
                    Gira();
                    lupo = s.PiuVicina(tipo, px + 2f, pz);
                    return lupo != null && Dist(lupo.X, lupo.Z, px + 2f, pz) < 1.5f;
                }, 5);
                // Chi e' dell'orda caccia subito: puo' essere gia' a qualche
                // metro quando la sonda lo vede.
                if (lupo != null && Dist(lupo.X, lupo.Z, px, pz) < 6f) idBelva = lupo.EntityId;
            }

            bool caduta = s.Attendi(() => { Gira(); return s.Stato(s.Id).ATerra; }, 20);
            var st = s.Stato(s.Id);
            if (!caduta)
            {
                Console.WriteLine($"  FALLITA ({nome}): la sonda non e' andata a terra in 20 secondi (vita {st.Vita}, morta {st.Morto})");
                return false;
            }
            // Un attimo per l'usura (si toglie a fine tick) e per i messaggi.
            s.Attendi(() => { Gira(); return false; }, 1.0);
            st = s.Stato(s.Id);
            string risposta = s.ChiediAdmin("aterra", "a terra: ");
            string usura = s.ChiediAdmin("aterra usura", "a terra: ");
            int legno = s.Quanti(ItemType.Wood);
            float spostata = Dist(s.X, s.Z, cadeX, cadeZ);
            Console.WriteLine($"  {nome}: a terra={st.ATerra}, morta={st.Morto}, vita {st.Vita}, secondi {st.Secondi} " +
                              $"(server: '{risposta}'), legno 20 -> {legno}, {usura}, spostata di {spostata:F1} m");
            if (st.Morto || st.Vita != 0f) { Console.WriteLine($"  FALLITA ({nome}): doveva essere a terra con zero vita, non morta"); ok = false; }
            if (st.Secondi < 25f || st.Secondi > 30f) { Console.WriteLine($"  FALLITA ({nome}): i secondi al rialzarsi non tornano"); ok = false; }
            if (legno != 20 || s.Quanti(ItemType.StoneSword) != 1 || s.Quanti(ItemType.Shield) != 1)
            { Console.WriteLine($"  FALLITA ({nome}): lo zaino doveva restare intatto"); ok = false; }
            if (usura != "usura StoneSword=49/55 Shield=72/80")
            { Console.WriteLine($"  FALLITA ({nome}): l'usura doveva essere il 10% del massimo (spada 49, scudo 72)"); ok = false; }
            if (spostata > 1.5f) { Console.WriteLine($"  FALLITA ({nome}): chi e' a terra non resta dove e' caduto"); ok = false; }

            if (altra != null)
            {
                // La belva passa all'altra sonda, appena le si toglie il segno.
                altra.ChiediAdmin("segnoprova no", "segno di prova: ");
                float vitaAltra = Vita(altra, altra.Id);
                bool morsa = s.Attendi(() => { Gira(); return Vita(altra, altra.Id) < vitaAltra; }, 12);
                var dopo = s.Stato(s.Id);
                Console.WriteLine($"  il lupo passa all'altra: morsa={morsa} (vita {vitaAltra} -> {Vita(altra, altra.Id)}); " +
                                  $"la prima resta a terra={dopo.ATerra} con vita {dopo.Vita}");
                if (!morsa) { Console.WriteLine($"  FALLITA ({nome}): il lupo non e' passato a chi e' in piedi"); ok = false; }
                if (!dopo.ATerra || dopo.Vita != 0f) { Console.WriteLine($"  FALLITA ({nome}): chi e' a terra e' stato toccato"); ok = false; }
                if (idBelva != 0) { s.Admin($"remove {idBelva}"); idBelva = 0; }
                altra.ChiediAdmin("segnoprova si", "segno di prova: ");
                altra.Admin("aterra rialza");
                altra.Admin("sethp 1000");

                // E ci si rialza da soli, dove si era caduti, con meta' vita.
                bool rialzata = s.Attendi(() => { Gira(); return !s.Stato(s.Id).ATerra; }, 35);
                s.Attendi(() => { Gira(); return false; }, 0.5);
                var su = s.Stato(s.Id);
                float spostataDopo = Dist(s.X, s.Z, cadeX, cadeZ);
                Console.WriteLine($"  dopo mezzo minuto: rialzata={rialzata}, vita {su.Vita}, morta={su.Morto}, " +
                                  $"spostata di {spostataDopo:F1} m, legno {s.Quanti(ItemType.Wood)}");
                // Si rialza a 50 esatti: con la rigenerazione ferma delle sonde
                // (P4) non cade piu' il punto in piu' del giro 1 di A14d (P3).
                if (!rialzata || su.Vita != 50f || su.Morto)
                { Console.WriteLine($"  FALLITA ({nome}): dopo 30 secondi doveva rialzarsi con 50 di vita"); ok = false; }
                if (spostataDopo > 1.5f) { Console.WriteLine($"  FALLITA ({nome}): non si e' rialzata dove era caduta"); ok = false; }
            }
        }
        finally
        {
            if (chi == "lupo") s.ChiediAdmin("segnoprova si", "segno di prova: ");
            if (idBelva != 0) s.Admin($"remove {idBelva}");
            // Un Eco dell'orda rimasto in vita terrebbe il santuario a riposo.
            if (chi == "orda") s.Admin("santuario orda uccidi");
            if (chi == "echi") s.Admin("echi uccidi");
            s.Attendi(() => { Gira(); return false; }, 0.3);
            s.Admin("aterra rialza");
            s.Admin("sethp 1000");
            s.Attendi(() => { Gira(); return false; }, 0.5);
        }
        return ok;
    }

    // ---- 15. carestia ----------------------------------------------------------
    //
    // Decisa da Tommaso al posto della fine del mondo del ramo: sotto il 5% la
    // terra non da piu niente, e i rituali non danno ne doni ne le conseguenze
    // solite. Si prova anche l'uscita, perche una carestia da cui non si esce
    // nemmeno d'ufficio lascerebbe il mondo di prova inservibile.
    //
    // Inizio e fine arrivano come evento del mondo a tutti i collegati: per
    // questo c'e' un secondo giocatore che guarda soltanto. Il numero della
    // vitalita' invece non deve arrivare a nessuno.

    public static bool Carestia(string token, string tokenOsservatore, string host, int port)
    {
        Console.WriteLine("--- carestia: sotto il 5% i rituali non danno niente, e lo sanno tutti");

        using var s = new Sonda(token, host, port);
        using var o = new Sonda(tokenOsservatore, host, port);
        if (!s.AttendiPronta() || !o.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        // L'altarino a nord del centro (A14l): SpawnDevWorld lo mette li'
        // con questo identificativo, a 55 metri dal centro.
        const ulong Sito = 20_005;
        const float RX = 2f, RZ = -55f;
        s.Admin($"tp {RX.ToString(Inv)} {RZ.ToString(Inv)}");
        s.Admin("give Crystal 1 Common");
        if (!s.Attendi(() => Dist(s.X, s.Z, RX, RZ) < 3f && s.Cristalli(CrystalType.Common) >= 1, 10))
        { Console.WriteLine("  FALLITA: preparazione non riuscita (posizione o cristallo)"); return false; }

        if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6))
        { Console.WriteLine("  FALLITA: il mondo di prova e' gia' in carestia, o lo stato non arriva"); return false; }

        s.Admin("setvitality 0.02");
        bool entrata = s.Attendi(() => s.UltimaPartita.InFamine, 6);
        // L'osservatore non gira la rete da solo: lo si fa girare qui.
        bool avvisati = s.Attendi(() => { o.Poll(); return s.HaEvento(WorldEventKind.FamineBegins)
                                                    && o.HaEvento(WorldEventKind.FamineBegins); }, 6);
        Console.WriteLine($"  dopo setvitality 0.02: carestia={s.UltimaPartita.InFamine}, " +
                          $"evento a chi l'ha causata={s.HaEvento(WorldEventKind.FamineBegins)}, " +
                          $"all'altro={o.HaEvento(WorldEventKind.FamineBegins)}");

        bool ok = true;
        if (!entrata) { Console.WriteLine("  FALLITA: la carestia non e' cominciata"); ok = false; }
        if (!avvisati) { Console.WriteLine("  FALLITA: l'evento d'inizio carestia non e' arrivato a tutti"); ok = false; }
        if (s.UltimaPartita.WorldVitality != 0f || (o.UltimaPartita != null && o.UltimaPartita.WorldVitality != 0f))
        { Console.WriteLine("  FALLITA: il numero della vitalita' arriva ai giocatori"); ok = false; }
        else
        {
            int prima = s.Cristalli(CrystalType.Common);
            s.Rituale(Sito, CrystalType.Common);
            if (!s.Attendi(() => s.UltimoRituale != null, 6))
            { Console.WriteLine("  FALLITA: nessuna risposta al rituale"); ok = false; }
            else
            {
                var r = s.UltimoRituale;
                s.Attendi(() => s.Cristalli(CrystalType.Common) < prima, 3);
                Console.WriteLine($"  rituale: accettato={r.Accepted}, dono='{r.Boon}', unico='{r.UniqueName}'");
                Console.WriteLine($"           esito='{r.Bane}', cristalli {prima} -> {s.Cristalli(CrystalType.Common)}");
                if (!r.Accepted) { Console.WriteLine("  FALLITA: in carestia il rituale si deve poter fare"); ok = false; }
                if (!string.IsNullOrEmpty(r.Boon) || !string.IsNullOrEmpty(r.UniqueName))
                { Console.WriteLine("  FALLITA: in carestia il rituale ha dato un dono"); ok = false; }
                if (s.Cristalli(CrystalType.Common) >= prima)
                { Console.WriteLine("  FALLITA: il cristallo non e' stato consumato"); ok = false; }
            }
        }

        // Si rimette la terra com'era, anche se qualcosa sopra e' fallito: le
        // prove che vengono dopo non devono girare in carestia. Il rituale ha
        // chiamato tre Eco, che non se ne vanno da soli: si tolgono.
        s.StatoEchi("uccidi");
        s.Admin("setvitality 1");
        bool uscita = s.Attendi(() => !s.UltimaPartita.InFamine, 6);
        bool avvisatiFine = s.Attendi(() => { o.Poll(); return s.HaEvento(WorldEventKind.FamineEnds)
                                                        && o.HaEvento(WorldEventKind.FamineEnds); }, 6);
        Console.WriteLine($"  dopo setvitality 1: carestia={s.UltimaPartita.InFamine}, " +
                          $"evento a chi l'ha causata={s.HaEvento(WorldEventKind.FamineEnds)}, " +
                          $"all'altro={o.HaEvento(WorldEventKind.FamineEnds)}");
        if (!uscita) { Console.WriteLine("  FALLITA: la carestia non e' finita riportando la terra al 100%"); ok = false; }
        if (!avvisatiFine) { Console.WriteLine("  FALLITA: l'evento di fine carestia non e' arrivato a tutti"); ok = false; }

        if (ok) Console.WriteLine("  OK: in carestia il rituale costa il cristallo e non da niente; tutti lo sanno; se ne esce");
        return ok;
    }

    // ---- 15a. gli Echi ---------------------------------------------------------
    //
    // Regole di Tommaso (backlog A1a4): un rituale in carestia chiama gli Echi
    // del grado del cristallo; cacciano prima chi ha celebrato, poi chiunque;
    // chi colpisce un grande si ritrova addosso i piccoli; non rinascono; il
    // cristallo lo lascia solo il grande. La sonda non sa combattere: il colpo
    // e le uccisioni passano dal comando admin "echi", che usa le stesse
    // funzioni del combattimento vero.

    /// Vero se un Eco e' a meno di r metri dalla sonda, fra quelli che vede.
    static bool EcoVicino(Sonda s, float r)
    {
        lock (s.Mondo)
            return s.Mondo.Values.Any(e => e.Type == EntityType.Echo && Dist(e.X, e.Z, s.X, s.Z) < r);
    }

    /// La vita della sonda, da quello che il server le mostra di se'.
    static int Vita(Sonda s, ulong id)
    {
        lock (s.Mondo) return s.Mondo.TryGetValue(id, out var e) ? (int)e.Extra0 : -1;
    }

    public static bool Echi(string token, string tokenOsservatore, string host, int port)
    {
        Console.WriteLine("--- echi: un rituale in carestia chiama gli Echi, che cacciano chi ha celebrato");

        using var s = new Sonda(token, host, port);
        using var o = new Sonda(tokenOsservatore, host, port);
        if (!s.AttendiPronta() || !o.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const ulong Sito = 20_005;   // l'altarino a nord del centro (A14l)
        const float RX = 2f, RZ = -55f;

        // Si parte senza Echi: un giro precedente andato male potrebbe averne
        // lasciati.
        var stato = s.StatoEchi("uccidi");
        int altiPrima = Sonda.Numero(stato, "cristalli alti a terra");

        s.Admin($"tp {RX.ToString(Inv)} {RZ.ToString(Inv)}");
        s.Admin("give Crystal 1 Epic");
        o.Admin("tp 2 -75");
        if (!s.Attendi(() => { o.Poll(); return Dist(s.X, s.Z, RX, RZ) < 3f && Dist(o.X, o.Z, 2f, -75f) < 3f
                                               && s.Cristalli(CrystalType.Epic) >= 1; }, 10))
        { Console.WriteLine("  FALLITA: preparazione non riuscita (posizioni o cristallo)"); return false; }

        bool ok = true;
        s.Admin("setvitality 0.02");
        if (!s.Attendi(() => s.UltimaPartita != null && s.UltimaPartita.InFamine, 6))
        { Console.WriteLine("  FALLITA: la carestia non e' cominciata"); s.Admin("setvitality 1"); return false; }

        try
        {
            // --- il rituale chiama gli Echi dell'Epico. Chi ha celebrato se ne va
            // subito a 70 metri (entro i 150 dal sito): gli Eco nascono a 10-15
            // metri e corrono a 6,5 al secondo, restando li' sarebbe morto prima
            // della prova. L'osservatore resta a 20 dal sito, piu' vicino agli
            // Echi: devono andare dal primo. Dall'altarino a nord si scappa
            // verso il centro dell'isola, lontano dagli angoli del santuario.
            int vitaO = Vita(o, o.Id), vitaOMin = vitaO;
            s.Rituale(Sito, CrystalType.Epic);
            s.Admin("tp 2 15");
            if (!s.Attendi(() => s.UltimoRituale != null, 6))
            { Console.WriteLine("  FALLITA: nessuna risposta al rituale"); return false; }
            var r = s.UltimoRituale;
            Console.WriteLine($"  rituale Epico: accettato={r.Accepted}, dono='{r.Boon}', esito='{r.Bane}'");
            if (!r.Accepted || !string.IsNullOrEmpty(r.Boon))
            { Console.WriteLine("  FALLITA: in carestia il rituale va accettato e non da' doni"); ok = false; }
            if (r.Bane == null || !r.Bane.Contains("arrivando"))
            { Console.WriteLine("  FALLITA: il rito non avvisa che qualcosa arriva"); ok = false; }

            stato = s.StatoEchi();
            Console.WriteLine($"  dopo il rituale: {Sonda.Descrivi(stato)}");
            if (Sonda.Numero(stato, "eco") != 6 || Sonda.Numero(stato, "vaganti") != 2
                || Sonda.Numero(stato, "divoratori") != 1 || Sonda.Numero(stato, "araldi") != 0
                || Sonda.Numero(stato, "con cristallo") != 1)
            { Console.WriteLine("  FALLITA: per un Epico servono 6 Eco, 2 Vaganti e 1 Divoratore col cristallo"); ok = false; }

            // --- prima chi ha celebrato. La vita dell'osservatore si segue per
            // tutta l'attesa: se morisse, rinascerebbe a 100 e non si vedrebbe.
            bool raggiunta = s.Attendi(() =>
            {
                o.Poll();
                int v = Vita(o, o.Id);
                if (v >= 0) vitaOMin = Math.Min(vitaOMin, v);
                return EcoVicino(s, 4f);
            }, 20);
            Console.WriteLine($"  chi ha celebrato, a 70 metri: raggiunto dagli Eco={raggiunta} (e' in {s.X:F0}, {s.Z:F0}); " +
                              $"vita dell'osservatore {vitaO}, al minimo {vitaOMin}");
            if (!raggiunta) { Console.WriteLine("  FALLITA: gli Eco non hanno inseguito chi ha celebrato"); ok = false; }
            if (vitaO > 0 && vitaOMin < vitaO)
            { Console.WriteLine("  FALLITA: gli Echi hanno attaccato l'osservatore prima di chi ha celebrato"); ok = false; }

            // L'osservatore si allontana prima che gli Echi tornino al sito, e
            // chi ha celebrato scappa oltre i 150 metri: lo dimenticano.
            // L'osservatore va a 64 metri dal sito, verso ovest: oltre
            // l'altarino c'e' il mare, e la strada fra il sito e chi e' scappato
            // resta a piu' di 45 metri (gli Echi vedono a 30).
            o.Admin("tp -45 -10");
            s.Admin("tp 300 300");
            // Smettono subito di cacciare, ma i Vaganti tornano al sito a 3,5
            // metri al secondo: si aspetta che siano tutti a casa, cosi' tutti
            // i piccoli stanno entro 30 metri dal Divoratore.
            bool calmi = false, aCasa = false;
            for (int i = 0; i < 40 && !(calmi && aCasa); i++)
            {
                s.Attendi(() => { o.Poll(); return false; }, 1.0);
                stato = s.StatoEchi();
                calmi = Sonda.Numero(stato, "a caccia") == 0;
                aCasa = Sonda.Numero(stato, "fuori casa") == 0;
            }
            Console.WriteLine($"  scappati tutti e due: {Sonda.Descrivi(stato)}");
            if (!calmi) { Console.WriteLine("  FALLITA: gli Echi cacciano ancora senza nessuno vicino"); ok = false; }
            if (!aCasa) { Console.WriteLine("  FALLITA: gli Echi non sono tornati al sito"); ok = false; }

            // --- i piccoli difendono i grandi: l'osservatore, a 60 metri dal
            // sito e fuori dalla vista di tutti, colpisce il Divoratore.
            o.StatoEchi("colpisci");
            o.Attendi(() => false, 0.5);
            stato = o.StatoEchi();
            int aCaccia = Sonda.Numero(stato, "a caccia");
            bool difeso = o.Attendi(() => EcoVicino(o, 4f), 20);
            Console.WriteLine($"  colpito il Divoratore da lontano: a caccia {aCaccia} su 9, " +
                              $"Eco addosso a chi ha colpito={difeso}");
            if (aCaccia != 9) { Console.WriteLine("  FALLITA: non tutti i piccoli vicini difendono il grande"); ok = false; }
            if (!difeso) { Console.WriteLine("  FALLITA: gli Eco non sono arrivati addosso a chi ha colpito"); ok = false; }
            o.Admin("tp 2 -250");

            // --- muoiono, non rinascono, e il Divoratore lascia il cristallo
            stato = s.StatoEchi("uccidi");
            s.Attendi(() => false, 2.5);
            stato = s.StatoEchi();
            int alti = Sonda.Numero(stato, "cristalli alti a terra");
            Console.WriteLine($"  uccisi tutti: {Sonda.Descrivi(stato)} (cristalli alti a terra prima {altiPrima})");
            if (Sonda.Numero(stato, "eco") + Sonda.Numero(stato, "vaganti") + Sonda.Numero(stato, "divoratori") != 0)
            { Console.WriteLine("  FALLITA: qualche Echo e' rinato"); ok = false; }
            if (alti != altiPrima + 1)
            { Console.WriteLine("  FALLITA: il Divoratore non ha lasciato il suo cristallo, o l'hanno lasciato altri"); ok = false; }
        }
        finally
        {
            // Le prove dopo non devono girare in carestia ne' con Echi in giro.
            s.StatoEchi("uccidi");
            s.Admin("setvitality 1");
            s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6);
        }

        if (ok) Console.WriteLine("  OK: gli Echi arrivano, cacciano chi ha celebrato, difendono il grande e lasciano il cristallo");
        return ok;
    }

    // ---- 15a. piu rituali fai, piu rischi --------------------------------------
    //
    // Decisione di Tommaso (backlog A1c): il dono vale sempre lo stesso, ma chi
    // ha fatto tanti rituali ha piu' probabilita' di un conto, e di un conto
    // grave. Un tiro solo non dice niente di una probabilita': il comando admin
    // "rischiorituali" tira l'esito vero duemila volte, con gli stessi dadi, per
    // chi e' al primo rituale e per chi ne ha fatti quaranta. Poi si controlla
    // che il contatore salga con un rituale vero.

    /// Le quattro cifre di una risposta di "rischiorituali": solo dono, dono e
    /// conseguenza, solo conseguenza, gravi. Null se la risposta non arriva.
    static int[] Rischio(Sonda s, string grado, int fatti)
    {
        var r = s.ChiediAdmin($"rischiorituali {grado} {fatti} 2000", "rischio: ");
        if (r == null) return null;
        int Cifra(string nome)
        {
            int i = r.IndexOf(nome + " ", StringComparison.Ordinal);
            if (i < 0) return -1;
            var resto = r[(i + nome.Length + 1)..];
            int fine = resto.IndexOf(',');
            return int.TryParse(fine < 0 ? resto : resto[..fine], out int v) ? v : -1;
        }
        return new[] { Cifra("solo dono"), Cifra("dono e conseguenza"), Cifra("solo conseguenza"), Cifra("gravi"), Cifra("niente") };
    }

    public static bool RitualiERischio(string token, string host, int port)
    {
        Console.WriteLine("--- rituali e rischio: chi ne ha fatti tanti paga piu' spesso, e piu' caro");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;

        // Atteso (MetaStrada 20, tetto 95): Comune 20% di conti al primo
        // rituale, 70% al quarantesimo, gravi da 0 a 27% dei conti; Epico da 55%
        // a 82%, gravi da 25% a 58%. Si lascia un margine di 4 punti al caso.
        // Torna l'esito "niente" (A14m1): ne' dono ne' conto, cioe' (1 - dono) x
        // (1 - conto): Comune 15% x 80% = 12% al primo rituale, Epico 35% x 45%
        // = 16%.
        foreach (var (grado, contoPrima, contoDopo, nientePrima) in new[] { ("Common", 20, 70, 12), ("Epic", 55, 82, 16) })
        {
            var prima = Rischio(s, grado, 0);
            var dopo  = Rischio(s, grado, 40);
            if (prima == null || dopo == null || prima.Contains(-1) || dopo.Contains(-1))
            { Console.WriteLine($"  FALLITA: {grado}, nessuna risposta leggibile a rischiorituali"); ok = false; continue; }

            int ContoPct(int[] v) => (int)Math.Round(100.0 * (v[1] + v[2]) / 2000);
            int GraviPct(int[] v) => (int)Math.Round(100.0 * v[3] / 2000);
            Console.WriteLine($"  {grado}, al primo rituale: solo dono {prima[0]}, entrambi {prima[1]}, " +
                              $"solo conto {prima[2]}, gravi {prima[3]} (conto {ContoPct(prima)}%)");
            Console.WriteLine($"  {grado}, dopo 40 rituali: solo dono {dopo[0]}, entrambi {dopo[1]}, " +
                              $"solo conto {dopo[2]}, gravi {dopo[3]} (conto {ContoPct(dopo)}%)");

            if (Math.Abs(ContoPct(prima) - contoPrima) > 4 || Math.Abs(ContoPct(dopo) - contoDopo) > 4)
            { Console.WriteLine($"  FALLITA: {grado}, conto atteso {contoPrima}% e {contoDopo}%"); ok = false; }
            if (dopo[1] + dopo[2] <= prima[1] + prima[2])
            { Console.WriteLine($"  FALLITA: {grado}, dopo 40 rituali i conti non sono aumentati"); ok = false; }
            if (dopo[3] <= prima[3] || GraviPct(dopo) < GraviPct(prima) + 10)
            { Console.WriteLine($"  FALLITA: {grado}, dopo 40 rituali i conti gravi non sono aumentati abbastanza"); ok = false; }
            if (dopo[0] >= prima[0])
            { Console.WriteLine($"  FALLITA: {grado}, dopo 40 rituali si esce puliti quanto prima"); ok = false; }
            if (grado == "Common" && prima[3] != 0)
            { Console.WriteLine("  FALLITA: un Comune al primo rituale non deve mai avere un conto grave"); ok = false; }

            int NientePct(int[] v) => (int)Math.Round(100.0 * v[4] / 2000);
            Console.WriteLine($"  {grado}, niente: {prima[4]} al primo rituale ({NientePct(prima)}%), {dopo[4]} dopo 40 ({NientePct(dopo)}%)");
            if (Math.Abs(NientePct(prima) - nientePrima) > 4)
            { Console.WriteLine($"  FALLITA: {grado}, esito niente atteso circa {nientePrima}% al primo rituale"); ok = false; }
            if (prima[0] + prima[1] + prima[2] + prima[4] != 2000)
            { Console.WriteLine($"  FALLITA: {grado}, le quattro uscite non fanno 2000"); ok = false; }
            if (dopo[4] >= prima[4])
            { Console.WriteLine($"  FALLITA: {grado}, dopo 40 rituali esce niente quanto prima"); ok = false; }
        }

        // Il contatore vero: si parte da 3, un rituale Comune all'altarino a nord del
        // centro lo porta a 4.
        const ulong Sito = 20_005;
        const float RX = 2f, RZ = -55f;
        int partenza = s.RitualiFatti(3);
        s.Admin($"tp {RX.ToString(Inv)} {RZ.ToString(Inv)}");
        s.Admin("give Crystal 1 Common");
        if (partenza != 3)
        { Console.WriteLine($"  FALLITA: il contatore non si fissa (risposta {partenza})"); return false; }
        if (!s.Attendi(() => Dist(s.X, s.Z, RX, RZ) < 3f && s.Cristalli(CrystalType.Common) >= 1, 10))
        { Console.WriteLine("  FALLITA: preparazione non riuscita (posizione o cristallo)"); return false; }
        if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6))
        { Console.WriteLine("  FALLITA: il mondo di prova e' in carestia, il rituale non tirerebbe l'esito"); return false; }

        s.Rituale(Sito, CrystalType.Common);
        if (!s.Attendi(() => s.UltimoRituale != null, 6) || !s.UltimoRituale.Accepted)
        { Console.WriteLine($"  FALLITA: rituale non accettato ({s.UltimoRituale?.Refusal})"); return false; }
        int dopoRito = s.RitualiFatti();
        Console.WriteLine($"  rituale vero: dono='{s.UltimoRituale.Boon}', conto='{s.UltimoRituale.Bane}', " +
                          $"rituali fatti 3 -> {dopoRito}");
        if (dopoRito != 4) { Console.WriteLine("  FALLITA: il rituale non ha contato"); ok = false; }

        if (ok) Console.WriteLine("  OK: piu' rituali alle spalle, piu' conti e piu' gravi; il contatore sale");
        return ok;
    }

    // ---- 15a2. gli altarini ----------------------------------------------------
    //
    // Decisione di Tommaso (A14l, decisioni/abilita.md sezione 8): i rituali che
    // non sono la riparazione si fanno su sette altarini fissi, quattro sulle
    // isole intermedie e tre sull'isola centrale fuori dal santuario. Il cerchio
    // unico al centro esatto non c'e' piu'. Il comando del rituale dice se si
    // celebra su un oggetto: un oggetto che non si ha viene rifiutato prima di
    // consumare il cristallo.

    static readonly (ulong Id, float X, float Z)[] AltariniAttesi =
    {
        (20_001, -224f, -224f), (20_002, 224f, -224f), (20_003, -224f, 224f), (20_004, 224f, 224f),
        (20_005, 0f, -55f), (20_006, -55f, 0f), (20_007, 55f, 0f),
    };

    public static bool Altarini(string token, string host, int port)
    {
        Console.WriteLine("--- altarini: sette siti fissi, niente cerchio al centro, l'oggetto nel comando");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }

        bool Vicino(float x, float z) =>
            s.Attendi(() => Dist(s.X, s.Z, x, z) < 3f, 10);
        EntityState SitoVisto(ulong id)
        {
            lock (s.Mondo) return s.Mondo.TryGetValue(id, out var e) && e.Type == EntityType.RitualSite ? e : null;
        }

        // 1. ognuno dei sette al suo posto
        int trovati = 0;
        foreach (var (id, x, z) in AltariniAttesi)
        {
            s.Admin($"tp {(x + 2f).ToString(Inv)} {z.ToString(Inv)}");
            if (!Vicino(x + 2f, z)) { Male($"teletrasporto vicino all'altarino {id} non riuscito"); continue; }
            EntityState visto = null;
            s.Attendi(() => (visto = SitoVisto(id)) != null, 5);
            if (visto == null) { Male($"l'altarino {id} non si vede da due metri"); continue; }
            if (Dist(visto.X, visto.Z, x, z) > 0.5f) { Male($"l'altarino {id} e' in ({visto.X:F0}, {visto.Z:F0}), atteso ({x:F0}, {z:F0})"); continue; }
            trovati++;
        }
        Console.WriteLine($"  altarini al loro posto: {trovati} su {AltariniAttesi.Length}");

        // 2. al centro esatto non c'e' piu' niente, e il vecchio id viene rifiutato
        s.Admin("tp 2 0");
        if (!Vicino(2f, 0f)) Male("teletrasporto al centro non riuscito");
        s.Attendi(() => false, 1.0);
        if (SitoVisto(20_000) != null) Male("il vecchio cerchio al centro c'e' ancora");
        s.Admin("give Crystal 2 Common");
        s.Attendi(() => s.Cristalli(CrystalType.Common) >= 2, 5);
        int c0 = s.Cristalli(CrystalType.Common);
        s.Rituale(20_000, CrystalType.Common);
        if (!s.Attendi(() => s.UltimoRituale != null, 6)) Male("nessuna risposta al rituale sul vecchio cerchio");
        else
        {
            Console.WriteLine($"  rituale sul vecchio cerchio: accettato={s.UltimoRituale.Accepted}, rifiuto='{s.UltimoRituale.Refusal}'");
            if (s.UltimoRituale.Accepted) Male("il vecchio cerchio al centro accetta ancora rituali");
        }

        // 3. su un altarino delle isole intermedie, con un oggetto che non si ha:
        //    rifiutato, e il cristallo resta.
        var (pid, px, pz) = AltariniAttesi[0];
        s.Admin($"tp {(px + 2f).ToString(Inv)} {pz.ToString(Inv)}");
        if (!Vicino(px + 2f, pz)) { Male("teletrasporto all'altarino di nord-ovest non riuscito"); return false; }
        if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6))
        { Male("il mondo di prova e' in carestia"); return false; }
        s.Rituale(pid, CrystalType.Common, 987_654_321UL);
        if (!s.Attendi(() => s.UltimoRituale != null, 6)) Male("nessuna risposta al rituale con un oggetto che non si ha");
        else
        {
            s.Attendi(() => false, 0.5);
            Console.WriteLine($"  rituale su un oggetto che non si ha: accettato={s.UltimoRituale.Accepted}, " +
                              $"rifiuto='{s.UltimoRituale.Refusal}', cristalli {c0} -> {s.Cristalli(CrystalType.Common)}");
            if (s.UltimoRituale.Accepted) Male("accettato un rituale su un oggetto che non si ha");
            if (s.Cristalli(CrystalType.Common) != c0) Male("il cristallo e' stato consumato da un rituale rifiutato");
        }

        // 4. con un oggetto vero, nello zaino: accettato, il cristallo si consuma
        s.Admin("give StoneSword 1");
        ulong spada = 0;
        s.Attendi(() =>
        {
            lock (s.Zaino) spada = s.Istanze.Where(kv => kv.Value.Tipo == ItemType.StoneSword).Select(kv => kv.Key).FirstOrDefault();
            return spada != 0;
        }, 5);
        if (spada == 0) Male("la spada di pietra non e' arrivata nello zaino");
        else
        {
            s.Rituale(pid, CrystalType.Common, spada);
            if (!s.Attendi(() => s.UltimoRituale != null, 6)) Male("nessuna risposta al rituale sulla spada");
            else
            {
                s.Attendi(() => s.Cristalli(CrystalType.Common) < c0, 3);
                var r = s.UltimoRituale;
                Console.WriteLine($"  rituale sulla spada all'altarino {pid}: accettato={r.Accepted} ({r.Refusal}), " +
                                  $"dono='{r.Boon}', conto='{r.Bane}', cristalli {c0} -> {s.Cristalli(CrystalType.Common)}");
                if (!r.Accepted) Male("rifiutato un rituale su un altarino delle isole intermedie con un oggetto che si ha");
                if (s.Cristalli(CrystalType.Common) >= c0) Male("il cristallo non e' stato consumato");
            }
        }

        if (ok) Console.WriteLine("  OK: sette altarini al loro posto, il centro e' vuoto, l'oggetto del comando si controlla");
        return ok;
    }

    // ---- 15a3. il tiro nuovo: il dono ------------------------------------------
    //
    // Decisione di Tommaso (A14m1, decisioni/abilita.md sezione 8): dono e conto
    // si tirano separati e, se non esce nessuno dei due, non succede niente. Il
    // dono non e' piu' una statistica per sempre: con un oggetto sotto il grado
    // del cristallo, 6 volte su 10 sale di grado e 4 su 10 sblocca un'abilita'
    // della sua famiglia di quel grado; gia' di quel grado, sempre un'abilita';
    // armature e scudo solo il grado; sopra il grado, dono vuoto. Col solo
    // cristallo, un'abilita' della classe principale del grado del cristallo.
    // I dadi li fissa "tirorituale", che c'e' solo sul server delle prove.

    public static bool TiroNuovo(string token, string host, int port)
    {
        Console.WriteLine("--- tiro nuovo: niente, dono sull'oggetto e sulla classe, niente statistiche per sempre");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
        void Pausa(double secondi) => s.Attendi(() => false, secondi);

        const ulong Sito = 20_001;
        const float AX = -222f, AZ = -224f;
        s.Admin($"tp {AX.ToString(Inv)} {AZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, AX, AZ) < 3f, 10)) { Male("teletrasporto all'altarino non riuscito"); return false; }
        if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6))
        { Male("il mondo di prova e' in carestia, il rituale non tirerebbe l'esito"); return false; }
        s.Admin("clearinv");
        s.Admin("abilita azzera");
        Pausa(0.6);

        string Tiro(string esito, string sale) => s.ChiediAdmin($"tirorituale {esito} {sale}", "tirorituale: ");
        if (Tiro("niente", "caso") == null) { Male("il comando tirorituale non risponde"); return false; }

        HashSet<AbilityId> Sbloccate() =>
            (s.Abilita?.Unlocked ?? Array.Empty<AbilityProgress>()).Select(u => u.Id).ToHashSet();
        byte Grado(ulong id) { lock (s.Zaino) return s.GradiIstanze.TryGetValue(id, out var g) ? g : (byte)255; }
        ulong Dai(string cosa)
        {
            var r = s.ChiediAdmin($"dai {cosa}", "dai: ") ?? "";
            int i = r.IndexOf("id=", StringComparison.Ordinal);
            ulong id = i >= 0 && ulong.TryParse(r[(i + 3)..].Split(',')[0], out var v) ? v : 0;
            if (id == 0) Male($"dai {cosa}: risposta '{r}'");
            else s.Attendi(() => Grado(id) != 255, 5);
            return id;
        }
        // Un rituale: dà il cristallo, celebra, aspetta l'esito e un attimo per
        // lo zaino e le abilita'.
        RitualResultMsg Rito(ulong oggetto, CrystalType g, string cosa)
        {
            int c0 = s.Cristalli(g);
            s.Admin($"give Crystal 1 {g}");
            s.Attendi(() => s.Cristalli(g) > c0, 5);
            s.Rituale(Sito, g, oggetto);
            if (!s.Attendi(() => s.UltimoRituale != null, 6)) { Male($"{cosa}: nessuna risposta al rituale"); return null; }
            Pausa(0.5);
            var r = s.UltimoRituale;
            Console.WriteLine($"  {cosa}: accettato={r.Accepted} ({r.Refusal}), dono='{r.Boon}', conto='{r.Bane}'");
            if (!r.Accepted) { Male($"{cosa}: rituale rifiutato"); return null; }
            return r;
        }
        // Un rituale che deve sbloccare una e una sola abilita' fra quelle attese.
        void UnaNuova(ulong oggetto, CrystalType g, string cosa, Func<AbilityId, bool> attesa)
        {
            var prima = Sbloccate();
            var r = Rito(oggetto, g, cosa);
            if (r == null) return;
            s.Attendi(() => Sbloccate().Count > prima.Count, 3);
            var nuove = Sbloccate().Except(prima).ToArray();
            Console.WriteLine($"    nuove: {string.Join(",", nuove)}");
            if (nuove.Length != 1 || !attesa(nuove[0])) Male($"{cosa}: attesa una sola abilita' nuova del tipo giusto, viste {nuove.Length}");
            if (!r.Boon.StartsWith("Impari ")) Male($"{cosa}: il dono non dice cosa si e' imparato");
        }
        void Vuoto(ulong oggetto, CrystalType g, string cosa)
        {
            var prima = Sbloccate();
            var r = Rito(oggetto, g, cosa);
            if (r == null) return;
            if (!r.Boon.Contains("non trova niente")) Male($"{cosa}: atteso il dono vuoto");
            if (Sbloccate().Count != prima.Count) Male($"{cosa}: un dono vuoto ha sbloccato un'abilita'");
        }

        // 1. ne' dono ne' conto: non succede nulla
        {
            var prima = Sbloccate();
            var r = Rito(0, CrystalType.Common, "niente");
            if (r != null && (!r.Boon.Contains("Non succede nulla") || r.Bane.Length > 0)) Male("niente: atteso 'non succede nulla' e nessun conto");
            if (Sbloccate().Count != prima.Count) Male("niente: e' cambiato qualcosa nelle abilita'");
        }

        // 2. una spada Base con un Comune, dado sul grado: sale a Comune
        Tiro("dono", "grado");
        ulong spada = Dai("StoneSword base");
        if (spada != 0)
        {
            var r = Rito(spada, CrystalType.Common, "spada Base, sale di grado");
            if (Grado(spada) != (byte)Grade.Common) Male($"la spada doveva salire a Comune, e' a {Grado(spada)}");
            if (r != null && !r.Boon.Contains("Comune")) Male("il dono non dice il grado nuovo");

            // 3. gia' Comune: sempre un'abilita', anche col dado sul grado, mai due
            //    volte la stessa; finite le tre Comuni della spada, dono vuoto
            for (int i = 1; i <= 3; i++)
                UnaNuova(spada, CrystalType.Common, $"spada Comune, abilita' {i}",
                         a => AbilityIds.FamilyOf(a) == WeaponFamily.Sword && AbilityIds.GradeOf(a) == Grade.Common);
            Vuoto(spada, CrystalType.Common, "spada Comune con le tre Comuni gia' avute");
            if (Grado(spada) != (byte)Grade.Common) Male("la spada non doveva cambiare grado");
        }

        // 4. il 4 su 10: una lancia Base col dado sull'abilita' resta Base e da'
        //    una Comune della lancia; una spada di ferro Base, con le Comuni della
        //    spada gia' finite, sale di grado lo stesso
        Tiro("dono", "abilita");
        ulong lancia = Dai("WoodSpear base");
        if (lancia != 0)
        {
            UnaNuova(lancia, CrystalType.Common, "lancia Base, dado sull'abilita'",
                     a => AbilityIds.FamilyOf(a) == WeaponFamily.Spear && AbilityIds.GradeOf(a) == Grade.Common);
            if (Grado(lancia) != (byte)Grade.Base) Male("la lancia doveva restare Base");
        }
        ulong ferro = Dai("IronSword base");
        if (ferro != 0)
        {
            Rito(ferro, CrystalType.Common, "spada di ferro Base, niente abilita' da dare");
            if (Grado(ferro) != (byte)Grade.Common) Male($"la spada di ferro doveva salire a Comune, e' a {Grado(ferro)}");
        }

        // 5. un arco Raro con un Comune: sopra il grado del cristallo, dono vuoto
        Tiro("dono", "grado");
        ulong arco = Dai("Bow raro");
        if (arco != 0)
        {
            Vuoto(arco, CrystalType.Common, "arco Raro con un Comune");
            if (Grado(arco) != (byte)Grade.Rare) Male("l'arco Raro non doveva cambiare grado");
        }

        // 6. un cappuccio di cuoio Base: sale anche col dado sull'abilita' (le
        //    armature non ne hanno); gia' Comune, dono vuoto
        Tiro("dono", "abilita");
        ulong cappuccio = Dai("LeatherHood base");
        if (cappuccio != 0)
        {
            Rito(cappuccio, CrystalType.Common, "cappuccio Base");
            if (Grado(cappuccio) != (byte)Grade.Common) Male($"il cappuccio doveva salire a Comune, e' a {Grado(cappuccio)}");
            Vuoto(cappuccio, CrystalType.Common, "cappuccio gia' Comune");
        }

        // 7. col solo cristallo: una Comune della classe principale; il Mago non
        //    ha Rare: il primo dono Raro da Mago apre l'Adepto (A14p), il
        //    secondo e' vuoto
        Tiro("dono", "caso");
        s.ChiediAdmin("classe mago", "classe: ");
        s.ChiediAdmin("classe sblocca", "classe: ");
        Pausa(0.4);
        UnaNuova(0, CrystalType.Common, "solo cristallo Comune da Mago",
                 a => AbilityIds.ClassOf(a) == ClassId.Mage && AbilityIds.GradeOf(a) == Grade.Common);
        {
            var prima = Sbloccate();
            var r = Rito(0, CrystalType.Rare, "solo cristallo Raro da Mago, la prima volta");
            if (r != null && !r.Boon.Contains("Adepto dei Cristalli")) Male("il primo dono Raro da Mago doveva aprire l'Adepto");
            if (!s.Attendi(() => s.Abilita?.EvolutionsOpen?.Contains(ClassId.CrystalAdept) == true, 3))
                Male("dopo il dono l'Adepto non risulta aperto nello stato");
            if (Sbloccate().Count != prima.Count) Male("aprire l'Adepto non deve sbloccare abilita'");
        }
        Vuoto(0, CrystalType.Rare, "solo cristallo Raro da Mago, la seconda volta");

        // 8. solo il conto: niente dono, e il conto c'e'
        Tiro("conto", "caso");
        {
            var r = Rito(0, CrystalType.Common, "solo conto");
            if (r != null && (r.Boon.Length > 0 || r.Bane.Length == 0)) Male("solo conto: atteso un conto e nessun dono");
        }

        // 9. nessun dono di statistica per sempre, dopo tutti questi rituali
        Pausa(0.4);
        var perSempre = (s.Statistiche?.Modifiers ?? Array.Empty<StatModifierInfo>())
            .Where(m => m.Origin.StartsWith("rituale") && m.Percent > 0).ToArray();
        Console.WriteLine($"  modificatori positivi dai rituali: {perSempre.Length}");
        if (perSempre.Length > 0) Male("un rituale ha dato ancora una statistica");

        // Le prove dopo che usano questa sonda la trovano come prima: senza
        // classe, senza abilita' e con lo zaino vuoto.
        Tiro("caso", "caso");
        s.Admin("abilita azzera");
        s.Admin("clearinv");
        Pausa(0.5);
        if (ok) Console.WriteLine("  OK: niente, sale di grado, abilita' d'arma e di classe, dono vuoto quando non c'e' niente da dare");
        return ok;
    }

    // ---- 15a5. i Doni di Torak: il catalogo e la nascita ----------------------
    //
    // Decisione di Tommaso (decisioni/abilita.md sezioni 8 e 9, A14n1): col
    // cristallo Dono di Torak l'oggetto portato dev'essere gia' Epico, e diventa
    // il Dono del suo tipo se quel Dono e' libero e chi celebra non ne porta gia'
    // uno; se no il dono e' vuoto. Il registro conta quante volte un Dono passa
    // di mano. I dadi li fissa "tirorituale", che c'e' solo sul server delle prove.

    public static bool DoniDiTorak(string token, string altroToken, string host, int port)
    {
        Console.WriteLine("--- doni di torak: nascita da un oggetto Epico, uno solo a testa, passaggi di mano contati");

        using var s = new Sonda(token, host, port);
        using var o = new Sonda(altroToken, host, port);
        if (!s.AttendiPronta() || !o.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
        void Pausa(double secondi) => s.Attendi(() => false, secondi);

        const ulong Sito = 20_001;
        const float AX = -222f, AZ = -224f;
        s.Admin($"tp {AX.ToString(Inv)} {AZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, AX, AZ) < 3f, 10)) { Male("teletrasporto all'altarino non riuscito"); return false; }
        if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6))
        { Male("il mondo di prova e' in carestia, il rituale non tirerebbe l'esito"); return false; }
        s.Admin("clearinv");
        o.Admin("clearinv");
        Pausa(0.6);

        string Stato(Sonda chi) => chi.ChiediAdmin("unico stato 1", "unico: ") ?? "(nessuna risposta)";
        if (Stato(s) != "libero") { Male($"la Lama (Dono 1) non e' libera all'inizio: '{Stato(s)}'"); return false; }
        // Il contatore dei passaggi non si azzera quando il Dono torna libero
        // (A14n1): se una prova di prima ha fatto passare di mano la Lama
        // ("avvisi sugli unici" ne prende uno a caso), qui non parte da 0.
        // Si legge dallo stato dei Doni (A14n4) e si conta da li' (P7).
        if (!s.Attendi(() => s.Doni?.Uniques?.Any(u => u.Id == 1) == true, 5))
        { Male("lo stato dei Doni non e' arrivato: non so da quanti passaggi parte la Lama"); return false; }
        int passaggi0 = s.Doni.Uniques.First(u => u.Id == 1).TimesTaken;
        Console.WriteLine($"  la Lama libera parte da {passaggi0} passaggi");
        if (s.ChiediAdmin("tirorituale dono caso", "tirorituale: ") == null) { Male("il comando tirorituale non risponde"); return false; }

        byte Grado(ulong id) { lock (s.Zaino) return s.GradiIstanze.TryGetValue(id, out var g) ? g : (byte)255; }
        ulong Dai(string cosa)
        {
            var r = s.ChiediAdmin($"dai {cosa}", "dai: ") ?? "";
            int i = r.IndexOf("id=", StringComparison.Ordinal);
            ulong id = i >= 0 && ulong.TryParse(r[(i + 3)..].Split(',')[0], out var v) ? v : 0;
            if (id == 0) Male($"dai {cosa}: risposta '{r}'");
            else s.Attendi(() => Grado(id) != 255, 5);
            return id;
        }
        RitualResultMsg Rito(ulong oggetto, string cosa)
        {
            const CrystalType g = CrystalType.Precursor;
            int c0 = s.Cristalli(g);
            s.UltimoRituale = null;
            s.Admin($"give Crystal 1 {g}");
            s.Attendi(() => s.Cristalli(g) > c0, 5);
            s.Rituale(Sito, g, oggetto);
            if (!s.Attendi(() => s.UltimoRituale != null, 6)) { Male($"{cosa}: nessuna risposta al rituale"); return null; }
            Pausa(0.5);
            var r = s.UltimoRituale;
            Console.WriteLine($"  {cosa}: accettato={r.Accepted} ({r.Refusal}), dono='{r.Boon}', unico='{r.UniqueName}'");
            if (!r.Accepted) { Male($"{cosa}: rituale rifiutato"); return null; }
            return r;
        }
        void Vuoto(ulong oggetto, byte gradoAtteso, string cosa)
        {
            var r = Rito(oggetto, cosa);
            if (r == null) return;
            if (!r.Boon.Contains("non trova niente")) Male($"{cosa}: atteso il dono vuoto");
            if (Grado(oggetto) != gradoAtteso) Male($"{cosa}: l'oggetto e' cambiato di grado ({Grado(oggetto)})");
        }

        // 1. un arco Raro: non e' Epico, dono vuoto
        ulong arco = Dai("Bow raro");
        if (arco != 0) Vuoto(arco, (byte)Grade.Rare, "arco Raro col cristallo Dono di Torak");

        // 2. una spada di pietra Epica: diventa la Lama dell'Ultima Alba, la
        //    stessa spada, al grado massimo
        ulong spada = Dai("StoneSword epico");
        if (spada != 0)
        {
            var r = Rito(spada, "spada Epica, nasce il Dono");
            if (r != null && r.UniqueName != "Lama dell'Ultima Alba") Male($"atteso il nome della Lama, visto '{r.UniqueName}'");
            if (Grado(spada) != (byte)Grade.Torak) Male($"la spada doveva salire al grado massimo, e' a {Grado(spada)}");
            if (!Stato(s).StartsWith("di ")) Male($"nel registro la Lama non e' di nessuno: '{Stato(s)}'");
        }

        // 3. con la Lama in mano, una lancia Epica: dono vuoto (un solo Dono a testa)
        ulong lancia = Dai("IronSpear epico");
        if (lancia != 0) Vuoto(lancia, (byte)Grade.Epic, "lancia Epica con la Lama gia' in mano");

        // 4. passaggio di mano: la Lama a terra, l'altra sonda la raccoglie e
        //    il contatore sale a 1
        string diS = Stato(s);
        var aTerra = s.ChiediAdmin("unico butta", "unico: ");
        var pezzi = aTerra?.Split(' ');
        if (pezzi == null || pezzi.Length < 5 || pezzi[0] != "a") { Male($"la Lama non e' stata buttata ('{aTerra}')"); }
        else
        {
            float bx = float.Parse(pezzi[3], Inv), bz = float.Parse(pezzi[4], Inv);
            o.Admin($"tp {bx.ToString(Inv)} {bz.ToString(Inv)}");
            s.Attendi(() => Stato(s) != diS, 8);
            string diO = Stato(s);
            Console.WriteLine($"  registro: prima '{diS}', dopo la raccolta '{diO}'");
            if (!diO.StartsWith("di ") || diO == diS || !diO.EndsWith($" passaggi {passaggi0 + 1}"))
                Male($"il passaggio di mano non e' contato: '{diO}' (attesi {passaggi0 + 1} passaggi)");
            if (!diS.EndsWith($" passaggi {passaggi0}")) Male($"nascendo il contatore della Lama doveva restare a {passaggi0}: '{diS}'");

            // 5. la Lama e' dell'altra: una seconda spada Epica, ora che la sonda
            //    non porta Doni, da' un dono vuoto
            ulong seconda = Dai("IronSword epico");
            if (seconda != 0) Vuoto(seconda, (byte)Grade.Epic, "spada Epica con la Lama di un altro");
        }

        // Pulizia: la Lama torna libera e le prove dopo trovano il catalogo
        // libero, la sonda senza dadi fissati e lo zaino vuoto.
        o.Admin("clearinv");
        s.Admin("clearinv");
        s.ChiediAdmin("tirorituale caso caso caso", "tirorituale: ");
        Pausa(0.6);
        if (Stato(s) != "libero") Male($"dopo la pulizia la Lama non e' libera: '{Stato(s)}'");
        if (ok) Console.WriteLine("  OK: il Dono nasce solo da un oggetto Epico, uno a testa, e i passaggi di mano si contano");
        return ok;
    }

    // ---- 15a4. il tiro nuovo: i conti -----------------------------------------
    //
    // Decisione di Tommaso (A14m2, decisioni/abilita.md sezione 8): ogni conto
    // e' un malus su una statistica, anche quelle nuove delle armature. Comune
    // 5 minuti (grave 30), Raro 30 minuti (grave un giorno), Epico tre
    // settimane, Dono di Torak per sempre. L'Epico toglie anche il 10% di
    // vitalita' a tutta la terraferma, il Dono di Torak il 25%; il loro grave
    // aggiunge la cicatrice. Le durate sono in tempo di server acceso: passano
    // anche a giocatore scollegato. "orologio avanti" (solo server delle prove)
    // fa passare il tempo senza aspettarlo; "malus azzera" pulisce.

    public static bool ContiNuovi(string token, string tokenAltro, string host, int port)
    {
        Console.WriteLine("--- conti nuovi: durate a server acceso, vitalita' del mondo, cicatrice del grave");

        var s = new Sonda(token, host, port);
        try
        {
            if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

            bool ok = true;
            void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
            void Pausa(double secondi) => s.Attendi(() => false, secondi);

            const ulong Sito = 20_001;
            const float AX = -222f, AZ = -224f;
            void AllAltarino(Sonda q)
            {
                q.Admin($"tp {AX.ToString(Inv)} {AZ.ToString(Inv)}");
                q.Attendi(() => Dist(q.X, q.Z, AX, AZ) < 3f, 10);
            }
            AllAltarino(s);
            if (Dist(s.X, s.Z, AX, AZ) >= 3f) { Male("teletrasporto all'altarino non riuscito"); return false; }
            s.Admin("setvitality 1");
            if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine && ChunkPiuArido(s) == 255, 6))
            { Male("il mondo di prova non torna sano"); return false; }
            if (s.ChiediAdmin("malus azzera", "malus: ") == null) { Male("il comando malus non risponde"); return false; }

            StatModifierInfo[] Malus(Sonda q) => (q.Statistiche?.Modifiers ?? Array.Empty<StatModifierInfo>())
                .Where(m => m.Origin.StartsWith("rituale")).ToArray();
            RitualResultMsg Rito(CrystalType g, string grave, string cosa)
            {
                if (s.ChiediAdmin($"tirorituale conto caso {grave}", "tirorituale: ") == null)
                { Male($"{cosa}: tirorituale non risponde"); return null; }
                int c0 = s.Cristalli(g);
                s.Admin($"give Crystal 1 {g}");
                s.Attendi(() => s.Cristalli(g) > c0, 5);
                s.Rituale(Sito, g);
                if (!s.Attendi(() => s.UltimoRituale != null, 6)) { Male($"{cosa}: nessuna risposta al rituale"); return null; }
                Pausa(0.5);
                var r = s.UltimoRituale;
                Console.WriteLine($"  {cosa}: accettato={r.Accepted} ({r.Refusal}), dono='{r.Boon}', conto='{r.Bane}'");
                if (!r.Accepted) { Male($"{cosa}: rituale rifiutato"); return null; }
                return r;
            }
            long Orologio(Sonda q, string avanti = "")
            {
                var r = q.ChiediAdmin(("orologio " + avanti).Trim(), "orologio: acceso ");
                return r != null && long.TryParse(r.Split(' ')[0], out var v) ? v : -1;
            }

            // 1. durate e vitalita' del mondo, grado per grado, da un mondo sano
            //    e senza malus. Il chunk piu' arido dice di quanto e' scesa la
            //    terra: 255 e' sana, 0,90 fa 229-230, 0,75 fa 191.
            var casi = new (CrystalType G, string Grave, int Secondi, int AridoMin, int AridoMax, bool Cicatrice)[]
            {
                (CrystalType.Common,    "lieve", 300,       254, 255, false),
                (CrystalType.Common,    "grave", 1800,      254, 255, false),
                (CrystalType.Rare,      "lieve", 1800,      254, 255, false),
                (CrystalType.Rare,      "grave", 86400,     254, 255, false),
                (CrystalType.Epic,      "lieve", 1814400,   227, 232, false),
                (CrystalType.Epic,      "grave", 1814400,   0,   232, true),
                (CrystalType.Precursor, "lieve", -1,        189, 193, false),
                (CrystalType.Precursor, "grave", -1,        0,   193, true),
            };
            var raggi = new Dictionary<CrystalType, float>();
            uint UltimaCicatrice() { lock (s.Cicatrici) return s.Cicatrici.Count == 0 ? 0u : s.Cicatrici.Max(x => x.Id); }
            foreach (var c in casi)
            {
                string cosa = $"{c.G} {c.Grave}";
                s.ChiediAdmin("malus azzera", "malus: ");
                s.Admin("setvitality 1");
                s.Attendi(() => ChunkPiuArido(s) == 255 && Malus(s).Length == 0, 5);
                int chat0;
                lock (s.Chat) chat0 = s.Chat.Count;
                uint cic0 = UltimaCicatrice();

                var r = Rito(c.G, c.Grave, cosa);
                if (r == null) continue;
                if (c.Cicatrice)
                {
                    // T3f: il raggio della cicatrice nuova, come la vede il client.
                    s.Attendi(() => UltimaCicatrice() > cic0, 4);
                    TerrainScar nuova;
                    lock (s.Cicatrici) nuova = s.Cicatrici.Where(x => x.Id > cic0).OrderBy(x => x.Id).LastOrDefault();
                    if (nuova == null) Male($"{cosa}: la cicatrice non e' arrivata alla sonda");
                    else
                    {
                        raggi[c.G] = nuova.Radius;
                        Console.WriteLine($"    cicatrice {nuova.Id}: raggio {nuova.Radius:F0} m");
                    }
                }
                bool cala = c.AridoMax < 254;
                if (cala) s.Attendi(() => ChunkPiuArido(s) <= c.AridoMax, 4);
                s.Attendi(() => Malus(s).Length > 0, 3);
                var m = Malus(s);
                int arido = ChunkPiuArido(s);
                bool annuncio;
                lock (s.Chat) annuncio = s.Chat.Skip(chat0).Any(t => t.Contains("ha tolto vita a tutta la terra"));
                Console.WriteLine($"    malus: {string.Join(", ", m.Select(x => $"{x.Stat} {x.Percent}% {x.SecondsLeft}s"))}; " +
                                  $"chunk piu' arido {arido}/255; annuncio a tutti={annuncio}");

                if (m.Length != 1) Male($"{cosa}: atteso un malus, visti {m.Length}");
                else
                {
                    if (m[0].Percent >= 0) Male($"{cosa}: il malus non e' negativo");
                    bool durata = c.Secondi < 0 ? m[0].SecondsLeft == -1
                                                : m[0].SecondsLeft <= c.Secondi && m[0].SecondsLeft >= c.Secondi - 3;
                    if (!durata) Male($"{cosa}: durata attesa {c.Secondi} s, vista {m[0].SecondsLeft} s");
                }
                if (arido < c.AridoMin || arido > c.AridoMax)
                    Male($"{cosa}: chunk piu' arido atteso fra {c.AridoMin} e {c.AridoMax}, visto {arido}");
                if (cala != annuncio) Male(cala ? $"{cosa}: nessun annuncio della terra ferita" : $"{cosa}: annuncio senza ragione");
                if (cala != r.Bane.Contains("Tutta la terra perde")) Male($"{cosa}: il conto non dice (o dice a torto) della terra");
                bool cicatrice = r.Bane.Contains("voragine") || r.Bane.Contains("annerisce");
                if (cicatrice != c.Cicatrice) Male(c.Cicatrice ? $"{cosa}: manca la cicatrice del grave" : $"{cosa}: cicatrice senza grave alto");
            }

            // T3f: il grado massimo ferisce una zona grande il doppio. Con la
            // formula di prima l'Epico va da 26 a 37 m e il Dono di Torak da 38
            // a 57: raddoppiato, da 76 a 114. Che sia solo "piu' larga
            // dell'Epico" era vero anche prima, quindi si guarda la forbice.
            if (raggi.TryGetValue(CrystalType.Epic, out var rEpico) && raggi.TryGetValue(CrystalType.Precursor, out var rDono))
            {
                Console.WriteLine($"  cicatrici: Epico {rEpico:F0} m, Dono di Torak {rDono:F0} m");
                if (rEpico < 26f || rEpico > 37f) Male($"la cicatrice Epica ({rEpico:F0} m) e' fuori da 26-37 m: e' cambiata anche lei");
                if (rDono <= rEpico) Male("la cicatrice del Dono di Torak non e' piu' larga di quella Epica");
                if (rDono < 76f || rDono > 114f) Male($"la cicatrice del Dono di Torak ({rDono:F0} m) e' fuori da 76-114 m: non e' il doppio");
            }
            else Male("mancano i raggi delle cicatrici Epica e del Dono di Torak");

            // 2. le statistiche nuove delle armature: in sedici conti Comuni
            //    almeno una delle tre esce (non succede una volta su duemila).
            s.ChiediAdmin("malus azzera", "malus: ");
            Pausa(0.3);
            var viste = new HashSet<StatKind>();
            for (int i = 0; i < 16 && ok; i++)
            {
                var r = Rito(CrystalType.Common, "lieve", $"conto Comune {i + 1}");
                if (r == null) break;
                foreach (var x in Malus(s)) viste.Add(x.Stat);
            }
            Console.WriteLine($"  statistiche colpite in sedici conti: {string.Join(",", viste)}");
            if (!viste.Overlaps(new[] { StatKind.AttackSpeed, StatKind.CooldownReduction, StatKind.CombatRegen }))
                Male("nessun malus sulle statistiche nuove delle armature");

            // 3. il tempo passa anche da scollegati: un Comune, fuori per cinque
            //    secondi, rientra con almeno quattro secondi in meno.
            s.ChiediAdmin("malus azzera", "malus: ");
            Rito(CrystalType.Common, "lieve", "Comune prima di uscire");
            s.Attendi(() => Malus(s).Length == 1, 3);
            int prima = Malus(s).FirstOrDefault()?.SecondsLeft ?? -99;
            s.Dispose();
            Thread.Sleep(5000);
            s = new Sonda(token, host, port);
            if (!s.AttendiPronta()) { Male("la sonda non rientra"); return false; }
            s.Attendi(() => Malus(s).Length == 1, 5);
            int dopo = Malus(s).FirstOrDefault()?.SecondsLeft ?? -99;
            Console.WriteLine($"  fuori dal gioco per 5 s: il malus Comune passa da {prima} a {dopo} s");
            if (prima < 290 || dopo < 0 || prima - dopo < 4) Male("il malus non e' andato avanti mentre si era fuori");

            // 4. "orologio avanti": a giocatore collegato il malus finisce...
            long ora = Orologio(s);
            long spostato = Orologio(s, "avanti 400");
            bool finito = s.Attendi(() => Malus(s).Length == 0, 4);
            Console.WriteLine($"  orologio {ora} -> {spostato} s; malus Comune finito={finito}");
            if (ora < 0 || spostato < ora + 400) Male("l'orologio di server acceso non va avanti");
            if (!finito) Male("il malus Comune non finisce dopo 400 s di server acceso");

            // ...e a giocatore scollegato: un grave Raro (un giorno) finisce
            //    mentre un altro sposta l'orologio di 25 ore.
            AllAltarino(s);
            Rito(CrystalType.Rare, "grave", "Raro grave prima di uscire");
            s.Attendi(() => Malus(s).Length == 1, 3);
            int raro = Malus(s).FirstOrDefault()?.SecondsLeft ?? -99;
            s.Dispose();
            using (var altro = new Sonda(tokenAltro, host, port))
            {
                if (!altro.AttendiPronta()) Male("l'altra sonda non entra");
                else Orologio(altro, "avanti 90000");
            }
            s = new Sonda(token, host, port);
            if (!s.AttendiPronta()) { Male("la sonda non rientra"); return false; }
            s.Attendi(() => s.Statistiche != null, 5);
            Pausa(0.5);
            Console.WriteLine($"  Raro grave a {raro} s, 25 ore di server acceso da scollegati: malus al rientro {Malus(s).Length}");
            if (raro < 86000) Male("il Raro grave non durava un giorno");
            if (Malus(s).Length != 0) Male("il malus del Raro grave c'e' ancora dopo 25 ore di server acceso");

            if (ok) Console.WriteLine("  OK: durate nuove a server acceso, il mondo paga Epico e Dono di Torak, cicatrice col grave, larga il doppio per il Dono di Torak");
            return ok;
        }
        finally
        {
            // Le prove dopo trovano la sonda senza malus, i dadi liberi e il
            // mondo sano.
            s.ChiediAdmin("malus azzera", "malus: ");
            s.ChiediAdmin("tirorituale caso caso caso", "tirorituale: ");
            s.Admin("setvitality 1");
            s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6);
            s.Dispose();
        }
    }

    // ---- terra ferita (backlog T3a) ----------------------------------------------
    //
    // Decisione di Tommaso (5 novembre): quando un rituale da Epico in su
    // ferisce la terra, arriva a tutti un evento del mondo col nome di chi ha
    // celebrato, al posto della vecchia riga in chat. Due sonde: una celebra
    // all'altarino un Epico col conto grave forzato ("tirorituale"), l'altra e
    // lontana. Tutte e due devono trovare la voce LandWounded, con lo stesso
    // testo, il nome di chi ha celebrato e il settore; la riga in chat non deve
    // arrivare piu. Un Epico lieve (niente cicatrice) non manda niente.

    public static bool TerraFerita(string token, string tokenAltro, string host, int port)
    {
        Console.WriteLine("--- terra ferita: un rituale Epico grave avvisa tutti, col nome");

        var s = new Sonda(token, host, port);
        var o = new Sonda(tokenAltro, host, port);
        try
        {
            if (!s.AttendiPronta() || !o.AttendiPronta())
            { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

            bool ok = true;
            void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
            int Conta(Sonda x) { lock (x.Eventi) return x.Eventi.Count(e => e.Kind == WorldEventKind.LandWounded); }
            string Ultimo(Sonda x) { lock (x.Eventi) return x.Eventi.LastOrDefault(e => e.Kind == WorldEventKind.LandWounded)?.Text ?? "(niente)"; }
            bool ChatFerita(Sonda x, int da) { lock (x.Chat) return x.Chat.Skip(da).Any(t => t.Contains("ha ferito")); }

            string nome = s.ChiediAdmin("unico chi", "unico: ");
            if (string.IsNullOrWhiteSpace(nome)) { Male("il server non dice il nome della sonda"); return false; }

            const ulong Sito = 20_001;
            const float AX = -222f, AZ = -224f;
            s.Admin($"tp {AX.ToString(Inv)} {AZ.ToString(Inv)}");
            if (!s.Attendi(() => { o.Poll(); return Dist(s.X, s.Z, AX, AZ) < 3f; }, 10))
            { Male("teletrasporto all'altarino non riuscito"); return false; }
            s.Admin("setvitality 1");
            s.Attendi(() => { o.Poll(); return s.UltimaPartita != null && !s.UltimaPartita.InFamine; }, 6);
            s.ChiediAdmin("malus azzera", "malus: ");

            RitualResultMsg Rito(string grave)
            {
                if (s.ChiediAdmin($"tirorituale conto caso {grave}", "tirorituale: ") == null)
                { Male($"Epico {grave}: tirorituale non risponde"); return null; }
                int c0 = s.Cristalli(CrystalType.Epic);
                s.Admin("give Crystal 1 Epic");
                s.Attendi(() => { o.Poll(); return s.Cristalli(CrystalType.Epic) > c0; }, 5);
                s.UltimoRituale = null;
                s.Rituale(Sito, CrystalType.Epic);
                if (!s.Attendi(() => { o.Poll(); return s.UltimoRituale != null; }, 6))
                { Male($"Epico {grave}: nessuna risposta al rituale"); return null; }
                var r = s.UltimoRituale;
                Console.WriteLine($"  Epico {grave}: accettato={r.Accepted} ({r.Refusal}), conto='{r.Bane}'");
                if (!r.Accepted) { Male($"Epico {grave}: rituale rifiutato"); return null; }
                return r;
            }

            // 1. lieve: niente cicatrice, niente voce.
            int ls0 = Conta(s), lo0 = Conta(o);
            if (Rito("lieve") != null)
            {
                s.Attendi(() => { o.Poll(); return false; }, 2);
                if (Conta(s) != ls0 || Conta(o) != lo0) Male($"un Epico lieve ha mandato la voce: \"{Ultimo(s)}\"");
            }

            // 2. grave: cicatrice e voce a tutte e due.
            int gs0 = Conta(s), go0 = Conta(o);
            int cs0, co0;
            lock (s.Chat) cs0 = s.Chat.Count;
            lock (o.Chat) co0 = o.Chat.Count;
            var g = Rito("grave");
            if (g != null)
            {
                if (!(g.Bane.Contains("voragine") || g.Bane.Contains("annerisce")))
                    Male("l'Epico grave non ha lasciato la cicatrice");
                bool arrivata = s.Attendi(() => { o.Poll(); return Conta(s) > gs0 && Conta(o) > go0; }, 6);
                s.Attendi(() => { o.Poll(); return false; }, 1);
                string ts = Ultimo(s), to = Ultimo(o);
                Console.WriteLine($"  voce a chi celebra={Conta(s) > gs0}, all'altra={Conta(o) > go0} — \"{ts}\"");
                if (!arrivata) Male("la voce della terra ferita non e' arrivata a tutte e due le sonde");
                else
                {
                    if (ts != to) Male($"le due sonde hanno letto testi diversi (\"{to}\")");
                    if (!ts.Contains(nome)) Male($"manca il nome di chi ha celebrato, '{nome}'");
                    if (!ts.Contains("settore")) Male("manca il settore");
                }
                if (ChatFerita(s, cs0) || ChatFerita(o, co0)) Male("e' arrivata ancora la vecchia riga in chat");
            }

            if (ok) Console.WriteLine("  OK: l'Epico grave avvisa tutti col nome e il settore, il lieve no, niente piu' riga in chat");
            return ok;
        }
        finally
        {
            s.ChiediAdmin("malus azzera", "malus: ");
            s.ChiediAdmin("tirorituale caso caso caso", "tirorituale: ");
            s.Admin("setvitality 1");
            s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6);
            s.Dispose();
            o.Dispose();
        }
    }

    // ---- 15b. riparazione ed era rigogliosa -----------------------------------
    //
    // La formula di Tommaso (backlog A1a): ogni fazione 12,5%, ogni Epico 12,5%,
    // ogni Precursore 25%; almeno 2 fazioni e 2 cristalli alti, di cui un
    // Precursore. Si ferma al 100%, salvo 4 fazioni con 4 Precursori, che
    // aprono l'era rigogliosa fino al 125%.
    //
    // Il rituale di gruppo non c'e' ancora: si prova la formula col comando
    // admin "riparazione", che ne applica il risultato. Il numero della
    // vitalita' non arriva ai giocatori, ma la mappa per chunk si': il chunk di
    // terraferma piu' arido dice a quanto e' stata portata la terra.

    static int ChunkPiuArido(Sonda s) => s.UltimaVitalita == null ? -1 : s.UltimaVitalita.Vitality.Min();

    public static bool Riparazione(string token, string tokenOsservatore, string host, int port)
    {
        Console.WriteLine("--- riparazione: la formula, i rifiuti, l'era rigogliosa");

        using var s = new Sonda(token, host, port);
        using var o = new Sonda(tokenOsservatore, host, port);
        if (!s.AttendiPronta() || !o.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }
        if (!s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine && s.UltimaVitalita != null, 6))
        { Console.WriteLine("  FALLITA: il mondo di prova e' gia' in carestia, o lo stato non arriva"); return false; }

        bool ok = true;
        bool Tutti(WorldEventKind k) => s.Attendi(() => { o.Poll(); return s.HaEvento(k) && o.HaEvento(k); }, 6);

        s.Admin("setvitality 0.02");
        if (!s.Attendi(() => s.UltimaPartita.InFamine, 6))
        { Console.WriteLine("  FALLITA: la carestia d'ufficio non e' cominciata"); s.Admin("setvitality 1"); return false; }

        // Sotto il minimo: una fazione sola, poi un solo cristallo alto, poi
        // quattro Epici senza Precursore. Nessuno dei tre deve toccare la terra.
        s.Admin("riparazione 1 1 1");
        s.Admin("riparazione 2 0 1");
        s.Admin("riparazione 4 4 0");
        s.Attendi(() => false, 3);
        int dopoRifiuti = ChunkPiuArido(s);
        Console.WriteLine($"  dopo tre riparazioni sotto il minimo: carestia={s.UltimaPartita.InFamine}, chunk piu' arido {dopoRifiuti}/255");
        if (!s.UltimaPartita.InFamine || dopoRifiuti > 10)
        { Console.WriteLine("  FALLITA: una riparazione sotto il minimo ha toccato la terra"); ok = false; }

        // Il minimo: 2 fazioni, 1 Epico, 1 Precursore = 62,5%.
        s.Admin("riparazione 2 1 1");
        bool uscita = s.Attendi(() => !s.UltimaPartita.InFamine, 6);
        bool fine = Tutti(WorldEventKind.FamineEnds);
        s.Attendi(() => ChunkPiuArido(s) > 10, 6);
        int minimo = ChunkPiuArido(s);
        Console.WriteLine($"  riparazione 2 fazioni, 1 Epico, 1 Precursore: carestia={s.UltimaPartita.InFamine}, " +
                          $"fine carestia a tutti={fine}, chunk piu' arido {minimo}/255 (atteso ~159, il 62,5%)");
        if (!uscita || !fine) { Console.WriteLine("  FALLITA: la riparazione non ha chiuso la carestia per tutti"); ok = false; }
        if (Math.Abs(minimo - 159) > 2) { Console.WriteLine("  FALLITA: la terra non e' al 62,5%"); ok = false; }

        // 4 fazioni e 3 Precursori: la formula da' 125%, ma senza 4 Precursori
        // ci si ferma al 100% e l'era rigogliosa non comincia.
        s.Admin("riparazione 4 0 3");
        s.Attendi(() => ChunkPiuArido(s) == 255, 6);
        s.Attendi(() => { o.Poll(); return false; }, 3);
        int pieno = ChunkPiuArido(s);
        bool rigoglioPresto = s.HaEvento(WorldEventKind.BloomBegins) || o.HaEvento(WorldEventKind.BloomBegins);
        Console.WriteLine($"  riparazione 4 fazioni, 3 Precursori: chunk piu' arido {pieno}/255, era rigogliosa={rigoglioPresto}");
        if (pieno != 255) { Console.WriteLine("  FALLITA: la terra non e' tornata al 100%"); ok = false; }
        if (rigoglioPresto) { Console.WriteLine("  FALLITA: era rigogliosa senza 4 Precursori"); ok = false; }

        // 4 fazioni e 4 Precursori: l'era rigogliosa.
        s.Admin("riparazione 4 0 4");
        bool rigoglio = Tutti(WorldEventKind.BloomBegins);
        Console.WriteLine($"  riparazione 4 fazioni, 4 Precursori: inizio era rigogliosa a tutti={rigoglio}");
        if (!rigoglio) { Console.WriteLine("  FALLITA: l'era rigogliosa non e' cominciata per tutti"); ok = false; }

        // Si rimette la terra com'era, anche se qualcosa sopra e' fallito.
        s.Admin("setvitality 1");
        bool fineRigoglio = Tutti(WorldEventKind.BloomEnds);
        Console.WriteLine($"  dopo setvitality 1: fine era rigogliosa a tutti={fineRigoglio}");
        if (!fineRigoglio) { Console.WriteLine("  FALLITA: l'era rigogliosa non e' finita tornando al 100%"); ok = false; }

        if (ok) Console.WriteLine("  OK: la riparazione segue la formula, rifiuta sotto il minimo, e solo 4+4 apre l'era rigogliosa");
        return ok;
    }

    // ---- la riparazione cancella le cicatrici (backlog T3b) ---------------------
    //
    // Decisione di Tommaso (5 novembre): l'unico rimedio alle ferite del mondo
    // e' la riparazione del santuario, e quando riesce (terra al 25% o meno)
    // cancella tutte le cicatrici di tutto il mondo. Sopra il 25% non e' una
    // riparazione riuscita e le cicatrici restano. Qui si prova col comando
    // admin "riparazione", che applica l'esito del rito come il santuario; la
    // via vera la controlla anche la prova "santuario". Chi rientra dopo non
    // trova piu' cicatrici.

    public static bool CicatriciERiparazione(string token, string tokenAltro, string host, int port)
    {
        Console.WriteLine("--- cicatrici e riparazione: la riparazione riuscita le cancella tutte");

        var s = new Sonda(token, host, port);
        var o = new Sonda(tokenAltro, host, port);
        try
        {
            if (!s.AttendiPronta() || !o.AttendiPronta())
            { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

            bool ok = true;
            void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
            bool Aspetta(Func<bool> cond, double secondi) => s.Attendi(() => { o.Poll(); return cond(); }, secondi);

            if (!Aspetta(() => s.ElenchiCicatrici > 0 && o.ElenchiCicatrici > 0 && s.UltimaPartita != null, 6))
            { Male("all'ingresso l'elenco delle cicatrici non e' arrivato"); return false; }
            Console.WriteLine($"  all'ingresso: {s.QuanteCicatrici()} cicatrici lasciate dalle prove di prima");

            bool NuovaCicatrice(string comando)
            {
                int sa = s.QuanteCicatrici(), oa = o.QuanteCicatrici();
                s.Admin(comando);
                return Aspetta(() => s.QuanteCicatrici() > sa && o.QuanteCicatrici() > oa, 5);
            }

            // 1. Terra al 50%: la riparazione non e' "riuscita", le cicatrici restano.
            s.Admin("setvitality 0.5");
            Aspetta(() => !s.UltimaPartita.InFamine, 6);
            if (!NuovaCicatrice("scar 6 2"))
            { Male("la cicatrice fatta col comando scar non e' arrivata a tutte e due"); return false; }
            int restano = o.QuanteCicatrici(), elenchi0 = o.ElenchiCicatrici;
            s.Admin("riparazione 2 1 1");
            Aspetta(() => false, 2);
            Console.WriteLine($"  terra al 50%, riparazione 2 1 1: cicatrici viste {o.QuanteCicatrici()} (prima {restano}), " +
                              $"elenchi completi nuovi {o.ElenchiCicatrici - elenchi0}");
            if (o.QuanteCicatrici() != restano || o.ElenchiCicatrici != elenchi0)
                Male("sopra il 25% la riparazione ha toccato le cicatrici");

            // 2. Terra al 2%: la riparazione riesce, a tutti un elenco completo vuoto.
            s.Admin("setvitality 0.02");
            if (!Aspetta(() => s.UltimaPartita.InFamine, 6))
            { Male("la carestia d'ufficio non e' cominciata"); return false; }
            if (!NuovaCicatrice("scar 4 1 scorched"))
                Male("la seconda cicatrice non e' arrivata");
            int ps0 = s.ElenchiCicatrici, po0 = o.ElenchiCicatrici, prima = o.QuanteCicatrici();
            s.Admin("riparazione 2 1 1");
            bool cancellate = Aspetta(() => s.ElenchiCicatrici > ps0 && o.ElenchiCicatrici > po0 &&
                                            s.QuanteCicatrici() == 0 && o.QuanteCicatrici() == 0, 6);
            Console.WriteLine($"  terra al 2%, riparazione 2 1 1: cicatrici {prima} -> {o.QuanteCicatrici()}, " +
                              $"elenco completo a chi ripara={s.ElenchiCicatrici > ps0}, all'altra={o.ElenchiCicatrici > po0}");
            if (!cancellate) Male("la riparazione riuscita non ha cancellato le cicatrici per tutti");

            // 3. Chi rientra non trova cicatrici.
            o.Dispose();
            s.Attendi(() => false, 1.0);
            o = new Sonda(tokenAltro, host, port);
            if (!o.AttendiPronta()) { Male("la sonda non e' rientrata"); return false; }
            bool elenco = Aspetta(() => o.ElenchiCicatrici > 0, 5);
            Console.WriteLine($"  al rientro: elenco completo={elenco}, cicatrici {o.QuanteCicatrici()}");
            if (!elenco || o.QuanteCicatrici() != 0) Male("al rientro ci sono ancora cicatrici");

            if (ok) Console.WriteLine("  OK: la riparazione riuscita cancella tutte le cicatrici, sopra il 25% restano, al rientro non ci sono");
            return ok;
        }
        finally
        {
            s.Admin("setvitality 1");
            s.Attendi(() => s.UltimaPartita != null && !s.UltimaPartita.InFamine, 6);
            s.Dispose();
            o.Dispose();
        }
    }

    // ---- 15b2. il santuario -----------------------------------------------------
    //
    // Regole di Tommaso (backlog A1a3c): il rituale di riparazione vero si fa
    // solo nel santuario. E' chiuso; l'ingresso si apre con 5 giocatori per 2
    // fazioni davanti e 2 cristalli alti fra loro. Quando si richiude si
    // sveglia il Custode, e finche' vive non si offre (B4); battuto lui si apre
    // una finestra per offrire, e alla sua fine contano solo chi e' dentro e
    // quello che ha offerto. Sotto il 25% la terra si ripara, sopra i
    // cristalli si perdono. Dopo, un'ora di riposo; mezz'ora se vince il
    // Custode (tutti a terra), tre ore se e' battuto e nessuno offre.
    //
    // Undici sonde: cinque della fazione 1, sei della 2, perche' una esce prima
    // della chiusura e la fazione 2 deve restare a cinque. L'angolo si fissa a
    // 0 e il minuto d'ingresso si accorcia col comando "santuario chiudi".

    const ulong CentroDelMondo = 20_100;
    static readonly float Diag       = MathF.Sqrt(0.5f);
    static readonly float IngressoXZ = 59f * MathF.Sqrt(0.5f);   // 59 metri sulla diagonale
    static readonly float CentroXZ   = 70f * MathF.Sqrt(0.5f);

    static bool Dentro(Sonda p) => Dist(p.X, p.Z, CentroXZ, CentroXZ) <= 8f;

    /// Tutti davanti all'ingresso, fermi.
    static bool AllIngresso(Sonda[] ps)
    {
        foreach (var p in ps) p.Admin($"tp {IngressoXZ.ToString(Inv)} {IngressoXZ.ToString(Inv)}");
        bool arrivate = ps.All(p => p.Attendi(() => Dist(p.X, p.Z, IngressoXZ, IngressoXZ) < 1.5f, 6));
        foreach (var p in ps) p.Cammina(0f, 0f, 0.1);
        // Le belve dell'isola centrale non si scacciano piu: le sonde hanno il
        // segno di prova e lupi e cinghiali normali non le vedono (backlog P1b).
        // Prima uno di loro ne uccideva una davanti all'ingresso, e lei
        // rinasceva allo stendardo a 210 metri (backlog P1).
        return arrivate;
    }

    /// Dieci metri verso il centro del mondo: dall'ingresso si finisce dentro,
    /// se si puo' passare.
    ///
    /// Poi ci si ferma piu' volte. L'ultimo input di Cammina viaggia
    /// inaffidabile e il server non guarda il numero di sequenza: se l'arresto
    /// arriva prima dell'ultimo passo, la sonda continua a camminare mentre le
    /// altre entrano, ed esce dall'altra parte del santuario senza saperlo.
    static void Entra(Sonda p)
    {
        p.Cammina(Diag, Diag, 2.0);
        p.Cammina(0f, 0f, 0.3);
    }

    static string DescriviSantuario(SanctuaryStateMsg s) => s == null ? "(niente)" : !s.Known ? "non si sa dove sta" :
        $"centro ({s.CenterX:F1}, {s.CenterZ:F1}) raggio {s.Radius}, ingresso ({s.EntranceX:F1}, {s.EntranceZ:F1}), " +
        $"{s.Gate}" + (s.Gate == SanctuaryGate.Open ? $" per {s.OpenSecondsLeft} s" : "") +
        $", mappa {(s.ShowOnMap ? "si" : "no")}, id {s.CenterId}";

    /// Le posizioni fresche di tutte: una sonda che non gira la rete crede di
    /// essere dove l'ha lasciata l'ultima volta che ha guardato.
    static void Aggiorna(Sonda[] ps) { foreach (var p in ps) p.Attendi(() => false, 0.2); }

    /// Rimette in piedi chi e' a terra (comando admin "aterra rialza", B1):
    /// prima si aspettavano i tre secondi della rinascita, ora a terra si
    /// resta mezzo minuto.
    static void RialzaTutte(Sonda[] ps)
    {
        foreach (var p in ps) p.Admin("aterra rialza");
        Aggiorna(ps);
        ps[0].Attendi(() => false, 0.5);
    }

    /// Finche' il Custode vive il centro del mondo rifiuta le offerte (B4).
    static bool RifiutaFincheVive(Sonda s, string quando)
    {
        s.Rituale(CentroDelMondo, CrystalType.Precursor);
        bool risposto = s.Attendi(() => s.UltimoRituale != null, 4);
        var r = s.UltimoRituale;
        Console.WriteLine($"  offerta {quando}: accettata={r?.Accepted}, \"{r?.Refusal}\"");
        if (risposto && r.Accepted == false && r.Refusal?.Contains("Custode") == true) return true;
        Console.WriteLine($"  FALLITA: {quando} il centro del mondo doveva rifiutare l'offerta per il Custode");
        return false;
    }

    /// <summary>
    /// Il Custode indebolito d'ufficio a 1 di vita, e la sonda lo finisce a
    /// pugni: gli si mette addosso, cosi' e' lui il piu' vicino a portata e non
    /// una sonda dell'altra fazione. Vero se e' morto.
    /// </summary>
    static bool BattiIlCustode(Sonda s)
    {
        StatoCustode(s, "vita 1");
        var fine = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < fine)
        {
            var st = StatoCustode(s);
            if (st.GetValueOrDefault("stato") == "assente") return true;
            if (!float.TryParse(st.GetValueOrDefault("x"), System.Globalization.NumberStyles.Float, Inv, out var kx) ||
                !float.TryParse(st.GetValueOrDefault("z"), System.Globalization.NumberStyles.Float, Inv, out var kz))
                return false;
            s.Admin("aterra rialza");
            s.Admin($"tp {kx.ToString(Inv)} {kz.ToString(Inv)}");
            s.Attendi(() => false, 0.2);
            s.Colpisci(1.0);
        }
        return StatoCustode(s).GetValueOrDefault("stato") == "assente";
    }

    /// Il santuario riposa, per quasi i secondi attesi (B4: un'ora, mezz'ora,
    /// tre ore).
    static bool RiposaPer(Sonda s, int secondi, string quando)
    {
        var st = s.StatoSantuario();
        int resta = Sonda.Numero(st, "riposo");
        Console.WriteLine($"  riposo {quando}: stato {st.GetValueOrDefault("stato")}, {resta} s (attesi {secondi})");
        if (st.GetValueOrDefault("stato") == "Resting" && resta <= secondi && resta >= secondi - 60) return true;
        Console.WriteLine($"  FALLITA: {quando} il santuario doveva riposare {secondi} secondi");
        return false;
    }

    public static bool Santuario(string[] tokens, string host, int port)
    {
        Console.WriteLine("--- santuario: si apre alle condizioni, conta chi e' dentro, ripara solo sotto il 25%");

        var ps = tokens.Select(t => new Sonda(t, host, port)).ToArray();
        try
        {
            if (!ps.All(p => p.AttendiPronta()))
            { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

            var capo      = ps[0];     // fazione 1, offre il Precursore
            var epico     = ps[5];     // fazione 2, offre l'Epico
            var fuggiasco = ps[10];    // fazione 2, offre un Epico ed esce prima
            bool ok = true;

            for (int i = 0; i < ps.Length; i++)
            {
                ps[i].Admin("clearinv");
                ps[i].Admin($"setfaction {(i < 5 ? 1 : 2)}");
            }
            // --- dentro non nasce niente (Tommaso, A1a3c2a). Prima di spostarlo:
            // l'angolo scelto alla nascita del mondo e' vuoto, e le vene di
            // cristallo non nascono in nessuno dei quattro (A9a). Poi si sposta
            // nell'angolo 0, e anche li' si fa sgombero.
            int RisorseDentro(int angolo)
            {
                float cx = (angolo == 0 || angolo == 3 ? 1f : -1f) * CentroXZ;
                float cz = (angolo == 0 || angolo == 1 ? 1f : -1f) * CentroXZ;
                capo.Admin($"tp {cx.ToString(Inv)} {cz.ToString(Inv)}");
                capo.Attendi(() => Dist(capo.X, capo.Z, cx, cz) < 2f, 6);
                capo.Attendi(() => false, 1.5);
                lock (capo.Mondo) return capo.Mondo.Values.Count(e =>
                    (e.Type == EntityType.CrystalVein || e.Type.ToString().EndsWith("Node")) &&
                    Dist(e.X, e.Z, cx, cz) <= 8f);
            }
            var perAngolo = Enumerable.Range(0, 4).Select(RisorseDentro).ToArray();
            Console.WriteLine($"  nodi e cristalli dentro il cerchio, angolo per angolo: {string.Join(", ", perAngolo)}");
            if (!perAngolo.Contains(0))
            { Console.WriteLine("  FALLITA: in nessun angolo il santuario e' sgombro"); ok = false; }

            capo.Admin("santuario angolo 0");
            capo.Admin("santuario riposo");
            int dentroAngolo0 = RisorseDentro(0);
            Console.WriteLine($"  dopo lo spostamento nell'angolo 0: {dentroAngolo0} dentro");
            if (dentroAngolo0 != 0)
            { Console.WriteLine("  FALLITA: spostato il santuario, dentro resta qualcosa"); ok = false; }

            // --- il santuario nel protocollo (A1a3c2c): arriva a chi entra nel
            // mondo, segue lo spostamento, e sulla mappa si evidenzia solo in
            // carestia.
            if (ps.Any(p => p.UltimoSantuario == null))
            { Console.WriteLine("  FALLITA: all'ingresso nel mondo il santuario non e' arrivato a tutti"); ok = false; }
            bool spostato = capo.Attendi(() => capo.UltimoSantuario is { } s &&
                Dist(s.CenterX, s.CenterZ, CentroXZ, CentroXZ) < 0.1f &&
                Dist(s.EntranceX, s.EntranceZ, IngressoXZ, IngressoXZ) < 0.1f, 4);
            var vs = capo.UltimoSantuario;
            Console.WriteLine($"  il santuario visto dal client: {DescriviSantuario(vs)}");
            if (!spostato) { Console.WriteLine("  FALLITA: il client non sa che il santuario e' nell'angolo 0"); ok = false; }
            else if (vs.Radius != 8f || vs.CenterId != CentroDelMondo || vs.Gate != SanctuaryGate.Closed)
            { Console.WriteLine("  FALLITA: raggio, centro del mondo o ingresso sbagliati"); ok = false; }
            capo.Admin("setvitality 0.02");
            bool mappaCarestia = capo.Attendi(() => capo.UltimoSantuario?.ShowOnMap == true, 4);
            capo.Admin("setvitality 0.2");
            bool mappaFine = capo.Attendi(() => capo.UltimoSantuario?.ShowOnMap == false, 4);
            Console.WriteLine($"  sulla mappa: in carestia {mappaCarestia}, finita la carestia {(mappaFine ? "spento" : "ancora acceso")}");
            if (!mappaCarestia || !mappaFine)
            { Console.WriteLine("  FALLITA: il santuario non si evidenzia sulla mappa solo in carestia"); ok = false; }
            if (!capo.Attendi(() => capo.UltimaVitalita != null && ChunkPiuArido(capo) < 60, 6))
            { Console.WriteLine("  FALLITA: la terra non e' scesa al 20%"); capo.Admin("setvitality 1"); return false; }

            // --- chiuso: da solo non si entra
            if (!AllIngresso(new[] { capo }))
            { Console.WriteLine("  FALLITA: la sonda non e' arrivata all'ingresso"); return false; }
            Entra(capo);
            Console.WriteLine($"  da solo all'ingresso: dentro={Dentro(capo)}");
            if (Dentro(capo)) { Console.WriteLine("  FALLITA: il santuario chiuso lascia entrare"); ok = false; }

            // --- dieci davanti ma un solo cristallo alto: resta chiuso
            capo.Admin("give Crystal 1 Precursor");
            fuggiasco.Admin("give Crystal 1 Epic");     // non e' davanti: non conta
            if (!AllIngresso(ps.Take(10).ToArray()))
            { Console.WriteLine("  FALLITA: le sonde non sono arrivate all'ingresso"); return false; }
            capo.Attendi(() => false, 2.5);
            Entra(capo);
            Console.WriteLine($"  dieci davanti, un solo cristallo alto: dentro={Dentro(capo)}");
            if (Dentro(capo)) { Console.WriteLine("  FALLITA: si apre con un solo cristallo alto"); ok = false; }

            // --- arriva il secondo cristallo: si apre, e si entra
            epico.Admin("give Crystal 1 Epic");
            AllIngresso(ps);
            capo.Attendi(() => false, 2.5);
            foreach (var p in ps) Entra(p);
            Aggiorna(ps);
            int dentro = ps.Count(Dentro);
            Console.WriteLine($"  con il secondo cristallo: dentro {dentro}/11" + (dentro == 11 ? "" :
                " (fuori: " + string.Join(", ", ps.Select((p, i) => (p, i)).Where(t => !Dentro(t.p))
                    .Select(t => $"{t.i} a {Dist(t.p.X, t.p.Z, CentroXZ, CentroXZ):F1} m")) + ")"));
            if (dentro != 11) { Console.WriteLine("  FALLITA: l'ingresso non si e' aperto per tutti"); ok = false; }
            Console.WriteLine($"  aperto, visto dal client: {DescriviSantuario(capo.UltimoSantuario)}");
            if (capo.UltimoSantuario is not { Gate: SanctuaryGate.Open, OpenSecondsLeft: >= 50 and <= 60 })
            { Console.WriteLine("  FALLITA: il client non sa che l'ingresso e' aperto, o per quanto"); ok = false; }

            // --- il Custode (B3): con l'ingresso aperto dorme
            var custodeAperto = StatoCustode(capo);
            Console.WriteLine($"  il Custode con l'ingresso aperto: {Sonda.Descrivi(custodeAperto)}");
            if (custodeAperto.GetValueOrDefault("stato") != "dorme")
            { Console.WriteLine("  FALLITA: con l'ingresso aperto il Custode non dorme"); ok = false; }

            // --- finche' il Custode vive il centro del mondo non accetta offerte
            // (B4): con l'ingresso aperto dorme, e rifiuta lo stesso.
            if (!RifiutaFincheVive(capo, "con l'ingresso aperto")) ok = false;

            capo.Admin("santuario chiudi");
            // Alla chiusura il Custode si sveglia, con la fascia della terra al
            // 20% (dal 5% al 25%: 400 di vita per giocatore, danno 35) e la
            // vita per gli undici dentro.
            var custodeChiuso = StatoCustode(capo);
            var lotta = capo.StatoSantuario();
            Console.WriteLine($"  il Custode alla chiusura, in undici dentro: {Sonda.Descrivi(custodeChiuso)}; santuario {lotta.GetValueOrDefault("stato")}");
            if (custodeChiuso.GetValueOrDefault("stato") != "sveglio" || Sonda.Numero(custodeChiuso, "fascia") != 1
                || Sonda.Numero(custodeChiuso, "piena") != 4400 || Sonda.Numero(custodeChiuso, "danno") != 35)
            { Console.WriteLine("  FALLITA: alla chiusura il Custode doveva svegliarsi con fascia 1, vita 4400 e danno 35"); ok = false; }
            if (lotta.GetValueOrDefault("stato") != "Fight")
            { Console.WriteLine("  FALLITA: alla chiusura il santuario non e' in lotta col Custode"); ok = false; }
            if (!RifiutaFincheVive(capo, "col Custode sveglio")) ok = false;

            // --- le sonde lo battono: indebolito d'ufficio, il capo lo finisce a
            // pugni. Si apre la finestra per offrire.
            bool battuto = BattiIlCustode(capo);
            var finestra = capo.StatoSantuario();
            Console.WriteLine($"  Custode battuto a pugni={battuto}; santuario {finestra.GetValueOrDefault("stato")}, " +
                              $"offerte per {finestra.GetValueOrDefault("offerte")} s");
            if (!battuto) { Console.WriteLine("  FALLITA: la sonda non e' riuscita a battere il Custode indebolito"); ok = false; }
            if (finestra.GetValueOrDefault("stato") != "Offering" || Sonda.Numero(finestra, "offerte") is < 55 or > 60)
            { Console.WriteLine("  FALLITA: battuto il Custode non si e' aperta la finestra di un minuto per offrire"); ok = false; }
            // Chi il Custode ha mandato a terra non potrebbe offrire.
            RialzaTutte(ps);

            // --- offerte; il fuggiasco offre ed esce
            capo.Rituale(CentroDelMondo, CrystalType.Precursor);
            epico.Rituale(CentroDelMondo, CrystalType.Epic);
            fuggiasco.Rituale(CentroDelMondo, CrystalType.Epic);
            bool offerte = capo.Attendi(() => capo.UltimoRituale?.Accepted == true, 4)
                         & epico.Attendi(() => epico.UltimoRituale?.Accepted == true, 4)
                         & fuggiasco.Attendi(() => fuggiasco.UltimoRituale?.Accepted == true, 4);
            if (!offerte) { Console.WriteLine("  FALLITA: il centro del mondo non ha accettato le offerte"); ok = false; }
            fuggiasco.Admin("tp 30 30");
            fuggiasco.Attendi(() => Dist(fuggiasco.X, fuggiasco.Z, 30, 30) < 2f, 6);

            // T3b: la riparazione riuscita cancella le cicatrici di tutto il
            // mondo. Una fatta adesso deve sparire col rito.
            int cicatriciPrima = capo.QuanteCicatrici();
            capo.Admin("scar 3 0.5");
            bool cicatriceFatta = capo.Attendi(() => capo.QuanteCicatrici() > cicatriciPrima, 3);
            int elenchiPrima = capo.ElenchiCicatrici;

            // Finisce la finestra: il rituale si compie con chi e' dentro.
            capo.Admin("santuario chiudi");
            capo.Attendi(() => ChunkPiuArido(capo) > 100, 6);
            foreach (var p in ps) p.Attendi(() => false, 0.3);
            bool cicatriciVia = capo.Attendi(() => capo.ElenchiCicatrici > elenchiPrima && capo.QuanteCicatrici() == 0, 4);
            Console.WriteLine($"  cicatrici col rito riuscito: fatta={cicatriceFatta}, cancellate tutte={cicatriciVia} ({capo.QuanteCicatrici()} restano)");
            if (!cicatriceFatta || !cicatriciVia)
            { Console.WriteLine("  FALLITA: la riparazione riuscita nel santuario non ha cancellato le cicatrici"); ok = false; }
            int arido = ChunkPiuArido(capo);
            Console.WriteLine($"  sotto il 25%, 2 fazioni, 1 Precursore, 1 Epico: chunk piu' arido {arido}/255 (atteso ~159), " +
                              $"Precursore del capo {capo.Cristalli(CrystalType.Precursor)}, Epico offerto {epico.Cristalli(CrystalType.Epic)}, " +
                              $"Epico di chi e' uscito {fuggiasco.Cristalli(CrystalType.Epic)}");
            if (Math.Abs(arido - 159) > 2) { Console.WriteLine("  FALLITA: la terra non e' al 62,5%"); ok = false; }
            if (capo.Cristalli(CrystalType.Precursor) != 0 || epico.Cristalli(CrystalType.Epic) != 0)
            { Console.WriteLine("  FALLITA: i cristalli offerti non sono stati impiegati"); ok = false; }
            if (fuggiasco.Cristalli(CrystalType.Epic) != 1)
            { Console.WriteLine("  FALLITA: chi e' uscito prima ha perso il cristallo"); ok = false; }
            if (!RiposaPer(capo, 3600, "dopo la riparazione")) ok = false;

            // --- a riposo, e lo sa solo chi e' sull'isola centrale. Lontano
            // dall'isola, senza carestia, non si sa nemmeno dove sta; con la
            // carestia si sa dove sta, ma non com'e' l'ingresso; finita la
            // carestia, il client lo dimentica (Tommaso, revisione di A1a3c2c).
            bool riposoVisto = capo.Attendi(() => capo.UltimoSantuario?.Gate == SanctuaryGate.Resting, 4);
            fuggiasco.Admin("tp 300 -420");
            bool ignoto = fuggiasco.Attendi(() => fuggiasco.UltimoSantuario is
                { Known: false, Gate: SanctuaryGate.Unknown, CenterX: 0f, CenterZ: 0f, EntranceX: 0f, EntranceZ: 0f, CenterId: 0 }, 6);
            Console.WriteLine($"  dopo il rituale, visto da dentro: {DescriviSantuario(capo.UltimoSantuario)}; " +
                              $"da fuori dall'isola: {DescriviSantuario(fuggiasco.UltimoSantuario)}");
            if (!riposoVisto) { Console.WriteLine("  FALLITA: il client non sa che il santuario riposa"); ok = false; }
            if (!ignoto) { Console.WriteLine("  FALLITA: lontano dall'isola, senza carestia, il client sa qualcosa del santuario"); ok = false; }

            capo.Admin("setvitality 0.02");
            bool inCarestia = fuggiasco.Attendi(() => fuggiasco.UltimoSantuario is
                { Known: true, Gate: SanctuaryGate.Unknown, ShowOnMap: true } s &&
                Dist(s.CenterX, s.CenterZ, CentroXZ, CentroXZ) < 0.1f && s.CenterId == CentroDelMondo, 4);
            Console.WriteLine($"  lontano dall'isola, in carestia: {DescriviSantuario(fuggiasco.UltimoSantuario)}");
            if (!inCarestia) { Console.WriteLine("  FALLITA: in carestia chi e' lontano non sa dove sta il santuario"); ok = false; }
            capo.Admin("setvitality 0.625");
            bool dimenticato = fuggiasco.Attendi(() => fuggiasco.UltimoSantuario?.Known == false, 4);
            Console.WriteLine($"  lontano dall'isola, finita la carestia: {DescriviSantuario(fuggiasco.UltimoSantuario)}");
            if (!dimenticato) { Console.WriteLine("  FALLITA: finita la carestia, chi e' lontano sa ancora dove sta il santuario"); ok = false; }

            // --- riposo: con tutte le condizioni, resta chiuso
            foreach (var p in ps) p.Admin("tp 30 30");
            // Chi il Custode ha mandato a terra non camminerebbe fino al muro.
            RialzaTutte(ps);
            capo.Admin("give Crystal 1 Precursor");
            epico.Admin("give Crystal 1 Epic");
            AllIngresso(ps.Take(10).ToArray());
            capo.Attendi(() => false, 2.5);
            Entra(capo);
            Console.WriteLine($"  durante il riposo, con tutte le condizioni: dentro={Dentro(capo)}");
            if (Dentro(capo)) { Console.WriteLine("  FALLITA: il santuario si apre durante il riposo"); ok = false; }

            // --- sopra il 25%: i cristalli si perdono, la terra resta com'e'
            capo.Admin("santuario riposo");
            // Chiuso, o gia' aperto: le dieci sonde sono ancora davanti
            // all'ingresso coi cristalli, e finito il riposo si riapre subito.
            if (!capo.Attendi(() => capo.UltimoSantuario?.Gate is SanctuaryGate.Closed or SanctuaryGate.Open, 4))
            { Console.WriteLine($"  FALLITA: finito il riposo il client vede {DescriviSantuario(capo.UltimoSantuario)}"); ok = false; }
            capo.Admin("setvitality 1");
            capo.Attendi(() => ChunkPiuArido(capo) == 255, 6);
            foreach (var p in ps) p.Admin("tp 30 30");
            AllIngresso(ps.Take(10).ToArray());
            capo.Attendi(() => false, 2.5);
            foreach (var p in ps.Take(10)) Entra(p);
            capo.Admin("santuario chiudi");
            StatoCustode(capo, "uccidi");   // battuto: si apre la finestra
            RialzaTutte(ps);
            capo.Rituale(CentroDelMondo, CrystalType.Precursor);
            epico.Rituale(CentroDelMondo, CrystalType.Epic);
            capo.Attendi(() => capo.UltimoRituale?.Accepted == true, 4);
            epico.Attendi(() => epico.UltimoRituale?.Accepted == true, 4);
            capo.Admin("santuario chiudi");
            capo.Attendi(() => capo.Cristalli(CrystalType.Precursor) == 0, 6);
            epico.Attendi(() => epico.Cristalli(CrystalType.Epic) == 0, 3);
            Console.WriteLine($"  sopra il 25%: Precursore {capo.Cristalli(CrystalType.Precursor)}, Epico {epico.Cristalli(CrystalType.Epic)}, " +
                              $"chunk piu' arido {ChunkPiuArido(capo)}/255");
            if (capo.Cristalli(CrystalType.Precursor) != 0 || epico.Cristalli(CrystalType.Epic) != 0)
            { Console.WriteLine("  FALLITA: sopra il 25% i cristalli non si sono consumati"); ok = false; }
            if (ChunkPiuArido(capo) != 255)
            { Console.WriteLine("  FALLITA: sopra il 25% la terra e' cambiata"); ok = false; }

            // --- l'orda (Tommaso, A1a3c2b): dieci dentro fanno 50 piccoli (il
            // minimo), piu' un mini boss per il Precursore e uno per l'Epico.
            // Prima uccide chi e' dentro, poi si sparge; finche' vive il
            // santuario riposa; i mini boss lasciano cadere i loro cristalli.
            // E' fatta di Echi (A1a4a2): 25 Eco e 25 Vaganti, un Divoratore
            // per l'Epico e un Araldo per il Precursore.
            var orda = capo.StatoSantuario();
            Console.WriteLine($"  l'orda appena sprigionata: {Sonda.Descrivi(orda)}");
            if (orda.GetValueOrDefault("orda") != "50" || orda.GetValueOrDefault("capi") != "2"
                || orda.GetValueOrDefault("in attesa") != "2")
            { Console.WriteLine("  FALLITA: l'orda non ha 50 piccoli e 2 mini boss"); ok = false; }
            if (orda.GetValueOrDefault("eco") != "25" || orda.GetValueOrDefault("vaganti") != "25"
                || orda.GetValueOrDefault("divoratori") != "1" || orda.GetValueOrDefault("araldi") != "1")
            { Console.WriteLine("  FALLITA: l'orda non e' di 25 Eco, 25 Vaganti, un Divoratore e un Araldo"); ok = false; }

            var finoA = DateTime.UtcNow.AddSeconds(30);
            while (orda.GetValueOrDefault("sparsa") != "1" && DateTime.UtcNow < finoA)
            {
                capo.Attendi(() => false, 1.0);
                orda = capo.StatoSantuario();
            }
            Console.WriteLine($"  dopo: {Sonda.Descrivi(orda)}");
            if (orda.GetValueOrDefault("sparsa") != "1")
            { Console.WriteLine("  FALLITA: in 30 secondi l'orda non ha svuotato il santuario"); ok = false; }

            capo.Admin("santuario riposo");
            capo.Attendi(() => false, 1.5);
            orda = capo.StatoSantuario();
            Console.WriteLine($"  riposo finito, orda viva: stato {orda.GetValueOrDefault("stato")}");
            if (orda.GetValueOrDefault("stato") != "Resting")
            { Console.WriteLine("  FALLITA: con l'orda viva il santuario non riposa"); ok = false; }

            int aTerraPrima = int.TryParse(orda.GetValueOrDefault("cristalli alti a terra"), out int atp) ? atp : -1;
            orda = capo.StatoSantuario("orda uccidi");
            Console.WriteLine($"  orda uccisa: {Sonda.Descrivi(orda)}");
            if (orda.GetValueOrDefault("orda") != "0" || orda.GetValueOrDefault("capi") != "0"
                || orda.GetValueOrDefault("in attesa") != "0")
            { Console.WriteLine("  FALLITA: uccisa l'orda, qualcosa resta vivo o in attesa"); ok = false; }
            if (orda.GetValueOrDefault("cristalli alti a terra") != (aTerraPrima + 2).ToString())
            { Console.WriteLine("  FALLITA: i mini boss non hanno lasciato cadere i due cristalli"); ok = false; }

            capo.Admin("santuario riposo");
            capo.Attendi(() => false, 1.5);
            orda = capo.StatoSantuario();
            if (orda.GetValueOrDefault("stato") != "Closed")
            { Console.WriteLine($"  FALLITA: morta l'orda e finito il riposo, il santuario e' {orda.GetValueOrDefault("stato")}"); ok = false; }
            // I cristalli dei mini boss restano a terra, e uno morto ancora dentro
            // il santuario lascia il suo davanti all'ingresso: le sonde lo
            // raccoglierebbero nel passo dopo, che conta i cristalli di ognuna.
            capo.Admin("contacristalli azzera");
            // Contro l'orda non si muore, si va a terra per 30 secondi (B1): le
            // prove dopo vogliono le sonde in piedi, e le si rialza d'ufficio.
            RialzaTutte(ps);

            // --- rituale incompleto (Tommaso, A1a3c2a): si apre in dieci, ne
            // entrano nove, e una fazione non ha piu' i suoi cinque. Senza
            // offerte non succede niente e il santuario non riposa; con le
            // offerte i cristalli si perdono, la terra non cambia, e riposa.
            bool ApriInNove()
            {
                foreach (var p in ps) p.Admin("tp 30 30");
                AllIngresso(ps.Take(10).ToArray());
                capo.Attendi(() => false, 2.5);
                foreach (var p in ps.Take(9)) Entra(p);
                Aggiorna(ps);
                return ps.Take(9).All(Dentro) && !Dentro(ps[9]);
            }
            capo.Admin("santuario riposo");
            capo.Admin("give Crystal 1 Precursor");
            epico.Admin("give Crystal 1 Epic");
            bool nove = ApriInNove();
            capo.Admin("santuario chiudi");
            if (!nove) { Console.WriteLine("  FALLITA: non si e' aperto per i nove"); ok = false; }

            // Anche qui il Custode si e' svegliato, coi nove e la terra al 100%:
            // 600 per giocatore.
            var custodeNove = StatoCustode(capo);
            Console.WriteLine($"  il Custode, in nove: {Sonda.Descrivi(custodeNove)}");
            if (custodeNove.GetValueOrDefault("stato") != "sveglio" || Sonda.Numero(custodeNove, "piena") != 5400)
            { Console.WriteLine("  FALLITA: in nove con la terra al 100% il Custode doveva svegliarsi con vita 5400"); ok = false; }

            // --- vince il Custode (B4): tutti e nove a terra nello stesso
            // momento. Fuori tutti, in piedi e con lo zaino intatto, il Custode a
            // vita piena, e mezz'ora di riposo.
            foreach (var p in ps.Take(9)) p.Admin("aterra cadi");
            capo.Attendi(() => false, 2.0);
            Aggiorna(ps);
            var vinto = StatoCustode(capo);
            int fuori = ps.Take(9).Count(p => !Dentro(p) && Dist(p.X, p.Z, IngressoXZ, IngressoXZ) < 3f);
            int inPiedi = ps.Take(9).Count(p => !p.Stato(p.Id).ATerra);
            Console.WriteLine($"  tutti e nove a terra: fuori davanti all'ingresso {fuori}/9, in piedi {inPiedi}/9, " +
                              $"Precursore {capo.Cristalli(CrystalType.Precursor)}, Epico {epico.Cristalli(CrystalType.Epic)}; " +
                              $"custode {Sonda.Descrivi(vinto)}");
            if (fuori != 9 || inPiedi != 9)
            { Console.WriteLine("  FALLITA: vinto il Custode, il santuario non ha rimesso fuori tutti in piedi"); ok = false; }
            if (capo.Cristalli(CrystalType.Precursor) != 1 || epico.Cristalli(CrystalType.Epic) != 1)
            { Console.WriteLine("  FALLITA: vinto il Custode, qualcuno ha perso un cristallo"); ok = false; }
            if (vinto.GetValueOrDefault("stato") != "dorme" || Sonda.Numero(vinto, "vita") != Sonda.Numero(vinto, "piena"))
            { Console.WriteLine("  FALLITA: vinto, il Custode non dorme a vita piena"); ok = false; }
            if (!RiposaPer(capo, 1800, "dopo la vittoria del Custode")) ok = false;

            // --- battuto, ma nessuno offre: tre ore di riposo, nessun cristallo perso
            capo.Admin("santuario riposo");
            RialzaTutte(ps);
            bool noveDiNuovo = ApriInNove();
            capo.Admin("santuario chiudi");
            StatoCustode(capo, "uccidi");
            capo.UltimoRituale = null;
            capo.Admin("santuario chiudi");
            capo.Attendi(() => capo.UltimoRituale != null, 3);
            Console.WriteLine($"  in nove, battuto senza offerte: entrati={noveDiNuovo}, Precursore {capo.Cristalli(CrystalType.Precursor)}, " +
                              $"Epico {epico.Cristalli(CrystalType.Epic)}, risposta \"{capo.UltimoRituale?.Refusal}\"");
            if (!noveDiNuovo) { Console.WriteLine("  FALLITA: finito il riposo non si e' riaperto per i nove"); ok = false; }
            if (capo.Cristalli(CrystalType.Precursor) != 1 || epico.Cristalli(CrystalType.Epic) != 1)
            { Console.WriteLine("  FALLITA: senza offerte qualcuno ha perso un cristallo"); ok = false; }
            if (capo.UltimoRituale?.Refusal?.Contains("nessuno ha offerto") != true)
            { Console.WriteLine("  FALLITA: battuto senza offerte, il santuario non l'ha detto"); ok = false; }
            if (!RiposaPer(capo, 3 * 3600, "battuto senza offerte")) ok = false;

            // --- ora si offre: rituale incompleto.
            // Nessun Echo d'altre prove in giro: si contano quelli del rito.
            capo.Admin("santuario riposo");
            capo.StatoEchi("uccidi");
            RialzaTutte(ps);
            bool noveAncora = ApriInNove();
            capo.Admin("santuario chiudi");
            StatoCustode(capo, "uccidi");
            RialzaTutte(ps);
            capo.Rituale(CentroDelMondo, CrystalType.Precursor);
            epico.Rituale(CentroDelMondo, CrystalType.Epic);
            capo.Attendi(() => capo.UltimoRituale?.Accepted == true, 4);
            epico.Attendi(() => epico.UltimoRituale?.Accepted == true, 4);
            capo.Admin("santuario chiudi");
            capo.Attendi(() => capo.Cristalli(CrystalType.Precursor) == 0, 6);
            epico.Attendi(() => epico.Cristalli(CrystalType.Epic) == 0, 3);
            capo.Attendi(() => capo.UltimoRituale?.Bane != null, 3);
            Console.WriteLine($"  in nove, con le offerte: riaperto={noveAncora}, Precursore {capo.Cristalli(CrystalType.Precursor)}, " +
                              $"Epico {epico.Cristalli(CrystalType.Epic)}, chunk piu' arido {ChunkPiuArido(capo)}/255, " +
                              $"risposta \"{capo.UltimoRituale?.Bane}\"");
            if (!noveAncora) { Console.WriteLine("  FALLITA: finito il riposo non si e' riaperto per i nove"); ok = false; }
            if (!RiposaPer(capo, 3600, "dopo il rituale incompleto")) ok = false;
            if (capo.Cristalli(CrystalType.Precursor) != 0 || epico.Cristalli(CrystalType.Epic) != 0)
            { Console.WriteLine("  FALLITA: nel rituale incompleto i cristalli offerti non si sono persi"); ok = false; }
            if (ChunkPiuArido(capo) != 255)
            { Console.WriteLine("  FALLITA: il rituale incompleto ha cambiato la terra"); ok = false; }
            if (capo.UltimoRituale?.Bane?.Contains("incompleto") != true)
            { Console.WriteLine("  FALLITA: il rituale incompleto non ha risposto"); ok = false; }

            // Gli Echi del rito incompleto (proposta A1a4, punto 8): uno
            // schieramento per cristallo offerto, di casa dentro il santuario.
            // Epico: 6 Eco, 2 Vaganti, un Divoratore; Precursore: 6 Eco, 2
            // Vaganti, un Araldo. Nessuno porta il cristallo: e' gia' tornato in
            // circolo. Non sono l'orda: il santuario non ne conta nessuno.
            var echiRito = capo.StatoEchi();
            var ordaRito = capo.StatoSantuario();
            Console.WriteLine($"  echi del rito incompleto: {Sonda.Descrivi(echiRito)}; orda {ordaRito.GetValueOrDefault("orda")}, " +
                              $"capi {ordaRito.GetValueOrDefault("capi")}");
            if (Sonda.Numero(echiRito, "eco") != 12 || Sonda.Numero(echiRito, "vaganti") != 4
                || Sonda.Numero(echiRito, "divoratori") != 1 || Sonda.Numero(echiRito, "araldi") != 1)
            { Console.WriteLine("  FALLITA: il rito incompleto non ha chiamato gli Echi di un Epico e di un Precursore"); ok = false; }
            if (Sonda.Numero(echiRito, "di casa nel santuario") != 18)
            { Console.WriteLine("  FALLITA: gli Echi del rito incompleto non sono di casa nel santuario"); ok = false; }
            if (Sonda.Numero(echiRito, "con cristallo") != 0)
            { Console.WriteLine("  FALLITA: gli Echi del rito incompleto portano un cristallo che era gia' perso"); ok = false; }
            if (ordaRito.GetValueOrDefault("orda") != "0" || ordaRito.GetValueOrDefault("capi") != "0")
            { Console.WriteLine("  FALLITA: il rito incompleto ha sprigionato l'orda"); ok = false; }
            var echiUccisi = capo.StatoEchi("uccidi");
            // Il confronto e' con un attimo prima, non con prima del rito: e'
            // rimasto cosi' da quando chi moriva per gli Echi lasciava cadere lo
            // zaino (A12, annullato da B1).
            if (Sonda.Numero(echiUccisi, "cristalli alti a terra") != Sonda.Numero(echiRito, "cristalli alti a terra"))
            { Console.WriteLine($"  FALLITA: uccisi gli Echi del rito incompleto, e' caduto un cristallo: {Sonda.Descrivi(echiUccisi)}"); ok = false; }
            // Chi e' andato a terra per gli Echi si rialza d'ufficio (B1).
            RialzaTutte(ps);

            // E ora riposa: con tutte le condizioni resta chiuso.
            capo.Admin("give Crystal 1 Precursor");
            epico.Admin("give Crystal 1 Epic");
            foreach (var p in ps) p.Admin("tp 30 30");
            AllIngresso(ps.Take(10).ToArray());
            capo.Attendi(() => false, 2.5);
            Entra(capo);
            Console.WriteLine($"  dopo il rituale incompleto, con tutte le condizioni: dentro={Dentro(capo)}");
            if (Dentro(capo)) { Console.WriteLine("  FALLITA: dopo il rituale incompleto il santuario non riposa"); ok = false; }

            // Si rimette tutto com'era, anche se qualcosa sopra e' fallito.
            capo.Admin("santuario riposo");
            capo.Admin("setvitality 1");
            foreach (var p in ps) { p.Admin("tp 30 30"); p.Admin("clearinv"); }
            capo.Attendi(() => false, 1.0);

            if (ok) Console.WriteLine("  OK: il santuario si apre solo alle condizioni, conta chi e' dentro, e ripara solo sotto il 25%");
            return ok;
        }
        finally
        {
            foreach (var p in ps) p.Dispose();
        }
    }

    // ---- 15b2. il Custode -------------------------------------------------------
    //
    // Decisioni di Tommaso (backlog B3, decisioni/boss.md): il Custode c'e
    // sempre dentro il santuario e dorme; si sveglia quando l'ingresso si
    // richiude (lo prova "santuario"); quattro fasce secondo la vitalita, e la
    // vita per giocatore dentro al risveglio. Qui, con una sonda sola e il
    // comando admin "custode": le fasce, che addormentato non attacca, che
    // sveglio manda a terra chi e dentro e poi torna a dormire, e che battuto
    // ne nasce un altro.

    static Dictionary<string, string> StatoCustode(Sonda s, string argomenti = "")
    {
        var r = s.ChiediAdmin(("custode " + argomenti).Trim(), "custode: ");
        var stato = new Dictionary<string, string>();
        if (r == null) return stato;
        foreach (var voce in r.Split(", "))
        {
            int sp = voce.LastIndexOf(' ');
            if (sp > 0) stato[voce[..sp]] = voce[(sp + 1)..];
        }
        return stato;
    }

    public static bool Custode(string token, string host, int port)
    {
        Console.WriteLine("--- il Custode: dorme nel santuario, quattro fasce, vita per chi e' dentro, a terra chi perde");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        try
        {
            s.Admin("santuario angolo 0");
            s.Admin("santuario riposo");
            s.Admin("setvitality 1");
            s.Admin($"tp {IngressoXZ.ToString(Inv)} {IngressoXZ.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, IngressoXZ, IngressoXZ) < 2f, 6);
            s.Attendi(() => false, 1.5);   // il secondo del santuario: lo sposta al centro

            var st = StatoCustode(s);
            float dalCentro = st.TryGetValue("dal centro", out var dc) && float.TryParse(dc, System.Globalization.NumberStyles.Float, Inv, out var f) ? f : -1f;
            EntityState visto;
            lock (s.Mondo) visto = s.Mondo.Values.FirstOrDefault(e => e.Type == EntityType.Keeper);
            Console.WriteLine($"  all'inizio: {Sonda.Descrivi(st)}; visto dal client: " +
                              (visto == null ? "no" : $"vita {visto.Extra0}, piena {visto.Extra1}, sveglio {visto.Extra2}, fascia {visto.Extra3}, " +
                               $"a {Dist(visto.X, visto.Z, CentroXZ, CentroXZ):F1} m dal centro"));
            if (st.GetValueOrDefault("stato") != "dorme" || dalCentro < 0f || dalCentro > 0.5f)
            { Console.WriteLine("  FALLITA: il Custode non dorme al centro del santuario"); ok = false; }
            if (visto == null || visto.Extra2 != 0f || visto.Extra3 != 2)
            { Console.WriteLine("  FALLITA: il client non vede il Custode addormentato con la fascia della terra viva"); ok = false; }

            // --- le quattro fasce, svegliato d'ufficio "come se" dentro fossero in tre
            var fasce = new (string Vit, int Fascia, int PerGiocatore, int Danno)[]
            {
                ("0.02",  0, 250, 25),   // carestia
                ("0.2",   1, 400, 35),   // dal 5% al 25%
                ("0.625", 2, 600, 50),   // sopra il 25%
                ("1.2",   3, 800, 60),   // era rigogliosa
            };
            foreach (var (vit, fascia, perG, danno) in fasce)
            {
                s.Admin($"setvitality {vit}");
                s.Attendi(() => false, 0.3);
                var sv = StatoCustode(s, "sveglia 3");
                Console.WriteLine($"  terra a {vit}, svegliato in tre: {Sonda.Descrivi(sv)}");
                if (sv.GetValueOrDefault("stato") != "sveglio" || Sonda.Numero(sv, "fascia") != fascia
                    || Sonda.Numero(sv, "piena") != 3 * perG || Sonda.Numero(sv, "vita") != 3 * perG
                    || Sonda.Numero(sv, "danno") != danno)
                { Console.WriteLine($"  FALLITA: terra a {vit}: atteso fascia {fascia}, vita {3 * perG}, danno {danno}"); ok = false; }
                var dorme = StatoCustode(s, "dormi");
                if (dorme.GetValueOrDefault("stato") != "dorme")
                { Console.WriteLine("  FALLITA: il Custode non torna a dormire d'ufficio"); ok = false; }
            }
            s.Admin("setvitality 1");
            s.Attendi(() => false, 1.2);

            // --- addormentato non attacca: tre secondi accanto, vita intatta
            float vx = CentroXZ + 1.5f * Diag, vz = CentroXZ + 1.5f * Diag;
            s.Admin("sethp 100");
            s.Admin($"tp {vx.ToString(Inv)} {vz.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, vx, vz) < 1f, 6);
            s.Cammina(0f, 0f, 0.1);
            s.Attendi(() => false, 3.0);
            var accanto = s.Stato(s.Id);
            Console.WriteLine($"  tre secondi accanto al Custode che dorme: vita {accanto.Vita}, a terra {accanto.ATerra}, dentro {Dentro(s)}");
            if (!Dentro(s)) { Console.WriteLine("  FALLITA: la sonda non e' dentro il santuario"); ok = false; }
            if (accanto.Vita != 100f || accanto.ATerra) { Console.WriteLine("  FALLITA: il Custode che dorme ha attaccato"); ok = false; }

            // --- sveglio: la vita e' per chi e' dentro (una sonda), e la manda a terra
            var sveglio = StatoCustode(s, "sveglia");
            Console.WriteLine($"  svegliato con la sonda dentro: {Sonda.Descrivi(sveglio)}");
            if (Sonda.Numero(sveglio, "piena") != 600 || Sonda.Numero(sveglio, "fascia") != 2)
            { Console.WriteLine("  FALLITA: con una sonda dentro e la terra al 100% la vita doveva essere 600"); ok = false; }
            bool caduta = s.Attendi(() => s.Stato(s.Id).ATerra, 12);
            var giu = s.Stato(s.Id);
            Console.WriteLine($"  contro il Custode sveglio: a terra={giu.ATerra}, morta={giu.Morto}, vita {giu.Vita}");
            if (!caduta || giu.Morto) { Console.WriteLine("  FALLITA: contro il Custode la sonda doveva andare a terra, non morire"); ok = false; }

            // --- nessuno in piedi dentro: torna a dormire, a vita piena
            s.Attendi(() => false, 1.5);
            var riposa = StatoCustode(s);
            Console.WriteLine($"  con la sonda a terra: {Sonda.Descrivi(riposa)}");
            if (riposa.GetValueOrDefault("stato") != "dorme" || Sonda.Numero(riposa, "vita") != Sonda.Numero(riposa, "piena"))
            { Console.WriteLine("  FALLITA: con nessuno in piedi dentro il Custode non torna a dormire a vita piena"); ok = false; }
            s.Admin("aterra rialza");
            s.Admin("sethp 100");
            s.Attendi(() => false, 2.0);
            if (s.Stato(s.Id).Vita != 100f) { Console.WriteLine("  FALLITA: rialzata accanto al Custode che dorme, e' stata colpita"); ok = false; }

            // --- battuto: se ne va, e ne nasce un altro addormentato
            string idPrima = StatoCustode(s).GetValueOrDefault("id");
            StatoCustode(s, "sveglia");
            var morto = StatoCustode(s, "uccidi");
            s.Attendi(() => false, 1.5);
            var nuovo = StatoCustode(s);
            Console.WriteLine($"  ucciso d'ufficio: subito '{Sonda.Descrivi(morto)}', dopo un secondo {Sonda.Descrivi(nuovo)}");
            if (morto.GetValueOrDefault("stato") != "assente") { Console.WriteLine("  FALLITA: ucciso, il Custode e' ancora li'"); ok = false; }
            if (nuovo.GetValueOrDefault("stato") != "dorme" || nuovo.GetValueOrDefault("id") == idPrima)
            { Console.WriteLine("  FALLITA: battuto il Custode, non ne e' nato un altro addormentato"); ok = false; }
        }
        finally
        {
            s.Admin("custode dormi");
            s.Admin("setvitality 1");
            s.Admin("aterra rialza");
            s.Admin("tp 30 30");
            s.Admin("sethp 1000");
            s.Attendi(() => false, 0.5);
        }
        if (ok) Console.WriteLine("  OK: il Custode dorme nel santuario, ha quattro fasce, vita per chi e' dentro, e chi perde va a terra");
        return ok;
    }

    // ---- 15b3. le mosse del Custode ---------------------------------------------
    //
    // Backlog B5 (decisioni/boss.md): il colpo a terra ogni 10 secondi prende
    // tutti entro 6 metri; la carica va su chi gli ha fatto piu' danno. Qui due
    // sonde, una a 4,5 metri dal centro e una a 7 dall'altra parte, con la terra
    // al 20% (danno 35: la vita di una sonda arriva al massimo a 100). Le mosse
    // si chiedono d'ufficio ("custode colpo", "custode carica"), poi si guarda
    // che arrivino anche da sole al loro ritmo.

    static ulong IdNumero(Dictionary<string, string> stato, string chiave) =>
        ulong.TryParse(stato.GetValueOrDefault(chiave), out var v) ? v : 0UL;

    static void MettiIn(Sonda s, float x, float z)
    {
        // Curata prima di arrivare: accanto al Custode, con poca vita, andrebbe
        // a terra prima del "sethp" (giro 3: i pugni dopo andavano a vuoto).
        s.Admin("aterra rialza");
        s.Admin("sethp 100");
        s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
        s.Attendi(() => Dist(s.X, s.Z, x, z) < 1f, 6);
        s.Cammina(0f, 0f, 0.1);
        s.Admin("sethp 100");
    }

    public static bool MosseDelCustode(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- mosse del Custode: il colpo a terra prende chi e' vicino e non chi e' lontano, la carica va su chi picchia di piu'");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        float vicinoXZ  = CentroXZ + 4.5f * Diag;   // 4,5 m dal centro
        float lontanoXZ = CentroXZ - 7f * Diag;     // 7 m dall'altra parte, dentro il muro
        try
        {
            a.Admin("santuario angolo 0");
            a.Admin("santuario riposo");
            a.Admin("setvitality 0.2");
            a.Admin("custode dormi");
            a.Attendi(() => false, 1.5);   // il secondo del santuario: lo sposta al centro
            MettiIn(a, vicinoXZ, vicinoXZ);
            MettiIn(b, lontanoXZ, lontanoXZ);
            a.Attendi(() => false, 0.5);
            if (!Dentro(a) || !Dentro(b)) { Console.WriteLine("  FALLITA: le sonde non sono dentro il santuario"); ok = false; }

            // --- colpo a terra: prende la vicina, non la lontana
            var sv = StatoCustode(a, "sveglia 2");
            Console.WriteLine($"  svegliato in due, terra al 20%: {Sonda.Descrivi(sv)}");
            if (sv.GetValueOrDefault("stato") != "sveglio" || Sonda.Numero(sv, "danno") != 35
                || Sonda.Numero(sv, "colpi a terra") != 0 || Sonda.Numero(sv, "prossimo colpo") < 9)
            { Console.WriteLine("  FALLITA: al risveglio il Custode doveva avere danno 35, nessun colpo a terra e il prossimo fra 10 secondi"); ok = false; }
            // La vita si legge prima e dopo: dopo "sethp" lo stato visto puo'
            // arrivare in ritardo (giro 2: la lontana letta a 74 senza colpi).
            a.Attendi(() => a.Stato(a.Id).Vita == 100f && b.Stato(b.Id).Vita == 100f, 2);
            float vaPrima = a.Stato(a.Id).Vita, vbPrima = b.Stato(b.Id).Vita;
            var colpo = StatoCustode(a, "colpo");
            a.Attendi(() => false, 0.4);
            var va = a.Stato(a.Id); var vb = b.Stato(b.Id);
            Console.WriteLine($"  colpo a terra d'ufficio: colpi {Sonda.Numero(colpo, "colpi a terra")}; " +
                              $"vicina (4,5 m) vita {vaPrima} -> {va.Vita}, lontana (7 m) vita {vbPrima} -> {vb.Vita}");
            if (Sonda.Numero(colpo, "colpi a terra") != 1) { Console.WriteLine("  FALLITA: il colpo a terra non e' partito"); ok = false; }
            // Il colpo toglie 35: con la rigenerazione ferma delle sonde (P4)
            // nessun punto rigenerato nei 0,4 secondi dopo (P3).
            if (va.Vita > vaPrima - 35f) { Console.WriteLine("  FALLITA: il colpo a terra non ha preso la sonda a 4,5 metri"); ok = false; }
            if (vb.Vita < vbPrima) { Console.WriteLine("  FALLITA: il colpo a terra ha preso la sonda a 7 metri"); ok = false; }

            // --- carica: la sonda A lo picchia, poi va lontano; la B gli sta
            // addosso, ed e' la piu' vicina. La carica va su A.
            var pos = StatoCustode(a);
            float kx = float.Parse(pos.GetValueOrDefault("x") ?? "0", Inv), kz = float.Parse(pos.GetValueOrDefault("z") ?? "0", Inv);
            MettiIn(a, kx, kz);
            a.Colpisci(1.0);
            if (a.Stato(a.Id).ATerra) { MettiIn(a, kx, kz); a.Colpisci(1.0); }
            var picchiato = StatoCustode(a);
            Console.WriteLine($"  dopo un secondo di pugni: vita {Sonda.Numero(picchiato, "vita")}/{Sonda.Numero(picchiato, "piena")}, " +
                              $"piu' danno {IdNumero(picchiato, "piu danno")} (A e' {a.Id})");
            if (IdNumero(picchiato, "piu danno") != a.Id) { Console.WriteLine("  FALLITA: il Custode non ricorda chi l'ha picchiato"); ok = false; }
            pos = StatoCustode(a);
            kx = float.Parse(pos.GetValueOrDefault("x") ?? "0", Inv); kz = float.Parse(pos.GetValueOrDefault("z") ?? "0", Inv);
            MettiIn(b, kx + 1f * Diag, kz + 1f * Diag);
            MettiIn(a, lontanoXZ, lontanoXZ);
            float vitaPrima = a.Stato(a.Id).Vita;
            lock (a.Mondo) a.BitDelCustodeVisti = 0;
            var carica = StatoCustode(a, "carica");
            Console.WriteLine($"  carica d'ufficio: {Sonda.Descrivi(carica)}");
            if (IdNumero(carica, "carica") != a.Id) { Console.WriteLine("  FALLITA: la carica non e' andata su chi l'ha picchiato di piu'"); ok = false; }
            bool presa = a.Attendi(() => a.Stato(a.Id).Vita < vitaPrima, 3);
            var arrivato = StatoCustode(a);
            float dA = Dist(float.Parse(arrivato.GetValueOrDefault("x") ?? "0", Inv), float.Parse(arrivato.GetValueOrDefault("z") ?? "0", Inv), a.X, a.Z);
            Console.WriteLine($"  dopo la carica: A vita {vitaPrima} -> {a.Stato(a.Id).Vita}, Custode a {dA:F1} m da A, B vita {b.Stato(b.Id).Vita}");
            if (!presa || dA > 3.5f) { Console.WriteLine("  FALLITA: la carica non ha raggiunto e colpito chi l'ha picchiato"); ok = false; }
            // B7: il client deve sapere che carica (bit Charging nei Flags).
            uint bitCarica; lock (a.Mondo) bitCarica = a.BitDelCustodeVisti;
            Console.WriteLine($"  bit visti dal client durante la carica: {bitCarica} (carica {((bitCarica & KeeperState.Charging) != 0 ? "si" : "no")})");
            if ((bitCarica & KeeperState.Charging) == 0) { Console.WriteLine("  FALLITA: il client non ha visto il segno della carica"); ok = false; }

            // --- da sole, al loro ritmo: in 18 secondi un altro colpo a terra
            // (ogni 10) e un'altra carica (ogni 12). Le sonde si curano e si
            // rialzano, e A torna lontano.
            MettiIn(b, CentroXZ, CentroXZ);
            MettiIn(a, lontanoXZ, lontanoXZ);
            var fine = DateTime.UtcNow.AddSeconds(18);
            Dictionary<string, string> ritmo = StatoCustode(a);
            lock (a.Mondo) a.BitDelCustodeVisti = 0;
            while (DateTime.UtcNow < fine)
            {
                ritmo = StatoCustode(a);
                if (Sonda.Numero(ritmo, "colpi a terra") >= 2 && Sonda.Numero(ritmo, "cariche") >= 2) break;
                foreach (var p in new[] { a, b }) { p.Admin("aterra rialza"); p.Admin("sethp 100"); }
                // Sotto i 4 metri non carica: se il Custode e' arrivato addosso
                // ad A, A va dall'altra parte, e B resta al centro, la piu' vicina.
                if (IdNumero(ritmo, "carica") == 0 &&
                    float.TryParse(ritmo.GetValueOrDefault("x"), System.Globalization.NumberStyles.Float, Inv, out var rx) &&
                    float.TryParse(ritmo.GetValueOrDefault("z"), System.Globalization.NumberStyles.Float, Inv, out var rz) &&
                    Dist(rx, rz, a.X, a.Z) < 5f)
                {
                    float altro = Dist(rx, rz, lontanoXZ, lontanoXZ) > Dist(rx, rz, CentroXZ + 7f * Diag, CentroXZ + 7f * Diag)
                        ? lontanoXZ : CentroXZ + 7f * Diag;
                    MettiIn(b, CentroXZ, CentroXZ);
                    MettiIn(a, altro, altro);
                }
                a.Attendi(() => false, 0.5);
            }
            Console.WriteLine($"  al loro ritmo: colpi a terra {Sonda.Numero(ritmo, "colpi a terra")}, cariche {Sonda.Numero(ritmo, "cariche")}");
            if (Sonda.Numero(ritmo, "colpi a terra") < 2) { Console.WriteLine("  FALLITA: il colpo a terra non torna da solo ogni 10 secondi"); ok = false; }
            if (Sonda.Numero(ritmo, "cariche") < 2) { Console.WriteLine("  FALLITA: la carica non torna da sola"); ok = false; }
            // B7: il colpo al suo ritmo si prepara per un secondo, e il client
            // lo vede (bit SlamWindup): e quello che gli fa disegnare il cerchio.
            uint bitRitmo; lock (a.Mondo) bitRitmo = a.BitDelCustodeVisti;
            Console.WriteLine($"  bit visti dal client al loro ritmo: {bitRitmo} (preparazione {((bitRitmo & KeeperState.SlamWindup) != 0 ? "si" : "no")})");
            if ((bitRitmo & KeeperState.SlamWindup) == 0) { Console.WriteLine("  FALLITA: il client non ha visto la preparazione del colpo a terra"); ok = false; }

            // --- tornato a dormire, le mosse ripartono da zero
            var dorme = StatoCustode(a, "dormi");
            if (Sonda.Numero(dorme, "colpi a terra") != 0 || IdNumero(dorme, "piu danno") != 0)
            { Console.WriteLine("  FALLITA: addormentato, il Custode ricorda ancora mosse e danni"); ok = false; }
        }
        finally
        {
            a.Admin("custode dormi");
            a.Admin("setvitality 1");
            foreach (var p in new[] { a, b }) { p.Admin("aterra rialza"); p.Admin("tp 30 30"); p.Admin("sethp 1000"); }
            a.Attendi(() => false, 0.5);
        }
        if (ok) Console.WriteLine("  OK: il colpo a terra prende chi e' entro 6 metri e non chi e' lontano, la carica va su chi picchia di piu'");
        return ok;
    }

    // ---- 15b3b. il sonno del Custode sui guaritori --------------------------------
    //
    // Backlog B8 (decisioni/boss.md): ogni 40 secondi il Custode blocca per 30
    // le abilita' di chi ha curato negli ultimi 10. Qui A e' il Discepolo dei
    // Radicati (Linfa), B un alleato ferito, tutti e due dentro il santuario.
    // Il sonno si chiede d'ufficio ("custode sonno"): senza cure salta, dopo
    // una Linfa prende A e non B, A non usa piu' abilita', chi dorme gia' non
    // si riaddormenta, e una cura di piu' di 10 secondi fa non conta.

    public static bool SonnoDelCustode(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- sonno del Custode: chi ha curato negli ultimi 10 secondi perde le abilita' per 30, chi non cura no");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        string Effetti(Sonda s) { Pausa(0.15); return a.ChiediAdmin(s == a ? "effetto stato" : $"effetto stato {s.Id}", "effetto: ") ?? "(nessuna risposta)"; }
        uint idComando = 940;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        // Linfa nel primo slot attivo, ricariche azzerate, su B.
        CommandResultMsg Linfa()
        {
            var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = AbilityId.RootedSap }));
            if (r == null || !r.Success) Male($"Linfa nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            r = Comanda(CommandType.UseAbility, P(new UseAbilityCommand
                { Ability = AbilityId.RootedSap, Yaw = 90f, TargetEntityId = b.Id }));
            Pausa(0.2);
            return r;
        }
        // Tutte e due in piedi; B ferito, perche' la Linfa abbia da curare.
        void InPiedi(int vitaB = 100)
        {
            foreach (var s in new[] { a, b }) { s.Admin("aterra rialza"); s.Admin("sethp 100"); }
            if (vitaB < 100) b.Admin($"sethp {vitaB}");
            Aspetta(() => a.Stato(b.Id).Vita <= vitaB && !a.Stato(a.Id).ATerra, 2);
        }
        // I secondi di "zittito Ns" nella riga degli effetti, -1 se non c'e'.
        static float Zittito(string riga)
        {
            int i = riga.IndexOf("zittito ", StringComparison.Ordinal);
            if (i < 0) return -1f;
            int f = riga.IndexOf('s', i + 8);
            return f > i && float.TryParse(riga[(i + 8)..f], System.Globalization.NumberStyles.Float, Inv, out var v) ? v : -1f;
        }

        float aXZ = CentroXZ + 5f * Diag;   // 5 m dal centro
        float bXZ = CentroXZ - 5f * Diag;   // 5 m dall'altra parte: 10 m da A, dentro la Linfa (15)
        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 1");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi discepolo", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca discepolo");
            Pausa(0.3);

            a.Admin("santuario angolo 0");
            a.Admin("santuario riposo");
            a.Admin("setvitality 0.2");
            a.Admin("custode dormi");
            Pausa(1.5);   // il secondo del santuario: lo sposta al centro
            MettiIn(a, aXZ, aXZ);
            MettiIn(b, bXZ, bXZ);
            Pausa(0.5);
            if (!Dentro(a) || !Dentro(b)) Male("le sonde non sono dentro il santuario");

            // --- al risveglio: nessun sonno, il primo fra 40 secondi
            var sv = StatoCustode(a, "sveglia 2");
            Console.WriteLine($"  svegliato: sonni {Sonda.Numero(sv, "sonni")}, prossimo sonno {Sonda.Numero(sv, "prossimo sonno")} s");
            if (sv.GetValueOrDefault("stato") != "sveglio" || Sonda.Numero(sv, "sonni") != 0 || Sonda.Numero(sv, "prossimo sonno") < 38)
                Male("al risveglio il Custode doveva avere nessun sonno e il prossimo fra 40 secondi");

            // --- nessuno ha curato: il sonno salta
            InPiedi();
            var s0 = StatoCustode(a, "sonno");
            Console.WriteLine($"  sonno senza cure: sonni {Sonda.Numero(s0, "sonni")}, ultimo {IdNumero(s0, "ultimo sonno")}, A {Effetti(a)}");
            if (Sonda.Numero(s0, "sonni") != 0 || IdNumero(s0, "ultimo sonno") != 0) Male("senza cure il Custode ha addormentato qualcuno");
            if (Sonda.Numero(s0, "prossimo sonno") < 38) Male("dopo un sonno saltato il prossimo doveva essere fra 40 secondi");

            // --- A cura B con la Linfa: il sonno prende A, non B
            InPiedi(50);
            var r = Linfa();
            Console.WriteLine($"  Linfa su B: {Visto(r)}");
            if (r == null || !r.Success) Male("la Linfa di A su B non e' partita");
            var s1 = StatoCustode(a, "sonno");
            string fxA = Effetti(a), fxB = Effetti(b);
            Console.WriteLine($"  sonno dopo la Linfa: sonni {Sonda.Numero(s1, "sonni")}, ultimo {IdNumero(s1, "ultimo sonno")} (A e' {a.Id}); A {fxA}; B {fxB}");
            if (Sonda.Numero(s1, "sonni") != 1 || IdNumero(s1, "ultimo sonno") != a.Id) Male("il sonno non ha preso chi aveva appena curato");
            float zA = Zittito(fxA);
            if (zA < 28f || zA > 30f) Male($"A doveva essere senza abilita' per 30 secondi, invece {zA}");
            if (Zittito(fxB) >= 0f) Male("il sonno ha preso anche B, che non aveva curato");

            // --- addormentato, A non usa abilita'
            InPiedi(50);
            r = Linfa();
            Console.WriteLine($"  Linfa di A addormentato: {Visto(r)}");
            if (r == null || r.Success || r.ErrorCode != ErrorCode.AbilityNotUsable) Male("addormentato, A usa ancora le abilita'");

            // --- chi dorme gia' non si riaddormenta: il sonno salta
            var s2 = StatoCustode(a, "sonno");
            Console.WriteLine($"  sonno con A che dorme gia': sonni {Sonda.Numero(s2, "sonni")}");
            if (Sonda.Numero(s2, "sonni") != 1) Male("il Custode ha riaddormentato chi dormiva gia'");

            // --- una cura di piu' di 10 secondi fa non conta: A sveglio, nessuna
            // cura per 11 secondi, poi il sonno salta.
            InPiedi(50);
            r = Linfa();   // A dorme: non parte, e non conta come cura
            a.Admin("effetto azzera");
            InPiedi();
            Console.WriteLine($"  svegliato d'ufficio: A {Effetti(a)}");
            var fine = DateTime.UtcNow.AddSeconds(11);
            while (DateTime.UtcNow < fine) { InPiedi(); Pausa(0.5); }
            var s3 = StatoCustode(a, "sonno");
            Console.WriteLine($"  sonno 11 s dopo l'ultima cura: sonni {Sonda.Numero(s3, "sonni")}, A {Effetti(a)}");
            if (Sonda.Numero(s3, "sonni") != 1 || Zittito(Effetti(a)) >= 0f) Male("una cura di piu' di 10 secondi fa ha fatto addormentare A");

            // --- tornato a dormire, il conto riparte da zero
            var dorme = StatoCustode(a, "dormi");
            if (Sonda.Numero(dorme, "sonni") != 0 || IdNumero(dorme, "ultimo sonno") != 0) Male("addormentato, il Custode ricorda ancora i sonni");
        }
        finally
        {
            a.Admin("custode dormi");
            a.Admin("setvitality 1");
            foreach (var s in new[] { a, b })
            {
                s.Admin("aterra rialza"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv");
                s.Admin("tp 30 30"); s.Admin("sethp 1000");
            }
            Pausa(0.5);
        }
        if (ok) Console.WriteLine("  OK: il Custode addormenta chi ha appena curato, per 30 secondi, e lascia stare chi non cura");
        return ok;
    }

    // ---- 15b4. il bottino del Custode ---------------------------------------------
    //
    // Backlog B6 (decisioni/boss.md): battuto, il Custode lascia a terra dentro
    // il santuario un bottino che cresce quando la vitalita cala; mai cristalli
    // Precursore; in era rigogliosa non raddoppia. E a tutti i collegati arriva
    // una voce nel registro con le fazioni che l'hanno vinto, senza nomi.
    //
    // Una sonda dentro, a 7 metri dal centro (le pile cadono fra 2,5 e 5 metri
    // dal Custode: non le raccoglie passando), l'altra fuori, lontana. Il
    // Custode si batte d'ufficio ("custode uccidi") nelle quattro fasce; dopo
    // ogni bottino le pile si tolgono con "remove", per non lasciarle alle
    // prove che vengono dopo. Quantita attese: quelle di Keeper.Loot, tutte
    // provvisorie: se si tarano, qui si cambiano insieme.

    /// Toglie le pile che "pile" vede, e ricomincia finche' ne compaiono: il
    /// server manda solo le 32 entita' piu' vicine, e togliendo quelle in vista
    /// si fa posto a quelle che erano nascoste. Restituisce quante ne ha tolte.
    static int SvuotaSantuario(Sonda s, Func<List<EntityState>> pile)
    {
        int tolte = 0;
        for (int giro = 0; giro < 8; giro++)
        {
            var viste = pile();
            if (viste.Count == 0)
            {
                // Mezzo secondo per lasciar arrivare quelle che erano fuori
                // dal tetto: se non ne arrivano, il santuario e' vuoto.
                s.Attendi(() => false, 0.5);
                if (pile().Count == 0) break;
                continue;
            }
            foreach (var p in viste) s.Admin($"remove {p.EntityId}");
            tolte += viste.Count;
            var ids = viste.Select(p => p.EntityId).ToHashSet();
            s.Attendi(() => !pile().Any(e => ids.Contains(e.EntityId)), 5);
        }
        return tolte;
    }

    public static bool BottinoDelCustode(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- bottino del Custode: cresce quando la terra e' povera, mai Precursori, non raddoppia, e il mondo sa chi l'ha vinto");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        float dentroXZ = CentroXZ - 7f * Diag;
        string nomeA = a.ChiediAdmin("unico chi", "unico: ");
        string nomeB = b.ChiediAdmin("unico chi", "unico: ");
        // Cristalli per grado (sottotipo 1..4) e risorse per tipo.
        const int Comune = 1, Raro = 2, Epico = 3, Precursore = 4;
        var fasce = new (string Vit, int Fascia, string Nome, int Legno, int Comuni, int Rari, int EpiciMin, int EpiciMax)[]
        {
            ("0.02",  0, "carestia",       80, 0, 5, 2, 3),
            ("0.2",   1, "terra povera",   40, 5, 3, 1, 1),
            ("0.625", 2, "terra viva",     20, 3, 0, 0, 0),
            ("1.2",   3, "era rigogliosa", 20, 3, 0, 0, 0),   // come la terra viva: niente raddoppio
        };

        List<EntityState> PileDentro()
        {
            lock (a.Mondo) return a.Mondo.Values
                .Where(e => e.Type == EntityType.DroppedItem && Dist(e.X, e.Z, CentroXZ, CentroXZ) <= 9f)
                .ToList();
        }

        try
        {
            a.Admin("santuario angolo 0");
            a.Admin("santuario riposo");
            a.Admin("custode dormi");
            MettiIn(a, dentroXZ, dentroXZ);
            b.Admin("aterra rialza");
            b.Admin("tp 30 30");
            b.Attendi(() => Dist(b.X, b.Z, 30f, 30f) < 2f, 6);
            a.Attendi(() => false, 1.5);
            if (!Dentro(a)) { Console.WriteLine("  FALLITA: la sonda non e' dentro il santuario"); ok = false; }

            // Pile gia' a terra nel santuario (di prove di prima): si tolgono
            // prima di cominciare. Prima si mettevano solo da parte, ma erano
            // una ventina e il server manda solo le 32 entita' piu' vicine: le
            // pile nuove non ci stavano tutte, una restava nascosta e veniva
            // contata nella fascia dopo (backlog P2, log a14c-giro-2: carestia
            // senza il legno 80, terra viva con legno 100 = 80 + 20).
            int vecchie = SvuotaSantuario(a, PileDentro);
            if (vecchie > 0) Console.WriteLine($"  pile gia' a terra nel santuario prima della prova: {vecchie}, tolte");
            var giaLi = PileDentro().Select(e => e.EntityId).ToHashSet();
            if (giaLi.Count > 0) Console.WriteLine($"  attenzione: {giaLi.Count} pile vecchie non si tolgono, non contano");

            foreach (var (vit, fascia, nome, legno, comuni, rari, epMin, epMax) in fasce)
            {
                a.Admin($"setvitality {vit}");
                a.Admin("santuario riposo");
                a.Attendi(() => Sonda.Numero(StatoCustode(a), "fascia") == fascia, 5);
                var prima = StatoCustode(a);
                if (prima.GetValueOrDefault("stato") != "dorme" || Sonda.Numero(prima, "fascia") != fascia)
                { Console.WriteLine($"  FALLITA: terra a {vit}: il Custode non dorme con la fascia {fascia} ({Sonda.Descrivi(prima)})"); ok = false; continue; }

                int voceA0, voceB0;
                lock (a.Eventi) voceA0 = a.Eventi.Count(e => e.Kind == WorldEventKind.KeeperDefeated);
                lock (b.Eventi) voceB0 = b.Eventi.Count(e => e.Kind == WorldEventKind.KeeperDefeated);

                StatoCustode(a, "uccidi");
                a.Attendi(() => PileDentro().Count(e => !giaLi.Contains(e.EntityId)) >= 4, 5);
                a.Attendi(() => false, 0.7);   // tutte le pile nello stesso snapshot, ma con margine
                var nuove = PileDentro().Where(e => !giaLi.Contains(e.EntityId)).ToList();

                int Quanti(ItemType t, int sub = 0) => nuove.Where(e => e.Extra1 == (int)t && e.Extra3 == sub).Sum(e => (int)e.Extra2);
                int c = Quanti(ItemType.Crystal, Comune), r = Quanti(ItemType.Crystal, Raro),
                    ep = Quanti(ItemType.Crystal, Epico), pr = Quanti(ItemType.Crystal, Precursore);
                int w = Quanti(ItemType.Wood);
                float lontana = nuove.Count == 0 ? 0f : nuove.Max(e => Dist(e.X, e.Z, CentroXZ, CentroXZ));
                Console.WriteLine($"  {nome} (terra a {vit}): {nuove.Count} pile, legno {w}, pietra {Quanti(ItemType.Stone)}, " +
                                  $"cristalli comuni {c}, rari {r}, epici {ep}, precursori {pr}; la piu' lontana a {lontana:F1} m dal centro");

                if (w != legno || c != comuni || r != rari || ep < epMin || ep > epMax)
                { Console.WriteLine($"  FALLITA: {nome}: atteso legno {legno}, comuni {comuni}, rari {rari}, epici {epMin}-{epMax}"); ok = false; }
                if (pr != 0) { Console.WriteLine($"  FALLITA: {nome}: il Custode ha lasciato cristalli Precursore"); ok = false; }
                if (lontana > 8f) { Console.WriteLine($"  FALLITA: {nome}: una pila e' caduta fuori dal santuario"); ok = false; }

                // La voce nel registro, a chi e' dentro e a chi e' lontano. Ogni
                // sonda legge i suoi messaggi solo mentre aspetta: si aspettano
                // tutte e due (giro 1: aspettava solo la prima, e la seconda
                // sembrava non averla ricevuta).
                bool arrivata =
                    a.Attendi(() => { lock (a.Eventi) return a.Eventi.Count(e => e.Kind == WorldEventKind.KeeperDefeated) > voceA0; }, 5)
                  & b.Attendi(() => { lock (b.Eventi) return b.Eventi.Count(e => e.Kind == WorldEventKind.KeeperDefeated) > voceB0; }, 5);
                string testoA, testoB;
                lock (a.Eventi) testoA = a.Eventi.LastOrDefault(e => e.Kind == WorldEventKind.KeeperDefeated)?.Text ?? "(niente)";
                lock (b.Eventi) testoB = b.Eventi.LastOrDefault(e => e.Kind == WorldEventKind.KeeperDefeated)?.Text ?? "(niente)";
                if (fascia == 0) Console.WriteLine($"  voce nel registro: \"{testoA}\"");
                if (!arrivata || testoA != testoB || !testoA.Contains("fazione"))
                { Console.WriteLine($"  FALLITA: {nome}: la voce del Custode battuto non e' arrivata a tutti e due (dentro: \"{testoA}\", fuori: \"{testoB}\")"); ok = false; }
                if ((!string.IsNullOrWhiteSpace(nomeA) && testoA.Contains(nomeA)) || (!string.IsNullOrWhiteSpace(nomeB) && testoA.Contains(nomeB)))
                { Console.WriteLine($"  FALLITA: {nome}: la voce dice il nome di un giocatore"); ok = false; }

                // Via le pile, comprese quelle che fossero rimaste nascoste,
                // perche' non finiscano nel conto della fascia dopo.
                SvuotaSantuario(a, () => PileDentro().Where(e => !giaLi.Contains(e.EntityId)).ToList());
                if (PileDentro().Any(e => !giaLi.Contains(e.EntityId)))
                    Console.WriteLine("  attenzione: alcune pile del bottino sono ancora a terra");
            }
        }
        finally
        {
            // Anche le pile lasciate nel santuario dalle prove di prima (il
            // Custode battuto in "santuario" e "custode"): il mondo di prova
            // resta pulito per chi viene dopo.
            foreach (var p in PileDentro()) a.Admin($"remove {p.EntityId}");
            a.Admin("santuario riposo");
            a.Admin("custode dormi");
            a.Admin("setvitality 1");
            a.Admin("tp 30 30");
            a.Admin("sethp 1000");
            b.Admin("sethp 1000");
            a.Attendi(() => false, 1.2);
        }
        if (ok) Console.WriteLine("  OK: il bottino cresce quando la terra e' povera, mai Precursori, non raddoppia, e la voce arriva a tutti senza nomi");
        return ok;
    }

    // ---- equipaggiamento dal Custode (backlog A14q) ------------------------------
    //
    // decisioni/abilita.md sezione 5: un pezzo d'equipaggiamento cade da un
    // bottino solo se qualcuno l'ha creato, cioe' dalla riserva dei Radicati (i
    // bottini dei covi). Il Custode ne da' uno per fascia: Comune con la terra
    // viva, Raro con la terra povera, Epico in carestia; se manca quel grado il
    // piu' vicino sotto, mai sopra; con la riserva vuota niente.
    //
    // La riserva si riempie con "covi bottino metti" (solo sul server delle
    // prove): spada di ferro Comune, giacca di cuoio Epica, lancia di legno
    // senza grado. Un tipo per grado, cosi' il tipo a terra dice il grado.
    //   terra viva -> la spada (Comune; la giacca Epica e' sopra)
    //   terra povera -> niente Raro ne' Comune: la lancia senza grado
    //   carestia -> la giacca Epica
    //   carestia di nuovo -> riserva vuota: nessun pezzo
    public static bool EquipaggiamentoDalCustode(string token, string host, int port)
    {
        Console.WriteLine("--- equipaggiamento dal Custode: un pezzo dalla riserva dei Radicati, del grado della fascia o sotto");

        using var a = new Sonda(token, host, port);
        if (!a.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }
        float dentroXZ = CentroXZ - 7f * Diag;
        var pezzi = new[] { ItemType.IronSword, ItemType.LeatherJacket, ItemType.WoodSpear };

        List<EntityState> PileDentro()
        {
            lock (a.Mondo) return a.Mondo.Values
                .Where(e => e.Type == EntityType.DroppedItem && Dist(e.X, e.Z, CentroXZ, CentroXZ) <= 9f)
                .ToList();
        }
        List<ItemType> PezziDentro() => PileDentro()
            .Select(e => (ItemType)(int)e.Extra1).Where(t => pezzi.Contains(t)).ToList();
        int Esemplari()
        {
            var r = a.ChiediAdmin("covi bottino", "bottino: ");
            var m = r == null ? null : System.Text.RegularExpressions.Regex.Match(r, @"esemplari (\d+)");
            return m != null && m.Success ? int.Parse(m.Groups[1].Value) : -1;
        }

        try
        {
            a.Admin("santuario angolo 0");
            a.Admin("santuario riposo");
            a.Admin("custode dormi");
            MettiIn(a, dentroXZ, dentroXZ);
            a.Attendi(() => false, 1.5);
            if (!Dentro(a)) { Male("la sonda non e' dentro il santuario"); return false; }
            int vecchie = SvuotaSantuario(a, PileDentro);
            if (vecchie > 0) Console.WriteLine($"  pile gia' a terra nel santuario prima della prova: {vecchie}, tolte");

            if (a.ChiediAdmin("covi bottino svuota", "bottino: ") == null) { Male("il comando covi bottino non risponde"); return false; }
            foreach (var (tipo, grado) in new[] { (ItemType.IronSword, 1), (ItemType.LeatherJacket, 3), (ItemType.WoodSpear, 0) })
            {
                var r = a.ChiediAdmin($"covi bottino metti {tipo} {grado}", "bottino: ");
                if (r == null || !r.StartsWith("messo")) { Male($"{tipo} grado {grado} non entra nella riserva ({r ?? "nessuna risposta"})"); return false; }
            }
            int nella = Esemplari();
            Console.WriteLine($"  riserva dei Radicati: spada di ferro Comune, giacca di cuoio Epica, lancia di legno senza grado; esemplari {nella}");
            if (nella != 3) { Male($"attesi 3 esemplari nella riserva, visti {nella}"); return false; }

            var giri = new (string Vit, int Fascia, string Nome, ItemType? Atteso, int Restano)[]
            {
                ("0.625", 2, "terra viva",   ItemType.IronSword,     2),
                ("0.2",   1, "terra povera", ItemType.WoodSpear,     1),
                ("0.02",  0, "carestia",     ItemType.LeatherJacket, 0),
                ("0.02",  0, "carestia, riserva vuota", null,        0),
            };
            foreach (var (vit, fascia, nome, atteso, restano) in giri)
            {
                a.Admin($"setvitality {vit}");
                a.Admin("santuario riposo");
                a.Attendi(() => Sonda.Numero(StatoCustode(a), "fascia") == fascia, 5);
                var prima = StatoCustode(a);
                if (prima.GetValueOrDefault("stato") != "dorme" || Sonda.Numero(prima, "fascia") != fascia)
                { Male($"{nome}: il Custode non dorme con la fascia {fascia} ({Sonda.Descrivi(prima)})"); continue; }

                StatoCustode(a, "uccidi");
                a.Attendi(() => PileDentro().Count >= 4 && (atteso == null || PezziDentro().Count > 0), 5);
                a.Attendi(() => false, 0.7);
                var visti = PezziDentro();
                int dopo = Esemplari();
                Console.WriteLine($"  {nome}: pezzi a terra [{string.Join(",", visti)}], esemplari nella riserva {dopo}");
                if (atteso == null ? visti.Count != 0 : visti.Count != 1 || visti[0] != atteso)
                    Male($"{nome}: atteso {(atteso == null ? "nessun pezzo" : atteso.ToString())}");
                if (dopo != restano) Male($"{nome}: attesi {restano} esemplari nella riserva, visti {dopo}");

                SvuotaSantuario(a, PileDentro);
            }
        }
        finally
        {
            foreach (var p in PileDentro()) a.Admin($"remove {p.EntityId}");
            a.ChiediAdmin("covi bottino svuota", "bottino: ");
            a.Admin("santuario riposo");
            a.Admin("custode dormi");
            a.Admin("setvitality 1");
            a.Admin("tp 30 30");
            a.Admin("sethp 1000");
            a.Attendi(() => false, 1.2);
        }
        if (ok) Console.WriteLine("  OK: il Custode da' un pezzo della riserva del grado della fascia o sotto, mai sopra, e niente a riserva vuota");
        return ok;
    }

    // ---- 15c. l'era rigogliosa si consuma e raddoppia i drop -------------------
    //
    // Numeri di Tommaso (backlog A1a3b): l'eccedenza sopra il 100% se ne va da
    // sola in 14 giorni; finche dura, sull'isola centrale raddoppia tutto
    // (risorse, cristalli, animali e nascite) e fuori niente. Animali e nascite
    // qui non si provano: la sonda non sa cacciare ne' allevare. Le strutture
    // si' (A1a3b2): una trappola da pesce al centro e una fuori.
    //
    // Due settimane non si aspettano: il comando admin "consumaera" fa passare
    // i giorni come li farebbe passare il tick. Dal 125%, dopo 7 giorni l'era
    // c'e' ancora, dopo altri 7 e' finita. Il riavvio a meta' era lo prova la
    // persistenza, con sonda0003.

    public static bool EraRigogliosa(string token, string host, int port)
    {
        Console.WriteLine("--- era rigogliosa: doppio sull'isola centrale, niente fuori, finisce da sola in 14 giorni");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        s.Admin("setvitality 1");
        s.Admin("clearinv");

        s.Admin("tp 1.25 11.25");
        s.Attendi(() => Dist(s.X, s.Z, 1.25f, 11.25f) < 2f, 8);

        // Le vene si contano sul server (A9a): nell'era sull'isola centrale ce
        // ne sono il doppio, altrove no. La prova della riparazione ha gia'
        // aperto un'era: le vene in piu' rimaste si tolgono prima.
        s.Admin("vene togli-era");
        var venePrima = s.ChiediAdmin("vene", "vene: ");

        s.Admin("setvitality 1.25");
        if (!s.Attendi(() => s.HaEvento(WorldEventKind.BloomBegins), 6))
        { Console.WriteLine("  FALLITA: l'era rigogliosa non e' cominciata"); s.Admin("setvitality 1"); return false; }

        s.Attendi(() => false, 3);
        var veneDopo = s.ChiediAdmin("vene", "vene: ");
        Console.WriteLine($"  vene in equilibrio: {venePrima}");
        Console.WriteLine($"  vene nell'era:      {veneDopo}");
        if (venePrima == null || !venePrima.Contains("fazione 100/0/0, intermedie 144/36/0, centro 0/9/3,"))
        { Console.WriteLine("  FALLITA: prima dell'era le vene non sono quelle attese"); ok = false; }
        if (veneDopo == null || !veneDopo.Contains("fazione 100/0/0, intermedie 144/36/0, centro 0/18/6,"))
        { Console.WriteLine("  FALLITA: nell'era le vene del centro non sono raddoppiate (o e' cambiato il resto)"); ok = false; }

        // Un nodo di ferro e uno di pietra piantati d'ufficio, la' dove sta la
        // sonda: prima fuori dall'isola centrale, poi dentro.
        var piantati = new List<ulong>();
        // Una volta, nel primo giro di A5, i nodi fuori dall'isola centrale non
        // sono comparsi, e il log di quel giro non c'e' piu'. Come per la
        // trappola: si scrive dov'era la sonda e cosa vedeva, e si ripianta una
        // volta (backlog P1b). I nodi piantati due volte si tolgono tutti alla
        // fine, con Ripulisci.
        (EntityState Ferro, EntityState Pietra) Pianta(float nx, float nz)
        {
            EntityState f = null, p = null;
            bool Giusto(EntityState e, float x, float z) => e != null && Dist(e.X, e.Z, x, z) < 1f;
            for (int tentativo = 1; tentativo <= 2; tentativo++)
            {
                s.Admin($"tp {nx.ToString(Inv)} {nz.ToString(Inv)}");
                if (!s.Attendi(() => Dist(s.X, s.Z, nx, nz) < 2f, 8))
                    Console.WriteLine($"  (nodi, tentativo {tentativo}: la sonda e' a ({s.X:F1}, {s.Z:F1}), non a ({nx}, {nz}))");
                if (!Giusto(f, nx, nz + 1f)) s.Admin($"build IronNode {nx.ToString(Inv)} {(nz + 1f).ToString(Inv)}");
                if (!Giusto(p, nx + 1f, nz)) s.Admin($"build StoneNode {(nx + 1f).ToString(Inv)} {nz.ToString(Inv)}");
                s.Attendi(() => Giusto(f = s.PiuVicina(EntityType.IronNode, nx, nz + 1f), nx, nz + 1f) &&
                                Giusto(p = s.PiuVicina(EntityType.StoneNode, nx + 1f, nz), nx + 1f, nz), 12);
                if (Giusto(f, nx, nz + 1f) && Giusto(p, nx + 1f, nz)) break;
                int viste; lock (s.Mondo) viste = s.Mondo.Count;
                Console.WriteLine($"  (nodi, tentativo {tentativo}: ferro {(Giusto(f, nx, nz + 1f) ? "visto" : "non visto")}, " +
                                  $"pietra {(Giusto(p, nx + 1f, nz) ? "vista" : "non vista")}; " +
                                  $"sonda a ({s.X:F1}, {s.Z:F1}), {viste} entita' in vista)");
            }
            if (Giusto(f, nx, nz + 1f)) piantati.Add(f.EntityId); else f = null;
            if (Giusto(p, nx + 1f, nz)) piantati.Add(p.EntityId); else p = null;
            return (f, p);
        }

        void Ripulisci()
        {
            s.Admin("setvitality 1");
            foreach (var id in piantati) s.Admin($"remove {id}");
            s.Admin("clearinv");
            s.Attendi(() => false, 1);
        }

        // Un colpo: quanto e' entrato nello zaino. Mezzo secondo dopo, per il
        // tempo di ricarica della raccolta.
        int Colpo(EntityState nodo, ItemType cosa)
        {
            int prima = s.Quanti(cosa);
            s.Raccogli(nodo.EntityId);
            s.Attendi(() => s.Quanti(cosa) > prima, 4);
            s.Attendi(() => false, 0.7);
            return s.Quanti(cosa) - prima;
        }

        // Una trappola da pesce piantata due metri a ovest della sonda, fatta
        // rendere una volta col comando "produci": quanti pesci ci sono dentro.
        // Decisione di Tommaso (A1a3b2): al centro anche le strutture rendono
        // il doppio, fuori no.
        int Trappola(float nx, float nz)
        {
            float tx = nx - 2f;
            EntityState t = null;
            // Due tentativi: una volta su cinque, su main, la trappola fuori
            // dall'isola non e' mai comparsa alla sonda pur essendo stata
            // piantata (backlog P0). Causa non trovata: si riprova e, se manca
            // ancora, si scrive dove stava la sonda.
            for (int tentativo = 1; tentativo <= 2 && t == null; tentativo++)
            {
                s.Admin($"tp {nx.ToString(Inv)} {nz.ToString(Inv)}");
                if (!s.Attendi(() => Dist(s.X, s.Z, nx, nz) < 2f, 8))
                    Console.WriteLine($"  (trappola, tentativo {tentativo}: la sonda e' a ({s.X:F1}, {s.Z:F1}), non a ({nx}, {nz}))");
                s.Admin($"build FishTrap {tx.ToString(Inv)} {nz.ToString(Inv)}");
                if (!s.Attendi(() => (t = s.PiuVicina(EntityType.FishTrap, tx, nz)) != null &&
                                     Dist(t.X, t.Z, tx, nz) < 1f, 12))
                {
                    int viste; lock (s.Mondo) viste = s.Mondo.Count;
                    Console.WriteLine($"  (trappola, tentativo {tentativo}: non vista; sonda a ({s.X:F1}, {s.Z:F1}), {viste} entita' in vista)");
                    t = null;
                }
            }
            if (t == null) return -1;
            piantati.Add(t.EntityId);
            s.Admin("produci");
            s.Attendi(() => { var x = s.PiuVicina(EntityType.FishTrap, tx, nz); return x != null && x.Extra1 > 0; }, 6);
            s.Attendi(() => false, 1);
            var dopo = s.PiuVicina(EntityType.FishTrap, tx, nz);
            return dopo != null ? (int)dopo.Extra1 : -1;
        }

        // Fuori: in mare aperto a sud dell'isola centrale, lontano dagli altri
        // scenari. L'era rigogliosa qui non cambia niente.
        int pesciFuori = Trappola(-90f, -340f);
        int pesciCentro = Trappola(60f, -60f);
        Console.WriteLine($"  trappola da pesce: {pesciFuori} pesci fuori dall'isola centrale, {pesciCentro} sull'isola centrale");
        if (pesciFuori != 1)  { Console.WriteLine("  FALLITA: fuori dall'isola centrale la trappola non rende uno"); ok = false; }
        if (pesciCentro != 2) { Console.WriteLine("  FALLITA: sull'isola centrale la trappola non rende il doppio"); ok = false; }

        var (ferroFuori, pietraFuori) = Pianta(-90f, -340f);
        if (ferroFuori == null || pietraFuori == null)
        { Console.WriteLine("  FALLITA: i nodi fuori dall'isola centrale non sono comparsi"); Ripulisci(); return false; }
        int ferroF = Colpo(ferroFuori, ItemType.Iron);
        int pietraF = Colpo(pietraFuori, ItemType.Stone);
        Console.WriteLine($"  fuori dall'isola centrale: un colpo da' {ferroF} ferro e {pietraF} pietra");
        if (ferroF != 1 || pietraF != 1)
        { Console.WriteLine("  FALLITA: fuori dall'isola centrale l'era rigogliosa ha cambiato i drop"); ok = false; }

        // Dentro: sull'isola centrale (chunk 17, 14), lontano dalla griglia dei
        // cristalli. Qui raddoppia tutto, la pietra come il ferro.
        var (ferro, pietra) = Pianta(60f, -60f);
        if (ferro == null || pietra == null)
        { Console.WriteLine("  FALLITA: i nodi sull'isola centrale non sono comparsi"); Ripulisci(); return false; }
        int ferroEra = Colpo(ferro, ItemType.Iron);
        int pietraEra = Colpo(pietra, ItemType.Stone);
        Console.WriteLine($"  sull'isola centrale: un colpo da' {ferroEra} ferro e {pietraEra} pietra");
        if (ferroEra != 2)  { Console.WriteLine("  FALLITA: sull'isola centrale il ferro non raddoppia"); ok = false; }
        if (pietraEra != 2) { Console.WriteLine("  FALLITA: sull'isola centrale la pietra non raddoppia"); ok = false; }

        // Sette giorni: dal 125% al 112,5%, l'era c'e' ancora.
        s.Admin("consumaera 7");
        s.Attendi(() => false, 3);
        bool finitaPresto = s.HaEvento(WorldEventKind.BloomEnds);
        int ferroMeta = Colpo(ferro, ItemType.Iron);
        Console.WriteLine($"  dopo 7 giorni: era finita={finitaPresto}, un colpo da' {ferroMeta} ferro");
        if (finitaPresto)  { Console.WriteLine("  FALLITA: l'era e' finita a meta' delle due settimane"); ok = false; }
        if (ferroMeta != 2) { Console.WriteLine("  FALLITA: a meta' era il ferro non raddoppia piu'"); ok = false; }

        // Altri sette: l'eccedenza e' finita, e l'era con lei, senza nessun comando.
        s.Admin("consumaera 7");
        bool finita = s.Attendi(() => s.HaEvento(WorldEventKind.BloomEnds), 6);
        int ferroDopo = Colpo(ferro, ItemType.Iron);
        Console.WriteLine($"  dopo 14 giorni: era finita={finita}, un colpo da' {ferroDopo} ferro");
        if (!finita)        { Console.WriteLine("  FALLITA: dopo 14 giorni l'era rigogliosa non e' finita"); ok = false; }
        if (ferroDopo != 1) { Console.WriteLine("  FALLITA: finita l'era il ferro non torna a uno"); ok = false; }

        // Finita l'era, le vene in piu' ancora piene restano; quella che si
        // scava se ne va e non ricresce (A9a).
        var trovata = s.ChiediAdmin("vene trova 2 era", "vena: ");
        if (!LeggiVena(trovata, out ulong idEra, out float ex, out float ez))
        { Console.WriteLine("  FALLITA: finita l'era non resta nessuna vena in piu' piena"); ok = false; }
        else
        {
            s.Admin($"tp {ex.ToString(Inv)} {ez.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, ex, ez) < 1f, 8);
            s.Raccogli(idEra);
            s.Attendi(() => false, 2.5);
            var stato = s.ChiediAdmin($"vene stato {idEra}", "stato vena: ");
            Console.WriteLine($"  vena dell'era scavata a era finita: {stato}");
            if (stato != "assente")
            { Console.WriteLine("  FALLITA: la vena in piu' scavata a era finita non se n'e' andata"); ok = false; }
        }
        s.Admin("vene togli-era");

        // Si rimette tutto com'era, anche se qualcosa sopra e' fallito.
        Ripulisci();

        if (ok) Console.WriteLine("  OK: l'era rigogliosa raddoppia cristalli, risorse e strutture sull'isola centrale, niente fuori, e finisce da sola dopo 14 giorni");
        return ok;
    }

    // ---- 16. registro di gioco -------------------------------------------------
    //
    // Deciso da Tommaso (backlog A1a2b): ogni giocatore ha lo storico degli stati
    // del mondo che ha vissuto, salvato sul server. Al primo ingresso lo stato
    // attuale; se il mondo cambia mentre e' via, al rientro UNA voce con lo stato
    // di adesso; le voci restano finche' non le cancella lui.
    //
    // Il giocatore del registro e' sonda0004, che nessun'altra prova usa: il
    // mondo di prova si azzera a ogni giro, quindi per il server e' sempre nuovo.
    // Il riavvio del server lo prova la persistenza, con sonda0003.

    public static bool RegistroDiGioco(string tokenAdmin, string tokenNuovo, string host, int port)
    {
        Console.WriteLine("--- registro di gioco: lo stato all'ingresso, i cambi, le cancellazioni");

        bool ok = true;
        string primo;
        using (var n = new Sonda(tokenNuovo, host, port))
        {
            if (!n.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda nuova non e' entrata"); return false; }
            n.Attendi(() => n.RegistriRicevuti > 0 && n.Eventi.Count > 0, 6);
            primo = n.RegistroInRiga();
            Console.WriteLine($"  primo ingresso: registro [{primo}], notifiche {n.Eventi.Count}");
            if (n.RegistriRicevuti == 0) { Console.WriteLine("  FALLITA: il registro non e' arrivato"); ok = false; }
            if (!(n.Eventi.Count == 1 && n.Eventi[0].Kind == WorldEventKind.NowCalm && n.Registro.Count == 1))
            { Console.WriteLine("  FALLITA: al primo ingresso doveva arrivare una notifica sola, con lo stato attuale"); ok = false; }
        }
        Thread.Sleep(2500);   // il registro si mette da parte all'uscita

        // Il mondo cambia mentre e' via: due volte. Al rientro deve sapere solo
        // com'e' adesso.
        using var s = new Sonda(tokenAdmin, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda amministratrice non e' entrata"); return false; }
        s.Admin("setvitality 0.02");
        bool carestia = s.Attendi(() => s.UltimaPartita != null && s.UltimaPartita.InFamine, 6);

        string secondo;
        uint daCancellare = 0;
        using (var n = new Sonda(tokenNuovo, host, port))
        {
            if (!n.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda nuova non e' rientrata"); s.Admin("setvitality 1"); return false; }
            n.Attendi(() => n.RegistriRicevuti > 0 && n.Eventi.Count > 0, 6);
            n.Attendi(() => false, 1.0);   // nient'altro deve arrivare
            Console.WriteLine($"  rientro in carestia (carestia={carestia}): registro [{n.RegistroInRiga()}], " +
                              $"notifiche [{string.Join(",", n.Eventi.Select(e => e.Kind))}]");
            if (!(n.Eventi.Count == 1 && n.Eventi[0].Kind == WorldEventKind.NowInFamine))
            { Console.WriteLine("  FALLITA: al rientro doveva arrivare una notifica sola, 'il mondo e' in carestia'"); ok = false; }
            if (!n.RegistroInRiga().StartsWith(primo))
            { Console.WriteLine("  FALLITA: il registro di prima non e' tornato"); ok = false; }

            // Un cambio mentre e' collegato: voce nuova, come notifica.
            s.Admin("setvitality 1");
            bool fine = n.Attendi(() => { s.Poll(); return n.HaEvento(WorldEventKind.FamineEnds); }, 6);
            Console.WriteLine($"  fine della carestia da collegato: notifica={fine}, registro [{n.RegistroInRiga()}]");
            if (!fine) { Console.WriteLine("  FALLITA: la fine della carestia non e' arrivata"); ok = false; }

            // Si cancella la voce della carestia.
            lock (n.Registro)
                daCancellare = n.Registro.FirstOrDefault(v => v.Kind == WorldEventKind.NowInFamine)?.EntryId ?? 0;
            int prima = n.RegistriRicevuti;
            n.CancellaVoce(daCancellare);
            n.Attendi(() => n.RegistriRicevuti > prima, 6);
            secondo = n.RegistroInRiga();
            Console.WriteLine($"  cancellata la voce {daCancellare}: registro [{secondo}]");
            if (daCancellare == 0 || secondo.Contains($"{daCancellare}:"))
            { Console.WriteLine("  FALLITA: la voce non e' stata cancellata"); ok = false; }
        }
        Thread.Sleep(2500);

        // Rientro senza cambi: lo stesso registro, senza la voce cancellata, e
        // nessuna notifica.
        using (var n = new Sonda(tokenNuovo, host, port))
        {
            if (!n.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda nuova non e' rientrata"); s.Admin("setvitality 1"); return false; }
            n.Attendi(() => n.RegistriRicevuti > 0, 6);
            n.Attendi(() => false, 1.0);
            string terzo = n.RegistroInRiga();
            Console.WriteLine($"  rientro senza cambi: registro [{terzo}], notifiche {n.Eventi.Count}");
            if (terzo != secondo) { Console.WriteLine("  FALLITA: il registro non e' tornato uguale (la voce cancellata e' tornata?)"); ok = false; }
            if (n.Eventi.Count != 0) { Console.WriteLine("  FALLITA: senza cambi non doveva arrivare nessuna notifica"); ok = false; }
        }

        if (ok) Console.WriteLine("  OK: stato al primo ingresso, una voce sola al rientro, cambi notificati, cancellazioni ricordate");
        return ok;
    }

    // ---- 17. persistenza del giocatore ----------------------------------------
    //
    // Qui i difetti si sono gia' visti in partita, piu' volte: si costruiva e la
    // costruzione restava, ma l'inventario spariva. E' anche il caso peggiore da
    // verificare a mano, perche' richiede di uscire, rientrare e ricordarsi cosa
    // si aveva — cioe' proprio quello che una macchina fa senza sbagliare.

    public static readonly string Lasciato =
        Path.Combine(Path.GetTempPath(), "precursori-lasciato.txt");

    /// <summary>
    /// Prepara: si da' della roba, si sposta, e annota cosa aveva addosso quando
    /// se n'e' andato.
    ///
    /// Annota invece di confrontare con numeri scritti qui: cosa ci sia nello
    /// zaino dipende anche da quello che il personaggio aveva gia', e una prova
    /// che si aspetta "sette legni" fallisce o passa a seconda di cosa e'
    /// successo prima. La domanda vera non e' "ha sette legni" ma "ha ancora
    /// quello che aveva", e quella si risponde solo ricordando.
    /// </summary>
    // ---- l'orda supera il riavvio ------------------------------------------------
    //
    // Tommaso (A1a3c2b): l'orda resta finche' non muore tutta, anche dopo un
    // riavvio, e un Precursore non deve sparire dal mondo con lei. Prima di
    // spegnere si sprigiona un'orda d'ufficio (50 piccoli e un mini boss Epico, tutti Echi);
    // dopo, deve esserci ancora, sparsa, col suo mini boss. La sonda sta lontana
    // dall'isola centrale: l'orda non deve poterla raggiungere.

    public static bool OrdaPrepara(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda dell'orda non e' entrata in gioco"); return false; }
        var stato = s.StatoSantuario("orda 1 1 0");
        Console.WriteLine($"  orda prima del riavvio: {Sonda.Descrivi(stato)}");
        if (stato.GetValueOrDefault("orda") != "50" || stato.GetValueOrDefault("capi") != "1"
            || stato.GetValueOrDefault("eco") != "25" || stato.GetValueOrDefault("vaganti") != "25"
            || stato.GetValueOrDefault("divoratori") != "1")
        { Console.WriteLine("  FALLITA: l'orda d'ufficio non e' nata"); return false; }

        // Gli Echi di un Precursore, lontano da tutti: non si dissolvono mai,
        // quindi dopo il riavvio devono esserci ancora, Araldo e cristallo
        // compresi.
        s.StatoEchi("uccidi");
        var echi = s.StatoEchi("evoca Precursor -400 400");
        Console.WriteLine($"  echi prima del riavvio: {Sonda.Descrivi(echi)}");
        if (Sonda.Numero(echi, "eco") != 6 || Sonda.Numero(echi, "vaganti") != 2
            || Sonda.Numero(echi, "araldi") != 1 || Sonda.Numero(echi, "con cristallo") != 1)
        { Console.WriteLine("  FALLITA: gli Echi d'ufficio non sono nati"); return false; }
        return true;
    }

    public static bool OrdaVerifica(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda dell'orda non e' entrata in gioco"); return false; }
        s.Attendi(() => false, 1.5);   // il tick ricrea l'orda una volta al secondo
        var stato = s.StatoSantuario();
        Console.WriteLine($"  orda dopo il riavvio: {Sonda.Descrivi(stato)}");
        // Echi dal A1a4a2: 25 Eco, 25 Vaganti e il Divoratore dell'Epico.
        bool ok = stato.GetValueOrDefault("orda") == "50" && stato.GetValueOrDefault("capi") == "1"
                  && stato.GetValueOrDefault("eco") == "25" && stato.GetValueOrDefault("vaganti") == "25"
                  && stato.GetValueOrDefault("divoratori") == "1"
                  && stato.GetValueOrDefault("sparsa") == "1" && stato.GetValueOrDefault("in attesa") == "1"
                  && stato.GetValueOrDefault("stato") == "Resting";
        if (!ok) Console.WriteLine("  FALLITA: l'orda non e' sopravvissuta al riavvio com'era");
        // Si toglie comunque: il mondo di prova riparte pulito al prossimo giro,
        // ma chi lo guarda dopo non deve trovarci 50 Echi.
        stato = s.StatoSantuario("orda uccidi");
        if (stato.GetValueOrDefault("in attesa") != "0")
        { Console.WriteLine($"  FALLITA: uccisa l'orda, resta {Sonda.Descrivi(stato)}"); ok = false; }

        var echi = s.StatoEchi();
        Console.WriteLine($"  echi dopo il riavvio: {Sonda.Descrivi(echi)}");
        if (Sonda.Numero(echi, "eco") != 6 || Sonda.Numero(echi, "vaganti") != 2
            || Sonda.Numero(echi, "araldi") != 1 || Sonda.Numero(echi, "con cristallo") != 1)
        { Console.WriteLine("  FALLITA: gli Echi non sono sopravvissuti al riavvio com'erano"); ok = false; }
        int altiPrima = Sonda.Numero(echi, "cristalli alti a terra");
        echi = s.StatoEchi("uccidi");
        if (Sonda.Numero(echi, "cristalli alti a terra") != altiPrima + 1)
        { Console.WriteLine($"  FALLITA: ucciso l'Araldo, il Precursore non e' caduto: {Sonda.Descrivi(echi)}"); ok = false; }
        return ok;
    }

    // ---- il Dono e i cristalli a terra superano il riavvio (P9) ------------------
    //
    // Un Dono di Torak lasciato a terra spariva al riavvio ma nel registro
    // restava di qualcuno: nessuno poteva piu averlo. Prima di spegnere A butta
    // un Dono, B lo raccoglie (un passaggio di mano) e lo ributta; A lascia due
    // mucchi di cristalli. Dopo, devono esserci ancora, uno solo per ciascuno,
    // e raccogliendoli torna lo stesso esemplare.

    static readonly string LasciatoATerra =
        Path.Combine(Path.GetTempPath(), "precursori-a-terra.txt");

    static bool VaiA(Sonda s, float x, float z)
    {
        s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
        return s.Attendi(() => Dist(s.X, s.Z, x, z) < 1f, 8);
    }

    static void SvuotaTutto(Sonda s)
    {
        foreach (var slot in new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs })
        { s.Togli(slot); s.Attendi(() => s.Esito(113) != null, 3); }
        s.Admin("clearinv");
        s.Attendi(() => { lock (s.Zaino) return s.Istanze.Count == 0; }, 5);
    }

    /// "a terra 100123 -326.0 -330.0" -> (100123, -326, -330); id 0 se non e cosi'.
    static (ulong Id, float X, float Z) PostoLasciato(string risposta, string testa)
    {
        var p = risposta != null && risposta.StartsWith(testa) ? risposta[testa.Length..].Split(' ') : null;
        return p is { Length: 3 } && ulong.TryParse(p[0], out var id)
            ? (id, float.Parse(p[1], Inv), float.Parse(p[2], Inv)) : (0UL, 0f, 0f);
    }

    /// Le voci "a terra" e "doni" del conto dei Precursori.
    static string ContoATerra(Sonda s)
    {
        var r = s.ChiediAdmin("precursori", "precursori: ");
        return r == null ? "?" : string.Join(", ", r.Split(", ")
            .Where(v => v.StartsWith("a terra ") || v.StartsWith("doni ")));
    }

    public static bool ATerraPrepara(string tokenA, string tokenB, string host, int port)
    {
        File.Delete(LasciatoATerra);
        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde della roba a terra non sono entrate in gioco"); return false; }

        SvuotaTutto(a);
        SvuotaTutto(b);
        a.Admin("contacristalli azzera");
        VaiA(b, -330f, -300f);
        VaiA(a, -330f, -330f);

        var dato = a.ChiediAdmin("unico dai", "unico: ");
        if (dato == null || !uint.TryParse(dato.Split(' ')[0], out uint dono))
        { Console.WriteLine($"  FALLITA: nessun Dono libero ({dato ?? "nessuna risposta"})"); return false; }
        a.Attendi(() => { lock (a.Zaino) return a.Istanze.Count == 1; }, 5);
        ulong esemplare;
        byte grado;
        lock (a.Zaino)
        {
            esemplare = a.Istanze.Keys.FirstOrDefault();
            grado = a.GradiIstanze.GetValueOrDefault(esemplare);
        }

        var primo = PostoLasciato(a.ChiediAdmin("unico butta", "unico: "), "a terra ");
        VaiA(b, primo.X, primo.Z);
        if (primo.Id == 0 || !b.Attendi(() => { lock (b.Zaino) return b.Istanze.ContainsKey(esemplare); }, 6))
        { Console.WriteLine("  FALLITA: B non ha raccolto il Dono buttato da A"); return false; }
        var posto = PostoLasciato(b.ChiediAdmin("unico butta", "unico: "), "a terra ");

        VaiA(a, -300f, -330f);
        var precursori = PostoLasciato(a.ChiediAdmin("contacristalli lascia Precursor 2", "cristalli lasciati: "), "");
        VaiA(a, -270f, -330f);
        var rari = PostoLasciato(a.ChiediAdmin("contacristalli lascia Rare 3", "cristalli lasciati: "), "");
        VaiA(a, -330f, -270f);

        string stato = a.ChiediAdmin($"unico stato {dono}", "unico: ");
        string conto = ContoATerra(a);
        int mucchi = a.ContaCristalli();
        if (posto.Id == 0 || precursori.Id == 0 || rari.Id == 0 || mucchi != 2 || stato == null)
        { Console.WriteLine($"  FALLITA: roba a terra non preparata (Dono {posto.Id}, mucchi {mucchi}, stato {stato})"); return false; }

        File.WriteAllLines(LasciatoATerra, new[]
        {
            string.Join(" ", dono, esemplare, grado),
            string.Create(Inv, $"{posto.Id} {posto.X} {posto.Z}"),
            string.Create(Inv, $"{precursori.Id} {precursori.X} {precursori.Z}"),
            string.Create(Inv, $"{rari.Id} {rari.X} {rari.Z}"),
            stato,
            conto,
        });
        Console.WriteLine($"  a terra prima del riavvio: Dono {dono} (esemplare {esemplare}, {stato}), " +
                          $"2 Precursori e 3 Rari; conto: {conto}");
        return true;
    }

    public static bool ATerraVerifica(string token, string host, int port)
    {
        if (!File.Exists(LasciatoATerra))
        { Console.WriteLine("  FALLITA: non c'e' traccia della roba lasciata a terra"); return false; }
        var righe = File.ReadAllLines(LasciatoATerra);
        var testa = righe[0].Split(' ');
        uint dono = uint.Parse(testa[0]);
        ulong esemplare = ulong.Parse(testa[1]);
        byte grado = byte.Parse(testa[2]);
        var posto      = PostoLasciato(righe[1], "");
        var precursori = PostoLasciato(righe[2], "");
        var rari       = PostoLasciato(righe[3], "");
        string statoAtt = righe[4], contoAtt = righe[5];

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda della roba a terra non e' rientrata"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        string stato = s.ChiediAdmin($"unico stato {dono}", "unico: ");
        string conto = ContoATerra(s);
        int mucchi = s.ContaCristalli();
        Console.WriteLine($"  a terra dopo il riavvio: Dono {dono} {stato}; conto: {conto}; mucchi di cristalli {mucchi}");
        if (stato != statoAtt) Male($"il registro del Dono non e' tornato uguale (era '{statoAtt}')");
        if (conto != contoAtt) Male($"il conto dei Precursori e' cambiato col riavvio (era '{contoAtt}')");
        if (mucchi != 2) Male("attesi i due mucchi di cristalli, uno per ciascuno");

        // Ognuno al suo posto, con lo stesso id, e si vede com'era.
        void Guarda((ulong Id, float X, float Z) p, string cosa, int quanti, int sottotipo)
        {
            VaiA(s, p.X - 4f, p.Z);
            if (!s.Attendi(() => s.Visto(p.Id) != null, 6)) { Male($"{cosa}: a terra non c'e' piu"); return; }
            var v = s.Visto(p.Id);
            if (v.Type != EntityType.DroppedItem || Dist(v.X, v.Z, p.X, p.Z) > 0.5f
                || (int)v.Extra2 != quanti || (sottotipo >= 0 && (int)v.Extra3 != sottotipo))
                Male($"{cosa}: tornato diverso ({v.Type}, {v.Extra2} pezzi, sottotipo {v.Extra3}, in {v.X:F1} {v.Z:F1})");
        }
        int Cristalli(CrystalType t)
        { lock (s.Zaino) return s.Zaino.TryGetValue((ItemType.Crystal, (byte)t), out int n) ? n : 0; }

        // Il Dono si raccoglie: torna lo stesso esemplare, col suo grado, ed e
        // un passaggio di mano (l'aveva buttato B).
        Guarda(posto, "il Dono", 1, -1);
        VaiA(s, posto.X, posto.Z);
        if (!s.Attendi(() => { lock (s.Zaino) return s.Istanze.ContainsKey(esemplare); }, 6))
            Male($"raccogliendo il Dono non torna l'esemplare {esemplare}");
        else
        {
            byte g;
            lock (s.Zaino) g = s.GradiIstanze.GetValueOrDefault(esemplare);
            if (g != grado) Male($"il Dono e' tornato di grado {g} invece di {grado}");
        }
        string preso = s.ChiediAdmin($"unico stato {dono}", "unico: ");
        int passaggi = int.Parse(statoAtt.Split(' ')[^1]);
        Console.WriteLine($"  raccolto dopo il riavvio: {preso}");
        if (preso == null || int.Parse(preso.Split(' ')[^1]) != passaggi + 1)
            Male($"il conto dei passaggi di mano doveva salire da {passaggi} a {passaggi + 1}");

        foreach (var (p, t, n) in new[] { (precursori, CrystalType.Precursor, 2), (rari, CrystalType.Rare, 3) })
        {
            int prima = Cristalli(t);
            Guarda(p, $"i cristalli {t}", n, (int)t);
            VaiA(s, p.X, p.Z);
            s.Attendi(() => Cristalli(t) >= prima + n, 6);
            s.Attendi(() => false, 0.5);
            if (Cristalli(t) != prima + n) Male($"raccolti {Cristalli(t) - prima} cristalli {t} invece di {n}");
        }
        if (s.ContaCristalli() != 0) Male("raccolto tutto, a terra resta un mucchio di cristalli");

        // Dopo il caricamento i numeri nuovi non ripetono quelli ripresi.
        s.Admin("give Axe 1");
        s.Attendi(() => s.Istanze.Values.Any(i => i.Tipo == ItemType.Axe), 5);
        ulong ascia;
        lock (s.Zaino) ascia = s.Istanze.Where(i => i.Value.Tipo == ItemType.Axe).Select(i => i.Key).DefaultIfEmpty().Max();
        var nuovo = PostoLasciato(s.ChiediAdmin("contacristalli lascia Rare 1", "cristalli lasciati: "), "");
        if (ascia <= esemplare) Male($"un esemplare nuovo ha preso l'id {ascia}, non oltre quello del Dono ({esemplare})");
        if (nuovo.Id <= Math.Max(posto.Id, Math.Max(precursori.Id, rari.Id)))
            Male($"un oggetto nuovo a terra ha preso l'id {nuovo.Id}, gia' usato");

        s.Admin("contacristalli azzera");
        SvuotaTutto(s);
        if (ok) Console.WriteLine("  OK: il Dono e i cristalli a terra hanno superato il riavvio, senza doppioni");
        return ok;
    }

    // ---- gli identificativi degli oggetti non si riusano (P10) ------------------
    //
    // Dopo un riavvio il contatore guardava solo bauli e roba a terra: un
    // oggetto creato prima che il padrone di uno zaino rientrasse poteva
    // prenderne l'identificativo. Prima di spegnere X tiene un'ascia nello zaino
    // e un elmo indosso; poi Y crea un'ascia e la distrugge, cosi' l'ultimo
    // numero dato non e' piu' da nessuna parte. Dopo il riavvio Y entra prima di
    // X e crea un'ascia: deve avere un numero mai visto.

    static readonly string IdLasciati =
        Path.Combine(Path.GetTempPath(), "precursori-id-oggetti.txt");

    static ulong NuovaAscia(Sonda s)
    {
        s.Admin("give Axe 1");
        s.Attendi(() => { lock (s.Zaino) return s.Istanze.Values.Any(i => i.Tipo == ItemType.Axe); }, 5);
        lock (s.Zaino) return s.Istanze.Where(i => i.Value.Tipo == ItemType.Axe)
                                       .Select(i => i.Key).DefaultIfEmpty().Max();
    }

    public static bool IdOggettiPrepara(string tokenX, string tokenY, string host, int port)
    {
        File.Delete(IdLasciati);
        using var x = new Sonda(tokenX, host, port);
        using var y = new Sonda(tokenY, host, port);
        if (!x.AttendiPronta() || !y.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde degli identificativi non sono entrate in gioco"); return false; }

        // Nel giro intero le due sonde rientrano sull'isola centrale, dove
        // l'orda di prima le butta a terra: via di li', e in piedi.
        foreach (var (s, px) in new[] { (x, 300f), (y, 310f) })
        {
            VaiA(s, px, 300f);
            s.Admin("aterra rialza");
        }
        SvuotaTutto(x);
        SvuotaTutto(y);
        ulong ascia = NuovaAscia(x);
        var dato = x.ChiediAdmin("dai IronHelm raro", "dai: ");
        ulong elmo = dato != null && ulong.TryParse(dato.Split("id=").Last(), out var n) ? n : 0;
        x.Attendi(() => { lock (x.Zaino) return x.Istanze.ContainsKey(elmo); }, 5);
        x.Indossa(elmo);
        bool indossato = x.Attendi(() => x.Indossati != null && x.Indossati.Worn.Any(w => w.InstanceId == elmo), 5);
        ulong distrutta = NuovaAscia(y);
        SvuotaTutto(y);

        if (ascia == 0 || elmo <= ascia || !indossato || distrutta <= elmo)
        { Console.WriteLine($"  FALLITA in preparazione: ascia {ascia}, elmo {elmo} (indosso {indossato}), distrutta {distrutta}"); return false; }

        File.WriteAllText(IdLasciati, string.Join(" ", ascia, elmo, distrutta));
        Console.WriteLine($"  identificativi prima del riavvio: ascia {ascia}, elmo indosso {elmo}, ultima distrutta {distrutta}");
        return true;
    }

    public static bool IdOggettiVerifica(string tokenX, string tokenY, string host, int port)
    {
        if (!File.Exists(IdLasciati))
        { Console.WriteLine("  FALLITA: non c'e' traccia degli identificativi lasciati"); return false; }
        var id = File.ReadAllText(IdLasciati).Split(' ').Select(ulong.Parse).ToArray();
        ulong ascia = id[0], elmo = id[1], distrutta = id[2];

        // Y per primo: X non deve essere ancora rientrato.
        using var y = new Sonda(tokenY, host, port);
        if (!y.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda degli identificativi non e' rientrata"); return false; }
        ulong nuova = NuovaAscia(y);

        using var x = new Sonda(tokenX, host, port);
        if (!x.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda degli identificativi non e' rientrata"); return false; }
        x.Attendi(() => { lock (x.Zaino) return x.Istanze.ContainsKey(ascia); }, 6);
        x.Attendi(() => x.IndossatiRicevuti > 0, 6);
        bool haAscia, haElmo;
        lock (x.Zaino) haAscia = x.Istanze.ContainsKey(ascia);
        haElmo = x.Indossati != null && x.Indossati.Worn.Any(w => w.InstanceId == elmo);
        Console.WriteLine($"  identificativi dopo il riavvio: ascia nuova {nuova} (gia' dati fino a {distrutta}); " +
                          $"X ritrova ascia {ascia}={haAscia}, elmo {elmo}={haElmo}");

        bool ok = true;
        if (!haAscia || !haElmo)
        { Console.WriteLine("  FALLITA: X non ritrova i suoi esemplari"); ok = false; }
        if (nuova <= distrutta)
        { Console.WriteLine($"  FALLITA: l'ascia nuova ha preso l'id {nuova}, gia' usato prima del riavvio"); ok = false; }

        SvuotaTutto(x);
        SvuotaTutto(y);
        if (ok) Console.WriteLine("  OK: dopo il riavvio gli identificativi non si ripetono");
        return ok;
    }

    public static bool PersistenzaPrepara(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float PX = 250f, PZ = -250f;

        // Si parte da zero. Senza, ogni giro eredita lo zaino del precedente e
        // le quantita' si accumulano: la prova diventava "passa o fallisce a
        // seconda di quante volte l'hai lanciata", che e' il difetto che avevamo
        // gia' tolto dal mondo e ci era rientrato dall'inventario.
        // L'armatura indossata non sta nello zaino (A14e1): prima si toglie,
        // cosi' clearinv porta via anche quella del giro di prima.
        foreach (var slot in new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs })
        { s.Togli(slot); s.Attendi(() => s.Esito(113) != null, 3); }
        s.Admin("clearinv");
        if (!s.Attendi(() => s.Quanti(ItemType.Wood) == 0 &&
                             s.Quanti(ItemType.Stone) == 0 &&
                             !s.Istanze.Values.Any(i => i.Tipo == ItemType.Axe), 10))
        {
            Console.WriteLine("  FALLITA: non sono riuscito a svuotare lo zaino");
            return false;
        }

        s.Admin("setfaction 2");
        s.Admin("give Wood 7");
        s.Admin("give Stone 5");
        s.Admin("give Axe 1");
        s.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");

        // Quantita' esatte: partendo da zero non c'e' ambiguita', e attendere
        // l'uguaglianza invece di un minimo esclude la corsa fra il momento in
        // cui si guarda e quello in cui arriva l'ultimo pezzo.
        bool pronto = s.Attendi(() =>
            s.Quanti(ItemType.Wood) == 7 &&
            s.Quanti(ItemType.Stone) == 5 &&
            s.Istanze.Values.Count(i => i.Tipo == ItemType.Axe) == 1 &&
            Dist(s.X, s.Z, PX, PZ) < 2f, 15);

        if (!pronto)
        {
            Console.WriteLine($"  FALLITA in preparazione: legno={s.Quanti(ItemType.Wood)} " +
                              $"pietra={s.Quanti(ItemType.Stone)} asce={s.Istanze.Values.Count(i => i.Tipo == ItemType.Axe)} " +
                              $"posizione=({s.X:F1},{s.Z:F1})");
            return false;
        }

        var asce = s.Istanze.Where(i => i.Value.Tipo == ItemType.Axe)
                            .OrderBy(i => i.Key).ToArray();
        var righe = new[]
        {
            s.Quanti(ItemType.Wood).ToString(Inv),
            s.Quanti(ItemType.Stone).ToString(Inv),
            string.Join(",", asce.Select(a => $"{a.Key}:{a.Value.Usura}")),
            s.X.ToString(Inv), s.Z.ToString(Inv),
        };
        // Il registro di gioco: una carestia d'ufficio, avanti e indietro, per
        // avere voci da ricordare, e se ne cancella una. Al rientro deve tornare
        // tutto tranne quella, e nessuna notifica: il mondo e' com'era.
        s.Admin("setvitality 0.02");
        s.Attendi(() => s.HaEvento(WorldEventKind.FamineBegins), 6);
        s.Admin("setvitality 1");
        s.Attendi(() => s.HaEvento(WorldEventKind.FamineEnds), 6);
        uint via;
        lock (s.Registro)
            via = s.Registro.LastOrDefault(v => v.Kind == WorldEventKind.FamineBegins)?.EntryId ?? 0;
        int ricevuti = s.RegistriRicevuti;
        s.CancellaVoce(via);
        s.Attendi(() => s.RegistriRicevuti > ricevuti, 6);

        // L'era rigogliosa a meta': 125% e sette giorni consumati, cioe' 112,5%.
        // Dopo il riavvio deve esserci ancora, ne' ripartita da capo ne' persa:
        // la verifica lo controlla facendola finire.
        s.Admin("setvitality 1.25");
        if (!s.Attendi(() => s.HaEvento(WorldEventKind.BloomBegins), 6))
        {
            Console.WriteLine("  FALLITA in preparazione: l'era rigogliosa non e' cominciata");
            return false;
        }
        s.Admin("consumaera 7");
        s.Attendi(() => false, 1.5);
        string registro = s.RegistroInRiga();
        if (via == 0 || registro.Contains($"{via}:"))
        {
            Console.WriteLine($"  FALLITA in preparazione: registro [{registro}], voce da cancellare {via}");
            return false;
        }

        // Il rischio dei rituali accumulato non deve sparire con un riavvio.
        int rituali = s.RitualiFatti(7);
        if (rituali != 7)
        {
            Console.WriteLine($"  FALLITA in preparazione: il contatore dei rituali non si fissa (risposta {rituali})");
            return false;
        }

        // Le abilita (A14b): lo stato d'esempio, con una ricarica di 30 secondi
        // (il Grido di battaglia) che deve esserci ancora al rientro.
        var abilita = s.AbilitaInRiga("esempio");
        if (abilita == null || !abilita.StartsWith("scartate=7 ")
            || SenzaRicariche(abilita["scartate=7 ".Length..]) != AbilitaEsempioPulita)
        {
            Console.WriteLine($"  FALLITA in preparazione: lo stato delle abilita non si carica ({abilita ?? "nessuna risposta"})");
            return false;
        }

        // L'armatura indossata (A14e1): un elmo di ferro Raro e una corazza
        // d'osso Epica, che al rientro devono essere ancora indosso, gli
        // stessi esemplari col loro grado, e non nello zaino.
        foreach (var riga in new[] { "dai IronHelm raro", "dai BoneCuirass epico" })
        {
            var r = s.ChiediAdmin(riga, "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            s.Attendi(() => { lock (s.Zaino) return s.Istanze.ContainsKey(id); }, 5);
            s.Indossa(id);
            CommandResultMsg e = null;
            if (id == 0 || !s.Attendi(() => (e = s.Esito(113)) != null, 5) || !e.Success)
            {
                Console.WriteLine($"  FALLITA in preparazione: '{riga}' e poi indossarlo non e' riuscito ({r ?? "nessuna risposta"})");
                return false;
            }
        }
        s.Attendi(() => s.Indossati != null && s.Indossati.Worn.Count(w => w.Type != ItemType.None) == 2, 5);
        string indossati = IndossatiInRiga(s);

        // Il corpo (G15c): donna, fissato col comando admin perche' questa
        // sonda puo' avere gia' scelto in un passaggio di prima.
        var corpo = s.ChiediAdmin("corpo donna", "corpo: ");
        if (corpo != "Female" || !s.Attendi(() => CorpoVisto(s, s.Id) == "donna", 5))
        {
            Console.WriteLine($"  FALLITA in preparazione: il corpo non si fissa ({corpo ?? "nessuna risposta"}, si vede [{CorpoVisto(s, s.Id)}])");
            return false;
        }

        File.WriteAllLines(Lasciato, righe.Append(registro).Append(rituali.ToString(Inv))
                                          .Append(AbilitaEsempioPulita).Append(indossati));

        Console.WriteLine($"  lasciato: legno {righe[0]}, pietra {righe[1]}, " +
                          $"asce [{righe[2]}], in ({s.X:F0}, {s.Z:F0}), registro [{registro}]");
        return true;
    }

    /// <summary>Verifica: rientra e confronta con quello che aveva lasciato.</summary>
    public static bool PersistenzaVerifica(string token, string host, int port, string quando)
    {
        if (!File.Exists(Lasciato))
        {
            Console.WriteLine("  FALLITA: non c'e' traccia di cosa avesse lasciato");
            return false;
        }
        var atteso = File.ReadAllLines(Lasciato);
        int legnoAtt  = int.Parse(atteso[0], Inv);
        int pietraAtt = int.Parse(atteso[1], Inv);
        string asceAtt = atteso[2];
        float xAtt = float.Parse(atteso[3], Inv), zAtt = float.Parse(atteso[4], Inv);
        string registroAtt = atteso.Length > 5 ? atteso[5] : "";
        int ritualiAtt = atteso.Length > 6 ? int.Parse(atteso[6], Inv) : -1;
        string abilitaAtt = atteso.Length > 7 ? atteso[7] : "";
        string indossatiAtt = atteso.Length > 8 ? atteso[8] : "";

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' rientrata in gioco"); return false; }

        // L'inventario completo arriva subito dopo l'handshake; si concede tempo
        // perche' arrivi tutto invece di guardare troppo presto.
        s.Attendi(() => s.Quanti(ItemType.Wood) >= legnoAtt && s.Istanze.Count > 0, 10);

        int legno = s.Quanti(ItemType.Wood), pietra = s.Quanti(ItemType.Stone);
        string asce = string.Join(",", s.Istanze.Where(i => i.Value.Tipo == ItemType.Axe)
                                                .OrderBy(i => i.Key)
                                                .Select(a => $"{a.Key}:{a.Value.Usura}"));
        float scarto = Dist(s.X, s.Z, xAtt, zAtt);

        Console.WriteLine($"  {quando}: legno {legno} (era {legnoAtt}), pietra {pietra} (era {pietraAtt}), " +
                          $"asce [{asce}] (erano [{asceAtt}]), a {scarto:F1} da dove aveva lasciato");

        bool ok = true;
        if (legno != legnoAtt)   { Console.WriteLine("  FALLITA: il legno non e' tornato uguale"); ok = false; }
        if (pietra != pietraAtt) { Console.WriteLine("  FALLITA: la pietra non e' tornata uguale"); ok = false; }
        // Sugli esemplari si confrontano gli identificativi e l'usura: non basta
        // che ci sia "un'ascia", deve essere LA STESSA ascia. E' la differenza
        // fra un inventario che si ricrea e uno che si ricorda.
        if (asce != asceAtt)     { Console.WriteLine("  FALLITA: non sono tornati gli stessi esemplari"); ok = false; }
        if (scarto > 5f)         { Console.WriteLine("  FALLITA: non e' rientrato dove aveva lasciato"); ok = false; }

        // Il registro arriva subito dopo l'handshake; un secondo in piu' per
        // essere sicuri che non arrivi anche una notifica che non deve esserci.
        s.Attendi(() => s.RegistriRicevuti > 0, 6);
        s.Attendi(() => false, 1.0);
        string registro = s.RegistroInRiga();
        Console.WriteLine($"  {quando}: registro [{registro}] (era [{registroAtt}]), notifiche {s.Eventi.Count}");
        if (registro != registroAtt)
        { Console.WriteLine("  FALLITA: il registro di gioco non e' tornato uguale"); ok = false; }
        if (s.Eventi.Count != 0)
        { Console.WriteLine("  FALLITA: il mondo non e' cambiato, eppure e' arrivata una notifica"); ok = false; }

        int rituali = s.RitualiFatti();
        Console.WriteLine($"  {quando}: rituali fatti {rituali} (erano {ritualiAtt})");
        if (rituali != ritualiAtt)
        { Console.WriteLine("  FALLITA: il contatore dei rituali non e' tornato uguale"); ok = false; }

        // Le abilita (A14b): arrivate all'ingresso col salvataggio, e uguali.
        // La ricarica del Grido di battaglia (30 s) deve esserci ancora: il
        // tempo a server spento non conta. Quella dell'Affondo (10 s) puo'
        // essere gia' finita.
        var abilita = s.AbilitaInRiga();
        var msg = s.Abilita;
        Console.WriteLine($"  {quando}: abilita [{abilita}], all'ingresso {msg?.Unlocked.Length ?? -1} sbloccate");
        if (SenzaRicariche(abilita) != abilitaAtt)
        { Console.WriteLine($"  FALLITA: lo stato delle abilita non e' tornato uguale (era [{abilitaAtt}])"); ok = false; }
        if (!Ricariche(abilita).Split(',').Contains("112"))
        { Console.WriteLine("  FALLITA: la ricarica del Grido di battaglia non ha superato l'uscita"); ok = false; }
        if (msg == null || msg.Unlocked.Length != 8)
        { Console.WriteLine("  FALLITA: all'ingresso non e' arrivato lo stato delle abilita salvato"); ok = false; }

        // L'armatura indossata (A14e1): stessi pezzi negli stessi slot, e
        // nessuno di loro anche nello zaino.
        s.Attendi(() => s.IndossatiRicevuti > 0, 6);
        string indossati = IndossatiInRiga(s);
        bool doppi;
        lock (s.Zaino) doppi = s.Indossati != null && s.Indossati.Worn.Any(w => w.InstanceId != 0 && s.Istanze.ContainsKey(w.InstanceId));
        Console.WriteLine($"  {quando}: indossati [{indossati}] (erano [{indossatiAtt}])");
        if (indossati != indossatiAtt)
        { Console.WriteLine("  FALLITA: l'armatura indossata non e' tornata uguale"); ok = false; }
        if (doppi)
        { Console.WriteLine("  FALLITA: un pezzo indossato e' anche nello zaino"); ok = false; }

        // Il corpo scelto (G15c): lasciato donna.
        s.Attendi(() => CorpoVisto(s, s.Id) == "donna", 5);
        Console.WriteLine($"  {quando}: corpo [{CorpoVisto(s, s.Id)}] (era [donna])");
        if (CorpoVisto(s, s.Id) != "donna")
        { Console.WriteLine("  FALLITA: il corpo scelto non e' tornato uguale"); ok = false; }

        // Il Custode non si salva: rinasce addormentato al centro del
        // santuario (B3). Dopo un riavvio deve esserci lo stesso.
        var custode = StatoCustode(s);
        Console.WriteLine($"  {quando}: custode {Sonda.Descrivi(custode)}");
        if (custode.GetValueOrDefault("stato") != "dorme")
        { Console.WriteLine("  FALLITA: il Custode non c'e', o non dorme"); ok = false; }

        // L'era lasciata al 112,5%: 6,8 giorni la portano a un soffio sopra il
        // 100% e non basta a chiuderla; altri 0,3 si'. Se si fosse persa, o
        // fosse ripartita dal 125%, non finirebbe esattamente qui.
        s.Admin("consumaera 6.8");
        s.Attendi(() => false, 3);
        bool finitaPresto = s.HaEvento(WorldEventKind.BloomEnds);
        s.Admin("consumaera 0.3");
        bool finita = s.Attendi(() => s.HaEvento(WorldEventKind.BloomEnds), 6);
        Console.WriteLine($"  {quando}: era rigogliosa finita dopo 6,8 giorni={finitaPresto}, dopo 7,1={finita}");
        if (finitaPresto || !finita)
        { Console.WriteLine("  FALLITA: l'era rigogliosa non e' ripresa da dove era rimasta"); ok = false; }
        s.Admin("setvitality 1");
        s.Attendi(() => false, 1);
        return ok;
    }

    /// L'armatura indossata in una riga: per slot tipo, id, grado e usura, "-"
    /// se vuoto; "?" se il server non l'ha mandata.
    static string IndossatiInRiga(Sonda s) =>
        s.Indossati == null ? "?" : string.Join(",", s.Indossati.Worn.Select(w =>
            w.Type == ItemType.None ? "-" : $"{w.Type}:{w.InstanceId}:{w.Level}:{w.Durability}"));

    /// <summary>Esce e rientra sullo stesso server.</summary>
    public static bool PersistenzaAlRientro(string token, string host, int port)
    {
        Console.WriteLine("--- persistenza: uscire e rientrare non svuota lo zaino");
        if (!PersistenzaPrepara(token, host, port)) return false;

        // Il salvataggio avviene alla disconnessione: si lascia il tempo di
        // completarla prima di ripresentarsi.
        Thread.Sleep(2500);
        return PersistenzaVerifica(token, host, port, "al rientro");
    }

    // ---- le abilita dei Doni di Torak (A14n2) ---------------------------------
    //
    // Decisioni/abilita.md sezione 2: ogni arma Dono di Torak ha un'abilita
    // sua, che sta sull'oggetto e si usa solo col Dono in mano, senza slot.
    // Tempesta di lame: per 6 s ogni colpo prende tutti entro 4 m, immune.
    // Lancia del cielo: salto fino a 12 m, triplo danno entro 4 m e 2 s di
    // stordimento. Freccia del destino: carica 2 s, fino a 60 m, x5, insegue.
    // Corsa del vento: 8 s di velocita doppia, immune ai rallentamenti, chi
    // si attraversa prende il colpo del bastone e cade.
    public static bool AbilitaDeiDoni(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- abilita dei doni: solo col Dono in mano, le quattro abilita di grado massimo");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove della spada
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        uint seq = 140;
        CommandResultMsg Usa(Sonda s, AbilityId id, float yaw = 90f, ulong bersaglio = 0, float tx = 0f, float tz = 0f)
        {
            Pausa(0.15);
            uint n = ++seq;
            s.Comando(n, CommandType.UseAbility, P(new UseAbilityCommand
                { Ability = id, Yaw = yaw, TargetEntityId = bersaglio, TargetX = tx, TargetZ = tz }));
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(n)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        string Stato(uint dono) => a.ChiediAdmin($"unico stato {dono}", "unico: ") ?? "(nessuna risposta)";
        // A prende il Dono numero dono e lo impugna (arma nella posizione 0).
        bool Dono(uint dono, ItemType arma)
        {
            a.Admin("clearinv");
            Pausa(0.4);
            var r = a.ChiediAdmin($"unico dai {dono}", "unico: ");
            if (r == null || !r.StartsWith($"{dono} "))
            { Male($"'unico dai {dono}' non ha dato il Dono ({r ?? "nessuna risposta"})"); return false; }
            Console.WriteLine($"  unico dai {dono}: {r}");
            Aspetta(() => { lock (a.Zaino) return a.Istanze.Values.Any(i => i.Tipo == arma); }, 5);
            a.Dotazione(arma, ItemType.None, SideItemType.None);
            a.Posizione(0);
            Pausa(0.4);
            return true;
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 2");
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ); Tp(c, PX + 3f, PZ);
        Piena(a, b, c);

        // 1. Senza il Dono, con una spada di ferro Epica qualunque, la
        //    Tempesta di lame non parte.
        {
            var r = a.ChiediAdmin("dai IronSword epico", "dai: ");
            ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
            if (id == 0 || !Aspetta(() => { lock (a.Zaino) return a.Istanze.ContainsKey(id); }, 5))
                Male($"'dai IronSword epico' non ha dato la spada ({r ?? "nessuna risposta"})");
            a.Dotazione(ItemType.IronSword, ItemType.None, SideItemType.None);
            a.Posizione(0);
            Pausa(0.4);
            Atteso("Tempesta di lame con una spada Epica che non e' il Dono", Usa(a, AbilityId.SwordBladeTempest), ErrorCode.AbilityNotUsable);
        }

        // 2. La Lama dell'Ultima Alba: un colpo normale prende solo B (a 1,5 m);
        //    con la Tempesta prende anche C (a 3 m, fuori dalla portata della
        //    spada ma entro 4 m), 30 a testa; A e' immune; la seconda volta e'
        //    in ricarica.
        if (Dono(1, ItemType.IronSword))
        {
            float pb = Vita(b), pc = Vita(c);
            a.Colpisci(0.1);
            Aspetta(() => Vita(b) < pb, 1.5);
            Pausa(0.3);
            Controlla("colpo normale con la Lama, B perde", pb - Vita(b), 30f);
            Controlla("colpo normale con la Lama, C perde", pc - Vita(c), 0f);
            Piena(b, c);
            Pausa(0.5);   // il colpo normale ha la sua cadenza
            Atteso("Tempesta di lame con la Lama in mano", Usa(a, AbilityId.SwordBladeTempest), ErrorCode.None);
            string stA = Effetto(a, "stato");
            Console.WriteLine($"  Tempesta di lame, A: {stA}");
            if (!stA.Contains("immune")) Male("durante la Tempesta A deve essere immune");
            pb = Vita(b); pc = Vita(c);
            a.Colpisci(0.1);
            Aspetta(() => Vita(b) < pb && Vita(c) < pc, 1.5);
            Pausa(0.3);
            Controlla("Tempesta di lame, B perde", pb - Vita(b), 30f);
            Controlla("Tempesta di lame, C perde", pc - Vita(c), 30f);
            Atteso("Tempesta di lame di nuovo", Usa(a, AbilityId.SwordBladeTempest), ErrorCode.AbilityOnCooldown);
            Atteso("Lancia del cielo con la Lama in mano", Usa(a, AbilityId.SpearSkySpear), ErrorCode.AbilityNotUsable);
            Pulisci(a, b, c);
            a.Admin("ricarica");
        }

        // 3. La Lancia del Cielo Spezzato: salto verso B, a 10 m; all'atterraggio
        //    B perde 84 (il triplo dei 28 della lancia di ferro) ed e'
        //    stordito; C, a 30 m, niente.
        Tp(b, PX + 10f, PZ); Tp(c, PX + 30f, PZ);
        Piena(b, c);
        if (Dono(6, ItemType.IronSpear))
        {
            float pb = Vita(b), pc = Vita(c);
            Atteso("Lancia del cielo", Usa(a, AbilityId.SpearSkySpear, 90f, 0, PX + 10f, PZ), ErrorCode.None);
            string stB = Effetto(a, $"stato {b.Id}");
            Console.WriteLine($"  Lancia del cielo, B: {stB}");
            if (!stB.Contains("stordito")) Male("la Lancia del cielo deve stordire chi e' entro 4 m");
            var (ax, az) = Pos(Effetto(a, "stato"));
            Console.WriteLine($"  Lancia del cielo, A atterra a ({ax:F2}, {az:F2})");
            if (float.IsNaN(ax) || Dist(ax, az, PX + 10f, PZ) > 0.6f) Male($"A doveva atterrare in ({PX + 10f}, {PZ})");
            Aspetta(() => Vita(b) < pb, 1.5);
            Pausa(0.3);
            Controlla("Lancia del cielo, B perde", pb - Vita(b), 84f);
            Controlla("Lancia del cielo, C perde", pc - Vita(c), 0f);
            Pulisci(a, b, c);
            a.Admin("ricarica");
        }

        // 4. L'Arco del Destino: B a 30 m (oltre i 20 del tiro pieno). La
        //    freccia parte dopo 2 s: a 1 s B e' ancora intero. Intanto B si
        //    sposta di lato, e la freccia lo insegue. B prende il 25% del danno
        //    (prova), cosi' i 200 della freccia (40 x 5) diventano 50 e non
        //    muore.
        Tp(a, PX, PZ); Tp(b, PX + 30f, PZ); Tp(c, PX - 30f, PZ);
        Piena(b);
        if (Dono(4, ItemType.Bow))
        {
            a.Admin("give Arrow 3");
            Aspetta(() => { lock (a.Zaino) return a.Zaino.TryGetValue((ItemType.Arrow, (byte)0), out int f) && f >= 3; }, 5);
            Effetto(a, $"subito -75 10 {b.Id}");
            float pb = Vita(b);
            var t0 = DateTime.UtcNow;
            Atteso("Freccia del destino su B a 30 m", Usa(a, AbilityId.BowArrowOfFate, 90f, b.Id), ErrorCode.None);
            Tp(b, PX + 25f, PZ + 12f);
            Aspetta(() => (DateTime.UtcNow - t0).TotalSeconds >= 1.0, 2);
            float aUnSecondo = pb - Vita(b);
            Console.WriteLine($"  Freccia del destino: a {(DateTime.UtcNow - t0).TotalSeconds:F1} s B ha perso {aUnSecondo}");
            if (aUnSecondo != 0f) Male("la Freccia del destino deve partire solo dopo la carica di 2 s");
            Aspetta(() => Vita(b) < pb, 3);
            double arrivo = (DateTime.UtcNow - t0).TotalSeconds;
            Pausa(0.3);
            Console.WriteLine($"  Freccia del destino: arrivata dopo {arrivo:F1} s");
            if (arrivo < 1.7) Male($"la Freccia del destino e' arrivata troppo presto ({arrivo:F1} s)");
            Controlla("Freccia del destino, B (spostato) perde", pb - Vita(b), 50f);
            int frecce; lock (a.Zaino) frecce = a.Zaino.TryGetValue((ItemType.Arrow, (byte)0), out int f) ? f : 0;
            Controlla("frecce rimaste ad A", frecce, 2f);
            Pulisci(a, b, c);
            a.Admin("ricarica");
        }

        // 5. Il Bastone del Vento: A rallentata del 50%; con la Corsa +100% di
        //    velocita' e niente piu' rallentamento, e un rallentamento nuovo non
        //    attacca. B accanto ad A e' travolto subito (12, stordito);
        //    camminando A travolge anche C, e B non una seconda volta.
        Tp(a, PX, PZ); Tp(b, PX + 0.5f, PZ); Tp(c, PX + 4f, PZ);
        Piena(a, b, c);
        if (Dono(7, ItemType.Staff))
        {
            Effetto(a, "rallenta 50 10");
            float pb = Vita(b), pc = Vita(c);
            Atteso("Corsa del vento", Usa(a, AbilityId.StaffWindRun), ErrorCode.None);
            string stB = Effetto(a, $"stato {b.Id}");
            Console.WriteLine($"  Corsa del vento, B: {stB}");
            if (!stB.Contains("stordito")) Male("chi e' travolto dalla Corsa del vento deve cadere (stordito)");
            Effetto(a, "rallenta 50 10");
            string stA = Effetto(a, "stato");
            Console.WriteLine($"  Corsa del vento, A: {stA}");
            if (!stA.Contains("MoveSpeed +100%")) Male("la Corsa del vento deve dare +100% di velocita'");
            if (!stA.Contains("immune ai rallentamenti")) Male("durante la Corsa del vento A deve essere immune ai rallentamenti");
            if (stA.Contains("rallentato")) Male("durante la Corsa del vento A non deve essere rallentata");
            Aspetta(() => Vita(b) < pb, 1.5);
            // B fuori dalla strada, 3 m di lato; A cammina verso C (a 4 m) per
            // 1,5 s. Al primo giro, con mezzo secondo, A si era spostata di un
            // metro solo e C non era stata raggiunta.
            Tp(b, PX + 0.5f, PZ + 3f);
            var (x0, _) = Pos(Effetto(a, "stato"));
            a.Cammina(1f, 0f, 1.5);
            Aspetta(() => Vita(c) < pc, 1.5);
            var (x1, _) = Pos(Effetto(a, "stato"));
            Console.WriteLine($"  Corsa del vento: A cammina da x={x0:F2} a x={x1:F2} (C a x={PX + 4f})");
            Pausa(0.3);
            Controlla("Corsa del vento, B perde", pb - Vita(b), 12f);
            Controlla("Corsa del vento, C (attraversata) perde", pc - Vita(c), 12f);
            Pulisci(a, b, c);
        }

        // Pulizia: i Doni tornano liberi, e le prove dopo trovano gli zaini
        // vuoti e le abilita azzerate.
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        Pausa(0.6);
        foreach (uint d in new uint[] { 1, 4, 6, 7 })
            if (Stato(d) != "libero") Male($"dopo la pulizia il Dono {d} non e' libero: '{Stato(d)}'");
        if (ok) Console.WriteLine("  OK: le quattro abilita dei Doni di Torak partono solo col Dono in mano e fanno quello che dicono");
        return ok;
    }

    // ---- un solo Dono a testa (A14n3) -------------------------------------------
    //
    // Decisioni/abilita.md sezione 9: un giocatore porta un solo Dono di Torak,
    // e vale anche raccogliendo, prendendo da un baule e uccidendo. Chi ne ha
    // gia' uno non prende il secondo: da terra resta a terra, nel baule resta
    // nel baule, e uccidendo chi porta un Dono questo cade a terra dove cade il
    // morto (scelta dell'agente: non va al dado, resta del morto nel registro
    // finche' qualcuno non lo raccoglie). A porta la Lama (Dono 1), B l'Arco
    // (Dono 4). Il baule si costruisce a terra (70, -300), la morte si fa a
    // (-150, 250), il punto delle prove degli effetti.

    public static bool UnSoloDono(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- un solo dono: chi ne porta uno non prende il secondo, ne' da terra, ne' dal baule, ne' uccidendo");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        bool Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            bool arrivata = Aspetta(() => Dist(s.X, s.Z, x, z) < 0.6f, 8);
            s.Cammina(0f, 0f, 0.1);
            return arrivata;
        }
        string Stato(uint d) => a.ChiediAdmin($"unico stato {d}", "unico: ") ?? "(nessuna risposta)";
        static string Chi(string stato) => stato.StartsWith("di ") ? stato.Split(' ')[1] : "";
        ulong Arco(Sonda s) { lock (s.Zaino) return s.Istanze.FirstOrDefault(i => i.Value.Tipo == ItemType.Bow).Key; }
        bool Avvisato(Sonda s, int da) { lock (s.Chat) return s.Chat.Skip(da).Any(t => t.Contains("Porti gia un Dono")); }
        int Righe(Sonda s) { lock (s.Chat) return s.Chat.Count; }

        const float BX = 70f, BZ = -300f;      // a terra, per il baule
        const float PX = -150f, PZ = 250f;     // lontano da tutto, per la morte
        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
        if (!Tp(a, BX, BZ - 6f) || !Tp(b, BX - 6f, BZ - 6f)) { Male("teletrasporto non riuscito"); return false; }
        Pausa(0.6);
        if (Stato(1) != "libero" || Stato(4) != "libero")
        { Male($"Lama e Arco devono essere liberi all'inizio: '{Stato(1)}', '{Stato(4)}'"); return false; }

        var lama = a.ChiediAdmin("unico dai 1", "unico: ");
        var arco = b.ChiediAdmin("unico dai 4", "unico: ");
        if (lama == null || !lama.StartsWith("1 ") || arco == null || !arco.StartsWith("4 "))
        { Male($"Doni non dati: '{lama}', '{arco}'"); return false; }
        Aspetta(() => Arco(b) != 0, 5);
        string diA = Chi(Stato(1)), diB = Chi(Stato(4));
        Console.WriteLine($"  A ha la Lama (conto {diA}), B l'Arco (conto {diB})");
        if (diA == "" || diB == "" || diA == diB) { Male("nel registro i due Doni non sono di A e di B"); return false; }

        // 1. da terra: B butta l'Arco, A ci passa sopra e poi prova a
        //    raccoglierlo a mano. Resta a terra, ed e' ancora di B.
        var aTerra = b.ChiediAdmin("unico butta", "unico: ");
        var pezzi = aTerra?.Split(' ');
        if (pezzi == null || pezzi.Length < 5 || pezzi[0] != "a") { Male($"l'Arco non e' stato buttato ('{aTerra}')"); return false; }
        ulong entita = ulong.Parse(pezzi[2]);
        float ax = float.Parse(pezzi[3], Inv), az = float.Parse(pezzi[4], Inv);
        int chatA = Righe(a);
        Tp(a, ax, az);
        Pausa(1.0);
        a.Raccogli(entita);
        Pausa(0.8);
        string dopoTerra = Stato(4);
        bool avvisoTerra = Avvisato(a, chatA);
        Console.WriteLine($"  A sopra l'Arco a terra: registro '{dopoTerra}', nello zaino di A {(Arco(a) != 0 ? "c'e'" : "non c'e'")}, avviso {(avvisoTerra ? "si" : "no")}");
        if (Arco(a) != 0 || Chi(dopoTerra) != diB) Male("A porta gia' la Lama: l'Arco doveva restare a terra, di B");
        if (!avvisoTerra) Male("A doveva leggere in chat che porta gia' un Dono");

        // B, che non porta Doni, lo riprende: era rimasto davvero a terra.
        Tp(a, BX, BZ - 6f);
        Tp(b, ax, az);
        if (!Aspetta(() => Arco(b) != 0, 4)) { Male("B non ha ripreso l'Arco rimasto a terra"); return false; }

        // 2. dal baule: B mette l'Arco in un baule, A prova a prenderlo e il
        //    baule risponde di no. Poi B lo riprende.
        b.Admin($"build Chest {BX.ToString(Inv)} {BZ.ToString(Inv)}");   // come nella prova dei bauli, dalla fazione 2
        EntityState baule = null;
        if (!Aspetta(() => (baule = a.PiuVicina(EntityType.Chest, BX, BZ)) != null && Dist(baule.X, baule.Z, BX, BZ) < 2f, 8))
        { Male("il baule non e' stato costruito"); return false; }
        Tp(a, BX + 1.5f, BZ); Tp(b, BX - 1.5f, BZ);
        ulong idArco = Arco(b);
        b.SpostaNelBaule(baule.EntityId, ItemType.Bow, 1, idArco, deposita: true);
        if (!Aspetta(() => b.UltimoBaule != null && b.UltimoBaule.Items.Any(i => i.InstanceId == idArco), 6))
        { Male("l'Arco non e' entrato nel baule"); return false; }
        a.SpostaNelBaule(baule.EntityId, ItemType.Bow, 1, idArco, deposita: false);
        Aspetta(() => a.UltimoBaule != null, 6);
        Pausa(0.4);
        var risposta = a.UltimoBaule;
        bool ancoraDentro = risposta?.Items.Any(i => i.InstanceId == idArco) == true;
        Console.WriteLine($"  A prende l'Arco dal baule: '{risposta?.Message}', nel baule {(ancoraDentro ? "c'e' ancora" : "non c'e' piu'")}, registro '{Stato(4)}'");
        if (risposta == null || !ancoraDentro || Arco(a) != 0) Male("A porta gia' la Lama: l'Arco doveva restare nel baule");
        else if (risposta.Message == null || !risposta.Message.Contains("Dono di Torak")) Male("il baule doveva dire perche'");
        b.SpostaNelBaule(baule.EntityId, ItemType.Bow, 1, idArco, deposita: false);
        if (!Aspetta(() => Arco(b) != 0, 5)) { Male("B non ha ripreso l'Arco dal baule"); return false; }
        if (Chi(Stato(4)) != diB) Male($"ripreso da B, l'Arco doveva restare di B: '{Stato(4)}'");

        // 3. uccidendo: A uccide B. L'Arco non passa ad A, cade a terra dove
        //    cade B e resta di B nel registro.
        Tp(a, PX, PZ); Tp(b, PX + 1f, PZ);
        foreach (var s in new[] { a, b }) s.Admin("sethp 1000");
        Pausa(0.5);
        float mx = b.X, mz = b.Z;
        b.Admin("sethp 8");
        Pausa(0.4);
        a.ChiediAdmin($"effetto stordisci 10 {b.Id}", "effetto: ");
        a.ChiediAdmin($"effetto sanguina 20 2 {b.Id}", "effetto: ");
        bool morto = Aspetta(() => a.Stato(b.Id).Morto, 5);
        Pausa(0.8);
        string dopoMorte = Stato(4);
        Console.WriteLine($"  A uccide B: {(morto ? "morto" : "vivo")}; registro '{dopoMorte}', nello zaino di A {(Arco(a) != 0 ? "c'e'" : "non c'e'")}, Lama '{Stato(1)}'");
        if (!morto) { Male("B doveva morire"); }
        else
        {
            if (Arco(a) != 0 || Chi(dopoMorte) == diA) Male("A porta gia' la Lama: uccidendo non doveva prendere l'Arco");
            if (Chi(dopoMorte) != diB) Male($"caduto a terra, l'Arco doveva restare di B nel registro: '{dopoMorte}'");
            if (Chi(Stato(1)) != diA) Male("la Lama doveva restare ad A");

            // A lascia la Lama (si svuota lo zaino: torna libera) e torna dove
            // e' caduto B: ora l'Arco lo prende, ed era davvero a terra.
            a.Admin("clearinv");
            Pausa(0.5);
            Tp(a, mx + 3f, mz);
            Tp(a, mx, mz);
            bool preso = Aspetta(() => Arco(a) != 0, 4);
            if (!preso) { a.Cammina(1f, 0f, 0.4); preso = Aspetta(() => Arco(a) != 0, 2); }
            if (!preso) { a.Cammina(-1f, 0f, 0.8); preso = Aspetta(() => Arco(a) != 0, 2); }
            Pausa(0.4);
            Console.WriteLine($"  A senza Doni dove e' caduto B: Arco {(preso ? "raccolto" : "non trovato")}, registro '{Stato(4)}'");
            if (!preso || Chi(Stato(4)) != diA) Male("senza Doni A doveva raccogliere l'Arco caduto con B");
        }

        // Pulizia: i Doni tornano liberi, le prove dopo trovano zaini vuoti.
        Aspetta(() => { var v = b.Stato(b.Id); return !v.Morto && v.Vita > 0f; }, 8);
        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
        Pausa(0.6);
        if (Stato(1) != "libero" || Stato(4) != "libero") Male($"dopo la pulizia Lama e Arco non sono liberi: '{Stato(1)}', '{Stato(4)}'");
        if (ok) Console.WriteLine("  OK: con un Dono addosso il secondo resta a terra, nel baule o dove cade il morto");
        return ok;
    }

    // ---- le abilita uniche di classe (A14o1) --------------------------------------
    //
    // Una sola al mondo, la tiene il registro. Col solo cristallo Dono di Torak
    // si ottiene quella della propria classe, se e' libera e se non si porta
    // gia' un Dono; chi la porta non prende un Dono oggetto ne' ne fa nascere
    // uno. Uccisi da un giocatore: meta' passa a chi uccide (se non porta gia'
    // un Dono, se no resta), meta' va persa. 14 giorni senza entrare e la si
    // perde. Gli effetti delle sei uniche non ci sono ancora.
    public static bool AbilitaUniche(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- abilita uniche: una sola al mondo, dal rituale, meta' a chi uccide, persa con l'inattivita'");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        bool Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            bool arrivata = Aspetta(() => Dist(s.X, s.Z, x, z) < 3f, 10);
            s.Cammina(0f, 0f, 0.1);
            return arrivata;
        }
        string Stato(string id) => a.ChiediAdmin($"unica stato {id}", "unica: ") ?? "(nessuna risposta)";
        static string Chi(string stato) => stato.StartsWith("di ") ? stato.Split(' ')[1] : "";
        static bool Ha(Sonda s, AbilityId id) => (s.Abilita?.Unlocked ?? Array.Empty<AbilityProgress>()).Any(u => u.Id == id);
        static int Eventi(Sonda s, WorldEventKind k) { lock (s.Registro) return s.Registro.Count(e => e.Kind == k); }
        static byte Grado(Sonda s, ulong id) { lock (s.Zaino) return s.GradiIstanze.TryGetValue(id, out var g) ? g : (byte)255; }
        const AbilityId Signore = AbilityId.WarriorWarlord;   // 1040
        const CrystalType T = CrystalType.Precursor;

        const ulong Sito = 20_001;
        const float AX = -222f, AZ = -224f;    // l'altarino
        const float PX = -150f, PZ = 250f;     // lontano da tutto, per le morti

        void Pulisci(Sonda s) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        Pulisci(a); Pulisci(b);
        a.ChiediAdmin("unica libera 1040", "unica: ");
        a.ChiediAdmin("unica libera 1140", "unica: ");
        if (a.ChiediAdmin("unica dado caso", "unica: ") == null) { Male("il comando 'unica' non risponde"); return false; }
        if (!Tp(a, AX, AZ) || !Tp(b, AX + 2f, AZ)) { Male("teletrasporto all'altarino non riuscito"); return false; }
        if (!a.Attendi(() => a.UltimaPartita != null && !a.UltimaPartita.InFamine, 6))
        { Male("il mondo di prova e' in carestia, il rituale non tirerebbe l'esito"); return false; }
        Pausa(0.6);
        if (Stato("1040") != "libera") { Male($"Signore della guerra non e' libera all'inizio: '{Stato("1040")}'"); return false; }

        foreach (var s in new[] { a, b })
        {
            s.ChiediAdmin("classe guerriero", "classe: ");
            s.ChiediAdmin("classe sblocca", "classe: ");
            s.ChiediAdmin("tirorituale dono caso", "tirorituale: ");   // il dono esce, niente conto
        }

        RitualResultMsg Rito(Sonda s, ulong oggetto, string cosa)
        {
            int c0 = s.Cristalli(T);
            s.Admin($"give Crystal 1 {T}");
            s.Attendi(() => s.Cristalli(T) > c0, 5);
            s.Rituale(Sito, T, oggetto);
            if (!s.Attendi(() => s.UltimoRituale != null, 6)) { Male($"{cosa}: nessuna risposta al rituale"); return null; }
            Pausa(0.8);
            var r = s.UltimoRituale;
            Console.WriteLine($"  {cosa}: accettato={r.Accepted} ({r.Refusal}), dono='{r.Boon}', unico='{r.UniqueName}'");
            if (!r.Accepted) { Male($"{cosa}: rituale rifiutato"); return null; }
            return r;
        }
        bool Uccide(Sonda chi, Sonda vittima)
        {
            // Tutti e due in piedi: chi uccide puo' essere appena morto lui.
            Aspetta(() => { var v = vittima.Stato(vittima.Id); return !v.Morto && v.Vita > 0f; }, 10);
            Aspetta(() => { var v = chi.Stato(chi.Id); return !v.Morto && v.Vita > 0f; }, 10);
            Pausa(0.5);
            Tp(chi, PX, PZ); Tp(vittima, PX + 1f, PZ);
            chi.Admin("sethp 1000"); vittima.Admin("sethp 1000");
            Pausa(0.5);
            vittima.Admin("sethp 8");
            Pausa(0.4);
            chi.ChiediAdmin($"effetto stordisci 10 {vittima.Id}", "effetto: ");
            chi.ChiediAdmin($"effetto sanguina 20 2 {vittima.Id}", "effetto: ");
            bool morto = Aspetta(() => chi.Stato(vittima.Id).Morto, 5);
            Pausa(1.0);
            if (!morto) Male("la vittima doveva morire");
            return morto;
        }

        // 1. A, Guerriero, col solo cristallo Dono di Torak: impara Signore
        //    della guerra, e il registro la segna ad A.
        int ottenuteB = Eventi(b, WorldEventKind.UniqueAbilityObtained);
        var r1 = Rito(a, 0, "A col cristallo Dono di Torak");
        Aspetta(() => Ha(a, Signore), 3);
        string diA = Chi(Stato("1040"));
        Console.WriteLine($"  registro '{Stato("1040")}', fra le sbloccate di A {(Ha(a, Signore) ? "c'e'" : "non c'e'")}, avvisi 'ottenuta' a B {Eventi(b, WorldEventKind.UniqueAbilityObtained) - ottenuteB}");
        if (r1 == null || r1.UniqueName != "Signore della guerra" || !r1.Boon.StartsWith("Impari Signore della guerra"))
            Male("il rituale doveva dare Signore della guerra");
        if (diA == "" || !Ha(a, Signore)) { Male("Signore della guerra doveva essere di A, nel registro e fra le sbloccate"); return false; }
        if (Eventi(b, WorldEventKind.UniqueAbilityObtained) <= ottenuteB) Male("B doveva ricevere l'avviso 'ottenuta'");

        // 2. B, Guerriero anche lui: e' gia' di A, dono vuoto.
        Rito(b, 0, "B col cristallo Dono di Torak, unica gia' presa");
        if (b.UltimoRituale == null || !b.UltimoRituale.Boon.Contains("non trova niente")) Male("per B il dono doveva essere vuoto");
        if (Ha(b, Signore) || Chi(Stato("1040")) != diA) Male("Signore della guerra doveva restare di A");

        // 3. un solo Dono: A con una spada Epica e il cristallo Dono di
        //    Torak non fa nascere la Lama.
        var rd = a.ChiediAdmin("dai StoneSword epico", "dai: ") ?? "";
        int iid = rd.IndexOf("id=", StringComparison.Ordinal);
        ulong spada = iid >= 0 && ulong.TryParse(rd[(iid + 3)..].Split(',')[0], out var sv) ? sv : 0;
        if (spada == 0) Male($"dai StoneSword epico: risposta '{rd}'");
        else
        {
            a.Attendi(() => Grado(a, spada) != 255, 5);
            var r3 = Rito(a, spada, "A con l'unica e una spada Epica");
            if (r3 != null && !r3.Boon.Contains("non trova niente")) Male("con l'unica addosso la spada non doveva diventare la Lama");
            if (Grado(a, spada) != (byte)Grade.Epic) Male($"la spada doveva restare Epica, e' a {Grado(a, spada)}");
        }
        a.Admin("clearinv");

        // 4. ucciso da chi porta gia' un Dono: col dado su "passa", l'unica
        //    resta ad A.
        b.ChiediAdmin("unico dai 4", "unico: ");   // l'Arco del Destino a B
        a.ChiediAdmin("unica dado passa", "unica: ");
        if (Uccide(b, a))
        {
            Console.WriteLine($"  B con l'Arco uccide A: registro '{Stato("1040")}'");
            if (Chi(Stato("1040")) != diA || Ha(b, Signore)) Male("B porta gia' un Dono: l'unica doveva restare ad A");
        }
        b.Admin("clearinv");   // l'Arco torna libero

        // 5. B senza Doni uccide A, dado su "passa": passa a B, un passaggio.
        int passateA = Eventi(a, WorldEventKind.UniqueAbilityChangedHands);
        if (Uccide(b, a))
        {
            Aspetta(() => Ha(b, Signore) && !Ha(a, Signore), 3);
            string dopo = Stato("1040");
            Console.WriteLine($"  B uccide A: registro '{dopo}', B {(Ha(b, Signore) ? "ce l'ha" : "non ce l'ha")}, A {(Ha(a, Signore) ? "ce l'ha ancora" : "non ce l'ha piu'")}");
            if (Chi(dopo) == "" || Chi(dopo) == diA || !dopo.Contains("passaggi 1")) Male("l'unica doveva passare a B con un passaggio");
            if (!Ha(b, Signore) || Ha(a, Signore)) Male("le sbloccate dovevano seguire il registro");
            if (Eventi(a, WorldEventKind.UniqueAbilityChangedHands) <= passateA) Male("A doveva ricevere l'avviso 'passata di mano'");
        }

        // 6. A uccide B, dado su "perde": persa, torna libera.
        a.ChiediAdmin("unica dado perde", "unica: ");
        int perseA = Eventi(a, WorldEventKind.UniqueAbilityLost);
        if (Uccide(a, b))
        {
            Aspetta(() => !Ha(b, Signore), 3);
            Console.WriteLine($"  A uccide B col dado su 'perde': registro '{Stato("1040")}', B {(Ha(b, Signore) ? "ce l'ha ancora" : "non ce l'ha piu'")}, A {(Ha(a, Signore) ? "ce l'ha" : "non ce l'ha")}");
            if (Stato("1040") != "libera" || Ha(b, Signore) || Ha(a, Signore)) Male("l'unica doveva andare persa e tornare libera");
            if (Eventi(a, WorldEventKind.UniqueAbilityLost) <= perseA) Male("A doveva ricevere l'avviso 'persa'");
        }
        a.ChiediAdmin("unica dado caso", "unica: ");

        // 7. inattivita': C prende Predatore supremo ed esce; quindici giorni
        //    di server acceso dopo, e' libera.
        using (var c = new Sonda(tokenC, host, port))
        {
            if (!c.AttendiPronta()) Male("la terza sonda non e' entrata in gioco");
            else
            {
                c.ChiediAdmin("unica dai 1140", "unica: ");
                Pausa(0.6);
                Console.WriteLine($"  C prende Predatore supremo: registro '{Stato("1140")}'");
                if (Chi(Stato("1140")) == "") Male("Predatore supremo doveva essere di C");
            }
        }
        Pausa(1.0);
        string unGiorno = a.ChiediAdmin("unica invecchia 1140 1", "unica: ");
        Pausa(1.0);
        Console.WriteLine($"  C fuori da un giorno: registro '{Stato("1140")}' ({unGiorno})");
        if (Chi(Stato("1140")) == "") Male("dopo un giorno Predatore supremo doveva restare di C");
        int perse = Eventi(a, WorldEventKind.UniqueAbilityLost);
        a.ChiediAdmin("unica invecchia 1140 14", "unica: ");
        bool libera = Aspetta(() => Stato("1140") == "libera", 4);
        Console.WriteLine($"  C fuori da quindici giorni: registro '{Stato("1140")}', avvisi 'persa' {Eventi(a, WorldEventKind.UniqueAbilityLost) - perse}");
        if (!libera) Male("dopo quattordici giorni senza entrare Predatore supremo doveva tornare libera");
        if (Eventi(a, WorldEventKind.UniqueAbilityLost) <= perse) Male("doveva arrivare l'avviso 'persa'");

        // Pulizia.
        Aspetta(() => { var v = b.Stato(b.Id); return !v.Morto && v.Vita > 0f; }, 10);
        Aspetta(() => { var v = a.Stato(a.Id); return !v.Morto && v.Vita > 0f; }, 10);
        foreach (var s in new[] { a, b }) { s.ChiediAdmin("tirorituale caso", "tirorituale: "); s.Admin("setfaction 1"); Pulisci(s); }
        a.ChiediAdmin("unica libera 1040", "unica: ");
        a.ChiediAdmin("unica libera 1140", "unica: ");
        Pausa(0.6);
        if (Stato("1040") != "libera" || Stato("1140") != "libera") Male("dopo la pulizia le uniche devono essere libere");
        if (ok) Console.WriteLine("  OK: l'unica e' una sola, dal rituale, meta' a chi uccide, persa con l'inattivita'");
        return ok;
    }

    // ---- lo stato dei Doni al client (A14n4) -------------------------------------
    //
    // Il messaggio UniquesState arriva all'ingresso, con tutto il catalogo
    // (14 Doni; i fuori catalogo solo se qualcuno li porta), e di nuovo a tutti
    // quando il registro cambia: il Dono nasce (qui col comando admin), passa
    // di mano (raccolto da terra da un altro: il contatore sale di uno) e torna
    // libero. "Tuo" e vero solo per chi lo porta; chi lo porta agli altri non
    // si dice.
    public static bool StatoDeiDoni(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- stato dei doni: il client sa quali Doni sono liberi, quale e' suo e quante volte sono passati di mano");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        bool Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            bool arrivata = Aspetta(() => Dist(s.X, s.Z, x, z) < 0.6f, 8);
            s.Cammina(0f, 0f, 0.1);
            return arrivata;
        }
        static UniqueInfo Voce(Sonda s, uint id) => s.Doni?.Uniques?.FirstOrDefault(u => u.Id == id);
        static string Riga(UniqueInfo u) =>
            u == null ? "(manca)" : $"{(u.Free ? "libero" : "preso")}{(u.Yours ? ", tuo" : "")}, passaggi {u.TimesTaken}";

        const float PX = 70f, PZ = -306f;   // a terra, come la prova di prima
        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
        if (!Tp(a, PX, PZ) || !Tp(b, PX - 6f, PZ)) { Male("teletrasporto non riuscito"); return false; }
        Pausa(1.0);

        // 1. all'ingresso: c'e' tutto il catalogo, e la Lama e' libera.
        if (!Aspetta(() => a.Doni != null && b.Doni != null, 5)) { Male("lo stato dei Doni non e' arrivato all'ingresso"); return false; }
        var catalogo = a.Doni.Uniques.Where(u => !u.Retired).Select(u => u.Id).OrderBy(i => i).ToArray();
        Console.WriteLine($"  all'ingresso: {a.Doni.Uniques.Length} voci, del catalogo {string.Join(",", catalogo)}; Lama: {Riga(Voce(a, 1))}");
        if (catalogo.Length != 14) Male($"il catalogo deve avere 14 Doni, ne arrivano {catalogo.Length}");
        if (a.Doni.Uniques.Any(u => u.Retired && u.Free)) Male("un Dono fuori catalogo e libero non deve arrivare");
        var lama0 = Voce(a, 1);
        if (lama0 == null || !lama0.Free || lama0.Yours || lama0.Name != "Lama dell'Ultima Alba")
        { Male($"la Lama deve essere nel messaggio, libera e di nessuno: {Riga(lama0)} '{lama0?.Name}'"); return false; }
        int passaggi0 = lama0.TimesTaken;

        // 2. nasce: A riceve la Lama. A tutti arriva che non e' piu' libera;
        //    "tuo" solo ad A.
        int primaA = Volatile.Read(ref a.DoniRicevuti), primaB = Volatile.Read(ref b.DoniRicevuti);
        var dato = a.ChiediAdmin("unico dai 1", "unico: ");
        if (dato == null || !dato.StartsWith("1 ")) { Male($"Lama non data: '{dato}'"); return false; }
        bool arrivato = Aspetta(() => Volatile.Read(ref a.DoniRicevuti) > primaA && Volatile.Read(ref b.DoniRicevuti) > primaB
                                      && Voce(a, 1)?.Free == false && Voce(b, 1)?.Free == false, 4);
        Console.WriteLine($"  A riceve la Lama: per A {Riga(Voce(a, 1))}; per B {Riga(Voce(b, 1))}");
        if (!arrivato) Male("lo stato nuovo doveva arrivare a tutti e due");
        else
        {
            if (Voce(a, 1)?.Yours != true) Male("per A la Lama doveva essere sua");
            if (Voce(b, 1)?.Yours != false) Male("per B la Lama non e' sua");
            if (Voce(a, 1)?.TimesTaken != passaggi0) Male("nascendo il contatore non sale");
        }

        // 3. passa di mano: A la butta, B la raccoglie. Il contatore sale di
        //    uno, e ora e' di B.
        var aTerra = a.ChiediAdmin("unico butta", "unico: ");
        var pezzi = aTerra?.Split(' ');
        if (pezzi == null || pezzi.Length < 5 || pezzi[0] != "a") { Male($"la Lama non e' stata buttata ('{aTerra}')"); }
        else
        {
            float lx = float.Parse(pezzi[3], Inv), lz = float.Parse(pezzi[4], Inv);
            Tp(a, PX + 8f, PZ);
            Tp(b, lx, lz);
            bool passata = Aspetta(() => Voce(b, 1)?.Yours == true && Voce(a, 1)?.Yours == false, 5);
            if (!passata) { b.Raccogli(ulong.Parse(pezzi[2])); passata = Aspetta(() => Voce(b, 1)?.Yours == true, 3); }
            Console.WriteLine($"  B raccoglie la Lama buttata da A: per A {Riga(Voce(a, 1))}; per B {Riga(Voce(b, 1))}");
            if (!passata) Male("raccolta da B, la Lama doveva risultare sua e non piu' di A");
            else if (Voce(a, 1)?.TimesTaken != passaggi0 + 1 || Voce(b, 1)?.TimesTaken != passaggi0 + 1)
                Male($"passando di mano il contatore doveva salire a {passaggi0 + 1}");
        }

        // 4. torna libera: B si svuota lo zaino. A tutti arriva libera, e il
        //    contatore resta com'era.
        b.Admin("clearinv");
        bool libera = Aspetta(() => Voce(a, 1)?.Free == true && Voce(b, 1)?.Free == true, 4);
        Console.WriteLine($"  B lascia la Lama: per A {Riga(Voce(a, 1))}; per B {Riga(Voce(b, 1))}");
        if (!libera) Male("tornata libera, lo stato doveva dirlo a tutti e due");
        else if (Voce(b, 1)?.Yours != false) Male("libera, non e' piu' di B");

        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
        Pausa(0.6);
        if (ok) Console.WriteLine("  OK: lo stato dei Doni arriva all'ingresso e a ogni cambio, con il proprio e il contatore");
        return ok;
    }

    // ---- i Doni tolti per inattivita' (T3c) ---------------------------------------
    //
    // A prende il Bastone del Vento ed esce. Dopo un giorno di server acceso
    // (fatto passare col comando admin) e' ancora suo; dopo quindici, col dado
    // fissato su "distrutto", torna libero e a B arriva "distrutto". B lo
    // riottiene. A rientra: il Bastone non c'e' piu' nel suo zaino, anche se
    // ora e' di B, e nel suo registro c'e' la voce "sei stato via troppo".
    public static bool DoniTolti(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- doni tolti per inattivita': 14 giorni senza entrare e il Dono si perde");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        const uint Bastone = 7;
        static int Eventi(Sonda s, WorldEventKind k) { lock (s.Registro) return s.Registro.Count(e => e.Kind == k); }
        static int Bastoni(Sonda s) { lock (s.Zaino) return s.Zaino.TryGetValue((ItemType.Staff, 0), out var n) ? n : 0; }
        static UniqueInfo Voce(Sonda s, uint id) => s.Doni?.Uniques?.FirstOrDefault(u => u.Id == id);

        using var b = new Sonda(tokenB, host, port);
        if (!b.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda B non e' entrata in gioco"); return false; }
        bool Aspetta(Func<bool> cosa, double secondi) => b.Attendi(cosa, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        string Stato() => b.ChiediAdmin($"unico stato {Bastone}", "unico: ") ?? "(nessuna risposta)";

        b.Admin("clearinv");
        Pausa(0.6);
        if (Stato() != "libero") { Male($"il Bastone del Vento deve essere libero all'inizio: '{Stato()}'"); return false; }

        // 1. A prende il Bastone ed esce.
        using (var a = new Sonda(tokenA, host, port))
        {
            if (!a.AttendiPronta()) { Male("la sonda A non e' entrata in gioco"); return false; }
            a.Admin("clearinv");
            a.Attendi(() => false, 0.6);
            var dato = a.ChiediAdmin($"unico dai {Bastone}", "unico: ");
            a.Attendi(() => Bastoni(a) > 0, 3);
            Console.WriteLine($"  A prende il Bastone: '{dato}', bastoni nello zaino {Bastoni(a)}, registro '{Stato()}'");
            if (dato == null || !dato.StartsWith($"{Bastone} ") || Bastoni(a) != 1) { Male("A doveva avere il Bastone del Vento"); return false; }
        }
        Pausa(1.5);
        string diA = Stato();

        // 2. un giorno dopo e' ancora di A.
        b.ChiediAdmin("unico dadoinattivo distrutto", "unico: ");
        string unGiorno = b.ChiediAdmin($"unico invecchia {Bastone} 1", "unico: ");
        Console.WriteLine($"  A fuori da un giorno: '{unGiorno}', registro '{Stato()}'");
        if (!Stato().StartsWith("di ")) Male("dopo un giorno il Bastone doveva restare di A");

        // 3. quindici giorni dopo: distrutto, libero, l'avviso arriva a B.
        int distruttiB = Eventi(b, WorldEventKind.UniqueDestroyed);
        string quindici = b.ChiediAdmin($"unico invecchia {Bastone} 14", "unico: ");
        bool avviso = Aspetta(() => Eventi(b, WorldEventKind.UniqueDestroyed) > distruttiB, 3);
        Console.WriteLine($"  A fuori da quindici giorni: '{quindici}', registro '{Stato()}', avviso a B {(avviso ? "arrivato" : "no")}");
        if (Stato() != "libero") Male("dopo quattordici giorni senza entrare il Bastone doveva tornare libero");
        if (!avviso) Male("a B doveva arrivare l'avviso 'distrutto'");

        // 4. B lo riottiene.
        var ridato = b.ChiediAdmin($"unico dai {Bastone}", "unico: ");
        bool suoB = Aspetta(() => Bastoni(b) == 1 && Voce(b, Bastone)?.Yours == true, 3);
        Console.WriteLine($"  B lo riottiene: '{ridato}', registro '{Stato()}'");
        if (!suoB) Male("B doveva poter riottenere il Bastone");
        string diB = Stato();

        // 5. A rientra: niente Bastone, la voce nel registro; B lo tiene.
        using (var a = new Sonda(tokenA, host, port))
        {
            if (!a.AttendiPronta()) Male("la sonda A non e' rientrata");
            else
            {
                bool voce = a.Attendi(() => { lock (a.Registro) return a.Registro.Any(v => v.Kind == WorldEventKind.UniqueDestroyed
                                                                         && v.Text != null && v.Text.Contains("via troppo")); }, 5);
                a.Attendi(() => a.Doni != null, 3);
                string testo; lock (a.Registro) testo = a.Registro.LastOrDefault(v => v.Kind == WorldEventKind.UniqueDestroyed)?.Text ?? "(nessuna)";
                Console.WriteLine($"  A rientra: bastoni nello zaino {Bastoni(a)}, suo per lo stato {Voce(a, Bastone)?.Yours}, voce '{testo}'");
                if (Bastoni(a) != 0) Male("rientrando A non doveva piu' avere il Bastone");
                if (Voce(a, Bastone)?.Yours == true) Male("per A il Bastone non doveva risultare suo");
                if (!voce) Male("nel registro di A doveva esserci la voce del Dono perso stando via");
                if (Stato() != diB) Male($"il rientro di A non doveva toccare il Bastone di B: '{Stato()}'");
            }
        }
        Pausa(1.0);
        Console.WriteLine($"  (prima di A: '{diA}')");

        // Pulizia.
        b.ChiediAdmin("unico dadoinattivo caso", "unico: ");
        b.Admin("clearinv");
        Pausa(0.6);
        if (Stato() != "libero") Male($"dopo la pulizia il Bastone deve essere libero: '{Stato()}'");
        if (ok) Console.WriteLine("  OK: chi non entra per 14 giorni perde il Dono, e al rientro non lo ritrova");
        return ok;
    }

    // ---- le abilita uniche nello stato dei Doni (A14o2) --------------------------
    //
    // Lo stesso messaggio UniquesState porta, con la chiave 1, le sei abilita
    // uniche di classe: all'ingresso tutte e sei, e di nuovo a tutti quando il
    // registro cambia (presa, passata di mano, tornata libera). "Tua" solo per
    // chi la porta; chi la porta agli altri non si dice. Qui il registro lo
    // muovono i comandi admin: il rituale e le morti li prova "abilita uniche".
    public static bool StatoDelleUniche(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- stato delle uniche: il client sa quali abilita uniche sono libere, quale e' sua e quante volte sono passate di mano");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static UniqueAbilityInfo Voce(Sonda s, AbilityId id) => s.Doni?.Abilities?.FirstOrDefault(u => u.Id == id);
        static string Riga(UniqueAbilityInfo u) =>
            u == null ? "(manca)" : $"{(u.Free ? "libera" : "presa")}{(u.Yours ? ", tua" : "")}, passaggi {u.TimesTaken}, livello {u.Level}";
        const AbilityId Signore = AbilityId.WarriorWarlord;   // 1040

        foreach (var s in new[] { a, b }) { s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        a.ChiediAdmin("unica libera 1040", "unica: ");
        Pausa(1.0);

        // 1. lo stato c'e', con tutte e sei le uniche, e Signore della guerra
        //    e' libera e di nessuno.
        if (!Aspetta(() => a.Doni?.Abilities?.Length > 0 && b.Doni?.Abilities?.Length > 0, 5))
        { Male("le abilita uniche non arrivano nello stato dei Doni"); return false; }
        var nomi = a.Doni.Abilities.OrderBy(u => u.Id).Select(u => $"{(ushort)u.Id} {u.Name} ({u.Class})").ToArray();
        Console.WriteLine($"  all'ingresso: {nomi.Length} uniche: {string.Join(", ", nomi)}");
        if (nomi.Length != 6) Male($"le uniche devono essere sei, ne arrivano {nomi.Length}");
        var s0 = Voce(a, Signore);
        if (s0 == null || !s0.Free || s0.Yours || s0.Name != "Signore della guerra" || s0.Class != ClassId.Warrior)
        { Male($"Signore della guerra deve esserci, libera, di nessuno, del Guerriero: {Riga(s0)} '{s0?.Name}' {s0?.Class}"); return false; }
        if (s0.Level != 1) Male($"libera, il livello deve essere 1, e' {s0.Level}");
        int passaggi0 = s0.TimesTaken;

        // 2. A la prende: a tutti arriva che e' presa, "tua" solo ad A, il
        //    contatore non sale.
        int primaA = Volatile.Read(ref a.DoniRicevuti), primaB = Volatile.Read(ref b.DoniRicevuti);
        var dato = a.ChiediAdmin("unica dai 1040", "unica: ");
        if (dato == null || !dato.StartsWith("1040 ")) { Male($"Signore della guerra non data: '{dato}'"); return false; }
        bool arrivato = Aspetta(() => Volatile.Read(ref a.DoniRicevuti) > primaA && Volatile.Read(ref b.DoniRicevuti) > primaB
                                      && Voce(a, Signore)?.Free == false && Voce(b, Signore)?.Free == false, 4);
        Console.WriteLine($"  A prende Signore della guerra: per A {Riga(Voce(a, Signore))}; per B {Riga(Voce(b, Signore))}");
        if (!arrivato) Male("lo stato nuovo doveva arrivare a tutti e due");
        else
        {
            if (Voce(a, Signore)?.Yours != true) Male("per A doveva essere sua");
            if (Voce(b, Signore)?.Yours != false) Male("per B non e' sua");
            if (Voce(a, Signore)?.TimesTaken != passaggi0) Male("presa da libera, il contatore non sale");
        }

        // 3. passa di mano: B se la prende. Il contatore sale di uno, e ora e'
        //    di B.
        b.ChiediAdmin("unica dai 1040", "unica: ");
        bool passata = Aspetta(() => Voce(b, Signore)?.Yours == true && Voce(a, Signore)?.Yours == false, 4);
        Console.WriteLine($"  B la prende ad A: per A {Riga(Voce(a, Signore))}; per B {Riga(Voce(b, Signore))}");
        if (!passata) Male("doveva risultare di B e non piu' di A");
        else if (Voce(a, Signore)?.TimesTaken != passaggi0 + 1 || Voce(b, Signore)?.TimesTaken != passaggi0 + 1)
            Male($"passando di mano il contatore doveva salire a {passaggi0 + 1}");

        // 4. torna libera: a tutti arriva libera, il contatore resta.
        a.ChiediAdmin("unica libera 1040", "unica: ");
        bool libera = Aspetta(() => Voce(a, Signore)?.Free == true && Voce(b, Signore)?.Free == true, 4);
        Console.WriteLine($"  tornata libera: per A {Riga(Voce(a, Signore))}; per B {Riga(Voce(b, Signore))}");
        if (!libera) Male("tornata libera, lo stato doveva dirlo a tutti e due");
        else
        {
            if (Voce(b, Signore)?.Yours != false) Male("libera, non e' piu' di B");
            if (Voce(a, Signore)?.TimesTaken != passaggi0 + 1) Male("tornando libera il contatore non si azzera");
        }

        // 5. i Doni oggetto ci sono ancora nello stesso messaggio.
        if ((a.Doni?.Uniques?.Count(u => !u.Retired) ?? 0) != 14) Male("nello stesso messaggio devono restare i 14 Doni oggetto");

        foreach (var s in new[] { a, b }) { s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        Pausa(0.6);
        if (ok) Console.WriteLine("  OK: le uniche arrivano nello stato dei Doni, all'ingresso e a ogni cambio, con la propria e il contatore");
        return ok;
    }

    /// <summary>
    /// A14o3: gli effetti di Signore della guerra, Predatore supremo e
    /// Fantasma. A porta l'unica (data col comando admin, una alla volta,
    /// cambiando classe), fazione 1 con la spada di pietra; B e il nemico
    /// (fazione 2, spada di pietra) a 1,5 m; C alleata di A, a mani vuote. Un
    /// colpo di spada fa 22.
    /// - Signore della guerra: A e C +25% danno e -25% danno subito, B niente;
    ///   il colpo di B su A da 22 a 17; A a 5 di vita resta a 1 e non muore.
    /// - Predatore supremo: l'attacco base di A da 22 a 33; B e rallentato del
    ///   30% e segnato: una cura non lo cura, l'invisibilita non parte; finito
    ///   il segno la cura torna.
    /// - Fantasma: A invisibile per B anche camminando, +50% velocita, i mob
    ///   non lo notano; il colpo lo rompe (22, niente in piu) e la velocita va
    ///   via.
    /// </summary>
    public static bool UnicheA14o3(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- effetti delle uniche: Signore della guerra, Predatore supremo, Fantasma");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(string riga) { Pausa(0.15); return a.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(s == a ? "stato" : $"stato {s.Id}");
        uint idComando = 1500;
        CommandResultMsg Prova(AbilityId id, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Un colpo di spada di B sul piu vicino (A): quanto perde A.
        float ColpoDiB()
        {
            Piena(a);
            float prima = Vita(a);
            b.Colpisci(0.1);
            Aspetta(() => Vita(a) < prima, 1.5);
            Pausa(0.3);
            return prima - Vita(a);
        }
        // Un attacco base di A sul piu vicino (B): quanto perde B.
        float ColpoDiA()
        {
            Piena(b);
            float prima = Vita(b);
            a.Colpisci(0.1);
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(b);
        }
        // A prende la sua classe sbloccata e l'unica (presa a chiunque l'avesse).
        void Unica(string classe, AbilityId id)
        {
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe " + classe, "classe: ")}");
            Pausa(0.15); a.ChiediAdmin("classe sblocca", "classe: ");
            Pausa(0.15); Console.WriteLine($"  unica: {a.ChiediAdmin($"unica dai {(int)id}", "unica: ")}");
            Pausa(0.6);
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 1");
            foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
            c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            foreach (var s in new[] { a, b })
            {
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ); Tp(c, PX - 3f, PZ);
            Piena(a, b, c);

            // 1. Signore della guerra.
            Unica("guerriero", AbilityId.WarriorWarlord);
            Controlla("colpo di B su A senza niente", ColpoDiB(), 22f);
            Atteso("Signore della guerra", Prova(AbilityId.WarriorWarlord), ErrorCode.None);
            var sa = StatoDi(a);
            Contiene("Signore della guerra, A", sa, "Damage +25%");
            Contiene("Signore della guerra, A", sa, "danno subito -25%");
            Contiene("Signore della guerra, A", sa, "uniche=signore");
            var sc = StatoDi(c);
            Contiene("Signore della guerra, C alleata", sc, "Damage +25%");
            Contiene("Signore della guerra, C alleata", sc, "uniche=signore");
            Contiene("Signore della guerra, B nemico", StatoDi(b), "Damage", deve: false);
            Controlla("colpo di B su A col Signore della guerra", ColpoDiB(), 17f);
            Atteso("Signore della guerra di nuovo", Prova(AbilityId.WarriorWarlord), ErrorCode.None);
            a.Admin("sethp 5");
            Aspetta(() => Vita(a) == 5f, 3);
            b.Colpisci(0.1);
            Aspetta(() => Vita(a) < 5f, 1.5);
            Pausa(0.5);
            var dopo = a.Stato(a.Id);
            Console.WriteLine($"  B colpisce A a 5 di vita: vita {dopo.Vita}, a terra {dopo.ATerra}, morto {dopo.Morto}");
            if (dopo.Vita != 1f || dopo.ATerra || dopo.Morto) Male("col Signore della guerra un colpo non deve portare A sotto 1");
            Effetto("azzera"); Effetto($"azzera {b.Id}"); Effetto($"azzera {c.Id}");
            Tp(c, PX - 30f, PZ);   // fuori dai piedi per le prove dopo
            Piena(a);

            // 2. Predatore supremo.
            Unica("cacciatore", AbilityId.HunterApexPredator);
            Controlla("colpo di A su B senza niente", ColpoDiA(), 22f);
            Atteso("Predatore supremo", Prova(AbilityId.HunterApexPredator), ErrorCode.None);
            Contiene("Predatore supremo, A", StatoDi(a), "uniche=predatore+50:30");
            Controlla("colpo di A su B col Predatore supremo", ColpoDiA(), 33f);
            float vb = Vita(b);
            Effetto($"cura 30 1 {b.Id}");
            Effetto($"invisibile 10 {b.Id}");
            var sb = StatoDi(b);
            Contiene("Predatore supremo, B colpito", sb, "rallentato 30%");
            Contiene("Predatore supremo, B colpito", sb, "predato");
            Contiene("Predatore supremo, B colpito", sb, "invisibile", deve: false);
            Pausa(1.2);
            Controlla("Predatore supremo, B segnato non si cura", Vita(b), vb);
            if (!a.Vede(b.Id)) Male("B segnato dal Predatore supremo non deve diventare invisibile");
            bool finito = Aspetta(() => !StatoDi(b).Contains("predato"), 5);
            if (!finito) Male("il segno del Predatore supremo deve finire");
            Effetto($"cura 10 1 {b.Id}");
            Aspetta(() => Vita(b) > vb, 2.5);
            Controlla("finito il segno, B si cura", Vita(b), Math.Min(100f, vb + 10f));
            Effetto("azzera"); Effetto($"azzera {b.Id}");
            Piena(a, b);

            // 3. Fantasma.
            Unica("esploratore", AbilityId.ExplorerGhost);
            if (!Aspetta(() => b.Vede(a.Id), 3)) Male("B deve vedere A prima del Fantasma");
            Atteso("Fantasma", Prova(AbilityId.ExplorerGhost), ErrorCode.None);
            var sf = StatoDi(a);
            Contiene("Fantasma, A", sf, "MoveSpeed +50%");
            Contiene("Fantasma, A", sf, "uniche=fantasma");
            Contiene("Fantasma, A", sf, "notato0");
            bool sparito = Aspetta(() => !b.Vede(a.Id), 3);
            a.Cammina(-1f, 0f, 0.3);
            Pausa(0.3);
            sparito &= !b.Vede(a.Id);
            Console.WriteLine($"  Fantasma: per B A {(sparito ? "non arriva, anche camminando" : "arriva")}");
            if (!sparito) Male("col Fantasma A non deve arrivare a B, nemmeno camminando");
            Tp(a, PX, PZ);
            Controlla("colpo di A che rompe il Fantasma", ColpoDiA(), 22f);
            if (!Aspetta(() => b.Vede(a.Id), 3)) Male("colpendo, A deve tornare visibile");
            var rotto = StatoDi(a);
            Contiene("Fantasma rotto, A", rotto, "MoveSpeed", deve: false);
            Contiene("Fantasma rotto, A", rotto, "uniche=", deve: false);
        }
        finally
        {
            foreach (var s in new[] { a, b, c }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Signore della guerra, Predatore supremo e Fantasma fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14o4: gli effetti di Migrazione, Silenzio del mondo finito e Cuore di
    /// Torak. A porta l'unica (data col comando admin, una alla volta,
    /// evolvendo il Mago), fazione 1 con la spada di pietra; B e il nemico
    /// (fazione 2, spada di pietra) a 1,5 m; C alleata di A, a mani vuote, a
    /// 3 m.
    /// - Migrazione: A e C +50% velocita e immuni (il rallentamento che C
    ///   aveva va via); A non si stordisce ne si immobilizza; B niente.
    /// - Silenzio del mondo finito: B dentro e zittito e rallentato del 40%, la
    ///   Parata non parte; C alleata no; B uscito torna libero; finito il
    ///   silenzio la Parata di B parte.
    /// - Cuore di Torak sul punto di A: B a 6 m dal centro non perde niente
    ///   durante la carica, poi 88 (200 calando al 25% sul bordo di 8 m); C
    ///   alleata niente. Con A stordito durante la carica non esplode.
    /// </summary>
    public static bool UnicheA14o4(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- effetti delle uniche: Migrazione, Silenzio del mondo finito, Cuore di Torak");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(string riga) { Pausa(0.15); return a.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(s == a ? "stato" : $"stato {s.Id}");
        uint idComando = 1600;
        CommandResultMsg Comanda(Sonda s, CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            s.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(n)) != null, 5);
            return r;
        }
        // L'unica di A nel primo slot attivo, ricariche azzerate, usata verso +X
        // (dove sta B), col punto (tx, tz) se c'e.
        CommandResultMsg Prova(AbilityId id, float tx = 0f, float tz = 0f, double dopo = 0.2)
        {
            var r = Comanda(a, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            r = Comanda(a, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = 90f, TargetX = tx, TargetZ = tz }));
            Pausa(dopo);
            return r;
        }
        // La Parata di B (un'abilita d'arma qualunque, che non fa danno).
        CommandResultMsg ParataDiB()
        {
            var r = Comanda(b, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Sword, Slot = 0, Ability = AbilityId.SwordParry }));
            if (r == null || !r.Success) Male($"Parata di B nello slot: {Visto(r)}");
            Pausa(0.15); b.Admin("ricarica");
            return Comanda(b, CommandType.UseAbility, P(new UseAbilityCommand { Ability = AbilityId.SwordParry, Yaw = 270f }));
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // A evolve il Mago nella classe e prende l'unica; via le passive di base.
        void Unica(string evoluzione, AbilityId id)
        {
            Pausa(0.15); a.ChiediAdmin("classe mago", "classe: ");
            Pausa(0.15); a.ChiediAdmin("classe sblocca", "classe: ");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi " + evoluzione, "evolvi: ")}");
            Pausa(0.15); a.ChiediAdmin("classe sblocca", "classe: ");
            Pausa(0.15); Console.WriteLine($"  unica: {a.ChiediAdmin($"unica dai {(int)id}", "unica: ")}");
            Pausa(0.4);
            foreach (var slot in new byte[] { 0, 1 })
            {
                var r = Comanda(a, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = AbilityId.None }));
                if (r == null || !r.Success) Male($"svuotare lo slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
        }
        void Pulisci() { Effetto("azzera"); Effetto($"azzera {b.Id}"); Effetto($"azzera {c.Id}"); }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 1");
            foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
            c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            foreach (var s in new[] { a, b })
            {
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ); Tp(c, PX - 3f, PZ);
            Piena(a, b, c);

            // 1. Migrazione.
            Unica("discepolo", AbilityId.RootedMigration);
            Effetto($"rallenta 50 10 {c.Id}");
            Contiene("C rallentata prima della Migrazione", StatoDi(c), "rallentato 50%");
            Atteso("Migrazione", Prova(AbilityId.RootedMigration), ErrorCode.None);
            var sa = StatoDi(a);
            Contiene("Migrazione, A", sa, "MoveSpeed +50%");
            Contiene("Migrazione, A", sa, "immune ");
            Contiene("Migrazione, A", sa, "immune all'immobilita");
            var sc = StatoDi(c);
            Contiene("Migrazione, C alleata", sc, "MoveSpeed +50%");
            Contiene("Migrazione, C alleata, via il rallentamento", sc, "rallentato", deve: false);
            Contiene("Migrazione, B nemico", StatoDi(b), "MoveSpeed", deve: false);
            Contiene("Migrazione, A stordito", Effetto("stordisci 2"), "non si stordisce");
            Contiene("Migrazione, A immobile", Effetto("immobile 2"), "non si immobilizza");
            Effetto("rallenta 50 2");
            Contiene("Migrazione, A rallentato", StatoDi(a), "rallentato", deve: false);
            Pulisci();

            // 2. Silenzio del mondo finito.
            Unica("accolito", AbilityId.EchoWorldSilence);
            Atteso("Parata di B senza silenzio", ParataDiB(), ErrorCode.None);
            Pulisci();
            Atteso("Silenzio del mondo finito", Prova(AbilityId.EchoWorldSilence), ErrorCode.None);
            Contiene("Silenzio, A", StatoDi(a), "uniche4=silenzio-40");
            var sb = StatoDi(b);
            Contiene("Silenzio, B dentro", sb, "zittito");
            Contiene("Silenzio, B dentro", sb, "rallentato 40%");
            Contiene("Silenzio, C alleata", StatoDi(c), "zittito", deve: false);
            Atteso("Parata di B nel silenzio", ParataDiB(), ErrorCode.AbilityNotUsable);
            Tp(b, PX + 15f, PZ);
            Pausa(0.2);
            Contiene("Silenzio, B uscito", StatoDi(b), "zittito", deve: false);
            if (!Aspetta(() => !StatoDi(a).Contains("uniche4="), 6)) Male("il silenzio deve finire");
            Tp(b, PX + 1.5f, PZ);
            Contiene("Silenzio finito, B", StatoDi(b), "zittito", deve: false);
            Atteso("Parata di B a silenzio finito", ParataDiB(), ErrorCode.None);
            Pulisci();

            // 3. Cuore di Torak sul punto di A: B a 6 m, C alleata a 3 m.
            Unica("adepto", AbilityId.CrystalHeartOfTorak);
            Tp(b, PX + 6f, PZ);
            Piena(a, b, c);
            float vb = Vita(b), vc = Vita(c);
            Atteso("Cuore di Torak", Prova(AbilityId.CrystalHeartOfTorak, PX, PZ, dopo: 0.3), ErrorCode.None);
            Contiene("Cuore di Torak, A carica", StatoDi(a), "uniche4=cuore");
            Controlla("Cuore di Torak, B durante la carica", vb - Vita(b), 0f);
            Aspetta(() => Vita(b) < vb, 3);
            Pausa(0.4);
            Controlla("Cuore di Torak, B a 6 m dal centro", vb - Vita(b), 88f);
            Controlla("Cuore di Torak, C alleata", vc - Vita(c), 0f);
            Contiene("Cuore di Torak esploso, A", StatoDi(a), "uniche4=", deve: false);
            Piena(b);
            vb = Vita(b);
            Atteso("Cuore di Torak, poi A stordito", Prova(AbilityId.CrystalHeartOfTorak, PX, PZ, dopo: 0.0), ErrorCode.None);
            Effetto("stordisci 3");
            Pausa(2.5);
            Controlla("Cuore di Torak perso, B", vb - Vita(b), 0f);
        }
        finally
        {
            foreach (var s in new[] { a, b, c }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Migrazione, Silenzio del mondo finito e Cuore di Torak fanno quello che dice il catalogo");
        return ok;
    }

    // ---- passiva dello scudo e Pietraviva (A14h) --------------------------------
    //
    // Decisioni/abilita.md sezione 3: con lo scudo nella mano libera, quando
    // la vita scende sotto il 25% parte una barriera per 8 s (Comune 10%, Raro
    // 15%, Epico 20%, Dono di Torak 25% della vita massima; Base niente),
    // ricarica 60 s. Pietraviva in piu: il colpo che porterebbe a zero lascia
    // a 1, immortali per 3 s, con il 15% di vita recuperato; ricarica 3 minuti.
    // I colpi sono quelli del comando di prova "scudo colpo", che passa per la
    // stessa strada dei colpi veri (DannoRicevuto).
    public static bool PassivaDelloScudo(string token, string host, int port)
    {
        Console.WriteLine("--- passiva dello scudo: barriera sotto il 25%, Pietraviva non fa morire");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        const float PX = -145f, PZ = 255f;   // lontano da tutto, come le prove dell'armatura
        void Pausa(double secondi) => s.Attendi(() => false, secondi);
        string Scudo(string riga = "")
        {
            Pausa(0.15);
            return s.ChiediAdmin(("scudo " + riga).Trim(), "scudo: ") ?? "(nessuna risposta)";
        }
        static string Campo(string riga, string nome)
        {
            int i = riga.IndexOf(nome + "=", StringComparison.Ordinal);
            if (i < 0) return null;
            int f = riga.IndexOf(' ', i);
            return f < 0 ? riga[(i + nome.Length + 1)..] : riga[(i + nome.Length + 1)..f];
        }
        (int Vita, int Max) Vita(string riga)
        {
            var v = Campo(riga, "vita")?.Split('/');
            return v != null && v.Length == 2 && int.TryParse(v[0], out int a) && int.TryParse(v[1], out int b) ? (a, b) : (-1, -1);
        }
        int Preso(string riga) =>
            riga.StartsWith("preso ") && int.TryParse(riga.Split(' ')[1], out int p) ? p : -1;
        int PuntiBarriera(string riga)
        {
            var b = Campo(riga, "barriera");
            return b == null || b == "no" ? 0 : int.TryParse(b, out int n) ? n : -1;
        }
        // Ogni risposta finisce nel resoconto della prova.
        string Riga(string r) { Console.WriteLine("    " + r); return r; }

        // Scudo e spada, la spada in mano con lo scudo (posizione 1).
        bool Arma(string scudo)
        {
            s.Admin("clearinv");
            Pausa(0.3);
            if (scudo == "pietraviva")
            {
                var u = s.ChiediAdmin("unico dai 5", "unico: ");
                Console.WriteLine($"  unico dai 5 -> {u ?? "(nessuna risposta)"}");
                if (u == null || !u.StartsWith("5 ")) { Male("lo scudo unico (5) non e' libero o non e' arrivato"); return false; }
            }
            else
            {
                var d = s.ChiediAdmin($"dai Shield {scudo}", "dai: ");
                if (d == null || !d.StartsWith("1x Shield ")) { Male($"'dai Shield {scudo}' non ha dato lo scudo ({d})"); return false; }
            }
            var w = s.ChiediAdmin("dai StoneSword base", "dai: ");
            if (w == null || !w.StartsWith("1x StoneSword ")) { Male($"la spada non e' arrivata ({w})"); return false; }
            Pausa(0.2);
            s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.Shield);
            Pausa(0.2);
            s.Posizione(1);
            string r = null;
            s.Attendi(() => (r = s.ChiediAdmin("dotazione", "dotazione: ")) != null && r.Contains("mano=Shield"), 6);
            if (r == null || !r.Contains("mano=Shield")) { Male($"lo scudo non e' nella mano libera ({r})"); return false; }
            s.Admin("ricarica");
            s.Admin("effetto azzera");
            s.Admin("sethp 1000");
            Pausa(0.3);
            return true;
        }

        s.Admin("setfaction 3");
        s.Admin($"tp {PX.ToString(Inv)} {PZ.ToString(Inv)}");
        s.Attendi(() => Dist(s.X, s.Z, PX, PZ) < 2f, 8);

        // 1. Scudo Raro: sopra il 25% niente, sotto la barriera del 15%.
        if (Arma("raro"))
        {
            var r = Riga(Scudo());
            var (vita, max) = Vita(r);
            if (Campo(r, "scudo") != "Rare" || max <= 0) Male($"stato dello scudo Raro sbagliato: {r}");
            int attesa = (int)Math.Round(max * 0.15, MidpointRounding.AwayFromZero);

            r = Riga(Scudo($"colpo {vita - (int)(max * 0.40)}"));   // al 40%
            if (PuntiBarriera(r) != 0) Male("al 40% della vita la barriera non deve partire");

            r = Riga(Scudo($"colpo {Vita(r).Vita - (int)(max * 0.20)}"));   // al 20%
            int dopo = Vita(r).Vita;
            if (PuntiBarriera(r) != attesa) Male($"sotto il 25% la barriera deve valere {attesa} (15% di {max})");
            if (Campo(r, "ricarica") == "pronta") Male("partita la barriera, la passiva deve andare in ricarica");

            r = Riga(Scudo("colpo 5"));
            if (Preso(r) != 0 || Vita(r).Vita != dopo || PuntiBarriera(r) != attesa - 5)
                Male("un colpo di 5 deve finire tutto nella barriera");

            r = Riga(Scudo($"colpo {attesa}"));
            if (Preso(r) != 5 || PuntiBarriera(r) != 0)
                Male($"un colpo di {attesa} con {attesa - 5} di barriera deve passare per 5 e romperla");

            // In ricarica non riparte.
            s.Admin("sethp 1000"); Pausa(0.3);
            r = Riga(Scudo($"colpo {(int)(max * 0.85)}"));
            if (PuntiBarriera(r) != 0) Male("in ricarica la barriera non deve ripartire");

            // Con lo scudo appeso (posizione 0, la spada da sola) niente.
            s.Posizione(0); Pausa(0.3);
            s.Admin("ricarica"); s.Admin("sethp 1000"); Pausa(0.3);
            r = Riga(Scudo($"colpo {(int)(max * 0.85)}"));
            if (Campo(r, "scudo") != "nessuno" || PuntiBarriera(r) != 0) Male("con lo scudo fuori dalla mano la passiva non deve valere");
        }

        // 2. Scudo Base: blocca come prima, nessuna barriera.
        if (Arma("base"))
        {
            var r = Riga(Scudo());
            int max = Vita(r).Max;
            r = Riga(Scudo($"colpo {(int)(max * 0.85)}"));
            if (Campo(r, "scudo") != "Base" || PuntiBarriera(r) != 0) Male("lo scudo Base non deve dare barriere");
        }

        // 3. Pietraviva: il colpo mortale lascia a 1, 3 s immortali, poi il 15%.
        if (Arma("pietraviva"))
        {
            var r = Riga(Scudo());
            int max = Vita(r).Max;
            if (Campo(r, "scudo") != "Torak" || !r.Contains(" pietraviva ")) Male($"Pietraviva non riconosciuto: {r}");

            r = Riga(Scudo($"colpo {max * 10}"));
            if (Vita(r).Vita != 1 || Campo(r, "immortale") == "no") Male("il colpo mortale con Pietraviva deve lasciare a 1, immortale");
            if (PuntiBarriera(r) != (int)Math.Round(max * 0.25, MidpointRounding.AwayFromZero))
                Male("a 1 di vita deve partire anche la barriera del 25%");
            if (Campo(r, "pietraviva") == "pronta") Male("Pietraviva deve andare in ricarica");

            r = Riga(Scudo($"colpo {max * 10}"));
            if (Preso(r) != 0 || Vita(r).Vita != 1) Male("da immortale nessun colpo deve togliere vita");
            var aTerra = s.ChiediAdmin("aterra", "a terra: ");
            if (aTerra != "no") Male($"con Pietraviva non si va a terra ({aTerra})");

            Pausa(3.6);
            r = Riga(Scudo());
            int curata = 1 + (int)Math.Round(max * 0.15, MidpointRounding.AwayFromZero);
            if (Vita(r).Vita < curata) Male($"dopo 3 s la vita deve essere almeno {curata} (1 piu' il 15%)");
            if (Campo(r, "immortale") != "no") Male("dopo 3 s l'immortalita' deve finire");

            // In ricarica Pietraviva non regge piu': si va a terra.
            r = Riga(Scudo($"colpo {max * 10}"));
            aTerra = s.ChiediAdmin("aterra", "a terra: ");
            if (aTerra == null || !aTerra.StartsWith("si")) Male($"con Pietraviva in ricarica il colpo mortale deve mandare a terra ({aTerra})");
            s.Admin("aterra rialza");
        }

        // Si lascia pulito: lo scudo unico torna libero con lo zaino vuoto.
        s.Posizione(0);
        s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        s.Admin("clearinv");
        s.Admin("ricarica");
        s.Admin("effetto azzera");
        s.Admin("sethp 1000");
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: la barriera parte sotto il 25% secondo il grado, Pietraviva tiene a 1 e cura");
        return ok;
    }

    // ---- classi: scelta, sblocco, slot, cambio, passive (A14i) ----------------
    //
    // Decisioni/abilita.md sezione 6: si sceglie una classe principale; dopo 25
    // uccisioni di mob si sblocca con le sue 2 attive e 2 passive base, che
    // vanno negli slot vuoti; la secondaria dev'essere gia sbloccata e da' al
    // piu' uno slot attivo e uno passivo; cambiando classe gli slot della
    // classe lasciata si svuotano ma quello che si e' sbloccato resta. Le
    // passive di statistica contano: Robusto +10% vita massima (col livello),
    // Mano pesante +8% danno in mischia. A in fazione 1 col Guerriero, B in 2
    // fa da bersaglio. La 25esima uccisione e' un lupo vero, ucciso da un
    // danno nel tempo di A: le prime 24 le fissa "classe uccisioni".
    public static bool Classi(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- classi: scelta, sblocco a 25 uccisioni, slot, secondaria, cambio, passive");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -155f, PZ = 245f;   // lontano da tutto, come le altre prove delle abilita
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        // Un colpo di A su B: quanto perde B.
        float Colpo()
        {
            Piena(b);
            float prima = Vita(b);
            a.Colpisci(0.2);
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.3);
            return prima - Vita(b);
        }
        uint idComando = 130;
        CommandResultMsg Manda(CommandType tipo, byte[] contenuto)
        {
            uint id = idComando++;
            Pausa(0.15);
            a.Comando(id, tipo, contenuto);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(id)) != null, 5);
            Pausa(0.2);   // lo stato delle abilita arriva subito dopo l'esito
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            string visto = r == null ? "nessuna risposta" : r.Success ? "riuscito" : $"rifiutato {r.ErrorCode}";
            Console.WriteLine($"  {cosa}: {visto}");
            bool va = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            if (!va) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        CommandResultMsg Scegli(ClassId c, bool secondaria = false) =>
            Manda(CommandType.ChooseClass, P(new ChooseClassCommand { Class = c, Secondary = secondaria }));
        CommandResultMsg Slot(AbilitySlotKind tipo, byte slot, AbilityId ab) =>
            Manda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand { Kind = tipo, Slot = slot, Ability = ab }));
        string Stato() { Pausa(0.15); return a.ChiediAdmin("classe stato", "classe: ") ?? "(nessuna risposta)"; }
        // La vita massima secondo le statistiche mandate al client, dopo che
        // ne e' arrivata una nuova (o subito, se non deve cambiare).
        int VitaMax(int ricevuteDopo = -1)
        {
            if (ricevuteDopo >= 0) Aspetta(() => a.StatisticheRicevute > ricevuteDopo, 4);
            Pausa(0.3);
            return a.Statistiche?.MaxHp ?? -1;
        }
        string Slots() =>
            a.Abilita == null ? "(nessuno stato)"
            : $"attivi={string.Join("/", a.Abilita.ClassActiveSlots.Select(x => (int)x))} passivi={string.Join("/", a.Abilita.ClassPassiveSlots.Select(x => (int)x))}";

        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 1f, PZ);
        a.Admin("give StoneSword 1");
        Aspetta(() => a.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
        a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        a.Posizione(0);
        Pausa(0.4);
        Piena(a, b);
        int vitaBase = VitaMax();
        float colpoBase = Colpo();
        Console.WriteLine($"  senza classe: vita massima {vitaBase}, colpo di spada {colpoBase}");
        if (vitaBase <= 0) Male("le statistiche di A non sono arrivate");

        // 1. scelte rifiutate: secondaria senza principale, evoluzione,
        //    secondaria non sbloccata, secondaria uguale alla principale.
        Atteso("secondaria senza principale", Scegli(ClassId.Warrior, true), ErrorCode.NotAllowed);
        Atteso("Adepto dei Cristalli come principale", Scegli(ClassId.CrystalAdept), ErrorCode.NotAllowed);
        Atteso("principale Guerriero", Scegli(ClassId.Warrior), ErrorCode.None);
        Atteso("secondaria Cacciatore non sbloccata", Scegli(ClassId.Hunter, true), ErrorCode.NotAllowed);
        Atteso("secondaria uguale alla principale", Scegli(ClassId.Warrior, true), ErrorCode.NotAllowed);
        var st = Stato();
        Console.WriteLine($"  classe stato: {st}");
        if (st != "principale=Warrior:0/25 secondaria=-") Male("dopo la scelta il Guerriero deve essere a 0 uccisioni su 25");
        if (!Aspetta(() => a.HaLetto("abbatti ancora 25 creature"), 3)) Male("la scelta della classe non e' stata detta in chat");
        Atteso("Sfida prima dello sblocco", Manda(CommandType.UseAbility, P(new UseAbilityCommand { Ability = AbilityId.WarriorChallenge })),
               ErrorCode.AbilityNotUsable);

        // 2. la 25esima uccisione: un lupo ucciso da un danno nel tempo di A.
        Console.WriteLine($"  classe uccisioni 24 -> {a.ChiediAdmin("classe uccisioni 24", "classe: ")}");
        int statPrima = a.StatisticheRicevute;
        // B si allontana: "effetto stato vicino" deve trovare il lupo, non lei.
        Tp(b, PX + 40f, PZ);
        a.Admin("spawn wolf");
        Pausa(0.5);
        string lupo = a.ChiediAdmin("effetto stato vicino", "effetto: ") ?? "";
        string idLupo = lupo.Split(' ').FirstOrDefault(p => p.StartsWith("id="))?[3..];
        if (!lupo.Contains("tipo=Wolf") || idLupo == null) { Male($"il lupo fatto nascere non si trova ({lupo})"); idLupo = "0"; }
        a.ChiediAdmin($"effetto sanguina 1000 2 {idLupo}", "effetto: ");
        bool sbloccato = Aspetta(() => a.Abilita?.Classes?.Any(c => c.Class == ClassId.Warrior && c.Unlocked) == true, 6);
        if (idLupo != "0") a.Admin($"remove {idLupo}");
        Tp(b, PX + 1f, PZ);   // B torna accanto ad A, per i colpi
        st = Stato();
        Console.WriteLine($"  dopo il lupo: {st}; {Slots()}");
        if (!sbloccato || st != "principale=Warrior:sbloccata secondaria=-") Male("alla 25esima uccisione il Guerriero deve sbloccarsi");
        if (!Aspetta(() => a.HaLetto("Guerriero sbloccato"), 3)) Male("lo sblocco non e' stato detto in chat");
        var sb = a.Abilita?.Unlocked?.Select(u => u.Id).ToHashSet() ?? new HashSet<AbilityId>();
        if (!new[] { AbilityId.WarriorChallenge, AbilityId.WarriorToughSkin, AbilityId.WarriorSturdy, AbilityId.WarriorHeavyHand }.All(sb.Contains))
            Male("allo sblocco servono le 2 attive e le 2 passive base del Guerriero");
        if (Slots() != "attivi=1000/1001/0 passivi=1050/1051") Male("le abilita base devono andare negli slot vuoti");

        // 3. passive: Robusto +10% vita massima, al livello 3 +13%; Mano
        //    pesante +8% in mischia (22 -> 24).
        int vitaRobusto = VitaMax(statPrima);
        float colpoMano = Colpo();
        Console.WriteLine($"  con Robusto e Mano pesante: vita massima {vitaRobusto} (attesa {vitaBase + 10}), colpo {colpoMano} (atteso 24)");
        if (vitaRobusto != vitaBase + 10) Male("Robusto deve dare +10% di vita massima");
        if (colpoBase != 22f) Male($"il colpo di spada senza classe doveva fare 22, non {colpoBase}");
        if (colpoMano != 24f) Male("Mano pesante deve dare +8% al colpo di spada");
        statPrima = a.StatisticheRicevute;
        a.ChiediAdmin("abilita livello 1050 3", "abilita livello: ");
        int vitaL3 = VitaMax(statPrima);
        Console.WriteLine($"  Robusto al livello 3: vita massima {vitaL3} (attesa {vitaBase + 13})");
        if (vitaL3 != vitaBase + 13) Male("Robusto al livello 3 deve dare +13% (10% piu' due volte il 15%)");
        // tolta dallo slot, la passiva non vale piu'.
        Atteso("svuotare lo slot di Mano pesante", Slot(AbilitySlotKind.ClassPassive, 1, AbilityId.None), ErrorCode.None);
        float colpoSenza = Colpo();
        Console.WriteLine($"  senza Mano pesante nello slot: colpo {colpoSenza} (atteso {colpoBase})");
        if (colpoSenza != colpoBase) Male("fuori dallo slot Mano pesante non deve valere");

        // 4. cambio di classe: gli slot del Guerriero si svuotano, quello che
        //    e' sbloccato resta; il Guerriero sbloccato puo' fare da secondaria,
        //    con un solo slot attivo e uno passivo.
        statPrima = a.StatisticheRicevute;
        Atteso("principale Cacciatore", Scegli(ClassId.Hunter), ErrorCode.None);
        int vitaCacciatore = VitaMax(statPrima);
        st = Stato();
        Console.WriteLine($"  col Cacciatore: {st}; {Slots()}; vita massima {vitaCacciatore}");
        if (st != "principale=Hunter:0/25 secondaria=-") Male("il Cacciatore appena scelto deve essere a 0 su 25");
        if (Slots() != "attivi=0/0/0 passivi=0/0") Male("cambiando classe gli slot del Guerriero devono svuotarsi");
        if (vitaCacciatore != vitaBase) Male("senza Robusto nello slot la vita massima deve tornare quella di prima");
        if (a.Abilita?.Classes?.Any(c => c.Class == ClassId.Warrior && c.Unlocked) != true
            || a.Abilita?.Unlocked?.Any(u => u.Id == AbilityId.WarriorSturdy && u.Level == 3) != true)
            Male("cambiando classe il Guerriero deve restare sbloccato, con Robusto al livello 3");
        Atteso("Robusto nello slot senza il Guerriero", Slot(AbilitySlotKind.ClassPassive, 0, AbilityId.WarriorSturdy), ErrorCode.AbilityNotUsable);
        Atteso("secondaria Guerriero, gia sbloccato", Scegli(ClassId.Warrior, true), ErrorCode.None);
        statPrima = a.StatisticheRicevute;
        Atteso("Robusto dalla secondaria", Slot(AbilitySlotKind.ClassPassive, 0, AbilityId.WarriorSturdy), ErrorCode.None);
        int vitaSecondaria = VitaMax(statPrima);
        Atteso("una seconda passiva dalla secondaria", Slot(AbilitySlotKind.ClassPassive, 1, AbilityId.WarriorHeavyHand), ErrorCode.AbilityNotUsable);
        Atteso("Sfida dalla secondaria", Slot(AbilitySlotKind.ClassActive, 0, AbilityId.WarriorChallenge), ErrorCode.None);
        Atteso("una seconda attiva dalla secondaria", Slot(AbilitySlotKind.ClassActive, 1, AbilityId.WarriorToughSkin), ErrorCode.AbilityNotUsable);
        Console.WriteLine($"  Robusto dalla secondaria: vita massima {vitaSecondaria} (attesa {vitaBase + 13}); {Slots()}");
        if (vitaSecondaria != vitaBase + 13) Male("Robusto dalla secondaria deve valere come dalla principale");
        // Sfida senza creature attorno non parte (A14j1c) e non va in ricarica.
        // B, nemica, va lontana: entro 1 m la Sfida prenderebbe lei (A14j2).
        Tp(b, PX + 40f, PZ);
        Atteso("Sfida senza creature ne nemici attorno", Manda(CommandType.UseAbility, P(new UseAbilityCommand { Ability = AbilityId.WarriorChallenge })),
               ErrorCode.AbilityNotUsable);
        if (a.Abilita?.Cooldowns?.Length > 0) Male("un'attiva senza effetto non deve andare in ricarica");
        Atteso("togliere la secondaria", Scegli(ClassId.None, true), ErrorCode.None);
        if (Slots() != "attivi=0/0/0 passivi=0/0") Male("tolta la secondaria i suoi slot devono svuotarsi");

        // Si lascia pulito.
        foreach (var s in new[] { a, b }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: classi scelte, sbloccate a 25 uccisioni, slot e secondaria con le loro regole, passive di statistica applicate");
        return ok;
    }

    /// <summary>
    /// A14j1a: le attive del Guerriero. A e il Guerriero (fazione 1, spada di
    /// pietra), B il nemico (fazione 2, spada di pietra: il suo colpo fa 22),
    /// C l'alleata di A (fazione 1, a mani nude). Sfida e Provocazione hanno
    /// le loro prove (A14j1c, A14j2).
    /// </summary>
    public static bool Guerriero(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- guerriero: le attive (senza Sfida e Provocazione)");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        uint idComando = 140;
        CommandResultMsg Prova(AbilityId id, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Un colpo di spada di B sul piu vicino: quanto perde chi.
        float ColpoDiB(Sonda chi, params Sonda[] anche)
        {
            Piena(new[] { chi }.Concat(anche).ToArray());
            float prima = Vita(chi);
            b.Colpisci(0.1);
            Aspetta(() => Vita(chi) < prima, 1.5);
            Pausa(0.3);
            return prima - Vita(chi);
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 1");
        foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        c.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        foreach (var s in new[] { a, b })
        {
            s.Admin("give StoneSword 1");
            Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
            s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            s.Posizione(0);
        }
        Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ); Tp(c, PX - 30f, PZ);
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe guerriero", "classe: ")}");
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
        Pausa(0.15); a.Admin("abilita sblocca guerriero");
        Pausa(0.4);
        Piena(a, b, c);

        // 0. Sfida senza creature attorno (A14j1c): non parte e non va in ricarica.
        Atteso("Sfida senza creature attorno", Prova(AbilityId.WarriorChallenge), ErrorCode.AbilityNotUsable);

        // 1. Pelle dura: -30% danno subito per 4 s; il colpo di B da 22 a 15.
        float base_ = ColpoDiB(a);
        Controlla("colpo di B su A senza niente", base_, 22f);
        Atteso("Pelle dura", Prova(AbilityId.WarriorToughSkin), ErrorCode.None);
        Contiene("Pelle dura, effetti di A", StatoDi(a), "danno subito -30%");
        Controlla("colpo di B con Pelle dura", ColpoDiB(a), 15f);
        Pulisci(a);

        // 2. Furia: +30% danno e velocita d'attacco, +15% danno subito (22 -> 25).
        Atteso("Furia", Prova(AbilityId.WarriorFury), ErrorCode.None);
        var furia = StatoDi(a);
        Contiene("Furia, effetti di A", furia, "Damage +30%");
        Contiene("Furia, effetti di A", furia, "AttackSpeed +30%");
        Contiene("Furia, effetti di A", furia, "danno subito +15%");
        Controlla("colpo di B con la Furia", ColpoDiB(a), 25f);
        Pulisci(a);

        // 3. Spallata: a 6 m non parte; a 1,5 m B e stordito, senza danno.
        Tp(b, PX + 6f, PZ);
        Atteso("Spallata senza nessuno a portata", Prova(AbilityId.WarriorShoulderBash), ErrorCode.AbilityNotUsable);
        Tp(b, PX + 1.5f, PZ);
        Piena(b);
        float vb = Vita(b);
        Atteso("Spallata", Prova(AbilityId.WarriorShoulderBash), ErrorCode.None);
        Contiene("Spallata, effetti di B", StatoDi(b), "stordito");
        Controlla("Spallata, B perde", vb - Vita(b), 0f);
        Pulisci(b);

        // 4. Resistere: per 5 s niente stordimento ne rallentamento.
        Atteso("Resistere", Prova(AbilityId.WarriorEndure), ErrorCode.None);
        Contiene("Resistere, stordire A", Effetto(a, "stordisci 2"), "non si stordisce");
        Effetto(a, "rallenta 50 2");
        var resiste = StatoDi(a);
        Contiene("Resistere, effetti di A", resiste, "immune");
        Contiene("Resistere, effetti di A", resiste, "rallentato", deve: false);
        Pulisci(a);

        // 5. Secondo fiato: a vita piena non parte; da 50 cura 20 in 5 s.
        Piena(a);
        Atteso("Secondo fiato a vita piena", Prova(AbilityId.WarriorSecondWind), ErrorCode.AbilityNotUsable);
        a.Admin("sethp 50");
        Aspetta(() => Vita(a) == 50f, 3);
        Atteso("Secondo fiato", Prova(AbilityId.WarriorSecondWind), ErrorCode.None);
        Contiene("Secondo fiato, effetti di A", StatoDi(a), "cura nel tempo 20 in 5 colpi");
        Aspetta(() => Vita(a) >= 70f, 7);
        Pausa(1.2);
        Controlla("Secondo fiato, vita di A dopo 5 s", Vita(a), 70f);
        Pulisci(a);

        // 6. Balzo: 8 m avanti; B a un metro dall'atterraggio rallenta del 30%.
        Tp(b, PX + 9f, PZ);
        Atteso("Balzo", Prova(AbilityId.WarriorLeap), ErrorCode.None);
        var (ax, az) = Pos(StatoDi(a));
        Console.WriteLine($"  Balzo, A atterra a ({ax:F2}, {az:F2}) (atteso {PX + 8f}, {PZ})");
        if (float.IsNaN(ax) || Dist(ax, az, PX + 8f, PZ) > 0.4f) Male("il Balzo deve portare A 8 m avanti");
        Contiene("Balzo, effetti di B", StatoDi(b), "rallentato 30%");
        Pulisci(a, b);

        // 7. Grido di guerra: +15% danno ad A e a C alleata, non a B.
        Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ); Tp(c, PX - 1.5f, PZ);
        Atteso("Grido di guerra", Prova(AbilityId.WarriorWarCry), ErrorCode.None);
        Contiene("Grido di guerra, effetti di A", StatoDi(a), "Damage +15%");
        Contiene("Grido di guerra, effetti di C", StatoDi(c), "Damage +15%");
        Contiene("Grido di guerra, effetti di B", StatoDi(b), "Damage", deve: false);
        Pulisci(a, b, c);

        // 8. Proteggere: B colpisce C; meta del colpo (11 di 22) va ad A.
        Tp(b, PX - 3f, PZ);   // C e la piu vicina a B, A sta a 3 m
        Controlla("colpo di B su C senza Proteggere", ColpoDiB(c, a), 22f);
        Atteso("Proteggere", Prova(AbilityId.WarriorProtect), ErrorCode.None);
        Piena(a, c);
        float va = Vita(a), vc = Vita(c);
        b.Colpisci(0.1);
        Aspetta(() => Vita(c) < vc, 1.5);
        Pausa(0.3);
        Controlla("Proteggere, C perde", vc - Vita(c), 11f);
        Controlla("Proteggere, A perde", va - Vita(a), 11f);
        // Il danno preso al posto di altri non porta A sotto 1 (Proteggere di
        // nuovo: i 6 s di prima possono essere finiti).
        Atteso("Proteggere di nuovo", Prova(AbilityId.WarriorProtect), ErrorCode.None);
        a.Admin("sethp 5");
        Aspetta(() => Vita(a) == 5f, 3);
        Piena(c);
        b.Colpisci(0.1);
        Pausa(0.5);
        var dopo = a.Stato(a.Id);
        Console.WriteLine($"  Proteggere con A a 5: vita di A {dopo.Vita}, a terra {dopo.ATerra}");
        if (dopo.Vita != 1f || dopo.ATerra || dopo.Morto) Male("chi protegge non deve scendere sotto 1 per i colpi presi al posto di altri");

        // Si lascia pulito.
        foreach (var s in new[] { a, b, c }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: Pelle dura, Furia, Spallata, Resistere, Secondo fiato, Balzo, Grido di guerra e Proteggere fanno quello che dice il catalogo");
        return ok;
    }


    /// <summary>
    /// A14j1b: le passive del Guerriero con un effetto loro. A e il Guerriero
    /// (fazione 1, spada di pietra), B il nemico (fazione 2, spada di pietra):
    /// un colpo di spada fa 22 in tutte e due le direzioni. Le passive si
    /// mettono una alla volta nel primo slot passivo, il secondo resta vuoto
    /// (cosi Robusto e Mano pesante non cambiano i conti). Livello 1.
    /// </summary>
    public static bool PassiveDelGuerriero(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- passive del guerriero: Sangue caldo, Inarrestabile, Sete di sangue, Bastione, Massacro");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Imposta(Sonda s, int hp)
        {
            s.Admin($"sethp {hp}");
            Aspetta(() => Vita(s) == Math.Min(hp, 100), 3);
            Pausa(0.3);
        }
        string Effetto(string riga) { Pausa(0.15); return a.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        uint idComando = 200;
        void Passiva(AbilityId id)
        {
            foreach (var (slot, ab) in new[] { ((byte)0, id), ((byte)1, AbilityId.None) })
            {
                uint n = idComando++;
                Pausa(0.15);
                a.Comando(n, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = ab }));
                CommandResultMsg r = null;
                Aspetta(() => (r = a.Esito(n)) != null, 5);
                if (r == null || !r.Success) Male($"{(ab == AbilityId.None ? "svuotare" : ab.ToString())} nello slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (!riga.Contains(pezzo)) Male($"{cosa}: manca '{pezzo}'");
        }
        // Un colpo di spada di chi colpisce sul piu vicino: quanto perde chi.
        float Colpo(Sonda da, Sonda chi)
        {
            float prima = Vita(chi);
            da.Colpisci(0.1);
            Aspetta(() => Vita(chi) < prima, 1.5);
            Pausa(0.3);
            return prima - Vita(chi);
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b })
        {
            s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
            s.Admin("give StoneSword 1");
            Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
            s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            s.Posizione(0);
        }
        Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe guerriero", "classe: ")}");
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
        Pausa(0.15); a.Admin("abilita sblocca guerriero");
        Pausa(0.4);

        // 1. Bastione: a vita piena il colpo di B fa 22; sotto meta 18 (-20%).
        Passiva(AbilityId.WarriorBulwark);
        Imposta(a, 1000); Imposta(b, 1000);
        Controlla("Bastione, colpo di B su A a vita piena", Colpo(b, a), 22f);
        Imposta(a, 40);
        Controlla("Bastione, colpo di B su A a 40 di vita", Colpo(b, a), 18f);

        // 2. Sete di sangue: a vita piena il colpo di A fa 22; a 40 (60% che
        //    manca, +12%) fa 25.
        Passiva(AbilityId.WarriorBloodlust);
        Imposta(a, 1000); Imposta(b, 1000);
        Controlla("Sete di sangue, colpo di A a vita piena", Colpo(a, b), 22f);
        Imposta(a, 40); Imposta(b, 1000);
        Controlla("Sete di sangue, colpo di A a 40 di vita", Colpo(a, b), 25f);

        // 3. Sangue caldo: a 50, un colpo dato cura 1 (1% di 100).
        Passiva(AbilityId.WarriorHotBlood);
        Imposta(a, 50); Imposta(b, 1000);
        Controlla("Sangue caldo, colpo di A", Colpo(a, b), 22f);
        Controlla("Sangue caldo, vita di A dopo il colpo", Vita(a), 51f);

        // 4. Inarrestabile: senza, lo stordimento di 2 s dura 2; con, 1,2 (-40%).
        Passiva(AbilityId.None);
        Contiene("stordimento senza Inarrestabile", Effetto("stordisci 2"), "stordito 2.0s");
        Effetto("azzera");
        Passiva(AbilityId.WarriorUnstoppable);
        Contiene("stordimento con Inarrestabile", Effetto("stordisci 2"), "stordito 1.2s");
        Effetto("azzera");
        Contiene("rallentamento con Inarrestabile", Effetto("rallenta 50 2"), "rallentato 50% 1.2s");
        Effetto("azzera");

        // 5. Massacro: A a 50 uccide B (a 1 di vita): +20% velocita d'attacco
        //    per 5 s e 10 di vita.
        Passiva(AbilityId.WarriorMassacre);
        Imposta(a, 50); Imposta(b, 1);
        a.Colpisci(0.1);
        Aspetta(() => b.Stato(b.Id).Morto || Vita(b) <= 0f, 2);
        Pausa(0.3);
        Controlla("Massacro, vita di A dopo l'uccisione", Vita(a), 60f);
        Contiene("Massacro, effetti di A", Effetto("stato"), "AttackSpeed +20%");
        Aspetta(() => !b.Stato(b.Id).Morto && Vita(b) > 0f, 6);

        // Si lascia pulito.
        foreach (var s in new[] { a, b }) { s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: Bastione, Sete di sangue, Sangue caldo, Inarrestabile e Massacro fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j1c: Sfida e Provocazione sui mob. A e il Guerriero, B un'alleata.
    /// Le belve normali non vedono le sonde (segno di prova): un lupo accanto
    /// ad A non morde finche A non lo sfida; sfidato, per 4 s insegue e morde
    /// solo A, poi torna libero. La Provocazione prende tutte le creature
    /// entro 8 m. Un Eco dell'orda (vede tutti) che caccia B passa ad A con la
    /// Provocazione. La Sfida su un'alleata e senza creature attorno
    /// non parte. Il Custode non e provato qui (codice letto).
    /// </summary>
    public static bool SfidaEProvocazione(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- sfida e provocazione: belve ed Echi inseguono solo il Guerriero per 4 s");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        string StatoDi(ulong id) { Pausa(0.15); return a.ChiediAdmin($"effetto stato {id}", "effetto: ") ?? "(nessuna risposta)"; }
        static string Campo(string riga, string nome)
        {
            int i = riga.IndexOf(" " + nome + "=", StringComparison.Ordinal);
            if (i < 0) return "?";
            i += nome.Length + 2;
            int f = riga.IndexOf(' ', i);
            return f < 0 ? riga[i..] : riga[i..f];
        }
        EntityState Vista(ulong id) { lock (a.Mondo) return a.Mondo.GetValueOrDefault(id); }
        uint idComando = 260;
        CommandResultMsg Usa(AbilityId id, ulong bersaglio = 0, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, TargetEntityId = bersaglio, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Uguale(string cosa, string visto, string atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        // Una creatura nata d'ufficio accanto a chi la chiede: il suo id, 0 se
        // non compare.
        var nate = new List<ulong>();
        ulong Nasce(Sonda chi, string comando, EntityType tipo)
        {
            float x = chi.X + 2f, z = chi.Z;
            chi.Admin(comando);
            EntityState l = null;
            Aspetta(() =>
            {
                lock (a.Mondo) l = a.Mondo.Values.FirstOrDefault(e => e.Type == tipo && !nate.Contains(e.EntityId) && Dist(e.X, e.Z, x, z) < 2.5f);
                return l != null;
            }, 5);
            if (l == null) { Male($"'{comando}' non ha fatto nascere niente accanto a chi lo chiede"); return 0; }
            nate.Add(l.EntityId);
            return l.EntityId;
        }
        string ida = a.Id.ToString(), idb = b.Id.ToString();

        a.Admin("setfaction 1"); b.Admin("setfaction 1");
        foreach (var s in new[] { a, b })
        {
            s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
            s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            s.Posizione(0);
        }
        Tp(a, PX, PZ); Tp(b, PX - 40f, PZ);
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe guerriero", "classe: ")}");
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
        Pausa(0.15); a.Admin("abilita sblocca guerriero");
        Pausa(0.4);
        a.Admin("sethp 1000"); b.Admin("sethp 1000");
        Aspetta(() => Vita(a) >= 100f && Vita(b) >= 100f, 3);

        try
        {
            // 0. Senza creature attorno non parte.
            Atteso("Sfida senza creature attorno", Usa(AbilityId.WarriorChallenge), ErrorCode.AbilityNotUsable);
            Atteso("Provocazione senza creature attorno", Usa(AbilityId.WarriorTaunt), ErrorCode.AbilityNotUsable);

            // 1. Un lupo accanto ad A: col segno di prova non lo vede. Sfida
            //    su B, un'alleata, non parte nemmeno col lupo li.
            ulong lupo = Nasce(a, "spawn wolf", EntityType.Wolf);
            if (lupo == 0) return false;
            Tp(b, PX + 1f, PZ - 1f);
            Atteso("Sfida su B, un'alleata", Usa(AbilityId.WarriorChallenge, b.Id), ErrorCode.AbilityNotUsable);
            Tp(b, PX - 40f, PZ);
            float prima = Vita(a);
            Pausa(1.5);
            string st = StatoDi(lupo);
            Console.WriteLine($"  lupo prima della Sfida: {st}; vita di A {prima} -> {Vita(a)}");
            if (Campo(st, "caccia") != "0" || Vita(a) < prima) Male("prima della Sfida il lupo non doveva cacciare A");

            // 2. Sfida: per 4 s il lupo insegue e morde A.
            if (Vista(lupo) is { } lu) Tp(a, lu.X - 1.5f, lu.Z);
            prima = Vita(a);
            Atteso("Sfida sul lupo", Usa(AbilityId.WarriorChallenge, lupo), ErrorCode.None);
            var daSfida = System.Diagnostics.Stopwatch.StartNew();
            st = StatoDi(lupo);
            Uguale("Sfida, lupo provocato da", Campo(st, "provocata"), ida);
            Uguale("Sfida, lupo caccia", Campo(st, "caccia"), ida);
            bool morso = Aspetta(() => Vita(a) < prima, 3);
            Console.WriteLine($"  Sfida, il lupo morde A: {morso} (vita {prima} -> {Vita(a)})");
            if (!morso) Male("sfidato, il lupo doveva mordere A");

            // 3. Finiti i 4 s torna libero: non caccia piu e non morde. Si
            //    contano dalla Sfida (giro di A14j2: col morso subito, 3,5 s
            //    dopo il morso erano meno di 4 dalla Sfida).
            Pausa(Math.Max(0.1, 4.4 - daSfida.Elapsed.TotalSeconds));
            st = StatoDi(lupo);
            Uguale("dopo 4 s, lupo provocato da", Campo(st, "provocata"), "0");
            Pausa(0.5);
            float dopo = Vita(a);
            Pausa(3);
            Console.WriteLine($"  dopo la Sfida: {StatoDi(lupo)}; vita di A {dopo} -> {Vita(a)}");
            if (Vita(a) < dopo) Male("finita la Sfida il lupo non doveva piu mordere A");

            // 4. Provocazione: due lupi entro 8 m, tutti e due su A.
            a.Admin("sethp 1000");
            Pausa(0.3);
            // Il primo lupo vaga (giro 1: era a 18 m): A gli va accanto prima
            // che nasca il secondo, cosi tutti e due restano entro 8 m.
            // Giro di A14j2: anche cosi era andato a 5,4 m e poi fuori dagli 8
            // m durante l'uso; ora sta fermo finche non e provocato.
            a.ChiediAdmin($"effetto immobile 6 {lupo}", "effetto: ");
            Pausa(0.2);
            if (Vista(lupo) is { } l1) Tp(a, l1.X - 1.5f, l1.Z);
            ulong lupo2 = Nasce(a, "spawn wolf", EntityType.Wolf);
            if (Vista(lupo) is { } l1b && Vista(lupo2) is { } l2)
                Console.WriteLine($"  prima della Provocazione: primo lupo a {Dist(l1b.X, l1b.Z, a.X, a.Z):F1} m, secondo a {Dist(l2.X, l2.Z, a.X, a.Z):F1} m");
            Atteso("Provocazione", Usa(AbilityId.WarriorTaunt), ErrorCode.None);
            foreach (var (nome, id) in new[] { ("primo lupo", lupo), ("secondo lupo", lupo2) })
            {
                st = StatoDi(id);
                Uguale($"Provocazione, {nome} provocato da", Campo(st, "provocata"), ida);
                a.ChiediAdmin($"effetto azzera {id}", "effetto: ");   // due lupi per 4 s metterebbero A a terra
            }
            foreach (var id in nate) a.Admin($"remove {id}");
            nate.Clear();
            a.Admin("sethp 1000");
            Pausa(0.5);

            // 5. Un Eco dell'orda nasce accanto a B e la caccia; la
            //    Provocazione di A, a 3 m, lo porta su A.
            Tp(a, PX, PZ); Tp(b, PX - 5f, PZ);
            b.Admin("sethp 1000");
            ulong eco = Nasce(b, "spawn orda", EntityType.Echo);
            if (eco != 0)
            {
                bool suB = Aspetta(() => Campo(StatoDi(eco), "caccia") == idb, 4);
                Console.WriteLine($"  l'Eco caccia B: {suB} ({StatoDi(eco)})");
                if (!suB) Male("l'Eco dell'orda doveva cacciare B, la piu vicina");
                Atteso("Provocazione sull'Eco", Usa(AbilityId.WarriorTaunt), ErrorCode.None);
                st = StatoDi(eco);
                Uguale("Provocazione, Eco provocato da", Campo(st, "provocata"), ida);
                Uguale("Provocazione, Eco caccia", Campo(st, "caccia"), ida);
            }
        }
        finally
        {
            foreach (var id in nate) a.Admin($"remove {id}");
            a.Admin("santuario orda uccidi");   // un Eco dell'orda vivo terrebbe il santuario a riposo
            Pausa(0.3);
            foreach (var s in new[] { a, b }) { s.Admin("aterra rialza"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Sfida e Provocazione portano belve ed Echi sul Guerriero per 4 s, poi tornano liberi");
        return ok;
    }

    /// <summary>
    /// A14j2: Sfida e Provocazione sui giocatori. A e il Guerriero (fazione 1,
    /// a mani vuote), B una nemica (fazione 2) con la spada di pietra che non
    /// preme niente: provocata si gira e da ad A il suo colpo base, una volta,
    /// poi torna libera. Sfida mirata entro 1 m, Sfida senza bersaglio sul
    /// nemico piu vicino, Provocazione entro 2 m; oltre la portata e su
    /// un'alleata non parte. A14j2b: il colpo arriva entro 1,5 s (il tempo di
    /// caricare e scoccare una freccia); con l'arco e le frecce B scocca una
    /// freccia vera alla fine della carica; senza frecce resta il pugno.
    /// </summary>
    public static bool ProvocazioneSuiGiocatori(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- provocazione sui giocatori: il nemico provocato si gira e colpisce il Guerriero");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.3f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piene()
        {
            a.Admin("sethp 1000"); b.Admin("sethp 1000");
            Aspetta(() => Vita(a) >= 100f && Vita(b) >= 100f, 3);
            Pausa(0.2);
        }
        uint idComando = 300;
        CommandResultMsg Usa(AbilityId id, ulong bersaglio = 0, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, TargetEntityId = bersaglio, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        // Quanto perde A dopo un uso: aspetta il colpo, poi ancora un poco.
        // In `arrivo` quanti secondi dopo l'esito e arrivato il colpo.
        double arrivo = double.NaN;
        float PersoDaA(float prima, double secondi = 1.5)
        {
            var orologio = System.Diagnostics.Stopwatch.StartNew();
            arrivo = Aspetta(() => Vita(a) < prima, secondi) ? orologio.Elapsed.TotalSeconds : double.NaN;
            Pausa(0.3);
            return prima - Vita(a);
        }
        // La provocazione su un giocatore dura il tempo di caricare e
        // scoccare una freccia: 1,5 s (A14j2b). Un poco di margine per la rete.
        const double DurataProvocazione = 1.5, Margine = 0.25;
        void DentroLaDurata(string cosa)
        {
            Console.WriteLine($"  {cosa}: colpo arrivato dopo {arrivo:F2} s");
            if (double.IsNaN(arrivo) || arrivo > DurataProvocazione + Margine)
                Male($"{cosa}: il colpo doveva arrivare entro {DurataProvocazione} s");
        }
        // Un uso che deve riuscire e far colpire A da B una volta sola.
        float ColpoSuA(string cosa, AbilityId id, ulong bersaglio = 0)
        {
            Piene();
            float pa = Vita(a), pb = Vita(b);
            Atteso(cosa, Usa(id, bersaglio), ErrorCode.None);
            float perso = PersoDaA(pa);
            Console.WriteLine($"  {cosa}: A perde {perso}, B perde {pb - Vita(b)}");
            if (perso <= 0f) Male($"{cosa}: B doveva girarsi e colpire A");
            if (Vita(b) < pb) Male($"{cosa}: B non doveva perdere vita");
            return perso;
        }
        // Un uso che non deve partire, ne far colpire A.
        void Rifiutato(string cosa, AbilityId id, ulong bersaglio = 0)
        {
            Piene();
            float pa = Vita(a);
            Atteso(cosa, Usa(id, bersaglio), ErrorCode.AbilityNotUsable);
            Pausa(0.5);
            if (Vita(a) < pa) Male($"{cosa}: rifiutata, ma A ha perso vita");
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b })
        {
            s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
            s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            s.Posizione(0);
        }
        b.Admin("give StoneSword 1");
        Aspetta(() => b.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
        b.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        b.Posizione(0);
        Tp(a, PX, PZ); Tp(b, PX + 3f, PZ);
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe guerriero", "classe: ")}");
        Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
        Pausa(0.15); a.Admin("abilita sblocca guerriero");
        Pausa(0.4);

        try
        {
            // 0. B nemica a 3 m: fuori portata per tutte e due.
            Rifiutato("Sfida su B a 3 m", AbilityId.WarriorChallenge, b.Id);
            Rifiutato("Provocazione con B a 3 m", AbilityId.WarriorTaunt);

            // 1. B a 0,6 m: la Sfida mirata la fa girare e colpire una volta,
            //    poi torna libera (non preme niente: A non perde piu).
            Tp(b, PX + 0.6f, PZ);
            float spada = ColpoSuA("Sfida su B a 0,6 m", AbilityId.WarriorChallenge, b.Id);
            DentroLaDurata("Sfida, B con la spada");
            float dopo = Vita(a);
            Pausa(1.5);
            Console.WriteLine($"  dopo la Sfida: vita di A {dopo} -> {Vita(a)}");
            if (Vita(a) < dopo) Male("dopo il colpo B doveva tornare libera e non colpire piu");

            // 2. Sfida senza bersaglio: il nemico piu vicino entro 1 m.
            ColpoSuA("Sfida senza bersaglio, B a 0,6 m", AbilityId.WarriorChallenge);

            // 3. B a 1,5 m: la Sfida no (1 m), la Provocazione si (2 m).
            Tp(b, PX + 1.5f, PZ);
            Rifiutato("Sfida su B a 1,5 m", AbilityId.WarriorChallenge, b.Id);
            ColpoSuA("Provocazione con B a 1,5 m", AbilityId.WarriorTaunt);
            DentroLaDurata("Provocazione, B con la spada");

            // 4. Con l'arco in mano ma senza frecce B colpisce col pugno: meno
            //    della spada (scelta provvisoria dell'agente, A14j2b).
            b.Admin("give Bow 1");
            Aspetta(() => b.Istanze.Values.Any(v => v.Tipo == ItemType.Bow), 5);
            b.Dotazione(ItemType.Bow, ItemType.None, SideItemType.None);
            b.Posizione(0);
            Pausa(0.4);
            float pugno = ColpoSuA("Provocazione, B con l'arco senza frecce", AbilityId.WarriorTaunt);
            Console.WriteLine($"  colpo con la spada {spada}, col pugno {pugno}");
            if (pugno >= spada) Male("con l'arco senza frecce il colpo forzato doveva essere il pugno, piu debole della spada");
            Pausa(DurataProvocazione);   // che B torni libera

            // 5. Con l'arco e le frecce B carica e scocca una freccia su A
            //    (A14j2b): il colpo arriva alla fine della carica, non prima
            //    di un secondo, e consuma una freccia. Una freccia a carica
            //    piena (40) fa piu della spada (22). B sta a 1,9 m: dentro i 2 m
            //    della Provocazione, fuori dagli 1,8 m da cui si raccoglie la
            //    freccia che a volte cade accanto ad A (altrimenti B se la
            //    riprende e il conto delle frecce non torna).
            Tp(b, PX + 1.9f, PZ);
            b.Admin("give Arrow 5");
            Aspetta(() => b.Quanti(ItemType.Arrow) >= 5, 5);
            int frecce = b.Quanti(ItemType.Arrow);
            Piene();
            float pa = Vita(a), pb = Vita(b);
            Atteso("Provocazione, B con l'arco e le frecce", Usa(AbilityId.WarriorTaunt), ErrorCode.None);
            float freccia = PersoDaA(pa, 3.0);
            Console.WriteLine($"  Provocazione, B con l'arco: A perde {freccia} dopo {arrivo:F2} s, frecce di B {frecce} -> {b.Quanti(ItemType.Arrow)}");
            if (freccia <= spada) Male($"con l'arco B doveva scoccare una freccia a carica piena, piu forte della spada (ha tolto {freccia})");
            if (double.IsNaN(arrivo) || arrivo < 1.0 || arrivo > DurataProvocazione + Margine)
                Male($"la freccia doveva partire alla fine della carica, fra 1 e {DurataProvocazione} s");
            if (b.Quanti(ItemType.Arrow) != frecce - 1) Male("la freccia scoccata doveva consumare una freccia di B");
            if (Vita(b) < pb) Male("B non doveva perdere vita");
            float dopoFreccia = Vita(a);
            Pausa(1.5);
            if (Vita(a) < dopoFreccia) Male("dopo la freccia B doveva tornare libera e non tirare piu");

            // 6. B alleata a 0,6 m: niente.
            b.Admin("setfaction 1");
            Tp(b, PX + 0.6f, PZ);
            Pausa(0.3);
            Rifiutato("Sfida su B alleata", AbilityId.WarriorChallenge, b.Id);
            Rifiutato("Provocazione con B alleata", AbilityId.WarriorTaunt);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("aterra rialza"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Sfida e Provocazione fanno girare il nemico vicino, che colpisce il Guerriero una volta");
        return ok;
    }

    /// <summary>
    /// A14j3a: le attive del Cacciatore che cambiano gli attacchi. A e il
    /// Cacciatore (fazione 1, spada di pietra: il suo colpo fa 22), B il
    /// nemico (fazione 2, spada di pietra). Tagliola, Esca e Fiuto hanno i loro
    /// compiti (A14j3b, A14j4).
    /// </summary>
    public static bool Cacciatore(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- cacciatore: Colpo preciso, Raffica, Punto debole, Caccia, Rete, Ritirata, Mira ferma");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        uint idComando = 640;
        CommandResultMsg Prova(AbilityId id, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Un attacco base di A sul piu vicino: quanto perde B.
        float ColpoDiA()
        {
            Piena(b);
            float prima = Vita(b);
            a.Colpisci(0.1);
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(b);
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe cacciatore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca cacciatore");
            Pausa(0.4);
            Piena(a, b);

            // 0. Senza niente il colpo di spada di A fa 22.
            Controlla("colpo di A su B senza niente", ColpoDiA(), 22f);

            // 1. Colpo preciso: il prossimo attacco base +30% (29), quello dopo 22.
            Atteso("Colpo preciso", Prova(AbilityId.HunterPreciseStrike), ErrorCode.None);
            Contiene("Colpo preciso, A", StatoDi(a), "preciso+30");
            Controlla("colpo di A col Colpo preciso", ColpoDiA(), 29f);
            Controlla("il colpo dopo", ColpoDiA(), 22f);
            Contiene("Colpo preciso consumato, A", StatoDi(a), "preciso", deve: false);

            // 2. Raffica: per 5 s ogni attacco base colpisce due volte (44).
            Atteso("Raffica", Prova(AbilityId.HunterBarrage), ErrorCode.None);
            Contiene("Raffica, A", StatoDi(a), "raffica2");
            Controlla("colpo di A con la Raffica", ColpoDiA(), 44f);
            Pulisci(a);
            Controlla("colpo di A dopo la Raffica tolta", ColpoDiA(), 22f);

            // 3. Punto debole: B con lo scudo ha 5 di difesa (22 -> 17); se ne
            //    ignora meta, arrotondata: ne restano 3 (22 -> 19).
            b.Admin("give Shield 1");
            Aspetta(() => b.Quanti(ItemType.Shield) == 1, 5);
            b.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.Shield);
            Pausa(0.2);
            b.Posizione(1);   // arma 1 e mano libera: lo scudo in mano
            string dot = null;
            Aspetta(() => (dot = b.ChiediAdmin("dotazione", "dotazione: ")) != null && dot.Contains("mano=Shield"), 6);
            if (dot == null || !dot.Contains("mano=Shield")) Male($"lo scudo non e' nella mano libera di B ({dot})");
            Pausa(0.3);
            Controlla("colpo di A su B con lo scudo", ColpoDiA(), 17f);
            Atteso("Punto debole", Prova(AbilityId.HunterWeakSpot), ErrorCode.None);
            Contiene("Punto debole, A", StatoDi(a), "debole50");
            Controlla("colpo di A col Punto debole", ColpoDiA(), 19f);
            Pulisci(a);
            b.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            Pausa(0.2);
            b.Posizione(0);
            Pausa(0.4);

            // 4. Caccia su B, davanti: +20% su di lui (26).
            Atteso("Caccia", Prova(AbilityId.HunterHunt), ErrorCode.None);
            Contiene("Caccia, A", StatoDi(a), $"caccia:{b.Id}+20");
            Controlla("colpo di A su B cacciato", ColpoDiA(), 26f);
            Pulisci(a);

            // 5. Rete: B a 12 m e fuori portata; a 6 m rallenta del 60%.
            Tp(b, PX + 12f, PZ);
            Atteso("Rete con B a 12 m", Prova(AbilityId.HunterNet), ErrorCode.AbilityNotUsable);
            Tp(b, PX + 6f, PZ);
            Atteso("Rete con B a 6 m", Prova(AbilityId.HunterNet), ErrorCode.None);
            Contiene("Rete, B", StatoDi(b), "rallentato 60%");
            Pulisci(b);

            // 6. Ritirata: guardando verso +X, 5 m indietro e +20% velocita.
            Atteso("Ritirata", Prova(AbilityId.HunterRetreat), ErrorCode.None);
            var rit = StatoDi(a);
            var (ax, az) = Pos(rit);
            Console.WriteLine($"  Ritirata, A arriva a ({ax:F2}, {az:F2}) (atteso {PX - 5f}, {PZ})");
            if (float.IsNaN(ax) || Dist(ax, az, PX - 5f, PZ) > 0.4f) Male("la Ritirata deve portare A 5 m indietro");
            Contiene("Ritirata, A", rit, "MoveSpeed +20%");
            Pulisci(a);

            // 7. Mira ferma, col giavellotto (attacco base a distanza: 19). Da
            //    fermo +40%: 27.
            Tp(a, PX, PZ); Tp(b, PX + 3f, PZ);
            a.Admin("give WoodJavelin 5");
            Aspetta(() => a.Quanti(ItemType.WoodJavelin) >= 5, 5);
            a.Dotazione(ItemType.WoodJavelin, ItemType.None, SideItemType.None);
            Pausa(0.4);
            Controlla("giavellotto di A su B", ColpoDiA(), 19f);
            Atteso("Mira ferma da fermo", Prova(AbilityId.HunterSteadyAim), ErrorCode.None);
            Contiene("Mira ferma, A", StatoDi(a), "mira+40");
            Controlla("giavellotto di A con la Mira ferma", ColpoDiA(), 27f);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Colpo preciso, Raffica, Punto debole, Caccia, Rete, Ritirata e Mira ferma fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j3b: Tagliola ed Esca, i due oggetti del Cacciatore nel mondo. A e il
    /// Cacciatore (fazione 1), B il nemico (fazione 2). La tagliola non prende
    /// chi l'ha piazzata, una seconda toglie la prima, B che ci passa sopra
    /// resta immobile e la tagliola si consuma. L'esca porta via un lupo: A
    /// senza segno di prova accanto a lui non viene morsa finche l'esca dura,
    /// e dopo si.
    /// </summary>
    public static bool TagliolaEdEsca(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- tagliola ed esca: oggetti del Cacciatore nel mondo");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        uint idComando = 700;
        CommandResultMsg Prova(AbilityId id, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        // Gli oggetti di un tipo che A vede entro 15 m dal punto di prova.
        List<EntityState> Visti(EntityType tipo)
        {
            lock (a.Mondo) return a.Mondo.Values.Where(e => e.Type == tipo && Dist(e.X, e.Z, PX, PZ) < 15f).ToList();
        }
        string Dove(List<EntityState> l) => l.Count == 0 ? "nessuna" : string.Join(" ", l.Select(e => $"({e.X:F1}, {e.Z:F1}) {e.Extra0}s"));

        ulong idLupo = 0;
        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
            Tp(a, PX, PZ); Tp(b, PX + 8f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe cacciatore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca cacciatore");
            Pausa(0.4);
            Piena(a, b);

            // 1. Tagliola ai piedi di A: c'e, e A che ci sta sopra non la fa scattare.
            Atteso("Tagliola", Prova(AbilityId.HunterSnareTrap), ErrorCode.None);
            Aspetta(() => Visti(EntityType.Snare).Any(e => Dist(e.X, e.Z, PX, PZ) < 0.6f), 3);
            Pausa(1.0);
            var t1 = Visti(EntityType.Snare);
            Console.WriteLine($"  tagliole viste dopo 1 s con A sopra: {Dove(t1)}");
            if (!t1.Any(e => Dist(e.X, e.Z, PX, PZ) < 0.6f)) Male("la tagliola deve stare ai piedi di A, e A non la deve far scattare");
            if (t1.Count > 0 && !(t1[0].Extra0 > 50f && t1[0].Extra0 <= 60f)) Male("la tagliola deve durare 60 s");

            // 2. Una seconda tagliola, 3 m piu in la: la prima sparisce.
            Tp(a, PX - 3f, PZ);
            Atteso("seconda Tagliola", Prova(AbilityId.HunterSnareTrap), ErrorCode.None);
            Aspetta(() => { var l = Visti(EntityType.Snare); return l.Count == 1 && Dist(l[0].X, l[0].Z, PX - 3f, PZ) < 0.6f; }, 3);
            var t2 = Visti(EntityType.Snare);
            Console.WriteLine($"  tagliole viste dopo la seconda: {Dove(t2)}");
            if (t2.Count != 1 || Dist(t2[0].X, t2[0].Z, PX - 3f, PZ) >= 0.6f) Male("con la seconda tagliola deve restare solo quella nuova");

            // 3. A si sposta; B (nemico) ci passa sopra: resta immobile e la tagliola si consuma.
            Tp(a, PX + 3f, PZ);
            Tp(b, PX - 3f, PZ);
            bool presa = Aspetta(() => Visti(EntityType.Snare).Count == 0, 3);
            string stB = Effetto(a, $"stato {b.Id}");
            Console.WriteLine($"  B sulla tagliola: {stB}; tagliola consumata: {(presa ? "si" : "no")}");
            if (!presa) Male("la tagliola presa da B deve sparire");
            if (!stB.Contains("immobile")) Male("B preso dalla tagliola deve essere immobile");
            var p0 = Pos(stB);
            b.Cammina(1f, 0f, 0.5);
            var p1 = Pos(Effetto(a, $"stato {b.Id}"));
            float mosso = Dist(p0.X, p0.Z, p1.X, p1.Z);
            Console.WriteLine($"  B prova a camminare 0,5 s: si sposta {mosso:F2} m (atteso 0)");
            if (float.IsNaN(mosso) || mosso > 0.1f) Male("B immobile non deve muoversi");
            Effetto(a, $"azzera {b.Id}");

            // 4. Esca: un lupo a 2 m da A; l'esca 3 m dietro A (guardando verso
            //    -X). A senza segno di prova: il lupo va dall'esca e non morde A
            //    finche l'esca dura; finita, morde.
            Tp(b, PX + 40f, PZ);
            Tp(a, PX, PZ);
            Piena(a);
            var lupiPrima = a.IdVisti(EntityType.Wolf);   // il nuovo e quello mai visto (P6)
            a.Admin("spawn wolf");
            EntityState lupo = null;
            Aspetta(() => (lupo = a.PiuVicina(EntityType.Wolf, PX + 2f, PZ, lupiPrima)) != null && Dist(lupo.X, lupo.Z, PX + 2f, PZ) < 1f, 5);
            if (lupo == null || Dist(lupo.X, lupo.Z, PX + 2f, PZ) >= 1f) { Male("il lupo d'ufficio non e' comparso accanto ad A"); return false; }
            idLupo = lupo.EntityId;
            Atteso("Esca", Prova(AbilityId.HunterDecoy, yaw: 270f), ErrorCode.None);
            a.ChiediAdmin("segnoprova no", "segno di prova: ");
            var esche = Visti(EntityType.Lure);
            Console.WriteLine($"  esche viste: {Dove(esche)} (attesa a ({PX - 3f}, {PZ}))");
            if (esche.Count != 1 || Dist(esche[0].X, esche[0].Z, PX - 3f, PZ) > 0.6f) Male("l'esca deve stare 3 m davanti ad A");
            float prima = Vita(a);
            bool arrivato = Aspetta(() =>
            {
                EntityState l; lock (a.Mondo) a.Mondo.TryGetValue(idLupo, out l);
                return l != null && Dist(l.X, l.Z, PX - 3f, PZ) < 2.1f;
            }, 3);
            Pausa(1.5);
            float persoConEsca = prima - Vita(a);
            Console.WriteLine($"  il lupo arriva all'esca: {(arrivato ? "si" : "no")}; A senza segno perde {persoConEsca} mentre l'esca dura (atteso 0)");
            if (!arrivato) Male("il lupo adescato deve andare dall'esca");
            if (persoConEsca != 0f) Male("il lupo adescato non deve mordere A");
            bool finita = Aspetta(() => Visti(EntityType.Lure).Count == 0, 5);
            bool morde = Aspetta(() => Vita(a) < prima, 6);
            Console.WriteLine($"  esca finita: {(finita ? "si" : "no")}; poi il lupo morde A: {(morde ? "si" : "no")}");
            if (!finita) Male("l'esca deve sparire dopo 5 s");
            if (!morde) Male("finita l'esca il lupo deve tornare a mordere");
        }
        finally
        {
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            if (idLupo != 0) a.Admin($"remove {idLupo}");
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: la Tagliola tiene fermo il nemico che ci passa, l'Esca porta via le creature finche dura");
        return ok;
    }

    /// <summary>
    /// A14j4: l'invisibilita lato server. A e il Cacciatore (fazione 1), B il
    /// nemico che diventa invisibile col comando di prova (fazione 2), C
    /// l'alleato di B (fazione 2), dietro ad A. Chi e invisibile non arriva
    /// ad A, arriva a C e a se stesso col bit Invisible; A non lo puo mirare
    /// (Rete rifiutata); col Fiuto lo vede e lo mira; svelato (come dal
    /// Marchio) lo vedono tutti; la Caccia lo fa vedere al Cacciatore;
    /// colpire rompe l'invisibilita, e muoversi rompe quella di Nascondersi;
    /// la tagliola di A non arriva a B.
    /// </summary>
    public static bool Invisibilita(string tokenA, string tokenB, string tokenC, string host, int port)
    {
        Console.WriteLine("--- invisibilita: chi e invisibile non arriva ai nemici");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        using var c = new Sonda(tokenC, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta() || !c.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); c.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        uint idComando = 760;
        CommandResultMsg Prova(AbilityId id, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        static bool ColBit(EntityState e) => e != null && (e.Flags & PlayerFlags.Invisible) != 0;
        static string Come(EntityState e) => e == null ? "non arriva" : ColBit(e) ? "arriva, invisibile" : "arriva, visibile";
        // A vede B adesso?
        bool AVedeB() => a.Vede(b.Id);
        // Le tagliole che una sonda riceve adesso entro 15 m dal punto di prova.
        int Tagliole(Sonda s)
        {
            lock (s.Mondo) return s.Mondo.Values.Count(e => e.Type == EntityType.Snare && !s.Spariti.Contains(e.EntityId)
                                                         && Dist(e.X, e.Z, PX, PZ) < 15f);
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2"); c.Admin("setfaction 2");
            foreach (var s in new[] { a, b, c }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
            // B 6 m davanti ad A (A guarda verso +X); C 4 m dietro ad A, fuori
            // dal tiro della Rete.
            Tp(a, PX, PZ); Tp(b, PX + 6f, PZ); Tp(c, PX - 4f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe cacciatore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca cacciatore");
            if (!Aspetta(AVedeB, 3)) Male("A deve vedere B prima della prova");

            // 1. B invisibile: ad A (nemico) non arriva piu; a C (alleato) e a B
            //    stesso si, col bit.
            Console.WriteLine($"  B invisibile: {Effetto(a, $"invisibile 60 {b.Id}")}");
            bool sparito = Aspetta(() => !AVedeB(), 3);
            Aspetta(() => ColBit(c.Visto(b.Id)) && ColBit(b.Visto(b.Id)), 2);
            Console.WriteLine($"  B per A: {Come(a.Visto(b.Id))}; per C: {Come(c.Visto(b.Id))}; per se stesso: {Come(b.Visto(b.Id))}");
            if (!sparito) Male("B invisibile non deve piu arrivare ad A, che e nemico");
            if (!ColBit(c.Visto(b.Id))) Male("B invisibile deve arrivare a C, alleato, col bit Invisible");
            if (!ColBit(b.Visto(b.Id))) Male("B invisibile deve vedersi, col bit Invisible");

            // 2. Chi non si vede non si mira: la Rete su B a 6 m non parte.
            Atteso("Rete su B invisibile", Prova(AbilityId.HunterNet), ErrorCode.AbilityNotUsable);

            // 3. Fiuto: A vede B (entro 30 m) e lo mira; finito il Fiuto, B sparisce di nuovo.
            Atteso("Fiuto", Prova(AbilityId.HunterScent), ErrorCode.None);
            bool fiutato = Aspetta(() => ColBit(a.Visto(b.Id)), 3);
            Console.WriteLine($"  B per A col Fiuto: {Come(a.Visto(b.Id))}; A: {Effetto(a, "stato")}");
            if (!fiutato) Male("col Fiuto A deve vedere B invisibile, col bit");
            Atteso("Rete su B col Fiuto", Prova(AbilityId.HunterNet), ErrorCode.None);
            Effetto(a, "azzera");
            if (!Aspetta(() => !AVedeB(), 3)) Male("finito il Fiuto B invisibile non deve piu arrivare ad A");

            // 4. Svelato (quello che fa il Marchio del cacciatore): A lo rivede; poi no.
            Effetto(a, $"svela 2 {b.Id}");
            bool svelato = Aspetta(AVedeB, 2);
            Console.WriteLine($"  B svelato per A: {Come(a.Visto(b.Id))}");
            if (!svelato) Male("B svelato deve arrivare ad A anche se invisibile");
            if (!Aspetta(() => !AVedeB(), 4)) Male("finito lo svelato B invisibile non deve piu arrivare ad A");

            // 5. Caccia: A caccia B quando si vede, poi B torna invisibile: A lo vede lo stesso.
            Effetto(a, $"azzera {b.Id}");
            Aspetta(AVedeB, 3);
            Atteso("Caccia su B", Prova(AbilityId.HunterHunt), ErrorCode.None);
            Effetto(a, $"invisibile 60 {b.Id}");
            Pausa(1.0);
            Console.WriteLine($"  B cacciato e invisibile, per A: {Come(a.Visto(b.Id))}");
            if (!ColBit(a.Visto(b.Id))) Male("A che caccia B lo deve vedere anche invisibile");
            Effetto(a, "azzera");
            if (!Aspetta(() => !AVedeB(), 3)) Male("finita la Caccia B invisibile non deve piu arrivare ad A");

            // 6. Colpire rompe l'invisibilita: B a 1 m da A tira un pugno.
            Tp(b, PX + 1f, PZ);
            b.Colpisci(0.6);
            bool rotta = Aspetta(() => a.Visto(b.Id) is EntityState e && !ColBit(e), 3);
            Console.WriteLine($"  B colpisce A: per A {Come(a.Visto(b.Id))}; B: {Effetto(a, $"stato {b.Id}")}");
            if (!rotta) Male("colpendo B deve tornare visibile");

            // 7. Nascondersi: B fermo resta nascosto, appena cammina torna visibile.
            Effetto(a, $"nascondi 60 {b.Id}");
            bool nascosto = Aspetta(() => !AVedeB(), 3);
            Pausa(0.5);
            nascosto &= !AVedeB();
            b.Cammina(1f, 0f, 0.3);
            bool mosso = Aspetta(() => a.Visto(b.Id) is EntityState e && !ColBit(e), 3);
            Console.WriteLine($"  B nascosto e fermo: per A {(nascosto ? "non arriva" : "arriva")}; poi cammina: per A {Come(a.Visto(b.Id))}");
            if (!nascosto) Male("B nascosto e fermo non deve arrivare ad A");
            if (!mosso) Male("B nascosto che cammina deve tornare visibile");

            // 8. La tagliola di A non arriva a B, nemico; ad A si.
            Effetto(a, $"azzera {b.Id}");
            Tp(b, PX + 6f, PZ);
            Tp(a, PX, PZ);
            Atteso("Tagliola", Prova(AbilityId.HunterSnareTrap), ErrorCode.None);
            Aspetta(() => Tagliole(a) > 0, 3);
            Pausa(0.5);
            Console.WriteLine($"  tagliole: A ne riceve {Tagliole(a)}, B {Tagliole(b)}, C {Tagliole(c)}");
            if (Tagliole(a) != 1) Male("A deve ricevere la sua tagliola");
            if (Tagliole(b) != 0 || Tagliole(c) != 0) Male("la tagliola di A non deve arrivare ai nemici");
        }
        finally
        {
            foreach (var s in new[] { a, b, c }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: chi e invisibile non arriva ai nemici; Fiuto, svelato e Caccia lo mostrano; colpire e muoversi lo rompono");
        return ok;
    }

    /// <summary>
    /// A14j5a: le attive dell'Esploratore senza oggetti nel mondo. A e
    /// l'Esploratore (fazione 1, spada di pietra: il suo colpo fa 22), B il
    /// nemico (fazione 2) accanto. Corsa, Rotolata (toglie il rallentamento),
    /// Balzo nell'ombra (al punto, e al piu 20 m), Nascondersi (camminare lo
    /// rompe), Invisibilita (camminare no; il colpo che la rompe fa +50%),
    /// poi con un lupo fermo a distanza e A senza segno di prova: il lupo lo
    /// caccia a 10 m, col Passo silenzioso no; a 5 m si; Sparire, da storditi,
    /// toglie stordimento e rallentamento e il lupo lo perde.
    /// </summary>
    public static bool Esploratore(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- esploratore: Corsa, Rotolata, Balzo nell'ombra, Nascondersi, Invisibilita, Passo silenzioso, Sparire");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDiA() => Effetto(a, "stato");
        string StatoDi(ulong id) => Effetto(a, $"stato {id}");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        static string Campo(string riga, string nome)
        {
            int i = riga.IndexOf(" " + nome + "=", StringComparison.Ordinal);
            if (i < 0) return "";
            i += nome.Length + 2;
            int f = riga.IndexOf(' ', i);
            return f < 0 ? riga[i..] : riga[i..f];
        }
        uint idComando = 820;
        CommandResultMsg Prova(AbilityId id, float yaw = 90f, float tx = 0f, float tz = 0f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw, TargetX = tx, TargetZ = tz }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Vicino(string cosa, string riga, float x, float z)
        {
            var (px, pz) = Pos(riga);
            Console.WriteLine($"  {cosa}: A a ({px:F2}, {pz:F2}) (atteso {x:F2}, {z:F2})");
            if (float.IsNaN(px) || Dist(px, pz, x, z) > 0.4f) Male($"{cosa}: A doveva arrivare a ({x:F2}, {z:F2})");
        }
        // Un attacco base di A sul piu vicino: quanto perde B.
        float ColpoDiA()
        {
            Piena(b);
            float prima = Vita(b);
            a.Colpisci(0.1);
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(b);
        }
        bool BVedeA() => b.Vede(a.Id);
        ulong lupo = 0;

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe esploratore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca esploratore");
            Pausa(0.4);
            Piena(a, b);
            if (!Aspetta(BVedeA, 3)) Male("B deve vedere A prima della prova");

            // 0. Senza niente il colpo di spada di A fa 22.
            Controlla("colpo di A su B senza niente", ColpoDiA(), 22f);

            // 1. Corsa: +25% velocita.
            Atteso("Corsa", Prova(AbilityId.ExplorerSprint), ErrorCode.None);
            Contiene("Corsa, A", StatoDiA(), "MoveSpeed +25%");
            Effetto(a, "azzera");

            // 2. Rotolata: rallentato del 50%, guardando verso -X rotola 5 m
            //    (lontano da B) e il rallentamento va via.
            Effetto(a, "rallenta 50 10");
            Atteso("Rotolata", Prova(AbilityId.ExplorerRoll, yaw: -90f), ErrorCode.None);
            string st = StatoDiA();
            Vicino("Rotolata", st, PX - 5f, PZ);
            Contiene("Rotolata, A", st, "rallentato", deve: false);
            Tp(a, PX, PZ);

            // 3. Balzo nell'ombra: al punto del comando, 12 m verso +Z; un punto a
            //    30 m verso -Z si ferma a 20 m.
            Atteso("Balzo nell'ombra a 12 m", Prova(AbilityId.ExplorerShadowLeap, tx: PX, tz: PZ + 12f), ErrorCode.None);
            Vicino("Balzo nell'ombra a 12 m", StatoDiA(), PX, PZ + 12f);
            Tp(a, PX, PZ);
            Atteso("Balzo nell'ombra a 30 m", Prova(AbilityId.ExplorerShadowLeap, tx: PX, tz: PZ - 30f), ErrorCode.None);
            Vicino("Balzo nell'ombra a 30 m", StatoDiA(), PX, PZ - 20f);
            Tp(a, PX, PZ);
            Aspetta(BVedeA, 3);

            // 4. Nascondersi: B non vede piu A; A cammina e torna visibile.
            Atteso("Nascondersi", Prova(AbilityId.ExplorerHide), ErrorCode.None);
            bool nascosto = Aspetta(() => !BVedeA(), 3);
            Pausa(0.5);
            nascosto &= !BVedeA();
            a.Cammina(-1f, 0f, 0.3);
            bool visto = Aspetta(BVedeA, 3);
            Console.WriteLine($"  Nascondersi: per B A {(nascosto ? "sparisce" : "resta")}; camminando {(visto ? "torna" : "non torna")}");
            if (!nascosto) Male("con Nascondersi A non deve arrivare a B, nemico");
            if (!visto) Male("con Nascondersi A deve tornare visibile camminando");
            Effetto(a, "azzera");
            Tp(a, PX, PZ);
            Aspetta(BVedeA, 3);

            // 5. Invisibilita: camminando resta invisibile; il colpo la rompe e
            //    fa +50% (33); quello dopo 22.
            Atteso("Invisibilita", Prova(AbilityId.ExplorerInvisibility), ErrorCode.None);
            Contiene("Invisibilita, A", StatoDiA(), "colpo+50");
            bool invisibile = Aspetta(() => !BVedeA(), 3);
            a.Cammina(-1f, 0f, 0.3);
            Pausa(0.3);
            invisibile &= !BVedeA();
            Console.WriteLine($"  Invisibilita: per B A {(invisibile ? "non arriva, anche camminando" : "arriva")}");
            if (!invisibile) Male("con l'Invisibilita A non deve arrivare a B, nemmeno camminando");
            Tp(a, PX, PZ);
            Controlla("colpo di A che rompe l'Invisibilita", ColpoDiA(), 33f);
            if (!Aspetta(BVedeA, 3)) Male("colpendo, A deve tornare visibile");
            Controlla("il colpo dopo", ColpoDiA(), 22f);

            // 6. Un lupo fermo (nato quando A ha ancora il segno di prova).
            //    Senza segno, a 10 m il lupo caccia A; col Passo silenzioso no.
            Tp(b, PX + 1.5f, PZ + 3f);
            float lx = a.X + 2f, lz = a.Z;
            a.Admin("spawn wolf");
            EntityState l = null;
            Aspetta(() =>
            {
                lock (a.Mondo) l = a.Mondo.Values.FirstOrDefault(e => e.Type == EntityType.Wolf && Dist(e.X, e.Z, lx, lz) < 2.5f);
                return l != null;
            }, 5);
            if (l == null) { Male("'spawn wolf' non ha fatto nascere un lupo accanto ad A"); return false; }
            lupo = l.EntityId;
            Effetto(a, $"immobile 60 {lupo}");
            Pausa(0.2);
            var (wx, wz) = Pos(StatoDi(lupo));
            Tp(a, wx - 10f, wz);
            a.ChiediAdmin("segnoprova no", "segno di prova: ");
            bool caccia10 = Aspetta(() => Campo(StatoDi(lupo), "caccia") == a.Id.ToString(), 3);
            Console.WriteLine($"  lupo a 10 m da A senza segno: {StatoDi(lupo)}");
            if (!caccia10) Male("a 10 m il lupo deve cacciare A");
            Atteso("Passo silenzioso", Prova(AbilityId.ExplorerSilentStep), ErrorCode.None);
            Contiene("Passo silenzioso, A", StatoDiA(), "silenzioso50");
            bool perso10 = Aspetta(() => Campo(StatoDi(lupo), "caccia") == "0", 2);
            Console.WriteLine($"  lupo a 10 m col Passo silenzioso: {StatoDi(lupo)}");
            if (!perso10) Male("col Passo silenzioso a 10 m il lupo non deve cacciare A (lo nota a 7,5 m)");

            // 7. A 5 m il lupo caccia anche col Passo silenzioso; A stordito e
            //    rallentato usa Sparire: via tutti e due, e il lupo lo perde.
            Tp(a, wx - 5f, wz);
            bool caccia5 = Aspetta(() => Campo(StatoDi(lupo), "caccia") == a.Id.ToString(), 3);
            Console.WriteLine($"  lupo a 5 m col Passo silenzioso: {StatoDi(lupo)}");
            if (!caccia5) Male("a 5 m il lupo deve cacciare A anche col Passo silenzioso");
            Effetto(a, "stordisci 6");
            Effetto(a, "rallenta 50 10");
            Atteso("Sparire da stordito", Prova(AbilityId.ExplorerVanish), ErrorCode.None);
            st = StatoDiA();
            Contiene("Sparire, A", st, "sparito");
            if (st.Contains("stordito") || st.Contains("rallentato")) Male("Sparire deve togliere stordimento e rallentamento");
            bool perso5 = Aspetta(() => Campo(StatoDi(lupo), "caccia") == "0", 2);
            Pausa(1.0);
            perso5 &= Campo(StatoDi(lupo), "caccia") == "0";
            Console.WriteLine($"  lupo a 5 m dopo Sparire: {StatoDi(lupo)}; per B A {(BVedeA() ? "arriva" : "non arriva")}");
            if (!perso5) Male("con Sparire il lupo deve perdere A");
            if (BVedeA()) Male("con Sparire A non deve arrivare a B, nemico");
        }
        finally
        {
            if (lupo != 0) a.Admin($"remove {lupo}");
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Corsa, Rotolata, Balzo nell'ombra, Nascondersi, Invisibilita, Passo silenzioso e Sparire fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j5b1: Fumo e Sosia dell'Esploratore, oggetti nel mondo. A e
    /// l'Esploratore (fazione 1), B il nemico (fazione 2). Fumo: la nube nasce
    /// ai piedi di A (4 m, 5 s); B fuori non vede piu A, B dentro lo vede ed e
    /// rallentato; finita la nube B fuori rivede A. Sosia: con un lupo a 2 m e
    /// A senza segno di prova, la copia nasce ai piedi di A, A e invisibile, il
    /// lupo va dalla copia e non morde A finche dura; finita, caccia A.
    /// </summary>
    public static bool FumoESosia(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- fumo e sosia: la nube nasconde e rallenta, la copia attira le creature");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        static string Campo(string riga, string nome)
        {
            int i = riga.IndexOf(" " + nome + "=", StringComparison.Ordinal);
            if (i < 0) return "";
            i += nome.Length + 2;
            int f = riga.IndexOf(' ', i);
            return f < 0 ? riga[i..] : riga[i..f];
        }
        uint idComando = 900;
        CommandResultMsg Prova(AbilityId id, float yaw = 90f)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = yaw }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        // Gli oggetti di un tipo che A vede entro 15 m dal punto di prova.
        List<EntityState> Visti(EntityType tipo)
        {
            lock (a.Mondo) return a.Mondo.Values.Where(e => e.Type == tipo && !a.Spariti.Contains(e.EntityId)
                                                          && Dist(e.X, e.Z, PX, PZ) < 15f).ToList();
        }
        string Dove(List<EntityState> l) => l.Count == 0 ? "nessuno" : string.Join(" ", l.Select(e => $"({e.X:F1}, {e.Z:F1}) {e.Extra0}s r{e.Extra1}"));
        bool BVedeA() => b.Vede(a.Id);
        ulong idLupo = 0;
        string corpoPrima = null;

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
            Tp(a, PX, PZ); Tp(b, PX + 8f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe esploratore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca esploratore");
            Pausa(0.4);
            Piena(a, b);
            if (!Aspetta(BVedeA, 3)) Male("B deve vedere A prima della prova");

            // 1. Fumo ai piedi di A, 4 m: B a 8 m, fuori, non vede piu A.
            Atteso("Fumo", Prova(AbilityId.ExplorerSmoke), ErrorCode.None);
            Aspetta(() => Visti(EntityType.Smoke).Count > 0, 3);
            var fumi = Visti(EntityType.Smoke);
            Console.WriteLine($"  fumo visto da A: {Dove(fumi)} (atteso a ({PX}, {PZ}), r4, 5 s)");
            if (fumi.Count != 1 || Dist(fumi[0].X, fumi[0].Z, PX, PZ) > 0.6f) Male("il fumo deve nascere ai piedi di A");
            else if (fumi[0].Extra1 != 4 || fumi[0].Extra0 > 5f || fumi[0].Extra0 < 3f) Male("il fumo deve avere 4 m di raggio e durare 5 s");
            bool nascosto = Aspetta(() => !BVedeA(), 2);
            Console.WriteLine($"  B fuori dal fumo: A {(nascosto ? "non arriva" : "arriva")}");
            if (!nascosto) Male("con A nel suo fumo, B fuori non lo deve vedere");

            // 2. B entra nel fumo: vede A ed e rallentato.
            Tp(b, PX + 2f, PZ);
            bool dentro = Aspetta(BVedeA, 2);
            bool lento = Aspetta(() => Effetto(a, $"stato {b.Id}").Contains("rallentato"), 2);
            Console.WriteLine($"  B dentro il fumo: A {(dentro ? "arriva" : "non arriva")}; B: {Effetto(a, $"stato {b.Id}")}");
            if (!dentro) Male("B dentro lo stesso fumo deve vedere A");
            if (!lento) Male("B dentro il fumo di A deve essere rallentato");

            // 3. B esce; finita la nube il fumo sparisce e B rivede A.
            Tp(b, PX + 8f, PZ);
            bool finito = Aspetta(() => Visti(EntityType.Smoke).Count == 0, 6);
            bool rivisto = Aspetta(BVedeA, 2);
            Console.WriteLine($"  fumo finito: {(finito ? "sparito" : "ancora li")}; B fuori: A {(rivisto ? "arriva" : "non arriva")}");
            if (!finito) Male("il fumo deve sparire dopo 5 s");
            if (!rivisto) Male("finito il fumo B deve rivedere A");
            Effetto(a, $"azzera {b.Id}");

            // 4. Sosia: un lupo a 2 m da A. Copia ai piedi di A, A invisibile;
            //    A senza segno di prova si sposta di 6 m: il lupo va dalla copia
            //    e non morde A finche dura, poi caccia A.
            Tp(b, PX + 40f, PZ);
            Tp(a, PX, PZ);
            Piena(a);
            // Il sosia ha il corpo di chi lo fa (G15c2b): A per la prova e donna.
            Pausa(0.15); corpoPrima = a.ChiediAdmin("corpo", "corpo: ");
            Pausa(0.15); a.ChiediAdmin("corpo donna", "corpo: ");
            var lupiPrima = a.IdVisti(EntityType.Wolf);   // il nuovo e quello mai visto (P6)
            a.Admin("spawn wolf");
            EntityState lupo = null;
            Aspetta(() => (lupo = a.PiuVicina(EntityType.Wolf, PX + 2f, PZ, lupiPrima)) != null && Dist(lupo.X, lupo.Z, PX + 2f, PZ) < 1f, 5);
            if (lupo == null || Dist(lupo.X, lupo.Z, PX + 2f, PZ) >= 1f) { Male("il lupo d'ufficio non e' comparso accanto ad A"); return false; }
            idLupo = lupo.EntityId;
            Atteso("Sosia", Prova(AbilityId.ExplorerDouble), ErrorCode.None);
            string stA = Effetto(a, "stato");
            Console.WriteLine($"  A dopo il Sosia: {stA}");
            if (!stA.Contains("invisibile")) Male("col Sosia A deve essere invisibile");
            a.ChiediAdmin("segnoprova no", "segno di prova: ");
            Aspetta(() => Visti(EntityType.Decoy).Count > 0, 2);
            var copie = Visti(EntityType.Decoy);
            Console.WriteLine($"  sosia visti da A: {Dove(copie)} (atteso a ({PX}, {PZ}))");
            if (copie.Count != 1 || Dist(copie[0].X, copie[0].Z, PX, PZ) > 0.6f) Male("il sosia deve nascere ai piedi di A");
            else
            {
                bool donna = (copie[0].Flags & PlayerFlags.Female) != 0;
                Console.WriteLine($"  corpo del sosia di A (donna): {(donna ? "donna" : "uomo")}");
                if (!donna) Male("il sosia di una donna deve avere il bit Female");
                // G15d: sopra la copia la vita del padrone (Extra1), come sopra di lui.
                int vitaCopia = copie[0].Extra1, vitaA = (int)MathF.Round(Vita(a));
                Console.WriteLine($"  vita sul sosia di A: {vitaCopia} (A ne ha {vitaA})");
                if (vitaCopia != vitaA) Male("il sosia deve portare la vita di chi l'ha fatto");
            }
            Tp(a, PX - 6f, PZ);
            float vitaPrima = Vita(a);
            Pausa(2.5);
            string stLupo = Effetto(a, $"stato {idLupo}");
            Console.WriteLine($"  lupo durante il sosia: {stLupo}; vita di A {vitaPrima} -> {Vita(a)}");
            if (Vita(a) < vitaPrima) Male("finche c'e il sosia il lupo non deve mordere A");
            if (Campo(stLupo, "caccia") == a.Id.ToString()) Male("finche c'e il sosia il lupo non deve cacciare A");
            bool copiaFinita = Aspetta(() => Visti(EntityType.Decoy).Count == 0, 4);
            bool caccia = Aspetta(() => Campo(Effetto(a, $"stato {idLupo}"), "caccia") == a.Id.ToString(), 4);
            Console.WriteLine($"  sosia finito: {(copiaFinita ? "sparito" : "ancora li")}; lupo: {Effetto(a, $"stato {idLupo}")}");
            if (!copiaFinita) Male("il sosia deve sparire dopo 5 s");
            if (!caccia) Male("finito il sosia il lupo deve cacciare A");
        }
        finally
        {
            if (idLupo != 0) a.Admin($"remove {idLupo}");
            if (corpoPrima != null)
            {
                // "corpo: Female" e simili: si rimette com'era prima della prova
                string era = corpoPrima.Contains("Female") ? "donna" : corpoPrima.Contains("Male") ? "uomo" : "nessuno";
                Pausa(0.15); a.ChiediAdmin("corpo " + era, "corpo: ");
            }
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: il fumo nasconde chi e dentro a chi e fuori e rallenta i nemici; il sosia attira le creature e rende invisibili");
        return ok;
    }

    /// <summary>
    /// A14j5b2: l'Occhio d'aquila dell'Esploratore. A e l'Esploratore
    /// (fazione 1), B il nemico (fazione 2) a 8 m. La minimappa del client
    /// mostra i nemici solo finche nello stato di A c'e il bit
    /// PlayerFlags.EagleEye: qui si guarda il bit. Prima dell'uso non c'e;
    /// dopo l'uso c'e nello stato che A riceve di se, non in quello che B
    /// riceve di A; sparisce da solo dopo 6 s; "effetto azzera" lo toglie.
    /// </summary>
    public static bool OcchioDAquila(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- occhio d'aquila: i nemici sulla mappa per 6 s, il bit solo a chi lo usa");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        // Il bit dell'Occhio nello stato di A visto da chi.
        bool? Bit(Sonda chi)
        {
            lock (chi.Mondo)
                return chi.Mondo.TryGetValue(a.Id, out var e) ? (e.Flags & PlayerFlags.EagleEye) != 0 : null;
        }
        static string Come(bool? bit) => bit == null ? "non arriva" : bit.Value ? "col bit" : "senza bit";
        uint idComando = 950;
        CommandResultMsg Prova(AbilityId id)
        {
            uint idSlot = idComando++, idUso = idComando++;
            Pausa(0.15);
            a.Comando(idSlot, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(idSlot)) != null, 5);
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            Pausa(0.15);
            a.Comando(idUso, CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = 90f }));
            r = null;
            Aspetta(() => (r = a.Esito(idUso)) != null, 5);
            return r;
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
            Tp(a, PX, PZ); Tp(b, PX + 8f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe esploratore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca esploratore");
            Pausa(0.5);

            // 1. Prima dell'uso: nessun bit, ne per A ne per B.
            Aspetta(() => Bit(a) != null && Bit(b) != null, 3);
            Console.WriteLine($"  prima: A di se {Come(Bit(a))}, B di A {Come(Bit(b))}");
            if (Bit(a) != false) Male("prima dell'Occhio d'aquila A non deve avere il bit");
            if (Bit(b) != false) Male("prima dell'Occhio d'aquila B deve vedere A senza il bit");

            // 2. L'uso parte; il bit arriva ad A, non a B.
            var r = Prova(AbilityId.ExplorerEagleEye);
            Console.WriteLine($"  Occhio d'aquila: {Visto(r)}");
            if (r == null || !r.Success) { Male("l'Occhio d'aquila deve partire"); return false; }
            var orologio = System.Diagnostics.Stopwatch.StartNew();
            bool acceso = Aspetta(() => Bit(a) == true, 2);
            Pausa(0.3);
            string st = Effetto(a, "stato");
            Console.WriteLine($"  dopo: A di se {Come(Bit(a))}, B di A {Come(Bit(b))}; {st}");
            if (!acceso) Male("con l'Occhio d'aquila A deve ricevere il bit nel proprio stato");
            if (Bit(b) == true) Male("il bit dell'Occhio d'aquila non deve arrivare ad altri");
            if (!st.Contains("occhio")) Male("\"effetto stato\" deve mostrare l'Occhio d'aquila");

            // 3. Dopo 6 s il bit sparisce da solo.
            bool spento = Aspetta(() => Bit(a) == false, 9);
            double secondi = orologio.Elapsed.TotalSeconds;
            Console.WriteLine($"  il bit sparisce dopo {secondi:F1} s (atteso circa 6)");
            if (!spento) Male("il bit dell'Occhio d'aquila deve sparire dopo 6 s");
            else if (secondi < 5f || secondi > 7.5f) Male($"l'Occhio d'aquila deve durare circa 6 s, non {secondi:F1}");

            // 4. "effetto azzera" lo toglie subito.
            r = Prova(AbilityId.ExplorerEagleEye);
            bool riacceso = Aspetta(() => Bit(a) == true, 2);
            Effetto(a, "azzera");
            bool azzerato = Aspetta(() => Bit(a) == false, 2);
            Console.WriteLine($"  di nuovo: {Visto(r)}, {(riacceso ? "col bit" : "senza bit")}; dopo \"effetto azzera\" {(azzerato ? "senza bit" : "ancora col bit")}");
            if (!riacceso) Male("il secondo Occhio d'aquila deve rimettere il bit");
            if (!azzerato) Male("\"effetto azzera\" deve togliere l'Occhio d'aquila");
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: l'Occhio d'aquila accende il bit della minimappa per 6 s, solo per chi lo usa");
        return ok;
    }

    /// <summary>
    /// A14j3c: le passive del Cacciatore con un effetto loro. A e il Cacciatore
    /// (fazione 1, spada di pietra: il suo colpo fa 22), B il nemico (fazione
    /// 2). Una passiva alla volta nello slot passivo 0, l'altro vuoto: Letale,
    /// Ritmo, Colpo critico, Inseguitore, Tiro lungo (con la Freccia
    /// azzoppante, gittata 20 m), Scuoiatore (pelli di un lupo ucciso col
    /// danno nel tempo).
    /// </summary>
    public static bool PassiveDelCacciatore(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- passive del cacciatore: Letale, Ritmo, Colpo critico, Inseguitore, Tiro lungo, Scuoiatore");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Imposta(Sonda s, int hp)
        {
            s.Admin($"sethp {hp}");
            Aspetta(() => Vita(s) == Math.Min(hp, 100), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        uint idComando = 760;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        void Passiva(AbilityId id)
        {
            foreach (var (slot, ab) in new[] { ((byte)0, id), ((byte)1, AbilityId.None) })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = ab }));
                if (r == null || !r.Success) Male($"{(ab == AbilityId.None ? "svuotare" : ab.ToString())} nello slot passivo {slot}: {Visto(r)}");
            }
            Effetto(a, "azzera");   // si riparte senza serie, accumuli, ultimo colpito
            Pausa(0.3);
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (!riga.Contains(pezzo)) Male($"{cosa}: manca '{pezzo}'");
        }
        // Un attacco base di A sul piu vicino: quanto perde B (che parte da vita).
        float ColpoDiA(int vita = 1000)
        {
            Imposta(b, vita);
            float prima = Vita(b);
            a.Colpisci(0.1);
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.3);
            return prima - Vita(b);
        }
        // Quanto cammina A verso +X in 1 s (dentro i 3 s dell'Inseguitore).
        float Passo()
        {
            var p0 = Pos(StatoDi(a));
            a.Cammina(1f, 0f, 1.0);
            Pausa(0.2);
            var p1 = Pos(StatoDi(a));
            return Dist(p0.X, p0.Z, p1.X, p1.Z);
        }
        // Un lupo accanto ad A, ucciso dal danno nel tempo di A: quante pelli prende A.
        // Il lupo nuovo e quello con un id mai visto prima: il primo lupo, morto
        // o rinato alla sua tana, sta nello stesso punto (backlog P6).
        var lupi = new List<ulong>();
        int PelliDaUnLupo()
        {
            var lupiPrima = a.IdVisti(EntityType.Wolf);
            a.Admin("spawn wolf");
            EntityState lupo = null;
            Aspetta(() => (lupo = a.PiuVicina(EntityType.Wolf, PX, PZ, lupiPrima)) != null
                          && Dist(lupo.X, lupo.Z, PX, PZ) < 4f, 5);
            if (lupo == null || Dist(lupo.X, lupo.Z, PX, PZ) >= 4f) { Male("il lupo d'ufficio non e' comparso accanto ad A"); return -1; }
            lupi.Add(lupo.EntityId);
            Pausa(0.3);
            int prima = a.Quanti(ItemType.RawHide);
            Effetto(a, $"sanguina 1000 2 {lupo.EntityId}");
            Aspetta(() => a.Quanti(ItemType.RawHide) > prima, 5);
            Pausa(0.3);
            return a.Quanti(ItemType.RawHide) - prima;
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe cacciatore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca cacciatore");
            Pausa(0.4);

            // 0. Senza passive il colpo di A fa 22, anche su B a 40 di vita.
            Passiva(AbilityId.None);
            Controlla("colpo di A senza passive", ColpoDiA(), 22f);
            Controlla("colpo di A senza passive su B a 40", ColpoDiA(40), 22f);

            // 1. Letale: su B a 40 (sotto meta) +25%, 27,5 -> 28; a vita piena 22.
            Passiva(AbilityId.HunterLethal);
            Controlla("Letale, B a vita piena", ColpoDiA(), 22f);
            Controlla("Letale, B a 40 di vita", ColpoDiA(40), 28f);

            // 2. Ritmo: colpi di fila su B 22, 23 (+5%), 24 (+10%); dopo 3,5 s
            //    senza colpire si riparte da 22.
            Passiva(AbilityId.HunterRhythm);
            Controlla("Ritmo, primo colpo", ColpoDiA(), 22f);
            Controlla("Ritmo, secondo colpo di fila", ColpoDiA(), 23f);
            Controlla("Ritmo, terzo colpo di fila", ColpoDiA(), 24f);
            Contiene("Ritmo, A", StatoDi(a), "ritmo+10");
            Pausa(3.5);
            Controlla("Ritmo, colpo dopo 3,5 s fermi", ColpoDiA(), 22f);

            // 3. Colpo critico: dieci colpi, nove da 22 e il decimo doppio (44).
            Passiva(AbilityId.HunterCriticalHit);
            var colpi = new List<float>();
            for (int i = 0; i < 10; i++) colpi.Add(ColpoDiA());
            Console.WriteLine($"  Colpo critico, dieci colpi: {string.Join(" ", colpi)} (attesi nove da 22 e il decimo da 44)");
            if (colpi.Take(9).Any(c => c != 22f) || colpi[9] != 44f) Male("con Colpo critico il decimo attacco base deve fare il doppio, gli altri no");

            // 4. Inseguitore: A cammina verso B a 10 m; senza aver colpito, poi
            //    subito dopo aver colpito B: +15% di passo.
            Passiva(AbilityId.HunterPursuer);
            Tp(a, PX, PZ); Tp(b, PX + 10f, PZ);
            float senza = Passo();
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            ColpoDiA();
            Tp(b, PX + 10f, PZ);
            Contiene("Inseguitore, A dopo il colpo", StatoDi(a), $"insegue:{b.Id}");
            float con = Passo();
            float rapporto = senza > 0f ? con / senza : 0f;
            Console.WriteLine($"  Inseguitore, passo in 1 s: {senza:F2} m senza, {con:F2} m dopo il colpo (rapporto {rapporto:F2}, atteso circa 1,15)");
            if (!(rapporto > 1.05f && rapporto < 1.30f)) Male("con Inseguitore il passo verso chi hai colpito deve crescere del 15% circa");

            // 5. Tiro lungo: arco e frecce; la Freccia azzoppante (20 m) su B a
            //    22 m non parte senza, parte col Tiro lungo (24 m).
            Tp(a, PX, PZ); Tp(b, PX + 22f, PZ);
            Imposta(b, 1000);
            a.Admin("give Bow 1"); a.Admin("give Arrow 10");
            Aspetta(() => a.Istanze.Values.Any(v => v.Tipo == ItemType.Bow) && a.Quanti(ItemType.Arrow) >= 10, 5);
            a.Dotazione(ItemType.Bow, ItemType.None, SideItemType.None);
            a.Posizione(0);
            Pausa(0.4);
            CommandResultMsg Azzoppante()
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Bow, Slot = 0, Ability = AbilityId.BowCripplingArrow }));
                if (r == null || !r.Success) Male($"Freccia azzoppante nello slot: {Visto(r)}");
                Pausa(0.15); a.Admin("ricarica");
                var u = Comanda(CommandType.UseAbility, P(new UseAbilityCommand { Ability = AbilityId.BowCripplingArrow, Yaw = 90f }));
                Pausa(0.3);
                return u;
            }
            Passiva(AbilityId.None);
            Atteso("Freccia azzoppante su B a 22 m senza Tiro lungo", Azzoppante(), ErrorCode.AbilityNotUsable);
            Passiva(AbilityId.HunterLongShot);
            Atteso("Freccia azzoppante su B a 22 m col Tiro lungo", Azzoppante(), ErrorCode.None);

            // 6. Scuoiatore: un lupo da 2 pelli ne da 3 (+25%, arrotondato).
            Tp(b, PX + 40f, PZ); Tp(a, PX, PZ);
            Passiva(AbilityId.None);
            Controlla("pelli da un lupo senza Scuoiatore", PelliDaUnLupo(), 2f);
            Passiva(AbilityId.HunterSkinner);
            Controlla("pelli da un lupo con Scuoiatore", PelliDaUnLupo(), 3f);
        }
        finally
        {
            foreach (var id in lupi) a.Admin($"remove {id}");
            // Anche un lupo nato ma non riconosciuto: qui restava vivo e le prove
            // dopo, nello stesso punto, colpivano lui invece della sonda (P6).
            List<ulong> rimasti;
            lock (a.Mondo)
                rimasti = a.Mondo.Values.Where(e => e.Type == EntityType.Wolf && !lupi.Contains(e.EntityId)
                                                 && Dist(e.X, e.Z, PX, PZ) < 8f).Select(e => e.EntityId).ToList();
            foreach (var id in rimasti) a.Admin($"remove {id}");
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Letale, Ritmo, Colpo critico, Inseguitore, Tiro lungo e Scuoiatore fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j5c: le passive dell'Esploratore con un effetto loro. A e
    /// l'Esploratore (fazione 1, spada di pietra: il suo colpo fa 22), B il
    /// nemico (fazione 2, stessa spada). Una passiva alla volta nello slot
    /// passivo 0, l'altro vuoto: Fiato lungo, Sguscio, Imboscata, Evasione,
    /// Viandante, Ombra.
    /// </summary>
    public static bool PassiveDellEsploratore(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- passive dell'esploratore: Fiato lungo, Sguscio, Imboscata, Evasione, Viandante, Ombra");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Imposta(Sonda s, int hp)
        {
            s.Admin($"sethp {hp}");
            Aspetta(() => Vita(s) == Math.Min(hp, 100), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDiA() => Effetto(a, "stato");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        // I secondi che restano del rallentamento del percento dato, NaN se non c'e.
        static float SecondiRallentato(string riga, int percento)
        {
            string chiave = $"rallentato {percento}% ";
            int i = riga.IndexOf(chiave, StringComparison.Ordinal);
            if (i < 0) return float.NaN;
            i += chiave.Length;
            int f = riga.IndexOf('s', i);
            return f > i && float.TryParse(riga[i..f], System.Globalization.NumberStyles.Float, Inv, out var v) ? v : float.NaN;
        }
        uint idComando = 860;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        void Passiva(AbilityId id)
        {
            foreach (var (slot, ab) in new[] { ((byte)0, id), ((byte)1, AbilityId.None) })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = ab }));
                if (r == null || !r.Success) Male($"{(ab == AbilityId.None ? "svuotare" : ab.ToString())} nello slot passivo {slot}: {Visto(r)}");
            }
            Effetto(a, "azzera");   // si riparte senza accumuli e riposi
            Pausa(0.3);
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Un attacco base di chi sul piu vicino (vittima): quanto perde la vittima.
        float Colpo(Sonda chi, Sonda vittima)
        {
            Imposta(vittima, 1000);
            float prima = Vita(vittima);
            chi.Colpisci(0.1);
            Aspetta(() => Vita(vittima) < prima, 1.5);
            Pausa(0.3);
            return prima - Vita(vittima);
        }
        // Quanto cammina A verso +X in PassoSecondi s. Il server muove a
        // tick (1/30 di s) e quanti tick di cammino arrivano dipende dai tempi
        // della rete: uno in piu o in meno vale il 3% su 1 s, abbastanza per
        // far uscire il rapporto di Viandante dai limiti (P8). Su 3 s pesa un
        // terzo.
        const double PassoSecondi = 3.0;
        float Passo()
        {
            var p0 = Pos(StatoDiA());
            a.Cammina(1f, 0f, PassoSecondi);
            a.Cammina(0f, 0f, 0.1);
            Pausa(0.2);
            var p1 = Pos(StatoDiA());
            return Dist(p0.X, p0.Z, p1.X, p1.Z);
        }
        bool BVedeA() => b.Vede(a.Id);

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe esploratore", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca esploratore");
            Pausa(0.4);
            if (!Aspetta(BVedeA, 3)) Male("B deve vedere A prima della prova");

            // 0. Senza passive: il colpo di A fa 22, anche da invisibile;
            //    nessun "fiato".
            Passiva(AbilityId.None);
            Controlla("colpo di A senza passive", Colpo(a, b), 22f);
            Effetto(a, "invisibile 5");
            Controlla("colpo di A invisibile senza passive", Colpo(a, b), 22f);
            Contiene("A senza passive", StatoDiA(), "fiato", deve: false);

            // 1. Fiato lungo: il tempo fra un pasto e l'altro x1,25 (fame e
            //    sete calano del 20% piu piano).
            Passiva(AbilityId.ExplorerLongBreath);
            Contiene("Fiato lungo, A", StatoDiA(), "fiato125");

            // 2. Sguscio: un rallentamento di 4 s ne dura 2.
            Passiva(AbilityId.None);
            float senza = SecondiRallentato(Effetto(a, "rallenta 50 4"), 50);
            Effetto(a, "azzera");
            Passiva(AbilityId.ExplorerSlip);
            float con = SecondiRallentato(Effetto(a, "rallenta 50 4"), 50);
            Effetto(a, "azzera");
            Console.WriteLine($"  Sguscio, rallentamento di 4 s: {senza} s senza, {con} s con (attesi circa 4 e 2)");
            if (!(senza > 3.5f && senza <= 4f)) Male("senza Sguscio il rallentamento deve durare 4 s");
            if (!(con > 1.5f && con <= 2f)) Male("con Sguscio il rallentamento deve durare la meta");

            // 3. Imboscata: visto 22; da invisibile 22 x 1,4 = 30,8 -> 31; di
            //    nuovo invisibile subito dopo, il riposo di 5 s: 22.
            Passiva(AbilityId.ExplorerAmbush);
            Controlla("Imboscata, A visto", Colpo(a, b), 22f);
            Effetto(a, "invisibile 5");
            Controlla("Imboscata, A invisibile", Colpo(a, b), 31f);
            Contiene("Imboscata, A dopo", StatoDiA(), "imboscata-riposo");
            Effetto(a, "invisibile 5");
            Controlla("Imboscata, A invisibile subito dopo", Colpo(a, b), 22f);
            Effetto(a, "azzera");

            // 4. Evasione: sette colpi di B su A, sei da 22 e il settimo manca.
            Passiva(AbilityId.ExplorerEvasion);
            var colpi = new List<float>();
            for (int i = 0; i < 7; i++) colpi.Add(Colpo(b, a));
            Console.WriteLine($"  Evasione, sette colpi di B: {string.Join(" ", colpi)} (attesi sei da 22 e il settimo da 0)");
            if (colpi.Take(6).Any(c => c != 22f) || colpi[6] != 0f) Male("con Evasione il settimo colpo ricevuto deve mancare, gli altri no");

            // 5. Viandante: subito dopo un colpo niente; dopo 5 s senza
            //    combattere il passo +10%. Il passo normale si misura senza
            //    passiva: misurato dopo il colpo, con 3 s di cammino si
            //    arriverebbe vicino ai 5 s e Viandante potrebbe accendersi a
            //    meta misura (P8).
            Tp(b, PX, PZ + 10f);
            Passiva(AbilityId.None);
            float passoSenza = Passo();
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Passiva(AbilityId.ExplorerWayfarer);
            Colpo(a, b);
            Contiene("Viandante, A subito dopo un colpo", StatoDiA(), "viandante", deve: false);
            Tp(b, PX, PZ + 10f);
            Pausa(5.5);
            Contiene("Viandante, A dopo 5 s senza combattere", StatoDiA(), "viandante+10");
            float passoCon = Passo();
            float rapporto = passoSenza > 0f ? passoCon / passoSenza : 0f;
            Console.WriteLine($"  Viandante, passo in {PassoSecondi:F0} s: {passoSenza:F2} m senza passiva, {passoCon:F2} m dopo 5 s (rapporto {rapporto:F2}, atteso circa 1,10)");
            if (!(rapporto > 1.04f && rapporto < 1.18f)) Male("con Viandante il passo dopo 5 s senza combattere deve crescere del 10% circa");
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);

            // 6. Ombra: fermo da poco ancora visibile; dopo 3 s invisibile e B
            //    non lo vede; un passo lo rompe; di nuovo fermo torna
            //    invisibile; colpire lo rompe.
            Passiva(AbilityId.ExplorerShadow);
            Pausa(1.2);
            Contiene("Ombra, A fermo da poco", StatoDiA(), "invisibile", deve: false);
            Pausa(2.3);
            Contiene("Ombra, A fermo da piu di 3 s", StatoDiA(), "(si rompe muovendosi)");
            if (!Aspetta(() => !BVedeA(), 3)) Male("con Ombra, fermo da 3 s, A non deve piu arrivare a B");
            a.Cammina(1f, 0f, 0.3);
            a.Cammina(0f, 0f, 0.1);
            if (!Aspetta(BVedeA, 2)) Male("con Ombra, muovendosi A deve tornare visibile");
            Contiene("Ombra, A dopo un passo", StatoDiA(), "invisibile", deve: false);
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            if (!Aspetta(() => !BVedeA(), 5)) Male("con Ombra, di nuovo fermo, A deve tornare invisibile");
            Colpo(a, b);
            if (!Aspetta(BVedeA, 1)) Male("con Ombra, colpendo A deve tornare visibile");
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Fiato lungo, Sguscio, Imboscata, Evasione, Viandante e Ombra fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j6: il Mago. A e il Mago (fazione 1, spada di pietra: il suo colpo fa
    /// 22), B il nemico (fazione 2, spada di pietra, niente difesa). Le cinque
    /// attive (Dardo magico, Raggelare, Scudo magico, Scintilla, Spinta
    /// arcana) e le due passive con un effetto loro (Arcano, Arma incantata).
    /// </summary>
    public static bool Mago(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- mago: Dardo magico, Raggelare, Scudo magico, Scintilla, Spinta arcana, Arcano, Arma incantata");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        uint idComando = 760;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        // Mette l'attiva nel primo slot attivo, azzera le ricariche e la usa
        // guardando verso +X (dove sta B), col punto (tx, tz) se c'e.
        CommandResultMsg Prova(AbilityId id, float tx = 0f, float tz = 0f)
        {
            var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            r = Comanda(CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = 90f, TargetX = tx, TargetZ = tz }));
            Pausa(0.2);
            return r;
        }
        void Passiva(AbilityId id)
        {
            foreach (var (slot, ab) in new[] { ((byte)0, id), ((byte)1, AbilityId.None) })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = ab }));
                if (r == null || !r.Success) Male($"{(ab == AbilityId.None ? "svuotare" : ab.ToString())} nello slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Quanto perde B per un'azione di A (0 se niente in 1,5 s).
        float Perde(Action azione)
        {
            Piena(b);
            float prima = Vita(b);
            azione();
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(b);
        }
        float ColpoDiA() => Perde(() => a.Colpisci(0.1));
        float Magia(AbilityId id, float tx = 0f, float tz = 0f)
        {
            float perso = 0f;
            perso = Perde(() => Atteso(id.ToString(), Prova(id, tx, tz), ErrorCode.None));
            return perso;
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); a.Admin("abilita sblocca mago");
            Pausa(0.4);
            Passiva(AbilityId.None);
            Piena(a, b);

            // 0. Senza niente il colpo di spada di A fa 22.
            Controlla("colpo di A su B senza niente", ColpoDiA(), 22f);

            // 1. Dardo magico: 20 danni a B davanti; a 25 m non parte.
            Controlla("Dardo magico su B a 1,5 m", Magia(AbilityId.MageMagicBolt), 20f);
            Tp(b, PX + 25f, PZ);
            Atteso("Dardo magico con B a 25 m", Prova(AbilityId.MageMagicBolt), ErrorCode.AbilityNotUsable);

            // 2. Raggelare: a 14 m non parte; a 6 m B rallenta del 30%, senza danno.
            Tp(b, PX + 14f, PZ);
            Atteso("Raggelare con B a 14 m", Prova(AbilityId.MageChill), ErrorCode.AbilityNotUsable);
            Tp(b, PX + 6f, PZ);
            Atteso("Raggelare con B a 6 m", Prova(AbilityId.MageChill), ErrorCode.None);
            Contiene("Raggelare, B", StatoDi(b), "rallentato 30%");
            Pulisci(b);

            // 3. Scudo magico: barriera del 10% della vita massima (100 -> 10).
            Atteso("Scudo magico", Prova(AbilityId.MageMagicShield), ErrorCode.None);
            Contiene("Scudo magico, A", StatoDi(a), "barriera 10 ");
            Pulisci(a);

            // 4. Scintilla: sul bersaglio davanti 20 danni; su un punto a 10 m,
            //    lontano da B, parte e B non perde niente.
            Tp(b, PX + 1.5f, PZ);
            Controlla("Scintilla su B", Magia(AbilityId.MageSpark), 20f);
            Controlla("Scintilla su un punto a 10 m da B", Magia(AbilityId.MageSpark, PX, PZ + 10f), 0f);

            // 5. Spinta arcana: B a 2 m respinto di 4 m, a 6 m da A.
            Tp(b, PX + 2f, PZ);
            Atteso("Spinta arcana", Prova(AbilityId.MageArcanePush), ErrorCode.None);
            var (bx, bz) = Pos(StatoDi(b));
            Console.WriteLine($"  Spinta arcana, B arriva a ({bx:F2}, {bz:F2}) (atteso {PX + 6f}, {PZ})");
            if (float.IsNaN(bx) || Dist(bx, bz, PX + 6f, PZ) > 0.4f) Male("la Spinta arcana deve portare B a 6 m da A");
            Tp(b, PX + 1.5f, PZ);

            // 6. Arcano nello slot passivo: il Dardo fa 22 (20 +10%).
            Passiva(AbilityId.MageArcane);
            Contiene("Arcano, A", StatoDi(a), "arcano+10");
            Controlla("Dardo magico con Arcano", Magia(AbilityId.MageMagicBolt), 22f);
            Controlla("colpo di A con Arcano (non e un'abilita)", ColpoDiA(), 22f);

            // 7. Arma incantata: dopo una magia (Raggelare, senza danno) per 3 s
            //    l'attacco base fa +15% (25); dopo i 3 s di nuovo 22.
            Passiva(AbilityId.MageEnchantedWeapon);
            Controlla("colpo di A con Arma incantata, senza magia", ColpoDiA(), 22f);
            Atteso("Raggelare per Arma incantata", Prova(AbilityId.MageChill), ErrorCode.None);
            Contiene("Arma incantata, A", StatoDi(a), "incantata+15");
            Controlla("colpo di A subito dopo la magia", ColpoDiA(), 25f);
            Pausa(3.2);
            Contiene("Arma incantata finita, A", StatoDi(a), "incantata", deve: false);
            Controlla("colpo di A dopo i 3 s", ColpoDiA(), 22f);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: Dardo magico, Raggelare, Scudo magico, Scintilla, Spinta arcana, Arcano e Arma incantata fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j7a: le attive del Discepolo dei Radicati. A e il Discepolo (con
    /// "evolvi discepolo"), B un alleato della stessa fazione; a mani vuote,
    /// passive tolte (Vigore cambierebbe la vita massima). Salti e
    /// teletrasporti guardano la posizione sul server, le cure la vita, i
    /// passi in piu la riga degli effetti.
    /// </summary>
    public static bool Discepolo(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- discepolo: Balzo del cervo, Corteccia, Linfa, Sentiero di muschio, Passo fra gli alberi, Cura, Richiamo, Volo del seme, Cura della foresta, Sentiero dei Radicati");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        void Ferita(Sonda s, int vita)
        {
            s.Admin($"sethp {vita}");
            Aspetta(() => Vita(s) <= vita, 3);
            Pausa(0.2);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        void Dove(string cosa, Sonda s, float x, float z, float margine = 0.4f)
        {
            var (px, pz) = Pos(StatoDi(s));
            Console.WriteLine($"  {cosa}: ({px:F2}, {pz:F2}) (atteso {x}, {z})");
            if (float.IsNaN(px) || Dist(px, pz, x, z) > margine) Male($"{cosa}: ({px:F2}, {pz:F2}) invece di ({x}, {z})");
        }
        uint idComando = 780;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        // Mette l'attiva nel primo slot attivo, azzera le ricariche e la usa
        // guardando verso +X, col punto (tx, tz) e il bersaglio se ci sono.
        CommandResultMsg Prova(AbilityId id, float tx = 0f, float tz = 0f, ulong chi = 0)
        {
            var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            r = Comanda(CommandType.UseAbility, P(new UseAbilityCommand
                { Ability = id, Yaw = 90f, TargetX = tx, TargetZ = tz, TargetEntityId = chi }));
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // La vita dopo una cura nel tempo: la rigenerazione normale (un punto
        // ogni 10 s) puo cadere nella finestra, quindi si accetta un punto in piu.
        void VitaFra(string cosa, Sonda s, float atteso, double secondi)
        {
            Aspetta(() => Vita(s) >= atteso, secondi);
            Pausa(0.4);
            float v = Vita(s);
            Console.WriteLine($"  {cosa}: {v} (atteso {atteso})");
            if (v < atteso || v > atteso + 1f) Male($"{cosa}: {v} invece di {atteso}");
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 1");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX, PZ + 3f);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi discepolo", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca discepolo");
            Pausa(0.4);
            foreach (var slot in new byte[] { 0, 1 })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = AbilityId.None }));
                if (r == null || !r.Success) Male($"svuotare lo slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
            Piena(a, b);

            // 1. Balzo del cervo: 6 m avanti (verso +X).
            Atteso("Balzo del cervo", Prova(AbilityId.RootedStagLeap), ErrorCode.None);
            Dove("Balzo del cervo, A", a, PX + 6f, PZ);
            Tp(a, PX, PZ);

            // 2. Passo fra gli alberi verso un punto a 20 m: si ferma a 8 m.
            Atteso("Passo fra gli alberi", Prova(AbilityId.RootedTreeStep, PX + 20f, PZ), ErrorCode.None);
            Dove("Passo fra gli alberi, A", a, PX + 8f, PZ);
            Tp(a, PX, PZ);

            // 3. Corteccia: vita massima 110 e vita 110; tolta, di nuovo 100.
            Atteso("Corteccia", Prova(AbilityId.RootedBark), ErrorCode.None);
            Aspetta(() => Vita(a) >= 110f, 2);
            Console.WriteLine($"  Corteccia, vita di A: {Vita(a)} (atteso 110)");
            if (Vita(a) != 110f) Male($"Corteccia: vita {Vita(a)} invece di 110");
            Contiene("Corteccia, A", StatoDi(a), "MaxHp +10%");
            Pulisci(a);
            Aspetta(() => Vita(a) <= 100f, 2);
            Console.WriteLine($"  Corteccia tolta, vita di A: {Vita(a)} (atteso 100)");
            if (Vita(a) != 100f) Male($"Corteccia tolta: vita {Vita(a)} invece di 100");

            // 4. Linfa: su B (50) +15 in 3 s; tutti pieni non parte; senza
            //    bersaglio cura A (80 -> 95); B a 20 m non si raggiunge, e A
            //    pieno non si cura.
            Ferita(b, 50);
            Atteso("Linfa su B", Prova(AbilityId.RootedSap, chi: b.Id), ErrorCode.None);
            VitaFra("Linfa, vita di B", b, 65f, 4);
            Piena(a, b);
            Atteso("Linfa con tutti pieni", Prova(AbilityId.RootedSap, chi: b.Id), ErrorCode.AbilityNotUsable);
            Ferita(a, 80);
            Atteso("Linfa senza bersaglio, A ferito", Prova(AbilityId.RootedSap), ErrorCode.None);
            VitaFra("Linfa, vita di A", a, 95f, 4);
            Piena(a);
            Tp(b, PX, PZ + 20f); Ferita(b, 50);
            Atteso("Linfa su B a 20 m, A pieno", Prova(AbilityId.RootedSap, chi: b.Id), ErrorCode.AbilityNotUsable);
            Tp(b, PX, PZ + 3f);

            // 5. Cura: su B (50) +30 in 3 s.
            Ferita(b, 50);
            Atteso("Cura su B", Prova(AbilityId.RootedHeal, chi: b.Id), ErrorCode.None);
            VitaFra("Cura, vita di B", b, 80f, 4);

            // 6. Cura della foresta: A e B a 50, +25 tutti e due in 4 s; tutti
            //    pieni non parte.
            Ferita(a, 50); Ferita(b, 50);
            Atteso("Cura della foresta", Prova(AbilityId.RootedForestHeal), ErrorCode.None);
            VitaFra("Cura della foresta, vita di A", a, 75f, 5);
            VitaFra("Cura della foresta, vita di B", b, 75f, 2);
            Piena(a, b);
            Atteso("Cura della foresta con tutti pieni", Prova(AbilityId.RootedForestHeal), ErrorCode.AbilityNotUsable);

            // 7. Richiamo: B a 12 m arriva a 1,5 m da A; a 20 m non parte.
            Tp(b, PX + 12f, PZ);
            Atteso("Richiamo di B a 12 m", Prova(AbilityId.RootedSummon, chi: b.Id), ErrorCode.None);
            Dove("Richiamo, B", b, PX + 1.5f, PZ);
            Tp(b, PX + 20f, PZ);
            Atteso("Richiamo di B a 20 m", Prova(AbilityId.RootedSummon, chi: b.Id), ErrorCode.AbilityNotUsable);

            // 8. Volo del seme verso un punto a 15 m: A ci arriva, B vicino
            //    all'atterraggio e A prendono +20% velocita.
            Tp(b, PX + 15f, PZ + 1f);
            Atteso("Volo del seme", Prova(AbilityId.RootedSeedFlight, PX + 15f, PZ), ErrorCode.None);
            Dove("Volo del seme, A", a, PX + 15f, PZ);
            Contiene("Volo del seme, B", StatoDi(b), "MoveSpeed +20%");
            Contiene("Volo del seme, A", StatoDi(a), "MoveSpeed +20%");
            Pulisci(a, b);
            Tp(a, PX, PZ);

            // 9. Sentiero di muschio: B lontano dalla scia non prende niente;
            //    sulla scia +20% velocita; dopo 5 s la scia non c'e piu.
            Tp(b, PX, PZ + 10f);
            Atteso("Sentiero di muschio", Prova(AbilityId.RootedMossTrail), ErrorCode.None);
            a.Cammina(1f, 0f, 1.0);
            Contiene("Sentiero di muschio, A", StatoDi(a), "discepolo=muschio+20");
            Contiene("Sentiero di muschio, B lontano", StatoDi(b), "Sentiero di muschio", deve: false);
            Tp(b, PX + 0.5f, PZ);
            Pausa(0.3);
            Contiene("Sentiero di muschio, B sulla scia", StatoDi(b), "MoveSpeed +20%");
            Pausa(4.5);
            Contiene("Sentiero di muschio finito, A", StatoDi(a), "discepolo=", deve: false);
            Pulisci(a, b);

            // 10. Sentiero dei Radicati: A va a un punto a 20 m e B, a 2 m da
            //     lui, arriva con lui tenendo la sua posizione.
            Tp(a, PX, PZ); Tp(b, PX, PZ + 2f);
            Atteso("Sentiero dei Radicati", Prova(AbilityId.RootedPath, PX + 20f, PZ), ErrorCode.None);
            Dove("Sentiero dei Radicati, A", a, PX + 20f, PZ);
            Dove("Sentiero dei Radicati, B", b, PX + 20f, PZ + 2f);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le dieci attive del Discepolo dei Radicati fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j7b: le passive del Discepolo dei Radicati con un effetto loro. A e
    /// il Discepolo (con "evolvi discepolo"), B un alleato della stessa
    /// fazione; per Radici profonde B diventa un Mago nemico che spinge A con
    /// la Spinta arcana. A mani vuote; due passive alla volta negli slot.
    /// </summary>
    public static bool PassiveDelDiscepolo(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- passive del discepolo: Mano verde, Corrente, Fioritura, Respiro della foresta, Radici profonde, Corsa infinita");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        void Ferita(Sonda s, int vita)
        {
            s.Admin($"sethp {vita}");
            Aspetta(() => Vita(s) <= vita, 3);
            Pausa(0.2);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        static (float X, float Z) Pos(string riga)
        {
            int i = riga.IndexOf("pos=", StringComparison.Ordinal);
            if (i < 0) return (float.NaN, float.NaN);
            int f = riga.IndexOf(' ', i);
            var p = (f < 0 ? riga[(i + 4)..] : riga[(i + 4)..f]).Split(',');
            return p.Length == 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, Inv, out var x)
                   && float.TryParse(p[1], System.Globalization.NumberStyles.Float, Inv, out var z) ? (x, z) : (float.NaN, float.NaN);
        }
        uint idComando = 940;
        CommandResultMsg ComandaDi(Sonda chi, CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            chi.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = chi.Esito(n)) != null, 5);
            return r;
        }
        CommandResultMsg Comanda(CommandType tipo, byte[] dati) => ComandaDi(a, tipo, dati);
        // Mette l'attiva nel primo slot attivo di chi, azzera le ricariche e la
        // usa guardando verso +X, col bersaglio se c'e.
        CommandResultMsg ProvaDi(Sonda chi, AbilityId id, ulong bersaglio = 0)
        {
            var r = ComandaDi(chi, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); chi.Admin("ricarica");
            r = ComandaDi(chi, CommandType.UseAbility, P(new UseAbilityCommand
                { Ability = id, Yaw = 90f, TargetEntityId = bersaglio }));
            Pausa(0.2);
            return r;
        }
        CommandResultMsg Prova(AbilityId id, ulong chi = 0) => ProvaDi(a, id, chi);
        void Passive(AbilityId p0, AbilityId p1 = AbilityId.None)
        {
            foreach (var (slot, ab) in new[] { ((byte)0, p0), ((byte)1, p1) })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = ab }));
                if (r == null || !r.Success) Male($"{(ab == AbilityId.None ? "svuotare" : ab.ToString())} nello slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        void VitaFra(string cosa, Sonda s, float atteso, double secondi)
        {
            Aspetta(() => Vita(s) >= atteso, secondi);
            Pausa(0.4);
            float v = Vita(s);
            Console.WriteLine($"  {cosa}: {v} (atteso {atteso})");
            if (v < atteso || v > atteso + 1f) Male($"{cosa}: {v} invece di {atteso}");
        }
        int MsRicarica(AbilityId id) => a.Abilita?.Cooldowns?.FirstOrDefault(x => x.Id == id)?.MsLeft ?? -1;
        void Ricarica(string cosa, AbilityId id, int minimo, int massimo)
        {
            int ms = -1;
            Aspetta(() => (ms = MsRicarica(id)) > 0, 2);
            Console.WriteLine($"  {cosa}: {ms} ms (atteso fra {minimo} e {massimo})");
            if (ms < minimo || ms > massimo) Male($"{cosa}: {ms} ms invece di {minimo}-{massimo}");
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 1");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX, PZ + 3f);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi discepolo", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca discepolo");
            Pausa(0.4);
            Passive(AbilityId.None);
            Piena(a, b);

            // 0. Senza passive: Linfa su B (50) +15, e B non corre di piu.
            Ferita(b, 50);
            Atteso("Linfa senza passive", Prova(AbilityId.RootedSap, b.Id), ErrorCode.None);
            Contiene("senza Corrente, B", StatoDi(b), "Corrente", deve: false);
            VitaFra("Linfa senza passive, vita di B", b, 65f, 4);
            Pulisci(b);

            // 1. Mano verde e Corrente: Linfa su B (50) +18 (15 x 1,2), e B
            //    +15% velocita per 3 s.
            Passive(AbilityId.RootedGreenHand, AbilityId.RootedCurrent);
            Contiene("passive in slot, A", StatoDi(a), "radicati=manoverde+20,corrente+15");
            Ferita(b, 50);
            Atteso("Linfa con Mano verde e Corrente", Prova(AbilityId.RootedSap, b.Id), ErrorCode.None);
            Contiene("Corrente, B", StatoDi(b), "MoveSpeed +15%");
            VitaFra("Linfa con Mano verde, vita di B", b, 68f, 4);
            Pausa(0.5);
            Contiene("Corrente dopo 3 s, B", StatoDi(b), "Corrente", deve: false);
            Pulisci(b);

            // 2. Fioritura: senza, Cura su B pieno non parte; con, parte e B ha
            //    una barriera di meta della cura (30% di 100 = 30, meta 15).
            Passive(AbilityId.None);
            Piena(a, b);
            Atteso("Cura su B pieno senza Fioritura", Prova(AbilityId.RootedHeal, b.Id), ErrorCode.AbilityNotUsable);
            Passive(AbilityId.RootedBloom);
            Atteso("Cura su B pieno con Fioritura", Prova(AbilityId.RootedHeal, b.Id), ErrorCode.None);
            Contiene("Fioritura, B", StatoDi(b), "barriera 15 ");
            Pulisci(b);

            // 3. Respiro della foresta: A a 50, 1 punto ogni 3 s (in 7 s, 2 o 3).
            //    Senza la passiva nessun punto (le sonde non rigenerano, P4).
            Passive(AbilityId.None);
            Ferita(a, 50);
            Pausa(4);
            Console.WriteLine($"  senza Respiro, vita di A dopo 4 s: {Vita(a)} (atteso 50)");
            if (Vita(a) != 50f) Male($"senza Respiro la vita di A deve restare 50, e {Vita(a)}");
            Passive(AbilityId.RootedForestBreath);
            Ferita(a, 50);
            Pausa(7);
            float respiro = Vita(a);
            Console.WriteLine($"  Respiro della foresta, vita di A dopo 7 s: {respiro} (atteso 52 o 53)");
            if (respiro < 52f || respiro > 53f) Male($"Respiro della foresta: vita {respiro} invece di 52-53");
            Piena(a);

            // 4. Radici profonde: un rallentamento del 50% diventa del 30%; la
            //    Spinta arcana di B (Mago nemico) porta A a 2,4 m invece di 4.
            Passive(AbilityId.None);
            Contiene("rallentamento senza Radici, A", Effetto(a, "rallenta 50 4"), "rallentato 50% ");
            Pulisci(a);
            Passive(AbilityId.RootedDeepRoots);
            Contiene("rallentamento con Radici, A", Effetto(a, "rallenta 50 4"), "rallentato 30% ");
            Pulisci(a);
            b.Admin("setfaction 2");
            Pausa(0.15); Console.WriteLine($"  {b.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {b.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); b.Admin("abilita sblocca mago");
            Pausa(0.4);
            Tp(b, PX - 2f, PZ); Tp(a, PX, PZ);
            Atteso("Spinta arcana di B su A con Radici", ProvaDi(b, AbilityId.MageArcanePush), ErrorCode.None);
            var (ax, az) = Pos(StatoDi(a));
            Console.WriteLine($"  Radici profonde, A spinto a ({ax:F2}, {az:F2}) (atteso {PX + 2.4f}, {PZ})");
            if (float.IsNaN(ax) || Dist(ax, az, PX + 2.4f, PZ) > 0.4f) Male("con Radici profonde la Spinta arcana deve portare A a 4,4 m da B");
            Passive(AbilityId.None);
            Tp(a, PX, PZ);
            Atteso("Spinta arcana di B su A senza Radici", ProvaDi(b, AbilityId.MageArcanePush), ErrorCode.None);
            (ax, az) = Pos(StatoDi(a));
            Console.WriteLine($"  senza Radici, A spinto a ({ax:F2}, {az:F2}) (atteso {PX + 4f}, {PZ})");
            if (float.IsNaN(ax) || Dist(ax, az, PX + 4f, PZ) > 0.4f) Male("senza Radici profonde la Spinta arcana deve portare A a 6 m da B");
            b.Admin("abilita azzera"); b.Admin("setfaction 1");
            Pulisci(a, b);
            Tp(a, PX, PZ); Tp(b, PX, PZ + 3f);

            // 5. Corsa infinita: Balzo del cervo (12 s) ricarica in 8,4 s; Linfa
            //    (20 s), che non e di movimento, resta 20.
            Passive(AbilityId.None);
            Atteso("Balzo del cervo senza Corsa infinita", Prova(AbilityId.RootedStagLeap), ErrorCode.None);
            Ricarica("Balzo del cervo senza Corsa infinita", AbilityId.RootedStagLeap, 10500, 12100);
            Tp(a, PX, PZ);
            Passive(AbilityId.RootedEndlessRun);
            Atteso("Balzo del cervo con Corsa infinita", Prova(AbilityId.RootedStagLeap), ErrorCode.None);
            Ricarica("Balzo del cervo con Corsa infinita", AbilityId.RootedStagLeap, 7000, 8500);
            Tp(a, PX, PZ);
            Ferita(a, 50);
            Atteso("Linfa con Corsa infinita", Prova(AbilityId.RootedSap), ErrorCode.None);
            Ricarica("Linfa con Corsa infinita", AbilityId.RootedSap, 18500, 20100);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le sei passive del Discepolo dei Radicati fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j8a: le attive dell'Accolito degli Echi senza oggetti nel mondo. A e
    /// l'Accolito (con "evolvi accolito"), B un nemico con la spada di pietra,
    /// passive tolte (Tempra oscura cambierebbe i colpi presi da A). I danni
    /// si leggono sulla vita, gli effetti sulla riga di "effetto stato".
    /// </summary>
    public static bool Accolito(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- accolito: Tocco di cenere, Pelle scura, Catene d'ombra, Guscio, Eco del colpo, Prigione, Crepa, Sonno, Corazza degli Echi");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        uint idComando = 860;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        // Mette l'attiva nel primo slot attivo, azzera le ricariche e la usa
        // guardando verso +X (dove sta B), col punto (tx, tz) se c'e.
        CommandResultMsg Prova(AbilityId id, float tx = 0f, float tz = 0f)
        {
            var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            r = Comanda(CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = 90f, TargetX = tx, TargetZ = tz }));
            Pausa(0.2);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Quanto perde chi per un'azione (0 se niente in 1,5 s).
        float Perde(Sonda chi, Action azione)
        {
            Piena(chi);
            float prima = Vita(chi);
            azione();
            Aspetta(() => Vita(chi) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(chi);
        }
        float ColpoDiA() => Perde(b, () => a.Colpisci(0.1));
        float ColpoDiB() => Perde(a, () => b.Colpisci(0.1));
        float Magia(AbilityId id, float tx = 0f, float tz = 0f) =>
            Perde(b, () => Atteso(id.ToString(), Prova(id, tx, tz), ErrorCode.None));

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi accolito", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca accolito");
            Pausa(0.4);
            foreach (var slot in new byte[] { 0, 1 })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = AbilityId.None }));
                if (r == null || !r.Success) Male($"svuotare lo slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
            Piena(a, b);

            // 0. Senza niente: A su B 22, B su A 22.
            Controlla("colpo di A su B senza niente", ColpoDiA(), 22f);
            Controlla("colpo di B su A senza niente", ColpoDiB(), 22f);

            // 1. Tocco di cenere: 15 danni e B rallenta del 20%; a 5 m non parte.
            Controlla("Tocco di cenere su B a 1,5 m", Magia(AbilityId.EchoAshTouch), 15f);
            Contiene("Tocco di cenere, B", StatoDi(b), "rallentato 20%");
            Pulisci(b);
            Tp(b, PX + 5f, PZ);
            Atteso("Tocco di cenere con B a 5 m", Prova(AbilityId.EchoAshTouch), ErrorCode.AbilityNotUsable);
            Tp(b, PX + 1.5f, PZ);

            // 2. Pelle scura: -25% danno subito, il colpo di B fa 17 (22 x 0,75).
            Atteso("Pelle scura", Prova(AbilityId.EchoDarkSkin), ErrorCode.None);
            Contiene("Pelle scura, A", StatoDi(a), "danno subito -25%");
            Controlla("colpo di B su A con Pelle scura", ColpoDiB(), 17f);
            Pulisci(a);

            // 3. Catene d'ombra: a 14 m non parte; a 10 m B immobile.
            Tp(b, PX + 14f, PZ);
            Atteso("Catene d'ombra con B a 14 m", Prova(AbilityId.EchoShadowChains), ErrorCode.AbilityNotUsable);
            Tp(b, PX + 10f, PZ);
            Atteso("Catene d'ombra con B a 10 m", Prova(AbilityId.EchoShadowChains), ErrorCode.None);
            Contiene("Catene d'ombra, B", StatoDi(b), "immobile ");
            Pulisci(b);
            Tp(b, PX + 1.5f, PZ);

            // 4. Guscio: barriera del 12% della vita massima (100 -> 12).
            Atteso("Guscio", Prova(AbilityId.EchoShell), ErrorCode.None);
            Contiene("Guscio, A", StatoDi(a), "barriera 12 ");
            Pulisci(a);

            // 5. Eco del colpo: B colpisce A da vicino e rallenta del 30%.
            Atteso("Eco del colpo", Prova(AbilityId.EchoOfTheBlow), ErrorCode.None);
            Contiene("Eco del colpo, A", StatoDi(a), "accolito=eco30");
            // Il rallentamento dura 1 s: si legge subito dopo il colpo.
            Piena(a);
            b.Colpisci(0.1);
            Contiene("Eco del colpo, B subito dopo aver colpito", StatoDi(b), "rallentato 30%");
            Pulisci(a, b);

            // 6. Prigione: B chiuso 3 s, il colpo di A non gli fa niente e il
            //    Tocco di cenere non lo trova; dopo i 3 s di nuovo 22.
            Atteso("Prigione su B", Prova(AbilityId.EchoPrison), ErrorCode.None);
            Contiene("Prigione, B", StatoDi(b), "prigione ");
            Atteso("Tocco di cenere su B in prigione", Prova(AbilityId.EchoAshTouch), ErrorCode.AbilityNotUsable);
            Controlla("colpo di A su B in prigione", ColpoDiA(), 0f);
            Pausa(1.5);
            Contiene("Prigione finita, B", StatoDi(b), "prigione", deve: false);
            Controlla("colpo di A su B dopo la prigione", ColpoDiA(), 22f);
            Pulisci(b);

            // 7. Crepa: B a 5 m sulla linea, 30 danni e stordito; a 12 m parte a
            //    vuoto.
            Tp(b, PX + 5f, PZ);
            Controlla("Crepa su B a 5 m", Magia(AbilityId.EchoCrack), 30f);
            Contiene("Crepa, B", StatoDi(b), "stordito ");
            Pulisci(b);
            Tp(b, PX + 12f, PZ);
            Controlla("Crepa con B a 12 m", Magia(AbilityId.EchoCrack), 0f);
            Tp(b, PX + 1.5f, PZ);

            // 8. Sonno: su un punto a 15 m da B niente; sul punto di B dorme, e
            //    il colpo di A lo sveglia.
            Atteso("Sonno lontano da B", Prova(AbilityId.EchoSleep, PX, PZ + 15f), ErrorCode.None);
            Contiene("Sonno lontano, B", StatoDi(b), "addormentato", deve: false);
            Atteso("Sonno su B", Prova(AbilityId.EchoSleep, PX + 1.5f, PZ), ErrorCode.None);
            Contiene("Sonno, B", StatoDi(b), "addormentato ");
            Controlla("colpo di A su B addormentato", ColpoDiA(), 22f);
            string sveglio = StatoDi(b);
            Contiene("dopo il colpo, B sveglio", sveglio, "addormentato", deve: false);
            Contiene("dopo il colpo, B non piu stordito", sveglio, "stordito", deve: false);
            Pulisci(b);

            // 9. Corazza degli Echi: -35%, il colpo di B fa 14 (22 x 0,65), e B
            //    perde il 10% di velocita d'attacco.
            Atteso("Corazza degli Echi", Prova(AbilityId.EchoArmor), ErrorCode.None);
            Contiene("Corazza degli Echi, A", StatoDi(a), "accolito=corazza");
            Controlla("colpo di B su A con la Corazza", ColpoDiB(), 14f);
            Contiene("Corazza degli Echi, B dopo aver colpito", StatoDi(b), "AttackSpeed -10%");
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le nove attive dell'Accolito degli Echi fanno quello che dice il catalogo");
        return ok;
    }

    // ---- punti e livelli (A14k) -----------------------------------------------
    //
    // Decisioni/abilita.md sezione 7: 1 punto d'arma ogni N uccisioni con
    // un'arma di quel grado (Base 10), da spendere su abilita di quella
    // famiglia e di quel grado, 1 punto a livello; 1 punto di classe ogni 25
    // uccisioni con la principale sbloccata, costo base 1, Comune 1, Raro 2,
    // Epico 3, unica 5; un giocatore nemico vale 3 uccisioni; tre livelli al
    // massimo. A in fazione 1 col Guerriero sbloccato e la spada di pietra
    // (Base), B in 2. Le uccisioni vere sono un lupo ucciso da un danno nel
    // tempo di A e B uccisa da un colpo di spada; le uccisioni prima le
    // fissano "punti uccisioni" e "classe uccisioni".
    public static bool PuntiELivelli(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- punti e livelli: punti dalle uccisioni, spesi sui livelli");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -155f, PZ = 245f;   // lontano da tutto, come le altre prove delle abilita
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        uint idComando = 140;
        CommandResultMsg Manda(CommandType tipo, byte[] contenuto)
        {
            uint id = idComando++;
            Pausa(0.15);
            a.Comando(id, tipo, contenuto);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(id)) != null, 5);
            Pausa(0.2);   // lo stato delle abilita arriva subito dopo l'esito
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            string visto = r == null ? "nessuna risposta" : r.Success ? "riuscito" : $"rifiutato {r.ErrorCode}";
            Console.WriteLine($"  {cosa}: {visto}");
            bool va = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            if (!va) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        CommandResultMsg Spendi(AbilityId ab) =>
            Manda(CommandType.SpendPoint, P(new SpendPointCommand { Ability = ab }));
        int Livello(AbilityId ab) => a.Abilita?.Unlocked?.FirstOrDefault(u => u.Id == ab)?.Level ?? 0;
        // Punti e uccisioni d'arma della spada di un grado, e del Guerriero.
        (int Punti, int Uccisioni) Arma(Grade g)
        {
            var p = a.Abilita?.WeaponPoints?.FirstOrDefault(w => w.Family == WeaponFamily.Sword && w.Grade == g);
            return p == null ? (0, 0) : (p.Points, p.Kills);
        }
        (int Punti, int Uccisioni) Classe()
        {
            var c = a.Abilita?.Classes?.FirstOrDefault(x => x.Class == ClassId.Warrior);
            return c == null ? (-1, -1) : (c.Points, c.Kills);
        }
        string Conti() => $"spada base {Arma(Grade.Base)}, guerriero {Classe()}";
        // Un lupo vicino ad A, ucciso da un danno nel tempo di A. Vero se dopo
        // arriva lo stato delle abilita che dice fatto (ogni uccisione lo manda).
        bool UccidiLupo(Func<bool> fatto)
        {
            a.Admin("spawn wolf");
            Pausa(0.5);
            string lupo = a.ChiediAdmin("effetto stato vicino", "effetto: ") ?? "";
            string idLupo = lupo.Split(' ').FirstOrDefault(p => p.StartsWith("id="))?[3..];
            if (!lupo.Contains("tipo=Wolf") || idLupo == null) { Male($"il lupo fatto nascere non si trova ({lupo})"); return false; }
            a.ChiediAdmin($"effetto sanguina 1000 2 {idLupo}", "effetto: ");
            bool morto = Aspetta(fatto, 6);
            Pausa(0.3);
            a.Admin($"remove {idLupo}");
            return morto;
        }

        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
        b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Tp(a, PX, PZ); Tp(b, PX + 40f, PZ);   // B lontana: "effetto stato vicino" deve trovare il lupo
        a.Admin("give StoneSword 1");
        Aspetta(() => a.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
        a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
        a.Posizione(0);
        Pausa(0.4);
        a.ChiediAdmin("classe guerriero", "classe: ");
        a.ChiediAdmin("classe sblocca", "classe: ");
        // Toccare gli slot della spada sblocca le quattro base (A14g1).
        Atteso("Affondo nello slot della spada", Manda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
               { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Sword, Slot = 0, Ability = AbilityId.SwordLunge })), ErrorCode.None);
        Console.WriteLine($"  all'inizio: {Conti()}, Affondo livello {Livello(AbilityId.SwordLunge)}, Sfida livello {Livello(AbilityId.WarriorChallenge)}");
        if (Livello(AbilityId.SwordLunge) != 1 || Livello(AbilityId.WarriorChallenge) != 1)
            Male("Affondo e Sfida devono partire dal livello 1");

        // 1. senza punti non si sale; un'abilita non sbloccata nemmeno.
        Atteso("Affondo senza punti", Spendi(AbilityId.SwordLunge), ErrorCode.NotAllowed);
        Atteso("Sfida senza punti", Spendi(AbilityId.WarriorChallenge), ErrorCode.NotAllowed);
        Atteso("Vortice non sbloccato", Spendi(AbilityId.SwordWhirlwind), ErrorCode.NotAllowed);
        Atteso("un'abilita che non esiste", Spendi((AbilityId)9999), ErrorCode.InvalidCommand);
        if (Livello(AbilityId.SwordLunge) != 1) Male("un punto rifiutato non deve alzare il livello");

        // 2. un lupo: la decima uccisione con la spada Base da' un punto
        //    d'arma, la 25esima col Guerriero un punto di classe.
        Console.WriteLine($"  punti uccisioni base 9 -> {a.ChiediAdmin("punti uccisioni base 9", "punti: ")}");
        Console.WriteLine($"  classe uccisioni 24 -> {a.ChiediAdmin("classe uccisioni 24", "classe: ")}");
        if (!UccidiLupo(() => Arma(Grade.Base).Punti == 1 && Classe().Punti == 1)) Male("dopo il lupo i punti non sono arrivati");
        Console.WriteLine($"  dopo il lupo: {Conti()} (attesi (1, 0) e (1, 0))");
        if (Arma(Grade.Base) != (1, 0)) Male("la decima uccisione con la spada Base deve dare un punto d'arma");
        if (Classe() != (1, 0)) Male("la 25esima uccisione col Guerriero deve dare un punto di classe");
        if (!Aspetta(() => a.HaLetto("abilita di spada di grado Base"), 3)) Male("il punto d'arma non e' stato detto in chat");
        if (!Aspetta(() => a.HaLetto("abilita da Guerriero"), 3)) Male("il punto di classe non e' stato detto in chat");

        // 3. spenderli: Affondo al 2, Sfida al 2; poi i punti sono finiti.
        Atteso("Affondo con un punto d'arma", Spendi(AbilityId.SwordLunge), ErrorCode.None);
        Atteso("Sfida con un punto di classe", Spendi(AbilityId.WarriorChallenge), ErrorCode.None);
        Console.WriteLine($"  Affondo livello {Livello(AbilityId.SwordLunge)}, Sfida livello {Livello(AbilityId.WarriorChallenge)}; {Conti()}");
        if (Livello(AbilityId.SwordLunge) != 2 || Livello(AbilityId.WarriorChallenge) != 2) Male("un punto speso deve alzare di un livello");
        if (Arma(Grade.Base).Punti != 0 || Classe().Punti != 0) Male("i punti spesi devono sparire");
        Atteso("Affondo di nuovo, punti finiti", Spendi(AbilityId.SwordLunge), ErrorCode.NotAllowed);

        // 4. il livello massimo e' 3; i punti d'arma valgono solo per il loro
        //    grado: con i Base non si alza Ferita (Comune).
        a.ChiediAdmin("punti arma base 5", "punti: ");
        Atteso("Affondo al livello 3", Spendi(AbilityId.SwordLunge), ErrorCode.None);
        Atteso("Affondo oltre il livello 3", Spendi(AbilityId.SwordLunge), ErrorCode.NotAllowed);
        a.ChiediAdmin("abilita sblocca 110", "abilita sblocca: ");
        Pausa(0.2);
        Atteso("Ferita (Comune) coi punti Base", Spendi(AbilityId.SwordWound), ErrorCode.NotAllowed);
        a.ChiediAdmin("punti arma comune 1", "punti: ");
        Atteso("Ferita coi punti Comuni", Spendi(AbilityId.SwordWound), ErrorCode.None);
        Console.WriteLine($"  Affondo livello {Livello(AbilityId.SwordLunge)}, Ferita livello {Livello(AbilityId.SwordWound)}; " +
                          $"punti spada base {Arma(Grade.Base).Punti} (attesi 4), comune {Arma(Grade.Common).Punti} (attesi 0)");
        if (Livello(AbilityId.SwordLunge) != 3 || Livello(AbilityId.SwordWound) != 2) Male("livelli sbagliati dopo i punti");
        if (Arma(Grade.Base).Punti != 4) Male("oltre il livello 3 il punto non deve essere speso");

        // 5. costo di classe secondo il grado: Resistere (Rara) ne costa 2,
        //    Signore della guerra (unica) 5.
        a.ChiediAdmin("abilita sblocca 1020", "abilita sblocca: ");
        a.ChiediAdmin("punti classe 1", "punti: ");
        Atteso("Resistere (Rara) con un punto di classe", Spendi(AbilityId.WarriorEndure), ErrorCode.NotAllowed);
        a.ChiediAdmin("punti classe 2", "punti: ");
        Atteso("Resistere con due punti di classe", Spendi(AbilityId.WarriorEndure), ErrorCode.None);
        a.ChiediAdmin("abilita sblocca 1040", "abilita sblocca: ");
        a.ChiediAdmin("punti classe 4", "punti: ");
        Atteso("Signore della guerra con quattro punti", Spendi(AbilityId.WarriorWarlord), ErrorCode.NotAllowed);
        a.ChiediAdmin("punti classe 5", "punti: ");
        Atteso("Signore della guerra con cinque punti", Spendi(AbilityId.WarriorWarlord), ErrorCode.None);
        Console.WriteLine($"  Resistere livello {Livello(AbilityId.WarriorEndure)}, Signore della guerra livello {Livello(AbilityId.WarriorWarlord)}; punti di classe {Classe().Punti} (attesi 0)");
        if (Livello(AbilityId.WarriorEndure) != 2 || Livello(AbilityId.WarriorWarlord) != 2 || Classe().Punti != 0)
            Male("il costo di classe deve seguire il grado (Rara 2, unica 5)");

        // 6. un giocatore nemico vale 3: con 7 uccisioni di spada e 22 di
        //    classe, B uccisa da un colpo di spada da' un punto di ciascuno.
        a.ChiediAdmin("punti arma base 0", "punti: ");
        a.ChiediAdmin("punti uccisioni base 7", "punti: ");
        a.ChiediAdmin("classe uccisioni 22", "classe: ");
        Tp(b, PX + 1f, PZ);
        a.Posizione(0);
        b.Admin("sethp 1");
        Aspetta(() => a.Stato(b.Id).Vita <= 1f, 3);
        Pausa(0.3);
        int ricevute = a.AbilitaRicevute;
        a.Colpisci(0.2);
        bool bMorta = Aspetta(() => a.AbilitaRicevute > ricevute && Arma(Grade.Base).Punti == 1, 4);
        Pausa(0.3);
        Console.WriteLine($"  dopo aver ucciso B: {Conti()} (attesi (1, 0) e (1, 0))");
        if (!bMorta || Arma(Grade.Base) != (1, 0)) Male("un giocatore nemico deve valere 3 uccisioni d'arma");
        if (Classe() != (1, 0)) Male("un giocatore nemico deve valere 3 uccisioni di classe");

        // 7. a mani vuote: solo le uccisioni di classe.
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.4);
        Tp(b, PX + 40f, PZ);
        a.ChiediAdmin("classe uccisioni 0", "classe: ");
        var primaArma = Arma(Grade.Base);
        if (!UccidiLupo(() => Classe().Uccisioni == 1)) Male("dopo il secondo lupo l'uccisione di classe non e' arrivata");
        Console.WriteLine($"  lupo a mani vuote: {Conti()} (spada invariata {primaArma}, guerriero 1 uccisione)");
        if (Arma(Grade.Base) != primaArma) Male("a mani vuote non si guadagnano uccisioni d'arma");
        if (Classe() != (1, 1)) Male("a mani vuote le uccisioni di classe contano");

        // Si lascia pulito.
        foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); s.Admin("sethp 1000"); }
        a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
        Pausa(0.5);

        if (ok) Console.WriteLine("  OK: le uccisioni danno punti d'arma e di classe, i punti alzano i livelli fino al 3");
        return ok;
    }

    /// <summary>
    /// A14j8c: le passive dell'Accolito degli Echi con un effetto loro. A e
    /// l'Accolito (con "evolvi accolito"), B un nemico con la spada di pietra
    /// a 1,5 m; per Sordo B diventa un Mago e tira il Dardo magico su A. Una
    /// passiva alla volta negli slot. I danni si leggono sulla vita, gli
    /// effetti e le durate sulla riga di "effetto stato".
    /// </summary>
    public static bool PassiveDellAccolito(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- passive dell'accolito: Cenere, Guscio duro, Immoto, Incanto pesante, Vendetta, Ultimo eco, Sordo");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        void Ferita(Sonda s, int vita)
        {
            s.Admin($"sethp {vita}");
            Aspetta(() => Vita(s) <= vita, 3);
            Pausa(0.2);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        uint idComando = 1020;
        CommandResultMsg ComandaDi(Sonda chi, CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            chi.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = chi.Esito(n)) != null, 5);
            return r;
        }
        CommandResultMsg Comanda(CommandType tipo, byte[] dati) => ComandaDi(a, tipo, dati);
        // Mette l'attiva nel primo slot attivo di chi, azzera le ricariche e la
        // usa guardando verso yaw, col bersaglio o col punto (tx, tz) se ci sono.
        CommandResultMsg ProvaDi(Sonda chi, AbilityId id, float yaw = 90f, ulong bersaglio = 0, float tx = 0f, float tz = 0f)
        {
            var r = ComandaDi(chi, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); chi.Admin("ricarica");
            r = ComandaDi(chi, CommandType.UseAbility, P(new UseAbilityCommand
                { Ability = id, Yaw = yaw, TargetEntityId = bersaglio, TargetX = tx, TargetZ = tz }));
            Pausa(0.2);
            return r;
        }
        CommandResultMsg Prova(AbilityId id, float tx = 0f, float tz = 0f) => ProvaDi(a, id, 90f, 0, tx, tz);
        void Passiva(AbilityId p0)
        {
            foreach (var (slot, ab) in new[] { ((byte)0, p0), ((byte)1, AbilityId.None) })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = ab }));
                if (r == null || !r.Success) Male($"{(ab == AbilityId.None ? "svuotare" : ab.ToString())} nello slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // I secondi che restano a una voce della riga ("stordito 2.3s"), NaN se non c'e.
        static float Secondi(string riga, string voce)
        {
            int i = riga.IndexOf(voce + " ", StringComparison.Ordinal);
            if (i < 0) return float.NaN;
            i += voce.Length + 1;
            int f = riga.IndexOf('s', i);
            return f > i && float.TryParse(riga[i..f], System.Globalization.NumberStyles.Float, Inv, out var v) ? v : float.NaN;
        }
        void DurataFra(string cosa, string riga, string voce, float minimo, float massimo)
        {
            float v = Secondi(riga, voce);
            Console.WriteLine($"  {cosa}: {riga} -> {voce} {v} s (atteso fra {minimo} e {massimo})");
            if (float.IsNaN(v) || v < minimo || v > massimo) Male($"{cosa}: {voce} {v} s invece di {minimo}-{massimo}");
        }
        // Quanto perde chi per un'azione (0 se niente in 1,5 s).
        float Perde(Sonda chi, Action azione)
        {
            Piena(chi);
            float prima = Vita(chi);
            azione();
            Aspetta(() => Vita(chi) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(chi);
        }
        float ColpoDiA() => Perde(b, () => a.Colpisci(0.1));
        float ColpoDiB() => Perde(a, () => b.Colpisci(0.1));
        // A colpisce B e legge lo stato di B appena il colpo e' finito, piu'
        // volte per mezzo secondo, finche' compare cerca (P5). Un effetto di
        // 1 s non si puo' leggere dopo ColpoDiA: Colpisci tiene 0,4 s, Perde
        // aspetta il danno e poi altri 0,4 s, e si arriva a circa un secondo.
        // Rende il danno e l'ultima riga letta.
        (float perso, string stato) ColpoDiAELeggi(string cerca)
        {
            Piena(b);
            float prima = Vita(b);
            var orologio = System.Diagnostics.Stopwatch.StartNew();
            a.Colpisci(0.1);
            string st = "(nessuna lettura)";
            Aspetta(() => (st = StatoDi(b)).Contains(cerca), 0.5);
            Console.WriteLine($"  (letto {orologio.ElapsedMilliseconds} ms dopo l'inizio del colpo)");
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.4);
            return (prima - Vita(b), st);
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi accolito", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca accolito");
            Pausa(0.4);
            Passiva(AbilityId.None);
            Piena(a, b);

            // 1. Cenere: senza, il colpo di A non rallenta B; con, B rallenta
            //    del 10%. Il rallentamento dura 1 s: si legge subito dopo il
            //    colpo, non dopo aver aspettato il danno (P5).
            var (persoSenza, stSenza) = ColpoDiAELeggi("rallentato");
            Controlla("colpo di A su B senza Cenere", persoSenza, 22f);
            Contiene("senza Cenere, B subito dopo il colpo", stSenza, "rallentato", deve: false);
            Passiva(AbilityId.EchoAsh);
            Contiene("Cenere in slot, A", StatoDi(a), "echi=cenere10");
            var (persoCon, stCon) = ColpoDiAELeggi("rallentato 10%");
            Controlla("colpo di A su B con Cenere", persoCon, 22f);
            Contiene("Cenere, B subito dopo il colpo", stCon, "rallentato 10%");
            Pulisci(b);

            // 2. Guscio duro: il Guscio vale 15 invece di 12 (12 x 1,25).
            Passiva(AbilityId.EchoHardShell);
            Atteso("Guscio con Guscio duro", Prova(AbilityId.EchoShell), ErrorCode.None);
            Contiene("Guscio duro, A", StatoDi(a), "barriera 15 ");
            Pulisci(a);

            // 3. Immoto: uno stordimento di 4 s su A dura 2,4 s, e anche
            //    un'immobilizzazione; senza, 4 s.
            Passiva(AbilityId.None);
            DurataFra("stordimento di 4 s senza Immoto", Effetto(a, "stordisci 4"), "stordito", 3.6f, 4.0f);
            Pulisci(a);
            Passiva(AbilityId.EchoUnmoved);
            DurataFra("stordimento di 4 s con Immoto", Effetto(a, "stordisci 4"), "stordito", 2.0f, 2.4f);
            Pulisci(a);
            DurataFra("immobilizzazione di 4 s con Immoto", Effetto(a, "immobile 4"), "immobile", 2.0f, 2.4f);
            Pulisci(a);

            // 4. Incanto pesante: il Sonno su B dura 5,2 s invece di 4.
            Passiva(AbilityId.None);
            Atteso("Sonno su B senza Incanto pesante", Prova(AbilityId.EchoSleep, PX + 1.5f, PZ), ErrorCode.None);
            DurataFra("Sonno senza Incanto pesante, B", StatoDi(b), "addormentato", 3.2f, 4.0f);
            Pulisci(b);
            Passiva(AbilityId.EchoHeavySpell);
            Atteso("Sonno su B con Incanto pesante", Prova(AbilityId.EchoSleep, PX + 1.5f, PZ), ErrorCode.None);
            DurataFra("Sonno con Incanto pesante, B", StatoDi(b), "addormentato", 4.4f, 5.2f);
            Pulisci(b);

            // 5. Vendetta: A col Guscio (12), B colpisce (22): la barriera si
            //    rompe e B perde 20.
            Passiva(AbilityId.EchoVengeance);
            Piena(a);
            Atteso("Guscio con Vendetta", Prova(AbilityId.EchoShell), ErrorCode.None);
            Contiene("Guscio, A", StatoDi(a), "barriera 12 ");
            Controlla("Vendetta: B colpisce A e perde", Perde(b, () => b.Colpisci(0.1)), 20f);
            Contiene("dopo il colpo, A senza barriera", StatoDi(a), "barriera", deve: false);
            Pulisci(a, b);
            Piena(a, b);

            // 6. Ultimo eco: A scende a 15 (sotto il 20%) con B a 1,5 m: B
            //    stordito; la seconda volta riposa.
            Passiva(AbilityId.EchoLastEcho);
            Contiene("Ultimo eco in slot, A", StatoDi(a), "ultimoeco20(pronto)");
            Ferita(a, 15);
            Contiene("Ultimo eco, B", StatoDi(b), "stordito ");
            Contiene("Ultimo eco dopo, A", StatoDi(a), "ultimoeco20(riposa)");
            Pulisci(b);
            Piena(a);
            Ferita(a, 10);
            Contiene("Ultimo eco che riposa, B", StatoDi(b), "stordito", deve: false);
            Pulisci(a, b);
            Piena(a, b);

            // 7. Sordo: B (Mago) tira il Dardo magico su A, 20; con Sordo 18.
            //    Il colpo di spada di B resta 22: non e un'abilita.
            Passiva(AbilityId.None);
            Pausa(0.15); Console.WriteLine($"  {b.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {b.ChiediAdmin("classe sblocca", "classe: ")}");
            Pausa(0.15); b.Admin("abilita sblocca mago");
            Pausa(0.4);
            Controlla("Dardo magico di B su A senza Sordo",
                Perde(a, () => Atteso("Dardo magico di B", ProvaDi(b, AbilityId.MageMagicBolt, 270f, a.Id), ErrorCode.None)), 20f);
            Passiva(AbilityId.EchoDeaf);
            Contiene("Sordo in slot, A", StatoDi(a), "echi=sordo10");
            Controlla("Dardo magico di B su A con Sordo",
                Perde(a, () => Atteso("Dardo magico di B", ProvaDi(b, AbilityId.MageMagicBolt, 270f, a.Id), ErrorCode.None)), 18f);
            Controlla("colpo di spada di B su A con Sordo", ColpoDiB(), 22f);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le sette passive dell'Accolito degli Echi fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j9a: le attive dell'Adepto dei Cristalli senza oggetti nel mondo. A e
    /// l'Adepto (con "evolvi adepto"), B un nemico con la spada di pietra,
    /// passive tolte. I danni si leggono sulla vita, gli effetti sulla riga di
    /// "effetto stato". Come la prova dell'Accolito.
    /// </summary>
    public static bool Adepto(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- adepto: Scheggia, Raggio, Palla di fuoco, Pioggia di schegge, Sovraccarico, Lancia di cristallo, Esplosione, Cristallizzare, Furia arcana");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        uint idComando = 900;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        // Mette l'attiva nel primo slot attivo, azzera le ricariche e la usa
        // guardando verso +X (dove sta B), col punto (tx, tz) se c'e.
        CommandResultMsg Prova(AbilityId id, float tx = 0f, float tz = 0f, double dopo = 0.2)
        {
            var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = id }));
            if (r == null || !r.Success) Male($"{id} nello slot: {Visto(r)}");
            Pausa(0.15); a.Admin("ricarica");
            r = Comanda(CommandType.UseAbility, P(new UseAbilityCommand { Ability = id, Yaw = 90f, TargetX = tx, TargetZ = tz }));
            Pausa(dopo);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Pulisci(params Sonda[] chi) { foreach (var s in chi) Effetto(a, $"azzera {s.Id}"); }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Quanto perde chi per un'azione (0 se niente in 1,5 s).
        float Perde(Sonda chi, Action azione)
        {
            Piena(chi);
            float prima = Vita(chi);
            azione();
            Aspetta(() => Vita(chi) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(chi);
        }
        float ColpoDiA() => Perde(b, () => a.Colpisci(0.1));
        float Magia(AbilityId id, float tx = 0f, float tz = 0f) =>
            Perde(b, () => Atteso(id.ToString(), Prova(id, tx, tz), ErrorCode.None));

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 1.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi adepto", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca adepto");
            Pausa(0.4);
            foreach (var slot in new byte[] { 0, 1 })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = AbilityId.None }));
                if (r == null || !r.Success) Male($"svuotare lo slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
            Piena(a, b);

            // 0. Senza niente: A su B 22.
            Controlla("colpo di A su B senza niente", ColpoDiA(), 22f);

            // 1. Scheggia: 25 danni; con B a 27 m non parte.
            Controlla("Scheggia su B a 1,5 m", Magia(AbilityId.CrystalShard), 25f);
            Tp(b, PX + 27f, PZ);
            Atteso("Scheggia con B a 27 m", Prova(AbilityId.CrystalShard), ErrorCode.AbilityNotUsable);

            // 2. Raggio: B a 5 m perde 30 in 1,5 s, A va piano mentre lo tiene;
            //    A stordito subito dopo spezza il Raggio.
            Tp(b, PX + 5f, PZ);
            Piena(b);
            float primaRaggio = Vita(b);
            Atteso("Raggio su B a 5 m", Prova(AbilityId.CrystalBeam), ErrorCode.None);
            string raggio = StatoDi(a);
            Contiene("Raggio, A lo tiene", raggio, "adepto=raggio");
            Contiene("Raggio, A va piano", raggio, "MoveSpeed -50%");
            Pausa(2.0);
            Controlla("Raggio, B perde in tutto", primaRaggio - Vita(b), 30f);
            Contiene("Raggio finito, A", StatoDi(a), "adepto=raggio", deve: false);
            Piena(b);
            primaRaggio = Vita(b);
            Atteso("Raggio su B, poi A stordito", Prova(AbilityId.CrystalBeam, dopo: 0.0), ErrorCode.None);
            Effetto(a, "stordisci 2");
            Pausa(2.0);
            float spezzato = primaRaggio - Vita(b);
            Console.WriteLine($"  Raggio spezzato, B perde: {spezzato} (atteso meno di 30)");
            if (spezzato >= 30f) Male($"Raggio spezzato: B perde {spezzato}, il Raggio non si e spezzato");
            Contiene("Raggio spezzato, A", StatoDi(a), "MoveSpeed -50%", deve: false);
            Pulisci(a, b);

            // 3. Palla di fuoco sul punto di B: 35 subito, poi brucia 15 in 3 s;
            //    su un punto a 15 m da B niente.
            Piena(b);
            float primaFuoco = Vita(b);
            Atteso("Palla di fuoco su B", Prova(AbilityId.CrystalFireball, PX + 5f, PZ, dopo: 0.5), ErrorCode.None);
            Controlla("Palla di fuoco, B subito", primaFuoco - Vita(b), 35f);
            Contiene("Palla di fuoco, B brucia", StatoDi(b), "(Palla di fuoco)");
            Pausa(3.5);
            Controlla("Palla di fuoco, B in tutto", primaFuoco - Vita(b), 50f);
            Pulisci(b);
            Controlla("Palla di fuoco lontano da B", Magia(AbilityId.CrystalFireball, PX + 5f, PZ + 15f), 0f);

            // 4. Pioggia di schegge sul punto di B: 4 colpi da 10 in 2 s.
            Piena(b);
            float primaPioggia = Vita(b);
            Atteso("Pioggia di schegge su B", Prova(AbilityId.CrystalShardRain, PX + 5f, PZ, dopo: 2.5), ErrorCode.None);
            Controlla("Pioggia di schegge, B in tutto", primaPioggia - Vita(b), 40f);
            Pulisci(b);

            // 5. Sovraccarico: la Scheggia dopo fa 35 (25 x 1,4), quella dopo
            //    ancora 25.
            Atteso("Sovraccarico", Prova(AbilityId.CrystalOvercharge), ErrorCode.None);
            Contiene("Sovraccarico, A", StatoDi(a), "adepto=sovraccarico40");
            Controlla("Scheggia col Sovraccarico", Magia(AbilityId.CrystalShard), 35f);
            Contiene("Sovraccarico consumato, A", StatoDi(a), "sovraccarico", deve: false);
            Controlla("Scheggia dopo il Sovraccarico", Magia(AbilityId.CrystalShard), 25f);

            // 6. Lancia di cristallo: B a 20 m sulla linea 45; a 32 m 0.
            Tp(b, PX + 20f, PZ);
            Controlla("Lancia di cristallo su B a 20 m", Magia(AbilityId.CrystalLance), 45f);
            Tp(b, PX + 32f, PZ);
            Controlla("Lancia di cristallo con B a 32 m", Magia(AbilityId.CrystalLance), 0f);

            // 7. Esplosione: B a 3 m 40; a 6 m 0.
            Tp(b, PX + 3f, PZ);
            Controlla("Esplosione con B a 3 m", Magia(AbilityId.CrystalExplosion), 40f);
            Tp(b, PX + 6f, PZ);
            Controlla("Esplosione con B a 6 m", Magia(AbilityId.CrystalExplosion), 0f);

            // 8. Cristallizzare: B a 10 m; subito niente, dopo 3 s 80.
            Tp(b, PX + 10f, PZ);
            Piena(b);
            float primaCristallo = Vita(b);
            Atteso("Cristallizzare su B a 10 m", Prova(AbilityId.CrystalCrystallize), ErrorCode.None);
            Contiene("Cristallizzare, A", StatoDi(a), "cristalli1");
            Controlla("Cristallizzare, B subito", primaCristallo - Vita(b), 0f);
            Pausa(3.2);
            Controlla("Cristallizzare, B dopo 3 s", primaCristallo - Vita(b), 80f);
            Contiene("Cristallizzare esploso, A", StatoDi(a), "cristalli", deve: false);

            // 9. Furia arcana: +30% danno delle abilita (la Scheggia fa 33) e
            //    ricariche -30%; il colpo di spada resta 22.
            Tp(b, PX + 1.5f, PZ);
            Atteso("Furia arcana", Prova(AbilityId.CrystalArcaneFury), ErrorCode.None);
            string furia = StatoDi(a);
            Contiene("Furia arcana, A", furia, "adepto=furia30");
            Contiene("Furia arcana, ricariche", furia, "CooldownReduction +30%");
            Controlla("Scheggia con la Furia arcana", Magia(AbilityId.CrystalShard), 33f);
            Controlla("colpo di A su B con la Furia arcana", ColpoDiA(), 22f);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le nove attive dell'Adepto dei Cristalli fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j9b: la Fiamma persistente dell'Adepto dei Cristalli, zona nel mondo.
    /// A e l'Adepto, B un nemico a 8 m. La fiamma accesa su B si vede come
    /// entita (tipo, raggio 4, fazione di A), brucia 10 al secondo per 6 s (60
    /// in tutto, il primo colpo subito) e poi sparisce; una seconda fiamma
    /// toglie la prima, e chi resta fuori dalla zona non brucia. Come la prova
    /// dell'Adepto.
    /// </summary>
    public static bool FiammaPersistente(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- fiamma persistente: zona che brucia, una per giocatore");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        uint idComando = 950;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        // Mette la Fiamma nel primo slot attivo, azzera le ricariche e la accende
        // sul punto (tx, tz), guardando verso +X (dove sta B).
        void Fiamma(string cosa, float tx, float tz)
        {
            var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = AbilityId.CrystalLingeringFlame }));
            if (r == null || !r.Success) Male($"Fiamma persistente nello slot: {Visto(r)}");
            a.Admin("ricarica");
            r = Comanda(CommandType.UseAbility, P(new UseAbilityCommand
                { Ability = AbilityId.CrystalLingeringFlame, Yaw = 90f, TargetX = tx, TargetZ = tz }));
            Console.WriteLine($"  {cosa}: {Visto(r)}");
            if (r == null || !r.Success) Male($"{cosa}: atteso riuscito");
        }
        List<EntityState> Fiamme()
        {
            lock (a.Mondo) return a.Mondo.Values.Where(e => e.Type == EntityType.LingeringFlame && a.Vede(e.EntityId)).ToList();
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 8f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi adepto", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca adepto");
            Pausa(0.4);
            foreach (var slot in new byte[] { 0, 1 })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = AbilityId.None }));
                if (r == null || !r.Success) Male($"svuotare lo slot passivo {slot}: {Visto(r)}");
            }
            Pausa(0.3);
            Piena(a, b);

            // 1. Accesa su B: si vede, brucia 60 in 6 s, poi sparisce.
            float prima = Vita(b);
            var orologio = System.Diagnostics.Stopwatch.StartNew();
            Fiamma("Fiamma persistente su B", PX + 8f, PZ);
            EntityState f = null;
            Aspetta(() => (f = Fiamme().FirstOrDefault()) != null, 2);
            if (f == null) Male("la fiamma non si vede");
            else
            {
                uint fazione = (f.Flags >> 8) & 0xFF;
                Console.WriteLine($"  la fiamma: id={f.EntityId} in ({f.X:F1}, {f.Z:F1}), raggio {f.Extra1}, secondi {f.Extra0}, fazione {fazione}");
                if (Dist(f.X, f.Z, PX + 8f, PZ) > 0.5f) Male("la fiamma non e' sul punto del comando");
                if (f.Extra1 != 4f) Male($"raggio {f.Extra1} invece di 4");
                if (fazione != 1) Male($"fazione {fazione} invece di 1 (quella di A)");
            }
            bool primoSubito = Aspetta(() => Vita(b) < prima, 1.0);
            Console.WriteLine($"  primo colpo entro un secondo: {primoSubito} (dopo {orologio.ElapsedMilliseconds} ms)");
            if (!primoSubito) Male("la fiamma non brucia subito");
            Aspetta(() => orologio.Elapsed.TotalSeconds >= 6.8, 8);
            Controlla("B dentro la fiamma per tutta la durata perde", prima - Vita(b), 60f);
            bool sparita = Aspetta(() => Fiamme().Count == 0, 2);
            Console.WriteLine($"  dopo {orologio.ElapsedMilliseconds} ms la fiamma {(sparita ? "e' sparita" : "c'e' ancora")}");
            if (!sparita) Male("la fiamma non sparisce dopo 6 s");
            Pausa(0.5);
            float dopo = Vita(b);
            Pausa(1.2);
            Controlla("finita la fiamma, B in un secondo perde", dopo - Vita(b), 0f);

            // 2. Una seconda fiamma toglie la prima; fuori dalla zona non si brucia.
            Piena(b);
            prima = Vita(b);
            Fiamma("Fiamma persistente su B, di nuovo", PX + 8f, PZ);
            Aspetta(() => prima - Vita(b) >= 20f, 3);
            Fiamma("Fiamma persistente lontano da B", PX, PZ + 10f);
            Pausa(0.3);
            float aDue = prima - Vita(b);
            Pausa(2.2);
            int quante = Fiamme().Count;
            var ultima = Fiamme().FirstOrDefault();
            Console.WriteLine($"  fiamme di A che si vedono: {quante}" + (ultima == null ? "" : $", in ({ultima.X:F1}, {ultima.Z:F1})"));
            if (quante != 1) Male($"{quante} fiamme invece di una sola");
            else if (Dist(ultima.X, ultima.Z, PX, PZ + 10f) > 0.5f) Male("e' rimasta la fiamma vecchia invece della nuova");
            Controlla("B, spostata la fiamma lontano, perde ancora", prima - Vita(b) - aDue, 0f);
            Controlla("B prima di spostare la fiamma aveva perso", aDue, 20f);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: la Fiamma persistente brucia 10 al secondo per 6 s chi ci sta dentro, e se ne accende una sola");
        return ok;
    }

    /// <summary>
    /// A14p: le evoluzioni del Mago. Il comando Evolve rifiuta senza Mago
    /// principale, col Mago non sbloccato, con l'evoluzione non aperta, con una
    /// classe che non e un'evoluzione. L'Accolito si apre a chi ha colpito un
    /// Divoratore quando muore (A si, B che non l'ha colpito no); evolvendo, le
    /// Comuni del Mago diventano altrettante Comuni dell'Accolito, arrivano le
    /// sue base e la principale cambia. Il Discepolo si apre solo col comando
    /// admin; ci si evolve tornando Mago, e si torna all'Accolito cambiando
    /// classe. L'Adepto (dono del rituale Raro da Mago) e nella prova "il tiro
    /// nuovo dei rituali: il dono".
    /// </summary>
    public static bool EvoluzioniDelMago(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- evoluzioni del mago: condizioni, Evolve, comuni convertite, ritorno");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -155f, PZ = 245f;   // lontano da tutto, come le altre prove delle abilita
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        uint idComando = 140;
        CommandResultMsg Manda(CommandType tipo, byte[] contenuto)
        {
            uint id = idComando++;
            Pausa(0.15);
            a.Comando(id, tipo, contenuto);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(id)) != null, 5);
            Pausa(0.3);   // lo stato delle abilita arriva subito dopo l'esito
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            string visto = r == null ? "nessuna risposta" : r.Success ? "riuscito" : $"rifiutato {r.ErrorCode}";
            Console.WriteLine($"  {cosa}: {visto}");
            bool va = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            if (!va) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        CommandResultMsg Evolvi(ClassId c) => Manda(CommandType.Evolve, P(new EvolveCommand { Into = c }));
        CommandResultMsg Scegli(ClassId c) => Manda(CommandType.ChooseClass, P(new ChooseClassCommand { Class = c }));
        AbilityId[] Comuni(Sonda s, ClassId c) =>
            (s.Abilita?.Unlocked ?? Array.Empty<AbilityProgress>())
                .Select(u => u.Id).Where(id => AbilityIds.ClassOf(id) == c && AbilityIds.GradeOf(id) == Grade.Common).ToArray();
        bool Aperta(Sonda s, ClassId c) => s.Abilita?.EvolutionsOpen?.Contains(c) == true;
        bool Sbloccata(ClassId c) => a.Abilita?.Classes?.Any(x => x.Class == c && x.Unlocked) == true;

        a.Admin("setfaction 1"); b.Admin("setfaction 2");
        foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
        a.Admin("echi uccidi");
        Tp(a, PX, PZ); Tp(b, PX + 30f, PZ);
        Pausa(0.5);

        // 1. i rifiuti
        Atteso("Evolve senza classe", Evolvi(ClassId.EchoAcolyte), ErrorCode.NotAllowed);
        Atteso("principale Mago", Scegli(ClassId.Mage), ErrorCode.None);
        Atteso("Evolve col Mago non sbloccato", Evolvi(ClassId.CrystalAdept), ErrorCode.NotAllowed);
        Console.WriteLine($"  classe sblocca -> {a.ChiediAdmin("classe sblocca", "classe: ")}");
        Atteso("Evolve in un'evoluzione non aperta", Evolvi(ClassId.EchoAcolyte), ErrorCode.NotAllowed);
        Atteso("Evolve nel Guerriero", Evolvi(ClassId.Warrior), ErrorCode.InvalidCommand);

        // 2. l'Accolito: A colpisce un Divoratore, che muore; B c'e ma non
        //    l'ha colpito
        a.Admin("echi evoca Epic");
        Pausa(0.6);
        var echi = a.ChiediAdmin("echi", "echi: ") ?? "";
        Console.WriteLine($"  echi: {echi}");
        if (!echi.Contains("divoratori 1")) Male("'echi evoca Epic' doveva chiamare un Divoratore");
        a.Admin("echi colpisci");
        Pausa(0.3);
        if (Aperta(a, ClassId.EchoAcolyte)) Male("l'Accolito si e' aperto prima che il Divoratore morisse");
        a.Admin("echi uccidi");
        if (!Aspetta(() => Aperta(a, ClassId.EchoAcolyte), 4)) Male("alla morte del Divoratore l'Accolito non si e' aperto per A");
        if (!Aspetta(() => a.HaLetto("puoi diventare Accolito"), 3)) Male("l'apertura dell'Accolito non e' stata detta in chat");
        Pausa(0.3);
        if (Aperta(b, ClassId.EchoAcolyte)) Male("l'Accolito si e' aperto anche per B, che non aveva colpito");
        Console.WriteLine($"  evoluzioni aperte: A={string.Join(",", a.Abilita?.EvolutionsOpen ?? Array.Empty<ClassId>())} " +
                          $"B={string.Join(",", b.Abilita?.EvolutionsOpen ?? Array.Empty<ClassId>())}");

        // 3. evolvere: due Comuni del Mago diventano due Comuni dell'Accolito
        Console.WriteLine($"  {a.ChiediAdmin("abilita sblocca 1310", "abilita sblocca: ")}");
        Console.WriteLine($"  {a.ChiediAdmin("abilita sblocca 1360", "abilita sblocca: ")}");
        Pausa(0.3);
        Atteso("Evolve nell'Accolito", Evolvi(ClassId.EchoAcolyte), ErrorCode.None);
        Aspetta(() => a.Abilita?.MainClass == ClassId.EchoAcolyte, 3);
        var mago = Comuni(a, ClassId.Mage);
        var accolito = Comuni(a, ClassId.EchoAcolyte);
        Console.WriteLine($"  principale={a.Abilita?.MainClass} comuni del Mago={string.Join(",", mago.Select(x => (int)x))} " +
                          $"comuni dell'Accolito={string.Join(",", accolito.Select(x => (int)x))}");
        if (a.Abilita?.MainClass != ClassId.EchoAcolyte) Male("dopo Evolve la principale doveva essere l'Accolito");
        if (!Sbloccata(ClassId.EchoAcolyte)) Male("dopo Evolve l'Accolito doveva essere sbloccato");
        if (accolito.Length != 2) Male($"attese 2 Comuni dell'Accolito al posto di quelle del Mago, viste {accolito.Length}");
        if (mago.Length != 2) Male("le Comuni del Mago dovevano restare sul Mago");
        var basi = new[] { AbilityId.EchoAshTouch, AbilityId.EchoDarkSkin, AbilityId.EchoDarkTemper, AbilityId.EchoDeaf };
        if (!basi.All(x => a.Abilita?.Unlocked.Any(u => u.Id == x) == true)) Male("mancano le base dell'Accolito");
        if (!(a.Abilita?.ClassActiveSlots ?? Array.Empty<AbilityId>()).Contains(AbilityId.EchoAshTouch))
            Male("le attive base dell'Accolito dovevano andare negli slot vuoti");
        if (!Aspetta(() => a.HaLetto("diventa Accolito degli Echi"), 3)) Male("l'evoluzione non e' stata detta in chat");
        Atteso("Evolve di nuovo, dall'Accolito", Evolvi(ClassId.EchoAcolyte), ErrorCode.NotAllowed);

        // 4. il Discepolo: solo col comando admin; si evolve tornando Mago
        Atteso("Evolve nel Discepolo, non aperto", Evolvi(ClassId.RootedDisciple), ErrorCode.NotAllowed);
        var apri = a.ChiediAdmin("evoluzione apri discepolo", "evoluzione: ");
        Console.WriteLine($"  evoluzione apri discepolo -> {apri}");
        if (apri != "RootedDisciple aperta") Male("'evoluzione apri discepolo' doveva aprire il Discepolo");
        Atteso("tornare Mago", Scegli(ClassId.Mage), ErrorCode.None);
        Atteso("Evolve nel Discepolo", Evolvi(ClassId.RootedDisciple), ErrorCode.None);
        var disc = Comuni(a, ClassId.RootedDisciple);
        Console.WriteLine($"  principale={a.Abilita?.MainClass} comuni del Discepolo={string.Join(",", disc.Select(x => (int)x))}");
        if (a.Abilita?.MainClass != ClassId.RootedDisciple) Male("dopo Evolve la principale doveva essere il Discepolo");
        if (disc.Length != 2) Male($"attese 2 Comuni del Discepolo, viste {disc.Length}");
        Atteso("tornare all'Accolito cambiando classe", Scegli(ClassId.EchoAcolyte), ErrorCode.None);
        if (Comuni(a, ClassId.EchoAcolyte).Length != 2) Male("tornando all'Accolito le sue Comuni dovevano essere ancora quelle");
        var riga = a.ChiediAdmin("evoluzione stato", "evoluzione: ");
        Console.WriteLine($"  evoluzione stato -> {riga}");
        if (riga != "aperte=RootedDisciple,EchoAcolyte") Male("'evoluzione stato' doveva dire Discepolo e Accolito");

        // Le prove dopo trovano le sonde come prima.
        a.Admin("echi uccidi");
        foreach (var s in new[] { a, b }) { s.Admin("abilita azzera"); s.Admin("effetto azzera"); s.Admin("clearinv"); }
        Pausa(0.5);
        if (ok) Console.WriteLine("  OK: le evoluzioni si aprono con la loro condizione e si raggiungono solo dal Mago");
        return ok;
    }

    /// <summary>
    /// A14j9c: le passive dell'Adepto dei Cristalli con un effetto loro. A e
    /// l'Adepto, B un nemico a 5 m. Ogni passiva va da sola nel primo slot
    /// passivo e si misura con la Scheggia (25 danni senza niente) letta sulla
    /// vita di B: Brillanza 27, Vetro 31 e vita massima di A 90, Bruciatura 25
    /// piu 3 in 3 s, Gittata arcana la Scheggia a 28 m, Critico arcano
    /// l'ottava 50, Cuore freddo 30 su B rallentato o immobile, Risonanza 26 e
    /// 28 dopo uno e due colpi, al piu 31 (+25%). Come la prova dell'Adepto.
    /// </summary>
    public static bool PassiveAdepto(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- passive dell'adepto: Brillanza, Vetro, Bruciatura, Gittata arcana, Critico arcano, Cuore freddo, Risonanza");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        string Effetto(Sonda s, string riga) { Pausa(0.15); return s.ChiediAdmin("effetto " + riga, "effetto: ") ?? "(nessuna risposta)"; }
        string StatoDi(Sonda s) => Effetto(a, s == a ? "stato" : $"stato {s.Id}");
        uint idComando = 1000;
        CommandResultMsg Comanda(CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            a.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = a.Esito(n)) != null, 5);
            return r;
        }
        // La Scheggia su B (guardando verso +X), ricariche azzerate.
        CommandResultMsg Scheggia(double dopo = 0.2)
        {
            Pausa(0.15); a.Admin("ricarica");
            var r = Comanda(CommandType.UseAbility, P(new UseAbilityCommand { Ability = AbilityId.CrystalShard, Yaw = 90f }));
            Pausa(dopo);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        void Controlla(string cosa, float visto, float atteso)
        {
            Console.WriteLine($"  {cosa}: {visto} (atteso {atteso})");
            if (visto != atteso) Male($"{cosa}: {visto} invece di {atteso}");
        }
        void Contiene(string cosa, string riga, string pezzo, bool deve = true)
        {
            Console.WriteLine($"  {cosa}: {riga}");
            if (riga.Contains(pezzo) != deve) Male($"{cosa}: {(deve ? "manca" : "non doveva esserci")} '{pezzo}'");
        }
        // Quanto perde B per una Scheggia (0 se niente in 1,5 s).
        float ColpoScheggia()
        {
            Piena(b);
            float prima = Vita(b);
            Atteso("Scheggia", Scheggia(), ErrorCode.None);
            Aspetta(() => Vita(b) < prima, 1.5);
            Pausa(0.4);
            return prima - Vita(b);
        }
        // Solo questa passiva nel primo slot (None = nessuna), e A ripulito.
        void Passiva(AbilityId id)
        {
            foreach (var (slot, ab) in new[] { ((byte)0, id), ((byte)1, AbilityId.None) })
            {
                var r = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.ClassPassive, Slot = slot, Ability = ab }));
                if (r == null || !r.Success) Male($"{(ab == AbilityId.None ? "svuotare" : ab.ToString())} nello slot passivo {slot}: {Visto(r)}");
            }
            Effetto(a, "azzera");   // si riparte senza Risonanza e senza conto del Critico
            Effetto(a, $"azzera {b.Id}");
            Pausa(0.3);
        }
        // La vita massima di A: gli si da' tutta la vita che puo' avere.
        float VitaMaxA()
        {
            a.Admin("sethp 1000");
            Pausa(0.6);
            return Vita(a);
        }

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b })
            {
                s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera");
                s.Admin("give StoneSword 1");
                Aspetta(() => s.Istanze.Values.Any(v => v.Tipo == ItemType.StoneSword), 5);
                s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
                s.Posizione(0);
            }
            Tp(a, PX, PZ); Tp(b, PX + 5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi adepto", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca adepto");
            Pausa(0.4);
            var rs = Comanda(CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = AbilityId.CrystalShard }));
            if (rs == null || !rs.Success) Male($"Scheggia nello slot: {Visto(rs)}");
            Passiva(AbilityId.None);
            Piena(a, b);

            // 0. Senza passive: la Scheggia fa 25.
            Controlla("Scheggia senza passive", ColpoScheggia(), 25f);

            // 1. Brillanza: +8%, 27.
            Passiva(AbilityId.CrystalBrilliance);
            Contiene("Brillanza, A", StatoDi(a), "brillanza8");
            Controlla("Scheggia con Brillanza", ColpoScheggia(), 27f);

            // 2. Vetro: +25%, 31; la vita massima di A scende a 90 e torna a 100.
            Passiva(AbilityId.CrystalGlass);
            Controlla("Scheggia con Vetro", ColpoScheggia(), 31f);
            Controlla("vita massima di A con Vetro", VitaMaxA(), 90f);
            Passiva(AbilityId.None);
            Controlla("vita massima di A senza Vetro", VitaMaxA(), 100f);

            // 3. Bruciatura: 25 subito, poi brucia il 10% (3) in 3 s.
            Passiva(AbilityId.CrystalBurn);
            Piena(b);
            float primaBrucia = Vita(b);
            Atteso("Scheggia con Bruciatura", Scheggia(0.5), ErrorCode.None);
            Contiene("Bruciatura, B", StatoDi(b), "(Bruciatura)");
            Pausa(3.5);
            Controlla("Bruciatura, B in tutto", primaBrucia - Vita(b), 28f);
            Passiva(AbilityId.None);
            Controlla("senza Bruciatura, B dopo la Scheggia", ColpoScheggia(), 25f);
            Contiene("senza Bruciatura, B", StatoDi(b), "Bruciatura", deve: false);

            // 4. Gittata arcana: +20%, la Scheggia (25 m) arriva a B a 28 m.
            Tp(b, PX + 28f, PZ);
            Atteso("Scheggia su B a 28 m senza Gittata arcana", Scheggia(), ErrorCode.AbilityNotUsable);
            Passiva(AbilityId.CrystalArcaneRange);
            Controlla("Scheggia su B a 28 m con Gittata arcana", ColpoScheggia(), 25f);
            Tp(b, PX + 32f, PZ);
            Atteso("Scheggia su B a 32 m con Gittata arcana", Scheggia(), ErrorCode.AbilityNotUsable);
            Tp(b, PX + 5f, PZ);

            // 5. Critico arcano: una su otto fa il doppio, contata.
            Passiva(AbilityId.CrystalArcaneCritical);
            Contiene("Critico arcano, A", StatoDi(a), "critico8:0");
            var colpi = new List<float>();
            for (int i = 0; i < 9; i++) colpi.Add(ColpoScheggia());
            Console.WriteLine($"  Critico arcano, nove Schegge: {string.Join(" ", colpi)} (attese 25 x7, 50, 25)");
            if (colpi.Take(7).Any(c => c != 25f) || colpi[7] != 50f || colpi[8] != 25f)
                Male("Critico arcano: l'ottava Scheggia deve fare 50 e le altre 25");
            Contiene("Critico arcano dopo nove, A", StatoDi(a), "critico8:1");

            // 6. Cuore freddo: +20% su B rallentato o immobile, 30; se no 25.
            Passiva(AbilityId.CrystalColdHeart);
            Controlla("Scheggia con Cuore freddo, B libero", ColpoScheggia(), 25f);
            Effetto(a, $"rallenta 30 6 {b.Id}");
            Controlla("Scheggia con Cuore freddo, B rallentato", ColpoScheggia(), 30f);
            Effetto(a, $"azzera {b.Id}");
            Effetto(a, $"immobile 4 {b.Id}");
            Controlla("Scheggia con Cuore freddo, B immobile", ColpoScheggia(), 30f);
            Effetto(a, $"azzera {b.Id}");

            // 7. Risonanza: ogni colpo +5% per 5 s, fino a +25%: 25, 26, 28,
            //    29, 30, 31, 31.
            Passiva(AbilityId.CrystalResonance);
            var serie = new List<float>();
            for (int i = 0; i < 7; i++) serie.Add(ColpoScheggia());
            Console.WriteLine($"  Risonanza, sette Schegge: {string.Join(" ", serie)} (attese 25 26 28 29 30 31 31)");
            if (!serie.SequenceEqual(new[] { 25f, 26f, 28f, 29f, 30f, 31f, 31f }))
                Male("Risonanza: ogni Scheggia deve fare il 5% in piu' della prima, fino al 25%");
            Contiene("Risonanza al tetto, A", StatoDi(a), "risonanza25(+25)");
            Pausa(5.5);
            Contiene("Risonanza dopo 5 s, A", StatoDi(a), "risonanza25(+0)");
            Controlla("Scheggia con Risonanza scaduta", ColpoScheggia(), 25f);
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le sette passive dell'Adepto dei Cristalli fanno quello che dice il catalogo");
        return ok;
    }

    /// <summary>
    /// A14j8b: il Muro di cenere dell'Accolito degli Echi. A e l'Accolito
    /// (fazione 1) e guarda verso +X; B il nemico (fazione 2), con l'arco, a
    /// 3,5 m. Il muro nasce 2 m davanti ad A, lungo 6 m di traverso (lungo Z),
    /// per 5 s. Con il muro su: il Tiro mirato di B su A non parte (non c'e
    /// bersaglio), B che cammina verso A si ferma davanti al muro, A che
    /// cammina verso B ci passa. Finito il muro: sparisce, B passa e il Tiro
    /// mirato su A parte.
    /// </summary>
    public static bool MuroDiCenere(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- muro di cenere: ferma il passo e le frecce dei nemici, non di chi l'ha fatto");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const float PX = -150f, PZ = 250f;   // lo stesso punto delle prove delle armi
        const float MX = PX + 2f;            // l'asse del muro
        static byte[] P<T>(T v) => MessagePack.MessagePackSerializer.Serialize(v);
        bool Aspetta(Func<bool> cosa, double secondi) =>
            a.Attendi(() => { b.Attendi(() => true, 0.01); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static string Visto(CommandResultMsg r) => r == null ? "nessuna risposta" : r.Success ? "riuscito" : "rifiutato " + r.ErrorCode;
        float Vita(Sonda chi) => a.Stato(chi.Id).Vita;
        void Tp(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, x, z) < 0.5f, 6);
            s.Cammina(0f, 0f, 0.1);
        }
        void Piena(params Sonda[] chi)
        {
            foreach (var s in chi) s.Admin("sethp 1000");
            Aspetta(() => chi.All(s => Vita(s) >= 100f), 3);
            Pausa(0.3);
        }
        uint idComando = 940;
        CommandResultMsg Comanda(Sonda s, CommandType tipo, byte[] dati)
        {
            uint n = idComando++;
            Pausa(0.15);
            s.Comando(n, tipo, dati);
            CommandResultMsg r = null;
            Aspetta(() => (r = s.Esito(n)) != null, 5);
            return r;
        }
        void Atteso(string cosa, CommandResultMsg r, ErrorCode atteso)
        {
            bool giusto = r != null && (atteso == ErrorCode.None ? r.Success : !r.Success && r.ErrorCode == atteso);
            Console.WriteLine($"  {cosa}: {Visto(r)}{(giusto ? "" : $" (atteso {(atteso == ErrorCode.None ? "riuscito" : atteso.ToString())})")}");
            if (!giusto) Male($"{cosa}: atteso {(atteso == ErrorCode.None ? "riuscito" : "rifiutato " + atteso)}");
        }
        // A alza il muro guardando verso +X.
        CommandResultMsg Muro()
        {
            a.Admin("ricarica");
            return Comanda(a, CommandType.UseAbility, P(new UseAbilityCommand { Ability = AbilityId.EchoAshWall, Yaw = 90f }));
        }
        // B tira un Tiro mirato su A (bersaglio dato, guardando verso -X).
        CommandResultMsg TiroDiB()
        {
            b.Admin("ricarica");
            return Comanda(b, CommandType.UseAbility, P(new UseAbilityCommand { Ability = AbilityId.BowAimedShot, Yaw = 270f, TargetEntityId = a.Id }));
        }
        List<EntityState> Muri()
        {
            lock (a.Mondo) return a.Mondo.Values.Where(e => e.Type == EntityType.AshWall && !a.Spariti.Contains(e.EntityId)
                                                          && Dist(e.X, e.Z, PX, PZ) < 15f).ToList();
        }
        string Dove(List<EntityState> l) => l.Count == 0 ? "nessuno" : string.Join(" ", l.Select(e => $"({e.X:F1}, {e.Z:F1}) {e.Extra0}s {e.Extra1}m {e.Extra2}gradi"));

        try
        {
            a.Admin("setfaction 1"); b.Admin("setfaction 2");
            foreach (var s in new[] { a, b }) { s.Admin("clearinv"); s.Admin("abilita azzera"); s.Admin("effetto azzera"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Tp(a, PX, PZ); Tp(b, PX + 3.5f, PZ);
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("classe mago", "classe: ")}");
            Pausa(0.15); Console.WriteLine($"  {a.ChiediAdmin("evolvi accolito", "evolvi: ")}");
            Pausa(0.15); a.Admin("abilita sblocca accolito");
            Pausa(0.4);
            var rs = Comanda(a, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                { Kind = AbilitySlotKind.ClassActive, Slot = 0, Ability = AbilityId.EchoAshWall }));
            if (rs == null || !rs.Success) Male($"Muro di cenere nello slot: {Visto(rs)}");
            {
                Pausa(0.15);
                var r = b.ChiediAdmin("dai Bow epico", "dai: ");
                ulong id = r != null && ulong.TryParse(r.Split("id=").Last(), out var n) ? n : 0;
                if (id == 0 || !Aspetta(() => { lock (b.Zaino) return b.Istanze.ContainsKey(id); }, 5))
                    Male($"'dai Bow epico' non ha dato l'arco a B ({r ?? "nessuna risposta"})");
                b.Dotazione(ItemType.Bow, ItemType.None, SideItemType.None);
                b.Posizione(0);
                Pausa(0.15); b.Admin("abilita sblocca arco");
                b.Admin("give Arrow 20");
                Aspetta(() => b.Quanti(ItemType.Arrow) == 20, 3);
                Pausa(0.3);
                rs = Comanda(b, CommandType.SetAbilitySlot, P(new SetAbilitySlotCommand
                    { Kind = AbilitySlotKind.Weapon, Family = WeaponFamily.Bow, Slot = 0, Ability = AbilityId.BowAimedShot }));
                if (rs == null || !rs.Success) Male($"Tiro mirato nello slot di B: {Visto(rs)}");
            }
            Piena(a, b);

            // 0. Senza muro il Tiro mirato di B su A parte.
            Atteso("Tiro mirato di B su A, senza muro", TiroDiB(), ErrorCode.None);
            Piena(a, b);

            // 1. Il muro nasce 2 m davanti ad A, lungo 6 m, di traverso (180 gradi), per 5 s.
            Atteso("Muro di cenere", Muro(), ErrorCode.None);
            Aspetta(() => Muri().Count > 0, 3);
            var muri = Muri();
            Console.WriteLine($"  muro visto da A: {Dove(muri)} (atteso a ({MX}, {PZ}), 6 m, 180 gradi, 5 s)");
            if (muri.Count != 1 || Dist(muri[0].X, muri[0].Z, MX, PZ) > 0.6f) Male("il muro deve nascere 2 m davanti ad A");
            else if (muri[0].Extra1 != 6 || MathF.Abs(muri[0].Extra2 - 180f) > 1f) Male("il muro deve essere lungo 6 m, di traverso allo sguardo di A");
            else if (muri[0].Extra0 > 5f || muri[0].Extra0 < 3f) Male("il muro deve durare 5 s");

            // 2. Con il muro in mezzo il Tiro mirato di B su A non trova il bersaglio.
            Atteso("Tiro mirato di B su A, muro in mezzo", TiroDiB(), ErrorCode.AbilityNotUsable);

            // 3. B cammina verso A: si ferma davanti al muro.
            // Le sonde camminano piano (circa 1 m/s): B parte a 1,5 m dal muro
            // e cammina 2,5 s, che senza muro lo porterebbe oltre.
            b.Cammina(-1f, 0f, 2.5);
            Pausa(0.2);
            Console.WriteLine($"  B cammina verso A: arriva a x={b.X:F2} (il muro e' a x={MX}, B parte da {PX + 3.5f})");
            if (b.X < MX + 0.2f) Male("B non deve passare il muro di A");
            if (b.X > PX + 3.3f) Male("B deve essersi mosso fino al muro");

            // 4. Un muro nuovo (toglie il primo): A, che l'ha fatto, ci passa
            //    partendo a 1 m dal muro.
            Tp(b, PX + 3.5f, PZ);
            Atteso("Muro di cenere, di nuovo", Muro(), ErrorCode.None);
            Tp(a, PX + 1f, PZ);
            a.Cammina(1f, 0f, 2.0);
            Pausa(0.2);
            Console.WriteLine($"  A cammina verso B: arriva a x={a.X:F2} (il muro e' a x={MX})");
            if (a.X < MX + 0.5f) Male("A deve passare il suo muro");
            Tp(a, PX, PZ);
            if (Muri().Count != 1) Male($"col secondo muro deve essercene uno solo, visti: {Dove(Muri())}");

            // 5. Finito il muro sparisce; B passa e il Tiro mirato su A riparte.
            bool finito = Aspetta(() => Muri().Count == 0, 7);
            Console.WriteLine($"  muro finito: {(finito ? "sparito" : "ancora li: " + Dove(Muri()))}");
            if (!finito) Male("il muro deve sparire dopo 5 s");
            Piena(a, b);
            Atteso("Tiro mirato di B su A, muro finito", TiroDiB(), ErrorCode.None);
            Tp(b, PX + 3.5f, PZ);
            b.Cammina(-1f, 0f, 3.0);
            Pausa(0.2);
            Console.WriteLine($"  B cammina verso A, senza muro: arriva a x={b.X:F2}");
            if (b.X > MX - 0.5f) Male("finito il muro B deve passare");
        }
        finally
        {
            foreach (var s in new[] { a, b }) { s.Admin("setfaction 1"); s.Admin("effetto azzera"); s.Admin("abilita azzera"); s.Admin("clearinv"); s.Admin("sethp 1000"); }
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            b.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: il muro di cenere ferma il passo e le frecce dei nemici, e lascia passare chi l'ha fatto");
        return ok;
    }
    // ---- le vene di cristallo col grado (A9a) ----------------------------------
    //
    // Al posto dei cristalli senza grado: vene da scavare, il grado dipende
    // dall'isola, danno un cristallo solo, ricrescono in 15 minuti a terra piena,
    // piu' lente sulla terra ferita, mai sulla terra morta. Il doppio al centro
    // nell'era rigogliosa lo prova "era rigogliosa".

    /// Legge "id 40012, x -3.50, z 8.25" (risposta di "vene trova").
    static bool LeggiVena(string riga, out ulong id, out float x, out float z)
    {
        id = 0; x = z = 0f;
        var p = riga?.Split(", ");
        return p is { Length: 3 } &&
               ulong.TryParse(p[0].Substring(3), out id) &&
               float.TryParse(p[1].Substring(2), System.Globalization.NumberStyles.Float, Inv, out x) &&
               float.TryParse(p[2].Substring(2), System.Globalization.NumberStyles.Float, Inv, out z);
    }

    public static bool VeneDiCristallo(string token, string host, int port)
    {
        Console.WriteLine("--- vene di cristallo: il grado secondo l'isola, una a una, ricrescono con la terra");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        s.Admin("setvitality 1");
        s.Admin("clearinv");

        var conto = s.ChiediAdmin("vene", "vene: ");
        Console.WriteLine($"  vene (Comuni/Rare/Epiche): {conto}");
        if (conto == null || !conto.Contains("fazione 100/0/0, intermedie 144/36/0, centro 0/9/3,"))
        { Console.WriteLine("  FALLITA: le vene per zona non sono quelle decise"); ok = false; }
        if (conto == null || !conto.EndsWith("santuario 0, vecchi 0"))
        { Console.WriteLine("  FALLITA: vene dentro il santuario, o cristalli senza grado ancora a terra"); ok = false; }

        int Cristalli(byte grado)
        {
            lock (s.Zaino) return s.Zaino.TryGetValue((ItemType.Crystal, grado), out int n) ? n : 0;
        }

        // Secondi alla ricrescita, -1 se la vena e' piena o non c'e'.
        int FraQuanto(ulong id)
        {
            var r = s.ChiediAdmin($"vene stato {id}", "stato vena: ");
            if (r == null || !r.StartsWith("piena no")) return -1;
            return int.TryParse(r.Substring(r.LastIndexOf(' ') + 1), out int n) ? n : -1;
        }

        // Va sulla vena piena piu' vicina di quel grado, la vede e la scava.
        ulong Scava(byte grado)
        {
            var r = s.ChiediAdmin($"vene trova {grado}", "vena: ");
            if (!LeggiVena(r, out ulong id, out float x, out float z))
            { Console.WriteLine($"  FALLITA: nessuna vena di grado {grado} ({r})"); return 0; }
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            if (!s.Attendi(() => Dist(s.X, s.Z, x, z) < 1f && s.Visto(id) is { Extra0: > 0.99f }, 12))
            { Console.WriteLine($"  FALLITA: la vena {id} di grado {grado} non si vede piena"); return 0; }
            var vista = s.Visto(id);
            if (vista.Type != EntityType.CrystalVein || (int)vista.Extra3 != grado)
            { Console.WriteLine($"  FALLITA: la vena {id} arriva come {vista.Type} di grado {vista.Extra3}"); return 0; }

            int prima = Cristalli(grado);
            s.Raccogli(id);
            s.Attendi(() => Cristalli(grado) > prima, 4);
            s.Attendi(() => false, 0.8);
            s.Raccogli(id);   // gia' vuota: non deve dare altro
            bool vuota = s.Attendi(() => s.Visto(id) is { Extra0: < 0.01f }, 4);
            s.Attendi(() => false, 0.8);
            int presi = Cristalli(grado) - prima;
            Console.WriteLine($"  vena {id} di grado {grado}: due colpi, {presi} cristalli, a video {(vuota ? "vuota" : "ANCORA PIENA")}");
            if (presi != 1 || !vuota) { Console.WriteLine("  FALLITA: una vena deve dare un cristallo solo e restare vuota"); ok = false; }
            return id;
        }

        try
        {
            ulong comune = Scava(1), rara = Scava(2), epica = Scava(3);
            if (comune == 0 || rara == 0 || epica == 0) return false;

            int fra = FraQuanto(comune);
            Console.WriteLine($"  a terra piena ricresce fra {fra} s");
            if (fra < 870 || fra > 900) { Console.WriteLine("  FALLITA: attesi 15 minuti"); ok = false; }

            s.Admin("vene matura");
            s.Attendi(() => false, 2.5);
            if (FraQuanto(comune) != -1 || FraQuanto(epica) != -1)
            { Console.WriteLine("  FALLITA: scaduto il tempo le vene non sono ricresciute"); ok = false; }

            // Terra a meta': ci mette il doppio.
            s.Admin("setvitality 0.5");
            ulong ferita = Scava(1);
            int fraFerita = FraQuanto(ferita);
            Console.WriteLine($"  con la terra al 50% ricresce fra {fraFerita} s");
            if (fraFerita < 1760 || fraFerita > 1800) { Console.WriteLine("  FALLITA: attesi 30 minuti"); ok = false; }

            // Terra morta: anche a tempo scaduto non torna. Guarita, si'.
            s.Admin("setvitality 0.02");
            s.Admin("vene matura");
            s.Attendi(() => false, 2.5);
            int fraMorta = FraQuanto(ferita);
            Console.WriteLine($"  sulla terra morta, a tempo scaduto: {(fraMorta < 0 ? "RICRESCIUTA" : $"ancora vuota, ricontrolla fra {fraMorta} s")}");
            if (fraMorta < 0) { Console.WriteLine("  FALLITA: sulla terra morta la vena e' ricresciuta"); ok = false; }

            s.Admin("setvitality 1");
            s.Admin("vene matura");
            s.Attendi(() => false, 2.5);
            if (FraQuanto(ferita) != -1)
            { Console.WriteLine("  FALLITA: guarita la terra la vena non e' tornata"); ok = false; }
        }
        finally
        {
            s.Admin("setvitality 1");
            s.Admin("vene matura");
            s.Admin("clearinv");
            s.Admin("tp 30 30");
            s.Attendi(() => false, 2);
        }

        if (ok) Console.WriteLine("  OK: ogni zona il suo grado, un cristallo per vena, ricrescita secondo la terra");
        return ok;
    }

    // ---- il tetto dei Precursori (A9c) -----------------------------------------
    //
    // Il tetto e' il catalogo degli unici (oggetti e abilita') piu' 4. Il conto vede ogni Precursore
    // che esiste, una volta sola: negli zaini (anche di chi non e' collegato),
    // nei bauli, a terra, sugli Araldi, sui mini boss dell'orda, e gli unici
    // forgiati; e le abilita' uniche prese (A9c2), finche' chi le porta non le
    // perde. Si guarda quanto si muove rispetto a com'era il mondo.

    public static bool TettoDeiPrecursori(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- tetto dei precursori: unici del catalogo piu' 4, e ogni Precursore contato una volta, dovunque stia");
        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }

        using var a = new Sonda(tokenA, host, port);
        var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta())
        { b.Dispose(); Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        const byte P = (byte)CrystalType.Precursor;
        const float BX = 380f, BZ = -300f;
        const string Unica = "1140";   // Predatore supremo
        ulong baule = 0;

        void Pausa(double secondi) => a.Attendi(() => { b?.Attendi(() => true, 0.01); return false; }, secondi);
        void Pulisci()
        {
            a.Admin("echi uccidi");
            a.Admin("santuario orda uccidi");
            a.Admin("santuario riposo");
            a.Admin("contacristalli azzera");
        }

        try
        {
            a.Admin("clearinv"); b.Admin("clearinv");
            a.ChiediAdmin($"unica libera {Unica}", "unica: ");
            a.Admin($"tp {BX.ToString(Inv)} {BZ.ToString(Inv)}");
            b.Admin($"tp {BX.ToString(Inv)} {(BZ + 15f).ToString(Inv)}");
            Pulisci();
            // Un salvataggio passa (ogni 5 secondi): cosi' i collegati hanno
            // anche la fotografia in archivio, che non si deve contare.
            Pausa(7);

            var inizio = a.StatoPrecursori();
            Console.WriteLine($"  all'inizio: {Sonda.Descrivi(inizio)}");
            int tetto = Sonda.Numero(inizio, "tetto"), catalogo = Sonda.Numero(inizio, "catalogo");
            if (catalogo != 20 || tetto != 24) Male($"attesi catalogo 20 e tetto 24, non {catalogo} e {tetto}");

            string[] voci = { "zaini", "scollegati", "bauli", "a terra", "echi", "orda", "doni", "abilita uniche", "covi" };

            // Aspetta che le voci siano quelle di partenza piu' gli scarti dati,
            // e il totale la loro somma (le voci non dette non si devono muovere).
            bool Atteso(string passo, params (string Voce, int Piu)[] scarti)
            {
                int Voluto(string v) => Sonda.Numero(inizio, v) + scarti.Where(x => x.Voce == v).Sum(x => x.Piu);
                Dictionary<string, string> st = null;
                bool Giusto()
                {
                    st = a.StatoPrecursori();
                    int totale = Sonda.Numero(st, "totale");
                    return voci.All(v => Sonda.Numero(st, v) == Voluto(v))
                        && totale == voci.Sum(Voluto)
                        && st.GetValueOrDefault("posto") == (totale < tetto ? "si" : "no");
                }
                bool bene = Giusto();
                for (int i = 0; i < 12 && !bene; i++) { Pausa(0.5); bene = Giusto(); }
                Console.WriteLine($"  {passo}: {Sonda.Descrivi(st)}");
                if (!bene)
                    Male($"{passo}: attesi " + string.Join(", ", voci.Select(v => $"{v} {Voluto(v)}")));
                return bene;
            }

            a.Admin("give Crystal 3 Precursor");
            a.Admin("give Crystal 2 Epic");
            Atteso("3 Precursori e 2 Epici nello zaino di A", ("zaini", 3));

            b.Admin("give Crystal 2 Precursor");
            Pausa(7);
            Atteso("2 a B, collegato e gia' salvato", ("zaini", 5));

            b.Dispose(); b = null;
            Atteso("B esce", ("zaini", 3), ("scollegati", 2));

            b = new Sonda(tokenB, host, port);
            if (!b.AttendiPronta()) { Male("B non e' rientrata"); return false; }
            Atteso("B rientra", ("zaini", 5));

            a.Admin($"build Chest {BX.ToString(Inv)} {BZ.ToString(Inv)}");
            EntityState visto = null;
            if (!a.Attendi(() => (visto = a.PiuVicina(EntityType.Chest, BX, BZ)) != null &&
                                 Dist(visto.X, visto.Z, BX, BZ) < 1f, 10))
            { Male("il baule non c'e'"); return false; }
            baule = visto.EntityId;
            a.SpostaNelBaule(baule, ItemType.Crystal, 1, 0, deposita: true, sottotipo: P);
            Atteso("1 nel baule", ("zaini", 4), ("bauli", 1));

            a.Admin("santuario orda 1 0 1");
            Atteso("un mini boss dell'orda ne porta uno", ("zaini", 4), ("bauli", 1), ("orda", 1));
            a.Admin("santuario orda uccidi");
            Atteso("il mini boss lo lascia a terra", ("zaini", 4), ("bauli", 1), ("a terra", 1));

            a.Admin("echi evoca Precursor 300 300");
            Atteso("un Araldo ne porta uno", ("zaini", 4), ("bauli", 1), ("a terra", 1), ("echi", 1));
            a.Admin("echi uccidi");
            Atteso("l'Araldo lo lascia a terra", ("zaini", 4), ("bauli", 1), ("a terra", 2));
            a.Admin("contacristalli azzera");
            Atteso("tolti quelli a terra", ("zaini", 4), ("bauli", 1));

            string dato = a.ChiediAdmin("unico dai", "unico: ");
            if (dato == null || dato == "nessuno") Male($"nessun Dono libero da forgiare ({dato})");
            Atteso("un Dono forgiato conta come un Precursore", ("zaini", 4), ("bauli", 1), ("doni", 1));

            // Un'abilita' unica presa conta 1, anche se chi la porta esce. Dopo
            // 14 giorni di server acceso senza entrare la perde e non conta piu'.
            b.ChiediAdmin($"unica dai {Unica}", "unica: ");
            Atteso("B prende un'abilita' unica: conta 1",
                   ("zaini", 4), ("bauli", 1), ("doni", 1), ("abilita uniche", 1));
            b.Dispose(); b = null;
            Atteso("B esce con l'abilita': conta ancora",
                   ("zaini", 2), ("scollegati", 2), ("bauli", 1), ("doni", 1), ("abilita uniche", 1));
            a.ChiediAdmin($"unica invecchia {Unica} 13", "unica: ");
            Pausa(1.5);
            Atteso("B fuori da 13 giorni: conta ancora",
                   ("zaini", 2), ("scollegati", 2), ("bauli", 1), ("doni", 1), ("abilita uniche", 1));
            a.ChiediAdmin($"unica invecchia {Unica} 2", "unica: ");
            Atteso("B fuori da 15 giorni: persa, non conta piu'",
                   ("zaini", 2), ("scollegati", 2), ("bauli", 1), ("doni", 1));
            b = new Sonda(tokenB, host, port);
            if (!b.AttendiPronta()) { Male("B non e' rientrata dopo l'inattivita'"); return false; }
            Atteso("B rientra senza l'abilita'", ("zaini", 4), ("bauli", 1), ("doni", 1));

            // Fino al tetto: non c'e' piu' posto. Uno in meno, e torna.
            int manca = tetto - Sonda.Numero(a.StatoPrecursori(), "totale");
            if (manca < 2) Male($"il mondo di prova e' gia' quasi al tetto (mancano {manca}): la soglia non si puo' provare");
            else
            {
                a.Admin($"give Crystal {manca - 1} Precursor");
                Atteso("uno sotto il tetto", ("zaini", 4 + manca - 1), ("bauli", 1), ("doni", 1));
                // L'ultimo posto lo puo' prendere anche un'abilita' unica.
                b.ChiediAdmin($"unica dai {Unica}", "unica: ");
                Atteso("l'abilita' unica prende l'ultimo posto",
                       ("zaini", 4 + manca - 1), ("bauli", 1), ("doni", 1), ("abilita uniche", 1));
                a.ChiediAdmin($"unica libera {Unica}", "unica: ");
                Atteso("l'abilita' torna libera: c'e' di nuovo posto",
                       ("zaini", 4 + manca - 1), ("bauli", 1), ("doni", 1));
                a.Admin("give Crystal 1 Precursor");
                Atteso("al tetto", ("zaini", 4 + manca), ("bauli", 1), ("doni", 1));
                a.SpostaNelBaule(baule, ItemType.Crystal, 1, 0, deposita: false, sottotipo: P);
                Atteso("ripreso dal baule, sempre al tetto", ("zaini", 5 + manca), ("doni", 1));
                a.Admin("clearinv");   // il Dono torna libero, i cristalli di A spariscono
                Atteso("A si svuota: il Dono torna libero", ("zaini", 2));
            }
        }
        finally
        {
            Pulisci();
            a.ChiediAdmin($"unica libera {Unica}", "unica: ");
            if (baule != 0) a.Admin($"remove {baule}");
            a.Admin("clearinv");
            a.Admin("tp 30 30");
            if (b != null) { b.Admin("clearinv"); b.Admin("tp 32 30"); }
            Pausa(1.5);
            b?.Dispose();
        }

        if (ok) Console.WriteLine("  OK: tetto 24, abilita' uniche comprese, ogni Precursore contato una volta sola, e al tetto non c'e' posto");
        return ok;
    }


    // ---- i Precursori nei covi (A9n) -------------------------------------------
    //
    // Sotto il tetto un covo Epico dell'isola centrale diventa del Precursore:
    // custode e guardie piu' forti, e il custode lascia il Precursore. Uno solo
    // per volta, mai sopra il tetto, e al ripopolamento torna Epico se non c'e'
    // piu' posto. Il Precursore che aspetta nel covo conta nel tetto (voce
    // "covi"). Sul server delle prove la nascita non parte da sola: la si
    // chiede con "covi precursore", che fa lo stesso controllo del tick.

    /// "covi: messi 1, covo 2, del precursore 1" -> (messi, covo, quanti).
    static (int Messi, int Covo, int Del) LeggiMessi(string r) =>
        (Campo(r, "messi"), Campo(r, "covo"), Campo(r, "del precursore"));

    public static bool PrecursoriNeiCovi(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- precursori nei covi: sotto il tetto un covo Epico diventa del Precursore, uno solo, mai sopra il tetto");

        using var a = new Sonda(tokenA, host, port);
        if (!a.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) => a.Attendi(() => false, secondi);
        string Stato(int n) => a.ChiediAdmin($"covi stato {n}", "covo: ");
        (int Messi, int Covo, int Del) Metti() => LeggiMessi(a.ChiediAdmin("covi precursore", "covi: "));

        try
        {
            a.Admin("covi torna");
            a.Admin("covi bottino svuota");   // niente bottino lasciato dalle altre prove (T3e1)
            a.Admin("setvitality 1");
            a.Admin("covi precursore via");
            a.Admin("covi precursore auto no");
            a.Admin("covi matura");
            a.Admin("covi dado no");
            a.Admin("contacristalli azzera");
            a.Admin("clearinv");
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            Pausa(1.5);

            var inizio = a.StatoPrecursori();
            Console.WriteLine($"  all'inizio: {Sonda.Descrivi(inizio)}");
            int tetto = Sonda.Numero(inizio, "tetto"), totale0 = Sonda.Numero(inizio, "totale");
            if (Sonda.Numero(inizio, "covi") != 0) Male("all'inizio nessun covo doveva essere del Precursore");
            if (tetto - totale0 < 2) { Male($"il mondo di prova e' gia' quasi al tetto ({totale0} su {tetto})"); return false; }

            // Aspetta il conto: totale e voce dei covi.
            bool Conto(string passo, int totale, int covi, int aTerra = -1)
            {
                Dictionary<string, string> st = null;
                bool Giusto()
                {
                    st = a.StatoPrecursori();
                    return Sonda.Numero(st, "totale") == totale && Sonda.Numero(st, "covi") == covi &&
                           (aTerra < 0 || Sonda.Numero(st, "a terra") == aTerra) &&
                           st.GetValueOrDefault("posto") == (totale < tetto ? "si" : "no");
                }
                bool bene = Giusto();
                for (int i = 0; i < 10 && !bene; i++) { Pausa(0.5); bene = Giusto(); }
                Console.WriteLine($"  {passo}: {Sonda.Descrivi(st)}");
                if (!bene) Male($"{passo}: attesi totale {totale} e covi {covi}" + (aTerra >= 0 ? $" e a terra {aTerra}" : ""));
                return bene;
            }

            // ---- Sotto il tetto un covo Epico diventa del Precursore ----
            var m = Metti();
            Console.WriteLine($"  primo controllo: messi {m.Messi}, covo {m.Covo}, del precursore {m.Del}");
            if (m.Messi != 1 || m.Covo < 0 || m.Del != 1) { Male("sotto il tetto un covo doveva diventare del Precursore"); return false; }
            int del = m.Covo;
            Conto("il Precursore nel covo conta nel tetto", totale0 + 1, 1);

            var st = Stato(del);
            Console.WriteLine($"  covo {del}: {st}");
            if (Campo(st, "grado") != 4 || Campo(st, "precursore") != 1 || Campo(st, "isola") != 3 ||
                Campo(st, "custode") != 1 || Campo(st, "piena") != 1000 || Campo(st, "danno") != 40 ||
                Campo(st, "guardie") != 4 || Campo(st, "gtipo") != (int)EntityType.RootSentinel ||
                Campo(st, "gpiena") != 320 || Campo(st, "gdanno") != 36)
                Male("il covo del Precursore doveva stare al centro, col custode da 1000 e 40 e quattro sentinelle da 320 e 36");

            // L'ingresso lo dice al client: grado 4.
            if (!TrovaCovo(a, 4, out int n4, out float ix, out float iz, out ulong ingresso) || n4 != del)
                Male($"\"covi trova 4\" doveva dare il covo {del}, non {n4}");
            else
            {
                a.Admin($"tp {(ix + 10f).ToString(Inv)} {iz.ToString(Inv)}");
                a.Attendi(() => Dist(a.X, a.Z, ix + 10f, iz) < 1f, 8);
                if (!a.Attendi(() => a.Visto(ingresso) != null, 6)) Male("l'ingresso del covo del Precursore non si vede");
                else if ((int)a.Visto(ingresso).Extra3 != 4) Male($"l'ingresso arriva col grado {a.Visto(ingresso).Extra3}, non 4");
                a.Admin("tp 30 30");
            }

            // ---- Mai due ----
            m = Metti();
            if (m.Messi != 0 || m.Del != 1) Male($"con un covo del Precursore gia' in campo non ne doveva nascere un altro (messi {m.Messi}, del precursore {m.Del})");
            Conto("ancora uno solo", totale0 + 1, 1);

            // ---- Il custode lascia il Precursore: si sposta, non nasce ----
            var b = a.ChiediAdmin($"covi abbatti {del}", "covo: ");
            Console.WriteLine($"  custode abbattuto: {b}");
            if (b == null || !b.Contains("grado 4") || !b.Contains("quanti 1") || !b.Contains("bonus 0"))
                Male("il custode del covo del Precursore doveva lasciare un Precursore, uno solo");
            Conto("il Precursore e' a terra, non piu' nel covo", totale0 + 1, 0, Sonda.Numero(inizio, "a terra") + 1);
            m = Metti();
            if (m.Messi != 0) Male("col covo del Precursore svuotato non ne doveva nascere un altro altrove");

            // ---- Al ripopolamento, al tetto, torna Epico ----
            a.Admin("contacristalli azzera");
            Conto("tolto quello a terra", totale0, 0);
            a.Admin($"give Crystal {tetto - totale0} Precursor");
            Conto("al tetto", tetto, 0);
            a.Admin("covi matura");
            Pausa(0.5);
            st = Stato(del);
            Console.WriteLine($"  ripopolato al tetto: {st}");
            if (Campo(st, "grado") != 3 || Campo(st, "precursore") != 0 || Campo(st, "custode") != 1 || Campo(st, "piena") != 600)
                Male("ripopolato senza posto sotto il tetto, il covo doveva tornare Epico, col custode da 600");
            m = Metti();
            if (m.Messi != 0 || m.Del != 0) Male($"al tetto nessun covo doveva diventare del Precursore (messi {m.Messi}, del precursore {m.Del})");
            Conto("sempre al tetto", tetto, 0);

            // ---- Uno in meno: c'e' di nuovo posto ----
            a.Admin("clearinv");
            Conto("A si svuota", totale0, 0);
            m = Metti();
            if (m.Messi != 1 || m.Covo < 0) Male("con di nuovo posto un covo doveva tornare del Precursore");
            else if (Campo(Stato(m.Covo), "isola") != 3) Male("il covo del Precursore doveva essere uno del centro");
            Conto("di nuovo uno nel covo", totale0 + 1, 1);

            // ---- Da solo, col tick ----
            a.Admin("covi precursore via");
            Conto("tolto", totale0, 0);
            a.Admin("covi precursore auto si");
            bool solo = a.Attendi(() => Sonda.Numero(a.StatoPrecursori(), "covi") == 1, 75);
            a.Admin("covi precursore auto no");
            if (!solo) Male("col controllo automatico un covo doveva diventare del Precursore entro un minuto");
            Conto("il tick ne ha messo uno", totale0 + 1, 1);
        }
        finally
        {
            a.Admin("covi precursore auto no");
            a.Admin("covi precursore via");
            a.Admin("contacristalli azzera");
            a.Admin("clearinv");
            a.Admin("covi dado caso");
            a.Admin("covi matura");
            a.Admin("tp 30 30");
            Pausa(2);
            a.Admin("covi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: sotto il tetto un covo Epico diventa del Precursore, uno solo, piu' forte; il Precursore conta nel tetto; al tetto il covo torna Epico");
        return ok;
    }
    // ---- i Radicati (A9d) ------------------------------------------------------
    //
    // Le guardie dei cristalli. Le altre prove girano senza ("radicati via",
    // all'inizio di Program): qui tornano, e alla fine se ne vanno di nuovo.

    public static bool TogliRadicati(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta() || s.ChiediAdmin("radicati via", "radicati: ") != "via")
        { Console.WriteLine("  FALLITA: i Radicati non si sono tolti prima delle altre prove"); return false; }
        return true;
    }

    /// La vena presidiata piu' vicina a (0, 0), la stessa a ogni avvio.
    static bool VenaDiPersistenza(Sonda s, out ulong id)
    {
        s.Admin("tp 0 0");
        s.Attendi(() => Dist(s.X, s.Z, 0f, 0f) < 1f, 8);
        return LeggiVena(s.ChiediAdmin("radicati trova 3 sentinella tutti", "presidio: "), out id, out _, out _);
    }

    public static bool RadicatiPrepara(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        s.Admin("radicati torna");
        if (!VenaDiPersistenza(s, out ulong id)) { Console.WriteLine("  FALLITA: nessuna vena presidiata"); return false; }
        s.Admin("radicati matura");
        s.Attendi(() => false, 2);
        s.Admin($"radicati uccidi {id}");
        s.Admin("tp 30 30");
        s.Attendi(() => false, 7);   // un salvataggio passa (ogni 5 secondi)
        var st = s.ChiediAdmin($"radicati posto {id}", "posto: ");
        Console.WriteLine($"  radicati prima del riavvio: {st}");
        return st != null && Campo(st, "vivi") == 0;
    }

    public static bool RadicatiVerifica(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        if (!VenaDiPersistenza(s, out ulong id)) { Console.WriteLine("  FALLITA: nessuna vena presidiata dopo il riavvio"); return false; }
        var st = s.ChiediAdmin($"radicati posto {id}", "posto: ");
        Console.WriteLine($"  radicati dopo il riavvio: {st}");
        s.Admin("tp 30 30");
        s.Attendi(() => false, 1);
        int fra = Campo(st, "fra");
        if (Campo(st, "vivi") != 0 || fra < 500 || fra > 600)
        { Console.WriteLine("  FALLITA: chi era caduto doveva restare caduto, col tempo che gli mancava"); return false; }
        return true;
    }

    /// Il numero dopo "nome " in una risposta tipo "tipo 107, vivi 3, ...".
    static int Campo(string riga, string nome)
    {
        var pezzo = riga?.Split(", ").FirstOrDefault(p => p.StartsWith(nome + " "));
        return pezzo != null && int.TryParse(pezzo.Substring(nome.Length + 1), out int n) ? n : -1;
    }

    public static bool IRadicati(string token, string host, int port)
    {
        Console.WriteLine("--- radicati: guardano le vene, si muovono solo se ci si avvicina o li si colpisce, tornano dopo dieci minuti");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) => s.Attendi(() => false, secondi);
        void Vai(float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, x, z) < 1f, 8);
        }
        int Epici() { lock (s.Zaino) return s.Zaino.TryGetValue((ItemType.Crystal, (byte)3), out int n) ? n : 0; }
        void Segno(bool messo) => s.ChiediAdmin(messo ? "segnoprova si" : "segnoprova no", "segno di prova: ");

        try
        {
            s.Admin("radicati torna");
            s.Admin("setvitality 1");
            s.Admin("radicati matura");
            s.Admin("clearinv");
            s.Admin("sethp 1000");
            Segno(true);
            Pausa(2);
            var conto = s.ChiediAdmin("radicati", "radicati: ");
            Console.WriteLine($"  {conto}");
            if (conto != "guardie 72/72, sentinelle 27/27, capi 0, spenti no")
                Male("attese 72 guardie e 27 sentinelle, tutte in piedi");

            Vai(0f, 0f);
            if (!LeggiVena(s.ChiediAdmin("radicati trova 3 sentinella", "presidio: "), out ulong vena, out float vx, out float vz))
            { Male("nessuna vena Epica presidiata"); return false; }
            string Posto() => s.ChiediAdmin($"radicati posto {vena}", "posto: ");

            var st = Posto();
            Console.WriteLine($"  vena Epica {vena}: {st}");
            if (Campo(st, "tipo") != (int)EntityType.RootSentinel || Campo(st, "vivi") != 3 ||
                Campo(st, "piena") != 160 || Campo(st, "danno") != 18 || Campo(st, "caccia") != 0)
                Male("su una vena Epica attese tre sentinelle da 160 di vita e 18 di danno, tranquille");

            Vai(vx, vz);
            ulong primo = (ulong)Campo(st, "primo");
            if (!s.Attendi(() => s.Visto(primo) != null, 6)) Male("la sentinella non si vede");
            else if (s.Visto(primo) is var v && (v.Type != EntityType.RootSentinel || (int)v.Extra1 != 160 || (int)v.Extra3 != 3))
                Male($"la sentinella arriva come {v.Type}, vita piena {v.Extra1}, grado {v.Extra3}");

            // Col presidio in piedi la vena Epica non si scava.
            int prima = Epici();
            s.Raccogli(vena);
            Pausa(1.5);
            var stato = s.ChiediAdmin($"vene stato {vena}", "stato vena: ");
            bool detto;
            lock (s.Chat) detto = s.Chat.Any(t => t.Contains("presidiata"));
            Console.WriteLine($"  scavare col presidio in piedi: {Epici() - prima} cristalli, vena '{stato}', avviso {(detto ? "si" : "no")}");
            if (Epici() != prima || stato == null || !stato.StartsWith("piena si") || !detto)
                Male("la vena presidiata non si doveva scavare, e lo si doveva dire");

            // Chi si avvicina li fa muovere; chi se ne va oltre il guinzaglio, no.
            Segno(false);
            Vai(vx + 5f, vz);
            bool caccia = s.Attendi(() => Campo(Posto(), "caccia") > 0, 4);
            float vita = s.Stato(s.Id).Vita;
            bool colpita = s.Attendi(() => s.Stato(s.Id).Vita < vita, 6);
            Console.WriteLine($"  a 5 m dalla vena: caccia {(caccia ? "si" : "no")}, colpi presi {(colpita ? "si" : "no")}");
            if (!caccia || !colpita) Male("a 5 m dalla vena il presidio doveva attaccare");
            Vai(vx + 45f, vz);
            Pausa(2);
            st = Posto();
            Console.WriteLine($"  a 45 m: {st}");
            if (Campo(st, "caccia") != 0) Male("oltre il guinzaglio il presidio doveva lasciar perdere");
            Segno(true);
            // Tre sentinelle possono averla mandata a terra.
            s.Admin("aterra rialza");
            s.Admin("sethp 1000");

            // Uccidendone una a colpi: torna fra dieci minuti.
            s.Admin("give StoneSword 1");
            s.Attendi(() => s.Istanze.Values.Any(i => i.Tipo == ItemType.StoneSword), 5);
            s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            s.Posizione(0);
            // Da lontano la sonda avrebbe di loro un posto vecchio: si torna
            // alla vena (col segno non la guardano) e si aspetta che rientrino.
            Vai(vx, vz);
            Pausa(6);
            primo = (ulong)Campo(Posto(), "primo");
            if (!s.Attendi(() => s.Visto(primo) != null, 6)) Male("la sentinella da colpire non si vede");
            else
            {
                var g = s.Visto(primo);
                Vai(g.X, g.Z);
                // Una presa sola: ripartendo, gli input avrebbero numeri gia visti.
                s.Colpisci(5);
                st = Posto();
                Console.WriteLine($"  dopo i colpi di spada: {st}");
                if (Campo(st, "vivi") != 2 || Campo(st, "caduti") != 1 || Campo(st, "fra") < 590 || Campo(st, "fra") > 600)
                    Male("attese due in piedi e una caduta, di ritorno fra dieci minuti");
            }

            // Abbattuto il presidio la vena si scava.
            s.Admin($"radicati uccidi {vena}");
            Vai(vx, vz);
            Pausa(1);
            s.Raccogli(vena);
            bool preso = s.Attendi(() => Epici() > prima, 4);
            Console.WriteLine($"  abbattuto il presidio, la vena da' il cristallo: {(preso ? "si" : "no")}");
            if (!preso) Male("senza presidio la vena Epica si doveva scavare");

            // Forza e numero secondo la terra; in carestia ci sono, ma di meno.
            void Terra(string quanta, int vivi, int piena, int danno)
            {
                s.Admin($"setvitality {quanta}");
                Pausa(1.5);
                s.Admin($"radicati uccidi {vena}");
                s.Admin("radicati matura");
                Pausa(1.5);
                st = Posto();
                Console.WriteLine($"  terra a {quanta}: {st}");
                if (Campo(st, "vivi") != vivi || Campo(st, "piena") != piena || Campo(st, "danno") != danno)
                    Male($"con la terra a {quanta} attese {vivi} sentinelle da {piena} di vita e {danno} di danno");
            }
            Vai(vx + 45f, vz);
            Terra("0.6", 3, 128, 14);
            Terra("0.4", 2, 112, 13);
            Terra("0.02", 2, 82, 9);
            Terra("1", 3, 160, 18);

            // Sulle isole intermedie le Rare hanno due guardie leggere.
            if (!LeggiVena(s.ChiediAdmin("radicati trova 2 guardia", "presidio: "), out ulong rara, out _, out _))
                Male("nessuna vena Rara con le guardie");
            else
            {
                var leggere = s.ChiediAdmin($"radicati posto {rara}", "posto: ");
                Console.WriteLine($"  vena Rara {rara}: {leggere}");
                if (Campo(leggere, "tipo") != (int)EntityType.RootGuard || Campo(leggere, "vivi") != 2 ||
                    Campo(leggere, "piena") != 80 || Campo(leggere, "danno") != 10)
                    Male("attese due guardie da 80 di vita e 10 di danno");
            }

            // Non aggressivi da lontano, ma se colpiti vengono: col capo, che
            // nasce dove lo si chiama, e una freccia da 13 m.
            s.Admin("clearinv");
            Vai(380f, -300f);
            var nato = s.ChiediAdmin("radicati capo", "radicato: ");
            Console.WriteLine($"  {nato}");
            ulong capo = ulong.TryParse(nato?.Split(", ")[0].Split(' ').Last(), out var c) ? c : 0;
            if (capo == 0 || nato == null || !nato.EndsWith("vita 400, danno 25")) Male("il capo non e' nato com'era atteso");
            else
            {
                s.Admin("give Bow 1");
                s.Admin("give Arrow 3");
                s.Attendi(() => s.Istanze.Values.Any(i => i.Tipo == ItemType.Bow) && s.Quanti(ItemType.Arrow) >= 3, 5);
                s.Dotazione(ItemType.Bow, ItemType.None, SideItemType.None);
                s.Posizione(0);
                Vai(393f, -300f);
                Segno(false);
                if (!s.Attendi(() => s.Visto(capo) != null, 6)) Male("il capo non si vede");
                else
                {
                    float x0 = s.Visto(capo).X;
                    Pausa(2);
                    float x1 = s.Visto(capo).X;
                    if (MathF.Abs(x1 - x0) > 0.5f) Male($"a 13 m il capo non si doveva muovere (da {x0:F1} a {x1:F1})");
                    s.Scocca();
                    bool viene = s.Attendi(() => s.Visto(capo) is { } e && e.X > x1 + 3f, 5);
                    var dopo = s.Visto(capo);
                    Console.WriteLine($"  colpito da 13 m: vita {dopo?.Extra0}, viene {(viene ? "si" : "no")}");
                    if (!viene || dopo == null || dopo.Extra0 >= 400f) Male("colpito, doveva perdere vita e venire addosso");
                }
            }
        }
        finally
        {
            Segno(true);
            s.Admin("setvitality 1");
            s.Admin("vene matura");
            s.Admin("radicati matura");
            s.Admin("aterra rialza");
            s.Admin("sethp 1000");
            // La dotazione resta al personaggio: con l'arco ancora in mano i pugni
            // delle prove di dopo non partirebbero.
            s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            s.Admin("clearinv");
            s.Admin("tp 30 30");
            Pausa(2);
            s.Admin("radicati via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le vene Rare ed Epiche hanno il loro presidio, che si difende, torna dopo dieci minuti e cala con la terra");
        return ok;
    }

    // ---- i villaggi dei Radicati (A9h) -----------------------------------------
    //
    // Le altre prove girano senza abitanti ("villaggi via", all'inizio di
    // Program): qui tornano, e alla fine se ne vanno di nuovo.

    public static bool TogliVillaggi(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta() || s.ChiediAdmin("villaggi via", "villaggi: ") != "via")
        { Console.WriteLine("  FALLITA: i villaggi non si sono tolti prima delle altre prove"); return false; }
        return true;
    }

    /// Il villaggio di quel grado piu' vicino al centro del mondo.
    static bool TrovaVillaggio(Sonda s, int grado, out int n, out float x, out float z, out ulong vecchio)
    {
        n = -1; x = z = 0f; vecchio = 0;
        s.Admin("tp 0 0");
        s.Attendi(() => Dist(s.X, s.Z, 0f, 0f) < 1f, 8);
        var p = s.ChiediAdmin($"villaggi trova {grado}", "villaggio: ")?.Split(", ");
        return p is { Length: 4 } &&
               int.TryParse(p[0].Substring(2), out n) &&
               float.TryParse(p[1].Substring(2), System.Globalization.NumberStyles.Float, Inv, out x) &&
               float.TryParse(p[2].Substring(2), System.Globalization.NumberStyles.Float, Inv, out z) &&
               ulong.TryParse(p[3].Substring("vecchio ".Length), out vecchio);
    }

    /// Un comando al vecchio: se il server lo accetta, e cosa risponde.
    static (bool Ok, VillageTalkMsg Parola) Parla(Sonda s, ulong vecchio, VillageAction cosa)
    {
        s.UltimaParola = null;
        s.Comando(130, CommandType.Village, MessagePack.MessagePackSerializer.Serialize(
            new VillageCommand { ElderId = vecchio, Action = cosa }));
        if (!s.Attendi(() => s.Esito(130) != null, 5)) return (false, null);
        bool ok = s.Esito(130).Success;
        if (ok) s.Attendi(() => s.UltimaParola != null, 3);
        else s.Attendi(() => false, 0.3);
        return (ok, s.UltimaParola);
    }

    static string RigaParola((bool Ok, VillageTalkMsg Parola) r) =>
        (r.Ok ? "accettato" : "rifiutato") + (r.Parola == null ? ", nessuna risposta" : $", {r.Parola.State}");

    static string FileVillaggi =>
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "precursori-prova-villaggi.txt");

    public static bool IVillaggi(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- villaggi: pacifici finche' non li colpisci, il vecchio offre al buio, ostili alla fazione di chi attacca");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) { a.Attendi(() => false, secondi); b.Attendi(() => false, 0.1); }
        void Vai(Sonda s, float px, float pz)
        {
            s.Admin($"tp {px.ToString(Inv)} {pz.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, px, pz) < 1f, 8);
        }
        void Segno(Sonda s, bool messo) => s.ChiediAdmin(messo ? "segnoprova si" : "segnoprova no", "segno di prova: ");
        // Lupi e cinghiali selvatici attorno al villaggio. Tolto il segno di
        // prova, le sonde esistono anche per loro: un cinghiale di passaggio
        // (15 di danno ogni 1,3 s, la vede da 6 m) la feriva mentre la prova
        // guardava se gli abitanti restano pacifici, e la prova cadeva (A9m2).
        // Si tolgono prima quelli entro 60 m: un lupo gira fino a 32 m da
        // casa e vede da 15.
        void ViaLeBelve(Sonda s, float px, float pz)
        {
            List<ulong> belve;
            lock (s.Mondo) belve = s.Mondo.Values
                .Where(e => (e.Type == EntityType.Boar || e.Type == EntityType.Wolf) && Dist(e.X, e.Z, px, pz) < 60f)
                .Select(e => e.EntityId).ToList();
            foreach (var id in belve) s.Admin($"remove {id}");
            if (belve.Count > 0) Console.WriteLine($"  tolte {belve.Count} belve selvatiche entro 60 m dal villaggio");
        }

        try
        {
            a.Admin("villaggi torna");
            a.Admin("villaggi azzera");
            a.Admin("setvitality 1");
            a.Admin("setfaction 1");
            b.Admin("setfaction 2");
            a.Admin("clearinv");
            a.Admin("sethp 1000");
            b.Admin("sethp 1000");
            Segno(a, true);
            Segno(b, true);
            Pausa(1.5);

            var conto = a.ChiediAdmin("villaggi", "villaggi: ");
            Console.WriteLine($"  {conto}");
            if (conto != "17, comuni 4, rari 12, epici 1, in piedi 68, ostili 0, spenti no")
                Male("attesi 17 villaggi (4 Comuni, 12 Rari, 1 Epico) con 68 abitanti in piedi");

            if (!TrovaVillaggio(a, 1, out int n, out float x, out float z, out ulong vecchio))
            { Male("nessun villaggio Comune"); return false; }
            string Stato(Sonda s) => s.ChiediAdmin($"villaggi stato {n}", "stato villaggio: ");

            // Da lontano non si parla.
            Vai(a, x + 6f, z);
            Pausa(1);
            var r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  parlare da 6 m: {RigaParola(r)}");
            if (r.Ok) Male("da 6 m non si doveva poter parlare");

            // Pacifici anche con chi gli sta in mezzo.
            ViaLeBelve(a, x, z);
            Vai(a, x + 1.5f, z);
            Segno(a, false);
            Pausa(0.5);
            float vita = a.Stato(a.Id).Vita;
            Pausa(3);
            var st = Stato(a);
            Console.WriteLine($"  villaggio {n} (Comune), in mezzo a loro: {st}; vita {vita} -> {a.Stato(a.Id).Vita}");
            if (Campo(st, "vivi") != 4 || Campo(st, "ostili") != 0 || Campo(st, "caccia") != 0 ||
                Campo(st, "piena") != 80 || Campo(st, "danno") != 10 || a.Stato(a.Id).Vita < vita)
                Male("attesi quattro abitanti da 80 di vita e 10 di danno, pacifici");
            Segno(a, true);
            if (!a.Attendi(() => a.Visto(vecchio) != null, 6)) Male("il vecchio non si vede");
            else
            {
                var v = a.Visto(vecchio);
                if (v.Type != EntityType.RootElder || (int)v.Extra1 != 80 || (int)v.Extra3 != n)
                    Male($"il vecchio arriva come {v.Type}, vita piena {v.Extra1}, villaggio {v.Extra3}");
            }

            // Accettare senza avergli parlato non vale; parlando si sblocca.
            r = Parla(a, vecchio, VillageAction.Accept);
            Console.WriteLine($"  accettare senza aver parlato: {RigaParola(r)}");
            if (r.Ok) Male("non si doveva poter accettare senza aver parlato");
            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  parlare: {RigaParola(r)}: {r.Parola?.Text}");
            if (!r.Ok || r.Parola?.State != VillageDialog.Offer) Male("parlando il vecchio doveva offrire");
            else if (r.Parola.Text.Contains("cristallo", StringComparison.OrdinalIgnoreCase))
                Male("si accetta al buio: il vecchio non deve nominare il cristallo");
            r = Parla(a, vecchio, VillageAction.Accept);
            var r2 = Parla(a, vecchio, VillageAction.Talk);
            var r3 = Parla(a, vecchio, VillageAction.Decline);
            Console.WriteLine($"  accettare: {RigaParola(r)}; riparlare: {RigaParola(r2)}; poi rifiutare: {RigaParola(r3)}");
            if (r.Parola?.State != VillageDialog.Accepted || r2.Parola?.State != VillageDialog.Accepted || r3.Ok)
                Male("accettata, la quest doveva restare accettata e non potersi rifiutare");

            // Chi rifiuta la perde. Vale per lui solo.
            Vai(b, x - 1.5f, z);
            Pausa(1);
            Parla(b, vecchio, VillageAction.Talk);
            r = Parla(b, vecchio, VillageAction.Decline);
            r2 = Parla(b, vecchio, VillageAction.Talk);
            r3 = Parla(b, vecchio, VillageAction.Accept);
            Console.WriteLine($"  B rifiuta: {RigaParola(r)}; riparla: {RigaParola(r2)}; prova ad accettare: {RigaParola(r3)}");
            if (r.Parola?.State != VillageDialog.Declined || r2.Parola?.State != VillageDialog.Declined || r3.Ok)
                Male("chi rifiuta la quest doveva perderla");

            // Un colpo solo: tutto il villaggio ostile alla fazione di A.
            a.Admin("give StoneSword 1");
            a.Attendi(() => a.Istanze.Values.Any(i => i.Tipo == ItemType.StoneSword), 5);
            a.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            a.Posizione(0);
            Vai(a, x + 1f, z);
            Pausa(1);
            a.Colpisci(0.4);
            Pausa(0.5);
            st = Stato(a);
            Console.WriteLine($"  dopo un colpo di A (fazione 1): {st}");
            if (Campo(st, "ostili") != 2 || !st.EndsWith("risposta nessuna"))
                Male("il villaggio doveva diventare ostile alla fazione 1, e la quest di A andare persa");
            r = Parla(a, vecchio, VillageAction.Talk);
            r2 = Parla(b, vecchio, VillageAction.Talk);
            Console.WriteLine($"  col villaggio ostile: A {RigaParola(r)}; B {RigaParola(r2)}");
            if (r.Ok || r2.Parola?.State != VillageDialog.Declined)
                Male("A non doveva piu' poter parlare, B (altra fazione) si'");

            // Gli si avventano contro, e B la lasciano stare.
            ViaLeBelve(a, x, z);
            Segno(a, false);
            Segno(b, false);
            vita = a.Stato(a.Id).Vita;
            float vitaB = b.Stato(b.Id).Vita;
            bool presa = a.Attendi(() => a.Stato(a.Id).Vita < vita, 6);
            b.Attendi(() => false, 1);
            st = Stato(a);
            Console.WriteLine($"  A {(presa ? "e' colpita" : "non e' colpita")}, B {vitaB} -> {b.Stato(b.Id).Vita}; {st}");
            if (!presa || Campo(st, "caccia") == 0 || b.Stato(b.Id).Vita < vitaB)
                Male("il villaggio ostile doveva attaccare A e non B");
            Segno(b, true);

            // Oltre il guinzaglio lascia perdere.
            Vai(a, x + 45f, z);
            Pausa(2);
            st = Stato(a);
            Console.WriteLine($"  a 45 m: {st}");
            if (Campo(st, "caccia") != 0) Male("oltre il guinzaglio dovevano lasciar perdere");
            Segno(a, true);
            a.Admin("aterra rialza");
            a.Admin("sethp 1000");

            // Abbattuti in parte: resta ostile. Tutti: tornano dopo dieci minuti
            // e il villaggio ricomincia.
            a.ChiediAdmin($"villaggi uccidi {n} 3", "villaggi: ");
            a.Admin("villaggi matura");
            Pausa(1.5);
            st = Stato(a);
            Console.WriteLine($"  abbattuti tre e tornati: {st}");
            if (Campo(st, "vivi") != 4 || Campo(st, "ostili") != 2)
                Male("con uno sempre in piedi il villaggio doveva restare ostile");
            a.ChiediAdmin($"villaggi uccidi {n}", "villaggi: ");
            Pausa(0.5);
            st = Stato(a);
            Console.WriteLine($"  abbattuti tutti: {st}");
            if (Campo(st, "vivi") != 0 || Campo(st, "annientato") != 1 || Campo(st, "fra") < 590 || Campo(st, "fra") > 600)
                Male("attesi tutti caduti, di ritorno fra dieci minuti");
            a.Admin("villaggi matura");
            Pausa(1.5);
            st = Stato(a);
            Console.WriteLine($"  tornati: {st}");
            if (Campo(st, "vivi") != 4 || Campo(st, "ostili") != 0 || Campo(st, "annientato") != 0)
                Male("tornati, il villaggio non doveva piu' essere ostile");
            Vai(a, x + 1.5f, z);
            Vai(b, x - 1.5f, z);
            Pausa(1);
            r = Parla(a, vecchio, VillageAction.Talk);
            r2 = Parla(b, vecchio, VillageAction.Talk);
            Console.WriteLine($"  il vecchio tornato: A {RigaParola(r)}; B {RigaParola(r2)}");
            if (r.Parola?.State != VillageDialog.Offer || r2.Parola?.State != VillageDialog.Offer)
                Male("dopo il ritorno il vecchio doveva offrire di nuovo a tutti");

            // Piu' forti al centro.
            if (!TrovaVillaggio(a, 3, out int centro, out float cx, out float cz, out _)) Male("nessun villaggio Epico");
            else
            {
                st = a.ChiediAdmin($"villaggi stato {centro}", "stato villaggio: ");
                Console.WriteLine($"  villaggio {centro} (Epico) in {cx:F0}, {cz:F0}: {st}");
                if (Campo(st, "piena") != 160 || Campo(st, "danno") != 18 || Math.Abs(cx) > 96 || Math.Abs(cz) > 96)
                    Male("al centro attesi abitanti da 160 di vita e 18 di danno, sull'isola centrale");
            }
        }
        finally
        {
            Segno(a, true);
            Segno(b, true);
            a.Admin("aterra rialza");
            a.Admin("sethp 1000");
            a.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            a.Admin("clearinv");
            a.Admin("tp 30 30");
            b.Admin("tp 32 30");
            a.Admin("villaggi azzera");
            Pausa(2);
            a.Admin("villaggi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: 17 villaggi pacifici, quest al buio da accettare o perdere, ostili alla fazione di chi attacca fino al loro ritorno");
        return ok;
    }

    // ---- le quest Comuni dei villaggi (A9i) ------------------------------------

    /// Fa nascere un lupo accanto alla sonda e lo abbatte a suo nome, come un
    /// colpo vero; poi lo toglie dal mondo di prova. Ritorna l'id, 0 se non c'era.
    static ulong AbbattiUnaBelva(Sonda s)
    {
        s.Admin("spawn wolf");
        s.Attendi(() => false, 0.4);
        var r = s.ChiediAdmin("villaggi abbatti", "villaggi: ");
        ulong id = r != null && r.StartsWith("abbattuta ") && ulong.TryParse(r.Substring(10), out var i) ? i : 0;
        if (id != 0) s.Admin($"remove {id}");
        return id;
    }

    public static bool QuestComuni(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- quest comuni: portare legno e pietra o abbattere tre belve, e il vecchio da' un cristallo Comune");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) { a.Attendi(() => false, secondi); b.Attendi(() => false, 0.1); }
        void Vai(Sonda s, float px, float pz)
        {
            s.Admin($"tp {px.ToString(Inv)} {pz.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, px, pz) < 1f, 8);
        }

        try
        {
            a.Admin("villaggi torna");
            a.Admin("villaggi azzera");
            a.Admin("setvitality 1");
            a.Admin("setfaction 1");
            b.Admin("setfaction 2");
            a.Admin("clearinv");
            a.Admin("sethp 1000");
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            b.ChiediAdmin("segnoprova si", "segno di prova: ");
            Pausa(1.5);

            if (!TrovaVillaggio(a, 1, out int n, out float x, out float z, out ulong vecchio))
            { Male("nessun villaggio Comune"); return false; }
            string Stato() => a.ChiediAdmin($"villaggi stato {n}", "stato villaggio: ") ?? "";
            Vai(b, x - 60f, z);

            // Portare: accettata al buio, poi il vecchio dice cosa vuole.
            a.ChiediAdmin($"villaggi quest {n} porta", "villaggi: ");
            Vai(a, x + 1.5f, z);
            Pausa(1);
            Parla(a, vecchio, VillageAction.Talk);
            var r = Parla(a, vecchio, VillageAction.Accept);
            Console.WriteLine($"  portare, accettata: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || !r.Parola.Text.Contains("pietre") ||
                r.Parola.Text.Contains("cristallo", StringComparison.OrdinalIgnoreCase))
                Male("accettata, il vecchio doveva chiedere legna e pietre senza nominare il cristallo");

            // A mani vuote non basta.
            string st;
            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  a mani vuote: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || a.Cristalli(CrystalType.Common) != 0)
                Male("senza legna e pietre la quest doveva restare aperta");

            // Intanto B (fazione 2) attacca il villaggio: ostile a lei.
            // (il primo che cade e il vecchio: lo si fa tornare subito)
            b.ChiediAdmin($"villaggi uccidi {n} 1", "villaggi: ");
            a.Admin("villaggi matura");
            Pausa(1.5);
            st = Stato();
            Console.WriteLine($"  dopo l'attacco di B: {st}");
            if (Campo(st, "ostili") != 4 || Campo(st, "vivi") != 4)
                Male("attaccato da B, il villaggio doveva essere ostile alla fazione 2, con tutti in piedi");

            a.Admin("give Wood 25");
            a.Admin("give Stone 10");
            a.Attendi(() => a.Quanti(ItemType.Wood) == 25 && a.Quanti(ItemType.Stone) == 10, 5);
            r = Parla(a, vecchio, VillageAction.Talk);
            a.Attendi(() => a.Cristalli(CrystalType.Common) == 1 && a.Quanti(ItemType.Stone) == 0, 3);
            st = Stato();
            Console.WriteLine($"  con la roba: {RigaParola(r)}: {r.Parola?.Text}; legno {a.Quanti(ItemType.Wood)}, " +
                              $"pietra {a.Quanti(ItemType.Stone)}, cristalli comuni {a.Cristalli(CrystalType.Common)}; {st}");
            if (r.Parola?.State != VillageDialog.Completed || a.Cristalli(CrystalType.Common) != 1 ||
                a.Quanti(ItemType.Wood) != 5 || a.Quanti(ItemType.Stone) != 0)
                Male("con 25 legna e 10 pietre il vecchio doveva prenderne 20 e 10 e dare un cristallo Comune");
            if (Campo(st, "ostili") != 0 || !st.EndsWith("risposta nessuna"))
                Male("finita la quest il villaggio doveva ricominciare: nessuna fazione ostile, nessuna risposta");

            // Quest nuova per tutti.
            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  dopo: {RigaParola(r)}");
            if (r.Parola?.State != VillageDialog.Offer) Male("dopo la quest il vecchio doveva offrirne una nuova");

            // Cacciare: contano solo le belve abbattute da chi ha accettato.
            a.ChiediAdmin($"villaggi quest {n} caccia", "villaggi: ");
            Vai(b, x + 6f, z + 6f);
            Pausa(1);
            ulong diB = AbbattiUnaBelva(b);
            Vai(b, x - 60f, z);
            Parla(a, vecchio, VillageAction.Talk);
            r = Parla(a, vecchio, VillageAction.Accept);
            Console.WriteLine($"  cacciare, accettata: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || !r.Parola.Text.Contains("belve"))
                Male("accettata, il vecchio doveva parlare delle belve");
            ulong l1 = AbbattiUnaBelva(a), l2 = AbbattiUnaBelva(a);
            r = Parla(a, vecchio, VillageAction.Talk);
            st = Stato();
            Console.WriteLine($"  due belve (lupi {l1}, {l2}; di B {diB}): {RigaParola(r)}: {r.Parola?.Text}; {st}");
            if (l1 == 0 || l2 == 0 || diB == 0 || Campo(st, "belve") != 2 || r.Parola?.State != VillageDialog.Accepted)
                Male("dopo due belve (e una di B, che non conta) la quest doveva restare aperta, a 2");
            ulong l3 = AbbattiUnaBelva(a);
            Pausa(0.5);
            r = Parla(a, vecchio, VillageAction.Talk);
            a.Attendi(() => a.Cristalli(CrystalType.Common) == 2, 3);
            Console.WriteLine($"  tre belve: {RigaParola(r)}; cristalli comuni {a.Cristalli(CrystalType.Common)}");
            if (l3 == 0 || r.Parola?.State != VillageDialog.Completed || a.Cristalli(CrystalType.Common) != 2)
                Male("dopo tre belve il vecchio doveva dare il secondo cristallo Comune");

            // Il villaggio del centro offre la difesa (A9k, prova "quest epiche");
            // i Rari hanno la loro prova ("quest rare"). Qui non la si accetta.
            if (!TrovaVillaggio(a, 3, out int epico, out _, out _, out _)) Male("nessun villaggio Epico");
            else
            {
                st = a.ChiediAdmin($"villaggi stato {epico}", "stato villaggio: ") ?? "";
                Console.WriteLine($"  villaggio Epico {epico}: {st}");
                if (!st.Contains("quest difesa"))
                    Male("il villaggio Epico doveva offrire la difesa");
            }
        }
        finally
        {
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            a.Admin("aterra rialza");
            a.Admin("sethp 1000");
            a.Admin("clearinv");
            a.Admin("tp 30 30");
            b.Admin("tp 32 30");
            a.Admin("villaggi azzera");
            Pausa(2);
            a.Admin("villaggi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le quest Comuni danno un cristallo Comune a chi le finisce, e il villaggio ricomincia");
        return ok;
    }

    /// Il posto e il vecchio di un villaggio qualunque, per numero.
    static bool DoveVillaggio(Sonda s, int n, out float x, out float z, out ulong vecchio)
    {
        x = z = 0f; vecchio = 0;
        var p = s.ChiediAdmin($"villaggi dove {n}", "villaggio: ")?.Split(", ");
        return p is { Length: 4 } &&
               float.TryParse(p[1].Substring(2), System.Globalization.NumberStyles.Float, Inv, out x) &&
               float.TryParse(p[2].Substring(2), System.Globalization.NumberStyles.Float, Inv, out z) &&
               ulong.TryParse(p[3].Substring("vecchio ".Length), out vecchio);
    }

    public static bool QuestRare(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- quest rare: portare il fagotto del vecchio a un villaggio lontano, senza cadere, e tornare per un cristallo Raro");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) { a.Attendi(() => false, secondi); b.Attendi(() => false, 0.1); }
        void Vai(Sonda s, float px, float pz)
        {
            s.Admin($"tp {px.ToString(Inv)} {pz.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, px, pz) < 1f, 8);
        }

        try
        {
            a.Admin("villaggi torna");
            a.Admin("villaggi azzera");
            a.Admin("setvitality 1");
            a.Admin("setfaction 1");
            b.Admin("setfaction 2");
            a.Admin("clearinv");
            a.Admin("sethp 1000");
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            b.ChiediAdmin("segnoprova si", "segno di prova: ");
            Pausa(1.5);

            if (!TrovaVillaggio(a, 2, out int n, out float x, out float z, out ulong vecchio))
            { Male("nessun villaggio Raro"); return false; }
            string Stato() => a.ChiediAdmin($"villaggi stato {n}", "stato villaggio: ") ?? "";
            var st = Stato();
            Console.WriteLine($"  villaggio Raro {n}: {st}");
            // Il villaggio Raro offre la consegna o la belva forte (A9j2), a caso.
            if (!(st.Contains("quest consegna") && Campo(st, "verso") >= 0 && Campo(st, "verso") != n) &&
                !(st.Contains("quest belva") && Campo(st, "verso") == -1))
                Male("il villaggio Raro doveva offrire una consegna verso un altro villaggio, o la belva forte");

            // Si sceglie di nuovo, per partire puliti, e si guarda dove va il fagotto.
            var q = a.ChiediAdmin($"villaggi quest {n} consegna", "villaggi: ") ?? "";
            int meta = Campo(q, "verso");
            if (meta < 0 || !DoveVillaggio(a, meta, out float mx, out float mz, out ulong mvecchio))
            { Male($"la consegna non aveva un villaggio d'arrivo ({q})"); return false; }
            float lontano = Dist(x, z, mx, mz);
            Console.WriteLine($"  fagotto dal villaggio {n} al {meta}, a {lontano:F0} m");
            if (lontano < 250f) Male("il villaggio d'arrivo doveva stare ad almeno 250 m");

            // Accettata al buio: solo adesso il vecchio dice dove andare, a voce.
            Vai(a, x + 1.5f, z);
            Pausa(1);
            Parla(a, vecchio, VillageAction.Talk);
            var r = Parla(a, vecchio, VillageAction.Accept);
            Console.WriteLine($"  accettata: {RigaParola(r)}: {r.Parola?.Text}");
            string testo = r.Parola?.Text ?? "";
            if (r.Parola?.State != VillageDialog.Accepted || !testo.Contains("fagotto") ||
                !(testo.Contains("nord") || testo.Contains("sud") || testo.Contains("est") || testo.Contains("ovest")) ||
                testo.Contains("cristallo", StringComparison.OrdinalIgnoreCase))
                Male("accettata, il vecchio doveva dare il fagotto e dire la direzione, senza nominare il cristallo");

            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  prima di partire: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || a.Cristalli(CrystalType.Rare) != 0)
                Male("senza consegna la quest doveva restare aperta");

            // Chi cade perde il fagotto: all'arrivo non c'e niente da consegnare.
            a.Admin("aterra cadi");
            Pausa(1);
            a.Admin("aterra rialza");
            a.Admin("sethp 1000");
            Pausa(0.5);
            st = Stato();
            Console.WriteLine($"  caduta: {st}");
            if (Campo(st, "belve") != 2) Male("cadendo il fagotto doveva andare perso");
            Vai(a, mx + 1.5f, mz);
            Pausa(1);
            r = Parla(a, mvecchio, VillageAction.Talk);
            Console.WriteLine($"  all'arrivo senza fagotto: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Offer || Campo(Stato(), "belve") != 2)
                Male("senza fagotto il vecchio d'arrivo doveva solo offrire la sua quest");

            // Si torna a prenderne un altro.
            Vai(a, x + 1.5f, z);
            Pausa(1);
            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  un altro fagotto: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || !(r.Parola.Text.Contains("un altro")) || Campo(Stato(), "belve") != 0)
                Male("il vecchio doveva ridare il fagotto perso");

            // B non porta niente: al villaggio d'arrivo ha solo la sua offerta.
            Vai(b, mx - 1.5f, mz);
            Pausa(1);
            var rb = Parla(b, mvecchio, VillageAction.Talk);
            Console.WriteLine($"  B all'arrivo: {RigaParola(rb)}");
            if (rb.Parola?.State != VillageDialog.Offer) Male("chi non porta il fagotto doveva avere solo l'offerta");
            Vai(b, x - 60f, z);

            // Consegna, e la seconda volta il vecchio d'arrivo parla della sua quest.
            Vai(a, mx + 1.5f, mz);
            Pausa(1);
            r = Parla(a, mvecchio, VillageAction.Talk);
            st = Stato();
            Console.WriteLine($"  consegna: {RigaParola(r)}: {r.Parola?.Text}; {st}");
            if (r.Parola?.State != VillageDialog.Accepted || !r.Parola.Text.Contains("arrivato") || Campo(st, "belve") != 1)
                Male("al villaggio d'arrivo il fagotto doveva essere consegnato");
            r = Parla(a, mvecchio, VillageAction.Talk);
            if (r.Parola?.State != VillageDialog.Offer) Male("consegnato il fagotto, il vecchio d'arrivo doveva offrire la sua quest");
            if (a.Cristalli(CrystalType.Rare) != 0) Male("il premio doveva darlo solo chi aveva mandato il fagotto");

            // Di ritorno: il cristallo Raro, e il villaggio ricomincia.
            Vai(a, x + 1.5f, z);
            Pausa(1);
            r = Parla(a, vecchio, VillageAction.Talk);
            a.Attendi(() => a.Cristalli(CrystalType.Rare) == 1, 3);
            st = Stato();
            Console.WriteLine($"  di ritorno: {RigaParola(r)}: {r.Parola?.Text}; cristalli rari {a.Cristalli(CrystalType.Rare)}; {st}");
            if (r.Parola?.State != VillageDialog.Completed || a.Cristalli(CrystalType.Rare) != 1)
                Male("di ritorno il vecchio doveva dare un cristallo Raro");
            if (!st.EndsWith("risposta nessuna") ||
                !((st.Contains("quest consegna") && Campo(st, "verso") >= 0) || st.Contains("quest belva")))
                Male("finita la consegna il villaggio doveva offrire una quest nuova");
        }
        finally
        {
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            a.Admin("aterra rialza");
            a.Admin("sethp 1000");
            a.Admin("clearinv");
            a.Admin("tp 30 30");
            b.Admin("tp 32 30");
            a.Admin("villaggi azzera");
            Pausa(2);
            a.Admin("villaggi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: le quest Rare mandano un fagotto lontano, cadendo lo si perde, e chi lo consegna riceve un cristallo Raro");
        return ok;
    }

    /// La belva forte di un villaggio (A9j2), dalla risposta di "villaggi belva <n>":
    /// id, dove sta, la casa, viva, vita e vita piena.
    static bool LeggiBelva(Sonda s, int n, out ulong id, out float x, out float z, out string riga)
    {
        id = 0; x = z = 0f;
        riga = s.ChiediAdmin($"villaggi belva {n}", "belva: ") ?? "";
        var p = riga.Split(", ");
        float F(string nome) =>
            p.FirstOrDefault(q => q.StartsWith(nome + " ")) is { } q &&
            float.TryParse(q.Substring(nome.Length + 1), System.Globalization.NumberStyles.Float, Inv, out var f) ? f : float.NaN;
        x = F("x"); z = F("z");
        return p.Length > 0 && p[0].StartsWith("id ") && ulong.TryParse(p[0].Substring(3), out id) && !float.IsNaN(x);
    }

    /// "casa X Z" dalla risposta di "villaggi belva".
    static string CasaBelva(string riga) =>
        riga.Split(", ").FirstOrDefault(q => q.StartsWith("casa ")) ?? "";

    public static bool BelvaForte(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- belva forte: il vecchio Raro dice solo a voce dove sta un lupo grosso; chi lo abbatte dopo aver accettato riceve un cristallo Raro");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) { a.Attendi(() => false, secondi); b.Attendi(() => false, 0.1); }
        void Vai(Sonda s, float px, float pz)
        {
            s.Admin($"tp {px.ToString(Inv)} {pz.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, px, pz) < 1f, 8);
        }

        try
        {
            a.Admin("villaggi torna");
            a.Admin("villaggi azzera");
            a.Admin("setvitality 1");
            a.Admin("setfaction 1");
            b.Admin("setfaction 2");
            a.Admin("clearinv");
            a.Admin("sethp 1000");
            b.Admin("sethp 1000");
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            b.ChiediAdmin("segnoprova si", "segno di prova: ");
            Pausa(1.5);

            if (!TrovaVillaggio(a, 2, out int n, out float x, out float z, out ulong vecchio))
            { Male("nessun villaggio Raro"); return false; }
            string Stato() => a.ChiediAdmin($"villaggi stato {n}", "stato villaggio: ") ?? "";

            var q = a.ChiediAdmin($"villaggi quest {n} belva", "villaggi: ") ?? "";
            if (!q.Contains("quest belva")) { Male($"il villaggio Raro {n} non accetta la quest della belva ({q})"); return false; }
            if (!LeggiBelva(a, n, out ulong id, out float bx, out float bz, out string riga))
            { Male($"la belva forte non c'e ({riga})"); return false; }
            Console.WriteLine($"  villaggio Raro {n} a {x:F0},{z:F0}; belva: {riga}");
            int piena = Campo(riga, "piena");
            if (Campo(riga, "viva") != 1 || piena < 300 || Campo(riga, "vita") != piena || Campo(riga, "danno") < 20)
                Male("la belva doveva essere viva e molto piu forte di un lupo (360 di vita, 22 di danno a terra piena)");
            if (Dist(x, z, bx, bz) < 80f)
                Male("la belva doveva stare su un'altra isola, lontano dal villaggio");

            // Accettata al buio: solo adesso il vecchio dice dove sta, a voce.
            Vai(a, x + 1.5f, z);
            Pausa(1);
            Parla(a, vecchio, VillageAction.Talk);
            var r = Parla(a, vecchio, VillageAction.Accept);
            string testo = r.Parola?.Text ?? "";
            Console.WriteLine($"  accettata: {RigaParola(r)}: {testo}");
            if (r.Parola?.State != VillageDialog.Accepted || !testo.Contains("lupo") ||
                !(testo.Contains("nord") || testo.Contains("sud") || testo.Contains("est") || testo.Contains("ovest")) ||
                !(testo.Contains("rocce") || testo.Contains("palude") || testo.Contains("bosco")) ||
                testo.Contains("cristallo", StringComparison.OrdinalIgnoreCase))
                Male("accettata, il vecchio doveva dire direzione e paesaggio della belva, senza nominare il cristallo");

            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  prima della caccia: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || !(r.Parola.Text.Contains("ancora vivo")) ||
                a.Cristalli(CrystalType.Rare) != 0)
                Male("con la belva viva la quest doveva restare aperta");

            // B non ha accettato: se la abbatte lui non conta per nessuno, e la
            // belva torna forte al suo posto.
            LeggiBelva(a, n, out _, out bx, out bz, out _);
            Vai(b, bx + 1f, bz);
            Pausa(0.5);
            var ab = b.ChiediAdmin($"villaggi abbatti {id}", "villaggi: ") ?? "";
            Pausa(0.5);
            LeggiBelva(a, n, out _, out _, out _, out riga);
            Console.WriteLine($"  abbattuta da B ({ab}): {riga}; A: {Stato()}");
            if (!ab.Contains($"abbattuta {id}") || Campo(riga, "viva") != 0 || Campo(riga, "fra") < 500 || Campo(Stato(), "belve") != 0)
                Male("abbattuta da chi non aveva accettato, la belva doveva cadere per dieci minuti senza contare");
            a.Admin("villaggi matura");
            Pausa(1);
            LeggiBelva(a, n, out _, out bx, out bz, out riga);
            Console.WriteLine($"  tornata: {riga}");
            if (Campo(riga, "viva") != 1 || Campo(riga, "vita") != piena)
                Male("tornata, la belva doveva avere di nuovo tutta la sua vita");
            Vai(b, x - 60f, z);

            // A la abbatte: conta, ma il premio lo da il vecchio.
            Vai(a, bx + 1f, bz);
            Pausa(0.5);
            var aa = a.ChiediAdmin($"villaggi abbatti {id}", "villaggi: ") ?? "";
            Pausa(0.5);
            var st = Stato();
            Console.WriteLine($"  abbattuta da A ({aa}): {st}");
            if (!aa.Contains($"abbattuta {id}") || Campo(st, "belve") != 1 || a.Cristalli(CrystalType.Rare) != 0)
                Male("abbattuta da chi aveva accettato, la belva doveva contare, senza premio sul posto");

            // Di ritorno: il cristallo Raro, e il villaggio ricomincia.
            Vai(a, x + 1.5f, z);
            Pausa(1);
            r = Parla(a, vecchio, VillageAction.Talk);
            a.Attendi(() => a.Cristalli(CrystalType.Rare) == 1, 3);
            st = Stato();
            Console.WriteLine($"  di ritorno: {RigaParola(r)}: {r.Parola?.Text}; cristalli rari {a.Cristalli(CrystalType.Rare)}; {st}");
            if (r.Parola?.State != VillageDialog.Completed || a.Cristalli(CrystalType.Rare) != 1)
                Male("di ritorno il vecchio doveva dare un cristallo Raro");
            if (!st.EndsWith("risposta nessuna") || !(st.Contains("quest consegna") || st.Contains("quest belva")))
                Male("finita la caccia il villaggio doveva offrire una quest nuova");

            // Con un'altra quest la belva se ne va.
            a.ChiediAdmin($"villaggi quest {n} consegna", "villaggi: ");
            LeggiBelva(a, n, out _, out _, out _, out riga);
            Console.WriteLine($"  con la consegna: {riga}");
            if (!riga.StartsWith("nessuna")) Male("senza la quest della belva la belva non doveva esserci piu");
        }
        finally
        {
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            a.Admin("aterra rialza");
            b.Admin("aterra rialza");
            a.Admin("sethp 1000");
            a.Admin("clearinv");
            a.Admin("tp 30 30");
            b.Admin("tp 32 30");
            a.Admin("villaggi azzera");
            Pausa(2);
            a.Admin("villaggi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: la belva forte sta dove dice il vecchio, conta solo per chi ha accettato, torna forte e da un cristallo Raro");
        return ok;
    }

    public static bool QuestEpiche(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- quest epiche: difendere il villaggio del centro dalle ondate, restando in piedi e vicino, per un cristallo Epico; tutti lo vedono sulla minimappa");

        using var a = new Sonda(tokenA, host, port);
        using var b = new Sonda(tokenB, host, port);
        if (!a.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) { a.Attendi(() => false, secondi); b.Attendi(() => false, 0.1); }
        void Vai(Sonda s, float px, float pz)
        {
            s.Admin($"tp {px.ToString(Inv)} {pz.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, px, pz) < 1f, 8);
        }
        string Allerta(Sonda s) => s.UltimaAllerta is not { } m ? "(nessun messaggio)"
            : m.Villages.Length == 0 ? "nessuna difesa"
            : string.Join("; ", m.Villages.Select(v =>
                $"vecchio {v.ElderId} a {v.X:F0},{v.Z:F0}, fra {v.SecondsLeft}, fazione {v.Faction}"));

        try
        {
            a.Admin("villaggi torna");
            a.Admin("villaggi azzera");
            a.Admin("setvitality 1");
            a.Admin("setfaction 1");
            b.Admin("setfaction 2");
            a.Admin("clearinv");
            a.Admin("aterra rialza");
            b.Admin("aterra rialza");
            a.Admin("sethp 1000");
            b.Admin("sethp 1000");
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            b.ChiediAdmin("segnoprova si", "segno di prova: ");
            Pausa(1.5);

            if (!TrovaVillaggio(a, 3, out int n, out float x, out float z, out ulong vecchio))
            { Male("nessun villaggio Epico"); return false; }
            string Stato(Sonda s) => s.ChiediAdmin($"villaggi stato {n}", "stato villaggio: ") ?? "";
            string Difesa(string cosa = "") =>
                a.ChiediAdmin($"villaggi difesa {n}{(cosa == "" ? "" : " " + cosa)}", "difesa: ") ?? "";

            var q = a.ChiediAdmin($"villaggi quest {n} difesa", "villaggi: ") ?? "";
            var st = Stato(a);
            Console.WriteLine($"  villaggio Epico {n} a {x:F0},{z:F0}: {st}; {Difesa()}");
            if (!q.Contains("quest difesa") || !st.Contains("quest difesa"))
            { Male($"il villaggio Epico doveva offrire la difesa ({q})"); return false; }

            // B guarda da lontano: prima nessuna difesa sulla minimappa.
            Vai(b, x + 150f, z);
            b.UltimaAllerta = null;
            b.Admin("villaggi");   // un giro di rete
            Pausa(1);
            b.Attendi(() => b.UltimaAllerta != null, 2);
            if (b.UltimaAllerta is { Villages.Length: > 0 })
                Male($"prima di accettare non doveva esserci nessuna difesa sulla minimappa ({Allerta(b)})");

            // Accettata al buio: solo adesso il vecchio dice cosa c'e da fare.
            Vai(a, x + 1.5f, z);
            Pausa(1);
            var r = Parla(a, vecchio, VillageAction.Talk);
            r = Parla(a, vecchio, VillageAction.Accept);
            Console.WriteLine($"  accettata: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || !r.Parola.Text.Contains("arrivando") ||
                r.Parola.Text.Contains("cristall"))
                Male("accettata, il vecchio doveva dire di difendere il villaggio, senza nominare il cristallo");

            bool vista = b.Attendi(() => b.UltimaAllerta is { Villages.Length: 1 }, 4);
            var al = b.UltimaAllerta?.Villages.FirstOrDefault();
            Console.WriteLine($"  B, lontano 150 m: {Allerta(b)}");
            if (!vista || al == null || al.ElderId != vecchio || Dist(al.X, al.Z, x, z) > 0.5f ||
                al.SecondsLeft < 170 || al.SecondsLeft > 180 || al.Faction != 1)
                Male("B doveva vedere sulla minimappa la difesa del villaggio, coi secondi che mancano e la fazione di A");

            // La prima ondata: predoni, a terra piena.
            Pausa(7);
            var d = Difesa();
            Console.WriteLine($"  dopo 7 secondi: {d}");
            if (Campo(d, "in corso") != 1 || Campo(d, "ondate") != 1 || Campo(d, "assalitori") != 2 ||
                Campo(d, "echi") != 0 || Campo(d, "difensori") != 1)
                Male("dopo 5 secondi doveva arrivare la prima ondata, due predoni, con A a difendere");
            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  A parla durante la difesa: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || !r.Parola.Text.Contains("Non è finita"))
                Male("durante la difesa il vecchio doveva dire di restare");

            // A se ne va: difesa persa, e nessuno difende piu.
            Vai(a, x + 40f, z);
            Pausa(2);
            d = Difesa();
            st = Stato(a);
            bool spenta = b.Attendi(() => b.UltimaAllerta is { Villages.Length: 0 }, 3);
            Console.WriteLine($"  A lontano 40 m: {d}; {st}; B: {Allerta(b)}");
            if (Campo(d, "in corso") != 0 || Campo(d, "assalitori") != 0 || Campo(st, "belve") != 2 || !spenta)
                Male("lasciato il villaggio, la difesa di A doveva essere persa, gli assalitori andati e la minimappa vuota");

            // Torna dal vecchio: la ricomincia. B si unisce, poi va a terra.
            Vai(a, x + 1.5f, z);
            Pausa(1);
            r = Parla(a, vecchio, VillageAction.Talk);
            Console.WriteLine($"  A torna dal vecchio: {RigaParola(r)}: {r.Parola?.Text}");
            if (r.Parola?.State != VillageDialog.Accepted || !r.Parola.Text.Contains("Torneranno"))
                Male("tornando dal vecchio A doveva ricominciare la difesa");
            Vai(b, x - 1.5f, z);
            Pausa(1);
            Parla(b, vecchio, VillageAction.Talk);
            var rb = Parla(b, vecchio, VillageAction.Accept);
            d = Difesa();
            Console.WriteLine($"  B accetta: {RigaParola(rb)}; {d}");
            if (Campo(d, "in corso") != 1 || Campo(d, "difensori") != 2 || Campo(d, "fazione") != 1)
                Male("B doveva unirsi alla difesa cominciata da A, fazione 1");
            b.Admin("aterra cadi");
            Pausa(2);
            d = Difesa();
            string stb = Stato(b);
            Console.WriteLine($"  B a terra: {d}; B: {stb}");
            if (Campo(d, "difensori") != 1 || Campo(stb, "belve") != 2 || Campo(d, "in corso") != 1)
                Male("B a terra doveva perdere la difesa, e A continuare");
            b.Admin("aterra rialza");

            // Fino alla fine: A resta, la difesa riesce.
            Difesa("avanti 200");
            Pausa(2);
            d = Difesa();
            st = Stato(a);
            spenta = b.Attendi(() => b.UltimaAllerta is { Villages.Length: 0 }, 3);
            Console.WriteLine($"  alla fine: {d}; {st}; B: {Allerta(b)}");
            if (Campo(d, "in corso") != 0 || Campo(d, "assalitori") != 0 || Campo(st, "belve") != 1 || !spenta)
                Male("finito il tempo con A in piedi accanto al villaggio, la difesa doveva riuscire e la minimappa svuotarsi");

            int epiciPrima = a.Cristalli(CrystalType.Epic);
            r = Parla(a, vecchio, VillageAction.Talk);
            a.Attendi(() => a.Cristalli(CrystalType.Epic) == epiciPrima + 1, 3);
            st = Stato(a);
            Console.WriteLine($"  A torna dal vecchio: {RigaParola(r)}; cristalli epici {a.Cristalli(CrystalType.Epic)}; {st}");
            if (r.Parola?.State != VillageDialog.Completed || a.Cristalli(CrystalType.Epic) != epiciPrima + 1)
                Male("dopo la difesa riuscita il vecchio doveva dare un cristallo Epico");
            if (!st.EndsWith("risposta nessuna") || !st.Contains("quest difesa"))
                Male("dopo il premio il villaggio doveva offrire di nuovo la difesa a tutti");
        }
        finally
        {
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            a.Admin("aterra rialza");
            b.Admin("aterra rialza");
            a.Admin("sethp 1000");
            a.Admin("clearinv");
            a.Admin("tp 30 30");
            b.Admin("tp 32 30");
            a.Admin("villaggi azzera");
            Pausa(2);
            a.Admin("villaggi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: la difesa del villaggio Epico si vede sulla minimappa, si perde cadendo o andando via, e chi resiste riceve un cristallo Epico");
        return ok;
    }

    /// Prima del riavvio: una quest accettata in un villaggio Comune e un
    /// villaggio Raro annientato.
    public static bool VillaggiPrepara(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        s.Admin("villaggi torna");
        s.Admin("villaggi azzera");
        s.Admin("setfaction 1");
        if (!TrovaVillaggio(s, 1, out int n, out float x, out float z, out ulong vecchio) ||
            !TrovaVillaggio(s, 2, out int raro, out float rx, out float rz, out _))
        { Console.WriteLine("  FALLITA: villaggi non trovati"); return false; }
        s.Admin($"tp {(x + 1.5f).ToString(Inv)} {z.ToString(Inv)}");
        s.Attendi(() => Dist(s.X, s.Z, x + 1.5f, z) < 1f, 8);
        s.Attendi(() => false, 1);
        s.ChiediAdmin($"villaggi quest {n} caccia", "villaggi: ");   // e una belva gia abbattuta (A9i)
        Parla(s, vecchio, VillageAction.Talk);
        var r = Parla(s, vecchio, VillageAction.Accept);
        AbbattiUnaBelva(s);
        // e la consegna del villaggio Raro: il villaggio d'arrivo deve restare (A9j1);
        // la quest dei Rari e a caso (A9j2), qui la si fissa
        s.ChiediAdmin($"villaggi quest {raro} consegna", "villaggi: ");
        s.ChiediAdmin($"villaggi uccidi {raro}", "villaggi: ");
        int verso = Campo(s.ChiediAdmin($"villaggi stato {raro}", "stato villaggio: "), "verso");
        // e la belva forte di un altro villaggio Raro: deve tornare nello stesso posto (A9j2)
        int belva = -1;
        string casa = "";
        for (int i = 0; i < 17 && belva < 0; i++)
        {
            if (i == n || i == raro) continue;
            if (!(s.ChiediAdmin($"villaggi quest {i} belva", "villaggi: ") ?? "").Contains("quest belva")) continue;
            if (LeggiBelva(s, i, out _, out _, out _, out var riga)) { belva = i; casa = CasaBelva(riga); }
        }
        s.Admin("tp 30 30");
        s.Attendi(() => false, 7);   // un salvataggio passa (ogni 5 secondi)
        System.IO.File.WriteAllText(FileVillaggi, string.Create(Inv, $"{n};{x:F2};{z:F2};{raro};{rx:F2};{rz:F2};{verso};{belva};{casa}"));
        Console.WriteLine($"  villaggi prima del riavvio: quest {RigaParola(r)} al villaggio {n}, annientato il {raro}, belva del {belva} ({casa})");
        return r.Parola?.State == VillageDialog.Accepted && belva >= 0;
    }

    public static bool VillaggiVerifica(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        if (!TrovaVillaggio(s, 1, out int n, out float x, out float z, out _) ||
            !TrovaVillaggio(s, 2, out int raro, out float rx, out float rz, out _))
        { Console.WriteLine("  FALLITA: villaggi non trovati dopo il riavvio"); return false; }
        var prima = System.IO.File.ReadAllText(FileVillaggi);
        var mio = s.ChiediAdmin($"villaggi stato {n}", "stato villaggio: ");
        var suo = s.ChiediAdmin($"villaggi stato {raro}", "stato villaggio: ");
        // La belva forte (A9j2): il numero del villaggio sta nel file di prima.
        var campi = prima.Split(';');
        int belva = campi.Length >= 9 && int.TryParse(campi[7], out var bn) ? bn : -1;
        bool belvaViva = LeggiBelva(s, belva, out _, out _, out _, out var rigaBelva);
        var posti = string.Create(Inv, $"{n};{x:F2};{z:F2};{raro};{rx:F2};{rz:F2};{Campo(suo, "verso")};{belva};{CasaBelva(rigaBelva)}");
        Console.WriteLine($"  villaggi dopo il riavvio: posti {posti} (prima {prima}); {mio}; {suo}; belva: {rigaBelva}");
        if (!belvaViva || Campo(rigaBelva, "viva") != 1 || Campo(rigaBelva, "piena") <= 60)
        { Console.WriteLine("  FALLITA: dopo il riavvio la belva forte doveva esserci, viva e forte"); return false; }
        s.Admin("villaggi azzera");
        s.Admin("tp 30 30");
        s.Attendi(() => false, 1);
        if (posti != prima || mio == null || !mio.EndsWith("quest caccia, belve 1, risposta accettata") ||
            Campo(suo, "verso") < 0 || !suo.Contains("quest consegna") ||
            Campo(suo, "vivi") != 0 || Campo(suo, "annientato") != 1 || Campo(suo, "ostili") != 2 ||
            Campo(suo, "fra") < 500 || Campo(suo, "fra") > 600)
        { Console.WriteLine("  FALLITA: posti, risposta e villaggio annientato dovevano restare com'erano"); return false; }
        return true;
    }

    // ---- l'Affioramento (A9f) --------------------------------------------------
    //
    // Le altre prove girano con l'evento spento ("affioramento via", all'inizio
    // di Program): "orologio avanti" lo farebbe spuntare in mezzo a loro.

    public static bool SpegniAffioramento(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta() || !s.StatoAffioramento("via").TryGetValue("spento", out var v) || v != "si")
        { Console.WriteLine("  FALLITA: l'Affioramento non si e' spento prima delle altre prove"); return false; }
        return true;
    }

    public static bool AffioramentoPrepara(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        s.StatoAffioramento("torna");
        s.StatoAffioramento("compari 60 -40");
        var st = s.StatoAffioramento("uccidi 1");
        s.Attendi(() => false, 7);   // un salvataggio passa (ogni 5 secondi)
        Console.WriteLine($"  affioramento prima del riavvio: {Sonda.Descrivi(st)}");
        return Sonda.Numero(st, "fase") == 2 && Sonda.Numero(st, "guardie") == 3;
    }

    public static bool AffioramentoVerifica(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        s.Attendi(() => s.UltimoAffioramento != null, 5);
        var msg = s.UltimoAffioramento;
        var st = s.StatoAffioramento();
        Console.WriteLine($"  affioramento dopo il riavvio: {Sonda.Descrivi(st)}");
        s.StatoAffioramento("togli");
        if (Sonda.Numero(st, "fase") != 2 || Sonda.Numero(st, "guardie") != 3 ||
            !st.TryGetValue("x", out var x) || x != "60.00" || !st.TryGetValue("z", out var z) || z != "-40.00" ||
            msg == null || msg.Phase != OutcropPhase.Active || !msg.Guarded)
        { Console.WriteLine("  FALLITA: l'Affioramento doveva essere ancora li', con le tre guardie rimaste in piedi"); return false; }
        return true;
    }

    public static bool LAffioramento(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- affioramento: annunciato a tutti venti minuti prima, difeso dai Radicati, preso dalla fazione che tiene la zona due minuti");

        using var a = new Sonda(tokenA, host, port);
        if (!a.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        Sonda b = null;

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) { a.Attendi(() => false, secondi); b?.Attendi(() => false, 0.3); }
        void Vai(Sonda s, float x, float z)
        {
            s.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, x, z) < 1f, 8);
        }
        Dictionary<string, string> Fai(string cosa = "") => a.StatoAffioramento(cosa);
        int N(Dictionary<string, string> st, string chiave) => Sonda.Numero(st, chiave);
        bool Arriva(Sonda s, Func<OutcropStateMsg, bool> come, double secondi = 6) =>
            s.Attendi(() => s.UltimoAffioramento is { } m && come(m), secondi);
        string Msg(Sonda s) => s.UltimoAffioramento is { } m
            ? $"fase {m.Phase}, guardia {(m.Guarded ? "si" : "no")}, fazione {m.CapturingFaction}, " +
              $"cattura {m.CaptureSeconds}/{m.CaptureNeeded}, contesa {(m.Contested ? "si" : "no")}"
            : "(nessun messaggio)";
        const float X = 25f, Z = 30f;

        try
        {
            a.Admin("aterra rialza");
            a.Admin("setvitality 1");
            a.Admin("setfaction 1");
            a.Admin("sethp 1000");
            a.Admin("clearinv");
            Vai(a, 380f, -300f);

            // Il primo fra tre ore; venti minuti prima si sa dove.
            var st = Fai("torna");
            if (N(st, "fase") != 0 || N(st, "fra") < 10790 || N(st, "fra") > 10800)
                Male($"atteso niente in vista e il prossimo fra tre ore: {Sonda.Descrivi(st)}");
            Fai("avanti 9500");
            Pausa(2.5);
            st = Fai();
            if (N(st, "fase") != 0 || a.UltimoAffioramento?.Phase != OutcropPhase.None)
                Male($"a piu' di venti minuti non si doveva annunciare niente: {Sonda.Descrivi(st)}");
            Fai("avanti 200");
            if (!Arriva(a, m => m.Phase == OutcropPhase.Announced)) Male("a meno di venti minuti l'annuncio non e' arrivato");
            var ann = a.UltimoAffioramento;
            st = Fai();
            Console.WriteLine($"  annuncio a chi e' su un'altra isola: ({ann?.X:F1}, {ann?.Z:F1}) fra {ann?.SecondsToAppear} s");
            if (ann == null || ann.SecondsToAppear < 1190 || ann.SecondsToAppear > 1200 || N(st, "fra") < 1190 ||
                MathF.Abs(ann.X) > 80f || MathF.Abs(ann.Z) > 80f || ann.Radius != 8f || ann.CaptureNeeded != 120 ||
                new[] { (0f, -55f), (-55f, 0f), (55f, 0f) }.Any(al => Dist(ann.X, ann.Z, al.Item1, al.Item2) < 15f))
                Male("l'annuncio doveva dire un posto dell'isola centrale, lontano dagli altarini, venti minuti prima");

            // Chi entra dopo lo riceve all'ingresso.
            b = new Sonda(tokenB, host, port);
            if (!b.AttendiPronta()) { Male("la seconda sonda non e' entrata"); return false; }
            b.Admin("aterra rialza");
            b.Admin("setfaction 2");
            b.Admin("sethp 1000");
            Vai(b, -380f, -300f);
            if (!Arriva(b, m => m.Phase == OutcropPhase.Announced)) Male("chi entra dopo l'annuncio non l'ha ricevuto");

            // Lo si sposta in un posto noto e si avvicina il momento.
            Fai($"annuncia {X.ToString(Inv)} {Z.ToString(Inv)}");
            if (!Arriva(a, m => m.X == X && m.Z == Z)) Male("il posto nuovo non e' arrivato");
            Fai("avanti 1150");
            Pausa(2);
            st = Fai();
            if (N(st, "fase") != 1 || N(st, "fra") > 50) Male($"atteso ancora l'annuncio, a meno di 50 s: {Sonda.Descrivi(st)}");
            Vai(a, X, Z);
            Fai("avanti 60");
            if (!Arriva(a, m => m.Phase == OutcropPhase.Active && m.Guarded)) Male("il grande cristallo non e' spuntato con la guardia");
            if (!a.Attendi(() => a.HaEvento(WorldEventKind.OutcropAppeared), 4) ||
                !b.Attendi(() => b.HaEvento(WorldEventKind.OutcropAppeared), 4))
                Male("l'evento del mondo doveva arrivare a tutte e due");

            // La guardia: un capo e tre sentinelle, e non dipende dalle vene.
            a.Admin("radicati torna");
            a.Admin("radicati via");
            st = Fai();
            a.Attendi(() => a.IdVisti(EntityType.RootSentinel).Count >= 3 && a.IdVisti(EntityType.RootChief).Count >= 1, 6);
            var capo = a.PiuVicina(EntityType.RootChief, X, Z);
            int sentinelle = a.IdVisti(EntityType.RootSentinel).Count;
            Console.WriteLine($"  spuntato: {N(st, "guardie")} guardie, capo con vita {capo?.Extra1}, sentinelle viste {sentinelle}");
            if (N(st, "guardie") != 4 || capo == null || (int)capo.Extra1 != 400 || sentinelle != 3)
                Male("attesi un capo da 400 di vita e tre sentinelle, anche dopo aver tolto le guardie delle vene");

            Pausa(3);
            Console.WriteLine($"  con la guardia in piedi: {Msg(a)}");
            if (a.UltimoAffioramento is not { CaptureSeconds: 0, CapturingFaction: 0 })
                Male("con la guardia in piedi non si doveva catturare");

            a.ChiediAdmin("segnoprova no", "segno di prova: ");
            float vita = a.Stato(a.Id).Vita;
            bool colpita = a.Attendi(() => a.Stato(a.Id).Vita < vita, 6);
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            a.Admin("aterra rialza");
            a.Admin("sethp 1000");
            if (!colpita) Male("la guardia doveva colpire chi sta accanto al cristallo");
            Pausa(1);
            Vai(a, X, Z);

            // Abbattuta la guardia il conto parte; un nemico lo azzera.
            Fai("uccidi");
            if (!Arriva(a, m => !m.Guarded && m.CapturingFaction == 1 && m.CaptureSeconds >= 3, 9))
                Male("senza guardia il conto doveva partire per la fazione 1");
            Console.WriteLine($"  senza guardia: {Msg(a)}");
            Vai(b, X + 3f, Z);
            if (!Arriva(a, m => m.Contested && m.CaptureSeconds == 0 && m.CapturingFaction == 0) ||
                !Arriva(b, m => m.Contested))
                Male("con un nemico dentro il conto doveva azzerarsi, per tutti e due");
            Console.WriteLine($"  con un nemico dentro: {Msg(a)}");

            // Un compagno non lo ferma.
            b.Admin("setfaction 1");
            if (!Arriva(a, m => !m.Contested && m.CapturingFaction == 1 && m.CaptureSeconds >= 2, 8))
                Male("con un compagno al posto del nemico il conto doveva ripartire");
            Vai(b, -380f, -300f);
            b.Admin("setfaction 2");

            // Uscendo dalla zona il conto si perde.
            Vai(a, X, Z + 15f);
            if (!Arriva(a, m => m.CaptureSeconds == 0 && m.CapturingFaction == 0))
                Male("a zona vuota il conto doveva tornare a zero");
            Vai(a, X, Z);
            if (!Arriva(a, m => m.CapturingFaction == 1 && m.CaptureSeconds is >= 2 and < 15, 8))
                Male("rientrando il conto doveva ripartire da capo");

            // Si porta il conto quasi alla fine: gli ultimi secondi passano veri.
            a.ContaCristalli();
            a.Admin("contacristalli azzera");
            Pausa(0.5);
            int epici = a.Cristalli(CrystalType.Epic);
            Fai("cattura 114");
            Pausa(2);
            if (N(Fai(), "fase") != 2) Male("a pochi secondi dalla fine non doveva essere gia' preso");
            if (!Arriva(a, m => m.Phase == OutcropPhase.None, 10) || !Arriva(b, m => m.Phase == OutcropPhase.None))
                Male("dopo 120 secondi il cristallo doveva essere preso, e saperlo tutti");
            Pausa(1.5);
            st = Fai();
            int mucchi = a.ContaCristalli();
            Console.WriteLine($"  preso: mucchi a terra {mucchi}, Epici in tasca {a.Cristalli(CrystalType.Epic) - epici}, " +
                              $"prossimo fra {N(st, "fra")}");
            if (mucchi != 1 || a.Cristalli(CrystalType.Epic) != epici)
                Male("atteso un mucchio a terra, non in tasca a chi era sopra");
            if (N(st, "fase") != 0 || N(st, "guardie") != 0 || N(st, "cadute") != 0 || N(st, "fra") < 10780)
                Male($"atteso niente piu' in campo e il prossimo fra tre ore: {Sonda.Descrivi(st)}");

            EntityState sacca = null;
            a.Attendi(() =>
            {
                lock (a.Mondo)
                    sacca = a.Mondo.Values.FirstOrDefault(e => e.Type == EntityType.DroppedItem &&
                        e.Extra1 == (int)ItemType.Crystal && e.Extra3 == (int)CrystalType.Epic &&
                        Dist(e.X, e.Z, X, Z) < 20f);
                return sacca != null;
            }, 6);
            if (sacca == null) Male("la sacca con l'Epico non si vede");
            else
            {
                if (Dist(sacca.X, sacca.Z, X, Z) < 1.9f) Male("la sacca e' caduta addosso a chi stava sul cristallo");
                Vai(a, sacca.X, sacca.Z);
                if (!a.Attendi(() => a.Cristalli(CrystalType.Epic) == epici + 1, 5))
                    Male("raccogliendo la sacca doveva arrivare un Epico");
            }
        }
        finally
        {
            a.StatoAffioramento("via");
            a.ChiediAdmin("segnoprova si", "segno di prova: ");
            a.Admin("radicati via");
            a.Admin("aterra rialza");
            a.Admin("sethp 1000");
            a.Admin("clearinv");
            a.Admin("tp 30 30");
            if (b != null) { b.Admin("setfaction 2"); b.Admin("tp 32 30"); }
            Pausa(1.5);
            b?.Dispose();
        }

        if (ok) Console.WriteLine("  OK: l'Affioramento si annuncia, si difende, si cattura da soli e lascia l'Epico a terra");
        return ok;
    }

    // ---- i covi dei Radicati (A9m) ---------------------------------------------
    //
    // Le altre prove girano senza i covi ("covi via", all'inizio di Program):
    // qui tornano, e alla fine se ne vanno di nuovo.

    public static bool TogliCovi(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta() || s.ChiediAdmin("covi via", "covi: ") != "via")
        { Console.WriteLine("  FALLITA: i covi non si sono tolti prima delle altre prove"); return false; }
        return true;
    }

    /// Il covo di quel grado piu' vicino al centro del mondo: numero, posto
    /// dell'ingresso e id dell'ingresso (A9m2).
    static bool TrovaCovo(Sonda s, int grado, out int n, out float x, out float z) =>
        TrovaCovo(s, grado, out n, out x, out z, out _);

    static bool TrovaCovo(Sonda s, int grado, out int n, out float x, out float z, out ulong ingresso)
    {
        n = -1; x = z = 0f; ingresso = 0;
        s.Admin("tp 0 0");
        s.Attendi(() => Dist(s.X, s.Z, 0f, 0f) < 1f, 8);
        var p = s.ChiediAdmin($"covi trova {grado}", "covo: ")?.Split(", ");
        return p is { Length: 4 } &&
               int.TryParse(p[0].Substring(2), out n) &&
               float.TryParse(p[1].Substring(2), System.Globalization.NumberStyles.Float, Inv, out x) &&
               float.TryParse(p[2].Substring(2), System.Globalization.NumberStyles.Float, Inv, out z) &&
               ulong.TryParse(p[3].Substring("ingresso ".Length), out ingresso);
    }

    static string FileCovi =>
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "precursori-prova-covi.txt");

    /// Entrare o uscire da un covo col comando del client: se il server lo
    /// accetta.
    static bool PortaDelCovo(Sonda s, ulong ingresso, DenAction cosa)
    {
        s.Comando(131, CommandType.Den, MessagePack.MessagePackSerializer.Serialize(
            new DenCommand { EntranceId = ingresso, Action = cosa }));
        if (!s.Attendi(() => s.Esito(131) != null, 5)) return false;
        bool ok = s.Esito(131).Success;
        s.Attendi(() => false, 0.5);
        return ok;
    }

    /// "covi dove": null se fuori, se no covo, fazione e metri dalla porta.
    static (int Covo, int Fazione, float Lx, float Lz)? DoveNelCovo(Sonda s)
    {
        var r = s.ChiediAdmin("covi dove", "dentro: ");
        if (r == null || r == "no") return null;
        var p = r.Split(", ");
        float F(string pezzo, string nome) =>
            float.Parse(pezzo.Substring(nome.Length + 1), System.Globalization.NumberStyles.Float, Inv);
        return (Campo(r, "covo"), Campo(r, "fazione"), F(p[2], "lx"), F(p[3], "lz"));
    }

    static string Riga((int Covo, int Fazione, float Lx, float Lz)? d) =>
        d is { } v ? string.Create(Inv, $"dentro il covo {v.Covo}, copia della fazione {v.Fazione}, a ({v.Lx:F1}, {v.Lz:F1}) dalla porta") : "fuori";

    public static bool ICovi(string token, string altroToken, string host, int port)
    {
        Console.WriteLine("--- covi: ingressi sul terreno, interni privati per fazione, muri, il primo custode abbattuto chiude le altre copie, bonus in zona nemica, si ripopolano");

        using var s = new Sonda(token, host, port);
        using var b = new Sonda(altroToken, host, port);
        if (!s.AttendiPronta() || !b.AttendiPronta()) { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) => s.Attendi(() => false, secondi);
        void Vai(Sonda q, float x, float z)
        {
            q.Admin($"tp {x.ToString(Inv)} {z.ToString(Inv)}");
            q.Attendi(() => Dist(q.X, q.Z, x, z) < 1f, 8);
        }
        void Segno(bool messo) => s.ChiediAdmin(messo ? "segnoprova si" : "segnoprova no", "segno di prova: ");
        void Esci(Sonda q, ulong ingresso)
        {
            if (DoveNelCovo(q) == null) return;
            q.Cammina(0f, -1f, 3);   // verso la porta, contro il muro
            PortaDelCovo(q, ingresso, DenAction.Leave);
        }
        int padroneDaTogliere = -1;
        int fazioneB = -1;
        ulong ingressoEp = 0, ingressoRa = 0;

        try
        {
            s.Admin("covi torna");
            s.Admin("covi bottino svuota");   // niente bottino lasciato dalle altre prove (T3e1)
            s.Admin("setvitality 1");
            s.Admin("covi matura");
            s.Admin("covi dado caso");
            s.Admin("setfaction 1");
            s.Admin("clearinv");
            s.Admin("sethp 1000");
            Segno(true);
            Pausa(1.5);
            var conto = s.ChiediAdmin("covi", "covi: ");
            Console.WriteLine($"  {conto}");
            if (conto != "rari 2, epici 3, svuotati 0, spenti no")
                Male("attesi 2 covi Rari e 3 Epici, tutti pieni");

            if (!TrovaCovo(s, 3, out int ep, out float ex, out float ez, out ingressoEp) ||
                !TrovaCovo(s, 2, out int ra, out float rx, out float rz, out ingressoRa))
            { Male("covi non trovati"); return false; }
            string Stato(Sonda q, int n) => q.ChiediAdmin($"covi stato {n}", "covo: ");

            // ---- Sul terreno solo l'ingresso ----
            Vai(s, ex + 10f, ez);
            if (!s.Attendi(() => s.Visto(ingressoEp) != null, 6)) Male("l'ingresso del covo Epico non si vede");
            else if (s.Visto(ingressoEp) is var vi &&
                     (vi.Type != EntityType.RootDenEntrance || (int)vi.Extra3 != 3 || vi.Extra1 != ep || vi.Extra0 != 0f))
                Male($"l'ingresso arriva come {vi.Type}, grado {vi.Extra3}, numero {vi.Extra1}, riapre fra {vi.Extra0}");
            var vicini = s.Mondo.Values.Where(e => e.Type is EntityType.RootWarden or EntityType.RootSentinel or EntityType.RootGuard &&
                                                   Dist(e.X, e.Z, ex, ez) < 20f).ToList();
            if (vicini.Count > 0) Male($"attorno all'ingresso non dovevano esserci Radicati del covo: {vicini.Count}");

            // Da lontano non si entra.
            if (PortaDelCovo(s, ingressoEp, DenAction.Enter)) Male("a 10 m dall'ingresso si e' entrati");

            // ---- Entrare ----
            Vai(s, ex + 2f, ez);
            s.UltimoInterno = null;
            bool entrato = PortaDelCovo(s, ingressoEp, DenAction.Enter);
            var dove = DoveNelCovo(s);
            var msg = s.UltimoInterno;
            Console.WriteLine($"  entrata nel covo Epico {ep}: {(entrato ? "accettata" : "rifiutata")}, {Riga(dove)}, " +
                              $"messaggio {(msg == null ? "nessuno" : $"dentro {msg.Inside}, stanze {msg.Rooms.Length}, porta ({msg.DoorX:F0}, {msg.DoorZ:F0})")}");
            if (!entrato || dove is not { } d0 || d0.Covo != ep || d0.Fazione != 1 || Math.Abs(d0.Lx) > 0.5f || Math.Abs(d0.Lz) > 0.5f)
                Male("da 2 m l'entrata doveva riuscire, alla porta della copia della propria fazione");
            if (msg == null || !msg.Inside || msg.Rooms.Length != 3 || msg.Den != ep || msg.Grade != 3 || msg.Faction != 1 ||
                Dist(msg.DoorX, msg.DoorZ, s.X, s.Z) > 1f || !msg.Rooms.Any(r => s.X >= r.MinX && s.X <= r.MaxX && s.Z >= r.MinZ && s.Z <= r.MaxZ))
                Male("entrando doveva arrivare l'interno: tre stanze, la porta dove si e', covo, grado e fazione");
            if (Dist(s.X, s.Z, 0f, 0f) < 900f) Male("l'interno doveva stare fuori dalla mappa delle isole");

            // Dentro: il custode, col suo tipo e il grado; l'ingresso no.
            var st = Stato(s, ep);
            Console.WriteLine($"  dentro: {st}");
            ulong custode = (ulong)Campo(st, "custodeid");
            if (Campo(st, "isola") != 3 /* isola centrale */ || Campo(st, "custode") != 1 ||
                Campo(st, "piena") != 600 || Campo(st, "danno") != 30 ||
                Campo(st, "guardie") != 4 || Campo(st, "gtipo") != (int)EntityType.RootSentinel ||
                Campo(st, "gpiena") != 240 || Campo(st, "gdanno") != 27 || Campo(st, "caccia") != 0 ||
                Campo(st, "copie") != 1 || Campo(st, "dentro") != 1)
                Male("il covo Epico doveva stare al centro, col custode da 600 e 30 e quattro sentinelle da 240 e 27, tranquilli, una copia e uno dentro");
            if (!s.Attendi(() => s.Visto(custode) != null, 6)) Male("il custode non si vede");
            else if (s.Visto(custode) is var v &&
                     (v.Type != EntityType.RootWarden || (int)v.Extra1 != 600 || (int)v.Extra3 != 3))
                Male($"il custode arriva come {v.Type}, vita piena {v.Extra1}, grado {v.Extra3}");
            Pausa(1);
            if (s.Vede(ingressoEp)) Male("da dentro si vedeva ancora l'ingresso sul terreno");

            // ---- I muri ----
            s.Cammina(1f, 0f, 3);
            var muro = DoveNelCovo(s);
            Console.WriteLine($"  tre secondi verso est: {Riga(muro)}");
            if (muro is not { } m1 || m1.Lx > 6.05f || m1.Lx < 5f) Male("camminando verso est ci si doveva fermare al muro, a 6 m");
            s.Cammina(0f, -1f, 2);
            muro = DoveNelCovo(s);
            if (muro is not { } m2 || m2.Lz < -1.55f) Male("camminando verso la porta ci si doveva fermare al muro");
            s.Admin("tp 30 30");
            Pausa(1);
            muro = DoveNelCovo(s);
            Console.WriteLine($"  teletrasporto fuori: {Riga(muro)}");
            if (muro == null || Dist(s.X, s.Z, 30f, 30f) < 100f) Male("un teletrasporto non doveva far uscire dal covo");
            s.Admin($"tp {(s.X + 0f).ToString(Inv)} {(s.Z + 20f).ToString(Inv)}");
            Pausa(1);
            muro = DoveNelCovo(s);
            Console.WriteLine($"  salto di 20 m attraverso il muro: {Riga(muro)}");
            if (muro is not { } m3 || m3.Lz > 9f) Male("un salto attraverso il muro doveva riportare indietro");

            // Chi si avvicina alle guardie le fa muovere.
            Segno(false);
            s.Cammina(-1f, 0f, 1.2);   // al centro della stanza
            s.Cammina(0f, 1f, 2);
            bool caccia = s.Attendi(() => Campo(Stato(s, ep), "caccia") > 0, 4);
            Console.WriteLine($"  verso il corridoio: {Riga(DoveNelCovo(s))}, caccia {(caccia ? "si" : "no")}");
            if (!caccia) Male("avvicinandosi alla prima guardia il covo doveva attaccare");
            Segno(true);

            // ---- Uscire ----
            s.Admin("sethp 1000");
            s.UltimoInterno = null;
            Esci(s, ingressoEp);
            var fuori = DoveNelCovo(s);
            Console.WriteLine($"  uscita dalla porta: {Riga(fuori)}, a {Dist(s.X, s.Z, ex, ez):F1} m dall'ingresso");
            if (fuori != null || Dist(s.X, s.Z, ex, ez) > 3f || s.UltimoInterno is not { Inside: false })
                Male("dalla porta si doveva uscire, accanto all'ingresso, col messaggio di uscita");
            s.Admin("aterra rialza");
            s.Admin("sethp 1000");

            // ---- Due fazioni, due copie ----
            var tb = Stato(b, ep);   // sul covo Epico: la copia che apre non conta per il Raro
            fazioneB = Campo(tb, "tua");
            b.Admin("setfaction 2");
            b.Admin("sethp 1000");
            b.Admin("clearinv");
            s.Admin("covi matura");
            Vai(s, rx + 2f, rz);
            Vai(b, rx - 2f, rz);
            bool ea = PortaDelCovo(s, ingressoRa, DenAction.Enter);
            bool eb = PortaDelCovo(b, ingressoRa, DenAction.Enter);
            var da = DoveNelCovo(s);
            var db = DoveNelCovo(b);
            Console.WriteLine($"  covo Raro {ra}: fazione 1 {Riga(da)}; fazione 2 {Riga(db)}");
            if (!ea || !eb || da is not { Fazione: 1 } || db is not { Fazione: 2 } || da.Value.Covo != ra || db.Value.Covo != ra)
                Male("le due fazioni dovevano entrare ognuna nella sua copia del covo Raro");
            Pausa(2);
            if (s.Vede(b.Id) || b.Vede(s.Id)) Male("dalle due copie le sonde si vedevano");
            var sr = Stato(s, ra);
            Console.WriteLine($"  {sr}");
            if (Campo(sr, "copie") != 2 || Campo(sr, "dentro") != 2) Male("attese due copie aperte con uno dentro ciascuna");
            if (Campo(sr, "isola") != 2 /* isola intermedia */ || Campo(sr, "custode") != 1 ||
                Campo(sr, "piena") != 300 || Campo(sr, "danno") != 20 ||
                Campo(sr, "guardie") != 3 || Campo(sr, "gtipo") != (int)EntityType.RootGuard ||
                Campo(sr, "gpiena") != 120 || Campo(sr, "gdanno") != 15)
                Male("il covo Raro doveva stare su un'isola intermedia, col custode da 300 e 20 e tre guardie da 120 e 15");

            // La fazione 2 abbatte per prima il suo custode: il cristallo e' suo,
            // la copia della fazione 1 si chiude e chi c'era torna fuori.
            s.UltimoInterno = null;
            s.ChiediAdmin("contacristalli azzera", "cristalli a terra: ");   // aspettato: prima del colpo dell'altra sonda
            s.ChiediAdmin("covi dado no", "covi: ");   // niente bonus, qualunque sia il padrone del settore
            var vb = b.ChiediAdmin($"covi abbatti {ra}", "covo: ");
            bool cacciata = s.Attendi(() => s.UltimoInterno is { Inside: false }, 4);
            da = DoveNelCovo(s);
            db = DoveNelCovo(b);
            var sb = Stato(b, ra);
            Console.WriteLine($"  la fazione 2 abbatte il custode: {vb}; fazione 1 {Riga(da)} " +
                              $"(\"{s.UltimoInterno?.Text}\"), a {Dist(s.X, s.Z, rx, rz):F1} m dall'ingresso; fazione 2 {Riga(db)}");
            Console.WriteLine($"  {sb}");
            if (!cacciata || da != null || Dist(s.X, s.Z, rx, rz) > 3f || string.IsNullOrEmpty(s.UltimoInterno?.Text))
                Male("abbattuto il custode dall'altra fazione, la sonda doveva tornare all'ingresso, con il perche'");
            if (db == null || Campo(sb, "vinto") != 2 || Campo(sb, "copie") != 1 || Campo(sb, "custode") != 0 ||
                Campo(sb, "fra") < 21590 || s.ContaCristalli() is var nc && nc != 1)
                Male($"chi ha vinto doveva restare dentro, il covo svuotato per sei ore, vinto dalla fazione 2, una copia sola e un cristallo a terra (cristalli: {s.ContaCristalli()})");

            // Covo svuotato: la fazione 1 non rientra e legge quando si riapre;
            // l'ingresso lo dice a tutti.
            Vai(s, rx + 2f, rz);
            int chat0; lock (s.Chat) chat0 = s.Chat.Count;
            bool rientrata = PortaDelCovo(s, ingressoRa, DenAction.Enter);
            string avviso; lock (s.Chat) avviso = s.Chat.Skip(chat0).FirstOrDefault(t => t.Contains("ripopola")) ?? "";
            var vista = s.Visto(ingressoRa);
            Console.WriteLine($"  la fazione 1 riprova: {(rientrata ? "entrata" : "rifiutata")}, \"{avviso}\", " +
                              $"l'ingresso dice {vista?.Extra0:F0} s e vinto da {vista?.Extra2:F0}");
            if (rientrata || avviso == "") Male("a covo svuotato la fazione 1 non doveva rientrare, e doveva leggere quando si ripopola");
            if (vista == null || vista.Extra0 < 21000f || (int)vista.Extra2 != 2) Male("l'ingresso doveva dire fra quanto si riapre e chi l'ha svuotato");

            // Chi ha vinto esce e rientra nella sua copia, ancora aperta.
            Esci(b, ingressoRa);
            bool rb = PortaDelCovo(b, ingressoRa, DenAction.Enter);
            Console.WriteLine($"  la fazione 2 esce e rientra: {(rb ? "entrata" : "rifiutata")}, {Riga(DoveNelCovo(b))}");
            if (!rb) Male("chi ha vinto doveva poter rientrare nella sua copia finche' e' aperta");
            Esci(b, ingressoRa);

            // Il cristallo lasciato dentro non si perde: chiusa la copia vuota, e'
            // all'ingresso.
            // Il cristallo esce a 1,5 m dall'ingresso verso il centro del mondo:
            // nessuna sonda deve stare li, o lo raccoglie da sola (1,8 m). La
            // fazione 1 aspettava a 2 m, e secondo dove stava il covo se lo
            // prendeva (A9m2). Poi si guarda dalla parte opposta al centro.
            Vai(s, rx + 30f, rz + 10f);
            Vai(b, rx + 30f, rz);
            b.Attendi(() => false, 32);
            var aTerra = b.ChiediAdmin($"covi stato {ra}", "covo: ");
            float dc = MathF.Max(0.01f, MathF.Sqrt(rx * rx + rz * rz));
            Vai(b, rx + rx / dc * 4f, rz + rz / dc * 4f);
            bool visto = b.Attendi(() => b.Mondo.Values.Any(e => e.Type == EntityType.DroppedItem && Dist(e.X, e.Z, rx, rz) < 4f), 4);
            Console.WriteLine($"  trenta secondi dopo: copie {Campo(aTerra, "copie")}; cristallo all'ingresso {(visto ? "si" : "no")}");
            if (Campo(aTerra, "copie") != 0 || !visto) Male("la copia vuota doveva chiudersi e il cristallo rimasto dentro uscire all'ingresso");

            // Sei ore di server acceso dopo, il covo e' di nuovo pieno.
            s.Admin("orologio avanti 21000");
            Pausa(2);
            if (Campo(Stato(s, ra), "fra") == 0) Male("dopo meno di sei ore il covo doveva essere ancora vuoto");
            s.Admin("orologio avanti 700");
            Pausa(2);
            sr = Stato(s, ra);
            Console.WriteLine($"  sei ore dopo: {sr}");
            if (Campo(sr, "custode") != 1 || Campo(sr, "vita") != 300 || Campo(sr, "guardie") != 3 ||
                Campo(sr, "fra") != 0 || Campo(sr, "vinto") != 0)
                Male("dopo sei ore il covo doveva tornare pieno, custode e guardie, e nessuno l'ha vinto");

            // Col custode in piedi una guardia abbattuta torna fra dieci minuti.
            s.ChiediAdmin($"covi uccidi {ra}", "covo: ");
            sr = Stato(s, ra);
            Console.WriteLine($"  guardie abbattute col custode in piedi: {sr}");
            if (Campo(sr, "guardie") != 0 || Campo(sr, "gfra") < 590 || Campo(sr, "gfra") > 600)
                Male("col custode in piedi le guardie dovevano tornare fra dieci minuti");
            s.Admin("covi matura");

            // Scollegarsi dentro: si rientra all'ingresso, fuori.
            Vai(b, rx - 2f, rz);
            PortaDelCovo(b, ingressoRa, DenAction.Enter);
            bool dentroB = DoveNelCovo(b) != null;
            b.Dispose();
            Pausa(2);
            using (var b2 = new Sonda(altroToken, host, port))
            {
                b2.AttendiPronta();
                b2.Attendi(() => b2.Vista, 5);
                var db2 = DoveNelCovo(b2);
                Console.WriteLine($"  scollegata dentro e ricollegata: {Riga(db2)}, a {Dist(b2.X, b2.Z, rx, rz):F1} m dall'ingresso");
                if (!dentroB || db2 != null || Dist(b2.X, b2.Z, rx, rz) > 3f)
                    Male("chi si scollega dentro un covo doveva ritrovarsi all'ingresso, fuori");
                if (fazioneB > 0) b2.Admin($"setfaction {fazioneB}");
                b2.Admin("tp 30 30");
                b2.Attendi(() => false, 1);
            }

            // Forza secondo la terra, come i Radicati delle vene.
            s.Admin("setvitality 0.4");
            Pausa(1.5);
            s.ChiediAdmin($"covi abbatti {ep}", "covo: ");
            s.Admin("covi matura");
            Pausa(1);
            st = Stato(s, ep);
            Console.WriteLine($"  terra a 0.4: {st}");
            if (Campo(st, "piena") != 420 || Campo(st, "danno") != 21 || Campo(st, "gpiena") != 168 || Campo(st, "gdanno") != 19)
                Male("con la terra a 0.4 attesi il custode da 420 e 21 e le sentinelle da 168 e 19");
            s.Admin("setvitality 1");
            Pausa(1.5);
            s.ChiediAdmin($"covi abbatti {ep}", "covo: ");
            s.Admin("covi matura");

            // Zona nemica: l'ingresso del covo Raro nel settore di un'altra
            // fazione. Col dado che dice si, anche un Comune; col dado che dice
            // no, solo il Raro.
            int mia = Campo(Stato(s, ra), "tua");
            int altra = mia % 4 + 1;
            padroneDaTogliere = ra;
            Console.WriteLine($"  {s.ChiediAdmin($"covi padrone {ra} {altra}", "covo: ")} (la sonda e' della fazione {mia})");
            void Abbatti(string dado, string atteso, int mucchiAttesi, string cosa)
            {
                s.Admin("covi matura");
                s.Admin("contacristalli azzera");
                s.ChiediAdmin($"covi dado {dado}", "covi: ");
                Pausa(1);
                var r = s.ChiediAdmin($"covi abbatti {ra}", "covo: ");
                Pausa(1);
                int m = s.ContaCristalli();
                Console.WriteLine($"  {cosa}, dado {dado}: {r}; mucchi a terra {m}");
                if (r != atteso || m != mucchiAttesi) Male($"{cosa}, col dado che dice {dado}, atteso '{atteso}' e {mucchiAttesi} mucchi");
            }
            Abbatti("si", "abbattuto, grado 2, quanti 1, bonus 1, nemica 1", 2, "in zona nemica");
            Abbatti("no", "abbattuto, grado 2, quanti 1, bonus 0, nemica 1", 1, "in zona nemica");
            s.ChiediAdmin($"covi padrone {ra} {mia}", "covo: ");
            Abbatti("si", "abbattuto, grado 2, quanti 1, bonus 0, nemica 0", 1, "nel settore della propria fazione");
        }
        finally
        {
            Segno(true);
            if (padroneDaTogliere >= 0) s.Admin($"covi padrone {padroneDaTogliere} 0");
            s.Admin("covi dado caso");
            s.Admin("setvitality 1");
            s.Admin("covi matura");
            s.Admin("contacristalli azzera");
            s.Admin("aterra rialza");
            s.Admin("sethp 1000");
            s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            s.Admin("clearinv");
            s.Admin("tp 30 30");
            Pausa(2);
            s.Admin("covi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: sul terreno solo l'ingresso; dentro una copia per fazione che le altre non vedono, coi muri; il primo custode abbattuto chiude le altre copie; il cristallo non si perde; bonus in zona nemica; sei ore per ripopolarsi");
        return ok;
    }

    // ---- il bottino dei Radicati (T3e1) ----------------------------------------
    //
    // Decisione di Tommaso (domande-aperte.md, sezioni 1 e 4): niente si
    // distrugge, tranne i Doni di Torak. La meta dello zaino che morendo andava
    // distrutta finisce nel bottino di un covo, con l'usura piena; la roba a
    // terra da 10 minuti di server acceso pure. Il custode del covo lo lascia
    // quando cade. Il dado della morte e il tempo a terra si forzano coi
    // comandi di prova.

    public static bool BottinoDeiRadicati(string token, string host, int port)
    {
        Console.WriteLine("--- bottino dei radicati: quello che morendo si distruggeva e la roba a terra da 10 minuti vanno in un covo, e il custode li lascia");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) => s.Attendi(() => false, secondi);
        const float MX = 320f, MZ = -280f;
        void AlPunto()
        {
            s.Admin($"tp {MX.ToString(Inv)} {MZ.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, MX, MZ) < 3f, 8);
        }
        // Il primo covo che ha preso qualcosa, e le voci di tutti i covi
        // (tipo:sottotipo:quanti:usura): ogni cosa va in un covo a caso.
        (int Covo, string[] Voci) DoveEIlBottino()
        {
            int primo = -1;
            var tutte = new List<string>();
            for (int n = 0; n < 5; n++)
            {
                var r = s.ChiediAdmin($"covi bottino {n}", "bottino: ") ?? "";
                int i = r.IndexOf("voci ", StringComparison.Ordinal);
                var voci = i < 0 ? Array.Empty<string>()
                         : r.Substring(i + 5).Split(';', StringSplitOptions.RemoveEmptyEntries);
                if (voci.Length > 0 && primo < 0) primo = n;
                tutte.AddRange(voci);
            }
            return (primo, tutte.ToArray());
        }
        bool Morto(Func<bool> svuotato)
        {
            s.Admin("kill");
            bool vuoto = s.Attendi(svuotato, 20);
            bool rinata = s.Attendi(() => Dist(s.X, s.Z, MX, MZ) > 5f, 20);
            s.Admin("sethp 1000");
            return vuoto && rinata;
        }

        try
        {
            s.Admin("covi torna");
            s.Admin("covi matura");
            s.ChiediAdmin("covi bottino svuota", "bottino: ");
            s.ChiediAdmin("covi dado no", "covi: ");
            s.Admin("setfaction 1");
            s.Admin("sethp 1000");
            s.Admin("clearinv");
            s.ChiediAdmin("segnoprova si", "segno di prova: ");

            // ---- 1. Morendo, la meta che si distruggeva va ai Radicati ----
            AlPunto();
            s.Admin("give Wood 30");
            s.Admin("give StoneSword 1");
            if (!s.Attendi(() => s.Quanti(ItemType.Wood) == 30 && s.Istanze.Values.Any(i => i.Tipo == ItemType.StoneSword), 10))
            { Male("preparazione non riuscita"); return false; }
            s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            Pausa(1);
            s.ChiediAdmin("usura 50", "usura: ");
            bool consumata = s.Attendi(() => s.Istanze.Values.Any(i => i.Tipo == ItemType.StoneSword && i.Usura < 55), 5);
            Console.WriteLine($"  prima: legno {s.Quanti(ItemType.Wood)}, spada di pietra con usura " +
                              $"{s.Istanze.Values.FirstOrDefault(i => i.Tipo == ItemType.StoneSword).Usura} su 55");
            if (!consumata) Male("la spada doveva essere consumata a meta' prima di morire");

            s.ChiediAdmin("robaterra dado radicati", "robaterra: ");
            if (!Morto(() => s.Quanti(ItemType.Wood) == 0 && !s.Istanze.Values.Any(i => i.Tipo == ItemType.StoneSword)))
                Male("morendo lo zaino doveva svuotarsi, e la sonda rinascere");
            var morte = s.ChiediAdmin("robaterra", "robaterra: ") ?? "";
            var tot = s.ChiediAdmin("covi bottino", "bottino: ") ?? "";
            var (covo1, voci1) = DoveEIlBottino();
            Console.WriteLine($"  morte col dado sui Radicati: {morte}");
            Console.WriteLine($"  bottini: {tot}; nel covo {covo1}: {string.Join(" ", voci1)}");
            if (Campo(morte, "radicati") != 2 || Campo(morte, "distrutti") != 0)
                Male("legno e spada dovevano andare ai Radicati, niente distrutto");
            if (Campo(tot, "pezzi") != 30 || Campo(tot, "esemplari") != 1 || Campo(tot, "pile") != 1)
                Male("nel bottino dovevano esserci 30 legni e una spada");
            if (!voci1.Contains($"{(int)ItemType.StoneSword}:0:1:55"))
                Male("la spada doveva entrare nel bottino con l'usura piena (55)");
            if (!voci1.Contains($"{(int)ItemType.Wood}:0:30:-1"))
                Male("il legno doveva entrare nel bottino, una pila da 30");

            // ---- 2. La roba a terra da 10 minuti passa ai Radicati ----
            // Prima via la roba lasciata qui dalle altre prove, poi bottini vuoti.
            s.Admin("clearinv");
            AlPunto();
            s.ChiediAdmin("robaterra invecchia 100000", "robaterra: ");
            s.ChiediAdmin("covi bottino svuota", "bottino: ");
            s.Admin("give Stone 12");
            if (!s.Attendi(() => s.Quanti(ItemType.Stone) == 12, 10)) { Male("la pietra non e' arrivata"); return false; }
            s.ChiediAdmin("robaterra dado terra", "robaterra: ");
            if (!Morto(() => s.Quanti(ItemType.Stone) == 0)) Male("morendo la pietra doveva lasciare lo zaino");
            s.Admin("clearinv");
            // A 8 m: sopra la pietra la sonda la raccoglierebbe da sola (1,8 m).
            s.Admin($"tp {(MX + 8f).ToString(Inv)} {MZ.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, MX + 8f, MZ) < 3f, 8);
            ulong pietra = 0;
            s.Attendi(() =>
            {
                lock (s.Mondo)
                    pietra = s.Mondo.Values.FirstOrDefault(e => e.Type == EntityType.DroppedItem &&
                                                               (int)e.Extra1 == (int)ItemType.Stone && (int)e.Extra2 == 12 &&
                                                               Dist(e.X, e.Z, MX, MZ) < 6f)?.EntityId ?? 0;
                return pietra != 0;
            }, 8);
            Console.WriteLine($"  col dado a terra: la pietra {(pietra != 0 ? "e' a terra" : "non si vede")}");
            if (pietra == 0) { Male("la pietra doveva essere a terra dove la sonda e' morta"); return false; }

            var r1 = s.ChiediAdmin("robaterra invecchia 570", "robaterra: ") ?? "";
            bool ancora = s.Vede(pietra);
            var r2 = s.ChiediAdmin("robaterra invecchia 40", "robaterra: ") ?? "";
            bool sparita = s.Attendi(() => !s.Vede(pietra), 5);
            var (covo2, voci2) = DoveEIlBottino();
            Console.WriteLine($"  dopo 9 minuti e mezzo: {r1}, ancora a terra {(ancora ? "si" : "no")}; " +
                              $"dopo 10: {r2}, sparita {(sparita ? "si" : "no")}; nel covo {covo2}: {string.Join(" ", voci2)}");
            if (Campo(r1, "passati") != 0 || !ancora) Male("prima dei 10 minuti la pietra doveva restare a terra");
            if (Campo(r2, "passati") != 1 || !sparita) Male("dopo 10 minuti la pietra doveva sparire da terra");
            if (covo2 < 0 || voci2.Length != 1 || voci2[0] != $"{(int)ItemType.Stone}:0:12:-1")
                Male("la pietra doveva entrare nel bottino di un covo, tale e quale");

            // ---- 3. Il custode lascia il bottino ----
            if (covo2 >= 0)
            {
                var prima = s.ChiediAdmin("robaterra", "robaterra: ") ?? "";
                var ab = s.ChiediAdmin($"covi abbatti {covo2}", "covo: ") ?? "";
                var dopo = s.ChiediAdmin("robaterra", "robaterra: ") ?? "";
                var (covo3, _) = DoveEIlBottino();
                Console.WriteLine($"  custode del covo {covo2} abbattuto: {ab}; roba a terra da {Campo(prima, "a terra")} a {Campo(dopo, "a terra")}");
                if (!ab.EndsWith(", bottino 1")) Male("il custode doveva lasciare il bottino (una voce)");
                if (Campo(dopo, "a terra") - Campo(prima, "a terra") != 2)
                    Male("a terra dovevano comparire il cristallo del custode e la pietra");
                if (covo3 >= 0) Male("abbattuto il custode, nessun covo doveva avere ancora bottino");
            }
        }
        finally
        {
            s.Admin("robaterra dado caso");
            s.Admin("covi dado caso");
            s.Admin("covi bottino svuota");
            s.Admin("covi matura");
            s.Admin("contacristalli azzera");
            s.Admin("sethp 1000");
            s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            s.Admin("clearinv");
            s.Admin("tp 30 30");
            Pausa(2);
            s.Admin("covi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: morendo la meta' che si distruggeva va ai Radicati con l'usura piena; la roba a terra da 10 minuti pure; il custode del covo la lascia");
        return ok;
    }

    // ---- i Doni di Torak ai Radicati (T3e2) -------------------------------------
    //
    // Decisione di Tommaso (domande-aperte.md, sezione 1 e T3e): un Dono a
    // terra da 10 minuti passa ai Radicati, ma solo in un covo di grado
    // massimo, con uno stato suo nel registro e un avviso a tutti col nome. La
    // stessa strada per la meta' "ai Radicati" dei Doni tolti per inattivita'
    // (T3c). Da li' non si riottiene col rituale ne' con "unico dai"; il custode
    // lo lascia quando cade. Due Doni del catalogo che le altre prove non
    // usano; la prova sta in fondo, e i Doni restano ai Radicati (a terra nel
    // covo) fino al giro dopo.

    public static bool DoniAiRadicati(string tokenA, string tokenB, string host, int port)
    {
        Console.WriteLine("--- doni ai radicati: un Dono a terra da 10 minuti o tolto per inattivita' va nel covo di grado massimo, con l'avviso");

        using var s = new Sonda(tokenA, host, port);
        var o = new Sonda(tokenB, host, port);
        if (!s.AttendiPronta() || !o.AttendiPronta())
        { Console.WriteLine("  FALLITA: le sonde non sono entrate in gioco"); o.Dispose(); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        bool oViva = true;
        bool Aspetta(Func<bool> cosa, double secondi) => s.Attendi(() => { if (oViva) o.Poll(); return cosa(); }, secondi);
        void Pausa(double secondi) => Aspetta(() => false, secondi);
        static int Avvisi(Sonda x) { lock (x.Registro) return x.Registro.Count(e => e.Kind == WorldEventKind.UniqueTakenByRooted); }
        static string UltimoAvviso(Sonda x) { lock (x.Registro) return x.Registro.LastOrDefault(e => e.Kind == WorldEventKind.UniqueTakenByRooted)?.Text ?? "(nessuno)"; }
        string Stato(uint id) => s.ChiediAdmin($"unico stato {id}", "unico: ") ?? "(nessuna risposta)";
        // Le voci di un covo (tipo:sottotipo:quanti:usura).
        string[] Voci(int n)
        {
            var r = s.ChiediAdmin($"covi bottino {n}", "bottino: ") ?? "";
            int i = r.IndexOf("voci ", StringComparison.Ordinal);
            return i < 0 ? Array.Empty<string>() : r.Substring(i + 5).Split(';', StringSplitOptions.RemoveEmptyEntries);
        }
        // Un Dono preciso a chi lo chiede: il primo libero fra quelli dati.
        (uint Id, string Nome) Prendi(Sonda chi, params uint[] ids)
        {
            foreach (var id in ids)
            {
                var r = chi.ChiediAdmin($"unico dai {id}", "unico: ");
                if (r != null && r.StartsWith(id + " ")) return (id, r.Substring(r.IndexOf(' ') + 1));
            }
            return (0, "");
        }
        const float MX = 350f, MZ = -250f;
        const int Pre = 2;   // un covo dell'Epico, fatto del Precursore qui

        try
        {
            s.Admin("covi torna");
            s.Admin("covi matura");
            s.Admin("setfaction 1");
            s.Admin("sethp 1000");
            s.Admin("clearinv");
            o.Admin("clearinv");
            s.ChiediAdmin("segnoprova si", "segno di prova: ");
            s.Admin($"tp {MX.ToString(Inv)} {MZ.ToString(Inv)}");
            Aspetta(() => Dist(s.X, s.Z, MX, MZ) < 3f, 8);
            // Via la roba lasciata qui da altre prove, poi bottini vuoti.
            s.ChiediAdmin("robaterra invecchia 100000", "robaterra: ");
            s.ChiediAdmin("covi bottino svuota", "bottino: ");

            // Un solo covo di grado massimo: il covo 2, fatto del Precursore.
            s.ChiediAdmin("covi precursore via", "covi: ");
            var mp = LeggiMessi(s.ChiediAdmin($"covi precursore forza {Pre}", "covi: "));
            var sp = s.ChiediAdmin($"covi stato {Pre}", "covo: ") ?? "";
            Console.WriteLine($"  covo {Pre} del Precursore: messi {mp.Messi}; {sp}");
            if (mp.Messi != 1 || Campo(sp, "grado") != 4) { Male($"il covo {Pre} doveva diventare del Precursore"); return false; }

            // ---- 1. Un Dono buttato: dopo 10 minuti ai Radicati ----
            var (dono, nome) = Prendi(s, 16, 15, 14, 13);
            if (dono == 0) { Male("nessuno dei Doni 13-16 era libero"); return false; }
            s.Attendi(() => s.Istanze.Values.Any(i => i.Tipo != ItemType.None), 3);
            var butta = s.ChiediAdmin("unico butta", "unico: ") ?? "";
            var pezzi = butta.Split(' ');
            ulong aTerra = butta.StartsWith("a terra ") && pezzi.Length >= 3 && ulong.TryParse(pezzi[2], out var et) ? et : 0;
            bool visto = Aspetta(() => aTerra != 0 && s.Vede(aTerra), 5);
            Console.WriteLine($"  A prende {dono} {nome} e lo butta: '{butta}', a terra {(visto ? "si" : "no")}, registro '{Stato(dono)}'");
            if (!visto) { Male("il Dono doveva essere a terra"); return false; }

            int as0 = Avvisi(s), ao0 = Avvisi(o);
            var r1 = s.ChiediAdmin("robaterra invecchia 570", "robaterra: ") ?? "";
            bool ancora = s.Vede(aTerra);
            string stato1 = Stato(dono);
            var r2 = s.ChiediAdmin("robaterra invecchia 40", "robaterra: ") ?? "";
            bool sparito = Aspetta(() => !s.Vede(aTerra), 5);
            bool avvisati = Aspetta(() => Avvisi(s) > as0 && Avvisi(o) > ao0, 5);
            string stato2 = Stato(dono);
            var voci = Voci(Pre);
            string altrove = string.Join(" ", Enumerable.Range(0, 5).Where(n => n != Pre).SelectMany(n => Voci(n)));
            Console.WriteLine($"  dopo 9 minuti e mezzo: {r1}, a terra {(ancora ? "si" : "no")}, '{stato1}'; dopo 10: {r2}, sparito {(sparito ? "si" : "no")}, '{stato2}'");
            Console.WriteLine($"  avviso a tutte e due {(avvisati ? "si" : "no")}: \"{UltimoAvviso(o)}\"; covo {Pre}: {string.Join(" ", voci)}; altri covi: '{altrove}'");
            if (Campo(r1, "passati") != 0 || !ancora || !stato1.StartsWith("di ")) Male("prima dei 10 minuti il Dono doveva restare a terra, di A");
            if (Campo(r2, "passati") != 1 || !sparito) Male("dopo 10 minuti il Dono doveva sparire da terra");
            if (!stato2.StartsWith("radicati")) Male($"nel registro il Dono doveva essere dei Radicati: '{stato2}'");
            if (!avvisati) Male("l'avviso UniqueTakenByRooted doveva arrivare a tutte e due le sonde");
            else if (!UltimoAvviso(o).Contains(nome) || UltimoAvviso(o) != UltimoAvviso(s)) Male("l'avviso doveva dire il nome del Dono, uguale per tutti");
            if (voci.Length != 1 || altrove != "") Male($"il Dono doveva finire solo nel bottino del covo {Pre}, quello di grado massimo");

            // Dai Radicati non si riottiene col comando.
            var ridato = o.ChiediAdmin($"unico dai {dono}", "unico: ");
            Console.WriteLine($"  B chiede 'unico dai {dono}': '{ridato}'");
            if (ridato != "nessuno") Male("un Dono dei Radicati non si doveva riottenere con 'unico dai'");

            // ---- 2. Tolto per inattivita', col dado sui Radicati ----
            uint dono2 = 0; string nome2 = "";
            o.Admin("clearinv");
            Pausa(0.6);
            (dono2, nome2) = Prendi(o, 15, 14, 13, 12);
            o.Attendi(() => o.Istanze.Values.Any(i => i.Tipo != ItemType.None), 3);
            Console.WriteLine($"  B prende {dono2} {nome2} ed esce");
            if (dono2 == 0 || dono2 == dono) { Male("B doveva avere un secondo Dono"); return false; }
            oViva = false;
            o.Dispose();
            Pausa(1.5);
            int bs0 = Avvisi(s);
            s.ChiediAdmin("unico dadoinattivo radicati", "unico: ");
            var tolto = s.ChiediAdmin($"unico invecchia {dono2} 15", "unico: ") ?? "";
            bool avviso2 = Aspetta(() => Avvisi(s) > bs0, 5);
            var voci2 = Voci(Pre);
            Console.WriteLine($"  B fuori da quindici giorni: '{tolto}', registro '{Stato(dono2)}', avviso a A {(avviso2 ? "si" : "no")} \"{UltimoAvviso(s)}\"; covo {Pre}: {string.Join(" ", voci2)}");
            if (tolto != "radicati" || !Stato(dono2).StartsWith("radicati")) Male("col dado sui Radicati il Dono doveva passare ai Radicati");
            if (!avviso2 || !UltimoAvviso(s).Contains(nome2)) Male("l'avviso dei Radicati col nome doveva arrivare ad A");
            if (voci2.Length != 2) Male($"nel covo {Pre} dovevano esserci tutti e due i Doni");

            using (var b = new Sonda(tokenB, host, port))
            {
                if (!b.AttendiPronta()) Male("la sonda B non e' rientrata");
                else
                {
                    b.Attendi(() => b.Doni != null, 3);
                    b.Attendi(() => false, 1);
                    bool haDono = b.Istanze.Values.Any(i => i.Tipo != ItemType.None);
                    Console.WriteLine($"  B rientra: esemplari nello zaino {b.Istanze.Count}, registro '{Stato(dono2)}'");
                    if (haDono) Male("rientrando B non doveva piu' avere il Dono");
                    if (!Stato(dono2).StartsWith("radicati")) Male("il rientro di B non doveva toccare il Dono dei Radicati");
                }
            }

            // ---- 3. Il custode lo lascia, e resta dei Radicati finche' non lo si raccoglie ----
            var prima = s.ChiediAdmin("robaterra", "robaterra: ") ?? "";
            var ab = s.ChiediAdmin($"covi abbatti {Pre}", "covo: ") ?? "";
            var dopo = s.ChiediAdmin("robaterra", "robaterra: ") ?? "";
            Console.WriteLine($"  custode del covo {Pre} abbattuto: {ab}; roba a terra da {Campo(prima, "a terra")} a {Campo(dopo, "a terra")}; " +
                              $"registro '{Stato(dono)}', '{Stato(dono2)}'");
            if (!ab.EndsWith(", bottino 2")) Male("il custode doveva lasciare i due Doni");
            if (Campo(dopo, "a terra") - Campo(prima, "a terra") != 3) Male("a terra dovevano comparire il cristallo e i due Doni");
            if (Voci(Pre).Length != 0) Male("abbattuto il custode il bottino doveva svuotarsi");
            if (!Stato(dono).StartsWith("radicati") || !Stato(dono2).StartsWith("radicati")) Male("a terra accanto al custode i Doni restano dei Radicati");
        }
        finally
        {
            if (oViva) o.Dispose();
            s.Admin("unico dadoinattivo caso");
            s.ChiediAdmin("covi precursore via", "covi: ");
            s.Admin("covi matura");
            s.Admin("contacristalli azzera");
            s.Admin("sethp 1000");
            s.Admin("clearinv");
            s.Admin("tp 30 30");
            Pausa(2);
            s.Admin("covi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: un Dono a terra da 10 minuti o tolto per inattivita' va nel covo del Precursore, con l'avviso a tutti; non si riottiene; il custode lo lascia");
        return ok;
    }

    // ---- niente si distrugge per usura (T3d) ------------------------------------
    //
    // Decisione di Tommaso (domande-aperte.md, sezione 1 e T3d): un oggetto
    // consumato fino in fondo non sparisce. Torna con l'usura piena nel bottino
    // dei Radicati: la roba normale in un covo a caso, un Dono di Torak nel
    // covo di grado massimo, con l'avviso. Una spada di pietra nella dotazione
    // e un'armatura Dono indossata, tutte e due a un uso, e poi a terra (il 10%
    // dell'usura): si rompono tutte e due insieme. Il Dono resta ai Radicati
    // fino al giro dopo, come in "doni ai radicati".

    public static bool UsuraAiRadicati(string token, string host, int port)
    {
        Console.WriteLine("--- usura ai radicati: un oggetto consumato fino in fondo va nel bottino di un covo con l'usura piena, un Dono nel covo di grado massimo");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string m) { Console.WriteLine("  FALLITA: " + m); ok = false; }
        void Pausa(double secondi) => s.Attendi(() => false, secondi);
        int Avvisi(WorldEventKind k) { lock (s.Registro) return s.Registro.Count(e => e.Kind == k); }
        string UltimoAvviso() { lock (s.Registro) return s.Registro.LastOrDefault(e => e.Kind == WorldEventKind.UniqueTakenByRooted)?.Text ?? "(nessuno)"; }
        string Stato(uint id) => s.ChiediAdmin($"unico stato {id}", "unico: ") ?? "(nessuna risposta)";
        string[] Voci(int n)
        {
            var r = s.ChiediAdmin($"covi bottino {n}", "bottino: ") ?? "";
            int i = r.IndexOf("voci ", StringComparison.Ordinal);
            return i < 0 ? Array.Empty<string>() : r.Substring(i + 5).Split(';', StringSplitOptions.RemoveEmptyEntries);
        }
        const float MX = 320f, MZ = -280f;
        uint dono = 0;
        int covoDono = -1;

        try
        {
            s.Admin("covi torna");
            s.Admin("covi matura");
            s.Admin("setfaction 1");
            s.Admin("sethp 1000");
            s.Admin("clearinv");
            s.ChiediAdmin("segnoprova si", "segno di prova: ");
            s.Admin($"tp {MX.ToString(Inv)} {MZ.ToString(Inv)}");
            s.Attendi(() => Dist(s.X, s.Z, MX, MZ) < 3f, 8);
            s.ChiediAdmin("covi precursore via", "covi: ");
            s.ChiediAdmin("covi bottino svuota", "bottino: ");

            // Il grado piu' alto fra i covi di adesso: li' deve andare il Dono.
            var gradi = Enumerable.Range(0, 5)
                .Select(n => Campo(s.ChiediAdmin($"covi stato {n}", "covo: ") ?? "", "grado"))
                .ToArray();
            int massimo = gradi.Max();
            Console.WriteLine($"  gradi dei covi: {string.Join(" ", gradi)}");

            // ---- preparazione: spada di pietra in mano, armatura Dono addosso ----
            string nome = "";
            foreach (var id in new uint[] { 11, 10, 9, 8 })
            {
                var r = s.ChiediAdmin($"unico dai {id}", "unico: ");
                if (r != null && r.StartsWith(id + " ")) { dono = id; nome = r.Substring(r.IndexOf(' ') + 1); break; }
            }
            if (dono == 0) { Male("nessuno dei Doni 8-11 era libero"); return false; }
            s.Admin("give StoneSword 1");
            (ItemType Tipo, int Usura) pezzo = default;
            ulong idDono = 0;
            bool arrivati = s.Attendi(() =>
            {
                lock (s.Zaino)
                {
                    var d = s.Istanze.FirstOrDefault(kv => kv.Value.Tipo != ItemType.StoneSword && kv.Value.Tipo != ItemType.None);
                    idDono = d.Key; pezzo = d.Value;
                    return idDono != 0 && s.Istanze.Values.Any(i => i.Tipo == ItemType.StoneSword);
                }
            }, 10);
            Console.WriteLine($"  A prende {dono} {nome}: {pezzo.Tipo} con usura {pezzo.Usura}, e una spada di pietra");
            if (!arrivati || pezzo.Usura <= 0) { Male("preparazione non riuscita"); return false; }
            s.Dotazione(ItemType.StoneSword, ItemType.None, SideItemType.None);
            Pausa(0.3);
            s.Indossa(idDono);
            CommandResultMsg esito = null;
            s.Attendi(() => (esito = s.Esito(113)) != null, 5);
            bool addosso = s.Attendi(() => s.Indossati?.Worn.Any(w => w.InstanceId == idDono) == true, 5);
            if (esito == null || !esito.Success || !addosso) { Male("il Dono non si e' indossato"); return false; }

            var usura = s.ChiediAdmin("usura 0", "usura: ") ?? "";
            Console.WriteLine($"  a un uso: {usura}");
            if (!usura.Contains("StoneSword=1/") || !usura.Contains($"{pezzo.Tipo}=1/")) Male("spada e Dono dovevano essere a un uso");

            // ---- a terra: il 10% dell'usura le rompe tutte e due ----
            int av0 = Avvisi(WorldEventKind.UniqueTakenByRooted), ad0 = Avvisi(WorldEventKind.UniqueDestroyed);
            s.ChiediAdmin("aterra cadi", "a terra: ");
            // Lo zaino come lo vede il server: "usura" elenca solo i pezzi che ci sono ancora.
            bool tolto = s.Attendi(() => s.Indossati?.Worn.Any(w => w.InstanceId == idDono) == false, 8);
            bool avvisato = s.Attendi(() => Avvisi(WorldEventKind.UniqueTakenByRooted) > av0, 5);
            s.ChiediAdmin("aterra rialza", "a terra: ");
            var dopoUsura = s.ChiediAdmin("usura", "usura: ") ?? "(nessuna risposta)";
            bool rotti = tolto && !dopoUsura.Contains("StoneSword=") && !dopoUsura.Contains($"{pezzo.Tipo}=");
            Console.WriteLine($"  dopo: usura '{dopoUsura}', Dono tolto dallo slot {(tolto ? "si" : "no")}");
            string stato = Stato(dono);
            var tutte = Enumerable.Range(0, 5).Select(n => (Covo: n, Voci: Voci(n))).ToArray();
            string spada = $"{(int)ItemType.StoneSword}:0:1:55";
            string donoVoce = $"{(int)pezzo.Tipo}:0:1:{pezzo.Usura}";
            var conSpada = tutte.Where(t => t.Voci.Contains(spada)).Select(t => t.Covo).ToArray();
            var conDono = tutte.Where(t => t.Voci.Contains(donoVoce)).Select(t => t.Covo).ToArray();
            covoDono = conDono.Length == 1 ? conDono[0] : -1;
            Console.WriteLine($"  a terra: rotti {(rotti ? "si" : "no")}, registro '{stato}', avviso {(avvisato ? "si" : "no")} \"{UltimoAvviso()}\"");
            Console.WriteLine($"  bottini: {string.Join(" | ", tutte.Select(t => $"{t.Covo}: {string.Join(" ", t.Voci)}"))}");
            if (!rotti) Male("a un uso, andando a terra, spada e Dono dovevano rompersi");
            if (conSpada.Length != 1) Male("la spada doveva entrare nel bottino di un covo, una volta, con l'usura piena (55)");
            if (conDono.Length != 1) Male($"il Dono doveva entrare nel bottino di un covo, una volta, con l'usura piena ({pezzo.Usura})");
            else if (gradi[covoDono] != massimo) Male($"il Dono doveva andare in un covo di grado massimo ({massimo}), non nel covo {covoDono} di grado {gradi[covoDono]}");
            if (!stato.StartsWith("radicati")) Male($"nel registro il Dono doveva essere dei Radicati: '{stato}'");
            if (!avvisato || !UltimoAvviso().Contains(nome)) Male("doveva arrivare l'avviso dei Radicati col nome del Dono");
            if (Avvisi(WorldEventKind.UniqueDestroyed) != ad0) Male("il Dono non doveva risultare distrutto");
        }
        finally
        {
            // Il custode lascia il Dono a terra nel covo: resta dei Radicati
            // fino al giro dopo, come in "doni ai radicati".
            if (covoDono >= 0) s.ChiediAdmin($"covi abbatti {covoDono}", "covo: ");
            s.Admin("aterra rialza");
            s.Admin("covi bottino svuota");
            s.Admin("covi matura");
            s.Admin("contacristalli azzera");
            s.Admin("sethp 1000");
            s.Dotazione(ItemType.None, ItemType.None, SideItemType.None);
            s.Admin("clearinv");
            s.Admin("tp 30 30");
            Pausa(2);
            s.Admin("covi via");
            Pausa(0.5);
        }

        if (ok) Console.WriteLine("  OK: consumati fino in fondo, la spada va in un covo e il Dono nel covo di grado massimo, con l'usura piena e l'avviso; niente distrutto");
        return ok;
    }

    /// Prima del riavvio: un covo Epico svuotato dalla fazione della sonda, e
    /// la sonda dentro la copia del covo Raro (A9m2).
    public static bool CoviPrepara(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        s.Admin("covi torna");
        s.Admin("covi bottino svuota");   // niente bottino lasciato dalle altre prove (T3e1)
        s.Admin("covi matura");
        s.Admin("segnoprova si");
        if (!TrovaCovo(s, 3, out int ep, out float ex, out float ez) ||
            !TrovaCovo(s, 2, out int ra, out float rx, out float rz, out ulong ingresso))
        { Console.WriteLine("  FALLITA: covi non trovati"); return false; }
        var b = s.ChiediAdmin($"covi abbatti {ep}", "covo: ");
        // Il bottino dei Radicati si salva col covo (T3e1): sette legni persi
        // morendo, col dado fissato sui Radicati. Dopo l'abbattimento, che non
        // li lasci a terra se toccano proprio a quel covo.
        s.Admin("clearinv");
        s.Admin("give Wood 7");
        s.Attendi(() => s.Quanti(ItemType.Wood) == 7, 10);
        s.ChiediAdmin("robaterra dado radicati", "robaterra: ");
        float mx = s.X, mz = s.Z;
        s.Admin("kill");
        s.Attendi(() => s.Quanti(ItemType.Wood) == 0, 20);
        s.Attendi(() => Dist(s.X, s.Z, mx, mz) > 5f, 20);
        s.ChiediAdmin("robaterra dado caso", "robaterra: ");
        s.Admin("sethp 1000");
        var bottino = s.ChiediAdmin("covi bottino", "bottino: ");
        // Un altro covo dell'Epico diventa del Precursore (A9n): i covi 2, 3 e
        // 4 sono gli Epici. Forzato: a fine giro il mondo puo' essere al tetto.
        s.Admin("covi precursore via");
        int pre = new[] { 2, 3, 4 }.First(i => i != ep);
        var mp = LeggiMessi(s.ChiediAdmin($"covi precursore forza {pre}", "covi: "));
        s.Admin($"tp {(rx + 2f).ToString(Inv)} {rz.ToString(Inv)}");
        s.Attendi(() => Dist(s.X, s.Z, rx + 2f, rz) < 1f, 8);
        bool entrata = PortaDelCovo(s, ingresso, DenAction.Enter);
        s.Attendi(() => false, 7);   // un salvataggio passa (ogni 5 secondi), con la sonda dentro
        var st = s.ChiediAdmin($"covi stato {ep}", "covo: ");
        var sr = s.ChiediAdmin($"covi stato {ra}", "covo: ");
        int fazione = Campo(st, "tua");
        var sp = s.ChiediAdmin($"covi stato {pre}", "covo: ");
        int contoCovi = Sonda.Numero(s.StatoPrecursori(), "covi");
        System.IO.File.WriteAllText(FileCovi, string.Create(Inv, $"{ep};{ex:F2};{ez:F2};{ra};{fazione};{pre}"));
        Console.WriteLine($"  covi prima del riavvio: {b}; Epico {ep}: {st}; dentro il Raro {ra}: {(entrata ? "si" : "no")}, {sr}; " +
                          $"del Precursore {pre}: {sp}; nel conto dei Precursori: {contoCovi}; {bottino}");
        bool ok = st != null && Campo(st, "custode") == 0 && Campo(st, "vinto") == fazione && entrata &&
                  Campo(sr, "dentro") == 1;
        if (Campo(bottino, "pezzi") != 7 || Campo(bottino, "pile") != 1)
        { Console.WriteLine("  FALLITA: morendo col dado sui Radicati, sette legni dovevano entrare nel bottino di un covo"); ok = false; }
        if (mp.Messi != 1 || mp.Covo != pre || Campo(sp, "grado") != 4 || Campo(sp, "precursore") != 1 || contoCovi != 1)
        { Console.WriteLine($"  FALLITA: il covo {pre} doveva essere del Precursore, e contare 1 nel tetto"); ok = false; }
        // Le prove di persistenza dopo questa girano senza covi: chi e' dentro
        // esce con loro.
        s.Admin("covi via");
        s.Attendi(() => false, 0.5);
        return ok;
    }

    public static bool CoviVerifica(string token, string host, int port)
    {
        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }
        try
        {
            var p = System.IO.File.ReadAllText(FileCovi).Split(';');
            int ep = int.Parse(p[0]), ra = int.Parse(p[3]), fazione = int.Parse(p[4]);
            float ex = float.Parse(p[1], Inv), ez = float.Parse(p[2], Inv);
            s.Admin("covi torna");
            if (!TrovaCovo(s, 3, out int n, out float x, out float z))
            { Console.WriteLine("  FALLITA: covi non trovati dopo il riavvio"); return false; }
            // Il bottino lasciato da CoviPrepara c'e' ancora (T3e1).
            var bottino = s.ChiediAdmin("covi bottino", "bottino: ");
            Console.WriteLine($"  dopo il riavvio: {bottino}");
            if (Campo(bottino, "pezzi") < 7 || Campo(bottino, "pile") < 1)   // altre prove possono aggiungere
            { Console.WriteLine("  FALLITA: i sette legni del bottino dovevano esserci ancora dopo il riavvio"); return false; }
            s.Admin("covi bottino svuota");
            var st = s.ChiediAdmin($"covi stato {ep}", "covo: ");
            var sr = s.ChiediAdmin($"covi stato {ra}", "covo: ");
            Console.WriteLine($"  covi dopo il riavvio: Epico {n} a ({x:F2}, {z:F2}): {st}; Raro {ra}: {sr}");
            bool ok = true;
            if (n != ep || Dist(x, z, ex, ez) > 0.05f)
            { Console.WriteLine($"  FALLITA: il covo Epico doveva restare il {ep} a ({ex:F2}, {ez:F2})"); ok = false; }
            int fra = Campo(st, "fra");
            if (Campo(st, "custode") != 0 || fra < 21000 || fra > 21600 || Campo(st, "vinto") != fazione)
            { Console.WriteLine("  FALLITA: il covo svuotato doveva restare svuotato, col tempo che gli mancava e chi l'ha vinto"); ok = false; }
            // La copia del Raro non si salva: dopo il riavvio e' nuova, piena, e
            // nessuno e' dentro.
            if (Campo(sr, "custode") != 1 || Campo(sr, "guardie") != 3 || Campo(sr, "dentro") != 0)
            { Console.WriteLine("  FALLITA: dopo il riavvio la copia del covo Raro doveva essere nuova, piena e vuota"); ok = false; }

            // Il covo del Precursore (A9n): lo stesso, e nessuno in piu'.
            int pre = int.Parse(p[5]);
            var sp = s.ChiediAdmin($"covi stato {pre}", "covo: ");
            var mp = LeggiMessi(s.ChiediAdmin("covi precursore", "covi: "));
            int contoCovi = Sonda.Numero(s.StatoPrecursori(), "covi");
            Console.WriteLine($"  del Precursore {pre} dopo il riavvio: {sp}; controllo: messi {mp.Messi}, del precursore {mp.Del}; nel conto: {contoCovi}");
            if (Campo(sp, "grado") != 4 || Campo(sp, "precursore") != 1 || Campo(sp, "custode") != 1 ||
                mp.Messi != 0 || mp.Del != 1 || contoCovi != 1)
            { Console.WriteLine($"  FALLITA: dopo il riavvio il covo {pre} doveva restare del Precursore, l'unico, contato una volta"); ok = false; }
            return ok;
        }
        finally
        {
            s.Admin("covi precursore via");
            s.Admin("tp 30 30");
            s.Admin("covi via");
            s.Attendi(() => false, 0.5);
        }
    }

    // -----------------------------------------------------------------------
    // T3g: nei testi del gioco il grado massimo si chiama "Dono di Torak" e gli
    // unici sono "i Doni di Torak". Nessun testo mandato a un giocatore dice
    // "Precursore" (o "Precursor", il nome dell'enum). Va per ultima: guarda i
    // testi raccolti da tutte le sonde del giro (Sonda.TestiPerGiocatori), piu'
    // un rifiuto del rituale che prima stampava l'enum. Le risposte "admin"
    // restano fuori: i comandi di prova tengono i nomi del codice.
    public static bool TestiDeiDoni(string token, string host, int port)
    {
        Console.WriteLine("--- testi dei doni di torak: nessun testo per i giocatori dice Precursore");

        using var s = new Sonda(token, host, port);
        if (!s.AttendiPronta()) { Console.WriteLine("  FALLITA: la sonda non e' entrata in gioco"); return false; }

        bool ok = true;
        void Male(string perche) { Console.WriteLine($"  FALLITA: {perche}"); ok = false; }

        // Il rifiuto per il cristallo che manca diceva "di grado Precursor".
        const ulong Sito = 20_001;
        const float AX = -222f, AZ = -224f;
        s.Admin($"tp {AX.ToString(Inv)} {AZ.ToString(Inv)}");
        if (!s.Attendi(() => Dist(s.X, s.Z, AX, AZ) < 3f, 10)) Male("teletrasporto all'altarino non riuscito");
        else
        {
            s.Admin("clearinv");
            s.Attendi(() => s.Cristalli(CrystalType.Precursor) == 0, 3);
            s.Rituale(Sito, CrystalType.Precursor);
            if (!s.Attendi(() => s.UltimoRituale != null, 6)) Male("nessuna risposta al rituale senza cristallo");
            else
            {
                var r = s.UltimoRituale;
                Console.WriteLine($"  rituale senza cristallo: accettato={r.Accepted}, rifiuto '{r.Refusal}'");
                if (r.Accepted || !r.Refusal.Contains("Dono di Torak", StringComparison.Ordinal))
                    Male("il rifiuto non nomina il cristallo Dono di Torak");
            }
        }
        s.Admin("tp 30 30");
        s.Attendi(() => false, 0.5);

        string[] testi;
        lock (Sonda.TestiPerGiocatori) testi = Sonda.TestiPerGiocatori.ToArray();
        var cattivi = testi.Where(t => t.Contains("precursor", StringComparison.OrdinalIgnoreCase)).ToArray();
        int conDono = testi.Count(t => t.Contains("Dono di Torak", StringComparison.Ordinal)
                                     || t.Contains("Doni di Torak", StringComparison.Ordinal));
        Console.WriteLine($"  testi diversi raccolti nel giro: {testi.Length}, con Dono/Doni di Torak {conDono}, con Precursore {cattivi.Length}");
        foreach (var t in cattivi.Take(10)) Console.WriteLine($"    dice Precursore: '{t}'");
        if (cattivi.Length > 0) Male("qualche testo per i giocatori dice ancora Precursore");
        if (testi.Length < 5) Male("raccolti troppo pochi testi: la raccolta non funziona");
        return ok;
    }

    static readonly System.Globalization.CultureInfo Inv =
        System.Globalization.CultureInfo.InvariantCulture;
}
