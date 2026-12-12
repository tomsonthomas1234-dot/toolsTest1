# Le armature del busto (backlog G16a): giubba di cuoio, cotta di ferro e
# corazza d'osso, generate sul vestito del giocatore (giocatore.py) e non
# appoggiate sopra: niente pezzi che bucano o che restano indietro.
#
#   blender -b <giocatore_m.blend> --python armature.py -- <cartella_uscita> <nome>
#
# es. blender -b asset-esterni\mpfb\uscita\giocatore_m.blend --python armature.py -- asset-esterni\mpfb\uscita giocatore_m
#     blender -b asset-esterni\mpfb\uscita\giocatore_f.blend --python armature.py -- asset-esterni\mpfb\uscita giocatore_f
#
# Ogni armatura è una copia della tunica (o della camicia della donna) tagliata
# (niente maniche, o maniche corte; l'orlo a un'altezza sua) e spinta in fuori
# di un centimetro e mezzo lungo le normali. Tiene i pesi della tunica, quindi
# si muove con lei: dove la tunica non buca il corpo, l'armatura non buca la
# tunica. Sopra ha una cintura sua, ritagliata dall'armatura come fa
# medioevo.fascia. Le stoffe sono quelle di medioevo.py (ripetute sulla UV
# della tunica, con le pieghe della tunica fuse nella normal map).
#
# Esce <nome>_armature.fbx: lo scheletro del giocatore e un oggetto per
# armatura, <nome>.armatura_<slot>_<tipo> (slot come EquipSlot: Head, Body,
# Legs; tipo come ArmorKind: Leather, Iron, Bone), ognuno coi suoi materiali
# (il busto: l'armatura e la sua cintura). Testa e gambe (G16b) in fondo. Le texture (1K) vanno
# in <nome>_textures accanto alle altre. In Unity le legge GiocatoreBuilder.cs.
import bpy, bmesh, sys, os, shutil
import mathutils, mathutils.kdtree
from mathutils.bvhtree import BVHTree

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import medioevo

medioevo.LATO = 1024     # 1K: sei armature su una MX350 da 2 GB

argv = sys.argv[sys.argv.index("--") + 1:]
out_dir, nome = argv[0], argv[1]
tex_dir = os.path.join(out_dir, nome + "_textures")
os.makedirs(tex_dir, exist_ok=True)

rig = next(o for o in bpy.data.objects if o.type == "ARMATURE")
tunica = bpy.data.objects[nome + ".tunica"]
DONNA = (nome + ".gonna") in bpy.data.objects

# Le braccia: per la giubba e l'osso si toglie tutta la manica, per il ferro
# solo dal gomito in giù (maniche corte).
BRACCIO = ("Arm", "ForeArm", "Hand")
AVAMBRACCIO = ("ForeArm", "Hand")

# per tipo: orlo (uomo, donna), maniche, quanto in fuori, stoffa, cintura (z0, z1)
TIPI = {
    "Leather": dict(orlo=(0.86, 0.965), via=BRACCIO, gonfia=0.014,
                    parti=[dict(stoffa="fabric_leather_02", tinta=(0.42, 0.27, 0.15), metri=0.35, rilievo=1.2)]),
    "Iron":    dict(orlo=(0.68, 0.965), via=AVAMBRACCIO, gonfia=0.016,
                    parti=[dict(stoffa="Chainmail002", grigio=False, tinta=(0.85, 0.85, 0.88), metri=0.08,
                                rilievo=2.0, metallo=(0.85, 0.55))]),
    "Bone":    dict(orlo=(0.95, 0.965), via=BRACCIO, gonfia=0.016,
                    parti=[dict(stoffa="Leather033A", tinta=(0.30, 0.22, 0.16), metri=0.35, rilievo=1.4)],
                    costole=[dict(stoffa="Leather033A", tinta=(0.88, 0.84, 0.70), metri=0.5, rilievo=0.6,
                                  metallo=(0.0, 0.55))]),
}
CINTURA = (0.98, 1.05)        # dove la cintura dell'armatura sta sul busto
CINTURA_DONNA = (0.97, 1.03)


