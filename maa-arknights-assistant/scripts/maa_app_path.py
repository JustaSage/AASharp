"""Register the MAA used by every local agent running as this user."""
import argparse
from contextlib import contextmanager
import json
import os
from pathlib import Path
import stat
import sys


VARIABLE = "MAA_SKILL_APP_PATH"
def validate_app_path(value, platform=None):
    platform = sys.platform if platform is None else platform
    raw = os.fspath(value)
    if not raw or not isinstance(raw, str) or any(ord(c) < 32 for c in raw) or not Path(raw).is_absolute():
        raise ValueError(f"{VARIABLE} 需要 MAA 的绝对路径")
    path = Path(raw).resolve()
    if platform == "win32":
        if path.name.lower() == "maa.exe" and path.is_file() and (path.parent / "MAA.dll").is_file():
            return path
        raise ValueError(f"需要 MAA.exe 及同目录的 MAA.dll，请核对 {path}")
    raise ValueError("此版本只支持 Windows")


@contextmanager
def _user_lock(folder):
    # The same directory is used by every copy of the skill, independent of its
    # checkout and of any custom MAA_BRIDGE_DIR. OS locks die with the owner.
    folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    if os.name != "nt":
        s = folder.lstat()
        if not stat.S_ISDIR(s.st_mode) or s.st_uid != os.getuid() or s.st_mode & 0o077:
            raise ValueError(f"共享路径锁目录须属于当前用户且权限为 0700：{folder}")
    flags = os.O_RDWR | os.O_CREAT | getattr(os, "O_NOFOLLOW", 0)
    with os.fdopen(os.open(folder / "app-path.lock", flags, 0o600), "r+b") as f:
        if os.name == "nt":
            import msvcrt
            f.seek(0)
            msvcrt.locking(f.fileno(), msvcrt.LK_LOCK, 1)
        else:
            import fcntl
            fcntl.flock(f.fileno(), fcntl.LOCK_EX)
        yield


class UserPathStore:
    def __init__(self, *, platform=None, home=None):
        self.platform = sys.platform if platform is None else platform
        home = Path.home() if home is None else Path(home)
        self.lock_dir = home / ".maa-skill"

    def read(self):
        if self.platform == "win32":
            import winreg
            try:
                with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment") as k:
                    raw, typ = winreg.QueryValueEx(k, VARIABLE)
            except FileNotFoundError:
                return None
            if typ not in (winreg.REG_SZ, winreg.REG_EXPAND_SZ) or not isinstance(raw, str):
                raise ValueError(f"当前用户的 {VARIABLE} 不是文本")
            return raw
        return None

    def write(self, value):
        if self.platform == "win32":
            import winreg
            with winreg.CreateKeyEx(winreg.HKEY_CURRENT_USER, "Environment", 0, winreg.KEY_SET_VALUE) as k:
                winreg.SetValueEx(k, VARIABLE, 0, winreg.REG_SZ, value)
            return
        raise ValueError("此版本只支持 Windows")

    def notify(self, value):
        # Notification is advisory. The durable user setting is authoritative.
        if self.platform == "win32":
            import ctypes
            try:
                ctypes.windll.user32.SendMessageTimeoutW(0xffff, 0x001a, 0,
                    ctypes.c_wchar_p("Environment"), 2, 250, None)
            except (OSError, AttributeError):
                pass


def get_app_path(*, store=None):
    """Return the current user's validated, canonical path; None only when unset."""
    store = UserPathStore() if store is None else store
    raw = store.read()
    if raw is None:
        if store.platform == "win32":
            os.environ.pop(VARIABLE, None)
        return None
    path = validate_app_path(raw, store.platform)
    os.environ[VARIABLE] = str(path)
    return path


def register_app_path(path, *, replace=None, store=None):
    """Set if absent, reuse if identical, or replace only the exact expected old value."""
    store = UserPathStore() if store is None else store
    path = validate_app_path(path, store.platform)
    with _user_lock(store.lock_dir):
        old = store.read()
        if replace is not None and old != os.fspath(replace):
            raise ValueError("当前用户的 MAA 路径已变化，未替换")
        if old == str(path):
            state = "reused"
        elif old is not None and replace is None:
            if Path(old).is_absolute() and Path(old) == path:
                state = "reused"
            else:
                raise ValueError(f"当前用户已登记 {VARIABLE}={old}。已保留该值，迁移时请显式指定 --replace 旧值")
        else:
            store.write(str(path))
            state = "registered" if old is None else "replaced"
        os.environ[VARIABLE] = str(path)
        if state != "reused":
            store.notify(str(path))
    return {"ok": True, "state": state, "path": str(path)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("get", help="Read the current user's active setting")
    add = commands.add_parser("register", help="Register the verified MAA executable")
    add.add_argument("path")
    add.add_argument("--replace", metavar="OLD_PATH", help="Replace only if the old setting still matches")
    args = parser.parse_args()
    try:
        if args.command == "register":
            out = register_app_path(args.path, replace=args.replace)
        else:
            path = get_app_path()
            out = {"ok": True, "state": "registered" if path else "unset", "path": str(path) if path else None}
    except (OSError, ValueError, RuntimeError) as e:
        out = {"ok": False, "error": str(e)}
    print(json.dumps(out, ensure_ascii=True))
    return 0 if out["ok"] else 1


if __name__ == "__main__":
    import sys
    if sys.platform != "win32":
        raise SystemExit("AA# requires Windows x64 or ARM64.")
    sys.exit(main())
