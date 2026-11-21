"""Regenerate the seed meshes and inventory icons with Blender in background mode.

blender --background --factory-startup --python-exit-code 1 --python build/GenerateSeedAssets.py
"""

import math
from pathlib import Path
import random
import struct
import zlib

import bmesh
import bpy
from mathutils import Vector


OUTPUT = Path(__file__).resolve().parents[1] / "Resources" / "Seeds"
PALETTE = (
    "803e14 ba6726 ce8134 de9a4e eeaa59 "  # Raspberry
    "173363 21508b 3973a5 e4e5de faf9f3 "  # Blueberry: berry-blue stripes and ivory hull
    "81551f a57223 b98029 cb952f dda748 "  # Cloudberry
    "421d14 632419 803724 994932 b46645 "  # Lingonberry
    "503820 845528 a87736 c2924d d3b17b a69164 cabc99 e6e0c8 f8f4dd "  # Dandelion
    "363e2b 6d7144 05777e 08bac6 64e2e0 "  # Thistle
    "81120e b91b12 d62e20 f45d3c 574f46 "  # Red gills, grey-brown stalk
    "b29a0b dcc80c f1e322 fff253 756f44 "  # Yellow gills, olive stalk
    "202126 29292e 37383a 4a4948 686560 "  # Smoke puff shell
    "39482f 607345 94a660 b9ba71 c5883c f2b958 "  # Fiddlehead
    "d4910e fbc31a ffdb4c 18181a "  # Smoke puff pigment and pores
    "10373e 155961 227b85 a3bcb0 9bcac0 "  # Blue mushroom
).split()


def linear(channel):
    value = channel / 255
    return value / 12.92 if value <= 0.04045 else ((value + 0.055) / 1.055) ** 2.4


def write_palette():
    # PNG scanlines start at the top. Unity UV (0, 0) is at the bottom.
    pixels = [bytes.fromhex(color) for color in PALETTE]
    pixels.extend([pixels[-1]] * (64 - len(pixels)))
    rows = b"".join(b"\0" + b"".join(pixels[y * 8 : y * 8 + 8]) for y in reversed(range(8)))

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    image = b"\x89PNG\r\n\x1a\n"
    image += chunk(b"IHDR", struct.pack(">IIBBBBB", 8, 8, 8, 2, 0, 0, 0))
    image += chunk(b"IDAT", zlib.compress(rows))
    (OUTPUT / "Palette.png").write_bytes(image + chunk(b"IEND", b""))


class Sculpture:
    def __init__(self):
        self.verts = []
        self.faces = []
        self.colors = []

    def vertex(self, value):
        self.verts.append(tuple(value))
        return len(self.verts) - 1

    def face(self, indices, color):
        self.faces.append(indices)
        self.colors.append(color)

    def tube(self, points, radii, color, sides=5):
        """Tapered stem or ridge along an open curve."""
        points = [Vector(point) for point in points]
        rings = []
        for index, (point, radius) in enumerate(zip(points, radii, strict=True)):
            tangent = (points[min(index + 1, len(points) - 1)] - points[max(index - 1, 0)]).normalized()
            # Project the previous normal into the new plane to avoid twisting.
            if index == 0:
                axis = Vector((0, 0, 1)) if abs(tangent.z) < 0.9 else Vector((0, 1, 0))
                normal = tangent.cross(axis).normalized()
            else:
                normal = (normal - tangent * tangent.dot(normal)).normalized()
            cross = tangent.cross(normal)
            rings.append([
                self.vertex(point + radius * (normal * math.cos(a) + cross * math.sin(a)))
                for a in (math.tau * step / sides for step in range(sides))
            ])
        self.face(tuple(reversed(rings[0])), color)
        for before, after in zip(rings, rings[1:]):
            for i in range(sides):
                j = (i + 1) % sides
                self.face((before[i], before[j], after[j], after[i]), color)
        self.face(tuple(rings[-1]), color)

    def pip(self, center, length, width, height, angle, tone):
        """An asymmetric seed with its tip toward local +x."""
        center = Vector(center)
        ca, sa = math.cos(angle), math.sin(angle)
        axis = Vector((ca, sa, 0))
        side = Vector((-sa, ca, 0))
        up = Vector((0, 0, 1))

        def local(x, y, z):
            return center + axis * (x * length) + side * (y * width) + up * (z * height)

        steps = 8
        start = self.vertex(local(-0.52, 0, -0.03))
        rings = []
        for axial, radius in ((-0.39, 0.63), (-0.16, 1.0), (0.12, 0.9), (0.32, 0.57)):
            ring = []
            for i in range(steps):
                a = math.tau * i / steps
                ring.append(self.vertex(local(axial, radius * 0.5 * math.cos(a), radius * 0.5 * math.sin(a))))
            rings.append(ring)
        end = self.vertex(local(0.53, -0.06, 0.07))
        for i in range(steps):
            j = (i + 1) % steps
            self.face((start, rings[0][j], rings[0][i]), tone)
            for before, after in zip(rings, rings[1:]):
                self.face((before[i], before[j], after[j], after[i]), tone)
            self.face((rings[-1][i], rings[-1][j], end), tone)


