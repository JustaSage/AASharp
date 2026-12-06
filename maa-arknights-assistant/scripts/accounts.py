"""Discover saved mobile logins on one explicitly selected MAA emulator.

Never selects an account or reads auth files.  Only MAA's own StartUp switches
accounts. Geometry follows v6.23.3 resource/tasks/tasks.json and regional diffs.
"""
import base64
import json
import os
import platform
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
import time
import unicodedata
import xml.etree.ElementTree as ET

PACKAGES = {"Official": "com.hypergryph.arknights", "Bilibili": "com.hypergryph.arknights.bilibili",
            "txwy": "tw.txwy.and.arknights", "YoStarKR": "com.YoStarKR.Arknights"}
PHONE = re.compile(r"[0-9]{3}\*{4}[0-9]{4}")
EMAIL = re.compile(r"[a-zA-Z0-9._+*-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}")
ACCOUNT = re.compile(r"(?:account|login|user|history)[_-]?(?:name|phone|email|nick(?:name)?|id|label|text)$", re.I)
LIST = re.compile(r"(?:account|login|user|history)[_-]?(?:list|recycler|records|history)|listview|recyclerview", re.I)
HEADINGS = {"登录记录", "历史账号", "切换账号", "账号列表", "历史登录账号", "帳號列表", "登入記錄", "계정 목록"}
MANAGE = {"账号管理", "帳號管理"}
EXPAND = {"展开账号列表", "历史账号列表", "显示历史账号", "展开登录记录", "展開帳號列表", "계정 목록 펼치기"}
BLOCK = re.compile(r"删除账号|移除账号|注销账号|验证码登录|输入验证码|确认退出|是否退出|清除登录|重新验证|密码登录|实名认证|请输入密码|帐号注销")
SENSITIVE = re.compile(r"验证码|密码|二次验证|安全验证|实名认证|인증번호|비밀번호|password|passcode", re.I)


def _normalize(name):
    return unicodedata.normalize("NFKC", name).strip()


def validate_accounts(accounts, client):
    if client not in PACKAGES:
        raise ValueError("当前移动客户端不支持 MAA 已登录账号切换")
    if not isinstance(accounts, list) or not accounts or len(accounts) > 100:
        raise ValueError("请提供已完整核对的历史登录名列表")
    result = []
    for item in accounts:
        if not isinstance(item, str):
            raise ValueError("账号登录名必须为字符串")
        name = _normalize(item)
        if not name or len(name) > 128 or not name.isprintable() or "…" in name or "..." in name:
            raise ValueError("登录名为空、截断或含有不可见字符")
        if client == "Official" and not PHONE.fullmatch(name):
            raise ValueError("请使用界面显示的完整脱敏手机号，例如 123****8901")
        if client in ("txwy", "YoStarKR") and not EMAIL.fullmatch(name):
            raise ValueError("需要完整可辨认的邮箱显示名，不能用昵称代替")
        if client == "Bilibili" and (name in HEADINGS | MANAGE | EXPAND or
                                     re.search(r"登录|登出|删除|上次|密码|注册|验证码|注销|切换账号", name)):
            raise ValueError("B 服登录名与界面按钮混淆，需要核对")
        result.append(name)
    keys = [x.casefold() for x in result]
    if any(i != j and a in b for i, a in enumerate(keys) for j, b in enumerate(keys)):
        raise ValueError("登录名重复或互相包含，MAA 模糊匹配不能唯一定位")
    return result


def selectors(accounts, client):
    names = validate_accounts(accounts, client)
    if client not in ("txwy", "YoStarKR"):
        return names
    result = []
    for name in names:
        fragments = sorted(name.split("*"), key=len, reverse=True)
        unique = next((part for part in fragments if len(part) >= 2 and
                       sum(part.casefold() in other.casefold() for other in names) == 1), None)
        if not unique:
            raise ValueError("没有可唯一匹配的明文邮箱片段")
        result.append(unique)
    return result


def _box(node):
    values = tuple(map(int, re.findall(r"-?\d+", node.get("bounds", ""))))
    if len(values) != 4 or values[0] < 0 or values[1] < 0 or values[2] <= values[0] or values[3] <= values[1]:
        return None
    return values


def _row(text, client, explicit=False):
    name = _normalize(text)
    if client == "Bilibili":
        return name if explicit and name else None
    name = re.sub(r"\s+", "", name).replace("✱", "*").replace("＊", "*")
    return name if (PHONE if client == "Official" else EMAIL).fullmatch(name) else None


def _xml_page(raw, client):
    start = raw.find("<hierarchy")
    end = raw.find("</hierarchy>")
    if start < 0 or end < start or len(raw) > 4_000_000 or "<!DOCTYPE" in raw:
        return {}
    root = ET.fromstring(raw[start:end + 12])
    package = PACKAGES[client]
    labels, containers, nodes = [], [], []
    for n in root.iter("node"):
        if n.get("package") != package or n.get("visible-to-user") == "false":
            continue
        if n.get("password") == "true":
            return {"blocked": "登录验证页", "sensitive": True}
        if "EditText" in n.get("class", ""):
            continue
        box = _box(n)
        if not box:
            continue
        key = n.get("resource-id", "").split("/")[-1]
        typ = n.get("class", "")
        text = (n.get("text") or n.get("content-desc") or "").strip()
        if text:
            if BLOCK.search(text) or SENSITIVE.search(text):
                return {"blocked": "出现验证或账号操作提示", "sensitive": True}
            labels.append(text)
            nodes.append((n, key, text, box))
        if LIST.search(key) or LIST.search(typ) or n.get("scrollable") == "true":
            containers.append((n, key, box))
    for container, key, box in containers:
        if not LIST.search(key) and not set(labels).intersection(HEADINGS | MANAGE):
            continue
        children = set(container.iter("node"))
        names = []
        for n, name_id, text, bounds in nodes:
            if n not in children:
                continue
            explicit = ACCOUNT.search(name_id) is not None
            name = _row(text, client, explicit)
            if name:
                names.append((bounds[1], name))
            elif explicit or (client != "Bilibili" and re.search(r"\*{2,}|@|…|\.\.\.", text)):
                return {"blocked": "有账号行被截断或无法识别"}
        if not names:
            continue
        rows = [s for _, s in sorted(names)]
        if client == "Bilibili" and any(not any(n in sub.iter("node") and ACCOUNT.search(k)
                                                    for n, k, _, _ in nodes)
                                        for sub in container if sub.get("class", "").endswith("Layout")):
            return {"blocked": "B 服部分列表项没有可验证的登录名"}
        current = [_row(text, client, bool(ACCOUNT.search(key))) for n, key, text, bounds in nodes
                   if n not in children and bounds[3] <= box[1] and (client != "Bilibili" or ACCOUNT.search(key))]
        current = list(dict.fromkeys(v for v in current if v))
        if len(current) > 1:
            return {"blocked": "账号列表之外有多个登录名，无法核对当前账号"}
        return {"rows": rows, "current": current, "box": box, "scroll": container.get("scrollable") != "false",
                "source": "uiautomator", "signature": sorted(names)}
    # Click only an exact, unambiguous account navigation label, never a row or a generic OK button.
    allowed = MANAGE | EXPAND
    options = [(text, bounds) for n, _, text, bounds in nodes if text in allowed
               and n.get("enabled") != "false" and n.get("clickable") == "true"]
    if len(options) == 1:
        return {"action": options[0][0], "tap": options[0][1], "source": "uiautomator"}
    return {}


