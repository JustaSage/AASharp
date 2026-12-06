"""Synthetic accessibility and OCR fixtures. No emulator, APK or account required."""
import importlib.util
from pathlib import Path
import tempfile
import os
import struct
import subprocess
import sys
import unittest
from unittest.mock import Mock, patch

MODULE = Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts/accounts.py"
SPEC = importlib.util.spec_from_file_location("account_discovery", MODULE)
ac = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(ac)
A, B, C, D = "123****1001", "123****1002", "123****1003", "123****1004"
PKG = ac.PACKAGES["Official"]


def tree(rows, scroll=True, client="Official", package=None):
    package = package or ac.PACKAGES[client]
    nodes = ''.join(f'<node package="{package}" resource-id="{package}:id/account_name" '
                    f'text="{text}" bounds="[100,{100+idx*70}][400,{160+idx*70}]"/>' for idx, text in enumerate(rows))
    return (f'<?xml version="1.0"?><hierarchy><node package="{package}" class="android.widget.ListView" '
            f'resource-id="{package}:id/account_list" scrollable="{str(scroll).lower()}" '
            f'bounds="[50,80][520,440]">{nodes}</node></hierarchy>\nUI hierchary dumped to: /dev/tty')


def page(names, scroll=True):
    return ac._xml_page(tree(names, scroll), "Official")