def seed_axes(center, turn, roll):
    turn, roll = math.radians(turn), math.radians(roll)
    axis = Vector((math.cos(turn), math.sin(turn), 0))
    side = Vector((-axis.y, axis.x, 0))
    up = Vector((0, 0, 1))
    return Vector(center), axis, side * math.cos(roll) + up * math.sin(roll), up * math.cos(roll) - side * math.sin(roll)


def raspberry_kernel(shape, center, turn, roll, scale, seed):
    """A bent, netted stone: the dual of a jittered triangular shell gives one continuous raised testa."""
    origin, axis, across, up = seed_axes(center, turn, roll)
    rng = random.Random(seed)
    units = [Vector((-1, 0, 0))]
    rings, sides = 4, 8
    for i in range(1, rings + 1):
        for j in range(sides):
            theta = math.pi * (i + rng.uniform(-0.30, 0.30)) / (rings + 1)
            a = math.tau * (j + 0.5 * (i % 2) + rng.uniform(-0.27, 0.27)) / sides
            theta += 0.12 * math.sin(theta) * math.sin(a + theta * 1.5)
            a += 0.24 * math.sin(2 * theta + a)
            units.append(Vector((-math.cos(theta), math.sin(theta) * math.cos(a), math.sin(theta) * math.sin(a))))
    units.append(Vector((1, 0, 0)))

    def idx(i, j):
        return 1 + (i - 1) * sides + j % sides

    triangles = []
    for j in range(sides):
        triangles.append((0, idx(1, j), idx(1, j + 1)))
        triangles.append((len(units) - 1, idx(rings, j + 1), idx(rings, j)))
        for i in range(1, rings):
            k = j + i % 2
            triangles.extend(((idx(i, j), idx(i + 1, k), idx(i + 1, k - 1)),
                              (idx(i, j + 1), idx(i + 1, k), idx(i, j))))

    def point(n, relief):
        u, v, w = n.normalized()
        waist = 1 - 0.19 * u
        return origin + scale * (axis * (0.58 * u) +
                                 across * (0.31 * v * waist + 0.18 * u * u + 0.04 * u) +
                                 up * (0.24 * w * waist + 0.03 * u * u) +
                                 (axis * (u * 0.55) + across * v + up * w) * relief)

    # Shared junctions keep adjacent pits physically joined on the game mesh.
    cells = [[] for _ in units]
    junctions = []
    for face in triangles:
        n = sum((units[i] for i in face), Vector()).normalized()
        junction = shape.vertex(point(n, 0.012))
        junctions.append((n, junction))
        for i in face:
            cells[i].append(len(junctions) - 1)
    for n, neighbors in zip(units, cells, strict=True):
        a = n.cross(Vector((0, 0, 1)))
        if a.length < 0.01:
            a = n.cross(Vector((0, 1, 0)))
        b = n.cross(a)
        cycle = sorted((junctions[i] for i in neighbors), key=lambda pair: math.atan2(pair[0].dot(b), pair[0].dot(a)))
        floor = shape.vertex(point(n, rng.uniform(-0.023, -0.002)))
        inset = rng.uniform(0.81, 0.9)
        lip = [shape.vertex(point(n.lerp(edge, inset), 0.012)) for edge, _ in cycle]
        for i, (_, corner) in enumerate(cycle):
            j = (i + 1) % len(cycle)
            # Low transverse lips fade into the testa, leaving interrupted longitudinal wrinkles.
            rim = 2 if abs(cycle[i][0].x - cycle[j][0].x) < 0.13 else 3
            shape.face((corner, cycle[j][1], lip[j], lip[i]), rim)
            shape.face((floor, lip[i], lip[j]), 2 if seed % 3 else 1)