def normale_tunica():
    """La normal map del vestito sotto: le pieghe della tunica restano
    sull'armatura (ritingi la fonde con quella della stoffa)."""
    for f in os.listdir(tex_dir):
        if f.endswith("_normal.png") and "suit" in f:
            return os.path.join(tex_dir, f)
    return None


def materiale(nome_mat, nome_file):
    mat = bpy.data.materials.new(nome_mat)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    td = nt.nodes.new("ShaderNodeTexImage")
    td.image = bpy.data.images.load(os.path.join(tex_dir, nome_file + "_diffuse.png"))
    nt.links.new(td.outputs["Color"], bsdf.inputs["Base Color"])
    tn = nt.nodes.new("ShaderNodeTexImage")
    tn.image = bpy.data.images.load(os.path.join(tex_dir, nome_file + "_normal.png"))
    tn.image.colorspace_settings.name = "Non-Color"
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(tn.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    bsdf.inputs["Roughness"].default_value = 0.6
    return mat


def tri(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


def pulisci(nome_file):
    """Le texture di un giro prima: ritingi fonde la normal map che trova, e
    rilanciando si sommerebbero le stoffe."""
    for s in ("_diffuse.png", "_normal.png", "_metallic.png"):
        p = os.path.join(tex_dir, nome_file + s)
        if os.path.exists(p):
            os.remove(p)


def liscia_bordi(bm, volte=8):
    """Il taglio delle maniche segue le facce e viene a scalini: i vertici del
    bordo vanno verso la media dei loro vicini sul bordo (scivolano sulla
    stoffa, i pesi restano i loro)."""
    bordo = [v for v in bm.verts if any(e.is_boundary for e in v.link_edges)]
    for _ in range(volte):
        nuovi = {}
        for v in bordo:
            vic = [e.other_vert(v) for e in v.link_edges if e.is_boundary]
            if len(vic) == 2:
                m = (vic[0].co + vic[1].co) / 2
                nuovi[v] = v.co * 0.5 + m * 0.5
        for v, co in nuovi.items():
            v.co = co


def ritaglia(ogg, scegli, gonfia, nome_nuovo):
    """Un oggetto nuovo con le sole facce di ogg scelte, spinte in fuori di
    'gonfia': stessi pesi, si muove con ogg (come medioevo.fascia)."""
    nuovo = ogg.copy()
    nuovo.data = ogg.data.copy()
    nuovo.name = nome_nuovo
    for c in ogg.users_collection:
        c.objects.link(nuovo)
    bm = bmesh.new()
    bm.from_mesh(nuovo.data)
    bm.normal_update()
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if not scegli(f)], context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    bm.normal_update()
    for v in bm.verts:
        v.co += v.normal * gonfia
    bm.to_mesh(nuovo.data)
    bm.free()
    nuovo.data.update()
    return nuovo


armature = []
# la camicia della donna ha le pieghe sul seno: sulla maglia di ferro farebbero
# due segni, quindi la donna parte dalla sola stoffa
nor0 = None if DONNA else normale_tunica()
collo = (rig.matrix_world @ rig.data.bones["mixamorig:Neck"].head_local).z
for tipo, cfg in TIPI.items():
    nome_ogg = f"{nome}.armatura_Body_{tipo}"
    nome_file = f"{nome}_armatura_Body_{tipo}"
    ogg = tunica.copy()
    ogg.data = tunica.data.copy()
    ogg.name = nome_ogg
    for c in tunica.users_collection:
        c.objects.link(ogg)

    # quanto pesa ogni vertice sulle ossa delle braccia da togliere
    gruppi = {g.index for g in ogg.vertex_groups
              if any(g.name.endswith(lato + b) for lato in ("Left", "Right") for b in cfg["via"])}
    braccio = [sum(g.weight for g in v.groups if g.group in gruppi) for v in ogg.data.vertices]

    orlo = cfg["orlo"][1 if DONNA else 0]
    mw = ogg.matrix_world
    bm = bmesh.new()
    bm.from_mesh(ogg.data)
    bm.faces.ensure_lookup_table()
    via = [f for f in bm.faces
           if (mw @ f.calc_center_median()).z < orlo
           or (DONNA and (mw @ f.calc_center_median()).z > collo - 0.015)   # il colletto alzato
           or sum(braccio[v.index] for v in f.verts) / len(f.verts) > 0.5]
    bmesh.ops.delete(bm, geom=via, context="FACES")
    # i pezzetti rimasti staccati (un lembo di manica, un'isola sotto l'orlo) via
    bm.faces.ensure_lookup_table()
    visti, pezzi = set(), []
    for f in bm.faces:
        if f.index in visti:
            continue
        pila, fs = [f], []
        visti.add(f.index)
        while pila:
            g = pila.pop(); fs.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in visti:
                        visti.add(h.index); pila.append(h)
        pezzi.append(fs)
    pezzi.sort(key=lambda fs: -len(fs))
    briciole = [f for fs in pezzi[1:] if len(fs) < 40 for f in fs]
    if briciole:
        bmesh.ops.delete(bm, geom=briciole, context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    liscia_bordi(bm)
    # una stoffa rigida sopra quella morbida: si spianano le pieghe piccole (sulla
    # camicia della donna le cuciture del seno diventavano due segni sul ferro)
    interni = [v for v in bm.verts if not any(e.is_boundary for e in v.link_edges)]
    for _ in range(4):
        bmesh.ops.smooth_vert(bm, verts=interni, factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.normal_update()
    for v in bm.verts:
        v.co += v.normal * cfg["gonfia"]
    bm.to_mesh(ogg.data)
    bm.free()
    ogg.data.update()

    # le pieghe della tunica sotto: la sua normal map col nome dell'armatura
    for n in ("", "_cintura", "_costole"):
        pulisci(nome_file + n)
    if nor0:
        shutil.copyfile(nor0, os.path.join(tex_dir, nome_file + "_normal.png"))
    medioevo.ritingi(ogg, cfg["parti"], tex_dir, nome_file)
    ogg.data.materials.clear()
    ogg.data.materials.append(materiale(nome_ogg, nome_file))

    # la cintura sopra l'armatura, dagli stessi vertici (stessi pesi)
    z0, z1 = CINTURA_DONNA if DONNA else CINTURA
    cint = medioevo.fascia(ogg, 0, z0, z1, 0.006, nome_file + "_cintura", tex_dir,
                           medioevo.CUOIO_CINTURA, nome_ogg + "_cintura")
    cint.data.materials[0].name = nome_ogg + "_cintura"
    pezzi_sopra = [cint]

    # l'osso: lamine sul petto, davanti, fra la cintura e le clavicole
    if "costole" in cfg:
        alto = collo - 0.13
        basso = z1 + 0.04
        quote = [basso + (alto - basso) * i / 3 for i in range(4)]
        def lamina(f):
            c = mw @ f.calc_center_median()
            return f.normal.y < -0.35 and any(abs(c.z - q) < 0.022 for q in quote)
        cost = ritaglia(ogg, lamina, 0.008, nome_ogg + "_costole")
        medioevo.ritingi(cost, cfg["costole"], tex_dir, nome_file + "_costole")
        cost.data.materials.clear()
        cost.data.materials.append(materiale(nome_ogg + "_costole", nome_file + "_costole"))
        pezzi_sopra.append(cost)
        print("costole", nome_ogg, len(cost.data.polygons), "facce a", [round(q, 2) for q in quote])

    bpy.ops.object.select_all(action="DESELECT")
    ogg.select_set(True)
    for p in pezzi_sopra:
        p.select_set(True)
    bpy.context.view_layer.objects.active = ogg
    bpy.ops.object.join()
    print("ARMATURA", tipo, nome_ogg, tri(ogg), "triangoli, orlo", orlo, "m,", len(via), "facce tolte")
    armature.append(ogg)


# ---- testa e gambe (G16b) ---------------------------------------------------
# La testa non ha un vestito sotto: il cappuccio copre la pelle di testa e
# collo del corpo a quasi tre centimetri, con l'ovale del viso aperto e i pesi
# della pelle più vicina (si muove con la testa); come, lo dice cappuccio().
# I capelli, che lo bucherebbero, li spegne il client quando c'è un pezzo vero
# in testa (EntityView). Le gambe partono dalle scarpe (gli stivali) e,
# sull'uomo, dalle fasce di cuoio sulle brache (gambali, ginocchiera); la
# donna ha la gonna lunga fino alle caviglie: per lei solo gli stivali. Le
# pelle e le fasce hanno la UV di MakeHuman, dove la testa è un angolo della
# texture: i pezzi nuovi si riaprono con una UV loro (Smart UV), così la
# stoffa a 1K sta tutta sul pezzo.

corpo = bpy.data.objects[nome]
scarpe = next(o for o in bpy.data.objects if o.type == "MESH" and o.name.startswith(nome + ".shoes"))
brache = bpy.data.objects.get(nome + ".brache")
ciglio = min((o.matrix_world @ v.co).z for o in bpy.data.objects
             if o.type == "MESH" and ".eyebrow" in o.name for v in o.data.vertices)
testa_y = (rig.matrix_world @ rig.data.bones["mixamorig:Head"].head_local).y
mento = ciglio - 0.125
# il cappuccio scende fino alla base del collo (non al colletto: quello della
# camicia della donna è alzato dietro e davanti aperto)
fondo = (rig.matrix_world @ rig.data.bones["mixamorig:Neck"].head_local).z + 0.01

# lamiera: non c'è una texture di metallo liscio fra le stoffe; un cuoio
# grigio quasi senza rilievo, lucido e metallico, fa da ferro battuto
LAMIERA = [dict(stoffa="Leather014", tinta=(0.40, 0.41, 0.44), metri=0.6, rilievo=0.25, metallo=(0.9, 0.62))]
MAGLIA = TIPI["Iron"]["parti"]
CUOIO = TIPI["Leather"]["parti"]
CUOIO_SCURO = TIPI["Bone"]["parti"]
OSSO = TIPI["Bone"]["costole"]
CUOIO_STIVALI = [dict(stoffa="Leather014", tinta=(0.34, 0.22, 0.12), metri=0.25)]


def nuova_uv(ogg):
    """Una sola UV, riaperta con Smart UV sul pezzo intero."""
    me = ogg.data
    while len(me.uv_layers) > 1:
        me.uv_layers.remove(me.uv_layers[-1])
    me.uv_layers.active_index = 0
    bpy.ops.object.select_all(action="DESELECT")
    ogg.select_set(True)
    bpy.context.view_layer.objects.active = ogg
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=1.15, island_margin=0.02)
    bpy.ops.object.mode_set(mode="OBJECT")


def pezzo(sorgente, scegli, nome_ogg, liscia=0, gonfia=0.0, minimo=40, bordi=10):
    """Un oggetto nuovo con le facce di 'sorgente' scelte (stessi pesi), i
    pezzetti staccati più piccoli di 'minimo' facce tolti, il bordo (che il
    taglio faccia per faccia fa a scalini) lisciato 'bordi' volte, l'interno
    spianato 'liscia' volte e tutto spinto in fuori di 'gonfia'."""
    ogg = sorgente.copy()
    ogg.data = sorgente.data.copy()
    ogg.name = nome_ogg
    for c in sorgente.users_collection:
        c.objects.link(ogg)
    mw = ogg.matrix_world
    bm = bmesh.new()
    bm.from_mesh(ogg.data)
    bm.normal_update()
    bm.faces.ensure_lookup_table()
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if not scegli(mw @ f.calc_center_median(), f)], context="FACES")
    bm.faces.ensure_lookup_table()
    visti, pezzi = set(), []
    for f in bm.faces:
        if f.index in visti:
            continue
        pila, fs = [f], []
        visti.add(f.index)
        while pila:
            g = pila.pop(); fs.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in visti:
                        visti.add(h.index); pila.append(h)
        pezzi.append(fs)
    briciole = [f for fs in pezzi if len(fs) < minimo for f in fs]
    if briciole:
        bmesh.ops.delete(bm, geom=briciole, context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    if bordi:
        liscia_bordi(bm, bordi)
    if liscia:
        interni = [v for v in bm.verts if not any(e.is_boundary for e in v.link_edges)]
        for _ in range(liscia):
            bmesh.ops.smooth_vert(bm, verts=interni, factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.normal_update()
    for v in bm.verts:
        v.co += v.normal * gonfia
    if liscia:
        # spianando una cupola la cima scende sotto la pelle: ogni punto torna
        # fuori, a più di metà 'gonfia' dalla pelle più vicina, spinto lungo la
        # sua normale già lisciata. Spingerlo lungo la normale di prima piega
        # la superficie (dietro l'orecchio quella normale guarda il cranio):
        # le facce rovesciate Unity non le disegna e il cappuccio ha i buchi.
        me = sorgente.data
        albero = BVHTree.FromPolygons([v.co for v in me.vertices], [p.vertices for p in me.polygons])
        for _ in range(4):
            for v in bm.verts:
                loc, n, _i, _d = albero.find_nearest(v.co)
                if loc is None:
                    continue
                fuori = (v.co - loc).dot(n)
                if fuori < gonfia * 0.6:
                    v.co += v.normal * (gonfia * 0.6 - fuori)
            bm.normal_update()
    bm.to_mesh(ogg.data)
    bm.free()
    ogg.data.update()
    return ogg


def tingi(ogg, parti, nome_file):
    for s in ("_diffuse.png", "_normal.png", "_metallic.png"):
        p = os.path.join(tex_dir, nome_file + s)
        if os.path.exists(p):
            os.remove(p)
    medioevo.ritingi(ogg, parti, tex_dir, nome_file)
    ogg.data.materials.clear()
    ogg.data.materials.append(materiale(ogg.name, nome_file))


def unisci(ogg, altri):
    bpy.ops.object.select_all(action="DESELECT")
    ogg.select_set(True)
    for p in altri:
        p.select_set(True)
    bpy.context.view_layer.objects.active = ogg
    if altri:
        bpy.ops.object.join()
    return ogg


def cappuccio(nome_ogg, gonfia):
    """Copre la pelle di testa e collo fino alla base del collo, senza l'ovale
    del viso (davanti, dalla fronte appena sopra le sopracciglia al mento): la
    gola sotto il mento resta coperta.

    Non è la pelle spinta in fuori: le orecchie hanno facce davanti e dietro,
    e spinte lungo le normali si rovesciano (Unity non disegna il retro: il
    cappuccio veniva coi buchi sulle guance). È una sfera intorno alla testa
    ristretta raggio per raggio: ogni punto va dove il suo raggio, da fuori,
    incontra la pelle da coprire, più 'gonfia'; dove non la incontra (il viso,
    il fondo del collo) il punto si toglie. I raggi poi si spianano fra vicini
    senza scendere sotto metà 'gonfia' dalla pelle: le orecchie restano una
    gobba morbida e la superficie, che resta una sfera deformata, non si piega
    mai. I pesi sono quelli della pelle più vicina."""
    alto, basso = ciglio + 0.02, mento + 0.012
    # largo come gli occhi più un terzo per parte (l'uomo 6,8 cm, la donna meno)
    rx = 1.45 * max(abs((o.matrix_world @ v.co).x) for o in bpy.data.objects
                    if o.type == "MESH" and ".eyelashes" in o.name for v in o.data.vertices)
    zc, rz = (alto + basso) / 2, (alto - basso) / 2
    mw = corpo.matrix_world
    vs = corpo.data.vertices

    def da_coprire(c):
        if c.z < fondo:
            return False
        # solo la parte davanti: più indietro (tempie, guance verso l'orecchio)
        # il cappuccio copre
        viso = c.y < testa_y - 0.035 and (c.x / rx) ** 2 + ((c.z - zc) / rz) ** 2 < 1.0
        return not viso

    pelle = [p for p in corpo.data.polygons if da_coprire(mw @ p.center)]
    usati = sorted({i for p in pelle for i in p.vertices})
    k_di = {i: k for k, i in enumerate(usati)}
    punti = [mw @ vs[i].co for i in usati]
    albero = BVHTree.FromPolygons(punti, [[k_di[i] for i in p.vertices] for p in pelle])
    vicini = mathutils.kdtree.KDTree(len(punti))
    for k, co in enumerate(punti):
        vicini.insert(co, k)
    vicini.balance()

    # il centro dei raggi sta in basso, fra la base del cranio e quella del
    # collo: dal centro della testa il collo resta nascosto dietro la mascella
    z_testa = (rig.matrix_world @ rig.data.bones["mixamorig:Head"].head_local).z
    centro = mathutils.Vector((0.0, testa_y, (z_testa + fondo) / 2))
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=48, v_segments=30, radius=1.0, calc_uvs=True)
    # tutta la pelle sopra la base del collo, viso compreso: dice se un raggio
    # che non trova pelle da coprire guarda il viso (si toglie) o un punto dove
    # il corpo di MakeHuman non ha pelle (le tempie della donna: si riempie)
    tutta = [p for p in corpo.data.polygons if (mw @ p.center).z >= fondo]
    usati_t = sorted({i for p in tutta for i in p.vertices})
    kt = {i: k for k, i in enumerate(usati_t)}
    albero_t = BVHTree.FromPolygons([mw @ vs[i].co for i in usati_t], [[kt[i] for i in p.vertices] for p in tutta])
    base, buchi, via = {}, [], []
    for v in bm.verts:
        d = v.co.normalized()
        hit, n, _i, _d = albero.ray_cast(centro + d * 0.5, -d, 0.5)
        if hit is not None and n.dot(d) > 0:    # colpita da fuori
            base[v] = (hit - centro).length
            continue
        hit, n, _i, _d = albero_t.ray_cast(centro + d * 0.5, -d, 0.5)
        if (hit is not None and n.dot(d) > 0) or d.z < -0.3:
            via.append(v)                       # il viso, o il fondo del collo
        else:
            buchi.append(v)
    riempiti = 0
    for _ in range(30):
        resta = []
        for v in buchi:
            noti = [base[u] for u in (e.other_vert(v) for e in v.link_edges) if u in base]
            if len(noti) >= 2:
                base[v] = sum(noti) / len(noti)
                riempiti += 1
            else:
                resta.append(v)
        if len(resta) == len(buchi):
            break
        buchi = resta
    print("cappuccio", nome_ogg, "rx", round(rx, 3), "punti sulla pelle", len(base) - riempiti, "riempiti dai vicini", riempiti)
    bmesh.ops.delete(bm, geom=via + buchi, context="VERTS")
    # i pezzetti staccati (un'isola dietro l'orecchio, un punto sotto il mento) via
    bm.faces.ensure_lookup_table()
    visti, pezzi = set(), []
    for f in bm.faces:
        if f.index in visti:
            continue
        pila, fs = [f], []
        visti.add(f.index)
        while pila:
            g = pila.pop(); fs.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in visti:
                        visti.add(h.index); pila.append(h)
        pezzi.append(fs)
    pezzi.sort(key=lambda fs: -len(fs))
    bmesh.ops.delete(bm, geom=[f for fs in pezzi[1:] for f in fs], context="FACES")
    # le punte sul bordo: facce attaccate al resto per un lato solo
    for _ in range(3):
        punte = [f for f in bm.faces if sum(e.is_boundary for e in f.edges) >= len(f.edges) - 1]
        if not punte:
            break
        bmesh.ops.delete(bm, geom=punte, context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")

    r = {v: base[v] + gonfia for v in bm.verts}
    for _ in range(12):
        nuovo = {}
        for v in bm.verts:
            vic = [e.other_vert(v) for e in v.link_edges]
            m = sum(r[u] for u in vic) / len(vic) if vic else r[v]
            nuovo[v] = max(0.5 * r[v] + 0.5 * m, base[v] + gonfia * 0.6)
        r = nuovo
    for v in bm.verts:
        v.co = centro + v.co.normalized() * r[v]
    liscia_bordi(bm, 6)
    bm.normal_update()
    if sum(f.normal.dot(f.calc_center_median() - centro) for f in bm.faces) < 0:
        bmesh.ops.reverse_faces(bm, faces=list(bm.faces))
    for f in bm.faces:
        f.smooth = True     # la sfera nasce a faccette: in Unity si vedevano

    me = bpy.data.meshes.new(nome_ogg)
    bm.to_mesh(me)
    bm.free()
    ogg = corpo.copy()      # genitore, modificatore Armature e gruppi del corpo
    ogg.data = me
    ogg.name = nome_ogg
    for c in corpo.users_collection:
        c.objects.link(ogg)
    # pesi: la media dei tre vertici di pelle più vicini, pesata sulla distanza
    # (i nomi dei gruppi stanno sulla mesh: quella nuova non ne ha)
    gruppi_def = {g.index for g in corpo.vertex_groups if g.name.startswith("mixamorig:")}
    nuovi = {i: ogg.vertex_groups.new(name=corpo.vertex_groups[i].name) for i in sorted(gruppi_def)}
    for v in me.vertices:
        somma = {}
        for co, k, dist in vicini.find_n(mw @ v.co, 3):
            w0 = 1.0 / max(dist, 1e-4)
            for g in vs[usati[k]].groups:
                if g.group in gruppi_def and g.weight > 0:
                    somma[g.group] = somma.get(g.group, 0.0) + g.weight * w0
        migliori = sorted(somma.items(), key=lambda x: -x[1])[:4]
        tot = sum(w for _, w in migliori) or 1.0
        for g, w in migliori:
            nuovi[g].add([v.index], w / tot, "REPLACE")
    nuova_uv(ogg)
    return ogg


def fodera(ogg, anelli=4, dentro=0.003):
    """Il rovescio vicino ai bordi: le facce a 'anelli' giri dal bordo
    duplicate, girate verso dentro e rientrate di 'dentro'. Dal davanti del
    lembo dall'altra parte del viso si vede il rovescio, che Unity non disegna:
    senza fodera sembrava un buco. Stessi pesi, stessa UV, stesso materiale."""
    bm = bmesh.new()
    bm.from_mesh(ogg.data)
    anello = {v for v in bm.verts if v.is_boundary}
    for _ in range(anelli):
        anello |= {e.other_vert(v) for v in list(anello) for e in v.link_edges}
    facce = [f for f in bm.faces if all(v in anello for v in f.verts)]
    dup = bmesh.ops.duplicate(bm, geom=facce)
    nuove = [g for g in dup["geom"] if isinstance(g, bmesh.types.BMFace)]
    bmesh.ops.reverse_faces(bm, faces=nuove)
    bm.normal_update()
    for v in (g for g in dup["geom"] if isinstance(g, bmesh.types.BMVert)):
        v.co += v.normal * dentro
    bm.to_mesh(ogg.data)
    bm.free()
    ogg.data.update()
    print("fodera", ogg.name, len(nuove), "facce")
    return ogg


teste = {}
# cuoio: un cappuccio
o = cappuccio(f"{nome}.armatura_Head_Leather", 0.028)
tingi(o, CUOIO, f"{nome}_armatura_Head_Leather")
teste["Leather"] = o
# ferro: un camaglio di maglia e sopra un coppo di lamiera fino alla fronte
o = cappuccio(f"{nome}.armatura_Head_Iron", 0.026)
tingi(o, MAGLIA, f"{nome}_armatura_Head_Iron")
coppo = pezzo(o, lambda c, f: c.z > ciglio + 0.022, o.name + "_coppo", gonfia=0.009, minimo=10)
tingi(coppo, LAMIERA, f"{nome}_armatura_Head_Iron_coppo")
teste["Iron"] = unisci(o, [coppo])
# osso: un cappuccio di cuoio scuro con una fascia d'osso sulla fronte e una
# cresta d'osso dalla fronte alla nuca
o = cappuccio(f"{nome}.armatura_Head_Bone", 0.028)
tingi(o, CUOIO_SCURO, f"{nome}_armatura_Head_Bone")
osso = pezzo(o, lambda c, f: ciglio + 0.028 < c.z < ciglio + 0.052 or (abs(c.x) < 0.016 and c.z > ciglio + 0.052),
             o.name + "_osso", gonfia=0.008, minimo=10)
tingi(osso, OSSO, f"{nome}_armatura_Head_Bone_osso")
teste["Bone"] = unisci(o, [osso])
for o in teste.values():
    fodera(o)

# gambe: stivali dalle scarpe; sull'uomo anche gambali sopra i suoi gambali
# di cuoio (medioevo.ACCESSORI: fasce sulle brache dalla caviglia a sotto il
# ginocchio, sopra la scarpa) e, per il ferro, una ginocchiera dalle brache
# davanti al ginocchio
GAMBE = {
    "Leather": dict(stivali=CUOIO_STIVALI, stinco=CUOIO),
    "Iron":    dict(stivali=LAMIERA, stinco=LAMIERA, ginocchio=LAMIERA),
    "Bone":    dict(stivali=CUOIO_STIVALI, stinco=CUOIO_SCURO),
}
fasce = bpy.data.objects.get(nome + ".gambali")
gambe = {}
for tipo, cfg in GAMBE.items():
    nome_ogg = f"{nome}.armatura_Legs_{tipo}"
    nome_file = f"{nome}_armatura_Legs_{tipo}"
    st = pezzo(scarpe, lambda c, f: True, nome_ogg, liscia=2, gonfia=0.005, minimo=1, bordi=4)
    tingi(st, cfg["stivali"], nome_file)
    altri = []
    if fasce is not None and not DONNA:
        # niente spianatura: su un tubo stringe, e le fasce sotto bucherebbero
        sc = pezzo(fasce, lambda c, f: True, nome_ogg + "_stinco", gonfia=0.012, minimo=10, bordi=3)
        nuova_uv(sc)
        tingi(sc, cfg["stinco"], nome_file + "_stinco")
        altri.append(sc)
        if "ginocchio" in cfg and brache is not None:
            gi = pezzo(brache, lambda c, f: 0.39 < c.z < 0.62 and f.normal.y < -0.1, nome_ogg + "_ginocchio",
                       liscia=1, gonfia=0.018, minimo=10)
            nuova_uv(gi)
            tingi(gi, cfg["ginocchio"], nome_file + "_ginocchio")
            altri.append(gi)
        if tipo == "Bone":
            # tre lamine d'osso davanti allo stinco
            quote = [0.17, 0.25, 0.33]
            lam = pezzo(sc, lambda c, f: f.normal.y < -0.35 and any(abs(c.z - q) < 0.02 for q in quote),
                        nome_ogg + "_lamine", gonfia=0.007, minimo=4)
            tingi(lam, OSSO, nome_file + "_lamine")
            altri.append(lam)
    gambe[tipo] = unisci(st, altri)

for o in list(teste.values()) + list(gambe.values()):
    print("ARMATURA", o.name, tri(o), "triangoli")
    armature.append(o)
print("misure: ciglio", round(ciglio, 3), "mento", round(mento, 3), "fondo", round(fondo, 3), "testa_y", round(testa_y, 3))

# ---- uscita: lo scheletro e le sole armature
bpy.ops.object.select_all(action="DESELECT")
rig.select_set(True)
for o in armature:
    o.select_set(True)
fbx = os.path.join(out_dir, nome + "_armature.fbx")
bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, add_leaf_bones=False, bake_anim=False,
                         path_mode="COPY", embed_textures=False, apply_scale_options="FBX_SCALE_ALL",
                         mesh_smooth_type="FACE", use_armature_deform_only=True)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out_dir, nome + "_armature.blend"))
print("FATTO", fbx, "armature:", [(o.name, tri(o)) for o in armature])