# Windows PowerShell 5.1 and Windows' built-in OCR. Local paths and screenshots
# are passed as data, never interpolated into executable PowerShell text.
_WINDOWS_VISION = r"""
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.Runtime.WindowsRuntime
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public static class MAAImage {
    static byte[] Gray(Bitmap src,int w,int h) {
        using(Bitmap b=new Bitmap(w,h,PixelFormat.Format24bppRgb)) {
            using(Graphics g=Graphics.FromImage(b)) {g.DrawImage(src,0,0,w,h);}
            var data=b.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            var raw=new byte[data.Stride*h]; Marshal.Copy(data.Scan0,raw,0,raw.Length);
            int stride=data.Stride; b.UnlockBits(data);
            byte[] result=new byte[w*h];
            for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
                int j=y*stride+3*x;
                result[y*w+x]=(byte)((raw[j]*29+raw[j+1]*150+raw[j+2]*77)>>8);
            }
            return result;
        }
    }
    static byte[] screen;
    public static void Init(string file) {
        using(var b=new Bitmap(file)) {screen=Gray(b,1280,720);}
    }
    public static int[] Find(string path,int left,int top,int width,int height,double threshold,bool flip) {
        using(var b=new Bitmap(path)) {
            if(flip)b.RotateFlip(RotateFlipType.RotateNoneFlipY);
            int w=b.Width,h=b.Height,n=w*h;
            if(w>width || h>height || w<6 || h<6) return new int[0];
            byte[] tpl=Gray(b,w,h);
            double sm=0,s2=0;
            foreach(byte t in tpl){sm+=t;s2+=t*t;}
            double vt=s2-sm*sm/n;
            if(vt<16*n) return new int[0];
            var found=new List<int>();
            for(int y=top;y<=top+height-h;y++) for(int x=left;x<=left+width-w;x++) {
                double sum=0,sq=0,prod=0;
                for(int i=0;i<h;i++) for(int j=0;j<w;j++) {
                    int v=screen[(y+i)*1280+x+j];
                    sum+=v; sq+=v*v; prod+=tpl[i*w+j]*v;
                }
                double var=sq-sum*sum/n;
                if(var<16*n)continue;
                double score=(prod-sum*sm/n)/Math.Sqrt(var*vt);
                if(score<threshold)continue;
                int cy=y+h/2;
                bool duplicate=false;
                for(int k=1;k<found.Count;k+=2)if(Math.Abs(cy-found[k])<h/2)duplicate=true;
                if(!duplicate){found.Add(x+w/2);found.Add(cy);}
            }
            return found.ToArray();
        }
    }
    // Isolate a masked login from the SDK badge and small timestamp.
    public static System.IO.MemoryStream LoginPatch(int left,int top,int w,int h) {
        var ms=new System.IO.MemoryStream();
        using(var b=new Bitmap(w+80,h+40)) {
            using(var g=Graphics.FromImage(b))g.Clear(Color.White);
            int lo=255,hi=0;
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                int v=screen[(top+y)*1280+left+x];lo=Math.Min(lo,v);hi=Math.Max(hi,v);
            }
            for(int y=0;y<h;y++)for(int x=0;x<w;x++) {
                int v=(screen[(top+y)*1280+left+x]-lo)*255/Math.Max(1,hi-lo);
                b.SetPixel(x+40,y+20,Color.FromArgb(v,v,v));
            }
            b.Save(ms,ImageFormat.Png);
        }
        ms.Position=0;return ms;
    }
}
'@
$resp=@{hits=@{};lines=@();header_phones=@();row_phones=@()}
[MAAImage]::Init($env:MAA_VIEW)
foreach($t in (ConvertFrom-Json $env:MAA_TEMPLATES)){
  $r=$t.roi
  $threshold=if ($t.name -eq 'OfficialTrashCandidate') {0.50} else {0.90}
  $resp.hits[$t.name]=@([MAAImage]::Find($t.file,$r[0],$r[1],$r[2],$r[3],$threshold,($t.name -eq 'OfficialCollapse')))
}
try {
  $null=[Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
  $null=[Windows.Storage.FileAccessMode,Windows.Storage,ContentType=WindowsRuntime]
  $null=[Windows.Storage.Streams.IRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime]
  $null=[Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
  $null=[Windows.Graphics.Imaging.SoftwareBitmap,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
  $null=[Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
  $null=[Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime]
  $asTask=[System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
  } | Select-Object -First 1
  function Wait-Result($op,[Type]$type){
    $task=$asTask.MakeGenericMethod($type).Invoke($null,@($op))
    $task.GetAwaiter().GetResult()
  }
  $file=Wait-Result ([Windows.Storage.StorageFile]::GetFileFromPathAsync($env:MAA_VIEW)) ([Windows.Storage.StorageFile])
  $stream=Wait-Result ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
  $dec=Wait-Result ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
  $bmp=Wait-Result ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
  $engine=[Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
  $res=Wait-Result ($engine.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
  $prefixes=@()
  foreach($line in $res.Lines){
    $words=@()
    foreach($word in $line.Words){
      $r=$word.BoundingRect
      $words+=@(@{text=$word.Text;x=[int]($r.X+$r.Width/2);y=[int]($r.Y+$r.Height/2)})
      if($env:MAA_VISION_CLIENT -eq 'Official' -and $resp.hits.AccountManagerOfficial.Count -eq 2 -and
         $word.Text -cmatch '^[0-9]{3}$'){
        $sx=1280.0/$bmp.PixelWidth;$sy=720.0/$bmp.PixelHeight
        $x=[int]($r.X*$sx);$y=[int]($r.Y*$sy);$w=[int]($r.Width*$sx);$h=[int]($r.Height*$sy)
        if ($x -gt 360 -and $x -lt 790 -and $y -gt 240 -and $y+$h -lt 375 -and
            $w -ge 15 -and $w -le 70 -and $h -ge 8 -and $h -le 38) {
          $prefixes+=@(@{x=$x;y=$y;w=$w;h=$h})
        }
      }
    }
    $resp.lines+=@(@{words=$words})
  }
  function Read-Login($left,$top,$width,$height) {
      $ms=[MAAImage]::LoginPatch($left,$top,$width,$height)
      $rs=[System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($ms)
      try {
        $dc=Wait-Result ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($rs)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $crop=Wait-Result ($dc.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        try {
          $cr=Wait-Result ($engine.RecognizeAsync($crop)) ([Windows.Media.Ocr.OcrResult])
          $name=($cr.Text.Normalize([Text.NormalizationForm]::FormKC) -replace '\s','')
          if($name -cmatch '^[0-9]{3}\*{4}[0-9]{4}$') { return $name }
        } finally { $crop.Dispose() }
      } finally { $rs.Dispose();$ms.Dispose() }
  }
  if($prefixes.Count -eq 1) {
    $p=$prefixes[0]
    foreach($span in @(3.5,3.75,4.0)) {
      $name=Read-Login ($p.x-6) ($p.y-8) ([int](6+$p.w*$span)) ($p.h+14)
      if($name) { $resp.header_phones+=@($name) }
    }
  }
  if($env:MAA_VISION_CLIENT -eq 'Official' -and $resp.hits.AccountManagerOfficial.Count -eq 2) {
    # The width of a three-digit prefix depends on its glyphs. In particular
    # a narrow prefix can truncate the final digit in every proportional crop.
    # Read the expanded header at the caret's height, aligned with the history
    # text below. Only exact masks are retained, never a guessed suffix.
    $caret=$resp.hits.OfficialCollapse
    if ($caret.Count -eq 2) {
      foreach($width in @(120,122,132,136)) {
        $name=Read-Login 494 ($caret[1]-17) $width 35
        if ($name) { $resp.header_phones+=@($name) }
      }
    }
    # Each crop follows the row's icon as the list scrolls. Vary only the
    # right edge to avoid grouping badge text with the final digits.
    $icons=$resp.hits.OfficialTrashCandidate
    for ($i=1;$i -lt $icons.Count;$i+=2) {
      $cy=$icons[$i]
      foreach($width in @(122,124,132)) {
        $name=Read-Login 494 ($cy-30) $width 35
        if ($name) { $resp.row_phones+=@(@{y=$cy;text=$name}) }
      }
    }
  }
  $bmp.Dispose();$stream.Dispose()
} catch { $resp.ocr_error=$true }
ConvertTo-Json -InputObject $resp -Depth 8 -Compress
"""


