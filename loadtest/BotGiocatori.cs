// Bot che giocano con te: giocatori veri, collegati come un client, che
// obbediscono a quello che scrivi in chat. Li accende tools\bot.ps1, sul server
// di prova: si equipaggiano coi comandi di amministrazione, quindi altrove non
// farebbero niente, e sulla porta del server vero (27015) si rifiutano.
//
//   LoadTest.exe bot <quanti> <host> <porta> <urlApi>
//   LoadTest.exe bot prova <host> <porta> <urlApi>     la prova automatica
using System.Globalization;
using Precursori.Shared.Net;
using Precursori.Shared.World;

sealed class BotGiocatore
{
    public const string Aiuto =
        "segui, fermi, vieni, attacca (me), caccia (le belve), duello (fra loro), costruisci, smonta, " +
        "abilita si/no, forza base/comune/raro/epico, arma spada/lancia/arco/bastone, classe guerriero/cacciatore/esploratore/mago. " +
        "Per uno solo: bot1 segui";

    enum Fare { Segui, Fermi, Attacca, Caccia, Duello, Costruisci }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly string[] Armi   = { "spada", "lancia", "arco", "bastone" };
    static readonly string[] Classi = { "guerriero", "cacciatore", "esploratore", "mago" };

    static (ItemType Tipo, WeaponFamily Famiglia) ArmaDi(string nome) => nome switch
    {
        "lancia"  => (ItemType.WoodSpear,  WeaponFamily.Spear),
        "arco"    => (ItemType.Bow,        WeaponFamily.Bow),
        "bastone" => (ItemType.Staff,      WeaponFamily.Staff),
        _         => (ItemType.StoneSword, WeaponFamily.Sword),
    };

    readonly Sonda _s;
    readonly int _n;          // da 1, come lo chiama chi gioca
    readonly int _quanti;
    readonly Random _caso;

    Fare _fare = Fare.Segui;
    bool _usaAbilita = true;
    string _arma, _classe, _grado = "comune";
    static readonly string[] GradiArma = { "base", "comune", "raro", "epico" };
    ItemType _tipoArma;
    WeaponFamily _famiglia;

    string _capo;             // a chi si obbedisce: l'ultimo che ha parlato ai bot
    ulong _capoId;
    float _capoX, _capoZ;
    byte _capoFazione = 1;
    byte _miaFazione;

    int _chatLetti;
    uint _seq;
    bool _eraMorto;
    DateTime _prossimoElenco, _prossimaAbilita, _prossimoInput, _tiroDa = DateTime.MinValue;
    int _giroAbilita;

    // costruzione
    readonly Queue<(string Ricetta, EntityType Tipo, float X, float Z)> _daFare = new();
    readonly List<ulong> _costruiti = new();

    public volatile bool Spegni;
    /// Per la prova automatica: cosa ha combinato finora.
    public readonly HashSet<AbilityId> AbilitaUsate = new();
    public int Costruiti { get { lock (_costruiti) return _costruiti.Count; } }
    public float X => _s.X;
    public float Z => _s.Z;
    public ulong Id => _s.Id;

    public BotGiocatore(Sonda s, int numero, int quanti)
    {
        _s = s; _n = numero; _quanti = quanti;
        _caso   = new Random(numero * 7919);
        _arma   = Armi[(numero - 1) % Armi.Length];
        _classe = Classi[(numero - 1) % Classi.Length];
    }

    static void Scrivi(string t) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {t}");
    void Dice(string t) { Scrivi($"bot{_n}: {t}"); _s.Scrivi(t); }

