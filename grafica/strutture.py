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
#   falo'      (G9d4) cerchio di sassi largo 1,1 m, cenere, brace e cinque
#              ciocchi a stella, alto 0,3 m.
#
# Uso: blender -b --python strutture.py -- <cartella di uscita> [nomi...]
# es.  ... -- C:\precursori\asset-esterni\unity\ProvaStile\Generati\Strutture
#      ... -- <stessa cartella> falo      (solo il falo')
import bpy, bmesh, sys, os, math, random
from mathutils import Vector, Matrix, noise

uscita = sys.argv[sys.argv.index("--") + 1]
os.makedirs(uscita, exist_ok=True)

# Metri coperti da una ripetizione della texture. pietra, terra, fuliggine,
# brace, foglia e cavolo sono di G7b (fornace e orto).
TEX = {"corteccia": 1.0, "legno": 1.0, "ferro": 0.5, "corda": 0.25,
       "pietra": 1.4, "terra": 1.5, "fuliggine": 1.0, "brace": 1.0, "foglia": 1.0, "cavolo": 0.5}


class Pezzi:
    """Un bmesh per materiale; alla fine diventano oggetti col nome del materiale.
    I materiali in 'fissi' tengono le normali come le ha messe chi li ha fatti
    (foglie verso l'alto, camera della fornace verso dentro): il ricalcolo le
    girerebbe a caso, perche' sono superfici aperte."""

    def __init__(self, fissi=()):
        self.bm = {}
        self.fissi = set(fissi)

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
            if mat not in self.fissi:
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


def sasso(pz, mat, centro, misura, rnd, sudd=2, bozze=0.18):
    """Un sasso tondo e bitorzoluto (icosfera deformata), con le UV proiettate
    in metri sul piano piu' vicino a ogni faccia."""
    T = TEX[mat]
    t = bmesh.new()
    uv = t.loops.layers.uv.new("UVMap")
    bmesh.ops.create_icosphere(t, subdivisions=sudd, radius=0.5)
    sf = Vector((rnd.random() * 9, rnd.random() * 9, rnd.random() * 9))
    for v in t.verts:
        d = v.co.normalized()
        v.co = d * 0.5 * (1 + bozze * noise.noise(d * 1.7 + sf))
        v.co = Vector((v.co.x * misura[0], v.co.y * misura[1], v.co.z * misura[2]))
    giro = Matrix.Rotation(rnd.uniform(0, 2 * math.pi), 4, "Z")
    bmesh.ops.transform(t, matrix=Matrix.Translation(Vector(centro)) @ giro, verts=t.verts)
    t.normal_update()
    du, dv = rnd.random(), rnd.random()
    for f in t.faces:
        f.smooth = True
        n = f.normal
        asse = max(range(3), key=lambda k: abs(n[k]))
        ku, kv = [k for k in range(3) if k != asse]
        for lp in f.loops:
            lp[uv].uv = (lp.vert.co[ku] / T + du, lp.vert.co[kv] / T + dv)
    me = bpy.data.meshes.new("tmp")
    t.to_mesh(me)
    t.free()
    pz.di(mat).from_mesh(me)
    bpy.data.meshes.remove(me)


