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
# armatura, <nome>.armatura_Body_<tipo> (tipo come ArmorKind: Leather, Iron,
# Bone), con due materiali (l'armatura e la sua cintura). Le texture (1K) vanno
# in <nome>_textures accanto alle altre. In Unity le legge GiocatoreBuilder.cs.
import bpy, bmesh, sys, os, shutil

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
