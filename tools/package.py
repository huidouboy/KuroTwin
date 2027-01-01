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
stdlib_zip = python / "python312.zip"
shutil.copyfile(src / "launcher.ico", build / "launcher.ico")
stdlib = io.BytesIO()
if lib.is_dir():
    with zipfile.ZipFile(stdlib, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for folder in ("", "encodings", "json", "urllib", "collections", "re",
                       "importlib", "zipfile", "zipfile/_path"):
            for file in sorted((lib / folder).glob("*.py")):
                if file.stem not in {"sitecustomize", "usercustomize"}:
                    z.write(file, file.relative_to(lib).as_posix())
    stdlib_data = stdlib.getvalue()
elif stdlib_zip.is_file():
    # 支持 python.org embeddable runtime；同样只保留配置引擎所需的标准库模块。
    folders = ("encodings", "json", "urllib", "collections", "re", "importlib", "zipfile")
    with zipfile.ZipFile(stdlib_zip, "r") as source, zipfile.ZipFile(stdlib, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as target:
        for info in source.infolist():
            name = info.filename
            if name.endswith("/"):
                continue
            if "/" not in name:
                if name.endswith(".pyc") and name[:-4] not in {"sitecustomize", "usercustomize"}:
                    target.writestr(info, source.read(name))
            elif name.split("/", 1)[0] in folders:
                target.writestr(info, source.read(name))
    stdlib_data = stdlib.getvalue()
else:
    raise SystemExit("Python runtime must contain Lib or python312.zip")
with zipfile.ZipFile(build / "payload.zip", "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for name in ("LICENSE.txt", "python.exe", "python312.dll", "vcruntime140.dll",
                 "vcruntime140_1.dll"):
        z.write(python / name, name)
    z.writestr("python312._pth", b"python312.zip\r\n")
    z.writestr("python312.zip", stdlib_data)
    for name in ("engine.py", "aki_bilibili.ico", "waves.json"):
        z.write(src / name, name)
