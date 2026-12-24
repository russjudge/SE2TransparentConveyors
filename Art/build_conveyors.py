"""Builds the eight glass conveyors in Blender, exports them for the model converter and draws their icons.

blender --background --factory-startup --python build_conveyors.py -- <output folder> [block name ...]

Everything is written in the game's own axes (x, y up, z back; metres) and turned into Blender's at the end, so
the numbers match the stock conveyors: every port sits where theirs does and glass and steel conveyors join up.
Materials carry the names of the game's own block materials, so the game's textures are used as they are.
"""
import math, os, sys
import bmesh, bpy
from mathutils import Matrix, Vector, noise

# name: (preview colour, metallic, roughness, emission strength, texture repeats per metre as on stock blocks)
MATERIALS = {
    "PaintedMetalColorable": ((0.42, 0.43, 0.45), 0.35, 0.45, 0, 0.4),
    "PaintedMetalDarker": ((0.03, 0.032, 0.036), 0.4, 0.5, 0, 0.4),
    "BrushedMetal": ((0.55, 0.56, 0.58), 1.0, 0.32, 0, 0.8),
    "EmissiveGreen": ((0.05, 1.0, 0.25), 0.0, 0.5, 4.0, 5.0),
    "ClearGlass": ((0.72, 0.88, 0.95), 0.0, 0.03, 0, 0.4),
}
PAINT, DARK, METAL, GREEN, GLASS = MATERIALS
C = 0.125  # blocks an even number of cells wide have their middle here
X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
MID = Vector((C, C, C))


class Size:
    def __init__(self, half, tube, wall, collar, rail, rail_at):
        self.half, self.outer, self.inner, self.collar, self.rail, self.rail_at = half, tube, tube - wall, collar, rail, rail_at


LARGE = Size(0.75, 0.655, 0.02, 0.13, 0.036, 0.655)
SMALL = Size(0.25, 0.216, 0.008, 0.032, 0.0125, 0.218)

# ports: (middle of the opening, outward direction)
BLOCKS = {
    "GlassConveyorStraight250": ("straight", LARGE, [(Vector((C, C, -1.125)), -Z), (Vector((C, C, 1.375)), Z)]),
    "GlassConveyorCurve200": ("curve", LARGE, [(Vector((C, -0.125, -0.875)), -Z), (Vector((C, 1.125, 0.375)), Y)]),
    "GlassConveyorT250": ("junction", LARGE, [(Vector((C, C, 1.375)), Z), (Vector((-1.125, C, C)), -X), (Vector((1.375, C, C)), X)]),
    "GlassConveyorCross250": ("junction", LARGE, [(Vector((C, C, 1.375)), Z), (Vector((C, C, -1.125)), -Z), (Vector((-1.125, C, C)), -X), (Vector((1.375, C, C)), X)]),
    "GlassConveyorStraight50": ("straight", SMALL, [(Vector((C, C, -0.125)), -Z), (Vector((C, C, 0.375)), Z)]),
    "GlassConveyorCurve50": ("curve", SMALL, [(Vector((C, C, -0.125)), -Z), (Vector((C, 0.375, C)), Y)]),
    "GlassConveyorT50": ("junction", SMALL, [(Vector((C, C, -0.125)), -Z), (Vector((-0.125, C, C)), -X), (Vector((0.375, C, C)), X)]),
    "GlassConveyorCross50": ("junction", SMALL, [(Vector((C, C, 0.375)), Z), (Vector((C, C, -0.125)), -Z), (Vector((-0.125, C, C)), -X), (Vector((0.375, C, C)), X)]),
}


def material(name):
    m = bpy.data.materials.get(name)
    if m:
        return m
    colour, metallic, rough, glow, _ = MATERIALS[name]
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    b.inputs["Base Color"].default_value = (*colour, 1)
    b.inputs["Metallic"].default_value = metallic
    b.inputs["Roughness"].default_value = rough
    if glow:
        b.inputs["Emission Color"].default_value = (*colour, 1)
        b.inputs["Emission Strength"].default_value = glow
    if name == GLASS:
        b.inputs["Alpha"].default_value = 0.22
        m.surface_render_method = "BLENDED"
    return m