# macOS Vision works offline. The same MAA template names and ROIs are used
# on both hosts. No screenshots or OCR text are sent to an external service.
_MAC_VISION = r"""
import Foundation
import Vision
import ImageIO
import CoreGraphics
struct Finder: Decodable { let file:String; let name:String; let roi:[Int] }
func readImage(_ path:String) -> CGImage? {
    guard let src = CGImageSourceCreateWithURL(URL(fileURLWithPath:path) as CFURL,nil) else { return nil }
    return CGImageSourceCreateImageAtIndex(src,0,nil)
}
func gray(_ img:CGImage,_ w:Int,_ h:Int) -> [UInt8] {
    var bytes = [UInt8](repeating:0,count:w*h)
    bytes.withUnsafeMutableBytes { buf in
        guard let g = CGContext(data:buf.baseAddress,width:w,height:h,bitsPerComponent:8,bytesPerRow:w,
                                space:CGColorSpaceCreateDeviceGray(),bitmapInfo:CGImageAlphaInfo.none.rawValue)
            else { return }
        g.interpolationQuality = .medium
        g.draw(img,in:CGRect(x:0,y:0,width:w,height:h))
    }
    return bytes
}
func find(_ screen:[UInt8], _ f:Finder) -> [Int] {
    guard let img=readImage(f.file) else { return [] }
    let w=img.width, h=img.height, roi=f.roi
    guard w>=6 && h>=6 && w<=roi[2] && h<=roi[3] else { return [] }
    let tpl=gray(img,w,h), n=Double(w*h)
    var sm=0.0,s2=0.0
    for t in tpl { sm+=Double(t); s2+=Double(t)*Double(t) }
    let vt=s2-sm*sm/n
    guard vt>=16*n else { return [] }
    var found=[Int]()
    for y in roi[1]...(roi[1]+roi[3]-h) {
        for x in roi[0]...(roi[0]+roi[2]-w) {
            var sum=0.0,sq=0.0,prod=0.0
            for i in 0..<h {
                for j in 0..<w {
                    let v=Double(screen[(y+i)*1280+x+j])
                    sum+=v; sq+=v*v; prod+=Double(tpl[i*w+j])*v
                }
            }
            let variance=sq-sum*sum/n
            if variance<16*n || (prod-sum*sm/n)/sqrt(variance*vt)<0.90 { continue }
            let cy=y+h/2
            if !stride(from:1,to:found.count,by:2).contains(where:{abs(cy-found[$0])<h/2}) {
                found += [x+w/2,cy]
            }
        }
    }
    return found
}
let env=ProcessInfo.processInfo.environment
guard let image=readImage(env["MAA_VIEW"] ?? "") else { exit(1) }
let files=try JSONDecoder().decode([Finder].self,from:Data((env["MAA_TEMPLATES"] ?? "[]").utf8))
let screen=gray(image,1280,720)
var hits=[String:[Int]]()
for f in files { hits[f.name]=find(screen,f) }
let req=VNRecognizeTextRequest()
req.recognitionLevel = .accurate
req.usesLanguageCorrection = false
req.recognitionLanguages = [env["MAA_LANG"] ?? "zh-Hans","en-US"]
var lines=[[String:Any]](),failed=false
do {
    try VNImageRequestHandler(cgImage:image,options:[:]).perform([req])
    for obs in req.results ?? [] {
        guard let t=obs.topCandidates(1).first, t.confidence>=0.5 else { continue }
        let box=obs.boundingBox
        let x=Int(box.midX*Double(image.width)),y=Int((1.0-box.midY)*Double(image.height))
        let word:[String:Any]=["x":x,"y":y,"text":t.string]
        lines.append(["words":[word]])
    }
} catch { failed=true }
// On a small SDK panel the detector may combine or omit adjacent rows.
// Re-read each row separately at double scale, excluding the action icons.
let marks=hits["AccountManagerTrashButton"] ?? hits["AccountManagerTrashButtonBili"] ?? []
let isBili=hits["AccountManagerTrashButtonBili"] != nil
for i in stride(from:0,to:marks.count,by:2) {
    let cx=marks[i], cy=marks[i+1]
    let left=isBili ? 375 : 392
    let sx=Double(image.width)/1280, sy=Double(image.height)/720
    let clip=CGRect(x:Double(left)*sx,y:Double(cy-21)*sy,width:Double(cx-left-18)*sx,height:42*sy)
    guard let crop=image.cropping(to:clip) else { continue }
    let w=crop.width*2,h=crop.height*2
    guard let ctx=CGContext(data:nil,width:w,height:h,bitsPerComponent:8,bytesPerRow:0,
                   space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue)
        else { continue }
    ctx.interpolationQuality = .high
    ctx.draw(crop,in:CGRect(x:0,y:0,width:w,height:h))
    guard let expanded=ctx.makeImage() else {continue}
    let row=VNRecognizeTextRequest()
    row.recognitionLevel = .accurate
    row.usesLanguageCorrection = false
    row.recognitionLanguages = isBili ? req.recognitionLanguages : ["en-US"]
    do {
        try VNImageRequestHandler(cgImage:expanded,options:[:]).perform([row])
        for obs in row.results ?? [] {
            guard let value=obs.topCandidates(1).first, value.confidence>=0.5 else {continue}
            let x=Int(clip.minX+obs.boundingBox.midX*clip.width)
            let y=Int(clip.minY+(1-obs.boundingBox.midY)*clip.height)
            let word:[String:Any]=["x":x,"y":y,"text":value.string]
            lines.append(["words":[word]])
        }
    } catch {continue}
}
let out:[String:Any]=["hits":hits,"lines":lines,"ocr_error":failed]
FileHandle.standardOutput.write(try JSONSerialization.data(withJSONObject:out))
"""


