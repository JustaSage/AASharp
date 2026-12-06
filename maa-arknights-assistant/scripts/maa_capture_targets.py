"""Compare the registered Windows MAA with copies running in this desktop session."""
import json
import os
from pathlib import Path
import subprocess
import sys

from maa_app_path import get_app_path
from maa_capture import capture_diagnostic

CONNECTION_DOC = "https://docs.maa.plus/zh-cn/manual/connection.html#mumu-截图增强模式"
KEEPALIVE_SOURCE = ("https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/"
                    "v6.23.3/src/MaaWpfGui/Main/AsstProxy.cs#L1178-L1194")
GUIDANCE = ("MuMu 12 开启应用保活时，核对同一实例的 MuMu 截图增强、安装目录和 MuMu 触控增强。"
            "截图选中 MumuExtras、触控模式 MumuExtras、输入 ready 和实际游戏画面应分别验证。"
            "deferred 表示等待游戏渲染。MuMuManager 的 6.x 版本号不能用来判断是旧版 MuMu 6。")


def findings(capture):
    """Interpret independent pieces of evidence; never infer a game's screen from its method."""
    settings = capture.get("settings", {})
    notes = []
    if capture.get("app_keep_alive") is True and settings.get("connection_preset") == "MuMuEmulator12":
        if settings.get("touch_mode") not in (None, "MumuExtras"):
            notes.append("当前实例开启保活，但配置仍为普通触控。v6.23.3 在检测到这个组合时会停止。")
        elif capture.get("input_status") in ("unavailable", "fallback_minitouch"):
            notes.append("保活开启，本次连接的增强触控未就绪，不能确认可操作游戏。")
    if capture.get("input_status") == "deferred":
        notes.append("本次连接还在等待游戏渲染，当前不能判定触控不受支持。")
    if capture.get("display_target") == "fallback":
        notes.append("MAA 未命中游戏显示屏，预览可能为桌面。确认游戏正在目标实例运行，然后用原生截图测试核对画面。")
    if settings.get("mumu_extras_enabled") is True and capture.get("state") == "adb_selected":
        notes.append("保存的截图增强已开启，但本次记录选中了 ADB。请核对安装路径、实例和本轮日志。")
    return notes


def running_windows():
    # Query the current session only. The caller cannot supply a process name,
    # executable, command, or a path to read through this diagnostic.
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    command = ("[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);"
               "$s=(Get-Process -Id $PID).SessionId;"
               "ConvertTo-Json -Compress -InputObject @(Get-Process -Name MAA -ErrorAction SilentlyContinue | "
               "Where-Object {$_.SessionId -eq $s} | Select-Object Id,Path)")
    rows = json.loads(subprocess.check_output([str(shell), "-NoProfile", "-NonInteractive", "-Command", command],
                      stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=8,
                      creationflags=subprocess.CREATE_NO_WINDOW).decode("utf-8-sig"))
    return [(row["Id"], Path(row["Path"]) if row.get("Path") else None) for row in rows]


def capture_report():
    if sys.platform != "win32":
        return {"ok": True, "state": "unsupported", "installations": []}
    try:
        shared = get_app_path()
        registration = "valid" if shared else "unset"
    except (ValueError, OSError):
        shared, registration = None, "unavailable"
    known = {}
    if shared:
        known[shared] = []
    enumerated = True
    try:
        for pid, exe in running_windows():
            if exe is None:
                enumerated = False
                continue
            if type(pid) is not int or pid <= 0 or not exe.is_absolute() or exe.name.lower() != "maa.exe":
                continue
            exe = exe.resolve()
            if exe.is_file() and (exe.parent / "MAA.dll").is_file():
                known.setdefault(exe, []).append(pid)
    except (ValueError, OSError, subprocess.SubprocessError):
        enumerated = False
    installs = []
    for exe, pids in known.items():
        for pid in pids or [None]:
            cap = capture_diagnostic({"platform": "windows", "maa_dir": str(exe.parent), "pid": pid})
            installs.append({"app": str(exe), "registered": exe == shared if registration != "unavailable" else None,
                             "running": True if pid is not None else False if enumerated else None,
                             "pid": pid, "capture": cap, "findings": findings(cap)})
    return {"ok": True, "registration": registration, "running_scan": "complete" if enumerated else "unavailable",
            "installations": installs, "guidance": GUIDANCE, "sources": [CONNECTION_DOC, KEEPALIVE_SOURCE]}