def side_axes(d):
    """Two directions across d, the same for d and -d."""
    u = X if abs(d.x) < 0.5 else Z
    v = Y if abs(d.y) < 0.5 else Z
    return u, v


class Part:
    """A mesh being put together. Every face remembers its material by name."""

    def __init__(self):
        self.bm, self.slots = bmesh.new(), []

    def slot(self, name):
        if name not in self.slots:
            self.slots.append(name)
        return self.slots.index(name)

    def loop(self, points):
        return [self.bm.verts.new(p) for p in points]

    def skin(self, a, b, mat, outward):
        """Quads between two closed loops. outward(point) says which way the skin should face there."""
        i, n = self.slot(mat), len(a)
        for k in range(n):
            q = [a[k], a[(k + 1) % n], b[(k + 1) % n], b[k]]
            try:
                f = self.bm.faces.new(q)
            except ValueError:
                continue
            f.normal_update()
            if f.normal.dot(outward(f.calc_center_median())) < 0:
                f.normal_flip()
            f.material_index = i

    def cap(self, a, mat, facing):
        f = self.bm.faces.new(a)
        f.normal_update()
        if f.normal.dot(facing) < 0:
            f.normal_flip()
        f.material_index = self.slot(mat)

    def rod(self, path, radius, mat, segments, caps=True, inside=False, tangents=None):
        """A round bar or pipe along points. inside: the skin faces the axis."""
        n = len(path)
        loops = []
        for i, p in enumerate(path):
            t = tangents[i] if tangents else (path[min(i + 1, n - 1)] - path[max(i - 1, 0)]).normalized()
            u = t.cross(X)
            u = (u if u.length > 0.3 else t.cross(Y)).normalized()
            if loops:  # keep the loops from twisting
                u = (last - t * last.dot(t)).normalized()
            last, v = u, t.cross(u)
            stretch = 1.0
            loops.append(self.loop([p + (u * math.cos(2 * math.pi * k / segments) + v * math.sin(2 * math.pi * k / segments)) * radius * stretch for k in range(segments)]))
        for i in range(n - 1):
            mid = (path[i] + path[i + 1]) / 2
            axis = (path[i + 1] - path[i]).normalized()
            sign = -1 if inside else 1
            self.skin(loops[i], loops[i + 1], mat, lambda c, mid=mid, axis=axis: sign * ((c - mid) - axis * (c - mid).dot(axis)))
        if caps:
            self.cap(loops[0], mat, path[0] - path[1])
            self.cap(loops[-1], mat, path[-1] - path[-2])

    def collar(self, size, at, d, detail):
        """The square metal frame round a port, with a round hole for the glass."""
        u, v = side_axes(d)
        chamfer = 0.16
        a1 = math.atan(1 - chamfer)
        steps = {2: 6, 1: 3, 0: 1}[detail]
        angles = []
        for q in range(4):
            base = q * math.pi / 2
            angles += [base + a1 * k / steps for k in range(steps)]
            angles += [base + a1 + (math.pi / 2 - 2 * a1) * k / 2 for k in range(2)]
            angles += [base + math.pi / 2 - a1 + a1 * k / steps for k in range(steps)]

        def square(s, depth):
            pts = []
            for a in angles:
                c, n = abs(math.cos(a)), abs(math.sin(a))
                r = min(s / max(c, n), s * (2 - chamfer) / (c + n))
                pts.append(at - d * depth + (u * math.cos(a) + v * math.sin(a)) * r)
            return self.loop(pts)

        def circle(r, depth):
            return self.loop([at - d * depth + (u * math.cos(a) + v * math.sin(a)) * r for a in angles])

        h, t = size.half, size.collar
        b, g = h * 0.016, h * 0.02
        out = lambda c: (c - at) - d * (c - at).dot(d)
        front, back = (lambda c: d), (lambda c: -d)
        rings = [(circle(size.inner, 0), None, None)]
        if detail:
            rings += [(square(h - b, 0), PAINT, front), (square(h, b), PAINT, lambda c: out(c) + d * h), (square(h, t * 0.42), PAINT, out)]
            if detail == 2:
                rings += [(square(h - g, t * 0.42), DARK, back), (square(h - g, t * 0.58), GREEN, out), (square(h, t * 0.58), DARK, front)]
            else:
                rings += [(square(h, t * 0.58), GREEN, out)]
            rings += [(square(h, t - b), PAINT, out), (square(h - b, t), PAINT, lambda c: out(c) - d * h)]
        else:
            rings += [(square(h, 0), PAINT, front), (square(h, t), PAINT, out)]
        rings += [(circle(size.outer - 0.001, t), PAINT, back), (circle(size.inner, t), DARK, back)]
        for (a, _, _), (c, mat, facing) in zip(rings, rings[1:]):
            self.skin(a, c, mat, facing)
        self.skin(rings[-1][0], rings[0][0], DARK, lambda c: -out(c))
        if detail == 2:  # bolts in the corners of the outer face
            r = h * 0.03
            for su in (-1, 1):
                for sv in (-1, 1):
                    p = at - d * t + (u * su + v * sv) * h * 0.80
                    self.rod([p + d * 0.002, p - d * r * 0.7], r, METAL, 6)

    def mesh(self, name):
        me = bpy.data.meshes.new(name)
        self.bm.to_mesh(me)
        self.bm.free()
        for s in self.slots:
            me.materials.append(material(s))
        return me


