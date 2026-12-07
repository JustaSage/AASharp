"""Install and fast-forward the current user's managed copy of the MAA skill."""
import argparse
import contextlib
import errno
import filecmp
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile


REMOTE = "https://github.com/JustaSage/AASharp.git"
LEGACY_REMOTE = "https://github.com/JustaSage/maa-skill.git"
SKILL = "maa-arknights-assistant"
BRIDGE = SKILL + "/bridge/windows/"
DLL = BRIDGE + "MaaGuiBridge.dll"
BUILT_DLL = BRIDGE + "bin/Release/net10.0/MaaGuiBridge.dll"
DAY = 24 * 60 * 60
TERMINAL = {"idle", "completed", "failed", "needs_attention", "stopped"}


class UpdateError(Exception):
    pass


def publish_new_directory(source, target):
    """Publish a staged tree once, allowing brief Windows directory locks."""
    original = source.stat()
    for delay in (.1, .25, .5, 1, None):
        if os.path.lexists(target):
            raise FileExistsError(str(target))
        if (source.resolve() != source or target.resolve() != target
                or not os.path.samestat(source.stat(), original)):
            raise OSError("安装目录发生变化，已停止")
        try:
            source.rename(target)
            return
        except PermissionError as exc:
            # A newly checked-out directory can still have an open handle.
            # Never retry a clone or modify permissions to make a rename work.
            if (sys.platform != "win32" or delay is None
                    or getattr(exc, "winerror", None) not in (5, 32, 33)):
                raise
            time.sleep(delay)


def _root():
    return Path.home().resolve() / ".maa-skill" / "managed"


def is_managed():
    # Do not compare two resolved checkout paths: a junction replacing "repo"
    # must not turn a development checkout into an automatic update target.
    return Path(__file__).resolve() == _root() / "repo" / SKILL / "scripts" / "maa_skill_update.py"


def _busy():
    home = Path.home()
    dirs = {home / ".maa-gui-bridge"}
    if sys.platform == "darwin":
        dirs.add(home / "Library/Containers/com.hguandl.MeoAsstMac/Data/.maa-gui-bridge")
    if os.environ.get("MAA_BRIDGE_DIR"):
        dirs.add(Path(os.environ["MAA_BRIDGE_DIR"]).expanduser())
    for folder in dirs:
        try:
            state = json.loads((folder / "workflow.json").read_text(encoding="utf-8-sig"))
            if not isinstance(state, dict) or state.get("state") not in TERMINAL:
                return True
        except FileNotFoundError:
            pass
        except (OSError, ValueError):
            return True
    return False


def _try_lock(f, exclusive):
    if os.name == "nt":
        import ctypes
        from ctypes import wintypes
        import msvcrt
        # All members are zero (offset 0, synchronous file); leave room for
        # OVERLAPPED on 32- and 64-bit Windows. CloseHandle releases the lock.
        overlapped = (ctypes.c_size_t * 5)()
        dll = ctypes.WinDLL("kernel32", use_last_error=True)
        fn = dll.LockFileEx
        fn.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.DWORD,
                       wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
        if fn(msvcrt.get_osfhandle(f.fileno()), 1 | (2 if exclusive else 0), 0, 1, 0, ctypes.byref(overlapped)):
            return True
        error = ctypes.get_last_error()
        if error in (32, 33):
            return False
        raise ctypes.WinError(error)
    import fcntl
    try:
        fcntl.flock(f, (fcntl.LOCK_EX if exclusive else fcntl.LOCK_SH) | fcntl.LOCK_NB)
        return True
    except OSError as exc:
        if exc.errno in (errno.EACCES, errno.EAGAIN):
            return False
        raise


@contextlib.contextmanager
def _lease(path, exclusive=True, wait=0):
    deadline = time.monotonic() + wait
    with path.open("a+b") as f:
        while not _try_lock(f, exclusive):
            if time.monotonic() >= deadline:
                yield False
                return
            time.sleep(.05)
        yield True


@contextlib.contextmanager
def execution_guard():
    if is_managed():
        with _lease(_root() / "execution.lock", exclusive=False, wait=12) as acquired:
            if not acquired:
                raise ValueError("Skill 正在应用更新，请稍后重试")
            yield
    else:
        yield


