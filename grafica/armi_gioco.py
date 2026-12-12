# Le armi del gioco (backlog G16c1): spada di pietra, spada di ferro, lancia di
# legno, lancia di ferro, bastone, arco e scudo tondo, modellati qui come la
# spada e lo scudo di armi.py (che restano per la scena ProvaStile). Le usa
# GiocatoreBuilder.Armi in Unity, che le aggancia alle ossa della mano
# (scudo all'avambraccio) di ogni corpo del giocatore.
#
# Ogni arma esce in un FBX suo, con un oggetto per materiale ("acciaio",
# "ferro", "cuoio", "legno", "corteccia", "corda", "pietra"): i materiali li fa
# GiocatoreBuilder dal nome, come StruttureBuilder. Le UV sono in metri diviso
# la grandezza di una ripetizione della texture (TEX).
#
# Convenzione, uguale per tutte (Blender, prima dell'esportazione):
#   origine   il centro della presa (dove sta il pugno; per lo scudo la
#             maniglia dietro);
#   +Z        verso la punta (la lama, la cima del bastone e dell'arco; per lo
#             scudo l'alto, lungo le assi);
#   +X        il davanti: il filo della lama, la pancia dell'arco (la corda e'
#             dietro, a -X), la faccia dipinta dello scudo.
# Due vuoti, "punta" (0,0,1) e "fronte" (1,0,0), portano questa convenzione
# fino a Unity, qualunque cosa facciano gli assi dell'FBX.
#
# Misure: spada di ferro lunga 1 m (lama 0,78), spada di pietra 0,85 (lama di
# legno con schegge di selce sui fili), lance 1,9-2,3 m impugnate a 0,85-0,9
# m dal calcio, bastone 1,7 m, arco 1,5 m, scudo 0,76 m di diametro.
#
# Uso: blender -b --python armi_gioco.py -- <cartella di uscita>
# es.  ... -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Armi
import bpy, bmesh, sys, os, math, random
from mathutils import Vector, Matrix, noise

uscita = sys.argv[sys.argv.index("--") + 1]
os.makedirs(uscita, exist_ok=True)

# Metri coperti da una ripetizione della texture.
TEX = {"acciaio": 0.3, "ferro": 0.3, "cuoio": 0.2, "legno": 0.6, "corteccia": 0.5, "corda": 0.08,
       "pietra": 0.25}


class Pezzi:
    """Un bmesh per materiale; alla fine diventano oggetti col nome del materiale."""

    def __init__(self):
        self.bm = {}

    def di(self, mat):
        if mat not in self.bm:
            b = bmesh.new()
            b.loops.layers.uv.new("UVMap")
            self.bm[mat] = b
        return self.bm[mat]

    def aggiungi(self, mat, t):
        me = bpy.data.meshes.new("tmp")
        t.to_mesh(me)
        t.free()
        self.di(mat).from_mesh(me)
        bpy.data.meshes.remove(me)

    def oggetti(self, nome):
        fatti = []
        for mat, b in self.bm.items():
            # cucito prima del ricalcolo delle normali, se no ogni faccia e'
            # un'isola e il verso viene a caso (README della grafica)
            bmesh.ops.remove_doubles(b, verts=b.verts, dist=1e-6)
            bmesh.ops.recalc_face_normals(b, faces=b.faces)
            me = bpy.data.meshes.new(nome + "_" + mat)
            b.to_mesh(me)
            b.free()
            o = bpy.data.objects.new(mat, me)
            bpy.context.collection.objects.link(o)
            fatti.append(o)
        return fatti


def cornice(tangente, su=Vector((1, 0, 0))):
    """Due assi perpendicolari alla tangente, il primo il piu' vicino a 'su'."""
    t = tangente.normalized()
    a = su - t * su.dot(t)
    if a.length < 1e-4:
        a = Vector((0, 1, 0)) - t * t.y
    a.normalize()
    return a, t.cross(a)


