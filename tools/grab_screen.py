# -*- coding: utf-8 -*-
"""开发用：抓取真实屏幕内容（BitmapFromScreen），验证全屏窗口的实际显示。

用法: python tools/grab_screen.py <输出png> [等待秒数] [--exe]
"""

import ctypes
import os
import subprocess
import sys
import time
from ctypes import wintypes

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)


def grab_screen(path: str) -> tuple[int, int]:
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)

    user32.SetProcessDPIAware()
    w = user32.GetSystemMetrics(0)
    h = user32.GetSystemMetrics(1)

    hdc_screen = user32.GetDC(0)
    hdc_mem = gdi32.CreateCompatibleDC(hdc_screen)
    hbitmap = gdi32.CreateCompatibleBitmap(hdc_screen, w, h)
    gdi32.SelectObject(hdc_mem, hbitmap)
    gdi32.BitBlt(hdc_mem, 0, 0, w, h, hdc_screen, 0, 0, 0x00CC0020)   # SRCCOPY

    class BIH(ctypes.Structure):
        _fields_ = [("biSize", wintypes.DWORD), ("biWidth", wintypes.LONG),
                    ("biHeight", wintypes.LONG), ("biPlanes", wintypes.WORD),
                    ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                    ("biSizeImage", wintypes.DWORD),
                    ("biXPelsPerMeter", wintypes.LONG),
                    ("biYPelsPerMeter", wintypes.LONG),
                    ("biClrUsed", wintypes.DWORD), ("biClrImportant", wintypes.DWORD)]

    bi = BIH()
    bi.biSize = ctypes.sizeof(BIH)
    bi.biWidth, bi.biHeight = w, -h
    bi.biPlanes, bi.biBitCount = 1, 32
    buf = ctypes.create_string_buffer(w * h * 4)
    gdi32.GetDIBits(hdc_mem, hbitmap, 0, h, buf, ctypes.byref(bi), 0)
    gdi32.DeleteObject(hbitmap)
    gdi32.DeleteDC(hdc_mem)
    user32.ReleaseDC(0, hdc_screen)

    from PIL import Image
    img = Image.frombuffer("RGBA", (w, h), buf.raw, "raw", "BGRA", 0, 1)
    img.convert("RGB").save(path)
    return w, h


def main() -> int:
    out = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else
                          os.path.join(HERE, "screen.png"))
    wait = float(sys.argv[2]) if len(sys.argv) > 2 else 8.0
    use_exe = "--exe" in sys.argv

    proc = None
    if use_exe:
        exe = os.path.join(ROOT, "dist", "声浪挑战.exe")
        proc = subprocess.Popen([exe])
        print("started exe", proc.pid, flush=True)
    try:
        time.sleep(wait)
        w, h = grab_screen(out)
        print("screen %dx%d -> %s" % (w, h, out), flush=True)
        return 0
    finally:
        if use_exe:
            subprocess.run(["taskkill", "/F", "/IM", "声浪挑战.exe"],
                           capture_output=True)


if __name__ == "__main__":
    raise SystemExit(main())
