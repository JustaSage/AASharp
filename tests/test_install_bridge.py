"""First Windows bridge installs use only disposable Git repositories and fake builds."""
import contextlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import maa_skill_update as updater


class PublishTreeTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.source = Path(tmp.name).resolve() / "staged"
        self.source.mkdir()
        self.target = self.source.with_name("installed")
        self.denied = PermissionError("busy")
        self.denied.winerror = 5
        for patcher in (mock.patch.object(sys, "platform", "win32"), mock.patch.object(updater.time, "sleep")):
            self.sleep = patcher.start()
            self.addCleanup(patcher.stop)

    def test_one_transient_directory_lock(self):
        rename = Path.rename

        def once(src, dst):
            if not self.sleep.called:
                raise self.denied
            return rename(src, dst)

        with mock.patch.object(Path, "rename", once):
            updater.publish_new_directory(self.source, self.target)
        self.sleep.assert_called_once()
        self.assertTrue(self.target.is_dir())

    def test_do_not_overwrite_concurrent_install(self):
        self.sleep.side_effect = lambda _: self.target.mkdir()
        with mock.patch.object(Path, "rename", side_effect=self.denied) as move:
            with self.assertRaises(FileExistsError):
                updater.publish_new_directory(self.source, self.target)
            move.assert_called_once()
        self.assertTrue(self.source.exists())

    def test_persistent_denial_is_bounded(self):
        with mock.patch.object(Path, "rename", side_effect=self.denied) as move:
            with self.assertRaises(PermissionError):
                updater.publish_new_directory(self.source, self.target)
            self.assertEqual(move.call_count, 5)
        self.assertFalse(self.target.exists())


@unittest.skipUnless(shutil.which("git"), "Git is required")
class InstallBridgeTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        repo = self.root / "source"
        repo.mkdir()
        env = dict(os.environ, GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull)

        def git(*args):
            subprocess.check_output(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                                     *args], cwd=repo, stderr=subprocess.PIPE, env=env)

        git("init", "-b", "main")
        for path in ("SKILL.md", "scripts/maa_skill_update.py", "scripts/maa_agent.py",
                     "scripts/mcp_server.py", "bridge/windows/MaaGuiBridge.csproj"):
            file = repo / updater.SKILL / path
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(b"fixture")
        (repo / ".gitignore").write_text(updater.DLL + "\n**/bin/\n", encoding="utf-8")
        git("add", ".")
        git("commit", "-m", "fixture")
        self.m = updater.ManagedInstall(self.root / "managed", remote=repo.as_uri(),
                                        busy=lambda: False, build=self.compile)
        self.rev = self.m.install()["revision"]
        self.launch = self.m.repo / updater.DLL
        self.release = self.m.repo / updater.BUILT_DLL

    def compile(self, project, out):
        self.assertNotIn(self.m.repo, project.parents)
        self.assertEqual(project.read_bytes(), b"fixture")
        out.mkdir()
        (out / "MaaGuiBridge.dll").write_bytes(b"MZtest")

    def ensure(self):
        return self.m.ensure_windows_bridge(self.rev)

    def test_build_then_reuse_without_sdk_or_writes_during_task(self):
        self.assertEqual(self.ensure(), {"state": "built", "path": str(self.launch)})
        self.assertEqual(self.launch.read_bytes(), b"MZtest")
        self.assertEqual(self.release.read_bytes(), b"MZtest")
        self.m.build = mock.Mock(side_effect=AssertionError("unnecessary rebuild"))
        self.m.busy = lambda: True
        with mock.patch.object(updater, "_promote_native", side_effect=AssertionError("replacement")):
            self.assertEqual(self.ensure()["state"], "reused")

    def test_unknown_or_mismatched_files_are_not_overwritten(self):
        self.launch.write_bytes(b"MZkeep")
        self.m.build = mock.Mock(side_effect=AssertionError("unnecessary rebuild"))
        with self.assertRaisesRegex(updater.UpdateError, "未自动覆盖"):
            self.ensure()
        self.assertFalse(self.release.exists())
        self.release.parent.mkdir(parents=True)
        self.release.write_bytes(b"MZother")
        with self.assertRaisesRegex(updater.UpdateError, "未自动覆盖"):
            self.ensure()
        self.assertEqual(self.launch.read_bytes(), b"MZkeep")
        self.assertEqual(self.release.read_bytes(), b"MZother")

    def test_existing_artifact_appearing_during_build_rolls_back_first_copy(self):
        def race(project, out):
            self.compile(project, out)
            self.release.parent.mkdir(parents=True)
            self.release.write_bytes(b"MZother")

        self.m.build = race
        with self.assertRaises(updater.UpdateError):
            self.ensure()
        self.assertFalse(self.launch.exists())
        self.assertEqual(self.release.read_bytes(), b"MZother")

    def test_invalid_build_and_busy_execution_leave_no_artifacts(self):
        def invalid(project, out):
            self.compile(project, out)
            (out / "MaaGuiBridge.dll").write_bytes(b"invalid")

        self.m.build = invalid
        with self.assertRaisesRegex(updater.UpdateError, "校验失败"):
            self.ensure()
        self.m.build = self.compile
        with updater._lease(self.m.root / "execution.lock", exclusive=False) as held:
            self.assertTrue(held)
            with self.assertRaises(updater.UpdateError):
                self.ensure()
        self.assertFalse(self.launch.exists())
        self.assertFalse(self.release.exists())

    def test_internal_bridge_build_can_retry_after_missing_sdk(self):
        self.m.build = mock.Mock(side_effect=FileNotFoundError("missing SDK"))
        with self.assertRaisesRegex(updater.UpdateError, "--dotnet"):
            self.ensure()
        self.assertFalse(self.launch.exists())
        self.assertFalse(self.release.exists())
        self.m.build = self.compile
        self.assertEqual(self.ensure()["state"], "built")

    def test_legacy_windows_cli_redirects_before_build_binding_or_linking(self):
        target = self.root / "host" / updater.SKILL
        target.mkdir(parents=True)
        (target / "old").write_bytes(b"keep")
        argv = ["updater", "install", "--target", str(target), "--dotnet", "sdk", "--build-windows"]
        with (mock.patch.object(sys, "platform", "win32"), mock.patch.object(sys, "argv", argv),
              mock.patch.object(updater, "ManagedInstall", return_value=self.m) as manager,
              mock.patch.object(self.m, "remember_sdk", return_value="sdk") as sdk,
              mock.patch("maa_install_binding.bind_for_install", return_value={}) as bind,
              mock.patch("maa_install_link.link_skill", return_value=target) as link,
              mock.patch.object(self.m, "provision_cli", return_value={"state": "installed"}) as cli):
            self.m.build = mock.Mock(side_effect=FileNotFoundError("missing SDK"))
            with contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(updater.main(), 1)
            result = json.loads(output.getvalue())
            self.assertFalse(result["ok"])
            self.assertEqual(result["code"], "USE_WINDOWS_INSTALLER")
            self.assertEqual(result["state"], "windows_installer_required")
            self.assertEqual(result["next_action"], "read_install_guide")
            self.assertEqual(Path(result["guide"]), Path(__file__).resolve().parents[1] / "INSTALL.md")
            manager.assert_not_called()
            self.m.build.assert_not_called()
            sdk.assert_not_called()
            bind.assert_not_called()
            link.assert_not_called()
            cli.assert_not_called()
            self.assertEqual((target / "old").read_bytes(), b"keep")
            self.assertFalse(self.launch.exists())
            self.assertFalse(self.release.exists())