def tubo(pz, mat, centri, raggi, lati=10, chiudi0=True, chiudi1=True, schiaccia=(1.0, 1.0), anello=False,
         su=Vector((1, 0, 0)), storto=None):
    """Un tubo lungo una linea di centri, coi suoi raggi (0: si chiude in un
    punto). schiaccia: la sezione e' un'ellisse (lungo 'su', di traverso).
    anello: la linea si chiude su se' stessa (il bordo dello scudo).
    storto(k, i): un fattore sul raggio per i nodi del bastone."""
    T = TEX[mat]
    b = bmesh.new()
    uv = b.loops.layers.uv.new("UVMap")
    n = len(centri)
    lun = [0.0]
    for k in range(1, n):
        lun.append(lun[-1] + (centri[k] - centri[k - 1]).length)
    giri = []
    for k in range(n):
        if anello:
            tg = centri[(k + 1) % n] - centri[k - 1]
        else:
            tg = centri[min(k + 1, n - 1)] - centri[max(k - 1, 0)]
        a, c = cornice(tg, su)
        r = raggi[k]
        if r <= 1e-6:
            giri.append([b.verts.new(centri[k])] * lati)
            continue
        g = []
        for i in range(lati):
            ang = 2 * math.pi * i / lati
            f = storto(k, i) if storto else 1.0
            g.append(b.verts.new(centri[k] + (a * math.cos(ang) * schiaccia[0] + c * math.sin(ang) * schiaccia[1]) * r * f))
        giri.append(g)
    circ = 2 * math.pi * max(raggi)
    passi = n if anello else n - 1
    for k in range(passi):
        g0, g1 = giri[k], giri[(k + 1) % n]
        v0, v1 = lun[k], (lun[k + 1] if k + 1 < n else lun[-1] + (centri[0] - centri[-1]).length)
        for i in range(lati):
            j = (i + 1) % lati
            vs = [g0[i], g0[j], g1[j], g1[i]]
            if len(set(vs)) < 3:
                continue
            if len(set(vs)) == 3:
                vs = list(dict.fromkeys(vs))
            f = b.faces.new(vs)
            f.smooth = True
            u0, u1 = circ * i / lati / T, circ * (i + 1) / lati / T
            uvs = {g0[i]: (u0, v0), g0[j]: (u1, v0), g1[j]: (u1, v1), g1[i]: (u0, v1)}
            for lp in f.loops:
                u, v = uvs[lp.vert]
                lp[uv].uv = (u, v / T)
    if not anello:
        for g, ok in ((giri[0], chiudi0), (giri[-1], chiudi1)):
            if not ok or len(set(g)) < 3:
                continue
            f = b.faces.new(g)
            f.smooth = False
            for lp in f.loops:
                co = lp.vert.co
                lp[uv].uv = (co.x / T + 0.3, (co.y + co.z) / T + 0.6)
    pz.aggiungi(mat, b)


def lama(pz, mat, sezioni, y0=0.0):
    """Una lama a losanga: sezioni (z, larghezza lungo X, spessore lungo Y,
    spostamento in X). L'ultima con larghezza 0 e' la punta."""
    T = TEX[mat]
    b = bmesh.new()
    uv = b.loops.layers.uv.new("UVMap")
    anelli = []
    for z, w, t, dx in sezioni:
        if w <= 0:
            anelli.append([b.verts.new((dx, y0, z))] * 4)
        else:
            anelli.append([b.verts.new(p) for p in ((dx - w / 2, y0, z), (dx, y0 + t / 2, z),
                                                     (dx + w / 2, y0, z), (dx, y0 - t / 2, z))])
    for a, c in zip(anelli, anelli[1:]):
        for k in range(4):
            vs = list(dict.fromkeys((a[k], a[(k + 1) % 4], c[(k + 1) % 4], c[k])))
            f = b.faces.new(vs)
            f.smooth = False      # spigoli vivi: la luce corre lungo il filo
            for lp in f.loops:
                co = lp.vert.co
                lp[uv].uv = (co.x / T, co.z / T)
    f = b.faces.new(list(reversed(anelli[0])))
    pz.aggiungi(mat, b)


def ovale(pz, mat, centro, misura, rnd=None, bozze=0.0, sudd=2):
    """Un'icosfera schiacciata (pomo, umbone, scheggia, nodo)."""
    T = TEX[mat]
    rnd = rnd or random.Random(0)
    t = bmesh.new()
    uv = t.loops.layers.uv.new("UVMap")
    bmesh.ops.create_icosphere(t, subdivisions=sudd, radius=0.5)
    sf = Vector((rnd.random() * 9, rnd.random() * 9, rnd.random() * 9))
    for v in t.verts:
        d = v.co.normalized()
        v.co = d * 0.5 * (1 + bozze * noise.noise(d * 1.7 + sf))
        v.co = Vector((v.co.x * misura[0], v.co.y * misura[1], v.co.z * misura[2])) + Vector(centro)
    t.normal_update()
    for f in t.faces:
        f.smooth = True
        n = f.normal
        asse = max(range(3), key=lambda k: abs(n[k]))
        ku, kv = [k for k in range(3) if k != asse]
        for lp in f.loops:
            lp[uv].uv = (lp.vert.co[ku] / T, lp.vert.co[kv] / T)
    pz.aggiungi(mat, t)


