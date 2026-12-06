"""Offline checks for the local alert log. No real GUI or device is used."""

from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest

SCRIPTS = Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"
sys.path.insert(0, str(SCRIPTS))
from maa_events import EventStore


class EventStoreTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / "mailbox"
        self.store = EventStore(self.root)

    def test_read_and_invalid_requests_do_not_create_mailbox(self):
        self.assertEqual(self.store.latest(), 0)
        self.assertEqual(self.store.read(), {"ok": True, "events": [], "next_cursor": 0, "cursor_lost": False})
        for args in ({"after": -1}, {"after": True}, {"after": 2**63}, {"timeout": 26}, {"timeout": .5},
                     {"workflow_id": "user@example.com"}):
            with self.subTest(args=args), self.assertRaises(ValueError):
                self.store.read(**args)
        with self.assertRaises(ValueError):
            self.store.publish({"kind": "user@example.com"}, "key")
        self.assertFalse(self.root.exists())

    def test_only_allowed_fields_and_constants_are_stored(self):
        secret = "private-account@example.invalid"
        workflow, receipt = "b" * 32, "1" * 32
        self.store.publish({"kind": "task_failed", "task": "Roguelike", "workflow_id": workflow,
                            "receipt_id": receipt, "code": "connection", "idle_seconds": 600,
                            "reason": secret, "path": secret, "advice": secret, "actions": ["maa_start"],
                            "created": secret}, secret)
        self.store.publish(dict(kind="needs_attention", task=secret, receipt_id=secret,
                                workflow_id=secret, code=secret, idle_seconds=True), "other")
        first, second = EventStore(self.root).read()["events"]
        self.assertEqual(first["workflow_id"], workflow)
        self.assertEqual(first["receipt_id"], receipt)
        self.assertEqual(first["idle_seconds"], 600)
        self.assertEqual(first["code"], "connection")
        self.assertEqual(first["actions"], ["maa_status", "maa_diagnose"])
        self.assertIsInstance(first["created"], float)
        self.assertEqual(second["task"], "Unknown")
        self.assertEqual(set(second), {"id", "created", "kind", "task", "actions"})
        self.assertNotIn(secret, json.dumps([first, second]))
        self.assertNotIn(secret.encode(), self.store.path.read_bytes())

    def test_filtered_pages_do_not_skip_and_cursor_moves_past_other_workflows(self):
        self.store.PAGE = 1
        target = "a" * 32
        for i, owner in enumerate([None, target, None, target, None, None]):
            self.store.publish({"kind": "stalled", "workflow_id": owner}, str(i))
        page = self.store.read(workflow_id=target)
        self.assertEqual([e["id"] for e in page["events"]], [2])
        self.assertEqual(page["next_cursor"], 2)
        page = self.store.read(after=page["next_cursor"], workflow_id=target)
        self.assertEqual([e["id"] for e in page["events"]], [4])
        self.assertEqual(page["next_cursor"], 6)
        self.assertFalse(page["cursor_lost"])
        self.assertFalse(self.store.read(after=6, workflow_id=target)["events"])

    def test_retention_reset_duplicate_and_independent_cursors(self):
        self.store.KEEP = 3
        for i in range(5):
            self.assertTrue(self.store.publish({"kind": "progress_resumed"}, str(i)))
            self.assertFalse(self.store.publish({"kind": "progress_resumed"}, str(i)))
        for reader in (self.store, EventStore(self.root)):
            self.assertEqual(reader.latest(), 5)
            window = reader.read(after=1)
            self.assertTrue(window["cursor_lost"])
            self.assertEqual([e["id"] for e in window["events"]], [3, 4, 5])
            self.assertFalse(reader.read(after=2)["cursor_lost"])
            self.assertTrue(reader.read(after=100)["cursor_lost"])
            self.assertEqual(reader.read(after=100)["next_cursor"], 5)

    def test_concurrent_readers_and_writers_in_different_processes(self):
        write = ("import sys; sys.path.insert(0,sys.argv[1]); from maa_events import EventStore; "
                 "print(int(EventStore(sys.argv[2]).publish({'kind':'task_failed'},'same-failure')))")
        with ThreadPoolExecutor(max_workers=5) as pool:
            waiting = pool.submit(self.store.read, 0, 3)
            args = [sys.executable, "-B", "-c", write, str(SCRIPTS), str(self.root)]
            procs = [pool.submit(subprocess.check_output, args, text=True, timeout=5) for _ in range(4)]
            self.assertEqual(sum(int(p.result()) for p in procs), 1)
            self.assertEqual([e["id"] for e in waiting.result()["events"]], [1])
        self.assertEqual(self.store.latest(), 1)

    def test_read_waits_only_to_deadline_without_creating_an_empty_store(self):
        start = time.monotonic()
        self.assertEqual(self.store.read(timeout=1)["events"], [])
        self.assertGreaterEqual(time.monotonic() - start, .9)
        self.assertFalse(self.root.exists())


if __name__ == "__main__":
    unittest.main()
