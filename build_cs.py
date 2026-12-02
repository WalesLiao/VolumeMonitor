# -*- coding: utf-8 -*-
"""构建「书声琅琅」C# 版本。

用法：
    python build_cs.py            # 编译到 dist/书声琅琅.exe
    python build_cs.py --run      # 编译并立即启动

依赖：Windows 自带的 .NET Framework 4.x 编译器（csc.exe），无需安装 SDK。
"""

import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent
CS = ROOT / "cs"
BUILD = ROOT / "build"
DIST = ROOT / "dist"

CSC = Path(r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe")
APP_NAME = "书声琅琅.exe"
OUT_EXE = BUILD / "SoundWave.exe"

# 源码文件（顺序不影响编译）
SOURCES = [
    "AssemblyInfo.cs",
    "Program.cs",
    "Theme.cs",
    "Gfx.cs",
    "Core.cs",
    "AudioEngine.cs",
    "WaveView.cs",
    "MainForm.cs",
    "Dialogs.cs",
]


def log(msg):
    print(msg, flush=True)


def kill_running():
    """结束正在运行的实例，避免文件占用导致构建失败。"""
    try:
        subprocess.run(["taskkill", "/F", "/IM", APP_NAME],
                       capture_output=True, timeout=15)
        time.sleep(0.4)
    except Exception:
        pass


def build():
    if not CSC.exists():
        log("错误：找不到 csc.exe，请确认已安装 .NET Framework 4.x")
        return False

    BUILD.mkdir(parents=True, exist_ok=True)
    DIST.mkdir(parents=True, exist_ok=True)

    missing = [s for s in SOURCES if not (CS / s).exists()]
    if missing:
        log("错误：缺少源文件 " + ", ".join(missing))
        return False

    cmd = [
        str(CSC), "/nologo", "/target:winexe", "/optimize+",
        "/out:" + str(OUT_EXE),
        "/win32icon:" + str(ROOT / "assets" / "icon.ico"),
        "/win32manifest:" + str(CS / "app.manifest"),
        "/resource:" + str(CS / "COPYRIGHT.txt") + ",COPYRIGHT",
        "/reference:System.dll",
        "/reference:System.Drawing.dll",
        "/reference:System.Windows.Forms.dll",
        "/reference:System.Core.dll",
    ]
    cmd += [str(CS / s) for s in SOURCES]

    t0 = time.time()
    proc = subprocess.run(cmd, capture_output=True)
    elapsed = time.time() - t0

    out = (proc.stdout or b"").decode("mbcs", "replace")
    err = (proc.stderr or b"").decode("mbcs", "replace")
    text = (out + err).strip()

    (BUILD / "build.log").write_text(text, encoding="utf-8")

    if proc.returncode != 0 or not OUT_EXE.exists():
        log("编译失败（%.1fs）" % elapsed)
        for line in text.splitlines():
            if "error" in line.lower():
                log("  " + line)
        return False

    # 复制到 dist
    target = DIST / APP_NAME
    kill_running()
    try:
        if target.exists():
            target.unlink()
        shutil.copy2(OUT_EXE, target)
    except PermissionError:
        log("错误：无法写入 %s（程序可能仍在运行）" % target)
        return False

    # 图标随附（运行时从 exe 同目录加载）
    icon_src = ROOT / "assets" / "icon.ico"
    if icon_src.exists():
        shutil.copy2(icon_src, DIST / "icon.ico")

    size_kb = target.stat().st_size / 1024.0
    log("编译成功（%.1fs）" % elapsed)
    log("输出: %s  (%.1f KB)" % (target, size_kb))

    warn = [l for l in text.splitlines() if "warning" in l.lower()]
    if warn:
        log("警告 %d 条（详见 build/build.log）" % len(warn))

    return True


def main():
    ok = build()
    if ok and "--run" in sys.argv:
        log("启动程序…")
        subprocess.Popen([str(DIST / APP_NAME)])
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
