// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;
using System.Text.Json;
using System.Net;

internal static partial class Gui
{
    // In MAA 6.23.3 Enable=true always opens the path autodetection dialog,
    // even if EmulatorPath is already set. Mirror the non-interactive parts of
    // that setter only for the verified MuMu model. Never handle other dialogs.
    static void EnableVerifiedMuMu(object vm, object extrasVm, object extra, List<Edit> edits)
    {
        bool enabled=(bool)Get(extrasVm,"Enable");
        if (enabled!=(bool)Get(extra,"IsEnabled") || (bool)Get(extrasVm,"EnableBridgeConnection"))
            throw new Exception("MuMu 增强状态或桥接索引不一致，请核对连接设置");
        if (enabled) return;

        var type=T("Models.EmulatorConnectionExtra.MuMu12Extra");
        var field=type.GetField("<Enable>k__BackingField",InstancePrivate);
        var notify=type.GetMethod("NotifyOfPropertyChange",InstancePrivate,[typeof(string)]);
        var update=vm.GetType().GetMethod("OnMuMuExtrasEnableChanged",[typeof(bool)]);
        var proxy=Get(T("Helper.Instances"),"AsstProxy");
        var connected=Property(proxy,"Connected");
        if (extrasVm.GetType()!=type || field?.FieldType!=typeof(bool) || field.IsInitOnly ||
            field.GetValue(extrasVm) is not false || notify==null || update==null || !connected.CanWrite)
            throw new Exception("当前 MAA 不支持自动启用 MuMu 增强，请在连接设置中手动启用后重试");

        // Undo via Enable=false, which also restores the touch-mode list and
        // notifies WPF without running autodetection. Never reuse a stale connection.
        edits.Add(new Edit(extrasVm,Property(extrasVm,"Enable"),false,true));
        field.SetValue(extrasVm,true);
        Property(extra,"IsEnabled").SetValue(extra,true);
        notify.Invoke(extrasVm,["Enable"]);
        update.Invoke(vm,[true]);
        connected.SetValue(proxy,false);
        if (!(bool)Get(extrasVm,"Enable") || !(bool)Get(extra,"IsEnabled") || (bool)Get(proxy,"Connected"))
            throw new Exception("MuMu 增强状态回读不一致");
    }

