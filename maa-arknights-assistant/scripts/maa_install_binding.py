"""Reuse the current user's registration or identify the MAA already running."""
from pathlib import Path
import subprocess
import sys

from maa_app_path import get_app_path, register_app_path, validate_app_path


def _live_app():
    import maa_agent as agent
    if not agent.DIR.is_dir():
        return None
    try:
        s = agent.rpc("status", timeout=1.2)
    except (OSError, ValueError):
        return None
    raw = s.get("maa_dir")
    if type(s.get("pid")) is not int or s["pid"] <= 0 or not isinstance(raw, str) or not Path(raw).is_absolute():
        return None
    folder = Path(raw).resolve()
    if sys.platform == "darwin" and s.get("platform") == "macos" and folder.parts[-2:] == ("Contents", "Resources"):
        return folder.parent.parent
    return None


def bind_for_install(app=None, *, current=get_app_path, register=register_app_path, probe=_live_app, running=None):
    if app is not None:
        return register(app)
    existing = current()
    if existing is not None:
        return {"ok": True, "state": "reused", "path": str(existing)}
    if sys.platform == "win32":
        if running is None:
            from maa_capture_targets import running_windows as running
        try:
            rows = running()
        except (KeyError, ValueError, OSError, subprocess.SubprocessError):
            return {"ok": False, "state": "running_unverified", "path": None,
                    "error": "无法核实当前 Windows 会话中的 MAA。请重试，勿启动或另装一份 MAA。"}
        if len(rows) > 1:
            return {"ok": False, "state": "ambiguous_running", "path": None,
                    "error": "本会话有多个 MAA 进程，未选择任何一个。请先确认要共用的 MAA，再用 --app 登记。"}
        if not rows:
            return {"ok": True, "state": "pending_gui", "path": None}
        pid, exe = rows[0]
        try:
            if type(pid) is not int or pid <= 0 or exe is None:
                raise ValueError
            path = validate_app_path(exe, "win32")
        except (ValueError, OSError):
            return {"ok": False, "state": "running_unverified", "path": None,
                    "error": "检测到 MAA 进程，但无法验证其安装目录。请先核实路径，勿启动或另装一份 MAA。"}
        # A regular MAA is a valid installation. Its executable says nothing about
        # whether a bridge is connected. Registration still checks for concurrent writers.
        return {**register(path), "source": "running_process", "bridge": "unverified"}
    if sys.platform not in ("win32", "darwin"):
        return {"ok": True, "state": "unsupported", "path": None}
    path = probe()
    if path is None:
        return {"ok": True, "state": "pending_gui", "path": None}
    # The registry validates the executable/bundle and resolves concurrent installers.
    return register(path)


if __name__ == "__main__":
    import json
    try:
        out = bind_for_install()
    except (OSError, ValueError, RuntimeError) as e:
        out = {"ok": False, "error": str(e)}
    print(json.dumps(out, ensure_ascii=True))
    sys.exit(0 if out.get("ok") else 1)
