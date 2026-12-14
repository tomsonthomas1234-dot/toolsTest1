# Cinghiale, cinghiale domestico e maiale (backlog G17b2, strada A di G17):
# fatti qui in Blender da script come il lupo (lupo.py), senza scaricare
# niente. Sostituiscono i modelli a blocchi del client (Art/Animals/boar.fbx,
# domestic_boar.fbx, pig.fbx) per Boar, DomesticBoar e Pig.
#
# Come nascono (lo stesso metodo del lupo, misure da suino):
#   scheletro  la stessa catena del quadrupede di base di Rigify e del lupo
#              (33 ossa con gli stessi nomi: bacino, schiena, collo, testa,
#              mascella, orecchie, coda in quattro, quattro zampe), ma con le
#              misure di un suino scritte qui: il metarig ha zampe da lupo,
#              lunghe il doppio. Zampe corte e dritte, testa lunga che scende
#              verso il grugno, collo corto e grosso;
#   corpo      tubi a sezioni (tronco a cuneo col grugno, mascella, zampe,
#              orecchie, coda; sul cinghiale la cresta di setole sul dorso)
#              fusi col Remesh, lisciati e portati col Decimate a circa 7 mila
#              triangoli (LOD0) e 2.400 (LOD1);
#   pelo       un colore per zona sui vertici piu' il rumore delle setole,
#              cotti con Cycles in una texture 1K con la sua normal map 1K.
#              Niente ciuffi a carte (la nota di Tommaso sul lupo);
#   zanne      due coni curvi d'avorio (cinghiale lunghe, domestico corte,
#              maiale niente), un oggetto a parte attaccato alla testa;
#   clip       Idle (annusa), Walk, Run (galoppo: il cinghiale va a 3,5 m/s
#              sul server), Attack (abbassa la testa e la scaglia in alto con
#              le zanne), Death (cede e si corica su un fianco), con i nomi
#              che legge AnimalAnimationSetup.
#
# Le tre bestie escono dallo stesso disegno: ogni misura ha il valore del
# cinghiale e quello del maiale, e il domestico sta in mezzo (K = 0,45),
# con la cresta e le zanne corte e il pelo bruno-rossiccio.
#
# Assi come il lupo: muso verso -Y, zampe a terra a z = 0, esportato con -Z
# avanti e Y in alto (in Unity il muso guarda +Z).
#
# Uso: blender -b --python suini.py -- <cartella di uscita> [cartella delle foto] --tipo=cinghiale|domestico|maiale
# es.  ... -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Animali C:\precursori\tools\logs\screenshot --tipo=maiale
# Esce <nome>.fbx con <nome>_pelo.png, <nome>_pelo_normal.png e <nome>.blend
# (nome: cinghiale, cinghiale_domestico, maiale); con la cartella delle foto
# anche i render di controllo g17b2-blender-<tipo>-*.png.
import bpy, bmesh, sys, os, math, random, addon_utils
from mathutils import Vector, Quaternion
from mathutils.bvhtree import BVHTree

args = sys.argv[sys.argv.index("--") + 1:]
TIPO = "cinghiale"
for a in args:
    if a.startswith("--tipo="):
        TIPO = a.split("=", 1)[1]
if TIPO not in ("cinghiale", "domestico", "maiale"):
    raise SystemExit("tipo sconosciuto: " + TIPO)
args = [a for a in args if not a.startswith("--")]
uscita = os.path.abspath(args[0])
foto = os.path.abspath(args[1]) if len(args) > 1 else None
os.makedirs(uscita, exist_ok=True)
random.seed(172)

NOME = {"cinghiale": "cinghiale", "domestico": "cinghiale_domestico", "maiale": "maiale"}[TIPO]
K = {"cinghiale": 0.0, "domestico": 0.45, "maiale": 1.0}[TIPO]   # 0 cinghiale ... 1 maiale
MAIALE = TIPO == "maiale"
SCALA = {"cinghiale": 1.0, "domestico": 0.94, "maiale": 0.92}[TIPO]
CRESTA = {"cinghiale": 1.0, "domestico": 0.40, "maiale": 0.0}[TIPO]
ZANNE = {"cinghiale": 1.0, "domestico": 0.55, "maiale": 0.0}[TIPO]
FOTO = "g17b2-blender-" + TIPO

FPS = 30
VOXEL = 0.008
TRI_LOD0 = 6800
TRI_LOD1 = 2300
TEX = 1024

for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene
sc.render.fps = FPS
vl = bpy.context.view_layer


