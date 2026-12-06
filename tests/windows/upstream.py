"""Read-only smoke test of a fresh v6.23.3 WPF instance on a disposable CI runner."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

if __name__ == "__main__":
    if sys.platform != "win32" or os.getenv("GITHUB_ACTIONS") != "true":
        raise SystemExit("Runs only on the disposable Windows CI runner")
    folder=Path(sys.argv[1]).resolve()
    if folder.parent!=Path(os.environ["RUNNER_TEMP"]).resolve() or folder.name!="upstream":
        raise SystemExit("Expected isolated MAA extraction")
    skill=Path(__file__).resolve().parents[2]/"maa-arknights-assistant"
    sys.path.insert(0,str(skill/"scripts"))
    with tempfile.TemporaryDirectory() as d:
        os.environ["MAA_BRIDGE_DIR"]=d
        import maa_agent
        env=dict(os.environ,MAA_GUI_BRIDGE="1",DOTNET_STARTUP_HOOKS=str(skill/"bridge/windows/MaaGuiBridge.dll"))
        proc=subprocess.Popen([str(folder/"MAA.exe")],cwd=folder,env=env)
        try:
            deadline=time.monotonic()+70
            while time.monotonic()<deadline:
                if proc.poll() is not None:
                    raise RuntimeError("MAA exited with code "+str(proc.returncode))
                try:
                    s=maa_agent.rpc("status",timeout=4)
                except (ValueError,TimeoutError) as e:
                    print(str(e).encode("ascii","backslashreplace").decode(),flush=True)
                    time.sleep(1)
                    continue
                assert s["pid"]==proc.pid and s["platform"]=="windows"
                print("WPF connected, GUI rows:",[x["type"] for x in s["tasks"]])
                break
            else:
                print("Bridge files:",[p.name for p in Path(d).iterdir()])
                err=Path(d)/"bridge-error.txt"
                if err.exists(): print(err.read_text(encoding="utf-8")[:250])
                raise RuntimeError("No response from WPF")
        finally:
            if proc.poll() is None:
                proc.terminate()
                proc.wait(timeout=10)
