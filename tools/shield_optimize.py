# A generated (heavy) model -> a light one for the game, without opening Blender's window.
#
#   "E:/SteamLibrary/steamapps/common/Blender/blender.exe" --background --factory-startup \
#       --python shield_optimize.py -- <model.glb|.gltf|.fbx|.obj> <out folder> [triangles=1500] [texture=512] [size m=0.7]
#
# 1. all meshes of the file joined, centred, the largest side scaled to <size> metres;
# 2. a copy cut down to about <triangles> (Blender's Decimate, collapse);
# 3. the copy gets its own UV layout (Smart UV Project) and the heavy model's colour and relief are baked onto it
#    (Cycles: colour -> shield_bc.png, tangent-space NORMAL -> shield_n.png (RGB, to look at) and shield_n_game.png
#    (the game's DXT5nm: 1, y, y, x), metallic + roughness -> shield_mask.png as the game's creature/weapon mask:
#    R metallic, G 1, B smoothness, A 0), so lost detail stays as a picture;
# 4. written as shield_low.glb (to look at) and as model.json + part0.vtx / part0.idx in the game's axes
#    (Unity: Y up, left-handed), the format mods/ModPanel/tools/AssetPeek/render_model.py draws and the mod reads.
#
# The 8th argument "cut" (2026-12-11, his shield_01 and shield_10): the generator sometimes puts a flat backdrop
# (smoke, flames painted on a card) behind the shield, joined to it. Cut down with the shield, it turns into strands
# or dark sheets and eats the budget. With "cut", the shield's outline seen from the front is found where the model
# has real depth (a card is a few mm thick, the shield 1 cm or more), and everything outside it is removed first.
# Not the default: a thin part of a shield of its own (a spike, a skull's jaw) is safe only inside the outline.
# (Tried and dropped: removing every surface thinner than 3.5 mm inside the outline too. On shield_10 the sides of
# the rim are such sheets themselves, fused with the flame card, and went with it.)
import bpy, sys, os, json, math, struct, time

argv = sys.argv[sys.argv.index('--') + 1:]
src, out = os.path.abspath(argv[0]), os.path.abspath(argv[1])
target = int(argv[2]) if len(argv) > 2 else 1500
tex_size = int(argv[3]) if len(argv) > 3 else 512
size_m = float(argv[4]) if len(argv) > 4 else 0.7
voxel = float(argv[5]) if len(argv) > 5 else 0.006     # remesh voxel as a part of <size>; 0 = no remesh
smooth_deg = float(argv[6]) if len(argv) > 6 else 40.0  # edges sharper than this stay sharp
# from the 8th argument on, words (any order): cut | fire | reach=<part of size>
#   cut      - the backdrop card outside the shield's outline removed (see "backdrop" below; only when asked)
#   fire     - painted flames removed by their colour before anything else (his shield_07, 2026-12-11): faces whose
#              base colour is a bright saturated orange-red. Only for a shield with no orange of its own.
#   reach    - how far the bake looks from the light model for the heavy one (default 0.03 = 21 mm at 0.7 m). A deep
#              relief (07's skull: open jaw, eye holes) is further from a 1500-triangle surface than that: rays miss
#              and the colour map gets black patches.
#   thick=<part of size> - every surface of the model given this thickness before the voxel remesh (only for the
#              light copy: the bake still looks at the original). A generator makes some plates as single sheets thinner
#              than a voxel; the remesh then leaves holes in them (his shield_10, 2026-12-11).
#   dark=<brightness> - (with cut / cutkeep) in the cells that are not the shield's thick body (the one-cell margin and
#              the gaps closed in by a horn or a strap) the vertices darker than this, or flame-coloured at any
#              brightness, are removed too: what is left of a black backdrop card there otherwise gets its 5.6 mm of
#              thickness and stays as dark shards around the outline (his word on 07 in game, 2026-12-12)
#   stages   - the model after the cuts and after the remesh also written as stage_*.glb (to look at)
words = argv[7:]
thick_part = next((float(a.split('=', 1)[1]) for a in words if a.startswith('thick=')), 0.0)
keep_stages = 'stages' in words
dark_cut = next((float(a.split('=', 1)[1]) for a in words if a.startswith('dark=')), 0.0)


