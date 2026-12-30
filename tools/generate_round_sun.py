#!/usr/bin/env python3
"""Paint a round sun the same size as the one Vintage Story draws.

    python3 tools/generate_round_sun.py

The game draws its sun from a 256-pixel square texture: an opaque white core 96 pixels across,
then a warm glow that fades out over about 80 pixels. This paints the same core and the same glow
as a disc, so a round sun sits in the sky at the same size and brightness as the square one, and
an eclipse takes the same time. Nothing of the game's own texture is copied: the profile below is
the one it was measured to have.
"""

from pathlib import Path

import numpy as np
from PIL import Image

OUTPUT = Path(__file__).resolve().parent.parent / "assets/astraterra/textures/environment/sun-round.png"
SIZE = 256
CORE_RADIUS = 48.0
CORE = (255, 255, 255)
GLOW = (255, 254, 235)

# Glow alpha against distance outside the core, in pixels.
GLOW_DISTANCE = np.array([0, 8, 16, 24, 32, 40, 48, 56, 64, 72, 80], dtype=float)
GLOW_ALPHA = np.array([255, 188, 134, 91, 62, 43, 29, 17, 8, 2, 0], dtype=float)


def main() -> None:
    y, x = np.mgrid[:SIZE, :SIZE] + 0.5
    radius = np.hypot(x - SIZE / 2, y - SIZE / 2)
    outside = np.clip(radius - CORE_RADIUS, 0.0, None)
    alpha = np.interp(outside, GLOW_DISTANCE, GLOW_ALPHA)
    # A one-pixel blend at the edge of the core keeps the disc from stepping.
    edge = np.clip(radius - CORE_RADIUS + 0.5, 0.0, 1.0)[..., None]
    rgb = np.array(CORE, dtype=float) * (1 - edge) + np.array(GLOW, dtype=float) * edge
    pixels = np.dstack([rgb, alpha]).round().clip(0, 255).astype(np.uint8)
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(pixels, "RGBA").save(OUTPUT, optimize=True)
    print(OUTPUT)


if __name__ == "__main__":
    main()
