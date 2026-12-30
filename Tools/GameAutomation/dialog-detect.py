#!/usr/bin/env python3
"""Offline pixel parser: is the game-modification dialog on screen?

Usage: python dialog-detect.py <capture.png>
Prints the panel-dark fraction and exits 0 if the dialog is present,
1 if it is not. No model reads the picture; this is pure pixel maths.

Measured on this machine (1920x1080 window): the dialog is a centred
dark panel, colour (22, 24, 38), spanning x 461-1458, y 370-710
(0.240-0.758 of width, 0.343-0.659 of height). Inside that rectangle
the dialog fills 96% with that colour; menu pages fill at most 19%
(their dark UI shares the colour but not the full rectangle), and a
dismissed dialog fills 0%. The threshold is 0.5, comfortably between
the two states. The rectangle is expressed as fractions of the
capture size, so a downscaled capture still works.
"""

import sys
import numpy as np
from PIL import Image

DIALOG_COLOUR = np.array([22, 24, 38])
X0, X1 = 0.240, 0.758
Y0, Y1 = 0.343, 0.659
THRESHOLD = 0.5


def green_surround(im):
    """The bright-green surround of the selected card on the course list.
    Measured on 1920x1080: while the list is loading the count is ~160
    (dark page); when loading finishes it jumps to ~11921, with bands
    at rows 180-220 and 560 and columns 80-840, and then stays stable.
    Returns True only when both bands are present."""
    mask = (im[:, :, 1] > 120) & (im[:, :, 1] > im[:, :, 0] + 60) & (im[:, :, 1] > im[:, :, 2] + 60)
    h, w = im.shape[:2]
    top = int(mask[int(0.16 * h):int(0.23 * h), int(0.04 * w):int(0.45 * w)].sum())
    lower = int(mask[int(0.50 * h):int(0.55 * h), int(0.04 * w):int(0.45 * w)].sum())
    # The main menu's green top band is only ~2k; the course list's is ~21k.
    return top > 10000 and lower > 100, top, lower


def main(path):
    im = np.array(Image.open(path).convert("RGB"))
    h, w = im.shape[:2]
    region = im[int(Y0 * h):int(Y1 * h), int(X0 * w):int(X1 * w)]
    frac = float(np.all(region == DIALOG_COLOUR, axis=2).mean())
    present, top, lower = green_surround(im)
    print(f"dialog panel-dark fraction={frac:.4f} threshold={THRESHOLD} size={w}x{h} bright-green top={top} lower={lower} green-surround={'yes' if present else 'no'} -> {'DIALOG' if frac >= THRESHOLD else 'no dialog'}")
    return 0 if frac >= THRESHOLD else 1


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        print("usage: python dialog-detect.py <capture.png> [--green]", file=sys.stderr)
        sys.exit(2)
    if len(sys.argv) == 3 and sys.argv[2] == "--green":
        im = np.array(Image.open(sys.argv[1]).convert("RGB"))
        present, top, lower = green_surround(im)
        print(f"green-surround={'yes' if present else 'no'} top={top} lower={lower}")
        sys.exit(0 if present else 1)
    sys.exit(main(sys.argv[1]))