    public void Vivi()
    {
        try
        {
            if (!_s.AttendiPronta())
            {
                Scrivi($"bot{_n}: non sono entrato ({_s.ErroreIngresso?.ToString() ?? "nessuna risposta"})");
                return;
            }
            _s.Admin(_n % 2 == 0 ? "corpo donna" : "corpo uomo");
            Equipaggiati();
            Scrivi($"bot{_n}: in gioco con {_arma} e classe {_classe}");
            while (!Spegni && !_s.Disconnessa)
            {
                _s.Poll();
                var ora = DateTime.UtcNow;
                LeggiChat();
                if (ora >= _prossimoElenco) { _prossimoElenco = ora.AddSeconds(1.5); _s.Admin("giocatori"); }
                if (ora >= _prossimoInput) { _prossimoInput = ora.AddMilliseconds(50); Passo(ora); }
                Thread.Sleep(4);
            }
            if (_s.Disconnessa) Scrivi($"bot{_n}: il server mi ha scollegato");
        }
        catch (Exception e) { Scrivi($"bot{_n}: ERRORE {e.Message}"); }
        finally { _s.Dispose(); }
    }

    // ---- prepararsi ---------------------------------------------------------

    void Equipaggiati()
    {
        (_tipoArma, _famiglia) = ArmaDi(_arma);
        _s.Admin("clearinv");
        _s.Admin("abilita azzera");
        _s.ChiediAdmin($"dai {_tipoArma} {_grado}", "dai: ");
        if (_famiglia == WeaponFamily.Bow) _s.Admin("give Arrow 200");
        _s.Dotazione(_tipoArma, ItemType.None, SideItemType.None);
        _s.Posizione(0);
        _s.ChiediAdmin($"classe {_classe}", "classe: ");
        _s.ChiediAdmin("classe sblocca", "classe: ");
        _s.ChiediAdmin($"abilita sblocca {_classe}", "abilita sblocca: ");
        _s.ChiediAdmin($"abilita sblocca {_arma}", "abilita sblocca: ");
        for (byte i = 0; i < AbilityIds.WeaponSlots; i++) CambiaSlot(AbilitySlotKind.Weapon, i);
        for (byte i = 0; i < AbilityIds.ClassActiveSlots; i++) CambiaSlot(AbilitySlotKind.ClassActive, i);
        Schierati();
    }

    /// Alleato di chi gioca, o nemico quando deve attaccare lui; nel duello i
    /// bot si dividono in due fazioni diverse dalla sua.
    void Schierati()
    {
        byte Altra(int passi) => (byte)((_capoFazione - 1 + passi) % 4 + 1);
        _miaFazione = _fare switch
        {
            Fare.Attacca => Altra(1),
            Fare.Duello  => Altra(1 + _n % 2),
            _            => _capoFazione,
        };
        _s.Admin($"setfaction {_miaFazione}");
    }

    /// Mette nello slot un'abilita a caso fra quelle sbloccate che non sono gia
    /// in uno slot: cosi, girando, si vedono tutte.
    void CambiaSlot(AbilitySlotKind tipo, byte slot)
    {
        var st = _s.Abilita;
        if (st == null) return;
        var dentro = new HashSet<AbilityId>(st.ClassActiveSlots ?? Array.Empty<AbilityId>());
        foreach (var w in st.WeaponSlots ?? Array.Empty<WeaponSlotSet>()) dentro.UnionWith(w.Abilities ?? Array.Empty<AbilityId>());
        var scelta = (st.Unlocked ?? Array.Empty<AbilityProgress>()).Select(u => u.Id)
            .Where(a => !AbilityIds.IsPassive(a) && !dentro.Contains(a))
            .Where(a => tipo == AbilitySlotKind.Weapon ? AbilityIds.FamilyOf(a) == _famiglia
                                                       : AbilityIds.ClassOf(a) != ClassId.None)
            .ToArray();
        if (scelta.Length == 0) return;
        _s.Comando(120, CommandType.SetAbilitySlot, MessagePack.MessagePackSerializer.Serialize(
            new SetAbilitySlotCommand { Kind = tipo, Family = tipo == AbilitySlotKind.Weapon ? _famiglia : WeaponFamily.None,
                                        Slot = slot, Ability = scelta[_caso.Next(scelta.Length)] }));
        _s.Attendi(() => _s.Esito(120) != null, 1);
    }

    // ---- la chat ------------------------------------------------------------

