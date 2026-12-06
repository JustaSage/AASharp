"""Expose the verified managed Skill to an Agent Skills host without duplicating it."""
import hashlib
import os
from pathlib import Path
import re
import stat
import uuid

from maa_skill_update import ManagedInstall, SKILL, UpdateError, _lease


BRIDGE = "bridge/windows/"
DLL = BRIDGE + "MaaGuiBridge.dll"
BUILT_DLL = BRIDGE + "bin/Release/net10.0/MaaGuiBridge.dll"
_BUILD = {
    "bin/Release/net10.0/MaaGuiBridge.deps.json", "bin/Release/net10.0/MaaGuiBridge.dll",
    "obj/project.assets.json", "obj/project.nuget.cache",
    *("obj/MaaGuiBridge.csproj.nuget." + part for part in ("dgspec.json", "g.props", "g.targets")),
    *("obj/Release/net10.0/" + part for part in (
        ".NETCoreApp,Version=v10.0.AssemblyAttributes.cs", "MaaGuiBridge.AssemblyInfo.cs",
        "MaaGuiBridge.AssemblyInfoInputs.cache", "MaaGuiBridge.assets.cache",
        "MaaGuiBridge.csproj.CoreCompileInputs.cache", "MaaGuiBridge.csproj.FileListAbsolute.txt",
        "MaaGuiBridge.GeneratedMSBuildEditorConfig.editorconfig", "MaaGuiBridge.GlobalUsings.g.cs",
        "MaaGuiBridge.dll", "ref/MaaGuiBridge.dll", "refint/MaaGuiBridge.dll")),
}
GENERATED = {DLL, *(BRIDGE + x for x in _BUILD)}


def _linklike(path):
    s = path.lstat()
    return stat.S_ISLNK(s.st_mode) or bool(getattr(s, "st_file_attributes", 0) & 0x400)


def _create(source, target):
    if os.name == "nt":
        import _winapi
        _winapi.CreateJunction(str(source), str(target))
    else:
        target.symlink_to(source, target_is_directory=True)


def _blob(data):
    return hashlib.sha1(b"blob " + str(len(data)).encode() + b"\0" + data).hexdigest()


def _inventory(target):
    files, dirs, generated = {}, set(), set()
    def fail(err):
        raise err
    for parent, children, leaves in os.walk(target, onerror=fail, followlinks=False):
        for name in children + leaves:
            p = Path(parent) / name
            rel = p.relative_to(target).as_posix()
            if _linklike(p) or name.lower().endswith(".app") or name.lower() == ".git":
                raise ValueError("现有 Skill 含链接、应用或 Git 目录，已保留原安装")
            if name in children:
                dirs.add(rel)
                continue
            if not p.is_file():
                raise ValueError("现有 Skill 含特殊文件，已保留原安装")
            if (rel in GENERATED
                    or re.fullmatch(r"(?:.*/)?__pycache__/\w+\.cpython-\d+(?:\.opt-\d+)?\.pyc", rel)):
                generated.add(rel)
            else:
                if p.stat().st_size > 16 * 1024 * 1024:
                    raise ValueError("现有 Skill 含未识别的大文件，已保留原安装")
                data = p.read_bytes()
                digests = {_blob(data)}
                if b"\0" not in data and b"\r\n" in data:
                    digests.add(_blob(data.replace(b"\r\n", b"\n")))
                executable = bool(p.stat().st_mode & 0o111)
                files[rel] = (digests, executable)
    allowed_dirs = {str(p.as_posix()) for f in files.keys() | generated for p in Path(f).parents}
    if dirs - allowed_dirs:
        raise ValueError("现有 Skill 含未识别的目录，已保留原安装")
    return files, generated


def _official_copy(manager, target):
    files, generated = _inventory(target)
    # Accept Windows checkout line endings and source from an older official
    # release. Local branches, tags and commits outside origin/main are excluded.
    history = manager.readgit("log", "--format=%T", "--first-parent", "refs/remotes/origin/main",
                              "--", SKILL).splitlines()
    for tree in dict.fromkeys(history):
        result = manager.git("ls-tree", "-rz", tree + ":" + SKILL, check=False)
        if result.returncode:
            continue
        tracked = {}
        for item in result.stdout.rstrip(b"\0").split(b"\0") if result.stdout else ():
            header, path = item.split(b"\t", 1)
            mode, kind, oid = header.split()
            if mode not in (b"100644", b"100755") or kind != b"blob":
                break
            tracked[path.decode("utf-8")] = (oid.decode("ascii"), mode == b"100755")
        else:
            if (files.keys() == tracked.keys() and
                    all(oid in files[p][0] and (os.name == "nt" or executable == files[p][1])
                        for p,(oid,executable) in tracked.items())):
                for cache in generated - GENERATED:
                    parent, name = cache.rsplit("__pycache__/", 1)
                    if parent + name.split(".cpython-", 1)[0] + ".py" not in tracked:
                        raise ValueError("现有 Skill 含未识别的 Python 缓存，已保留原安装")
                return generated
    raise ValueError("现有 Skill 含本地修改或来源不明，已保留。可并行使用托管目录的 MCP 入口")