def _templates(maa_dir, client):
    if not maa_dir:
        return []
    directory = Path(maa_dir)
    choices = [directory / "resource", directory / "Contents/Resources/resource",
               directory / "Contents/Resources/maa/resource", directory / "Contents/MacOS/resource", directory]
    root = next((d for d in choices if (d / "template").is_dir()), choices[0])
    base = root / "template/WakeUp/AccountManager"
    regional = root / "global" / client / "resource/template/WakeUp/AccountManager"
    result = []
    specs = [("AccountManager", [693, 655, 310, 54]), ("AccountManagerOfficial", [570, 165, 140, 80]),
             ("AccountManagerListAccount", {"txwy": [860, 240, 90, 90], "YoStarKR": [830, 280, 85, 65]}
              .get(client, [770, 315, 85, 65])),
             ("AccountManagerTrashButtonBili" if client == "Bilibili" else "AccountManagerTrashButton",
              {"Bilibili": [770, 270, 50, 280], "txwy": [790, 370, 35, 150],
               "YoStarKR": [810, 320, 105, 235]}.get(client, [790, 375, 50, 175]))]
    for name, roi in specs:
        for directory in (regional, base):
            path = directory / (name + ".png")
            if path.is_file():
                result.append({"name": name, "file": str(path.resolve()), "roi": roi})
                if os.name=="nt" and client=="Official" and name=="AccountManagerTrashButton":
                    result.append({"name":"OfficialTrashCandidate","file":str(path.resolve()),"roi":roi})
                if os.name=="nt" and client=="Official" and name=="AccountManagerListAccount":
                    result.append({"name":"OfficialCollapse","file":str(path.resolve()),"roi":roi})
                break
    for wake in (regional.parent, base.parent):
        start = wake / "GameStart.png"
        if start.is_file():
            result.append({"name": "GameStart", "file": str(start.resolve()), "roi": [550, 600, 200, 120]})
            break
    if client in ("Official", "Bilibili"):
        for name, relative, roi in (
            ("Settings", "WakeUp/AccountManager/Settings.png", [20, 15, 55, 50]),
            ("MainUI", "UiTheme/SwitchTheme/SwitchTheme@ToggleSettingsMenu.png", [227, 327, 159, 152]),
            ("MainUI2", "UiTheme/SwitchTheme/SwitchTheme@ToggleSettingsMenu-v2.png", [227, 327, 159, 152]),
            ("BackToTitle", "WakeUp/AccountManager/AccountLogout.png", [40, 610, 66, 75]),
            ("ReturnConfirm", "PopupConfirm.png", [630, 445, 650, 95])):
            file = root / "template" / relative
            if file.is_file():
                result.append({"name": name, "file": str(file.resolve()), "roi": roi})
    if os.name == "nt" and client == "Official":
        # v6.23.3 UiTheme/QuickSwitch.json. Return is a landmark, never a tap.
        for name, relative, roi in (
            ("StageReturn", "ReturnButton/Return.png", [0, 0, 180, 80]),
            ("StageMenu", "QuickSwitch/Menu.png", [197, 0, 144, 134]),
            ("StageHome", "QuickSwitch/Home.png", [11, 206, 164, 149])):
            file = root / "template" / relative
            if file.is_file():
                result.append({"name": name, "file": str(file.resolve()), "roi": roi})
    return result


