#!/usr/bin/env python3
"""Build the Sextant's item shape from its light path.

    python3 tools/build_sextant_shape.py

The frame lies in the XY plane, 16 units to a block. The observer's eye is at +X looking toward -X:

    sky -> index mirror (on the arm's pivot) -> horizon glass -> telescope -> eye

The horizon glass faces halfway between the telescope and the index mirror. The index mirror is
parallel to it when the arm reads zero, and turns with the arm. Computing both from the same three
points keeps the mirrors honest if any part is moved.
"""

import json
import math
from pathlib import Path

OUTPUT = Path(__file__).resolve().parent.parent / "assets/astraterra/shapes/item/sextant.json"

PIVOT = (8.0, 13.2)
LIMB_RADIUS = 10.4
HALF_ARC = 32.0       # degrees either side of straight down
ARM_ZERO = -62.0      # where the arm points when the sextant reads zero
ARM_TURN = 20.0       # the arm's own swing; the scale reads twice this
SIGHT_Y = 8.4         # height of the telescope's axis
SIGHT_Z = 9.9         # the optics stand proud of the frame, on its front
FRAME_Z = (7.7, 8.3)

elements = []


def polar(origin, radius, degrees):
    angle = math.radians(degrees)
    return origin[0] + radius * math.cos(angle), origin[1] + radius * math.sin(angle)


def box(name, center, size, texture, rz=0.0, rx=0.0, faces=None):
    """A box by centre and size, turned about its own centre. `faces` overrides single textures."""
    uv_sizes = {
        "north": (size[0], size[1]), "south": (size[0], size[1]),
        "east": (size[2], size[1]), "west": (size[2], size[1]),
        "up": (size[0], size[2]), "down": (size[0], size[2]),
    }
    element = {
        "name": name,
        "from": [round(c - s / 2, 4) for c, s in zip(center, size)],
        "to": [round(c + s / 2, 4) for c, s in zip(center, size)],
        "rotationOrigin": [round(c, 4) for c in center],
        "faces": {
            face: {
                "texture": "#" + (faces or {}).get(face, texture),
                "uv": [0.0, 0.0, round(min(w, 16.0), 3), round(min(h, 16.0), 3)],
            }
            for face, (w, h) in uv_sizes.items()
        },
    }
    if rz:
        element["rotationZ"] = round(rz, 4)
    if rx:
        element["rotationX"] = round(rx, 4)
    elements.append(element)


def bar(name, start, end, width, z, texture):
    dx, dy = end[0] - start[0], end[1] - start[1]
    middle = ((start[0] + end[0]) / 2, (start[1] + end[1]) / 2, (z[0] + z[1]) / 2)
    box(name, middle, (math.hypot(dx, dy), width, z[1] - z[0]), texture, rz=math.degrees(math.atan2(dy, dx)))


def arc(name, radius, width, z, texture, half_arc, segments):
    step = 2 * half_arc / segments
    # Long enough for neighbours to meet at the outer edge, so the curve has no notches.
    length = 2 * (radius + width / 2) * math.tan(math.radians(step / 2))
    for i in range(segments):
        angle = -90 - half_arc + step * (i + 0.5)
        x, y = polar(PIVOT, radius, angle)
        box(f"{name}-{i}", (x, y, (z[0] + z[1]) / 2), (length, width, z[1] - z[0]), texture, rz=angle + 90)


def tube(name, x0, x1, diameter, texture, faces=None):
    """An octagonal tube along the sight line: two square prisms an eighth of a turn apart."""
    side = diameter * 0.924
    for i, turn in enumerate((0.0, 45.0)):
        inset = i * 0.01
        box(f"{name}-{i}", ((x0 + x1) / 2, SIGHT_Y, SIGHT_Z), (x1 - x0 - inset, side, side * 0.72 if i else side),
            texture, rx=turn, faces=faces)


def normal_between(a, b):
    """Direction a mirror faces to throw light arriving along `a` out along `b` (both unit, outward)."""
    return math.degrees(math.atan2(a[1] + b[1], a[0] + b[0]))


def glass_plate(name, center, normal, height, z, texture, thickness=0.22):
    """A plate standing on the frame, square to it, facing `normal` degrees."""
    box(name, (center[0], center[1], (z[0] + z[1]) / 2), (thickness, height, z[1] - z[0]), texture, rz=normal)