def _git(cwd, args, *, timeout=10, local=False, check=True, output=None, index=None):
    # A public fetch needs no credentials; do not run a configured helper,
    # UI prompt, pre/post-merge hook, fsmonitor, or Git LFS filter on behalf
    # of a background MCP process.
    env = {k:v for k,v in os.environ.items() if not k.upper().startswith("GIT_")}
    env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT="0",
               GIT_OPTIONAL_LOCKS="0", GIT_NO_REPLACE_OBJECTS="1", GIT_ALLOW_PROTOCOL="file" if local else "https",
               GCM_INTERACTIVE="never")
    if index is not None:
        env["GIT_INDEX_FILE"] = str(index)
    cmd = ["git", "-c", "core.autocrlf=input", "-c", "core.hooksPath="+os.devnull, "-c", "core.fsmonitor=false",
           "-c", "credential.helper=", "-c", "submodule.recurse=false", *args]
    run = subprocess.run(cmd, cwd=cwd, env=env, stdin=subprocess.DEVNULL, timeout=timeout,
                         stdout=subprocess.PIPE if output is None else output, stderr=subprocess.PIPE)
    if check and run.returncode:
        raise UpdateError("Git 未完成 " + args[0])
    return run


def _sdk_build(project, output, dotnet="dotnet"):
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
    run = subprocess.run([dotnet, "build", str(project), "-c", "Release", "-o", str(output)],
                         cwd=project.parent, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                         stderr=subprocess.DEVNULL, timeout=90)
    if run.returncode or not (output / "MaaGuiBridge.dll").is_file():
        raise UpdateError("新版 Windows 桥接编译失败，保留当前版本")


