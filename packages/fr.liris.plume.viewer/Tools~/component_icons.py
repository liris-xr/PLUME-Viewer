"""Draws the viewer's component icons, in the manner of the Unity editor's, which are not available at runtime.

Each icon is drawn with vector shapes on a 16-unit grid, 8 times larger than its 32 px output (twice the size it is
shown at, for high DPI screens), then downsampled: anti-aliased, sharp. Requires Pillow.

Usage: python component_icons.py [output folder], by default the viewer's Resources/UI/Images/Dark/Components.
"""

import math
import pathlib
import sys

from PIL import Image, ImageDraw

OUTPUT_SIZE = 32
SUPERSAMPLING = 8
SIZE = OUTPUT_SIZE * SUPERSAMPLING
UNIT = SIZE / 16

GREY = (206, 206, 206, 255)
DIM = (150, 150, 150, 255)
DARK = (110, 110, 110, 255)
BLUE = (104, 160, 230, 255)
GREEN = (118, 204, 102, 255)
YELLOW = (242, 202, 82, 255)
ORANGE = (232, 146, 74, 255)
PURPLE = (172, 134, 232, 255)
CYAN = (92, 202, 212, 255)
STROKE = 1.2


def shade(color, factor):
    return tuple(round(c * factor) for c in color[:3]) + (255,)


class Pen:
    """Draws in grid units: 16 x 16, origin at the top left."""

    def __init__(self):
        self.image = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
        self.draw = ImageDraw.Draw(self.image)

    @staticmethod
    def _p(points):
        return [(x * UNIT, y * UNIT) for x, y in points]

    def line(self, points, color=GREY, width=STROKE, closed=False):
        points = list(points) + ([points[0]] if closed else [])
        w = round(width * UNIT)
        self.draw.line(self._p(points), fill=color, width=w, joint="curve")
        for x, y in points:  # Round caps and joins.
            self.dot(x, y, width / 2, color)

    def polygon(self, points, fill=None, outline=None, width=STROKE):
        if fill is not None:
            self.draw.polygon(self._p(points), fill=fill)
        if outline is not None:
            self.line(points, outline, width, closed=True)

    def dot(self, x, y, r, color=GREY):
        self.draw.ellipse([(x - r) * UNIT, (y - r) * UNIT, (x + r) * UNIT, (y + r) * UNIT], fill=color)

    def ellipse(self, cx, cy, rx, ry, outline=GREY, fill=None, width=STROKE):
        box = [(cx - rx) * UNIT, (cy - ry) * UNIT, (cx + rx) * UNIT, (cy + ry) * UNIT]
        self.draw.ellipse(box, fill=fill, outline=outline, width=round(width * UNIT) if outline else 0)

    def arc(self, cx, cy, rx, ry, start, end, color=GREY, width=STROKE):
        box = [(cx - rx) * UNIT, (cy - ry) * UNIT, (cx + rx) * UNIT, (cy + ry) * UNIT]
        self.draw.arc(box, start, end, fill=color, width=round(width * UNIT))

    def rect(self, x0, y0, x1, y1, outline=GREY, fill=None, radius=0.0, width=STROKE):
        box = [x0 * UNIT, y0 * UNIT, x1 * UNIT, y1 * UNIT]
        self.draw.rounded_rectangle(box, radius=radius * UNIT, fill=fill, outline=outline,
                                    width=round(width * UNIT) if outline else 0)

    def save(self, path):
        self.image.resize((OUTPUT_SIZE, OUTPUT_SIZE), Image.LANCZOS).save(path)


# Shapes shared by several icons.

def cube_points(cx, cy, s):
    """Corners of an isometric cube of half width s: top face and the three lower visible corners."""
    h = s * 0.55
    top = [(cx, cy - s), (cx + s, cy - s + h), (cx, cy - s + 2 * h), (cx - s, cy - s + h)]
    down = 1.15 * s
    return top, down


