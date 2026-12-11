# Livelli di dettaglio per un modello solido di Poly Haven che non li ha
# (backlog G14a: il ceppo tree_stump_01, 41 mila triangoli in un pezzo solo).
# Unisce le mesh, le semplifica col Decimate fino ai triangoli chiesti ed
# esporta un FBX con gli oggetti modello_0, modello_1... (senza il suffisso
# _LODn, cosi Unity non fa un LODGroup suo: lo fa NodiBuilder.cs).
#
# Uso: blender -b --python lod_modello.py -- <modello.fbx> <uscita.fbx> <triangoli,triangoli,...> [pezzi]
# es.  ... -- tree_stump_01_2k.fbx tree_stump_01_lod.fbx 8000,2500,800
#
# pezzi (facoltativo, G14b): i nomi degli oggetti da tenere, separati da
# virgole; gli altri si buttano. Serve per i set di Poly Haven, che hanno più
# rocce nello stesso file (rock_moss_set_01_rock04), e per i modelli che hanno
# già i loro LOD (boulder_01_LOD0: si parte dal più ricco). Più pezzi si
# uniscono tenendo il posto che hanno nel set.
# es.  ... -- rock_moss_set_02_2k.fbx pietrisco_lod.fbx 3000,1000,350 rock_moss_set_02_rock08,rock_moss_set_02_rock09
import bpy, sys, os

argomenti = sys.argv[sys.argv.index("--") + 1:]
entrata, uscita, conti = argomenti[:3]
conti = [int(x) for x in conti.split(",")]
pezzi = argomenti[3].split(",") if len(argomenti) > 3 else None

for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
bpy.ops.import_scene.fbx(filepath=entrata)
mesh = [o for o in bpy.data.objects if o.type == "MESH" and (pezzi is None or o.name in pezzi)]
if not mesh:
    raise SystemExit("nessun oggetto da tenere in %s (pezzi: %s)" % (entrata, pezzi))
for o in list(bpy.data.objects):
    if o not in mesh:
        bpy.data.objects.remove(o, do_unlink=True)
bpy.ops.object.select_all(action="DESELECT")
for o in mesh:
    o.select_set(True)
bpy.context.view_layer.objects.active = mesh[0]
if len(mesh) > 1:
    bpy.ops.object.join()
base = bpy.context.view_layer.objects.active
bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)


def tri(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


totale = tri(base)
nuovi = []
for i, n in enumerate(conti):
    c = base.copy()
    c.data = base.data.copy()
    c.name = c.data.name = "modello_%d" % i
    bpy.context.collection.objects.link(c)
    if n < totale:
        bpy.ops.object.select_all(action="DESELECT")
        c.select_set(True)
        bpy.context.view_layer.objects.active = c
        d = c.modifiers.new("dec", "DECIMATE")
        d.ratio = n / totale
        bpy.ops.object.modifier_apply(modifier="dec")
    nuovi.append(c)
    print("LOD", i, tri(c), "triangoli")
bpy.data.objects.remove(base, do_unlink=True)

bpy.ops.object.select_all(action="DESELECT")
for o in nuovi:
    o.select_set(True)
os.makedirs(os.path.dirname(uscita), exist_ok=True)
bpy.ops.export_scene.fbx(filepath=uscita, use_selection=True, path_mode="STRIP",
                         embed_textures=False, mesh_smooth_type="FACE",
                         apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                         bake_space_transform=True)
print("LOD_MODELLO fatto", uscita)
