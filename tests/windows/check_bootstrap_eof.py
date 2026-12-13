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


def helpers_for(compatibility):
    text = SCRIPT.read_text(encoding="ascii")
    helpers = text[text.index("function Invoke-AASharpProcess"):text.index("function Write-AASharpStep")]
    if compatibility:
        # Exercise both fallbacks in a separate test script, even on a modern
        # runner. This is not a substitute for testing Windows PowerShell 5.1.
        for prop in ("ArgumentList", "InheritedHandles"):
            feature = "$null -ne $start.PSObject.Properties['" + prop + "']"
            assert helpers.count(feature) == 1
            helpers = helpers.replace(feature, "$false")
    return helpers


def check(shell, compatibility, queued=False):
    helpers = helpers_for(compatibility)
    probe, caller = PROBE, CALLER
    if queued:
        # A real child, but a harmless local script in place of the AA# executable.
        marker = "$Arguments = @('bootstrap','--queue','--json')"
        assert helpers.count(marker) == 1
        helpers = helpers.replace(marker, "$Arguments = @('-NoLogo','-NoProfile','-NonInteractive','-File',"
                                          "(Join-Path $PSScriptRoot 'slow reply.ps1'),'bootstrap','--queue','--json')")
        probe = r"""
if (($args -join ',') -cne 'bootstrap,--queue,--json') { throw 'Wrong queue request' }
""" + PROBE[PROBE.index("$log="):PROBE.index("[Console]::WriteLine")]
        caller = r"""
$reply=Invoke-AASharpProcess -Program (Get-Process -Id $PID).Path -TimeoutMs 3500 -Queue
if (!$reply.Running) { throw 'Missing queue acknowledgement.' }
$reply | ConvertTo-Json -Compress
"""
    with tempfile.TemporaryDirectory(prefix="AA# 回执 ") as tmp:
        root = Path(tmp)
        script = root / "caller.ps1"
        (root / "slow reply.ps1").write_text(probe, encoding="utf-8-sig")
        script.write_text("$ErrorActionPreference='Stop'\n" + helpers + caller, encoding="utf-8-sig")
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
        if queued:
            assert report == {"Running": True}
        else:
            assert report["code"] == "RECEIPT_UNKNOWN" and not report["retryable"] and report["installed"] is None
        assert first != "started-finished" and elapsed < 7, f"Caller retained the child pipe for {elapsed:.2f}s"
        assert log.exists() and log.read_text() == "started-finished", "Late action was aborted or replayed"
        kind = "compatibility" if compatibility else "host defaults"
        if queued:
            kind += " queue"
        print(f"Installer {kind}: EOF in {elapsed:.2f}s, delayed action finished once after caller exit.")


def check_blocked_start(shell):
    # A wait after Process.Start cannot bound process creation. Make Start itself
    # slow, without opening a program or changing Windows policy. Check actual
    # parent EOF, not just the point at which PowerShell wrote the receipt.
    helpers = helpers_for(False)
    marker = "$begin = [Delegate]::CreateDelegate([Func[bool]], $owner, 'Start')"
    assert helpers.count(marker) == 1
    helpers = helpers.replace(marker, "$owner = [SlowStart]::new($log,($Program -eq 'denied'))\n        " + marker)
    caller = r"""
Add-Type -TypeDefinition @'
public sealed class SlowStart {
    readonly string log;
    readonly bool denied;
    public SlowStart(string log,bool denied) { this.log=log; this.denied=denied; }
    public bool Start() {
        if (denied) throw new System.ComponentModel.Win32Exception(5,"private test path");
        System.IO.File.AppendAllText(log,"started;");
        System.Threading.Thread.Sleep(9500);
        return false;
    }
}
'@
$log=Join-Path $PSScriptRoot 'attempts.txt'
try {
    $null=Invoke-AASharpProcess 'denied' @('bootstrap','--status') 1500
    throw 'Missed worker permission error'
} catch {
    if (!(Test-AASharpAccessDenied $_)) { throw }
    $denied=New-AASharpAccessFailure 'status' $true $_
    if ($denied.retryable -or $denied.next_action -ne 'review_host_policy' -or $denied.win32_error -ne 5 -or
        ($denied | ConvertTo-Json) -match 'private test path') { throw 'Incorrect policy receipt' }
}
if ($null -ne (Invoke-AASharpProcess 'fixture' @('bootstrap','--status') 1500)) { throw 'Unexpected status' }
if ($null -ne (Invoke-AASharpProcess -Program 'fixture' -TimeoutMs 1500 -Queue)) { throw 'Unexpected queue' }
@( (New-AASharpTimeout 'status' $true), (New-AASharpTimeout 'setup' $true) ) | ConvertTo-Json -Compress
"""
    with tempfile.TemporaryDirectory(prefix="AA launch ") as tmp:
        script = Path(tmp) / "blocked.ps1"
        script.write_text("$ErrorActionPreference='Stop'\n" + helpers + caller, encoding="utf-8-sig")
        before = time.monotonic()
        result = subprocess.run([shell,"-NoProfile","-NonInteractive","-File",str(script)],
                                capture_output=True, stdin=subprocess.DEVNULL, timeout=19,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        elapsed = time.monotonic() - before
        assert not result.returncode and not result.stderr, result.stderr[:300]
        status, setup = json.loads(result.stdout)
        assert status["code"] == "COMMAND_TIMEOUT" and status["retryable"]
        assert setup["code"] == "RECEIPT_UNKNOWN" and not setup["retryable"]
        assert all(x["installed"] and x["next_action"]=="check_status" for x in (status, setup))
        assert (Path(tmp)/"attempts.txt").read_text() == "started;started;"
        assert elapsed < 9, f"The outer PowerShell waited for a stalled launcher: {elapsed:.2f}s"
        print(f"Two slow Start calls returned to the parent in {elapsed:.2f}s with no replay.")


if __name__ == "__main__":
    pwsh = shutil.which("pwsh")
    if not pwsh:
        raise SystemExit("Use a Windows runner with PowerShell 7.")
    check_blocked_start(pwsh)
    for legacy in (False, True):
        check(pwsh, legacy)
        check(pwsh, legacy, queued=True)
