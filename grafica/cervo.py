# Il cervo (backlog G17b3, strada A di G17): fatto qui in Blender da script
# come il lupo (lupo.py) e i suini (suini.py), senza scaricare niente.
# Sostituisce il modello a blocchi del client (Art/Animals/deer.fbx) per Deer.
#
# Come nasce (lo stesso metodo del lupo e dei suini, misure da cervo):
#   scheletro  la stessa catena del lupo e dei suini (33 ossa con gli stessi
#              nomi), con le misure di un cervo nobile scritte qui: G17
#              proponeva il cavallo di Rigify accorciato, ma il cavallo ha un
#              altro numero di ossa e i suini hanno mostrato che i metarig
#              servono solo come traccia. Zampe lunghe e sottili, garretto
#              alto, collo lungo che sale, testa lunga e stretta;
#   corpo      tubi a sezioni (botte del tronco, collo, testa, mascella,
#              zampe, orecchie larghe, coda corta) fusi col Remesh, lisciati e
#              portati col Decimate a circa 7.500 triangoli (LOD0) e 2.500
#              (LOD1);
#   pelo       un colore per zona sui vertici (dorso bruno-rossiccio, collo
#              piu' scuro, ventre chiaro, lo specchio chiaro sulla groppa,
#              muso scuro) piu' il rumore del pelo corto, cotti con Cycles in
#              una texture 1K con la sua normal map 1K. Niente ciuffi a carte;
#   corna      due palchi ramificati (asta, pugnale, ago, mediano e la corona
#              in cima), un oggetto rigido attaccato alla testa in due livelli
#              (corna_LOD0 e corna_LOD1: da lontano il cervo si riconosce
#              dalle corna), con una texture piccola fatta qui (bruno con le
#              scanalature, punte d'avorio);
#   clip       Idle (in allerta: orecchie che girano, testa che si volta, la
#              coda che batte), Walk, Run (galoppo a balzi: il cervo fugge a
#              4,5 m/s sul server), Attack (abbassa le corna e le spinge
#              avanti e in alto; oggi il server non lo fa attaccare, la clip
#              c'e' come per gli altri animali), Death (cede e si corica su
#              un fianco), con i nomi che legge AnimalAnimationSetup.
#
# Assi come il lupo: muso verso -Y, zampe a terra a z = 0, esportato con -Z
# avanti e Y in alto (in Unity il muso guarda +Z).
#
# Uso: blender -b --python cervo.py -- <cartella di uscita> [cartella delle foto]
# es.  ... -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Animali C:\precursori\tools\logs\screenshot
# Esce cervo.fbx con cervo_pelo.png, cervo_pelo_normal.png, cervo_corna.png e
# cervo.blend; con la cartella delle foto anche i render di controllo
# g17b3-blender-*.png.
import bpy, bmesh, sys, os, math, random, addon_utils
from mathutils import Vector, Quaternion
from mathutils.bvhtree import BVHTree

args = [a for a in sys.argv[sys.argv.index("--") + 1:] if not a.startswith("--")]
uscita = os.path.abspath(args[0])
foto = os.path.abspath(args[1]) if len(args) > 1 else None
os.makedirs(uscita, exist_ok=True)
random.seed(1703)

NOME = "cervo"
FOTO = "g17b3-blender"
SCALA = 0.95

FPS = 30
VOXEL = 0.0075
TRI_LOD0 = 7500
TRI_LOD1 = 2500
TEX = 1024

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
# Il metarig del cavallo di Rigify letto solo per controllo (la proposta di
# G17): le misure del cervo sono scritte qui sotto.
addon_utils.enable("rigify", default_set=True)
try:
    bpy.ops.object.armature_horse_metarig_add()
    meta = bpy.context.object
    print("METARIG cavallo:", len(meta.data.bones), "ossa")
    bpy.data.objects.remove(meta, do_unlink=True)
except Exception as e:
    print("METARIG cavallo non disponibile:", e)

OSSA = []   # (nome, testa, coda, padre)


def osso(nome, testa, coda, padre):
    OSSA.append((nome, Vector(testa), Vector(coda), padre))


osso("Bacino", (0, 0.56, 1.08), (0, 0.38, 1.10), None)
osso("Schiena1", (0, 0.38, 1.10), (0, 0.20, 1.11), "Bacino")
osso("Schiena2", (0, 0.20, 1.11), (0, 0.02, 1.12), "Schiena1")
osso("Schiena3", (0, 0.02, 1.12), (0, -0.16, 1.14), "Schiena2")
osso("Petto", (0, -0.16, 1.14), (0, -0.36, 1.17), "Schiena3")
osso("Collo1", (0, -0.36, 1.17), (0, -0.50, 1.36), "Petto")
osso("Collo2", (0, -0.50, 1.36), (0, -0.62, 1.55), "Collo1")
osso("Testa", (0, -0.62, 1.55), (0, -0.99, 1.39), "Collo2")
osso("Mascella", (0, -0.68, 1.47), (0, -0.96, 1.355), "Testa")
CODA = [Vector(v) for v in ((0, 0.64, 1.04), (0, 0.685, 1.00), (0, 0.71, 0.955), (0, 0.725, 0.91), (0, 0.73, 0.87))]
for i in range(4):
    osso("Coda%d" % (i + 1), CODA[i], CODA[i + 1], "Bacino" if i == 0 else "Coda%d" % i)

