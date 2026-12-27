#!/usr/bin/env bash
# Regenerates windows/Branding/AppIcon.ico from the macOS 1024 px app icon.
#
# The macOS art keeps Apple's grid (a transparent margin around the rounded square). Windows icons fill the
# canvas, so the rounded square is cropped to its opaque bounding box and every size is rendered from that
# crop (never upscaled). Needs only macOS tools: sips and the system python3 (standard library only).
#
# Usage: windows/scripts/make-icon.sh [--sheet CONTACT_SHEET.png [OLD_ICO]]
#   --sheet  also writes a contact sheet of every frame; with OLD_ICO, the old icon is drawn above the new one.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SOURCE="$ROOT/GNative/Assets.xcassets/AppIcon.appiconset/icon_512x512@2x.png"
OUTPUT="$ROOT/windows/Branding/AppIcon.ico"
SIZES="16 20 24 30 32 36 40 48 60 64 72 80 96 256"
SHEET=""
OLD=""
if [[ "${1:-}" == "--sheet" ]]; then
  SHEET="${2:?--sheet needs an output path}"
  OLD="${3:-}"
fi

command -v sips >/dev/null || { echo "sips not found (macOS only)" >&2; exit 1; }
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

[[ -z "$SHEET" || -z "$OLD" ]] || cp "$OLD" "$WORK/old.ico"

python3 -I - "$SOURCE" "$WORK" "$OUTPUT" "$SIZES" "$SHEET" <<'PY'
import struct, subprocess, sys, zlib

source, work, output, sizes, sheet = sys.argv[1], sys.argv[2], sys.argv[3], [int(s) for s in sys.argv[4].split()], sys.argv[5]

def read_png(data):
    pos, idat = 8, b""
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        chunk = data[pos + 8:pos + 8 + length]
        pos += 12 + length
        if kind == b"IHDR":
            w, h, depth, ctype, _, _, interlace = struct.unpack(">IIBBBBB", chunk)
            if (depth, ctype, interlace) != (8, 6, 0):
                raise SystemExit("expected an 8-bit RGBA non-interlaced PNG")
        elif kind == b"IDAT":
            idat += chunk
    raw, stride, rows, prev, i = zlib.decompress(idat), w * 4, [], bytearray(w * 4), 0
    for _ in range(h):
        f, row = raw[i], bytearray(raw[i + 1:i + 1 + stride])
        i += 1 + stride
        for x in range(stride):
            a = row[x - 4] if x >= 4 else 0
            b = prev[x]
            c = prev[x - 4] if x >= 4 else 0
            if f == 1: row[x] = (row[x] + a) & 255
            elif f == 2: row[x] = (row[x] + b) & 255
            elif f == 3: row[x] = (row[x] + ((a + b) >> 1)) & 255
            elif f == 4:
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                row[x] = (row[x] + (a if pa <= pb and pa <= pc else (b if pb <= pc else c))) & 255
        rows.append(row)
        prev = row
    return w, h, rows

def write_png(path, w, h, rows):
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)
    raw = b"".join(b"\x00" + bytes(r) for r in rows)
    open(path, "wb").write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
                           + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))

w, h, rows = read_png(open(source, "rb").read())
ys = [y for y in range(h) if any(rows[y][x * 4 + 3] > 8 for x in range(w))]
xs = [x for x in range(w) if any(rows[y][x * 4 + 3] > 8 for y in range(h))]
left, top, side = min(xs), min(ys), min(max(xs) - min(xs), max(ys) - min(ys)) + 1
print(f"opaque square: {side}px at ({left},{top}) of {w}px")
subprocess.run(["sips", "-c", str(side), str(side), "--cropOffset", str(top), str(left), source, "--out", f"{work}/crop.png"],
               check=True, capture_output=True)

frames = []
for size in sizes:
    path = f"{work}/{size}.png"
    subprocess.run(["sips", "-z", str(size), str(size), f"{work}/crop.png", "--out", path], check=True, capture_output=True)
    frames.append((size, open(path, "rb").read()))

def build_ico(frames):
    head = struct.pack("<HHH", 0, 1, len(frames))
    offset, entries, body = 6 + 16 * len(frames), b"", b""
    for size, png in frames:
        entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(png), offset + len(body))
        body += png
    return head + entries + body

def read_ico(data):
    count = struct.unpack("<H", data[4:6])[0]
    out = []
    for i in range(count):
        width, _, _, _, _, _, length, offset = struct.unpack("<BBBBHHII", data[6 + 16 * i:22 + 16 * i])
        out.append((width or 256, data[offset:offset + length]))
    return out

open(output, "wb").write(build_ico(frames))
print(f"wrote {output}: " + ", ".join(str(s) for s, _ in frames))

if sheet:
    def strip(icon_frames, background):
        decoded = [(s, read_png(p)) for s, p in icon_frames]
        pad = 12
        width = pad + sum(s + pad for s, _ in decoded)
        height = max(s for s, _ in decoded) + 2 * pad
        canvas = [bytearray(bytes(background) * width) for _ in range(height)]
        x0 = pad
        for s, (fw, fh, frows) in decoded:
            y0 = height - pad - s  # bottom-aligned
            for y in range(fh):
                for x in range(fw):
                    r, g, b, a = frows[y][x * 4:x * 4 + 4]
                    px = canvas[y0 + y]
                    i = (x0 + x) * 4
                    for k, c in enumerate((r, g, b)):
                        px[i + k] = (c * a + px[i + k] * (255 - a)) // 255
            x0 += s + pad
        return width, height, canvas
    background = (58, 58, 62, 255)
    strips = []
    try:
        strips.append(strip(read_ico(open(f"{work}/old.ico", "rb").read()), background))
    except FileNotFoundError:
        pass
    strips.append(strip(frames, background))
    width = max(s[0] for s in strips)
    canvas = []
    for sw, sh, srows in strips:
        for r in srows:
            canvas.append(bytearray(bytes(r) + bytes(background) * (width - sw)))
    write_png(sheet, width, len(canvas), canvas)
    print(f"wrote {sheet}")
PY