# ------------------------------------------------------------------ fornace
def fornace():
    """Fornace di pietra a cupola (G7b): pietre a secco col camino in cima, la
    bocca davanti (-Y) con la camera annerita dentro e la brace accesa sul
    fondo, due ciocchi che escono dalla bocca, sassi grossi attorno alla base
    e una catasta di legna di fianco. Larga 1,3 m, alta 1,3 col camino."""
    pz = Pezzi(fissi={"fuliggine", "brace"})
    rnd = random.Random(53)
    N = 18                                  # lati: 20 gradi l'uno
    # profilo (altezza, raggio) dal suolo alla bocca del camino
    profilo = [(0.0, 0.64), (0.12, 0.65), (0.3, 0.63), (0.5, 0.57), (0.66, 0.48), (0.8, 0.37),
               (0.9, 0.27), (0.97, 0.21), (1.15, 0.19), (1.3, 0.2)]
    BOCCA_K = 3                             # la bocca va dal suolo al quarto anello (0,5 m)
    BOCCA_I = (0, 1)                        # due spicchi davanti: 40 gradi, 0,43 m
    DENTRO = 0.6                            # la camera dentro, in parte del raggio
    T = TEX["pietra"]
    ang = [-math.pi / 2 + (i - 1) * 2 * math.pi / N for i in range(N)]

    def bozza(a, z, r):
        # pietre a secco: il muro esce e rientra un poco, come pietre messe a mano
        p = Vector((math.cos(a), math.sin(a), z * 1.3)) * 3.2
        return r * (1 + 0.05 * noise.noise(p) + 0.025 * noise.noise(p * 2.7))

    b = pz.di("pietra")
    uv = b.loops.layers.uv.active
    fuori, dentro = [], []
    for k, (z, r) in enumerate(profilo):
        fuori.append([b.verts.new((math.cos(a) * bozza(a, z, r), math.sin(a) * bozza(a, z, r), z)) for a in ang])
        if k <= BOCCA_K:
            dentro.append([b.verts.new((math.cos(a) * r * DENTRO, math.sin(a) * r * DENTRO, z))
                           if i in (0, 1, 2) else None for i, a in enumerate(ang)])
    lun = [0.0]
    for k in range(len(profilo) - 1):
        (z0, r0), (z1, r1) = profilo[k], profilo[k + 1]
        lun.append(lun[-1] + math.hypot(z1 - z0, r1 - r0))

    def quad(vs, uvs):
        f = b.faces.new(vs)
        f.smooth = True
        for lp, c in zip(f.loops, uvs):
            lp[uv].uv = c
        return f

    # il muro, senza gli spicchi della bocca
    for k in range(len(profilo) - 1):
        r_med = (profilo[k][1] + profilo[k + 1][1]) / 2
        for i in range(N):
            if k < BOCCA_K and i in BOCCA_I:
                continue
            j = (i + 1) % N
            u0 = 2 * math.pi * r_med * i / N / T
            u1 = 2 * math.pi * r_med * (i + 1) / N / T
            quad((fuori[k][i], fuori[k][j], fuori[k + 1][j], fuori[k + 1][i]),
                 ((u0, lun[k] / T), (u1, lun[k] / T), (u1, lun[k + 1] / T), (u0, lun[k + 1] / T)))
    # gli stipiti e l'architrave della bocca: lo spessore del muro
    for i in (0, 2):
        for k in range(BOCCA_K):
            vs = (fuori[k][i], fuori[k + 1][i], dentro[k + 1][i], dentro[k][i])
            quad(vs if i == 0 else tuple(reversed(vs)),
                 tuple((p.co.y / T, p.co.z / T) for p in (vs if i == 0 else tuple(reversed(vs)))))
    for i in BOCCA_I:
        vs = (fuori[BOCCA_K][i], dentro[BOCCA_K][i], dentro[BOCCA_K][i + 1], fuori[BOCCA_K][i + 1])
        quad(vs, tuple((p.co.x / T, p.co.y / T) for p in vs))
    # l'orlo del camino: dal fuori a un dentro piu' stretto, che scende un poco
    zc, rc = profilo[-1]
    orlo = [b.verts.new((math.cos(a) * rc * 0.62, math.sin(a) * rc * 0.62, zc - 0.03)) for a in ang]
    for i in range(N):
        j = (i + 1) % N
        quad((fuori[-1][i], fuori[-1][j], orlo[j], orlo[i]),
             tuple((p.co.x / T, p.co.y / T) for p in (fuori[-1][i], fuori[-1][j], orlo[j], orlo[i])))

    # la camera dentro e la gola del camino, annerite: si vedono dalla bocca e
    # da sopra. Normali verso l'interno (materiale a due facce in Unity).
    bf = pz.di("fuliggine")
    uvf = bf.loops.layers.uv.active
    camera = [(0.0, 0.64 * DENTRO), (0.3, 0.63 * DENTRO), (0.5, 0.57 * DENTRO), (0.62, 0.3), (0.7, 0.14),
              (zc - 0.03, rc * 0.62)]
    giri = [[bf.verts.new((math.cos(a) * r, math.sin(a) * r, z)) for a in ang] for z, r in camera]
    for k in range(len(camera) - 1):
        for i in range(N):
            if k < 2 and i in BOCCA_I:
                continue
            j = (i + 1) % N
            f = bf.faces.new((giri[k][i], giri[k + 1][i], giri[k + 1][j], giri[k][j]))
            f.smooth = True
            f.normal_update()
            centro = f.calc_center_median()
            if f.normal.dot(Vector((centro.x, centro.y, 0))) > 0:
                f.normal_flip()
            for lp in f.loops:
                lp[uvf].uv = (lp.vert.co.x, lp.vert.co.z)
    # la brace sul fondo, un disco che brilla, e qualche tizzone
    bb = pz.di("brace")
    uvb = bb.loops.layers.uv.active
    rb = 0.64 * DENTRO * 0.97
    cen = bb.verts.new((0, 0, 0.03))
    bordo = [bb.verts.new((math.cos(a) * rb, math.sin(a) * rb, 0.01)) for a in ang]
    for i in range(N):
        f = bb.faces.new((cen, bordo[i], bordo[(i + 1) % N]))
        f.normal_update()
        if f.normal.z < 0:
            f.normal_flip()
        for lp in f.loops:
            lp[uvb].uv = (lp.vert.co.x, lp.vert.co.y)
    for k in range(5):
        a, d = rnd.uniform(0, 2 * math.pi), rnd.uniform(0, 0.22)
        sasso(pz, "brace", (math.cos(a) * d, math.sin(a) * d + 0.03, 0.04), (0.09, 0.07, 0.05), rnd, sudd=1)
    # due ciocchi che bruciano: dentro la camera, la coda fuori dalla bocca
    for dx, a in ((-0.06, 0.12), (0.07, -0.18)):
        tronco(pz, "corteccia", (dx + math.sin(a) * 0.3, -0.05, 0.07), (dx - math.sin(a) * 0.55, -0.84, 0.12),
               0.045, 0.04, lati=7, anelli=2, chiudi0=False, chiudi1=True, rnd=rnd, storto=0.01)

    # sassi grossi attorno alla base: la fornace sta piantata in terra
    for i in range(N):
        if i in (0, 1, 2) or rnd.random() < 0.35:
            continue
        a = ang[i] + rnd.uniform(-0.1, 0.1)
        r = 0.66 + rnd.uniform(-0.02, 0.04)
        s = rnd.uniform(0.17, 0.26)
        sasso(pz, "pietra", (math.cos(a) * r, math.sin(a) * r, s * 0.25), (s, s * 0.9, s * 0.65), rnd)
    # due pietre piatte sopra la bocca, l'architrave che si vede
    for dx in (-0.12, 0.13):
        sasso(pz, "pietra", (dx, -0.585, 0.54), (0.24, 0.14, 0.1), rnd, bozze=0.1)

    # una catasta di legna sul fianco destro (+X)
    for fila, n in ((0, 3), (1, 2)):
        for c in range(n):
            y = -0.14 + c * 0.13 + fila * 0.065
            z = 0.06 + fila * 0.11
            tronco(pz, "corteccia", (0.7, y, z), (1.05, y + rnd.uniform(-0.02, 0.02), z + 0.005),
                   0.055, lati=8, anelli=1, chiudi0=True, rnd=rnd)
    esporta("fornace", pz)


