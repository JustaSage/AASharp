"""Exercise the installed command with a private, inert entry point."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"
sys.path.insert(0, str(SCRIPTS))
import maa_install_cli as cli


class CommandTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="aa cli ")
        self.addCleanup(temp.cleanup)
        self.home = Path(temp.name).resolve()
        self.skill = self.home / "测试 skill & '"
        self.bin = self.home / ".local/bin"
        scripts = self.skill / "scripts"
        scripts.mkdir(parents=True)
        (scripts / "maa_agent.py").write_text(
            "import json, sys\nfrom helper import VALUE\n"
            "print(json.dumps([VALUE, sys.argv[1:], sys.stdin.read()]))\n"
            "sys.exit(17 if sys.argv[1:2] == ['fail'] else 0)\n", encoding="utf-8")
        (scripts / "helper.py").write_text("VALUE = 42\n")

    def test_self_contained_bundle_preserves_unrecognized_and_edited_commands(self):
        exe = self.bin / "aa#.exe"
        self.bin.mkdir(parents=True)
        exe.write_bytes(b"unrelated")
        def build(stage):
            staged = stage / "aa#.exe"
            staged.write_bytes(b"single file")
            return staged
        def install(prev, revision="a"):
            return cli.install_bundle(self.skill, self.bin, prev, revision, build)
        self.assertEqual(install({})["state"], "conflict")
        self.assertEqual(exe.read_bytes(), b"unrelated")
        exe.unlink()
        first = install({})
        self.assertEqual(first["runtime"], "dotnet-single-file")
        before = exe.stat().st_mtime_ns
        self.assertEqual(first, install(first))
        self.assertEqual(exe.stat().st_mtime_ns, before)
        exe.write_bytes(b"local change")
        self.assertEqual(install(first, "b")["state"], "conflict")
        self.assertEqual(exe.read_bytes(), b"local change")

    def test_bundle_replaces_only_attested_legacy_stub_and_survives_failed_build(self):
        exe = self.bin / "aa#.exe"
        self.bin.mkdir(parents=True)
        exe.write_bytes(b"old")
        previous = dict(state="installed", path=str(exe))
        def build(stage):
            staged = stage / "aa#.exe"
            staged.write_bytes(b"bundle")
            return staged
        with patch.object(cli, "_windows_exe", return_value=b"old"):
            first = cli.install_bundle(self.skill, self.bin, previous, "a", build)
        self.assertEqual(first["state"], "installed")
        with self.assertRaises(OSError):
            cli.install_bundle(self.skill, self.bin, first, "b", lambda _: self._failed_build())
        self.assertEqual(exe.read_bytes(), b"bundle")
        self.assertEqual(list(self.bin.iterdir()), [exe])

    def _failed_build(self):
        raise OSError("publish failed")

    def test_callable_by_name_preserves_arguments_input_and_exit_code(self):
        path = str(self.bin) + os.pathsep + os.environ["PATH"]
        with patch.dict(os.environ, PATH=path), patch.object(Path, "home", return_value=self.home):
            result = cli.install_cli(self.skill)
            self.assertTrue(result["on_path"], result)
            self.assertEqual(cli.install_cli(self.skill), result)
            command = result["path"]
            args = ["fail", '{"query":"spaces & dollars $ and quotes"}']
            if command.endswith(".cmd"):
                args = ["fail", "-"]  # Batch launchers accept complex payloads over stdin.
            proc = subprocess.run([command, *args], input=b"stdin payload", capture_output=True, cwd=self.home)
            self.assertEqual(proc.returncode, 17, proc.stderr)
            self.assertEqual(json.loads(proc.stdout), [42, args, "stdin payload"])
            shell = os.environ.get("COMSPEC", "cmd.exe") if os.name == "nt" else "/bin/sh"
            flags = ["/d", "/c"] if os.name == "nt" else ["-c"]
            proc = subprocess.run([shell, *flags, "aa# status"], input=b"", capture_output=True, cwd=self.home)
            self.assertEqual(json.loads(proc.stdout), [42, ["status"], ""])

    def test_preserves_unrelated_file_and_reports_missing_path(self):
        result = cli.install_cli(self.skill, self.bin)
        self.assertFalse(result["on_path"])
        self.assertIn(str(self.bin), result["hint"])
        conflict = Path(result["path"])
        conflict.write_bytes(b"my command")
        self.assertEqual(cli.install_cli(self.skill, self.bin)["state"], "conflict")
        self.assertEqual(conflict.read_bytes(), b"my command")

    @unittest.skipUnless(os.name == "nt", "Windows fallback")
    def test_minimal_python_fallback_forwards_stdin(self):
        with patch.object(cli, "_windows_exe", return_value=None):
            result = cli.install_cli(self.skill, self.bin)
        self.assertTrue(result["path"].endswith(".cmd"))
        proc = subprocess.run([result["path"], "plan", "-"], input=b'{"a":"b & c"}', capture_output=True)
        self.assertEqual(json.loads(proc.stdout), [42, ["plan", "-"], '{"a":"b & c"}'])
        self.assertNotIn("launcher_license", result)

    @unittest.skipUnless(os.name == "nt", "Windows native launcher")
    def test_windows_launcher_notice_preserves_existing_exe_and_unrelated_sidecar(self):
        with patch.object(cli, "_windows_exe", return_value=b"existing native launcher"):
            self.bin.mkdir(parents=True)
            exe = self.bin / "aa#.exe"
            exe.write_bytes(b"existing native launcher")
            before = exe.stat().st_mtime_ns
            result = cli.install_cli(self.skill, self.bin)
            sidecar = Path(result["launcher_license"])
            source = SCRIPTS.parent / "references/notices/SimpleLauncher.txt"
            self.assertEqual(sidecar.parent, self.bin)
            self.assertEqual(sidecar.read_bytes(), source.read_bytes())
            self.assertIn("Vinay Sajip", sidecar.read_text(encoding="ascii"))
            self.assertEqual(exe.stat().st_mtime_ns, before)
            sidecar.write_text("user's file", encoding="ascii")
            again = cli.install_cli(self.skill, self.bin)
            self.assertEqual(again["state"], "installed")
            self.assertEqual(again["launcher_license"], str(source))
            self.assertEqual(sidecar.read_text(encoding="ascii"), "user's file")

    @unittest.skipUnless(os.name == "nt" and shutil.which("git"), "Git for Windows shell")
    def test_repository_posix_launcher_works_in_github_checkout(self):
        git = Path(shutil.which("git")).resolve()
        sh = git.parent.parent / "bin/sh.exe"
        if not sh.exists():
            self.skipTest("Git sh not found")
        root = SCRIPTS.parents[1]
        # A fresh Windows checkout must never silently fall back to the
        # legacy Python client, which can attach to a standalone MAA.
        shutil.copyfile(root / "aa#", self.home / "aa#")
        shutil.copytree(self.skill, self.home / "maa-arknights-assistant")
        command = [str(sh), "-c", "./aa# catalog --json"]
        missing = subprocess.run(command, cwd=self.home, capture_output=True)
        self.assertNotEqual(missing.returncode, 0)
        self.assertNotIn(b"42", missing.stdout)
        if not (root / "dist/win-x64/aa#.exe").is_file():
            self.assertIn(b"aa#.exe", missing.stderr)
            return
        env = dict(os.environ, DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(self.home / "runtime"))
        proc = subprocess.run(command, cwd=root, env=env, capture_output=True)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertIn("doctor", json.loads(proc.stdout)["actions"])