def L(a, b):
    """Il valore del tipo: a per il cinghiale, b per il maiale, in mezzo il domestico."""
    if isinstance(a, (int, float)):
        return a + (b - a) * K
    return tuple(a[i] + (b[i] - a[i]) * K for i in range(len(a)))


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
# La catena del quadrupede di base di Rigify (letta solo per controllo: le
# misure da suino sono scritte qui sotto).
addon_utils.enable("rigify", default_set=True)
bpy.ops.object.armature_basic_quadruped_metarig_add()
meta = bpy.context.object
print("METARIG quadrupede di base:", len(meta.data.bones), "ossa")
bpy.data.objects.remove(meta, do_unlink=True)

OSSA = []   # (nome, testa, coda, padre)


def osso(nome, testa, coda, padre):
    OSSA.append((nome, Vector(testa), Vector(coda), padre))


osso("Bacino", (0, 0.40, 0.60), (0, 0.25, 0.615), None)
osso("Schiena1", (0, 0.25, 0.615), (0, 0.10, 0.63), "Bacino")
osso("Schiena2", (0, 0.10, 0.63), (0, -0.04, 0.645), "Schiena1")
osso("Schiena3", (0, -0.04, 0.645), (0, -0.16, 0.655), "Schiena2")
osso("Petto", (0, -0.16, 0.655), (0, -0.34, 0.645), "Schiena3")
osso("Collo1", (0, -0.34, 0.645), (0, -0.42, 0.625), "Petto")
osso("Collo2", (0, -0.42, 0.625), (0, -0.50, 0.60), "Collo1")
osso("Testa", (0, -0.50, 0.60), L((0, -0.84, 0.42), (0, -0.76, 0.47)), "Collo2")
osso("Mascella", (0, -0.52, 0.48), L((0, -0.80, 0.39), (0, -0.74, 0.44)), "Testa")

# coda: il cinghiale (e il domestico) la tiene giu' dritta col ciuffo; il
# maiale ha il ricciolo, un giro di cavaturaccioli dietro la groppa
if MAIALE:
    def ricciolo(a):
        r = 0.028
        return Vector((r * math.sin(a), 0.60 + 0.010 * a, 0.615 + r * (1 - math.cos(a))))
    CODA = [Vector((0, 0.53, 0.60))] + [ricciolo(a * math.pi) for a in (0.0, 0.6, 1.2, 1.8)]
    CODA_TUBO = [Vector((0, 0.53, 0.60)), Vector((0, 0.575, 0.607))] + \
                [ricciolo(i / 18 * 1.9 * math.pi) for i in range(19)]
else:
    CODA = [Vector(v) for v in ((0, 0.52, 0.60), (0, 0.565, 0.55), (0, 0.59, 0.48), (0, 0.60, 0.41), (0, 0.605, 0.35))]
    CODA_TUBO = CODA
for i in range(4):
    osso("Coda%d" % (i + 1), CODA[i], CODA[i + 1], "Bacino" if i == 0 else "Coda%d" % i)

XL = L(1.0, 1.13)     # il maiale e' piu' largo: zampe piu' in fuori
ORECCHIO = {
    # (attacco, punta): dritto e a punta il cinghiale, un po' in avanti il
    # domestico, a lembo cadente sugli occhi il maiale
    "cinghiale": ((0.070, -0.520, 0.700), (0.115, -0.490, 0.830)),
    "domestico": ((0.072, -0.522, 0.695), (0.135, -0.560, 0.800)),
    "maiale": ((0.070, -0.530, 0.670), (0.130, -0.665, 0.635)),
}[TIPO]
for s, l in ((1, "L"), (-1, "R")):
    S = Vector((s, 1, 1))
    osso("Orecchio_" + l, Vector(ORECCHIO[0]) * S, Vector(ORECCHIO[1]) * S, "Testa")
    q = lambda x, y, z: Vector((x * s * XL, y, z))
    osso("Scapola_" + l, q(0.06, -0.23, 0.70), q(0.115, -0.29, 0.47), "Petto")
    osso("Omero_" + l, q(0.115, -0.29, 0.47), q(0.115, -0.255, 0.30), "Scapola_" + l)
    osso("Avambraccio_" + l, q(0.115, -0.255, 0.30), q(0.105, -0.265, 0.12), "Omero_" + l)
    osso("Metacarpo_" + l, q(0.105, -0.265, 0.12), q(0.10, -0.275, 0.035), "Avambraccio_" + l)
    osso("Dita_" + l, q(0.10, -0.275, 0.035), q(0.10, -0.31, 0.0), "Metacarpo_" + l)
    osso("Coscia_" + l, q(0.10, 0.36, 0.56), q(0.115, 0.30, 0.33), "Bacino")
    osso("Stinco_" + l, q(0.115, 0.30, 0.33), q(0.105, 0.375, 0.15), "Coscia_" + l)
    osso("Tarso_" + l, q(0.105, 0.375, 0.15), q(0.10, 0.355, 0.035), "Stinco_" + l)
    osso("DitaP_" + l, q(0.10, 0.355, 0.035), q(0.10, 0.32, 0.0), "Tarso_" + l)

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


