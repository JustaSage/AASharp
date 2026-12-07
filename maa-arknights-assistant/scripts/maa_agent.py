#!/usr/bin/env python3
# SPDX-License-Identifier: CC0-1.0
"""Control the player's *existing GUI*. This process never loads MaaCore."""
import json
import sys


def doctor_denied():
    return {"ok":False, "connected":None, "reason":"permission_denied", "live_bridge":"unverified",
            "error":"当前执行环境拒绝访问诊断所需的本地文件，未能核实桌面桥接是否在线。"}


if __name__=="__main__":
    from maa_runtime_entry import prepare_cli
    try:
        prepare_cli()
    except PermissionError:
        # A managed checkout can deny the execution lock before dispatch.
        # Never continue without it, or claim that the GUI is offline.
        if sys.argv[1:2] != ["doctor"]:
            raise
        print(json.dumps(doctor_denied()))
        sys.exit(1)

import argparse
import contextlib
import hashlib
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess as sp
import tempfile
import time
import uuid

sys.dont_write_bytecode = True
import accounts
import knowledge
import maa_profiles
from maa_app_path import get_app_path

SKILL = Path(__file__).resolve().parents[1]
HOME = Path.home()
MAC = HOME / "Library/Containers/com.hguandl.MeoAsstMac/Data/.maa-gui-bridge"
DIR = Path(os.getenv("MAA_BRIDGE_DIR") or (MAC if sys.platform=="darwin" and (MAC.is_dir() or not (HOME/".maa-gui-bridge").is_dir()) else HOME/".maa-gui-bridge")).expanduser().resolve()
JOB = DIR / "workflow.json"
ACTIONS = ("doctor","status","settings","configure","plan","start","stop","shutdown","accounts","profiles","docs","diagnose","repair","catalog","wait_event","updates","capture","capture_test","screenshot")
TASKS = ("StartUp","Fight","Mall","Infrast","Recruit","Award","Roguelike")
ACTIVE = ("queued","preparing","scanning","syncing","switch","remaining","daily","task","stopping")
BOOL = set("IsEnable AccountSwitchEnabled EnableTimesLimit UseMedicine UseExpiringMedicine UseExpireMedicineForActivity UseStone EnableTargetDrop UseWeeklySchedule UseOptionalStage UseCustomAnnihilation UseExpedited RefreshLevel3 ForceRefresh Level3RecruitmentPermitReserveEnabled Level3Choose Level4Choose Level5Choose Level6Choose DormTrustEnabled SendClue ReceptionClueExchange OriginiumShardAutoReplenishment ContinueTraining Shopping CreditFight VisitFriends OnlyBuyDiscount ReserveMaxCredit ShoppingIgnoreBlackListWhenFull Award Mail SignInEvent Orundum Mining FreeGacha Investment".split())
NUM = {"TimesLimit":(1,10000),"MedicineCount":(0,999),"StoneCount":(0,999),"MedicineExpireDays":(0,999),
       "Series":(0,10),"DropCount":(1,99999),"MaxTimes":(1,999),"Level3RecruitmentPermitReserve":(0,9999),
       "DormThreshold":(0,100),"StartCount":(1,10000),"InvestCount":(0,10000),"Difficulty":(0,99)}
STR = {"AccountName","DropId","FirstList","BlackList","Squad","Roles","UsesOfDrones"}


def require(value, message):
    if not value:
        raise ValueError(message)


def check_updates(snapshot, *, cache_dir):
    # Status polling and unrelated tools never need to load the log reader.
    from maa_updates import check_updates as read_updates
    return read_updates(snapshot,cache_dir=cache_dir)


def atomic(path, value):
    path.parent.mkdir(0o700, parents=True, exist_ok=True)
    f=tempfile.NamedTemporaryFile(dir=path.parent, mode="w", encoding="utf-8", delete=False)
    try:
        with f:
            json.dump(value,f,ensure_ascii=False,allow_nan=False)
        for attempt in range(8):
            try:
                os.replace(f.name,path)
                return
            except OSError as e:
                # Windows readers can briefly hold a handle without delete sharing.
                if sys.platform!="win32" or getattr(e,"winerror",None) not in (5,32,33) or attempt==7:
                    raise
                time.sleep(min(.01*2**attempt,.10))
    except BaseException:
        Path(f.name).unlink(missing_ok=True)
        raise


def read(path, default=None):
    try:
        return json.loads(path.read_text(encoding="utf-8-sig"))
    except FileNotFoundError:
        return default


@contextlib.contextmanager
def file_lock(path):
    path.parent.mkdir(0o700,parents=True,exist_ok=True)
    with path.open("a+b") as f:
        if os.name=="nt":
            import msvcrt
            if not f.tell():
                f.write(b"0")
                f.flush()
            f.seek(0)
            msvcrt.locking(f.fileno(),msvcrt.LK_LOCK,1)
        else:
            import fcntl
            fcntl.flock(f,fcntl.LOCK_EX)
        yield


def lock():
    return file_lock(DIR/"workflow.lock")