def blocco(pz, mat, centro, misura, smusso=0.003):
    """Una scatola smussata (l'elsa, la maniglia dello scudo)."""
    T = TEX[mat]
    t = bmesh.new()
    uv = t.loops.layers.uv.new("UVMap")
    bmesh.ops.create_cube(t, size=1.0, matrix=Matrix.Diagonal((misura[0], misura[1], misura[2], 1)))
    if smusso > 0:
        bmesh.ops.bevel(t, geom=list(t.edges), offset=smusso, segments=1, affect="EDGES", profile=0.5)
    bmesh.ops.translate(t, vec=Vector(centro), verts=t.verts)
    t.normal_update()
    for f in t.faces:
        n = f.normal
        asse = max(range(3), key=lambda k: abs(n[k]))
        ku, kv = [k for k in range(3) if k != asse]
        for lp in f.loops:
            lp[uv].uv = (lp.vert.co[ku] / T, lp.vert.co[kv] / T)
    pz.aggiungi(mat, t)


def dritto(z0, z1, n):
    return [Vector((0, 0, z0 + (z1 - z0) * k / (n - 1))) for k in range(n)]


def fascia(pz, mat, z0, z1, r, giri=3, lati=10):
    """Una legatura: qualche giro di corda o di cuoio un po' gonfio."""
    n = giri * 2 + 1
    cs = dritto(z0, z1, n)
    rs = [r * (1.0 + (0.12 if k % 2 else 0.0)) for k in range(n)]
    tubo(pz, mat, cs, rs, lati=lati)


def esporta(nome, pz):
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    ogg = pz.oggetti(nome)
    for o in ogg:
        o.data.validate()
        o.data.update()
    vuoti = []
    for nv, p in (("punta", (0, 0, 1)), ("fronte", (1, 0, 0))):
        e = bpy.data.objects.new(nv, None)
        e.location = p
        bpy.context.collection.objects.link(e)
        vuoti.append(e)
    bpy.ops.object.select_all(action="DESELECT")
    for o in ogg + vuoti:
        o.select_set(True)
    bpy.context.view_layer.objects.active = ogg[0]
    fbx = os.path.join(uscita, nome + ".fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, path_mode="STRIP",
                             embed_textures=False, mesh_smooth_type="FACE",
                             apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True, object_types={"MESH", "EMPTY"})
    tri = {o.name: sum(len(p.vertices) - 2 for p in o.data.polygons) for o in ogg}
    zs = [(o.matrix_world @ v.co).z for o in ogg for v in o.data.vertices]
    print("ARMA", nome, "triangoli", sum(tri.values()), tri, "da z %.2f a %.2f" % (min(zs), max(zs)))


# ------------------------------------------------------------------ spade
def spada_ferro():
    """La spada di armi.py, piu' rifinita: lama a losanga con lo sguscio, elsa
    dritta, impugnatura fasciata di cuoio, pomo a disco."""
    pz = Pezzi()
    L = 0.78
    sez = []
    for z in (0.0, 0.2, 0.4, 0.6, 0.7, 0.75):
        w = 0.05 + (0.032 - 0.05) * (z / 0.7) if z <= 0.7 else 0.032 * (L - z) / (L - 0.7)
        sez.append((0.1 + z, w, 0.007 - 0.002 * z / L, 0.0))
    sez.append((0.1 + L, 0.0, 0.0, 0.0))
    lama(pz, "acciaio", sez)
    blocco(pz, "ferro", (0, 0, 0.09), (0.2, 0.024, 0.022), smusso=0.006)
    tubo(pz, "cuoio", dritto(-0.075, 0.078, 6), [0.0145, 0.016, 0.0165, 0.0165, 0.016, 0.0145], lati=10)
    ovale(pz, "ferro", (0, 0, -0.095), (0.052, 0.032, 0.046))
    esporta("spada_ferro", pz)