def save_stage(obj, name):
    if not keep_stages:
        return
    only(obj)
    bpy.ops.export_scene.gltf(filepath=os.path.join(out, name + '.glb'), use_selection=True, export_format='GLB')
cut_backdrop = any(a in ('1', 'cut', 'backdrop', 'cutkeep') for a in words)
# cutkeep: the shield's outline = the thick cells joined to the middle of the shield, instead of the thick cells with
# everything narrower than three cells taken off (that took the tip of 07's left horn with the backdrop)
cut_keep = 'cutkeep' in words
cut_fire = any(a == 'fire' or a.startswith('fire=') for a in words)
fire_bright = next((float(a.split('=', 1)[1]) for a in words if a.startswith('fire=')), 0.35)   # fire=<least brightness>
reach_part = next((float(a.split('=', 1)[1]) for a in words if a.startswith('reach=')), 0.03)
os.makedirs(out, exist_ok=True)
t0 = time.time()
report = {'source': src}


def tris(obj):
    return sum(len(p.vertices) - 2 for p in obj.data.polygons)


def only(*objs, active=None):
    bpy.ops.object.select_all(action='DESELECT')
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = active or objs[-1]


# ---------------------------------------------------------------- import
bpy.ops.wm.read_factory_settings(use_empty=True)
ext = os.path.splitext(src)[1].lower()
if ext in ('.glb', '.gltf'):
    bpy.ops.import_scene.gltf(filepath=src)
elif ext == '.fbx':
    bpy.ops.import_scene.fbx(filepath=src)
elif ext == '.obj':
    bpy.ops.wm.obj_import(filepath=src)
else:
    raise SystemExit('unknown format ' + ext)

meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH']
if not meshes:
    raise SystemExit('no mesh in ' + src)
only(*meshes)
bpy.ops.object.parent_clear(type='CLEAR_KEEP_TRANSFORM')
if len(meshes) > 1:
    bpy.ops.object.join()
high = bpy.context.view_layer.objects.active
high.name = 'high'
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
for o in [o for o in bpy.context.scene.objects if o.type != 'MESH']:
    bpy.data.objects.remove(o, do_unlink=True)

# centre and size
from mathutils import Vector, Matrix
import numpy as np
co = np.empty(len(high.data.vertices) * 3, dtype=np.float32)
high.data.vertices.foreach_get('co', co)
co = co.reshape(-1, 3)
lo, hi = Vector(co.min(axis=0).tolist()), Vector(co.max(axis=0).tolist())
k = size_m / max(hi - lo)
high.data.transform(Matrix.Scale(k, 4) @ Matrix.Translation(-(lo + hi) / 2))
report['input_triangles'] = tris(high)
report['input_size_m'] = [round(x * k, 3) for x in (hi - lo)]
report['input_had_uv'] = len(high.data.uv_layers) > 0


def normalise(obj):
    c = np.empty(len(obj.data.vertices) * 3, dtype=np.float32)
    obj.data.vertices.foreach_get('co', c)
    c = c.reshape(-1, 3)
    a, b = Vector(c.min(axis=0).tolist()), Vector(c.max(axis=0).tolist())
    obj.data.transform(Matrix.Scale(size_m / max(b - a), 4) @ Matrix.Translation(-(a + b) / 2))
    return [round(x * size_m / max(b - a), 3) for x in (b - a)]