def smooth_kernel(shape, kind, center, turn, roll, scale):
    """Blueberry has a longitudinal fold and a blunt back; lingonberry ends in an off-centre point."""
    origin, axis, across, up = seed_axes(center, turn, roll)
    blue = kind == "Blueberry"
    sections = ((-0.51, 0.52), (-0.43, 0.83), (-0.20, 1.0), (0.09, 0.95),
                (0.32, 0.70), (0.45, 0.42)) if blue else (
                (-0.51, 0.37), (-0.42, 0.76), (-0.21, 1.0), (0.02, 0.96), (0.23, 0.70), (0.42, 0.35))
    sides = 12
    # Each column follows the long axis, tapering the stripe naturally at both tips.
    blueberry_bands = (9, 5, 9, 5, 8, 6, 9, 7, 9, 6, 8, 5)
    def point(u, radius, a):
        y, z = math.cos(a), math.sin(a)
        offset = (0.045 if blue else 0.12) * u * u - 0.13 * u
        # One shallow longitudinal furrow crosses the lit upper face of the blueberry seed.
        groove = 0.048 * radius if blue and abs(a - math.tau / 3) < 0.01 else 0
        return origin + scale * (axis * u + across * (offset + radius * y * (0.24 if blue else 0.31)) +
                                 up * (radius * z * (0.16 if blue else 0.14) - groove + 0.035 * u))
    start = shape.vertex(point(-0.57, 0, 0))
    end = shape.vertex(point(0.56, 0, 0))
    rings = [[shape.vertex(point(u, r, math.tau * j / sides)) for j in range(sides)] for u, r in sections]
    for j in range(sides):
        k = (j + 1) % sides
        tone = blueberry_bands[j] if blue else 16 + (j == 2)
        shape.face((start, rings[0][k], rings[0][j]), tone if blue else 16)
        for before, after in zip(rings, rings[1:]):
            shape.face((before[j], before[k], after[k], after[j]), tone)
        shape.face((rings[-1][j], rings[-1][k], end), tone)


def cloudberry_stone(shape, center, turn, roll, scale, variation):
    origin, axis, across, up = seed_axes(center, turn, roll)
    sections = 24
    def point(r, a, z):
        u, v = math.cos(a), math.sin(a)
        # The rubbed side of the broad stone is flatter, with an eccentric, blunt shoulder.
        outline = 1 + 0.085 * math.cos(3*a + variation) - 0.045 * math.cos(2*a - variation)
        return origin + scale * (axis * (0.57 * r * u * outline) +
                                 across * (0.44 * r * v * outline * (1 - 0.18*u) + 0.06*r*u) + up*z)

    def ring(r, z):
        return [shape.vertex(point(r, math.tau*j/sections, z)) for j in range(sections)]

    top = shape.vertex(point(0, 0, 0.20))
    base = shape.vertex(point(0, 0, -0.16))
    profile = [(0.0, 0.20), (0.35, 0.184), (0.60, 0.153), (0.78, 0.122),
               (0.86, 0.115), (0.91, 0.129), (0.97, 0.088), (1.0, 0.0)]
    # A rounded, ochre perimeter wraps over the broad compressed face.
    loops = [ring(r, z) for r, z in profile[1:] + [(0.94, -0.088), (0.67, -0.139)]]
    for j in range(sections):
        k = (j + 1) % sections
        shape.face((top, loops[0][j], loops[0][k]), 13)
        for n, (before, after) in enumerate(zip(loops, loops[1:])):
            tone = (13, 13, 13, 13, 14 if j < 12 else 13, 13, 12, 12)[n]
            shape.face((before[j], after[j], after[k], before[k]), tone)
        shape.face((loops[-1][j], base, loops[-1][k]), 12)

    def surface(uv, height):
        r = uv.length
        angle = math.atan2(uv.y, uv.x) + 0.20 * variation
        for (lo, low), (hi, high) in zip(profile, profile[1:]):
            if r <= hi:
                return point(r, angle, low + (high - low) * (r - lo) / (hi - lo) + height)
        raise ValueError("Cloudberry crease outside the shell")

    def crease(uvs, widths):
        # A narrow folded strip: its lip follows the crown and disappears into the rolled edge.
        path = [Vector(uv) for uv in uvs]
        rows = []
        for i, (uv, width) in enumerate(zip(path, widths, strict=True)):
            along = (path[min(i+1, len(path)-1)] - path[max(0, i-1)]).normalized()
            side = Vector((-along.y, along.x))
            rows.append([shape.vertex(surface(uv + side * width * side_offset, height * width))
                         for side_offset, height in ((-1, -0.28), (-0.02, 0.23), (1, -0.28), (0, -0.45))])
        shape.face(tuple(reversed(rows[0])), 13)
        for prev, cur in zip(rows, rows[1:]):
            for i, tone in enumerate((12, 14, 13, 13)):
                j = (i + 1) % 4
                shape.face((prev[i], prev[j], cur[j], cur[i]), tone)
        shape.face(tuple(rows[-1]), 13)
    fork = (0.42, -0.03)
    crease(((-0.74, -0.54), (-0.53, -0.38), (-0.26, -0.34), (0.01, -0.23),
            (0.22, -0.18), fork, (0.61, 0.25), (0.81, 0.49)),
           (0.014, 0.030, 0.045, 0.044, 0.042, 0.048, 0.040, 0.016))
    crease((fork, (0.54, -0.06), (0.70, -0.17), (0.93, -0.28)), (0.014, 0.033, 0.037, 0.011))


