namespace AASharp;

internal static partial class Cli
{
    static readonly HashSet<string> BooleanSettings = new(("IsEnable AccountSwitchEnabled EnableTimesLimit UseMedicine " +
        "UseExpiringMedicine UseExpireMedicineForActivity UseStone EnableTargetDrop UseWeeklySchedule UseOptionalStage " +
        "UseCustomAnnihilation UseExpedited RefreshLevel3 ForceRefresh Level3RecruitmentPermitReserveEnabled Level3Choose " +
        "Level4Choose Level5Choose Level6Choose DormTrustEnabled SendClue ReceptionClueExchange OriginiumShardAutoReplenishment " +
        "ContinueTraining Shopping CreditFight VisitFriends OnlyBuyDiscount ReserveMaxCredit ShoppingIgnoreBlackListWhenFull " +
        "Award Mail SignInEvent Orundum Mining FreeGacha Investment").Split(' '));
    static readonly Dictionary<string,(int Min,int Max)> NumberSettings = new()
    {
        ["TimesLimit"]=(1,10000),["MedicineCount"]=(0,999),["StoneCount"]=(0,999),["MedicineExpireDays"]=(0,999),
        ["Series"]=(0,10),["DropCount"]=(1,99999),["MaxTimes"]=(1,999),["Level3RecruitmentPermitReserve"]=(0,9999),
        ["DormThreshold"]=(0,100),["StartCount"]=(1,10000),["InvestCount"]=(0,10000),["Difficulty"]=(0,99)
    };
    static bool IsPrintable(string text) => text.EnumerateRunes().All(r=>r.Value==32 || Rune.GetUnicodeCategory(r) is not
        (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.SpaceSeparator or UnicodeCategory.Surrogate));
    static void Validate(Obj changes,bool temporary=false)
    {
        Require(changes.Count is >0 and <=50,"请提供非空 GUI 字段变更");
        foreach (var (key,v) in changes)
        {
            var pair=key.Split('.');
            Require(pair.Length==2 && (Tasks.Contains(pair[0]) || (temporary && key is "UserDataUpdate.IsEnable"
                or "DepotMaintain.IsEnable" or "OperProgress.IsEnable" or "SwitchTheme.IsEnable" or "Custom.IsEnable"))
                && pair[1]!="","请用 任务类型.属性名 格式");
            var field=pair[1];
            Require(!temporary || field is not ("AccountSwitchEnabled" or "AccountName"),"临时覆盖不可修改切号设置");
            Require(!temporary || field!="IsEnable" || v?.GetValueKind()==JsonValueKind.False,
                "临时队列只能用 IsEnable=false 排除任务。运行未勾选的单项请指定 task");
            bool valid;
            if (BooleanSettings.Contains(field)) valid=v is JsonValue b && b.TryGetValue<bool>(out _);
            else if (NumberSettings.TryGetValue(field,out var bounds))
                valid=v is JsonValue n && n.TryGetValue<int>(out var value) && value>=bounds.Min && value<=bounds.Max;
            else if (field is "AccountName" or "DropId" or "FirstList" or "BlackList" or "Squad" or "Roles" or "UsesOfDrones")
                valid=v is JsonValue s && s.TryGetValue<string>(out var text) && text.Length<=256 && IsPrintable(text)
                    && (field!="UsesOfDrones" || text is "_NotUse" or "Money" or "SyntheticJade" or "CombatRecord" or "PureGold" or "OriginStone" or "Chip");
            else valid=field=="StagePlan" && v is Arr { Count: >=1 and <=20 } stages &&
                stages.All(x=>x is JsonValue val && val.TryGetValue<string>(out var stage)
                    && Regex.IsMatch(stage,@"\A[A-Za-z0-9][A-Za-z0-9@-]{0,64}\z") && !stage.StartsWith("ssreopen-",StringComparison.OrdinalIgnoreCase));
            Require(valid,"不支持该值或字段 "+key);
        }
    }
    static IEnumerable<Obj> TaskRows(Obj gui) => gui["tasks"]!.AsArray().Select(r=>r!.AsObject());
    static void VerifyFields(Obj gui,Obj changes)
    {
        foreach (var (key,_) in changes)
        {
            var pair=key.Split('.');
            var rows=TaskRows(gui).Where(r=>Str(r,"type")==pair[0]).ToArray();
            Require(rows.Length==1,pair[0]+" 缺失或有多项，不能猜测要修改哪条");
            Require(pair[1]=="IsEnable" || rows[0]["settings"]!.AsObject().ContainsKey(pair[1]),"本版 GUI 不支持 "+key);
        }
    }
    static Obj Configure(Obj p)
    {
        Require(p.Count==1 && p["changes"] is Obj,"请提供 changes");
        var changes=p["changes"]!.AsObject();
        Validate(changes);
        using var guard=Lock();
        Require(!Active(),"多步任务执行中，不能更改配置");
        var gui=Connected(true);
        Require(Flag(gui,"idle"),"GUI 正忙");
        VerifyFields(gui,changes);
        Rpc("configure",new(){["changes"]=changes.DeepClone(),["pid"]=Int(gui,"pid")});
        var after=Rpc("status");
        Require(Same(after,gui),"GUI 实例切换，未验证写入");
        VerifyFields(after,changes);
        var readback=new Obj();
        foreach (var (key,_) in changes)
        {
            var pair=key.Split('.');
            var row=TaskRows(after).Single(r=>Str(r,"type")==pair[0]);
            var settings=row["settings"]!.AsObject();
            readback[key]=(settings.ContainsKey(pair[1]) ? settings[pair[1]] : row["enabled"])?.DeepClone();
        }
        bool match=JsonNode.DeepEquals(changes,readback);
        if (readback.ContainsKey("StartUp.AccountName"))
            readback["StartUp.AccountName"]=Str(readback,"StartUp.AccountName")=="" ? "" : "[已设置]";
        return new(){["ok"]=match,["readback"]=readback};
    }
    static Obj Present(Obj gui)
    {
        var output=gui.DeepClone().AsObject();
        output.Remove("profile_restart_pending");
        output.Remove("logs");
        output.Remove("accounts");
        output["account_count"]=(gui["accounts"] as Arr)?.Count;
        foreach (var task in TaskRows(output))
            if (Str(task["settings"],"AccountName")!="") task["settings"]!["AccountName"]="[已设置]";
        output["diagnosis"]=BasicDiagnosis(gui);
        return output;
    }
    static Dictionary<string,Obj> ProfileInventory(Obj gui)
    {
        Require(Str(gui,"platform")=="windows","官方 Profile 轮换目前支持 Windows MAA");
        int pid=Int(gui,"pid");
        var reply=Rpc("profiles",new(){["pid"]=pid});
        Require(pid>0 && Int(reply,"pid")==pid && Str(reply,"current")==Str(gui,"profile"),"读取期间 MAA 实例或配置已改变");
        var profiles=new Dictionary<string,Obj>(StringComparer.Ordinal);
        foreach (var item in reply["profiles"]!.AsArray())
        {
            var name=Str(item,"name");
            var snap=item!["snapshot"]!.AsObject();
            Require(name.Length>0 && name==Str(snap,"profile") && Int(snap,"pid")==pid && Str(snap,"platform")=="windows"
                && profiles.TryAdd(name,snap),"官方配置清单不一致");
        }
        Require(profiles.ContainsKey(Str(gui,"profile")),"官方配置清单缺少当前配置");
        return profiles;
    }
    static bool ValidLogin(string name) => name.Length is >=1 and <=128 && name==name.Trim() && IsPrintable(name);
    static string Wake(Obj snapshot)
    {
        var tasks=TaskRows(snapshot).Where(r=>Str(r,"type")=="StartUp").ToList();
        Require(tasks.Count==1 && Flag(tasks[0],"enabled"),"配置须启用唯一的开始唤醒任务");
        var settings=tasks[0]["settings"];
        string name=Str(settings,"AccountName");
        Require(Flag(settings,"AccountSwitchEnabled") && ValidLogin(name),
            "请在该配置的开始唤醒中开启账号切换并填写游戏登录名");
        return name;
    }
    static Obj Profiles(Obj gui)
    {
        var rows=new Arr();
        foreach (var (name,s) in ProfileInventory(gui))
        {
            var wake=TaskRows(s).Where(r=>Str(r,"type")=="StartUp").ToList();
            bool ready=wake.Count==1 && Flag(wake[0],"enabled") &&
                Flag(wake[0]["settings"],"AccountSwitchEnabled") && ValidLogin(Str(wake[0]["settings"],"AccountName"));
            rows.Add(new Obj{["name"]=name,["client"]=Str(s,"client"),["address"]=s["address"]?.DeepClone(),
                ["account_configured"]=ready,["tasks"]=new Arr(TaskRows(s).Where(r=>Flag(r,"enabled")).Select(r=>r["type"]?.DeepClone()).ToArray())});
        }
        return new(){["ok"]=true,["current"]=Str(gui,"profile"),["profiles"]=rows};
    }
}