def rpc(action, timeout=8, **kwargs):
    read_reply=read
    if action=="capture_frame":
        from maa_capture import read_frame_reply
        read_reply=read_frame_reply
    key=uuid.uuid4().hex
    req=DIR/("request-"+key+".json")
    res=DIR/("response-"+key+".json")
    until=time.time()+timeout
    atomic(req,dict(kwargs,id=key,expires=until,action=action))
    denied=None
    try:
        while time.time()<until:
            try:
                reply=read_reply(res)
                denied=None
            except PermissionError as err:
                # A Windows file move/scan can briefly deny readers. Poll the
                # same receipt until its deadline. Never replay the request.
                if sys.platform!="win32" or getattr(err,"winerror",None) not in (None,5,32,33):
                    raise
                denied=err
                time.sleep(.05)
                continue
            if reply is not None:
                if action=="capture_frame":
                    require(isinstance(reply,dict),"引擎截图回执无效")
                    if time.time()>=until:
                        raise TimeoutError("MAA 引擎截图回执已过期，请重新取图")
                require(reply.get("ok"),reply.get("error","GUI 拒绝请求"))
                if action=="capture_frame":
                    require(reply.get("id")==key,"引擎截图回执 ID 不匹配")
                if action in ("start","switch_profile"):
                    require(reply.get("id")==key,"操作回执 ID 不匹配，请核对 GUI")
                return reply
            time.sleep(.10)
        if denied is not None:
            raise denied
        raise TimeoutError("GUI 桥接无响应。请确认桌面版已通过桥接入口启动。若命令已被接收，先核对 GUI，勿重复提交")
    finally:
        # Cleanup must never turn a receipt or timeout into a different outcome.
        for path in (req, res):
            try:
                path.unlink(missing_ok=True)
            except OSError:
                pass


def verified_app(s, shared):
    """The GUI reports its actual application directory, independent of the caller's environment."""
    if shared is None:
        return s
    folder=s.get("maa_dir")
    require(isinstance(folder,str) and bool(folder) and Path(folder).is_absolute(),
            "桥接未能证明当前应用是 MAA_SKILL_APP_PATH 登记的 MAA")
    platform=s.get("platform")
    expected=(shared.parent if platform=="windows" and shared.name.lower()=="maa.exe" else
              shared/"Contents"/"Resources" if platform=="macos" and shared.suffix.lower()==".app" else None)
    require(expected is not None and Path(folder).resolve()==expected.resolve(),
            "当前桥接与 MAA_SKILL_APP_PATH 登记的 MAA 不一致，未操作或启动另一实例")
    return s


def gui_running():
    """Don't start another GUI just because a running ordinary/busy copy cannot answer IPC."""
    if sys.platform=="win32":
        import ctypes
        session=ctypes.c_ulong()
        if not ctypes.windll.kernel32.ProcessIdToSessionId(os.getpid(),ctypes.byref(session)):
            raise OSError("无法确认当前 Windows 会话，未启动 MAA")
        tool=Path(os.environ["SystemRoot"])/"System32"/"tasklist.exe"
        args=[str(tool),"/NH","/FO","CSV","/FI","IMAGENAME eq MAA.exe","/FI",f"SESSION eq {session.value}"]
        rows=sp.check_output(args,stdin=sp.DEVNULL,stderr=sp.DEVNULL,timeout=8,creationflags=sp.CREATE_NO_WINDOW)
        return any(row.lower().startswith(b'"maa.exe",') for row in rows.splitlines())
    if sys.platform=="darwin":
        rows=sp.check_output(["/bin/ps","-U",str(os.getuid()),"-o","comm="],stdin=sp.DEVNULL,
                             stderr=sp.DEVNULL,timeout=8,text=True,errors="replace")
        return any(Path(row.strip()).name in ("MAA","MaaMacGui","MeoAsstMac") for row in rows.splitlines())
    return False


def connected(launch=False,*,skip_auto_run=False):
    shared=get_app_path()
    try:
        return verified_app(rpc("status",timeout=2),shared)
    except TimeoutError:
        exe=shared or os.getenv("MAA_GUI_EXE")
        if not launch or not exe:
            raise
    # Agent installations and custom mailboxes all share this user's launch lock.
    with file_lock(HOME/".maa-skill"/"launch.lock"):
        latest=get_app_path()
        require(latest==shared,"共享 MAA 路径在启动期间发生变化，未启动程序")
        try:
            return verified_app(rpc("status",timeout=1),shared)
        except TimeoutError:
            pass
        require(not gui_running(),"当前会话已有 MAA 进程，但桥接未响应。未启动第二个实例")
        gui=Path(exe).expanduser().resolve()
        return launch_app(gui,shared,skip_auto_run=True) if skip_auto_run else launch_app(gui,shared)


def launch_app(gui, shared,*,skip_auto_run=False):
    if os.name=="nt" and gui.name.lower()=="maa.exe" and gui.is_file():
        hook=SKILL/"bridge/windows/MaaGuiBridge.dll"
        require(hook.is_file() and (gui.parent/"MAA.dll").is_file(),"缺少 MAA.dll 或 MaaGuiBridge.dll")
        env=dict(os.environ,MAA_GUI_BRIDGE="1",MAA_OLD_HOOKS=os.getenv("DOTNET_STARTUP_HOOKS",""))
        env["DOTNET_STARTUP_HOOKS"]=str(hook)+(";"+env["MAA_OLD_HOOKS"] if env["MAA_OLD_HOOKS"] else "")
        args=[str(gui)]+(["--skip-startup-auto-run"] if skip_auto_run else [])
        sp.Popen(args,cwd=gui.parent,env=env,stdin=sp.DEVNULL,stdout=sp.DEVNULL,stderr=sp.DEVNULL)
    elif sys.platform=="darwin" and gui.suffix==".app" and gui.is_dir():
        sp.run(["/usr/bin/open",str(gui)],check=True,timeout=10)
    else:
        raise ValueError("已登记的 MAA 路径或 MAA_GUI_EXE 应指向支持桥接的桌面应用")
    for _ in range(12):
        try:
            return verified_app(rpc("status",timeout=2),shared)
        except TimeoutError:
            time.sleep(.5)
    raise TimeoutError("GUI 未连接，请检查是否有普通版已运行或启动时出现弹窗")