def berry_seeds(kind):
    # X/Y offsets lie on the ground plane; turn and roll expose different faces of each seed.
    scatter = {
        "Raspberry": ((-0.57, -0.81, 29, 11, 1.00), (0.24, -0.78, 104, -32, 0.83),
                      (-0.85, 0.07, 143, 23, 0.80), (0.05, 0.29, 85, -3, 0.99),
                      (-0.68, 0.76, -19, 29, 0.68), (1.30, 0.47, -42, -6, 0.88)),
        "Blueberry": ((-0.19, 0.38, 57, -31, 0.98), (0.21, -1.64, 174, -3, 0.79),
                      (-0.03, -0.46, 13, -40, 1.04), (-0.01, 1.49, -33, -33, 1.04),
                      (-0.89, 0.04, 102, -5, 0.79), (1.03, -0.76, 143, 34, 0.99),
                      (0.38, 0.47, 94, -22, 0.72)),
        "Cloudberry": ((-0.95, 0.22, 80, 22, 1.03), (0.25, 0.49, -12, 10, 0.82),
                       (1.15, -0.17, 116, 30, 1.00), (0.09, -0.60, 133, -20, 0.90),
                       (-0.43, -1.73, 28, 33, 0.86)),
        "Lingonberry": ((-0.96, 0.76, 140, 11, 0.79), (-0.66, 0.08, 163, -18, 0.83),
                        (-0.32, 0.72, 99, 30, 0.76), (0.36, 1.08, 68, -22, 0.68),
                        (0.53, 0.29, 35, 9, 0.94), (1.38, -0.14, -9, -26, 0.56),
                        (0.32, -0.74, -57, 8, 0.91), (-0.54, -1.46, -104, 25, 0.72)),
    }
    shape = Sculpture()
    for i, (x, y, turn, roll, scale) in enumerate(scatter[kind]):
        start = len(shape.verts)
        center = (x, y, 0)
        if kind == "Raspberry":
            raspberry_kernel(shape, center, turn, roll, scale, 13 + 5 * i)
        elif kind == "Cloudberry":
            cloudberry_stone(shape, center, turn, roll, scale, 1.1 + 1.4 * i)
        else:
            smooth_kernel(shape, kind, center, turn, roll, scale)
        # Every kernel contacts the ground even when shown rolled onto its side.
        kernel = shape.verts[start:]
        floor = min(z for _, _, z in kernel)
        shape.verts[start:] = [(vx, vy, z - floor) for vx, vy, z in kernel]
    return shape