ORECCHIO = ((0.055, -0.635, 1.625), (0.175, -0.600, 1.715))
for s, l in ((1, "L"), (-1, "R")):
    S = Vector((s, 1, 1))
    osso("Orecchio_" + l, Vector(ORECCHIO[0]) * S, Vector(ORECCHIO[1]) * S, "Testa")
    q = lambda x, y, z: Vector((x * s, y, z))
    osso("Scapola_" + l, q(0.07, -0.22, 1.12), q(0.115, -0.36, 0.86), "Petto")
    osso("Omero_" + l, q(0.115, -0.36, 0.86), q(0.115, -0.29, 0.66), "Scapola_" + l)
    osso("Avambraccio_" + l, q(0.115, -0.29, 0.66), q(0.105, -0.31, 0.38), "Omero_" + l)
    osso("Metacarpo_" + l, q(0.105, -0.31, 0.38), q(0.10, -0.32, 0.10), "Avambraccio_" + l)
    osso("Dita_" + l, q(0.10, -0.32, 0.10), q(0.10, -0.365, 0.0), "Metacarpo_" + l)
    osso("Coscia_" + l, q(0.10, 0.50, 1.00), q(0.12, 0.36, 0.66), "Bacino")
    osso("Stinco_" + l, q(0.12, 0.36, 0.66), q(0.115, 0.55, 0.43), "Coscia_" + l)
    osso("Tarso_" + l, q(0.115, 0.55, 0.43), q(0.10, 0.52, 0.10), "Stinco_" + l)
    osso("DitaP_" + l, q(0.10, 0.52, 0.10), q(0.10, 0.475, 0.0), "Tarso_" + l)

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
ANELLO = 20


def tubo(bm, sezioni, chiudi=True, esp=2.2, su=Vector((0, 0, 1)), anello=ANELLO):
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
        an = []
        for k in range(anello):
            ang = 2 * math.pi * k / anello
            ca, sa = math.cos(ang), math.sin(ang)
            x = math.copysign(abs(ca) ** (2 / esp), ca)
            y = math.copysign(abs(sa) ** (2 / esp), sa)
            an.append(bm.verts.new(c + lato * (x * w) + alto * (y * h)))
        anelli.append(an)
    for i in range(len(anelli) - 1):
        for k in range(anello):
            k2 = (k + 1) % anello
            bm.faces.new((anelli[i][k], anelli[i][k2], anelli[i + 1][k2], anelli[i + 1][k]))
    if chiudi:
        for an, rov in ((anelli[0], True), (anelli[-1], False)):
            cen = bm.verts.new(sum((v.co for v in an), Vector()) / len(an))
            for k in range(anello):
                f = (an[k], an[(k + 1) % anello], cen)
                bm.faces.new(tuple(reversed(f)) if rov else f)


# La botte del tronco dalla groppa al petto: y, quota del centro, mezza
# larghezza, mezza altezza. Petto profondo e stretto, groppa un po' piu'
# bassa del garrese, ventre raccolto verso le cosce.
TRONCO = [
    (0.70, 0.990, 0.050, 0.060), (0.665, 0.985, 0.115, 0.165), (0.58, 0.975, 0.150, 0.215),
    (0.44, 0.960, 0.165, 0.225), (0.25, 0.935, 0.170, 0.235), (0.05, 0.925, 0.178, 0.258),
    (-0.15, 0.935, 0.178, 0.275), (-0.30, 0.950, 0.168, 0.280), (-0.40, 0.965, 0.150, 0.255),
    (-0.47, 0.990, 0.115, 0.200), (-0.51, 1.020, 0.060, 0.110),
]


def profilo(y):
    if y >= TRONCO[0][0]:
        return TRONCO[0][1:]
    for a, b in zip(TRONCO, TRONCO[1:]):
        if b[0] <= y <= a[0]:
            t = (a[0] - y) / (a[0] - b[0])
            return tuple(a[i] + (b[i] - a[i]) * t for i in (1, 2, 3))
    return TRONCO[-1][1:]


def sezioni_lungo(punti, raggi, passi=3):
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


# collo: parte dentro il petto e sale verso la nuca; la testa: dal cranio al
# naso, lunga e stretta, che scende un poco
COLLO = [Vector(v) for v in ((0, -0.26, 1.00), (0, -0.40, 1.10), (0, -0.50, 1.26), (0, -0.575, 1.42), (0, -0.62, 1.53))]
COLLO_R = [(0.125, 0.215), (0.112, 0.175), (0.090, 0.135), (0.075, 0.105), (0.065, 0.090)]
TESTA = [(-0.585, 1.575, 0.055, 0.060), (-0.62, 1.590, 0.072, 0.078), (-0.68, 1.580, 0.075, 0.080),
         (-0.75, 1.548, 0.066, 0.070), (-0.82, 1.505, 0.052, 0.058), (-0.89, 1.458, 0.042, 0.049),
         (-0.95, 1.418, 0.036, 0.042), (-0.99, 1.396, 0.033, 0.036), (-1.010, 1.388, 0.029, 0.030),
         (-1.018, 1.386, 0.020, 0.020)]
Y_NASO, Z_NASO = TESTA[-2][0], TESTA[-2][1]


def profilo_testa(y):
    for a, b in zip(TESTA, TESTA[1:]):
        if b[0] <= y <= a[0]:
            t = (a[0] - y) / (a[0] - b[0])
            return tuple(a[i] + (b[i] - a[i]) * t for i in (1, 2, 3))
    return TESTA[0][1:] if y > TESTA[0][0] else TESTA[-1][1:]


bm = bmesh.new()
tubo(bm, [((0, y, z), w, h) for y, z, w, h in TRONCO], esp=2.4)
tubo(bm, sezioni_lungo(COLLO, COLLO_R, 3), esp=2.3)
tubo(bm, [((0, y, z), w, h) for y, z, w, h in TESTA], esp=2.3)
# mascella sotto il muso
tubo(bm, [((0, -0.66, 1.49), 0.060, 0.050), ((0, -0.76, 1.455), 0.050, 0.034),
          ((0, -0.87, 1.405), 0.036, 0.022), ((0, -0.955, 1.365), 0.026, 0.014)])