def adb_run(adb, *args):
    env=dict(os.environ)
    if sys.platform=="darwin":
        env.setdefault("ADB_LIBUSB","1")
        env.setdefault("ADB_MDNS_AUTO_CONNECT","0")
    p=sp.run([adb,*args],stdin=sp.DEVNULL,capture_output=True,text=True,errors="replace",timeout=12,env=env)
    require(p.returncode==0,"ADB 调用失败 "+p.stderr[-300:])
    return p.stdout.strip()


def resolve_device(s, cancel=lambda:None):
    """Allow the Windows GUI to fill its missing ADB fields on the first connection."""
    if not (s.get("platform")=="windows" and s.get("connection")=="adb" and
            s.get("detect_once") and not s.get("auto_detect")):
        return s
    if s.get("address") and s.get("adb") and shutil.which(s["adb"]):
        return s
    require(s["idle"],"GUI 正在工作，未检测模拟器")
    cancel()
    if s.get("emulator"):
        rpc("emulator",pid=s["pid"])
        for _ in range(5):
            cancel()
            time.sleep(1)
    cancel()
    rpc("detect",pid=s["pid"],timeout=25)
    new=rpc("status")
    require(identity(s)[:-1]==identity(new)[:-1] and new["idle"],"检测期间 GUI 实例或配置发生变化")
    require(not s.get("address") or s["address"]==new.get("address"),"检测到另一设备，已暂停，请核对 GUI 连接设置")
    require(new.get("address") and new.get("adb") and shutil.which(new["adb"]),"GUI 无法确定模拟器地址和 ADB 路径，请检查连接设置")
    return new


def emulator(snapshot, cancel=lambda:None):
    """Only connect the exact GUI device. Never kill the user's shared adb daemon."""
    require(snapshot.get("idle") and snapshot.get("connection")=="adb","模拟器准备仅支持空闲的 ADB 连接")
    addr=snapshot.get("address","")
    adb=shutil.which(snapshot.get("adb") or "")
    require(adb and Path(adb).name.lower() in ("adb","adb.exe","hd-adb.exe","nox_adb.exe","adb_server.exe","adb_server"),"GUI 的 ADB 路径不可用，请核对连接设置")
    require(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}(:[0-9]{1,5})?",addr),"请先在 GUI 选择明确的模拟器地址")
    def ready():
        rows=adb_run(adb,"devices").splitlines()
        states=dict(r.split()[:2] for r in rows if "\t" in r and len(r.split())>=2)
        require(states.get(addr)!="unauthorized","设备未授权，需要在设备上允许调试")
        if states.get(addr)=="device":
            return adb_run(adb,"-s",addr,"shell","getprop","sys.boot_completed")=="1"
        return False
    if not ready():
        if ":" in addr:
            adb_run(adb,"connect",addr)
        if not ready():
            cancel()
            rpc("emulator",pid=snapshot["pid"])
            for i in range(45):
                cancel()
                if i%4==1 and ":" in addr:
                    adb_run(adb,"connect",addr)
                if ready():
                    break
                time.sleep(2)
            else:
                raise TimeoutError("模拟器启动或 ADB 连接超时，未运行日常")
    return adb,addr


def validate(changes,temporary=False):
    require(isinstance(changes,dict) and 1<=len(changes)<=50,"请提供非空 GUI 字段变更")
    for k,v in changes.items():
        name,_,field=k.partition(".")
        require(name in TASKS and field,"请用 任务类型.属性名 格式")
        if temporary:
            require(field not in ("IsEnable","AccountSwitchEnabled","AccountName"),"临时覆盖不可修改队列或切号")
        if field in BOOL:
            valid=type(v) is bool
        elif field in NUM:
            low,high=NUM[field]
            valid=type(v) is int and low<=v<=high
        elif field in STR:
            valid=isinstance(v,str) and len(v)<=256 and v.isprintable()
            if field=="UsesOfDrones":
                valid=v in ("_NotUse","Money","SyntheticJade","CombatRecord","PureGold","OriginStone","Chip")
        elif field=="StagePlan":
            valid=isinstance(v,list) and 1<=len(v)<=20 and all(isinstance(x,str) and
                  re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9@-]{0,64}",x) and not x.lower().startswith("ssreopen-") for x in v)
        else:
            valid=False
        require(valid,"不支持该值或字段 "+k)


def verify_fields(s,changes):
    for k in changes:
        kind,field=k.split(".")
        rows=[r for r in s["tasks"] if r["type"]==kind]
        require(len(rows)==1,kind+" 缺失或有多项，不能猜测要修改哪条")
        require(field in rows[0]["settings"] or field=="IsEnable","本版 GUI 不支持 "+k)


def roster_pin(names, client):
    # A requested roster constrains the scan. Never use caller strings as
    # switch targets or write the roster to the workflow and status response.
    names=accounts.validate_accounts(names,client)
    return hashlib.sha256(json.dumps(sorted(names),ensure_ascii=False).encode("utf-8")).hexdigest()