# Il tronco dalla groppa al grugno: y, quota del centro, mezza larghezza,
# mezza altezza. Il cinghiale e' a cuneo (spalle alte e profonde, groppa
# stretta, grugno lungo che scende); il maiale e' una botte (largo uguale
# dalle spalle alla groppa, schiena dritta, grugno corto e quasi orizzontale).
# Finisce col disco piatto del grugno.
TRONCO_C = [
    (0.58, 0.565, 0.045, 0.050), (0.54, 0.560, 0.120, 0.150), (0.45, 0.555, 0.165, 0.195),
    (0.30, 0.560, 0.185, 0.220), (0.10, 0.565, 0.195, 0.240), (-0.10, 0.570, 0.200, 0.260),
    (-0.26, 0.575, 0.195, 0.270),
    (-0.38, 0.565, 0.180, 0.250), (-0.46, 0.550, 0.165, 0.225), (-0.53, 0.525, 0.145, 0.195),
    (-0.60, 0.495, 0.120, 0.160), (-0.67, 0.465, 0.095, 0.125), (-0.74, 0.440, 0.075, 0.095),
    (-0.80, 0.420, 0.062, 0.072), (-0.85, 0.405, 0.057, 0.063), (-0.88, 0.400, 0.057, 0.061),
    (-0.892, 0.399, 0.055, 0.059), (-0.897, 0.399, 0.047, 0.051),
]
TRONCO_M = [
    (0.58, 0.575, 0.050, 0.050), (0.54, 0.570, 0.150, 0.165), (0.45, 0.560, 0.210, 0.215),
    (0.30, 0.555, 0.228, 0.232), (0.10, 0.555, 0.232, 0.238), (-0.10, 0.555, 0.228, 0.240),
    (-0.26, 0.555, 0.212, 0.235),
    (-0.38, 0.555, 0.190, 0.220), (-0.46, 0.550, 0.170, 0.195), (-0.53, 0.535, 0.145, 0.162),
    (-0.59, 0.515, 0.118, 0.130), (-0.645, 0.497, 0.093, 0.100), (-0.69, 0.483, 0.075, 0.080),
    (-0.73, 0.473, 0.064, 0.066), (-0.76, 0.468, 0.060, 0.060), (-0.775, 0.467, 0.060, 0.060),
    (-0.785, 0.467, 0.058, 0.058), (-0.790, 0.467, 0.050, 0.050),
]
TRONCO = [L(a, b) for a, b in zip(TRONCO_C, TRONCO_M)]
Y_GRUGNO, Z_GRUGNO = TRONCO[-1][0], TRONCO[-1][1]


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


bm = bmesh.new()
tubo(bm, [((0, y, z), w, h) for y, z, w, h in TRONCO], esp=2.4)
# mascella sotto il grugno
tubo(bm, [(L((0, -0.50, 0.47), (0, -0.52, 0.48)), 0.090, 0.060),
          (L((0, -0.62, 0.430), (0, -0.62, 0.462)), 0.062, 0.040),
          (L((0, -0.72, 0.405), (0, -0.69, 0.445)), 0.045, 0.026),
          (L((0, -0.80, 0.390), (0, -0.745, 0.440)), 0.030, 0.016)])
# cresta di setole sul dorso, dal collo a meta' schiena (il segno del cinghiale)
if CRESTA > 0:
    sez = []
    for i in range(15):
        y = -0.50 + i * (0.62 / 14)
        zc, w, h = profilo(y)
        alt = CRESTA * 0.050 * math.sin(math.pi * (i / 14) ** 0.8)
        sez.append(((0, y, zc + h - 0.015 + alt * 0.4), 0.024, 0.012 + alt))
    tubo(bm, sez)
