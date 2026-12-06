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

    @unittest.skipUnless(os.name == "nt" and shutil.which("git"), "Git for Windows shell")
    def test_repository_posix_launcher_works_in_github_checkout(self):
        git = Path(shutil.which("git")).resolve()
        sh = git.parent.parent / "bin/sh.exe"
        if not sh.exists():
            self.skipTest("Git sh not found")
        root = SCRIPTS.parents[1]
        proc = subprocess.run([str(sh), "-c", "./aa# catalog"], cwd=root, capture_output=True)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertIn("doctor", json.loads(proc.stdout)["actions"])
