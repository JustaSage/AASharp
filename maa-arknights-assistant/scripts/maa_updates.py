"""Read update decisions that the installed MAA actually logged. No updater or HTTP calls."""
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import tempfile
import time


_KINDS = ("program", "resources")
_STATES = {"unknown", "available", "latest", "in_progress", "failed", "applied"}
_LIMIT = 2 * 1024 * 1024
_TTL = 24 * 3600       # MAA may not have checked again since this observation.
_ACTIVE_TTL = 600     # An interrupted updater cannot indefinitely block submissions.
_WIN = re.compile(r"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3})\]"
                  r"\[(?:INF|WRN|ERR|FTL|DBG)\]\[(\w+)\] *<\d+> (.*)$")
_MAC = re.compile(r"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\]\[(info|trace|error)\](.*)$")
_VERSION = r'"?v?\d+\.\d+\.\d+(?:[-+.][A-Za-z0-9.\-]+)*"?'
# Scope invalidation only. Neither an HTTP 200 nor 304 proves the local install is current.
_HTTP = re.compile(r"HTTP: \w+ GET https://([^/:?# ]+)(/[^? #]*)(?:[? ][^\n]*)?$", re.I)


def _win_result(source, msg):
    if source == "Bootstrapper":
        if msg in ("MaaAssistantArknights GUI started", "MaaAssistantArknights GUI exited"):
            return "both", "unknown"
        if msg in ("Pending update package detected, applying before full startup",
                   "Pending update package handed off to external updater, exiting current process"):
            return "program", "in_progress"
        if msg in ("Delegated pending update completed successfully",
                   "Pending update package applied, restarting application"):
            return "program", "applied"
        if msg.startswith(("Delegated pending update failed. Reason:",
                           "Pending update package could not be delegated because",
                           "Pending update package left the installation in an incomplete state.",
                           "Pending update package could not be applied,")):
            return "program", "failed"
    elif source == "VersionUpdateDialogViewModel":
        if (re.fullmatch("New version found: " + _VERSION, msg)
                or msg.startswith(("No OTA package found, but full package found.",
                                   "MirrorChyan returned full package, OTA may be building. Will retry after 10s.",
                                   "MirrorChyan OTA package ready after retry.",
                                   "MirrorChyan full package download canceled by user before download:",
                                   "Full package download canceled by user before download:"))):
            return "program", "available"
        if msg.startswith(("Failed to check update by Maa API.", "Failed to get update info from MAA API.",
                           "Update package download finally failed", "Update package download refused for ")):
            return "program", "failed"
    elif source == "ConfigFactory":
        # The updater sets Root.Update.Name to the offered tag after comparison; the
        # global property is unrelated to the user's task-level UserDataUpdate queue.
        if re.fullmatch(r"Configuration Root\.Update\.Name has been set: `[^`]*` -> `" +
                        _VERSION + r"`, save scheduled", msg):
            return "program", "available"
    elif source == "PendingUpdateApplier":
        if msg.startswith("Delegating pending update apply to external updater:"):
            return "program", "in_progress"
        if msg == "Applying pending OTA package in current process because it only touches resource files.":
            # This is a program OTA composed only of resource files, not a MaaResource check.
            return "program", "in_progress"
        if msg.startswith(("Pending update package was rejected:", "Failed to apply pending update package:",
                           "Pending update package is invalid:")):
            return "program", "failed"
    elif source == "ResourceUpdater":
        if re.match(r"New version found: \d{4}-\d\d-\d\d\+\d\d:\d\d:\d\d\.\d{3},", msg):
            return "resources", "available"
        if msg.startswith(("Failed to check resource update from GitHub", "Failed to extract MaaResourceMirrorchyan.zip:",
                           "Failed to copy folders:", "Failed to import local resource package:",
                           "Failed to extract resource package ", "Failed to merge resource package ",
                           "Failed to reload resource after import", "Failed to send GET request to ")):
            return "resources", "failed"
        if msg == "Resource is already reloading, skip this request.":
            return "resources", "in_progress"
    elif source == "HttpResponseLoggingExtension":
        m = _HTTP.fullmatch(msg)
        if m:
            host, route = m.group(1).lower(), m.group(2).lower()
            if host in ("mirrorchyan.com", "api.mirrorchyan.com"):
                if route == "/api/resources/maaresource/latest":
                    return "resources", "unknown"
                if route == "/api/resources/maa/latest":
                    return "program", "unknown"
            if host == "api.maa.plus" and route == "/maaassistantarknights/api/version/summary.json":
                return "program", "unknown"
            if host == "api.github.com":
                if route == "/repos/maaassistantarknights/maaresource/contents/resource/version.json":
                    return "resources", "unknown"
                if route.startswith("/repos/maaassistantarknights/maarelease/contents/maaassistantarknights/api/version/"):
                    return "program", "unknown"


