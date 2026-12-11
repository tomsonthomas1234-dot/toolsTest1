# Le strutture di legno del gioco (backlog G7a): palizzata, banco da lavoro e
# baule, modellati qui al posto dei vecchi modelli a blocchi di
# Assets/Art/Structures. Tronchi tondi con la corteccia di Poly Haven
# (bark_brown_02), assi con wood_planks_grey, ferro e corda a tinta unita.
#
# Ogni struttura esce in un FBX suo, con un oggetto per materiale: "corteccia",
# "legno", "ferro", "corda". Le UV sono scritte qui in metri diviso la
# grandezza di una ripetizione della texture (TEX), cosi le venature seguono
# il tronco o l'asse e hanno la stessa grandezza su tutti i pezzi. I materiali
# li fa StruttureBuilder.cs in Unity, dal nome dell'oggetto.
#
# Misure (Blender: X larghezza, Y profondita, Z in alto; il davanti e' -Y):
#   palizzata  larga 2,4 m, pali da 2,2-2,6 m appuntiti (le vecchie erano
#              2,3 x 2,5: si mettono in fila una accanto all'altra);
#   banco      1,45 x 0,7 m, piano a 0,85 m, con un ceppo e un mazzuolo sopra;
#   baule      0,8 x 0,5 m, alto 0,52 col coperchio bombato, fasce di ferro.
#
# Uso: blender -b --python strutture.py -- <cartella di uscita>
# es.  ... -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Strutture
import bpy, bmesh, sys, os, math, random
from mathutils import Vector, Matrix

uscita = sys.argv[sys.argv.index("--") + 1]
os.makedirs(uscita, exist_ok=True)

# Metri coperti da una ripetizione della texture.
TEX = {"corteccia": 1.0, "legno": 1.0, "ferro": 0.5, "corda": 0.25}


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

    def oggetti(self, nome):
        fatti = []
        for mat, b in self.bm.items():
            # i pezzi fatti faccia per faccia (il coperchio) vanno cuciti, se no
            # ogni faccia e' un'isola e il verso delle normali viene a caso
            bmesh.ops.remove_doubles(b, verts=b.verts, dist=1e-5)
            bmesh.ops.recalc_face_normals(b, faces=b.faces)
            me = bpy.data.meshes.new(nome + "_" + mat)
            b.to_mesh(me)
            b.free()
            o = bpy.data.objects.new(mat, me)
            bpy.context.collection.objects.link(o)
            fatti.append(o)
        return fatti


def allinea(p0, p1):
    """Matrice che porta l'asse Z locale da p0 verso p1 (lunghezza non scalata)."""
    d = (p1 - p0).normalized()
    q = Vector((0, 0, 1)).rotation_difference(d)
    return Matrix.Translation(p0) @ q.to_matrix().to_4x4()


