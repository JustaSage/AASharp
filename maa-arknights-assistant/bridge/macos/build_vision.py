"""Rebuild the optional offline OCR helper. No installation or preferences."""
import sys
import subprocess
from pathlib import Path
import tempfile

sys.dont_write_bytecode = True
HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parents[1]/"scripts"))
from accounts import _MAC_VISION


def build():
    with tempfile.TemporaryDirectory(prefix="vision-",dir=HERE) as tmp:
        src=Path(tmp)/"main.swift"
        src.write_text(_MAC_VISION,encoding="utf-8")
        exe=Path(tmp)/"MAAVision"
        subprocess.run(["/usr/bin/xcrun","swiftc","-O","-target","arm64-apple-macos14.0",str(src),"-o",str(exe)],check=True)
        subprocess.run(["/usr/bin/codesign","-s","-","-f",str(exe)],check=True)
        subprocess.run(["/usr/bin/codesign","--verify","--strict",str(exe)],check=True)
        exe.replace(HERE/"MAAVision")


if __name__=="__main__":
    build()
