"""Native common-bond brick for the existing 1.92 metre district repeat."""
import numpy as np

REPEAT_METRES = 1.92
RESOLUTION = 512


def maps():
    rng = np.random.default_rng(713614)
    y, x = (np.indices((RESOLUTION, RESOLUTION), dtype=np.float32) + .5) / RESOLUTION

    def noise(cells):
        field = rng.uniform(-1, 1, (cells, cells)).astype(np.float32)
        u, v = x * cells, y * cells
        i, j = u.astype(int), v.astype(int)
        u, v = u - i, v - j
        u, v = u*u*(3-2*u), v*v*(3-2*v)
        right, below = (i + 1) % cells, (j + 1) % cells
        return ((1-v)*((1-u)*field[j, i] + u*field[j, right])
                + v*((1-u)*field[below, i] + u*field[below, right]))

    broad, face, fine = noise(12), noise(96), noise(192)
    course = (y * 24).astype(int)
    counts = np.where(course % 6 == 0, 16, 8)
    u = x * counts + .5 * (course % 2)
    v = y * 24
    edge = np.minimum(np.abs(u - np.rint(u)) / counts,
                      np.abs(v - np.rint(v)) / 24) * REPEAT_METRES
    # Approximately 10 mm mortar with a softly worn edge. The color is pigment
    # and fired-clay variation. Joint depth lives in the normal map only.
    coverage = np.clip((edge + .0012*face - .004) / .0036, 0, 1)
    unit = rng.uniform(-12, 12, (24, 16))[course, u.astype(int) % counts]
    fired = np.array([133, 79, 63]) + (
        unit + 4*broad + 6*face + 3*fine)[..., None]
    mortar = np.array([143, 131, 115]) + (4*broad + 7*fine)[..., None]
    color = mortar + (fired - mortar) * coverage[..., None]

    height = .0025*coverage + .0006*face*coverage + .0002*fine
    texel = REPEAT_METRES / RESOLUTION
    dx = (np.roll(height, 1, 1) - np.roll(height, -1, 1)) / (2*texel)
    # Image rows increase downward while tangent V increases upward.
    dy = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) / (2*texel)
    normal = np.stack((dx, dy, np.ones_like(dx)), axis=-1)
    normal /= np.linalg.norm(normal, axis=-1, keepdims=True)
    surface = np.zeros((*x.shape, 4), dtype=np.uint8)
    surface[..., 3] = np.rint(255 * np.clip(.12 + coverage*.09 + .035*face, 0, 1))
    return (np.rint(np.clip(color, 0, 255)).astype(np.uint8),
            np.rint((normal*.5+.5)*255).astype(np.uint8), surface)