def plan(s,p):
    if p.get("scope")=="profiles":
        return maa_profiles.preview(rpc,plan,s,p)[0]
    require(set(p)<= {"scope","task","overrides","allow","expected_accounts"},"不支持的计划字段")
    scope=p.get("scope","current")
    task=p.get("task")
    overrides=p.get("overrides",{})
    allow=p.get("allow",[])
    require(scope in ("current","all"),"scope 只能为 current 或 all")
    require(task is None or task in TASKS,"未知任务类型")
    require(scope!="all" or task in (None,"Fight"),"全账号支持日常或单独作战")
    if scope=="all" and task=="Fight":
        require(s.get("platform")=="windows","免同步的全账号单独作战仅支持 Windows，未提交日常或写入账号")
    if "expected_accounts" in p:
        require(scope=="all","预期登录列表仅适用于全账号扫描")
        roster_pin(p["expected_accounts"],s["client"])
    require(isinstance(allow,list) and all(x in ("stone","free_gacha","medicine") for x in allow),"未知授权项")
    if overrides or "overrides" in p:
        validate(overrides,True)
        verify_fields(s,overrides)
    chosen=[]
    risks=set()
    for row in s["tasks"]:
        kind=row["type"]
        if not (kind==task if task else row["enabled"]) or (scope=="all" and kind=="StartUp"):
            continue
        params=dict(row["settings"])
        params.update({k.split(".")[1]:v for k,v in overrides.items() if k.startswith(kind+".")})
        if kind=="StartUp":
            params.update(AccountSwitchEnabled=False,AccountName="")
        if kind=="Fight":
            if s.get("platform")=="windows":
                require(isinstance(params.get("UseExpireMedicineForActivity"),bool),
                        "当前桥接无法核对活动临期药，请更新并重新加载 Windows 桥接")
            if s.get("platform")=="macos":
                for key,flag in (("MedicineCount","UseMedicine"),("StoneCount","UseStone"),("MedicineExpireDays","UseExpiringMedicine")):
                    if "Fight."+key in overrides and "Fight."+flag not in overrides:
                        params[flag]=params[key]>0
            if params.get("UseStone") is not False and "UseStone" in params:
                risks.add("stone")
            if ((params.get("UseMedicine") is not False and "UseMedicine" in params)
                    or params.get("UseExpiringMedicine") or params.get("UseExpireMedicineForActivity")):
                risks.add("medicine")
        if kind=="Award" and params.get("FreeGacha"):
            risks.add("free_gacha")
        chosen.append({"type":kind,"settings":params})
    require(chosen and (not task or len(chosen)==1),"没有可执行任务或同名任务不唯一")
    require(all(k.split(".")[0] in [t["type"] for t in chosen] for k in overrides),"临时设置包含不运行的任务")
    if scope=="all":
        if task:
            require(not s.get("detect_once"),"全账号单独作战需要固定设备，请先完成 GUI 的首次连接检测")
        require(not any(r["settings"].get("IsEnable",False) is None for r in s["tasks"]),"GUI 队列含单次勾选，切号后会重置。请先明确每个任务的长期勾选状态")
        require(s["client"] in accounts.PACKAGES and s["connection"]=="adb","该服或连接方式不支持模拟器多账号切换")
        wake_count=sum(r["type"]=="StartUp" for r in s["tasks"])
        require(wake_count==1 or (s.get("platform")=="macos" and wake_count==0),"请在 GUI 保留唯一的开始唤醒任务")
        require(not s.get("auto_detect"),"多账号需关闭每次自动检测并固定目标设备")
    result={"ok":True,"scope":scope,"client":s["client"],"address":s.get("address"),"tasks":chosen,
            "hazards":s.get("hazards",[]),"missing_allow":sorted(risks-set(allow))}
    if scope=="all":
        result["sync"]=not task
        if "expected_accounts" in p:
            result["expected_count"]=len(p["expected_accounts"])
    return result


def safe_plan(s,p,preview=None):
    require(s.get("idle"),"GUI 正忙，未接管或重启当前任务")
    preview=plan(s,p) if preview is None else preview
    require(not preview["hazards"],"GUI 的脚本或结束动作可能干扰运行 "+", ".join(preview["hazards"]))
    require(not preview["missing_allow"],"请核对资源授权 "+", ".join(preview["missing_allow"]))
    return preview


def identity(s):
    # Keep the same representation before and after a workflow.json round trip.
    return [s.get(k) for k in ("platform","pid","profile","client","connection","address")]


def scan(s,cancel=lambda:None,*,prepare_switch=False):
    require(s.get("client") in accounts.PACKAGES,"此客户端不支持切号")
    require(not s.get("auto_detect"),"请关闭每次自动检测，避免 MAA 切换设备")
    adb,address=emulator(s,cancel)
    latest=rpc("status")
    require(identity(latest)==identity(s) and latest["idle"],"GUI 或目标设备已变化")
    image=DIR/("screen-"+uuid.uuid4().hex+".png")
    cancel()
    def guard():
        cancel()
        recent=rpc("status")
        if not recent.get("idle") or identity(recent)!=identity(s):
            raise InterruptedError("GUI 已接管或切换设备，停止读取账号")
        return recent
    capture=None
    if s.get("platform")=="windows":
        from maa_capture import capture_frame
        first=True
        def capture():
            nonlocal first
            extras=guard().get("mumu_capture") or {}
            require(not (extras.get("preset_active") and extras.get("enabled") and extras.get("bridge_connection")),
                    "MuMu 显式桥接索引可能指向另一个实例，无法将该截图与 ADB 账号导航绑定")
            if first:
                first=False
                if extras.get("connected") is False:
                    # Lazily connect after the game has opened on its own display.
                    # The bridge checks the exact device and the fixed GUI settings.
                    reply=rpc("capture_connect",pid=s["pid"],address=address,client=s["client"],timeout=45)
                    require((reply.get("pid"),reply.get("address"),reply.get("client"))==
                            (s["pid"],address,s["client"]),"MAA 截图连接回执与目标不符")
                    guard()
            return capture_frame(rpc,s)
    result=accounts.discover(adb,address,s["client"],maa_dir=s.get("maa_dir"),screenshot_path=image,cancel=guard,capture=capture,
                             prepare_switch=prepare_switch)
    cancel()
    return result


