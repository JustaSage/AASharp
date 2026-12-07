"""Desktop acceptance must never switch profiles, tap the game or submit tasks."""
import contextlib
import hashlib
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import verify_install as v


class VerifyInstallTest(unittest.TestCase):
    def setUp(self):
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        self.root = Path(stack.enter_context(tempfile.TemporaryDirectory())).resolve()
        self.host = self.root / v.update.SKILL
        self.host.mkdir()
        (self.host / "SKILL.md").touch()
        dll = self.root / v.update.DLL
        dll.parent.mkdir(parents=True)
        dll.touch()

        def patch(obj, name, **kw):
            return stack.enter_context(mock.patch.object(obj, name, **kw))

        self.managed = patch(v.update, "ManagedInstall").return_value
        self.managed.repo, self.managed.skill = self.root, self.host
        self.managed.root = self.root
        patch(v.sys, "platform", new="win32")
        self.managed.status.return_value = dict(state="installed", revision="abc", dirty=False)
        self.managed.verify.return_value = "abc"
        self.installed = patch(v.update, "is_managed", return_value=True)
        self.guard = patch(v.update, "execution_guard", side_effect=contextlib.nullcontext)
        self.lock = patch(v.agent, "lock", side_effect=contextlib.nullcontext)
        patch(v.agent, "get_app_path", return_value=self.root / "MAA.exe")
        self.busy = patch(v.agent, "active", return_value=False)
        self.adb = str(self.root / "adb.exe")
        self.gui = dict(platform="windows", idle=True, maa_dir=str(self.root), pid=17, profile="PRIVATE",
                        injected_label=dict(window=True, tray=True), connection="adb", address="device1",
                        adb=self.adb, client="Official", auto_detect=False, detect_once=False,
                        tasks=[dict(type="Fight", settings=dict(UseExpireMedicineForActivity=False,
                                                               UseCustomAnnihilation=False))],
                        mumu_capture=dict(preset_active=True, connected=True, touch_mode="MumuExtras"))
        self.supported = patch(v, "_supported_gui", return_value=True)
        self.rpc = patch(v.agent, "rpc", side_effect=self.reply)
        self.inspect = patch(v.env, "inspect_environment", return_value=dict(
            shared_app="configured", maa=dict(status="found"), adb=dict(status="found"), mumu=dict(status="found")))
        self.inventory = patch(v.env, "inventory", return_value=dict(
            adb=dict(paths=[self.adb]), device=dict(status="ready"), game=dict(status="installed", clients=["Official"])))
        self.probe = patch(v.env, "check_device")
        patch(v.maa_capture, "_decode_frame", return_value=bytes(16) + struct.pack(">II", 1280, 720))
        self.diag = patch(v.maa_capture, "capture_diagnostic", return_value=dict(
            app_keep_alive=True, selected_method="MumuExtras", input_status="ready",
            display_target="package", display_client="Official"))
        self.vision = patch(v.accounts, "_vision", return_value={"action": "主界面设置"})
        self.exe = self.root / "aa#.exe"
        self.exe.write_bytes(b"tracked")
        self.marker = self.root / "cli.json"
        self.record = dict(state="installed", bin_dir=str(self.root), path=str(self.exe),
                           revision="abc", runtime="dotnet-single-file",
                           sha256=hashlib.sha256(self.exe.read_bytes()).hexdigest())
        self.marker.write_text(json.dumps(self.record), encoding="utf-8")
        self.bundle = dict(runtime="dotnet-single-file", version="0.2.0+abc", actions=19)
        self.catalog = v.agent.dispatch("catalog", {})
        self.doctor = dict(connected=True, gui=self.gui.copy())
        self.cli = patch(v, "_cli_json", side_effect=lambda path, action: {
            "--bundle-info": self.bundle, "catalog": self.catalog, "doctor": self.doctor}[action])

    def reply(self, action, **kw):
        if action == "status":
            return self.gui.copy()
        if action == "profiles":
            return dict(pid=17, current="PRIVATE", profiles=[dict(name="PRIVATE", snapshot=self.gui)])
        if action == "capture_frame":
            return dict(ok=True, pid=17, address="device1", client="Official")
        self.fail(action)

    def check(self, expected, *, live=True):
        result = v.verify(self.host, live=live)
        self.assertEqual(result["state"], expected, result)
        self.assertEqual(result["ok"], expected == "verified")
        self.assertNotIn("PRIVATE", json.dumps(result))
        return result

    def test_inventory_has_no_runtime_io(self):
        result = self.check("inventory_only", live=False)
        self.assertEqual(result["live_bridge"], "unverified")
        self.assertEqual(result["host_link"], "matched")
        self.assertEqual(result["cli"]["state"], "matched")
        self.assertEqual(self.cli.call_args_list, [mock.call(self.exe, "--bundle-info"), mock.call(self.exe, "catalog")])
        self.inspect.assert_called_once_with()
        for op in (self.guard, self.lock, self.rpc, self.inventory, self.probe, self.vision):
            op.assert_not_called()

    def test_never_execute_untracked_or_outdated_command(self):
        for changes, state in [({"revision": "old"}, "stale"), ({"runtime": "python"}, "legacy"),
                               ({"path": "other.exe"}, "invalid_record"), ({"sha256": "x"}, "modified")]:
            self.marker.write_text(json.dumps({**self.record, **changes}), encoding="utf-8")
            self.assertEqual(self.check("check_cli")["cli"]["state"], state)
        self.marker.write_text(json.dumps(self.record), encoding="utf-8")
        self.exe.unlink()
        self.assertEqual(self.check("check_cli")["cli"]["state"], "missing")
        self.marker.unlink()
        self.assertEqual(self.check("check_cli")["cli"]["state"], "missing")
        self.cli.assert_not_called()
        self.rpc.assert_not_called()

    def test_native_revision_and_catalog_must_match(self):
        self.bundle["version"] = "0.2.0+old"
        self.assertEqual(self.check("check_cli")["cli"]["state"], "self_check_failed")
        self.bundle["version"] = "0.2.0+abc"
        self.catalog = {**self.catalog, "actions": list(self.catalog["actions"][:-1]) + ["other"]}
        self.assertEqual(self.check("check_cli")["cli"]["state"], "catalog_mismatch")
        self.rpc.assert_not_called()

    def test_bad_record_and_native_permission_denial(self):
        self.marker.write_text("{", encoding="utf-8")
        self.assertEqual(self.check("check_cli")["cli"]["state"], "invalid_record")
        self.cli.assert_not_called()
        self.marker.write_text(json.dumps(self.record), encoding="utf-8")
        self.cli.side_effect = [self.bundle, self.catalog, PermissionError("PRIVATE")]
        self.assertNotIn("live_bridge", self.check("permission_denied")["cli"])
        self.probe.assert_not_called()

    def test_native_doctor_is_required_and_must_match_same_gui(self):
        self.doctor["connected"] = False
        self.check("check_cli_bridge")
        self.doctor["connected"] = True
        self.doctor["gui"]["pid"] += 1
        self.check("target_changed")
        self.probe.assert_not_called()

    def test_wrong_host_and_unmanaged_script(self):
        self.assertEqual(v.verify(self.root, live=True)["state"], "host_mismatch")
        self.installed.return_value = False
        self.check("run_from_installed_skill")
        self.guard.assert_not_called()

    def test_stale_registration_and_dirty_tree(self):
        self.inspect.return_value["shared_app"] = "invalid"
        self.check("check_registration")
        self.managed.status.return_value["dirty"] = True
        self.check("local_changes")
        self.rpc.assert_not_called()

    def test_live_screen_and_fixed_target(self):
        result = self.check("verified")
        self.assertEqual(result["cli"]["live_bridge"], "connected")
        self.cli.assert_called_with(self.exe, "doctor")
        self.assertEqual(result["screen"], dict(source="MaaCore", size=[1280, 720], page="home"))
        self.assertEqual(result["profile_count"], 1)
        self.assertEqual([c.args[0] for c in self.rpc.call_args_list],
                         ["status", "profiles", "status", "capture_frame", "status"])
        self.probe.assert_called_once_with(self.inventory.return_value, probe=True, serial="device1")

    def test_denial_is_not_offline(self):
        self.rpc.side_effect = PermissionError("PRIVATE")
        self.assertEqual(self.check("permission_denied")["live_bridge"], "unverified")
        self.rpc.assert_called_once()
        self.probe.assert_not_called()

    def test_unverified_gui_or_no_bridge_field_evidence(self):
        self.supported.return_value = False
        self.check("check_maa_version")
        self.supported.return_value = True
        self.gui["tasks"] = []
        self.check("check_bridge_version")
        self.probe.assert_not_called()

    def test_busy_or_unfixed_target(self):
        self.busy.return_value = True
        self.check("busy")
        self.rpc.assert_not_called()
        self.busy.return_value = False
        self.gui["auto_detect"] = True
        self.assertEqual(self.check("confirm_device")["reason"], "automatic_device_selection")
        self.probe.assert_not_called()

    def test_do_not_fall_back_to_unrelated_adb(self):
        self.inventory.return_value["adb"]["paths"] = ["other.exe"]
        self.check("check_adb")
        self.probe.assert_not_called()

    def test_stale_or_unknown_package_evidence(self):
        game = self.inventory.return_value["game"]
        game["clients"] = ["Bilibili"]
        self.check("client_missing")
        game["status"] = "unknown"
        self.check("check_device")
        self.vision.assert_not_called()

    def test_changed_selection_after_frame(self):
        def changed(*args):
            self.gui["detect_once"] = True
            return {"action": "主界面设置"}
        self.vision.side_effect = changed
        self.assertNotIn("screen", self.check("target_changed"))

    def test_unsupported_or_sensitive_screen(self):
        for page, label in [({}, "unknown"), ({"sensitive": True, "rows": ["PRIVATE"]}, "authentication"),
                            ({"rows": ["PRIVATE"]}, "account_manager"), ({"action": "账号管理"}, "title")]:
            self.vision.return_value = page
            self.assertEqual(self.check("check_screen")["screen"]["page"], label)

    def test_keep_alive_needs_touch_and_package_match(self):
        self.diag.return_value["input_status"] = "unknown"
        self.check("check_mumu")
        self.diag.return_value.update(input_status="ready", display_client="Bilibili")
        self.check("check_mumu")
