# Ridipinge i vestiti MakeHuman con stoffe medievali (lino, lana, cuoio, maglia di ferro).
# Ogni vestito è fatto di pezzi staccati (camicia, pantaloni, giacca...): a ogni pezzo
# si dà una stoffa, ripetuta sulla sua UV con la scala giusta, e si tiene la normal map
# originale (pieghe, cuciture) fusa con quella della stoffa. Il risultato sovrascrive
# <vestito>_diffuse.png e <vestito>_normal.png nella cartella texture del personaggio.
import bpy, bmesh, os, math
import numpy as np

STOFFE = r"C:\precursori\asset-esterni\stoffe"
LATO = 2048


def _file_stoffa(nome):
    d = os.path.join(STOFFE, nome)
    fs = os.listdir(d)
    def trova(*suff):
        for f in fs:
            fl = f.lower()
            if any(fl.endswith(s) for s in suff):
                return os.path.join(d, f)
        return None
    return trova("_diff_2k.jpg", "_color.jpg"), trova("_nor_gl_2k.jpg", "_normalgl.jpg")


_cache = {}
def _immagine(percorso, lato=None):
    """Carica un'immagine come array float (h, w, 4), riga 0 in basso come in Blender."""
    key = (percorso, lato)
    if key in _cache:
        return _cache[key]
    img = bpy.data.images.load(percorso, check_existing=False)
    img.colorspace_settings.name = "Non-Color"
    if lato and (img.size[0] != lato or img.size[1] != lato):
        img.scale(lato, lato)
    w, h = img.size
    a = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(a)
    a = a.reshape(h, w, 4)
    bpy.data.images.remove(img)
    _cache[key] = a
    return a


def _salva(arr, percorso):
    h, w = arr.shape[:2]
    img = bpy.data.images.new(os.path.basename(percorso), w, h, alpha=True, float_buffer=False)
    img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(np.ascontiguousarray(arr, dtype=np.float32).ravel())
    img.filepath_raw = percorso
    img.file_format = "PNG"
    img.save()
    bpy.data.images.remove(img)


