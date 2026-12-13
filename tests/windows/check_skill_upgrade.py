# SPDX-License-Identifier: CC0-1.0
"""Exercise two actual single-file fixture builds. Never accept a production installer."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from check_maa_host import MCP


def check(old, new):
    with tempfile.TemporaryDirectory(prefix="AA# 升级 ") as temp:
        root = Path(temp).resolve()
        home = root / "fixture-home"
        pointer = root / "Programs/AASharp/current.json"
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("PYTHON", "DOTNET_", "MAA_", "AASHARP_"))}
        env.update(PATH=str(Path(os.environ["SystemRoot"]) / "System32"), DOTNET_ROOT=str(root / "absent"),
                   DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"), MAA_BRIDGE_DIR=str(root))

        def run(exe, *args):
            proc = subprocess.run([str(exe), *args], cwd=root, env=env, capture_output=True, timeout=90)
            if proc.returncode or proc.stderr:
                raise AssertionError((args, proc.returncode, proc.stdout[:250], proc.stderr[:160]))
            return json.loads(proc.stdout)

        def check_connection(exe, code, verified):
            before = pointer.read_bytes()
            proc = subprocess.run([str(exe), "mcp", "--check", "--json"], cwd=root, env=env,
                                  capture_output=True, timeout=45)
            assert proc.returncode == 1 and not proc.stderr and len(proc.stdout.splitlines()) == 1
            report = json.loads(proc.stdout)
            assert not report["ok"] and report["code"] == code, report
            assert report["transport_verified"] is verified and not report["external_client_checked"], report
            assert report["mcp_allowed"] is None and not report["last_game_check_verified"]
            assert str(root) not in str(report) and "worker_pid" not in str(report)
            if verified:
                assert report["desktop_online"] is False and report["next_action"] == "open_desktop"
                tools = Path(__file__).resolve().parents[2] / "maa-arknights-assistant/cli/McpTools.json"
                assert report["protocols"]["tool_count"] == len(json.loads(tools.read_bytes()))
                assert report["protocols"]["initialize"] and report["protocols"]["discover"]
            else:
                assert report["stage"] == "entry" and report["protocols"] is None and report["desktop_online"] is None
            assert pointer.read_bytes() == before and not (root / "workflow.json").exists()
            assert not (root / "Programs/AASharp/MAA").exists()

        for exe in (old, new):
            if run(exe, "--bundle-info").get("fixture") is not True:
                raise ValueError("Use only builds published with -p:AASharpFixture=true")
        files = []
        for name in ("doubao", "codex", "workbuddy"):
            result = run(old, "--json", "install", json.dumps({"host": name}))
            file = Path(result["host_link"]) / "SKILL.md"
            if not file.resolve().is_relative_to(home) or not pointer.is_file():
                raise ValueError("Unexpected fixture paths")
            files.append(file)
        doubao, codex, workbuddy = files
        old_bytes = doubao.read_bytes()
        assert all(file.read_bytes() == old_bytes for file in files)
        current = (Path(__file__).resolve().parents[2] / "maa-arknights-assistant/SKILL.md").read_bytes()
        current = current.replace(b"\r\n", b"\n")
        assert old_bytes != current and b"start_request" in current
        windows = old_bytes.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
        codex.write_bytes(windows)
        note = doubao.with_name("notes.txt")
        note.write_bytes(b"user note")
        unrelated = home / "unregistered/maa-arknights-assistant/SKILL.md"
        unrelated.parent.mkdir(parents=True)
        unrelated.write_bytes(old_bytes)
        old_edit = old_bytes + b"custom text before upgrade"
        workbuddy.write_bytes(old_edit)

        unchanged = pointer.read_bytes()
        first = subprocess.run([str(new), "--json", "install", "--terminal"], cwd=root, env=env,
                               capture_output=True, timeout=90)
        decision = json.loads(first.stdout)
        assert first.returncode == 1 and decision["code"] == "VERSION_CONFLICT"
        assert decision["version_relation"] == "newer" and decision["next_action"] == "install_upgrade"
        assert all("+" not in decision[k] for k in ("installed_version","candidate_version"))
        assert pointer.read_bytes() == unchanged and doubao.read_bytes() == old_bytes

        def upgrade():
            result = run(new, "--json", "install", "--upgrade")
            assert result["ok"] and result["state"] == "updated"
            assert "previous" not in result and "guide_restore" not in result
            assert "custom text" not in pointer.read_text(encoding="utf-8")
            assert note.read_bytes() == b"user note"
            return result["skills"]

        def rollback():
            result = run(new, "--json", "self-update", "--rollback")
            assert result["state"] == "rolled_back" and "guide_restore" not in result
            return result["skills"]

        report = upgrade()
        assert report["updated"] == 2 and report["preserved"] == 1, report
        assert doubao.read_bytes() == codex.read_bytes() == current and workbuddy.read_bytes() == old_edit
        unchanged = pointer.read_bytes()
        assert run(new, "--json", "install", "--upgrade")["state"] == "current"
        assert pointer.read_bytes() == unchanged and workbuddy.read_bytes() == old_edit
        def active_path():
            command = Path(json.loads(pointer.read_bytes())["path"])
            if not command.resolve().is_relative_to(pointer.parent / "versions"):
                raise ValueError("Unexpected fixture executable path")
            return command

        installed = active_path()
        check_connection(installed, "DESKTOP_REQUIRED", True)
        human = subprocess.run([str(installed), "mcp", "--check"], cwd=root, env=env,
                               capture_output=True, timeout=45)
        assert human.returncode == 1 and not human.stderr and b"Local MCP passed" in human.stdout
        assert b"MAA has not replied" in human.stdout and b"{" not in human.stdout
        with MCP(installed, root, env) as client:
            status = client.call("desktop_status")
            assert status["code"] == "DESKTOP_REQUIRED" and status["guide_health"]["preserved"] == 1
            check = client.call("self_update", view="rollback")
            assert check == run(installed, "--json", "self-update", "--check-rollback")
            assert check["can_rollback"] and check["code"] == "ROLLBACK_AVAILABLE"
            assert check["next_action"] == "local_rollback" and check["candidate_version"] == "0.3.0-preview.9"
            assert str(root) not in str(check) and "+" not in str(check) and "sha256" not in str(check)
            human = subprocess.run([str(installed), "self-update", "--check-rollback"], cwd=root, env=env,
                                   capture_output=True, timeout=30)
            assert human.returncode == 0 and b"No changes made" in human.stdout and b"{" not in human.stdout
            assert not client.call("self_update", rollback=True)["ok"]
            assert not client.call("self_update", view="rollback", rollback=True)["ok"]
            assert pointer.read_bytes() == unchanged and doubao.read_bytes() == current
            print("Read-only rollback check matched CLI and MCP. Execution stayed local.")
            assert rollback()["restored"] == 2
            check_connection(installed, "MCP_CLIENT_CHANGED", False)
            before = pointer.read_bytes()
            for operation in ("desktop_status", "plan", "start"):
                result = client.call(operation)
                assert result["code"] == "MCP_CLIENT_CHANGED" and result["next_action"] == "refresh_mcp", result
                assert not result["retryable"] and str(root) not in str(result)
            replacement = run(installed, "mcp", "--config")["mcpServers"]["maa-gui"]
            assert Path(replacement["command"]) == active_path() != installed and replacement["args"] == ["mcp"]
            assert before == pointer.read_bytes() and not (root / "workflow.json").exists()
            assert not (root / "Programs/AASharp/MAA").exists()
        print("An open MCP client detected rollback and re-exported the active entry without launching MAA.")
        assert doubao.read_bytes() == old_bytes and codex.read_bytes() == windows
        assert workbuddy.read_bytes() == old_edit

        workbuddy.write_bytes(old_bytes)
        assert upgrade()["updated"] == 3
        assert all(file.read_bytes() == current for file in files)
        pwsh = shutil.which("pwsh")
        if not pwsh:
            raise RuntimeError("PowerShell 7 is needed for the installed guide test")
        subprocess.run([pwsh, "-NoProfile", "-NonInteractive", "-File",
                        str(Path(__file__).resolve().with_name("check_skill_client.ps1")),
                        "-FixtureGuide", str(doubao)], cwd=root, env=env, check=True, timeout=120)
        new_edit = current + b"custom text after upgrade"
        doubao.write_bytes(new_edit)
        report = rollback()
        assert report["restored"] == 2 and report["preserved"] == 1, report
        assert doubao.read_bytes() == new_edit and codex.read_bytes() == windows and workbuddy.read_bytes() == old_bytes
        codex.unlink()  # simulate a guide removed by the owner in this fixture only
        report = upgrade()
        assert report["missing"] == report["updated"] == report["preserved"] == 1, report
        assert not codex.exists() and workbuddy.read_bytes() == current and doubao.read_bytes() == new_edit
        assert note.read_bytes() == b"user note" and not list(home.rglob("*.bak")) and not list(home.rglob("*.tmp"))
        assert unrelated.read_bytes() == old_bytes
        damaged = json.loads(pointer.read_bytes())
        damaged["sha256"] = "0" * 64
        pointer.write_text(json.dumps(damaged), encoding="utf-8")
        invalid = subprocess.run([str(installed),"mcp","--config"], env=env, cwd=root,
                                 capture_output=True, timeout=45)
        assert invalid.returncode != 0 and "mcpServers" not in json.loads(invalid.stdout)
        check_connection(installed, "MCP_ENTRY_INVALID", False)
        print("Local MCP verified both protocols offline. Stale and damaged entries stopped before launch.")
        print("Previous installer, three skill hosts, CRLF, user edits, deleted guide and two rollbacks passed.")


if __name__ == "__main__":
    check(*(Path(name).resolve() for name in sys.argv[1:]))