def wire_cube(p, cx, cy, s, color, width=STROKE):
    top, down = cube_points(cx, cy, s)
    bottom = [(x, y + down) for x, y in top]
    p.polygon(top, outline=color, width=width)
    for i in (1, 2, 3):
        p.line([top[i], bottom[i]], color, width)
    p.line([bottom[1], bottom[2], bottom[3]], color, width)


def shaded_cube(p, cx, cy, s, color):
    top, down = cube_points(cx, cy, s)
    bottom = [(x, y + down) for x, y in top]
    p.polygon([top[3], top[2], bottom[2], bottom[3]], fill=shade(color, 0.75))
    p.polygon([top[2], top[1], bottom[1], bottom[2]], fill=shade(color, 0.55))
    p.polygon(top, fill=color)


def triangle_mesh(p, color, vertex_color):
    a, b, c = (8, 1.8), (14.4, 13.8), (1.6, 13.8)
    ab, bc, ca = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2), ((b[0] + c[0]) / 2, b[1]), ((c[0] + a[0]) / 2, (c[1] + a[1]) / 2)
    p.polygon([a, b, c], outline=color)
    p.line([ab, bc, ca], color, closed=True)
    for x, y in (a, b, c, ab, bc, ca):
        p.dot(x, y, 1.0, vertex_color)


def capsule(p, cx, top, bottom, r, color, width=STROKE):
    p.arc(cx, top + r, r, r, 180, 360, color, width)
    p.arc(cx, bottom - r, r, r, 0, 180, color, width)
    p.line([(cx - r, top + r), (cx - r, bottom - r)], color, width)
    p.line([(cx + r, top + r), (cx + r, bottom - r)], color, width)


def picture(p, color=GREY, accent=BLUE):
    p.rect(1.6, 2.6, 14.4, 13.4, color, radius=1.2)
    p.polygon([(3.4, 11.6), (7, 7), (9.2, 9.6), (10.6, 8.2), (12.6, 11.6)], fill=accent)
    p.dot(10.8, 5.4, 1.2, accent)


def arrow(p, x0, y0, x1, y1, color=GREY, head=2.2, width=STROKE):
    p.line([(x0, y0), (x1, y1)], color, width)
    angle = math.atan2(y1 - y0, x1 - x0)
    for side in (-1, 1):
        a = angle + math.pi + side * 0.6
        p.line([(x1, y1), (x1 + head * math.cos(a), y1 + head * math.sin(a))], color, width)


# The icons.

def transform(p):
    for x1, y1 in ((8, 1.6), (8, 14.4), (1.6, 8), (14.4, 8)):
        arrow(p, 8, 8, x1, y1, head=2.4)


def rect_transform(p):
    p.rect(3, 3, 13, 13, GREY)
    for x, y in ((3, 3), (13, 3), (3, 13), (13, 13)):
        p.rect(x - 1.3, y - 1.3, x + 1.3, y + 1.3, None, fill=BLUE)
    p.dot(8, 8, 1.2, GREY)


def mesh_filter(p):
    triangle_mesh(p, GREY, BLUE)


def mesh_renderer(p):
    shaded_cube(p, 8, 8.2, 6.4, BLUE)


def skinned_mesh(p):
    shaded_cube(p, 7.2, 8.2, 5.6, BLUE)
    p.line([(9.6, 13.6), (14, 9.2)], ORANGE, 1.6)
    p.dot(9.6, 13.6, 1.7, ORANGE)
    p.dot(14, 9.2, 1.7, ORANGE)


def sprite_renderer(p):
    picture(p, GREY, BLUE)


def line_renderer(p):
    points = [(1.8, 12.6), (5.6, 5), (10, 10.6), (14.2, 3.4)]
    p.line(points, BLUE, 1.4)
    for x, y in points:
        p.dot(x, y, 1.4, GREY)


def trail_renderer(p):
    for i in range(8):
        t0, t1 = i / 8, (i + 1) / 8
        x = lambda t: 2 + 12 * t
        y = lambda t: 12 - 8 * math.sin(t * math.pi * 0.9)
        p.line([(x(t0), y(t0)), (x(t1), y(t1))], CYAN, 0.6 + 2.2 * t1)


