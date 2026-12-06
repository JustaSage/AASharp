from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import maa_install_binding as binding


class InstallBinding(unittest.TestCase):
    def test_registered_app_reused_without_querying_other_gui(self):
        path = Path("first/MAA.exe")
        probe = Mock(side_effect=AssertionError)
        register = Mock(side_effect=AssertionError)
        self.assertEqual(binding.bind_for_install(current=lambda:path, register=register, probe=probe),
                         {"ok":True, "state":"reused", "path":str(path)})

    def test_first_install_uses_answering_gui_or_defers_until_setup(self):
        path = Path("verified/MAA.exe")
        with patch.object(sys, "platform", "win32"):
            register = Mock(return_value={"ok":True, "state":"registered"})
            self.assertEqual(binding.bind_for_install(current=lambda:None, register=register, probe=lambda:None)["state"],
                             "pending_gui")
            register.assert_not_called()
            self.assertEqual(binding.bind_for_install(current=lambda:None, register=register, probe=lambda:path)["state"],
                             "registered")
            register.assert_called_once_with(path)

    def test_explicit_path_uses_the_same_conflict_protection(self):
        register = Mock(side_effect=ValueError("conflicting registration"))
        with self.assertRaisesRegex(ValueError, "conflicting"):
            binding.bind_for_install("other/MAA.exe", register=register, probe=Mock(side_effect=AssertionError))