    void LeggiChat()
    {
        List<ChatMsg> nuovi;
        lock (_s.Chat) { nuovi = _s.ChatIntera.Skip(_chatLetti).ToList(); _chatLetti = _s.ChatIntera.Count; }
        foreach (var m in nuovi)
        {
            if (m.SenderId == 0) { if (m.Text.StartsWith("giocatori: ")) LeggiElenco(m.Text[11..]); continue; }
            if (EUnBot(m.SenderName)) continue;
            var p = m.Text.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0 || !p[0].StartsWith("bot")) continue;
            string numero = p[0][3..];
            if (numero != "" && (!int.TryParse(numero, out int n) || n != _n)) continue;
            bool rispondo = numero != "" || _n == 1;   // a tutti insieme risponde solo il primo
            _capo = m.SenderName;
            Obbedisci(p.Length > 1 ? p[1] : "aiuto", p.Length > 2 ? p[2] : "", rispondo);
        }
    }

    public static bool EUnBot(string nome) => nome.StartsWith("bot-", StringComparison.Ordinal);

    /// "nome|id|x|z|fazione||nome|id|..." dal comando admin "giocatori".
    void LeggiElenco(string riga)
    {
        (string Nome, ulong Id, float X, float Z, byte F)? scelto = null;
        foreach (var voce in riga.Split("||", StringSplitOptions.RemoveEmptyEntries))
        {
            var c = voce.Split('|');
            if (c.Length < 5 || EUnBot(c[0])) continue;
            var g = (c[0], ulong.Parse(c[1]), float.Parse(c[2], Inv), float.Parse(c[3], Inv), byte.Parse(c[4]));
            if (scelto == null || c[0] == _capo) scelto = g;
        }
        if (scelto is not { } v) { _capoId = 0; return; }
        bool nuovo = _capoId != v.Id;
        _capo = v.Nome; _capoId = v.Id; _capoX = v.X; _capoZ = v.Z;
        if (nuovo || v.F != _capoFazione) { _capoFazione = v.F == 0 ? (byte)1 : v.F; Schierati(); }
        if (nuovo) { Vieni(); if (_n == 1) Dice($"Ciao {_capo}! Scrivi \"bot aiuto\" per sapere cosa sappiamo fare."); }
    }

    void Vieni() => Salta(_capoX + Scarto.X, _capoZ + Scarto.Z);
    void Salta(float x, float z) => _s.Admin($"tp {x.ToString("F2", Inv)} {z.ToString("F2", Inv)}");

    /// Il posto di ognuno attorno a chi seguono, per non stare uno sull'altro.
    (float X, float Z) Scarto
    {
        get { double a = Math.PI * 2 * (_n - 1) / Math.Max(1, _quanti); return ((float)Math.Cos(a) * 3f, (float)Math.Sin(a) * 3f); }
    }

    /// Il duello sta a 16 metri da chi guarda, sulla terra: chi combatte
    /// colpisce il nemico piu vicino, e da presso sarebbe lui.
    float _arenaX, _arenaZ;
    void ScegliArena()
    {
        for (int i = 0; i < 8; i++)
        {
            double a = Math.PI / 4 * i;
            (_arenaX, _arenaZ) = (_capoX + (float)Math.Cos(a) * 16f, _capoZ + (float)Math.Sin(a) * 16f);
            if (Costa.Terra(_arenaX, _arenaZ)) break;
        }
        Salta(_arenaX + Scarto.X, _arenaZ + Scarto.Z);
    }

    void Obbedisci(string cosa, string quale, bool rispondo)
    {
        void Passa(Fare f, string detto)
        {
            _fare = f; Schierati();
            if (rispondo) Dice(detto);
        }
        switch (cosa)
        {
            case "segui":      Passa(Fare.Segui, "ti seguiamo"); break;
            case "fermi": case "fermo": case "stop": Passa(Fare.Fermi, "fermi qui"); break;
            case "vieni":      Vieni(); if (rispondo) Dice("eccoci"); break;
            case "attacca":    Passa(Fare.Attacca, "in guardia!"); break;
            case "caccia":     Passa(Fare.Caccia, "a caccia con te"); break;
            case "duello":     ScegliArena(); Passa(Fare.Duello, "ci battiamo fra noi"); break;
            case "costruisci": PreparaCampo(); Passa(Fare.Costruisci, "costruiamo un campo qui"); break;
            case "smonta":
                ulong[] via;
                lock (_costruiti) { via = _costruiti.ToArray(); _costruiti.Clear(); }
                foreach (var id in via) _s.Admin($"remove {id}");
                Passa(Fare.Segui, "campo smontato");
                break;
            case "abilita": case "abilità":
                _usaAbilita = quale != "no";
                if (rispondo) Dice(_usaAbilita ? "usiamo le abilità" : "niente abilità, solo colpi");
                break;
            case "arma" when Armi.Contains(quale):
                _arma = quale; Equipaggiati(); if (rispondo) Dice($"ora con {quale}"); break;
            case "forza" when GradiArma.Contains(quale):
                _grado = quale; Equipaggiati(); if (rispondo) Dice($"armi di grado {quale}"); break;
            case "classe" when Classi.Contains(quale):
                _classe = quale; Equipaggiati(); if (rispondo) Dice($"ora {quale}"); break;
            default:
                // la chat tiene 200 caratteri a messaggio
                if (rispondo) for (int i = 0; i < Aiuto.Length; i += 180) Dice(Aiuto.Substring(i, Math.Min(180, Aiuto.Length - i)));
                break;
        }
    }

    // ---- muoversi e combattere ------------------------------------------------

    void Manda(float mx, float mz, float yaw, uint tasti = 0) =>
        _s.Input(new InputMsg { Seq = ++_seq, MoveX = mx, MoveY = mz, Yaw = yaw, Buttons = tasti });

    static float Gradi(float dx, float dz) => MathF.Atan2(dx, dz) * 180f / MathF.PI;

    void Passo(DateTime ora)
    {
        var io = _s.Visto(_s.Id);
        bool morto = io != null && (io.Flags & PlayerFlags.Dead) != 0;
        if (morto) { _eraMorto = true; Manda(0, 0, 0); return; }
        if (_eraMorto)
        {
            // Rinato a casa sua e con lo zaino vuoto: si riequipaggia e torna.
            _eraMorto = false;
            Equipaggiati();
            if (_capoId != 0 && _fare != Fare.Fermi) Vieni();
            return;
        }
        if ((io != null && (io.Flags & PlayerFlags.Downed) != 0) || _fare == Fare.Fermi || _capoId == 0) { Manda(0, 0, 0); return; }

        var capo = _s.Visto(_capoId);
        if (capo != null) { _capoX = capo.X; _capoZ = capo.Z; }
        if (Regole.Dist(_s.X, _s.Z, _capoX, _capoZ) > 70f) { Vieni(); _prossimoInput = ora.AddSeconds(0.5); return; }

        if (_fare == Fare.Costruisci) { Costruisci(); return; }

        var nemico = Bersaglio(capo);
        if (nemico != null) Combatti(nemico, ora);
        else if (_fare == Fare.Duello) VaiA(_arenaX + Scarto.X, _arenaZ + Scarto.Z, 0.8f);
        else VaiA(_capoX + Scarto.X, _capoZ + Scarto.Z, 0.8f);
    }

    bool VaiA(float x, float z, float vicino)
    {
        float dx = x - _s.X, dz = z - _s.Z, d = MathF.Sqrt(dx * dx + dz * dz);
        if (d <= vicino) { _fermoDa = DateTime.UtcNow; Manda(0, 0, Gradi(_capoX - _s.X, _capoZ - _s.Z)); return true; }
        // Contro un albero o una palizzata si resterebbe li: dopo due secondi e
        // mezzo quasi fermi si salta a destinazione.
        var ora = DateTime.UtcNow;
        if (Regole.Dist(_s.X, _s.Z, _fermoX, _fermoZ) > 1f) { _fermoX = _s.X; _fermoZ = _s.Z; _fermoDa = ora; }
        else if ((ora - _fermoDa).TotalSeconds > 2.5) { _fermoDa = ora; Salta(x, z); return false; }
        Manda(dx / d, dz / d, Gradi(dx, dz));
        return false;
    }
    float _fermoX, _fermoZ;
    DateTime _fermoDa;

    EntityState Bersaglio(EntityState capo)
    {
        const uint giu = PlayerFlags.Dead | PlayerFlags.Downed;
        if (_fare == Fare.Attacca) return capo != null && (capo.Flags & (giu | PlayerFlags.Invisible)) == 0 ? capo : null;
        if (_fare is not (Fare.Caccia or Fare.Duello)) return null;

        EntityState scelto = null;
        float migliore = 35f;
        lock (_s.Mondo)
            foreach (var e in _s.Mondo.Values)
            {
                if (_s.Spariti.Contains(e.EntityId) || e.EntityId == _s.Id) continue;
                bool va = _fare == Fare.Caccia
                    ? e.Type is EntityType.Deer or EntityType.Boar or EntityType.Wolf && (e.Flags & PlayerFlags.Dead) == 0
                    : e.Type == EntityType.Player && e.EntityId != _capoId && (e.Flags & giu) == 0 &&
                      ((e.Flags >> 8) & 0xFF) != _miaFazione && ((e.Flags >> 8) & 0xFF) != _capoFazione;
                // La caccia resta attorno a chi gioca, non dove va la belva.
                if (!va || Regole.Dist(e.X, e.Z, _capoX, _capoZ) > 35f) continue;
                if (_fare == Fare.Duello && Regole.Dist(e.X, e.Z, _capoX, _capoZ) < 7f) continue;
                float d = Regole.Dist(e.X, e.Z, _s.X, _s.Z);
                if (d < migliore) { migliore = d; scelto = e; }
            }
        return scelto;
    }

    void Combatti(EntityState n, DateTime ora)
    {
        float dx = n.X - _s.X, dz = n.Z - _s.Z, d = MathF.Sqrt(dx * dx + dz * dz), yaw = Gradi(dx, dz);
        bool arco = _famiglia == WeaponFamily.Bow;
        float portata = arco ? 14f : 1.7f;

        if (_usaAbilita && ora >= _prossimaAbilita && d < (arco ? 18f : 5f))
        {
            _prossimaAbilita = ora.AddSeconds(1.2 + _caso.NextDouble());
            UsaAbilita(n, yaw);
        }

        float mx = 0, mz = 0;
        if (d > portata && d > 0.01f) { mx = dx / d; mz = dz / d; }
        else if (arco && d < 6f && d > 0.01f) { mx = -dx / d; mz = -dz / d; }   // l'arciere si tiene lontano

        if (!arco) { Manda(mx, mz, yaw, d <= portata + 0.6f ? 1u : 0u); return; }

        // L'arco si tende tenendo il tasto e scocca lasciandolo.
        if (d > portata) { _tiroDa = DateTime.MinValue; Manda(mx, mz, yaw); return; }
        if (_tiroDa == DateTime.MinValue) _tiroDa = ora;
        if ((ora - _tiroDa).TotalSeconds < 1.3) Manda(mx, mz, yaw, 1u << 1);
        else { _tiroDa = DateTime.MinValue; Manda(mx, mz, yaw, 1u << 2); }
    }

    /// Un'abilita per volta, girando fra i sei slot; quella riuscita lascia il
    /// posto a un'altra.
    void UsaAbilita(EntityState n, float yaw)
    {
        var st = _s.Abilita;
        if (st == null) return;
        var arma = st.WeaponSlots?.FirstOrDefault(w => w.Family == _famiglia)?.Abilities ?? Array.Empty<AbilityId>();
        var classe = st.ClassActiveSlots ?? Array.Empty<AbilityId>();
        int giro = _giroAbilita++ % (AbilityIds.WeaponSlots + AbilityIds.ClassActiveSlots);
        bool dArma = giro < AbilityIds.WeaponSlots;
        byte slot = (byte)(dArma ? giro : giro - AbilityIds.WeaponSlots);
        var fila = dArma ? arma : classe;
        var id = slot < fila.Length ? fila[slot] : AbilityId.None;
        var tipo = dArma ? AbilitySlotKind.Weapon : AbilitySlotKind.ClassActive;
        if (id == AbilityId.None) { CambiaSlot(tipo, slot); return; }

        _s.Comando(121, CommandType.UseAbility, MessagePack.MessagePackSerializer.Serialize(
            new UseAbilityCommand { Ability = id, TargetEntityId = n.EntityId, TargetX = n.X, TargetZ = n.Z, Yaw = yaw }));
        _s.Attendi(() => _s.Esito(121) != null, 0.5);
        if (_s.Esito(121) is { Success: true })
        {
            lock (AbilitaUsate) AbilitaUsate.Add(id);
            Scrivi($"bot{_n}: {id}");
        }
        CambiaSlot(tipo, slot);
    }

    // ---- costruire ------------------------------------------------------------

    /// Un campo attorno a chi gioca: le ricette vere, coi loro tempi; i
    /// materiali se li danno da soli. Ognuno fa la sua parte.
    void PreparaCampo()
    {
        float cx = _capoX, cz = _capoZ;
        var campo = new List<(string, EntityType, float, float)>
        {
            ("Campfire",     EntityType.Campfire,    cx + 4f, cz),
            ("Workbench",    EntityType.Workbench,   cx - 4f, cz + 2f),
            ("Chest",        EntityType.Chest,       cx,      cz + 5f),
            ("Water Trough", EntityType.WaterTrough, cx - 3f, cz - 5f),
            ("Farm Plot",    EntityType.FarmPlot,    cx + 5f, cz - 5f),
            ("Granary",      EntityType.Granary,     cx + 6f, cz + 6f),
        };
        _daFare.Clear();
        for (int i = 0; i < campo.Count; i++)
            if (i % _quanti == _n - 1) _daFare.Enqueue(campo[i]);
    }

    void Costruisci()
    {
        if (_daFare.Count == 0)
        {
            _fare = Fare.Segui;
            Dice("la mia parte è fatta");
            return;
        }
        var (nome, tipo, x, z) = _daFare.Peek();
        if (!VaiA(x - 1.5f, z, 0.7f)) return;
        _daFare.Dequeue();

        int indice = _s.IndiceRicetta(nome);
        if (indice < 0) { Scrivi($"bot{_n}: ricetta {nome} sconosciuta"); return; }
        foreach (var g in _s.Ricette[indice].Ingredients) _s.Admin($"give {g.Type} {Math.Max(1, g.Count)}");
        var prima = _s.IdVisti(tipo);
        _s.ChiediRicetta(indice, x, z);
        EntityState nata = null;
        if (_s.Attendi(() => (nata = _s.PiuVicina(tipo, x, z, prima)) != null, 12))
        {
            lock (_costruiti) _costruiti.Add(nata.EntityId);
            Scrivi($"bot{_n}: costruito {nome}");
        }
        else Dice($"non riesco a costruire {nome}: {_s.UltimoCraft?.ResultName}");
    }
}

