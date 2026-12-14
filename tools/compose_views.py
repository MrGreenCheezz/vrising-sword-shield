import sys, os
from PIL import Image, ImageDraw, ImageFont
folder, out = sys.argv[1], sys.argv[2]
rows = [(a.split('=')[0], a.split('=')[1]) for a in sys.argv[3:]]   # prefix=label
tags = ['front', 'side', 'back']
w = h = 640
pad, head = 10, 54
W = len(tags) * w + (len(tags) + 1) * pad
H = len(rows) * (h + head) + (len(rows) + 1) * pad
img = Image.new('RGB', (W, H), (28, 28, 32))
d = ImageDraw.Draw(img)
try:
    f = ImageFont.truetype('C:/Windows/Fonts/segoeui.ttf', 30)
except Exception:
    f = ImageFont.load_default()
y = pad
for prefix, label in rows:
    d.text((pad + 6, y + 8), label, fill=(235, 225, 210), font=f)
    y += head
    for i, t in enumerate(tags):
        tile = Image.new('RGB', (w, h), (52, 52, 58))
        v = Image.open(os.path.join(folder, f'{prefix}_{t}.png')).convert('RGBA')
        tile.paste(v, (0, 0), v)
        img.paste(tile, (pad + i * (w + pad), y))
    y += h + pad
img.save(out)
print('saved', out, img.size)
