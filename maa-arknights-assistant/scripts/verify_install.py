"""Check one desktop installation without launching the game or submitting a task."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys

sys.dont_write_bytecode = True
import accounts
import environment_check as env
import maa_agent as agent
import maa_capture
import maa_profiles
import maa_skill_update as update
from provision_maa import VERSION


def _cli_json(exe, action):
    proc = subprocess.run([str(exe), action] + ([] if action == "--bundle-info" else ["--json"]), cwd=exe.parent, stdin=subprocess.DEVNULL,
                          stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=30)
    # Never echo CLI output. Even a successful doctor can include private GUI settings.
    try:
        value = json.loads(proc.stdout)
    except ValueError:
        return {}
    if isinstance(value, dict) and value.get("reason") == "permission_denied":
        raise PermissionError
    return value if not proc.returncode and isinstance(value, dict) and value.get("ok") is True else {}


def _bundle(manager, report, catalog):
    """Only run the managed command if its location, revision and digest still match."""
    cli = report["cli"] = {"state": "missing"}
    marker = manager.root / "cli.json"
    if not marker.is_file():
        return None
    cli["state"] = "invalid_record"
    try:
        record = json.loads(marker.read_text(encoding="utf-8"))
    except ValueError:
        return None
    if not isinstance(record, dict) or record.get("state") != "installed":
        return None
    if record.get("runtime") != "dotnet-single-file":
        cli["state"] = "legacy"
        return None
    cli["runtime"] = record["runtime"]
    if record.get("revision") != report["revision"]:
        cli["state"] = "stale"
        return None
    if not isinstance(record.get("bin_dir"), str):
        return None
    exe = Path(record["bin_dir"]) / "aa#.exe"
    if not exe.is_absolute() or str(exe) != record.get("path") or exe.resolve() != exe or exe.is_symlink():
        return None
    if not exe.is_file():
        cli["state"] = "missing"
        return None
    cli["state"] = "modified"
    if exe.stat().st_size > 128 * 1024**2 or hashlib.sha256(exe.read_bytes()).hexdigest() != record.get("sha256"):
        return None
    cli["state"] = "self_check_failed"
    info = _cli_json(exe, "--bundle-info")
    if (info.get("runtime") != cli["runtime"] or info.get("actions") != len(catalog["actions"])
            or not str(info.get("version")).endswith("+" + report["revision"])):
        return None
    actual = _cli_json(exe, "catalog")
    if any(sorted(actual.get(k, [])) != sorted(catalog[k]) for k in ("actions", "tasks")):
        cli["state"] = "catalog_mismatch"
        return None
    cli.update(state="matched", revision=report["revision"], version=info["version"])
    return exe


def _result(report, state):
    report["state"] = state
    report["ok"] = state == "verified"
    return report


def _supported_gui(shared):
    if not (shared.parent / "MaaCore.dll").is_file():
        return False
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    version = subprocess.check_output(
        [str(shell), "-NoProfile", "-NonInteractive", "-Command",
         "[Diagnostics.FileVersionInfo]::GetVersionInfo($env:MAA_CHECK_EXE).ProductVersion"],
        env=dict(os.environ, MAA_CHECK_EXE=str(shared)), stdin=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL, timeout=8, text=True)
    return version.strip().split("+", 1)[0].lstrip("v") == VERSION[1:]


def _screen(png, gui):
    # Reuse recognition only. Never run discover(), press a button, retain a
    # screenshot, or include OCR text or a login identifier in this report.
    page = accounts._vision(png, gui["maa_dir"], gui["client"])
    if page.get("sensitive"):
        return "authentication"
    if page.get("rows") or page.get("action") in ("展开账号列表", "展开登录记录"):
        return "account_manager"
    return {"主界面设置": "home", "关卡快捷菜单": "stage", "账号管理": "title",
            "进入标题页": "loading", "返回标题入口": "settings"}.get(page.get("action"), "unknown")


def _live(report, shared, exe=None):
    def status():
        return agent.verified_app(agent.rpc("status", timeout=3), shared)

    if agent.active():
        return _result(report, "busy")
    gui = status()
    report["live_bridge"] = "connected"
    if not gui.get("idle"):
        return _result(report, "busy")
    if exe is not None:
        doctor = _cli_json(exe, "doctor")
        if doctor.get("connected") is not True or not isinstance(doctor.get("gui"), dict):
            return _result(report, "check_cli_bridge")
        target = agent.verified_app(doctor["gui"], shared)
        if agent.identity(target) != agent.identity(gui) or target.get("idle") is not True:
            return _result(report, "target_changed")
        report["cli"]["live_bridge"] = "connected"
    if gui.get("platform") != "windows" or gui.get("connection") != "adb":
        return _result(report, "manual_device_check")
    if not _supported_gui(shared):
        return _result(report, "check_maa_version")
    report["maa_version"] = VERSION
    labels = gui.get("injected_label") or {}
    if not all(labels.get(key) is True for key in ("window", "tray")):
        return _result(report, "check_bridge_version")
    fights = [t["settings"] for t in gui["tasks"] if t["type"] == "Fight"]
    if not fights or any(type(f.get(k)) is not bool for f in fights
                         for k in ("UseExpireMedicineForActivity", "UseCustomAnnihilation")):
        return _result(report, "check_bridge_version")
    report["profile_count"] = len(maa_profiles.inventory(agent.rpc, gui))
    addr, client, adb = (gui.get(k) for k in ("address", "client", "adb"))
    if gui.get("auto_detect") is not False or gui.get("detect_once") is not False:
        report["reason"] = "automatic_device_selection"
        return _result(report, "confirm_device")
    if not addr or not adb or not Path(adb).is_absolute() or client not in env.GAME:
        report["reason"] = "missing_device_or_client"
        return _result(report, "confirm_device")
    report["client"] = client
    # Never substitute the first device or the first adb on PATH.
    devices = env.inventory(adb=adb, registered_maa=shared)
    if devices["adb"]["paths"] != [str(Path(adb).resolve())]:
        return _result(report, "check_adb")
    env.check_device(devices, probe=True, serial=addr)
    report["device"] = devices["device"]["status"]
    report["game"] = devices["game"]["status"]
    if report["device"] != "ready" or report["game"] == "unknown":
        return _result(report, "check_device")
    if client not in devices["game"]["clients"]:
        return _result(report, "client_missing")
    mumu = gui.get("mumu_capture") or {}
    if mumu.get("bridge_connection") and mumu.get("enabled") and mumu.get("preset_active"):
        return _result(report, "confirm_device")
    if mumu.get("connected") is False:
        return _result(report, "capture_not_connected")

    def unchanged():
        current = status()
        return (current.get("idle") is True and agent.identity(current) == agent.identity(gui)
                and all(current.get(k) == gui.get(k) for k in ("adb", "auto_detect", "detect_once", "mumu_capture"))
                and current.get("run", {}).get("id") == gui.get("run", {}).get("id")
                and agent.get_app_path() == shared)

    if not unchanged():
        return _result(report, "target_changed")
    png = maa_capture.capture_frame(agent.rpc, gui)
    screen = _screen(png, gui)
    if not unchanged():
        return _result(report, "target_changed")
    report["screen"] = dict(source="MaaCore", size=list(struct.unpack_from(">II", png, 16)), page=screen)
    if screen != "home":
        return _result(report, "check_screen")
    if mumu.get("preset_active"):
        diag = maa_capture.capture_diagnostic(gui)
        report["mumu"] = {k: diag.get(k) for k in ("app_keep_alive", "selected_method", "input_status")}
        if diag.get("app_keep_alive") is not False and not (
                diag.get("selected_method") == "MumuExtras" and diag.get("input_status") == "ready"
                and diag.get("display_target") == "package" and diag.get("display_client") == client
                and mumu.get("touch_mode") == "MumuExtras"):
            return _result(report, "check_mumu")
    return _result(report, "verified")


def verify(host, *, live=False):
    report = {"mode": "live" if live else "inventory", "live_bridge": "unverified"}
    try:
        found = env.inspect_environment()
        report["environment"] = {k: found[k]["status"] for k in ("maa", "mumu", "adb")}
        report["registration"] = found["shared_app"]
        manager = update.ManagedInstall()
        managed = manager.status()
        if managed["state"] != "installed":
            return _result(report, "not_installed")
        report["revision"] = managed["revision"]
        if (not (host / "SKILL.md").is_file() or host.resolve() != manager.skill
                or (host / "SKILL.md").resolve() != manager.skill / "SKILL.md"):
            return _result(report, "host_mismatch")
        report["host_link"] = "matched"
        if managed["dirty"]:
            return _result(report, "local_changes")
        if not update.is_managed():
            return _result(report, "run_from_installed_skill")
        if sys.platform == "win32" and not (manager.repo / update.DLL).is_file():
            return _result(report, "bridge_missing")
        catalog = agent.dispatch("catalog", {})
        if not catalog["ok"] or not {"doctor", "screenshot", "profiles", "wait_event", "accounts", "start"}.issubset(catalog["actions"]):
            return _result(report, "check_catalog")
        report["action_count"] = len(catalog["actions"])
        exe = None
        if sys.platform == "win32":
            exe = _bundle(manager, report, catalog)
            if exe is None:
                return _result(report, "check_cli")
        if found["shared_app"] != "configured" or report["environment"]["maa"] != "found":
            return _result(report, "check_registration")
        if not live:
            return _result(report, "inventory_only")
        with update.execution_guard(), agent.lock():
            if manager.verify() != report["revision"] or host.resolve() != manager.skill:
                return _result(report, "target_changed")
            shared = agent.get_app_path()
            if shared is None:
                return _result(report, "check_registration")
            return _live(report, shared, exe)
    except PermissionError:
        return _result(report, "permission_denied")
    except TimeoutError:
        return _result(report, "timeout")
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, update.UpdateError, subprocess.SubprocessError):
        return _result(report, "unverified")


if __name__ == "__main__":
    import sys
    if sys.platform != "win32":
        raise SystemExit("AA# requires Windows x64 or ARM64.")
    parser = argparse.ArgumentParser(description=__doc__)
    target = parser.add_mutually_exclusive_group(required=True)
    target.add_argument("--host", type=Path, help="Desktop host's actual Skill directory")
    target.add_argument("--doubao", action="store_true", help="Check the usual Doubao desktop Skill directory")
    parser.add_argument("--live", action="store_true", help="Use authorized GUI IPC, local ADB queries and a fresh frame")
    args = parser.parse_args()
    host = Path.home() / "Doubao/skills" / update.SKILL if args.doubao else args.host.expanduser()
    result = verify(host, live=args.live)
    print(json.dumps(result, ensure_ascii=True))
    sys.exit(0 if result["state"] in ("verified", "inventory_only") else 1)
