"""Send Twinput dongle protocol lines from the command line (test helper; needs pyserial).

Examples:
  python dongle_cmd.py COM5 S
  python dongle_cmd.py COM5 "M 200 0 0 0" "M 0 150 0 0"
  python dongle_cmd.py COM5 --type "hello"
  python dongle_cmd.py COM5 --square 300
"""
import argparse
import sys
import time

import serial

# US layout: char -> (HID usage, shift)
_KEYS = {}
for i, ch in enumerate("abcdefghijklmnopqrstuvwxyz"):
    _KEYS[ch] = (0x04 + i, False)
    _KEYS[ch.upper()] = (0x04 + i, True)
for i, ch in enumerate("1234567890"):
    _KEYS[ch] = (0x1E + i, False)
for i, ch in enumerate("!@#$%^&*()"):
    _KEYS[ch] = (0x1E + i, True)
_KEYS.update({" ": (0x2C, False), "\n": (0x28, False), "-": (0x2D, False), "_": (0x2D, True),
              "=": (0x2E, False), "+": (0x2E, True), ".": (0x37, False), ",": (0x36, False),
              "/": (0x38, False), "?": (0x38, True), ":": (0x33, True), ";": (0x33, False)})


def read_lines(port, wait):
    end = time.time() + wait
    while time.time() < end:
        line = port.readline().decode("ascii", "replace").strip()
        if line:
            print("<", line)


def send(port, line):
    print(">", line)
    port.write((line + "\n").encode("ascii"))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("port")
    ap.add_argument("lines", nargs="*")
    ap.add_argument("--type", help="type ASCII text (US layout)")
    ap.add_argument("--square", type=int, help="move the cursor in a square of this size")
    ap.add_argument("--wait", type=float, default=0.5, help="seconds to print replies")
    a = ap.parse_args()

    # DTR/RTS must stay deasserted: toggling them resets the ESP32-S3 (USB Serial/JTAG).
    port = serial.Serial(None, 115200, timeout=0.1)
    port.port = a.port
    port.dtr = False
    port.rts = False
    port.open()
    with port:
        for line in a.lines:
            send(port, line)
        if a.square:
            step = 20
            for dx, dy in ((1, 0), (0, 1), (-1, 0), (0, -1)):
                for _ in range(a.square // step):
                    port.write(f"M {dx * step} {dy * step} 0 0\n".encode())
                    time.sleep(0.008)
        if a.type:
            for ch in a.type:
                if ch not in _KEYS:
                    print("skip", repr(ch), file=sys.stderr)
                    continue
                code, shift = _KEYS[ch]
                port.write(f"K {'2' if shift else '0'} {code:X}\nK 0\n".encode())
                time.sleep(0.03)
        read_lines(port, a.wait)


if __name__ == "__main__":
    main()
