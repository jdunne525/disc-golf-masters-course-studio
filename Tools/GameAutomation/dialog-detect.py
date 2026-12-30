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


def main(path):
    im = np.array(Image.open(path).convert("RGB"))
    h, w = im.shape[:2]
    region = im[int(Y0 * h):int(Y1 * h), int(X0 * w):int(X1 * w)]
    frac = float(np.all(region == DIALOG_COLOUR, axis=2).mean())
    # Bright-green (67, 255, 176) is the surround of the selected card:
    # reported for diagnosis only - the course-list wait is made on the
    # loader's log, not on this count.
    bright_green = int(((im[:, :, 1] > 120) & (im[:, :, 1] > im[:, :, 0] + 60)
                        & (im[:, :, 1] > im[:, :, 2] + 60)).sum())
    print(f"dialog panel-dark fraction={frac:.4f} threshold={THRESHOLD} size={w}x{h} bright-green={bright_green} -> {'DIALOG' if frac >= THRESHOLD else 'no dialog'}")
    return 0 if frac >= THRESHOLD else 1


if __name__ == "__main__":
    if len(sys.argv) != 2:
        print("usage: python dialog-detect.py <capture.png>", file=sys.stderr)
        sys.exit(2)
    sys.exit(main(sys.argv[1]))
