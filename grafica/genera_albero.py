# Genera un albero da un preset di Sapling Tree Gen, lo converte in mesh ed esporta FBX + texture.
# Uso: blender -b --python genera_albero.py -- <preset> <seme> <cartella_uscita> <nome>
import bpy, sys, os, ast, shutil
preset, seme, out_dir, nome, foglie = sys.argv[sys.argv.index("--") + 1:]
os.makedirs(out_dir, exist_ok=True)
import addon_utils
addon_utils.enable("bl_ext.user_default.sapling_tree_gen", default_set=True)
S = os.path.dirname(sys.modules["bl_ext.user_default.sapling_tree_gen"].__file__)
testo = open(os.path.join(S, "presets", preset + ".py"), encoding="utf-8").read()
diz = ast.literal_eval(testo[testo.index("{"):])
diz["seed"] = int(seme)
diz["makeMesh"] = False
# risoluzione da gioco: meno anelli e meno segmenti per ramo
diz["resU"] = 2
diz["bevelRes"] = 0
diz["curveRes"] = tuple(max(1, int(c) // 3) for c in diz["curveRes"])
diz["showLeaves"] = True
diz["leaves"] = max(1, round(diz["leaves"] * float(foglie)))
diz["leafScale"] = diz["leafScale"] * (1.0 / float(foglie)) ** 0.5
for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
props = bpy.ops.curve.tree_add.get_rna_type().properties.keys()
kw = {k: v for k, v in diz.items() if k in props}
r = bpy.ops.curve.tree_add(**kw)
print("tree_add", r, "oggetti:", [(o.name, o.type) for o in bpy.data.objects])
# tutto in mesh
for o in list(bpy.data.objects):
    if o.type == "CURVE":
        bpy.ops.object.select_all(action="DESELECT")
        o.select_set(True)
        bpy.context.view_layer.objects.active = o
        o.data.bevel_resolution = 1
        o.data.resolution_u = 2
        bpy.ops.object.convert(target="MESH")
for o in list(bpy.data.objects):
    if o.type != "MESH":
        continue
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    bpy.context.view_layer.objects.active = o
    if o.modifiers:
        bpy.ops.object.convert(target="MESH")
for o in list(bpy.data.objects):
    if o.type != "MESH":
        bpy.data.objects.remove(o, do_unlink=True)
tex_dir = os.path.join(out_dir, nome + "_textures")
os.makedirs(tex_dir, exist_ok=True)
for img in bpy.data.images:
    if img.filepath:
        src = bpy.path.abspath(img.filepath)
        if os.path.exists(src):
            dst = os.path.join(tex_dir, os.path.basename(src))
            shutil.copyfile(src, dst)
            img.filepath = dst
tri = 0
for o in bpy.data.objects:
    bpy.context.view_layer.objects.active = o
    for m in list(o.modifiers):
        try:
            bpy.ops.object.modifier_apply(modifier=m.name)
        except Exception as e:
            print("mod", e)
    n = sum(len(p.vertices) - 2 for p in o.data.polygons)
    if o.name.startswith("tree") and n > 60000:
        d = o.modifiers.new("dec", "DECIMATE")
        d.ratio = 60000 / n
        bpy.ops.object.modifier_apply(modifier="dec")
    tri += sum(len(p.vertices) - 2 for p in o.data.polygons)
    print("  ", o.name, sum(len(p.vertices) - 2 for p in o.data.polygons), [m.name for m in o.data.materials])
bpy.ops.object.select_all(action="SELECT")
bpy.ops.export_scene.fbx(filepath=os.path.join(out_dir, nome + ".fbx"), use_selection=True, path_mode="COPY",
                         embed_textures=False, mesh_smooth_type="FACE", apply_scale_options="FBX_SCALE_ALL")
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out_dir, nome + ".blend"))
print("ALBERO", nome, "triangoli", tri)
