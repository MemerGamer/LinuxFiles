#!/usr/bin/env bash
# Seed for the rotation scenario ($1 = sandbox home): one picture of 40 x 20 pixels, red on the left and blue on the right, in Downloads.
set -euo pipefail
home="$1"
mkdir -p "$home/Downloads"
rm -f "$home/Downloads/archive.bin" "$home/Downloads/script.sh" # the default sample content
python3 -I - "$home/Downloads/Holiday Picture.png" <<'PY'
import struct, sys, zlib
def chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
row = b"\0" + b"\xff\0\0" * 20 + b"\0\0\xff" * 20
with open(sys.argv[1], "wb") as f:
    f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 40, 20, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(row * 20)) + chunk(b"IEND", b""))
PY