def wind_seeds(is_thistle):
    """One achene. Every pappus bristle grows from a face in the same closed shell."""
    shape = Sculpture()
    rng = random.Random(776 if is_thistle else 725)
    axis = Vector((0.34, 0.52, 0.79) if is_thistle else (0.31, 0.43, 0.845)).normalized()
    across = Vector((axis.y, -axis.x, 0)).normalized()
    back = axis.cross(across)
    count = 28 if is_thistle else 32
    # Axial length, half-width, half-depth, rib prominence and colour of each band.
    if is_thistle:
        bands = [(0.045, .065, .050, .08, 29), (.17, .135, .10, .13, 29),
                 (.34, .16, .115, .15, 30), (.53, .14, .108, .12, 30),
                 (.61, .092, .074, .12, 29), (.65, .064, .054, .06, 24),
                 (.695, .055, .055, .0, 31), (.725, .055, .055, .0, 32)]
    else:
        bands = [(0.04, .042, .034, .08, 20), (.17, .079, .064, .15, 21),
                 (.39, .091, .071, .22, 21), (.55, .083, .064, .20, 22),
                 (.63, .055, .049, .18, 22), (.68, .034, .034, .05, 23),
                 (1.04, .029, .029, .0, 23), (1.47, .023, .023, .0, 24),
                 (1.64, .044, .044, .0, 26), (1.68, .044, .044, .0, 27)]
    length = bands[-1][0]

    def center(h):
        # A very slight bow in the dandelion beak. Body, beak and hub share this centerline.
        bow = (.016 if is_thistle else .052) * math.sin(math.pi * h / length)
        return axis * h + across * bow

    rings = []
    for h, width, depth, groove, color in bands:
        ring = []
        for i in range(count):
            theta = math.tau * i / count
            rib = 1 - groove * (i % 2)
            ring.append(shape.vertex(center(h) + rib * (across * width * math.cos(theta) +
                                                         back * depth * math.sin(theta))))
        rings.append(ring)
    base = shape.vertex(center(0))
    for i in range(count):
        j = (i + 1) % count
        shape.face((base, rings[0][j], rings[0][i]), bands[0][-1])
        for k in range(len(rings) - 2):
            tone = bands[k][-1]
            if k < 4 and i % 4 == 0:
                tone = 29 if is_thistle else max(20, tone - 1)
            shape.face((rings[k][i], rings[k][j], rings[k+1][j], rings[k+1][i]), tone)
    shape.face(tuple(rings[-1]), bands[-1][-1])
    hub = center(length - .018)
    for i in range(count):
        j = (i + 1) % count
        # The open quad on the rim is the actual root of the bristle, not a floating tube.
        last = (rings[-2][i], rings[-2][j], rings[-1][j], rings[-1][i])
        angle = math.tau * (i + .5) / count
        spread = rng.uniform(.78, 1.20) if is_thistle else rng.uniform(.78, 1.15)
        lift = rng.uniform(.64, 1.35) if is_thistle else rng.uniform(.065, .44)
        if is_thistle and i % 4 == 0:
            spread *= .57
            lift *= 1.12
        sway = rng.uniform(-.10, .10)
        steps = (.17, .36, .385, .58, .605, .79, .815, 1.0) if is_thistle else (.18, .46, .73, .91, 1.0)
        for k, t in enumerate(steps):
            sweep = angle + sway * t
            radial = across * math.cos(sweep) + back * math.sin(sweep)
            tangent = -across * math.sin(sweep) + back * math.cos(sweep)
            rise = lift * (t ** (.84 if is_thistle else 1.48))
            p = hub + radial * (.049 + spread * t) + axis * rise
            if not is_thistle:
                p += across * (.12 * t * t)
            width = (.010 + .006 * math.sin(math.pi * t) - .007 * t**3) * (1.16 if i % 4 == 0 else 1.0)
            if is_thistle:
                width *= 1.34
            thickness = width * .56
            cross = [shape.vertex(p + tangent * side * width + axis * vertical * thickness)
                     for side, vertical in ((-1,-1), (1,-1), (1,1), (-1,1))]
            if is_thistle:
                tone = 31 if t < .2 else 32 if t < .6 or i % 6 == 1 else 33
            else:
                tone = (25, 26, 27, 27, 28)[k] if i % 4 else (26, 27, 27, 28, 28)[k]
            for side in range(4):
                next_side = (side + 1) % 4
                face = (last[side], last[next_side], cross[next_side], cross[side])
                if is_thistle and k in (2, 4, 6) and side in (1, 3):
                    # A feathery barb grows out of this side of the main bristle.
                    sign = 1 if side == 1 else -1
                    tip = shape.vertex(p + tangent * sign * (.035 + .04 * t) +
                                       radial * .085 + axis * .11)
                    for corner in range(4):
                        shape.face((face[corner], face[(corner+1) % 4], tip), tone)
                else:
                    shape.face(face, tone)
            last = cross
        shape.face(tuple(last), 33 if is_thistle else 28)
    return shape


