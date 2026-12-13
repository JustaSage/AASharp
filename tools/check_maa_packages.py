# SPDX-License-Identifier: CC0-1.0
"""Compare the pinned full Windows releases locally. No download or extraction."""
import argparse
import hashlib
import json
from pathlib import Path
import re
from zipfile import ZipFile


CLI = Path(__file__).resolve().parents[1] / "maa-arknights-assistant" / "cli"
OUTPUT = CLI / "MaaUpgrade.json"
CORE = ("MAA.exe", "MAA.dll", "MaaCore.dll", "MAA.runtimeconfig.json", "resource/tasks/tasks.json")
ROOT_FILES = {"MAA.exe", "MAA.dll", "MaaCore.dll", "MAA.Updater.exe", "MAA.deps.json",
              "MaaUtils.dll", "filelist.txt"}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(stream):
    h = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        h.update(block)
    return h.hexdigest()


def release(directory, label, arch, code):
    version = re.search(r'const string ' + label + r' = "(v[0-9.]+)";', code)[1]
    pin = re.search(r'\(' + label + ',"' + arch + r'"\) => \((\d+), "([0-9a-f]{64})"\)', code)
    path = directory / f"MAA-{version}-win-{arch}.zip"
    require(path.stat().st_size == int(pin[1]), f"Incorrect size for {path.name}")
    with path.open("rb") as stream:
        require(digest(stream) == pin[2], f"Incorrect SHA-256 for {path.name}")
        files = {}
        with ZipFile(stream) as archive:
            for entry in archive.infolist():
                if entry.is_dir():
                    continue
                require(entry.filename not in files, f"Duplicate member in {path.name}")
                with archive.open(entry) as member:
                    files[entry.filename] = digest(member)
        require(len({k.casefold() for k in files}) == len(files), "Windows file name collision")
    require(set(CORE) <= files.keys(), "Missing required MAA file")
    print(f"{path.name}: {len(files)} files")
    return version, pin[2], files


def build(directory):
    code = (CLI / "ProvisionMaa.cs").read_text(encoding="utf-8")
    result = {"architectures": {}}
    for arch in ("x64", "arm64"):
        old, previous_pin, before = release(directory, "PreviousMaa", arch, code)
        new, current_pin, after = release(directory, "SupportedMaa", arch, code)
        require(before.keys() <= after.keys(), "Review removed package files first")
        require(before["MAA.runtimeconfig.json"] == after["MAA.runtimeconfig.json"],
                "Review the new loader format before recognizing an upgrade")
        changed = {k: after[k] for k in sorted(after) if before.get(k) != after[k]}
        binaries = {k: v for k, v in changed.items() if not k.startswith("resource/")}
        resources = {k: v for k, v in changed.items() if k.startswith("resource/")}
        require(binaries.keys() == ROOT_FILES and "resource/tasks/tasks.json" in resources,
                "Review changes to the component set first")
        require(result.setdefault("resources", resources) == resources, "Resource digests differ across architectures")
        result.update(previous=old, current=new)
        result["architectures"][arch] = dict(previous_archive=previous_pin, current_archive=current_pin,
            previous_core={k: before[k] for k in CORE},
            previous_program={k: before[k] for k in binaries}, program=binaries)
    return json.dumps(result, ensure_ascii=False, indent=2) + "\n"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="directory holding both versions of both full Windows ZIPs")
    parser.add_argument("--write", action="store_true", help="replace the generated digest table after verification")
    args = parser.parse_args()
    document = build(args.directory)
    if args.write:
        OUTPUT.write_bytes(document.encode("utf-8"))
    require(OUTPUT.read_text(encoding="utf-8") == document, "MaaUpgrade.json is out of date")
    print("Verified both releases, all program changes and the shared resource digests.")