def _mac_result(level, msg):
    # MaaMacGui MAAViewModel.loadResource(channel:) -> FileLogger. Its separate
    # Sparkle binary updater does not write a comparison result to this GUI log.
    if level == "trace" and msg.startswith(("内置资源版本：", "外部资源版本：", "내장 리소스 버전:", "외부 리소스 버전:")):
        return "resources", "unknown"
    if level == "info":
        if msg in ("资源已是最新版本", "리소스가 최신 버전입니다."):
            return "resources", "latest"
        if msg.startswith(("发现新资源版本：", "새로운 리소스 버전 발견:")):
            return "resources", "available"
    if level == "error" and msg.startswith(("无法检查资源更新:", "리소스 업데이트를 확인할 수 없습니다:")):
        return "resources", "failed"


def _empty():
    return {k: ["unknown", 0] for k in _KINDS}


def _parse(data, platform, state):
    rx, classify = (_WIN, _win_result) if platform == "windows" else (_MAC, _mac_result)
    for raw in data.split(b"\n"):
        if len(raw) > 8192:
            continue
        m = rx.fullmatch(raw.rstrip(b"\r").decode("utf-8-sig", errors="replace"))
        if not m:
            continue
        kind = classify(m[2], m[3])
        if kind is None:
            continue
        try:
            at = datetime.datetime.fromisoformat(m[1]).timestamp()  # upstream local time
        except (ValueError, OverflowError, OSError):
            continue
        target, status = kind
        for k in _KINDS if target == "both" else (target,):
            state[k] = [status, at]


def _load(cache):
    try:
        if cache is not None and not cache.is_symlink():
            with cache.open("rb") as f:
                record = json.loads(f.read(2048))
            if (isinstance(record, dict) and isinstance(record["sig"], list)
                    and len(record["sig"]) == 4 and all(type(n) is int for n in record["sig"])
                    and type(record["end"]) is int and 0 <= record["end"] <= record["sig"][2]
                    and re.fullmatch("[0-9a-f]{64}", record["anchor"])
                    and isinstance(record["state"], dict) and record["state"].keys() == set(_KINDS)
                    and all(s in _STATES and type(t) in (int, float) and 0 <= t < 10**11
                            for s, t in (record["state"][k] for k in _KINDS))):
                return record
    except (OSError, ValueError, KeyError, TypeError, OverflowError):
        pass
    return {}


def _save(cache, record):
    if cache is None:
        return
    name = None
    try:
        cache.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=cache.parent, delete=False) as f:
            name = f.name
            json.dump(record, f, separators=(",", ":"))
        os.replace(name, cache)
    except OSError:
        pass   # A busy or unwritable cache never requires a retry by the AI.
    finally:
        if name:
            try:
                os.unlink(name)
            except OSError:
                pass


def _anchor(f, end):
    n = min(96, end)
    f.seek(end - n)
    return hashlib.sha256(f.read(n)).hexdigest()


def _scan(path, platform, cache):
    old = _load(cache)
    if path.is_symlink() or not path.is_file():
        return _empty()
    with path.open("rb") as f:
        st = os.fstat(f.fileno())
        if not stat.S_ISREG(st.st_mode):
            return _empty()
        size = st.st_size
        sig = [st.st_dev, st.st_ino, size, st.st_mtime_ns]
        previous = old.get("sig")
        if previous and old["end"] <= size and previous[:2] == sig[:2] and _anchor(f, old["end"]) == old["anchor"]:
            if sig == previous:
                return old["state"]
            if size > previous[2] and size - old["end"] <= _LIMIT:
                start, state, discard = old["end"], old["state"], False
            else:
                previous = None
        else:
            previous = None
        if not previous:
            start, state = max(0, size - _LIMIT), _empty()
            discard = bool(start)
        f.seek(start)
        data = f.read(min(size - start, _LIMIT))
        end = data.rfind(b"\n") + 1
        complete = data[:end]
        if discard:
            complete = complete.partition(b"\n")[2]
        _parse(complete, platform, state)
        end += start
        # A concurrent append is picked up next time. Replacement/truncation
        # invalidates the cached position via identity, size and content anchor.
        anchor = _anchor(f, end)
    _save(cache, {"sig": sig, "end": end, "anchor": anchor, "state": state})
    return state


def check_updates(snapshot, cache_dir=None, *, now=None):
    """Return compact program/resources states, never paths, release notes, URLs or credentials."""
    unknown = {k: "unknown" for k in _KINDS}
    platform = snapshot.get("platform")
    if platform == "windows":
        base = snapshot.get("maa_dir")
        if not isinstance(base, str) or not Path(base).is_absolute():
            return unknown
        log = Path(base) / "debug/gui.log"
    elif platform == "macos":
        log = Path.home() / "Library/Containers/com.hguandl.MeoAsstMac/Data/Library/Application Support/debug/gui.log"
    else:
        return unknown
    try:
        cache = None
        if cache_dir is not None:
            key = hashlib.sha256(os.fsencode(os.path.normcase(str(log)))).hexdigest()[:24]
            cache = Path(cache_dir) / ("updates-v1-" + key + ".json")
        state = _scan(log, platform, cache)
    except (OSError, ValueError, OverflowError):
        return unknown
    stamp = time.time() if now is None else now
    live = type(snapshot.get("pid")) is int and snapshot["pid"] > 0
    for k, (status, observed) in state.items():
        limit = _ACTIVE_TTL if status == "in_progress" else _TTL
        if -5 <= stamp - observed <= limit and (status != "in_progress" or live):
            unknown[k] = status
    return unknown
