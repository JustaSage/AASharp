"""Exercise stdio alerts with a synthetic monitor. No MAA or emulator is opened."""
import json
import os
from pathlib import Path
from queue import Empty, Queue
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"))
import mcp_server as m
import maa_agent
from maa_monitor import Monitor as GuiMonitor


class Monitor:
    def __init__(self):
        self.ticked=threading.Event()
        self.closed=threading.Event()
        self.lock=threading.Lock()
        self.events=[{"id":1,"kind":"needs_attention"}]  # History from before connection.

    def latest(self):
        with self.lock:
            return len(self.events)

    def add(self,kind):
        with self.lock:
            self.events.append(dict(id=len(self.events)+1,kind=kind,task="Fight",idle_seconds=5,
                                    actions=["maa_status","secret"],account="secret",raw_log="secret"))

    def tick(self):
        self.ticked.set()

    def read(self,after,timeout):
        with self.lock:
            return {"ok":True,"events":self.events[after:],"next_cursor":len(self.events)}

    def close(self):
        self.closed.set()


class Client:
    def __init__(self,monitor=None):
        self.monitor=monitor if monitor is not None else Monitor()
        self.responses=Queue()
        read_fd,write_fd=os.pipe()
        self.input=os.fdopen(write_fd,"wb",buffering=0)
        self.server_in=os.fdopen(read_fd,"rb")
        read_fd,write_fd=os.pipe()
        self.output=os.fdopen(read_fd,"r",encoding="utf-8")
        self.server_out=os.fdopen(write_fd,"w",encoding="utf-8")
        def receive():
            for line in self.output:
                self.responses.put(json.loads(line))
        self.receiver=threading.Thread(target=receive,daemon=True)
        self.server=threading.Thread(target=m.main,args=(self.server_in,self.server_out,lambda:self.monitor,.01),daemon=True)
        self.receiver.start()
        self.server.start()

    def send(self,method,id=None,**params):
        req={"jsonrpc":"2.0","method":method,"params":params}
        if id is not None:
            req["id"]=id
        self.input.write((json.dumps(req)+"\n").encode("utf-8"))

    def next(self):
        return self.responses.get(timeout=3)

    def quiet(self):
        try:
            message=self.responses.get(timeout=.06)
        except Empty:
            return
        raise AssertionError("Unexpected JSON-RPC message: "+str(message))

    def close(self):
        self.input.close()
        self.server.join(4)
        if self.server.is_alive():
            raise AssertionError("stdio server still running after EOF")
        if isinstance(self.monitor,Monitor) and self.monitor.ticked.is_set() and not self.monitor.closed.is_set():
            raise AssertionError("monitor did not release its resources")
        self.server_in.close()
        self.server_out.close()
        self.receiver.join(2)
        self.output.close()

