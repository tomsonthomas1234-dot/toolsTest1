import bpy, sys
argv = sys.argv[sys.argv.index("--") + 1:]
for f in argv:
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    bpy.ops.import_scene.fbx(filepath=f)
    tot = 0
    for o in bpy.data.objects:
        if o.type == "MESH":
            n = sum(len(p.vertices) - 2 for p in o.data.polygons)
            tot += n
            print("  ", o.name, n, [m.name for m in o.data.materials])
    print("TOTALE", f.split("/")[-1], tot)
