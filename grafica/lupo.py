# Il lupo del gioco (backlog G17a, strada A di G17): fatto tutto qui in Blender
# da script, senza scaricare niente. Sostituisce il lupo a blocchi del client
# (Art/Animals/wolf.fbx) per Wolf, TameWolf e FriendlyWolf; gli Echi oggi sono
# il lupo scurito, quindi prendono anche loro questo corpo.
#
# Come nasce:
#   scheletro  dal metarig Rigify del lupo (posizioni delle ossa), tenute solo
#              le ossa che servono al gioco (33: bacino, schiena, collo, testa,
#              mascella, orecchie, coda in quattro, quattro zampe), coda e
#              orecchie rifatte perche' il metarig le ha dritte e a giro;
#   corpo      tubi a sezioni ellittiche (tronco con la testa, zampe, coda,
#              orecchie, mascella) messi uno dentro l'altro, fusi in una sola
#              pelle col Remesh a voxel, lisciati e portati col Decimate a circa
#              7 mila triangoli (LOD0) e 2.400 (LOD1);
#   pelo       un colore per zona scritto sui vertici (dorso scuro brizzolato,
#              fianchi grigio-fulvi, ventre e muso chiari, naso e punta della
#              coda neri) piu' rumore a strisce nel verso del pelo, cotti con
#              Cycles in una texture 1K; il rilievo dei peli cotto in una normal
#              map 1K; ciuffi a carte (una texture di peli col ritaglio) sul
#              collare di pelo del collo, sulle guance, lungo il dorso e la coda;
#   collare    un anello di cuoio a parte ("collare"): GiocatoreBuilder no,
#              AnimaliBuilder lo accende solo per i lupi addomesticati;
#   clip       a chiavi da script, con i nomi che legge AnimalAnimationSetup:
#              Idle (2 s), Walk (passo a quattro tempi), Run (galoppo, per i 5
#              m/s del lupo sul server), Attack (si carica, scatta e morde),
#              Death (cede sulle zampe e si corica su un fianco).
#
# Assi come il lupo vecchio: muso verso -Y, zampe a terra a z = 0, esportato
# con -Z avanti e Y in alto (in Unity il muso guarda +Z).
#
# Uso: blender -b --python lupo.py -- <cartella di uscita> [cartella delle foto] [--cane]
# es.  ... -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Animali C:\precursori\tools\logs\screenshot
# Esce lupo.fbx con lupo_pelo.png, lupo_pelo_normal.png, lupo_ciuffi.png e
# lupo.blend accanto; con la cartella delle foto anche i render di controllo
# g17a-blender-*.png.
#
# Il cane (backlog G17b1): con --cane lo stesso script fa il cane, che nel
# gioco nasce da un lupo amico e segue il padrone. Stesso scheletro e stesse
# clip del lupo, ma: piu' piccolo (tutto per SCALA, al garrese circa 0,6 m),
# orecchie cadenti a lembo invece che dritte, coda alzata a falce, collo
# senza criniera, muso un po' piu' largo, pelo corto fulvo con petto, calze,
# lista sul muso e punta della coda bianchi; niente ciuffi a carte (era la
# nota di Tommaso sul lupo: sembrano macchie) e niente brizzolato. Il collare
# c'e' sempre: il cane ha sempre un padrone. Esce cane.fbx con cane_pelo.png,
# cane_pelo_normal.png e cane.blend; foto di controllo g17b1-blender-*.png.
# Il lupo esce identico a prima: ogni differenza passa da CANE.
#
# Gli Echi (backlog G17c): con --eco=<tipo> (eco, vagante, divoratore, araldo)
# lo stesso script fa una delle quattro creature venute da un mondo finito.
# Stesso scheletro e stesse clip del lupo, ma il corpo e' deformato per tipo
# (ECHI qui sotto: Eco piccola e magra, Vagante lunga con le zampe sottili e la
# testa bassa, Divoratore massiccio con la schiena a punte, Araldo enorme con la
# corona di schegge) e la pelle non e' pelo: pietra nera lucida, con crepe che
# brillano del viola degli Echi (#a765ff). Escono eco_<tipo>.fbx con
# eco_<tipo>_pelo.png (colore), eco_<tipo>_pelo_normal.png (crepe in rilievo) e
# eco_<tipo>_crepe.png (dove brilla, per l'emissione in Unity); niente collare,
# niente ciuffi; l'Araldo ha in piu' "corona_LOD0". Foto g17c-<tipo>-blender-*.
# Nel gioco li legge EchiBuilder.cs. Ogni differenza dal lupo passa da ECO.
import bpy, bmesh, sys, os, math, random, addon_utils
from mathutils import Vector, Matrix, Quaternion
from mathutils.bvhtree import BVHTree

args = sys.argv[sys.argv.index("--") + 1:]
CANE = "--cane" in args
ECO = next((a.split("=", 1)[1] for a in args if a.startswith("--eco=")), None)
args = [a for a in args if not a.startswith("--")]
uscita = os.path.abspath(args[0])
foto = os.path.abspath(args[1]) if len(args) > 1 else None
os.makedirs(uscita, exist_ok=True)
random.seed(17)
NOME = "cane" if CANE else "lupo"
SCALA = 0.80 if CANE else 1.0   # tutto il modello, applicata prima dei pesi
FOTO = "g17b1" if CANE else "g17a"

FPS = 30
VOXEL = 0.008          # grana della fusione: abbastanza fine per orecchie e dita
TRI_LOD0 = 7000
TRI_LOD1 = 2400
TEX = 1024

# Gli Echi, per tipo. scala: tutto il modello (il lupo e' 1); zampe: quanto si
# allungano le zampe sotto il tronco (il tronco sale di conseguenza); lungo e
# largo: il corpo in avanti e di lato; tw, th: grossezza del tronco (non della
# testa); zr: grossezza delle zampe; coda: grossezza della coda; collo: gradi
# di testa bassa tenuti in tutte le clip; punte: quante punte sulla schiena;
# corona: le schegge sopra la testa. tri0, tri1: triangoli dei due LOD.
ECHI = {
    "eco":        dict(scala=0.72, zampe=1.00, lungo=1.00, largo=0.90, tw=0.72, th=0.78, zr=0.68, coda=0.50,
                       collo=6, punte=0, corona=False, tri0=6000, tri1=2000),
    "vagante":    dict(scala=1.10, zampe=1.65, lungo=1.18, largo=0.90, tw=0.74, th=0.84, zr=0.58, coda=0.50,
                       collo=24, punte=0, corona=False, tri0=7000, tri1=2400),
    "divoratore": dict(scala=1.55, zampe=0.92, lungo=1.05, largo=1.15, tw=1.40, th=1.25, zr=1.50, coda=1.10,
                       collo=8, punte=11, corona=False, tri0=9000, tri1=3000),
    "araldo":     dict(scala=2.55, zampe=1.12, lungo=1.00, largo=1.05, tw=1.12, th=1.08, zr=1.18, coda=0.90,
                       collo=-8, punte=5, corona=True, tri0=11000, tri1=3600),
}
E = None
ZG = 0.56              # sotto questa quota (zampe) si allunga, sopra si sposta in su
ALZA = 0.0             # di quanto sale il tronco per le zampe lunghe
if ECO:
    if ECO not in ECHI:
        raise SystemExit("--eco deve essere uno fra " + ", ".join(ECHI))
    CANE = False
    E = ECHI[ECO]
    NOME = "eco_" + ECO
    SCALA = E["scala"]
    FOTO = "g17c-" + ECO
    TRI_LOD0, TRI_LOD1 = E["tri0"], E["tri1"]
    ALZA = ZG * (E["zampe"] - 1)


def D(p):
    """La deformazione dell'Eco: zampe allungate, corpo piu' lungo e largo. Per il lupo non fa niente."""
    p = Vector(p)
    if not ECO:
        return p
    z = p.z * E["zampe"] if p.z < ZG else p.z + ALZA
    return Vector((p.x * E["largo"], p.y * E["lungo"], z))

for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene
sc.render.fps = FPS
vl = bpy.context.view_layer


def attivo(o):
    for x in sc.objects:
        x.select_set(False)
    o.select_set(True)
    vl.objects.active = o


def applica(o, m):
    attivo(o)
    bpy.ops.object.modifier_apply(modifier=m.name)


