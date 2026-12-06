"""Exercise a compiled hook against a stand-in for the public .NET GUI types."""
import os,sys,time,tempfile,subprocess
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
SKILL=ROOT/'maa-arknights-assistant'
sys.path.insert(0,str(SKILL/'scripts'))
with tempfile.TemporaryDirectory(prefix='GUI hook ') as d:
    os.environ['MAA_BRIDGE_DIR']=d
    import maa_agent as a
    env=dict(os.environ, MAA_GUI_BRIDGE='1',DOTNET_STARTUP_HOOKS=str(SKILL/'bridge/windows/MaaGuiBridge.dll'))
    proc=subprocess.Popen([sys.argv[1],sys.argv[2]],env=env)
    try:
        s=a.rpc('status',timeout=5)
        assert s['pid']==proc.pid and s['idle'] and s['platform']=='windows',s
        assert a.dispatch('configure',{'changes':{'Award.Mail':True}})['readback']=={'Award.Mail':True}
        assert a.rpc("detect",pid=proc.pid)["ok"]
        for value in (False,True):
            assert a.dispatch('configure',{'changes':{'Award.IsEnable':value}})['ok']
            assert a.rpc('status')['tasks'][1]['enabled']==value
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
        print('Windows adapter mock passed')
    finally:
        proc.terminate()
        proc.wait(timeout=5)
