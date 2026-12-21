"""Images distinctes par seconde d'une fenêtre d'un processus (PrintWindow), échantillons blancs
et plus long figement.

Usage : python mesure-fluidite.py <pid> <secondes> [classe=Static] [capture.bmp]
Avec --attendre, patiente jusqu'à l'apparition de la fenêtre (mesure lancée avant Appliquer).
"""
import ctypes
import hashlib
import struct
import sys
import time
from ctypes import wintypes

u = ctypes.windll.user32
g = ctypes.windll.gdi32
u.SetProcessDPIAware()
EnumProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


class BIH(ctypes.Structure):
    _fields_ = [("biSize", wintypes.DWORD), ("biWidth", ctypes.c_long), ("biHeight", ctypes.c_long),
                ("biPlanes", wintypes.WORD), ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                ("a", wintypes.DWORD), ("b", ctypes.c_long), ("c", ctypes.c_long),
                ("d", wintypes.DWORD), ("e", wintypes.DWORD)]


def windows_of(pid, class_name):
    found = []

    def add(h, _):
        owner = wintypes.DWORD()
        u.GetWindowThreadProcessId(h, ctypes.byref(owner))
        name = ctypes.create_unicode_buffer(64)
        u.GetClassNameW(h, name, 64)
        if owner.value == pid and name.value == class_name and u.IsWindowVisible(h):
            found.append(h)
        return True

    def top(h, _):
        add(h, 0)
        u.EnumChildWindows(h, EnumProc(add), 0)
        return True

    u.EnumWindows(EnumProc(top), 0)
    return found


def main():
    args = [a for a in sys.argv[1:] if a != "--attendre"]
    pid, duration = int(args[0]), float(args[1])
    class_name = args[2] if len(args) > 2 else "Static"
    deadline = time.time() + (30 if "--attendre" in sys.argv else 0)
    while not (hosts := windows_of(pid, class_name)):
        if time.time() > deadline:
            sys.exit(f"aucune fenêtre {class_name} pour le processus {pid}")
        time.sleep(0.02)
    h = hosts[0]
    rect = wintypes.RECT()
    u.GetWindowRect(h, ctypes.byref(rect))
    w, height = rect.right - rect.left, rect.bottom - rect.top
    hdc = u.GetDC(h)
    mdc = g.CreateCompatibleDC(hdc)
    bitmap = g.CreateCompatibleBitmap(hdc, w, height)
    g.SelectObject(mdc, bitmap)
    header = BIH(biSize=40, biWidth=w, biHeight=-height, biPlanes=1, biBitCount=32)
    buf = ctypes.create_string_buffer(w * height * 4)

    start = second = last_change = time.time()
    last = None
    changes = samples = per_second = white = 0
    max_gap = 0.0
    series = []
    sampled, per_second_samples, previous, max_interval = [], 0, start, 0.0
    while time.time() - start < duration:
        u.PrintWindow(h, mdc, 2)
        g.GetDIBits(mdc, bitmap, 0, height, buf, ctypes.byref(header), 0)
        # Vue sans copie : copier l'image entière (4 Mo) à chaque tour ralentissait l'échantillonnage.
        view = memoryview(buf).cast("B")
        digest = hashlib.md5(view[::997].tobytes()).digest()
        pixels = view[::4096 * 3 + 1].tobytes()
        tick = time.time()
        max_interval, previous = max(max_interval, tick - previous), tick
        per_second_samples += 1
        white += sum(1 for p in pixels if p > 240) > 0.9 * len(pixels)
        samples += 1
        if digest != last:
            now = time.time()
            changes += 1
            per_second += 1
            max_gap = max(max_gap, now - last_change)
            last_change = now
        last = digest
        if time.time() - second >= 1:
            series.append(per_second)
            per_second = 0
            sampled.append(per_second_samples)
            per_second_samples = 0
            second = time.time()
    if len(args) > 3:
        with open(args[3], "wb") as out:
            out.write(b"BM" + struct.pack("<IHHI", 54 + w * height * 4, 0, 0, 54)
                      + struct.pack("<IiiHHIIiiII", 40, w, -height, 1, 32, 0, w * height * 4, 0, 0, 0, 0) + buf.raw)
    print({"fenetres": len(hosts), "taille": (w, height), "echantillons": samples, "images": changes,
           "images_par_seconde": series, "echantillons_par_seconde": sampled, "plus_long_intervalle_ms": round(max_interval * 1000), "min_par_seconde": min(series, default=0),
           "blancs": white, "plus_long_figement_s": round(max_gap, 3)})


if __name__ == "__main__":
    main()