def arc(centre, a, b, radius, start, end, steps):
    """From direction a towards direction b (degrees)."""
    return [centre + (a * math.cos(math.radians(t)) + b * math.sin(math.radians(t))) * radius for t in (start + (end - start) * k / steps for k in range(steps + 1))]


def rails(kind, size, ports, detail):
    """The paths of the bars that hold the collars together."""
    q, hide = size.rail_at, size.collar * 0.5
    found = []
    if kind == "straight":
        (p0, d0), (p1, d1) = ports
        u, v = side_axes(d0)
        for a in (-1, 1):
            for b in (-1, 1):
                off = (u * a + v * b) * q
                found.append([p0 - d0 * hide + off, p1 - d1 * hide + off])
    elif kind == "curve":
        centre, bend = bend_of(ports)
        for a in (-1, 1):
            for r in (bend - q, bend + q):
                if r > size.rail * 3:
                    skip = math.degrees(math.asin(min(1, hide / r)))
                    found.append(arc(centre + X * a * q, -Y, Z, r, skip, 90 - skip, {2: 12, 1: 6, 0: 3}[detail]))
    else:
        reach = {tuple(d): (p - MID).dot(d) for p, d in ports}
        flat = [X, Z, -X, -Z]
        for h in (-1, 1):
            up = Y * h * q
            for i, a in enumerate(flat):
                b = flat[(i + 1) % 4]
                if tuple(a) in reach and tuple(b) in reach:
                    end = reach[tuple(a)] - hide
                    r = min(0.12, end - q) * 0.9
                    if r <= size.rail * 2:
                        continue  # the collars already meet
                    corner = MID + up + (a + b) * (q + r)
                    found.append([MID + up + a * end + b * q] + arc(corner, -b, -a, r, 0, 90, 4 if detail == 2 else 2) + [MID + up + b * end + a * q])
                if tuple(a) not in reach:
                    left, right = flat[(i + 1) % 4], flat[(i + 3) % 4]
                    end = reach[tuple(left)] - hide
                    found.append([MID + up + a * q + left * end, MID + up + a * q + right * end])
    return found


def bend_of(ports):
    """Centre and radius of a curve's middle line: ports face -z (front) and +y (top)."""
    front, top = ports[0][0], ports[1][0]
    return Vector((C, top.y, front.z)), top.y - front.y


def solid(scene, path, radius, segments):
    p = Part()
    p.rod(path, radius, GLASS, segments)
    ob = bpy.data.objects.new("solid", p.mesh("solid"))
    scene.collection.objects.link(ob)
    return ob