def tronco(pz, mat, p0, p1, r0, r1=None, lati=10, anelli=4, punta=0.0, chiudi0=False, chiudi1=True,
           rnd=None, storto=0.0, mat_taglio="legno", liscio=True):
    """Un tronco tondo da p0 a p1. punta > 0: finisce appuntito (lunghezza della
    punta compresa in p1). Le facce di taglio (tappi e punta) prendono
    mat_taglio, il legno chiaro sotto la corteccia."""
    r1 = r0 if r1 is None else r1
    rnd = rnd or random.Random(0)
    p0, p1 = Vector(p0), Vector(p1)
    L = (p1 - p0).length
    M = allinea(p0, p1)
    corpo = L - punta
    sfasa = rnd.random() * 10
    T = TEX[mat]

    b = pz.di(mat)
    uv = b.loops.layers.uv.active
    giri = []
    for k in range(anelli + 1):
        t = k / anelli
        z = corpo * t
        r = r0 + (r1 - r0) * t
        # un poco storto e non proprio tondo: e' un tronco, non un cilindro
        ox = math.sin(t * math.pi) * storto
        giro = []
        for i in range(lati):
            a = 2 * math.pi * i / lati
            rr = r * (1 + 0.06 * math.sin(a * 3 + sfasa + k))
            giro.append(b.verts.new(M @ Vector((math.cos(a) * rr + ox, math.sin(a) * rr, z))))
        giri.append((giro, z, r))
    circ = 2 * math.pi * (r0 + r1) / 2
    for k in range(anelli):
        g0, z0, _ = giri[k]
        g1, z1, _ = giri[k + 1]
        for i in range(lati):
            j = (i + 1) % lati
            f = b.faces.new((g0[i], g0[j], g1[j], g1[i]))
            f.smooth = liscio
            u0, u1 = circ * i / lati / T + sfasa, circ * (i + 1) / lati / T + sfasa
            for lp, (u, v) in zip(f.loops, ((u0, z0), (u1, z0), (u1, z1), (u0, z1))):
                lp[uv].uv = (u, v / T)

    def tappo(giro, alto, mat_t):
        bt = pz.di(mat_t)
        uvt = bt.loops.layers.uv.active
        Tt = TEX[mat_t]
        vs = [bt.verts.new(v.co) for v in giro]
        f = bt.faces.new(vs if alto else list(reversed(vs)))
        loc = [M.inverted() @ v.co for v in vs]
        for lp, c in zip(f.loops, loc if alto else list(reversed(loc))):
            lp[uvt].uv = (c.x / Tt + 0.3, c.y / Tt + 0.6)

    if chiudi0:
        tappo(giri[0][0], False, mat_taglio)
    if punta > 0:
        # la punta: facce tagliate con l'ascia, legno chiaro
        bt = pz.di(mat_taglio)
        uvt = bt.loops.layers.uv.active
        Tt = TEX[mat_taglio]
        giro, z, r = giri[-1]
        cima = M @ Vector((rnd.uniform(-0.15, 0.15) * r, rnd.uniform(-0.15, 0.15) * r, L))
        vc = bt.verts.new(cima)
        base = [bt.verts.new(v.co) for v in giro]
        for i in range(lati):
            j = (i + 1) % lati
            f = bt.faces.new((base[i], base[j], vc))
            f.smooth = False
            u0, u1 = circ * i / lati / Tt, circ * (i + 1) / lati / Tt
            for lp, (u, v) in zip(f.loops, ((u0, z), (u1, z), ((u0 + u1) / 2, L))):
                lp[uvt].uv = (u, v / Tt)
    elif chiudi1:
        tappo(giri[-1][0], True, mat_taglio)


def scatola(pz, mat, centro, misura, venatura=0, rot=None, smusso=0.006, rnd=None):
    """Una scatola (asse, piano, fascia) con gli spigoli smussati. venatura:
    0, 1, 2 = l'asse X, Y o Z locale lungo cui corrono le venature (la V della
    texture). Si fa in un bmesh a parte e poi si aggiunge a quello del materiale."""
    rnd = rnd or random.Random(0)
    T = TEX[mat]
    t = bmesh.new()
    uv = t.loops.layers.uv.new("UVMap")
    bmesh.ops.create_cube(t, size=1.0, matrix=Matrix.Diagonal((misura[0], misura[1], misura[2], 1)))
    if smusso > 0:
        bmesh.ops.bevel(t, geom=list(t.edges) + list(t.verts), offset=smusso, segments=1,
                        affect="EDGES", profile=0.5)
    du, dv = rnd.random(), rnd.random()
    for f in t.faces:
        n = f.normal
        asse = max(range(3), key=lambda k: abs(n[k]))
        piano = [k for k in range(3) if k != asse]
        if venatura in piano:
            kv = venatura
            ku = piano[0] if piano[1] == venatura else piano[1]
        else:
            ku, kv = piano
        for lp in f.loops:
            c = lp.vert.co
            lp[uv].uv = (c[ku] / T + du, c[kv] / T + dv)
        f.smooth = False
    R = rot.to_4x4() if rot is not None else Matrix.Identity(4)
    bmesh.ops.transform(t, matrix=Matrix.Translation(Vector(centro)) @ R, verts=t.verts)
    me = bpy.data.meshes.new("tmp")
    t.to_mesh(me)
    t.free()
    pz.di(mat).from_mesh(me)
    bpy.data.meshes.remove(me)


