"""Regenerate the checked-in Windows icons. Requires resvg-py==0.5.0."""

from pathlib import Path
from struct import pack

from resvg_py import svg_to_bytes

ROOT = Path(__file__).resolve().parent
SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)


def build_icon(name, small=None):
    master = (ROOT / f"{name}.svg").read_text(encoding="utf-8")
    small_art = (ROOT / f"{small}.svg").read_text(encoding="utf-8") if small else master
    header = pack("<HHH", 0, 1, len(SIZES))
    offset = len(header) + 16 * len(SIZES)
    entries, images = [], []
    for size in SIZES:
        image = svg_to_bytes(
            svg_string=small_art if size <= 24 else master,
            width=size,
            height=size,
            skip_system_fonts=True,
        )
        dimension = size % 256  # ICO stores 256 as zero.
        entries.append(pack("<BBBBHHII", dimension, dimension, 0, 0, 1, 32, len(image), offset))
        images.append(image)
        offset += len(image)
    (ROOT / f"{name}.ico").write_bytes(b"".join([header, *entries, *images]))


if __name__ == "__main__":
    build_icon("AvsSplice", small="AvsSplice-small")
    build_icon("AvsSpliceProject")
