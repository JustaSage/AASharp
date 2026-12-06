"""Synthetic official SDK observations. Never store player screenshots or names."""
from pathlib import Path
import sys
import unittest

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
                       lambda d:d["lines"].pop(2),lambda d:d["lines"].pop(1),
                       lambda d:d["header_phones"].clear(),
                       lambda d:d["lines"][1]["words"][0].update(y=520)):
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

    def test_scroll_settling_and_small_timestamp_misreads(self):
        names,still=self.sample()
        _,shifted=self.sample()
        for line in shifted["lines"]:
            line["words"][0]["y"]-=8
        shifted["hits"]["OfficialTrashCandidate"][1::2]=[y-8 for y in still["hits"]["OfficialTrashCandidate"][1::2]]
        shifted["lines"][1]["words"][0]["text"]="上次录3分钟前"
        shifted["lines"][3]["words"][0]["text"]="上次豈录12分钟前"
        alternating=[self.page(still),self.page(shifted)]*4
        self.assertEqual(alternating[1]["rows"],names)
        class Reader:
            def ensure_game(self,_): pass
            def page(self): return alternating.pop(0)
            def act(self,kind,_):
                if kind not in ("up","down"): raise AssertionError(kind)
        self.assertEqual(accounts._scan(Reader(),"Official",2,True,False)["accounts"],names)
        for bad in ("上次录", "上次录3个账号", "上X录3分钟前"):
            shifted["lines"][1]["words"][0]["text"]=bad
            self.assertNotIn("rows",self.page(shifted))

if __name__=="__main__":
    unittest.main()
