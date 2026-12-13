# SPDX-License-Identifier: CC0-1.0
"""Check a short-lived PowerShell harness with a deliberately late local response.

No installer, device, registered application or execution-policy change is used.
"""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import time


SCRIPT = Path(__file__).resolve().parents[2] / "packaging" / "install.ps1"
PROBE = r"""
$ErrorActionPreference='Stop'
if ($args.Count -ne 3 -or $args[0] -cne 'C:\AA# mock\MAA & test (one).zip' -or
    $args[1] -cne 'a\"b\\' -or $args[2] -cne '') { throw 'Argument mismatch.' }
$log=Join-Path $PSScriptRoot 'outcome.txt'
[IO.File]::AppendAllText($log,'started')
Start-Sleep -Seconds 7
[IO.File]::AppendAllText($log,'-finished')
[Console]::WriteLine('{"ok":true}')
"""
CALLER = r"""
$probe=Join-Path $PSScriptRoot 'slow reply.ps1'
$shell=(Get-Process -Id $PID).Path
$arguments=@('-NoLogo','-NoProfile','-NonInteractive','-File',$probe,
             'C:\AA# mock\MAA & test (one).zip','a\"b\\','')
$reply=Invoke-AASharpProcess $shell $arguments 2500
if ($null -ne $reply) { throw 'A late request cannot have a receipt yet.' }
New-AASharpTimeout 'install' $false | ConvertTo-Json -Compress
"""


def check(shell, compatibility):
    text = SCRIPT.read_text(encoding="ascii")
    helpers = text[text.index("function Invoke-AASharpProcess"):text.index("function Write-AASharpStep")]
    if compatibility:
        # Exercise both fallbacks in a separate test script, even on a modern
        # runner. This is not a substitute for testing Windows PowerShell 5.1.
        for prop in ("ArgumentList", "InheritedHandles"):
            feature = "$null -ne $start.PSObject.Properties['" + prop + "']"
            assert helpers.count(feature) == 1
            helpers = helpers.replace(feature, "$false")
    with tempfile.TemporaryDirectory(prefix="AA# 回执 ") as tmp:
        root = Path(tmp)
        script = root / "caller.ps1"
        (root / "slow reply.ps1").write_text(PROBE, encoding="utf-8-sig")
        script.write_text("$ErrorActionPreference='Stop'\n" + helpers + CALLER, encoding="utf-8-sig")
        log = root / "outcome.txt"
        before = time.monotonic()
        result = subprocess.run([shell, "-NoLogo", "-NoProfile", "-NonInteractive", "-File", str(script)],
                                stdin=subprocess.DEVNULL, capture_output=True, timeout=25,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        elapsed = time.monotonic() - before
        first = log.read_text() if log.exists() else ""
        deadline = before + 20
        while time.monotonic() < deadline and (not log.exists() or log.read_text() != "started-finished"):
            time.sleep(.1)
        assert result.returncode == 0 and not result.stderr, result.stderr[:400]
        report = json.loads(result.stdout)
        assert report["code"] == "RECEIPT_UNKNOWN" and not report["retryable"] and report["installed"] is None
        assert first != "started-finished" and elapsed < 7, f"Caller retained the child pipe for {elapsed:.2f}s"
        assert log.exists() and log.read_text() == "started-finished", "Late action was aborted or replayed"
        kind = "compatibility" if compatibility else "host defaults"
        print(f"Installer {kind}: EOF in {elapsed:.2f}s, delayed action finished once after caller exit.")


if __name__ == "__main__":
    pwsh = shutil.which("pwsh")
    if not pwsh:
        raise SystemExit("Use a Windows runner with PowerShell 7.")
    for legacy in (False, True):
        check(pwsh, legacy)
