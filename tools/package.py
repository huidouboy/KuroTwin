"""Bundle CPython and the channel manager for the Windows host."""
import io
import shutil
import sys
import zipfile
from pathlib import Path

if sys.version_info[:2] != (3, 12) or sys.maxsize <= 2**32:
    raise SystemExit("Use CPython 3.12 x64")
root = Path(__file__).resolve().parents[1]
src, build = root / "src", root / "build"
build.mkdir(exist_ok=True)
python = Path(sys.base_prefix)
lib = python / "Lib"
shutil.copyfile(src / "launcher.ico", build / "launcher.ico")
stdlib = io.BytesIO()
with zipfile.ZipFile(stdlib, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for folder in ("", "encodings", "json", "urllib", "collections", "re",
                   "importlib", "zipfile", "zipfile/_path"):
        for file in sorted((lib / folder).glob("*.py")):
            if file.stem not in {"sitecustomize", "usercustomize"}:
                z.write(file, file.relative_to(lib).as_posix())
with zipfile.ZipFile(build / "payload.zip", "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for name in ("LICENSE.txt", "python.exe", "python312.dll", "vcruntime140.dll",
                 "vcruntime140_1.dll"):
        z.write(python / name, name)
    z.writestr("python312._pth", b"python312.zip\r\n")
    z.writestr("python312.zip", stdlib.getvalue())
    for name in ("engine.py", "aki_bilibili.ico", "waves.json"):
        z.write(src / name, name)