def glass(scene, kind, size, ports, detail):
    segments, hide = {2: 40, 1: 20, 0: 10}[detail], size.collar * 0.6
    if kind != "junction":
        tangents = None
        if kind == "straight":
            path = [ports[0][0] - ports[0][1] * hide, ports[1][0] - ports[1][1] * hide]
        else:
            centre, bend = bend_of(ports)
            skip = math.degrees(math.asin(hide / bend))
            path = arc(centre, -Y, Z, bend, skip, 90 - skip, {2: 20, 1: 9, 0: 4}[detail])
            tangents = [X.cross(p - centre).normalized() for p in path]
        p = Part()
        p.rod(path, size.outer, GLASS, segments, caps=False, tangents=tangents)
        if detail:
            p.rod(path, size.inner, GLASS, segments, caps=False, inside=True, tangents=tangents)
        return p.mesh("glass")
    # pipes that meet: join the outsides, then hollow them out
    reach = {tuple(d): (p - MID).dot(d) for p, d in ports}
    ends = []
    for axis in (X, Z):
        a, b = reach.get(tuple(axis)), reach.get(tuple(-axis))
        if a or b:
            ends.append((axis, (a - hide) if a else 0, (b - hide) if b else 0))
    outer = [solid(scene, [MID - ax * b, MID + ax * a], size.outer - 0.0006 * i, segments) for i, (ax, a, b) in enumerate(ends)]
    inner = [solid(scene, [MID - ax * (b + (0.05 if b else 0)), MID + ax * (a + (0.05 if a else 0))], size.inner - 0.0006 * i, segments) for i, (ax, a, b) in enumerate(ends)]
    body = outer[0]
    for ob, how in [(o, "UNION") for o in outer[1:]] + [(o, "DIFFERENCE") for o in inner]:
        m = body.modifiers.new(how, "BOOLEAN")
        m.operation, m.object, m.solver = how, ob, "EXACT"
    bpy.context.view_layer.update()
    me = bpy.data.meshes.new_from_object(body.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    for ob in outer + inner:
        old = ob.data
        bpy.data.objects.remove(ob)
        bpy.data.meshes.remove(old)
    return me


def metal(kind, size, ports, detail):
    p = Part()
    for at, d in ports:
        p.collar(size, at, d, detail)
    if detail:
        for path in rails(kind, size, ports, detail):
            p.rod(path, size.rail, METAL, 10 if detail == 2 else 5, caps=False)
    if size is LARGE and kind != "junction":  # a hoop half way, held by the rails
        if kind == "straight":
            at, along, across = (ports[0][0] + ports[1][0]) / 2, Z, (X, Y)
        else:
            centre, bend = bend_of(ports)
            radial = (-Y + Z).normalized()
            at, along, across = centre + radial * bend, (Y + Z).normalized(), (X, radial)
        n = {2: 40, 1: 20, 0: 10}[detail]
        ring = lambda r, o: p.loop([at + along * o + (across[0] * math.cos(2 * math.pi * k / n) + across[1] * math.sin(2 * math.pi * k / n)) * r for k in range(n)])
        out = lambda c: (c - at) - along * (c - at).dot(along)
        lo, hi, w = size.outer + 0.002, size.outer + 0.028, 0.035
        a, b, c, e = ring(lo, -w), ring(hi, -w), ring(hi, w), ring(lo, w)
        p.skin(a, b, METAL, lambda c: -along)
        p.skin(b, c, METAL, out)
        p.skin(c, e, METAL, lambda c: along)
        if detail:
            for su in (-1, 1):
                for sv in (-1, 1):
                    way = across[0] * su + across[1] * sv
                    p.rod([at + way.normalized() * size.outer, at + way * size.rail_at], size.rail * 0.7, METAL, 6)
    return p.mesh("metal")


def scaffold(kind, size, ports):
    """The frame shown while the block is being built: a thin square round each port, and the rails."""
    p = Part()
    r, h = size.rail * 0.7, size.half * 0.95
    for at, d in ports:
        u, v = side_axes(d)
        o = at - d * r * 1.2
        corners = [o + u * h + v * h, o - u * h + v * h, o - u * h - v * h, o + u * h - v * h]
        for a, b in zip(corners, corners[1:] + corners[:1]):
            p.rod([a, b], r, METAL, 6)
    for path in rails(kind, size, ports, 1):
        p.rod(path, r, METAL, 6)
    return p.mesh("scaffold")


def join(name, meshes):
    """Several meshes as one, with one material slot per material, in Blender's axes."""
    out, slots = bmesh.new(), []
    for me in meshes:
        remap = []
        for m in me.materials:
            if m.name not in slots:
                slots.append(m.name)
            remap.append(slots.index(m.name))
        first = len(out.faces)
        out.from_mesh(me)
        out.faces.ensure_lookup_table()
        for f in out.faces[first:]:
            f.material_index = remap[f.material_index] if remap else 0
        bpy.data.meshes.remove(me)
    bmesh.ops.dissolve_degenerate(out, dist=1e-6, edges=out.edges)
    bmesh.ops.triangulate(out, faces=out.faces, quad_method="BEAUTY", ngon_method="BEAUTY")
    uv = out.loops.layers.uv.new("UVMap")
    for f in out.faces:
        f.smooth = True
        s = MATERIALS[slots[f.material_index]][4]
        n = [abs(c) for c in f.normal]
        k = n.index(max(n))
        for l in f.loops:
            c = l.vert.co
            l[uv].uv = (0.5 + s * (c.z if k == 0 else c.x), 0.5 + s * (c.z if k == 1 else c.y))
    bmesh.ops.transform(out, matrix=Matrix(((1, 0, 0, 0), (0, 0, -1, 0), (0, 1, 0, 0), (0, 0, 0, 1))), verts=out.verts)
    me = bpy.data.meshes.new(name)
    out.to_mesh(me)
    out.free()
    for s in slots:
        me.materials.append(material(s))
    me.set_sharp_from_angle(angle=math.radians(35))
    return me


def deformed(me, name, size):
    """The damaged look: the same block with a dented surface that stays inside its own box."""
    bm = bmesh.new()
    bm.from_mesh(me)
    lo = [min(v.co[k] for v in bm.verts) for k in range(3)]
    hi = [max(v.co[k] for v in bm.verts) for k in range(3)]
    for _ in range(2):  # long flat faces need points in the middle before they can bend
        long_edges = [e for e in bm.edges if e.calc_length() > size.half * 0.55]
        if not long_edges:
            break
        bmesh.ops.subdivide_edges(bm, edges=long_edges, cuts=1)
        bmesh.ops.triangulate(bm, faces=bm.faces)
    middle = Vector([(a + b) / 2 for a, b in zip(lo, hi)])
    for v in bm.verts:
        push = noise.noise_vector(v.co * (2.2 / size.half) + Vector((3.1, 7.7, 1.3))) * size.half * 0.07 - (v.co - middle).normalized() * size.half * 0.02
        v.co = Vector([max(lo[k], min(hi[k], v.co[k] + push[k])) for k in range(3)])
    out = bpy.data.meshes.new(name)
    bm.to_mesh(out)
    bm.free()
    for m in me.materials:
        out.materials.append(m)
    for p in out.polygons:
        p.use_smooth = True
    out.set_sharp_from_angle(angle=math.radians(30))
    return out


def place(scene, name, me, tags):
    ob = bpy.data.objects.new(name, me)
    scene.collection.objects.link(ob)
    m = ob.modifiers.new("Flat faces stay flat", "WEIGHTED_NORMAL")
    m.mode, m.keep_sharp, m.weight = "FACE_AREA", True, 100
    for k, v in tags.items():
        ob[k] = v
    return ob


def export(path, objects):
    bpy.context.view_layer.update()  # new objects can only be selected after this
    os.makedirs(os.path.dirname(path), exist_ok=True)
    for o in bpy.context.view_layer.objects:
        o.select_set(o in objects)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.export_scene.fbx(filepath=path, check_existing=False, use_selection=True, object_types={"MESH"}, use_custom_props=True,
                             apply_scale_options="FBX_SCALE_ALL", use_mesh_modifiers=True, mesh_smooth_type="OFF", add_leaf_bones=False, bake_anim=False)


def icon(scene, ob, path):
    """The build-menu picture: transparent background, like the stock ones."""
    for o in scene.objects:
        o.hide_render = o is not ob
    corners = [Vector(c) for c in ob.bound_box]
    middle, reach = sum(corners, Vector()) / 8, max((a - b).length for a in corners for b in corners)
    cam = bpy.data.objects.new("Camera", bpy.data.cameras.new("Camera"))
    cam.data.lens = 85
    view = Vector((0.62, -0.93, 0.62)).normalized()
    cam.location = middle + view * reach * 2.35
    cam.rotation_euler = (-view).to_track_quat("-Z", "Y").to_euler()
    scene.collection.objects.link(cam)
    scene.camera = cam
    for at, power, spread in (((-0.5, -1.1, 0.9), 30, 0.6), ((1.2, -0.2, 0.5), 20, 0.7), ((0.1, 0.4, 1.3), 20, 0.7)):
        li = bpy.data.lights.new("Light", "AREA")
        li.energy, li.size = power * reach * reach, spread * reach
        o = bpy.data.objects.new("Light", li)
        o.location = middle + Vector(at) * reach * 1.3
        o.rotation_euler = (-Vector(at)).to_track_quat("-Z", "Y").to_euler()
        scene.collection.objects.link(o)
    world = bpy.data.worlds.new("World")
    world.use_nodes = True
    for n in world.node_tree.nodes:
        if n.type == "BACKGROUND":
            n.inputs[0].default_value, n.inputs[1].default_value = (0.5, 0.55, 0.62, 1), 0.55
    scene.world = world
    r = scene.render
    r.engine, r.film_transparent = "BLENDER_EEVEE", True
    r.resolution_x = r.resolution_y = 200
    r.resolution_percentage = 100
    r.image_settings.file_format, r.image_settings.color_mode = "PNG", "RGBA"
    r.filepath = path
    scene.view_settings.view_transform = "Standard"
    os.makedirs(os.path.dirname(path), exist_ok=True)
    bpy.ops.render.render(write_still=True)


def build(name, folder):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    kind, size, ports = BLOCKS[name]
    ports = [(p.copy(), d.copy()) for p, d in ports]
    lods, counts = [], []
    for i, detail in enumerate((2, 1, 0)):
        me = join(f"{name}_LOD{i}", [metal(kind, size, ports, detail), glass(scene, kind, size, ports, detail)])
        lods.append(place(scene, me.name, me, {"SECTION": "Conveyor"}))
        counts.append(len(me.polygons))
    frame = place(scene, "Scaffold", join("Scaffold", [scaffold(kind, size, ports)]), {"GROUP": "Scaffold"})
    bent = [place(scene, o.name + "_bent", deformed(o.data, o.name + "_bent", size), {"SECTION": "Conveyor"}) for o in lods[:2]]
    for sub, suffix, sets in (("NonFractured", "", [[o] for o in lods]), ("Fractured", "_Fractured", [[o, frame] for o in lods]), ("Deformed", "_Deformed", [[bent[0]], [bent[1]], [lods[2]]])):
        for i, objects in enumerate(sets):
            export(os.path.join(folder, "fbx", sub, name + suffix + (f"_LOD{i}" if i else "") + ".fbx"), objects)
    icon(scene, lods[0], os.path.join(folder, "icons", name + "_Icon.png"))
    box = [[round(v, 4) for v in c] for c in (map(min, zip(*(v.co for v in lods[0].data.vertices))), map(max, zip(*(v.co for v in lods[0].data.vertices))))]
    print(f"BUILT {name}: triangles {counts}, Blender box {box}")


args = sys.argv[sys.argv.index("--") + 1:]
for block in args[1:] or BLOCKS:
    build(block, args[0])
