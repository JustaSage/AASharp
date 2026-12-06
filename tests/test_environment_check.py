"""Offline inventory and simulated read-only ADB probes. No real ADB server is used."""
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import environment_check as check
import maa_app_path


class InventoryTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def file(self, rel):
        p = self.root / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.touch()
        return p

    def inventory(self, **kwargs):
        opts = dict(platform="win32", home=self.root, env={}, which=lambda _: None, hints=[])
        opts.update(kwargs)
        return check.inventory(**opts)

    def test_empty_default_never_calls_adb(self):
        report = self.inventory()
        check.check_device(report, call=lambda *_: self.fail("must not invoke ADB"))
        for key in ("maa", "mumu", "adb"):
            self.assertEqual(report[key]["status"], "not_found_in_searched_locations")
        self.assertEqual(report["device"]["status"], "not_probed")
        self.assertEqual(report["game"]["status"], "unknown")
        check.check_device(report, probe=True)
        self.assertEqual(report["device"]["status"], "adb_not_found")

    def test_closed_portable_copy_is_found_without_scanning_other_directories(self):
        gui=self.file("MAA/MAA.exe")
        self.file("MAA/MAA.dll")
        self.file("MaaAssistantArknights/MAA.exe")
        self.file("other/MAA/MAA.dll")
        self.file("other/MAA/MAA.exe")
        hits=list(check.portable_maas([self.root]))
        self.assertEqual(hits,[gui])
        self.assertEqual(list(check.portable_maas([self.root],include_incomplete=True)),
                         [gui, self.root/"MaaAssistantArknights/MAA.exe"])
        self.assertEqual(self.inventory(hints=[("portable_maa",gui)])["maa"]["paths"],[str(gui)])

    def test_partial_portable_and_explicit_path_override(self):
        gui = self.file("portable version/MAA.exe")
        report = self.inventory(hints=[("maa", gui)])
        self.assertEqual(report["maa"]["paths"], [str(gui)])
        self.assertEqual(report["maa"]["status"], "incomplete")
        self.assertEqual(report["maa"]["incomplete_paths"], [str(gui)])
        self.assertEqual(report["mumu"]["paths"], [])
        other = self.inventory(maa=self.root / "missing", env={"MAA_GUI_EXE": str(gui)})
        self.assertEqual(other["maa"]["paths"], [])
        self.assertEqual(other["maa"]["searched"], ["explicit"])

    def test_incomplete_copy_does_not_hide_usable_copy_or_supply_an_adb(self):
        partial = self.file("partial/MAA.exe")
        self.file("partial/adb.exe")
        good = self.file("good/MAA.exe")
        self.file("good/MAA.dll")
        for hints in ([("maa",partial)], [("maa",partial),("portable_maa",good)]):
            result = self.inventory(hints=hints)
            self.assertEqual(result["adb"]["paths"], [])
            self.assertEqual(result["maa"]["incomplete_paths"], [str(partial)])
            if len(hints)>1:
                self.assertEqual(result["maa"]["status"], "found")
                self.assertEqual(result["maa"]["paths"], [str(good)])

    def test_stale_registration_preserves_independent_facts_without_changing_target(self):
        mumu=self.file("mumu/nx_main/MuMuNxMain.exe")
        adb=self.file("mumu/nx_main/adb.exe")
        real_inventory=check.inventory
        real_check=check.check_device
        def fake_inventory(*args,**kwargs):
            return real_inventory(*args,platform="win32",home=self.root,env={},hints=[],
                                  which=lambda _:None,**kwargs)
        seen=[]
        def query(executable,*args):
            seen.append((executable,*args))
            if args==("devices",):
                return "List of devices attached\ntarget\tdevice"
            self.assertEqual(args[:3],("-s","target","shell"))
            return "1" if args[3]=="getprop" else "package:com.hypergryph.arknights"
        def probe(*args):
            return real_check(*args,call=query)
        with patch.object(check,"inventory",fake_inventory), patch.object(check,"check_device",probe), \
                patch.object(maa_app_path,"get_app_path",side_effect=ValueError("invalid registration")), \
                patch.object(maa_app_path,"register_app_path") as register:
            for kwargs in ({},{"serial":"target"},{"adb":adb}):
                r=check.inspect_environment(mumu=mumu,probe=True,**kwargs)
                self.assertFalse(r["ok"])
                self.assertEqual(r["shared_app"],"invalid")
                self.assertEqual(r["mumu"]["paths"],[str(mumu)])
                self.assertEqual(r["adb"]["paths"],[str(adb)])
                self.assertEqual(r["game"]["status"],"unknown")
            self.assertEqual(seen,[])
            r=check.inspect_environment(mumu=mumu,adb=adb,probe=True,serial="target")
            self.assertEqual(r["game"]["clients"],["Official"])
            self.assertEqual(r["shared_app"],"invalid")
            self.assertFalse(r["ok"])
            register.assert_not_called()

    def test_conflicting_explicit_maa_keeps_valid_registration(self):
        active=self.file("registered/MAA.exe")
        alternate=self.file("other/MAA.exe")
        real_inventory=check.inventory
        def isolated(*args,**kwargs):
            return real_inventory(*args,platform="win32",home=self.root,env={},hints=[],
                                  which=lambda _:None,**kwargs)
        with patch.object(maa_app_path,"get_app_path",return_value=active), patch.object(check,"inventory",isolated):
            report=check.inspect_environment(maa=alternate)
        self.assertFalse(report["ok"])
        self.assertEqual(report["shared_app"],"conflict")
        self.assertEqual(report["maa"]["paths"],[str(active)])
        self.assertEqual(report["device"]["status"],"not_probed")

    def test_full_mumu_installation_and_bundled_adb(self):
        gui = self.file("maa/MAA.exe")
        exe = self.file("Netease/MuMu/nx_main/MuMuNxMain.exe")
        adb = self.file("Netease/MuMu/nx_main/adb.exe")
        report = self.inventory(maa=gui, env={"ProgramFiles": str(self.root)})
        for key, path in (("maa", gui), ("mumu", exe), ("adb", adb)):
            self.assertEqual(report[key]["paths"], [str(path)])
        self.assertEqual(self.inventory(adb=exe)["adb"]["paths"], [])

    def test_registered_maa_precedes_process_and_legacy_locations(self):
        shared = self.file("first agent/MAA.exe")
        other = self.file("another installation/MAA.exe")
        report = self.inventory(registered_maa=shared, hints=[("maa", other)], env={"MAA_GUI_EXE": str(other)})
        self.assertEqual(report["maa"], {"status": "found", "paths": [str(shared)],
                                         "searched": ["MAA_SKILL_APP_PATH"]})

    def test_macos_bundles_and_explicit_android_sdk(self):
        gui = self.file("My Apps/MAA-Bridge.app/Contents/Info.plist").parents[1]
        mumu = self.file("My Apps/MuMuPlayer Pro.app/Contents/Info.plist").parents[1]
        adb = self.file("sdk/platform-tools/adb")
        adb.chmod(0o755)
        report = self.inventory(platform="darwin", maa=gui, mumu=mumu, env={"ANDROID_HOME": str(self.root / "sdk")})
        self.assertEqual(report["maa"]["paths"], [str(gui)])
        self.assertEqual(report["mumu"]["paths"], [str(mumu)])
        self.assertEqual(report["adb"]["paths"], [str(adb)])