def diagnosis(s, since=None):
    # Read only the two local log tails. Do not send their raw contents to an agent.
    if s.get("platform")=="macos":
        folder=MAC.parent/"Library/Application Support/debug"
    elif s.get("platform")=="windows" and s.get("maa_dir"):
        folder=Path(s["maa_dir"])/"debug"
    else:
        return knowledge.diagnose(s)
    lines=[]
    files=[]
    for name in ("gui.log","asst.log"):
        path=folder/name
        try:
            if path.is_symlink() or path.stat().st_mtime < (since or time.time()-300):
                continue
            with path.open("rb") as f:
                f.seek(max(0,f.seek(0,2)-65536))
                entries=f.read().decode("utf-8","replace").splitlines()
                lines.extend([x for x in entries if re.search(
                    r"ERR|WARN|WRN|TaskChainError|ConnectFailed|Connection refused|Failed to connect|offline|连接失败|连接成功|失败|错误",x,re.I)][-16:])
                files.append(name)
        except OSError:
            pass
    result=knowledge.diagnose(dict(s,logs=lines+s.get("logs",[])[-30:]))
    if s.get("platform")=="windows":
        from maa_capture import capture_diagnostic
        from maa_capture_targets import CONNECTION_DOC, GUIDANCE, KEEPALIVE_SOURCE, findings
        capture=capture_diagnostic(s)
        result["capture"]=capture
        if (capture.get("manager_version") or (capture.get("settings") or {}).get("connection_preset")=="MuMuEmulator12"
                or any(d["code"] in ("account","screenshot","touch") for d in result["diagnoses"])):
            result["capture_help"]={"findings":findings(capture),"advice":GUIDANCE,"sources":[CONNECTION_DOC,KEEPALIVE_SOURCE]}
    result["recent_files"]=files
    return result


def present(s):
    # Raw logs may contain OCR, login identifiers and private tokens.
    out={k:v for k,v in s.items() if k not in ("accounts","logs")}
    out["account_count"]=len(s.get("accounts",[])) if "accounts" in s else None
    out["tasks"]=[]
    for row in s.get("tasks",[]):
        params=dict(row["settings"])
        if params.get("AccountName"):
            params["AccountName"]="[已设置]"
        out["tasks"].append(dict(row,settings=params))
    out["diagnosis"]=knowledge.diagnose(s)
    return out


def current():
    return read(JOB,{"state":"idle"})


def stop_path(job):
    require(re.fullmatch("[a-f0-9]{32}",job["id"]),"无效任务 ID")
    return DIR/("cancel-"+job["id"])


def active():
    return current()["state"] in ACTIVE


@contextlib.contextmanager
def watch_windows_process(pid):
    """Keep a wait-only handle to the exact process, even if its PID is reused."""
    import _winapi
    handle=_winapi.OpenProcess(_winapi.SYNCHRONIZE,False,pid)
    try:
        def exited(timeout_ms):
            return _winapi.WaitForSingleObject(handle,timeout_ms)==_winapi.WAIT_OBJECT_0
        yield exited
    finally:
        _winapi.CloseHandle(handle)


def shutdown(p):
    pid=p.get("pid")
    require(set(p)=={"pid"} and type(pid) is int and 0<pid<=0xffffffff,
            "请传入 status 或 doctor 返回的 GUI 进程号 pid")
    require(sys.platform=="win32","仅支持 Windows GUI 正常退出")
    with lock():
        require(not active(),"工作流尚未结束，未退出 MAA")
        s=connected()
        require(s.get("platform")=="windows" and s.get("pid")==pid,"GUI 实例不匹配，未退出 MAA")
        require(s.get("idle") is True,"GUI 正忙，未退出 MAA")
        with watch_windows_process(pid) as exited:
            # The bridge checks its PID and queue again on the GUI thread.
            rpc("shutdown",pid=pid)
            if exited(5000):
                return {"ok":True,"pid":pid,"state":"exited"}
            return {"ok":False,"pid":pid,"state":"still_running",
                    "error":"已请求正常关闭，5 秒后原进程仍在运行。请核对窗口或托盘状态，未强制结束进程"}


def submit(p):
    from maa_events import EventStore
    from maa_monitor import terminal_event
    with lock():
        require(not active(),"已有任务未结束，请检查 status")
        s=connected(True,skip_auto_run=True) if p.get("scope") in ("profiles","all") else connected(True)
        pins=None
        if p.get("scope")=="profiles":
            preview,pins=maa_profiles.preview(rpc,plan,s,p)
            safe_plan(s,p,preview)
        else:
            preview=safe_plan(s,p)
        updates=check_updates(s,cache_dir=DIR)
        if "in_progress" in updates.values():
            return {"ok":False,"state":"update_in_progress","updates":updates,
                    "error":"MAA 本体或资源更新正在进行，任务未提交。请在更新结束后再执行"}
        store=EventStore(DIR)
        cursor=store.latest()
        job={"id":uuid.uuid4().hex,"state":"queued","scope":preview["scope"],"completed":[],
             "target":identity(s),"request":p,"updates":updates,"created":time.time()}
        if pins is not None:
            job["profile_pins"]=pins
        if "expected_accounts" in p:
            job["roster_pin"]=roster_pin(p["expected_accounts"],s["client"])
            job["request"]={k:v for k,v in p.items() if k!="expected_accounts"}
        atomic(JOB,job)
        flags={"creationflags":sp.CREATE_NEW_PROCESS_GROUP|sp.DETACHED_PROCESS} if os.name=="nt" else {"start_new_session":True}
        try:
            sp.Popen([sys.executable,"-B",str(Path(__file__).resolve()),"_work",job["id"]],
                     stdin=sp.DEVNULL,stdout=sp.DEVNULL,stderr=sp.DEVNULL,**flags)
        except Exception as e:
            failed=dict(job,state="failed",error=str(e))
            atomic(JOB,failed)
            terminal_event(store,failed)
            raise
        return {"ok":True,"id":job["id"],"state":"queued","plan":preview,"event_cursor":cursor,"updates":updates}