def triangoli(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


def smooth01(a, b, x):
    if b == a:
        return 0.0 if x < a else 1.0
    t = max(0.0, min(1.0, (x - a) / (b - a)))
    return t * t * (3 - 2 * t)


def mescola(c1, c2, t):
    return tuple(c1[i] + (c2[i] - c1[i]) * t for i in range(3))


# ------------------------------------------------------------------ scheletro
# Dal metarig si leggono solo le posizioni; l'armatura del gioco la si fa da
# capo, con nomi che si leggono e senza le 150 ossa della faccia e delle dita.
addon_utils.enable("rigify", default_set=True)
bpy.ops.object.armature_wolf_metarig_add()
meta = bpy.context.object
M = {b.name: (b.head_local.copy(), b.tail_local.copy()) for b in meta.data.bones}
bpy.data.objects.remove(meta, do_unlink=True)

OSSA = []   # (nome, testa, coda, padre)


def osso(nome, testa, coda, padre):
    OSSA.append((nome, D(testa), D(coda), padre))


osso("Bacino", *M["spine.004"], None)
osso("Schiena1", *M["spine.005"], "Bacino")
osso("Schiena2", *M["spine.006"], "Schiena1")
osso("Schiena3", *M["spine.007"], "Schiena2")
osso("Petto", *M["spine.008"], "Schiena3")
osso("Collo1", *M["spine.009"], "Petto")
osso("Collo2", *M["spine.010"], "Collo1")
osso("Testa", *M["spine.011"], "Collo2")
# la mascella del metarig parte a meta' muso: il perno vero sta sotto l'orecchio
osso("Mascella", (0, -0.585, 0.815), (0, -0.80, 0.785), "Testa")
# la coda del metarig e' dritta all'indietro; un lupo fermo la tiene bassa
CODA = [Vector(v) for v in ((0, 0.43, 0.79), (0, 0.55, 0.735), (0, 0.65, 0.63), (0, 0.72, 0.50), (0, 0.76, 0.36))]
if CANE:
    # il cane la porta alzata, a falce sopra la groppa
    CODA = [Vector(v) for v in ((0, 0.43, 0.79), (0, 0.53, 0.84), (0, 0.61, 0.91), (0, 0.65, 0.99), (0, 0.64, 1.06))]
if ECO:
    # la coda di un Eco pende giu', piu' dritta e senza il folto del lupo
    CODA = [Vector(v) for v in ((0, 0.43, 0.79), (0, 0.55, 0.72), (0, 0.64, 0.60), (0, 0.70, 0.46), (0, 0.73, 0.32))]
# osso() deforma gia' le posizioni dell'Eco: CODA la si deforma dopo, per i tubi
for i in range(4):
    osso("Coda%d" % (i + 1), CODA[i], CODA[i + 1], "Bacino" if i == 0 else "Coda%d" % i)
for s, l in ((1, "L"), (-1, "R")):
    if CANE:
        # orecchio cadente: dall'attacco in alto sulla testa giu' lungo la guancia
        osso("Orecchio_" + l, (0.080 * s, -0.545, 0.955), (0.126 * s, -0.564, 0.825), "Testa")
    else:
        osso("Orecchio_" + l, (0.064 * s, -0.552, 0.950), (0.090 * s, -0.562, 1.040), "Testa")
    osso("Scapola_" + l, *M["shoulder." + l], "Petto")
    osso("Omero_" + l, *M["front_thigh." + l], "Scapola_" + l)
    osso("Avambraccio_" + l, *M["front_shin." + l], "Omero_" + l)
    osso("Metacarpo_" + l, *M["front_foot." + l], "Avambraccio_" + l)
    osso("Dita_" + l, *M["front_toe." + l], "Metacarpo_" + l)
    osso("Coscia_" + l, *M["thigh." + l], "Bacino")
    osso("Stinco_" + l, *M["shin." + l], "Coscia_" + l)
    osso("Tarso_" + l, *M["foot." + l], "Stinco_" + l)
    osso("DitaP_" + l, *M["toe." + l], "Tarso_" + l)
CODA = [D(v) for v in CODA]

arm_data = bpy.data.armatures.new("Armature")
arm = bpy.data.objects.new("Armature", arm_data)
sc.collection.objects.link(arm)
attivo(arm)
bpy.ops.object.mode_set(mode="EDIT")
for nome, testa, coda, padre in OSSA:
    eb = arm_data.edit_bones.new(nome)
    eb.head, eb.tail = testa, coda
    eb.roll = 0
    if padre:
        eb.parent = arm_data.edit_bones[padre]
        eb.use_connect = False
bpy.ops.object.mode_set(mode="OBJECT")
P = {n: (t, c) for n, t, c, _ in OSSA}
print("SCHELETRO", len(arm_data.bones), "ossa")

# ------------------------------------------------------------------ corpo
# Tubi a sezioni: ogni sezione e' (centro, mezza larghezza, mezza altezza).
# La sezione e' un'ellisse "gonfiata" (esponente < 2 la fa piu' piena).
ANELLO = 20


def tubo(bm, sezioni, chiudi=True, esp=2.2, su=Vector((0, 0, 1))):
    anelli = []
    for i, (c, w, h) in enumerate(sezioni):
        c = Vector(c)
        a = Vector(sezioni[max(i - 1, 0)][0])
        b = Vector(sezioni[min(i + 1, len(sezioni) - 1)][0])
        t = (b - a).normalized()
        alto = (su - t * su.dot(t))
        if alto.length < 1e-4:
            alto = Vector((0, 1, 0)) - t * t.y
        alto.normalize()
        lato = t.cross(alto).normalized()
        anello = []
        for k in range(ANELLO):
            ang = 2 * math.pi * k / ANELLO
            ca, sa = math.cos(ang), math.sin(ang)
            # superellisse: |x|^e + |y|^e = 1
            x = math.copysign(abs(ca) ** (2 / esp), ca)
            y = math.copysign(abs(sa) ** (2 / esp), sa)
            anello.append(bm.verts.new(c + lato * (x * w) + alto * (y * h)))
        anelli.append(anello)
    for i in range(len(anelli) - 1):
        for k in range(ANELLO):
            k2 = (k + 1) % ANELLO
            bm.faces.new((anelli[i][k], anelli[i][k2], anelli[i + 1][k2], anelli[i + 1][k]))
    if chiudi:
        for an, rov in ((anelli[0], True), (anelli[-1], False)):
            cen = bm.verts.new(sum((v.co for v in an), Vector()) / len(an))
            for k in range(ANELLO):
                f = (an[k], an[(k + 1) % ANELLO], cen)
                bm.faces.new(tuple(reversed(f)) if rov else f)


# Il tronco dalla groppa al naso. y, quota del centro, mezza larghezza, mezza altezza.
TRONCO = [
    (0.50, 0.755, 0.040, 0.050),
    (0.46, 0.750, 0.095, 0.110),
    (0.40, 0.740, 0.126, 0.140),
    (0.30, 0.725, 0.135, 0.150),
    (0.18, 0.715, 0.125, 0.140),
    (0.05, 0.700, 0.133, 0.165),
    (-0.08, 0.680, 0.143, 0.198),
    (-0.20, 0.665, 0.148, 0.220),
    (-0.30, 0.690, 0.142, 0.215),
    (-0.38, 0.765, 0.128, 0.160),
    (-0.45, 0.822, 0.112, 0.125),
    (-0.51, 0.865, 0.100, 0.100),
    (-0.57, 0.885, 0.100, 0.086),
    (-0.625, 0.875, 0.080, 0.070),
    (-0.67, 0.850, 0.054, 0.056),
    (-0.73, 0.835, 0.040, 0.044),
    (-0.79, 0.826, 0.033, 0.037),
    (-0.835, 0.825, 0.025, 0.028),
    (-0.852, 0.826, 0.012, 0.014),
]
if CANE:
    # tronco un po' piu' snello, collo senza la criniera, muso piu' largo e pieno
    def _cane(y, z, w, h):
        if -0.47 < y < -0.30:
            return (y, z, w * 0.86, h * 0.88)
        if y < -0.655:   # dopo gli occhi, che restano dove sono
            return (y, z, w * 1.30, h * 1.12)
        if y > -0.30:
            return (y, z, w * 0.92, h)
        return (y, z, w, h)
    TRONCO = [_cane(*sez) for sez in TRONCO]
if ECO:
    # il tronco dell'Eco: grossezza per tipo sul corpo, la testa segue solo
    # la larghezza; centri spostati come le ossa (D)
    def _eco(y, z, w, h):
        t = smooth01(-0.47, -0.53, y)              # 0 corpo ... 1 testa
        fw = E["tw"] + (E["largo"] - E["tw"]) * t
        fh = E["th"] + (E["largo"] - E["th"]) * t
        c = D((0, y, z))
        return (c.y, c.z, w * fw, h * fh)
    TRONCO = [_eco(*sez) for sez in TRONCO]


def profilo(y):
    """Quota del centro, mezza larghezza e mezza altezza del tronco alla y data."""
    if y >= TRONCO[0][0]:
        return TRONCO[0][1:]
    for a, b in zip(TRONCO, TRONCO[1:]):
        if b[0] <= y <= a[0]:
            t = (a[0] - y) / (a[0] - b[0])
            return tuple(a[i] + (b[i] - a[i]) * t for i in (1, 2, 3))
    return TRONCO[-1][1:]


def sezioni_lungo(punti, raggi, passi=3):
    """Sezioni lungo una spezzata: tra due punti 'passi' sezioni, raggi (w, h) interpolati."""
    out = []
    for i in range(len(punti) - 1):
        for j in range(passi):
            t = j / passi
            c = punti[i].lerp(punti[i + 1], t)
            w = raggi[i][0] + (raggi[i + 1][0] - raggi[i][0]) * t
            h = raggi[i][1] + (raggi[i + 1][1] - raggi[i][1]) * t
            out.append((c, w, h))
    out.append((punti[-1], raggi[-1][0], raggi[-1][1]))
    return out


bm = bmesh.new()
tubo(bm, [((0, y, z), w, h) for y, z, w, h in TRONCO], esp=2.4)
# mascella: sotto il muso, fusa con lui
LG = E["largo"] if ECO else 1.0          # la testa dell'Eco segue la larghezza
ZR = E["zr"] if ECO else 1.0             # e le zampe la loro grossezza
tubo(bm, [(D((0, -0.58, 0.815)), 0.050 * LG, 0.030 * LG), (D((0, -0.66, 0.800)), 0.040 * LG, 0.022 * LG),
          (D((0, -0.75, 0.795)), 0.030 * LG, 0.016 * LG), (D((0, -0.81, 0.797)), 0.016 * LG, 0.010 * LG)])
for s in (1, -1):
    # zampa davanti: dalla spalla (dentro il petto) alle dita
    pts = [D((0.085 * s, -0.27, 0.80)), P["Omero_L"][0] * Vector((s, 1, 1)),
           P["Avambraccio_L"][0] * Vector((s, 1, 1)), P["Metacarpo_L"][0] * Vector((s, 1, 1)),
           P["Dita_L"][0] * Vector((s, 1, 1)) + Vector((0, 0, 0.012)),
           P["Dita_L"][1] * Vector((s, 1, 1)) + Vector((0, 0.01, 0.022))]
    tubo(bm, sezioni_lungo(pts, [(w * ZR, h * ZR) for w, h in (
        (0.080, 0.100), (0.070, 0.078), (0.042, 0.046), (0.031, 0.033), (0.037, 0.030), (0.028, 0.018))], 3),
         su=Vector((0, -1, 0)))
    # zampa dietro: coscia muscolosa, garretto alto
    pts = [D((0.08 * s, 0.36, 0.78)), P["Coscia_L"][0] * Vector((s, 1, 1)),
           P["Stinco_L"][0] * Vector((s, 1, 1)), P["Tarso_L"][0] * Vector((s, 1, 1)),
           P["DitaP_L"][0] * Vector((s, 1, 1)) + Vector((0, 0, 0.012)),
           P["DitaP_L"][1] * Vector((s, 1, 1)) + Vector((0, -0.01, 0.022))]
    tubo(bm, sezioni_lungo(pts, [(w * ZR, h * ZR) for w, h in (
        (0.092, 0.115), (0.094, 0.118), (0.060, 0.068), (0.031, 0.036), (0.037, 0.030), (0.028, 0.018))], 3),
         su=Vector((0, -1, 0)))
    # orecchio: cono schiacciato avanti-dietro, spesso abbastanza per i voxel
    b, c = P["Orecchio_L"][0] * Vector((s, 1, 1)), P["Orecchio_L"][1] * Vector((s, 1, 1))
    if CANE:
        # lembo: esce dal cranio in alto, si piega e scende lungo la guancia fuori
        # dalla testa; largo avanti-indietro, sottile verso fuori, punta tonda
        q = lambda x, y, z: Vector((x * s, y, z))
        tubo(bm, [(q(0.060, -0.545, 0.950), 0.030, 0.013), (q(0.095, -0.546, 0.957), 0.036, 0.013),
                  (q(0.118, -0.550, 0.930), 0.044, 0.012), (q(0.127, -0.556, 0.885), 0.050, 0.012),
                  (q(0.129, -0.561, 0.848), 0.042, 0.011), (q(0.125, -0.565, 0.822), 0.020, 0.009)],
             su=Vector((s, 0, 1)).normalized())
    else:
        tubo(bm, [(b - (c - b) * 0.25, 0.048, 0.018), (b, 0.046, 0.017), (b.lerp(c, 0.5), 0.030, 0.013),
                  (b.lerp(c, 0.85), 0.011, 0.009), (c, 0.003, 0.004)], su=Vector((0, -1, 0)))
if CANE:
    # coda a pelo corto: sottile, si assottiglia verso la punta
    tubo(bm, sezioni_lungo([Vector((0, 0.40, 0.79))] + CODA[1:], [(0.034, 0.036), (0.033, 0.035), (0.029, 0.031),
                                                                  (0.023, 0.024), (0.011, 0.012)], 3))
elif ECO:
    # coda dell'Eco: una frusta di pietra che finisce a punta
    k = E["coda"]
    tubo(bm, sezioni_lungo([D((0, 0.40, 0.79))] + CODA[1:], [(0.060 * k, 0.064 * k), (0.050 * k, 0.054 * k),
                                                            (0.040 * k, 0.042 * k), (0.028 * k, 0.030 * k),
                                                            (0.010, 0.010)], 3))
    # punte sulla schiena: coni che escono dal dorso piegati all'indietro, piu'
    # alti sulle spalle (Divoratore lungo tutta la schiena, Araldo sul garrese)
    n = E["punte"]
    for i in range(n):
        u = i / max(1, n - 1)
        if E["corona"]:
            y0 = (-0.34 + 0.28 * u) * E["lungo"]
        else:
            y0 = (-0.40 + 0.80 * u) * E["lungo"]
        zc, w, h = profilo(y0)
        alto = (0.10 + 0.10 * math.sin(math.pi * min(1.0, u * 1.3))) * (1.25 if not E["corona"] else 0.8)
        r = 0.040 + 0.012 * random.random()
        base = Vector((0, y0, zc + h - 0.03))
        verso = Vector((0, 0.55, 1)).normalized()
        tubo(bm, [(base, r, r * 1.3), (base + verso * alto * 0.45, r * 0.55, r * 0.70),
                  (base + verso * alto * 0.85, 0.014, 0.016), (base + verso * alto, 0.008, 0.008)])
        # due punte piu' piccole ai lati, sfalsate
        if not E["corona"] and i % 2 == 1:
            for s in (1, -1):
                b2 = Vector((s * w * 0.55, y0 + 0.03, zc + h * 0.78 - 0.02))
                v2 = Vector((s * 0.55, 0.5, 1)).normalized()
                tubo(bm, [(b2, r * 0.7, r * 0.8), (b2 + v2 * alto * 0.5, r * 0.35, r * 0.4),
                          (b2 + v2 * alto * 0.7, 0.008, 0.008)])
else:
    # coda folta: piu' grossa a meta'
    tubo(bm, sezioni_lungo([Vector((0, 0.40, 0.79))] + CODA[1:], [(0.040, 0.045), (0.050, 0.055), (0.060, 0.064),
                                                                  (0.058, 0.062), (0.024, 0.026)], 3))

pelle = bpy.data.meshes.new(NOME)
bm.to_mesh(pelle)
bm.free()
corpo = bpy.data.objects.new(NOME + "_LOD0", pelle)
sc.collection.objects.link(corpo)

m = corpo.modifiers.new("fondi", "REMESH")
m.mode, m.voxel_size, m.adaptivity, m.use_smooth_shade = "VOXEL", VOXEL, 0.0, True
applica(corpo, m)
print("FUSO", triangoli(corpo), "triangoli")
m = corpo.modifiers.new("liscia", "SMOOTH")
m.factor, m.iterations = 0.6, 8
applica(corpo, m)
m = corpo.modifiers.new("alleggerisci", "DECIMATE")
m.ratio = TRI_LOD0 / max(1, triangoli(corpo))
m.use_collapse_triangulate = True
applica(corpo, m)
for p in corpo.data.polygons:
    p.use_smooth = True
print("LOD0", triangoli(corpo), "triangoli")

# ------------------------------------------------------------------ colori per zona
# Un colore per vertice dalla posizione: la texture la fa poi la cottura,
# aggiungendo il rumore fine del pelo. "zona" porta quanto e' zampa (pelo
# verticale), quanto brizzolato e quanto lucido (naso).
# I colori si pensano come nelle foto (sRGB) e si portano in lineare, che e'
# quello che cuoce Cycles: scritti lineari il primo lupo era quasi bianco.
def lineare(c):
    return tuple(v ** 2.2 for v in c)


SCURO = lineare((0.24, 0.22, 0.20))
GRIGIO = lineare((0.47, 0.43, 0.38))
FULVO = lineare((0.50, 0.43, 0.34))
CREMA = lineare((0.76, 0.71, 0.62))
NERO = lineare((0.07, 0.06, 0.06))


def colore(co, n):
    x, y, z = co
    ax = abs(x)
    zc, w, h = profilo(y)
    rel = (z - zc) / max(h, 0.01)          # -1 ventre ... +1 dorso
    zampa = smooth01(zc - h - 0.01, zc - h - 0.08, z) if -0.45 < y < 0.55 else 0.0
    # tronco: ventre crema, fianchi grigio-fulvi, dorso scuro
    c = mescola(CREMA, GRIGIO, smooth01(-0.75, -0.25, rel))
    c = mescola(c, SCURO, smooth01(0.30, 0.80, rel) * smooth01(-0.55, -0.30, y))
    # gola e petto chiari, sella scura sulle spalle
    c = mescola(c, CREMA, smooth01(-0.15, -0.55, rel) * smooth01(-0.25, -0.40, y) * smooth01(-0.62, -0.55, y))
    # zampe: fulvo davanti, crema dietro e dentro
    cz = mescola(mescola(FULVO, GRIGIO, 0.35), CREMA, 0.45 * smooth01(0.0, 0.8, n.y) if y < 0 else 0.45 * smooth01(0.0, -0.8, n.y))
    c = mescola(c, cz, zampa)
    # testa: fronte grigio-scura, guance e mento crema, muso fulvo sopra
    if y < -0.50:
        t = smooth01(-0.50, -0.56, y)
        ct = mescola(CREMA, GRIGIO, smooth01(-0.35, 0.15, rel))
        ct = mescola(ct, FULVO, smooth01(-0.66, -0.72, y) * smooth01(-0.2, 0.3, rel))
        # maschera scura intorno agli occhi
        ct = mescola(ct, SCURO, 0.6 * smooth01(0.06, 0.02, abs(y + 0.64)) * smooth01(0.1, 0.45, rel))
        c = mescola(c, ct, t)
        # naso nero
        c = mescola(c, NERO, smooth01(-0.815, -0.835, y) * smooth01(-0.55, -0.1, rel))
        # labbra scure lungo la bocca
        c = mescola(c, NERO, 0.7 * smooth01(0.012, 0.0, abs(z - 0.808)) * smooth01(-0.66, -0.70, y))
    # orecchie: scure fuori, chiare dentro (la faccia che guarda avanti)
    if z > zc + h * 0.85 and -0.61 < y < -0.50:
        t = smooth01(zc + h * 0.85, zc + h * 1.05, z)
        c = mescola(c, mescola(SCURO, CREMA, 0.7 * smooth01(0.2, 0.8, -n.y)), t)
    # coda: grigia sopra, crema sotto, punta nera
    if y > 0.46:
        t = smooth01(0.46, 0.52, y)
        cc = mescola(CREMA, GRIGIO, smooth01(-0.6, 0.2, n.z + n.y * 0.5))
        cc = mescola(cc, NERO, smooth01(0.70, 0.75, y) * smooth01(0.58, 0.45, z))
        c = mescola(c, cc, t)
    brizzola = smooth01(0.0, 0.7, rel) * (1 - zampa)
    return c, (zampa, brizzola, smooth01(-0.815, -0.835, y) * (1 - zampa))


# Il cane: mantello fulvo con la sella piu' scura, bianco su ventre, petto,
# calze, lista in mezzo alla fronte e muso; orecchie scure, punta della coda
# bianca. Niente brizzolato (la seconda zona resta a zero).
MANTO = lineare((0.55, 0.36, 0.19))
SELLA = lineare((0.33, 0.21, 0.11))
BIANCO = lineare((0.86, 0.82, 0.74))


def colore_cane(co, n):
    x, y, z = co
    ax = abs(x)
    zc, w, h = profilo(y)
    rel = (z - zc) / max(h, 0.01)
    zampa = smooth01(zc - h - 0.01, zc - h - 0.08, z) if -0.45 < y < 0.55 else 0.0
    c = mescola(BIANCO, MANTO, smooth01(-0.70, -0.35, rel))
    c = mescola(c, SELLA, 0.65 * smooth01(0.35, 0.85, rel) * smooth01(-0.40, -0.25, y) * smooth01(0.42, 0.30, y))
    # gola e petto bianchi
    c = mescola(c, BIANCO, smooth01(-0.10, -0.50, rel) * smooth01(-0.22, -0.36, y) * smooth01(-0.62, -0.55, y))
    # zampe fulve, calze bianche fino a meta' stinco
    c = mescola(c, MANTO, zampa * 0.85)
    c = mescola(c, BIANCO, smooth01(0.15, 0.07, z))
    if y < -0.50:
        t = smooth01(-0.50, -0.56, y)
        ct = mescola(BIANCO, MANTO, smooth01(-0.45, 0.0, rel))
        # lista bianca in mezzo alla fronte che si allarga sul muso
        lista = smooth01(0.030, 0.014, ax) * smooth01(-0.55, -0.60, y)
        muso = smooth01(-0.68, -0.73, y) * smooth01(0.45, 0.0, rel)
        ct = mescola(ct, BIANCO, max(lista, muso))
        c = mescola(c, ct, t)
        c = mescola(c, NERO, smooth01(-0.815, -0.835, y) * smooth01(-0.55, -0.1, rel))
        c = mescola(c, NERO, 0.6 * smooth01(0.012, 0.0, abs(z - 0.808)) * smooth01(-0.66, -0.70, y))
        # orecchie cadenti: fuori dalla testa ai lati
        c = mescola(c, SELLA, smooth01(w * 1.0, w * 1.25, ax) * smooth01(-0.50, -0.53, y) * smooth01(-0.62, -0.59, y))
    # punta della coda bianca
    if y > 0.50:
        c = mescola(c, BIANCO, smooth01(1.00, 1.045, z))
    return c, (zampa, 0.0, smooth01(-0.815, -0.835, y) * (1 - zampa))


if CANE:
    colore = colore_cane

# L'Eco: pietra nera appena violacea, piu' scura sotto; nel secondo colore
# (zona) il rosso dice quante crepe: tante su dorso, spalle e testa, poche
# sulle zampe e sotto la pancia.
OSSIDIANA = lineare((0.085, 0.075, 0.100))
FONDO = lineare((0.040, 0.035, 0.050))


def colore_eco(co, n):
    x, y, z = co
    zc, w, h = profilo(y)
    rel = (z - zc) / max(h, 0.01)
    yo = y / E["lungo"]
    zampa = smooth01(zc - h - 0.01, zc - h - 0.08, z) if -0.45 < yo < 0.55 else 0.0
    c = mescola(FONDO, OSSIDIANA, smooth01(-0.9, 0.5, rel))
    crepe = (0.45 + 0.55 * smooth01(-0.3, 0.6, rel)) * (1 - 0.55 * zampa)
    if yo < -0.50:
        crepe = max(crepe, 0.65)                   # la testa e' tutta crepata
    return c, (crepe, 0.0, 0.0)


if ECO:
    colore = colore_eco


def scrivi_colori(o):
    me = o.data
    col = me.color_attributes.new("colore", "FLOAT_COLOR", "POINT")
    zona = me.color_attributes.new("zona", "FLOAT_COLOR", "POINT")
    for v in me.vertices:
        c, zz = colore(v.co, v.normal)
        col.data[v.index].color = (*c, 1.0)
        zona.data[v.index].color = (*zz, 1.0)


scrivi_colori(corpo)

attivo(corpo)
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=0.004)
bpy.ops.object.mode_set(mode="OBJECT")