def framed_shade(name, center, normal, z0, texture, size=1.7):
    """A square of tinted glass in a brass rim, hinged at its foot."""
    glass_plate(name + "-glass", center, normal, size, (z0 + 0.3, z0 + 0.3 + size), texture, 0.12)
    glass_plate(name + "-foot", center, normal, size + 0.4, (z0, z0 + 0.3), "metal", 0.24)
    glass_plate(name + "-top", center, normal, size + 0.4, (z0 + 0.3 + size, z0 + 0.5 + size), "metal", 0.24)
    for side in (-1, 1):
        x, y = polar(center, side * (size / 2 + 0.1), normal + 90)
        glass_plate(f"{name}-side{side}", (x, y), normal, 0.2, (z0 + 0.3, z0 + 0.3 + size), "metal", 0.24)


# --- Frame -------------------------------------------------------------------------------------
left_foot = polar(PIVOT, LIMB_RADIUS, -90 - HALF_ARC + 1)
right_foot = polar(PIVOT, LIMB_RADIUS, -90 + HALF_ARC - 1)
arc("limb", LIMB_RADIUS, 1.1, FRAME_Z, "metal", HALF_ARC, 12)
arc("scale", LIMB_RADIUS + 0.1, 0.55, (8.3, 8.38), "silver", HALF_ARC - 1, 12)
bar("frame-left", PIVOT, left_foot, 0.7, (7.72, 8.28), "metal")
bar("frame-right", PIVOT, right_foot, 0.7, (7.72, 8.28), "metal")
arc("brace", 6.3, 0.5, (7.76, 8.24), "metal", HALF_ARC - 2, 6)
bar("strut-left", polar(PIVOT, 6.3, -104), polar(PIVOT, LIMB_RADIUS - 0.4, -112), 0.42, (7.78, 8.22), "metal")
bar("strut-right", polar(PIVOT, 6.3, -76), polar(PIVOT, LIMB_RADIUS - 0.4, -68), 0.42, (7.78, 8.22), "metal")
bar("strut-top", PIVOT, polar(PIVOT, 6.3, -90), 0.42, (7.78, 8.22), "metal")

# Graduations: a long mark every ten degrees of reading, which is five of the arm's swing.
for i in range(13):
    angle = ARM_ZERO - i * 4.6
    long_mark = i % 3 == 0
    x, y = polar(PIVOT, LIMB_RADIUS + (0.1 if long_mark else 0.2), angle)
    box(f"mark-{i}", (x, y, 8.4), (0.5 if long_mark else 0.3, 0.09, 0.06), "dark", rz=angle)

# --- Index arm, clamp and micrometer drum -------------------------------------------------------
arm = ARM_ZERO - ARM_TURN
box("pivot", (*PIVOT, 8.3), (1.7, 1.7, 0.9), "metal")
box("pivot-turned", (*PIVOT, 8.3), (1.7, 1.7, 0.88), "metal", rz=45)
bar("index-arm", polar(PIVOT, -0.6, arm), polar(PIVOT, LIMB_RADIUS + 0.9, arm), 0.8, (8.42, 8.72), "metal")
box("vernier-window", (*polar(PIVOT, LIMB_RADIUS + 0.1, arm), 8.74), (0.75, 1.5, 0.1), "silver", rz=arm)
box("clamp", (*polar(PIVOT, LIMB_RADIUS + 1.1, arm), 8.4), (0.8, 1.7, 1.2), "metal", rz=arm)
drum = polar(polar(PIVOT, LIMB_RADIUS + 1.1, arm), 1.35, arm + 90)
box("drum", (*drum, 8.4), (1.2, 1.0, 1.2), "silver", rz=arm)
box("drum-knurl", (*polar(drum, 0.65, arm + 90), 8.4), (0.9, 0.3, 0.9), "dark", rz=arm)

# --- Mirrors ------------------------------------------------------------------------------------
# The horizon glass sits where the sight line crosses the left limb of the frame.
limb_angle = math.radians(-90 - HALF_ARC + 1)
glass_radius = (SIGHT_Y - PIVOT[1]) / math.sin(limb_angle)
horizon = (PIVOT[0] + glass_radius * math.cos(limb_angle), SIGHT_Y)
to_pivot = (PIVOT[0] - horizon[0], PIVOT[1] - horizon[1])
length = math.hypot(*to_pivot)
to_pivot = (to_pivot[0] / length, to_pivot[1] / length)
horizon_normal = normal_between((1.0, 0.0), to_pivot)
index_normal = horizon_normal + 180 - ARM_TURN