def _vision(png, maa_dir, client):
    if os.name != "nt" and sys.platform != "darwin":
        return {}
    width, height = struct.unpack(">II", png[16:24])
    if not height or abs(width / height - 16 / 9) > .04:
        return {"blocked": "当前画面非 16:9，官方模板坐标不适用"}
    with tempfile.TemporaryDirectory(prefix="maa-account-") as folder:
        path = Path(folder) / "frame.png"
        path.write_bytes(png)
        env = dict(os.environ, MAA_VIEW=str(path), MAA_VISION_CLIENT=client,
                   MAA_TEMPLATES=json.dumps(_templates(maa_dir, client)))
        if sys.platform == "darwin":
            env["MAA_LANG"] = {"txwy": "zh-Hant", "YoStarKR": "ko-KR"}.get(client, "zh-Hans")
            helper = Path(__file__).resolve().parents[1] / "bridge/macos/MAAVision"
            if platform.machine() == "arm64" and helper.is_file() and os.access(helper, os.X_OK):
                res = subprocess.run([str(helper)], stdin=subprocess.DEVNULL, env=env, capture_output=True, timeout=35)
            else:
                res = subprocess.run(["/usr/bin/xcrun", "swift", "-O", "-"],
                                     input=_MAC_VISION.encode("utf-8"), env=env, capture_output=True, timeout=45)
            if res.returncode:
                return {"blocked": "无法启动 macOS Vision，请核对 MAAVision 或本机 Swift 工具链"}
            data = json.loads(res.stdout.decode("utf-8"))
            data["platform"] = "macOS"
            return _visual_page(data, client, width, height)
        command = base64.b64encode(_WINDOWS_VISION.encode("utf-16le")).decode("ascii")
        exe = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        res = subprocess.run([str(exe), "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", command],
                             env=env, capture_output=True, timeout=28, stdin=subprocess.DEVNULL)
        if res.returncode:
            return {"blocked": "Windows 模板识别未能运行，请检查 Windows PowerShell 与本机 OCR 语言包"}
        return _visual_page(json.loads(res.stdout.decode("utf-8-sig")), client, width, height)


def _official_list(labels, hits, header_reads, row_reads):
    """Parse the expanded official SDK dialog in normalized 1280 x 720 coordinates."""
    def phone(label):
        # Windows can join the green badge and the phone into a single OCR line.
        return _row(label.removesuffix("最近"), "Official")

    def centers(key):
        values = hits.get(key, [])
        return list(zip(values[::2], values[1::2]))

    icons = centers("AccountManagerTrashButton")
    for x, y in centers("OfficialTrashCandidate"):
        # Match both versions of the delete icon. A strong and a weaker
        # template hit at the same position refer to a single physical row.
        if not any(abs(x - cx) <= 10 and abs(y - cy) <= 10 for cx, cy in icons):
            icons.append((x, y))

    history = [(t, y) for t, x, y in labels if 480 < x < 775 and 375 <= y <= 550]
    mismatch = {"blocked": "历史账号行和删除图标未能逐行对应，无法确认完整列表"}
    phones = []
    for t, y in history:
        value = phone(t)
        # Full-frame OCR can merge adjacent stars into a quotation mark.
        # Never infer the mask. Require an exact independent crop and
        # agreement on every visible digit before accepting that row.
        damaged = re.fullmatch(r"""([0-9]{3})[*✱“”‘’"'\x60.·]{1,5}([0-9]{4})""",
                               _normalize(t).removesuffix("最近"))
        if not value and not damaged:
            if re.search(r"[*＊✱]{2,}|…|\.{3}", t):
                return mismatch
            continue
        reads = {v for r in row_reads if abs(r["y"]-y) <= 18 and (v := _row(r["text"], "Official"))}
        if value:
            if reads - {value}:
                return mismatch
        else:
            if len(reads) != 1:
                return mismatch
            value = reads.pop()
            if not value.startswith(damaged[1]) or not value.endswith(damaged[2]):
                return mismatch
        phones.append((value, y))
    notes = [y for t, y in history if t.startswith("上次") or re.search(r"(?:分钟|小时|天)前$", t)]
    if not (icons or phones or notes):
        return None  # The SDK dialog can also be shown with its list collapsed.

    if len(icons) != len(phones):
        return mismatch
    rows = []
    used = set()
    for _, cy in sorted(icons, key=lambda p: p[1]):
        matches = [i for i, (_, y) in enumerate(phones) if abs(cy-y) <= 18]
        if len(matches) != 1 or matches[0] in used:
            return mismatch
        used.add(matches[0])
        rows.append((cy, phones[matches[0]][0]))
    # OCR frequently omits the small timestamp altogether. It is optional,
    # but a timestamp with no preceding account can expose an unread row.
    if any(not any(0 < ny-y < 48 for _, y in phones) for ny in notes):
        return mismatch

    header = [t for t, x, y in labels if 365 < x < 930 and 240 < y < 375]
    direct = [v for t in header if (v := phone(t))]
    reads = [v for t in header_reads if (v := _row(t, "Official"))]
    current = list(dict.fromkeys(direct + reads))
    if len(current) != 1:
        return {"blocked": "列表上方的当前账号未能唯一辨认"}
    # A merged badge can add one spurious digit to the suffix. Do not
    # reconstruct the mask from it, but reject a conflicting exact crop.
    for t in header:
        damaged = re.fullmatch(r"""([0-9]{3})[*✱“”‘’"'\x60.·]{1,5}([0-9]{4,5})""",
                               _normalize(t).removesuffix("最近"))
        if damaged and (current[0][:3] != damaged[1] or current[0][-4:] not in damaged[2]):
            return {"blocked": "当前栏的可见数字与局部识别结果不一致"}
    # Different crops of one header are not independent evidence. Its entry
    # may only become visible after scrolling, so verify after merging pages.
    return {"rows": [s for _, s in rows], "current": current, "signature": rows,
            "verify_current_in_history": not direct}


