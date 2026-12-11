# Dagli alberi di genera_albero.py fa i livelli di dettaglio (LOD) per il gioco
# (backlog G14a): un FBX con tre copie dell'albero, dalla piu ricca alla piu
# leggera, che Unity mette in un LODGroup (NodiBuilder.cs nel client).
#
# Uso: blender -b --python lod_albero.py -- <albero.blend> <uscita.fbx>
#
# Il tronco si semplifica col Decimate (i rami sono tubi: reggono bene). Le
# foglie no: sono quadrati ritagliati, e decimati diventano schegge. Si tiene
# invece una foglia su N, a caso ma sempre la stessa, e le foglie rimaste si
# ingrandiscono di sqrt(N) attorno al loro centro: da lontano la chioma copre lo
# stesso cielo con meno foglie. Gli oggetti escono chiamati tronco_0, foglie_0,
# tronco_1... (senza il suffisso _LODn, cosi Unity non fa un LODGroup suo).
#
# L'albero si esporta dritto (Y in alto per Unity, trasformazioni applicate):
# i FBX di genera_albero.py arrivano coricati e ProvaStile li raddrizza a mano.
import bpy, bmesh, sys, os, random, math

blend, uscita = sys.argv[sys.argv.index("--") + 1:]
bpy.ops.wm.open_mainfile(filepath=blend)

# (rapporto del tronco, una foglia ogni N)
LIVELLI = [(1.0, 1), (0.35, 3), (0.12, 8)]

orig = [o for o in bpy.data.objects if o.type == "MESH"]
tronco = next(o for o in orig if not o.name.startswith("leaves"))
foglie = next((o for o in orig if o.name.startswith("leaves")), None)
for o in bpy.data.objects:
    if o.type != "MESH":
        bpy.data.objects.remove(o, do_unlink=True)


def tri(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


def copia(o, nome):
    c = o.copy()
    c.data = o.data.copy()
    c.name = nome
    c.data.name = nome
    bpy.context.collection.objects.link(c)
    return c


def attiva(o):
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    bpy.context.view_layer.objects.active = o


def sfoltisci(o, n, seme):
    """Tiene una foglia ogni n (una foglia = un pezzo connesso) e la ingrandisce."""
    if n <= 1:
        return
    bm = bmesh.new()
    bm.from_mesh(o.data)
    pezzi = pezzi_di(bm)
    rnd = random.Random(seme)
    via, scala = [], math.sqrt(n)
    for pezzo in pezzi:
        if rnd.random() * n >= 1.0:
            via.extend(pezzo)
            continue
        vs = {v for g in pezzo for v in g.verts}
        c = sum((v.co.copy() for v in vs), vs.copy().pop().co * 0) / len(vs)
        for v in vs:
            v.co = c + (v.co - c) * scala
    bmesh.ops.delete(bm, geom=via, context="FACES")
    bm.to_mesh(o.data)
    bm.free()
    print("  foglie: pezzi", len(pezzi), "tenuti circa", len(pezzi) // n)


def pezzi_di(bm):
    bm.faces.ensure_lookup_table()
    visti, pezzi = set(), []
    for f in bm.faces:
        if f.index in visti:
            continue
        pezzo, pila = [], [f]
        visti.add(f.index)
        while pila:
            g = pila.pop()
            pezzo.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in visti:
                        visti.add(h.index)
                        pila.append(h)
        pezzi.append(pezzo)
    return pezzi


def pota(o, massimo):
    """Se il Decimate non basta (le betulle sono fatte di tanti rametti staccati,
    che non si semplificano), toglie i rametti piu corti finche si sta sotto."""
    if tri(o) <= massimo:
        return
    bm = bmesh.new()
    bm.from_mesh(o.data)
    pezzi = pezzi_di(bm)

    def lungo(p):
        vs = [v.co for g in p for v in g.verts]
        return max((a - vs[0]).length for a in vs)
    pezzi.sort(key=lungo)
    conto = sum(len(g.verts) - 2 for g in bm.faces)
    via = []
    for p in pezzi[:-1]:            # il pezzo piu lungo (il fusto) resta sempre
        if conto <= massimo:
            break
        via.extend(p)
        conto -= sum(len(g.verts) - 2 for g in p)
    bmesh.ops.delete(bm, geom=via, context="FACES")
    bm.to_mesh(o.data)
    bm.free()


# triangoli massimi del tronco per livello: il tronco di LOD0 e gia a 60 mila
# (genera_albero.py), le betulle col tronco a 60 mila e 45 mila foglie passano
# i 100 mila del README e si potano un poco anche al primo livello
MASSIMO_TRONCO = [50000, 18000, 6000]

nuovi = []
for i, (rapporto, n) in enumerate(LIVELLI):
    t = copia(tronco, "tronco_%d" % i)
    if rapporto < 1.0:
        attiva(t)
        d = t.modifiers.new("dec", "DECIMATE")
        d.ratio = rapporto
        bpy.ops.object.modifier_apply(modifier="dec")
    pota(t, MASSIMO_TRONCO[i])
    nuovi.append(t)
    if foglie is not None:
        f = copia(foglie, "foglie_%d" % i)
        sfoltisci(f, n, 1000 + i)
        nuovi.append(f)
    print("LOD", i, "tronco", tri(t), "foglie", tri(f) if foglie is not None else 0)

for o in orig:
    bpy.data.objects.remove(o, do_unlink=True)

# dritto: le trasformazioni nella mesh, poi l'asse di Unity
bpy.ops.object.select_all(action="SELECT")
bpy.context.view_layer.objects.active = nuovi[0]
bpy.ops.object.transform_apply(location=False, rotation=True, scale=True)
z = [(o.matrix_world @ v.co).z for o in nuovi for v in o.data.vertices]
print("altezza", round(max(z) - min(z), 2), "piede", round(min(z), 2))

os.makedirs(os.path.dirname(uscita), exist_ok=True)
bpy.ops.export_scene.fbx(filepath=uscita, use_selection=True, path_mode="STRIP",
                         embed_textures=False, mesh_smooth_type="FACE",
                         apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                         bake_space_transform=True)
print("LOD_ALBERO fatto", uscita)