for s in (1, -1):
    S = Vector((s, 1, 1))
    # zampa davanti: spalla larga, avambraccio muscoloso, stinco sottile
    pts = [Vector((0.075 * s, -0.33, 0.96)), P["Omero_L"][0] * S, P["Avambraccio_L"][0] * S,
           P["Metacarpo_L"][0] * S, P["Dita_L"][0] * S + Vector((0, 0, 0.012)),
           P["Dita_L"][1] * S + Vector((0, 0.010, 0.020))]
    tubo(bm, sezioni_lungo(pts, [(0.076, 0.105), (0.056, 0.072), (0.040, 0.050),
                                 (0.024, 0.029), (0.026, 0.032), (0.022, 0.020)], 3),
         su=Vector((0, -1, 0)))
    # zampa dietro: coscia piena, garretto alto, stinco lungo e sottile
    pts = [Vector((0.085 * s, 0.50, 1.00)), P["Coscia_L"][0] * S + Vector((0, 0.01, -0.06)),
           P["Stinco_L"][0] * S, P["Tarso_L"][0] * S, P["DitaP_L"][0] * S + Vector((0, 0, 0.012)),
           P["DitaP_L"][1] * S + Vector((0, -0.010, 0.020))]
    tubo(bm, sezioni_lungo(pts, [(0.100, 0.150), (0.098, 0.145), (0.050, 0.075),
                                 (0.026, 0.034), (0.026, 0.032), (0.022, 0.020)], 3),
         su=Vector((0, -1, 0)))
    # orecchie: larghe a foglia, aperte di lato e in alto, fuori dal cranio
    b, c = P["Orecchio_L"][0] * S, P["Orecchio_L"][1] * S
    tubo(bm, [(b - (c - b) * 0.15, 0.024, 0.014), (b.lerp(c, 0.12), 0.036, 0.012), (b.lerp(c, 0.45), 0.050, 0.010),
              (b.lerp(c, 0.78), 0.036, 0.008), (b.lerp(c, 0.96), 0.012, 0.005), (c, 0.003, 0.003)],
         su=Vector((0, -1, 0.25)).normalized())
# coda corta, piatta, che scende sullo specchio
tubo(bm, sezioni_lungo([Vector((0, 0.60, 1.05))] + CODA[1:],
                       [(0.030, 0.022), (0.034, 0.020), (0.030, 0.018), (0.022, 0.015), (0.008, 0.008)], 3))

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
m.factor, m.iterations = 0.6, 6
applica(corpo, m)
m = corpo.modifiers.new("alleggerisci", "DECIMATE")
m.ratio = TRI_LOD0 / max(1, triangoli(corpo))
m.use_collapse_triangulate = True
applica(corpo, m)
for p in corpo.data.polygons:
    p.use_smooth = True
print("LOD0", triangoli(corpo), "triangoli")


# ------------------------------------------------------------------ colori per zona
def lineare(c):
    return tuple(v ** 2.2 for v in c)


# un cervo nobile col mantello d'estate, pensato come nelle foto (sRGB)
T = {k: lineare(v) for k, v in {
    "dorso":    (0.40, 0.25, 0.15),
    "fianco":   (0.52, 0.34, 0.20),
    "ventre":   (0.66, 0.56, 0.44),
    "collo":    (0.30, 0.22, 0.16),
    "gola":     (0.36, 0.28, 0.21),
    "zampe":    (0.36, 0.27, 0.19),
    "stinchi":  (0.27, 0.21, 0.16),
    "specchio": (0.80, 0.71, 0.56),
    "testa":    (0.44, 0.33, 0.23),
    "muso":     (0.24, 0.19, 0.15),
    "chiaro":   (0.72, 0.64, 0.54),
    "zoccoli":  (0.07, 0.06, 0.05),
    "orecchie": (0.38, 0.29, 0.21),
}.items()}
NERO = lineare((0.05, 0.04, 0.04))


def colore(co, n):
    x, y, z = co
    ax = abs(x)
    zampa = 0.0
    # testa e collo prima: stanno sopra il tronco
    if y < -0.56 and z > 1.30:
        zc, w, h = profilo_testa(y)
        rel = (z - zc) / max(h, 0.01)
        # sotto la testa la gola, appena piu' chiara; chiari solo il mento e il labbro
        c = mescola(T["gola"], T["testa"], smooth01(-0.70, -0.20, rel))
        c = mescola(c, T["muso"], smooth01(-0.84, -0.94, y))
        mento = smooth01(-0.45, -0.75, rel) * smooth01(-0.84, -0.92, y)
        c = mescola(c, T["chiaro"], 0.75 * mento)
        # il naso nudo e scuro, le narici
        c = mescola(c, NERO, 0.85 * smooth01(Y_NASO + 0.030, Y_NASO + 0.005, y) * smooth01(-0.6, 0.1, rel))
        # il chiaro intorno all'occhio e sul labbro
        occ = smooth01(0.040, 0.010, math.hypot(y - Y_OCCHIO, z - Z_OCCHIO)) * smooth01(0.03, 0.05, ax)
        c = mescola(c, T["chiaro"], 0.45 * occ)
        labbro = smooth01(0.012, 0.0, abs(rel + 0.55)) * smooth01(-0.88, -0.95, y)
        c = mescola(c, T["chiaro"], 0.5 * labbro)
        # le orecchie: dentro chiare, bordo scuro
        if z > zc + h * 0.85 and ax > 0.05 and y > -0.70:
            c = mescola(T["orecchie"], T["chiaro"], 0.35 if n.x * x < 0 or n.z > 0.6 else 0.0)
            punta = smooth01(0.13, 0.17, ax)
            c = mescola(c, T["muso"], 0.6 * punta)
        return c, (0.0, 0.0, 0.0)
    if y < -0.40:
        zt_, wt_, ht_ = profilo(max(y, -0.51))
        if y < -0.51 or z > zt_ + 0.3 * ht_:
            # collo: scuro, la gola davanti un po' piu' chiara
            gola = smooth01(-0.2, -0.6, n.y) * smooth01(0.7, 0.4, abs(n.x))
            return mescola(T["collo"], T["gola"], 0.7 * gola), (0.0, 0.0, 0.0)
    zc, w, h = profilo(y)
    rel = (z - zc) / max(h, 0.01)
    if -0.46 < y < 0.66:
        zampa = smooth01(zc - h - 0.01, zc - h - 0.10, z)
    c = mescola(T["ventre"], T["fianco"], smooth01(-0.92, -0.55, rel))
    c = mescola(c, T["dorso"], smooth01(0.20, 0.85, rel))
    # la riga scura lungo la schiena
    c = mescola(c, T["collo"], 0.45 * smooth01(0.035, 0.0, ax) * smooth01(0.6, 0.95, rel))
    # spalla e petto davanti piu' scuri, verso il collo
    c = mescola(c, T["collo"], 0.55 * smooth01(-0.25, -0.45, y) * smooth01(-0.4, 0.4, rel))
    # lo specchio chiaro sulla groppa, intorno alla coda, con l'orlo scuro
    sp = smooth01(0.52, 0.64, y) * smooth01(1.13, 1.07, z) * smooth01(0.13, 0.07, ax)
    orlo = smooth01(0.48, 0.56, y) * (1 - smooth01(0.58, 0.64, y)) * smooth01(0.16, 0.10, ax) * smooth01(0.80, 0.95, z)
    c = mescola(c, T["muso"], 0.35 * orlo * (1 - sp))
    c = mescola(c, T["specchio"], sp)
    if y > 0.66:
        c = mescola(T["specchio"], T["dorso"], smooth01(-0.3, 0.6, n.y * -1.0 + n.z))   # la coda: sopra scura
    zc_z = smooth01(0.62, 0.30, z)
    c = mescola(c, T["zampe"], zampa)
    c = mescola(c, T["stinchi"], zampa * zc_z)
    # interno coscia chiaro
    c = mescola(c, T["ventre"], 0.4 * zampa * smooth01(0.30, 0.70, z) * (1.0 if n.x * x < -0.3 else 0.0))
    zoccolo = smooth01(0.060, 0.045, z)
    c = mescola(c, T["zoccoli"], zoccolo)
    return c, (zampa, 0.0, 0.0)


