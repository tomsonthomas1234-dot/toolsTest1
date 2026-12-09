# Spada e scudo tondo fatti a mano per la prova di stile, esportati in FBX.
# Uso: blender -b --python armi.py -- <cartella_uscita>
# Materiali per nome: acciaio, ferro, cuoio, legno (Unity li rifà da sé).
# Spada: impugnatura centrata nell'origine, lama verso +Z.
# Scudo: centro dell'impugnatura nell'origine, faccia dipinta verso -Y.
import bpy, bmesh, sys, os, math

out = sys.argv[sys.argv.index("--") + 1:][0]
os.makedirs(out, exist_ok=True)
LEGNO = r"C:\precursori\asset-esterni\polyhaven\texture\wood_planks_grey\wood_planks_grey_diff_2k.jpg"


def pulisci():
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)


def mat(nome, colore, metallo, ruvido, tex=None):
    m = bpy.data.materials.get(nome) or bpy.data.materials.new(nome)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*colore, 1)
    b.inputs["Metallic"].default_value = metallo
    b.inputs["Roughness"].default_value = ruvido
    if tex:
        t = m.node_tree.nodes.new("ShaderNodeTexImage")
        t.image = bpy.data.images.load(tex)
        m.node_tree.links.new(t.outputs["Color"], b.inputs["Base Color"])
    return m


def liscio(o, angolo=40):
    for p in o.data.polygons:
        p.use_smooth = True
    if hasattr(o.data, "set_sharp_from_angle"):
        o.data.set_sharp_from_angle(angle=math.radians(angolo))


def unisci(oggetti, nome):
    bpy.ops.object.select_all(action="DESELECT")
    for o in oggetti:
        o.select_set(True)
    bpy.context.view_layer.objects.active = oggetti[0]
    bpy.ops.object.join()
    o = bpy.context.active_object
    o.name = nome
    bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
    return o


def esporta(nome):
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.export_scene.fbx(filepath=os.path.join(out, nome + ".fbx"), use_selection=True,
                             apply_scale_options="FBX_SCALE_ALL", mesh_smooth_type="FACE",
                             path_mode="COPY", embed_textures=False)
    print("FATTO", nome, sum(len(o.data.polygons) for o in bpy.data.objects if o.type == "MESH"), "facce")


# ---------------------------------------------------------------- spada
pulisci()
acciaio = mat("acciaio", (0.62, 0.63, 0.66), 1.0, 0.3)
ferro = mat("ferro", (0.25, 0.24, 0.23), 1.0, 0.55)
cuoio = mat("cuoio", (0.18, 0.1, 0.05), 0.0, 0.7)

# lama: losanga in sezione, si stringe verso la punta
bm = bmesh.new()
L, W0, W1, T = 0.78, 0.05, 0.03, 0.006
anelli = []
for i, z in enumerate([0.0, 0.25, 0.5, 0.7, L]):
    w = W0 + (W1 - W0) * (z / 0.7) if z <= 0.7 else 0.0
    t = T if z < L else 0.0
    anelli.append([bm.verts.new((x, y, z + 0.09)) for x, y in ((-w / 2, 0), (0, t), (w / 2, 0), (0, -t))])
for a, b in zip(anelli, anelli[1:]):
    for k in range(4):
        bm.faces.new((a[k], a[(k + 1) % 4], b[(k + 1) % 4], b[k]))
bm.faces.new(list(reversed(anelli[0])))
bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)
me = bpy.data.meshes.new("lama"); bm.to_mesh(me); bm.free()
lama = bpy.data.objects.new("lama", me); bpy.context.collection.objects.link(lama)
lama.data.materials.append(acciaio)

bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, 0.08))
elsa = bpy.context.active_object; elsa.scale = (0.2, 0.025, 0.022); elsa.data.materials.append(ferro)
bpy.ops.mesh.primitive_cylinder_add(vertices=12, radius=0.016, depth=0.15, location=(0, 0, 0.0))
impugnatura = bpy.context.active_object; impugnatura.data.materials.append(cuoio)
bpy.ops.mesh.primitive_uv_sphere_add(segments=12, ring_count=8, radius=0.026, location=(0, 0, -0.085))
pomo = bpy.context.active_object; pomo.scale = (1, 0.7, 0.9); pomo.data.materials.append(ferro)
spada = unisci([lama, elsa, impugnatura, pomo], "spada")
liscio(spada, 30)
esporta("spada")

# ---------------------------------------------------------------- scudo
pulisci()
legno = mat("legno", (1, 1, 1), 0.0, 0.8, LEGNO)
ferro = mat("ferro", (0.25, 0.24, 0.23), 1.0, 0.55)
cuoio = mat("cuoio", (0.18, 0.1, 0.05), 0.0, 0.7)
R = 0.38
bpy.ops.mesh.primitive_cylinder_add(vertices=40, radius=R, depth=0.025, location=(0, 0, 0), rotation=(math.radians(90), 0, 0))
disco = bpy.context.active_object
disco.data.materials.append(legno)
# UV piana sulla faccia: assi verticali
bpy.ops.object.transform_apply(rotation=True)
me = disco.data
uv = me.uv_layers.active.data
for p in me.polygons:
    for li in p.loop_indices:
        co = me.vertices[me.loops[li].vertex_index].co
        uv[li].uv = (co.x / (2 * R) + 0.5, co.z / (2 * R) + 0.5)
bpy.ops.mesh.primitive_torus_add(major_radius=R, minor_radius=0.014, major_segments=40, minor_segments=8, rotation=(math.radians(90), 0, 0))
bordo = bpy.context.active_object; bordo.data.materials.append(ferro)
bpy.ops.mesh.primitive_uv_sphere_add(segments=16, ring_count=8, radius=0.08, location=(0, -0.012, 0))
umbone = bpy.context.active_object; umbone.scale = (1, 0.55, 1); umbone.data.materials.append(ferro)
# impugnatura dietro, al centro (dove va la mano)
bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0.05, 0))
maniglia = bpy.context.active_object; maniglia.scale = (0.03, 0.03, 0.14); maniglia.data.materials.append(cuoio)
scudo = unisci([disco, bordo, umbone, maniglia], "scudo")
# origine all'impugnatura: sposta tutto indietro così la mano sta nell'origine
for v in scudo.data.vertices:
    v.co.y -= 0.05
liscio(scudo, 35)
esporta("scudo")
