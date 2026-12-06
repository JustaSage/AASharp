"""Synthetic official SDK observations. Never store player screenshots or names."""
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"))
import accounts


class OfficialListVision(unittest.TestCase):
    def sample(self,n=2):
        names=[f"12{i}****000{i}" for i in range(n)]
        def line(t,y):
            return {"words":[{"x":550,"y":y,"text":t}]}
        ys=[387+i*62 for i in range(n)]
        data={"hits":{"AccountManagerOfficial":[640,203],"OfficialTrashCandidate":
                      [v for y in ys for v in (814,y+10)]},
              "lines":[line(t,y+dy) for name,y in zip(names,ys)
                       for t,dy in ((name,0),("上次登录几分钟前",25))],
              "header_phones":[names[-1]]}
        return names,data

    def page(self,data):
        return accounts._visual_page(data,"Official",1280,720)

    def stage(self):
        # Full-frame Windows OCR may miss a character of the blue start button.
        labels=[("敌方情报",1010,382),("地图",1136,382),("代理指挥",1184,592),("开始动",1175,658)]
        return {"hits":{"StageReturn":[89,37],"StageMenu":[269,36]},
                "lines":[{"words":[{"x":x,"y":y,"text":t}]} for t,x,y in labels]}

    def test_stage_menu_needs_all_landmarks_and_windows_official(self):
        self.assertEqual(self.page(self.stage())["tap"],(267,34,271,38))
        for change in (lambda d:d["hits"].pop("StageReturn"),lambda d:d["hits"].pop("StageMenu"),
                       lambda d:d["hits"].update(StageMenu=[269,36,271,70]),
                       lambda d:d["hits"].update(ReturnConfirm=[952,492]),
                       lambda d:d["lines"].pop(0),lambda d:d["lines"].pop(1),lambda d:d["lines"].pop(2),
                       lambda d:d["lines"][2]["words"][0].update(x=350),
                       lambda d:d.update(platform="macOS"),lambda d:d.update(ocr_error=True)):
            data=self.stage()
            change(data)
            self.assertNotIn("tap",self.page(data))
        self.assertNotIn("tap",accounts._visual_page(self.stage(),"Bilibili",1280,720))

    def test_stage_returns_via_menu_only_then_checks_home_before_normal_scan(self):
        stage=self.page(self.stage())
        menu=self.page({"hits":{"StageHome":[93,277]}})
        home=self.page({"hits":{"MainUI":[310,400],"Settings":[42,39]}})
        title=self.page({"hits":{"BackToTitle":[73,647]}})
        confirm=self.page({"hits":{"ReturnConfirm":[952,492]},"lines":[
            {"words":[{"x":640,"y":303,"text":"即将返回登录界面，是否继续？"}]}]})
        start=self.page({"hits":{"GameStart":[640,650]}})
        manager=self.page({"hits":{"AccountManager":[846,681]}})
        expand=self.page({"hits":{"AccountManagerOfficial":[640,203],"AccountManagerListAccount":[812,346]}})
        names,data=self.sample()
        roster=self.page(data)
        dev=Mock()
        dev.page.side_effect=[stage,stage,menu,home,title,confirm,start,manager,expand]+[roster]*6
        with patch.object(accounts.time,"sleep"):
            result=accounts._scan(dev,"Official",2,True,False)
        self.assertEqual(result["accounts"],names)
        taps=[c.args[1] for c in dev.act.call_args_list if c.args[0]=="tap"]
        self.assertEqual(taps,[p["tap"] for p in (stage,menu,home,title,confirm,start,manager,expand)])

    def test_stage_never_taps_unrelated_menu_or_unverified_intermediate_frame(self):
        stage=self.page(self.stage())
        menu=self.page({"hits":{"StageHome":[93,277]}})
        other=self.page({"hits":{"AccountManager":[846,681]}})
        roster=self.page(self.sample()[1])
        for pages,navigate,count in (([stage],False,0),([menu],True,0),([stage,other],True,1),
                                     ([stage,menu,other],True,2),([stage,menu,roster],True,2),
                                     ([stage,menu,{"sensitive":True,"blocked":"提示"}],True,2)):
            dev=Mock()
            dev.page.side_effect=pages
            result=accounts._scan(dev,"Official",2,navigate,False)
            self.assertIn("reason",result)
            self.assertNotIn("accounts",result)
            self.assertEqual(dev.act.call_count,count)

    def discover_page(self,data):
        device=Mock()
        device.page.side_effect=lambda: self.page(data)
        with patch.object(accounts,"_Device",return_value=device):
            result=accounts.discover("adb","emulator-5554","Official",max_pages=2,launch=False)
        return result,device

    def test_handoff_folds_only_the_verified_caret_and_checks_the_new_frame(self):
        names, data = self.sample()
        data["hits"]["OfficialCollapse"] = [812,346]
        page = self.page(data)
        collapsed = self.page({"hits":{"AccountManagerOfficial":[640,203],"AccountManagerListAccount":[812,346]}})
        for after, ok in [(collapsed,True),(page,False),({"sensitive":True},False)]:
            with self.subTest(ok=ok, after=after.get("action")):
                device=Mock()
                device.page.side_effect=[page]*6+[after]
                result=accounts._scan(device,"Official",2,True,False,True)
                self.assertEqual(bool(result.get("complete")),ok)
                self.assertEqual([c.args[0] for c in device.act.call_args_list],["up","up","down","down","tap"])
                self.assertEqual(device.act.call_args.args[1],(810,344,814,348))
                self.assertEqual(result.get("accounts"), names if ok else None)
        del data["hits"]["OfficialCollapse"]
        device=Mock(); device.page.return_value=self.page(data)
        self.assertIn("箭头",accounts._scan(device,"Official",2,True,False,True)["reason"])
        self.assertNotIn("tap",[c.args[0] for c in device.act.call_args_list])

    def test_return_to_title_dialog_can_resume_only_with_the_full_retention_notice(self):
        def dialog(footer):
            return self.page({"hits":{"ReturnConfirm":[952,492]},"lines":[
                {"words":[{"text":text,"x":640,"y":y}]} for text,y in [
                    ("即将返回登录界面，是否继续？",303),(footer,342)]]})
        keep=dialog("*该账号将保留在登录列表中，便于下次快捷登录")
        self.assertIs(keep.get("retains_login"),True)
        for text in ("该账号将从列表中移除","*该账号将保留在登录列表中，便于下次快捷登录并删除","确认清除所有数据"):
            self.assertNotIn("tap", dialog(text))
        names, data=self.sample()
        page=self.page(data)
        dev=Mock(); dev.page.side_effect=[keep]+[page]*6
        self.assertEqual(accounts._scan(dev,"Official",2,True,False)["accounts"],names)
        self.assertEqual(dev.act.call_args_list[0].args,("tap",(950,490,954,494)))

    def test_any_row_count_and_current_independent_of_order(self):
        for n in (1,2,3):
            names,data=self.sample(n)
            p=self.page(data)
            self.assertEqual(p["rows"],names)
            self.assertEqual(p["current"],[names[-1]])
            self.assertTrue(p["scroll"])
            self.assertNotIn("tap",p)

    def test_weak_icons_need_dialog_and_all_rows_readable(self):
        for modify in (lambda d:d["hits"].pop("AccountManagerOfficial"),
                       lambda d:d["hits"]["OfficialTrashCandidate"].extend([812,495]),
                       lambda d:d["hits"].update(OfficialTrashCandidate=d["hits"]["OfficialTrashCandidate"][:-2]),
                       lambda d:d["lines"].pop(2),
                       lambda d:d["lines"][2]["words"][0].update(text="122****…"),
                       lambda d:d["header_phones"].clear()):
            _,data=self.sample()
            modify(data)
            p=self.page(data)
            self.assertNotIn("rows",p)
            self.assertNotIn("tap",p)

    def test_conflicting_current_or_sensitive_prompt_invalidates_page(self):
        names,data=self.sample()
        data["header_phones"].append(names[0])
        self.assertNotIn("rows",self.page(data))
        data["header_phones"]=[names[0]]
        data["lines"].append({"words":[{"x":400,"y":340,"text":"验证码"}]})
        self.assertTrue(self.page(data)["sensitive"])

    def test_strong_icons_keep_existing_list_without_last_login_notes(self):
        names,data=self.sample()
        data["hits"]["AccountManagerTrashButton"]=data["hits"]["OfficialTrashCandidate"]
        data["lines"]=data["lines"][::2]
        self.assertEqual(self.page(data)["rows"],names)

    def test_account_header_and_history_share_mask_even_when_timestamp_is_unreadable(self):
        for stamp in (None, "上次登录1小时前", "上次登录昨天", "上? x"):
            with self.subTest(stamp=stamp):
                names,data=self.sample()
                data["header_phones"]=[names[0]]
                data["lines"].append({"words":[{"text":names[0],"x":550,"y":345},
                                                {"text":"最近","x":642,"y":341}]})
                data["lines"][0]["words"].append({"text":"最近","x":640,"y":386})
                if stamp is None:
                    del data["lines"][3]
                else:
                    data["lines"][3]["words"][0]["text"]=stamp
                result,device=self.discover_page(data)
                self.assertTrue(result["complete"], result)
                self.assertEqual(result["accounts"],names)
                self.assertEqual(result["selectors"],names)
                self.assertEqual([c.args[0] for c in device.act.call_args_list],["up","up","down","down"])

    def test_distinct_history_rows_with_same_mask_do_not_produce_a_roster(self):
        names,data=self.sample()
        data["header_phones"]=[names[0]]
        data["lines"][2]["words"][0]["text"]=names[0]
        result,device=self.discover_page(data)
        self.assertFalse(result["complete"])
        self.assertIn("重复",result["reason"])
        self.assertEqual(result["accounts"],[])
        self.assertEqual(result["selectors"],[])
        device.act.assert_not_called()

    def test_merged_stars_require_a_matching_full_mask_on_the_same_history_row(self):
        names,data=self.sample()
        data["lines"][2]["words"][0]["text"]=names[1].replace("****","**“")
        y=data["hits"]["OfficialTrashCandidate"][3]
        data["row_phones"]=[{"y":y,"text":names[1]}]*2
        result,_=self.discover_page(data)
        self.assertEqual(result["accounts"],names)
        for patches in ([],[(y+65,names[1])],[(y,names[0])],[(y,names[1]),(y,names[0])],
                        [(y,"123****0001")],[(y,"121****0099")],[(y,"121***0001")]):
            with self.subTest(patches=patches):
                data["row_phones"]=[{"y":cy,"text":text} for cy,text in patches]
                result,device=self.discover_page(data)
                self.assertFalse(result["complete"])
                self.assertEqual(result["accounts"],[])
                device.act.assert_not_called()

    def test_conflicting_crop_does_not_override_intact_history_row(self):
        names,data=self.sample()
        data["row_phones"]=[{"y":data["hits"]["OfficialTrashCandidate"][1],"text":names[1]}]
        self.assertNotIn("rows",self.page(data))

    def test_current_header_can_refer_to_a_history_row_on_another_page(self):
        names,_=self.sample(3)
        def history(visible):
            _,data=self.sample()
            data["header_phones"]=[names[0]]
            for i,name in enumerate(visible):
                data["lines"][i*2]["words"][0]["text"]=name
            return self.page(data)
        first,last=history(names[:2]),history(names[1:])
        device=Mock()
        device.page.side_effect=[first,first,first,last,last,last,last]
        with patch.object(accounts,"_Device",return_value=device):
            result=accounts.discover("adb","emulator-5554","Official",max_pages=4,launch=False)
        self.assertTrue(result["complete"],result)
        self.assertEqual(result["accounts"],names)
        self.assertEqual(result["selectors"],names)
        self.assertEqual([c.args[0] for c in device.act.call_args_list],["up","up","down","down","down"])

    def test_uncorroborated_crop_only_header_never_adds_an_account(self):
        for crop_count in (1,3):
            with self.subTest(crop_count=crop_count):
                _,data=self.sample()
                data["header_phones"]=["129****0009"]*crop_count
                result,_=self.discover_page(data)
                self.assertFalse(result["complete"])
                self.assertEqual(result["accounts"],[])
                self.assertEqual(result["selectors"],[])

    def test_visible_unpaired_history_content_blocks_a_partial_roster(self):
        for orphan in ("上次登录5小时前","128****0008","128****…"):
            with self.subTest(orphan=orphan):
                _,data=self.sample()
                data["lines"].append({"words":[{"x":540,"y":530,"text":orphan}]})
                result,device=self.discover_page(data)
                self.assertFalse(result["complete"])
                self.assertEqual(result["accounts"],[])
                device.act.assert_not_called()

    def test_history_with_missed_icons_is_not_a_collapsed_header(self):
        _,data=self.sample()
        data["hits"].pop("OfficialTrashCandidate")
        data["hits"]["AccountManagerListAccount"]=[810,345]
        page=self.page(data)
        self.assertNotIn("tap",page)
        self.assertNotIn("rows",page)
        data["lines"].clear()
        self.assertEqual(self.page(data)["action"],"展开账号列表")

    def test_scroll_settling_with_only_one_readable_timestamp(self):
        names,still=self.sample()
        _,shifted=self.sample()
        for line in shifted["lines"]:
            line["words"][0]["y"]-=8
        shifted["hits"]["OfficialTrashCandidate"][1::2]=[y-8 for y in still["hits"]["OfficialTrashCandidate"][1::2]]
        shifted["lines"][1]["words"][0]["text"]="上次录3分钟前"
        shifted["lines"].pop(3)
        alternating=[self.page(still),self.page(shifted)]*4
        self.assertEqual(alternating[1]["rows"],names)
        class Reader:
            def ensure_game(self,_): pass
            def page(self): return alternating.pop(0)
            def act(self,kind,_):
                if kind not in ("up","down"): raise AssertionError(kind)
        self.assertEqual(accounts._scan(Reader(),"Official",2,True,False)["accounts"],names)

if __name__=="__main__":
    unittest.main()