def gilled_spore_cap(kind):
    # Number and angle of the gills give each print its own silhouette.
    seed, folds, tilt, palette_start = {
        "Mushroom": (29, 38, -0.55, 34),
        "YellowMushroom": (34, 34, -0.38, 39),
        "BlueMushroom": (51, 28, 0.07, 59),
    }[kind]
    shape = Sculpture()
    rng = random.Random(seed)
    # Set the gilled face at a tilt so the icon shows the radial folds and the cap's thickness.
    normal = Vector((-0.18, tilt, 1)).normalized()
    across = Vector((1, 0, 0))
    across = (across - normal * normal.dot(across)).normalized()
    along = normal.cross(across)
    center = Vector((-0.06, 0.07, 0.38))
    shadow, fold, shell, ridge, accent = range(palette_start, palette_start + 5)
    grain_color = accent if kind == "BlueMushroom" else shell
    # Top, highlight and edge of the cut stalk at the centre of the gills.
    stalk, stalk_light, stalk_edge = (shell, ridge, fold) if kind == "BlueMushroom" else (accent, accent, accent)
    angles = [math.tau * (i + rng.uniform(-0.25, 0.25)) / folds for i in range(folds)]
    phases = [rng.uniform(-1, 1) for _ in range(folds)]
    strengths = [rng.uniform(0.76, 1.14) for _ in range(folds)]
    split = [i % 3 == 0 for i in range(folds)]

    def point(r, a, z, radial_scale=1.0):
        radius = r * (1 + 0.038 * math.sin(3*a + 1) + 0.025 * math.cos(5*a) + 0.018 * math.sin(9*a))
        radius -= 0.055 * r ** 4 * max(0, math.cos(a - 2.8)) ** 92
        xy = across * (radius * math.cos(a)) + along * (0.92 * radius * math.sin(a))
        # The stalk scar is off center by a few percent, much like the reference.
        xy += across * ((1 - r) * 0.06) + along * ((1 - r) * 0.045)
        if radial_scale != 1.0:
            stalk_axis = across * 0.06 + along * 0.045
            xy = stalk_axis + (xy - stalk_axis) * radial_scale
        return center + xy + normal * z

    # Alternate shorter and longer gills. Each crest and its adjacent troughs share vertices
    # around the entire cap, producing a continuous pleated surface down to its rounded lip.
    profiles = [(0.065, 0.205, 0), (0.105, 0.196, 0), (0.133, 0.114, 0),
                (0.17, 0.082, 0.035), (0.40, 0.118, 0.11), (0.68, 0.158, 0.145),
                (0.91, 0.132, 0.095), (0.97, 0.119, 0.031),
                (1.0, 0.091, 0.007), (0.99, 0.032, 0), (0.86, -0.10, 0), (0.46, -0.22, 0)]
    rings = []
    count = folds * 3
    for band, (radius, base_z, amplitude) in enumerate(profiles):
        ring = []
        # Widen the cut and its wall together. The first gill row bridges the wider stalk to the cap.
        radial_scale = (2.0, 2.0, 2.0, 1.8)[band] if band < 4 else 1.0
        # The gill relief needs three angular samples; the stalk scar and smooth back need one.
        for step in range(0, count, 1 if 3 <= band <= 7 else 3):
            i, part = divmod(step, 3)
            start = angles[i]
            end = angles[(i + 1) % folds] + (math.tau if i == folds - 1 else 0)
            a = start + (end - start) * (0, 0.47, 0.62)[part]
            a += 0.043 * math.sin(a * 4 + radius * 5) * radius + phases[i] * 0.04 * math.sin(radius * math.pi)
            strength = min(1, max(0, (radius - 0.28) / 0.31)) if split[i] else 1
            z = base_z + (0, 1, 0.92)[part] * strength * strengths[i] * amplitude
            z += 0.024 * radius * (math.sin(a * 3) + 0.45 * math.cos(a * 7))
            ring.append(shape.vertex(point(radius, a, z, radial_scale)))
        rings.append(ring)
    cut = shape.vertex(point(0, 0, 0.218))
    underside = shape.vertex(point(0, 0, -0.235))
    for i in range(folds):
        j = (i + 1) % folds
        cut_color = stalk if i % 7 else stalk_light
        shape.face((cut, rings[0][i], rings[0][j]), cut_color)
        for band, (inner, outer) in enumerate(zip(rings, rings[1:])):
            a = len(inner) // folds
            b = len(outer) // folds
            first = [inner[(i*a + k) % len(inner)] for k in range(a+1)]
            second = [outer[(i*b + k) % len(outer)] for k in range(b+1)]
            tone = shell if band != 10 else fold
            if band == 0:
                tone = cut_color
            elif band == 1:
                tone = stalk_edge
            elif band == 2:
                tone = fold
            if a == b:
                for part in range(a):
                    if a == 3:
                        tone = fold if band == 3 and split[i] else (fold, ridge if i % 4 else shell, shadow)[part]
                    shape.face((first[part], second[part], second[part+1], first[part+1]), tone)
            else:
                low, high = (first, second) if a < b else (second, first)
                shape.face((low[0], high[0], high[1]), tone)
                shape.face((low[0], high[1], high[2], low[1]), tone)
                shape.face((low[1], high[2], high[3]), tone)
        shape.face((rings[-1][j], rings[-1][i], underside), fold)

    # A few enlarged spore grains next to the print keep the material recognizable as a drop.
    for x, y, size, direction in ((0.68, -0.70, 0.21, -0.48), (0.94, -0.63, 0.14, 0.7), (0.82, -0.90, 0.105, 1.7)):
        shape.pip((x, y, 0.09), size, size * 0.62, size * 0.50, direction, grain_color)
    return shape


