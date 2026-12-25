#!/usr/bin/env python3
"""Makes the two files the hardware check carries inside KnA.Core (run again only to change them):

  KnACheck.ttf  a font whose every character is a full block: burned text is a solid bar only when the video's own
                attached font was used, never with a font of the system.
  check.sup     Blu-ray picture subtitles (PGS) with two English lines, as pictures: the device may have no font to draw
                them with. Written like KnA.Core.Ocr.PgsWriter does.

Needs fonttools, Pillow and DejaVu Sans Bold (whose licence allows pictures made with it):
  python3 build/make-check-assets.py src/KnA.Core/Queue/Check
"""
import struct
import sys
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen
from PIL import Image, ImageDraw, ImageFont

LINES = [(1.0, 3.0, "The train leaves at noon"), (5.0, 7.0, "We arrive in the evening")]
WIDTH, HEIGHT, X, Y = 900, 80, 500, 900


def font(path):
    pen = TTGlyphPen(None)
    pen.moveTo((0, 0)); pen.lineTo((0, 800)); pen.lineTo((600, 800)); pen.lineTo((600, 0)); pen.closePath()
    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder([".notdef", "block"])
    fb.setupCharacterMap({c: "block" for c in range(0x20, 0x7F)})
    fb.setupGlyf({".notdef": TTGlyphPen(None).glyph(), "block": pen.glyph()})
    fb.setupHorizontalMetrics({".notdef": (600, 0), "block": (600, 0)})
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({"familyName": "KnA Check", "styleName": "Regular", "uniqueFontIdentifier": "KnA Check 1",
                       "fullName": "KnA Check", "psName": "KnACheck", "version": "Version 1.0"})
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupPost()
    fb.font["head"].created = fb.font["head"].modified = 0
    fb.font.recalcTimestamp = False
    fb.save(path)


def picture(text):
    im = Image.new("L", (WIDTH, HEIGHT), 0)
    f = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", 46)
    ImageDraw.Draw(im).text((20, 12), text, font=f, fill=255, stroke_width=3, stroke_fill=16)
    # Palette: 1 white, 3 grey (soft edges), 2 black outline, 0 transparent.
    return [1 if v > 200 else 3 if v > 90 else 2 if v > 8 else 0 for v in im.tobytes()]


def rle(px):
    out = bytearray()
    for y in range(HEIGHT):
        row, x = px[y * WIDTH:(y + 1) * WIDTH], 0
        while x < WIDTH:
            c, n = row[x], 1
            while x + n < WIDTH and row[x + n] == c:
                n += 1
            if c and n < 3:
                out += bytes([c] * n)
            else:
                flag = 0x80 if c else 0
                out += bytes([0, flag | n]) if n < 64 else bytes([0, flag | 0x40 | n >> 8, n & 255])
                if c:
                    out.append(c)
            x += n
        out += b"\0\0"
    return bytes(out)


def sup(path):
    out = bytearray()

    def segment(seconds, kind, payload=b""):
        out.extend(b"PG" + struct.pack(">IIBH", int(seconds * 90000), 0, kind, len(payload)) + payload)

    for start, end, text in LINES:
        screen, place = struct.pack(">HHB", 1920, 1080, 0x10), struct.pack(">HH", X, Y)
        segment(start, 0x16, screen + struct.pack(">HBBBB", 1, 0x80, 0, 0, 1) + struct.pack(">HBB", 0, 0, 0) + place)
        segment(start, 0x17, b"\1\0" + place + struct.pack(">HH", WIDTH, HEIGHT))
        segment(start, 0x14, bytes([0, 0, 1, 235, 128, 128, 255, 2, 16, 128, 128, 255, 3, 126, 128, 128, 255]))
        data = rle(picture(text))
        segment(start, 0x15, b"\0\0\0\xc0" + (len(data) + 4).to_bytes(3, "big") + struct.pack(">HH", WIDTH, HEIGHT) + data)
        segment(start, 0x80)
        segment(end, 0x16, screen + struct.pack(">HBBBB", 2, 0, 0, 0, 0))
        segment(end, 0x80)
    Path(path).write_bytes(out)


folder = Path(sys.argv[1])
folder.mkdir(parents=True, exist_ok=True)
font(folder / "KnACheck.ttf")
sup(folder / "check.sup")
