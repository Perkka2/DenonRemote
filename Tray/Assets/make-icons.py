#!/usr/bin/env python3
"""Draws the tray's icons. Run it from this folder after changing a shape:

    python3 make-icons.py

    tray.png, tray-warn.png   the menu-bar / tray glyph: black with transparency,
                              recoloured by macOS and painted by the Windows tray
    AppIcon.icns              the Mac app's icon (Finder, the "allow this app" prompt)
    tray.ico                  the Windows program's icon

The glyph is a volume knob inside a scale arc; the warning version swaps the knob
for an exclamation mark. Everything is drawn from the formulas below, with no
image library, so there is nothing to install.
"""
import math, struct, zlib

def disc(x, y, r, cx=0, cy=0): return math.hypot(x - cx, y - cy) <= r

def seg(x, y, x0, y0, x1, y1, w):
    dx, dy = x1 - x0, y1 - y0
    t = max(0, min(1, ((x - x0) * dx + (y - y0) * dy) / (dx * dx + dy * dy)))
    return math.hypot(x - (x0 + t * dx), y - (y0 + t * dy)) <= w

# Shapes on a 44 x 44 field centred on (0, 0), y pointing down.
def arc(x, y):  return 15.2 <= math.hypot(x, y) <= 18.2 and not (y > 0 and abs(x) < y * 0.9)
def knob(x, y): return arc(x, y) or (disc(x, y, 11) and not seg(x, y, 2.5, -2.5, 8, -8, 2))
def warn(x, y): return arc(x, y) or seg(x, y, 0, -9, 0, 1, 2.4) or disc(x, y, 2.8, 0, 7.5)

def coverage(shape, size, field=44.0, samples=4):
    """How much of each pixel the shape covers, 0..1."""
    scale = field / size
    rows = []
    for py in range(size):
        row = []
        for px in range(size):
            hit = 0
            for sy in range(samples):
                for sx in range(samples):
                    if shape((px + (sx + .5) / samples) * scale - field / 2,
                             (py + (sy + .5) / samples) * scale - field / 2):
                        hit += 1
            row.append(hit / (samples * samples))
        rows.append(row)
    return rows

def png(size, pixel):
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    raw = b''.join(b'\0' + b''.join(bytes(pixel(x, y)) for x in range(size)) for y in range(size))
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', size, size, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b''))

def glyph(shape, size=44):
    c = coverage(shape, size)
    return png(size, lambda x, y: (0, 0, 0, round(255 * c[y][x])))

def tile(size):
    """The app icon: the knob in white on a dark rounded square."""
    def plate(x, y):                       # rounded square with a margin, on the same 44 field
        half, r = 18.0, 8.0
        qx, qy = abs(x) - (half - r), abs(y) - (half - r)
        return math.hypot(max(qx, 0), max(qy, 0)) + min(max(qx, qy), 0) - r <= 0
    back = coverage(plate, size, samples=3)
    # The glyph is drawn smaller than the plate it sits on.
    front = coverage(lambda x, y: knob(x / 0.62, y / 0.62), size, samples=3)
    top, bottom = (58, 64, 78), (22, 24, 31)
    def pixel(x, y):
        t = y / (size - 1)
        base = [top[i] * (1 - t) + bottom[i] * t for i in range(3)]
        f = front[y][x]
        return tuple(round(base[i] * (1 - f) + 255 * f) for i in range(3)) + (round(255 * back[y][x]),)
    return png(size, pixel)

open('tray.png', 'wb').write(glyph(knob))
open('tray-warn.png', 'wb').write(glyph(warn))

tiles = {size: tile(size) for size in (512, 256, 128, 48, 32, 16)}

# .icns: a header, then each picture under the four-letter name of its size.
parts = b''.join(kind + struct.pack('>I', len(tiles[size]) + 8) + tiles[size]
                 for kind, size in ((b'ic07', 128), (b'ic08', 256), (b'ic09', 512)))
open('AppIcon.icns', 'wb').write(b'icns' + struct.pack('>I', len(parts) + 8) + parts)

# .ico: a directory of the sizes, then the pictures. PNG data is allowed as it is.
sizes = (16, 32, 48, 256)
offset = 6 + 16 * len(sizes)
directory = b''
for size in sizes:
    directory += struct.pack('<BBBBHHII', size % 256, size % 256, 0, 0, 1, 32, len(tiles[size]), offset)
    offset += len(tiles[size])
open('tray.ico', 'wb').write(struct.pack('<HHH', 0, 1, len(sizes)) + directory + b''.join(tiles[s] for s in sizes))
print('wrote tray.png, tray-warn.png, AppIcon.icns, tray.ico')
