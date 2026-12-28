"""Build the two self-contained Linux downloads on Windows or Linux."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile


ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / "dist"
PROJECT = ROOT / "linux" / "sidsPS5.Linux.csproj"
DOTNET = shutil.which("dotnet") or str(Path(os.environ.get("LOCALAPPDATA", "")) / "Microsoft/dotnet/dotnet.exe")


def build(arch, work):
    rid = "linux-" + arch
    out = work / rid
    subprocess.run([
        DOTNET, "publish", str(PROJECT), "-c", "Release", "-r", rid,
        "--self-contained", "true", "-o", str(out), "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true",
        "-p:BuildBase=" + str(work / "build"),
    ], check=True)
    binary = out / "sidsPS5"
    with binary.open("rb") as file:
        header = file.read(20)
    if header[:5] != b"\x7fELF\x02" or int.from_bytes(header[18:20], "little") != {"x64": 62, "arm64": 183}[arch]:
        raise ValueError(f"Unexpected executable format for {rid}")

    assets = json.loads(next((work / "build").rglob("project.assets.json")).read_text(encoding="utf-8-sig"))
    package = "microsoft.netcore.app.runtime." + rid
    deps = assets["project"]["frameworks"]["net10.0"]["downloadDependencies"]
    version = next(p["version"].strip("[]").split(",")[0] for p in deps if p["name"].lower() == package)
    runtime = next(Path(d) / package / version for d in assets["packageFolders"] if (Path(d) / package / version).is_dir())
    target = DIST / ("sidsPS5-" + rid + ".tar.gz")
    with tarfile.open(out / target.name, "w:gz", compresslevel=5) as archive:
        def add(source, name, mode=0o644):
            entry = tarfile.TarInfo("sidsPS5/" + name)
            entry.size = source.stat().st_size
            entry.mode = mode
            with source.open("rb") as stream:
                archive.addfile(entry, stream)

        add(binary, "sidsPS5", 0o755)
        add(ROOT / "LICENSE", "LICENSE")
        add(ROOT / "README.md", "README.md")
        add(ROOT / "README.pt.md", "README.pt.md")
        add(runtime / "LICENSE.TXT", "DOTNET-LICENSE.txt")
        add(runtime / "THIRD-PARTY-NOTICES.TXT", "DOTNET-NOTICES.txt")
    DIST.mkdir(exist_ok=True)
    shutil.copyfile(out / target.name, target)
    print(target)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="sidsPS5-") as temp:
        for architecture in ("x64", "arm64"):
            build(architecture, Path(temp))