class ProbeTests(unittest.TestCase):
    def probe(self, rows, serial=None, packages=(), boot="1", broken=False):
        seen = []
        def call(adb, *args):
            self.assertEqual(adb, "/fake/adb")
            seen.append(args)
            if args == ("devices",):
                return "List of devices attached\n" + rows
            self.assertEqual(args[:3], ("-s", serial or "target", "shell"))
            if args[3:] == ("getprop", "sys.boot_completed"):
                return boot
            self.assertEqual(args[3:6], ("pm", "list", "packages"))
            self.assertIn(args[6], ("arknights", "Arknights"))
            if broken:
                return "Error: package manager unavailable"
            return "\n".join("package:" + p for p in packages if args[6] in p)
        report = {"adb": {"paths": ["/fake/adb"]}}
        check.check_device(report, probe=True, serial=serial, call=call)
        return report, seen

    def test_empty_ambiguous_and_missing(self):
        for rows, selector, expected in (("", None, "no_device"),
                                        ("target\tdevice\nother-secret-id\tdevice", None, "selection_required"),
                                        ("other-secret-id\tdevice", "target", "not_listed")):
            report, seen = self.probe(rows, selector)
            self.assertEqual(report["device"]["status"], expected)
            self.assertEqual(report["game"]["status"], "unknown")
            self.assertEqual(seen, [("devices",)])
            self.assertNotIn("other-secret-id", json.dumps(report))

    def test_offline_unauthorized_and_booting_do_not_access_packages(self):
        for status in ("offline", "unauthorized", "recovery"):
            report, seen = self.probe("target\t" + status)
            self.assertEqual(report["device"]["status"], "not_ready" if status == "recovery" else status)
            self.assertEqual(seen, [("devices",)])
        report, seen = self.probe("target\tdevice", boot="")
        self.assertEqual(report["device"]["status"], "not_booted")
        self.assertEqual(len(seen), 2)

    def test_recognized_packages_only_on_exact_target(self):
        packages = list(check.GAME.values()) + ["my.private.Arknights123"]
        report, seen = self.probe("other-secret-id\tdevice\ntarget\tdevice", "target", packages)
        self.assertEqual(report["device"]["count"], 2)
        self.assertEqual(report["game"]["status"], "installed")
        self.assertEqual(set(report["game"]["clients"]), {"Official", "Bilibili", "txwy", "YoStarEN", "YoStarJP", "YoStarKR"})
        self.assertEqual(len(seen), 4)
        self.assertNotIn("my.private", json.dumps(report))
        self.assertNotIn("other-secret-id", json.dumps(report))

    def test_package_lookup_negative_is_distinct_from_unknown(self):
        r, _ = self.probe("target\tdevice")
        self.assertEqual(r["game"]["status"], "not_found_on_selected_device")
        r, _ = self.probe("target\tdevice", broken=True)
        self.assertEqual(r["game"]["status"], "unknown")
        self.assertEqual(r["device"]["status"], "ready")


if __name__ == "__main__":
    unittest.main()
