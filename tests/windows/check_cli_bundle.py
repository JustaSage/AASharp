"""Check the *published* executable alone. Never connect to a user's GUI or device."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def check(executable):
    with tempfile.TemporaryDirectory(prefix="AA 单文件 ") as temp:
        home = Path(temp)
        work = home / "only exe"
        work.mkdir()
        exe = work / "aa#.exe"
        shutil.copyfile(executable, exe)
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("PYTHON", "DOTNET_", "MAA_"))}
        env.update(PATH=str(Path(os.environ["SystemRoot"]) / "System32"), DOTNET_ROOT=str(home / "absent"),
                   DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(home / "runtime"), MAA_BRIDGE_DIR=str(home / "mailbox"))

        def run(*args, data=b"", code=0):
            result = subprocess.run([str(exe), *args], cwd=work, env=env, input=data, capture_output=True, timeout=30)
            assert result.returncode == code, (args, result.returncode, result.stderr[:120])
            return result.stdout

        info = json.loads(run("--bundle-info"))
        assert info["ok"] and info["runtime"] == "dotnet-single-file" and len(info["bridge_sha256"]) == 64
        help_text = run("--help").decode("utf-8")
        assert "aa# status" in help_text and "aa# stop" in help_text and "状态" not in help_text
        assert not run("catalog").lstrip().startswith(b"{")
        assert b"aa# help" in run("bogus", code=1)
        actions = json.loads(run("catalog", "--json"))["actions"]
        assert len(set(actions)) == info["actions"] == 20
        assert "wait_event" in actions and "accounts" in actions and "screenshot" in actions and "schedule" in actions
        assert info["version"] in run("--version").decode()
        licenses = run("--licenses")
        assert b"GNU AFFERO GENERAL PUBLIC LICENSE" in licenses and b"Microsoft" in licenses
        assert b"Windows single-file distribution | AGPL-3.0-only" in licenses
        for name in ("CC0-1.0.txt", "MAA-AGPL-3.0.txt", "SimpleLauncher.txt", "dotnet-LICENSE.txt",
                     "dotnet-WindowsDesktop-LICENSE.txt", "dotnet-THIRD-PARTY-NOTICES.txt"):
            assert licenses.count(f"--- notices/{name} ---".encode()) == 1, name
        revision = info["version"].split("+")[-1]
        if len(revision) == 40:
            assert f"https://github.com/JustaSage/AASharp/archive/{revision}.zip".encode() in licenses
            assert f"/blob/{revision}/BUILDING.md".encode() in licenses
            assert f"/blob/{revision}/maa-arknights-assistant/references/licensing.md".encode() in licenses
            assert f"/blob/{revision}/REUSE.toml".encode() in licenses
        query = json.dumps({"query": "应用保活"}, ensure_ascii=False).encode()
        docs = json.loads(run("--json", "docs", "-", data=query))
        assert "触控增强" in docs["hits"][0]["section"]
        for raw in (b"[]", b"{", b'{"query":"a","query":"b"}', b"x" * 131073):
            assert not json.loads(run("--json", "docs", "-", data=raw, code=1))["ok"]
        assert not (home / "mailbox").exists()
        if info.get("fixture"):
            assert json.loads(run("--json", "wait_event", '{"timeout":0}'))["events"] == []
        assert list(work.iterdir()) == [exe]
        print("Single-file resources, UTF-8, validation, command inventory passed")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve())
