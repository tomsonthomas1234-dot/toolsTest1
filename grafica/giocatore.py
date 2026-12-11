# Il corpo del giocatore (backlog G15b): dal contadino di crea_personaggio.py un
# personaggio più leggero, con la tunica staccata dai calzoni, pronto per Unity.
#
#   blender -b <contadino.blend> --python giocatore.py -- <cartella_uscita> <nome> [triangoli]
#
# es. blender -b asset-esterni\mpfb\uscita\contadino.blend --python giocatore.py -- asset-esterni\mpfb\uscita giocatore_m 15000
#
# Cosa fa:
#  - il vestito (male_casualsuit02, già ritinto da medioevo.py) diventa due
#    oggetti con due materiali: <nome>.tunica, che in Unity prende il colore di
#    fazione, e <nome>.brache, che resta di lana scura;
#  - camminando la coscia bucava la tunica (la "macchia scura" vista in G15a):
#    la gonna della tunica prende in parte i pesi delle cosce, e i calzoni
#    coperti dalla tunica (sopra l'orlo) si tolgono;
#  - corpo, scarpe e capelli passano dal Decimate finché il totale sta sotto
#    il numero di triangoli (16 mila al massimo per la regola di G); vestito,
#    cintura, gambali, occhi, ciglia e sopracciglia restano come sono;
#  - texture copiate col nome del personaggio davanti (Unity confonde le
#    texture con lo stesso nome), FBX e .blend nella cartella d'uscita.
import bpy, bmesh, sys, os, shutil
from mathutils import kdtree

argv = sys.argv[sys.argv.index("--") + 1:]
out_dir, nome = argv[0], argv[1]
obiettivo = int(argv[2]) if len(argv) > 2 else 15000
os.makedirs(out_dir, exist_ok=True)

VESTITO = "male_casualsuit02"
# chi si alleggerisce e quanto pesa sul totale (il resto non si tocca)
ALLEGGERIRE = {"body": 0.72, "shoes02": 0.1, "short02": 0.18}
COPERTI = 0.02   # sopra l'orlo della tunica più questo, i calzoni si tolgono
FIANCHI = 0.95   # sotto questa altezza la gonna della tunica segue anche le cosce...
COSCE = 0.6      # ...fino a questa parte all'orlo