# l'occhio: posto qui perche' serve gia' ai colori
Y_OCCHIO = -0.735
zt, wt, ht = profilo_testa(Y_OCCHIO)
Z_OCCHIO = zt + ht * 0.30

me = corpo.data
col = me.color_attributes.new("colore", "FLOAT_COLOR", "POINT")
zona = me.color_attributes.new("zona", "FLOAT_COLOR", "POINT")
for v in me.vertices:
    c, zz = colore(v.co, v.normal)
    col.data[v.index].color = (*c, 1.0)
    zona.data[v.index].color = (*zz, 1.0)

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
# pelo corto e fitto: righe sottili lungo il corpo (y), verticali sulle zampe
PELI = 0.30
map_c = nodo(nt, "ShaderNodeMapping", -1100, 150); map_c.inputs["Scale"].default_value = (300, 40, 260)
map_z = nodo(nt, "ShaderNodeMapping", -1100, -100); map_z.inputs["Scale"].default_value = (300, 300, 40)
nt.links.new(tc.outputs["Object"], map_c.inputs["Vector"]); nt.links.new(tc.outputs["Object"], map_z.inputs["Vector"])
mixv = nt.nodes.new("ShaderNodeMix"); mixv.data_type = "VECTOR"; mixv.location = (-850, 50)
nt.links.new(sep.outputs["Red"], mixv.inputs["Factor"])
nt.links.new(map_c.outputs["Vector"], mixv.inputs[4]); nt.links.new(map_z.outputs["Vector"], mixv.inputs[5])
rum = nodo(nt, "ShaderNodeTexNoise", -650, -50, Scale=1.0, Detail=4.0, Roughness=0.6)
nt.links.new(mixv.outputs[1], rum.inputs["Vector"])
larghe = nodo(nt, "ShaderNodeTexNoise", -650, 350, Scale=7.0, Detail=2.0)
nt.links.new(tc.outputs["Object"], larghe.inputs["Vector"])
MACCHIE = 0.14
f1 = nt.nodes.new("ShaderNodeMath"); f1.operation = "MULTIPLY_ADD"; f1.location = (-400, 0)
nt.links.new(rum.outputs["Fac"], f1.inputs[0]); f1.inputs[1].default_value = PELI; f1.inputs[2].default_value = 0.85 - PELI / 2
f2 = nt.nodes.new("ShaderNodeMath"); f2.operation = "MULTIPLY_ADD"; f2.location = (-400, 250)
nt.links.new(larghe.outputs["Fac"], f2.inputs[0]); f2.inputs[1].default_value = MACCHIE; f2.inputs[2].default_value = 1 - MACCHIE / 2
f3 = nt.nodes.new("ShaderNodeMath"); f3.operation = "MULTIPLY"; f3.location = (-200, 100)
nt.links.new(f1.outputs[0], f3.inputs[0]); nt.links.new(f2.outputs[0], f3.inputs[1])
mul = nt.nodes.new("ShaderNodeMix"); mul.data_type = "RGBA"; mul.blend_type = "MULTIPLY"; mul.location = (0, 200)
mul.inputs["Factor"].default_value = 1.0
nt.links.new(vc.outputs["Color"], mul.inputs[6]); nt.links.new(f3.outputs[0], mul.inputs[7])
emis = nt.nodes.new("ShaderNodeEmission"); emis.location = (500, 100)
nt.links.new(mul.outputs[2], emis.inputs["Color"])
bump = nodo(nt, "ShaderNodeBump", 250, -250, Strength=0.30, Distance=0.003)
nt.links.new(rum.outputs["Fac"], bump.inputs["Height"])
bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled"); bsdf.location = (500, -250)
nt.links.new(bump.outputs["Normal"], bsdf.inputs["Normal"])
tex_n = nt.nodes.new("ShaderNodeTexImage"); tex_n.location = (700, -500)
corpo.data.materials.append(mat_bake)


def cuoci(tipo, img):
    nt.links.new((emis if tipo == "EMIT" else bsdf).outputs[0], out.inputs["Surface"])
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
b2.inputs["Roughness"].default_value = 0.85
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


