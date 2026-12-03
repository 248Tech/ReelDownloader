#!/usr/bin/env python3
"""Generate PNG icons for the ReelDownloader Chrome extension.
Run once from the extension/ directory: python make_icons.py
"""
import struct, zlib, os

def png(w, h, r, g, b):
    raw = b''.join(bytes([0]) + bytes([r, g, b] * w) for _ in range(h))
    idat = zlib.compress(raw, 9)
    def chunk(tag, data):
        return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data) & 0xFFFFFFFF)
    return (b'\x89PNG\r\n\x1a\n'
            + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0))
            + chunk(b'IDAT', idat)
            + chunk(b'IEND', b''))

os.makedirs('icons', exist_ok=True)
for size in (16, 48, 128):
    path = f'icons/icon{size}.png'
    with open(path, 'wb') as f:
        f.write(png(size, size, 99, 102, 241))   # indigo #6366f1
    print(f'  created {path}')

print('Done.')