def _visual_page(data, client, width, height):
    hits, labels = data.get("hits", {}), []
    platform = data.get("platform", "Windows")
    source = platform.lower() + "-ocr+maa"
    for line in data.get("lines", []):
        words = line.get("words", [])
        if words:
            text = "".join(w["text"] for w in words)
            x = round(sum(w["x"] for w in words) / len(words) * 1280 / width)
            y = round(sum(w["y"] for w in words) / len(words) * 720 / height)
            labels.append((text, x, y))
    if any(BLOCK.search(text) or SENSITIVE.search(text) for text, _, _ in labels):
        return {"blocked": "登录或验证提示，已停止", "sensitive": True}

    def scale(x, y):
        return round(x * width / 1280), round(y * height / 720)

    def action(name, x, y):
        px, py = scale(x, y)
        return {"action": name, "tap": (px-2, py-2, px+2, py+2), "source": source}

    trash = hits.get("AccountManagerTrashButtonBili" if client == "Bilibili" else "AccountManagerTrashButton", [])
    if platform == "Windows" and client == "Official" and len(hits.get("AccountManagerOfficial", [])) == 2:
        official = _official_list(labels, hits, data.get("header_phones", []), data.get("row_phones", []))
        if official is not None:
            if "rows" in official:
                official.update(box=(*scale(480, 375), *scale(775, 550)), source=source, scroll=True)
                up = hits.get("OfficialCollapse", [])
                official["fold_before_switch"] = action("收起账号列表", *up)["tap"] if len(up) == 2 else None
            return official
    if trash:
        rows = []
        for cx, cy in sorted(zip(trash[::2], trash[1::2]), key=lambda pair: pair[1]):
            candidates = [_row(t, client, True) for t, x, y in labels if 320 < x < cx-10 and abs(y-cy) <= 18]
            names = list(dict.fromkeys(s for s in candidates if s))
            if len(names) != 1:
                return {"blocked": "历史列表有账号行无法唯一辨认，需查看本地截图"}
            rows.append((cy, names[0]))
        boxes = {"Bilibili": (420, 270, 760, 550), "txwy": (420, 370, 775, 520),
                 "YoStarKR": (465, 320, 795, 555)}
        l, t, r, b = boxes.get(client, (480, 375, 775, 550))
        current = []
        if client != "Bilibili":
            current = list(dict.fromkeys(v for v in (_row(txt, client) for txt, x, y in labels
                                if 365 < x < 930 and 240 < y < min(t, 375)) if v))
            if len(current) > 1:
                return {"blocked": "列表之外有多个可能的当前登录名"}
        return {"rows": [s for _, s in rows], "current": current, "signature": rows, "box": (*scale(l, t), *scale(r, b)),
                "source": source, "scroll": True}
    caret = hits.get("AccountManagerListAccount", [])
    account_readable = any(_row(t, client) and 340 < x < 930 and 240 < y < 370 for t, x, y in labels)
    if client != "Bilibili" and len(caret) == 2 and (hits.get("AccountManagerOfficial") or account_readable):
        return action("展开账号列表", *caret)
    if client in ("Official", "Bilibili") and len(hits.get("AccountManager", [])) == 2:
        return action("账号管理", *hits["AccountManager"])
    for text, x, y in labels:
        if text in MANAGE and 690 < x < 1010 and 650 < y < 714:
            return action(text, x, y)
        if client == "Bilibili" and text == "上次登录" and 311 < x < 973 and 167 < y < 433 and any(
                t == "登录记录" for t, _, _ in labels):
            return action("展开登录记录", x, y)
    # The yellow resource-loading START diamond is distinct from StartToWakeUp
    # and all SDK login buttons. The latter are intentionally never tapped here.
    if len(hits.get("GameStart", [])) == 2:
        return action("进入标题页", *hits["GameStart"])
    if client in ("Official", "Bilibili"):
        if len(hits.get("Settings", [])) == 2 and (hits.get("MainUI") or hits.get("MainUI2")):
            return action("主界面设置", *hits["Settings"])
        lines = [(re.sub(r"[，。,.？！?!\s]", "", t), y) for t, x, y in labels
                 if 180 < x < 1100 and 190 < y < 460]
        full = ("即将返回登录界面是否继续", "该账号将保留在登录列表中便于下次快捷登录")
        if len(hits.get("ReturnConfirm", [])) == 2:
            if (len(lines) == 2 and lines[0][0] == full[0] and lines[1][0].lstrip("*＊") == full[1]
                    and 12 <= lines[1][1]-lines[0][1] <= 64):
                return {**action("确认仅返回登录界面", *hits["ReturnConfirm"]), "retains_login": True}
            if "".join(t for t, _ in lines) == full[0]:
                return action("确认仅返回登录界面", *hits["ReturnConfirm"])
        if len(hits.get("BackToTitle", [])) == 2:
            return action("返回标题入口", *hits["BackToTitle"])
    if platform == "Windows" and client == "Official" and not data.get("ocr_error") and not hits.get("ReturnConfirm"):
        if len(hits.get("StageHome", [])) == 2:
            return action("快捷菜单首页", *hits["StageHome"])
        # Require the entire ordinary-stage layout. No tap on a battle control,
        # return arrow or generic confirm, even if OCR matches one of them.
        landmarks = (("敌方情报", 965, 1095, 355, 415), ("地图", 1110, 1250, 355, 415),
                     ("代理指挥", 1040, 1250, 565, 620))
        if (len(hits.get("StageMenu", [])) == len(hits.get("StageReturn", [])) == 2
                and all(any(t == word and l < x < r and top < y < bottom for t, x, y in labels)
                        for word, l, r, top, bottom in landmarks)):
            return action("关卡快捷菜单", *hits["StageMenu"])
    return {"blocked": platform + " OCR 不可用" if data.get("ocr_error") else "无法确认账号列表入口"}


