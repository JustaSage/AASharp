# SPDX-License-Identifier: CC0-1.0
"""Install per-user AA# launchers without changing PATH or shell profiles."""
import importlib.util
import io
import os
from pathlib import Path
import shlex
import shutil
import sys
import sysconfig
import zipfile


def _windows_exe(stub):
    """Use the console launcher bundled with the user's Python/pip, offline."""
    filename = {"win-amd64": "t64.exe", "win-arm64": "t64-arm.exe", "win32": "t32.exe"}.get(
        sysconfig.get_platform())
    if not filename:
        return None
    member = "pip/_vendor/distlib/" + filename
    launcher = None
    pip = importlib.util.find_spec("pip")
    if pip and pip.origin:
        candidate = Path(pip.origin).parent.parent / member
        if candidate.is_file():
            launcher = candidate.read_bytes()
    if launcher is None:
        # The official installer also bundles the pip wheel for offline use
        # when pip itself was not selected during setup.
        wheels = Path(sysconfig.get_path("stdlib")) / "ensurepip/_bundled"
        for wheel in wheels.glob("pip-*.whl"):
            with zipfile.ZipFile(wheel) as archive:
                if member in archive.namelist():
                    launcher = archive.read(member)
                    break
    if not launcher:
        return None
    zipapp = io.BytesIO()
    with zipfile.ZipFile(zipapp, "w") as archive:
        archive.writestr(zipfile.ZipInfo("__main__.py"), stub)
    return launcher + f'#!"{sys.executable}"\n'.encode("utf-8") + zipapp.getvalue()


def install_cli(skill, bin_dir=None):
    home = Path.home()
    path_dirs = [Path(p).resolve() for p in os.get_exec_path() if p and Path(p).is_absolute()]
    if bin_dir is None:
        candidates = (home / ".local/bin", home / "bin")
        bin_dir = next((p for p in candidates if p.resolve() in path_dirs), candidates[0])
    else:
        bin_dir = Path(bin_dir).expanduser()
        if not bin_dir.is_absolute():
            raise ValueError("--bin-dir 需要绝对路径")
    folder = bin_dir.resolve()
    script = Path(skill).resolve() / "scripts/maa_agent.py"
    if not script.is_file():
        raise ValueError("没有找到 AA# 的命令入口")
    if os.name == "nt":
        python_stub = (
            "#!/usr/bin/env python\n"
            "import runpy, sys\n"
            "from pathlib import Path\n"
            f"script = Path({ascii(str(script))})\n"
            "sys.dont_write_bytecode = True\n"
            "sys.path[0] = str(script.parent)\n"
            "runpy.run_path(str(script), run_name='__main__')\n"
        )
        exe = _windows_exe(python_stub)
        if exe:
            command = folder / "aa#.exe"
            files = {command: exe}
        else:
            # A minimal Python install without pip or its bundled wheel can
            # still expose the CLI; complex JSON can be passed via stdin.
            command = folder / "aa#.cmd"
            cmd = ('@echo off\r\nsetlocal DisableDelayedExpansion\r\n'
                   'where.exe py.exe >nul 2>nul\r\nif errorlevel 1 goto python\r\n'
                   'py -3 -B "%~dp0aa#" %*\r\nexit /b %errorlevel%\r\n'
                   ':python\r\npython -B "%~dp0aa#" %*\r\nexit /b %errorlevel%\r\n')
            files = {folder / "aa#": python_stub.encode("ascii"), command: cmd.encode("ascii")}
    else:
        command = folder / "aa#"
        cmd = f'#!/bin/sh\nexec {shlex.quote(sys.executable)} -B {shlex.quote(str(script))} "$@"\n'
        files = {command: os.fsencode(cmd)}
    info = {"name": "aa#", "path": str(command), "bin_dir": str(folder)}

    # Preflight all names first. Exclusive creation protects a file created
    # concurrently, including when this directory already belongs to the user.
    folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    for target, content in files.items():
        if os.path.lexists(target) and (target.is_symlink() or not target.is_file()
                                      or target.stat().st_size != len(content) or target.read_bytes() != content):
            return {**info, "state": "conflict", "on_path": False,
                    "hint": f"已保留现有文件 {target}。用 --bin-dir 选择其他用户命令目录。"}
    for target, content in files.items():
        if not target.exists():
            with target.open("xb") as f:
                f.write(content)
        if target.name == "aa#" and not os.access(target, os.X_OK):
            target.chmod(target.stat().st_mode | 0o100)

    # shutil.which("aa#") also probes the current directory on Windows. An
    # installer invoked from the source tree must report the actual PATH.
    found = next((hit for d in path_dirs if (hit := shutil.which(str(d / "aa#")))), None)
    on_path = bool(found and Path(found).resolve() in files and folder in path_dirs)
    result = {**info, "state": "installed", "on_path": on_path}
    if command.name == "aa#.exe":
        # A sidecar keeps previously generated executables byte-identical,
        # including one currently in use. Never replace the user's files.
        notice = Path(__file__).resolve().parents[1] / "references/notices/SimpleLauncher.txt"
        sidecar = folder / "aa#.exe.LICENSE.txt"
        content = notice.read_bytes()
        result["launcher_license"] = str(notice)
        try:
            if not os.path.lexists(sidecar):
                with sidecar.open("xb") as out:
                    out.write(content)
            if (not sidecar.is_symlink() and sidecar.is_file() and
                    sidecar.stat().st_size == len(content) and sidecar.read_bytes() == content):
                result["launcher_license"] = str(sidecar)
        except OSError:
            pass  # The Skill already contains the identical notice.
    if not on_path:
        result["hint"] = (f"当前 PATH 优先命中 {found}。" if found else "") + (
            f"可直接运行 {command}，或将 {folder} 加入用户 PATH 并重新打开终端。")
    return result