def tri(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


def mesh_finisce(suff):
    for o in bpy.data.objects:
        if o.type == "MESH" and (o.name.endswith("." + suff) or (suff == "body" and "." not in o.name)):
            return o
    return None


vecchio = next(o.name for o in bpy.data.objects if o.type == "ARMATURE").replace("_rig", "")

# ---- texture col nome nuovo davanti
tex_dir = os.path.join(out_dir, nome + "_textures")
os.makedirs(tex_dir, exist_ok=True)
for img in list(bpy.data.images):   # list: cambiare il nome riordina la collezione
    if not img.filepath:
        continue
    src = bpy.path.abspath(img.filepath)
    if not os.path.exists(src) or os.path.dirname(os.path.abspath(src)) == os.path.abspath(tex_dir):
        continue
    base = os.path.basename(src)
    if base.startswith(vecchio + "_"):
        base = base[len(vecchio) + 1:]
    dst = os.path.join(tex_dir, nome + "_" + base)
    shutil.copyfile(src, dst)
    img.filepath = dst
    img.name = os.path.basename(dst)
    # anche i file accanto che il .blend non usa ma Unity sì (normal map trovate per nome)
    for f in os.listdir(os.path.dirname(src)):
        if f.startswith(vecchio + "_") and not os.path.exists(os.path.join(tex_dir, nome + f[len(vecchio):])):
            shutil.copyfile(os.path.join(os.path.dirname(src), f), os.path.join(tex_dir, nome + f[len(vecchio):]))

# ---- tunica e calzoni separati
vest = mesh_finisce(VESTITO)
bm = bmesh.new()
bm.from_mesh(vest.data)
bm.faces.ensure_lookup_table()
visti, pezzi = set(), []
for f in bm.faces:
    if f.index in visti:
        continue
    pila, fs = [f], []
    visti.add(f.index)
    while pila:
        g = pila.pop(); fs.append(g.index)
        for e in g.edges:
            for h in e.link_faces:
                if h.index not in visti:
                    visti.add(h.index); pila.append(h)
    pezzi.append(fs)
bm.free()
pezzi.sort(key=lambda fs: -len(fs))   # stesso ordine di medioevo: 0 la tunica, poi i calzoni
tunica_facce = set(pezzi[0])
print("vestito: pezzi", [len(p) for p in pezzi])


def tieni(obj, facce):
    b = bmesh.new()
    b.from_mesh(obj.data)
    b.faces.ensure_lookup_table()
    bmesh.ops.delete(b, geom=[f for f in b.faces if f.index not in facce], context="FACES")
    b.to_mesh(obj.data)
    b.free()
    obj.data.update()


brache = vest.copy()
brache.data = vest.data.copy()
for c in vest.users_collection:
    c.objects.link(brache)
tieni(vest, tunica_facce)
tieni(brache, {i for p in pezzi[1:] for i in p})
vest.name, brache.name = nome + ".tunica", nome + ".brache"
for o, m in ((vest, "tunica"), (brache, "brache")):
    mat = o.data.materials[0].copy()
    mat.name = nome + "." + m
    o.data.materials[0] = mat

# La gonna della tunica (sotto i fianchi) seguiva solo i fianchi, le cosce no:
# camminando la coscia usciva davanti alla stoffa. Ogni suo vertice prende in
# parte i pesi dei calzoni più vicini (le cosce), di più verso l'orlo, come si
# fa con le gonne nei giochi; i pesi dei calzoni si leggono prima di tagliarli.
mw, mt = brache.matrix_world, vest.matrix_world
orlo = min((mt @ v.co).z for v in vest.data.vertices)
bv = brache.data.vertices
kd = kdtree.KDTree(len(bv))
for v in bv:
    kd.insert(mw @ v.co, v.index)
kd.balance()
seguiti = 0
for v in vest.data.vertices:
    w = mt @ v.co
    if w.z >= FIANCHI:
        continue
    t = COSCE * min(1.0, (FIANCHI - w.z) / (FIANCHI - orlo))
    vicini = kd.find_n(w, 8)
    pesi = {}
    for g in v.groups:
        pesi[g.group] = pesi.get(g.group, 0.0) + g.weight * (1 - t)
    for _, i, _ in vicini:
        for g in bv[i].groups:
            pesi[g.group] = pesi.get(g.group, 0.0) + g.weight * t / len(vicini)
    s = sum(pesi.values()) or 1.0
    for gi in [g.group for g in v.groups]:
        vest.vertex_groups[gi].remove([v.index])
    for gi, p in pesi.items():
        if p / s > 0.001:
            vest.vertex_groups[gi].add([v.index], p / s, "REPLACE")
    seguiti += 1
print("gonna che segue le cosce:", seguiti, "vertici sotto", FIANCHI, "m, orlo a", round(orlo, 2), "m")
# Sopra l'orlo i calzoni non si vedono: si tolgono (anche la pelle sotto non
# c'è più, la tolse crea_personaggio.py).
b = bmesh.new(); b.from_mesh(brache.data)
via = [f for f in b.faces if min((mw @ v.co).z for v in f.verts) > orlo + COPERTI]
bmesh.ops.delete(b, geom=via, context="FACES")
b.to_mesh(brache.data); b.free(); brache.data.update()
print("calzoni tolti sotto la tunica:", len(via), "facce sopra", round(orlo + COPERTI, 2), "m")

# ---- Decimate
fissi = sum(tri(o) for o in bpy.data.objects if o.type == "MESH") - \
        sum(tri(mesh_finisce(k)) for k in ALLEGGERIRE if mesh_finisce(k))
resta = obiettivo - fissi
for k, quota in ALLEGGERIRE.items():
    o = mesh_finisce(k)
    if o is None:
        print("manca", k); continue
    prima = tri(o)
    voluto = resta * quota
    if voluto >= prima:
        continue
    bpy.context.view_layer.objects.active = o
    m = o.modifiers.new("alleggerisci", "DECIMATE")
    m.decimate_type = "COLLAPSE"
    m.ratio = voluto / prima
    m.use_collapse_triangulate = True
    # il Decimate va prima dell'Armature
    bpy.ops.object.modifier_move_to_index(modifier=m.name, index=0)
    bpy.ops.object.modifier_apply(modifier=m.name)
    print("alleggerito", o.name, prima, "->", tri(o))

# ---- nomi nuovi e uscita
for o in bpy.data.objects:
    if o.name.startswith(vecchio):
        o.name = nome + o.name[len(vecchio):]
for m in bpy.data.materials:
    if m.name.startswith(vecchio + "."):
        m.name = nome + m.name[len(vecchio):]

bpy.ops.object.select_all(action="SELECT")
fbx = os.path.join(out_dir, nome + ".fbx")
bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, add_leaf_bones=False, bake_anim=False,
                         path_mode="COPY", embed_textures=False, apply_scale_options="FBX_SCALE_ALL",
                         mesh_smooth_type="FACE", use_armature_deform_only=True)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out_dir, nome + ".blend"))
for o in sorted((o for o in bpy.data.objects if o.type == "MESH"), key=lambda o: -tri(o)):
    print("PEZZO", o.name, tri(o), [m.name for m in o.data.materials])
print("FATTO", fbx, "triangoli:", sum(tri(o) for o in bpy.data.objects if o.type == "MESH"))