def lod_group(p):
    for i, color in enumerate((BLUE, GREY, DIM)):
        y = 3 + i * 4
        p.rect(2 + i * 1.6, y, 14 - i * 1.6, y + 2.6, None, fill=color, radius=0.8)


def terrain(p):
    p.polygon([(1.2, 13.6), (6, 4.2), (9, 9.4), (10.8, 7), (14.8, 13.6)], fill=GREEN)
    p.polygon([(4.7, 6.8), (6, 4.2), (7.4, 6.9), (6.4, 6.3)], fill=GREY)


def box_collider(p):
    wire_cube(p, 8, 8.2, 6.4, GREEN)


def sphere_collider(p):
    p.ellipse(8, 8, 6.4, 6.4, GREEN)
    p.arc(8, 8, 6.4, 2.4, 0, 180, GREEN)
    p.arc(8, 8, 6.4, 2.4, 180, 360, shade(GREEN, 0.6), 0.8)


def capsule_collider(p):
    capsule(p, 8, 1.4, 14.6, 4.4, GREEN)
    p.arc(8, 8, 4.4, 1.6, 0, 180, GREEN)


def mesh_collider(p):
    triangle_mesh(p, GREEN, GREEN)


def terrain_collider(p):
    p.polygon([(1.2, 13.6), (6, 4.2), (9, 9.4), (10.8, 7), (14.8, 13.6)], outline=GREEN)


def character_controller(p):
    capsule(p, 6.6, 1.6, 14.4, 3.8, GREEN)
    arrow(p, 10.4, 9, 15, 9, GREY, head=1.8)


def rigidbody(p):
    p.ellipse(7, 6.6, 5, 5, None, fill=GREY)
    p.ellipse(5.4, 5, 1.6, 1.6, None, fill=(235, 235, 235, 255))
    arrow(p, 12.6, 6, 12.6, 14.4, ORANGE, head=2)


def camera(p):
    p.rect(1.4, 4.6, 10.6, 12.4, None, fill=GREY, radius=1.2)
    p.polygon([(10.6, 7.4), (14.8, 5), (14.8, 12), (10.6, 9.6)], fill=GREY)
    p.dot(4.4, 3.6, 1.6, GREY)
    p.dot(8.2, 3.6, 1.6, GREY)


def light(p):
    p.dot(8, 8, 3.4, YELLOW)
    for i in range(8):
        a = i * math.pi / 4
        p.line([(8 + 5 * math.cos(a), 8 + 5 * math.sin(a)), (8 + 6.8 * math.cos(a), 8 + 6.8 * math.sin(a))], YELLOW)


def reflection_probe(p):
    p.ellipse(8, 8, 6.4, 6.4, None, fill=DIM)
    p.arc(8, 8, 4.6, 4.6, 200, 290, (240, 240, 240, 255), 1.4)
    p.ellipse(8, 8, 6.4, 6.4, CYAN)


def lens_flare(p):
    p.dot(5, 5, 2.6, YELLOW)
    p.line([(1, 5), (9, 5)], YELLOW, 0.9)
    p.line([(5, 1), (5, 9)], YELLOW, 0.9)
    p.ellipse(10.6, 10.6, 1.6, 1.6, YELLOW, width=0.9)
    p.ellipse(13.6, 13.6, 1.1, 1.1, YELLOW, width=0.9)


def decal_projector(p):
    p.rect(1.4, 2, 5.4, 6, PURPLE, fill=PURPLE)
    p.line([(5.4, 2), (14.6, 9.2)], PURPLE, 1)
    p.line([(5.4, 6), (12.2, 14.4)], PURPLE, 1)
    p.polygon([(14.6, 9.2), (12.2, 14.4), (9.4, 12.8), (11.8, 7.6)], fill=shade(PURPLE, 0.7), outline=PURPLE)


def volume(p):
    wire_cube(p, 8, 8.2, 6.4, PURPLE)
    p.dot(8, 9.4, 1.8, PURPLE)


