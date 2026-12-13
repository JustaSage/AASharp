"""Check the *published* executable alone. Never connect to a user's GUI or device."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile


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
        assert "aa# mcp --check" in help_text and b"aa# mcp --config" in run("mcp","--help")
        assert run("--text","help").decode("utf-8")==help_text and "aa# help status" in help_text
        assert json.loads(run("--version","--json"))=={"ok":True,"version":info["version"]}
        assert json.loads(run("--json","version"))["version"]==info["version"]
        assert json.loads(run("--json","--help"))["actions"]==json.loads(run("catalog","--json"))["actions"]
        text=run("help","status")
        assert text==run("status","--help")==run("--text","status","-h")
        assert text==run("status","--game-day","--help")
        assert all(b"aa# status "+opt in text for opt in (b"--brief",b"--recent",b"--today",b"--game-day"))
        assert b"04:00" in text and b"YoStarEN" in text
        assert b"aa# schedule --recent" in text and b"Options: view" not in text
        assert b"aa# status --recent" in run("help","schedule")
        plan=run("--help","plan")
        assert b"--remaining" in plan and b'--profiles "Main" "Alt" --protect' in plan
        assert b"aa# stop --run ID" in run("stop","-h")
        assert b"aa# bootstrap --status" in run("help","bootstrap")
        assert b"--install-only --maa-zip <path>" in run("help","bootstrap")
        assert b"aa# mcp --config" in run("help","mcp")
        assert b"aa# self-update --check-rollback" in run("help","self-update")
        assert b"aa# self-update --rollback" in run("self-update","--help")
        schema=json.loads(run("status","--help","--json"))
        assert schema==json.loads(run("--json","help","status")) and schema["name"]=="maa_status"
        assert schema["inputSchema"]["properties"]["view"]["enum"]==["brief","today","recent","game_day"]
        assert not json.loads(run("help","unknown","--json",code=1))["ok"]
        assert not json.loads(run("--json",code=1))["ok"]
        assert list(work.iterdir())==[exe] and not (home/"mailbox").exists()
        print("Offline help, topic aliases, version formats and MCP tool definitions matched.")
        assert not json.loads(run("mcp","--check","other.exe","--json",code=1))["ok"]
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
        assert b"aa# examples" in run("--help")
        examples = json.loads(run("examples","--json"))
        assert examples["license"] == "CC0-1.0" and len(examples["modules"]) == examples["count"]
        assert b"CC0" in run("examples") and list(work.iterdir()) == [exe]
        sample = home / "CC0 英文 # examples.zip"
        receipt = json.loads(run("examples","--export",str(sample),"--json"))
        original = sample.read_bytes()
        assert receipt["ok"] and receipt["sha256"] == hashlib.sha256(original).hexdigest()
        assert json.loads(run("--json","examples","--export",str(sample),code=1))["code"] == "FILE_EXISTS"
        assert sample.read_bytes() == original
        assert not json.loads(run("examples","--export","wrong.txt","--json",code=1))["ok"]
        assert not json.loads(run("--json","examples","--export","missing/other.zip",code=1))["ok"]
        checked = json.loads(run("examples","--verify",str(sample),"--json"))
        assert checked["code"] == "EXAMPLES_VERIFIED" and checked["sha256"] == receipt["sha256"]
        assert b"Exact match" in run("examples","--verify",str(sample))
        assert not json.loads(run("examples","--verify","--json",code=1))["ok"]
        assert json.loads(run("examples","--verify","missing.zip","--json",code=1))["code"] == "EXAMPLES_UNREADABLE"
        changed = home / "different.zip"
        mid = len(original)//2
        for data in (b"",original[:mid],original+b"x",original[:mid]+bytes([original[mid]^1])+original[mid+1:]):
            changed.write_bytes(data)
            assert json.loads(run("examples","--verify",str(changed),"--json",code=1))["code"] == "EXAMPLES_DIFFER"
            assert changed.read_bytes() == data
        assert list(work.iterdir()) == [exe]
        repo = Path(__file__).resolve().parents[2]
        project = repo / "tests/standalone/Standalone.csproj"
        sources = {(project.parent / node.attrib["Include"]).resolve().relative_to(repo).as_posix()
                   for node in ET.parse(project).iter("Compile")}
        assert sources - {"tests/standalone/Program.cs"} == {m["path"] for m in examples["modules"]}
        expected = sources | {"tests/standalone/README.md", "tests/standalone/Standalone.csproj",
                              "LICENSE", "LICENSES/CC0-1.0.txt", "LICENSES/AGPL-3.0-only.txt", "REUSE.toml"}
        with zipfile.ZipFile(sample) as archive:
            assert sorted(archive.namelist()) == sorted(expected)
            for name in expected:
                path = repo / ("tests/standalone/Export.toml" if name == "REUSE.toml" else name)
                assert archive.read(name) == path.read_bytes().replace(b"\r\n",b"\n"), name
        # The CLI itself is still tested with only System32 on PATH. The
        # independent build-side exporter runs separately in this test process.
        if sys.version_info >= (3,11):
            exported = home / "source.zip"
            subprocess.run([sys.executable,"-B",str(repo/"tools/check_licenses.py"),"--export-sample",str(exported)],
                           check=True,cwd=repo,timeout=30)
            assert exported.read_bytes() == original
            assert json.loads(run("examples","--verify",str(exported),"--json"))["code"] == "EXAMPLES_VERIFIED"
        another = json.loads(run("examples","--export","--json"))
        assert another["sha256"] == receipt["sha256"] and Path(another["path"]).parent == work
        assert not (home / "mailbox").exists() or info.get("fixture")
        print("Offline CC0 export matched the standalone sources, attribution and license texts. No overwrite.")
        print("Single-file resources, UTF-8, validation, command inventory passed")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve())
