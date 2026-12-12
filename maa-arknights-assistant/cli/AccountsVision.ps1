# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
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
    static byte[] frame;
    static byte[] Gray(Bitmap src,int w,int h,bool capture=false) {
        using(Bitmap b=new Bitmap(w,h,PixelFormat.Format24bppRgb)) {
            using(Graphics g=Graphics.FromImage(b)) {g.DrawImage(src,0,0,w,h);}
            var data=b.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            var raw=new byte[data.Stride*h]; Marshal.Copy(data.Scan0,raw,0,raw.Length);
            int stride=data.Stride; b.UnlockBits(data);
            if(capture) frame=raw;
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
        using(var b=new Bitmap(file)) {screen=Gray(b,1280,720,true);}
    }
    // Check both halves of the green SDK badge immediately after the phone.
    // The normalized 24-bit frame has a 1280*3 byte stride, without padding.
    public static bool RecentBadge(int cy) {
        int left=0,right=0;
        for(int y=Math.Max(375,cy-32);y<=Math.Min(550,cy-6);y++)
            for(int x=619;x<=663;x++) {
                int j=(1280*y+x)*3;
                int b=frame[j],g=frame[j+1],r=frame[j+2];
                if(g>=155 && g-r>=70 && b-r>=40 && g-b>=10) {
                    if(x<641) left++; else right++;
                }
            }
        return left>=260 && right>=260;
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
      $recent=[MAAImage]::RecentBadge($cy)
      foreach($width in @(122,124,132)) {
        $name=Read-Login 494 ($cy-30) $width 35
        if ($name) { $resp.row_phones+=@(@{y=$cy;text=$name;width=$width;recent=$recent}) }
      }
    }
  }
  $bmp.Dispose();$stream.Dispose()
} catch { $resp.ocr_error=$true }
ConvertTo-Json -InputObject $resp -Depth 8 -Compress