# ------------------------------------------------------------------ orto
ORTO_X, ORTO_Y = 2.0, 1.2        # fuori tutto, coi tronchetti del bordo
FILARI = 3                       # tre porche lungo il lato lungo
PIANTE = 6                       # piante per porca


def terra_dell_orto(pz, rnd):
    """La terra lavorata dentro il bordo: tre porche rialzate lungo X con i
    solchi in mezzo, un poco irregolari."""
    b = pz.di("terra")
    uv = b.loops.layers.uv.active
    T = TEX["terra"]
    lx, ly = ORTO_X - 0.2, ORTO_Y - 0.2
    nx, ny = 28, 18
    righe = []
    for j in range(ny + 1):
        y = -ly / 2 + ly * j / ny
        riga = []
        for i in range(nx + 1):
            x = -lx / 2 + lx * i / nx
            onda = 0.5 + 0.5 * math.cos((y / ly + 0.5) * FILARI * 2 * math.pi - math.pi)
            z = 0.05 + 0.065 * onda ** 0.8 + 0.012 * noise.noise(Vector((x * 3, y * 3, 0.7)))
            # verso il bordo la terra scende sotto i tronchetti
            bordo = min(x + lx / 2, lx / 2 - x, y + ly / 2, ly / 2 - y)
            if bordo < 0.06:
                z = min(z, 0.03 + bordo)
            riga.append(b.verts.new((x, y, z)))
        righe.append(riga)
    for j in range(ny):
        for i in range(nx):
            f = b.faces.new((righe[j][i], righe[j][i + 1], righe[j + 1][i + 1], righe[j + 1][i]))
            f.smooth = True
            for lp in f.loops:
                lp[uv].uv = (lp.vert.co.x / T + 0.2, lp.vert.co.y / T + 0.4)