class _Device:
    def __init__(self, adb, address, client, maa_dir, cancel=None, capture=None):
        if not isinstance(adb, str) or not adb or not isinstance(address, str) or not re.fullmatch(
                r"[A-Za-z0-9][A-Za-z0-9._-]{0,252}(?::[0-9]{1,5})?", address):
            raise ValueError("需要 MAA 当前配置的 ADB 路径及明确的设备地址")
        self.guard = cancel or (lambda: None)
        self.cmd = [adb, "-s", address]
        self.client = client
        self.package = PACKAGES[client]
        self.maa_dir = maa_dir
        self.capture = capture
        self.capture_failed = False
        self.display = None
        self.page_display = None
        self.png = None

    def run(self, *args):
        p = subprocess.run(self.cmd + list(args), capture_output=True, stdin=subprocess.DEVNULL, timeout=15)
        if p.returncode:
            raise RuntimeError("目标模拟器未就绪或 ADB 操作失败")
        return p.stdout

    def foreground(self):
        if self.capture is not None:
            # Android logical display IDs used by 'input -d' are independent of
            # MuMu's renderer IDs and names. Read the focus and current logical
            # dimensions from the same Android display section.
            raw = self.run("shell", "dumpsys", "window", "displays").decode("utf-8", "replace")
            sections = re.split(r"(?m)^[ \t]*Display: mDisplayId=(\d+)\b", raw)[1:]
            if not sections:
                info = self.run("shell", "dumpsys", "display").decode("utf-8", "replace")
                if not re.search(r"(?m)^\s*Logical Displays: size=1\s+Display 0:\s*$", info):
                    raise RuntimeError("无法读取目标游戏所在的 Android 显示屏")
                sections = ["0", ""]
            targets = []
            for display_id, body in zip(sections[::2], sections[1::2]):
                focus = re.search(r"(?m)^[ \t]*mCurrentFocus\s*=(.*)$", body)
                if not focus and sections[::2] == ["0"]:
                    # Older single-display Android exposes focus only in the
                    # global window/activity dump.
                    focused = self._legacy_foreground()
                else:
                    focused = focus and re.search(r"(?<![\w.])" + re.escape(self.package) + "/", focus[1])
                if focused:
                    size = re.search(r"\bcur=(\d+)x(\d+)\b", body)
                    if not size and sections[::2] == ["0"]:
                        wm = self.run("shell", "wm", "size").decode("utf-8", "replace")
                        size = (re.search(r"(?m)^Override size: (\d+)x(\d+)\s*$", wm) or
                                re.search(r"(?m)^Physical size: (\d+)x(\d+)\s*$", wm))
                    if not size or min(int(size[1]), int(size[2])) <= 0:
                        raise RuntimeError("无法核对游戏显示屏尺寸")
                    targets.append((int(display_id), int(size[1]), int(size[2])))
            if len(targets) > 1:
                raise RuntimeError("多个显示屏同时聚焦目标游戏，无法确定输入位置")
            self.display = targets[0] if targets else None
            return self.display is not None
        return self._legacy_foreground()

    def _legacy_foreground(self):
        info = self.run("shell", "dumpsys", "window", "windows").decode("utf-8", "replace")
        lines = [s for s in info.splitlines() if re.search(r"mCurrentFocus\s*=", s)]
        if not lines:
            info = self.run("shell", "dumpsys", "activity", "activities").decode("utf-8", "replace")
            lines = [s for s in info.splitlines() if re.search(r"(?:mResumedActivity|topResumedActivity)\s*[:=]", s)]
        # Recent Android versions repeat the same activity in per-display and
        # task-level dumps. Conflicting foreground packages remain a hard stop.
        return bool(lines) and all(re.search(r"(?<![\w.])" + re.escape(self.package) + "/", line)
                                   for line in lines)

    def ensure_game(self, launch):
        self.guard()
        if not self.foreground():
            if not launch:
                raise RuntimeError("目标游戏不在前台")
            if b"package:" not in self.run("shell", "pm", "path", self.package):
                raise RuntimeError("模拟器里没有安装对应的游戏客户端")
            self.guard()
            self.run("shell", "am", "start", "-a", "android.intent.action.MAIN", "-c",
                     "android.intent.category.LAUNCHER", "-p", self.package)
            for _ in range(15):
                self.guard()
                time.sleep(1)
                if self.foreground():
                    return
            raise RuntimeError("目标游戏没有进入前台，请检查启动状态")

    def screen(self):
        self.capture_failed = True
        self.ensure_game(False)
        target = self.display
        png = self.capture() if self.capture is not None else self.run("exec-out", "screencap", "-p")
        if not png.startswith(b"\x89PNG\r\n\x1a\n") or len(png) < 24:
            raise RuntimeError("未取得有效的游戏 PNG 截图")
        self.ensure_game(False)
        if self.display != target:
            raise RuntimeError("截图期间游戏显示屏发生变化")
        self.png = png
        self.page_display = target
        self.capture_failed = False
        return png

    def page(self):
        self.ensure_game(False)
        self.png = None
        self.page_display = self.display
        # uiautomator dump has no display selector on these Android versions.
        if self.display and self.display[0] != 0:
            return _vision(self.screen(), self.maa_dir, self.client)
        # exec-out is preferable where supported. Many ADB builds attach no
        # controlling terminal to exec-out. Force a PTY for /dev/tty in that case
        # without putting a potentially sensitive XML dump on shared storage.
        transports = [("exec-out",), ("shell", "-tt")]
        if getattr(self, "needs_tty", False):
            transports.reverse()
        for transport in transports:
            try:
                raw = self.run(*transport, "uiautomator", "dump", "/dev/tty").decode("utf-8", "replace")
                if "<hierarchy" not in raw or "</hierarchy>" not in raw:
                    continue
                ui = _xml_page(raw, self.client)
                self.needs_tty = transport[0] == "shell"
                if ui:
                    return ui
                break  # Unity has no accessibility nodes. Proceed to local OCR.
            except (ET.ParseError, RuntimeError, subprocess.TimeoutExpired):
                continue
        return _vision(self.screen(), self.maa_dir, self.client)

    def act(self, kind, box):
        self.ensure_game(False)
        if self.display != self.page_display:
            raise RuntimeError("游戏显示屏或尺寸发生变化，停止账号导航")
        x1, y1, x2, y2 = box
        args = ["shell", "input"]
        if self.display:
            display_id, width, height = self.display
            if display_id != 0:
                args += ["-d", str(display_id)]
            if self.png is not None:
                # MaaCore returns a normalized image. Accessibility bounds on
                # the primary display are already in logical screen pixels.
                w, h = struct.unpack(">II", self.png[16:24])
                if not w or not h or abs(width / height - w / h) > .01:
                    raise RuntimeError("MAA 截图与游戏显示屏比例不符，未发送触控")
                x1, x2 = round(x1 * width / w), round(x2 * width / w)
                y1, y2 = round(y1 * height / h), round(y2 * height / h)
        x, y = (x1+x2)//2, (y1+y2)//2
        if kind == "tap":
            self.run(*args, "tap", str(x), str(y))
        else:
            # Start off-centre, away from the destructive icons on the right.
            if y2-y1 < 70:
                raise RuntimeError("账号列表可滚动区域过小，停止自动读取")
            dy = (y2-y1)//5
            if kind == "down":
                dy = -dy
            self.run(*args, "swipe", str(x), str(y-dy), str(x), str(y+dy), "420")
        time.sleep(.7)


def _merge(previous, next_rows):
    for n in range(min(len(previous), len(next_rows)), 0, -1):
        if previous[-n:] == next_rows[:n]:
            return previous + next_rows[n:]
    raise ValueError("相邻账号页没有重叠，无法证明中间没有遗漏")