# The index mirror, silvered on the side that faces the sky and backed in brass.
glass_plate("index-mirror", polar(PIVOT, 0.12, index_normal), index_normal, 2.5, (8.95, 11.35), "silver", 0.16)
glass_plate("index-backing", polar(PIVOT, -0.12, index_normal), index_normal, 2.8, (8.7, 11.55), "metal", 0.3)

# The horizon glass: the half nearest the frame is silvered, the outer half is clear. That split is
# what puts the horizon and the star side by side in the eyepiece.
glass_plate("horizon-silvered", horizon, horizon_normal, 2.3, (8.7, SIGHT_Z), "silver", 0.2)
glass_plate("horizon-clear", horizon, horizon_normal, 2.3, (SIGHT_Z, 11.1), "glass", 0.14)
glass_plate("horizon-foot", horizon, horizon_normal, 2.7, (8.2, 8.7), "metal", 0.5)
for end in (-1, 1):
    glass_plate(f"horizon-post{end}", polar(horizon, end * 1.2, horizon_normal + 90), horizon_normal, 0.22,
                (8.7, 11.1), "metal", 0.34)
glass_plate("horizon-cap", horizon, horizon_normal, 2.6, (11.1, 11.3), "metal", 0.34)

# --- Shade glasses ------------------------------------------------------------------------------
# Two index shades stand across the path between the mirrors. The horizon shade stands beyond the
# horizon glass on the direct line.
path_angle = math.degrees(math.atan2(to_pivot[1], to_pivot[0]))
framed_shade("shade-red", polar(horizon, length * 0.42, path_angle), path_angle, 8.6, "red")
framed_shade("shade-green", polar(horizon, length * 0.58, path_angle), path_angle, 8.6, "green")
framed_shade("shade-smoke", (horizon[0] - 1.9, SIGHT_Y), 0.0, 8.6, "smoke")
bar("shade-arm", (horizon[0] - 2.0, SIGHT_Y), horizon, 0.5, (8.3, 8.6), "metal")

# --- Telescope ----------------------------------------------------------------------------------
tube("objective", 8.7, 10.1, 2.1, "metal", {"west": "glass"})
tube("scope", 10.1, 13.6, 1.45, "metal")
tube("scope-collar", 11.6, 12.0, 1.75, "metal")
tube("eyepiece", 13.6, 14.8, 1.75, "dark", {"east": "glass"})
rail_x = PIVOT[0] + (SIGHT_Y - PIVOT[1]) / math.tan(math.radians(-90 + HALF_ARC - 1))
box("scope-bracket", (rail_x, SIGHT_Y, 8.75), (0.9, 1.0, 1.1), "metal")

# --- Handle, behind the frame -------------------------------------------------------------------
box("handle", (8.6, 6.6, 5.9), (1.3, 4.6, 1.3), "wood", rz=8)
box("handle-swell", (8.6, 6.6, 5.9), (1.55, 2.8, 1.55), "wood", rz=8)
for name, offset in (("handle-post-top", 1.9), ("handle-post-foot", -1.9)):
    x, y = polar((8.6, 6.6), offset, 98)
    box(name, (x, y, 6.9), (0.6, 0.6, 1.9), "metal", rz=8)

shape = {
    "editor": {"allAngles": True},
    "textureWidth": 16,
    "textureHeight": 16,
    "textures": {
        "metal": "game:block/metal/ingot/brass",
        "silver": "game:block/metal/ingot/silver",
        "dark": "game:block/metal/ingot/blackbronze",
        "wood": "game:block/wood/debarked/mahogany",
        "glass": "game:item/resource/ungraded/clearquartz",
        "red": "game:item/resource/ungraded/cinnabar",
        "green": "game:item/resource/ungraded/olivine",
        "smoke": "game:item/resource/ungraded/smokyquartz",
    },
    "elements": elements,
}

if __name__ == "__main__":
    # One element to a line: small enough to ship, and a moved part shows as one changed line.
    head = json.dumps({**shape, "elements": []}, indent=2)
    body = ",\n    ".join(json.dumps(element) for element in elements)
    OUTPUT.write_text(head.replace('"elements": []', f'"elements": [\n    {body}\n  ]') + "\n")
    print(f"{OUTPUT.name}: {len(elements)} elements; horizon glass faces {horizon_normal:.1f} deg, "
          f"index mirror {index_normal:.1f} deg, reading {2 * ARM_TURN:.0f} deg")
