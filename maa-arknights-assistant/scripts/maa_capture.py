"""Read Windows MaaCore frames and capture diagnostics from the selected GUI."""

import base64
import binascii
from datetime import datetime
import json
from pathlib import Path, PureWindowsPath
import re
import struct
import tempfile


_LOG_LIMIT = 2 * 1024 * 1024
_CONFIG_LIMIT = 4 * 1024 * 1024
_RECORD = re.compile(
    r"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3})\]\[\w+\]\[Px(\d{1,10})\]\[Tx\d+\]\s*(.*)$"
)
_PRESETS = frozenset("General BlueStacks MuMuEmulator12 LDPlayer Androws AVD Nox XYAZ PC WSA "
                     "Compatible SecondResolution GeneralWithoutScreencapErr MuMuArm ModAVD".split())
_TOUCH = frozenset(("MiniTouch", "MaaTouch", "Adb", "MaaFwAdb", "ModAvdExtras", "MumuExtras"))
_METHODS = {"RawByNc": "adb_selected", "RawWithGzip": "adb_selected", "Encode": "adb_selected",
            "MumuExtras": "enhanced_selected", "ModAvdExtras": "other_selected", "LDExtras": "other_selected"}
_FASTEST = re.compile(r"The fastest way is (\w+)\s*, cost:\s*(\d{1,20}) ms\s*$")
_MANAGER = re.compile(r"MuMuManager version\[version=(\d{1,5}(?:\.\d{1,5}){1,4})\] \[supported=([01])\]")
_DISPLAY = re.compile(r"MuMu display id\[id=(\d{1,6})\] \[package_name_=([^\]]{1,128})\]")
_INDEX = re.compile(r"\[port_str=\d+\] \[port=\d+\] \[mumu_index=(\d{1,6})\]")
_INITIALIZED_INDEX = re.compile(r"\[mumu_path_=([^\]]{1,1024})\] \[mumu_inst_index_=(\d{1,6})\]")
_CLIENTS = {
    "com.hypergryph.arknights": "Official", "com.hypergryph.arknights.bilibili": "Bilibili",
    "com.YoStarEN.Arknights": "YoStarEN", "com.YoStarJP.Arknights": "YoStarJP",
    "com.YoStarKR.Arknights": "YoStarKR", "tw.txwy.and.arknights": "txwy",
}
_CALLBACK = "Assistant::append_callback | ConnectionInfo "