GZ = L(1.0, 1.12)     # zampe un po' piu' grosse sul maiale
for s in (1, -1):
    S = Vector((s, 1, 1))
    pts = [Vector((0.08 * s * XL, -0.27, 0.52)), P["Omero_L"][0] * S, P["Avambraccio_L"][0] * S,
           P["Metacarpo_L"][0] * S, P["Dita_L"][0] * S + Vector((0, 0, 0.010)),
           P["Dita_L"][1] * S + Vector((0, 0.008, 0.016))]
    tubo(bm, sezioni_lungo(pts, [(0.085 * GZ, 0.100 * GZ), (0.068 * GZ, 0.078 * GZ), (0.040 * GZ, 0.044 * GZ),
                                 (0.027 * GZ, 0.029 * GZ), (0.030 * GZ, 0.030), (0.024 * GZ, 0.017)], 3),
         su=Vector((0, -1, 0)))
    # il prosciutto: coscia grossa, garretto basso
    pts = [Vector((0.08 * s * XL, 0.36, 0.54)), P["Coscia_L"][0] * S + Vector((0, 0.01, -0.04)),
           P["Stinco_L"][0] * S, P["Tarso_L"][0] * S, P["DitaP_L"][0] * S + Vector((0, 0, 0.010)),
           P["DitaP_L"][1] * S + Vector((0, -0.008, 0.016))]
    tubo(bm, sezioni_lungo(pts, [(0.105 * GZ, 0.135 * GZ), (0.102 * GZ, 0.130 * GZ), (0.050 * GZ, 0.058 * GZ),
                                 (0.029 * GZ, 0.031 * GZ), (0.030 * GZ, 0.028), (0.024 * GZ, 0.017)], 3),
         su=Vector((0, -1, 0)))
    # orecchi
    b, c = P["Orecchio_L"][0] * S, P["Orecchio_L"][1] * S
    if MAIALE:
        # lembo largo e sottile: sale dal cranio, si piega in avanti sugli occhi
        # (fuori dalla testa di un paio di cm, sennò il Remesh lo mangia)
        q = lambda x, y, z: Vector((x * s, y, z))
        tubo(bm, [(q(0.070, -0.530, 0.670), 0.030, 0.012), (q(0.100, -0.555, 0.716), 0.050, 0.012),
                  (q(0.124, -0.600, 0.704), 0.062, 0.011), (q(0.134, -0.640, 0.668), 0.052, 0.010),
                  (q(0.130, -0.665, 0.635), 0.022, 0.008)],
             su=Vector((s * 0.6, 0, 1)).normalized())
    else:
        # cono schiacciato avanti-dietro, a punta, peloso sul bordo
        tubo(bm, [(b - (c - b) * 0.25, 0.050, 0.018), (b, 0.050, 0.017), (b.lerp(c, 0.5), 0.038, 0.013),
                  (b.lerp(c, 0.85), 0.013, 0.008), (c, 0.004, 0.004)], su=Vector((0, -1, 0)))
if MAIALE:
    tubo(bm, [(p, 0.012, 0.012) for p in CODA_TUBO[:-1]] + [(CODA_TUBO[-1], 0.006, 0.006)])
else:
    # coda sottile col ciuffo in fondo
    tubo(bm, sezioni_lungo([Vector((0, 0.50, 0.60))] + CODA[1:],
                           [(0.022, 0.022), (0.017, 0.017), (0.013, 0.013), (0.017, 0.020), (0.008, 0.008)], 3))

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
def lineare(c):
    return tuple(v ** 2.2 for v in c)


# (cinghiale, domestico, maiale), pensati come nelle foto (sRGB)
TINTE = {
    "dorso":    ((0.19, 0.155, 0.125), (0.34, 0.21, 0.12), (0.87, 0.64, 0.58)),
    "fianco":   ((0.32, 0.27, 0.215), (0.48, 0.32, 0.19), (0.90, 0.68, 0.61)),
    "ventre":   ((0.35, 0.30, 0.25), (0.56, 0.42, 0.30), (0.93, 0.75, 0.68)),
    "zampe":    ((0.12, 0.10, 0.09), (0.25, 0.17, 0.11), (0.85, 0.62, 0.56)),
    "guance":   ((0.46, 0.42, 0.36), (0.58, 0.46, 0.35), (0.90, 0.67, 0.61)),
    "muso":     ((0.25, 0.22, 0.19), (0.44, 0.31, 0.21), (0.89, 0.63, 0.59)),
    "disco":    ((0.22, 0.19, 0.18), (0.42, 0.29, 0.26), (0.86, 0.52, 0.52)),
    "zoccoli":  ((0.07, 0.065, 0.06), (0.11, 0.09, 0.08), (0.42, 0.36, 0.30)),
    "orecchie": ((0.13, 0.11, 0.10), (0.30, 0.19, 0.12), (0.88, 0.60, 0.56)),
}
I = {"cinghiale": 0, "domestico": 1, "maiale": 2}[TIPO]
T = {k: lineare(v[I]) for k, v in TINTE.items()}
NERO = lineare((0.06, 0.05, 0.05))
FANGO = lineare((0.36, 0.29, 0.21))
BRIZZOLA = {"cinghiale": 0.50, "domestico": 0.25, "maiale": 0.0}[TIPO]