def spada_pietra():
    """La spada di pietra: una pala di legno duro con schegge di selce
    incastrate nei due fili, legata con la corda sopra l'impugnatura."""
    pz = Pezzi()
    rnd = random.Random(5)
    L = 0.6
    sez = [(0.1 + z, 0.064 - 0.016 * z / L, 0.016 - 0.004 * z / L, 0.0) for z in (0.0, 0.2, 0.4, L)]
    sez.append((0.1 + L + 0.06, 0.0, 0.0, 0.0))
    lama(pz, "legno", sez)
    # le schegge: sassolini piatti e taglienti lungo i due fili
    z = 0.14
    while z < 0.1 + L - 0.02:
        w = (0.064 - 0.016 * (z - 0.1) / L) / 2
        for lato in (-1, 1):
            ovale(pz, "pietra", (lato * (w + 0.004), 0, z + rnd.uniform(-0.006, 0.006)),
                  (rnd.uniform(0.024, 0.03), 0.007, rnd.uniform(0.03, 0.04)), rnd, bozze=0.35, sudd=1)
        z += 0.055
    fascia(pz, "corda", 0.07, 0.13, 0.024, giri=3)
    tubo(pz, "cuoio", dritto(-0.08, 0.075, 5), [0.016, 0.0175, 0.0175, 0.0175, 0.016], lati=10)
    ovale(pz, "legno", (0, 0, -0.095), (0.042, 0.036, 0.04))
    esporta("spada_pietra", pz)


# ------------------------------------------------------------------ lance
def lancia_legno():
    """La lancia di legno: un'asta con la punta indurita al fuoco e una
    legatura sotto la punta. Si impugna a 0,85 m dal calcio."""
    pz = Pezzi()
    z0, z1 = -0.85, 1.05
    cs = dritto(z0, z1 - 0.2, 6) + [Vector((0, 0, z1 - 0.1)), Vector((0, 0, z1 - 0.03)), Vector((0, 0, z1))]
    rs = [0.016, 0.017, 0.0175, 0.0175, 0.017, 0.0165, 0.011, 0.004, 0.0]
    tubo(pz, "legno", cs, rs, lati=10)
    fascia(pz, "corda", z1 - 0.3, z1 - 0.24, 0.018, giri=3)
    fascia(pz, "cuoio", -0.08, 0.08, 0.0185, giri=4)
    esporta("lancia_legno", pz)


def lancia_ferro():
    """La lancia di ferro: asta piu' lunga, gorbia di ferro e punta a foglia
    d'acciaio, puntale di ferro al calcio."""
    pz = Pezzi()
    z0, z1 = -0.9, 1.0
    tubo(pz, "legno", dritto(z0, z1, 7), [0.0165, 0.0175, 0.018, 0.018, 0.0178, 0.0172, 0.0165], lati=10)
    tubo(pz, "ferro", dritto(z1 - 0.03, z1 + 0.12, 4), [0.0185, 0.017, 0.014, 0.011], lati=10)
    sez = [(z1 + 0.12, 0.022, 0.012, 0.0), (z1 + 0.18, 0.056, 0.01, 0.0), (z1 + 0.27, 0.05, 0.008, 0.0),
           (z1 + 0.38, 0.022, 0.006, 0.0), (z1 + 0.44, 0.0, 0.0, 0.0)]
    lama(pz, "acciaio", sez)
    tubo(pz, "ferro", dritto(z0 - 0.06, z0 + 0.03, 3), [0.006, 0.016, 0.0185], lati=10, chiudi0=False)
    fascia(pz, "cuoio", -0.08, 0.08, 0.019, giri=4)
    esporta("lancia_ferro", pz)


# ------------------------------------------------------------------ bastone
def bastone():
    """Il bastone: un ramo nodoso con la corteccia, un nodo in cima e la
    presa fasciata di corda. Si impugna a 0,95 m da terra."""
    pz = Pezzi()
    rnd = random.Random(23)
    z0, z1 = -0.95, 0.72
    n = 12
    cs, rs = [], []
    for k in range(n):
        t = k / (n - 1)
        z = z0 + (z1 - z0) * t
        # un poco storto, come un ramo vero
        cs.append(Vector((0.012 * math.sin(t * 5.1 + 0.4), 0.01 * math.sin(t * 3.3 + 1.2), z)))
        rs.append(0.017 + 0.006 * t + 0.002 * math.sin(t * 17))
    sf = rnd.random() * 9

    def nodi(k, i):
        return 1.0 + 0.1 * noise.noise(Vector((k * 0.7, i * 0.9, sf)))

    tubo(pz, "corteccia", cs, rs, lati=9, storto=nodi)
    ovale(pz, "corteccia", cs[-1] + Vector((0, 0, 0.04)), (0.075, 0.068, 0.1), rnd, bozze=0.3)
    fascia(pz, "corda", -0.09, 0.09, 0.02, giri=5)
    fascia(pz, "corda", z1 - 0.1, z1 - 0.05, 0.024, giri=2)
    esporta("bastone", pz)