def workflow(key):
    from maa_monitor import Monitor, terminal_event
    job=current()
    require(job["id"]==key and job["state"]=="queued","此请求已失效")
    (DIR/("claim-"+key)).touch(exist_ok=False)
    monitor=Monitor(DIR)
    p=job["request"]
    def observe(s):
        try:
            monitor.observe(s,job)
        except (OSError, ValueError, sqlite3.Error):
            job["monitor_degraded"]=True
    def update(state,**extra):
        job.update(state=state,updated=time.time(),**extra)
        atomic(JOB,job)
        if state in ("failed","needs_attention"):
            # The terminal status is already durable; a connected monitor also
            # reconciles it if the journal was temporarily unavailable.
            try:
                terminal_event(monitor.store,job)
            except (OSError, ValueError, sqlite3.Error):
                job["monitor_degraded"]=True
                atomic(JOB,job)
    def cancel():
        if stop_path(job).exists():
            raise InterruptedError("已请求停止，未继续下一项")
    def check(apply_plan=True):
        cancel()
        s=verified_app(rpc("status"),get_app_path())
        require(identity(s)==job["target"],"GUI 实例、配置或设备发生变化，暂停后续操作")
        if apply_plan:
            if job["scope"]=="profiles":
                row,_,pin=maa_profiles.spec(plan,s,p)
                require(pin==job["profile_pins"].get(s["profile"]),"配置或登录名自提交后发生了变化")
                safe_plan(s,p,row)
            else:
                safe_plan(s,p)
        else:
            require(s.get("idle"),"GUI 正忙，未切换配置")
        return s
    def run(mode,account=None):
        s=check()
        observe(s)
        args={"mode":mode}
        if job["scope"]=="profiles" or (job["scope"]=="all" and p.get("task") and s.get("platform")=="windows"):
            args.update(expected_profile=s["profile"],client=s["client"],address=s["address"])
        if account:
            args["account"]=account
        if mode=="task":
            args["task"]=p["task"]
        if mode!="switch" and p.get("overrides"):
            args["overrides"]=p["overrides"]
        update(mode)
        cancel()
        proof=None
        if mode=="switch" and s.get("platform")=="windows":
            from maa_switch import SwitchProof
            proof=SwitchProof(s,account)
        response=rpc("start",pid=s["pid"],**args)
        receipt=response["id"]
        update(mode,receipt=receipt)
        deadline=time.monotonic()+6*3600
        while True:
            state=rpc("status")
            run=state.get("run",{})
            require(run.get("id")==receipt and identity(s)==identity(state),"任务回执或 GUI 目标不一致，停止后续操作")
            observe(state)
            if stop_path(job).exists():
                if not state["idle"]:
                    rpc("stop",pid=s["pid"],**({"expected_receipt":receipt} if job["scope"]=="profiles" else {}))
                cancel()
            if state["idle"] and run.get("state")=="completed":
                entry={"id":receipt,"mode":mode,"evidence":run.get("evidence",[])}
                if proof:
                    try:
                        entry["account_verification"]=proof.verify(cancel)
                    except ValueError:
                        job["failed_receipt"]=receipt
                        raise
                if "index" in job:
                    entry["index"]=job["index"]
                if mode=="task":
                    entry["task"]=p["task"]
                job.setdefault("receipts",[]).append(entry)
                return
            if run.get("state") in ("failed","unverified","stopped"):
                if run.get("state") in ("failed","unverified"):
                    job["failed_receipt"]=receipt
                raise ValueError(run.get("reason") or run.get("error") or ("MAA 任务未成功 "+str(run.get("evidence",[]))))
            require(time.monotonic()<deadline,"等待回执超时，请核对 GUI。未重跑")
            time.sleep(1)
    s={}
    try:
        update("preparing")
        profiles=job["scope"]=="profiles"
        s=check(not profiles)
        resolved=s if profiles else resolve_device(s,cancel)
        if resolved is not s:
            s=resolved
            job["target"]=identity(s)
            update("preparing")
            s=check()
        if profiles:
            origin=s["profile"]
            def activate(name):
                previous=check(False)
                update("preparing",next_profile=name)
                selected=verified_app(maa_profiles.activate(rpc,previous,name,cancel),get_app_path())
                job["target"]=identity(selected)
                update("preparing",next_profile=None)
                return selected
            # Preflight the whole roster again before switching the first profile.
            _,pins=maa_profiles.preview(rpc,plan,s,p)
            require(pins==job["profile_pins"],"官方配置在排队后已更改，未开始轮换")
            update("preparing",total=len(pins))
            for i,name in enumerate(p["profiles"],1):
                job["index"]=i
                activate(name)
                selected=check()
                run("switch",maa_profiles.wake(selected))
                if any(r["enabled"] and r["type"]!="StartUp" for r in selected["tasks"]):
                    run("remaining")
                job["completed"].append(i)
                update("preparing")
            activate(origin)
        elif job["scope"]=="all":
            update("scanning")
            found=scan(s,cancel,prepare_switch=True)
            if not found.get("complete") or not found.get("ok"):
                update("needs_attention",error=found.get("reason"),guidance=found.get("guidance"),screenshot=found.get("screenshot"))
                return
            names=accounts.selectors(found["accounts"],s["client"])
            if "roster_pin" in job and job["roster_pin"]!=roster_pin(found["accounts"],s["client"]):
                update("needs_attention",error="实际登录列表与预期不符，未同步、切号或执行任务")
                return
            check()
            job["total"]=len(names)
            if not p.get("task"):
                update("syncing")
                sync=rpc("sync",accounts=names,pid=s["pid"])
                require(sync.get("count")==len(names),"GUI 未确认完整账号数量")
            mode="task" if p.get("task") else "remaining"
            for i,name in enumerate(names,1):
                job["index"]=i
                run("switch",name)
                run(mode)
                job["completed"].append(i)
                update(mode)
        else:
            if s.get("connection")=="adb" and s.get("address") and s.get("emulator"):
                emulator(s,cancel)
            run("task" if p.get("task") else "daily")
            job["completed"].append(1)
        update("completed")
    except InterruptedError as e:
        update("stopped",error=str(e))
    except Exception as e:
        try:
            s=rpc("status",timeout=2)
        except Exception:
            pass
        msg=str(e)
        s=dict(s,logs=s.get("logs",[])+[msg])
        try:
            report=diagnosis(s,job["created"])
            if report.get("repair")=="reconnect" and not stop_path(job).exists() and identity(s)==job["target"]:
                try:
                    verified_app(s,get_app_path())
                    emulator(s,cancel)
                    report["recovery"]="已确认指定模拟器重新在线，未重跑可能已消耗资源的任务"
                except Exception as recovery_error:
                    report["recovery"]="重连未成功 "+str(recovery_error)
        except Exception:
            report={}
        update("stopped" if stop_path(job).exists() else "failed",error=msg,diagnosis=report)
    finally:
        monitor.close()


