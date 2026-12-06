"""Offline tests for the expanded official account dialog's current login."""
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maa-arknights-assistant/scripts"))
import accounts


class CurrentLoginTest(unittest.TestCase):
    def test_badge_merged_into_digits_requires_exact_crop_and_history_match(self):
        names = ["123****1001", "121****1002"]
        data = {"hits": {"AccountManagerOfficial": [640, 202], "OfficialCollapse": [813, 346],
                         "OfficialTrashCandidate": [812, 421, 812, 513]},
                "lines": [{"words": [{"x": x, "y": 346, "text": word}
                                     for x, word in [(516, "121"), (542, "“"), (560, "“"), (616, "10029")]]},
                          *({"words": [{"x": 550, "y": y, "text": name}]}
                            for name, y in zip(names, (411, 503)))]}
        for reads, ok in [([names[1]] * 3, True), ([], False), (names, False),
                          ([names[0]], False), (["121****1009"], False)]:
            with self.subTest(reads=reads):
                data["header_phones"] = reads
                device = Mock()
                device.page.return_value = accounts._visual_page(data, "Official", 1280, 720)
                result = accounts._scan(device, "Official", 2, True, False)
                self.assertEqual(result.get("accounts"), names if ok else None)
                if ok:
                    self.assertEqual(device.page.return_value["current"], [names[1]])

    @unittest.skipUnless(sys.platform == "win32" and os.getenv("MAA_TEST_VISION") == "1",
                         "set MAA_TEST_VISION=1 to exercise Windows OCR")
    def test_caret_crop_does_not_require_a_unique_three_digit_word(self):
        try:
            from PIL import Image, ImageDraw, ImageFont
        except ImportError:
            self.skipTest("optional fixture drawing requires Pillow")
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            marks = root / "resource/template/WakeUp/AccountManager"
            marks.mkdir(parents=True)
            frame = Image.new("RGB", (1280, 720), "white")
            draw = ImageDraw.Draw(frame)
            draw.rectangle((620, 192, 660, 211), fill="black")
            draw.rectangle((624, 197, 629, 205), fill="white")
            frame.crop((615, 190, 665, 214)).save(marks / "AccountManagerOfficial.png")
            draw.line([(804, 350), (813, 342), (822, 350)], fill="black", width=3)
            caret = frame.crop((799, 336, 827, 356))
            caret.transpose(Image.Transpose.FLIP_TOP_BOTTOM).save(marks / "AccountManagerListAccount.png")
            font = ImageFont.truetype(str(Path(os.environ["WINDIR"]) / "Fonts/arial.ttf"), 20)
            draw.text((498, 333), "123****1001", fill="black", font=font)
            draw.text((660, 331), "992", fill="black", font=font)
            path = root / "frame.png"
            frame.save(path)
            with patch.object(accounts, "_visual_page", side_effect=lambda data, *_: data):
                data = accounts._vision(path.read_bytes(), root, "Official")
            self.assertEqual(data["hits"]["OfficialCollapse"], [813, 346])
            self.assertEqual(set(data["header_phones"]), {"123****1001"})
