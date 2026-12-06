"""Sanitized v6.23.3 WPF/MaaMacGui log fixtures. No network or game operations."""
import datetime
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import maa_updates as updates


class UpdateLogTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.log = self.root / "debug/gui.log"
        self.log.parent.mkdir()
        self.cache = self.root / "user-cache"
        self.gui = {"platform": "windows", "maa_dir": str(self.root), "pid": 502}
        self.stamp = "2026-12-07 03:41:03.132"
        self.now = datetime.datetime.fromisoformat(self.stamp).timestamp() + 10

    def put(self, source, msg, level="INF"):
        with self.log.open("a", encoding="utf-8", newline="\n") as f:
            print(f"[{self.stamp}][{level}][{source}]  <2> {msg}", file=f)

    def read(self, **kwargs):
        return updates.check_updates(self.gui, self.cache, now=kwargs.get("now", self.now))

    def assertStates(self, program="unknown", resources="unknown", **kwargs):
        self.assertEqual(self.read(**kwargs), {"program": program, "resources": resources})

    def test_independent_available_error_and_application(self):
        self.put("VersionUpdateDialogViewModel", "New version found: \"v6.24.0\"")
        self.put("ResourceUpdater", "New version found: 2026-12-07+00:00:05.000, private release text")
        self.assertStates("available", "available")
        self.put("ResourceUpdater", "Failed to check resource update from GitHub", "ERR")
        self.assertStates("available", "failed")
        self.put("Bootstrapper", "Delegated pending update completed successfully")
        self.assertStates("applied", "failed")
        self.put("VersionUpdateDialogViewModel", "Failed to get update info from MAA API.", "ERR")
        self.assertStates("failed", "failed")
        self.assertNotIn("private release text", next(self.cache.glob("*.json")).read_text())

    def test_real_install_http_200_and_304_are_not_latest(self):
        self.put("ConfigFactory", "Configuration Root.Update.Name has been set: `null` -> `v6.24.0`, save scheduled")
        self.assertStates("available")
        self.put("HttpResponseLoggingExtension", "HTTP: NotModified GET https://api.maa.plus/MaaAssistantArknights/api/version/summary.json \"etag\" Mon, 07 Dec 2026 00:00:00 GMT 23ms")
        self.put("HttpResponseLoggingExtension", "HTTP: OK GET https://mirrorchyan.com/api/resources/MaaResource/latest?cdk=secret null null 120ms")
        self.put("Bootstrapper", "Version v6.23.3")
        self.put("TaskQueueViewModel", "开始任务: 更新数据 (仓库识别)")
        self.put("TaskQueueViewModel", "New version found: v99.0.0")
        self.log.with_name("asst.log").write_text("asst::WordOcr | 正在获取更新\n")
        self.assertStates()
        self.assertNotIn("secret", next(self.cache.glob("*.json")).read_text())

    def test_active_expires_even_when_unchanged_and_offline_never_blocks(self):
        self.put("Bootstrapper", "Pending update package detected, applying before full startup")
        self.assertStates("in_progress")
        self.assertStates(now=self.now + 601)
        del self.gui["pid"]
        self.assertStates()
        self.put("Bootstrapper", "Pending update package could not be applied, continuing with normal startup", "WRN")
        self.assertStates("failed")
        self.assertStates(now=self.now + 86401)

    def test_gui_queue_is_not_an_attributed_recent_updater_record(self):
        # WPF snapshots omit the timestamp and origin and can keep old text.
        self.gui["logs"] = ["资源已是最新版本", "MirrorChyan OTA package ready after retry."]
        self.assertStates()
        self.put("VersionUpdateDialogViewModel", "MirrorChyan returned full package, OTA may be building. Will retry after 10s.")
        self.assertStates("available")

    def test_cached_no_reparse_appends_only_and_does_not_parse_partial_line(self):
        self.put("ResourceUpdater", "New version found: 2026-12-07+08:00:00.233, notes")
        self.assertStates(resources="available")
        with patch.object(updates, "_parse", side_effect=AssertionError("reparsed unchanged logfile")):
            self.assertStates(resources="available")
        partial = f"[{self.stamp}][INF][VersionUpdateDialogViewModel] <3> New version found: v9.0"
        with self.log.open("ab") as f:
            f.write(partial.encode())
        self.assertStates(resources="available")
        with self.log.open("ab") as f:
            f.write(b".1\n")
        parse = updates._parse
        with patch.object(updates, "_parse", wraps=parse) as mock:
            self.assertStates("available", "available")
            self.assertEqual(mock.call_count, 1)
            self.assertNotIn(b"ResourceUpdater", mock.call_args.args[0])

    def test_session_rotation_truncation_and_missing_reset(self):
        self.put("VersionUpdateDialogViewModel", "New version found: v6.24.0")
        self.assertStates("available")
        self.put("Bootstrapper", "MaaAssistantArknights GUI started")
        self.assertStates()
        self.put("Bootstrapper", "Pending update package detected, applying before full startup")
        self.assertStates("in_progress")
        self.log.rename(self.log.parent / "gui.bak.log")
        self.assertStates()
        self.put("ResourceUpdater", "Failed to reload resource after import", "ERR")
        self.assertStates(resources="failed")
        self.log.write_bytes(b"x\n")
        self.assertStates()

    def test_private_cache_corrupt_or_foreign_fields_not_forwarded(self):
        self.put("ResourceUpdater", "Failed to reload resource after import")
        self.assertStates(resources="failed")
        f = next(self.cache.glob("*.json"))
        entry = json.loads(f.read_text())
        entry["state"]["private"] = ["available", self.now]
        f.write_text(json.dumps(entry))
        self.assertStates(resources="failed")
        f.write_bytes(b"invalid")
        self.assertStates(resources="failed")
        self.gui["maa_dir"] = "relative"
        self.assertStates()

    def test_cold_scan_is_bounded_and_ignores_incomplete_first_line(self):
        self.put("VersionUpdateDialogViewModel", "New version found: v6.24.0")
        with self.log.open("ab") as f:
            f.write(b"x" * (updates._LIMIT + 2048) + b"\n")
        self.put("ResourceUpdater", "Failed to reload resource after import")
        self.assertStates(resources="failed")

    def test_mac_resource_comparison_log_is_independent_of_sparkle(self):
        self.gui = {"platform": "macos", "pid": 502}
        self.log = self.root / "Library/Containers/com.hguandl.MeoAsstMac/Data/Library/Application Support/debug/gui.log"
        self.log.parent.mkdir(parents=True)
        def emit(level, msg):
            with self.log.open("a", encoding="utf-8") as f:
                print(f"[{self.stamp.split('.')[0]}][{level}]{msg}", file=f)
        with patch.object(Path, "home", return_value=self.root):
            emit("info", "资源已是最新版本")
            self.assertStates(resources="latest")
            emit("trace", "内置资源版本：示例 更新时间：2026-12-07")
            self.assertStates()
            emit("info", "发现新资源版本：2026-12-07")
            self.assertStates(resources="available")
            emit("error", "无法检查资源更新: private test details")
            self.assertStates(resources="failed")
            emit("info", "리소스가 최신 버전입니다.")
            self.assertStates(resources="latest")


if __name__ == "__main__":
    unittest.main()