def _json_file(path, value):
    fd, temp = tempfile.mkstemp(dir=path.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            json.dump(value, f)
        os.replace(temp, path)
    finally:
        Path(temp).unlink(missing_ok=True)


@contextlib.contextmanager
def _promote_native(compiled, targets, temp, *, create_only=False):
    # Both files are swapped under the execution and update locks. The launcher
    # needs the first; migration authenticates it against the Release artifact.
    replaced, made_dirs = [], []
    try:
        for i, dest in enumerate(targets):
            if create_only and os.path.lexists(dest):
                raise UpdateError("构建期间出现了已有 DLL，已保留原文件")
            if dest.resolve() != dest or (dest.exists() and not dest.is_file()):
                raise OSError("托管构建产物路径异常")
            missing = []
            parent = dest.parent
            while not parent.exists():
                missing.append(parent)
                parent = parent.parent
            for folder in reversed(missing):
                folder.mkdir()
                made_dirs.append(folder)
            backup = temp / ("original-" + str(i)) if dest.exists() else None
            if backup is not None:
                shutil.copy2(dest, backup)
            stage = temp / ("next-" + str(i))
            shutil.copy2(compiled, stage)
            if not create_only:
                os.replace(stage, dest)
            elif os.name == "nt":
                os.rename(stage, dest)  # Windows rename fails if dest appeared.
            else:
                os.link(stage, dest)  # POSIX rename would overwrite dest.
            replaced.append((dest, backup))
        yield
    except BaseException:
        for dest, backup in reversed(replaced):
            if backup is None:
                dest.unlink()
            else:
                os.replace(backup, dest)
        for folder in reversed(made_dirs):
            try:
                folder.rmdir()  # Only empty directories created by this attempt.
            except OSError:
                pass
        raise


class ManagedInstall:
    def __init__(self, root=None, *, remote=REMOTE, busy=_busy, build=None, now=time.time):
        self.root = Path(root) if root is not None else _root()
        self.repo = self.root / "repo"
        self.skill = self.repo / SKILL
        self.remote, self.busy, self.build, self.now = remote, busy, build or self._build, now
        self.cache = self.root / "last-check.json"

    @staticmethod
    def _sdk_path(value):
        if not isinstance(value, str):
            raise UpdateError("需要 dotnet 可执行文件的完整绝对路径")
        p = Path(value)
        if (not p.is_absolute() or p.name.lower() != ("dotnet.exe" if os.name=="nt" else "dotnet")
                or not p.is_file() or not os.access(p, os.X_OK)):
            raise UpdateError("需要已安装的 dotnet 可执行文件的完整绝对路径")
        return str(p.resolve())

    def remember_sdk(self, path):
        value = self._sdk_path(os.fspath(path))
        sdks = subprocess.run([value, "--list-sdks"], stdin=subprocess.DEVNULL, capture_output=True,
                              timeout=8)
        if sdks.returncode or not re.search(rb"^10\.\d+\.\d+(?:[\s-])", sdks.stdout, re.M):
            raise UpdateError("指定的 dotnet 没有列出 .NET 10 SDK，已保留原设置")
        with _lease(self.root / "sync.lock", wait=10) as held:
            if not held:
                raise UpdateError("托管安装正在更新，请稍后再登记 SDK")
            _json_file(self.root / "dotnet.json", {"executable": value})
        return value

    def _sdk(self):
        try:
            saved = json.loads((self.root / "dotnet.json").read_text(encoding="utf-8"))
            exe = self._sdk_path(saved.get("executable") if isinstance(saved, dict) else None)
        except FileNotFoundError:
            exe = "dotnet"
        except ValueError as e:
            raise UpdateError("已登记的 .NET SDK 位置损坏") from e
        return exe

    def _build(self, project, output):
        _sdk_build(project, output, self._sdk())

    def _archive_revision(self, revision, stage):
        # Do not let ignored local MSBuild inputs participate in the build.
        with (stage / "code.zip").open("wb") as f:
            self.git("archive", "--format=zip", revision, output=f)
        src = stage / "src"
        with zipfile.ZipFile(stage / "code.zip") as z:
            z.extractall(src)
        return src

    def _build_revision(self, revision, stage):
        src = self._archive_revision(revision, stage)
        self.build(src / BRIDGE / "MaaGuiBridge.csproj", stage / "out")

    def _publish_cli(self, revision, stage):
        from provision_maa import architecture
        arch = architecture()
        if not arch:
            raise UpdateError("AA# 单文件命令需要 Windows x64 或 ARM64")
        # Build the Git archive outside the command directory, never untracked
        # files or MSBuild arguments from the user's current working directory.
        with tempfile.TemporaryDirectory(dir=self.root) as tmp:
            src = self._archive_revision(revision, Path(tmp))
            project = src / SKILL / "cli/AASharp.csproj"
            env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
                       DOTNET_GENERATE_ASPNET_CERTIFICATE="false")
            compiled = subprocess.run([self._sdk(), "publish", str(project), "-c", "Release", "-r", "win-" + arch,
                                       "--self-contained", "true", "-p:SourceRevisionId=" + revision, "-o", str(stage)],
                                      cwd=project.parent, env=env, stdin=subprocess.DEVNULL,
                                      capture_output=True, timeout=300)
        binary = stage / "aa#.exe"
        if compiled.returncode or not binary.is_file():
            raise UpdateError("AA# 单文件编译失败，请核对 .NET 10 SDK 和 NuGet 运行时包，原命令已保留")
        check = subprocess.run([str(binary), "--bundle-info"], cwd=stage, stdin=subprocess.DEVNULL,
                               capture_output=True, timeout=30)
        if check.returncode or not json.loads(check.stdout).get("ok"):
            raise UpdateError("AA# 单文件自检失败，原命令已保留")
        if self.verify() != revision or self._dirty():
            raise UpdateError("编译期间托管版本已改变，原命令已保留")
        return binary

    def ensure_windows_bridge(self, revision):
        """First install only creates missing artifacts. Updates own replacements."""
        from maa_install_link import _native_ready

        self.safe_root()
        paths = [self.repo / DLL, self.repo / BUILT_DLL]
        with _lease(self.root / "sync.lock", wait=10) as held:
            if not held:
                raise UpdateError("托管安装正在更新，请稍后重试")
            if (self.verify() != revision or self._dirty()
                    or self.git("merge-base", "--is-ancestor", revision, "refs/remotes/origin/main",
                                check=False).returncode
                    or self.git("ls-files", "--", DLL, BUILT_DLL).stdout):
                raise UpdateError("无法核实托管安装版本，未构建 Windows 桥接")
            if any(os.path.lexists(p) for p in paths):
                try:
                    _native_ready(self.skill)
                except ValueError as exc:
                    raise UpdateError("已有 DLL 和 Release 产物不完整或不一致，已保留现有文件，未自动覆盖") from exc
                return {"state": "reused", "path": str(paths[0])}
            if self.busy():
                raise UpdateError("MAA 任务进行中，暂不安装 Windows 桥接")
            with tempfile.TemporaryDirectory(dir=self.root) as temp:
                stage = Path(temp)
                try:
                    self._build_revision(revision, stage)
                except FileNotFoundError as exc:
                    raise UpdateError("请安装 .NET 10 SDK 或用 --dotnet 指定 dotnet.exe 的完整路径") from exc
                except zipfile.BadZipFile as exc:
                    raise UpdateError("托管源码解包失败，未安装 Windows 桥接") from exc
                with _lease(self.root / "execution.lock") as idle:
                    if not idle or self.busy():
                        raise UpdateError("MAA 任务进行中，暂不安装 Windows 桥接")
                    if self.verify() != revision or self._dirty():
                        raise UpdateError("构建期间安装目录发生变化，未安装 Windows 桥接")
                    with _promote_native(stage / "out/MaaGuiBridge.dll", paths, stage, create_only=True):
                        try:
                            _native_ready(self.skill)
                        except ValueError as exc:
                            raise UpdateError("Windows 桥接构建产物校验失败，已撤销此次安装的 DLL") from exc
            return {"state": "built", "path": str(paths[0])}

    def result(self, state, **extra):
        return {"ok": state not in {"error", "foreign", "not_installed", "offline", "build_failed", "apply_failed"},
                "state": state, "skill_path": str(self.skill), **extra}

    def git(self, *args, cwd=None, **kwargs):
        return _git(self.repo if cwd is None else cwd, list(args), local=self.remote != REMOTE, **kwargs)

    def readgit(self, *args):
        return self.git(*args).stdout.decode("utf-8", "strict").strip()

    def record(self, state, checked=None, **extra):
        result = self.result(state, **extra)
        payload = dict(result, checked_at=self.now() if checked is None else checked)
        _json_file(self.cache, payload)
        return result

    def previous(self):
        try:
            data = json.loads(self.cache.read_text(encoding="utf-8"))
            return data if isinstance(data, dict) and type(data.get("checked_at")) in (int, float) else {}
        except (OSError, ValueError):
            return {}

    def safe_root(self):
        if self.root.resolve() != self.root.absolute() or self.repo.resolve() != self.repo.absolute():
            raise UpdateError("托管安装目录已重定向，不修改目标")

    def verify(self):
        self.safe_root()
        if not (self.repo / ".git").is_dir() or (self.repo / ".git").resolve() != self.repo / ".git":
            raise UpdateError("此路径不是独立的托管 Git 检出")
        # Only allow local Git settings written by normal clones. Explicitly
        # reject includes, command filters, per-remote upload-pack and rewrites.
        keys = self.readgit("config", "--local", "--no-includes", "--name-only", "--list").lower().splitlines()
        allowed = {"core.repositoryformatversion","core.filemode","core.bare","core.logallrefupdates","core.symlinks",
                   "core.ignorecase","core.precomposeunicode","core.protectntfs","remote.origin.url","remote.origin.fetch",
                   "branch.main.remote","branch.main.merge","remote.origin.tagopt"}
        if any(key not in allowed for key in keys):
            raise UpdateError("托管仓库含额外 Git 配置，未自动更新")
        origin = self.readgit("remote", "get-url", "--all", "origin")
        if (not (origin == self.remote or (self.remote == REMOTE and origin == LEGACY_REMOTE)) or
                self.readgit("symbolic-ref", "HEAD") != "refs/heads/main" or
                Path(self.readgit("rev-parse", "--show-toplevel")).resolve() != self.repo):
            raise UpdateError("托管仓库的来源或当前分支不匹配")
        return self.readgit("rev-parse", "HEAD")

    def _dirty(self, *, refresh=False):
        # Copying a Windows checkout over a managed clone can change only
        # line endings. A size mismatch alone can make status AND merge
        # report edits even when Git's normalized content comparison is clean.
        status = ("status", "--porcelain=v1", "-z", "--untracked-files=normal")
        changes = self.git(*status).stdout
        if not changes:
            return False
        records = changes.rstrip(b"\0").split(b"\0")
        if any(not row.startswith(b" M ") for row in records):
            return True  # including staged changes, deletes and untracked files
        if self.git("diff", "--quiet", "--no-ext-diff", "--no-textconv", check=False).returncode:
            return True
        if not refresh:
            return False

        # Refresh stat data only under Git's index lock. Rehash into a copy,
        # without writing any blobs, and reject even a concurrent edit if it
        # would change a single staged path, mode or object ID.
        index = self.repo / ".git" / "index"
        lock = index.with_name("index.lock")
        try:
            stream = lock.open("xb")
        except FileExistsError:
            return True
        published = False
        try:
            with stream:
                if index.resolve() != index or not index.is_file():
                    return True
                stream.write(index.read_bytes())
            paths = [row[3:].decode("utf-8") for row in records]
            self.git("update-index", "--info-only", "--", *paths, index=lock)
            entries = ("ls-files", "--stage", "-z")
            if (self.git(*entries, index=lock).stdout != self.git(*entries).stdout
                    or self.git(*status, index=lock).stdout):
                return True
            os.replace(lock, index)
            published = True
            return False
        finally:
            if not published:
                lock.unlink(missing_ok=True)

    def status(self):
        if not self.repo.exists():
            return self.result("not_installed")
        rev = self.verify()
        dirty = self._dirty()
        return self.result("installed", revision=rev, dirty=dirty, last_check=self.previous() or None)

    def provision_cli(self, bin_dir=None, *, once=False, bundle=False, refresh=False):
        marker = self.root / "cli.json"
        with _lease(self.root / "sync.lock", wait=0 if once else 10) as held:
            if not held:
                if once:
                    return None
                raise UpdateError("托管安装正在更新，请稍后再安装命令")
            native = sys.platform == "win32" and (self.skill / "cli/AASharp.csproj").is_file()
            prior = {}
            if marker.is_file():
                prior = json.loads(marker.read_text(encoding="utf-8"))
                if not isinstance(prior, dict) or not isinstance(prior.get("bin_dir"), str):
                    raise UpdateError("命令安装记录损坏，请用 --bin-dir 显式指定用户命令目录")
                if once or refresh:
                    if prior.get("state") != "installed":
                        return {"state": "conflict", "on_path": False,
                                "hint": "原命令尚未成功安装，已保留现场，请用 install 核对命令目录。"}
                    # Migrating a Python launcher still requires an explicit install.
                    if not native or prior.get("runtime") != "dotnet-single-file":
                        return None
                    folder = Path(prior["bin_dir"])
                    if (not folder.is_absolute() or folder.resolve() != folder
                            or prior.get("path") != str(folder / "aa#.exe")):
                        raise UpdateError("命令安装路径与记录不一致，已保留现有文件")
                    # Only the automatic check may skip hashing the command. A
                    # manual update must repair a missing file or flag edits even
                    # when Git has nothing to fetch.
                    if once and prior.get("revision") == self.verify():
                        return None
                if bin_dir is None:
                    bin_dir = prior["bin_dir"]
            elif once or refresh:
                if not (self.skill / "scripts/maa_install_cli.py").is_file() or self.status()["dirty"]:
                    return None
            from maa_install_cli import install_bundle, install_cli
            if sys.platform == "win32" and (bundle or native or prior.get("runtime") == "dotnet-single-file"):
                revision = self.verify()
                if self._dirty() or self.git("merge-base", "--is-ancestor", revision, "refs/remotes/origin/main",
                                             check=False).returncode:
                    raise UpdateError("无法核实托管源码，已保留原命令")
                result = install_bundle(self.skill, bin_dir, prior, revision,
                                        lambda stage: self._publish_cli(revision, stage))
            else:
                result = install_cli(self.skill, bin_dir)
            if result["state"] != "installed" and marker.is_file():
                return result
            _json_file(marker, result)
            return result

    def install(self):
        self.safe_root()
        self.root.mkdir(mode=0o700, parents=True, exist_ok=True)
        with _lease(self.root / "sync.lock", wait=10) as acquired:
            if not acquired:
                return self.result("busy")
            if self.repo.exists():
                return self.status()
            with tempfile.TemporaryDirectory(dir=self.root) as temp:
                clone = Path(temp) / "repo"
                self.git("clone", "--single-branch", "--branch", "main", "--no-tags", "--template=",
                         "--", self.remote, str(clone), cwd=self.root, timeout=120)
                if not self.layout(clone):
                    raise UpdateError("下载的仓库缺少可托管的 MAA Skill")
                publish_new_directory(clone, self.repo)
            return self.record("installed", revision=self.verify())

    @staticmethod
    def layout(repo):
        return all((repo / SKILL / f).is_file()
                   for f in ("SKILL.md","scripts/maa_skill_update.py","scripts/maa_agent.py","scripts/mcp_server.py"))

    def update(self, *, force=False):
        if not self.repo.is_dir():
            return self.result("not_installed")
        self.safe_root()
        with _lease(self.root / "sync.lock") as acquired:
            if not acquired:
                return self.result("busy")
            previous = self.previous()
            recent = not force and 0 <= self.now() - previous.get("checked_at", -DAY) < DAY
            pending = (recent and previous.get("state") in ("busy", "native_in_use") and
                       previous.get("candidate") and self.now() >= previous.get("retry_after", 0))
            if recent and not pending:
                return self.result("cached", last_state=previous.get("state"))
            with _lease(self.root / "execution.lock") as idle:
                if not idle or self.busy():
                    return self.result("busy")
            try:
                old = self.verify()
            except (OSError, UpdateError, subprocess.TimeoutExpired):
                return self.record("foreign")
            if self._dirty():
                return self.record("dirty", revision=old)
            # Record the attempt before network I/O, including network failure.
            checked = previous["checked_at"] if pending else self.now()
            if not pending:
                self.record("checking", checked, revision=old)
                try:
                    # A GitHub redirect can disappear if the old name is reused.
                    # Only rewrite the exact former URL on a verified checkout.
                    if self.remote == REMOTE and self.readgit("remote", "get-url", "--all", "origin") == LEGACY_REMOTE:
                        self.git("remote", "set-url", "origin", REMOTE)
                    self.git("fetch","--no-tags","--no-recurse-submodules","origin",
                             "refs/heads/main:refs/remotes/origin/main",timeout=12)
                except (OSError, UpdateError, subprocess.TimeoutExpired):
                    return self.record("offline", checked, revision=old)
            candidate = self.readgit("rev-parse", "refs/remotes/origin/main^{commit}")
            if pending and (old != previous.get("revision") or candidate != previous.get("candidate")):
                return self.record("changed", checked, revision=old)
            if candidate == old:
                return self.record("current", checked, revision=old)
            if self.git("merge-base","--is-ancestor",old,candidate,check=False).returncode:
                return self.record("diverged", checked, revision=old)
            for f in ("SKILL.md","scripts/maa_skill_update.py","scripts/maa_agent.py","scripts/mcp_server.py"):
                if self.git("cat-file","-e",candidate+":"+SKILL+"/"+f,check=False).returncode:
                    return self.record("foreign", checked, revision=old)
            changed = self.git("diff","--name-only","-z",old,candidate).stdout.decode("utf-8").split("\0")
            native = any(f.startswith(BRIDGE) and not f.lower().endswith((".md",".cmd")) for f in changed)
            mac = any(f.startswith(SKILL+"/bridge/macos/") for f in changed)
            with tempfile.TemporaryDirectory(dir=self.root) as temp:
                stage = Path(temp)
                binary = self.repo / DLL
                need_dll = native and binary.exists()
                if need_dll:
                    if (binary.resolve() != binary or self.git("ls-files", "--", DLL, BUILT_DLL).stdout
                            or self.git("ls-tree",candidate,"--",DLL,BUILT_DLL).stdout):
                        return self.record("foreign",checked,revision=old)
                    try:
                        self._build_revision(candidate, stage)
                        shutil.copyfile(binary, stage / "previous.dll")
                    except (OSError, UpdateError, subprocess.TimeoutExpired, zipfile.BadZipFile):
                        return self.record("build_failed", checked, revision=old)
                with _lease(self.root / "execution.lock") as idle:
                    if not idle or self.busy():
                        return self.record("busy", checked, revision=old, candidate=candidate)
                    if self.verify() != old or self._dirty(refresh=True):
                        return self.record("dirty", checked, revision=old)
                    if native and (binary.exists() != need_dll or
                                   (need_dll and not filecmp.cmp(binary, stage / "previous.dll", shallow=False))):
                        return self.record("dirty", checked, revision=old)
                    promotion = (_promote_native(stage / "out/MaaGuiBridge.dll",
                                                 [binary, self.repo / BUILT_DLL], stage)
                                 if need_dll else contextlib.nullcontext())
                    try:
                        with promotion:
                            try:
                                self.git("merge","--ff-only","--no-edit","--no-overwrite-ignore",candidate)
                            except (OSError, subprocess.TimeoutExpired) as exc:
                                raise UpdateError("Git 快进失败") from exc
                    except UpdateError:
                        return self.record("apply_failed", checked, revision=old)
                    except OSError:
                        return self.record("native_in_use", checked, revision=old,
                                           candidate=candidate, retry_after=self.now()+300)
                return self.record("updated", checked, previous_revision=old, revision=candidate,
                                   windows_bridge_changed=native, mac_bridge_changed=mac)


