"""Managed installs update only a temporary local Git repository; no network."""
import contextlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import types
import unittest
from unittest import mock

SCRIPTS = Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"
sys.path.insert(0, str(SCRIPTS))
import maa_skill_update as updater


def git(cwd, *args):
    env = dict(os.environ, GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull,
               GIT_AUTHOR_NAME="Fixture", GIT_AUTHOR_EMAIL="test@example.invalid",
               GIT_COMMITTER_NAME="Fixture", GIT_COMMITTER_EMAIL="test@example.invalid")
    return subprocess.check_output(["git", *args], cwd=cwd, env=env, stderr=subprocess.PIPE).decode().strip()


@unittest.skipUnless(shutil.which("git"), "Git is required")
class ManagedSkillTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.tmp = Path(temp.name).resolve()
        self.upstream = self.tmp / "upstream"
        self.upstream.mkdir()
        git(self.upstream, "init", "-b", "main")
        self.write(updater.SKILL + "/SKILL.md", "initial\n")
        self.write("guide.md", "notes\n")
        (self.upstream / "image.dat").write_bytes(b"\0raw\n")
        (self.upstream / "exact.bin").write_bytes(b"exact\n")
        self.write(".gitattributes", "*.bin -text\n")
        for f in ("maa_skill_update.py","maa_agent.py","mcp_server.py"):
            self.write(updater.SKILL + "/scripts/" + f, "# fixture")
        self.write(updater.BRIDGE+"MaaGuiBridge.csproj", "<Project/>")
        self.write(updater.BRIDGE+"StartupHook.cs", "old native")
        self.write(".gitignore", updater.DLL+"\n**/bin/\n")
        self.old = self.commit("initial version")
        self.clock = 10 * updater.DAY
        self.manager = updater.ManagedInstall(self.tmp / "managed", remote=self.upstream.as_uri(),
                                             now=lambda: self.clock, busy=lambda: False)
        installed = self.manager.install()
        self.assertEqual(installed["revision"], self.old)
        self.assertTrue(self.manager.layout(Path(installed["skill_path"]).parent))

    def write(self, path, content):
        file = self.upstream / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_bytes(content.encode("utf-8"))

    def commit(self, message):
        git(self.upstream,"add","--all")
        git(self.upstream,"commit","-m",message)
        return git(self.upstream, "rev-parse", "HEAD")

    def advance(self, native=False):
        self.write(updater.SKILL+"/SKILL.md", "new docs")
        if native:
            self.write(updater.BRIDGE+"StartupHook.cs", "new native")
        return self.commit("updated version")

    def test_daily_cache_offline_status_manually_check_and_fast_forward(self):
        manager = self.manager
        tip = self.advance()
        with mock.patch.object(manager, "git", side_effect=AssertionError("cached bootstrap must not call git")):
            self.assertEqual(manager.update()["state"], "cached")
        self.assertEqual(manager.status()["revision"], self.old)
        self.assertEqual(manager.update(force=True)["revision"], tip)
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"), tip)
        self.assertEqual(manager.update(force=True)["state"], "current")
        self.clock += updater.DAY
        self.assertEqual(manager.update()["state"], "current")
        self.assertEqual(manager.install()["state"], "installed")

    def test_crlf_only_fast_forwards_without_rewriting_unaffected_files(self):
        manager = self.manager
        tip = self.advance()
        skill = manager.skill / "SKILL.md"
        guide = manager.repo / "guide.md"
        skill.write_bytes(b"initial\r\n")
        guide.write_bytes(b"notes\r\n")
        index = manager.repo / ".git/index"
        before = index.read_bytes()
        self.assertFalse(manager.status()["dirty"])
        self.assertEqual(index.read_bytes(), before)
        self.assertEqual(skill.read_bytes(), b"initial\r\n")
        self.assertEqual(manager.update(force=True)["revision"], tip)
        self.assertEqual(skill.read_bytes(), b"new docs")
        self.assertEqual(guide.read_bytes(), b"notes\r\n")
        self.assertFalse(manager.status()["dirty"])

    def test_crlf_does_not_hide_edits_binary_staged_or_untracked_changes(self):
        manager = self.manager
        self.advance()
        skill = manager.skill / "SKILL.md"
        skill.write_bytes(b"initial\r\n")
        for name, data in (("guide.md", b"notes \r\n"), ("image.dat", b"\0raw\r\n"),
                           ("exact.bin", b"exact\r\n"), ("new.txt", b"local\r\n")):
            with self.subTest(name=name):
                path = manager.repo / name
                original = path.read_bytes() if path.exists() else None
                path.write_bytes(data)
                self.assertTrue(manager.status()["dirty"])
                self.assertEqual(manager.update(force=True)["state"], "dirty")
                self.assertEqual(path.read_bytes(), data)
                if original is None:
                    path.unlink()
                else:
                    path.write_bytes(original)
        skill.write_bytes(b"staged\n")
        git(manager.repo, "add", "--", updater.SKILL + "/SKILL.md")
        skill.write_bytes(b"initial\r\n")
        self.assertEqual(manager.update(force=True)["state"], "dirty")
        self.assertEqual(git(manager.repo, "show", ":" + updater.SKILL + "/SKILL.md"), "staged")
        self.assertEqual(skill.read_bytes(), b"initial\r\n")
        self.assertEqual(git(manager.repo, "rev-parse", "HEAD"), self.old)

    def test_crlf_refresh_rejects_content_changed_after_diff(self):
        manager = self.manager
        self.advance()
        skill = manager.skill / "SKILL.md"
        skill.write_bytes(b"initial\r\n")
        real_git = manager.git
        def concurrent_edit(*args, **kwargs):
            if args[0] == "update-index":
                skill.write_bytes(b"edited while updating\r\n")
            return real_git(*args, **kwargs)
        with mock.patch.object(manager, "git", side_effect=concurrent_edit):
            self.assertEqual(manager.update(force=True)["state"], "dirty")
        self.assertEqual(skill.read_bytes(), b"edited while updating\r\n")
        self.assertEqual(git(manager.repo, "show", ":" + updater.SKILL + "/SKILL.md"), "initial")
        self.assertEqual(git(manager.repo, "rev-parse", "HEAD"), self.old)
        self.assertFalse((manager.repo / ".git/index.lock").exists())

    def test_dirty_untracked_and_local_history_survive(self):
        manager = self.manager
        self.advance()
        extra = manager.repo / "hand-written.txt"
        extra.write_text("keep",encoding="utf-8")
        self.assertEqual(manager.update(force=True)["state"], "dirty")
        self.assertEqual(extra.read_text(encoding="utf-8"), "keep")
        git(manager.repo,"add",extra.name)
        git(manager.repo,"commit","-m","user commit")
        before = git(manager.repo,"rev-parse","HEAD")
        self.assertEqual(manager.update(force=True)["state"], "diverged")
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"), before)

    def test_unavailable_remote_throttles_and_keeps_old_install(self):
        self.upstream.rename(self.tmp / "offline upstream")
        manager = self.manager
        self.assertEqual(manager.update(force=True)["state"], "offline")
        self.assertEqual(manager.update()["last_state"], "offline")
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"), self.old)

    def test_changed_remote_and_git_hook_settings_are_not_used(self):
        manager = self.manager
        git(manager.repo,"remote","set-url","origin","file:///wrong")
        self.assertEqual(manager.update(force=True)["state"], "foreign")
        git(manager.repo,"remote","set-url","origin", manager.remote)
        git(manager.repo,"config","core.hooksPath","untrusted")
        self.assertEqual(manager.update(force=True)["state"], "foreign")
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"), self.old)

    def test_old_github_origin_is_validated_and_migrated_before_fetch(self):
        manager = self.manager
        manager.remote = updater.REMOTE
        git(manager.repo, "remote", "set-url", "origin", updater.LEGACY_REMOTE)
        self.assertEqual(manager.status()["revision"], self.old)
        original = manager.git
        def offline(*args, **kwargs):
            if args[0] == "fetch":
                self.assertEqual(git(manager.repo, "remote", "get-url", "origin"), updater.REMOTE)
                raise updater.UpdateError("offline")
            return original(*args, **kwargs)
        with mock.patch.object(manager, "git", side_effect=offline):
            self.assertEqual(manager.update(force=True)["state"], "offline")
        git(manager.repo, "remote", "set-url", "origin", "https://example.invalid/maa-skill.git")
        self.assertEqual(manager.update(force=True)["state"], "foreign")

    def test_existing_install_gets_cli_once_and_remembers_explicit_directory(self):
        manager = self.manager
        self.write(updater.SKILL + "/scripts/maa_install_cli.py", "# CLI available")
        self.commit("add CLI support")
        manager.update(force=True)
        with mock.patch.object(Path, "home", return_value=self.tmp / "fakehome"), \
             mock.patch.object(updater, "is_managed", return_value=True), \
             mock.patch.object(updater, "ManagedInstall", return_value=manager):
            self.assertEqual(updater.bootstrap()["state"], "cached")
            first = json.loads((manager.root / "cli.json").read_text())
            self.assertTrue(Path(first["path"]).is_file())
            self.assertIsNone(manager.provision_cli(once=True))
            again = manager.provision_cli(str(self.tmp / "private cmds"))
            self.assertEqual(manager.provision_cli()["path"], again["path"])

    def native_fixture(self):
        self.write(updater.SKILL + "/cli/AASharp.csproj", "<Project/>")
        self.write(updater.SKILL + "/scripts/maa_install_cli.py", "# CLI available")
        revision = self.commit("add native CLI")
        self.assertEqual(self.manager.update(force=True)["revision"], revision)
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        stack.enter_context(mock.patch.object(updater, "sys", types.SimpleNamespace(platform="win32")))
        stack.enter_context(mock.patch.object(sys, "argv", ["maa_skill_update.py", "update"]))
        stack.enter_context(mock.patch.object(updater, "ManagedInstall", return_value=self.manager))
        stack.enter_context(mock.patch.object(Path, "home", return_value=self.tmp / "fakehome"))

        def publish(rev, stage):
            binary = stage / "aa#.exe"
            binary.write_bytes(b"fixture " + rev.encode())
            return binary

        self.publish = stack.enter_context(mock.patch.object(self.manager, "_publish_cli", side_effect=publish))
        self.marker = self.manager.root / "cli.json"
        self.command = self.tmp / "private cmds" / "aa#.exe"
        return revision

    def manual_update(self, expected_exit=0):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(updater.main(), expected_exit, out.getvalue())
        return json.loads(out.getvalue())

    def test_explicit_update_repairs_missing_bundle_and_preserves_local_edits(self):
        revision = self.native_fixture()
        installed = self.manager.provision_cli(self.command.parent)
        self.assertEqual(installed["revision"], revision)
        original = self.command.read_bytes()
        self.command.unlink()
        repaired = self.manual_update()
        self.assertEqual(repaired["state"], "current")
        self.assertEqual(repaired["cli"], installed)
        self.assertEqual(self.command.read_bytes(), original)
        self.assertEqual(self.publish.call_count, 2)
        self.publish.reset_mock()
        self.assertEqual(self.manual_update()["cli"], installed)
        self.command.write_bytes(b"edited")
        result = self.manual_update(expected_exit=1)
        self.assertFalse(result["ok"])
        self.assertEqual(result["cli"]["state"], "conflict")
        self.assertEqual(self.command.read_bytes(), b"edited")
        self.assertEqual(json.loads(self.marker.read_text(encoding="utf-8")), installed)
        self.publish.assert_not_called()

    def test_update_preserves_conflicts_and_legacy_commands(self):
        self.native_fixture()
        self.command.parent.mkdir()
        self.command.write_bytes(b"existing")
        conflict = self.manager.provision_cli(self.command.parent)
        self.assertEqual(conflict["state"], "conflict")
        result = self.manual_update(expected_exit=1)
        self.assertEqual(result["cli"]["state"], "conflict")
        self.assertEqual(self.command.read_bytes(), b"existing")
        self.command.unlink()
        self.assertFalse(self.manual_update(expected_exit=1)["ok"])
        self.assertFalse(self.command.exists())
        self.command.write_bytes(b"old launcher")
        legacy = dict(state="installed", path=str(self.command), bin_dir=str(self.command.parent))
        self.marker.write_text(json.dumps(legacy), encoding="utf-8")
        self.assertNotIn("cli", self.manual_update())
        self.assertIsNone(self.manager.provision_cli(once=True))
        self.assertEqual(self.command.read_bytes(), b"old launcher")
        self.publish.assert_not_called()

    def test_auto_skips_current_bundle_bytes_and_rebuilds_on_new_revision(self):
        self.native_fixture()
        self.manager.provision_cli(self.command.parent)
        self.publish.reset_mock()
        with mock.patch.object(Path, "read_bytes", side_effect=AssertionError("must not hash the current bundle")):
            self.assertIsNone(self.manager.provision_cli(once=True))
        self.publish.assert_not_called()
        tip = self.advance()
        self.assertEqual(self.manager.update(force=True)["revision"], tip)
        result = self.manager.provision_cli(once=True)
        self.assertEqual(result["revision"], tip)
        self.assertEqual(self.command.read_bytes(), b"fixture " + tip.encode())
        self.publish.assert_called_once()

    def test_busy_before_fetch_and_during_external_staging(self):
        manager = self.manager
        self.advance()
        manager.busy = lambda: True
        with mock.patch.object(manager, "git", side_effect=AssertionError("busy must not fetch")):
            self.assertEqual(manager.update(force=True)["state"], "busy")
        checks = iter((False, True))
        manager.busy = lambda: next(checks)
        self.assertEqual(manager.update(force=True)["state"], "busy")
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"), self.old)
        manager.busy = lambda: False
        original = manager.git
        def only_local(*args, **kwargs):
            self.assertNotEqual(args[0], "fetch", "retry an already downloaded candidate without network")
            return original(*args, **kwargs)
        with mock.patch.object(manager,"git",side_effect=only_local):
            self.assertEqual(manager.update()["state"],"updated")
        with tempfile.TemporaryDirectory() as root, mock.patch.dict(os.environ, MAA_BRIDGE_DIR=root):
            (Path(root)/"workflow.json").write_text(json.dumps({"state":"queued"}), encoding="utf-8")
            self.assertTrue(updater._busy())

    def test_shared_execution_leases_and_single_updater(self):
        manager = self.manager
        with updater._lease(manager.root/"execution.lock", exclusive=False) as guard1, \
             updater._lease(manager.root/"execution.lock", exclusive=False) as guard2:
            self.assertTrue(guard1 and guard2)
            self.assertEqual(manager.update(force=True)["state"], "busy")
        entered, release = threading.Event(), threading.Event()
        original = manager.git
        def block(*args, **kwargs):
            if args[0] == "fetch":
                entered.set()
                if not release.wait(10): raise AssertionError("fetch wasn't released")
            return original(*args, **kwargs)
        with mock.patch.object(manager, "git", side_effect=block):
            res = []
            thread = threading.Thread(target=lambda: res.append(manager.update(force=True)))
            thread.start()
            try:
                self.assertTrue(entered.wait(10))
                self.assertEqual(manager.update(force=True)["state"], "busy")
                with updater._lease(manager.root/"execution.lock", exclusive=False) as emergency:
                    self.assertTrue(emergency, "the fetch must not block stop/status")
            finally:
                release.set()
                thread.join(10)
            self.assertEqual(res[0]["state"], "current")

    def test_native_staging_failure_and_success(self):
        manager = self.manager
        tip = self.advance(native=True)
        dll = manager.repo / updater.DLL
        dll.write_bytes(b"MZ working DLL")
        target = self.tmp/"host"/"skills"/updater.SKILL
        shutil.copytree(manager.skill, target)
        def fail(project, output):
            self.assertEqual((project.parent/"StartupHook.cs").read_text(), "new native")
            self.assertEqual((manager.repo/updater.BRIDGE/"StartupHook.cs").read_text(), "old native")
            raise updater.UpdateError("no SDK")
        manager.build=fail
        self.assertEqual(manager.update(force=True)["state"], "build_failed")
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"), self.old)
        self.assertEqual(dll.read_bytes(), b"MZ working DLL")
        def good(project, output):
            output.mkdir()
            (output/"MaaGuiBridge.dll").write_bytes(b"MZ new DLL")
        manager.build=good
        self.assertEqual(manager.update(force=True)["revision"], tip)
        self.assertEqual(dll.read_bytes(), b"MZ new DLL")
        self.assertEqual((manager.repo/updater.BUILT_DLL).read_bytes(),dll.read_bytes())
        import maa_install_link
        with mock.patch.object(maa_install_link,"ManagedInstall",return_value=manager):
            self.assertEqual(maa_install_link.link_skill(manager.skill,target),target)
        self.assertEqual(target.resolve(),manager.skill)

    def test_fast_forward_conflict_preserves_ignored_user_file_and_dll(self):
        manager = self.manager
        # The old checkout has an ignored local file. Upstream later starts
        # tracking the same path; --no-overwrite-ignore must abort the merge.
        self.write(".gitignore", updater.DLL+"\n**/bin/\nplayer-note.local\n")
        baseline = self.commit("ignore player's local note")
        self.assertEqual(manager.update(force=True)["revision"], baseline)
        (manager.repo / "player-note.local").write_text("my note", encoding="utf-8")
        dll = manager.repo / updater.DLL
        dll.write_bytes(b"old DLL")
        built = manager.repo/updater.BUILT_DLL
        built.parent.mkdir(parents=True)
        built.write_bytes(b"old Release artifact")
        self.write("player-note.local","upstream file")
        git(self.upstream,"add","-f","player-note.local")
        self.advance(native=True)
        def build(project, output):
            output.mkdir()
            (output/"MaaGuiBridge.dll").write_bytes(b"new DLL")
        manager.build = build
        self.assertEqual(manager.update(force=True)["state"],"apply_failed")
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"),baseline)
        self.assertEqual((manager.repo/"player-note.local").read_text(),"my note")
        self.assertEqual(dll.read_bytes(),b"old DLL")
        self.assertEqual(built.read_bytes(),b"old Release artifact")

    def test_deferred_native_release_retry_uses_cached_objects(self):
        manager=self.manager
        tip=self.advance(native=True)
        dll=manager.repo/updater.DLL
        dll.write_bytes(b"old")
        def build(project, output):
            output.mkdir()
            (output/"MaaGuiBridge.dll").write_bytes(b"new")
        manager.build=build
        replace=os.replace
        def locked(src,dst):
            if Path(dst)==manager.repo/updater.BUILT_DLL:
                raise PermissionError("fixture locked file")
            return replace(src,dst)
        with mock.patch.object(os,"replace",side_effect=locked):
            self.assertEqual(manager.update(force=True)["state"],"native_in_use")
        self.assertEqual(dll.read_bytes(),b"old")
        self.assertEqual(git(manager.repo,"rev-parse","HEAD"),self.old)
        self.assertFalse((manager.repo/updater.BUILT_DLL).parent.exists())
        self.assertEqual(manager.update()["state"],"cached")
        self.clock+=301
        self.upstream.rename(self.tmp/"now offline")
        self.assertEqual(manager.update()["revision"],tip)
        self.assertEqual((manager.repo/updater.BUILT_DLL).read_bytes(),b"new")

    def test_user_sdk_override_is_validated_and_reused_without_path_changes(self):
        manager=self.manager
        exe=self.tmp/("dotnet.exe" if os.name=="nt" else "dotnet")
        exe.write_bytes(b"fixture")
        exe.chmod(0o700)
        def version(stdout):
            return subprocess.CompletedProcess([],0,stdout,b"")
        with mock.patch.object(subprocess,"run",return_value=version(b"8.0.400 [older]")):
            with self.assertRaises(updater.UpdateError):
                manager.remember_sdk(exe)
        self.assertFalse((manager.root/"dotnet.json").exists())
        with mock.patch.object(subprocess,"run",return_value=version(b"8.0.400 [older]\n10.0.404 [sdk]")) as sdk:
            self.assertEqual(manager.remember_sdk(exe),str(exe))
            self.assertEqual(sdk.call_args.args[0],[str(exe),"--list-sdks"])
        other=updater.ManagedInstall(manager.root)
        with mock.patch.object(updater,"_sdk_build") as build:
            other._build("project","output")
            build.assert_called_once_with("project","output",str(exe))
        exe.unlink()
        with self.assertRaises(updater.UpdateError):
            other._build("project","output")

    def test_stale_windows_install_stops_before_any_legacy_action(self):
        for flags in ([], ["--build-windows", "--target", str(self.tmp / "ignored")]):
            out = io.StringIO()
            with mock.patch.object(updater, "sys", types.SimpleNamespace(platform="win32")), \
                 mock.patch.object(sys, "argv", ["maa_skill_update.py", "install", *flags]), \
                 mock.patch.object(updater, "ManagedInstall") as manager, contextlib.redirect_stdout(out):
                self.assertEqual(updater.main(), 1)
                manager.assert_not_called()
            result = json.loads(out.getvalue())
            self.assertEqual(result["code"], "USE_WINDOWS_INSTALLER")
            self.assertEqual(Path(result["guide"]), SCRIPTS.parents[1] / "INSTALL.md")
            self.assertFalse((self.tmp / "ignored").exists())

    def test_cli_auto_respects_scope_and_interval(self):
        def run(args):
            out=io.StringIO()
            with mock.patch.object(sys,"argv",["maa_skill_update.py",*args]),contextlib.redirect_stdout(out):
                self.assertEqual(updater.main(),0)
            return json.loads(out.getvalue())
        with mock.patch.object(updater,"is_managed",return_value=False):
            self.assertEqual(run(["auto"])["state"],"unmanaged")
        with mock.patch.object(updater,"ManagedInstall",return_value=self.manager), \
             mock.patch.object(updater,"is_managed",return_value=True):
            with mock.patch.object(self.manager,"git",side_effect=AssertionError("auto must respect 24h")):
                self.assertEqual(run(["auto"])["state"],"cached")

    def test_non_windows_cli_refuses_install_and_update_before_writing(self):
        for platform in ("darwin", "linux"):
            for command in ("install", "auto", "update"):
                out = io.StringIO()
                with mock.patch.object(updater, "sys", types.SimpleNamespace(platform=platform)), \
                     mock.patch.object(sys, "argv", ["maa_skill_update.py", command]), \
                     mock.patch.object(updater, "ManagedInstall") as manager, contextlib.redirect_stdout(out):
                    self.assertEqual(updater.main(), 1)
                    manager.assert_not_called()
                self.assertEqual(json.loads(out.getvalue())["code"], "WINDOWS_REQUIRED")

    def test_dev_bootstrap_does_not_check_or_write(self):
        with mock.patch.object(updater, "_root", return_value=self.tmp/"other"), \
             mock.patch.object(updater.ManagedInstall, "update", side_effect=AssertionError("dev checkout must not sync")):
            self.assertFalse(updater.is_managed())
            self.assertEqual(updater.bootstrap()["state"], "unmanaged")
            with updater.execution_guard():
                pass
        self.assertFalse((self.tmp/"other").exists())


if __name__ == "__main__":
    unittest.main()
