"""Opt-in Apple test: MAA_MAC_INTEGRATION=1 python3 tests/test_macos_bridge.py.

Builds the same pinned GUI in a temporary directory with a test main. ViewModel,
profile storage and IPC are real. Replace the device boundary with deterministic
callbacks before running the executable. No emulator or installed GUI is used.
MAA_MAC_RUNTIME_ZIP may point to a cached official v6.23.3 universal runtime.
"""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch
import uuid

SKILL = Path(__file__).resolve().parents[1] / 'maa-arknights-assistant'
MAC = SKILL / 'bridge/macos'


class MacWindowTitle(unittest.TestCase):
    def test_only_rename_main_scene_on_clean_or_existing_bridge(self):
        spec = importlib.util.spec_from_file_location("mac_patcher", MAC / "apply.py")
        patcher = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(patcher)
        source = ('    var body: some Scene {\n        WindowGroup {\n            ContentView()\n'
                  '        }\n        Settings { Preferences() }\n    }\n')
        wanted = source.replace('WindowGroup {', 'WindowGroup("MAA with AA#") {')
        with patch.dict(patcher.HASHES, {patcher.APP: hashlib.sha256(source.encode()).hexdigest()}):
            self.assertEqual(patcher.brand_window(source), wanted)
            self.assertEqual(patcher.brand_window(wanted), wanted)
            with self.assertRaises(ValueError):
                patcher.brand_window(source.replace('WindowGroup {', 'WindowGroup("Custom") {'))


MAIN = r'''
@main struct IsolatedGUI {
    @MainActor static func main() async throws {
        let root = URL(fileURLWithPath: ProcessInfo.processInfo.environment["MAA_TEST_TEMP"]!)
        let model = MAAViewModel()
        model.tasks = [DailyTask(config: StartupConfiguration()), DailyTask(config: FightConfiguration()),
                       DailyTask(config: MallConfiguration()), DailyTask(config: InfrastConfiguration()),
                       DailyTask(config: AwardConfiguration())]
        MaaGUIBridge.shared.attach(model)
        for _ in 0..<900 {
            try await Task.sleep(for: .milliseconds(100))
            if FileManager.default.fileExists(atPath: root.appendingPathComponent("exit").path) { break }
        }
        UserDefaults.standard.removePersistentDomain(forName: Bundle.main.bundleIdentifier!)
    }
}
'''

FAKE_DEVICE = r'''
        let testRoot = Self.userDirectory
        let outcome = try String(contentsOf: testRoot.appendingPathComponent("outcome"), encoding: .utf8)
        taskIDMap.removeAll()
        var ids = [Int32]()
        var selected = [String]()
        for (i, row) in tasks.enumerated() {
            let id = Int32(i + 1)
            ids.append(id)
            taskIDMap[id] = row.id
            if case .startup(let c) = row.task {
                selected.append("StartUp=" + c.account_name)
                if !c.account_name.isEmpty { MaaGUIBridge.shared.switched(to: c.account_name) }
            } else if case .fight(let c) = row.task {
                selected.append("Fight=" + c.stage)
            }
            if outcome != "missing" { MaaGUIBridge.shared.chain(id, success: outcome != "failed") }
        }
        try JSONEncoder().encode(selected).write(to: testRoot.appendingPathComponent("selection.json"))
        MaaGUIBridge.shared.finished(ids, model: self)
    }

'''


def inject(gui):
    src = gui / "MeoAsstMac"
    main = src / "MeoAsstMacApp.swift"
    original = main.read_text()
    assert original.count("@main\nstruct MeoAsstMacApp: App") == 1
    main.write_text(original.replace("@main\nstruct MeoAsstMacApp: App", "struct MeoAsstMacApp: App") + MAIN)
    model = src / "Model/MAAViewModel.swift"
    data = model.read_text().replace(
        'FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!',
        'URL(fileURLWithPath: ProcessInfo.processInfo.environment["MAA_TEST_TEMP"]!)')
    assert 'URL(fileURLWithPath: ProcessInfo.processInfo.environment["MAA_TEST_TEMP"]!)' in data
    data = data.replace('tasks = try migrateLegacyConfigurations()', 'tasks = []')
    data = data.replace('        initScheduledDailyTaskTimer()', '')
    begin = data.index('        try await ensureHandle()', data.index('fileprivate func startTasks('))
    end = data.index('    private func initScheduledDailyTaskTimer()', begin)
    model.write_text(data[:begin] + FAKE_DEVICE + data[end:])


def build_host(root):
    spec = importlib.util.spec_from_file_location("mac_builder", MAC / "build.py")
    builder = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(builder)
    run = subprocess.run
    bundle = "local.maabridge.tests.x" + uuid.uuid4().hex
    runtime = os.getenv("MAA_MAC_RUNTIME_ZIP")
    app = root / 'Test.app'

    def hook(args, **kwargs):
        if args[0] == "xcodebuild" and "-scheme" in args:
            args = args[:-1] + ["CODE_SIGN_ENTITLEMENTS=", "ENABLE_APP_SANDBOX=NO",
                               "PRODUCT_BUNDLE_IDENTIFIER=" + bundle, "build"]
        result = run(args, **kwargs)
        if args[1] == str(MAC / "apply.py"):
            inject(Path(args[2]))
        return result

    with patch.object(builder.subprocess, "run", hook):
        builder.build(root, app, Path(runtime).resolve() if runtime else None)
    identifier = subprocess.check_output(["plutil", "-extract", "CFBundleIdentifier", "raw",
                                          app / "Contents/Info.plist"], text=True).strip()
    if identifier != bundle:
        raise RuntimeError("Refusing to run outside the isolated test bundle")
    return app / 'Contents/MacOS/MAA'