def colore(co, n):
    x, y, z = co
    ax = abs(x)
    zc, w, h = profilo(y)
    rel = (z - zc) / max(h, 0.01)
    zampa = smooth01(zc - h - 0.005, zc - h - 0.06, z) if -0.42 < y < 0.52 else 0.0
    c = mescola(T["ventre"], T["fianco"], smooth01(-0.85, -0.35, rel))
    c = mescola(c, T["dorso"], smooth01(0.25, 0.85, rel))
    c = mescola(c, T["zampe"], zampa)
    zoccolo = smooth01(0.052, 0.040, z) * (1.0 if y > -0.42 else 0.0)
    if MAIALE:
        # fango sulle zampe, sotto lo stinco
        c = mescola(c, FANGO, 0.55 * smooth01(0.17, 0.06, z) * (1 - zoccolo))
    c = mescola(c, T["zoccoli"], zoccolo)
    disco = 0.0
    if y < -0.46:
        t = smooth01(-0.46, -0.56, y)
        ct = mescola(T["guance"], T["muso"], smooth01(-0.30, 0.35, rel))
        ct = mescola(ct, T["muso"], smooth01(-0.70, -0.78, y) if not MAIALE else 0.0)
        c = mescola(c, ct, t * 0.85)
        # il disco del grugno, con le due narici
        disco = smooth01(Y_GRUGNO + 0.030, Y_GRUGNO + 0.010, y)
        c = mescola(c, T["disco"], disco)
        nar = smooth01(0.011, 0.005, math.hypot(ax - 0.017 * L(1, 1.15), z - Z_GRUGNO)) * \
            smooth01(Y_GRUGNO + 0.010, Y_GRUGNO + 0.003, y)
        c = mescola(c, NERO, 0.9 * nar)
        # la bocca, una riga scura lungo il grugno
        zb = profilo(y)[0] - profilo(y)[2] * 0.55
        c = mescola(c, NERO, 0.55 * smooth01(0.010, 0.0, abs(z - zb)) * smooth01(-0.62, -0.68, y) * (1 - disco))
    # orecchi: sopra la testa (dritti) o fuori dai lati (a lembo)
    if -0.70 < y < -0.45 and (z > zc + h * 0.92 or (MAIALE and ax > w * 1.04 and z > zc)):
        c = mescola(c, T["orecchie"], 0.9)
    # coda: il ciuffo in fondo scuro
    if y > 0.56 and not MAIALE:
        c = mescola(c, T["dorso"], 0.7)
        c = mescola(c, NERO, smooth01(0.44, 0.39, z))
    briz = BRIZZOLA * smooth01(-0.30, 0.50, rel) * (1 - zampa) * (1 - disco)
    return c, (zampa, briz, disco)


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
# setole lunghe e rade lungo il corpo (y) sul cinghiale, verticali sulle
# zampe; il maiale ha la pelle quasi nuda: grana fine, poco contrasto
PELI = L(0.56, 0.10)
SC_C = (230, 18, 190) if not MAIALE else (420, 420, 420)
SC_Z = (230, 230, 18) if not MAIALE else (420, 420, 420)
map_c = nodo(nt, "ShaderNodeMapping", -1100, 150); map_c.inputs["Scale"].default_value = SC_C
map_z = nodo(nt, "ShaderNodeMapping", -1100, -100); map_z.inputs["Scale"].default_value = SC_Z
nt.links.new(tc.outputs["Object"], map_c.inputs["Vector"]); nt.links.new(tc.outputs["Object"], map_z.inputs["Vector"])
mixv = nt.nodes.new("ShaderNodeMix"); mixv.data_type = "VECTOR"; mixv.location = (-850, 50)
nt.links.new(sep.outputs["Red"], mixv.inputs["Factor"])
nt.links.new(map_c.outputs["Vector"], mixv.inputs[4]); nt.links.new(map_z.outputs["Vector"], mixv.inputs[5])
rum = nodo(nt, "ShaderNodeTexNoise", -650, -50, Scale=1.0, Detail=4.0, Roughness=0.65)
nt.links.new(mixv.outputs[1], rum.inputs["Vector"])
# punte chiare delle setole (brizzolato)
briz = nodo(nt, "ShaderNodeTexNoise", -650, -300, Scale=170.0, Detail=1.0)
nt.links.new(tc.outputs["Object"], briz.inputs["Vector"])
rampa = nt.nodes.new("ShaderNodeValToRGB"); rampa.location = (-450, -300)
rampa.color_ramp.elements[0].position = 0.62; rampa.color_ramp.elements[1].position = 0.86
larghe = nodo(nt, "ShaderNodeTexNoise", -650, 350, Scale=8.0, Detail=2.0)
nt.links.new(tc.outputs["Object"], larghe.inputs["Vector"])
MACCHIE = L(0.22, 0.12)
f1 = nt.nodes.new("ShaderNodeMath"); f1.operation = "MULTIPLY_ADD"; f1.location = (-400, 0)
nt.links.new(rum.outputs["Fac"], f1.inputs[0]); f1.inputs[1].default_value = PELI; f1.inputs[2].default_value = 0.80 - PELI / 2
f2 = nt.nodes.new("ShaderNodeMath"); f2.operation = "MULTIPLY_ADD"; f2.location = (-400, 250)
nt.links.new(larghe.outputs["Fac"], f2.inputs[0]); f2.inputs[1].default_value = MACCHIE; f2.inputs[2].default_value = 1 - MACCHIE / 2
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
nt.links.new(mul.outputs[2], chiaro.inputs[6])
chiaro.inputs[7].default_value = (*lineare(L((0.40, 0.35, 0.29), (0.60, 0.46, 0.33)) if not MAIALE else (0.9, 0.7, 0.6)), 1)
emis = nt.nodes.new("ShaderNodeEmission"); emis.location = (500, 100)
nt.links.new(chiaro.outputs[2], emis.inputs["Color"])
bump = nodo(nt, "ShaderNodeBump", 250, -250, Strength=L(0.60, 0.10), Distance=0.004)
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
b2.inputs["Roughness"].default_value = L(0.9, 0.7)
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