def _scan(device, client, max_pages, navigate, launch, prepare_switch=False):
    device.ensure_game(launch)
    actions = set()
    repeats = 0
    page = {}
    stage_next = {"关卡快捷菜单": "快捷菜单首页", "快捷菜单首页": "主界面设置"}
    expected = None
    for i in range(14):
        page = device.page()
        if page.get("sensitive"):
            return {"reason": page["blocked"], "sensitive": True}
        step = page.get("action")
        # A menu icon alone never authorizes an action. Only enter this
        # sequence from an ordinary stage and verify the home screen afterwards.
        if step not in actions and (step or page.get("rows")):
            if expected and step != expected:
                return {"reason": "未确认关卡快捷菜单到首页的完整路径，已停止"}
            if not expected and step in stage_next and (step != "关卡快捷菜单" or actions):
                return {"reason": "未核对普通关卡详情，未操作快捷菜单"}
        if page.get("rows"):
            break
        if page.get("tap"):
            required = {"返回标题入口": "主界面设置", "确认仅返回登录界面": "返回标题入口"}
            if (page["action"] in required and required[page["action"]] not in actions
                    and not (page["action"] == "确认仅返回登录界面" and page.get("retains_login") is True)):
                return {"reason": "未能确认返回标题的完整路径，请检查游戏画面"}
            if page["action"] in actions and repeats < 2:
                # Let an SDK sheet animate in. Never repeat a click on a stale frame.
                repeats += 1
                time.sleep(1)
                continue
            if not navigate or page["action"] in actions or len(actions - stage_next.keys()) >= 6:
                return {"reason": "需要展开历史账号列表，未能确认是否展开"}
            repeats = 0
            actions.add(page["action"])
            device.act("tap", page["tap"])
            expected = stage_next.get(step)
        elif page.get("blocked") and page["blocked"] != "无法确认账号列表入口":
            return {"reason": page["blocked"]}
        elif i < 13:
            time.sleep(1.5)
    if not page.get("rows"):
        return {"reason": page.get("blocked") or "未检测到可读的历史账号列表"}
    source = page["source"]
    rows = validate_accounts(page["rows"], client)
    selected = page.get("current", [])
    needs_history_match = page.get("verify_current_in_history", False)
    pages = 1
    if page["scroll"]:
        if not navigate:
            return {"reason": "列表可滚动，当前只读模式无法核对全部账号"}
        # Confirm the top and bottom of the same list. Require two unchanged
        # observations in each direction and overlap at every transition.
        for direction in ("up", "down"):
            same = 0
            for _ in range(max_pages):
                device.act(direction, page["box"])
                nxt = device.page()
                if nxt.get("sensitive"):
                    return {"reason": "滚动时出现验证提示", "sensitive": True}
                if nxt.get("blocked"):
                    return {"reason": nxt["blocked"]}
                if not nxt.get("rows") or nxt.get("source") != source or nxt.get("box") != page["box"] or nxt.get("current", []) != selected:
                    return {"reason": "账号列表中途变化，未完成核对"}
                names = validate_accounts(nxt["rows"], client)
                needs_history_match = needs_history_match and nxt.get("verify_current_in_history", False)
                same_frame=nxt["signature"]==page["signature"]
                if not same_frame and source=="windows-ocr+maa" and client=="Official" and nxt["rows"]==page["rows"]:
                    # Releasing a swipe can shift the panel a few pixels at a list
                    # boundary. A larger movement still needs another observation.
                    same_frame=(len(nxt["signature"])==len(page["signature"]) and
                                all(a[1]==b[1] and abs(a[0]-b[0])<=10
                                    for a,b in zip(nxt["signature"],page["signature"])))
                if same_frame:
                    same += 1
                    if same == 2:
                        break
                else:
                    same = 0
                    pages += 1
                    rows = _merge(rows, names) if direction == "down" else _merge(names, rows)
                    validate_accounts(rows, client)
                page = nxt
            else:
                return {"reason": "滚动达到限制，无法确认列表边界"}
            if direction == "up":
                rows = list(page["rows"])
    final = device.page()
    if final.get("sensitive"):
        return {"reason": "复核时出现验证提示", "sensitive": True}
    if final.get("blocked"):
        return {"reason": final["blocked"]}
    if final.get("rows") != page["rows"] or final.get("source") != source or final.get("box") != page["box"] or final.get("current", []) != selected:
        return {"reason": "复核时列表发生变化"}
    if selected and selected[0] not in rows:
        if needs_history_match and final.get("verify_current_in_history"):
            return {"reason": "当前栏的局部识别结果未在完整历史列表中得到复核"}
        rows.insert(0, selected[0])
    names = selectors(rows, client)
    if prepare_switch and "fold_before_switch" in final:
        # Core starts from the collapsed manager. An open list covers its
        # Login button. Only touch the recognized upward caret, never a row.
        if not navigate or not final["fold_before_switch"]:
            return {"reason": "未识别到展开列表的收起箭头，未开始切号"}
        device.act("tap", final["fold_before_switch"])
        after = device.page()
        if after.get("sensitive"):
            return {"reason": "收起列表后出现验证提示", "sensitive": True}
        if after.get("action") != "展开账号列表" or after.get("source") != source:
            return {"reason": "未确认历史列表已收起，未开始切号"}
    return {"ok": True, "complete": True, "accounts": rows, "selectors": names,
            "source": source, "pages": pages, "reason": ""}


def discover(adb, address, client, *, maa_dir=None, screenshot_path=None, max_pages=22,
             navigate=True, launch=True, cancel=None, capture=None, prepare_switch=False):
    """Return a verified full list or a structured failure with no partial roster.

    screenshot_path, when provided, must be a new private local PNG path chosen
    by the host. Only capture non-auth failures on the intended game package.
    """
    result = {"ok": False, "complete": False, "accounts": [], "selectors": [], "source": "", "pages": 0}
    if client not in PACKAGES:
        return {**result, "reason": "该客户端不支持 MAA 切换已保存账号"}
    if type(max_pages) is not int or not 2 <= max_pages <= 50:
        return {**result, "reason": "max_pages 需为 2–50"}
    device = None
    try:
        device = _Device(adb, address, client, maa_dir, cancel, capture)
        result.update(_scan(device, client, max_pages, navigate, launch, prepare_switch))
    except InterruptedError:
        raise
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
        result["reason"] = str(exc) if isinstance(exc, (RuntimeError, ValueError, TimeoutError)) else "游戏画面、ADB 或本机视觉组件未就绪"
        if device and device.capture_failed:
            # No observed frame: do not retry a timed-out/rejected capture or
            # publish pixels cached before it failed.
            device = None
    if not result["ok"]:
        result["guidance"] = ("账号管理列表已展开时保留现场，按失败原因核对历史行。列表上方的当前账号栏可与历史行显示同一登录名。"
                              "未确认列表完整前不要同步或执行全账号任务。遇到登录、验证或删除提示应停止。")
        if device and screenshot_path and not result.get("sensitive"):
            try:
                path = Path(screenshot_path)
                if path.suffix.lower() == ".png" and path.parent.is_dir():
                    frame = device.png or device.screen()
                    fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
                    with os.fdopen(fd, "wb") as output:
                        output.write(frame)
                    result["screenshot"] = str(path.resolve())
            except InterruptedError:
                raise
            except (OSError, ValueError, RuntimeError, subprocess.SubprocessError):
                pass
    return result
