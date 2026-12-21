"""Build the hero descriptors from the bundled icons and client portrait JSON."""
import argparse
import base64
import io
import json
import struct
from pathlib import Path
from PIL import Image

APP = Path(__file__).resolve().parents[1]
OUT = APP / 'assets/vision/lobby.bin'
N = 14
PALETTE = (0.84, 0.74, 0.65, 0.57)

def descriptors(image):
    icon = image.convert('RGB')
    for zoom in PALETTE:
        inset = (1-zoom)*icon.width/2
        reduced = icon.resize((N,N), Image.Resampling.BOX,
                              box=(inset,inset,icon.width-inset,icon.height-inset))
        for y in range(N):
            for x in range(N):
                if (2*x+1-N)**2 + (2*y+1-N)**2 <= 156:
                    yield bytes(reduced.getpixel((x,y)))


def generate(client_icons):
    OUT.parent.mkdir(parents=True, exist_ok=True)
    heroes = json.loads((APP / 'data/stats.json').read_bytes())['heroes']
    icons = json.loads(client_icons.read_bytes())['icons']
    count = 0
    with OUT.open('wb') as out:
        out.write(b'TLB2' + struct.pack('<H', len(heroes)))
        for key in sorted(heroes, key=int):
            h = heroes[key]
            out.write(struct.pack('<H', int(key)))
            for field in ('title', 'name'):
                b = h[field].encode('utf8')
                out.write(bytes((len(b),)) + b)
            has_client_icon = key in icons
            out.write(bytes((len(PALETTE) * (2 if has_client_icon else 1),)))
            with Image.open(APP / 'assets/heroes' / (key+'.webp')) as icon:
                out.write(b''.join(descriptors(icon)))
            if has_client_icon:
                with Image.open(io.BytesIO(base64.b64decode(icons[key], validate=True))) as icon:
                    out.write(b''.join(descriptors(icon)))
                count += 1
    print(len(heroes), 'heroes,', count, 'client portraits,', OUT.stat().st_size, 'bytes')

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--client-icons', required=True, type=Path,
                        help='JSON containing icons keyed by hero ID with base64 client portraits')
    generate(parser.parse_args().client_icons)
