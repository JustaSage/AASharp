"""Read Windows MuMu instance states and local ADB candidates without connecting."""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import re
import subprocess
import sys

sys.dont_write_bytecode = True
from environment_check import inventory


def _manager_paths(manager):
    if manager is not None:
        candidates = [Path(manager)]
    else:
        candidates = [Path(p).with_name("MuMuManager.exe") for p in inventory()["mumu"]["paths"]]
    paths = set()
    for path in candidates:
        if (path.is_absolute() and not path.drive.startswith("\\\\")
                and path.name.lower() == "mumumanager.exe" and path.is_file() and path.resolve() == path):
            paths.add(path)
    return paths


def _signed_manager(path):
    # Auto-discovery includes PATH and user settings. Verify the actual publisher
    # before invoking an executable from one of these directories.
    powershell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    script = (
        r'Import-Module "$PSHOME\Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1" -ErrorAction Stop; '
        "$s=Get-AuthenticodeSignature -LiteralPath $env:MAA_MUMU_MANAGER; "
        "if ($s.Status -eq 'Valid') { $s.SignerCertificate.GetNameInfo('SimpleName',$false) }"
    )
    signature = subprocess.run([str(powershell), "-NoProfile", "-NonInteractive", "-Command", script],
                               env=dict(os.environ, MAA_MUMU_MANAGER=str(path)), stdin=subprocess.DEVNULL,
                               capture_output=True, timeout=12)
    return (signature.returncode == 0 and
            signature.stdout.strip().rstrip(b".").lower() == b"netease (hangzhou) network co., ltd")


def _unique_keys(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate fields in MuMu output")
    return result


def _instance(key, row):
    if (not re.fullmatch(r"0|[1-9][0-9]*", key) or not isinstance(row, dict)
            or str(row.get("index")) != key):
        raise ValueError("Invalid MuMu instance")
    instance = {"index": int(key), "state": "unknown"}
    if row.get("error_code", 0) != 0:
        return instance
    process, android = row.get("is_process_started"), row.get("is_android_started")
    if process is False and android is not True:
        instance["state"] = "stopped"
    elif process is True and android is False:
        instance["state"] = "starting"
    elif process is True and android is True:
        instance["state"] = "endpoint_unknown"
        port = row.get("adb_port")
        if row.get("adb_host_ip") == "127.0.0.1" and type(port) is int and 1 <= port <= 65535:
            instance.update(state="running", serial=f"127.0.0.1:{port}")
    return instance


def parse_instances(raw, index=None):
    # Some localized builds print ANSI text. Only ASCII state fields survive.
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError:
        text = raw.decode("gb18030")
    data = json.loads(text, object_pairs_hook=_unique_keys)
    if not isinstance(data, dict):
        raise ValueError("Expected indexed MuMu instances")
    rows = sorted((_instance(k, v) for k, v in data.items()), key=lambda r: r["index"])
    counts = Counter(r["serial"] for r in rows if "serial" in r)
    for row in rows:
        if "serial" in row and counts[row["serial"]] > 1:
            del row["serial"]
            row["state"] = "endpoint_conflict"
    report = {"ok": True, "instances": rows}
    matches = [r for r in rows if index is None or r["index"] == index]
    if not matches:
        report["state"] = "no_instances" if index is None else "index_not_found"
    elif len(matches) > 1:
        report["state"] = "selection_required"
    elif matches[0]["state"] != "running":
        report["state"] = matches[0]["state"]
    else:
        report.update(state="selected", selected=matches[0])
    return report


def inspect_instances(manager=None, index=None):
    if sys.platform != "win32":
        return {"ok": False, "state": "unsupported_platform"}
    try:
        paths = _manager_paths(manager)
        if not paths:
            return {"ok": False, "state": "manager_not_found"}
        if len(paths) > 1:
            return {"ok": False, "state": "manager_selection_required"}
        path = paths.pop()
        if not _signed_manager(path):
            return {"ok": False, "state": "manager_unverified"}
        result = subprocess.run([str(path), "info", "-v", "all"], cwd=path.parent, stdin=subprocess.DEVNULL,
                                capture_output=True, timeout=12, check=True)
        return parse_instances(result.stdout, index)
    except PermissionError:
        return {"ok": False, "state": "permission_denied"}
    except subprocess.TimeoutExpired:
        return {"ok": False, "state": "timeout"}
    except (OSError, KeyError, ValueError, RuntimeError, subprocess.CalledProcessError):
        return {"ok": False, "state": "query_failed"}


if __name__ == "__main__":
    import sys
    if sys.platform != "win32":
        raise SystemExit("AA# requires Windows x64 or ARM64.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manager", type=Path, help="Absolute path to MuMuManager.exe")
    parser.add_argument("--index", type=int, help="Exact index of an already identified instance")
    args = parser.parse_args()
    result = inspect_instances(args.manager, args.index)
    print(json.dumps(result))
    sys.exit(0 if result["ok"] else 1)
