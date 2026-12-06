"""Automatic checks must not delay stop/status or run a submitted task twice."""
from contextlib import contextmanager
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import types
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import maa_runtime_entry as entry
import maa_skill_update as updater
import mcp_server as mcp


class RuntimeEntry(unittest.TestCase):
    def test_unmanaged_and_imports_do_not_update(self):
        with patch.object(updater, "is_managed", return_value=False), patch.object(entry, "_refresh") as run:
            entry.prepare_cli()
            entry.prepare_mcp()
            run.assert_not_called()

    def test_only_normal_cli_entry_checks_and_each_command_uses_guard(self):
        for action, checks in (("start", 1), ("doctor", 1), ("plan", 1), ("catalog", 1),
                               ("stop", 0), ("status", 0), ("updates", 0), ("_work", 0)):
            guard = Mock()
            @contextmanager
            def using():
                guard.enter()
                try:
                    yield
                finally:
                    guard.exit()
            with self.subTest(action=action), patch.object(sys, "argv", ["maa_agent.py", action]), \
                    patch.object(updater, "is_managed", return_value=True), \
                    patch.object(entry, "_refresh") as run, patch.object(updater, "execution_guard", using), \
                    patch.object(entry.atexit, "register", side_effect=lambda fn,*a: fn(*a)):
                entry.prepare_cli()
                self.assertEqual(run.call_count, checks)
                guard.enter.assert_called_once()
                guard.exit.assert_called_once()

    def test_managed_call_preserves_payload_without_exposing_subprocess_errors(self):
        with patch.object(subprocess, "run", return_value=Mock(stdout=b'{"ok":true}')) as run:
            self.assertEqual(entry.managed_call("start", {"scope":"current"}), {"ok":True})
            self.assertEqual(run.call_args.args[0][-2:], ["start", "-"])
            self.assertIn(b'current', run.call_args.kwargs["input"])
            self.assertEqual(run.call_args.kwargs["env"]["MAA_SKILL_MCP_CALL"], "1")
            self.assertIs(run.call_args.kwargs["stderr"], subprocess.DEVNULL)
        with patch.object(subprocess, "run", return_value=Mock(stdout=b'private output', stderr=b'secret')):
            with self.assertRaisesRegex(ValueError, "未返回有效回执"):
                entry.managed_call("start", {})

    def test_mcp_child_skips_network_but_takes_execution_guard(self):
        with patch.dict(os.environ, {"MAA_SKILL_MCP_CALL":"1"}), \
                patch.object(sys, "argv", ["maa_agent.py","start","-"]), \
                patch.object(updater, "is_managed", return_value=True), \
                patch.object(entry, "_refresh") as refresh, \
                patch.object(updater, "execution_guard") as guard, \
                patch.object(entry.atexit, "register"):
            entry.prepare_cli()
            refresh.assert_not_called()
            guard.return_value.__enter__.assert_called_once()

    def test_background_update_does_not_block_or_reorder_start_status_stop(self):
        started, release = threading.Event(), threading.Event()
        actions = []
        def call(name, args):
            actions.append(name)
            return {"ok":True, "action":name}
        def waiting():
            started.set()
            return release.wait(4)
        with patch.object(entry, "_checking", False), patch.object(entry, "_next_check", 0), \
                patch.object(updater, "is_managed", return_value=True), patch.object(mcp, "is_managed", return_value=True), \
                patch.object(updater.ManagedInstall, "previous", return_value={}), \
                patch.object(subprocess, "Popen") as popen, patch.object(mcp, "managed_call", side_effect=call):
            popen.return_value.wait.side_effect = waiting
            server = mcp.Server()
            try:
                entry.prepare_mcp("stop")
                entry.prepare_mcp("status")
                popen.assert_not_called()
                entry.prepare_mcp()  # MCP startup
                self.assertTrue(started.wait(2))
                for action in ("start", "status", "stop", "catalog"):
                    result = server.invoke("maa_"+action, {}, "2025-11-25")
                    self.assertFalse(result["isError"], result)
                    self.assertEqual(json.loads(result["content"][0]["text"])["action"], action)
                self.assertEqual(actions, ["start", "status", "stop", "catalog"])
                popen.assert_called_once()
                self.assertEqual(popen.call_args.args[0][-1], "auto")
                kwargs = popen.call_args.kwargs
                self.assertTrue(kwargs["close_fds"])
                for stream in ("stdin", "stdout", "stderr"):
                    self.assertEqual(kwargs[stream], subprocess.DEVNULL)
            finally:
                release.set()
                for thread in threading.enumerate():
                    if thread.name == "maa-skill-update":
                        thread.join(3)
            self.assertFalse(entry._checking)
            entry.prepare_mcp("doctor")
            popen.assert_called_once()

    def test_updater_skips_fresh_shared_cache_and_honors_pending_apply(self):
        for record, launch in (({"checked_at":990},False),
                               ({"checked_at":990,"state":"busy","candidate":"123","retry_after":1010},False),
                               ({"checked_at":990,"state":"native_in_use","candidate":"123","retry_after":999},True),
                               ({},True)):
            with tempfile.TemporaryDirectory() as temp, patch.object(updater,"_root",return_value=Path(temp)), \
                    self.subTest(record=record), patch.object(entry.time,"time",return_value=1000), \
                    patch.object(updater.ManagedInstall,"previous",return_value=record), patch.object(subprocess,"Popen") as child:
                entry._background_update()
                self.assertEqual(child.called, launch)

    def test_fresh_mcp_install_adds_missing_cli_without_waiting_a_day(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(updater, "_root", return_value=Path(temp)), \
                patch.object(entry.time, "time", return_value=1000), \
                patch.object(updater.ManagedInstall, "previous", return_value={"checked_at":990}), \
                patch.object(subprocess, "Popen") as child:
            installer = updater.ManagedInstall().skill / "scripts/maa_install_cli.py"
            installer.parent.mkdir(parents=True)
            installer.touch()
            entry._background_update()
            self.assertTrue(child.called)

    def test_refresh_reloads_modules_imported_through_host_link(self):
        with tempfile.TemporaryDirectory() as tmp:
            canonical = Path(tmp) / "canonical"
            alias = Path(tmp) / "host"
            canonical.mkdir()
            if os.name == "nt":
                import _winapi
                _winapi.CreateJunction(str(canonical), str(alias))
            else:
                alias.symlink_to(canonical, target_is_directory=True)
            try:
                fake = types.ModuleType("maa_reexec_test_helper")
                fake.__file__ = str(alias / "helper.py")
                with patch.object(entry, "__file__", str(canonical/"entry.py")), \
                        patch.dict(sys.modules, {fake.__name__:fake}), patch.object(updater,"bootstrap",return_value={"state":"updated"}), \
                        patch.object(entry.runpy,"run_path") as rerun:
                    with self.assertRaises(SystemExit):
                        entry._refresh()
                    self.assertNotIn(fake.__name__, sys.modules)
                    rerun.assert_called_once_with(sys.argv[0], run_name="__main__")
            finally:
                alias.rmdir() if os.name == "nt" else alias.unlink()
