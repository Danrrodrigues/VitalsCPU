"""Build src/VitalsCPU/VitalsCPU.ico from docs/icon/source.png.

The source is a flat tile with square, opaque corners; Windows wants the corners
transparent or they show as white chips against a dark taskbar. So the one thing this
does beyond resizing is lay a rounded-rectangle alpha mask over it, at the radius the
tile was drawn with.

    python scripts/make-icon.py

Needs Pillow. Re-running it is harmless — the mask is idempotent.
"""

import sys
from PIL import Image, ImageDraw

SOURCE = sys.argv[1] if len(sys.argv) > 1 else "docs/icon/source.png"
TARGET = sys.argv[2] if len(sys.argv) > 2 else "src/VitalsCPU/VitalsCPU.ico"

# Every size Explorer, the taskbar, Alt+Tab and the tray ask for. Pillow writes the 256
# frame as PNG and the rest as BMP, which is what every other .ico on the system does.
SIZES = [16, 24, 32, 48, 64, 128, 256]

# Measured off the generated tile rather than guessed: the dark fill reaches the top edge
# 195 px into a 1254 px image, and for a rounded rectangle that distance is the radius.
RADIUS = 195 / 1254


def rounded(image, size):
    """The image at `size`, with everything outside the rounded tile made transparent."""
    # The mask is drawn at 4x and shrunk, which is the cheapest antialiasing there is and
    # the only thing standing between a 16 px icon and visibly stepped corners.
    big = size * 4
    mask = Image.new("L", (big, big), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        [0, 0, big - 1, big - 1], radius=round(RADIUS * big), fill=255)

    out = image.resize((size, size), Image.LANCZOS).convert("RGBA")
    out.putalpha(mask.resize((size, size), Image.LANCZOS))
    return out


def main():
    source = Image.open(SOURCE).convert("RGB")

    if source.width != source.height:
        sys.exit(f"{SOURCE} is {source.width}x{source.height}; an icon source must be square")

    icon = rounded(source, 256)
    icon.save(TARGET, format="ICO", sizes=[(s, s) for s in SIZES])
    print(f"{TARGET}: {', '.join(f'{s}x{s}' for s in SIZES)}")


if __name__ == "__main__":
    main()
