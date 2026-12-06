"""Bind a new Skill installation to the answering GUI without asking for a path."""
from pathlib import Path
import sys

from maa_app_path import get_app_path, register_app_path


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
    if sys.platform == "win32" and s.get("platform") == "windows":
        return folder / "MAA.exe"
    if sys.platform == "darwin" and s.get("platform") == "macos" and folder.parts[-2:] == ("Contents", "Resources"):
        return folder.parent.parent
    return None


def bind_for_install(app=None, *, current=get_app_path, register=register_app_path, probe=_live_app):
    if app is not None:
        return register(app)
    existing = current()
    if existing is not None:
        return {"ok": True, "state": "reused", "path": str(existing)}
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
