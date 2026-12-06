#!/usr/bin/env python3
"""Apply the local bridge to a disposable MaaMacGui source checkout, never to an installed app."""
import argparse
import hashlib
import os
from pathlib import Path
import tempfile

ROOT = Path(__file__).resolve().parent
MODEL = "Model/MAAViewModel.swift"
EVENTS = "Core/MaaMessage.swift"
VIEW = "Navigation/ContentView.swift"
APP = "MeoAsstMacApp.swift"
WINDOW = "        WindowGroup {"
BRANDED_WINDOW = '        WindowGroup("MAA with AA#") {'
HASHES = {
    MODEL: "cc91ba84d073c050540018a8b9cf05a4d475b3db6d707b0fb631be78f4d76d00",
    EVENTS: "6b8bb3f0cd63d17c007eb734732a672dc4a94b3dafce207ebd4e189a88cff0bf",
    VIEW: "62b9effd90242265ba56125936ba672397835be5ac9ca4e90350b7ead647cf92",
    APP: "5155f985260c761da0879d14f91493f55f3bde8fff48fcc3218b3c721459917a",
}


def replace_once(text, original, patched):
    if text.count(original) != 1:
        raise ValueError("MaaMacGui source does not match the expected anchor: " + original)
    return text.replace(original, patched, 1)


def brand_window(source):
    # The pinned GUI has one untitled WindowGroup and no menu-bar status item.
    # Keep the Settings scene, bundle name, identifier and preferences unchanged.
    clean = source.replace(BRANDED_WINDOW, WINDOW, 1)
    if hashlib.sha256(clean.encode()).hexdigest() != HASHES[APP]:
        raise ValueError(f"{APP} 与 v6.23.3 子模块 55ebcaf0 不匹配，请使用干净的兼容源码")
    return replace_once(clean, WINDOW, BRANDED_WINDOW)


def transform(sources):
    model = sources[MODEL]
    model = replace_once(model, "    func tryStartTasks() async {", """    func tryStartTasks() async {
        guard status == .idle, !MaaGUIBridge.shared.active else { return }""")
    model = replace_once(model, "    private func startTasks() async throws {", """    fileprivate func startTasks(bridgeSelection: [DailyTask]? = nil) async throws {
        // Keep per-run filters separate from the user's persisted enable flags.
        var tasks = bridgeSelection ?? self.tasks""")
    model = replace_once(model, "        try await ensureHandle()\n\n        for task in tasks {",
                         """        if bridgeSelection == nil { self.tasks = tasks }
        try await ensureHandle()
        do {
        if bridgeSelection != nil { try Task.checkCancellation() }

        for task in tasks {""")
    model = replace_once(model, "        try await handle?.start()\n        logStore?.taskStartTime = .now\n\n        status = .busy",
                         """        if bridgeSelection != nil { try Task.checkCancellation() }
        try await handle?.start()
        } catch {
            // Do not leave part of a failed selection queued for the next GUI run.
            if bridgeSelection != nil { try? await handle?.stop() }
            throw error
        }
        logStore?.taskStartTime = .now

        if status == .pending { status = .busy }""")
    model = replace_once(model, "    func stop() async throws {", """    func stop() async throws {
        MaaGUIBridge.shared.userStopped()""")
    model += "\n" + (ROOT / "MaaGUIBridge.swift").read_text(encoding="utf-8")
    view = replace_once(sources[VIEW], "                try await viewModel.initialize()",
                        """                try await viewModel.initialize()
                MaaGUIBridge.shared.attach(viewModel)""")
    events = replace_once(sources[EVENTS], "            for id in ids {\n                guard let task = dailyTask(coreID: id) else {",
                          """            MaaGUIBridge.shared.finished(ids, model: self)
            for id in ids {
                guard let task = dailyTask(coreID: id) else {""")
    events = replace_once(events, "        if message.code == .TaskChainStopped {\n            resetStatus()",
                          """        if message.code == .TaskChainStopped {
            MaaGUIBridge.shared.userStopped()
            resetStatus()""")
    events = replace_once(events, '        if info.taskchain == "CloseDown" {',
                          """        if message.code == .TaskChainError {
            MaaGUIBridge.shared.chain(info.taskid, success: false)
        } else if message.code == .TaskChainCompleted {
            MaaGUIBridge.shared.chain(info.taskid, success: true)
        }
        if info.taskchain == "CloseDown" {""")
    events = replace_once(events, "            logTrace(.accountSwitch(to: accountName))",
                          """            MaaGUIBridge.shared.switched(to: accountName)
            logTrace(.accountSwitch(to: accountName))""")
    return {MODEL: model, EVENTS: events, VIEW: view}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkout", type=Path, help="MAA v6.23.3 或其 src/MaaMacGui 子模块目录")
    parser.add_argument("--check", action="store_true", help="只对比源码并检查补丁是否可用")
    args = parser.parse_args()
    gui = args.checkout.expanduser().resolve()
    if (gui / "src/MaaMacGui").is_dir():
        gui /= "src/MaaMacGui"
    src = gui / "MeoAsstMac"
    if not (gui / "MeoAsstMac.xcodeproj/project.pbxproj").is_file():
        parser.error("请传入已初始化子模块的 MaaMacGui 源码目录")
    original = {name: (src / name).read_text(encoding="utf-8") for name in HASHES}
    try:
        app = brand_window(original[APP])
    except ValueError as exc:
        parser.error(str(exc))
    bridge_files = (MODEL, EVENTS, VIEW)
    if all("MaaGUIBridge.shared" in original[name] for name in bridge_files) and original[MODEL].endswith(
            (ROOT / "MaaGUIBridge.swift").read_text(encoding="utf-8")):
        # An older bridged checkout may only need the window title.
        updated = {}
    else:
        for name in bridge_files:
            if hashlib.sha256(original[name].encode()).hexdigest() != HASHES[name]:
                parser.error(f"{name} 与 v6.23.3 子模块 55ebcaf0 不匹配，请使用干净的兼容源码")
        updated = transform(original)
    if original[APP] != app:
        updated[APP] = app
    if not updated:
        print("MaaGUIBridge 已接入")
        return
    if not args.check:
        temps = {}
        try:
            for name, text in updated.items():
                target = src / name
                with tempfile.NamedTemporaryFile("w", dir=target.parent, encoding="utf-8", delete=False) as f:
                    temps[target] = Path(f.name)
                    f.write(text)
                os.chmod(temps[target], target.stat().st_mode & 0o777)
            for target, tmp in temps.items():
                os.replace(tmp, target)
        finally:
            for tmp in temps.values():
                tmp.unlink(missing_ok=True)
    print("已核对窗口标题和桥接源码" if args.check else "MaaGUIBridge 已写入 MaaMacGui 源码，尚需构建")


if __name__ == "__main__":
    main()