# ------------------------------------------------------------------ occhi
# Gli occhi si appoggiano sulla pelle: un raggio dal lato verso il centro
# della testa trova la superficie, l'occhio sta mezzo dentro. Grandi e scuri.
bvh = BVHTree.FromObject(corpo, bpy.context.evaluated_depsgraph_get())
R_OCCHIO = 0.0155
bm = bmesh.new()
for s in (1, -1):
    hit = bvh.ray_cast(Vector((0.4 * s, Y_OCCHIO, Z_OCCHIO)), Vector((-s, 0, 0)))
    p = hit[0] if hit[0] is not None else Vector((wt * 0.9 * s, Y_OCCHIO, Z_OCCHIO))
    r = bmesh.ops.create_uvsphere(bm, u_segments=12, v_segments=8, radius=R_OCCHIO)
    bmesh.ops.scale(bm, verts=r["verts"], vec=Vector((0.8, 1.15, 1.0)))
    bmesh.ops.translate(bm, verts=r["verts"], vec=p - Vector((s * R_OCCHIO * 0.40, 0, 0)))
me = bpy.data.meshes.new("occhi"); bm.to_mesh(me); bm.free()
occhi = bpy.data.objects.new("occhi_LOD0", me); sc.collection.objects.link(occhi)
for p in me.polygons:
    p.use_smooth = True
me.materials.append(materiale("occhi", lineare((0.06, 0.04, 0.03)), 0.12))

# ------------------------------------------------------------------ corna
# Due palchi: l'asta sale dal pedicello all'indietro e in fuori, poi si
# piega in avanti; i rami (pugnale e ago in basso, avanti; il mediano a
# meta'; la corona in cima, tre punte) escono dall'asta e salgono. Ogni ramo
# e' un tubo a sezioni tonde che si assottiglia fino alla punta. La UV
# segue il ramo: v lungo (0 alla base, 1 in punta), u intorno, cosi' la
# texture fa le scanalature lungo il ramo e le punte d'avorio.
TESTA_SU = Vector((0, -0.655, 1.640))     # il pedicello, sopra gli occhi


def curva(punti, n):
    """Catmull-Rom sui punti di controllo, n tratti per segmento."""
    pts = [punti[0]] + punti + [punti[-1]]
    out = []
    for i in range(1, len(pts) - 2):
        p0, p1, p2, p3 = pts[i - 1], pts[i], pts[i + 1], pts[i + 2]
        for j in range(n):
            t = j / n
            t2, t3 = t * t, t * t * t
            out.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3))
    out.append(punti[-1])
    return out


def ramo(bm, uv, punti, r0, r1, giro, tratti, vmax=0.97):
    """Un ramo dalle sezioni tonde, da r0 alla base a r1 prima della punta;
    la UV va da 0 a vmax lungo il ramo (la rosa resta bruna: vmax basso)."""
    c = curva(punti, tratti)
    n = len(c)
    lun = [0.0]
    for i in range(1, n):
        lun.append(lun[-1] + (c[i] - c[i - 1]).length)
    anelli = []
    prev_u = None
    for i, p in enumerate(c):
        a = c[max(i - 1, 0)]; b = c[min(i + 1, n - 1)]
        t = (b - a).normalized()
        ref = prev_u if prev_u is not None else (Vector((1, 0, 0)) if abs(t.x) < 0.9 else Vector((0, 1, 0)))
        u = (ref - t * ref.dot(t)).normalized()
        prev_u = u
        v = t.cross(u).normalized()
        f = lun[i] / lun[-1]
        r = r0 + (r1 - r0) * f ** 0.8
        anelli.append(([bm.verts.new(p + (u * math.cos(2 * math.pi * k / giro) + v * math.sin(2 * math.pi * k / giro)) * r)
                        for k in range(giro)], f))
    for i in range(n - 1):
        (a1, f1), (a2, f2) = anelli[i], anelli[i + 1]
        for k in range(giro):
            k2 = k + 1
            f = bm.faces.new((a1[k], a1[k2 % giro], a2[k2 % giro], a2[k]))
            f.smooth = True
            for lp, (uu, vv) in zip(f.loops, ((k / giro, f1), (k2 / giro, f1), (k2 / giro, f2), (k / giro, f2))):
                lp[uv].uv = (uu, vv * vmax)
    punta = bm.verts.new(c[-1] + (c[-1] - c[-2]).normalized() * r1 * 2.5)
    ult = anelli[-1][0]
    for k in range(giro):
        f = bm.faces.new((ult[k], ult[(k + 1) % giro], punta))
        f.smooth = True
        for lp, (uu, vv) in zip(f.loops, ((k / giro, vmax), ((k + 1) / giro, vmax), ((k + 0.5) / giro, vmax / 0.97))):
            lp[uv].uv = (uu, min(1.0, vv))
    # la base chiusa (la rosa sul pedicello, dentro la testa)
    cen = bm.verts.new(c[0])
    pri = anelli[0][0]
    for k in range(giro):
        f = bm.faces.new((pri[(k + 1) % giro], pri[k], cen))
        for lp in f.loops:
            lp[uv].uv = (0.5, 0.0)
    return c


