"""Exercise a compiled hook against a stand-in for the public .NET GUI types."""
import json,os,sys,time,tempfile,subprocess,uuid
from pathlib import Path
from unittest.mock import patch
ROOT=Path(__file__).resolve().parents[2]
SKILL=ROOT/'maa-arknights-assistant'
sys.path.insert(0,str(SKILL/'scripts'))
with tempfile.TemporaryDirectory(prefix='GUI hook ') as d:
    os.environ['MAA_BRIDGE_DIR']=d
    import maa_agent as a
    a.get_app_path = lambda: None  # This fixture is a dotnet test host, not the user's registered MAA.
    hook = Path(sys.argv[3]).resolve() if len(sys.argv)>3 else SKILL/'bridge/windows/MaaGuiBridge.dll'
    env=dict(os.environ, MAA_GUI_BRIDGE='1',DOTNET_STARTUP_HOOKS=str(hook))
    subprocess.run([sys.argv[1],sys.argv[2],"--check-ordinary-labels"],
                   env=dict(env,MAA_GUI_BRIDGE="0"),check=True,timeout=10)
    subprocess.run([sys.argv[1],sys.argv[2],"--check-branded-labels"],env=env,check=True,timeout=15)
    subprocess.run([sys.argv[1],sys.argv[2],"--check-guide"],env=env,check=True,timeout=15)
    proc=subprocess.Popen([sys.argv[1],sys.argv[2]],env=env)
    try:
        s=a.rpc('status',timeout=5)
        assert s['pid']==proc.pid and s['idle'] and s['platform']=='windows',s
        assert s['mumu_capture']==dict(profile="MuMuEmulator12",preset_active=True,enabled=True,
            install_path_set=True,bridge_connection=False,configured_index=2,touch_mode="MiniTouch",
            connected=True,reported_method="MumuExtras")
        general=Path(d)/"mock-general"
        general.touch()
        c=a.rpc('status')['mumu_capture']
        # Saved extras survive switching presets. A disconnected GUI can still hold its last method.
        assert c['enabled'] and c['profile']=='General' and not c['preset_active']
        assert c['connected'] is False and c['reported_method'] is None
        general.unlink()
        legacy=Path(d)/"mock-old-extra"
        legacy.touch()
        c=a.rpc('status')['mumu_capture']
        assert all(c[key] is None for key in ('enabled','install_path_set','bridge_connection','configured_index'))
        legacy.unlink()
        target=dict(pid=proc.pid,address=s['address'])
        frame_target=dict(**target,client=s['client'])
        def frame_rejected(action="capture_frame",contains=None,**args):
            try: a.rpc(action,**args)
            except ValueError as e:
                assert contains is None or contains in str(e),e
                return
            raise AssertionError("unexpected native frame operation")
        for changes in (dict(pid=0),dict(address='localhost:9'),dict(client="Bilibili")):
            frame_rejected(**(frame_target | changes))
        frame_rejected(address=s['address'],client=s['client'])
        import base64,zlib,struct
        def get_frame():
            f=a.rpc("capture_frame",**frame_target)
            assert all(f[k]==v for k,v in frame_target.items()) and f["width"]==2 and f["height"]==1,f
            png=base64.b64decode(f["png"],validate=True)
            size=struct.unpack(">I",png[33:37])[0]
            return zlib.decompress(png[41:41+size])
        assert get_frame()!=get_frame()  # Each request made a new native capture.
        inline=a.dispatch("screenshot",{},inline_image=True)
        assert inline["source"]=="MaaCore" and base64.b64decode(inline["png"],validate=True).startswith(b"\x89PNG")
        for flag,reason in (("mock-fail-frame","旧画面"),("mock-bad-frame","有效 PNG"),
                            ("mock-stale-address",None),("mock-busy",None)):
            (Path(d)/flag).touch()
            frame_rejected(contains=reason,**frame_target)
            (Path(d)/flag).unlink()
        def capture_refused(**args):
            try: a.rpc('capture_test',**args)
            except ValueError: return
            raise AssertionError("unexpected capture verification")
        capture_refused(**target)  # Auto detection is enabled.
        fixed=Path(d)/'mock-fixed-adb'
        disconnected=Path(d)/"mock-disconnected"
        disconnected.touch()
        frame_rejected(**frame_target)
        frame_rejected("capture_connect",**frame_target)
        fixed.touch()
        for flag in ("mock-bridge-index","mock-vm-kill-adb","mock-fail-connect"):
            (Path(d)/flag).touch()
            frame_rejected("capture_connect",**frame_target)
            (Path(d)/flag).unlink()
            assert a.rpc("status")["idle"]
        assert a.rpc("capture_connect",**frame_target)==dict(ok=True,**frame_target)
        assert get_frame()
        disconnected.unlink()
        capture_refused(address=s['address'])
        capture_refused(pid=proc.pid+1,address=s['address'])
        capture_refused(pid=proc.pid,address='127.0.0.1:1')
        busy=Path(d)/'mock-busy'
        busy.touch()
        capture_refused(**target)
        busy.unlink()
        for unsafe in ('mock-old-extra','mock-bridge-index','mock-vm-bridge-index','mock-kill-adb','mock-vm-kill-adb','mock-stale-address'):
            flag=Path(d)/unsafe
            flag.touch()
            capture_refused(**target)
            flag.unlink()
        assert not (Path(d)/'mock-tested-capture').exists()
        assert a.rpc('capture_test',**target)==dict(ok=True,**target,profile="MuMuEmulator12",width=1280,
            height=720,method="MumuExtras",enhanced=True)
        fallback=Path(d)/'mock-fallback'
        fallback.touch()
        result=a.rpc('capture_test',**target)
        assert result['method']=='RawByNc' and not result['enhanced']
        fallback.unlink()
        for stale in ('mock-no-method','mock-no-frame'):
            flag=Path(d)/stale
            flag.touch()
            capture_refused(**target)
            flag.unlink()
        fixed.unlink()
        assert a.rpc('status')['idle'] and a.rpc('status')['run']==s['run']
        deadline=time.monotonic()+4
        while not all(s['injected_label'].values()) and time.monotonic()<deadline:
            time.sleep(.05)
            s=a.rpc('status')
        assert s['injected_label']=={'window':True,'tray':True}
        assert a.dispatch('configure',{'changes':{'Award.Mail':True}})['readback']=={'Award.Mail':True}
        assert a.rpc("detect",pid=proc.pid)["ok"]
        assert a.rpc("status")['injected_label']=={'window':True,'tray':True}
        for value in (False,True):
            assert a.dispatch('configure',{'changes':{'Award.IsEnable':value}})['ok']
            assert a.rpc('status')['tasks'][1]['enabled']==value
        snap=a.rpc("status")
        assert snap["queue_selection"]==1
        award=snap["tasks"][1]
        for changed in ([award, award], [dict(award, index=0)], [dict(award, settings={})], []):
            try: a.rpc("start",mode="daily",queue=changed)
            except ValueError: pass
            else: raise AssertionError("stale or ambiguous queue accepted")
        receipt=a.rpc("start",mode="daily",queue=[award])
        for _ in range(25):
            filtered=a.rpc("status")
            if filtered["idle"]: break
        assert filtered["run"]["id"]==receipt["id"] and filtered["run"]["evidence"]==["Award:Completed"]
        assert [t["settings"] for t in filtered["tasks"]]==[t["settings"] for t in snap["tasks"]]
        all_names=['135****1234','135****2345']
        assert len(a.rpc('sync',accounts=all_names)['created'])==2
        assert not a.rpc('sync',accounts=all_names)['created']
        for mode,target,status in [('switch',all_names[1],'completed'),('remaining','','completed'),
                                   ('switch','mismatch','failed'),('daily','','completed')]:
            receipt=a.rpc('start',mode=mode,account=target)
            for _ in range(25):
                r=a.rpc('status')
                if r['idle']: break
            print(mode,r['run'])
            assert r['run']['id']==receipt['id'] and r['run']['state']==status,r
            assert r['tasks'][0]['settings']['AccountName']=='original'
        folder=Path(d)
        # Exercise the real WPF dispatcher and property rollback with inert
        # files in the mock's directory. No emulator or adb process is started.
        root=folder/'测试 MuMu'
        nx=root/'nx_main'
        nx.mkdir(parents=True)
        adb=nx/'adb.exe'
        adb.touch()
        (nx/'MuMuManager.exe').touch()
        before=a.rpc('status')
        assert before['connection_api']==1 and before['configured_adb']=='adb.exe',before
        bind=dict(pid=proc.pid,expected_profile=before['profile'],expected_address=before['address'],
                  expected_adb=before['configured_adb'],expected_client=before['client'],
                  expected_detect=before['detect_once'],expected_always=before['auto_detect'],
                  address='127.0.0.1:17171',adb=str(adb),root=str(root),client='YoStarJP',
                  replace=True,enhance=True)
        def bind_rejected(**changes):
            try: a.rpc('bind_connection',**(bind | changes))
            except ValueError: pass
            else: raise AssertionError(('unexpected bind',changes))
            after=a.rpc('status')
            for key in ('profile','client','configured_adb','address','detect_once','auto_detect','mumu_capture','tasks'):
                assert after[key]==before[key],(key,before[key],after[key])
        bind_rejected()  # Missing renderer.
        (nx/'external_renderer_ipc.dll').touch()
        bind_rejected()  # A DLL next to adb.exe alone is not accepted by MAA.
        sdk=root/'nx_device'/'15.0'/'shell'/'sdk'
        sdk.mkdir(parents=True)
        (sdk/'external_renderer_ipc.dll').touch()
        for change in (dict(replace=False),dict(expected_profile='other'),dict(expected_address=''),
                       dict(expected_client='YoStarEN'),dict(expected_adb='wrong.exe'),dict(pid=proc.pid+1),
                       dict(expected_detect=not before['detect_once']),dict(expected_always=True),
                       dict(address='192.0.2.1:5555'),dict(address='127.0.0.1:0'),dict(root=d),
                       dict(client='unsupported'),dict(adb=str(nx/'MuMuManager.exe'))):
            bind_rejected(**change)
        for name in ('mock-busy','mock-bridge-index','mock-refuse-touch'):
            flag=folder/name
            flag.touch()
            try:
                if name=='mock-bridge-index':
                    before=a.rpc('status')
                bind_rejected()
            finally:
                flag.unlink()
            before=a.rpc('status')
        request_id=uuid.uuid4()
        with patch.object(a.uuid,"uuid4",return_value=request_id):
            reply=a.rpc('bind_connection',**bind)
        assert reply==dict(ok=True,id=request_id.hex,pid=proc.pid,address=bind['address'],client='YoStarJP'),reply
        before=a.rpc('status')
        assert before['client']=='YoStarJP' and before['configured_adb']==str(adb) and before['address']==bind['address']
        assert not before['auto_detect'] and not before['detect_once']
        assert before['mumu_capture']['touch_mode']=='MumuExtras' and before['mumu_capture']['enabled']
        bind_rejected()  # Original snapshot no longer matches.
        def refused(**args):
            try: a.rpc('shutdown',**args)
            except ValueError: pass
            else: raise AssertionError("unexpected shutdown acceptance")
            assert proc.poll() is None
        refused()
        refused(pid=proc.pid+1)
        (folder/'mock-busy').touch()
        refused(pid=proc.pid)
        (folder/'mock-busy').unlink()

        # Keep each acknowledgement in the mailbox so the GUI can check ordering.
        def request_close(control):
            key=uuid.uuid4().hex
            (folder/control).write_text(key,encoding='ascii')
            a.atomic(folder/('request-'+key+'.json'),dict(action='shutdown',pid=proc.pid,id=key,expires=time.time()+8))
            return key
        def wait_file(path):
            end=time.monotonic()+5
            while not path.is_file() and time.monotonic()<end:
                assert proc.poll() is None
                time.sleep(.02)
            assert path.is_file(),path
        key=request_close('mock-busy-after-ack')
        response=folder/('response-'+key+'.json')
        wait_file(folder/'mock-rechecked')
        assert json.loads(response.read_bytes())['state']=='close_requested'
        assert not a.rpc('status')['idle']
        (folder/'mock-busy-after-ack').unlink()
        assert a.rpc('status')['idle']
        key=request_close('mock-expected-close')
        assert proc.wait(timeout=5)==0
        assert json.loads((folder/('response-'+key+'.json')).read_bytes())==dict(
            ok=True,id=key,pid=proc.pid,state='close_requested')
        print('Windows adapter mock passed, including graceful close')
        # A fresh profile must not enter the interactive Enable=true setter.
        # Exercise a failed write first, then retry and verify both UI signals.
        (folder/'mock-cold-mumu').touch()
        proc=subprocess.Popen([sys.argv[1],sys.argv[2]],env=env)
        cold=a.rpc('status',timeout=6)
        assert cold['pid']==proc.pid and cold['mumu_direct_enable']
        assert not cold['mumu_capture']['enabled']
        bind.update(pid=proc.pid)
        for marker in ('mock-vm-bridge-index','mock-refuse-touch'):
            flag=folder/marker
            flag.touch()
            try:
                try: a.rpc('bind_connection',**bind)
                except ValueError: pass
                else: raise AssertionError(marker)
                failed=a.rpc('status')
                assert not failed['mumu_capture']['enabled']
                for k in ('address','client','configured_adb','detect_once'):
                    assert failed[k]==cold[k],k
            finally: flag.unlink()
        signals=[folder/'mock-notified',folder/'mock-touch-option']
        assert [p.read_text() for p in signals]==['False','False']
        assert a.rpc('bind_connection',**bind)['ok']
        capture=a.rpc('status')['mumu_capture']
        assert capture['enabled'] and capture['touch_mode']=='MumuExtras' and not capture['connected']
        assert [p.read_text() for p in signals]==['True','True']
        print('MuMu cold enable, rollback, touch list, notification and reconnect passed')
    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=5)