def fog(p):
    for i, y in enumerate((4.2, 8, 11.8)):
        points = [(1.6 + t * 12.8 / 12, y + 0.9 * math.sin(t / 12 * 2 * math.pi + i)) for t in range(13)]
        p.line(points, GREY)


def sky(p):
    p.dot(10.6, 5, 2.6, YELLOW)
    p.dot(5.4, 9.6, 3, GREY)
    p.dot(8.8, 8.8, 3.6, GREY)
    p.rect(2.4, 9.8, 13.6, 12.6, None, fill=GREY, radius=1.4)


def audio(p):
    p.polygon([(1.6, 6), (4.6, 6), (8.4, 2.6), (8.4, 13.4), (4.6, 10), (1.6, 10)], fill=GREY)
    p.arc(8.4, 8, 3, 3, -45, 45, GREY)
    p.arc(8.4, 8, 5.8, 5.8, -45, 45, GREY)


def animator(p):
    p.line([(3.6, 4), (12.4, 4), (8, 12.4)], DIM, 1, closed=True)
    for x, y in ((3.6, 4), (12.4, 4), (8, 12.4)):
        p.rect(x - 2.4, y - 1.6, x + 2.4, y + 1.6, None, fill=ORANGE, radius=0.8)


def particles(p):
    for x, y, r in ((4, 11.6, 2.2), (9.6, 9, 1.7), (6.4, 4.8, 1.3), (12.6, 4.2, 1.1), (12.6, 13, 1.4), (2.8, 4.8, 0.8)):
        p.dot(x, y, r, ORANGE)


def vfx(p):
    star = []
    for i in range(8):
        r = 6.4 if i % 2 == 0 else 2.2
        a = i * math.pi / 4 - math.pi / 2
        star.append((8 + r * math.cos(a), 8 + r * math.sin(a)))
    p.polygon(star, fill=PURPLE)


def canvas(p):
    p.rect(1.6, 2.4, 14.4, 13.6, GREY, radius=1)
    p.rect(1.6, 2.4, 14.4, 5, None, fill=GREY, radius=1)


def canvas_group(p):
    p.rect(1.6, 1.6, 10.4, 10.4, DIM, radius=1)
    p.rect(5.6, 5.6, 14.4, 14.4, GREY, fill=(80, 80, 80, 255), radius=1)


def canvas_scaler(p):
    p.rect(1.6, 1.6, 14.4, 14.4, DIM, radius=1)
    arrow(p, 4.4, 11.6, 11.6, 4.4, GREY, head=2.6)


def image(p):
    picture(p)


def raw_image(p):
    p.rect(1.6, 2.6, 14.4, 13.4, GREY, radius=1.2)
    for i in range(4):
        for j in range(3):
            if (i + j) % 2 == 0:
                p.rect(3.2 + i * 2.4, 4.2 + j * 2.4, 5.6 + i * 2.4, 6.6 + j * 2.4, None, fill=DIM)


def text(p):
    p.rect(2.4, 2, 13.6, 4.4, None, fill=GREY)
    p.rect(6.8, 2, 9.2, 14, None, fill=GREY)


def button(p):
    p.rect(1.4, 4, 14.6, 12, GREY, fill=(90, 90, 90, 255), radius=2.4)
    p.rect(4.6, 7.2, 11.4, 8.8, None, fill=GREY, radius=0.8)


def toggle(p):
    p.rect(2, 2, 14, 14, GREY, radius=2)
    p.line([(4.8, 8.4), (7.2, 10.8), (11.6, 5.4)], BLUE, 1.8)


def slider(p):
    p.line([(1.8, 8), (14.2, 8)], DIM, 1.4)
    p.line([(1.8, 8), (9.4, 8)], BLUE, 1.4)
    p.dot(9.4, 8, 2.6, GREY)


def scrollbar(p):
    p.rect(5.4, 1.4, 10.6, 14.6, DIM, radius=2.4)
    p.rect(6.6, 3.6, 9.4, 8.6, None, fill=GREY, radius=1.4)


