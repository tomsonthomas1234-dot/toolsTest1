# Crea un personaggio MPFB per la prova di stile ed esportalo in FBX per Unity.
# Uso: blender -b --python crea_personaggio.py -- <cartella_uscita> <nome> <sesso 0..1> <pelle> <capelli> <vestito|x> [stile]
# Con lo stile (contadino, popolana, soldato: vedi medioevo.STILI) il vestito lo sceglie lo stile.
import bpy, sys, os, shutil

argv = sys.argv[sys.argv.index("--") + 1:]
out_dir, nome, sesso, pelle, capelli, vestito = argv[0], argv[1], float(argv[2]), argv[3], argv[4], argv[5]
stile = argv[6] if len(argv) > 6 else None
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import medioevo
if stile:
    vestito = medioevo.STILI[stile][0]
os.makedirs(out_dir, exist_ok=True)

import addon_utils
addon_utils.enable("bl_ext.user_default.mpfb", default_set=True)
from bl_ext.user_default.mpfb.services.humanservice import HumanService
from bl_ext.user_default.mpfb.services.locationservice import LocationService

for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)

data = LocationService.get_user_data()
def p(*parti):
    f = os.path.join(data, *parti)
    if not os.path.exists(f):
        raise SystemExit("manca " + f)
    return f

macro = {
    "gender": sesso, "age": 0.5, "muscle": 0.62, "weight": 0.55, "height": 0.55,
    "proportions": 0.6, "cupsize": 0.5, "firmness": 0.5,
    "race": {"african": 0.15, "asian": 0.1, "caucasian": 0.75},
}
basemesh = HumanService.create_human(macro_detail_dict=macro)
basemesh.name = nome

HumanService.set_character_skin(p("skins", pelle, pelle + ".mhmat"), basemesh, skin_type="GAMEENGINE")

rig = HumanService.add_builtin_rig(basemesh, "mixamo_unity")
rig.name = nome + "_rig"

def veste(tipo, *parti):
    HumanService.add_mhclo_asset(p(*parti), basemesh, asset_type=tipo, subdiv_levels=0, material_type="GAMEENGINE")

veste("Eyes", "eyes", "low-poly", "low-poly.mhclo")
veste("Eyebrows", "eyebrows", "eyebrow001", "eyebrow001.mhclo")
veste("Eyelashes", "eyelashes", "eyelashes01", "eyelashes01.mhclo")
veste("Hair", "hair", capelli, capelli + ".mhclo")
veste("Clothes", "clothes", vestito, vestito + ".mhclo")
veste("Clothes", "clothes", "shoes02", "shoes02.mhclo")


# Toglie la pelle che sta sotto i vestiti (gruppi "delete" dei vestiti) applicando i modificatori maschera.
bpy.ops.object.select_all(action="DESELECT")
for o in bpy.data.objects:
    if o.type != "MESH":
        continue
    bpy.context.view_layer.objects.active = o
    if o.data.shape_keys:
        o.select_set(True)
        bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
        o.select_set(False)
    for m in list(o.modifiers):
        if m.type in ("MASK", "SUBSURF"):
            try:
                bpy.ops.object.modifier_apply(modifier=m.name)
            except Exception as e:
                print("modificatore non applicato", o.name, m.name, e)

# Copia le texture accanto all'FBX
tex_dir = os.path.join(out_dir, nome + "_textures")
os.makedirs(tex_dir, exist_ok=True)
for img in bpy.data.images:
    if img.filepath:
        src = bpy.path.abspath(img.filepath)
        if os.path.exists(src):
            dst = os.path.join(tex_dir, nome + "_" + os.path.basename(src))
            shutil.copyfile(src, dst)
            img.filepath = dst

if stile:
    for o in bpy.data.objects:
        if o.type == "MESH" and o.name.endswith("." + vestito):
            medioevo.allunga(o, medioevo.STILI[stile][1])
            medioevo.ritingi(o, medioevo.STILI[stile][1], tex_dir, nome + "_" + vestito)
        elif o.type == "MESH" and o.name.endswith(".shoes02"):
            medioevo.ritingi(o, medioevo.CUOIO_SCARPE, tex_dir, nome + "_shoes02")
    vest = next(o for o in bpy.data.objects if o.type == "MESH" and o.name.endswith("." + vestito))
    acc = medioevo.ACCESSORI.get(stile, {})
    if "cintura" in acc:
        pz, z0, z1 = acc["cintura"]
        medioevo.fascia(vest, pz, z0, z1, 0.008, nome + "_cintura", tex_dir, medioevo.CUOIO_CINTURA, nome + ".cintura")
    if "gambali" in acc:
        pz, z0, z1 = acc["gambali"]
        medioevo.fascia(vest, pz, z0, z1, 0.006, nome + "_gambali", tex_dir, medioevo.CUOIO_GAMBALI, nome + ".gambali")
    # le immagini già caricate vanno rilette dal disco
    for img in bpy.data.images:
        if img.filepath:
            img.reload()

bpy.ops.object.select_all(action="SELECT")
fbx = os.path.join(out_dir, nome + ".fbx")
bpy.ops.export_scene.fbx(filepath=fbx, use_selection=True, add_leaf_bones=False, bake_anim=False,
                         path_mode="COPY", embed_textures=False, apply_scale_options="FBX_SCALE_ALL",
                         mesh_smooth_type="FACE", use_armature_deform_only=True)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out_dir, nome + ".blend"))
conta = {o.type: 0 for o in bpy.data.objects}
for o in bpy.data.objects:
    conta[o.type] += 1
print("FATTO", fbx, conta, "triangoli:", sum(len(o.data.polygons) for o in bpy.data.objects if o.type == "MESH"))