def vertex_colours(obj):
    """Per vertex of obj: brightness, saturation, hue (degrees) of its base colour texture, averaged over its corners."""
    image = None
    for m in obj.data.materials:
        if not m or not m.use_nodes:
            continue
        bsdf = next((n for n in m.node_tree.nodes if n.type == 'BSDF_PRINCIPLED'), None)
        stack = [l.from_node for l in bsdf.inputs['Base Color'].links] if bsdf else []
        while stack and image is None:
            n = stack.pop()
            if n.type == 'TEX_IMAGE' and n.image:
                image = n.image
            for i in n.inputs:
                stack += [l.from_node for l in i.links]
        if image is not None:
            break
    if image is None or not obj.data.uv_layers:
        raise SystemExit('dark: the model has no colour texture to read')
    W, H = image.size
    px = np.empty(W * H * 4, dtype=np.float32)
    image.pixels.foreach_get(px)
    px = px.reshape(H, W, 4)
    nl, nv = len(obj.data.loops), len(obj.data.vertices)
    uvs = np.empty(nl * 2, dtype=np.float32)
    obj.data.uv_layers.active.data.foreach_get('uv', uvs)
    uvs = uvs.reshape(-1, 2)
    lv = np.empty(nl, dtype=np.int32)
    obj.data.loops.foreach_get('vertex_index', lv)
    c = px[np.clip((uvs[:, 1] % 1.0) * H, 0, H - 1).astype(int), np.clip((uvs[:, 0] % 1.0) * W, 0, W - 1).astype(int), :3]
    count = np.maximum(np.bincount(lv, minlength=nv), 1)
    vc = np.stack([np.bincount(lv, weights=c[:, k].astype(np.float64), minlength=nv) / count for k in range(3)], axis=1)
    mx, mn = vc.max(axis=1), vc.min(axis=1)
    sat = (mx - mn) / np.maximum(mx, 1e-6)
    hue = np.degrees(np.arctan2(math.sqrt(3) * (vc[:, 1] - vc[:, 2]), 2 * vc[:, 0] - vc[:, 1] - vc[:, 2])) % 360
    return mx, sat, hue


# ---------------------------------------------------------------- painted flames (only with "fire")
if cut_fire:
    image = None
    for m in high.data.materials:
        if not m or not m.use_nodes:
            continue
        bsdf = next((n for n in m.node_tree.nodes if n.type == 'BSDF_PRINCIPLED'), None)
        stack = [l.from_node for l in bsdf.inputs['Base Color'].links] if bsdf else []
        while stack and image is None:
            n = stack.pop()
            if n.type == 'TEX_IMAGE' and n.image:
                image = n.image
            for i in n.inputs:
                stack += [l.from_node for l in i.links]
        if image is not None:
            break
    if image is None or not high.data.uv_layers:
        raise SystemExit('fire: the model has no colour texture to read')
    W, H = image.size
    px = np.empty(W * H * 4, dtype=np.float32)
    image.pixels.foreach_get(px)
    px = px.reshape(H, W, 4)
    nl, nv = len(high.data.loops), len(high.data.vertices)
    uvs = np.empty(nl * 2, dtype=np.float32)
    high.data.uv_layers.active.data.foreach_get('uv', uvs)
    uvs = uvs.reshape(-1, 2)
    lv = np.empty(nl, dtype=np.int32)
    high.data.loops.foreach_get('vertex_index', lv)
    c = px[np.clip((uvs[:, 1] % 1.0) * H, 0, H - 1).astype(int), np.clip((uvs[:, 0] % 1.0) * W, 0, W - 1).astype(int), :3]
    mx, mn = c.max(axis=1), c.min(axis=1)
    sat = (mx - mn) / np.maximum(mx, 1e-6)
    r, g, b = c[:, 0], c[:, 1], c[:, 2]
    hue = np.degrees(np.arctan2(math.sqrt(3) * (g - b), 2 * r - g - b)) % 360
    flame = (sat > 0.55) & (mx > fire_bright) & ((hue < 48) | (hue > 340))
    share = np.bincount(lv, weights=flame.astype(np.float64), minlength=nv) / np.maximum(np.bincount(lv, minlength=nv), 1)
    drop = share > 0.5
    report['fire_vertices_cut'] = int(drop.sum())
    report['fire_share'] = round(float(drop.mean()), 3)
    if drop.any():
        only(high)
        bpy.ops.object.mode_set(mode='EDIT')
        bpy.ops.mesh.select_all(action='DESELECT')
        bpy.ops.object.mode_set(mode='OBJECT')
        high.data.vertices.foreach_set('select', drop.tolist())
        bpy.ops.object.mode_set(mode='EDIT')
        bpy.ops.mesh.delete(type='VERT')
        bpy.ops.object.mode_set(mode='OBJECT')
        report['size_after_fire_m'] = normalise(high)

