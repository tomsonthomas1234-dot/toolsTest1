import bpy, sys, math
argv = sys.argv[sys.argv.index("--") + 1:]
out = argv[0]
sc = bpy.context.scene
sc.render.engine = "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y = 900, 1200
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
sc.collection.objects.link(cam)
cam.location = (1.6, -3.2, 1.35)
cam.rotation_euler = (math.radians(86), 0, math.radians(27))
cam.data.lens = 55
sc.camera = cam
sun = bpy.data.objects.new("sole", bpy.data.lights.new("sole", "SUN"))
sun.data.energy = 3.5
sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(35))
sc.collection.objects.link(sun)
w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs[0].default_value = (0.55, 0.62, 0.72, 1)
w.node_tree.nodes["Background"].inputs[1].default_value = 0.8
sc.render.filepath = out
bpy.ops.render.render(write_still=True)
