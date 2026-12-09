# Mette in fila un personaggio per ogni vestito di MakeHuman e fa una foto sola,
# per scegliere quali vestiti usare come base per quelli medievali.
# Uso: blender -b --python catalogo_vestiti.py -- <png_uscita>
import bpy, sys, os, math

out = sys.argv[sys.argv.index("--") + 1:][0]

import addon_utils
addon_utils.enable("bl_ext.user_default.mpfb", default_set=True)
from bl_ext.user_default.mpfb.services.humanservice import HumanService
from bl_ext.user_default.mpfb.services.locationservice import LocationService

for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
data = LocationService.get_user_data()
p = lambda *x: os.path.join(data, *x)

vestiti = ["male_casualsuit01", "male_casualsuit02", "male_casualsuit03", "male_casualsuit04",
           "male_casualsuit05", "male_casualsuit06", "male_elegantsuit01", "male_worksuit01",
           "female_casualsuit01", "female_casualsuit02", "female_elegantsuit01", "female_sportsuit01"]
for i, v in enumerate(vestiti):
    sesso = 0.0 if v.startswith("female") else 1.0
    b = HumanService.create_human(macro_detail_dict={"gender": sesso, "age": 0.5, "muscle": 0.6, "weight": 0.55,
        "height": 0.55, "proportions": 0.6, "cupsize": 0.5, "firmness": 0.5,
        "race": {"african": 0.1, "asian": 0.1, "caucasian": 0.8}})
    HumanService.set_character_skin(p("skins", "young_caucasian_male" if sesso else "young_caucasian_female",
        ("young_caucasian_male" if sesso else "young_caucasian_female") + ".mhmat"), b, skin_type="GAMEENGINE")
    for tipo, cosa in (("Clothes", v), ("Clothes", "shoes02")):
        HumanService.add_mhclo_asset(p("clothes", cosa, cosa + ".mhclo"), b, asset_type=tipo, subdiv_levels=0, material_type="GAMEENGINE")
    x = (i % 6) * 0.9
    y = (i // 6) * 1.6
    for o in [b] + list(b.children):
        if o.parent is None or o == b:
            o.location.x += x
            o.location.y += y
    print("messo", v)

sc = bpy.context.scene
sc.render.engine = "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y = 2400, 1400
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
sc.collection.objects.link(cam)
cam.location = (2.25, -6.5, 1.6)
cam.rotation_euler = (math.radians(84), 0, 0)
cam.data.lens = 32
sc.camera = cam
sun = bpy.data.objects.new("sole", bpy.data.lights.new("sole", "SUN"))
sun.data.energy = 3.5
sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(25))
sc.collection.objects.link(sun)
w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs[0].default_value = (0.55, 0.62, 0.72, 1)
sc.render.filepath = out
bpy.ops.render.render(write_still=True)
print("FATTO", out)