# ---------------------------------------------------------------- backdrop (only with "cut")
if cut_backdrop:
    probe = high.copy()
    probe.data = high.data.copy()
    bpy.context.scene.collection.objects.link(probe)
    only(probe)
    rm = probe.modifiers.new('skin', 'REMESH')
    rm.mode = 'VOXEL'
    rm.voxel_size = size_m * 0.006
    rm.adaptivity = 0.0
    bpy.ops.object.modifier_apply(modifier=rm.name)
    pc = np.empty(len(probe.data.vertices) * 3, dtype=np.float32)
    probe.data.vertices.foreach_get('co', pc)
    pc = pc.reshape(-1, 3)
    bpy.data.objects.remove(probe, do_unlink=True)
    ext = pc.max(axis=0) - pc.min(axis=0)
    depth = int(np.argmin(ext))                      # the shield's face looks along its thinnest side
    u, w = [a for a in range(3) if a != depth]
    cell = size_m * 0.012                            # two remesh voxels
    lo2 = pc.min(axis=0)
    gu = ((pc[:, u] - lo2[u]) / cell).astype(int)
    gw = ((pc[:, w] - lo2[w]) / cell).astype(int)
    nu, nw = gu.max() + 1, gw.max() + 1
    dmin = np.full((nu, nw), np.inf)
    dmax = np.full((nu, nw), -np.inf)
    np.minimum.at(dmin, (gu, gw), pc[:, depth])
    np.maximum.at(dmax, (gu, gw), pc[:, depth])
    solid = (dmax - dmin) >= size_m * 0.01           # 7 mm of depth at 0.7 m: a card is 1-3 mm
    def grow(m, r):
        g = np.pad(m, r)
        o = np.zeros_like(m)
        for du in range(-r, r + 1):
            for dw in range(-r, r + 1):
                o |= g[r + du:r + du + m.shape[0], r + dw:r + dw + m.shape[1]]
        return o
    def shrink(m, r):
        return ~grow(~m, r)
    if cut_keep:
        cu, cw = np.nonzero(solid)                   # the thick cell nearest the middle, and all thick cells joined to it
        i = int(np.argmin((cu - nu / 2) ** 2 + (cw - nw / 2) ** 2))
        body = np.zeros_like(solid)
        body[cu[i], cw[i]] = True
        while True:
            more = grow(body, 1) & solid
            if (more == body).all():
                break
            body = more
        report['backdrop_mode'] = 'keep joined to the middle'
    else:
        body = grow(shrink(solid, 1), 1)             # specks off
    outside = np.zeros_like(body)                    # holes in the outline filled: flood from the border
    outside[0, :] |= ~body[0, :]; outside[-1, :] |= ~body[-1, :]; outside[:, 0] |= ~body[:, 0]; outside[:, -1] |= ~body[:, -1]
    while True:
        more = grow(outside, 1) & ~body
        if (more == outside).all():
            break
        outside = more
    keep = grow(~outside, 1)                         # one cell of margin around the shield
    hc = np.empty(len(high.data.vertices) * 3, dtype=np.float32)
    high.data.vertices.foreach_get('co', hc)
    hc = hc.reshape(-1, 3)
    hu = np.clip(((hc[:, u] - lo2[u]) / cell).astype(int), 0, nu - 1)
    hw = np.clip(((hc[:, w] - lo2[w]) / cell).astype(int), 0, nw - 1)
    inside_box = (hc[:, u] >= lo2[u] - cell) & (hc[:, u] <= lo2[u] + nu * cell + cell) & (hc[:, w] >= lo2[w] - cell) & (hc[:, w] <= lo2[w] + nw * cell + cell)
    drop = ~(keep[hu, hw] & inside_box)
    if dark_cut > 0:
        bright, sat, hue = vertex_colours(high)
        shard = (bright < dark_cut) | ((sat > 0.5) & (bright > 0.05) & ((hue < 48) | (hue > 340)))
        beside = ~body[hu, hw] & shard & ~drop
        report['dark_vertices_cut'] = int(beside.sum())
        drop |= beside
    report['backdrop_cells_outline'] = int((~outside).sum())
    report['backdrop_cells_cut'] = int((outside & ~np.isinf(dmin)).sum())
    report['backdrop_vertices_cut'] = int(drop.sum())
    if drop.any():
        only(high)
        bpy.ops.object.mode_set(mode='EDIT')
        bpy.ops.mesh.select_all(action='DESELECT')
        bpy.ops.object.mode_set(mode='OBJECT')
        high.data.vertices.foreach_set('select', drop.tolist())
        bpy.ops.object.mode_set(mode='EDIT')
        bpy.ops.mesh.delete(type='VERT')
        bpy.ops.object.mode_set(mode='OBJECT')
        report['size_after_cut_m'] = normalise(high)
        report['triangles_after_cut'] = tris(high)