def palchi(giro, tratti):
    bm = bmesh.new()
    uv = bm.loops.layers.uv.new("UVMap")
    for s in (1, -1):
        q = lambda x, y, z: TESTA_SU + Vector((x * s, y, z))
        base = q(0.045, 0.0, -0.02)
        asta = [base, q(0.075, 0.035, 0.07), q(0.150, 0.095, 0.20), q(0.215, 0.120, 0.35),
                q(0.245, 0.085, 0.49), q(0.235, 0.025, 0.60), q(0.200, -0.010, 0.68)]
        c = ramo(bm, uv, asta, 0.026, 0.009, giro, tratti)

        def da(i):
            return c[int(i * tratti)]
        # la rosa: un anello piu' grosso alla base
        ramo(bm, uv, [base + Vector((0, 0, 0.005)), base + Vector((0.004 * s, 0.002, 0.022))], 0.033, 0.030, giro, 1,
             vmax=0.15)
        # pugnale: basso, in avanti e su
        p0 = da(0.55)
        ramo(bm, uv, [p0, p0 + Vector((0.02 * s, -0.08, 0.03)), p0 + Vector((0.03 * s, -0.17, 0.10)),
                      p0 + Vector((0.03 * s, -0.22, 0.19))], 0.017, 0.006, giro, tratti)
        # ago: appena sopra, piu' corto
        p0 = da(1.25)
        ramo(bm, uv, [p0, p0 + Vector((0.02 * s, -0.07, 0.04)), p0 + Vector((0.025 * s, -0.13, 0.12))],
             0.014, 0.005, giro, tratti)
        # mediano: a meta' dell'asta, in avanti
        p0 = da(3.1)
        ramo(bm, uv, [p0, p0 + Vector((0.01 * s, -0.07, 0.04)), p0 + Vector((0.0, -0.13, 0.12))],
             0.013, 0.005, giro, tratti)
        # corona: tre punte in cima che si aprono
        p0 = da(4.6)
        ramo(bm, uv, [p0, p0 + Vector((0.04 * s, 0.02, 0.07)), p0 + Vector((0.08 * s, 0.05, 0.13))],
             0.011, 0.004, giro, tratti)
        p0 = da(5.3)
        ramo(bm, uv, [p0, p0 + Vector((-0.01 * s, -0.05, 0.06)), p0 + Vector((-0.02 * s, -0.08, 0.13))],
             0.010, 0.004, giro, tratti)
    me = bpy.data.meshes.new("corna"); bm.to_mesh(me); bm.free()
    return me


def tex_corna():
    """La texture delle corna: 64 intorno per 256 lungo il ramo. Bruno
    scuro con le scanalature e le perle in basso, piu' chiaro salendo,
    punte d'avorio."""
    W, H = 64, 256
    img = bpy.data.images.new(NOME + "_corna", W, H, alpha=False)
    # i pixel di un'immagine a 8 bit vanno scritti gia' in sRGB, senza lineare()
    scuro, medio, avorio = (0.33, 0.24, 0.15), (0.52, 0.41, 0.28), (0.90, 0.86, 0.74)
    solchi = [random.uniform(0, 1) for _ in range(9)]
    px = []
    for j in range(H):
        v = j / (H - 1)
        base = mescola(scuro, medio, smooth01(0.0, 0.7, v))
        base = mescola(base, avorio, smooth01(0.80, 0.95, v))
        for i in range(W):
            u = i / W
            sol = 0.0
            for k, s0 in enumerate(solchi):
                d = abs(((u - s0 + 0.5) % 1.0) - 0.5)
                sol = max(sol, smooth01(0.025, 0.0, d + 0.01 * math.sin(v * 40 + k)))
            perle = (random.random() ** 6) * smooth01(0.45, 0.05, v)
            f = 1.0 - 0.35 * sol * (1 - smooth01(0.75, 0.9, v)) + 0.25 * perle
            f *= 0.93 + 0.07 * random.random()
            c = tuple(min(1.0, x * f) for x in base)
            px.extend((*c, 1.0))
    img.pixels = px
    img.filepath_raw = os.path.join(uscita, img.name + ".png")
    img.file_format = "PNG"
    img.save()
    print("CORNA texture", img.filepath_raw)
    return img


img_corna = tex_corna()
mat_corna = bpy.data.materials.new("corna")
if hasattr(mat_corna, "use_nodes"):
    mat_corna.use_nodes = True
bc = mat_corna.node_tree.nodes.get("Principled BSDF")
tcn = mat_corna.node_tree.nodes.new("ShaderNodeTexImage"); tcn.image = img_corna
mat_corna.node_tree.links.new(tcn.outputs["Color"], bc.inputs["Base Color"])
bc.inputs["Roughness"].default_value = 0.6

corna = bpy.data.objects.new("corna_LOD0", palchi(8, 4)); sc.collection.objects.link(corna)
corna1 = bpy.data.objects.new("corna_LOD1", palchi(5, 2)); sc.collection.objects.link(corna1)
for o in (corna, corna1):
    o.data.materials.append(mat_corna)
print("CORNA", triangoli(corna), "e", triangoli(corna1), "triangoli")

# ------------------------------------------------------------------ scala
pezzi = [arm, corpo, occhi, corna, corna1]
for o in sc.objects:
    o.select_set(o in pezzi)
for o in pezzi:
    o.scale = (SCALA, SCALA, SCALA)
vl.objects.active = arm
bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
print("SCALA", SCALA)

# ------------------------------------------------------------------ pesi
attivo(arm)
corpo.select_set(True)
vl.objects.active = arm
bpy.ops.object.parent_set(type="ARMATURE_AUTO")
vuoti = [v.index for v in corpo.data.vertices if not v.groups or sum(g.weight for g in v.groups) < 1e-3]
print("PESI automatici, vertici senza osso:", len(vuoti))
for i in vuoti:
    co = corpo.data.vertices[i].co / SCALA
    best = min(OSSA, key=lambda b: (co - (b[1] + b[2]) / 2).length)[0]
    corpo.vertex_groups[best].add([i], 1.0, "REPLACE")


def rigido(o, osso_):
    o.parent = arm
    g = o.vertex_groups.new(name=osso_)
    g.add([v.index for v in o.data.vertices], 1.0, "REPLACE")
    ma = o.modifiers.new("Armature", "ARMATURE")
    ma.object = arm


rigido(occhi, "Testa")
rigido(corna, "Testa")
rigido(corna1, "Testa")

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
# Come il lupo: rotazioni negli assi dell'armatura (X di lato: positivo manda
# indietro la punta di un osso che scende, in alto quella di un osso che va
# avanti), portate nel sistema dell'osso.
X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
pb = arm.pose.bones
for b in pb:
    b.rotation_mode = "QUATERNION"


def locale(nome, q):
    R = pb[nome].bone.matrix_local.to_3x3()
    return (R.inverted() @ q.to_matrix() @ R).to_quaternion()


def chiave(posa, f):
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


def aggiungi(posa, osso_, asse, g):
    posa.setdefault(osso_, []).append((asse, g))


