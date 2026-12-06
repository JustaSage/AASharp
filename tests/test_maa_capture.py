"""Sanitized MaaCore v6.23.3 evidence from the official and secondary Windows installs."""

from datetime import datetime, timedelta
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import maa_capture as capture


class CaptureTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.log = self.root / "debug" / "asst.log"
        self.log.parent.mkdir()
        self.config = self.root / "config" / "gui.new.json"
        self.config.parent.mkdir()
        self.now = datetime(2026, 12, 7, 5, 5)
        self.pid = 42

    def record(self, body, pid=None):
        with self.log.open("a", encoding="utf-8") as stream:
            stream.write(f"[2026-12-07 05:00:28.918][INF][Px{pid or self.pid}][Tx17] {body}\n")

    def cb(self, what, **detail):
        self.record("Assistant::append_callback | ConnectionInfo " +
                    json.dumps({"what": what, "details": detail, "uuid": "secret-device-id"}))

    def check(self, pid=42, now=None):
        return capture.capture_diagnostic({"platform": "windows", "maa_dir": str(self.root), "pid": pid},
                                          now=now or self.now)

    def write_profiles(self, current="primary"):
        def profile(preset, touch, enabled):
            return {"Gui": {"ConnectSettings": {
                "Config": preset, "TouchMode": touch, "AddressHistory": ["secret-address"],
                "Extras": {"MuMuEmulator12": {"IsEnabled": enabled, "EmulatorPath": "secret-location",
                                              "EnableBridgeConnection": False, "InstanceIndex": 0}}}}}
        self.config.write_text(json.dumps({"Current": current, "Configurations": {
            "primary": profile("MuMuEmulator12", "MumuExtras", True),
            "secondary": profile("General", "MiniTouch", False),
            "secret-profile-name": profile({"malformed": "secret"}, ["secret"], "true")}}), encoding="utf-8-sig")

    def test_official_method_input_and_target_display_are_independent(self):
        self.write_profiles()
        self.record("asst::Assistant::connect | enter")
        self.record("asst::MumuController::connect | enter")
        self.cb("Connected", config="MuMuEmulator12", address="secret-address")
        self.record("Successfully loaded MuMu external renderer library from:  secret-location")
        self.record("[port_str=16384] [port=16384] [mumu_index=0]")
        self.record("[mumu_path_=secret-location] [mumu_inst_index_=0]")
        self.record("MuMuManager version[version=6.8.21.0] [supported=1]")
        self.record("MuMu display id[id=2] [package_name_=com.hypergryph.arknights]")
        self.record("MuMu extras input is ready[m_width=1920] [m_height=1080]")
        self.cb("MuMuExtrasInputStatus", available=True, deferred=False)
        self.record("Try to find the fastest way to screencap")
        self.record("data is not empty, but image is empty")
        self.record("The fastest way is MumuExtras , cost: 11 ms")
        self.cb("FastestWayToScreencap", method="MumuExtras", cost=11, alternatives=[
            {"cost": "360", "method": "RawByNc"}, {"cost": "???", "method": "Encode"},
            {"cost": "11", "method": "MumuExtras"}])
        out = self.check()
        self.assertEqual((out["state"], out["selected_method"], out["cost_ms"]), ("enhanced_selected", "MumuExtras", 11))
        self.assertEqual((out["display_id"], out["display_target"], out["instance_index"]), (2, "package", 0))
        self.assertEqual(out["display_client"], "Official")
        self.assertTrue(out["renderer_loaded"] and out["input_ready"] and out["manager_supported"])
        self.assertEqual(out["manager_version"], "6.8.21.0")
        self.assertEqual(out["settings"]["touch_mode"], "MumuExtras")
        self.assertEqual(out["input_status"], "ready")
        self.assertNotIn("secret", json.dumps(out))

    def test_secondary_general_adb_only(self):
        self.write_profiles("secondary")
        self.record("asst::MinitouchController::connect | enter")
        self.cb("Connected", config="General")
        self.record("The fastest way is RawByNc , cost: 408 ms")
        out = self.check(pid=None)
        self.assertEqual((out["scope"], out["selected_method"], out["cost_ms"]), ("last_logged", "RawByNc", 408))
        self.assertEqual(out["state"], "adb_selected")
        self.assertEqual(out["settings"]["touch_mode"], "MiniTouch")
        self.assertFalse(out["settings"]["mumu_extras_enabled"])
        self.assertNotIn("input_ready", out)
        self.assertNotIn("mumu_benchmark", out)

    def test_saved_enhancement_and_minitouch_can_coexist_without_runtime_proof(self):
        self.write_profiles()
        self.config.write_text(self.config.read_text(encoding="utf-8-sig").replace('"MumuExtras"', '"MiniTouch"'),
                               encoding="utf-8")
        self.record("MaaCore Process Start")
        out = self.check()
        self.assertEqual(out["state"], "unknown")
        self.assertTrue(out["settings"]["mumu_extras_enabled"])
        self.assertEqual(out["settings"]["touch_mode"], "MiniTouch")
        self.assertNotIn("selected_method", out)
        self.assertNotIn("input_ready", out)

    def test_enhanced_benchmark_candidate_is_not_necessarily_selected(self):
        for cost, expected in (("???", "failed"), ("25", "succeeded")):
            with self.subTest(expected=expected):
                self.cb("FastestWayToScreencap", method="Encode", cost=12,
                        alternatives=[{"method": "MumuExtras", "cost": cost}])
                out = self.check()
                self.assertEqual((out["state"], out["mumu_benchmark"]), ("adb_selected", expected))
                self.assertNotIn("input_ready", out)

    def test_current_session_cannot_inherit_evidence_from_another_connection_or_pid(self):
        self.record("MuMu display id[id=0] [package_name_=com.hypergryph.arknights]")
        self.record("The fastest way is MumuExtras , cost: 15 ms")
        self.record("asst::Assistant::connect | enter")
        self.record("The fastest way is RawByNc , cost: 408 ms", pid=99)
        out = self.check()
        self.assertEqual(out["state"], "unknown")
        self.assertNotIn("display_id", out)
        self.assertNotIn("display_client", out)
        self.assertNotIn("selected_method", out)
        self.assertEqual(self.check(None)["selected_method"], "RawByNc")
        self.record("MaaCore Process Start", pid=99)
        self.assertEqual(self.check(None)["state"], "unknown")
        self.assertEqual(self.check(777)["state"], "unknown")

    def test_benchmark_warning_is_not_total_capture_failure_or_black_frame(self):
        self.record("asst::MumuController::connect | enter")
        self.record("Successfully loaded MuMu external renderer library from:  secret-location")
        self.record("data is not empty, but image is empty")
        self.record("asst::VisionHelper::correct_rect image is empty")
        out = self.check()
        self.assertEqual(out["state"], "enhancement_attempted")
        self.assertTrue(out["renderer_loaded"])
        self.assertNotIn("selected_method", out)
        self.assertNotIn("input_ready", out)
        self.assertNotIn("black", json.dumps(out))
        self.cb("ScreencapFailed")
        self.assertEqual(self.check()["state"], "capture_failed")
        self.record("Try to find the fastest way to screencap")
        self.record("The fastest way is UnknownYet , cost: 9223372036854775807 ms")
        self.assertEqual(self.check()["capture_error"], "no_method_available")
        self.record("The fastest way is MumuExtras , cost: 11 ms")
        self.assertNotIn("capture_error", self.check())

    def test_input_can_be_deferred_even_with_enhanced_capture(self):
        self.record("The fastest way is MumuExtras , cost: 12 ms")
        self.cb("MuMuExtrasInputStatus", available=False, deferred=True)
        out = self.check()
        self.assertEqual(out["state"], "enhanced_selected")
        self.assertEqual(out["input_status"], "deferred")
        self.assertFalse(out["input_ready"])
        self.cb("MuMuExtrasInputStatus", available=True, deferred=False)
        self.assertTrue(self.check()["input_ready"])

    def test_rebenchmark_and_disconnect_invalidate_old_selection(self):
        self.record("The fastest way is RawByNc , cost: 408 ms")
        self.record("Try to find the fastest way to screencap")
        self.assertNotIn("selected_method", self.check())
        self.record("The fastest way is MumuExtras , cost: 11 ms")
        self.cb("Disconnect")
        self.assertNotIn("selected_method", self.check())

    def test_display_fallback_is_not_a_package_specific_result(self):
        self.record("MuMu display id[id=2] [package_name_=com.hypergryph.arknights]")
        self.record("Failed to get display id for package, try default[id=-1] [package_name_=secret]")
        out = self.check()
        self.assertEqual(out["display_target"], "fallback")
        self.assertNotIn("display_id", out)

    def test_stale_or_truncated_evidence_and_missing_files(self):
        self.assertEqual(self.check()["state"], "unknown")
        self.record("The fastest way is MumuExtras , cost: 11 ms")
        stale = self.check(now=self.now + timedelta(days=2))
        self.assertEqual(stale["freshness"], "historical")
        self.assertNotIn("selected_method", stale)
        self.record("noise" * 100)
        with patch.object(capture, "_LOG_LIMIT", 64):
            self.assertNotIn("selected_method", self.check())
        self.assertEqual(capture.capture_diagnostic({"platform": "macos"})["state"], "unsupported")
        self.assertEqual(capture.capture_diagnostic({"platform": "windows", "maa_dir": ".."})["state"], "unknown")

    def test_malformed_and_private_values_are_never_forwarded(self):
        self.write_profiles("secret-profile-name")
        self.cb("FastestWayToScreencap", method={"private": "secret"}, cost=["secret"], alternatives=["secret"])
        self.record("Assistant::append_callback | ConnectionInfo {{{")
        self.cb("Connected", config=["secret"])
        out = self.check()
        self.assertNotIn("secret", json.dumps(out))
        self.assertNotIn("selected_method", out)
        self.assertNotIn("touch_mode", out["settings"])
        self.assertNotIn("mumu_extras_enabled", out["settings"])
        self.config.write_bytes(b"not JSON")
        self.assertNotIn("settings", self.check())

    def recorded_emulator(self, index=0, selected_root=None):
        root = self.root / "secret-emulator-location"
        self.write_profiles()
        profile = json.loads(self.config.read_text(encoding="utf-8-sig"))
        extras = profile["Configurations"]["primary"]["Gui"]["ConnectSettings"]["Extras"]["MuMuEmulator12"]
        extras["EmulatorPath"] = str(root)
        self.config.write_text(json.dumps(profile), encoding="utf-8")
        self.cb("Connected", config="MuMuEmulator12")
        self.record(f"[mumu_path_={selected_root or root}] [mumu_inst_index_={index}]")
        return root

    def instance_file(self, root, directory, value, mirror=None):
        file = root / "vms" / directory / "configs" / "customer_config.json"
        file.parent.mkdir(parents=True, exist_ok=True)
        obj = {"customer": {"app_keptlive": value, "secret": "secret-operator"}}
        if mirror is not None:
            obj["setting"] = {"other_setting": {"app_keptlive": mirror}}
        file.write_text(json.dumps(obj), encoding="utf-8")
        return file

    def test_keep_alive_uses_connected_instance_not_another_or_saved_manual_index(self):
        root = self.recorded_emulator(index=2)
        self.instance_file(root, "MuMuPlayer-15.0-0", "false", "0")
        self.instance_file(root, "MuMuPlayer-15.0-2", "true", "1")
        self.instance_file(root, "MuMuPlayer-15.0-2-template", "false", "0")
        out = self.check()
        self.assertIs(out["app_keep_alive"], True)
        self.assertIn("customer.app_keptlive", out["app_keep_alive_source"])
        self.assertNotIn("secret", json.dumps(out))
        self.instance_file(root, "MuMuPlayer-15.0-2", "false", "0")
        self.assertIs(self.check()["app_keep_alive"], False)
        self.instance_file(root, "MuMuPlayer-12.0-2", "true")
        self.assertIsNone(self.check()["app_keep_alive"])

    def test_keep_alive_templates_missing_ambiguous_or_inconsistent_values_are_unknown(self):
        root = self.recorded_emulator()
        self.instance_file(root, "default", "true", "1")
        self.instance_file(root, "MuMuPlayer-15.0-1", "true")
        self.assertIsNone(self.check()["app_keep_alive"])
        for val, mirror in (("default", None), ("true", "0"), (1, None)):
            with self.subTest(val=val):
                self.instance_file(root, "MuMuPlayer-15.0-0", val, mirror)
                self.assertIsNone(self.check()["app_keep_alive"])
        file = self.instance_file(root, "MuMuPlayer-15.0-0", "true", "1")
        file.write_text('{"setting":{"other_setting":{"app_keptlive":"1"}}}', encoding="utf-8")
        self.assertIsNone(self.check()["app_keep_alive"])

    def test_keep_alive_requires_matching_profile_root_and_connection(self):
        root = self.recorded_emulator(selected_root=self.root / "other-emulator")
        self.instance_file(root, "MuMuPlayer-15.0-0", "true", "1")
        self.assertIsNone(self.check()["app_keep_alive"])
        self.record(f"[mumu_path_={root}] [mumu_inst_index_=0]")
        self.assertIs(self.check()["app_keep_alive"], True)
        self.record("[port_str=16386] [port=16386] [mumu_index=1]")
        self.assertIsNone(self.check()["app_keep_alive"])
        self.record("asst::Assistant::connect | enter")
        self.cb("Connected", config="MuMuEmulator12")
        self.assertIsNone(self.check()["app_keep_alive"])
        self.assertIsNone(capture._local_root(r"\\server\share\mumu"))
        self.assertIsNone(capture._local_root(str(self.root / ".." / "outside")))

    def test_keep_alive_does_not_follow_link_outside_vms(self):
        root = self.recorded_emulator()
        other = self.instance_file(self.root / "unrelated", "MuMuPlayer-15.0-0", "true", "1")
        dest = root / "vms" / "MuMuPlayer-15.0-0"
        dest.parent.mkdir(parents=True)
        try:
            dest.symlink_to(other.parent.parent, target_is_directory=True)
        except OSError:
            self.skipTest("directory symlinks require Windows developer mode or a privilege")
        self.assertIsNone(self.check()["app_keep_alive"])


if __name__ == "__main__":
    unittest.main()
