#!/usr/bin/env python3
"""
One-click Windows EXE packager for OpenAvatarShield OSC Companion.
Builds a standalone single-file GUI executable: Companion/dist/OpenAvatarShield_OSC.exe
"""

from __future__ import annotations

import shutil
import subprocess
import sys
from pathlib import Path

COMPANION_DIR = Path(__file__).resolve().parent
ENTRY_SCRIPT = COMPANION_DIR / "oas_osc_ui.py"
DIST_DIR = COMPANION_DIR / "dist"
BUILD_DIR = COMPANION_DIR / "build"
APP_NAME = "OpenAvatarShield_OSC"


def main() -> int:
    try:
        import customtkinter  # noqa: F401
    except ImportError:
        print("[Build] Installing customtkinter...", flush=True)
        subprocess.check_call([sys.executable, "-m", "pip", "install", "-q", "customtkinter>=5.2.0"])

    try:
        import PyInstaller  # noqa: F401
    except ImportError:
        print("[Build] Installing pyinstaller...", flush=True)
        subprocess.check_call([sys.executable, "-m", "pip", "install", "-q", "pyinstaller>=6.0.0"])

    cmd = [
        sys.executable,
        "-m",
        "PyInstaller",
        "--noconfirm",
        "--clean",
        "--onefile",
        "--windowed",
        "--name",
        APP_NAME,
        "--distpath",
        str(DIST_DIR),
        "--workpath",
        str(BUILD_DIR),
        "--specpath",
        str(BUILD_DIR),
        "--paths",
        str(COMPANION_DIR),
        "--hidden-import",
        "oas_osc_companion",
        "--collect-all",
        "customtkinter",
        str(ENTRY_SCRIPT),
    ]
    print("[Build] Running PyInstaller:", " ".join(cmd), flush=True)
    subprocess.check_call(cmd)

    ext = ".exe" if sys.platform == "win32" else ""
    out_bin = DIST_DIR / f"{APP_NAME}{ext}"
    if out_bin.is_file():
        mb = out_bin.stat().st_size / (1024.0 * 1024.0)
        print(f"[Build] Success! Output: {out_bin} ({mb:.2f} MB)", flush=True)
    if BUILD_DIR.is_dir():
        shutil.rmtree(BUILD_DIR, ignore_errors=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