# ------------------------------------------------------------------ cottura del pelo
sc.render.engine = "CYCLES"
sc.cycles.device = "CPU"
sc.cycles.samples = 4
sc.render.bake.margin = 6


def nodo(nt, tipo, x, y, **val):
    n = nt.nodes.new(tipo)
    n.location = (x, y)
    for k, v in val.items():
        n.inputs[k].default_value = v
    return n


img_pelo = bpy.data.images.new(NOME + "_pelo", TEX, TEX, alpha=False)
img_norm = bpy.data.images.new(NOME + "_pelo_normal", TEX, TEX, alpha=False)
img_norm.colorspace_settings.name = "Non-Color"

mat_bake = bpy.data.materials.new("pelo_cottura")
if hasattr(mat_bake, "use_nodes"):
    mat_bake.use_nodes = True
nt = mat_bake.node_tree
for n in list(nt.nodes):
    nt.nodes.remove(n)
out = nodo(nt, "ShaderNodeOutputMaterial", 900, 0)
vc = nt.nodes.new("ShaderNodeVertexColor"); vc.layer_name = "colore"; vc.location = (-600, 200)
zn = nt.nodes.new("ShaderNodeVertexColor"); zn.layer_name = "zona"; zn.location = (-900, -200)
sep = nt.nodes.new("ShaderNodeSeparateColor"); sep.location = (-700, -200)
nt.links.new(zn.outputs["Color"], sep.inputs["Color"])
tc = nt.nodes.new("ShaderNodeTexCoord"); tc.location = (-1300, 0)
# peli lungo il corpo (y) sul tronco, in verticale (z) sulle zampe
# il cane ha il pelo corto: peli piu' fitti e corti, meno contrasto e meno rilievo
PELI = 0.24 if CANE else 0.44
map_c = nodo(nt, "ShaderNodeMapping", -1100, 150); map_c.inputs["Scale"].default_value = (320, 40, 280) if CANE else (260, 22, 220)
map_z = nodo(nt, "ShaderNodeMapping", -1100, -100); map_z.inputs["Scale"].default_value = (320, 320, 40) if CANE else (260, 260, 22)
nt.links.new(tc.outputs["Object"], map_c.inputs["Vector"]); nt.links.new(tc.outputs["Object"], map_z.inputs["Vector"])
mixv = nt.nodes.new("ShaderNodeMix"); mixv.data_type = "VECTOR"; mixv.location = (-850, 50)
nt.links.new(sep.outputs["Red"], mixv.inputs["Factor"])
nt.links.new(map_c.outputs["Vector"], mixv.inputs[4]); nt.links.new(map_z.outputs["Vector"], mixv.inputs[5])
rum = nodo(nt, "ShaderNodeTexNoise", -650, -50, Scale=1.0, Detail=4.0, Roughness=0.65)
nt.links.new(mixv.outputs[1], rum.inputs["Vector"])
# brizzolato: punte chiare sparse sul dorso
briz = nodo(nt, "ShaderNodeTexNoise", -650, -300, Scale=180.0, Detail=1.0)
nt.links.new(tc.outputs["Object"], briz.inputs["Vector"])
rampa = nt.nodes.new("ShaderNodeValToRGB"); rampa.location = (-450, -300)
rampa.color_ramp.elements[0].position = 0.66; rampa.color_ramp.elements[1].position = 0.78
# macchie larghe, cosi' il mantello non e' piatto
larghe = nodo(nt, "ShaderNodeTexNoise", -650, 350, Scale=9.0, Detail=2.0)
nt.links.new(tc.outputs["Object"], larghe.inputs["Vector"])
# colore = vertice * (0.78 + 0.44 * peli) * (0.9 + 0.2 * macchie) + brizzolato chiaro
f1 = nt.nodes.new("ShaderNodeMath"); f1.operation = "MULTIPLY_ADD"; f1.location = (-400, 0)
nt.links.new(rum.outputs["Fac"], f1.inputs[0]); f1.inputs[1].default_value = PELI; f1.inputs[2].default_value = 0.78 - PELI / 2
f2 = nt.nodes.new("ShaderNodeMath"); f2.operation = "MULTIPLY_ADD"; f2.location = (-400, 250)
nt.links.new(larghe.outputs["Fac"], f2.inputs[0]); f2.inputs[1].default_value = 0.2; f2.inputs[2].default_value = 0.8
f3 = nt.nodes.new("ShaderNodeMath"); f3.operation = "MULTIPLY"; f3.location = (-200, 100)
nt.links.new(f1.outputs[0], f3.inputs[0]); nt.links.new(f2.outputs[0], f3.inputs[1])
mul = nt.nodes.new("ShaderNodeMix"); mul.data_type = "RGBA"; mul.blend_type = "MULTIPLY"; mul.location = (0, 200)
mul.inputs["Factor"].default_value = 1.0
nt.links.new(vc.outputs["Color"], mul.inputs[6]); nt.links.new(f3.outputs[0], mul.inputs[7])
bz = nt.nodes.new("ShaderNodeMath"); bz.operation = "MULTIPLY"; bz.location = (-200, -300)
nt.links.new(rampa.outputs["Color"], bz.inputs[0]); nt.links.new(sep.outputs["Green"], bz.inputs[1])
nt.links.new(briz.outputs["Fac"], rampa.inputs["Fac"])
chiaro = nt.nodes.new("ShaderNodeMix"); chiaro.data_type = "RGBA"; chiaro.location = (250, 100)
nt.links.new(bz.outputs[0], chiaro.inputs["Factor"])
nt.links.new(mul.outputs[2], chiaro.inputs[6]); chiaro.inputs[7].default_value = (*lineare((0.62, 0.58, 0.52)), 1)
emis = nt.nodes.new("ShaderNodeEmission"); emis.location = (500, 100)
nt.links.new(chiaro.outputs[2], emis.inputs["Color"])
# rilievo dei peli per la normal map
bump = nodo(nt, "ShaderNodeBump", 250, -250, Strength=0.30 if CANE else 0.55, Distance=0.004)
nt.links.new(rum.outputs["Fac"], bump.inputs["Height"])
bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled"); bsdf.location = (500, -250)
nt.links.new(bump.outputs["Normal"], bsdf.inputs["Normal"])
tex_n = nt.nodes.new("ShaderNodeTexImage"); tex_n.location = (700, -500)
corpo.data.materials.append(mat_bake)

