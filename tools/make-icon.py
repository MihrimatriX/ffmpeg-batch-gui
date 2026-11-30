"""Uygulama simgesini üretir: koyu zeminli yuvarlak kare, vurgu renginde "oynat" üçgeni ve altında
ilerleme çubuğu. Küçük boyutlarda (16-24) yalnızca üçgen kalır ki seçilebilsin.
Küçük kareler BMP, büyükler PNG olarak yazılır (her Windows aracı küçük PNG karelerini okumaz)."""
import io, struct, sys
from PIL import Image, ImageDraw

ACCENT = (76, 194, 255, 255)      # Theme.xaml AccentColor
ACCENT_DIM = (76, 194, 255, 110)
BACK_TOP = (38, 38, 44, 255)
BACK_BOTTOM = (20, 20, 22, 255)

def render(size):
    s = 8                                   # üst örnekleme: kenarlar yumuşasın
    n = size * s
    img = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    # zemin: dikey geçişli yuvarlak kare
    grad = Image.new("RGBA", (n, n))
    px = grad.load()
    for y in range(n):
        t = y / (n - 1)
        c = tuple(round(BACK_TOP[i] + (BACK_BOTTOM[i] - BACK_TOP[i]) * t) for i in range(4))
        for x in range(n):
            px[x, y] = c
    mask = Image.new("L", (n, n), 0)
    pad = n * 0.04
    ImageDraw.Draw(mask).rounded_rectangle([pad, pad, n - pad, n - pad], radius=n * 0.22, fill=255)
    img.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(img, "RGBA")
    if size >= 32:
        # altta ilerleme çubuğu: "dönüştürülüyor"
        top, bottom, left, right = n * 0.735, n * 0.80, n * 0.24, n * 0.76
        d.rounded_rectangle([left, top, right, bottom], radius=(bottom - top) / 2, fill=(70, 70, 78, 255))
        d.rounded_rectangle([left, top, left + (right - left) * 0.62, bottom], radius=(bottom - top) / 2, fill=ACCENT)
        tri = [(n * 0.39, n * 0.22), (n * 0.39, n * 0.62), (n * 0.70, n * 0.42)]
    else:
        tri = [(n * 0.33, n * 0.24), (n * 0.33, n * 0.76), (n * 0.78, n * 0.50)]
    d.polygon(tri, fill=ACCENT)
    return img.resize((size, size), Image.LANCZOS)

def bmp_entry(img):
    w, h = img.size
    rows = []
    px = img.load()
    for y in range(h - 1, -1, -1):          # DIB alttan üste
        rows.append(b"".join(struct.pack("BBBB", px[x, y][2], px[x, y][1], px[x, y][0], px[x, y][3]) for x in range(w)))
    xor = b"".join(rows)
    stride = ((w + 31) // 32) * 4
    and_mask = b"\x00" * (stride * h)       # 32 bit simgede saydamlık alfa kanalından gelir
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(xor) + len(and_mask), 0, 0, 0, 0)
    return header + xor + and_mask

def png_entry(img):
    b = io.BytesIO()
    img.save(b, "PNG", optimize=True)
    return b.getvalue()

def main(out):
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    entries = []
    for size in sizes:
        img = render(size)
        entries.append((size, bmp_entry(img) if size <= 64 else png_entry(img)))
    data = struct.pack("<HHH", 0, 1, len(entries))
    offset = 6 + 16 * len(entries)
    body = b""
    for size, blob in entries:
        data += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
        body += blob
    open(out, "wb").write(data + body)
    print(out, len(data + body), "bayt")

main(sys.argv[1] if len(sys.argv) > 1 else "src/FFmpegBatchGui.App/Assets/app.ico")