def smokepuff_spores():
    """Five charcoal puffballs with rough skins and small golden apical pores."""
    shape = Sculpture()
    # Radius and height from a flattened base up the round body, then over the apical button.
    profile = [(0.32, 0), (0.55, 0.13), (0.82, 0.39), (0.98, 0.70),
               (1.0, 0.98), (0.93, 1.25), (0.74, 1.48), (0.49, 1.62),
               (0.33, 1.67), (0.245, 1.67), (0.245, 1.76), (0.18, 1.85), (0.095, 1.88)]
    # A close pair in the main spill; three others have rolled to different distances.
    # Ground location, body radius, amount and direction of roll in degrees.
    poses = [(0.21, -0.44, 0.45, 21, 166),
             (1.24, 0.04, 0.36, 46, -5),
             (0.72, 1.73, 0.275, 54, -143),
             (0.44, 0.71, 0.30, 3, 120),
             (-0.38, 0.70, 0.37, 32, -73)]
    sides = 16
    for index, (x, y, size, tilt_deg, bearing_deg) in enumerate(poses):
        rng = random.Random(612 + index)
        turn = rng.uniform(0, math.tau)
        start = len(shape.verts)
        rings = []
        for band, (radius, height) in enumerate(profile):
            ring = []
            for i in range(sides):
                angle = turn + math.tau * (i + 0.43 * (band % 2) + rng.uniform(-0.14, 0.14)) / sides
                roughness = 0.046 if band < 9 else 0.018
                r = radius * (1 + 0.028 * math.sin(3 * angle + turn) + rng.uniform(-roughness, roughness))
                z = height + (rng.uniform(-roughness, roughness) if band else 0)
                ring.append(shape.vertex((size * r * math.cos(angle), size * 0.94 * r * math.sin(angle),
                                          size * (z - 0.92))))
            rings.append(ring)

        shape.face(tuple(reversed(rings[0])), 44)
        for band, (lower, upper) in enumerate(zip(rings, rings[1:])):
            for i in range(sides):
                j = (i + 1) % sides
                # Stagger the rows so the small facets suggest corky skin in any orientation.
                if band % 2:
                    triangles = ((lower[i], lower[j], upper[j]), (lower[i], upper[j], upper[i]))
                else:
                    triangles = ((lower[i], lower[j], upper[i]), (lower[j], upper[j], upper[i]))
                for tri in triangles:
                    if band >= 9:
                        shape.face(tri, 55 if band == 9 else 56)
                        continue
                    tone = rng.choices((44, 45, 46, 47), weights=(2, 6, 5, 1))[0]
                    if 2 <= band <= 7 and rng.random() < 0.27:
                        # A short crust fleck protrudes from its own shell facet.
                        a, b, c = (Vector(shape.verts[v]) for v in tri)
                        normal = (b - a).cross(c - a).normalized()
                        tip = shape.vertex((a + b + c) / 3 + size * rng.uniform(0.025, 0.065) * normal)
                        for k in range(3):
                            shape.face((tri[k], tri[(k+1) % 3], tip), tone)
                    else:
                        shape.face(tri, tone)
        shape.face(tuple(rings[-1]), 57)
        tilt, bearing = math.radians(tilt_deg), math.radians(bearing_deg)
        axis = Vector((math.sin(tilt) * math.cos(bearing), math.sin(tilt) * math.sin(bearing), math.cos(tilt)))
        rotation = Vector((0, 0, 1)).rotation_difference(axis)
        rolled = [rotation @ Vector(v) for v in shape.verts[start:]]
        offset = Vector((x, y, -min(v.z for v in rolled)))
        shape.verts[start:] = [tuple(v + offset) for v in rolled]
    return shape


def spore_caps(kind):
    return smokepuff_spores() if kind == "SmokePuff" else gilled_spore_cap(kind)


def fiddlehead_spores():
    shape = Sculpture()
    stalk = [Vector((-0.8 + 1.36 * t, -0.6 + 1.25 * t, 0.14 + 0.38 * t * t))
             for t in (0, 0.25, 0.5, 0.75, 1)]
    shape.tube(stalk, [0.068, 0.052, 0.044, 0.033, 0.019], 50)
    along = Vector((0.72, 0.69, 0.14))
    across = Vector((-0.69, 0.72, 0.04))
    for index, t in enumerate((0.18, 0.37, 0.56, 0.75, 0.93)):
        base = stalk[0].lerp(stalk[-1], t)
        for sign in (-1, 1):
            leaf = across * (sign * (0.59 - 0.25 * t)) + along * (0.47 - 0.16 * t)
            center = base + leaf * 0.51
            width = 0.31 - 0.10 * t
            leaf_side = Vector((-leaf.y, leaf.x, 0)).normalized()
            # Each leaflet is a thin folded blade with a visible midrib.
            edge = [shape.vertex(v) for v in (
                base, center + leaf_side * width * 0.48, base + leaf,
                center - leaf_side * width * 0.55)]
            top = shape.vertex(center + Vector((0, 0, 0.075)))
            bottom = shape.vertex(center - Vector((0, 0, 0.024)))
            for k in range(4):
                j = (k + 1) % 4
                shape.face((edge[k], top, edge[j]), 51 - (k < 2))
                shape.face((edge[k], edge[j], bottom), 49)
            # Ochre sori occur in rows on the underside of a fertile fern frond.
            for f in (0.28, 0.56, 0.79):
                point = base + leaf * f + Vector((0.01, -0.02, 0.07))
                crown = shape.vertex(point + Vector((0, 0, 0.042)))
                foot = shape.vertex(point - Vector((0, 0, 0.04)))
                ring = [shape.vertex(point + Vector((0.065 * math.cos(a), 0.052 * math.sin(a), 0)))
                        for a in (math.tau * k / 6 for k in range(6))]
                for k in range(6):
                    j = (k + 1) % 6
                    shape.face((crown, ring[k], ring[j]), 53 if f == 0.56 else 54)
                    shape.face((foot, ring[j], ring[k]), 53)
    return shape