class Alerts(unittest.TestCase):
    def setUp(self):
        self.c=Client()
        self.addCleanup(self.c.close)

    def legacy(self):
        c=self.c
        c.send("initialize",1,protocolVersion="2025-11-25",capabilities={})
        self.assertIn("logging",c.next()["result"]["capabilities"])
        c.send("notifications/initialized")
        self.assertTrue(c.monitor.ticked.wait(2))

    def test_legacy_push_while_client_idle_and_filtering(self):
        self.legacy()
        c=self.c
        c.quiet()  # History is available via the cursor tool, not unsolicited replay.
        c.monitor.add("stalled")
        notice=c.next()
        self.assertEqual(notice["method"],"notifications/message")
        self.assertNotIn("id",notice)
        self.assertEqual(notice["params"]["level"],"warning")
        self.assertEqual(notice["params"]["data"],{"id":2,"kind":"stalled","task":"Fight","idle_seconds":5,"actions":["maa_status"]})
        c.send("logging/setLevel",2,level="error")
        self.assertEqual(c.next()["result"],{})
        c.monitor.add("stalled")
        c.monitor.add("task_failed")
        notice=c.next()
        self.assertEqual(notice["params"]["data"]["id"],4)
        self.assertEqual(notice["params"]["level"],"error")
        c.send("logging/setLevel",3,level="not-a-level")
        self.assertEqual(c.next()["error"]["code"],-32602)
        c.quiet()

    def test_modern_monitors_without_unsolicited_notifications(self):
        c=self.c
        meta={m.NS+"protocolVersion":m.MODERN,m.NS+"clientCapabilities":{}}
        c.send("server/discover",1,_meta=meta)
        self.assertNotIn("logging",c.next()["result"]["capabilities"])
        self.assertTrue(c.monitor.ticked.wait(2))
        c.send("logging/setLevel",2,level="debug",_meta=meta)
        self.assertEqual(c.next()["error"]["code"],-32601)
        c.monitor.add("task_failed")
        c.quiet()
        c.send("tools/list",3,_meta=meta)
        wait=next(t for t in c.next()["result"]["tools"] if t["name"]=="maa_wait_event")
        self.assertTrue(wait["annotations"]["readOnlyHint"])
        self.assertEqual(wait["inputSchema"]["properties"]["timeout"]["maximum"],25)
        record={"ok":True,"events":[{"kind":"task_failed","id":2}],"next_cursor":2}
        with patch.object(m,"dispatch",return_value=record) as dispatch:
            c.send("tools/call",4,name="maa_wait_event",arguments={"after":1,"timeout":0},_meta=meta)
            self.assertEqual(c.next()["result"]["structuredContent"],record)
            dispatch.assert_called_once_with("wait_event",{"after":1,"timeout":0})
        c.quiet()

    def test_malformed_input_does_not_interrupt_the_session(self):
        self.legacy()
        c=self.c
        for value in ([],{},None,True):
            c.send("logging/setLevel",2,level=value)
            self.assertEqual(c.next()["error"]["code"],-32602)
            c.send("tools/call",3,name="maa_wait_event",arguments={"workflow_id":value,"timeout":0})
            self.assertTrue(c.next()["result"]["isError"])
        self.assertIsNone(m.public_alert({"kind":[],"id":2}))
        self.assertIsNone(m.public_alert({"kind":{},"id":2}))
        self.assertEqual(m.public_alert({"kind":"stalled","id":2,"task":[],"workflow_id":{},
                                        "actions":[{},[]]})["params"]["data"],{"kind":"stalled","id":2,"actions":[]})
        c.send("ping",4)
        self.assertEqual(c.next()["id"],4)

    def test_wait_does_not_block_status_or_legacy_log_output(self):
        self.legacy()
        c=self.c
        waiting,released=threading.Event(),threading.Event()
        def dispatch(name,args):
            if name=="status":
                return {"ok":True}
            self.assertEqual(name,"wait_event")
            self.assertEqual(args,{"after":1,"timeout":1})
            waiting.set()
            if not released.wait(3):
                raise RuntimeError("blocked input")
            return {"ok":True,"events":[{"id":2}],"next_cursor":2}
        with patch.object(m,"dispatch",side_effect=dispatch):
            try:
                c.send("tools/call",2,name="maa_wait_event",arguments={"after":1,"timeout":25})
                self.assertTrue(waiting.wait(2))
                c.send("tools/call",3,name="maa_status")
                self.assertEqual(c.next()["id"],3)
                c.monitor.add("task_failed")
                self.assertEqual(c.next()["method"],"notifications/message")
            finally:
                released.set()
            self.assertEqual(c.next()["id"],2)


class JournalIntegration(unittest.TestCase):
    def test_terminal_event_is_pushed_then_replayed_by_cursor(self):
        with tempfile.TemporaryDirectory() as d, patch.object(maa_agent,"DIR",Path(d)/"mailbox"):
            c=Client(GuiMonitor())
            try:
                c.send("initialize",1,protocolVersion="2025-11-25",capabilities={})
                self.assertEqual(c.next()["id"],1)
                c.send("notifications/initialized")
                c.send("ping",2)
                self.assertEqual(c.next()["id"],2)
                self.assertFalse(maa_agent.DIR.exists())
                wid="1"*32
                maa_agent.atomic(maa_agent.DIR/"workflow.json",{"id":wid,"state":"failed","request":{"task":"Fight"},
                                                               "error":"private account details"})
                notice=c.next()["params"]
                self.assertEqual(notice["level"],"error")
                self.assertEqual(notice["data"]["workflow_id"],wid)
                self.assertEqual(notice["data"]["kind"],"workflow_failed")
                self.assertNotIn("private",json.dumps(notice))
                c.send("tools/call",3,name="maa_wait_event",arguments={"after":0,"workflow_id":wid,"timeout":0})
                page=c.next()["result"]["structuredContent"]
                self.assertEqual([e["id"] for e in page["events"]],[notice["data"]["id"]])
                c.send("tools/call",4,name="maa_wait_event",arguments={"after":page["next_cursor"],"timeout":0})
                self.assertEqual(c.next()["result"]["structuredContent"]["events"],[])
            finally:
                c.close()