def bordo_dell_orto(pz, rnd):
    """Quattro tronchetti coricati, i lunghi che sporgono agli angoli, e
    quattro paletti piantati agli angoli che li tengono."""
    r = 0.07
    hx, hy = ORTO_X / 2 - r, ORTO_Y / 2 - r
    for s in (-1, 1):
        tronco(pz, "corteccia", (-ORTO_X / 2 + 0.01, s * hy, r * 0.8), (ORTO_X / 2 - 0.01, s * hy + rnd.uniform(-0.01, 0.01), r * 0.8),
               r, r * 0.9, lati=9, anelli=4, chiudi0=True, rnd=rnd, storto=0.015)
        tronco(pz, "corteccia", (s * hx, -hy + r, r * 0.75), (s * hx + rnd.uniform(-0.01, 0.01), hy - r, r * 0.75),
               r * 0.9, r * 0.85, lati=9, anelli=3, chiudi0=True, rnd=rnd, storto=0.01)
    for sx in (-1, 1):
        for sy in (-1, 1):
            x, y = sx * (hx - 0.13), sy * (hy + r + 0.03)
            tronco(pz, "corteccia", (x, y, -0.1), (x, y, 0.24), 0.03, lati=7, anelli=1, punta=0.0, chiudi1=True,
                   rnd=rnd)


def foglia(pz, mat, base, angolo, lun, larg, alza, piega, rnd):
    """Una foglia: rombo piegato lungo la nervatura (4 triangoli), alzata di
    'alza' radianti sull'orizzontale e che ricade di 'piega' verso la punta.
    Normali verso l'alto (materiale a due facce in Unity)."""
    b = pz.di(mat)
    uv = b.loops.layers.uv.active
    base = Vector(base)
    d = Vector((math.cos(angolo), math.sin(angolo), 0))
    lat = Vector((-d.y, d.x, 0))

    def lungo(t):
        a = alza - piega * t * t
        return base + (d * math.cos(a) + Vector((0, 0, math.sin(a)))) * lun * t

    v_base = b.verts.new(base)
    v_mid = b.verts.new(lungo(0.45) + Vector((0, 0, -0.008)))
    v_sx = b.verts.new(lungo(0.4) + lat * larg / 2 + Vector((0, 0, 0.012)))
    v_dx = b.verts.new(lungo(0.4) - lat * larg / 2 + Vector((0, 0, 0.012)))
    v_punta = b.verts.new(lungo(1.0))
    for vs, c in (((v_base, v_dx, v_mid), ((0.5, 0), (1, 0.4), (0.5, 0.45))),
                  ((v_base, v_mid, v_sx), ((0.5, 0), (0.5, 0.45), (0, 0.4))),
                  ((v_mid, v_dx, v_punta), ((0.5, 0.45), (1, 0.4), (0.5, 1))),
                  ((v_mid, v_punta, v_sx), ((0.5, 0.45), (0.5, 1), (0, 0.4)))):
        f = b.faces.new(vs)
        f.smooth = True
        f.normal_update()
        if f.normal.z < 0:
            f.normal_flip()
        for lp, cc in zip(f.loops, c):
            lp[uv].uv = cc