# ---------------------------------------------------------------- cut down
low = high.copy()
low.data = high.data.copy()
low.name = 'low'
bpy.context.scene.collection.objects.link(low)
save_stage(high, 'stage_1_cut')
only(low)
if thick_part > 0:
    so = low.modifiers.new('thick', 'SOLIDIFY')
    so.thickness = size_m * thick_part
    so.offset = 0.0
    bpy.ops.object.modifier_apply(modifier=so.name)
    report['thick_m'] = round(size_m * thick_part, 4)
low.data.materials.clear()
if voxel > 0:
    # A generator's mesh is a heap: seams cut into separate pieces, inner faces, crumbs, every rivet a shell of its own.
    # Cut down as it is, the pieces eat the budget and the body tears. So first one closed skin (voxel remesh)...
    rm = low.modifiers.new('skin', 'REMESH')
    rm.mode = 'VOXEL'
    rm.voxel_size = size_m * voxel
    rm.adaptivity = 0.0
    bpy.ops.object.modifier_apply(modifier=rm.name)
    report['remesh_triangles'] = tris(low)
    import bmesh
    bm = bmesh.new()
    bm.from_mesh(low.data)
    # ...without crumbs smaller than 4 % of the model
    seen, kill, parts = set(), [], 0
    for v in bm.verts:
        if v in seen:
            continue
        part, stack = [], [v]
        seen.add(v)
        while stack:
            x = stack.pop()
            part.append(x)
            for e in x.link_edges:
                o = e.other_vert(x)
                if o not in seen:
                    seen.add(o)
                    stack.append(o)
        c = np.array([p.co[:] for p in part])
        parts += 1
        if (c.max(axis=0) - c.min(axis=0)).max() < size_m * 0.04:
            kill.extend(part)
    bmesh.ops.delete(bm, geom=kill, context='VERTS')
    bm.to_mesh(low.data)
    bm.free()
    report['remesh_parts'] = parts
    save_stage(low, 'stage_2_remesh')
    report['remesh_crumbs_dropped_vertices'] = len(kill)
else:
    # no remesh: at least the vertices split along UV seams joined again
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.mesh.remove_doubles(threshold=size_m * 1e-5)
    bpy.ops.object.mode_set(mode='OBJECT')
# then cut down (Decimate stops short now and then: a second pass)
for _ in range(3):
    now = tris(low)
    if now <= target * 1.05:
        break
    dec = low.modifiers.new('cut', 'DECIMATE')
    dec.decimate_type = 'COLLAPSE'
    dec.ratio = target / now
    bpy.ops.object.modifier_apply(modifier=dec.name)
tri = low.modifiers.new('tri', 'TRIANGULATE')
bpy.ops.object.modifier_apply(modifier=tri.name)
if low.data.has_custom_normals:
    bpy.ops.mesh.customdata_custom_splitnormals_clear()
bpy.ops.object.shade_smooth_by_angle(angle=math.radians(smooth_deg))

# own UV layout
for layer in list(low.data.uv_layers):
    low.data.uv_layers.remove(layer)
uv = low.data.uv_layers.new(name='bake')
low.data.uv_layers.active = uv
bpy.ops.object.mode_set(mode='EDIT')
bpy.ops.mesh.select_all(action='SELECT')
bpy.ops.uv.smart_project(angle_limit=math.radians(66), island_margin=0.01)
bpy.ops.object.mode_set(mode='OBJECT')
report['output_triangles'] = tris(low)