static class BotInGioco
{
    public static int Vai(string[] args, Func<string, Task<string>> accedi)
    {
        bool prova = args.Length > 0 && args[0] == "prova";
        int quanti = prova ? 4 : Math.Clamp(args.Length > 0 ? int.Parse(args[0]) : 3, 1, 8);
        string host = args.Length > 1 ? args[1] : "127.0.0.1";
        int porta   = args.Length > 2 ? int.Parse(args[2]) : 27016;
        if (porta == 27015)
        {
            Console.WriteLine("27015 e' la porta del server vero: i bot girano solo su quello di prova (tools\\bot.ps1).");
            return 1;
        }

        var bot = new List<BotGiocatore>();
        var fili = new List<Thread>();
        for (int i = 1; i <= quanti; i++)
        {
            string token = accedi($"bot-{i:D2}").Result;
            if (token == null) return 1;
            var b = new BotGiocatore(new Sonda(token, host, porta), i, quanti);
            bot.Add(b);
            var t = new Thread(b.Vivi) { IsBackground = true };
            fili.Add(t);
            t.Start();
        }

        int esito = 0;
        if (prova) esito = Prova(accedi("sonda0000").Result, host, porta, bot) ? 0 : 1;
        else
        {
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; foreach (var b in bot) b.Spegni = true; };
            foreach (var t in fili) t.Join();
        }
        foreach (var b in bot) b.Spegni = true;
        foreach (var t in fili) t.Join(3000);
        return esito;
    }

    /// Una sonda fa la parte di chi gioca: scrive in chat e guarda se i bot
    /// fanno quello che dice. Meno di due minuti.
    static bool Prova(string token, string host, int porta, List<BotGiocatore> bot)
    {
        using var s = new Sonda(token, host, porta);
        if (!s.AttendiPronta()) { Console.WriteLine("FALLITA: chi gioca non e' entrato"); return false; }
        bool ok = true;
        void Serve(string cosa, bool vero) { Console.WriteLine($"  {(vero ? "OK" : "FALLITA")}: {cosa}"); ok &= vero; }
        bool Vicini(float quanto) => bot.All(b => Regole.Dist(b.X, b.Z, s.X, s.Z) < quanto);
        float Vita() => s.Visto(s.Id)?.Extra0 ?? -1f;

        const float PX = 330f, PZ = -290f;
        s.Admin("setfaction 2");
        s.Admin("segnoprova si");
        s.Admin($"tp {PX} {PZ}");
        Serve("arrivano tutti da chi gioca", s.Attendi(() => Regole.Dist(s.X, s.Z, PX, PZ) < 2f && Vicini(8f), 30));
        s.Attendi(() => false, 2);

        s.Scrivi("bot segui");
        s.Cammina(-1f, 0f, 4);
        Serve($"lo seguono a piedi (camminati {Regole.Dist(s.X, s.Z, PX, PZ):F0} m)",
              Regole.Dist(s.X, s.Z, PX, PZ) > 8f && s.Attendi(() => Vicini(6f), 6));

        s.Scrivi("bot fermi");
        s.Attendi(() => false, 1);
        s.Cammina(1f, 0f, 2.5);
        Serve("fermi, restano dove sono", bot.Any(b => Regole.Dist(b.X, b.Z, s.X, s.Z) > 8f));

        s.Scrivi("bot costruisci");
        Serve($"costruiscono il campo", s.Attendi(() => bot.Sum(b => b.Costruiti) >= 6, 40));
        s.Scrivi("bot smonta");
        Serve("lo smontano", s.Attendi(() => bot.Sum(b => b.Costruiti) == 0, 5));

        s.Scrivi("bot duello");
        s.Attendi(() => bot.Sum(b => { lock (b.AbilitaUsate) return b.AbilitaUsate.Count; }) >= 12, 35);
        int usate = bot.Sum(b => { lock (b.AbilitaUsate) return b.AbilitaUsate.Count; });
        Serve($"nel duello usano le abilita (diverse: {usate})", usate >= 8 &&
              bot.All(b => { lock (b.AbilitaUsate) return b.AbilitaUsate.Count > 0; }));

        s.Scrivi("bot segui");
        s.Attendi(() => Vicini(8f), 12);
        s.Admin("sethp 100");
        s.Attendi(() => false, 1);
        float piena = Vita();
        s.Attendi(() => false, 4);
        Serve($"da alleati non lo toccano (vita {piena} -> {Vita()})", Vita() >= piena && piena > 0);
        s.Scrivi("bot attacca");
        Serve("se glielo chiede, lo attaccano", s.Attendi(() => Vita() < piena, 15));
        s.Scrivi("bot segui");
        s.Attendi(() => false, 1);
        Console.WriteLine(ok ? "PROVA BOT SUPERATA" : "PROVA BOT FALLITA");
        return ok;
    }
}