def zampa(posa, lato, davanti, fase, ampiezza, alza, appoggio):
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
        aggiungi(posa, "Stinco_" + lato, X, 26 * su * alza)
        aggiungi(posa, "Tarso_" + lato, X, -40 * su * alza)
        aggiungi(posa, "DitaP_" + lato, X, 18 * su * alza)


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
    # in allerta: la testa si volta piano, le orecchie girano una alla volta,
    # mastica, la coda batte
    posa = {}
    respiro = math.sin(2 * math.pi * t * 2)
    aggiungi(posa, "Petto", X, 0.8 * respiro)
    gira = math.sin(2 * math.pi * t)
    aggiungi(posa, "Collo1", Z, 5 * gira)
    aggiungi(posa, "Collo2", Z, 7 * gira)
    aggiungi(posa, "Collo2", X, 2 * math.sin(2 * math.pi * t * 2 + 0.5))
    aggiungi(posa, "Testa", Z, 4 * gira)
    aggiungi(posa, "Mascella", X, 1.5 + 1.5 * math.sin(2 * math.pi * t * 5))   # rumina
    sc1 = math.exp(-((t - 0.30) * 16) ** 2)
    sc2 = math.exp(-((t - 0.72) * 16) ** 2)
    aggiungi(posa, "Orecchio_L", Z, -30 * sc1)
    aggiungi(posa, "Orecchio_R", Z, 30 * sc2)
    aggiungi(posa, "Orecchio_L", X, 8 * math.sin(2 * math.pi * t))
    coda(posa, 8 * math.exp(-((t - 0.5) * 10) ** 2), 6, t, 2)
    posa["_sposta"] = Vector((0, 0, -0.003 * (1 - respiro)))
    return posa


def passo(t, f):
    posa = {}
    for lato, d, ph in (("L", False, 0.0), ("L", True, 0.25), ("R", False, 0.5), ("R", True, 0.75)):
        zampa(posa, lato, d, t + ph, 18 if d else 16, 0.9, 0.62)
    aggiungi(posa, "Schiena2", Z, 2 * math.sin(2 * math.pi * t))
    # la testa va avanti e indietro col passo
    aggiungi(posa, "Collo1", X, -3 + 3 * math.sin(4 * math.pi * t))
    aggiungi(posa, "Testa", X, -2 * math.sin(4 * math.pi * t))
    coda(posa, 0, 4, t, 1)
    posa["_sposta"] = Vector((0, 0, -0.010 + 0.009 * math.cos(4 * math.pi * t)))
    return posa


def corsa(t, f):
    # galoppo a balzi: le zampe dietro spingono insieme, quelle davanti
    # atterrano una dopo l'altra; la coda alzata mostra lo specchio
    posa = {}
    for lato, d, ph in (("L", False, 0.0), ("R", False, 0.07), ("L", True, 0.48), ("R", True, 0.56)):
        zampa(posa, lato, d, t + ph, 36 if d else 34, 1.35, 0.36)
    piega = math.sin(2 * math.pi * (t - 0.12))
    aggiungi(posa, "Schiena1", X, -6 * piega)
    aggiungi(posa, "Schiena3", X, -4 * piega)
    aggiungi(posa, "Petto", X, 4 * piega)
    aggiungi(posa, "Collo1", X, 6 - 6 * piega)        # testa alta e tesa in avanti
    aggiungi(posa, "Collo2", X, 4 - 3 * piega)
    for l in "LR":
        aggiungi(posa, "Orecchio_" + l, X, 30)
    coda(posa, -40, 3, t)
    posa["_sposta"] = Vector((0, 0.015 * piega, 0.06 * math.sin(2 * math.pi * (t + 0.18)) - 0.02))
    return posa


def attacco(t, f):
    # abbassa le corna, spinge avanti e le alza di colpo
    posa = {}
    carica = smooth01(0.0, 0.30, t) * (1 - smooth01(0.34, 0.46, t))
    spinta = smooth01(0.30, 0.45, t) * (1 - smooth01(0.62, 0.95, t))
    colpo = smooth01(0.38, 0.50, t) * (1 - smooth01(0.58, 0.90, t))
    for l in "LR":
        aggiungi(posa, "Omero_" + l, X, 10 * carica - 20 * spinta)
        aggiungi(posa, "Avambraccio_" + l, X, -6 * carica + 8 * spinta)
        aggiungi(posa, "Coscia_" + l, X, -10 * carica + 20 * spinta)
        aggiungi(posa, "Stinco_" + l, X, 12 * carica - 8 * spinta)
        aggiungi(posa, "Tarso_" + l, X, -14 * carica + 8 * spinta)
        aggiungi(posa, "Orecchio_" + l, X, 35 * (carica + spinta))
    aggiungi(posa, "Schiena2", X, 4 * carica - 3 * spinta)
    aggiungi(posa, "Collo1", X, -28 * carica + 12 * colpo)
    aggiungi(posa, "Collo2", X, -18 * carica + 10 * colpo)
    aggiungi(posa, "Testa", X, -20 * carica + 30 * colpo)
    aggiungi(posa, "Testa", Z, 10 * colpo)
    coda(posa, -15 * (carica + spinta), 0, t)
    posa["_sposta"] = Vector((0, 0.05 * carica - 0.22 * spinta, -0.06 * carica + 0.02 * spinta))
    return posa


def morte(t, f):
    posa = {}
    cede = smooth01(0.0, 0.30, t)
    giu = smooth01(0.20, 0.75, t)
    molla = smooth01(0.70, 1.0, t)
    for l in "LR":
        aggiungi(posa, "Omero_" + l, X, 25 * cede - 35 * giu)
        aggiungi(posa, "Avambraccio_" + l, X, 35 * cede - 25 * giu)
        aggiungi(posa, "Metacarpo_" + l, X, 30 * cede - 15 * molla)
        aggiungi(posa, "Coscia_" + l, X, -20 * cede + 35 * giu)
        aggiungi(posa, "Stinco_" + l, X, 28 * cede - 18 * giu)
        aggiungi(posa, "Tarso_" + l, X, -32 * cede + 22 * giu)
        aggiungi(posa, "Orecchio_" + l, X, -20 * giu)
    # il collo lungo cade e la testa si appoggia a terra: col corpo sul
    # fianco il "di lato" del corpo (Z) e' il giu' del mondo
    aggiungi(posa, "Collo1", X, 10 * cede - 15 * giu)
    aggiungi(posa, "Collo1", Z, 12 * giu)
    aggiungi(posa, "Collo2", Z, 12 * giu)
    aggiungi(posa, "Collo2", X, -10 * giu)
    aggiungi(posa, "Testa", Z, 8 * giu)
    aggiungi(posa, "Testa", Y, -25 * giu)
    aggiungi(posa, "Mascella", X, 8 * molla)
    coda(posa, -6 * cede, 0, t)
    aggiungi(posa, "Bacino", Y, MORTE_ROT * giu)
    posa["_sposta"] = Vector((MORTE_X * giu, 0, -0.10 * cede - MORTE_GIU * giu))
    return posa