class AccountTest(unittest.TestCase):
    def discover(self, pages, *args, **kwargs):
        with patch.object(ac, "_Device") as cls, patch.object(ac.time, "sleep"):
            device = cls.return_value
            device.page.side_effect = iter(pages)
            device.png = b"fixture"
            result = ac.discover("adb.exe", "127.0.0.1:5555", "Official", *args, **kwargs)
            return result, device

    def test_official_and_regional_selectors(self):
        self.assertEqual(ac.selectors([A, B], "Official"), [A, B])
        self.assertEqual(ac.selectors(["玩家甲", "玩家乙"], "Bilibili"), ["玩家甲", "玩家乙"])
        for client in ("txwy", "YoStarKR"):
            emails = ["ab****01@gmail.com", "ab****02@gmail.com"]
            self.assertEqual(ac.selectors(emails, client), ["01@gmail.com", "02@gmail.com"])
            with self.assertRaises(ValueError):
                ac.selectors(["ab****01@gmail.com", "cd****01@gmail.com", "ab****02@gmail.com"], client)
        for bad, client in [([A, A], "Official"), ([A[:3]], "Official"), (["昵称"], "YoStarJP"),
                            (["玩家", "玩家甲"], "Bilibili"), (["删除账号"], "Bilibili"),
                            (["登录记录"], "Bilibili"), (["13912345678"], "Official")]:
            with self.subTest(client=client, bad=bad), self.assertRaises(ValueError):
                ac.validate_accounts(bad, client)

    def test_read_native_list_ignore_other_apps_and_invalid_rows(self):
        self.assertEqual(page([A, B], False)["rows"], [A, B])
        self.assertFalse(ac._xml_page(tree([A], package="com.example.app"), "Official"))
        self.assertIn("blocked", page([A, "123****…"]))
        self.assertEqual(ac._xml_page(tree(["阿甲", "阿乙"], client="Bilibili"), "Bilibili")["rows"],
                         ["阿甲", "阿乙"])
        self.assertFalse(ac._xml_page("<!DOCTYPE x><hierarchy></hierarchy>", "Official"))

    def test_only_explicit_account_entry_clicks(self):
        def button(text):
            xml = (f'<hierarchy><node package="{PKG}" text="{text}" clickable="true" enabled="true" '
                   f'bounds="[400,50][600,100]"/></hierarchy>')
            return ac._xml_page(xml, "Official")
        for dangerous in ("账号登出", "登录", "继续", "注销账号", "删除账号", "切换账号", "确认", "清除数据", "验证码登录"):
            self.assertNotIn("tap", button(dangerous), dangerous)
        p = page([A, B], False)
        result, device = self.discover([button("账号管理"), button("展开账号列表"), p, p])
        self.assertTrue(result["complete"])
        self.assertEqual(result["accounts"], [A, B])
        self.assertEqual([c.args[0] for c in device.act.call_args_list], ["tap", "tap"])

    def test_traverses_both_edges_and_deduplicates_overlap(self):
        first, mid, last = page([A, B]), page([B, C]), page([C, D])
        result, device = self.discover([mid, first, first, first, mid, last, last, last, last])
        self.assertTrue(result["complete"], result)
        self.assertEqual(result["accounts"], [A, B, C, D])
        self.assertEqual([c.args[0] for c in device.act.call_args_list], ["up"] * 3 + ["down"] * 4)

    def test_ambiguous_or_incomplete_never_returns_partial_list(self):
        first, mid, last = page([A, B]), page([B, C]), page([C, D])
        for pages in ([page([A, A])], [first, first, first, last], [first, {}, first],
                      [first, first, first, mid, last], [page([A], False), page([B], False)]):
            with self.subTest(pages=pages):
                result, _ = self.discover(pages, max_pages=2)
                self.assertFalse(result["complete"], result)
                self.assertFalse(result["accounts"])
        result, device = self.discover([first], navigate=False)
        self.assertFalse(result["ok"])
        device.act.assert_not_called()

    def test_protected_screen_does_not_capture_or_overwrite(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "screen.png"
            blocked = {"blocked": "验证", "sensitive": True}
            result, device = self.discover([blocked], screenshot_path=path)
            self.assertFalse(path.exists())
            self.assertFalse(result["complete"])
            device.act.assert_not_called()
            device.screen.assert_not_called()
            result, _ = self.discover([{"blocked": "不可读"}], screenshot_path=path)
            self.assertEqual(Path(result["screenshot"]), path.resolve())
            path.write_bytes(b"existing")
            result, _ = self.discover([{"blocked": "不可读"}], screenshot_path=path)
            self.assertNotIn("screenshot", result)
            self.assertEqual(path.read_bytes(), b"existing")

    def test_list_read_failure_retains_page_reason_without_a_partial_roster(self):
        for during_scroll in (True,False):
            with self.subTest(during_scroll=during_scroll):
                p=page([A,B],scroll=during_scroll)
                reason="历史列表有账号行无法唯一辨认，需查看本地截图"
                result,device=self.discover([p,{"blocked":reason}])
                self.assertFalse(result["ok"])
                self.assertFalse(result["complete"])
                self.assertEqual(result["accounts"],[])
                self.assertEqual(result["selectors"],[])
                self.assertIn(reason,result["reason"])
                self.assertEqual([c.args[0] for c in device.act.call_args_list],
                                 ["up"] if during_scroll else [])

    def test_ocr_uses_row_anchors_and_scales_screen(self):
        def line(t, x, y):
            return {"words": [{"x": 2*x, "y": 2*y, "text": t}]}
        data = {"lines": [line(A, 600, 403), line(B, 600, 459), line("登录", 600, 600)],
                "hits": {"AccountManagerTrashButton": [811, 401, 811, 460]}}
        result = ac._visual_page(data, "Official", 2560, 1440)
        self.assertEqual(result["rows"], [A, B])
        self.assertEqual(result["box"], (960, 750, 1550, 1100))
        data["lines"].pop(0)
        self.assertIn("blocked", ac._visual_page(data, "Official", 2560, 1440))
        data["lines"].append(line("请输入密码", 530, 50))
        self.assertTrue(ac._visual_page(data, "Official", 2560, 1440)["sensitive"])
        hits = {"hits": {"AccountManager": [780, 680]}}
        self.assertEqual(ac._visual_page(hits, "Official", 1280, 720)["tap"], (778, 678, 782, 682))

    def test_only_verified_return_to_title_sequence(self):
        def detect(hits, text=None):
            lines = [{"words": [{"x": 605, "y": 327, "text": text}]}] if text else []
            return ac._visual_page({"hits": hits, "lines": lines}, "Official", 1280, 720)
        settings = detect({"Settings": [51, 41], "MainUI": [261, 359]})
        back = detect({"BackToTitle": [76, 652]})
        popup = detect({"ReturnConfirm": [813, 481]}, "即将返回登录界面，是否继续？")
        self.assertNotIn("tap", detect({"ReturnConfirm": [813, 481]}, "确认删除当前账号？"))
        result, device = self.discover([popup])
        self.assertFalse(result["ok"])
        device.act.assert_not_called()
        p = page([A, B], False)
        result, device = self.discover([settings, back, popup, p, p])
        self.assertTrue(result["complete"])
        self.assertEqual(device.act.call_count, 3)

    @unittest.skipUnless(sys.platform=="win32" and os.getenv("MAA_TEST_VISION")=="1",
                         "set MAA_TEST_VISION=1 to exercise installed Windows OCR with synthetic data")
    def test_windows_ocr_reads_masked_rows_on_normalized_frame(self):
        try:
            from PIL import Image, ImageDraw, ImageFont
        except ImportError:
            self.skipTest("optional fixture drawing requires Pillow")
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)
            mark=root/"resource/template/WakeUp/AccountManager/AccountManagerTrashButton.png"
            mark.parent.mkdir(parents=True)
            frame=Image.new("RGB",(1280,720),"white")
            draw=ImageDraw.Draw(frame)
            font=ImageFont.truetype(str(Path(os.environ["WINDIR"])/"Fonts/arial.ttf"),27)
            for name,y in [(A,401),(B,465)]:
                draw.text((445,y-16),name,fill="black",font=font)
                draw.rectangle((800,y-8,818,y+10),fill="black")
                draw.rectangle((805,y-3,812,y+5),fill="white")
            frame.crop((797,390,821,416)).save(mark)
            path=root/"frame.png"
            frame.save(path)
            result=ac._vision(path.read_bytes(),root,"Official")
            self.assertEqual(result.get("rows"),[A,B],result)
            self.assertEqual(result.get("source"),"windows-ocr+maa")

    @unittest.skipUnless(sys.platform == "darwin" and os.environ.get("MAA_TEST_VISION") == "1",
                         "set MAA_TEST_VISION=1 to exercise installed Apple Vision and Swift with synthetic data")
    def test_mac_vision_template_and_ocr(self):
        draw = """
import Foundation
import AppKit
let view=NSImage(size:NSSize(width:1280,height:720))
view.lockFocus()
NSColor.white.setFill()
NSRect(x:0,y:0,width:1280,height:720).fill()
for (offset,name) in [(300,"123****1001"),(240,"123****1002")] {
 (name as NSString).draw(at:NSPoint(x:500,y:offset),withAttributes:[.font:NSFont.systemFont(ofSize:34),.foregroundColor:NSColor.black])
 NSColor.black.setFill()
 NSRect(x:801,y:offset+12,width:17,height:17).fill()
 NSColor.white.setFill()
 NSRect(x:805,y:offset+16,width:6,height:6).fill()
}
view.unlockFocus()
let data=NSBitmapImageRep(data:view.tiffRepresentation!)!
try data.representation(using:.png,properties:[:])!.write(to:URL(fileURLWithPath:ProcessInfo.processInfo.environment["IMG"]!))
let cropped=data.cgImage!.cropping(to:CGRect(x:798,y:388,width:23,height:23))!
let out=NSBitmapImageRep(cgImage:cropped).representation(using:.png,properties:[:])!
try out.write(to:URL(fileURLWithPath:ProcessInfo.processInfo.environment["MARK"]!))
"""
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "frame.png"
            mark = Path(tmp) / "resource/template/WakeUp/AccountManager/AccountManagerTrashButton.png"
            mark.parent.mkdir(parents=True)
            subprocess.run(["/usr/bin/xcrun", "swift", "-"], input=draw, text=True, timeout=60,
                           env=dict(os.environ, IMG=str(path), MARK=str(mark)), check=True)
            result = ac._vision(path.read_bytes(), tmp, "Official")
            self.assertEqual(result.get("rows"), [A, B], result)
            self.assertEqual(result["source"], "macos-ocr+maa")

    def test_separately_displayed_active_account(self):
        visible = dict(page([B, C], False), current=[A])
        result, _ = self.discover([visible, visible])
        self.assertEqual(result["accounts"], [A, B, C])
        changed = dict(visible, current=[D])
        result, _ = self.discover([visible, changed])
        self.assertFalse(result["complete"])

    def test_stop_guard_runs_before_any_device_action(self):
        def stop():
            raise InterruptedError("cancelled")
        with patch.object(ac._Device, "run") as run:
            with self.assertRaises(InterruptedError):
                ac.discover("adb", "127.0.0.1:5555", "Official", cancel=stop)
            run.assert_not_called()

    def test_pty_fallback_when_exec_out_has_no_controlling_terminal(self):
        d = ac._Device("adb", "emulator-5554", "Official", None)
        xml = tree([A, B], False).encode()
        with patch.object(d, "ensure_game"), patch.object(d, "run", side_effect=[b"ENXIO", xml, xml]) as run:
            self.assertEqual(d.page()["rows"], [A, B])
            self.assertEqual(d.page()["rows"], [A, B])
        self.assertEqual([c.args[:2] for c in run.call_args_list],
                         [("exec-out", "uiautomator"), ("shell", "-tt"), ("shell", "-tt")])

    def test_core_frame_and_input_use_game_display_and_logical_size(self):
        def displays(game_id=3, width=1920, height=1080):
            return (f"  Display: mDisplayId=4 (organized)\n    cur=1920x1080\n  mCurrentFocus=null\n"
                    f"  Display: mDisplayId=0 (organized)\n    cur=1920x1080\n"
                    f"  mCurrentFocus=Window{{1 u0 launcher/.Desktop}}\n"
                    f"  Display: mDisplayId={game_id} (organized)\n    cur={width}x{height}\n"
                    f"  mCurrentFocus=Window{{3f52739 u0 {PKG}/com.u8.sdk.U8UnityContext}}\n").encode()
        frame = b"\x89PNG\r\n\x1a\n" + b"\0"*8 + struct.pack(">II", 1280, 720)
        capture = Mock(return_value=frame)
        d = ac._Device("adb", "127.0.0.1:16384", "Official", None, capture=capture)
        with patch.object(d, "run", return_value=displays()) as adb, patch.object(ac.time, "sleep"), \
                patch.object(ac, "_vision", return_value={}) as vision:
            d.ensure_game(True)
            d.page()
            d.act("tap", (100, 150, 300, 270))
            self.assertEqual(adb.call_args.args, ("shell", "input", "-d", "3", "tap", "300", "315"))
            d.act("down", (480, 375, 776, 555))
            self.assertEqual(adb.call_args.args, ("shell", "input", "-d", "3", "swipe", "942", "751", "942", "643", "420"))
            d.page()
            self.assertEqual(capture.call_count, 2)
            self.assertEqual(vision.call_args.args, (frame, None, "Official"))
            for new in (displays(2), displays(width=1280, height=720), displays().replace(PKG.encode(), b"other")):
                adb.return_value = new
                with self.assertRaises(RuntimeError):
                    d.act("tap", (100, 150, 300, 270))
                self.assertNotIn("input", adb.call_args.args)
            adb.return_value = displays() + displays(5)
            with self.assertRaisesRegex(RuntimeError, "多个显示屏"):
                d.ensure_game(True)
            self.assertFalse(any("uiautomator" in c.args or "screencap" in c.args or "am" in c.args
                                 for c in adb.call_args_list))

    def test_engine_capture_failure_does_not_use_adb_screencap(self):
        d = ac._Device("adb", "emulator-5554", "Official", None, capture=Mock(side_effect=ValueError("bridge error")))
        with patch.object(d, "ensure_game"), patch.object(d, "run") as run:
            with self.assertRaisesRegex(ValueError, "bridge error"):
                d.screen()
            run.assert_not_called()
        with tempfile.TemporaryDirectory() as tmp, patch.object(ac._Device, "ensure_game"), \
                patch.object(ac._Device, "run", return_value=b"<hierarchy></hierarchy>"):
            path = Path(tmp) / "screen.png"
            capture = Mock(side_effect=ValueError("bridge error"))
            result = ac.discover("adb", "emulator-5554", "Official", capture=capture, screenshot_path=path)
            self.assertFalse(result["complete"])
            self.assertEqual(result["reason"], "bridge error")
            self.assertFalse(path.exists())
            capture.assert_called_once_with()

    def test_legacy_display_size_only_for_proven_single_display(self):
        d = ac._Device("adb", "emulator-5554", "Official", None, capture=Mock())
        focus = f"mCurrentFocus=Window{{1 u0 {PKG}/.Activity}}".encode()
        logical = b"Logical Displays: size=1\n  Display 0:\n      mHasContent=true"
        wm = b"Physical size: 2560x1440\nOverride size: 1920x1080\n"
        for dumps in ([b"old window manager", logical, focus, wm], [b"Display: mDisplayId=0\n", focus, wm]):
            with patch.object(d, "run", side_effect=dumps):
                self.assertTrue(d.foreground())
                self.assertEqual(d.display, (0, 1920, 1080))
        with patch.object(d, "run", side_effect=[b"old window manager",logical.replace(b"size=1",b"size=2")]):
            with self.assertRaisesRegex(RuntimeError, "无法读取"):
                d.foreground()

    def test_start_diamond_and_delayed_sheet_do_not_reclick(self):
        start = ac._visual_page({"hits": {"GameStart": [638, 649]}}, "Official", 1280, 720)
        manage = ac._visual_page({"hits": {"AccountManager": [810, 675]}}, "Official", 1280, 720)
        p = page([A, B], False)
        result, device = self.discover([start, start, manage, manage, p, p])
        self.assertTrue(result["complete"])
        self.assertEqual(device.act.call_count, 2)
        self.assertNotIn("tap", ac._visual_page({"hits": {"StartToWakeUp": [620, 490]}}, "Official", 1280, 720))

    def test_macos_bundle_and_resource_url_are_equivalent(self):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp) / "MAA.app"
            resource = app / "Contents/Resources"
            wake = resource / "resource/template/WakeUp"
            (wake / "AccountManager").mkdir(parents=True)
            (wake / "AccountManager/AccountManager.png").touch()
            (wake / "GameStart.png").touch()
            paths = ac._templates(app, "Official")
            self.assertEqual(paths, ac._templates(resource, "Official"))
            self.assertEqual({p["name"] for p in paths}, {"AccountManager", "GameStart"})

    def test_adb_launch_and_foreground_checks(self):
        d = ac._Device("adb", "emulator-5554", "Official", None)
        with patch.object(d, "run", side_effect=[b"package:/data/path", b"OK"]) as command, \
                patch.object(d, "foreground", side_effect=[False, True]), patch.object(ac.time, "sleep"):
            d.ensure_game(True)
            self.assertEqual(command.call_args.args[-2:], ("-p", PKG))
        with patch.object(d, "run", return_value=b"mCurrentFocus=Window{f u0 com.hypergryph.arknights.bilibili/foo}"):
            self.assertFalse(d.foreground())
            with self.assertRaises(RuntimeError):
                d.act("tap", (80, 90, 100, 120))
        with patch.object(d, "run", return_value=b"mCurrentFocus=Window{f u0 com.hypergryph.arknights/foo}"):
            self.assertTrue(d.foreground())
        for address in ["", "-s", "127.0.0.1:5555;id", "a b"]:
            with self.assertRaises(ValueError):
                ac._Device("adb", address, "Official", None)


if __name__ == "__main__":
    unittest.main()
