from pathlib import Path
import sys
import subprocess
import tempfile
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import maa_install_binding as binding


class InstallBinding(unittest.TestCase):
    def test_registered_app_reused_without_querying_other_gui(self):
        path = Path("first/MAA.exe")
        register = Mock(side_effect=AssertionError)
        self.assertEqual(binding.bind_for_install(current=lambda:path, register=register),
                         {"ok":True, "state":"reused", "path":str(path)})

    def test_windows_uses_unique_validated_process_even_without_bridge(self):
        with tempfile.TemporaryDirectory() as d, patch.object(sys, "platform", "win32"):
            path = Path(d).resolve()/"MAA.exe"
            path.touch()
            path.with_suffix(".dll").touch()
            register = Mock(return_value={"ok":True, "state":"registered", "path":str(path)})
            result = binding.bind_for_install(current=lambda:None, register=register,
                running=lambda:[(23,path)])
            self.assertEqual(result, {"ok":True, "state":"registered", "path":str(path),
                                      "source":"running_process", "bridge":"unverified"})
            register.assert_called_once_with(path)

    def test_windows_empty_conflicting_unknown_or_invalid_paths_never_bind(self):
        with tempfile.TemporaryDirectory() as d, patch.object(sys,"platform","win32"):
            invalid = Path(d).resolve()/"MAA.exe"
            invalid.touch()  # Not an MAA installation without MAA.dll alongside.
            for rows, state in (([],"pending_gui"), ([(10,invalid),(11,invalid)],"ambiguous_running"),
                                ([(10,invalid),(11,None)],"ambiguous_running"),
                                ([(11,None)],"running_unverified"), ([(10,invalid)],"running_unverified"),
                                ([(0,invalid)],"running_unverified")):
                with self.subTest(rows=rows):
                    result = binding.bind_for_install(current=lambda:None, register=Mock(side_effect=AssertionError),
                        running=lambda:rows)
                    self.assertEqual(result["state"],state)
                    self.assertIsNone(result["path"])
                    self.assertEqual(result["ok"],not rows)

    def test_windows_enumeration_failure_is_distinct_from_no_gui(self):
        with patch.object(sys, "platform", "win32"):
            for error in (OSError(),subprocess.TimeoutExpired("scan",8)):
                result = binding.bind_for_install(current=lambda:None, register=Mock(side_effect=AssertionError),
                    running=Mock(side_effect=error))
                self.assertFalse(result["ok"])
                self.assertEqual(result["state"],"running_unverified")

    def test_explicit_path_uses_the_same_conflict_protection(self):
        register = Mock(side_effect=ValueError("conflicting registration"))
        with self.assertRaisesRegex(ValueError, "conflicting"):
            binding.bind_for_install("other/MAA.exe", register=register)