# ---------------------------------------------------------------- bake colour and relief from the heavy one
mat = bpy.data.materials.new('shield')
mat.use_nodes = True
nodes = mat.node_tree.nodes
node = nodes.new('ShaderNodeTexImage')
nodes.active = node
low.data.materials.clear()
low.data.materials.append(mat)

scene = bpy.context.scene
scene.render.engine = 'CYCLES'
scene.cycles.device = 'CPU'
scene.cycles.samples = 4
reach = size_m * reach_part
report['bake_reach_m'] = round(reach, 4)


def bake(kind, name, colour_space, save=True, **extra):
    img = bpy.data.images.new(name, tex_size, tex_size, alpha=False)
    img.colorspace_settings.name = colour_space
    node.image = img
    only(high, low, active=low)
    bpy.ops.object.bake(type=kind, use_selected_to_active=True, cage_extrusion=reach, max_ray_distance=reach * 2,
                        margin=max(8, tex_size // 8), **extra)
    if save:
        save_png(img)
    return img


def save_png(img):
    img.filepath_raw = os.path.join(out, img.name + '.png')
    img.file_format = 'PNG'
    img.save()


def show_as_light(socket_name):
    """Every material of the heavy model shows one of its inputs as plain light, so an EMIT bake copies that input
    as it is (a DIFFUSE bake gives black on metal: generators make whole models metallic)."""
    for m in high.data.materials:
        if not m or not m.use_nodes:
            continue
        nt = m.node_tree
        bsdf = next((n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED'), None)
        output = next((n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL' and n.is_active_output), None) \
            or next((n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL'), None)
        if not bsdf or not output:
            continue
        emit = nt.nodes.get('bake_emit') or nt.nodes.new('ShaderNodeEmission')
        emit.name = 'bake_emit'
        for l in list(emit.inputs['Color'].links):
            nt.links.remove(l)
        src = bsdf.inputs[socket_name]
        if src.is_linked:
            nt.links.new(src.links[0].from_socket, emit.inputs['Color'])
        else:
            v = src.default_value
            emit.inputs['Color'].default_value = tuple(v) if hasattr(v, '__len__') else (v, v, v, 1.0)
        nt.links.new(emit.outputs['Emission'], output.inputs['Surface'])


def pixels(img):
    a = np.empty(tex_size * tex_size * 4, dtype=np.float32)
    img.pixels.foreach_get(a)
    return a.reshape(tex_size, tex_size, 4)


def image_from(name, rgba, colour_space='Non-Color'):
    img = bpy.data.images.new(name, tex_size, tex_size, alpha=True)
    img.colorspace_settings.name = colour_space
    img.pixels.foreach_set(np.ascontiguousarray(rgba, dtype=np.float32).ravel())
    save_png(img)
    return img


show_as_light('Base Color')
bake('EMIT', 'shield_bc', 'sRGB')
show_as_light('Metallic')
metal = pixels(bake('EMIT', 'metal', 'Non-Color', save=False))[..., 0]
show_as_light('Roughness')
rough = pixels(bake('EMIT', 'rough', 'Non-Color', save=False))[..., 0]
normal_img = bake('NORMAL', 'shield_n', 'Non-Color', normal_space='TANGENT')
report['metallic_mean'] = round(float(metal.mean()), 3)
report['roughness_mean'] = round(float(rough.mean()), 3)

ones, zeros = np.ones_like(metal), np.zeros_like(metal)
# the game's mask as its creature and weapon materials have it (read from the bandit's, the militia's and others'
# shields, 2026-12-11): R metallic, G occlusion, B smoothness, A 0 (HDRP's standard would be smoothness in A)
image_from('shield_mask', np.dstack([metal, ones, 1 - rough, zeros]))
# the game's normal maps are DXT5nm: R 1, G y, B y, A x (decoded as x = R * A, y = G: works for "RG or AG" and "AG")
n = pixels(normal_img)
image_from('shield_n_game', np.dstack([ones, n[..., 1], n[..., 1], n[..., 0]]))
# glTF's own: G roughness, B metallic (only for shield_low.glb)
mr_img = image_from('shield_mr', np.dstack([zeros, rough, metal, ones]))

# a material that shows all maps, for the .glb
links = mat.node_tree.links
bsdf = nodes.get('Principled BSDF')
color_node = nodes.new('ShaderNodeTexImage')
color_node.image = bpy.data.images['shield_bc']
links.new(color_node.outputs['Color'], bsdf.inputs['Base Color'])
mr_node = nodes.new('ShaderNodeTexImage')
mr_node.image = mr_img
split = nodes.new('ShaderNodeSeparateColor')
links.new(mr_node.outputs['Color'], split.inputs['Color'])
links.new(split.outputs['Green'], bsdf.inputs['Roughness'])
links.new(split.outputs['Blue'], bsdf.inputs['Metallic'])
node.image = normal_img
nmap = nodes.new('ShaderNodeNormalMap')
links.new(node.outputs['Color'], nmap.inputs['Color'])
links.new(nmap.outputs['Normal'], bsdf.inputs['Normal'])

only(low)
bpy.ops.export_scene.gltf(filepath=os.path.join(out, 'shield_low.glb'), export_format='GLB', use_selection=True)

# ---------------------------------------------------------------- the game's format (Y up, left-handed)
mesh = low.data
mesh.calc_loop_triangles()
# the normal map was baked against Blender's own (MikkTSpace) tangents; the game's client has no RecalculateTangents,
# so they go into the file
mesh.calc_tangents(uvmap='bake')
normals = mesh.corner_normals
uvs = mesh.uv_layers['bake'].data
verts, index, seen = [], [], {}
for lt in mesh.loop_triangles:
    corner = []
    for li in lt.loops:
        v = mesh.vertices[mesh.loops[li].vertex_index].co
        n = normals[li].vector
        loop = mesh.loops[li]
        tg, w = loop.tangent, loop.bitangent_sign
        t = uvs[li].uv
        key = (round(v.x, 5), round(v.y, 5), round(v.z, 5), round(n.x, 3), round(n.y, 3), round(n.z, 3),
               round(tg.x, 3), round(tg.y, 3), round(tg.z, 3), w, round(t.x, 5), round(t.y, 5))
        if key not in seen:
            seen[key] = len(verts)
            # Blender (Z up, right-handed) -> Unity (Y up, left-handed): (x, y, z) -> (-x, z, -y);
            # a mirror turns cross(normal, tangent) round, so the bitangent sign turns too
            verts.append((-v.x, v.z, -v.y, -n.x, n.z, -n.y, -tg.x, tg.z, -tg.y, -w, t.x, t.y))
        corner.append(seen[key])
    index.extend((corner[0], corner[2], corner[1]))     # the handedness flip turns the winding round
wide = len(verts) > 65535
with open(os.path.join(out, 'part0.vtx'), 'wb') as f:
    for v in verts:
        f.write(struct.pack('<12f', *v))
with open(os.path.join(out, 'part0.idx'), 'wb') as f:
    f.write(struct.pack(('<%dI' if wide else '<%dH') % len(index), *index))
# Unity channels: 0 position, 1 normal, 2 tangent (xyzw), 4 uv0; one stream, 48 bytes a vertex
channels = [[0, 0, 0, 3], [0, 12, 0, 3], [0, 24, 0, 4], [0, 0, 0, 0], [0, 40, 0, 2]] + [[0, 0, 0, 0]] * 9
part = {'part': 'shield', 'active': True, 'mesh': 'shield', 'file': 'part0', 'vertexCount': len(verts),
        'indexFormat': 1 if wide else 0, 'matrix': [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1],
        'channels': channels, 'submeshes': [[0, len(index), 0, 0]], 'compressed': False,
        'materials': [{'name': 'shield', 'textures': [['_BaseColorMap', 'shield_bc', ''], ['_NormalMap', 'shield_n', ''], ['_MaskMap', 'shield_mask', ''], ['_NormalMapGame', 'shield_n_game', '']], 'colors': []}]}
json.dump([part], open(os.path.join(out, 'model.json'), 'w'), indent=1)

report['vertices'] = len(verts)
report['texture'] = tex_size
report['seconds'] = round(time.time() - t0, 1)
json.dump(report, open(os.path.join(out, 'report.json'), 'w'), indent=1)
print('SHIELD_OPTIMIZE ' + json.dumps(report))
