"""Build a compact local descriptor bank using only the preview's bundled heroes."""
import json, struct
from pathlib import Path
from PIL import Image

APP = Path(__file__).resolve().parents[1]
OUT = APP / 'assets/vision/lobby.bin'
N = 14
PALETTE = (0.84, 0.74, 0.65, 0.57)

def generate():
    OUT.parent.mkdir(parents=True, exist_ok=True)
    heroes = json.loads((APP / 'data/stats.json').read_bytes())['heroes']
    with OUT.open('wb') as out:
        out.write(b'TLB1' + struct.pack('<H', len(heroes)))
        for key in sorted(heroes, key=int):
            h = heroes[key]
            out.write(struct.pack('<H', int(key)))
            for field in ('title', 'name'):
                b = h[field].encode('utf8')
                out.write(bytes((len(b),)) + b)
            icon = Image.open(APP / 'assets/heroes' / (key+'.webp')).convert('RGB')
            for zoom in PALETTE:
                inset = (1-zoom)*icon.width/2
                reduced = icon.resize((N,N), Image.Resampling.BOX,
                                      box=(inset,inset,icon.width-inset,icon.height-inset))
                for y in range(N):
                    for x in range(N):
                        if (2*x+1-N)**2 + (2*y+1-N)**2 <= 156:
                            out.write(bytes(reduced.getpixel((x,y))))
    print(len(heroes), 'heroes,', OUT.stat().st_size, 'bytes')

if __name__ == '__main__':
    generate()