# ------------------------------------------------------------------ occhi, zanne
# Gli occhi si appoggiano sulla pelle: un raggio dal lato verso il centro
# della testa trova la superficie, l'occhio sta mezzo dentro.
bvh = BVHTree.FromObject(corpo, bpy.context.evaluated_depsgraph_get())
Y_OCCHIO = L(-0.625, -0.62)
zc, w, h = profilo(Y_OCCHIO)
Z_OCCHIO = zc + h * 0.38
R_OCCHIO = L(0.0105, 0.0095)
bm = bmesh.new()
for s in (1, -1):
    hit = bvh.ray_cast(Vector((0.4 * s, Y_OCCHIO, Z_OCCHIO)), Vector((-s, 0, 0)))
    p = hit[0] if hit[0] is not None else Vector((w * 0.9 * s, Y_OCCHIO, Z_OCCHIO))
    r = bmesh.ops.create_uvsphere(bm, u_segments=10, v_segments=7, radius=R_OCCHIO)
    bmesh.ops.translate(bm, verts=r["verts"], vec=p - Vector((s * R_OCCHIO * 0.35, 0, 0)))
me = bpy.data.meshes.new("occhi"); bm.to_mesh(me); bm.free()
occhi = bpy.data.objects.new("occhi_LOD0", me); sc.collection.objects.link(occhi)
for p in me.polygons:
    p.use_smooth = True
me.materials.append(materiale("occhi", lineare((0.11, 0.07, 0.04)), 0.15))

zanne = None
if ZANNE > 0:
    # coni curvi: escono dal labbro ai lati del grugno, piegano in fuori e in
    # alto; corti sul domestico
    bm = bmesh.new()
    for s in (1, -1):
        y0 = L(-0.755, -0.70)
        z0 = profilo(y0)[0] - profilo(y0)[2] * 0.45
        base = Vector((0.034 * s, y0, z0))
        punti = []
        for i in range(7):
            t = i / 6 * ZANNE
            punti.append(base + Vector((s * (0.060 * t - 0.018 * t * t), -0.035 * t + 0.028 * t * t, 0.120 * t * t ** 0.3)))
        raggi = [0.0125 * (1 - i / 6) + 0.0018 for i in range(7)]
        anelli = []
        for i, p in enumerate(punti):
            a = punti[max(i - 1, 0)]; b = punti[min(i + 1, 6)]
            t = (b - a).normalized()
            u = t.cross(Vector((0, 1, 0))).normalized()
            v = t.cross(u).normalized()
            anelli.append([bm.verts.new(p + (u * math.cos(2 * math.pi * k / 8) + v * math.sin(2 * math.pi * k / 8)) * raggi[i])
                           for k in range(8)])
        for i in range(6):
            for k in range(8):
                k2 = (k + 1) % 8
                bm.faces.new((anelli[i][k], anelli[i][k2], anelli[i + 1][k2], anelli[i + 1][k]))
        punta = bm.verts.new(punti[-1] + (punti[-1] - punti[-2]).normalized() * 0.006)
        for k in range(8):
            bm.faces.new((anelli[-1][k], anelli[-1][(k + 1) % 8], punta))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new("zanne"); bm.to_mesh(me); bm.free()
    for p in me.polygons:
        p.use_smooth = True
    zanne = bpy.data.objects.new("zanne_LOD0", me); sc.collection.objects.link(zanne)
    me.materials.append(materiale("zanne", lineare((0.86, 0.81, 0.69)), 0.35))
    print("ZANNE", triangoli(zanne), "triangoli")