# ------------------------------------------------------------------ arco
def arco():
    """L'arco lungo, montato: flettenti che si stringono e piegano indietro
    verso la corda (a -X), presa di cuoio al centro, corda tesa fra le punte."""
    pz = Pezzi()
    H = 0.75
    n = 9
    piega = 0.15
    for lato in (1, -1):
        cs, rs = [], []
        for k in range(n):
            t = k / (n - 1)
            z = lato * H * t
            cs.append(Vector((-piega * t * t, 0, z)))
            rs.append(0.02 - 0.012 * t)
        tubo(pz, "legno", cs, rs, lati=8, schiaccia=(0.75, 1.15), chiudi0=False)
        # cocca: un ingrossamento di corno dove si aggancia la corda
        tubo(pz, "cuoio", [cs[-2] * 0.3 + cs[-1] * 0.7, cs[-1] + Vector((0, 0, 0.015 * lato))], [0.0105, 0.007], lati=8)
    fascia(pz, "cuoio", -0.075, 0.075, 0.0235, giri=4)
    ca, cb = Vector((-piega, 0, -H)), Vector((-piega, 0, H))
    tubo(pz, "corda", [ca, (ca + cb) / 2, cb], [0.0022, 0.0022, 0.0022], lati=5, su=Vector((0, 1, 0)))
    esporta("arco", pz)


# ------------------------------------------------------------------ scudo
def scudo():
    """Lo scudo tondo di armi.py rifatto sulla convenzione: faccia di assi
    verso +X (assi lungo Z), bordo e umbone di ferro, maniglia di cuoio
    dietro, nell'origine."""
    pz = Pezzi()
    R, sp = 0.38, 0.022
    xf = 0.05            # la faccia sta davanti alla maniglia
    n = 40
    # il disco: un tubo cortissimo lungo X, coi due tappi; UV in piano (Y, Z)
    T = TEX["legno"]
    b = bmesh.new()
    uv = b.loops.layers.uv.new("UVMap")
    giri = []
    for x in (xf - sp, xf):
        giri.append([b.verts.new((x, R * math.cos(2 * math.pi * i / n), R * math.sin(2 * math.pi * i / n)))
                     for i in range(n)])
    for i in range(n):
        j = (i + 1) % n
        f = b.faces.new((giri[0][i], giri[0][j], giri[1][j], giri[1][i]))
        f.smooth = True
    b.faces.new(giri[1])
    b.faces.new(list(reversed(giri[0])))
    for f in b.faces:
        for lp in f.loops:
            co = lp.vert.co
            lp[uv].uv = (co.y / T + 0.5, co.z / T + 0.5)
    pz.aggiungi("legno", b)
    # il bordo di ferro, un anello intorno
    cerchio = [Vector((xf - sp / 2, R * math.cos(2 * math.pi * i / n), R * math.sin(2 * math.pi * i / n)))
               for i in range(n)]
    tubo(pz, "ferro", cerchio, [0.015] * n, lati=8, anello=True)
    # l'umbone al centro della faccia
    ovale(pz, "ferro", (xf, 0, 0), (0.09, 0.16, 0.16))
    # la maniglia dietro, verticale, col suo ponte
    blocco(pz, "cuoio", (0, 0, 0), (0.026, 0.03, 0.14), smusso=0.006)
    for zz in (-0.07, 0.07):
        blocco(pz, "ferro", (xf / 2 - sp / 2 + 0.002, 0, zz), (xf - sp + 0.006, 0.028, 0.02), smusso=0.004)
    esporta("scudo", pz)


spada_pietra()
spada_ferro()
lancia_legno()
lancia_ferro()
bastone()
arco()
scudo()
print("ARMI fatte in", uscita)