# L'Eco: invece del pelo, crepe. Due reti di Voronoi (bordi delle celle) sul
# corpo, una larga e una fine, spezzate da un rumore perche' non coprano tutto
# e pesate dalla zona (rosso). Tre cotture: colore (pietra con un po' di
# grana, crepe piu' scure), crepe (bianco dove brilla) e rilievo (crepe incise).
emis_crepe = None
if ECO:
    def rete(scala, largo, x, y):
        vo = nt.nodes.new("ShaderNodeTexVoronoi"); vo.location = (x, y)
        vo.feature = "DISTANCE_TO_EDGE"
        vo.inputs["Scale"].default_value = scala
        sp = nodo(nt, "ShaderNodeTexNoise", x - 400, y, Scale=3.0, Detail=3.0)
        nt.links.new(tc.outputs["Object"], sp.inputs["Vector"])
        dis = nt.nodes.new("ShaderNodeMix"); dis.data_type = "VECTOR"; dis.location = (x - 200, y)
        dis.inputs["Factor"].default_value = 0.16
        nt.links.new(tc.outputs["Object"], dis.inputs[4]); nt.links.new(sp.outputs["Color"], dis.inputs[5])
        nt.links.new(dis.outputs[1], vo.inputs["Vector"])
        mr = nt.nodes.new("ShaderNodeMapRange"); mr.location = (x + 200, y)
        mr.interpolation_type = "SMOOTHSTEP"
        mr.inputs["From Min"].default_value = 0.0; mr.inputs["From Max"].default_value = largo
        mr.inputs["To Min"].default_value = 1.0; mr.inputs["To Max"].default_value = 0.0
        nt.links.new(vo.outputs["Distance"], mr.inputs["Value"])
        return mr

    larga = rete(5.0, 0.022, -1200, -700)
    fine = rete(14.0, 0.014, -1200, -1000)
    # dove ci sono crepe: un rumore largo, alzato dalla zona
    dove = nodo(nt, "ShaderNodeTexNoise", -1200, -1300, Scale=2.2, Detail=2.0)
    nt.links.new(tc.outputs["Object"], dove.inputs["Vector"])
    mr = nt.nodes.new("ShaderNodeMapRange"); mr.location = (-900, -1300)
    mr.inputs["From Min"].default_value = 0.46; mr.inputs["From Max"].default_value = 0.60
    nt.links.new(dove.outputs["Fac"], mr.inputs["Value"])
    pz = nt.nodes.new("ShaderNodeMath"); pz.operation = "MULTIPLY"; pz.location = (-700, -1300)
    nt.links.new(mr.outputs["Result"], pz.inputs[0]); nt.links.new(sep.outputs["Red"], pz.inputs[1])
    ff = nt.nodes.new("ShaderNodeMath"); ff.operation = "MULTIPLY"; ff.location = (-700, -1000)
    nt.links.new(fine.outputs["Result"], ff.inputs[0]); ff.inputs[1].default_value = 0.5
    mx = nt.nodes.new("ShaderNodeMath"); mx.operation = "MAXIMUM"; mx.location = (-500, -850)
    nt.links.new(larga.outputs["Result"], mx.inputs[0]); nt.links.new(ff.outputs[0], mx.inputs[1])
    crepa = nt.nodes.new("ShaderNodeMath"); crepa.operation = "MULTIPLY"; crepa.location = (-300, -900)
    crepa.use_clamp = True
    nt.links.new(mx.outputs[0], crepa.inputs[0]); nt.links.new(pz.outputs[0], crepa.inputs[1])
    emis_crepe = nt.nodes.new("ShaderNodeEmission"); emis_crepe.location = (500, -900)
    nt.links.new(crepa.outputs[0], emis_crepe.inputs["Color"])
    # colore: pietra * grana fine * (1 - 0.6 crepa)
    grana = nodo(nt, "ShaderNodeTexNoise", -650, -1500, Scale=60.0, Detail=3.0)
    nt.links.new(tc.outputs["Object"], grana.inputs["Vector"])
    g1 = nt.nodes.new("ShaderNodeMath"); g1.operation = "MULTIPLY_ADD"; g1.location = (-400, -1500)
    nt.links.new(grana.outputs["Fac"], g1.inputs[0]); g1.inputs[1].default_value = 0.5; g1.inputs[2].default_value = 0.75
    g2 = nt.nodes.new("ShaderNodeMath"); g2.operation = "MULTIPLY_ADD"; g2.location = (-200, -1500)
    nt.links.new(crepa.outputs[0], g2.inputs[0]); g2.inputs[1].default_value = -0.6; g2.inputs[2].default_value = 1.0
    g3 = nt.nodes.new("ShaderNodeMath"); g3.operation = "MULTIPLY"; g3.location = (0, -1500)
    nt.links.new(g1.outputs[0], g3.inputs[0]); nt.links.new(g2.outputs[0], g3.inputs[1])
    mul_e = nt.nodes.new("ShaderNodeMix"); mul_e.data_type = "RGBA"; mul_e.blend_type = "MULTIPLY"; mul_e.location = (250, -1400)
    mul_e.inputs["Factor"].default_value = 1.0
    nt.links.new(vc.outputs["Color"], mul_e.inputs[6]); nt.links.new(g3.outputs[0], mul_e.inputs[7])
    emis_eco = nt.nodes.new("ShaderNodeEmission"); emis_eco.location = (500, -1400)
    nt.links.new(mul_e.outputs[2], emis_eco.inputs["Color"])
    # rilievo: crepe incise e un po' di grana sulla pietra
    alt = nt.nodes.new("ShaderNodeMath"); alt.operation = "MULTIPLY_ADD"; alt.location = (0, -1700)
    nt.links.new(crepa.outputs[0], alt.inputs[0]); alt.inputs[1].default_value = -1.0
    nt.links.new(g1.outputs[0], alt.inputs[2])
    bump_e = nodo(nt, "ShaderNodeBump", 250, -1700, Strength=0.7, Distance=0.006)
    nt.links.new(alt.outputs[0], bump_e.inputs["Height"])
    bsdf_e = nt.nodes.new("ShaderNodeBsdfPrincipled"); bsdf_e.location = (500, -1700)
    nt.links.new(bump_e.outputs["Normal"], bsdf_e.inputs["Normal"])
    # le cotture del lupo prendono queste al posto delle sue
    emis, bsdf = emis_eco, bsdf_e
    img_crepe = bpy.data.images.new(NOME + "_crepe", TEX, TEX, alpha=False)