# di quanto si corica: rotazione sul fianco, spostamento di lato e in basso;
# MORTE_GIU si misura dopo (corpo appoggiato a terra all'ultimo fotogramma)
MORTE_ROT, MORTE_X, MORTE_GIU = 84.0, 0.10, 0.70

nuova_clip("Idle", 72, idle)
nuova_clip("Walk", 36, passo)
nuova_clip("Run", 18, corsa)
nuova_clip("Attack", 30, attacco)
act_morte = nuova_clip("Death", 40, morte)


def limiti(frame, action):
    arm.animation_data.action = action
    try:
        arm.animation_data.action_slot = action.slots[0]
    except Exception:
        pass
    sc.frame_set(frame)
    dg = bpy.context.evaluated_depsgraph_get()
    ev = corpo.evaluated_get(dg)
    zs = [(ev.matrix_world @ v.co).z for v in ev.data.vertices]
    return min(zs), max(zs)


# la morte: si misura dove finisce il corpo e lo si appoggia a terra
lo, hi = limiti(41, act_morte)
print("MORTE prova: da", round(lo, 3), "a", round(hi, 3))
if abs(lo) > 0.01:
    MORTE_GIU += lo / SCALA
    bpy.data.actions.remove(act_morte)
    act_morte = nuova_clip("Death", 40, morte)
    lo, hi = limiti(41, act_morte)
print("MORTE: discesa", round(MORTE_GIU, 3), "corpo da", round(lo, 3), "a", round(hi, 3))
lo, hi = limiti(1, bpy.data.actions["Idle"])
print("IN PIEDI: corpo da", round(lo, 3), "a", round(hi, 3))

# ------------------------------------------------------------------ esportazione
arm.animation_data.action = bpy.data.actions["Idle"]
sc.frame_set(1)
for b in pb:
    b.rotation_quaternion = Quaternion(); b.location = Vector()
fbx = os.path.join(uscita, NOME + ".fbx")
pezzi = [arm, corpo, lod1, occhi, corna, corna1]
for o in sc.objects:
    o.select_set(o in pezzi)
vl.objects.active = arm
arm.animation_data.action = None
bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, embed_textures=False, path_mode="STRIP",
                         bake_anim=True, bake_anim_use_all_actions=True, bake_anim_use_nla_strips=False,
                         bake_anim_simplify_factor=0.0, add_leaf_bones=False,
                         primary_bone_axis="Y", secondary_bone_axis="X", axis_forward="-Z", axis_up="Y",
                         object_types={"MESH", "ARMATURE"}, mesh_smooth_type="FACE",
                         apply_scale_options="FBX_SCALE_UNITS", global_scale=1.0, use_armature_deform_only=True)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(uscita, NOME + ".blend"))
print("FATTO", fbx, {o.name: triangoli(o) for o in pezzi if o.type == "MESH"})

# ------------------------------------------------------------------ render di controllo
if foto:
    os.makedirs(foto, exist_ok=True)
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.resolution_x, sc.render.resolution_y = 900, 600
    for mt in bpy.data.materials:
        mt.use_backface_culling = True
    lod1.hide_render = True
    corna1.hide_render = True
    w = bpy.data.worlds.new("cielo"); sc.world = w
    if hasattr(w, "use_nodes"):
        w.use_nodes = True
    w.node_tree.nodes["Background"].inputs[0].default_value = (0.62, 0.70, 0.80, 1)
    w.node_tree.nodes["Background"].inputs[1].default_value = 0.8
    sole = bpy.data.objects.new("sole", bpy.data.lights.new("sole", "SUN")); sole.data.energy = 3.5
    sole.rotation_euler = (math.radians(50), 0, math.radians(35)); sc.collection.objects.link(sole)
    bpy.ops.mesh.primitive_plane_add(size=8)
    terra = bpy.context.object
    terra.data.materials.append(materiale("terra", (0.30, 0.33, 0.22), 0.9))
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam)
    cam.data.lens = 50
    sc.camera = cam

    def scatta(nome, clip, frame, posto, guarda=Vector((0, -0.15, 1.0))):
        arm.animation_data.action = bpy.data.actions[clip]
        try:
            arm.animation_data.action_slot = bpy.data.actions[clip].slots[0]
        except Exception:
            pass
        sc.frame_set(frame)
        cam.location = posto
        cam.rotation_euler = (guarda - cam.location).to_track_quat("-Z", "Y").to_euler()
        sc.render.filepath = os.path.join(foto, "%s-%s.png" % (FOTO, nome))
        bpy.ops.render.render(write_still=True)
        print("FOTO", sc.render.filepath)

    scatta("tre-quarti", "Idle", 1, Vector((-3.2, -3.9, 1.9)))
    scatta("fianco", "Idle", 1, Vector((-5.2, -0.15, 1.1)))
    scatta("muso", "Idle", 1, Vector((-0.9, -2.4, 1.7)), Vector((0, -0.75, 1.55)))
    scatta("corsa", "Run", 7, Vector((-5.2, -0.3, 1.1)))
    scatta("attacco", "Attack", 15, Vector((-4.2, -2.0, 1.4)))
    scatta("morte", "Death", 41, Vector((-3.2, -2.8, 2.2)), Vector((0, 0, 0.25)))
