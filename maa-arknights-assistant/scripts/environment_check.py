"""Find local MAA, MuMu and ADB. Optional Android queries never launch the game."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

from accounts import PACKAGES

# EN and JP also have documented package IDs, independently of account switching.
GAME = {**PACKAGES, "YoStarEN": "com.YoStarEN.Arknights", "YoStarJP": "com.YoStarJP.Arknights"}
MUMU_EXE = ("MuMuNxMain.exe", "MuMuNxLauncher.exe", "MuMuPlayer.exe", "NemuPlayer.exe")
MAC_MUMU = ("MuMuPlayer.app", "MuMuPlayer Pro.app", "MuMu模拟器.app", "MuMu模拟器 Pro.app")


def portable_maas(roots, *, include_incomplete=False):
    # A portable copy may have no registry entry and no running process.
    # Check only these named folders directly on local fixed drives.
    for root in roots:
        for name in ("MAA", "MaaAssistantArknights"):
            folder = root / name
            if (folder / "MAA.exe").is_file() and (include_incomplete or (folder / "MAA.dll").is_file()):
                yield folder / "MAA.exe"


def windows_hints(env):
    """Read relevant running app paths and Windows uninstall entries, including portable GUIs."""
    import winreg
    import ctypes
    kernel = ctypes.windll.kernel32
    mask = kernel.GetLogicalDrives()
    roots = [Path(chr(65 + i) + ":/") for i in range(26) if mask & (1 << i)]
    fixed = (root for root in roots if kernel.GetDriveTypeW(ctypes.c_wchar_p(str(root))) == 3)
    found = [("portable_maa", path) for path in portable_maas(fixed, include_incomplete=True)]
    if env.get("SystemRoot"):
        ps = Path(env["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        cmd = "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); " + (
            "$s=(Get-Process -Id $PID).SessionId; (Get-Process -Name MAA,MuMuNxMain,MuMuNxLauncher,MuMuPlayer,NemuPlayer "
            "-ErrorAction SilentlyContinue | Where-Object {$_.SessionId -eq $s}).Path")
        try:
            p = subprocess.run([str(ps), "-NoProfile", "-NonInteractive", "-Command", cmd],
                               stdin=subprocess.DEVNULL, capture_output=True, timeout=6)
            for line in p.stdout.decode("utf-8", "replace").splitlines():
                path = Path(line.strip())
                if path.is_absolute() and path.is_file():
                    if path.name.lower() == "maa.exe":
                        found.append(("maa", path))
                    elif path.name.lower() in {n.lower() for n in MUMU_EXE}:
                        found.append(("mumu", path))
        except (OSError, subprocess.TimeoutExpired):
            pass
    key = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
    for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
        for view in (winreg.KEY_WOW64_32KEY, winreg.KEY_WOW64_64KEY):
            try:
                with winreg.OpenKey(hive, key, 0, winreg.KEY_READ | view) as root:
                    for i in range(winreg.QueryInfoKey(root)[0]):
                        try:
                            with winreg.OpenKey(root, winreg.EnumKey(root, i)) as entry:
                                name = winreg.QueryValueEx(entry, "DisplayName")[0].casefold()
                                tool = ("mumu" if "mumu" in name else
                                        "maa" if "maaassistantarknights" in name or name == "maa" else None)
                                if tool:
                                    path = Path(winreg.QueryValueEx(entry, "InstallLocation")[0].strip('"'))
                                    if path.is_absolute():
                                        found.append((tool, path))
                        except (OSError, AttributeError, TypeError):
                            continue
            except OSError:
                continue
    return found


def inventory(maa=None, mumu=None, adb=None, *, platform=None, env=None, home=None, hints=None, which=None,
              registered_maa=None):
    platform = sys.platform if platform is None else platform
    env = os.environ if env is None else env
    home = Path.home() if home is None else Path(home)
    which = shutil.which if which is None else which
    result = {"platform": platform}
    candidates = {k: [] for k in ("maa", "mumu", "adb")}
    sources = {k: [] for k in candidates}
    explicit = {"maa": registered_maa or maa, "mumu": mumu, "adb": adb}

    def add(kind, source, paths):
        if explicit[kind] and source not in ("explicit", "MAA_SKILL_APP_PATH"):
            return
        if source not in sources[kind]:
            sources[kind].append(source)
        candidates[kind].extend(Path(p).expanduser() for p in paths if p)

    win = platform == "win32"
    mac = platform == "darwin"
    appnames = {"maa": ("MAA.exe",) if win else ("MAA.app", "MAA-Bridge.app"),
                "mumu": MUMU_EXE if win else MAC_MUMU}
    for k in candidates:
        if explicit[k]:
            add(k, "MAA_SKILL_APP_PATH" if k == "maa" and registered_maa else "explicit", [explicit[k]])
    add("maa", "MAA_GUI_EXE", [env.get("MAA_GUI_EXE")])
    add("mumu", "MAA_EMULATOR", [env.get("MAA_EMULATOR")])
    if win:
        hints = (windows_hints(env) if sys.platform == "win32" else []) if hints is None else hints
        for k in appnames:
            add(k, "running apps and uninstall registry", [p for t, p in hints if t == k])
        add("maa", "portable folders on fixed drives", [p for t, p in hints if t == "portable_maa"])
        for root in (env.get("ProgramFiles"), env.get("ProgramFiles(x86)"), env.get("LOCALAPPDATA")):
            if root:
                root = Path(root)
                add("maa", "standard locations", [root / "MAA", root / "MaaAssistantArknights", root / "Programs/MAA"])
                add("mumu", "standard locations", [root / "Netease/MuMu", root / "Netease/MuMuPlayer-12.0",
                                                   root / "Netease/MuMuPlayerGlobal-12.0", root / "Nemu"])
        for k in appnames:
            add(k, "PATH", [which(n) for n in appnames[k]])
    if mac:
        for k in appnames:
            add(k, "Applications", [p / name for p in (Path("/Applications"), home / "Applications") for name in appnames[k]])
    for k in appnames:
        paths = []
        for p in candidates[k]:
            if k == "maa" and registered_maa:
                # The user registration has already validated even renamed app bundles.
                paths.append(p)
            elif win:
                parents = ("",) if k == "maa" else ("", "nx_main", "shell", "EmulatorShell")
                options = ([p] if p.name.lower() in {v.lower() for v in appnames[k]} else
                           [p / parent / n for parent in parents
                            for n in appnames[k]])
                paths.extend(x for x in options if x.is_file())
            elif mac and p.name.casefold() in {n.casefold() for n in appnames[k]} and (p / "Contents/Info.plist").is_file():
                paths.append(p)
        result[k] = _finding(paths, sources[k])
        if win and k == "maa" and not registered_maa:
            # Registration and launch both require the sibling DLL. Keep the
            # partial location visible for repair even if no usable copy exists.
            found = result[k]
            missing = [p for p in found["paths"] if not Path(p).with_name("MAA.dll").is_file()]
            if missing:
                found["incomplete_paths"] = missing
                complete = [p for p in found["paths"] if p not in missing]
                if complete:
                    found["paths"] = complete
                else:
                    found["status"] = "incomplete"

    name = "adb.exe" if win else "adb"
    add("adb", "PATH", [which(name)])
    for var in ("ANDROID_HOME", "ANDROID_SDK_ROOT"):
        add("adb", var, [Path(env[var]) / "platform-tools" / name] if env.get(var) else [])
    if win and env.get("LOCALAPPDATA"):
        add("adb", "Android SDK", [Path(env["LOCALAPPDATA"]) / "Android/Sdk/platform-tools" / name])
    elif mac:
        add("adb", "Android SDK", [home / "Library/Android/sdk/platform-tools/adb"])
    for k in appnames:
        if result[k]["status"] != "found":
            continue
        for value in result[k]["paths"]:
            p = Path(value)
            choices = ([p.parent / "adb.exe", p.parent / "platform-tools/adb.exe"]
                       if win else [p / "Contents/MacOS/adb", p / "Contents/Resources/adb",
                                    p / "Contents/Helpers/adb", p / "Contents/Resources/platform-tools/adb"])
            add("adb", k + " installation", choices)
    adb_names = {"adb.exe", "hd-adb.exe", "nox_adb.exe", "adb_server.exe"} if win else {"adb", "adb_server"}
    result["adb"] = _finding([p for p in candidates["adb"] if p.name.lower() in adb_names
                              and p.is_file() and (win or os.access(p, os.X_OK))], sources["adb"])
    return result


def _finding(paths, searched):
    values = list(dict.fromkeys(str(p.resolve()) for p in paths))
    return {"status": "found" if values else "not_found_in_searched_locations", "paths": values, "searched": searched}


def adb_call(adb, *args):
    # Query the local server. adb may start that server if it is not running.
    cmd = [adb, "-H", "127.0.0.1", "-P", "5037", *args]
    p = subprocess.run(cmd, capture_output=True, stdin=subprocess.DEVNULL, timeout=10,
                       encoding="utf-8", errors="replace")
    if p.returncode:
        raise OSError("ADB query failed")
    return p.stdout


def check_device(report, probe=False, serial=None, call=adb_call):
    device = report["device"] = {"status": "not_probed"}
    game = report["game"] = {"status": "unknown", "clients": []}
    if not probe:
        return
    if not report["adb"]["paths"]:
        device["status"] = "adb_not_found"
        return
    adb = report["adb"]["paths"][0]
    try:
        lines = call(adb, "devices").strip().splitlines()
        if not lines or lines[0].strip() != "List of devices attached":
            raise ValueError("unexpected ADB output")
        devices = {}
        for line in lines[1:]:
            if line.strip():
                row = line.split()
                if len(row) < 2:
                    raise ValueError("unrecognized device row")
                devices[row[0]] = row[1]
        device["count"] = len(devices)
        if serial and serial not in devices:
            device["status"] = "not_listed"
            return
        if not devices:
            device["status"] = "no_device"
            return
        if not serial and len(devices) > 1:
            device["status"] = "selection_required"
            return
        target = serial or next(iter(devices))
        status = devices[target]
        if status != "device":
            device["status"] = status if status in ("offline", "unauthorized") else "not_ready"
            return
        def shell(*args):
            return call(adb, "-s", target, "shell", *args).strip()
        if shell("getprop", "sys.boot_completed") != "1":
            device["status"] = "not_booted"
            return
        device["status"] = "ready"
        packages = set()
        for pattern in ("arknights", "Arknights"):
            for row in shell("pm", "list", "packages", pattern).splitlines():
                if not re.fullmatch(r"package:[\w.]+", row.strip()):
                    raise ValueError("unrecognized package list")
                packages.add(row.strip().split(":", 1)[1])
        clients = [k for k, p in GAME.items() if p in packages]
        game.update(status="installed" if clients else "not_found_on_selected_device", clients=clients)
    except (OSError, ValueError, subprocess.TimeoutExpired):
        if device["status"] != "ready":
            device["status"] = "probe_failed"


def inspect_environment(maa=None, mumu=None, adb=None, *, probe=False, serial=None):
    """Read the registration without changing it, then inventory independent components."""
    from maa_app_path import get_app_path
    try:
        shared = get_app_path()
    except (OSError, ValueError, RuntimeError) as exc:
        shared = None
        binding = {"ok": False, "shared_app": "invalid", "error": str(exc)}
    else:
        binding = {"ok": True, "shared_app": "configured" if shared else "unset"}
        if shared and maa and Path(maa).expanduser().resolve() != shared:
            binding = {"ok": False, "shared_app": "conflict",
                       "error": "候选路径与当前用户已登记的 MAA 不一致，未切换应用。"}
    report = inventory(maa, mumu, adb, registered_maa=shared)
    report.update(binding)
    # An unusable registration does not imply a missing emulator or game.
    # Do not probe a fallback ADB/serial on the user's behalf in that case.
    check_device(report, probe and (binding["ok"] or bool(adb and serial)), serial)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("maa", "mumu", "adb"):
        parser.add_argument("--" + name, metavar="PATH", help="Use this local path for " + name)
    parser.add_argument("--probe-adb", action="store_true", help="Query local ADB devices and recognized Android packages")
    parser.add_argument("--serial", help="Select an exact device from adb devices (requires --probe-adb)")
    args = parser.parse_args()
    if args.serial is not None and (not args.probe_adb or not args.serial.strip() or any(c.isspace() for c in args.serial)):
        parser.error("--serial requires --probe-adb and a nonempty exact serial with no whitespace")
    report = inspect_environment(args.maa, args.mumu, args.adb, probe=args.probe_adb, serial=args.serial)
    print(json.dumps(report, ensure_ascii=True, indent=2))
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