def cuoci(tipo, img, sorgente=None):
    nt.links.new((sorgente or (emis if tipo == "EMIT" else bsdf)).outputs[0], out.inputs["Surface"])
    tex_n.image = img
    for n in nt.nodes:
        n.select = False
    tex_n.select = True
    nt.nodes.active = tex_n
    attivo(corpo)
    if tipo == "NORMAL":
        bpy.ops.object.bake(type="NORMAL", normal_space="TANGENT", margin=6)
    else:
        bpy.ops.object.bake(type="EMIT", margin=6)
    img.filepath_raw = os.path.join(uscita, img.name + ".png")
    img.file_format = "PNG"
    img.save()
    print("COTTA", tipo, img.filepath_raw)


cuoci("EMIT", img_pelo)
cuoci("NORMAL", img_norm)
if ECO:
    cuoci("EMIT", img_crepe, emis_crepe)

# materiale vero (lo stesso nome lo legge AnimaliBuilder)
mat_pelo = bpy.data.materials.new("pelo")
if hasattr(mat_pelo, "use_nodes"):
    mat_pelo.use_nodes = True
nt2 = mat_pelo.node_tree
b2 = nt2.nodes.get("Principled BSDF")
t2 = nt2.nodes.new("ShaderNodeTexImage"); t2.image = img_pelo
nt2.links.new(t2.outputs["Color"], b2.inputs["Base Color"])
t3 = nt2.nodes.new("ShaderNodeTexImage"); t3.image = img_norm
nm = nt2.nodes.new("ShaderNodeNormalMap")
nt2.links.new(t3.outputs["Color"], nm.inputs["Color"]); nt2.links.new(nm.outputs["Normal"], b2.inputs["Normal"])
b2.inputs["Roughness"].default_value = 0.9
VIOLA = lineare((0.655, 0.396, 1.0))     # #a765ff, il viola degli Echi
if ECO:
    # pietra lucida, le crepe che brillano (solo per i render: in Unity lo fa EchiBuilder)
    b2.inputs["Roughness"].default_value = 0.22
    t4 = nt2.nodes.new("ShaderNodeTexImage"); t4.image = img_crepe
    mv = nt2.nodes.new("ShaderNodeMix"); mv.data_type = "RGBA"; mv.blend_type = "MULTIPLY"
    mv.inputs["Factor"].default_value = 1.0
    nt2.links.new(t4.outputs["Color"], mv.inputs[6]); mv.inputs[7].default_value = (*VIOLA, 1)
    nt2.links.new(mv.outputs[2], b2.inputs["Emission Color"])
    b2.inputs["Emission Strength"].default_value = 6.0
