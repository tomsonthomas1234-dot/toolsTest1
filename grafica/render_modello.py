import bpy, sys, math, mathutils
fin, out = sys.argv[sys.argv.index("--") + 1:]
for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
bpy.ops.import_scene.fbx(filepath=fin)
for m in bpy.data.materials:
    if m.use_nodes:
        m.blend_method = "CLIP" if hasattr(m, "blend_method") else None
objs = [o for o in bpy.data.objects if o.type == "MESH"]
mn = mathutils.Vector((1e9,) * 3); mx = mathutils.Vector((-1e9,) * 3)
for o in objs:
    for c in o.bound_box:
        w = o.matrix_world @ mathutils.Vector(c)
        mn = mathutils.Vector(map(min, mn, w)); mx = mathutils.Vector(map(max, mx, w))
centro = (mn + mx) / 2; alt = (mx - mn).length
sc = bpy.context.scene
sc.render.engine = "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y = 800, 1000
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); sc.collection.objects.link(cam)
cam.location = centro + mathutils.Vector((0, -alt * 1.3, alt * 0.15))
d = centro - cam.location; cam.rotation_euler = d.to_track_quat("-Z", "Y").to_euler()
sc.camera = cam
sun = bpy.data.objects.new("sole", bpy.data.lights.new("sole", "SUN")); sun.data.energy = 4
sun.rotation_euler = (math.radians(45), 0, math.radians(30)); sc.collection.objects.link(sun)
w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs[0].default_value = (0.6, 0.68, 0.78, 1)
sc.render.filepath = out
bpy.ops.render.render(write_still=True)