def scroll_rect(p):
    p.rect(1.6, 1.6, 14.4, 14.4, GREY, radius=1)
    p.rect(11, 3.6, 12.6, 8.2, None, fill=GREY, radius=0.8)
    for y in (4.4, 7.4, 10.4):
        p.line([(3.8, y), (8.6, y)], DIM, 1)


def dropdown(p):
    p.rect(1.4, 4.2, 14.6, 11.8, GREY, radius=1.4)
    p.line([(3.8, 8), (8, 8)], DIM, 1)
    p.polygon([(10, 6.8), (13, 6.8), (11.5, 9.4)], fill=GREY)


def input_field(p):
    p.rect(1.4, 4.2, 14.6, 11.8, GREY, radius=1.4)
    p.line([(5, 6), (5, 10)], BLUE, 1.2)
    p.line([(7.4, 8), (12, 8)], DIM, 1)


def mask(p):
    p.rect(1.6, 1.6, 14.4, 14.4, None, fill=DIM, radius=1.4)
    p.dot(8, 8, 4.4, (60, 60, 60, 255))
    p.ellipse(8, 8, 4.4, 4.4, GREY)


def layout(p):
    for x, y in ((2, 2), (8.8, 2), (2, 8.8), (8.8, 8.8)):
        p.rect(x, y, x + 5.2, y + 5.2, None, fill=GREY, radius=0.8)


def layout_element(p):
    p.rect(1.6, 1.6, 14.4, 14.4, DIM, radius=0.8, width=0.8)
    p.rect(4.4, 4.4, 11.6, 11.6, None, fill=GREY, radius=0.8)


def shadow(p):
    p.rect(4.4, 4.4, 14.4, 14.4, None, fill=(70, 70, 70, 255), radius=1.2)
    p.rect(1.6, 1.6, 11.6, 11.6, None, fill=GREY, radius=1.2)


def xr_interactable(p):
    p.ellipse(8, 8, 6.2, 6.2, PURPLE)
    p.ellipse(8, 8, 3.2, 3.2, PURPLE)
    p.dot(8, 8, 1.1, PURPLE)


def xr_interactor(p):
    p.rect(1.2, 9.6, 6.4, 14.8, None, fill=GREY, radius=1.6)
    p.line([(5.2, 10.8), (13.2, 2.8)], PURPLE, 1.2)
    p.dot(13.2, 2.8, 1.8, PURPLE)


def component(p):
    teeth = []
    for i in range(16):
        a = i * math.pi / 8
        r = 6.6 if (i // 1) % 2 == 0 else 5
        teeth.append((8 + r * math.cos(a), 8 + r * math.sin(a)))
    p.polygon(teeth, fill=GREY)
    p.dot(8, 8, 2.4, (56, 56, 56, 255))


def gameobject(p):
    wire_cube(p, 8, 8.2, 6.4, GREY)


def scene(p):
    p.polygon([(1.2, 11), (8, 7.4), (14.8, 11), (8, 14.6)], fill=DIM)
    shaded_cube(p, 8, 5.8, 3.6, GREY)


ICONS = [
    transform, rect_transform, mesh_filter, mesh_renderer, skinned_mesh, sprite_renderer, line_renderer,
    trail_renderer, lod_group, terrain, box_collider, sphere_collider, capsule_collider, mesh_collider,
    terrain_collider, character_controller, rigidbody, camera, light, reflection_probe, lens_flare, decal_projector,
    volume, fog, sky, audio, animator, particles, vfx, canvas, canvas_group, canvas_scaler, image, raw_image, text,
    button, toggle, slider, scrollbar, scroll_rect, dropdown, input_field, mask, layout, layout_element, shadow,
    xr_interactable, xr_interactor, component, gameobject, scene,
]


def main():
    default = pathlib.Path(__file__).parent.parent / "Runtime/Resources/UI/Images/Dark/Components"
    output = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else default
    output.mkdir(parents=True, exist_ok=True)
    for draw in ICONS:
        pen = Pen()
        draw(pen)
        pen.save(output / f"{draw.__name__}.png")
    print(f"{len(ICONS)} icons written to {output}")


if __name__ == "__main__":
    main()