def piante_dell_orto(pz, rnd, stato):
    """Le piante sulle porche: 'cresce' = germogli di quattro foglioline,
    'pronto' = cavoli fatti (testa tonda chiara e foglie larghe attorno)."""
    lx, ly = ORTO_X - 0.2, ORTO_Y - 0.2
    for fila in range(FILARI):
        y = -ly / 2 + ly * (fila + 0.5) / FILARI
        for p in range(PIANTE):
            x = -lx / 2 + lx * (p + 0.5) / PIANTE + rnd.uniform(-0.03, 0.03)
            yy = y + rnd.uniform(-0.025, 0.025)
            z = 0.1
            giro = rnd.uniform(0, 2 * math.pi)
            if stato == "cresce":
                s = rnd.uniform(0.8, 1.15)
                for k in range(4):
                    foglia(pz, "foglia", (x, yy, z), giro + k * math.pi / 2 + rnd.uniform(-0.3, 0.3),
                           0.11 * s, 0.06 * s, rnd.uniform(0.7, 1.0), rnd.uniform(0.6, 0.9), rnd)
            else:
                s = rnd.uniform(0.85, 1.1)
                sasso(pz, "cavolo", (x, yy, z + 0.07 * s), (0.2 * s, 0.2 * s, 0.16 * s), rnd, bozze=0.12)
                for k in range(7):
                    foglia(pz, "foglia", (x, yy, z + 0.02), giro + k * 2 * math.pi / 7 + rnd.uniform(-0.2, 0.2),
                           0.2 * s, 0.24 * s, rnd.uniform(0.6, 0.85), rnd.uniform(0.9, 1.2), rnd)


def orto():
    """L'orto (G7b) nei tre stati del gioco: vuoto (terra lavorata a riposo),
    cresce (germogli), pronto (cavoli fatti). Tre FBX con lo stesso bordo e la
    stessa terra; EntityView accende quello giusto."""
    for stato in ("vuoto", "cresce", "pronto"):
        pz = Pezzi(fissi={"foglia"})
        rnd = random.Random(71)          # stesso seme: bordo e terra uguali nei tre
        bordo_dell_orto(pz, rnd)
        terra_dell_orto(pz, rnd)
        if stato != "vuoto":
            piante_dell_orto(pz, random.Random(89), stato)
        esporta("orto_" + stato, pz)