corpo.data.materials.clear()
corpo.data.materials.append(mat_pelo)


def materiale(nome, colore, rough=0.6):
    mt = bpy.data.materials.new(nome)
    if hasattr(mt, "use_nodes"):
        mt.use_nodes = True
    bb = mt.node_tree.nodes.get("Principled BSDF")
    bb.inputs["Base Color"].default_value = (*colore, 1)
    bb.inputs["Roughness"].default_value = rough
    return mt


# ------------------------------------------------------------------ occhi, collare
bm = bmesh.new()
for s in (1, -1):
    r = bmesh.ops.create_uvsphere(bm, u_segments=10, v_segments=7, radius=0.0125)
    bmesh.ops.translate(bm, verts=r["verts"], vec=D((0.047 * s, -0.637, 0.897)))
me = bpy.data.meshes.new("occhi"); bm.to_mesh(me); bm.free()
occhi = bpy.data.objects.new("occhi_LOD0", me); sc.collection.objects.link(occhi)
for p in me.polygons:
    p.use_smooth = True
if ECO:
    # occhi dell'Eco: due braci viola
    mo = materiale("occhi", VIOLA, 0.3)
    mo.node_tree.nodes.get("Principled BSDF").inputs["Emission Color"].default_value = (*VIOLA, 1)
    mo.node_tree.nodes.get("Principled BSDF").inputs["Emission Strength"].default_value = 8.0
    me.materials.append(mo)
else:
    me.materials.append(materiale("occhi", lineare((0.36, 0.24, 0.10)), 0.15))

# Il collare segue la pelle del collo: raggi dal centro del collo, in un piano
# perpendicolare al collo, fino alla pelle; sopra, una fascia piatta di cuoio.
# (Una fascia copiata dalle facce del collo, come le armature, qui viene a
# punte: la pelle e' a triangoli dopo il Decimate.)
bvh = BVHTree.FromObject(corpo, bpy.context.evaluated_depsgraph_get())
cc = Vector((0, -0.43, 0.81))
asse = (P["Collo1"][1] - P["Collo1"][0]).normalized()
u = Vector((1, 0, 0)); v = asse.cross(u).normalized()
bm = bmesh.new()
anelli = []
mancati = 0
for d in (-0.022, 0.022):
    anello = []
    for k in range(40):
        a = 2 * math.pi * k / 40
        dirz = u * math.cos(a) + v * math.sin(a)
        hit = bvh.ray_cast(cc + asse * d + dirz * 0.4, -dirz)
        if hit[0] is None:
            mancati += 1
        p = hit[0] if hit[0] is not None else cc + asse * d + dirz * 0.1
        anello.append((bm.verts.new(p + dirz * 0.001), bm.verts.new(p + dirz * 0.008)))
    anelli.append(anello)
for k in range(40):
    k2 = (k + 1) % 40
    a0, a1 = anelli
    bm.faces.new((a0[k][1], a0[k2][1], a1[k2][1], a1[k][1]))      # fuori
    bm.faces.new((a1[k][0], a1[k2][0], a0[k2][0], a0[k][0]))      # dentro
    bm.faces.new((a0[k][0], a0[k2][0], a0[k2][1], a0[k][1]))      # bordo
    bm.faces.new((a1[k][1], a1[k2][1], a1[k2][0], a1[k][0]))      # bordo
bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
# la fibbia, sotto la gola, appoggiata sul cuoio
basso = bvh.ray_cast(cc - v * 0.4, v)[0] or (cc - v * 0.11)
f = bmesh.ops.create_cube(bm, size=1.0)
bmesh.ops.scale(bm, vec=Vector((0.03, 0.036, 0.012)), verts=f["verts"])
bmesh.ops.translate(bm, verts=f["verts"], vec=basso - v * 0.012)
me = bpy.data.meshes.new("collare"); bm.to_mesh(me); bm.free()
collare = bpy.data.objects.new("collare", me); sc.collection.objects.link(collare)
me.materials.append(materiale("collare", lineare((0.34, 0.21, 0.12)), 0.55))
print("COLLARE raggi mancati:", mancati)
if ECO:
    # nessuno addomestica un Eco
    bpy.data.objects.remove(collare, do_unlink=True)
    collare = None

# ------------------------------------------------------------------ ciuffi
# Il cane non li ha: pelo corto, e sul lupo sembravano macchie (nota di Tommaso).
ciuffi = None
if not CANE and not ECO:
    # Una texture di peli col ritaglio, disegnata qui pixel per pixel: ciuffi che
    # partono stretti dal basso e si aprono verso l'alto.
    CW, CH = 128, 256
    pix = [0.0] * (CW * CH * 4)
    for i in range(70):
        x0 = CW / 2 + random.uniform(-14, 14)
        x1 = x0 + random.uniform(-38, 38)
        curva = random.uniform(-18, 18)
        lung = random.uniform(0.55, 0.98) * CH
        tono = random.uniform(0.55, 1.15)
        for j in range(int(lung)):
            t = j / lung
            x = x0 + (x1 - x0) * t + curva * t * t
            larg = 2.2 * (1 - t) + 0.6
            a = 1.0 if t < 0.85 else (1 - t) / 0.15
            for dx in range(int(-larg) - 1, int(larg) + 2):
                px = int(x) + dx
                if 0 <= px < CW:
                    cov = max(0.0, 1 - abs(px - x) / (larg + 0.5))
                    k = (j * CW + px) * 4
                    pix[k] = max(pix[k], 0.37 * tono * (0.7 + 0.3 * t))
                    pix[k + 1] = max(pix[k + 1], 0.34 * tono * (0.7 + 0.3 * t))
                    pix[k + 2] = max(pix[k + 2], 0.30 * tono * (0.7 + 0.3 * t))
                    pix[k + 3] = max(pix[k + 3], cov * a)
    img_c = bpy.data.images.new("lupo_ciuffi", CW, CH, alpha=True)
    img_c.pixels = pix
    img_c.filepath_raw = os.path.join(uscita, "lupo_ciuffi.png")
    img_c.file_format = "PNG"
    img_c.save()

    # dove vanno: collare di pelo del collo, guance, dorso, coda
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new("UVMap")
    punti = []
    for vtx in corpo.data.vertices:
        x, y, z = vtx.co
        zc, w, h = profilo(y)
        rel = (z - zc) / h
        n = vtx.normal
        p = 0.0
        if -0.50 < y < -0.33 and rel > -0.7:
            p = 0.30                                  # criniera del collo
        elif -0.60 < y < -0.53 and abs(x) > 0.06 and -0.6 < rel < 0.2:
            p = 0.20                                  # guance
        elif -0.33 < y < 0.30 and rel > 0.75:
            p = 0.04                                  # dorso
        elif False:                                   # coda: basta il volume
            p = 0.18                                  # coda
        if abs(y + 0.43) < 0.035:
            p = 0.0                                   # dove sta il collare dei domestici
        if p and random.random() < p:
            punti.append((vtx.co.copy(), n.copy(), y))
    for co, n, y in punti:
        flusso = Vector((0, 1, -0.35)) if y < 0.5 else (Vector(CODA[-1]) - Vector(CODA[1])).normalized()
        flusso = (flusso - n * flusso.dot(n)).normalized()
        su = (flusso * 0.9 + n * 0.35).normalized()
        lato = su.cross(n).normalized()
        lung = random.uniform(0.05, 0.08) * (1.2 if y < -0.33 else 1.0)
        larg = lung * 0.45
        base = co - n * 0.008
        vs = [bm.verts.new(base - lato * larg), bm.verts.new(base + lato * larg),
              bm.verts.new(base + lato * larg + su * lung), bm.verts.new(base - lato * larg + su * lung)]
        f = bm.faces.new(vs)
        for loop, uv in zip(f.loops, ((0, 0), (1, 0), (1, 1), (0, 1))):
            loop[uvl].uv = uv
    me = bpy.data.meshes.new("ciuffi"); bm.to_mesh(me); bm.free()
    ciuffi = bpy.data.objects.new("ciuffi_LOD0", me); sc.collection.objects.link(ciuffi)
    mc = materiale("ciuffi", (1, 1, 1), 0.95)
    tc2 = mc.node_tree.nodes.new("ShaderNodeTexImage"); tc2.image = img_c
    bc = mc.node_tree.nodes.get("Principled BSDF")
    mc.node_tree.links.new(tc2.outputs["Color"], bc.inputs["Base Color"])
    mc.node_tree.links.new(tc2.outputs["Alpha"], bc.inputs["Alpha"])
    me.materials.append(mc)
    print("CIUFFI", len(punti))

