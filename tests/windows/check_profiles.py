"""Exercise real process handoffs using only the compiled WPF fixture."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/"maa-arknights-assistant"/"scripts"))


def check(dotnet, dll, hook):
    with tempfile.TemporaryDirectory(prefix="MAA profile fixture ") as tmp:
        root=Path(tmp)
        mailbox=root/"ipc"
        mailbox.mkdir()
        (mailbox/"mock-profiles").touch()
        gui=root/"fixture"
        gui.mkdir()
        # Run the application host so Environment.ProcessPath is the single
        # allowed MAA.exe. The same .NET fixture runs on Linux CI.
        for file in dll.parent.iterdir():
            if file.is_file():
                shutil.copy2(file,gui/file.name)
        exe=gui/"MAA.exe"
        if not exe.is_file():
            shutil.copy2(gui/"MAA",exe)
        os.environ["MAA_BRIDGE_DIR"]=str(mailbox)
        import maa_agent as a
        env=dict(os.environ,MAA_GUI_BRIDGE="1",DOTNET_STARTUP_HOOKS=str(hook),MAA_OLD_HOOKS="",
                 DOTNET_ROOT=str(dotnet.resolve().parent))
        proc=subprocess.Popen([str(exe)],cwd=gui,env=env)
        try:
            def rejected(**args):
                try:
                    a.rpc("switch_profile",**args)
                except ValueError:
                    return
                raise AssertionError("unexpected accepted profile switch")
            state=a.rpc("status",timeout=12)
            assert state["pid"]==proc.pid and state["profile"]=="test"
            current=state["profile"]
            pid=state["pid"]
            inventory=a.rpc("profiles",pid=pid)
            assert inventory["current"]=="test" and inventory["pid"]==pid
            data={r["name"]:r["snapshot"] for r in inventory["profiles"]}
            assert set(data)=={"test","夜班 / B"}
            assert data[current]["tasks"][0]["settings"]["AccountName"]=="original"
            assert data["夜班 / B"]["tasks"][0]["settings"]["AccountName"]=="alternate"
            assert not data[current]["hazards"] and data["夜班 / B"]["hazards"]==["ExitSelf"]
            for action,args in (("start",dict(mode="switch",account="original",expected_profile="wrong",
                                               client=state["client"],address=state["address"])),
                                ("stop",dict(expected_receipt="f"*32))):
                try: a.rpc(action,pid=pid,**args)
                except ValueError: pass
                else: raise AssertionError("unexpected acceptance for a different target or receipt")
            assert a.rpc("switch_profile",pid=pid,expected_profile=current,profile=current)["state"]=="unchanged"
            rejected(pid=pid+1,expected_profile=current,profile="夜班 / B")
            rejected(pid=pid,expected_profile="wrong",profile="夜班 / B")
            rejected(pid=pid,expected_profile=current,profile="missing")
            (mailbox/"mock-busy").touch()
            assert a.rpc("profiles",pid=pid)["current"]==current
            rejected(pid=pid,expected_profile=current,profile="夜班 / B")
            (mailbox/"mock-busy").unlink()
            # An acknowledgement is not permission to interrupt a new GUI task.
            key=uuid.uuid4().hex
            gate=mailbox/"mock-busy-after-ack"
            gate.write_text(key,encoding="ascii")
            a.atomic(mailbox/f"request-{key}.json",dict(id=key,action="switch_profile",expires=time.time()+8,
                                                       pid=pid,expected_profile=current,profile="夜班 / B"))
            deadline=time.monotonic()+5
            while not (mailbox/"mock-rechecked").exists() and time.monotonic()<deadline:
                time.sleep(.03)
            assert (mailbox/"mock-rechecked").exists() and proc.poll() is None
            gate.unlink()
            assert not (mailbox/"mock-selected-profile").exists()
            for target in ("夜班 / B","test"):
                key=uuid.uuid4().hex
                (mailbox/"mock-switch-id").write_text(key,encoding="ascii")
                a.atomic(mailbox/f"request-{key}.json",dict(id=key,action="switch_profile",expires=time.time()+10,
                                                           pid=pid,expected_profile=current,profile=target))
                # Leave the ack available so the GUI can verify it was published
                # before the native restart. A successful readback needs a new PID.
                deadline=time.monotonic()+12
                while time.monotonic()<deadline:
                    state=a.rpc("status",timeout=6)
                    if state["pid"]!=pid:
                        break
                    time.sleep(.04)
                assert state["idle"] and state["profile"]==target and state["pid"]!=pid,state
                ack=json.loads((mailbox/f"response-{key}.json").read_bytes())
                assert ack==dict(ok=True,id=key,pid=pid,state="restart_requested",profile=target)
                current,pid=target,state["pid"]
            assert a.rpc("profiles",pid=pid)["current"]=="test"
        finally:
            (mailbox/"mock-profiles-end").touch()
            proc.wait(timeout=10)
            # The final successor can still be unwinding the CLR/apphost image.
            deadline=time.monotonic()+8
            while True:
                try:
                    exe.unlink()
                    break
                except PermissionError:
                    if time.monotonic()>=deadline: raise
                    time.sleep(.05)
        print("Profile inventory, refusal, fresh-PID readback and original-profile restoration verified")


if __name__=="__main__":
    dotnet=Path(shutil.which(sys.argv[1]) or sys.argv[1]).resolve()
    hook=Path(sys.argv[3]) if len(sys.argv)>3 else ROOT/"maa-arknights-assistant/bridge/windows/MaaGuiBridge.dll"
    check(dotnet,Path(sys.argv[2]).resolve(),hook.resolve())