@unittest.skipUnless(sys.platform == 'darwin' and os.getenv("MAA_MAC_INTEGRATION") == "1",
                     "opt-in test requiring macOS, Xcode and upstream downloads")
class NativeGUI(unittest.TestCase):
    def test_model(self):
        with tempfile.TemporaryDirectory() as tmp:
            self.root = root = Path(tmp).resolve()
            host = build_host(root)
            self.bridge = root / 'bridge'
            self.bridge.mkdir(mode=0o700)
            self.env = dict(os.environ, HOME=str(root), CFFIXED_USER_HOME=str(root),
                            MAA_TEST_TEMP=str(root), MAA_BRIDGE_DIR=str(self.bridge))
            self.host = subprocess.Popen([host], env=self.env)
            try:
                self.exercise()
            finally:
                (root / 'exit').touch()
                try:
                    self.assertEqual(self.host.wait(timeout=5), 0)
                except subprocess.TimeoutExpired:
                    self.host.kill()
                    self.host.wait()
                    raise

    def rpc(self, action, ok=True, **kwargs):
        key = kwargs.pop("id", uuid.uuid4().hex)
        obj = dict(id=key, expires=time.time()+10, action=action, pid=self.host.pid)
        obj.update(kwargs)
        tmp = self.bridge / 'tmp'
        tmp.write_text(json.dumps(obj))
        tmp.chmod(0o600)
        tmp.rename(self.bridge / f'request-{key}.json')
        result = self.bridge / f'response-{key}.json'
        for _ in range(200):
            if result.exists():
                break
            self.assertIsNone(self.host.poll())
            time.sleep(.05)
        self.assertEqual(result.stat().st_mode & 0o777, 0o600)
        data = json.loads(result.read_text())
        result.unlink()
        self.assertEqual(data['ok'], ok, data)
        return data

    def exercise(self):
        s = self.rpc("status")
        self.assertTrue(s["idle"] and Path(s["adb"]).is_file())
        self.assertTrue((Path(s["maa_dir"]) / "resource/config.json").is_file())
        names = ['123****4567', '123****7890']
        key = uuid.uuid4().hex
        self.rpc("sync", id=key, accounts=names)
        self.rpc("sync", False, id=key, accounts=['replay'])
        changes = {'Infrast.DormThreshold':35, 'Mall.Shopping':False, 'Fight.StagePlan':['1-7'],
                   'Fight.TimesLimit':3, 'Fight.EnableTimesLimit':True, 'StartUp.AccountName':names[0],
                   'StartUp.AccountSwitchEnabled':True}
        self.rpc("configure", changes=changes)
        self.rpc("configure", False, changes={'Fight.TimesLimit':1,'Mall.Shopping':'true'})
        self.rpc("configure", False, pid=self.host.pid+1, changes=changes)
        self.rpc("configure", False, expires=1, changes=changes)
        self.rpc("start", False, mode='task', task='Fight', overrides={'Fight.StagePlan':['1-7','CE-6']})
        self.rpc("start", False, mode='switch', account='missing')
        for mode, args, selected, result in [
                ("daily", {}, ["StartUp=", "Fight=1-7"], "completed"),
                ("switch", {"account":names[1]}, ["StartUp="+names[1]], "completed"),
                ("remaining", {}, ["Fight=1-7"], "completed"),
                ("task", {"task":"Fight","overrides":{"Fight.StagePlan":["CE-6"]}}, ["Fight=CE-6"], "completed"),
                ("task", {"task":"Fight"}, ["Fight=1-7"], "failed"),
                ("task", {"task":"Fight"}, ["Fight=1-7"], "unverified")]:
            (self.root / 'outcome').write_text('missing' if result=='unverified' else result)
            receipt = self.rpc("start", mode=mode, **args)
            s = self.rpc("status")
            self.assertEqual((s['run']['id'], s['run']['state']), (receipt['id'], result))
            self.assertEqual(json.loads((self.root / 'selection.json').read_text()), selected)
        self.assertEqual(s['accounts'], names)
        actual = {row['type']+'.'+k:v for row in s['tasks'] for k,v in row['settings'].items()}
        self.assertEqual(changes, {k: actual[k] for k in changes})
        profile = self.root / 'DailyTasks/Default.plist'
        subprocess.run(['/usr/bin/plutil','-lint',profile], check=True)
        for action, args in [('status', {}), ('configure', {'changes':{'Infrast.DormThreshold':45}})]:
            data = subprocess.check_output([sys.executable, SKILL / 'scripts/maa_agent.py', action,
                                            json.dumps(args)], env=self.env)
            self.assertTrue(json.loads(data)['ok'])
        self.assertEqual(next(t for t in self.rpc('status')['tasks'] if t['type']=='Infrast')
                         ['settings']['DormThreshold'], 45)


if __name__ == '__main__':
    unittest.main()
