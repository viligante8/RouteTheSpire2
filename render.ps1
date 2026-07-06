# STS2 Overlay — transparent click-through GDI+ renderer
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @"
using System;using System.Runtime.InteropServices;
public class W32{[DllImport("user32.dll")]public static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int cx,int cy,uint f);
[DllImport("user32.dll")]public static extern int GetWindowLong(IntPtr h,int i);
[DllImport("user32.dll")]public static extern int SetWindowLong(IntPtr h,int i,int v);}
"@
$ErrorActionPreference="SilentlyContinue"
$HWND_TOPMOST=-1;$SWP_NOSIZE=1;$SWP_NOMOVE=2;$SWP_SHOWWINDOW=0x40
$GWL_EXSTYLE=-20;$WS_EX_TRANSPARENT=0x20;$WS_EX_TOOLWINDOW=0x80

$f=New-Object System.Windows.Forms.Form
$f.Text="";$f.FormBorderStyle='None';$f.ShowInTaskbar=$false;$f.TopMost=$true
$f.BackColor=[System.Drawing.Color]::Magenta;$f.TransparencyKey=[System.Drawing.Color]::Magenta
$f.StartPosition='Manual';$f.Width=10;$f.Height=10;$f.Location=New-Object System.Drawing.Point(0,0)
$f.Add_Shown({$h=$f.Handle;$s=[W32]::GetWindowLong($h,$GWL_EXSTYLE);[W32]::SetWindowLong($h,$GWL_EXSTYLE,$s -bor $WS_EX_TRANSPARENT -bor $WS_EX_TOOLWINDOW);[W32]::SetWindowPos($h,$HWND_TOPMOST,0,0,0,0,$SWP_NOMOVE -bor $SWP_NOSIZE -bor $SWP_SHOWWINDOW)})
$f.Show();$g=$f.CreateGraphics()
$pr=New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230,255,50,50),2)
$py=New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(200,255,255,50),1.5)
$pc=New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(200,50,255,255),1.5)
$pg=New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230,0,255,0),4)
$pn=New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230,255,255,255),1)
$fn=New-Object System.Drawing.Font("Consolas",14)
$wc=New-Object System.Net.WebClient
$log="$env:LOCALAPPDATA\Temp\sts2overlay\render-debug.log";"" > $log
function wl($m){$m|Out-File $log -Append}
$dc=0

while($f.Visible){
  try{$j=$wc.DownloadString("http://127.0.0.1:19999/positions")|ConvertFrom-Json
    $x=[int]$j.x;$y=[int]$j.y;$w=[int]$j.w;$h=[int]$j.h
    $z=$j.zoom
    if($w -ne $f.Width -or $h -ne $f.Height){$sz=$f.Size;$sz.Width=$w;$sz.Height=$h;$f.Size=$sz;$g=$f.CreateGraphics()}
    if($x -ne $f.Left -or $y -ne $f.Top){[W32]::SetWindowPos($f.Handle,$HWND_TOPMOST,$x,$y,0,0,$SWP_NOSIZE -bor $SWP_SHOWWINDOW)}
    $g.Clear([System.Drawing.Color]::Magenta)
    $vc=@($j.cards|?{$_.width -gt 0 -and $_.height -gt 0})
    $vt=@($j.tips|?{$_.width -gt 0 -and $_.height -gt 0})
    if($dc -lt 3){wl "=== Draw $dc (overlay=${w}x${h} zoom=$z) ==="}
    $anyVisible=$false
    # Debug: fixed 100x100 box at overlay top-left — should be at (0,0) of game content
    $g.DrawRectangle($pn, 0, 0, 100, 100)
    $g.DrawString("0,0", $fn, [System.Drawing.Brushes]::White, 5, 45)

    foreach($c in $vc){
      $sx=1;if($c.scaleX){$sx=$c.scaleX};$sy=1;if($c.scaleY){$sy=$c.scaleY}
      # getGlobalPosition() returns CENTER of card holder. Convert to top-left:
      # topLeft = center - (logicalSize/2), then * zoom, then apply scale centering
      $dx=($c.x - $c.width/2)*$z; $dy=($c.y - $c.height/2)*$z
      $dw=$c.width*$z*$sx; $dh=$c.height*$z*$sy
      $ox=$c.width*$z*(1-$sx)/2; $oy=$c.height*$z*(1-$sy)/2
      $dx+=$ox; $dy+=$oy
      if($dc-lt3){wl "  CARD: raw=($($c.x),$($c.y)) sz=$($c.width)x$($c.height) scale=($sx,$sy) draw=($dx,$dy) ${dw}x${dh}"}
      $g.DrawRectangle($pr,$dx,$dy,$dw,$dh)
      $g.DrawLine($pn,$dx+$dw/2-5,$dy+$dh/2,$dx+$dw/2+5,$dy+$dh/2)
      $anyVisible=$true
    }
    if(-not $anyVisible){
      $g.DrawRectangle($pg,2,2,$w-4,$h-4)
      $g.DrawString("Overlay active",$fn,[System.Drawing.Brushes]::White,20,40)
    }
    foreach($t in $vt){$pen=($py,$pc)[$t.type-ne'card'];$g.DrawRectangle($pen,$t.x*$z,$t.y*$z,$t.width*$z,$t.height*$z)}
    $dc++
  }catch{}
  [System.Windows.Forms.Application]::DoEvents()
  Start-Sleep -Milliseconds 200
}
