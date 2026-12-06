"""User path registration contracts. No test writes the user's actual variable."""
import contextlib
import io
import json
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import unittest
from unittest import mock
import uuid

SCRIPTS = Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"
sys.path.insert(0, str(SCRIPTS))
import maa_app_path as app


class SharedPathTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        patch = mock.patch.dict(os.environ)
        patch.start()
        self.addCleanup(patch.stop)

    def bundle(self, name, marker=True):
        path = self.root / (name + ".app")
        contents = path / "Contents"
        (contents / "MacOS").mkdir(parents=True)
        (contents / "Frameworks").mkdir()
        (contents / "Frameworks/libMaaCore.dylib").touch()
        with (contents / "Info.plist").open("wb") as f:
            plistlib.dump({"CFBundleIdentifier": "com.hguandl.MeoAsstMac", "CFBundleExecutable": "MAA"}, f)
        exe = contents / "MacOS/MAA"
        exe.write_bytes(b"fixture")
        exe.chmod(0o700)
        if marker:
            (exe.parent / "MAA.debug.dylib").write_bytes(b"testing-MaaGUIBridge-marker")
        return path

    def store(self):
        store = app.UserPathStore(home=self.root / "test user", platform="darwin")
        store.notify = mock.Mock()
        return store

    def test_unset_neither_creates_files_nor_adopts_inherited_value(self):
        store = self.store()
        os.environ[app.VARIABLE] = str(self.bundle("Stale"))
        self.assertIsNone(app.get_app_path(store=store))
        self.assertNotIn(app.VARIABLE, os.environ)
        self.assertFalse(store.plist.parent.exists())
        self.assertFalse(store.lock_dir.exists())
        unsupported = app.UserPathStore(home=self.root, platform="linux")
        self.assertIsNone(app.get_app_path(store=unsupported))
        with self.assertRaises(ValueError):
            app.register_app_path(str(self.root / "MAA"), store=unsupported)

    def test_validate_targets_before_registering(self):
        exe = self.root / "MAA.exe"
        exe.touch()
        with self.assertRaises(ValueError):
            app.validate_app_path(exe, "win32")
        (self.root / "MAA.dll").touch()
        self.assertEqual(app.validate_app_path(exe, "win32"), exe)
        for value in (self.root, Path("MAA.exe"), str(exe) + "\n"):
            with self.subTest(value=value), self.assertRaises(ValueError):
                app.validate_app_path(value, "win32")
        store = self.store()
        standard = self.bundle("Official MAA", marker=False)
        with self.assertRaises(ValueError):
            app.register_app_path(standard, store=store)
        self.assertFalse(store.plist.exists())
        self.assertFalse(store.lock_dir.exists())

    def test_mac_private_login_variable_reuse_and_stale_inheritance(self):
        store = self.store()
        path = self.bundle("Renamed 桥接版")
        self.assertEqual(app.register_app_path(path, store=store)["state"], "registered")
        self.assertEqual(app.register_app_path(path, store=store)["state"], "reused")
        store.notify.assert_called_once_with(str(path))
        self.assertEqual(plistlib.loads(store.plist.read_bytes())["ProgramArguments"],
                         ["/bin/launchctl", "setenv", app.VARIABLE, str(path)])
        if os.name != "nt":
            self.assertEqual(store.plist.stat().st_mode & 0o777, 0o600)
        os.environ[app.VARIABLE] = str(self.root / "wrong.app")
        self.assertEqual(app.get_app_path(store=self.store()), path)
        self.assertEqual(os.environ[app.VARIABLE], str(path))

    def test_missing_registered_target_requires_explicit_compare_and_swap(self):
        store = self.store()
        old, new = self.bundle("Old"), self.bundle("New")
        app.register_app_path(old, store=store)
        (old / "Contents/MacOS/MAA").unlink()
        with self.assertRaises(ValueError):
            app.get_app_path(store=store)
        for params in ({}, {"replace": str(self.root / "different")}):
            with self.subTest(params=params), self.assertRaises(ValueError):
                app.register_app_path(new, store=store, **params)
        self.assertEqual(store.read(), str(old))
        self.assertEqual(app.register_app_path(new, replace=str(old), store=store)["state"], "replaced")
        self.assertEqual(app.get_app_path(store=self.store()), new)

    def test_malformed_setting_is_preserved(self):
        store = self.store()
        store.plist.parent.mkdir(parents=True)
        store.plist.write_bytes(b'<?xml version="1.0"?><broken')
        store.plist.chmod(0o600)
        with self.assertRaises(ValueError):
            app.register_app_path(self.bundle("Working"), store=store)
        self.assertTrue(store.plist.read_bytes().endswith(b"<broken"))

    def test_concurrent_installers_compete_for_one_registration(self):
        store = self.store()
        paths = [self.bundle("Left"), self.bundle("Right")]
        script = """
import sys,time
from pathlib import Path
sys.path.insert(0,sys.argv[1])
import maa_app_path as app
home,candidate,gate=map(Path,sys.argv[2:])
store=app.UserPathStore(platform="darwin",home=home)
store.notify=lambda _:time.sleep(.2)
for i in range(300):
    if gate.exists():break
    time.sleep(.01)
try:print(app.register_app_path(candidate,store=store)["state"])
except ValueError:print("conflict")
"""
        gate = self.root / "go"
        procs = [subprocess.Popen([sys.executable, "-B", "-c", script, str(SCRIPTS), str(self.root / "test user"),
                                   str(path), str(gate)], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
                 for path in paths]
        gate.touch()
        try:
            results = [p.communicate(timeout=15) for p in procs]
        finally:
            for p in procs:
                if p.poll() is None:
                    p.kill()
                    p.communicate()
        self.assertCountEqual([out.strip() for out, _ in results], ["registered", "conflict"], results)
        self.assertEqual(app.get_app_path(store=store), paths[[o.strip() for o, _ in results].index("registered")])

    @unittest.skipUnless(os.name == "nt", "Windows registry")
    def test_registry_contract_in_disposable_hkcu_subkey(self):
        import winreg
        # Exercise genuine HKCU reads/writes while redirecting every access
        # away from HKCU\Environment, even on a host with MAA already registered.
        tmpkey = r"Software\maa-skill-test-" + uuid.uuid4().hex
        original_open, original_create = winreg.OpenKey, winreg.CreateKeyEx
        def isolated(method):
            def call(root, key, *args):
                self.assertEqual(root, winreg.HKEY_CURRENT_USER)
                self.assertEqual(key, "Environment")
                return method(root, tmpkey, *args)
            return call
        store = app.UserPathStore(platform="win32", home=self.root)
        store.notify = mock.Mock()
        exe = self.root / "MAA.exe"
        exe.touch()
        (self.root / "MAA.dll").touch()
        try:
            with mock.patch.object(winreg, "OpenKey", isolated(original_open)), \
                 mock.patch.object(winreg, "CreateKeyEx", isolated(original_create)):
                self.assertIsNone(app.get_app_path(store=store))
                self.assertEqual(app.register_app_path(exe, store=store)["state"], "registered")
                os.environ[app.VARIABLE] = "inherited from stale host"
                self.assertEqual(app.get_app_path(store=store), exe)
            with original_open(winreg.HKEY_CURRENT_USER, tmpkey) as k:
                self.assertEqual(winreg.QueryValueEx(k, app.VARIABLE), (str(exe), winreg.REG_SZ))
                self.assertEqual(winreg.QueryInfoKey(k)[1], 1)
        finally:
            try:
                winreg.DeleteKey(winreg.HKEY_CURRENT_USER, tmpkey)
            except FileNotFoundError:
                pass

    def test_cli_get_and_conflict_are_json(self):
        store = self.store()
        first, other = self.bundle("One"), self.bundle("Two")
        for cmd, expected, ok in ((["get"], "unset", True), (["register", str(first)], "registered", True),
                                  (["register", str(first)], "reused", True), (["register", str(other)], None, False)):
            with self.subTest(cmd=cmd), mock.patch.object(app, "UserPathStore", return_value=store), \
                 mock.patch.object(sys, "argv", ["maa_app_path.py", *cmd]), contextlib.redirect_stdout(io.StringIO()) as f:
                rc = app.main()
                output = json.loads(f.getvalue())
                self.assertEqual(rc, 0 if ok else 1)
                self.assertEqual(output["ok"], ok)
                self.assertEqual(output.get("state"), expected)


if __name__ == "__main__":
    unittest.main()
