# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
"""Exercise the native MCP transport against an isolated mailbox, never a real GUI.

Publish with -p:AASharpFixture=true first.
Usage: py -3 -B tests/windows/check_cli_mcp.py <published-aa#.exe>
"""
import base64
import json
import os
from pathlib import Path
import queue
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time


ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "maa-arknights-assistant/scripts"))
import mcp_server as legacy

PNG = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
NS = "io.modelcontextprotocol/"


class Client:
    def __init__(self, exe, root):
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("MAA_", "AASHARP_", "PYTHON"))}
        env.update(MAA_BRIDGE_DIR=str(root), PATH=str(Path(os.environ["SystemRoot"]) / "System32"),
                   DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"))
        self.env = env
        bundle = json.loads(subprocess.check_output([str(exe), "--bundle-info"], cwd=root, env=env, timeout=20))
        assert bundle.get("fixture"), "Publish with -p:AASharpFixture=true for mock mailboxes"
        config = json.loads(subprocess.check_output([str(exe), "mcp", "--config"], cwd=root, env=env, timeout=20))
        for options in (["--json","mcp","--config"],["mcp","--config","--json"]):
            assert json.loads(subprocess.check_output([str(exe), *options],cwd=root,env=env,timeout=20))==config
        entry = config["mcpServers"]["maa-gui"]
        assert Path(entry["command"]) == exe and entry["args"] == ["mcp"]
        self.proc = subprocess.Popen([str(exe), "mcp"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                     stderr=subprocess.PIPE, cwd=root, env=env)
        self.messages = queue.Queue()

        def receive():
            for line in self.proc.stdout:
                self.messages.put(json.loads(line.decode("ascii")))
            self.messages.put(None)

        self.reader = threading.Thread(target=receive, daemon=True)
        self.reader.start()

    def send(self, method, rid=None, **params):
        doc = dict(jsonrpc="2.0", method=method, params=params)
        if rid is not None:
            doc["id"] = rid
        self.raw(json.dumps(doc, ensure_ascii=False).encode())

    def raw(self, data):
        self.proc.stdin.write(data + b"\n")
        self.proc.stdin.flush()

    def receive(self, rid=None, timeout=5):
        msg = self.messages.get(timeout=timeout)
        assert msg and msg["jsonrpc"] == "2.0" and msg.get("id") == rid, msg
        return msg

    def call(self, rid, name, **args):
        self.send("tools/call", rid, name="maa_" + name, arguments=args)

    def close(self):
        self.proc.stdin.close()
        try:
            assert self.proc.wait(timeout=7) == 0, self.proc.stderr.read()[:200]
        finally:
            if self.proc.poll() is None:
                self.proc.kill()
                self.proc.wait()
            self.reader.join(2)
            self.proc.stdout.close()
            self.proc.stderr.close()


def respond(root, action, **fields):
    start = time.monotonic()
    while time.monotonic() - start < 4:
        for path in root.glob("request-*.json"):
            req = json.loads(path.read_bytes())
            assert req["action"] == action, req["action"]
            path.unlink()
            reply = root / ("response-" + req["id"] + ".json")
            stage = reply.with_suffix(".tmp")
            stage.write_text(json.dumps(dict(ok=True, id=req["id"], **fields)), encoding="utf-8")
            stage.rename(reply)
            return
        time.sleep(.02)
    raise AssertionError("missing synthetic bridge request " + action)


def check(exe, root):
    c = Client(exe, root)
    try:
        c.send("tools/list", 0)
        assert c.receive(0)["error"]["code"] == -32602
        c.send("initialize", 1, protocolVersion="2025-11-25")
        info = c.receive(1)["result"]
        assert info["protocolVersion"] == "2025-11-25" and "logging" in info["capabilities"]
        c.send("notifications/initialized")
        c.send("tools/list", 2)
        tools = {t["name"]: t for t in c.receive(2)["result"]["tools"]}
        # A new input constraint must get runtime validation, not only a
        # declaration in tools/list. These are the keywords ToolArguments uses.
        def supported(s):
            assert set(s)<={"type","description","properties","required","additionalProperties","enum",
                            "minProperties","minItems","maxItems","uniqueItems","items","minimum","maximum","pattern"}
            if "pattern" in s: assert s["pattern"]=="^[a-f0-9]{32}$"
            if s["type"]=="array":
                assert s["items"]["type"]=="string"
                supported(s["items"])
            for prop in s.get("properties",{}).values(): supported(prop)
        for entry in tools.values(): supported(entry["inputSchema"])
        def contract(value):
            if isinstance(value, dict):
                return {k: contract(v) for k, v in value.items() if k != "description"}
            return value
        for name, spec in legacy.TOOLS.items():
            if name in ("maa_start", "maa_plan"):
                native = contract(tools[name])
                fields = native["inputSchema"]["properties"]
                if name == "maa_start":
                    assert native["inputSchema"].pop("required") == ["plan_id"]
                    assert fields.pop("plan_id") == {"type":"string"}
                else:
                    assert "review.native_timers" in tools[name]["description"]
                    assert "review.timer_history" in tools[name]["description"]
                    assert "review.today" in tools[name]["description"]
                    assert "review.game_day" in tools[name]["description"] and "game_day.sources" in tools[name]["description"]
                assert "start_request" in tools[name]["description"]
                assert fields.pop("remaining_from") == {"type":"string"}
                assert fields.pop("stage") == {"type":"string"}
                assert fields.pop("preserve_inventory") == {"type":"boolean"}
                assert native == contract(spec)
                assert "Award" in tools[name]["inputSchema"]["properties"]["task"]["description"]
            elif name == "maa_status":
                native = contract(tools[name])
                assert native["inputSchema"]["properties"].pop("view") == {"type":"string","enum":["brief","today","recent","game_day"]}
                assert native["inputSchema"]["properties"].pop("client") == {"type":"string","enum":[
                    "Official","Bilibili","txwy","YoStarEN","YoStarJP","YoStarKR"]}
                assert "view=game_day" in tools[name]["description"]
                assert native == contract(spec) and "view=brief" in tools[name]["description"]
                assert "view=today" in tools[name]["description"] and "view=recent" in tools[name]["description"]
                assert all(word in tools[name]["description"] for word in ("review_step","check_account","check_queue"))
                assert "can_preview_remaining" in tools[name]["description"]
                assert "activity" in tools[name]["description"]
                assert "completed_tasks" in tools[name]["description"]
                assert "confirmed_at" in tools[name]["description"]
            elif name == "maa_stop":
                native = contract(tools[name])
                assert native["inputSchema"]["properties"].pop("workflow_id") == {"type":"string","pattern":"^[a-f0-9]{32}$"}
                assert native == contract(spec)
                assert "WORKFLOW_CHANGED" in tools[name]["description"]
            elif name == "maa_updates":
                assert {**tools[name], "description": spec["description"]} == spec
                assert "resource_update" in tools[name]["description"]
                assert "program_update" in tools[name]["description"] and "restart_pending" in tools[name]["description"]
                assert tools[name]["annotations"]["readOnlyHint"]
            elif name == "maa_catalog":
                native=contract(tools[name])
                assert native["inputSchema"]["properties"].pop("tool")=={"type":"string"}
                assert native["inputSchema"]["properties"].pop("arguments")=={"type":"object"}
                assert native==contract(spec)
                assert "mcp_tools" in tools[name]["description"]
            elif name == "maa_wait_event":
                notice="profile_return_unconfirmed 提示核对 MAA 配置，已完成的队列无需重跑。"
                assert notice in tools[name]["description"]
                assert {**tools[name],"description":tools[name]["description"].replace(notice,"")}==spec
            else:
                assert tools[name] == spec,name
        assert set(tools) == set(legacy.TOOLS) | {"maa_" + name for name in
            ("inventory", "emulators", "connect", "verify", "setup", "self_update", "desktop_status", "confirm_agreement", "schedule")}
        assert tools["maa_schedule"]["annotations"]["readOnlyHint"]
        assert tools["maa_schedule"]["inputSchema"]["properties"]["view"]["enum"]==["recent"]
        assert "recent.triggers" in tools["maa_schedule"]["description"]
        assert "clock_blocked" in tools["maa_schedule"]["description"]
        assert "reset_window" in tools["maa_schedule"]["description"]
        for name in ("connect", "setup", "verify", "confirm_agreement"):
            assert not tools["maa_" + name]["annotations"]["readOnlyHint"]
        assert tools["maa_self_update"]["annotations"]["readOnlyHint"]
        for name in set(tools) - set(legacy.TOOLS):
            props = tools[name]["inputSchema"]["properties"]
            if name=="maa_confirm_agreement":
                assert set(props)=={"accept"} and tools[name]["annotations"]["destructiveHint"]
                continue
            if name == "maa_self_update":
                assert props == {"view":{"type":"string","enum":["rollback"]}}
                continue
            if name == "maa_schedule":
                assert set(props) == {"view"} and props["view"]["type"] == "string"
                continue
            if name == "maa_setup":
                assert set(props) == {"index", "client", "resume", "account"}
                assert props["account"]["type"] == "string"
            else:
                assert not (set(props) - {"index", "client", "resume"})
        def once(*args, payload=None):
            proc = subprocess.run([str(exe), *args], input=payload, capture_output=True, cwd=root, env=c.env, timeout=20)
            value = json.loads(proc.stdout)
            assert proc.returncode == (0 if value.get("ok", True) else 1), value
            return value
        index=once("call", "maa_catalog")
        assert index["ok"] and index["version"]==info["serverInfo"]["version"] and index["examples_for"]=="maa_plan"
        assert index["mcp_tools"]==list(tools) and index["lookup"]==dict(tool="maa_plan")
        for name, entry in tools.items():
            result=once("call","maa_catalog","-",payload=json.dumps({"tool":name}).encode())
            assert result["tool"]==entry and result["version"]==index["version"],name
            if "examples" in result:
                assert entry["annotations"]["readOnlyHint"] and all(isinstance(item,dict) for item in result["examples"])
                assert not any(k in item for item in result["examples"] for k in ("allow","plan_id","workflow_id","accept"))
            if name=="maa_start": assert result["arguments_from"]==["maa_plan.start_request"]
            if name=="maa_stop": assert result["arguments_from"]==["maa_start.stop_request","maa_status.activity.stop_request"]
        c.call(811,"catalog",tool="maa_status")
        snippet=c.receive(811)["result"]["structuredContent"]
        assert snippet["tool"]==tools["maa_status"] and dict(view="brief") in snippet["examples"]
        unknown=once("call","maa_catalog","-",payload=b'{"tool":"private-missing-name"}')
        assert unknown["code"]=="UNKNOWN_TOOL" and not unknown["submitted"] and unknown["mcp_tools"]==list(tools)
        assert "private-missing-name" not in json.dumps(unknown)
        assert not (root/"workflow.json").exists() and not (root/"bootstrap-v1.json").exists()
        assert not list(root.glob("request-*.json"))
        print("Local catalog matched all tool schemas. No target invoked, no fake approvals or plan IDs.")
        def check_shape(name,args):
            reply=once("call","maa_catalog","-",payload=json.dumps(dict(tool=name,arguments=args)).encode())
            assert reply["checked"]=="inputSchema" and reply["submitted"] is False and reply["tool_name"]==name
            assert reply["ok"]==reply["valid"] and "private" not in json.dumps(reply)
            assert "arguments" not in reply and "start_request" not in reply and "plan_id" not in reply.get("message","")
            return reply
        for name,params in (
                ("maa_plan",dict(scope="profiles",profiles=["private-A","private-B"])),
                ("maa_start",dict(plan_id="private-not-a-real-plan")),
                ("maa_setup",dict(account="private-label")),
                ("maa_confirm_agreement",dict(accept=True)),
                ("maa_configure",dict(changes={"private-setting":True})),
                ("maa_stop",{}),("maa_shutdown",dict(pid=1))):
            assert check_shape(name,params)["valid"]
        missing=once("call","maa_catalog","-",payload=b'{"arguments":{"accept":true}}')
        assert missing["code"]=="TOOL_REQUIRED" and not missing["submitted"]
        c.call(812,"catalog",tool="maa_status",arguments=dict(view="brief"))
        assert c.receive(812)["result"]["structuredContent"]["valid"]
        assert not (root/"workflow.json").exists() and not (root/"bootstrap-v1.json").exists()
        assert not list(root.glob("request-*.json")) and not list(root.glob("cancel-*"))
        print("Catalog validation never dispatched a tool or checked the state of a real plan.")
        for target,values,path,rule in (
                ("maa_plan",dict(allow=["medicine","private-value"]),"$.allow[1]","enum"),
                ("maa_plan",dict(profiles=["private-value","private-value"]),"$.profiles[1]","uniqueItems"),
                ("maa_start",dict(plan_id="private-plan",profiles=[None]),"$.profiles[0]","type"),
                ("maa_status",dict(view="private-value"),"$.view","enum"),
                ("maa_accounts",dict(sync="private-value"),"$.sync","type"),
                ("maa_confirm_agreement",{},"$.accept","required"),
                ("maa_wait_event",dict(timeout=26),"$.timeout","maximum"),
                ("maa_stop",dict(workflow_id="a"*32+"\n"),"$.workflow_id","pattern"),
                ("maa_setup",{"private-field":"private-value"},"$","additionalProperties")):
            invalid=once("call",target,"-",payload=json.dumps(values).encode())
            assert invalid["code"]=="INVALID_ARGUMENT" and invalid["submitted"] is False and invalid["retryable"] is False, target
            assert invalid["lookup"]==dict(tool=target) and "private" not in json.dumps(invalid)
            assert invalid["argument_error"]["path"]==path and invalid["argument_error"]["rule"]==rule
            shape=check_shape(target,values)
            assert not shape["valid"] and shape["argument_error"]==invalid["argument_error"]
            if target=="maa_status":
                assert invalid["argument_error"]["expected"]==tools[target]["inputSchema"]["properties"]["view"]["enum"]
        assert not (root/"workflow.json").exists() and not list(root.glob("request-*.json"))
        print("Precise input paths, supported values, required fields and array positions without echoing private values passed.")
        # An entry that starts after its caller timed out receives no payload.
        # Explicit stdin with EOF must not turn into default arguments.
        for raw in (b"", b"\r\n", b'{"query":'):
            assert not once("call", "maa_catalog", "-", payload=raw)["ok"]
        offline = once("call", "maa_desktop_status")
        assert offline["code"] == "DESKTOP_REQUIRED" and not offline["readiness"]["ready"]
        assert offline["readiness"]["next_action"] == "open_desktop"
        assert not (root / "bootstrap-v1.json").exists()
        compact = once("call", "maa_status", '{"view":"brief"}')
        assert not compact["ok"] and not compact["live"] and compact["code"] == "LIVE_STATUS_UNVERIFIED"
        today = once("call", "maa_status", '{"view":"today"}')
        assert today["ok"] and today["view"] == "today" and today["items"] == [] and today["confirmed"] == 0
        assert "setup" not in today and "activity" not in today and "workflow" not in today
        recent = once("call", "maa_status", '{"view":"recent"}')
        assert recent["ok"] and recent["view"] == "recent" and not recent["items"]
        assert recent["confirmed"] == recent["aa_confirmed"] == recent["timer_confirmed"] == 0
        assert not any(k in recent for k in ("activity","workflow","setup","gui"))
        missing = once("call","maa_status",'{"view":"game_day"}')
        assert not missing["ok"] and missing["code"]=="GAME_CLOCK_REQUIRED"
        assert missing["next_action"]=="choose_client"
        assert missing["clients"]==tools["maa_status"]["inputSchema"]["properties"]["client"]["enum"]
        game = once("call","maa_status",'{"view":"game_day","client":"YoStarEN"}')
        assert game["ok"] and game["view"]=="game_day" and game["reference_client"]=="YoStarEN"
        assert game["client_source"]=="explicit" and game["server_offset"]=="-07:00"
        assert game["timer_reset_crossings"]==0
        assert game["items"]==[] and game["confirmed"]==0 and game["since"]<=game["as_of"]
        assert not any(k in game for k in ("activity","workflow","setup","gui"))
        assert not (root/"timer-history-v1.json").exists()
        assert not (root/"workflow.json").exists()
        assert compact["activity"]["state"] == "unavailable" and "gui" not in compact
        assert not (root / "bootstrap-v1.json").exists() and not (root / "workflow.json").exists()
        assert once("call", "maa_docs", "-", payload='{"query":"应用保活"}'.encode())["hits"]
        assert not once("call", "maa_start", '{"scope":"everything"}')["ok"]
        assert not once("call", "maa_setup", '{"account":true}')["ok"]
        assert not once("call", "maa_confirm_agreement", '{"accept":"true"}')["ok"]
        assert not once("call", "maa_unknown")["ok"]
        assert once("start", "--help", "--json") == tools["maa_start"]
        for topic in ("start","status","plan","stop","setup","schedule"):
            assert once("help",topic,"--json")==tools["maa_"+topic]
        assert not (root/"workflow.json").exists() and not list(root.glob("request-*.json"))
        c.call(3, "docs", query="应用保活")
        answer = c.receive(3)["result"]
        assert not answer["isError"] and "触控增强" in answer["structuredContent"]["hits"][0]["section"]
        assert json.loads(answer["content"][0]["text"]) == answer["structuredContent"]
        c.send("tools/call", name="maa_stop")
        c.send("ping", "safe")
        assert c.receive("safe")["result"] == {}
        assert not list(root.glob("request-*.json"))
        for name, args in [("accounts", {"sync":"no"}), ("setup", {"command":"ignored"}),
                           ("schedule", {"view":"future"}), ("schedule", {"view":True}),
                           ("schedule", {"view":"recent", "allow":["all"]}),
                           ("status", {"view":"future"}), ("status", {"view":1}),
                           ("status", {"view":"recent","allow":["stone"]}),
                           ("status", {"view":"brief","allow":["stone"]}),
                           ("status", {"view":"game_day","client":"wrong"}),
                           ("status", {"view":"game_day","client":"official"}),
                           ("status", {"view":"recent","client":"Official"}),
                           ("status", {"client":"Official"}),
                           ("confirm_agreement", {}), ("confirm_agreement", {"accept":"yes"}),
                           ("setup", {"offline_maa":"blocked"}), ("setup", {"host":"blocked"}),
                           ("connect", {"provider":"blocked"}), ("self_update", {"apply":True}),
                           ("self_update", {"rollback":True}), ("self_update", {"view":"rollback","rollback":True}),
                           ("self_update", {"view":"apply"}),
                           ("start", {"scope":"everything"}), ("wait_event", {"after":-1}),
                           ("shutdown", {}), ("connect", {"replace":1}), ("start", {"allow":["all"]}),
                           ("start", {"profiles":["one","one"]}), ("emulators", {"index":-1})]:
            c.call(name, name, **args)
            result = c.receive(name)["result"]
            assert result["isError"] and not result["structuredContent"]["ok"], name
        for data, code in [(b"{",-32700), (b"[]",-32600), (b"X" * 1048577,-32600),
                           (b'{"jsonrpc":"2.0","id":1,"method":"ping","params":{"bad":"\xff"}}',-32700),
                           (b'{"jsonrpc":"2.0","id":1,"method":"ping","method":"ping"}',-32700),
                           (b'{"jsonrpc":"2.0","id":1,"method":"ping","params":{"bad":1,"bad":2}}',-32700)]:
            c.raw(data)
            assert c.receive()["error"]["code"] == code
        c.send("ping", 4)
        assert c.receive(4)["result"] == {}

        # The two outstanding polls must never block stop. This job has no running GUI,
        # and cancels before the connection code can even read the registry.
        job = root / "workflow.json"
        token = "a" * 32
        job.write_text(json.dumps(dict(scope="profiles", state="preparing", id=token, next_profile="fixture")))
        for rid in (10, 11, 12):
            c.call(rid, "wait_event", timeout=25)
        assert c.receive(12)["error"]["code"] == -32603
        c.call(13, "stop")
        assert c.receive(13, timeout=3)["result"]["structuredContent"]["state"] == "stopping"
        assert (root / ("cancel-" + token)).exists()
        job.unlink()
        for rid in (10, 11):
            c.send("notifications/cancelled", requestId=rid)
        cancelled = [c.messages.get(timeout=3) for _ in range(2)]
        assert {msg["id"] for msg in cancelled} == {10, 11}
        assert all(msg["result"]["structuredContent"]["events"] == [] for msg in cancelled)

        # Verify the only image block comes from the bridge, not a host file reference.
        c.call(20, "screenshot")
        identity = dict(pid=1919, client="Official", address="127.0.0.1:19999")
        respond(root, "status", platform="windows", connection="adb", idle=True, maa_dir=str(root / "gui"), **identity)
        respond(root, "capture_frame", png=PNG, width=1, height=1, **identity)
        result = c.receive(20)["result"]
        assert result["content"][1] == {"type":"image", "mimeType":"image/png", "data":PNG}
        assert "png" not in result["structuredContent"] and not list(root.glob("*.png"))
        assert base64.b64decode(PNG).startswith(b"\x89PNG")
        c.send("logging/setLevel", 21, level="warning")
        assert c.receive(21)["result"] == {}
        with sqlite3.connect(root / "alerts.sqlite3") as db:
            db.execute("CREATE TABLE events(id INTEGER PRIMARY KEY,created REAL,kind TEXT,task TEXT,"
                       "workflow_id TEXT,receipt_id TEXT,idle_seconds INTEGER,code TEXT)")
            db.execute("INSERT INTO events VALUES(1,123,'stalled','private','private',NULL,4,'private')")
        db.close()
        pushed = c.receive(timeout=6)
        assert pushed["method"] == "notifications/message" and "private" not in json.dumps(pushed)
        assert pushed["params"]["data"]["task"] == "Unknown"
        c.call(22, "wait_event", timeout=0)
        assert c.receive(22)["result"]["structuredContent"]["next_cursor"] == 1
        meta = {NS+"protocolVersion":legacy.MODERN, NS+"clientCapabilities":{}}
        c.send("server/discover", 23, _meta=meta)
        discovery = c.receive(23)["result"]
        assert discovery["supportedVersions"] == [legacy.MODERN, *legacy.LEGACY]
        assert discovery["resultType"] == "complete" and NS+"serverInfo" in discovery["_meta"]
        c.send("logging/setLevel", 24, _meta=meta, level="debug")
        assert c.receive(24)["error"]["code"] == -32601
        c.send("tools/list", 25, _meta={NS+"protocolVersion":"invalid"})
        assert c.receive(25)["error"]["code"] == -32022
        c.send("tools/list", 26, _meta={NS+"protocolVersion":legacy.MODERN})
        assert c.receive(26)["error"]["code"] == -32602
        c.send("initialize", 27, protocolVersion="2024-11-05")
        assert c.receive(27)["result"]["protocolVersion"] == "2024-11-05"
        c.call(28, "catalog", tool="maa_plan")
        old_client=c.receive(28)["result"]
        assert "structuredContent" not in old_client
        assert json.loads(old_client["content"][0]["text"])["tool"]==tools["maa_plan"]
        c.call(29, "wait_event", after=1, timeout=25)
    finally:
        c.close()
    assert c.receive(29)["result"]["isError"] is False
    print("Native MCP transport, schemas, validation, alert redaction, concurrent stop, inline PNG and EOF passed")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="AA MCP 测试 ") as folder:
        check(Path(sys.argv[1]).resolve(), Path(folder))
