"""Entry-point housekeeping for an installed, user-managed Skill checkout."""
import atexit
import os
from pathlib import Path
import runpy
import subprocess
import sys
import threading
import time


_ELIGIBLE = frozenset({"catalog", "doctor", "plan", "start"})
_MCP_CHILD = "MAA_SKILL_MCP_CALL"
_schedule_lock = threading.Lock()
_next_check = 0.0
_checking = False


def _refresh():
    from maa_skill_update import bootstrap
    result = bootstrap()
    if result.get("state") == "updated":
        # Restart before importing the old module graph. The persistent throttle
        # ensures that the new process goes directly to its requested command.
        scripts = Path(__file__).resolve().parent
        for name, module in list(sys.modules.items()):
            file = getattr(module, "__file__", None)
            if name != "__main__" and file and Path(file).resolve().parent == scripts:
                sys.modules.pop(name, None)
        # Preserve the process and its stdio pipes, including on Windows.
        runpy.run_path(sys.argv[0], run_name="__main__")
        raise SystemExit(0)


def prepare_cli():
    from maa_skill_update import execution_guard, is_managed
    if is_managed():
        if (os.environ.get(_MCP_CHILD) != "1" and len(sys.argv) > 1
                and sys.argv[1] in _ELIGIBLE):
            _refresh()
        guard = execution_guard()
        guard.__enter__()
        atexit.register(guard.__exit__, None, None, None)


def _background_update():
    global _checking
    try:
        from maa_skill_update import DAY, ManagedInstall
        # Avoid even starting a child when a different Agent already checked.
        # The child's auto command rechecks the shared throttle under its lock.
        manager = ManagedInstall()
        previous = manager.previous()
        checked = previous.get("checked_at")
        now = time.time()
        retry = (previous.get("state") in ("busy", "native_in_use") and previous.get("candidate")
                 and type(previous.get("retry_after")) in (int, float) and now >= previous["retry_after"])
        needs_cli = ((manager.skill / "scripts/maa_install_cli.py").is_file()
                     and not (manager.root / "cli.json").exists())
        if not needs_cli and not retry and type(checked) in (int, float) and 0 <= now - checked < DAY:
            return
        script = Path(__file__).resolve().with_name("maa_skill_update.py")
        flags = ({"creationflags": subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP}
                 if os.name == "nt" else {"start_new_session": True})
        proc = subprocess.Popen([sys.executable, "-B", str(script), "auto"],
                                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                stderr=subprocess.DEVNULL, close_fds=True, **flags)
        proc.wait()  # Reap the child on this daemon thread only. EOF never waits for it.
    except (OSError, ValueError, subprocess.SubprocessError):
        pass  # The current checkout remains available offline.
    finally:
        with _schedule_lock:
            _checking = False


def prepare_mcp(action=None):
    """Schedule housekeeping off the stdio reader. Urgent actions never trigger it."""
    global _checking, _next_check
    if action is not None and action not in _ELIGIBLE:
        return
    from maa_skill_update import is_managed
    if not is_managed():
        return
    with _schedule_lock:
        if _checking or time.monotonic() < _next_check:
            return
        _checking = True
        _next_check = time.monotonic() + 60
        try:
            threading.Thread(target=_background_update, daemon=True, name="maa-skill-update").start()
        except RuntimeError:
            _checking = False


def managed_call(action, args):
    """A long-lived stdio session can use new task code without reconnecting."""
    import json
    script = Path(__file__).resolve().with_name("maa_agent.py")
    proc = subprocess.run([sys.executable, "-B", str(script), action, "-"],
                          input=json.dumps(args).encode("utf-8"), stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, env=dict(os.environ, **{_MCP_CHILD: "1"}))
    try:
        data = json.loads(proc.stdout.decode("utf-8"))
        if not isinstance(data, dict):
            raise ValueError
        return data
    except (UnicodeError, ValueError):
        # Do not forward arbitrary stderr or trigger a replay of a task.
        raise ValueError("本地 Skill 进程未返回有效回执，请核对原任务状态。") from None
