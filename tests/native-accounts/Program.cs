// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
// No player screenshots, live serials, or account data. Optional Windows OCR uses a generated frame.
using System.Drawing.Imaging;
namespace AASharp;

internal static partial class Cli
{
    const string A="123****1001", B="123****1002", C="123****1003";
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Unexpected acceptance");
    }
    static Obj Line(string text, int x, int y) => new()
    {
        ["words"] = new Arr(new Obj{ ["text"]=text, ["x"]=x, ["y"]=y })
    };
    static Obj Dialog(string second=B) => new()
    {
        ["hits"]=new Obj{ ["AccountManagerOfficial"]=new Arr(640,203), ["OfficialTrashCandidate"]=new Arr(812,421,812,513),
            ["OfficialCollapse"]=new Arr(813,346) },
        ["lines"]=new Arr(Line(A+"最近",550,342), Line(A+"最近",550,411), Line("上次登录 31 分钟前",550,440),
            Line(second,550,503), Line("上次登录 1 小时前",550,529)),
        ["header_phones"]=new Arr(A), ["row_phones"]=new Arr(new Obj {["y"]=421,["text"]=A})
    };
    static AccountReader.Observation Visual(Obj data) => AccountReader.VisualPage(data,"Official",1280,720);
    static void TestMergedRecentBadge()
    {
        static Obj Crop(int width, string name=A, bool recent=true, int y=421) =>
            new() { ["y"]=y, ["text"]=name, ["width"]=width, ["recent"]=recent };
        var dialog=Dialog();
        dialog["lines"]![0]=Line("123““10010",558,345);
        dialog["lines"]![1]=Line("123““10010",560,408);
        dialog["row_phones"]=new Arr(Crop(122),Crop(124),Crop(132),Crop(122,B,false,513));
        var page=Visual(dialog);
        Check(page.Rows.SequenceEqual([A,B]) && page.Current.SequenceEqual([A]) && page.NeedsHistoryMatch,
            "a trailing glyph on the recent row must be verified against actual history");
        foreach(var bad in new Arr[] {
            new(), new(Crop(122)), new(Crop(122),Crop(122)), new(Crop(122),Crop(132)),
            new(Crop(122,recent:false),Crop(124,recent:false)), new(Crop(122),Crop(124,y:419)),
            new(Crop(122),Crop(124),Crop(132,B)), new(Crop(122,B),Crop(124,B)),
            new(Crop(122,"124****1001"),Crop(124,"124****1001"))
        })
        {
            dialog["row_phones"]=bad;
            Check(Visual(dialog).Blocked!="","unproven badge, misplaced or inconsistent crop");
        }
        dialog["row_phones"]=new Arr(Crop(122),Crop(124));
        dialog["lines"]![1]=Line("123““01001",560,408);
        Check(Visual(dialog).Blocked!="","leading digit cannot be treated as a trailing badge");
        dialog["lines"]![1]=Line("123****10010",560,408);
        dialog["lines"]![3]=Line(A,550,503);
        var duplicate=Visual(dialog);
        Check(duplicate.Rows.SequenceEqual([A,A]),"both physical history rows survive recognition");
        Reject(()=>AccountReader.ScanList("Official",()=>duplicate,(_,_)=>{},false,_=>{}));
    }
    static AccountReader.Observation Native(params string[] names)
    {
        string p=AccountPackages["Official"];
        var nodes=string.Concat(names.Select((n,i) =>
            $"<node package='{p}' resource-id='account_name' bounds='[100,{i*70+100}][400,{i*70+160}]' text='{n}'/>"));
        return AccountReader.XmlPage($"<hierarchy><node package='{p}' class='ListView' resource-id='account_list' bounds='[50,80][520,440]'>{nodes}</node></hierarchy>","Official")!;
    }
    static void TestDeviceGuards()
    {
        const string p="com.hypergryph.arknights";
        DisplayDump=$"Display: mDisplayId=0\n mCurrentFocus={p}/.Main\n cur=1920x1080";
        var dev = new AccountReader.Device("fake","fixture","Official","",()=>{},()=>throw new Exception("unexpected capture"));
        AdbQueries.Clear();
        const string direct="exec-out uiautomator dump /dev/tty", tty="shell -tt uiautomator dump /dev/tty";
        AdbFixtures[direct]="ENXIO";
        AdbFixtures[tty]=$"<hierarchy><node package='{p}' text='账号管理' clickable='true' bounds='[100,150][300,270]'/></hierarchy>";
        var page=dev.Page();
        Check(page.Step=="账号管理" && dev.Page().Step=="账号管理", "XML navigation");
        Check(AdbQueries.Where(q=>q.Contains("uiautomator")).SequenceEqual([direct,tty,tty]), "PTY preference");
        var input=AccountReader.InputArgs("tap",page.Bounds,new(0,1920,1080),null);
        Check(input.SequenceEqual(["shell","input","tap","200","210"]),"primary XML coordinates");
        var swipe=AccountReader.InputArgs("down",new(480,375,776,555),new(9,1920,1080),(1280,720));
        Check(swipe.SequenceEqual(["shell","input","-d","9","swipe","942","751","942","643","420"]), "virtual swipe");
        DisplayDump=DisplayDump.Replace("mDisplayId=0","mDisplayId=9");
        Reject(()=>dev.Act("tap",page.Bounds));
        AdbQueries.Clear();
        int attempts=0;
        var virtualDevice=new AccountReader.Device("fake","fixture","Official","",()=>{},()=>
        {
            attempts++;
            throw new InvalidOperationException("capture failed");
        });
        Reject(()=>virtualDevice.Page());
        Check(attempts==1 && virtualDevice.Diagnostic==null &&
            AdbQueries.All(q=>q=="shell dumpsys window displays"), "virtual display has no ADB capture fallback");
        DisplayDump="old window manager";
        AdbFixtures["shell dumpsys display"]="Logical Displays: size=1\n  Display 0:\n      mHasContent=true";
        AdbFixtures["shell dumpsys window windows"]=$"mCurrentFocus=Window{{1 u0 {p}/.Main}}";
        AdbFixtures["shell wm size"]="Physical size: 2560x1440\nOverride size: 1920x1080";
        Check(dev.Foreground()==new AccountReader.Display(0,1920,1080),"verified single-display fallback");
        AdbFixtures["shell dumpsys window windows"]=$"mCurrentFocus=Window{{1 u0 {p}.bilibili/.Main}}";
        Check(dev.Foreground()==null,"wrong package");
        AdbFixtures["shell dumpsys display"]="Logical Displays: size=2\n  Display 0:";
        Reject(()=>dev.Foreground());
    }
    static void TestOcr()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(dir.FullName,"resource/template/WakeUp/AccountManager");
            Directory.CreateDirectory(path);
            using var frame=new Bitmap(1280,720);
            using(var g=Graphics.FromImage(frame))
            using(var font=new Font("Arial",27,GraphicsUnit.Pixel))
            {
                g.Clear(Color.White);
                foreach(var (name,y) in new[]{(A,401),(B,465)})
                {
                    g.DrawString(name,font,Brushes.Black,445,y-16);
                    g.FillRectangle(Brushes.Black,800,y-8,19,19);
                    g.FillRectangle(Brushes.White,805,y-3,8,9);
                }
            }
            using(var mark=frame.Clone(new Rectangle(797,390,24,26),frame.PixelFormat))
                mark.Save(Path.Combine(path,"AccountManagerTrashButton.png"),ImageFormat.Png);
            using var png=new MemoryStream();
            frame.Save(png,ImageFormat.Png);
            var page=AccountReader.Vision(png.ToArray(),dir.FullName,"Official");
            Check(page.Rows.SequenceEqual([A,B]), "OCR fixture failed: " + page.Blocked);
        }
        finally { dir.Delete(true); }
    }
    // The digest is from the preview.9 Windows implementation. Hash names,
    // relative paths and regions so the tests don't redistribute a second map.
    static void CheckTemplateMap()
    {
        const string expected="62fafafc708f4317501d4b125f6a4f28fc8d5ed39c3c1aefa47f353e699e75d6";
        var specs=JsonNode.Parse(ResourceText("MaaAccountLayout.json"))!["templates"]!.AsArray();
        var transcript=new StringBuilder();
        var dir=Directory.CreateTempSubdirectory("AA-Layout-");
        try
        {
            foreach (string client in new[]{"Official","txwy","YoStarKR","Bilibili"})
            foreach (string layout in new[]{"root","flat"})
            foreach (string mode in new[]{"none","standard","both","regional","partial"})
            {
                string folder=Path.Combine(dir.FullName,client,layout,mode);
                string root=layout=="root" ? Path.Combine(folder,"resource") : folder;
                Directory.CreateDirectory(Path.Combine(root,"template"));
                for(int i=0;i<specs.Count;i++)
                foreach (string side in new[]{"standard","regional"})
                {
                    if (mode!=side && mode is not ("both" or "partial")) continue;
                    if (mode=="partial" && (i+(side=="regional"?1:0))%3==0) continue;
                    string sub=side=="standard" ? root : Path.Combine(root,"global",client,"resource");
                    string file=Path.GetFullPath(Path.Combine(sub,"template",Str(specs[i],"file")));
                    Check(file.StartsWith(sub+Path.DirectorySeparatorChar,StringComparison.Ordinal),"fixture file");
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllBytes(file,[]);
                }
                transcript.Append($"{client}/{layout}/{mode}\n");
                foreach (var entry in JsonNode.Parse(AccountReader.Templates(folder,client))!.AsArray().OfType<Obj>())
                {
                    string path=Path.GetRelativePath(root,Str(entry,"file")).Replace('\\','/');
                    string roi=string.Join(",",entry["roi"]!.AsArray().Select(n=>n!.GetValue<int>()));
                    transcript.Append($"{Str(entry,"name")}|{path}|{roi}\n");
                }
            }
            var digest=System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(transcript.ToString()));
            Check(Convert.ToHexStringLower(digest)==expected,"template selection changed");
        }
        finally { dir.Delete(true); }
    }

    static void Main(string[] args)
    {
        CheckTemplateMap();
        Check(Selectors(new Arr(A,B),"Official").SequenceEqual([A,B]),"official");
        Check(Selectors(new Arr("ab****01@gmail.com","ab****02@gmail.com"),"txwy").SequenceEqual(["01@gmail.com","02@gmail.com"]),"mail");
        Reject(()=>Selectors(new Arr(A,A),"Official"));
        Reject(()=>Selectors(new Arr("12345678901"),"Official"));
        Reject(()=>Selectors(new Arr("玩家","玩家甲"),"Bilibili"));
        Reject(()=>Selectors(new Arr("删除账号"),"Bilibili"));
        Reject(()=>Accounts(new Obj{["names"]=new Arr(A)}));
        var req=new Obj { ["sync"]=true, ["names"]=new Arr(A,B) };
        Check(Int(Accounts(req),"synced")==2 && Int(Accounts(req),"synced")==2 && Calls.SequenceEqual(["status","sync"]),"profile readback");

        var roster=Visual(Dialog());
        var collapsed=Visual(new Obj { ["hits"]=new Obj{ ["AccountManagerOfficial"]=new Arr(640,203), ["AccountManagerListAccount"]=new Arr(812,346) } });
        var actions=new List<string>();
        int reads=0;
        var list=AccountReader.ScanList("Official",()=>++reads==7?collapsed:roster,(s,_)=>actions.Add(s),true,_=>{},2);
        Check(JsonNode.DeepEquals(list["accounts"],new Arr(A,B)) && actions.SequenceEqual(["up","up","down","down","tap"]),"header and verified collapse");
        Check(!list.ContainsKey("current_index"),"regular scans should not expose setup details");
        int SetupIndex(AccountReader.Observation page) => Int(AccountReader.ScanList("Official",
            ()=>page with { Scroll=false },(_,_)=>throw new Exception("unexpected action"),false,_=>{},setupOnly:true),"current_index",-2);
        Check(SetupIndex(roster)==0 && SetupIndex(roster with { Current=[B] })==1,"prefer verified current over first history row");
        Check(SetupIndex(Native(A,B))==-1 && SetupIndex(Native(A))==0,"require selection for ambiguous history");
        Reject(()=>AccountReader.ScanList("Official",()=>Visual(Dialog(A)),(_,_)=>{},false,_=>{}));
        var damaged=Dialog();
        damaged["lines"]![1]=Line("123““1001",550,411);
        Check(Visual(damaged).Rows.SequenceEqual([A,B]),"independent crop");
        damaged["row_phones"]![0]!["text"]=B;
        Check(Visual(damaged).Blocked!="","crop mismatch");
        TestMergedRecentBadge();
        var login=Dialog();
        login["lines"]!.AsArray().Add(Line("请输入密码",534,90));
        Check(Visual(login).Sensitive,"sensitive screen");
        var menu=Visual(new Obj{ ["hits"]=new Obj{ ["StageHome"]=new Arr(93,277) } });
        Reject(()=>AccountReader.ScanList("Official",()=>menu,(_,_)=>throw new Exception("unsafe standalone menu tap"),false,_=>{}));

        var first=Native(A,B);
        var last=Native(B,C);
        var queue=new Queue<AccountReader.Observation>([last,first,first,first,last,last,last,last]);
        var all=AccountReader.ScanList("Official",queue.Dequeue,(_,_)=>{},false,_=>{});
        Check(JsonNode.DeepEquals(all["accounts"],new Arr(A,B,C)), "overlapping pages");
        Check(Native(A,"123****…").Blocked!="","truncated list");
        DisplayDump="Display: mDisplayId=0\n mCurrentFocus=com.example.launcher/.Home\n cur=1920x1080\n"+
            "Display: mDisplayId=9\n mCurrentFocus=com.hypergryph.arknights/.Main\n cur=1920x1080";
        var dev=new AccountReader.Device("fake","fixture","Official","",()=>{},()=>throw new Exception());
        Check(dev.Foreground()==new AccountReader.Display(9,1920,1080),"display");
        var tap=AccountReader.InputArgs("tap",new(638,358,642,362),new(9,1920,1080),(1280,720));
        Check(tap.SequenceEqual(["shell","input","-d","9","tap","960","540"]),"logical touch");
        Reject(()=>AccountReader.InputArgs("tap",new(638,358,642,362),new(9,1920,1024),(1280,720)));
        DisplayDump=DisplayDump.Replace("com.example.launcher","com.hypergryph.arknights");
        Reject(()=>dev.Foreground());
        TestDeviceGuards();
        if (args.Contains("--ocr")) TestOcr();
        Console.WriteLine("Native account tests passed" + (args.Contains("--ocr")?" with Windows OCR":""));
    }
}