# ------------------------------------------------------------------ falo'
def falo():
    """Il falo' (G9d4) al posto del vecchio modello a blocchi: un cerchio di
    sassi mezzi interrati, dentro cenere e carbone a raso terra con la brace
    accesa in mezzo, e cinque ciocchi coricati a stella con la punta che
    brucia verso il centro. Basso (0,3 m) e aperto in mezzo, perche' le
    fiamme sono le particelle di FuocoFx: il modello non le deve coprire.
    Rotondo e senza niente di lato, cosi il centro dei suoi limiti e' il
    centro del fuoco (FuocoFx.Ingombro). Largo 1,1 m."""
    pz = Pezzi(fissi={"fuliggine", "brace"})
    rnd = random.Random(97)
    N = 20

    # cenere e carbone: un disco appena bombato e mosso, sotto i ciocchi
    def disco(mat, raggio, z0, cupola, giri, mosso):
        b = pz.di(mat)
        uv = b.loops.layers.uv.active
        T = TEX[mat]
        sf = rnd.random() * 9
        cen = b.verts.new((0, 0, z0 + cupola))
        anelli = []
        for k in range(1, giri + 1):
            t = k / giri
            anello = []
            for i in range(N):
                a = 2 * math.pi * i / N
                # il bordo non e' un cerchio: la cenere si sparge a chiazze
                r = raggio * t * (1 + mosso * t * noise.noise(Vector((math.cos(a) * 1.8, math.sin(a) * 1.8, sf))))
                z = z0 + cupola * (1 - t * t) + 0.008 * noise.noise(Vector((math.cos(a) * r * 6, math.sin(a) * r * 6, sf + 3)))
                anello.append(b.verts.new((math.cos(a) * r, math.sin(a) * r, z)))
            anelli.append(anello)

        def faccia(vs):
            f = b.faces.new(vs)
            f.smooth = True
            f.normal_update()
            if f.normal.z < 0:
                f.normal_flip()
            for lp in f.loops:
                lp[uv].uv = (lp.vert.co.x / T + 0.3, lp.vert.co.y / T + 0.7)

        for i in range(N):
            faccia((cen, anelli[0][i], anelli[0][(i + 1) % N]))
        for k in range(giri - 1):
            for i in range(N):
                j = (i + 1) % N
                faccia((anelli[k][i], anelli[k][j], anelli[k + 1][j], anelli[k + 1][i]))

    disco("fuliggine", 0.46, 0.004, 0.035, 3, 0.18)
    # la brace in mezzo, appena sopra la cenere
    disco("brace", 0.2, 0.02, 0.03, 2, 0.3)
    for k in range(7):
        a, d = rnd.uniform(0, 2 * math.pi), rnd.uniform(0.03, 0.2)
        s = rnd.uniform(0.05, 0.08)
        sasso(pz, "brace", (math.cos(a) * d, math.sin(a) * d, 0.045), (s, s * 0.8, s * 0.55), rnd, sudd=1)
    # qualche pezzo di carbone spento sul bordo della cenere
    for k in range(6):
        a, d = rnd.uniform(0, 2 * math.pi), rnd.uniform(0.24, 0.36)
        s = rnd.uniform(0.04, 0.07)
        sasso(pz, "fuliggine", (math.cos(a) * d, math.sin(a) * d, 0.03), (s, s * 0.7, s * 0.5), rnd, sudd=1)

    # cinque ciocchi a stella: da fuori (corteccia, taglio chiaro) verso il
    # centro (carbonizzati, la punta che brilla), alzati sulla brace
    for k in range(5):
        a = 2 * math.pi * k / 5 + rnd.uniform(-0.2, 0.2)
        r = rnd.uniform(0.042, 0.055)
        fuori_ = Vector((math.cos(a) * 0.5, math.sin(a) * 0.5, r * 0.9))
        mezzo = Vector((math.cos(a) * 0.24, math.sin(a) * 0.24, r * 0.9 + 0.07))
        dentro_ = Vector((math.cos(a + 0.25) * 0.05, math.sin(a + 0.25) * 0.05, rnd.uniform(0.2, 0.26)))
        seme = rnd.random()
        tronco(pz, "corteccia", fuori_, mezzo, r, r * 0.95, lati=8, anelli=2, chiudi0=True, chiudi1=False,
               rnd=random.Random(seme))
        tronco(pz, "fuliggine", mezzo, dentro_, r * 0.95, r * 0.7, lati=8, anelli=2, chiudi1=True,
               mat_taglio="brace", rnd=random.Random(seme))

    # il cerchio di sassi, mezzi interrati, uno accanto all'altro
    sassi = 12
    for i in range(sassi):
        a = 2 * math.pi * (i + 0.5) / sassi + rnd.uniform(-0.06, 0.06)
        s = rnd.uniform(0.16, 0.22)
        r = 0.45 + rnd.uniform(-0.015, 0.02)
        sasso(pz, "pietra", (math.cos(a) * r, math.sin(a) * r, s * 0.18), (s, s * 0.85, s * 0.6), rnd)
    esporta("falo", pz)


# Senza altri argomenti fa tutte le strutture; altrimenti solo quelle nominate
# (es. "-- <uscita> falo"): le altre restano come sono.
TUTTE = {"palizzata": palizzata, "banco": banco, "baule": baule, "fornace": fornace, "orto": orto, "falo": falo}
scelte = sys.argv[sys.argv.index("--") + 2:] or list(TUTTE)
for nome in scelte:
    TUTTE[nome]()
print("STRUTTURE fatte in", uscita, scelte)
