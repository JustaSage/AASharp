"""Observer handoff, receipt correlation and offline delivery. Never controls a GUI."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"))
import maa_agent as a
from maa_monitor import Monitor, terminal_event
from maa_progress import Tracker


class MonitorTests(unittest.TestCase):
    def setUp(self):
        t=tempfile.TemporaryDirectory()
        self.addCleanup(t.cleanup)
        self.root=Path(t.name)
        self.now=100.
        self.snap=dict(pid=12, platform="windows", idle=False, tasks=[
            dict(type="Roguelike",status="Running")],run=dict(id="b"*32,state="running"))
        self.job=dict(id="a"*32,request=dict(task="Roguelike"),target=["windows",12],
                      receipt="b"*32,state="task")
        self.rpc=Mock(side_effect=lambda *args,**kwargs:self.snap.copy())

    def make(self):
        clock=lambda:self.now
        m=Monitor(self.root,tracker=Tracker(30,clock),clock=clock,rpc=self.rpc)
        self.addCleanup(m.close)
        return m

    def test_worker_stall_delivered_with_workflow_filter_and_one_observer(self):
        worker,host=self.make(),self.make()
        worker.observe(self.snap,self.job)
        self.now+=31
        host.observe(self.snap,self.job)
        worker.observe(self.snap,self.job)
        events=host.read(0,0,self.job["id"])["events"]
        self.assertEqual([e["kind"] for e in events],["stalled"])
        self.assertEqual(events[0]["task"],"Roguelike")
        self.assertEqual(events[0]["receipt_id"],self.job["receipt"])
        self.snap.update(idle=True,run=dict(id="b"*32,state="failed",evidence=["Roguelike:Error"]))
        self.snap["tasks"][0]["status"]="Error"
        worker.observe(self.snap,self.job)
        self.job.update(state="failed",failed_receipt=self.job["receipt"])
        terminal_event(worker.store,self.job)
        terminal_event(host.store,self.job)
        self.assertEqual([e["kind"] for e in host.read(events[0]["id"],0,self.job["id"])["events"]],["task_failed"])
        worker.close()
        (self.root/"windows.lock").touch()
        host.tick()
        self.rpc.assert_called_once_with("status",timeout=1.5)

    def test_missed_bridge_while_busy_is_reported_once(self):
        m=self.make()
        (self.root/"windows.lock").touch()
        a.atomic(self.root/"workflow.json",self.job)
        m.tick()
        self.rpc.side_effect=TimeoutError
        for delta in (3,16,4):
            self.now+=delta
            m.tick()
        self.assertEqual([e["kind"] for e in m.read(0,0,self.job["id"])["events"]],["bridge_unreachable"])
        self.assertEqual({c.args[0] for c in self.rpc.call_args_list},{"status"})

    def test_two_different_errors_in_one_gui_receipt(self):
        tracker=Mock()
        tracker.observe.return_value=[dict(kind="task_failed",task=task,source_key=task,receipt_id="b"*32)
                                      for task in ("Fight","Recruit")]
        m=Monitor(self.root,tracker=tracker,rpc=self.rpc)
        self.addCleanup(m.close)
        job=dict(self.job,request={"scope":"current"})
        m.observe(self.snap,job)
        terminal_event(m.store,dict(job,state="failed",failed_receipt=job["receipt"]))
        self.assertEqual([e["task"] for e in m.read(0,0,job["id"])["events"]],["Fight","Recruit"])

    def test_observer_rechecks_only_its_own_locked_record(self):
        m=self.make()
        busy=PermissionError("busy")
        busy.winerror=32
        job=dict(self.job,state="needs_attention")
        with patch.object(sys,"platform","win32"), patch.object(a.time,"sleep") as wait, \
             patch.object(a,"read",side_effect=[busy,job]) as read:
            m.tick()
        self.assertEqual([c.args[0] for c in read.call_args_list],[self.root/"workflow.json"]*2)
        wait.assert_called_once()
        self.rpc.assert_not_called()
        self.assertEqual(m.read(0,0,job["id"])["events"][0]["kind"],"needs_attention")

    def test_unclaimed_job_failure_survives_host_restart_without_raw_errors(self):
        a.atomic(self.root/"workflow.json",dict(self.job,state="needs_attention",error="private string"))
        m=self.make()
        m.tick()
        result=self.make().read(0,0,self.job["id"])
        self.assertEqual(result["events"][0]["kind"],"needs_attention")
        self.assertNotIn("private string",str(result))
        m.tick()
        self.assertEqual(m.latest(),result["next_cursor"])

    def test_no_old_receipt_for_manually_started_task(self):
        m=self.make()
        self.snap["run"]["state"]="completed"  # GUI kept the last bridge receipt.
        m.observe(self.snap,dict(self.job,state="completed"))
        self.now+=35
        m.observe(self.snap,dict(self.job,state="completed"))
        event=m.read()["events"][0]
        self.assertNotIn("workflow_id",event)
        self.assertNotIn("receipt_id",event)

    def test_empty_mailbox_is_not_installed_by_observer(self):
        m=self.make()
        m.tick()
        self.assertEqual(m.read()["events"],[])
        self.assertEqual(list(self.root.iterdir()),[])