# Bound both the mailbox read and the eventual native image decode. The bridge
# uses System.Text.Json's byte[] converter, so its base64 is plain ASCII.
MAX_PNG_BYTES = 16 * 1024 * 1024
_MAX_BASE64 = ((MAX_PNG_BYTES + 2) // 3) * 4
_PNG = b"\x89PNG\r\n\x1a\n"


def read_frame_reply(path):
    try:
        with path.open("rb") as stream:
            raw = stream.read(_MAX_BASE64 + 8193)
    except FileNotFoundError:
        return None
    if len(raw) > _MAX_BASE64 + 8192:
        raise ValueError("MAA 引擎截图回执过大")
    return json.loads(raw.decode("utf-8-sig"))


def _decode_frame(reply):
    width, height = reply.get("width"), reply.get("height")
    if (type(width) is not int or type(height) is not int or not 0 < width <= 8192 or
            not 0 < height <= 8192 or width * height > 16777216):
        raise ValueError("MAA 引擎截图尺寸无效")
    encoded = reply.get("png")
    if not isinstance(encoded, str) or not 0 < len(encoded) <= _MAX_BASE64:
        raise ValueError("MAA 引擎未返回有效的 PNG 数据")
    try:
        png = base64.b64decode(encoded, validate=True)
    except ValueError:
        raise ValueError("MAA 引擎 PNG 编码无效") from None
    if (not 45 <= len(png) <= MAX_PNG_BYTES or not png.startswith(_PNG + b"\0\0\0\rIHDR")
            or struct.unpack_from(">II", png, 16) != (width, height)):
        raise ValueError("MAA 引擎 PNG 无效或尺寸与回执不符")
    # Catch truncation/corruption here, before passing anything to OCR or an MCP client.
    view = memoryview(png)
    pos, has_data = 8, False
    while pos + 12 <= len(png):
        size, kind = struct.unpack_from(">I4s", png, pos)
        end = pos + size + 12
        if end > len(png) or binascii.crc32(view[pos+4:end-4]) != struct.unpack_from(">I", png, end-4)[0]:
            break
        if kind == b"IDAT" and size:
            has_data = True
        if kind == b"IEND":
            if has_data and size == 0 and end == len(png):
                return png
            break
        pos = end
    raise ValueError("MAA 引擎 PNG 不完整或校验失败")


def capture_frame(rpc, snapshot):
    """Fetch one fresh PNG from the exact idle GUI and device. Never use an ADB fallback."""
    if snapshot.get("platform") != "windows" or snapshot.get("idle") is not True or snapshot.get("connection") != "adb":
        raise ValueError("引擎截图需要空闲的 Windows MAA 模拟器连接")
    pid, address, client = (snapshot.get(k) for k in ("pid", "address", "client"))
    if (type(pid) is not int or pid <= 0 or not isinstance(address, str) or not address or
            not isinstance(client, str) or not client):
        raise ValueError("无法核对 MAA 截图的目标进程、设备或客户端")
    reply = rpc("capture_frame", pid=pid, address=address, client=client, timeout=20)
    if (not isinstance(reply, dict) or reply.get("ok") is not True or type(reply.get("pid")) is not int or
            (reply["pid"], reply.get("address"), reply.get("client")) != (pid, address, client)):
        raise ValueError("MAA 截图回执与目标进程、设备或客户端不符")
    return _decode_frame(reply)


def screenshot_result(rpc, snapshot, *, directory=None):
    """CLI receives a private local file. For MCP, carry one in-memory PNG to the adapter."""
    png = capture_frame(rpc, snapshot)
    width, height = struct.unpack_from(">II", png, 16)
    result = {"ok": True, "source": "MaaCore", "width": width, "height": height}
    if directory is None:
        return dict(result, png=base64.b64encode(png).decode("ascii"))
    file = tempfile.NamedTemporaryFile(dir=directory, prefix="screen-", suffix=".png", delete=False)
    try:
        with file:
            file.write(png)
    except OSError:
        Path(file.name).unlink(missing_ok=True)
        raise
    return dict(result, screenshot=str(Path(file.name).resolve()))


def _mapping(value):
    return value if isinstance(value, dict) else {}


def _settings(folder):
    try:
        with (folder / "config" / "gui.new.json").open("rb") as stream:
            raw = stream.read(_CONFIG_LIMIT + 1)
        if len(raw) > _CONFIG_LIMIT:
            return {}, None
        config = _mapping(json.loads(raw.decode("utf-8-sig")))
        active = config.get("Current")
        if not isinstance(active, str):
            return {}, None
        profile = _mapping(_mapping(config.get("Configurations")).get(active))
        connection = _mapping(_mapping(profile.get("Gui")).get("ConnectSettings"))
        extras = _mapping(_mapping(connection.get("Extras")).get("MuMuEmulator12"))
    except (OSError, ValueError, RecursionError):
        return {}, None
    settings = {}
    for key, name, allow in (("Config", "connection_preset", _PRESETS), ("TouchMode", "touch_mode", _TOUCH)):
        val = connection.get(key)
        if isinstance(val, str) and val in allow:
            settings[name] = val
    for key, name in (("IsEnabled", "mumu_extras_enabled"), ("EnableBridgeConnection", "bridge_connection")):
        if type(extras.get(key)) is bool:
            settings[name] = extras[key]
    if type(extras.get("InstanceIndex")) is int and 0 <= extras["InstanceIndex"] < 1000000:
        settings["instance_index"] = extras["InstanceIndex"]
    if settings:
        settings["source"] = "config/gui.new.json"
    return settings, extras.get("EmulatorPath")


def _local_root(raw):
    if not isinstance(raw, str) or len(raw) > 1024 or raw.startswith(("\\", "//")):
        return None
    root = Path(raw)
    if not root.is_absolute() or root.parent == root or ".." in root.parts:
        return None
    win = PureWindowsPath(raw)
    if win.drive and not re.fullmatch("[A-Za-z]:", win.drive):
        return None
    return root


def _keep_alive(profile_root, evidence):
    """Require this connection's initialized root + index and a matching saved root.

    Inspect only one matching instance's customer config. A template, ambiguous
    version, link/junction or detached disk is inconclusive.
    """
    root = _local_root(profile_root)
    if root is None or root != _local_root(evidence.get("_initialized_root")):
        return None
    idx = evidence.get("_initialized_index")
    if type(idx) is not int or idx != evidence.get("instance_index") or idx != evidence.get("_port_index", idx):
        return None
    expected = re.compile(r"MuMuPlayer-\d{1,3}\.\d{1,3}-" + str(idx), re.IGNORECASE)
    try:
        vms = root / "vms"
        if vms.resolve(strict=True) != vms:
            return None
        found = None
        for n, child in enumerate(vms.iterdir()):
            if n >= 512:
                return None
            if not expected.fullmatch(child.name):
                continue
            if found is not None or child.resolve(strict=True) != child or not child.is_dir():
                return None
            found = child
        if found is None:
            return None
        path = found / "configs" / "customer_config.json"
        if path.resolve(strict=True) != path or not path.is_file():
            return None
        with path.open("rb") as stream:
            raw = stream.read(256 * 1024 + 1)
        if len(raw) > 256 * 1024:
            return None
        config = _mapping(json.loads(raw.decode("utf-8-sig")))
        value = _mapping(config.get("customer")).get("app_keptlive")
        state = value if type(value) is bool else None
        if isinstance(value, str):
            state = {"true": True, "false": False}.get(value)
        if state is None:
            return None
        # Some versions mirror the switch in the UI's numeric form. A conflict
        # is ambiguous, never use this mirror (or any template) as a default.
        mirror = _mapping(_mapping(config.get("setting")).get("other_setting"))
        if "app_keptlive" in mirror and str(mirror["app_keptlive"]) != ("1" if state else "0"):
            return None
        return state
    except (OSError, ValueError, RuntimeError):
        return None


def _tail(path):
    with path.open("rb") as f:
        offset = max(0, f.seek(0, 2) - _LOG_LIMIT)
        f.seek(offset)
        data = f.read(_LOG_LIMIT)
    if offset:  # Drop a possibly partial line at the start of the window.
        data = data.partition(b"\n")[2]
    return data.decode("utf-8", "replace").splitlines()


def _clear_selection(result):
    for key in ("selected_method", "cost_ms", "method_observed_at", "capture_error", "mumu_benchmark"):
        result.pop(key, None)


def _selected(result, method, cost, stamp):
    _clear_selection(result)
    if method == "UnknownYet":
        result.update(state="capture_failed", capture_error="no_method_available")
    elif isinstance(method, str) and method in _METHODS:
        result.update(state=_METHODS[method], selected_method=method, method_observed_at=stamp)
        if type(cost) is int and 0 <= cost < 10000000:
            result["cost_ms"] = cost
    else:
        result["state"] = "unknown"


def _consume(result, body, stamp):
    # Accept specific MaaCore records. stdout, UUIDs, paths, addresses and arbitrary
    # callback text must never propagate to the agent.
    body = body.strip()
    if body in ("MaaCore Process Start", "asst::Assistant::connect | enter"):
        result.clear()
        result["state"] = "unknown"
    elif body == "asst::MumuController::connect | enter":
        result["mumu_controller"] = True
        result["state"] = "enhancement_attempted"
    elif body.startswith("Successfully loaded MuMu external renderer library from:"):
        result.update(renderer_loaded=True)
        if result["state"] == "unknown":
            result["state"] = "enhancement_attempted"
    elif match := _MANAGER.match(body):
        result.update(manager_version=match[1], manager_supported=match[2] == "1")
    elif match := _INDEX.match(body):
        result.update(instance_index=int(match[1]), _port_index=int(match[1]))
    elif match := _INITIALIZED_INDEX.match(body):
        result.update(instance_index=int(match[2]), _initialized_root=match[1], _initialized_index=int(match[2]))
    elif match := _DISPLAY.match(body):
        result["display_id"] = int(match[1])
        result["display_target"] = "package"
        result.pop("display_client", None)
        if match[2] in _CLIENTS:
            result["display_client"] = _CLIENTS[match[2]]
    elif body.startswith(("Failed to get display id for package, try default", "Failed to get display id, fallback to 0",
                          "get_display_id_func_ is null, fallback to 0")):
        result.pop("display_id", None)
        result.pop("display_client", None)
        result["display_target"] = "fallback"
    elif body.startswith("MuMu extras input is ready"):
        result.update(input_ready=True, input_status="ready")
    elif body.startswith("MuMu extras input is not available, fallback to minitouch"):
        result.update(input_ready=False, input_status="fallback_minitouch")
    elif body == "Try to find the fastest way to screencap":
        _clear_selection(result)
        result["state"] = "enhancement_attempted" if result.get("renderer_loaded") or result.get("mumu_controller") else "unknown"
    elif match := _FASTEST.fullmatch(body):
        _selected(result, match[1], int(match[2]), stamp)
    elif body == "asst::Controller::get_image screencap failed!":
        result.update(state="capture_failed", capture_error="ScreencapFailed")
    elif body.startswith(_CALLBACK):
        try:
            cb = _mapping(json.loads(body[len(_CALLBACK):]))
        except (ValueError, RecursionError):
            return
        what, detail = cb.get("what"), _mapping(cb.get("details"))
        if what == "Connected":
            preset = detail.get("config")
            if isinstance(preset, str) and preset in _PRESETS:
                result["connection_preset"] = preset
        elif what == "FastestWayToScreencap":
            _selected(result, detail.get("method"), detail.get("cost"), stamp)
            alts = detail.get("alternatives")
            if isinstance(alts, list):
                for alt in alts:
                    alt = _mapping(alt)
                    if alt.get("method") == "MumuExtras":
                        cost = alt.get("cost")
                        if cost == "???":
                            result["mumu_benchmark"] = "failed"
                        elif isinstance(cost, str) and re.fullmatch(r"\d{1,7}", cost):
                            result["mumu_benchmark"] = "succeeded"
                        break
        elif what == "MuMuExtrasInputStatus" and type(detail.get("available")) is bool:
            ready = detail["available"]
            result.update(input_ready=ready, input_status=("ready" if ready else
                          "deferred" if detail.get("deferred") is True else "unavailable"))
        elif what == "ScreencapFailed":
            result.update(state="capture_failed", capture_error="ScreencapFailed")
        elif what in ("Disconnect", "Reconnecting", "Reconnected"):
            result.clear()
            result.update(state="unknown")
        else:
            return
    else:
        return
    result["observed_at"] = stamp


def capture_diagnostic(snapshot, now=None):
    """Read only the specified install. A benchmark is not proof of game UI recognition.

    With no PID, report the last logged process, never imply it is still running.
    now can be a local naive datetime for reproducible freshness tests.
    """
    snapshot = _mapping(snapshot)
    if snapshot.get("platform") != "windows":
        return {"state": "unsupported"}
    result = {"state": "unknown", "app_keep_alive": None}
    folder = snapshot.get("maa_dir")
    if not isinstance(folder, (str, Path)) or not Path(folder).is_absolute():
        return result
    folder = Path(folder)
    settings, profile_root = _settings(folder)
    if settings:
        result["settings"] = settings
    pid = snapshot.get("pid")
    if pid is not None and (type(pid) is not int or pid <= 0):
        return result
    result["scope"] = "last_logged" if pid is None else "process_log"
    try:
        lines = _tail(folder / "debug" / "asst.log")
    except (OSError, ValueError):
        return result
    if pid is None:
        for line in reversed(lines):
            match = _RECORD.match(line)
            if match:
                pid = int(match[2])
                break
    evidence = {"state": "unknown"}
    for line in lines:
        if len(line) > 16384:
            continue
        match = _RECORD.match(line)
        if match and int(match[2]) == pid:
            _consume(evidence, match[3], match[1])
    if "observed_at" in evidence:
        stamp = evidence["observed_at"]
        try:
            age = ((now or datetime.now()) - datetime.strptime(stamp, "%Y-%m-%d %H:%M:%S.%f")).total_seconds()
        except ValueError:
            return result
        if age < -300 or age > 86400:
            return dict(result, observed_at=stamp, freshness="historical", source="debug/asst.log")
        if settings.get("connection_preset") == evidence.get("connection_preset") == "MuMuEmulator12":
            result["app_keep_alive"] = _keep_alive(profile_root, evidence)
            if result["app_keep_alive"] is not None:
                result["app_keep_alive_source"] = "MuMu vms/<instance>/configs/customer_config.json#customer.app_keptlive"
        result.update({k: v for k, v in evidence.items() if not k.startswith("_")},
                      freshness="recent", source="debug/asst.log")
    return result