def as_object(shape, name, materials):
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(shape.verts, [], shape.faces)
    for material in materials:
        mesh.materials.append(material)
    for face, tone in zip(mesh.polygons, shape.colors, strict=True):
        face.material_index = tone
    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    bm.to_mesh(mesh)
    bm.free()
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def export_mesh(obj):
    # GWS2: triangle count (UInt16), Unity-space min/max (float3 each), then palette + corners per triangle.
    mesh = obj.data
    mesh.calc_loop_triangles()
    verts = [v.co for v in mesh.vertices]
    lo = [min(v[i] for v in verts) for i in range(3)]
    hi = [max(v[i] for v in verts) for i in range(3)]
    origin = Vector(((lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, lo[2]))
    scale = 0.20 / max(hi[i] - lo[i] for i in range(3))
    world_verts = [(v - origin) * scale for v in verts]
    with (OUTPUT / (obj.name + ".mesh")).open("wb") as file:
        file.write(struct.pack("<4sH", b"GWS2", len(mesh.loop_triangles)))
        for limit in (min, max):
            file.write(struct.pack("<3f", *(limit(v[i] for v in world_verts) for i in (0, 2, 1))))
        for tri in mesh.loop_triangles:
            file.write(bytes((tri.material_index,)))
            # Blender z-up to Unity y-up reflects handedness. Reverse winding.
            for index in reversed(tri.vertices):
                v = world_verts[index]
                file.write(struct.pack("<3f", v.x, v.z, v.y))


def point_at(obj, point):
    obj.rotation_euler = (Vector(point) - obj.location).to_track_quat("-Z", "Y").to_euler()


def light(location, energy, size, color):
    bpy.ops.object.light_add(type="AREA", location=location)
    obj = bpy.context.object
    obj.data.energy = energy
    obj.data.shape = "DISK"
    obj.data.size = size
    obj.data.color = color
    point_at(obj, (0, 0, 0))


def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    write_palette()
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 32
    scene.cycles.seed = 1
    scene.render.resolution_x = scene.render.resolution_y = 128
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = True
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.image_settings.color_depth = "8"
    scene.world.use_nodes = True
    scene.world.node_tree.nodes.get("Background").inputs[0].default_value = (0.45, 0.52, 0.62, 1.0)
    scene.world.node_tree.nodes.get("Background").inputs[1].default_value = 0.5
    scene.view_settings.view_transform = "AgX"
    light((-3.2, -4.2, 5.7), 530, 3.1, (1.0, 0.9, 0.73))
    light((3.5, 0.4, 3.4), 240, 2.5, (0.72, 0.85, 1.0))
    light((-1.2, 4.0, 3.1), 300, 2.2, (1.0, 0.84, 0.68))
    bpy.ops.object.camera_add(location=(0.45, -3.3, 3.45))
    camera = bpy.context.object
    camera.data.type = "ORTHO"
    scene.camera = camera
    point_at(camera, (0, 0, 0))
    rotation = camera.rotation_euler.to_quaternion()
    right, up = rotation @ Vector((1, 0, 0)), rotation @ Vector((0, 1, 0))
    materials = []
    for hex_color in PALETTE:
        material = bpy.data.materials.new("#" + hex_color)
        material.use_nodes = True
        shader = material.node_tree.nodes["Principled BSDF"]
        shader.inputs["Base Color"].default_value = [linear(c) for c in bytes.fromhex(hex_color)] + [1.0]
        shader.inputs["Roughness"].default_value = 0.66
        materials.append(material)

    for name in ("Raspberry", "Blueberry", "Cloudberry", "Lingonberry", "Dandelion",
                 "Mushroom", "YellowMushroom", "BlueMushroom", "Thistle", "SmokePuff", "Fiddlehead"):
        if name in {"Dandelion", "Thistle"}:
            shape = wind_seeds(name == "Thistle")
        elif name in {"Mushroom", "YellowMushroom", "BlueMushroom", "SmokePuff"}:
            shape = spore_caps(name)
        elif name == "Fiddlehead":
            shape = fiddlehead_spores()
        else:
            shape = berry_seeds(name)
        obj = as_object(shape, name, materials)
        export_mesh(obj)
        bounds = [[v.co.dot(axis) for v in obj.data.vertices] for axis in (right, up)]
        center = sum(((min(values) + max(values)) * 0.5 * axis
                      for axis, values in zip((right, up), bounds)), Vector((0, 0, 0)))
        camera.location = Vector((0.45, -3.3, 3.45)) + center
        camera.data.ortho_scale = max(max(values) - min(values) for values in bounds) * 1.12
        scene.render.filepath = str(OUTPUT / (name + ".png"))
        bpy.ops.render.render(write_still=True)
        bpy.data.objects.remove(obj, do_unlink=True)


if __name__ == "__main__":
    main()