# ------------------------------------------------------------------ corona
# L'Araldo: sette schegge di cristallo in cerchio sopra la testa, piegate in
# fuori, a faccette (niente lisciatura: devono sembrare taglienti). Rigide
# sull'osso della testa, viola e accese.
corona = None
if ECO and E["corona"]:
    bm = bmesh.new()
    zc, w, h = profilo(-0.57 * E["lungo"])
    centro = Vector((0, -0.565 * E["lungo"], zc + h + 0.035))
    for i in range(7):
        a = 2 * math.pi * i / 7 + 0.2
        lung = 0.11 + 0.05 * (i % 2) + 0.02 * random.random()
        r = 0.020 + 0.006 * random.random()
        su_ = bmesh.ops.create_cone(bm, cap_ends=True, segments=5, radius1=r, radius2=0.0, depth=lung * 0.72)
        bmesh.ops.translate(bm, verts=su_["verts"], vec=Vector((0, 0, lung * 0.36)))
        giu = bmesh.ops.create_cone(bm, cap_ends=True, segments=5, radius1=0.0, radius2=r, depth=lung * 0.28)
        bmesh.ops.translate(bm, verts=giu["verts"], vec=Vector((0, 0, -lung * 0.14)))
        vs = su_["verts"] + giu["verts"]
        dove = centro + Vector((math.cos(a) * 0.115, math.sin(a) * 0.095, 0.02 * (i % 2)))
        rot = Matrix.Rotation(a, 3, "Z") @ Matrix.Rotation(math.radians(24), 3, "Y")
        bmesh.ops.rotate(bm, verts=vs, cent=Vector(), matrix=rot)
        bmesh.ops.translate(bm, verts=vs, vec=dove)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new("corona"); bm.to_mesh(me); bm.free()
    corona = bpy.data.objects.new("corona_LOD0", me); sc.collection.objects.link(corona)
    mcr = materiale("corona", VIOLA, 0.1)
    mcr.node_tree.nodes.get("Principled BSDF").inputs["Emission Color"].default_value = (*VIOLA, 1)
    mcr.node_tree.nodes.get("Principled BSDF").inputs["Emission Strength"].default_value = 5.0
    me.materials.append(mcr)
    print("CORONA", triangoli(corona), "triangoli")

# ------------------------------------------------------------------ scala
# Il cane e' il lupo rimpicciolito: scheletro e pezzi, tutti con l'origine nel
# punto zero, scalati e applicati prima dei pesi (nessuno ha ancora un padre).
# Gli spostamenti del bacino nelle clip si scalano in chiave().
if SCALA != 1.0:
    for o in sc.objects:
        o.select_set(o in (arm, corpo, occhi, collare, corona))
        if o in (arm, corpo, occhi, collare, corona):
            o.scale = (SCALA, SCALA, SCALA)
    vl.objects.active = arm
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    print("SCALA", SCALA, "ossa", [round(v, 3) for v in arm.data.bones["Testa"].head_local])

# ------------------------------------------------------------------ pesi
attivo(arm)
corpo.select_set(True)
vl.objects.active = arm
bpy.ops.object.parent_set(type="ARMATURE_AUTO")
vuoti = [v.index for v in corpo.data.vertices if not v.groups or sum(g.weight for g in v.groups) < 1e-3]
print("PESI automatici, vertici senza osso:", len(vuoti))
if vuoti:
    # ripiego: l'osso piu' vicino (OSSA e' a grandezza di lupo)
    for i in vuoti:
        co = corpo.data.vertices[i].co / SCALA
        best = min(OSSA, key=lambda b: (co - (b[1] + b[2]) / 2).length)[0]
        corpo.vertex_groups[best].add([i], 1.0, "REPLACE")


def pesi_da_corpo(o, rigido=None):
    o.parent = arm
    if rigido:
        g = o.vertex_groups.new(name=rigido)
        g.add([v.index for v in o.data.vertices], 1.0, "REPLACE")
    else:
        mdt = o.modifiers.new("pesi", "DATA_TRANSFER")
        mdt.object = corpo
        mdt.use_vert_data = True
        mdt.data_types_verts = {"VGROUP_WEIGHTS"}
        mdt.vert_mapping = "POLYINTERP_NEAREST"
        attivo(o)
        bpy.ops.object.datalayout_transfer(modifier=mdt.name)
        applica(o, mdt)
    ma = o.modifiers.new("Armature", "ARMATURE")
    ma.object = arm


pesi_da_corpo(occhi, "Testa")
if collare:
    pesi_da_corpo(collare)
if corona:
    pesi_da_corpo(corona, "Testa")
if ciuffi:
    pesi_da_corpo(ciuffi)

# LOD1: copia del corpo coi pesi, alleggerita
lod1 = corpo.copy(); lod1.data = corpo.data.copy(); lod1.name = NOME + "_LOD1"
sc.collection.objects.link(lod1)
for mm in list(lod1.modifiers):
    if mm.type == "ARMATURE":
        lod1.modifiers.remove(mm)
m = lod1.modifiers.new("alleggerisci", "DECIMATE")
m.ratio = TRI_LOD1 / triangoli(lod1)
m.use_collapse_triangulate = True
applica(lod1, m)
ma = lod1.modifiers.new("Armature", "ARMATURE"); ma.object = arm
for o in (corpo, lod1):
    for a in list(o.data.color_attributes):
        o.data.color_attributes.remove(a)
print("LOD1", triangoli(lod1), "triangoli")

# ------------------------------------------------------------------ animazioni
# Le pose si scrivono come rotazioni negli assi dell'armatura (X = di lato:
# un angolo positivo manda indietro la punta di un osso che scende, e in alto
# la punta di un osso che va avanti), poi si portano nel sistema dell'osso.
X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
pb = arm.pose.bones
for b in pb:
    b.rotation_mode = "QUATERNION"


def locale(nome, q):
    R = pb[nome].bone.matrix_local.to_3x3()
    return (R.inverted() @ q.to_matrix() @ R).to_quaternion()


def chiave(posa, f):
    """posa: {osso: [(asse, gradi), ...]}, piu' '_sposta' (vettore) e '_ruota' per il bacino."""
    if ECO and E["collo"]:
        # la testa bassa (o alta, l'Araldo) dell'Eco in ogni posa
        posa = dict(posa)
        posa["Collo1"] = posa.get("Collo1", []) + [(X, E["collo"])]
        posa["Testa"] = posa.get("Testa", []) + [(X, -0.4 * E["collo"])]
    for b in pb:
        q = Quaternion()
        for asse, g in posa.get(b.name, []):
            q = Quaternion(asse, math.radians(g)) @ q
        b.rotation_quaternion = locale(b.name, q)
        b.keyframe_insert("rotation_quaternion", frame=f)
    b = pb["Bacino"]
    R = b.bone.matrix_local.to_3x3()
    b.location = R.inverted() @ (posa.get("_sposta", Vector()) * SCALA)
    b.keyframe_insert("location", frame=f)


def aggiungi(posa, osso, asse, g):
    posa.setdefault(osso, []).append((asse, g))


def zampa(posa, lato, davanti, fase, ampiezza, alza, appoggio):
    """Una zampa nel ciclo: in appoggio va indietro dritta, in volo torna avanti piegata."""
    p = fase % 1.0
    if p < appoggio:
        u = p / appoggio
        ang = -ampiezza + 2 * ampiezza * u
        su = 0.0
    else:
        u = (p - appoggio) / (1 - appoggio)
        ang = ampiezza - 2 * ampiezza * smooth01(0, 1, u)
        su = math.sin(math.pi * u)
    if davanti:
        aggiungi(posa, "Omero_" + lato, X, ang)
        aggiungi(posa, "Avambraccio_" + lato, X, 22 * su * alza)
        aggiungi(posa, "Metacarpo_" + lato, X, 60 * su * alza)
        aggiungi(posa, "Dita_" + lato, X, -15 * su * alza)
    else:
        aggiungi(posa, "Coscia_" + lato, X, ang)
        aggiungi(posa, "Stinco_" + lato, X, 28 * su * alza)
        aggiungi(posa, "Tarso_" + lato, X, -42 * su * alza)
        aggiungi(posa, "DitaP_" + lato, X, 20 * su * alza)


def coda(posa, alza, onda, t, giri=1):
    for i in range(4):
        aggiungi(posa, "Coda%d" % (i + 1), X, alza / (i + 1))
        aggiungi(posa, "Coda%d" % (i + 1), Z, onda * math.sin(2 * math.pi * (t * giri) - i * 0.7))


def nuova_clip(nome, frames, fn):
    act = bpy.data.actions.new(nome)
    act.use_fake_user = True
    arm.animation_data_create()
    arm.animation_data.action = act
    for f in range(frames + 1):
        chiave(fn(f / frames, f), f + 1)
    print("CLIP", nome, frames + 1, "fotogrammi")
    return act


def idle(t, f):
    posa = {}
    respiro = math.sin(2 * math.pi * t * 2)
    aggiungi(posa, "Petto", X, 1.2 * respiro)
    aggiungi(posa, "Collo1", Z, 7 * math.sin(2 * math.pi * t))
    aggiungi(posa, "Collo1", X, 3 * math.sin(2 * math.pi * t * 2 + 1))
    aggiungi(posa, "Testa", Z, 5 * math.sin(2 * math.pi * t + 0.8))
    aggiungi(posa, "Mascella", X, 4 + 3 * respiro)       # ansima un poco
    # un orecchio scatta a meta' clip
    scatto = math.exp(-((t - 0.62) * 22) ** 2)
    aggiungi(posa, "Orecchio_L", Y, -18 * scatto)
    aggiungi(posa, "Orecchio_R", Y, 4 * math.sin(2 * math.pi * t))
    coda(posa, 0, 16, t, 3) if CANE else coda(posa, -4, 6 if not ECO else 10, t)   # il cane scodinzola
    posa["_sposta"] = Vector((0, 0, -0.004 * (1 - respiro)))
    return posa