# ------------------------------------------------------------------ scala
if SCALA != 1.0:
    pezzi = [o for o in (arm, corpo, occhi, zanne) if o]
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
if zanne:
    rigido(zanne, "Testa")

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
        aggiungi(posa, "Avambraccio_" + lato, X, 18 * su * alza)
        aggiungi(posa, "Metacarpo_" + lato, X, 50 * su * alza)
        aggiungi(posa, "Dita_" + lato, X, -12 * su * alza)
    else:
        aggiungi(posa, "Coscia_" + lato, X, ang)
        aggiungi(posa, "Stinco_" + lato, X, 24 * su * alza)
        aggiungi(posa, "Tarso_" + lato, X, -36 * su * alza)
        aggiungi(posa, "DitaP_" + lato, X, 16 * su * alza)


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
    aggiungi(posa, "Petto", X, 1.0 * respiro)
    # annusa: il grugno su e giu' a scatti, la testa gira un poco
    fiuta = math.sin(2 * math.pi * t * 6) * smooth01(0.15, 0.25, t) * (1 - smooth01(0.45, 0.55, t))
    aggiungi(posa, "Collo1", Z, 6 * math.sin(2 * math.pi * t))
    aggiungi(posa, "Collo1", X, -3 + 2 * math.sin(2 * math.pi * t * 2 + 1))
    aggiungi(posa, "Testa", X, 3 * fiuta)
    aggiungi(posa, "Mascella", X, 2 + 1.5 * math.sin(2 * math.pi * t * 4))   # mastica
    scatto = math.exp(-((t - 0.70) * 22) ** 2)
    aggiungi(posa, "Orecchio_L", Y, -15 * scatto)
    aggiungi(posa, "Orecchio_R", Y, 4 * math.sin(2 * math.pi * t))
    coda(posa, 0, 14 if MAIALE else 10, t, 3)        # la coda frusta le mosche
    posa["_sposta"] = Vector((0, 0, -0.003 * (1 - respiro)))
    return posa


def passo(t, f):
    posa = {}
    for lato, d, ph in (("L", False, 0.0), ("L", True, 0.25), ("R", False, 0.5), ("R", True, 0.75)):
        zampa(posa, lato, d, t + ph, 15 if d else 14, 0.8, 0.62)
    aggiungi(posa, "Schiena2", Z, 3 * math.sin(2 * math.pi * t))
    aggiungi(posa, "Collo1", X, -4 + 2 * math.sin(4 * math.pi * t))   # il grugno basso, verso terra
    coda(posa, 0, 6, t, 2)
    posa["_sposta"] = Vector((0, 0, -0.008 + 0.007 * math.cos(4 * math.pi * t)))
    return posa


def corsa(t, f):
    posa = {}
    for lato, d, ph in (("L", False, 0.0), ("R", False, 0.10), ("L", True, 0.45), ("R", True, 0.55)):
        zampa(posa, lato, d, t + ph, 32 if d else 30, 1.2, 0.40)
    piega = math.sin(2 * math.pi * (t - 0.12))
    aggiungi(posa, "Schiena1", X, -5 * piega)
    aggiungi(posa, "Schiena3", X, -4 * piega)
    aggiungi(posa, "Petto", X, 4 * piega)
    aggiungi(posa, "Collo1", X, -6 - 4 * piega)        # testa bassa, zanne avanti
    for l in "LR":
        aggiungi(posa, "Orecchio_" + l, X, 25 if not MAIALE else -10)
    coda(posa, 25 if not MAIALE else 0, 4, t)
    posa["_sposta"] = Vector((0, 0.01 * piega, 0.035 * math.sin(2 * math.pi * (t + 0.18)) - 0.015))
    return posa