def guscio(pz, mat, centro, larghezza, raggio_y, alto, lati=8, rnd=None, venatura_x=True):
    """Mezzo cilindro schiacciato lungo X (il coperchio bombato), coi due fianchi."""
    rnd = rnd or random.Random(0)
    b = pz.di(mat)
    uv = b.loops.layers.uv.active
    T = TEX[mat]
    cx, cy, cz = centro
    x0, x1 = cx - larghezza / 2, cx + larghezza / 2
    arco = []
    for i in range(lati + 1):
        a = math.pi * i / lati
        arco.append((cy - math.cos(a) * raggio_y, cz + math.sin(a) * alto))
    lun = [0.0]
    for i in range(lati):
        lun.append(lun[-1] + math.dist(arco[i], arco[i + 1]))
    du = rnd.random()
    for i in range(lati):
        (y0, z0), (y1, z1) = arco[i], arco[i + 1]
        vs = [b.verts.new(p) for p in ((x0, y0, z0), (x1, y0, z0), (x1, y1, z1), (x0, y1, z1))]
        f = b.faces.new(vs)
        f.smooth = True
        f.normal_update()
        if f.normal.z < 0 or (f.normal.y * (y0 - cy) < 0 and abs(f.normal.z) < 0.1):
            f.normal_flip()
        for lp in f.loops:
            x = lp.vert.co.x
            s = lun[i] if (lp.vert.co.y, lp.vert.co.z) == (y0, z0) else lun[i + 1]
            lp[uv].uv = ((s / T + du, x / T) if venatura_x else (x / T, s / T))
    # il fondo, cosi il guscio e' chiuso e le normali si girano giuste
    (ya, za), (yb, zb) = arco[0], arco[-1]
    fondo = [b.verts.new(p) for p in ((x0, ya, za), (x0, yb, zb), (x1, yb, zb), (x1, ya, za))]
    b.faces.new(fondo)
    for x, dentro in ((x0, False), (x1, True)):
        vs = [b.verts.new((x, y, z)) for y, z in arco]
        f = b.faces.new(vs if dentro else list(reversed(vs)))
        f.normal_update()
        if (f.normal.x > 0) != (x > cx):
            f.normal_flip()
        for lp in f.loops:
            lp[uv].uv = (lp.vert.co.y / T + du, lp.vert.co.z / T)


def esporta(nome, pz):
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    ogg = pz.oggetti(nome)
    for o in ogg:
        o.data.validate()
        o.data.update()
    bpy.ops.object.select_all(action="DESELECT")
    for o in ogg:
        o.select_set(True)
    bpy.context.view_layer.objects.active = ogg[0]
    fbx = os.path.join(uscita, nome + ".fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, path_mode="STRIP",
                             embed_textures=False, mesh_smooth_type="FACE",
                             apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True)
    tri = {o.name: sum(len(p.vertices) - 2 for p in o.data.polygons) for o in ogg}
    print("STRUTTURA", nome, "triangoli", sum(tri.values()), tri)


# ------------------------------------------------------------------ palizzata
def palizzata():
    pz = Pezzi()
    rnd = random.Random(11)
    n, largo = 9, 2.4
    passo = largo / n
    for i in range(n):
        x = -largo / 2 + passo * (i + 0.5) + rnd.uniform(-0.015, 0.015)
        r = rnd.uniform(0.105, 0.13)
        alto = rnd.uniform(2.2, 2.6)
        pieg = rnd.uniform(-0.03, 0.03)
        tronco(pz, "corteccia", (x, rnd.uniform(-0.02, 0.02), -0.25), (x + pieg, rnd.uniform(-0.02, 0.02), alto),
               r, r * 0.92, lati=10, anelli=4, punta=rnd.uniform(0.28, 0.38), rnd=rnd, storto=rnd.uniform(-0.02, 0.02))
        # legature di corda all'altezza delle traverse
        for zc in (0.62, 1.72):
            tronco(pz, "corda", (x, 0, zc - 0.035), (x, 0, zc + 0.035), r + 0.012, lati=10, anelli=1,
                   chiudi1=False, rnd=rnd)
    # due traverse dietro (+Y), tronchi sottili un poco storti
    for zc in (0.62, 1.72):
        y = 0.16
        tronco(pz, "corteccia", (-largo / 2 - 0.02, y, zc + rnd.uniform(-0.02, 0.02)),
               (largo / 2 + 0.02, y, zc + rnd.uniform(-0.02, 0.02)), 0.055, 0.05, lati=8, anelli=6,
               chiudi0=True, rnd=rnd, storto=0.015)
    esporta("palizzata", pz)


