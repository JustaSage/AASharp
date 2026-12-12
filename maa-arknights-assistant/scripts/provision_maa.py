"""Install the supported portable Windows GUI only on a machine missing MAA."""
import argparse
import hashlib
from http.client import HTTPException
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile

sys.dont_write_bytecode = True
import environment_check
from maa_capture_targets import running_windows
from maa_skill_update import publish_new_directory


# Release assets, not incremental updates or debug symbols. Never fetch a
# replacement checksum from the same server as the downloaded archive.
VERSION = "v6.23.3"
RELEASE = "https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/download"
ASSETS = {
    "x64": (295536298, "6ca71bc60b54b09a4a6b59246ce71c2ae07bf40cf67f4e8bf78599192ad2643a"),
    "arm64": (290900107, "e9a38e1acaa2ab987bd094f9a10eec242c50f60ea8c742e46701445f583d6310"),
}
REQUIRED = ("MAA.exe", "MAA.dll", "MaaCore.dll", "MAA.runtimeconfig.json", "resource/tasks/tasks.json")


def architecture():
    machine = os.environ.get("PROCESSOR_ARCHITEW6432") or platform.machine()
    return {"amd64": "x64", "x86_64": "x64", "arm64": "arm64", "aarch64": "arm64"}.get(machine.lower())


def unpack(source, stage, arch):
    # Verify a private copy. The original file can be on a shared drive or
    # changing during download. Nothing from it gets executed here.
    expected_size, expected_hash = ASSETS[arch]
    digest, size = hashlib.sha256(), 0
    with (stage / "release.zip").open("x+b") as archive:
        while block := source.read(1024 * 1024):
            size += len(block)
            if size > expected_size:
                return "size_mismatch"
            digest.update(block)
            archive.write(block)
        if size != expected_size:
            return "size_mismatch"
        if digest.hexdigest() != expected_hash:
            return "digest_mismatch"
        folder = stage / "app"
        with zipfile.ZipFile(archive) as package:
            if any(name not in package.namelist() for name in REQUIRED):
                return "incomplete_package"
            if shutil.disk_usage(stage).free < sum(f.file_size for f in package.infolist()) + 64 * 1024**2:
                return "insufficient_space"
            package.extractall(folder)
        if not all((folder / name).is_file() and (folder / name).stat().st_size for name in REQUIRED):
            return "incomplete_package"
    return "ready"


def preflight(destination):
    found = environment_check.inspect_environment()
    if not found["ok"]:
        return "check_registration"
    existing = found["maa"]
    if existing["status"] == "found":
        return "existing_maa"
    if existing["status"] != "not_found_in_searched_locations" or found["shared_app"] != "unset":
        return "check_existing_maa"
    if os.path.lexists(destination):
        return "destination_occupied"
    if running_windows():
        return "check_running_maa"
    return None


def provision(destination, arch, archive=None):
    def result(state):
        return {"ok": state == "installed", "state": state, "arch": arch, "version": VERSION}

    if sys.platform != "win32" or arch not in ASSETS:
        return result("unsupported")
    if not destination.is_absolute() or destination.resolve() != destination or destination.drive.startswith("\\\\"):
        return result("check_destination")
    issue = preflight(destination)
    if issue:
        return result(issue)
    destination.parent.mkdir(parents=True, exist_ok=True)
    if shutil.disk_usage(destination.parent).free < ASSETS[arch][0]:
        return result("insufficient_space")
    with tempfile.TemporaryDirectory(dir=destination.parent) as temp:
        stage = Path(temp)
        url = f"{RELEASE}/{VERSION}/MAA-{VERSION}-win-{arch}.zip"
        with (archive.open("rb") if archive else urllib.request.urlopen(url, timeout=60)) as source:
            state = unpack(source, stage, arch)
        if state != "ready":
            return result(state)
        # Installation can take minutes. Recheck before publishing. On Windows
        # rename fails if a file or directory appeared in the meantime.
        issue = preflight(destination)
        if issue:
            return result(issue)
        publish_new_directory(stage / "app", destination)
    return dict(result("installed"), path=str(destination / "MAA.exe"), sha256=ASSETS[arch][1])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--install", required=True, action="store_true", help="Install only if no MAA was found")
    parser.add_argument("--archive", type=Path, help="Use a previously downloaded official full ZIP")
    args = parser.parse_args()
    try:
        root = Path(os.environ.get("LOCALAPPDATA", "")) / "Programs" / "MAA"
        report = provision(root, architecture(), args.archive)
    except PermissionError:
        report = {"ok": False, "state": "permission_denied"}
    except (OSError, ValueError, KeyError, RuntimeError, HTTPException, zipfile.BadZipFile,
            subprocess.SubprocessError) as exc:
        report = {"ok": False, "state": "install_failed", "error": type(exc).__name__}
    print(json.dumps(report))
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    import sys
    if sys.platform != "win32":
        raise SystemExit("AA# requires Windows x64 or ARM64.")
    sys.exit(main())
