using System.Buffers.Binary;

namespace AASharp;

internal static partial class Cli
{
    static string? FindAdb(Obj gui)
    {
        var input=Str(gui,"adb");
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (Path.GetFileName(input).ToLowerInvariant() is not ("adb" or "adb.exe" or "hd-adb.exe" or "nox_adb.exe" or "adb_server.exe" or "adb_server"))
            return null;
        if (Path.IsPathFullyQualified(input)) return File.Exists(input) ? Path.GetFullPath(input) : null;
        if (Path.GetFileName(input)!=input) return null;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(folder)) continue;
            var path=Path.Combine(folder,Path.HasExtension(input) ? input : input+".exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }
    static string AdbRun(string adb,params string[] args)
    {
        var psi=new ProcessStartInfo(adb) { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8 };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var child=Process.Start(psi) ?? throw new IOException("ADB 启动失败");
        child.StandardInput.Close();
        var stdout=child.StandardOutput.ReadToEndAsync();
        var stderr=child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(12000))
        {
            child.Kill();
            throw new TimeoutException("ADB 查询超时");
        }
        Require(child.ExitCode==0,"ADB 调用失败");
        return stdout.GetAwaiter().GetResult().Trim();
    }
    static Obj ResolveDevice(Obj gui,Action? cancel=null)
    {
        if (Str(gui,"platform")!="windows" || Str(gui,"connection")!="adb" ||
            !Flag(gui,"detect_once") || Flag(gui,"auto_detect")) return gui;
        var addr=Str(gui,"address");
        if (addr!="" && FindAdb(gui)!=null) return gui;
        Require(Flag(gui,"idle"),"GUI 正在工作，未检测模拟器");
        cancel?.Invoke();
        if (Str(gui,"emulator")!="" || Flag(gui,"emulator"))
        {
            Rpc("emulator",new(){["pid"]=Int(gui,"pid")});
            for (int i=0;i<5;i++) { cancel?.Invoke(); Thread.Sleep(1000); }
        }
        cancel?.Invoke();
        Rpc("detect",new(){["pid"]=Int(gui,"pid")},25);
        var after=Rpc("status");
        var original=Identity(gui);
        original[^1]=after["address"]?.DeepClone();
        Require(JsonNode.DeepEquals(original,Identity(after)) && Flag(after,"idle"),"检测期间 GUI 实例或配置发生变化");
        Require(addr=="" || addr==Str(after,"address"),"检测到另一设备，请核对 GUI 连接设置");
        Require(Str(after,"address")!="" && FindAdb(after)!=null,"GUI 无法确定模拟器地址和 ADB 路径");
        return after;
    }
    static (string adb,string addr) Emulator(Obj gui,Action? cancel=null)
    {
        Require(Flag(gui,"idle") && Str(gui,"connection")=="adb","模拟器准备仅支持空闲的 ADB 连接");
        string addr=Str(gui,"address");
        string adb=FindAdb(gui) ?? throw new InvalidOperationException("GUI 的 ADB 路径不可用，请核对连接设置");
        Require(Regex.IsMatch(addr,@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,127}(:[0-9]{1,5})?\z"),"请先在 GUI 选择明确的模拟器地址");
        bool Ready()
        {
            foreach (string line in AdbRun(adb,"devices").Split('\n'))
            {
                var fields=line.Split('\t');
                if (fields.Length<2 || fields[0]!=addr) continue;
                string state=fields[1].Trim();
                Require(state!="unauthorized","设备未授权，需要在设备上允许调试");
                return state=="device" && AdbRun(adb,"-s",addr,"shell","getprop","sys.boot_completed")=="1";
            }
            return false;
        }
        if (Ready()) return (adb,addr);
        if (addr.Contains(':')) AdbRun(adb,"connect",addr);
        if (Ready()) return (adb,addr);
        cancel?.Invoke();
        Rpc("emulator",new(){["pid"]=Int(gui,"pid")});
        for(int i=0;i<45;i++)
        {
            cancel?.Invoke();
            if (i%4==1 && addr.Contains(':')) AdbRun(adb,"connect",addr);
            if (Ready()) return (adb,addr);
            Thread.Sleep(2000);
        }
        throw new TimeoutException("模拟器启动或 ADB 连接超时，未运行日常");
    }

    static uint[] PngTable() => Enumerable.Range(0,256).Select(i =>
    {
        uint crc=(uint)i;
        for(int bit=0;bit<8;bit++) crc=(crc>>1)^((crc&1)==0 ? 0u : 0xedb88320u);
        return crc;
    }).ToArray();
    static readonly uint[] CrcTable=PngTable();

    static int PngInt(byte[] png,int offset) => BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset,4));
    static byte[] CaptureFrame(Obj gui)
    {
        Require(Str(gui,"platform")=="windows" && Flag(gui,"idle") && Str(gui,"connection")=="adb","引擎截图需要空闲的 Windows MAA 模拟器连接");
        int pid=Int(gui,"pid");
        string addr=Str(gui,"address"), client=Str(gui,"client");
        Require(pid>0 && addr!="" && client!="","无法核对 MAA 截图目标");
        var reply=Rpc("capture_frame",new(){["pid"]=pid,["address"]=addr,["client"]=client},20);
        Require(Int(reply,"pid")==pid && Str(reply,"address")==addr && Str(reply,"client")==client,"MAA 截图回执与目标不符");
        int width=Int(reply,"width"),height=Int(reply,"height");
        Require(width is >0 and <=8192 && height is >0 and <=8192 && width*height<=16777216,"MAA 引擎截图尺寸无效");
        string encoded=Str(reply,"png");
        Require(encoded.Length is >0 and <=22369624 && !encoded.Any(char.IsWhiteSpace),"引擎未返回有效的 PNG");
        byte[] png=Convert.FromBase64String(encoded);
        Require(png.Length is >=45 and <=16777216 && png.AsSpan(0,16).SequenceEqual(
            new byte[]{137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82}) && PngInt(png,16)==width && PngInt(png,20)==height,
            "MAA 引擎 PNG 无效或尺寸与回执不符");
        bool hasData=false;
        for(int pos=8;pos+12<=png.Length;)
        {
            int size=PngInt(png,pos);
            if (size<0 || size>png.Length-pos-12) break;
            var chunk=png.AsSpan(pos+4,size+4);
            uint crc=uint.MaxValue;
            foreach (var b in chunk) crc=(crc>>8)^CrcTable[(crc^b)&255];
            if (~crc!=(uint)PngInt(png,pos+8+size)) break;
            if (chunk[..4].SequenceEqual("IDAT"u8) && size>0) hasData=true;
            pos+=size+12;
            if (chunk[..4].SequenceEqual("IEND"u8))
            {
                if (hasData && size==0 && pos==png.Length) return png;
                break;
            }
        }
        throw new InvalidOperationException("MAA 引擎 PNG 不完整或校验失败");
    }
    static Obj Screenshot()
    {
        using var guard=Lock();
        Require(!Active(),"多步任务执行中，不能请求截图");
        var png=CaptureFrame(Connected());
        var result=new Obj{["ok"]=true,["source"]="MaaCore",["width"]=PngInt(png,16),["height"]=PngInt(png,20)};
        if (Environment.GetEnvironmentVariable("MAA_SKILL_MCP_CALL")=="1") result["png"]=Convert.ToBase64String(png);
        else
        {
            string path=Path.Combine(Dir,"screen-"+Guid.NewGuid().ToString("N")+".png");
            using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            f.Write(png);
            result["screenshot"]=path;
        }
        return result;
    }
}