def dispatch(action,p,*,inline_image=False):
    require(isinstance(p,dict) and action in ACTIONS,"无效操作")
    if action=="profiles":
        require(not p,"此操作不需要参数")
        return maa_profiles.listing(rpc,connected())
    if action=="capture":
        require(not p,"此操作不需要参数")
        from maa_capture_targets import capture_report
        return capture_report()
    if action=="screenshot":
        require(not p,"此操作不需要参数")
        from maa_capture import screenshot_result
        with lock():
            require(not active(),"多步任务执行中，不能请求截图")
            return screenshot_result(rpc,connected(),directory=None if inline_image else DIR)
    if action=="capture_test":
        require(not p,"此操作不需要参数")
        with lock():
            require(not active(),"多步任务执行中，不能测试截图")
            s=connected()
            require(s.get("platform")=="windows" and s.get("idle") is True,"截图测试需要空闲的 Windows MAA")
            require(isinstance(s.get("pid"),int) and isinstance(s.get("address"),str),"无法核对目标进程或设备")
            return rpc("capture_test",pid=s["pid"],address=s["address"],timeout=90)
    if action=="wait_event":
        from maa_events import EventStore
        require(set(p)<={"after","timeout","workflow_id"},"未知告警参数")
        return EventStore(DIR).read(p.get("after",0),p.get("timeout",20),p.get("workflow_id"))
    if action=="catalog":
        return {"ok":True,"actions":ACTIONS,"tasks":TASKS,"examples":[{"scope":"all"},{"task":"Fight","overrides":{"Fight.StagePlan":["1-7"],"Fight.TimesLimit":3,"Fight.EnableTimesLimit":True}},{"changes":{"Infrast.DormThreshold":35}}]}
    if action=="docs":
        require(set(p)=={"query"} and isinstance(p["query"],str) and 0<len(p["query"].strip())<=160,"请提供 query")
        return knowledge.search(p["query"])
    if action=="updates":
        require(not p,"此操作不需要参数")
        shared=get_app_path()
        try:
            s=verified_app(rpc("status",timeout=2),shared)
        except TimeoutError:
            if shared is None:
                raise
            s=({"platform":"windows","maa_dir":str(shared.parent)} if shared.suffix.lower()==".exe" else
               {"platform":"macos","maa_dir":str(shared/"Contents"/"Resources")})
        return {"ok":True,"updates":check_updates(s,cache_dir=DIR)}
    if action=="start":
        return submit(p)
    if action=="shutdown":
        return shutdown(p)
    if action=="plan":
        return plan(connected(),p)
    if action=="configure":
        require(set(p)=={"changes"},"请提供 changes")
        changes=p["changes"]
        validate(changes)
        with lock():
            require(not active(),"多步任务执行中，不能更改配置")
            s=connected(True)
            require(s["idle"],"GUI 正忙")
            verify_fields(s,changes)
            rpc("configure",changes=changes,pid=s["pid"])
            new=rpc("status")
            require(identity(new)==identity(s),"GUI 实例切换，未验证写入")
            actual={}
            for k in changes:
                kind,field=k.split(".")
                r=next(row for row in new["tasks"] if row["type"]==kind)
                actual[k]=r["settings"].get(field,r["enabled"] if field=="IsEnable" else None)
            matches=actual==changes
            if "StartUp.AccountName" in actual:
                actual["StartUp.AccountName"]="[已设置]" if actual["StartUp.AccountName"] else ""
            return {"ok":matches,"readback":actual}
    if action=="accounts":
        require(set(p)<={"sync","names"} and type(p.get("sync",False)) is bool,"sync 应为布尔值")
        require("names" not in p or p.get("sync") is True,"使用已知登录名时请明确 sync=true")
        with lock():
            require(not active(),"正在执行任务")
            s=connected(True,skip_auto_run=True)
            require(s.get("client") in accounts.PACKAGES,"该服不支持模拟器切号")
            if "names" in p:
                # The player supplied these login labels. This action prepares
                # native configurations only. It cannot attest to a game roster.
                require(s.get("platform")=="windows" and s.get("connection")=="adb" and s.get("idle")
                        and s.get("address") and not s.get("auto_detect") and not s.get("detect_once"),
                        "需要空闲的 Windows MAA 和固定的模拟器连接")
                names=accounts.selectors(p["names"],s["client"])
                def matching(configs,n):
                    matches=[]
                    for label,cfg in configs.items():
                        if (cfg.get("client"),cfg.get("connection"),cfg.get("address"))!=(
                                s["client"],s["connection"],s["address"]):
                            continue
                        try:
                            if maa_profiles.wake(cfg)==n:
                                matches.append(label)
                        except ValueError:
                            continue
                    return matches
                configs=maa_profiles.inventory(rpc,s)
                missing=[n for n in names if not matching(configs,n)]
                if missing:
                    latest=rpc("status")
                    require(identity(s)==identity(latest) and latest["idle"],"当前配置已改变，未创建 Profile")
                    receipt=rpc("sync",accounts=missing,pid=s["pid"],expected_profile=s["profile"],
                                client=s["client"],address=s["address"])
                    require(receipt.get("count")==len(missing),"GUI 未确认全部新配置")
                configs=maa_profiles.inventory(rpc,s)
                matches=[matching(configs,n) for n in names]
                require(all(matches),"未能从官方配置回读全部登录目标")
                return {"ok":True,"source":"provided","synced":len(matches),"profiles":matches}
            s=resolve_device(s)
            found=scan(s)
            if p.get("sync") and found.get("ok") and found.get("complete"):
                latest=rpc("status")
                require(identity(s)==identity(latest) and latest["idle"],"GUI 已接管或切换设备，未同步")
                names=accounts.selectors(found["accounts"],s["client"])
                result=rpc("sync",accounts=names,pid=s["pid"])
                require(result.get("count")==len(names),"GUI 未确认完整账号数量")
                found["synced"]=len(names)
            return found
    require(not p,"此操作不需要参数")
    if action=="stop":
        j=current()
        if j.get("scope")=="profiles" and j["state"]=="preparing" and j.get("next_profile"):
            # The old GUI may already be gone. Cancel this worker before it can
            # submit anything in the successor. No GUI task is in flight here.
            stop_path(j).touch()
            return {"ok":True,"state":"stopping"}
        try:
            s=connected()
        except TimeoutError:
            # Preserve a stop request if the bridge went offline. A positively
            # identified *different* GUI must not cause cancellation here.
            if active():
                stop_path(j).touch()
            raise
        if active():
            stop_path(j).touch()
        owned=j.get("receipt") and s.get("run",{}).get("id")==j["receipt"]
        if j.get("scope")=="profiles" and owned:
            owned=identity(s)==j.get("target")
        if not s["idle"] and (j["state"] not in ACTIVE or owned):
            rpc("stop",pid=s["pid"],**({"expected_receipt":j["receipt"]} if owned and j.get("scope")=="profiles" and j["state"] in ACTIVE else {}))
        return {"ok":True,"state":"stopping" if not s["idle"] or active() else "idle"}
    if action in ("status","doctor","diagnose","settings","repair"):
        try:
            s=connected(action=="repair")
        except (ValueError,OSError) as e:
            if action=="doctor" and isinstance(e,PermissionError):
                return doctor_denied()
            failed={"ok":False,"connected":False,"error":str(e),"workflow":current(),
                    "help":knowledge.search("GUI 桥接 启动 日志")}
            if action in ("doctor","diagnose") and sys.platform=="win32":
                failed["capture_tool"]="maa_capture"
            return failed
        if action=="status":
            return {"ok":True,"workflow":current(),"gui":present(s)}
        if action=="settings":
            return present(s)
        if action=="doctor":
            return {"ok":True,"connected":True,"gui":present(s),"diagnosis":diagnosis(s)}
        if action=="diagnose":
            return diagnosis(s)
        with lock():
            require(not active() and s["idle"],"请先核对进行中的操作")
            s=resolve_device(s)
            _,addr=emulator(s)
            after=rpc("status")
            require(identity(after)==identity(s),"修复后目标发生变化")
            return {"ok":True,"ready_address":addr,"replayed":False,"gui":present(after)}
    raise ValueError("未知操作")


if __name__=="__main__":
    if len(sys.argv)==3 and sys.argv[1]=="_work":
        workflow(sys.argv[2])
    else:
        parser=argparse.ArgumentParser(prog="aa#",description="AA# 与正在运行的 MAA 桌面版协作")
        parser.add_argument("action",choices=ACTIONS)
        parser.add_argument("payload",nargs="?",default="{}",help="JSON 对象或 - 读取标准输入")
        args=parser.parse_args()
        try:
            raw=sys.stdin.buffer.read(131073).decode("utf-8") if args.payload=="-" else args.payload
            require(len(raw)<=131072,"请求过长")
            result=dispatch(args.action,json.loads(raw),inline_image=os.environ.get("MAA_SKILL_MCP_CALL")=="1")
        except Exception as e:
            result={"ok":False,"error":str(e)}
        sys.stdout.buffer.write((json.dumps(result,ensure_ascii=False,indent=2,allow_nan=False)+"\n").encode("utf-8"))
        sys.exit(0 if result.get("ok") else 1)