def attacco(t, f):
    # carica a testa bassa, poi la scaglia in alto: la zannata
    posa = {}
    carica = smooth01(0.0, 0.30, t) * (1 - smooth01(0.34, 0.46, t))
    spinta = smooth01(0.30, 0.45, t) * (1 - smooth01(0.62, 0.95, t))
    zannata = smooth01(0.38, 0.50, t) * (1 - smooth01(0.58, 0.90, t))
    for l in "LR":
        aggiungi(posa, "Omero_" + l, X, 10 * carica - 22 * spinta)
        aggiungi(posa, "Avambraccio_" + l, X, -6 * carica + 8 * spinta)
        aggiungi(posa, "Coscia_" + l, X, -12 * carica + 22 * spinta)
        aggiungi(posa, "Stinco_" + l, X, 14 * carica - 8 * spinta)
        aggiungi(posa, "Tarso_" + l, X, -16 * carica + 8 * spinta)
        aggiungi(posa, "Orecchio_" + l, X, 25 * (carica + spinta) if not MAIALE else 0)
    aggiungi(posa, "Schiena2", X, 5 * carica - 3 * spinta)
    aggiungi(posa, "Collo1", X, -16 * carica + 22 * zannata)
    aggiungi(posa, "Testa", X, -10 * carica + 18 * zannata)
    aggiungi(posa, "Testa", Z, 12 * zannata)              # di lato, come chi squarcia
    aggiungi(posa, "Mascella", X, 6 * carica + 10 * zannata)
    coda(posa, 15 * carica + 20 * spinta, 0, t)
    posa["_sposta"] = Vector((0, 0.05 * carica - 0.20 * spinta, -0.05 * carica + 0.03 * spinta))
    return posa


def morte(t, f):
    posa = {}
    cede = smooth01(0.0, 0.30, t)
    giu = smooth01(0.20, 0.75, t)
    molla = smooth01(0.70, 1.0, t)
    for l in "LR":
        aggiungi(posa, "Omero_" + l, X, 20 * cede - 28 * giu)
        aggiungi(posa, "Avambraccio_" + l, X, 26 * cede - 16 * giu)
        aggiungi(posa, "Metacarpo_" + l, X, 20 * cede - 8 * molla)
        aggiungi(posa, "Coscia_" + l, X, -16 * cede + 30 * giu)
        aggiungi(posa, "Stinco_" + l, X, 22 * cede - 12 * giu)
        aggiungi(posa, "Tarso_" + l, X, -26 * cede + 16 * giu)
        aggiungi(posa, "Orecchio_" + l, X, -15 * giu)
    aggiungi(posa, "Collo1", X, 15 * cede - 8 * giu)
    aggiungi(posa, "Collo1", Y, -12 * giu)
    aggiungi(posa, "Testa", Y, -15 * giu)
    aggiungi(posa, "Mascella", X, 10 * molla)
    coda(posa, -8 * cede, 0, t)
    # si corica sul fianco: rotazione intorno al suo asse (Y) e giu' a terra
    # (il corpo e' largo: il centro si ferma piu' in alto di quello del lupo)
    aggiungi(posa, "Bacino", Y, 84 * giu)
    posa["_sposta"] = Vector((0.08 * giu, 0, -0.08 * cede - L(0.32, 0.30) * giu))
    return posa


nuova_clip("Idle", 60, idle)
nuova_clip("Walk", 30, passo)
nuova_clip("Run", 14, corsa)
nuova_clip("Attack", 30, attacco)
nuova_clip("Death", 36, morte)

# ------------------------------------------------------------------ esportazione
arm.animation_data.action = bpy.data.actions["Idle"]
for b in pb:
    b.rotation_quaternion = Quaternion(); b.location = Vector()
fbx = os.path.join(uscita, NOME + ".fbx")
pezzi = [o for o in (arm, corpo, lod1, occhi, zanne) if o]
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
    w = bpy.data.worlds.new("cielo"); sc.world = w
    if hasattr(w, "use_nodes"):
        w.use_nodes = True
    w.node_tree.nodes["Background"].inputs[0].default_value = (0.62, 0.70, 0.80, 1)
    w.node_tree.nodes["Background"].inputs[1].default_value = 0.8
    sole = bpy.data.objects.new("sole", bpy.data.lights.new("sole", "SUN")); sole.data.energy = 3.5
    sole.rotation_euler = (math.radians(50), 0, math.radians(35)); sc.collection.objects.link(sole)
    bpy.ops.mesh.primitive_plane_add(size=6)
    terra = bpy.context.object
    terra.data.materials.append(materiale("terra", (0.30, 0.33, 0.22), 0.9))
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam)
    cam.data.lens = 50
    sc.camera = cam

    def scatta(nome, clip, frame, posto, guarda=Vector((0, -0.15, 0.42))):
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

    scatta("tre-quarti", "Idle", 1, Vector((-1.9, -2.3, 1.1)))
    scatta("fianco", "Idle", 1, Vector((-3.0, -0.15, 0.6)))
    scatta("muso", "Idle", 1, Vector((-0.6, -1.8, 0.8)), Vector((0, -0.65, 0.55)))
    scatta("corsa", "Run", 6, Vector((-3.0, -0.3, 0.65)))
    scatta("attacco", "Attack", 15, Vector((-2.8, -1.0, 0.8)))
    scatta("morte", "Death", 37, Vector((-2.2, -1.9, 1.4)), Vector((0, 0, 0.15)))