def _isole(obj):
    """Facce raggruppate per pezzo staccato, dal più grande al più piccolo."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.faces.ensure_lookup_table()
    uvl = bm.loops.layers.uv.active
    visti, isole = set(), []
    for f in bm.faces:
        if f.index in visti:
            continue
        pila, fs = [f], []
        visti.add(f.index)
        while pila:
            g = pila.pop()
            fs.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in visti:
                        visti.add(h.index)
                        pila.append(h)
        tri = []
        area3d = areauv = 0.0
        for g in fs:
            uv = [l[uvl].uv.copy() for l in g.loops]
            co = [l.vert.co.copy() for l in g.loops]
            for k in range(1, len(uv) - 1):
                tri.append((uv[0], uv[k], uv[k + 1]))
                area3d += ((co[k] - co[0]).cross(co[k + 1] - co[0])).length / 2
                areauv += abs((uv[k] - uv[0]).cross(uv[k + 1] - uv[0])) / 2
        isole.append({"tri": tri, "metri_per_uv": math.sqrt(area3d / max(areauv, 1e-9))})
    bm.free()
    isole.sort(key=lambda i: -len(i["tri"]))
    return isole


def _rasterizza(mask, tri, valore):
    n = mask.shape[0]
    for a, b, c in tri:
        pa, pb, pc = np.array(a) * n, np.array(b) * n, np.array(c) * n
        x0, x1 = int(max(0, min(pa[0], pb[0], pc[0]) - 1)), int(min(n - 1, max(pa[0], pb[0], pc[0]) + 1))
        y0, y1 = int(max(0, min(pa[1], pb[1], pc[1]) - 1)), int(min(n - 1, max(pa[1], pb[1], pc[1]) + 1))
        if x1 < x0 or y1 < y0:
            continue
        xs, ys = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
        v0, v1 = pb - pa, pc - pa
        den = v0[0] * v1[1] - v1[0] * v0[1]
        if abs(den) < 1e-12:
            continue
        px, py = xs - pa[0], ys - pa[1]
        u = (px * v1[1] - v1[0] * py) / den
        v = (v0[0] * py - px * v0[1]) / den
        tol = 1.5 / max(1.0, math.sqrt(abs(den)))  # un pixel di margine sui bordi
        dentro = (u >= -tol) & (v >= -tol) & (u + v <= 1 + tol)
        sub = mask[y0:y1 + 1, x0:x1 + 1]
        sub[dentro] = valore


def _ripeti(tex, n, scala):
    """Stoffa ripetuta 'scala' volte sul lato della UV, campionata a n x n."""
    h, w = tex.shape[:2]
    ix = (np.floor((np.arange(n) + 0.5) / n * scala * w).astype(int)) % w
    iy = (np.floor((np.arange(n) + 0.5) / n * scala * h).astype(int)) % h
    return tex[iy][:, ix]


def ritingi(obj, parti, tex_dir, nome_file):
    """parti: lista, una voce per pezzo (dal più grande), ognuna
    dict(stoffa=..., tinta=(r,g,b), grigio=bool, metri=lato della ripetizione)."""
    n = LATO
    isole = _isole(obj)
    mask = np.full((n, n), -1, dtype=np.int16)
    for i, isola in enumerate(isole):
        _rasterizza(mask, isola["tri"], min(i, len(parti) - 1))
    # i pixel fuori dalle isole prendono il pezzo più vicino (orizzontalmente), per non avere bordi neri
    for _ in range(8):
        vuoti = mask < 0
        if not vuoti.any():
            break
        sx = np.roll(mask, 1, axis=1); dx = np.roll(mask, -1, axis=1)
        su = np.roll(mask, 1, axis=0); giu = np.roll(mask, -1, axis=0)
        for vic in (sx, dx, su, giu):
            m = (mask < 0) & (vic >= 0)
            mask[m] = vic[m]
    mask[mask < 0] = 0

    orig_nor_path = os.path.join(tex_dir, nome_file + "_normal.png")
    if os.path.exists(orig_nor_path):
        nor0 = _immagine(orig_nor_path, n)[..., :3] * 2 - 1
    else:
        nor0 = np.zeros((n, n, 3), np.float32); nor0[..., 2] = 1

    col = np.zeros((n, n, 4), np.float32); col[..., 3] = 1
    met = np.zeros((n, n, 4), np.float32); met[..., 3] = 0.15  # R = metallo, A = lucentezza
    nor = np.zeros((n, n, 3), np.float32)
    usati = sorted(set(int(x) for x in np.unique(mask)))
    for pi in usati:
        p = parti[pi]
        isola = isole[min(pi, len(isole) - 1)]
        scala = isola["metri_per_uv"] / p.get("metri", 0.35)
        fd, fn = _file_stoffa(p["stoffa"])
        d = _ripeti(_immagine(fd), n, scala)[..., :3]
        # le jpg sono sRGB: le teniamo in sRGB e tingiamo lì, poi si salva come sono
        if p.get("grigio", True):
            l = d @ np.array([0.3, 0.59, 0.11], np.float32)
            l = l / max(1e-3, float(l.mean())) * 0.5
            d = np.repeat(l[..., None], 3, axis=2)
            d = d * np.array(p["tinta"], np.float32) * 2.0
        else:
            d = d * np.array(p.get("tinta", (1, 1, 1)), np.float32)
        m = mask == pi
        col[m, :3] = np.clip(d[m], 0, 1)
        if "metallo" in p:
            met[m, 0], met[m, 3] = p["metallo"]
        nn = _ripeti(_immagine(fn), n, scala)[..., :3] * 2 - 1 if fn else np.dstack([np.zeros((n, n)), np.zeros((n, n)), np.ones((n, n))])
        forza = p.get("rilievo", 1.0)
        # fusione "whiteout": somma le pendenze, moltiplica la z
        b = np.dstack([nor0[..., 0] + nn[..., 0] * forza, nor0[..., 1] + nn[..., 1] * forza, nor0[..., 2] * nn[..., 2]])
        b /= np.linalg.norm(b, axis=2, keepdims=True) + 1e-6
        nor[m] = b[m]

    _salva(col, os.path.join(tex_dir, nome_file + "_diffuse.png"))
    nout = np.ones((n, n, 4), np.float32)
    nout[..., :3] = nor * 0.5 + 0.5
    _salva(nout, os.path.join(tex_dir, nome_file + "_normal.png"))
    if any("metallo" in p for p in parti):
        _salva(met, os.path.join(tex_dir, nome_file + "_metallic.png"))
    print("ritinto", obj.name, "pezzi", len(isole), "usati", usati)


# Stili: vestito di base e stoffa per ogni pezzo (dal più grande).
CUOIO_SCARPE = [dict(stoffa="Leather014", tinta=(0.3, 0.2, 0.12), metri=0.25)]
STILI = {
    "contadino": ("male_casualsuit02", [
        dict(stoffa="hessian_230", tinta=(0.62, 0.52, 0.38), metri=0.3),          # camiciotto di tela grezza
        dict(stoffa="poly_wool_herringbone", tinta=(0.33, 0.25, 0.17), metri=0.3),  # brache di lana
    ]),
    "soldato": ("male_casualsuit05", [
        dict(stoffa="Chainmail002", grigio=False, tinta=(0.8, 0.8, 0.82), metri=0.12, rilievo=1.5),  # cotta di maglia
        dict(stoffa="poly_wool_herringbone", tinta=(0.22, 0.2, 0.18), metri=0.3),   # brache
        dict(stoffa="Fabric061", tinta=(0.5, 0.14, 0.1), metri=0.3),                # imbottito sotto
        dict(stoffa="Fabric061", tinta=(0.5, 0.14, 0.1), metri=0.3),                # colletto
    ]),
    "popolana": ("female_elegantsuit01", [
        dict(stoffa="rough_linen", tinta=(0.78, 0.72, 0.6), metri=0.25),            # camicia di lino
        dict(stoffa="poly_wool_herringbone", tinta=(0.28, 0.33, 0.22), metri=0.3),  # gonna di lana
    ]),
}


def allunga(obj, parti):
    """Allunga i pezzi che hanno 'allunga': (z_da, z_a) — i vertici sotto z_da si
    stirano verso il basso fino a z_a, e il fondo si allarga ('svasa') per non
    far bucare le gambe. Va fatto in posa di riposo, prima di esportare."""
    import mathutils
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.verts.ensure_lookup_table()
    # pezzi = componenti connesse di vertici, dal più grande (stesso ordine di _isole: per facce)
    visti, pezzi = set(), []
    for v in bm.verts:
        if v.index in visti:
            continue
        pila, vs = [v], []
        visti.add(v.index)
        while pila:
            w = pila.pop(); vs.append(w)
            for e in w.link_edges:
                u = e.other_vert(w)
                if u.index not in visti:
                    visti.add(u.index); pila.append(u)
        pezzi.append(vs)
    pezzi.sort(key=lambda vs: -len({f.index for v in vs for f in v.link_faces}))
    for i, vs in enumerate(pezzi):
        if i >= len(parti) or "allunga" not in parti[i]:
            continue
        z_da, z_a = parti[i]["allunga"]
        svasa = parti[i].get("svasa", 0.25)
        sotto = [v for v in vs if v.co.z < z_da]
        if not sotto:
            continue
        zmin = min(v.co.z for v in sotto)
        k = (z_da - z_a) / max(1e-4, z_da - zmin)
        busto = [v for v in sotto if abs(v.co.x) < 0.2] or sotto
        cx = sum(v.co.x for v in busto) / len(busto)
        cy = sum(v.co.y for v in busto) / len(busto)
        for v in sotto:
            # solo il busto: le maniche (braccia aperte in posa ad A) restano come sono
            w = min(1.0, max(0.0, (0.27 - abs(v.co.x - cx)) / 0.06))
            if w <= 0:
                continue
            nz = z_da - (z_da - v.co.z) * k
            t = (z_da - nz) / max(1e-4, z_da - z_a)
            f = 1 + svasa * t
            nx = cx + (v.co.x - cx) * f
            ny = cy + (v.co.y - cy) * f
            # spinge un po' fuori, così tasche e cinture dei pantaloni non bucano la stoffa
            r = math.hypot(nx - cx, ny - cy)
            if r > 1e-4:
                s = 0.015 * min(1.0, (z_da - v.co.z) / 0.1)
                nx += (nx - cx) / r * s
                ny += (ny - cy) / r * s
            v.co.x += (nx - v.co.x) * w
            v.co.y += (ny - v.co.y) * w
            v.co.z += (nz - v.co.z) * w
        print("allungato", obj.name, "pezzo", i, "da", round(zmin, 2), "a", z_a)
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()


STILI["contadino"][1][0].update(allunga=(1.25, 0.62), svasa=0.3)
STILI["soldato"] = ("male_casualsuit02", [
    dict(stoffa="Chainmail002", grigio=False, tinta=(0.85, 0.85, 0.88), metri=0.08, rilievo=2.0, metallo=(0.85, 0.55), allunga=(1.25, 0.58), svasa=0.35),  # cotta di maglia
    dict(stoffa="poly_wool_herringbone", tinta=(0.22, 0.2, 0.18), metri=0.3),                                                     # brache
])
STILI["popolana"][1][1].update(allunga=(0.95, 0.08), svasa=0.9)


def fascia(obj, pezzo, z0, z1, gonfia, nome_file, tex_dir, parti, nome_ogg):
    """Copia le facce del pezzo 'pezzo' di obj che stanno tra z0 e z1 in un
    oggetto nuovo, spinto in fuori di 'gonfia' metri: così una cintura o un
    gambale segue lo stesso scheletro del vestito sotto (stessi gruppi di pesi)."""
    import mathutils
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bm.faces.ensure_lookup_table()
    # pezzi connessi, dal più grande, come in _isole
    visti, pezzi = set(), []
    for f in bm.faces:
        if f.index in visti:
            continue
        pila, fs = [f], []
        visti.add(f.index)
        while pila:
            g = pila.pop(); fs.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in visti:
                        visti.add(h.index); pila.append(h)
        pezzi.append(fs)
    pezzi.sort(key=lambda fs: -len(fs))
    tieni = {f.index for f in pezzi[pezzo] if z0 <= f.calc_center_median().z <= z1 and abs(f.calc_center_median().x) < 0.25}
    via = [f for f in bm.faces if f.index not in tieni]
    bmesh.ops.delete(bm, geom=via, context="FACES")
    bm.normal_update()
    for v in bm.verts:
        v.co += v.normal * gonfia
    nuovo = obj.copy()
    nuovo.data = obj.data.copy()
    nuovo.name = nome_ogg
    bm.to_mesh(nuovo.data)
    bm.free()
    for c in obj.users_collection:
        c.objects.link(nuovo)
    # materiale proprio con le texture nuove
    ritingi(nuovo, parti, tex_dir, nome_file)
    mat = bpy.data.materials.new(nome_ogg)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    td = nt.nodes.new("ShaderNodeTexImage")
    td.image = bpy.data.images.load(os.path.join(tex_dir, nome_file + "_diffuse.png"))
    nt.links.new(td.outputs["Color"], bsdf.inputs["Base Color"])
    tn = nt.nodes.new("ShaderNodeTexImage")
    tn.image = bpy.data.images.load(os.path.join(tex_dir, nome_file + "_normal.png"))
    tn.image.colorspace_settings.name = "Non-Color"
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(tn.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    bsdf.inputs["Roughness"].default_value = 0.6
    nuovo.data.materials.clear()
    nuovo.data.materials.append(mat)
    print("fascia", nome_ogg, "facce", len(nuovo.data.polygons))
    return nuovo


CUOIO_CINTURA = [dict(stoffa="Leather014", tinta=(0.22, 0.14, 0.08), metri=0.2)]
CUOIO_GAMBALI = [dict(stoffa="Leather033A", tinta=(0.32, 0.22, 0.14), metri=0.25)]
# per stile: (pezzo, z0, z1) della cintura sul busto e dei gambali sui pantaloni
ACCESSORI = {
    "contadino": dict(cintura=(0, 0.98, 1.04), gambali=(1, 0.0, 0.40)),
    "soldato":   dict(cintura=(0, 0.98, 1.05), gambali=(1, 0.0, 0.45)),
    "popolana":  dict(cintura=(0, 0.99, 1.04)),
}