def _native_ready(source):
    dll, built = source/DLL, source/BUILT_DLL
    for p in (dll, built):
        if not p.is_file() or p.resolve() != p or p.stat().st_size > 16 * 1024 * 1024:
            break
    else:
        data = dll.read_bytes()
        if data.startswith(b"MZ") and data == built.read_bytes():
            return
    raise ValueError("托管 DLL 缺少可核对的 Release 产物。请在托管目录构建并复制 DLL 后重试，原安装已保留")


def _backup_dir(target):
    base = target.parent.parent / ".maa-skill-backups"
    if base.resolve() != base:
        raise ValueError("备份位置已重定向，未移动旧安装")
    base.mkdir(mode=0o700, exist_ok=True)
    if base.stat().st_dev != target.stat().st_dev:
        raise ValueError("无法在宿主技能目录以外同卷保留备份，原安装已保留")
    return base / (SKILL + "-" + uuid.uuid4().hex)


def link_skill(source: Path, target: Path) -> Path:
    manager = ManagedInstall()
    source, target = Path(source), Path(target)
    if (not source.is_absolute() or source != manager.skill or source.resolve() != source or
            not target.is_absolute() or target.name != SKILL or ".." in target.parts or
            target.parent.resolve() != target.parent or target.parent == Path(target.anchor) or
            target.is_relative_to(manager.root) or source.is_relative_to(target)):
        raise ValueError("需要可信托管目录和宿主中名为 maa-arknights-assistant 的绝对目标路径")
    with _lease(manager.root/"sync.lock", wait=10) as held:
        if not held:
            raise UpdateError("托管安装正在更新，请稍后再接入宿主")
        revision = manager.verify()
        if (manager.git("merge-base", "--is-ancestor", revision, "refs/remotes/origin/main",check=False).returncode
                or manager.git("diff", "--quiet", "HEAD", "--", SKILL, check=False).returncode
                or manager.git("ls-files", "--others", "--exclude-standard", "--", SKILL).stdout
                or not (source/"SKILL.md").is_file()):
            raise ValueError("托管目录含未知提交或本地修改，未接入宿主")
        if os.path.lexists(target) and _linklike(target):
            if target.is_dir() and target.resolve() == source:
                return target
            raise ValueError("宿主已有指向其他位置的链接，未替换")
        target.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        if not os.path.lexists(target):
            _create(source,target)
            return target
        if not target.is_dir() or not (target/"SKILL.md").is_file():
            raise ValueError("宿主目标已存在且不是可核对的 Skill，未替换")
        if manager.busy():
            raise ValueError("MAA 有正在运行的工作流，旧安装未移动")
        if DLL in _official_copy(manager,target):
            _native_ready(source)
        backup = _backup_dir(target)
        # Create and verify the junction first. If access or symlink privileges
        # are insufficient, the actual host path never changes.
        staged = backup.with_name(backup.name + "-new")
        _create(source,staged)
        try:
            if staged.resolve() != source:
                raise OSError("无法确认宿主链接目标")
            try:
                target.rename(backup)
            except OSError as e:
                raise OSError("旧安装目录仍被占用或无法移动，原安装已保留") from e
            try:
                # Both operations fail if another actor took the freed name.
                # os.rename(staged, target) on POSIX could replace that actor's link.
                _create(source,target)
            except OSError as e:
                if os.path.lexists(target):
                    raise OSError(f"宿主路径已被占用，旧安装完整保存在 {backup}") from e
                try:
                    backup.rename(target)
                except OSError as restore:
                    raise OSError(f"无法复原宿主目录，旧安装完整保存在 {backup}") from restore
                raise
        finally:
            if os.path.lexists(staged) and _linklike(staged):
                staged.rmdir() if os.name == "nt" else staged.unlink()
        return target