# ------------------------------------------------------------------ banco
def banco():
    pz = Pezzi()
    rnd = random.Random(23)
    alto, lx, ly = 0.85, 1.45, 0.7
    sp = 0.07
    # piano: due assi spesse, le venature lungo X
    for y in (-0.172, 0.172):
        scatola(pz, "legno", (rnd.uniform(-0.01, 0.01), y, alto - sp / 2), (lx, 0.338, sp), venatura=0, rnd=rnd)
    # gambe: tronchi un poco aperti verso il basso
    for sx in (-1, 1):
        for sy in (-1, 1):
            tronco(pz, "corteccia", (sx * 0.62, sy * 0.27, -0.04), (sx * 0.58, sy * 0.24, alto - sp),
                   0.058, 0.052, lati=9, anelli=3, chiudi0=False, chiudi1=False, rnd=rnd, storto=0.01)
    # traverse basse e ripiano
    zt = 0.22
    for sy in (-1, 1):
        tronco(pz, "corteccia", (-0.66, sy * 0.262, zt), (0.66, sy * 0.262, zt), 0.035, lati=8, anelli=4,
               chiudi0=True, rnd=rnd, storto=0.01)
    for sx in (-1, 1):
        tronco(pz, "corteccia", (sx * 0.605, -0.32, zt + 0.06), (sx * 0.605, 0.32, zt + 0.06), 0.032, lati=8,
               anelli=2, chiudi0=True, rnd=rnd)
    scatola(pz, "legno", (0, 0, zt + 0.035 + 0.015), (1.12, 0.5, 0.03), venatura=0, rnd=rnd)
    # sopra: un ceppo coricato e un mazzuolo
    tronco(pz, "corteccia", (-0.42, -0.14, alto + 0.09), (-0.42, 0.2, alto + 0.09), 0.09, lati=10, anelli=2,
           chiudi0=True, rnd=rnd)
    tronco(pz, "legno", (0.05, -0.12, alto + 0.02), (0.38, -0.05, alto + 0.02), 0.017, lati=6, anelli=1,
           chiudi0=True, rnd=rnd, liscio=True)
    tronco(pz, "corteccia", (0.43, -0.13, alto + 0.05), (0.39, 0.03, alto + 0.05), 0.05, lati=9, anelli=1,
           chiudi0=True, rnd=rnd)
    # due assi corte appoggiate sul ripiano
    for k in range(2):
        scatola(pz, "legno", (0.15 + k * 0.03, 0.02 - k * 0.09, zt + 0.065 + 0.02 + k * 0.03), (0.7, 0.12, 0.025),
                venatura=0, rot=Matrix.Rotation(math.radians(8 - k * 14), 3, "Z"), rnd=rnd)
    esporta("banco", pz)


# ------------------------------------------------------------------ baule
def baule():
    pz = Pezzi()
    rnd = random.Random(37)
    lx, ly = 0.8, 0.5
    z0, z1 = 0.035, 0.38          # corpo
    # piedini
    for sx in (-1, 1):
        for sy in (-1, 1):
            scatola(pz, "legno", (sx * (lx / 2 - 0.06), sy * (ly / 2 - 0.06), z0 / 2), (0.09, 0.09, z0),
                    venatura=2, rnd=rnd)
    # corpo: tre assi per lato, orizzontali (venature lungo X)
    altezza = z1 - z0
    for k in range(3):
        h = altezza / 3
        zc = z0 + h * (k + 0.5)
        scatola(pz, "legno", (0, 0, zc), (lx, ly, h - 0.004), venatura=0, rnd=rnd, smusso=0.008)
    # coperchio bombato
    guscio(pz, "legno", (0, 0, z1), lx, ly / 2, 0.15, lati=8, rnd=rnd)
    # fasce di ferro: sul corpo e sul coperchio
    for x in (-0.27, 0.27):
        scatola(pz, "ferro", (x, 0, (z0 + z1) / 2), (0.045, ly + 0.014, altezza + 0.008), venatura=1, smusso=0.003)
        guscio(pz, "ferro", (x, 0, z1), 0.045, ly / 2 + 0.008, 0.158, lati=8)
    # bordo di ferro fra corpo e coperchio
    scatola(pz, "ferro", (0, 0, z1 - 0.012), (lx + 0.012, ly + 0.012, 0.028), venatura=0, smusso=0.003)
    # serratura davanti (-Y) e maniglie sui fianchi
    scatola(pz, "ferro", (0, -ly / 2 - 0.012, z1 - 0.02), (0.11, 0.014, 0.13), venatura=2, smusso=0.004)
    scatola(pz, "ferro", (0, -ly / 2 - 0.02, z1 - 0.045), (0.03, 0.01, 0.03), venatura=2, smusso=0.002)
    for sx in (-1, 1):
        x = sx * (lx / 2 + 0.01)
        for dy in (-0.06, 0.06):
            scatola(pz, "ferro", (x, dy, 0.27), (0.02, 0.02, 0.05), venatura=2, smusso=0.002)
        tronco(pz, "ferro", (x + sx * 0.02, -0.075, 0.25), (x + sx * 0.02, 0.075, 0.25), 0.011, lati=6, anelli=1,
               chiudi0=True, mat_taglio="ferro")
    esporta("baule", pz)


palizzata()
banco()
baule()
print("STRUTTURE fatte in", uscita)