    // Called on the WPF dispatcher. The caller cannot nominate an arbitrary
    // property, remote device, script, profile or executable.
    static object BindConnection(JsonElement req)
    {
        var vm = Get(T("ViewModels.UI.SettingsViewModel"), "ConnectSettings");
        string Text(string key) => req.GetProperty(key).GetString() ?? "";
        string address = Text("address"), adb = Text("adb"), client = Text("client");
        if (Pc || req.GetProperty("pid").GetInt32()!=Environment.ProcessId ||
            Text("expected_profile")!=ActiveProfile || Text("expected_client")!=Client ||
            Text("expected_address")!=(string)Get(Connect,"Address") ||
            Text("expected_adb")!=(string)Get(Connect,"AdbPath") ||
            req.GetProperty("expected_detect").GetBoolean()!=(bool)Get(Connect,"AutoDetect") ||
            req.GetProperty("expected_always").GetBoolean()!=(bool)Get(Connect,"AlwaysAutoDetect"))
            throw new Exception("连接设置或目标已改变，未修改");
        if (!IPEndPoint.TryParse(address,out var endpoint) || !endpoint.Address.Equals(IPAddress.Loopback) ||
            endpoint.Port<=0 || endpoint.ToString()!=address || !Path.IsPathFullyQualified(adb) ||
            adb.StartsWith(@"\\") || !File.Exists(adb) || !Path.GetFileName(adb).Equals("adb.exe",StringComparison.OrdinalIgnoreCase))
            throw new Exception("仅允许已核实的本机 MuMu ADB");
        string root = Text("root");
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\") ||
            !new[]{"nx_main","shell"}.Any(d=>Path.GetFullPath(Path.Combine(root,d,"adb.exe")).Equals(adb,StringComparison.OrdinalIgnoreCase)) ||
            !(File.Exists(Path.Combine(Path.GetDirectoryName(adb)!,"MuMuManager.exe")) ||
              File.Exists(Path.Combine(Path.GetDirectoryName(adb)!,"mumu-cli.exe"))))
            throw new Exception("MuMu 安装目录与 ADB 不一致");
        if ((Text("expected_address")!="" || Text("expected_adb")!="") && !req.GetProperty("replace").GetBoolean())
            throw new Exception("已有连接设置，未授权替换");
        string nativeClient=client switch {
            "Official" or "Bilibili"=>client,"YoStarEN"=>"EN","YoStarJP"=>"JP","YoStarKR"=>"KR","txwy"=>"Txwy",
            _=>throw new Exception("无法核对客户端") };
        bool enhance = req.GetProperty("enhance").GetBoolean();
        var extra=Get(Get(Connect,"Extras"),"Mumu12");
        if ((bool)Get(extra,"EnableBridgeConnection")) throw new Exception("已配置桥接索引，保留现有连接");
        // Same candidates as the supported GUI's EmulatorPath setter. A DLL
        // next to adb.exe alone is insufficient and would trigger a WPF warning.
        if (enhance && !new[]{"nx_device/15.0/shell","nx_device/12.0/shell","shell"}
                .Any(d=>File.Exists(Path.Combine(root,d,"sdk","external_renderer_ipc.dll"))))
            throw new Exception("未找到 MuMu 截图增强组件");
        var edits=new List<Edit>();
        var history=vm.GetType().GetProperty("ConnectAddressHistory")?.GetValue(vm) as IList
            ?? Optional(Connect,"AddressHistory") as IList;
        var originalHistory=history?.Cast<object>().ToArray();
        var oldTouch=Get(vm,"TouchMode");
        void Change(object owner,string key,object value)
        {
            var prop=Property(owner,key);
            if (prop.PropertyType.IsEnum && value is string name) value=Enum.Parse(prop.PropertyType,name);
            object? before=prop.GetValue(owner);
            if (Equals(before,value)) return;
            edits.Add(new Edit(owner,prop,before,value));
            prop.SetValue(owner,value);
            if (!Equals(prop.GetValue(owner),value)) throw new Exception("MAA 拒绝连接设置 "+key);
        }
        try
        {
            Change(vm,"AlwaysAutoDetectConnection",false);
            Change(vm,"AutoDetectConnection",false);
            Change(vm,"ConnectConfig","MuMuEmulator12");
            Change(vm,"AdbPath",adb);
            Change(vm,"ConnectAddress",address);
            Change(Runtime,"ClientType",nativeClient);
            if (enhance)
            {
                var extrasVm=Get(vm,"ExtraConfig");
                Change(extrasVm,"EmulatorPath",root);
                EnableVerifiedMuMu(vm,extrasVm,extra,edits);
                Change(vm,"TouchMode","MumuExtras");
            }
            if (!Equals(Get(Connect,"Address"),address) || !Equals(Get(Connect,"AdbPath"),adb) ||
                Client!=client || (bool)Get(Connect,"AutoDetect") || (bool)Get(Connect,"AlwaysAutoDetect") ||
                Get(Connect,"Config").ToString()!="MuMuEmulator12" ||
                (enhance && (!(bool)Get(extra,"IsEnabled") || Get(Connect,"TouchMode").ToString()!="MumuExtras" ||
                    !Equals(Get(extra,"EmulatorPath"),root))))
                throw new Exception("MAA 连接配置回读不一致");
            return new {ok=true,id=req.GetProperty("id").GetString(),pid=Environment.ProcessId,address,client};
        }
        catch
        {
            foreach(var edit in edits.AsEnumerable().Reverse())
                edit.Field.SetValue(edit.Item,edit.Before);
            if (!Equals(oldTouch,Get(vm,"TouchMode"))) Property(vm,"TouchMode").SetValue(vm,oldTouch);
            if (history!=null && originalHistory!=null && !history.IsReadOnly && !history.IsFixedSize)
            {
                history.Clear();
                foreach(var entry in originalHistory) history.Add(entry);
            }
            throw;
        }
    }
}