def bootstrap(*, busy=None):
    """No network or writes for source copies. Network failures retain this checkout."""
    if not is_managed():
        return {"ok": True, "state": "unmanaged"}
    try:
        manager = ManagedInstall(busy=_busy if busy is None else busy)
        result = manager.update()
        if result["state"] in {"cached", "current", "updated", "offline"}:
            try:
                cli = manager.provision_cli(once=True)
                if cli is not None:
                    result["cli"] = cli
                    if cli["state"] != "installed":
                        result["ok"] = False
            except (OSError, ValueError, UpdateError, subprocess.TimeoutExpired):
                pass  # A missing launcher must never prevent an existing task.
        return result
    except (OSError, ValueError, UpdateError, subprocess.TimeoutExpired):
        return {"ok": False, "state": "error"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    install = commands.add_parser("install", description=(
        "Windows uses the prebuilt AA# EXE. Read INSTALL.md at the repository root."
        if sys.platform == "win32" else None))
    install.add_argument("--target", help="Host skill directory to link to the managed copy")
    install.add_argument("--bin-dir", help="Absolute directory for the aa# command (default: a user bin directory)")
    install.add_argument("--app", help="Verified MAA executable or bridge .app to bind for this user")
    install.add_argument("--dotnet", help=argparse.SUPPRESS)
    install.add_argument("--build-windows", action="store_true", help=argparse.SUPPRESS)
    commands.add_parser("auto", help="Run the normal daily check only from a managed installation")
    commands.add_parser("status", help="Offline status of the managed copy")
    commands.add_parser("update", help="Check now, regardless of the daily interval")
    args = parser.parse_args()
    if args.command == "install" and sys.platform == "win32":
        # Cached instructions can still direct agents to this legacy entry point.
        # Stop before cloning, binding another MAA, invoking dotnet or changing the host.
        guide = Path(__file__).resolve().parents[2] / "INSTALL.md"
        print(json.dumps({
            "ok": False, "state": "windows_installer_required", "code": "USE_WINDOWS_INSTALLER",
            "next_action": "read_install_guide",
            "guide": str(guide) if guide.is_file() else "https://init.aasharp.io/?guide=windows-exe-3",
            "message": "Stop this legacy source install. Follow the current INSTALL.md to verify and open "
                       "the prebuilt Windows EXE. No compilation, SDK, Git, Python or existing MAA required.",
        }))
        return 1
    try:
        manager = ManagedInstall()
        if args.command == "auto":
            result = bootstrap()
        elif args.command == "install":
            if args.build_windows:
                raise UpdateError("--build-windows 已停用，Windows 使用官方 EXE")
            result = manager.install()
            if result["state"] == "installed":
                if args.dotnet:
                    result["dotnet"] = manager.remember_sdk(args.dotnet)
                from maa_install_binding import bind_for_install
                result["app_registration"] = bind_for_install(args.app)
                if args.target:
                    from maa_install_link import link_skill
                    result["host_link"] = str(link_skill(Path(result["skill_path"]), Path(args.target).expanduser()))
                result["cli"] = manager.provision_cli(args.bin_dir, bundle=False)
                if result["cli"]["state"] != "installed":
                    result["ok"] = False
        elif args.command == "status":
            result = manager.status()
        else:
            result = manager.update(force=True)
            if result["state"] in {"current", "updated"}:
                cli = manager.provision_cli(refresh=True)
                if cli is not None:
                    result["cli"] = cli
                    if cli["state"] != "installed":
                        result["ok"] = False
    except (OSError, ValueError, UpdateError, subprocess.TimeoutExpired) as e:
        result = {"ok": False, "state": "error", "error": str(e)}
    print(json.dumps(result, ensure_ascii=True))
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