def passo(t, f):
    posa = {}
    # sequenza laterale: dietro sx, davanti sx, dietro dx, davanti dx
    for lato, d, ph in (("L", False, 0.0), ("L", True, 0.25), ("R", False, 0.5), ("R", True, 0.75)):
        zampa(posa, lato, d, t + ph, 17 if d else 15, 0.8, 0.62)
    aggiungi(posa, "Schiena2", Z, 3 * math.sin(2 * math.pi * t))
    aggiungi(posa, "Collo1", X, 4 + 2 * math.sin(4 * math.pi * t))
    aggiungi(posa, "Testa", X, -4)
    coda(posa, -6, 5, t)
    posa["_sposta"] = Vector((0, 0, -0.012 + 0.010 * math.cos(4 * math.pi * t)))
    return posa


def corsa(t, f):
    posa = {}
    # galoppo traverso: le due dietro quasi insieme, poi le due davanti
    for lato, d, ph in (("L", False, 0.0), ("R", False, 0.09), ("L", True, 0.46), ("R", True, 0.55)):
        zampa(posa, lato, d, t + ph, 38 if d else 34, 1.25, 0.36)
    piega = math.sin(2 * math.pi * (t - 0.12))
    aggiungi(posa, "Schiena1", X, -7 * piega)
    aggiungi(posa, "Schiena3", X, -6 * piega)
    aggiungi(posa, "Petto", X, 5 * piega)
    aggiungi(posa, "Collo1", X, 12 - 6 * piega)            # testa bassa e avanti
    aggiungi(posa, "Testa", X, -10)
    aggiungi(posa, "Mascella", X, 9)
    for l in "LR":
        aggiungi(posa, "Orecchio_" + l, X, -28)
    coda(posa, 32, 4, t)
    posa["_sposta"] = Vector((0, 0.01 * piega, 0.045 * math.sin(2 * math.pi * (t + 0.18)) - 0.02))
    return posa


def attacco(t, f):
    posa = {}
    carica = smooth01(0.0, 0.25, t) * (1 - smooth01(0.30, 0.42, t))
    scatto = smooth01(0.28, 0.45, t) * (1 - smooth01(0.60, 0.95, t))
    morso = smooth01(0.30, 0.42, t) * (1 - smooth01(0.48, 0.55, t))
    for l in "LR":
        aggiungi(posa, "Omero_" + l, X, 12 * carica - 34 * scatto)
        aggiungi(posa, "Avambraccio_" + l, X, -8 * carica + 10 * scatto)
        aggiungi(posa, "Metacarpo_" + l, X, 18 * scatto)
        aggiungi(posa, "Coscia_" + l, X, -16 * carica + 26 * scatto)
        aggiungi(posa, "Stinco_" + l, X, 18 * carica - 10 * scatto)
        aggiungi(posa, "Tarso_" + l, X, -22 * carica + 10 * scatto)
        aggiungi(posa, "Orecchio_" + l, X, -30 * (carica + scatto))
    aggiungi(posa, "Schiena2", X, 6 * carica - 4 * scatto)
    aggiungi(posa, "Collo1", X, 18 * carica - 14 * scatto)
    aggiungi(posa, "Testa", X, 6 * carica + 12 * scatto)
    aggiungi(posa, "Mascella", X, 8 * carica + 38 * morso)
    coda(posa, 10 * carica + 20 * scatto, 0, t)
    posa["_sposta"] = Vector((0, 0.07 * carica - 0.22 * scatto, -0.08 * carica + 0.05 * scatto))
    return posa


def morte(t, f):
    posa = {}
    cede = smooth01(0.0, 0.30, t)
    giu = smooth01(0.20, 0.75, t)
    molla = smooth01(0.70, 1.0, t)
    for l, s in (("L", 1), ("R", -1)):
        aggiungi(posa, "Omero_" + l, X, 22 * cede - 30 * giu)
        aggiungi(posa, "Avambraccio_" + l, X, 30 * cede - 20 * giu)
        aggiungi(posa, "Metacarpo_" + l, X, 25 * cede - 10 * molla)
        aggiungi(posa, "Coscia_" + l, X, -18 * cede + 35 * giu)
        aggiungi(posa, "Stinco_" + l, X, 25 * cede - 15 * giu)
        aggiungi(posa, "Tarso_" + l, X, -30 * cede + 20 * giu)
        aggiungi(posa, "Orecchio_" + l, X, -20 * giu)
    aggiungi(posa, "Collo1", X, 25 * cede - 10 * giu)
    aggiungi(posa, "Collo1", Y, -15 * giu)
    aggiungi(posa, "Testa", X, 10 * cede)
    aggiungi(posa, "Testa", Y, -20 * giu)
    aggiungi(posa, "Mascella", X, 12 * molla)
    coda(posa, -10 * cede, 0, t)
    aggiungi(posa, "Coda1", Z, 25 * giu)
    # il corpo si corica sul fianco: rotazione intorno al suo asse (Y) e giu' a terra
    aggiungi(posa, "Bacino", Y, 86 * giu)
    # Un Eco scende finche' il fianco tocca terra: di piu' il Vagante, che ha le
    # zampe lunghe, di meno il Divoratore, che e' largo.
    cade = 0.72 + ALZA - max(0.20, 0.148 * E["tw"] + 0.03) if ECO else 0.52
    posa["_sposta"] = Vector((0.10 * giu, 0, -0.10 * cede - cade * giu))
    return posa


nuova_clip("Idle", 60, idle)
nuova_clip("Walk", 32, passo)
nuova_clip("Run", 16, corsa)
nuova_clip("Attack", 30, attacco)
nuova_clip("Death", 36, morte)

# ------------------------------------------------------------------ esportazione
arm.animation_data.action = bpy.data.actions["Idle"]
for b in pb:
    b.rotation_quaternion = Quaternion(); b.location = Vector()
fbx = os.path.join(uscita, NOME + ".fbx")
for o in sc.objects:
    o.select_set(o in (arm, corpo, lod1, occhi, collare, ciuffi, corona))
vl.objects.active = arm
arm.animation_data.action = None
bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, embed_textures=False, path_mode="STRIP",
                         bake_anim=True, bake_anim_use_all_actions=True, bake_anim_use_nla_strips=False,
                         bake_anim_simplify_factor=0.0, add_leaf_bones=False,
                         primary_bone_axis="Y", secondary_bone_axis="X", axis_forward="-Z", axis_up="Y",
                         object_types={"MESH", "ARMATURE"}, mesh_smooth_type="FACE",
                         apply_scale_options="FBX_SCALE_UNITS", global_scale=1.0, use_armature_deform_only=True)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(uscita, NOME + ".blend"))
print("FATTO", fbx, {o.name: triangoli(o) for o in (corpo, lod1, occhi, collare, ciuffi, corona) if o})

# ------------------------------------------------------------------ render di controllo
if foto:
    os.makedirs(foto, exist_ok=True)
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.resolution_x, sc.render.resolution_y = 900, 600
    for mt in bpy.data.materials:
        mt.use_backface_culling = mt.name != "ciuffi"
        if mt.name == "ciuffi":
            try:
                mt.blend_method = "CLIP"
            except Exception:
                pass
    lod1.hide_render = True
    w = bpy.data.worlds.new("cielo"); sc.world = w
    if hasattr(w, "use_nodes"):
        w.use_nodes = True
    w.node_tree.nodes["Background"].inputs[0].default_value = (0.62, 0.70, 0.80, 1)
    w.node_tree.nodes["Background"].inputs[1].default_value = 0.8
    sole = bpy.data.objects.new("sole", bpy.data.lights.new("sole", "SUN")); sole.data.energy = 3.5
    sole.rotation_euler = (math.radians(50), 0, math.radians(35)); sc.collection.objects.link(sole)
    bpy.ops.mesh.primitive_plane_add(size=6 * max(1.0, SCALA))
    terra = bpy.context.object
    terra.data.materials.append(materiale("terra", (0.30, 0.33, 0.22), 0.9))
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam)
    cam.data.lens = 50
    sc.camera = cam

    def scatta(nome, clip, frame, posto, guarda=Vector((0, -0.1, 0.55))):
        arm.animation_data.action = bpy.data.actions[clip]
        try:
            arm.animation_data.action_slot = bpy.data.actions[clip].slots[0]
        except Exception:
            pass
        sc.frame_set(frame)
        # gli Echi grandi si fotografano da piu' lontano, nelle stesse inquadrature
        k = SCALA * (1 + 0.5 * (E["zampe"] - 1)) if ECO else 1.0
        cam.location = posto * k
        guarda = guarda * k
        cam.rotation_euler = (guarda - cam.location).to_track_quat("-Z", "Y").to_euler()
        sc.render.filepath = os.path.join(foto, "%s-blender-%s.png" % (FOTO, nome))
        bpy.ops.render.render(write_still=True)
        print("FOTO", sc.render.filepath)

    scatta("tre-quarti", "Idle", 1, Vector((-2.0, -2.4, 1.2)))
    scatta("fianco", "Idle", 1, Vector((-3.2, -0.1, 0.75)))
    scatta("muso", "Idle", 1, Vector((-0.7, -1.9, 1.0)), Vector((0, -0.6, 0.8)))
    scatta("corsa", "Run", 6, Vector((-3.2, -0.3, 0.8)))
    scatta("attacco", "Attack", 13, Vector((-3.0, -1.0, 0.9)))
    scatta("passo", "Walk", 9, Vector((-3.2, -0.1, 0.75)))
    scatta("morte", "Death", 37, Vector((-2.4, -2.0, 1.6)), Vector((0, 0, 0.15)))
