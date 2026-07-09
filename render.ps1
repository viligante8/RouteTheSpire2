# STS2 Map Path Overlay — renderer
# - transparent click-through canvas (never blocks game input)
# - draws ONLY the optimal path (gold circles + line + type letters), only while map open
# - clips drawing under the game's top HUD bar (clipTop from engine)
# - hides when STS2 unfocused (unless our settings UI is in use)
# - floating settings button on right edge -> settings dialog (colors, weights, etc.)
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @"
using System;using System.Runtime.InteropServices;
public class W32{[DllImport("user32.dll")]public static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int cx,int cy,uint f);
[DllImport("user32.dll")]public static extern int GetWindowLong(IntPtr h,int i);
[DllImport("user32.dll")]public static extern int SetWindowLong(IntPtr h,int i,int v);
[DllImport("user32.dll")]public static extern bool ShowWindow(IntPtr h,int cmd);
[DllImport("user32.dll")]public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("winmm.dll")]public static extern uint timeBeginPeriod(uint p);}
"@
$ErrorActionPreference="SilentlyContinue"
$HWND_TOPMOST=-1;$SWP_NOSIZE=1;$SWP_NOMOVE=2;$SWP_SHOWWINDOW=0x40;$SWP_NOACTIVATE=0x10
$GWL_EXSTYLE=-20;$WS_EX_TRANSPARENT=0x20;$WS_EX_TOOLWINDOW=0x80;$WS_EX_NOACTIVATE=0x8000000
$SW_HIDE=0;$SW_SHOWNOACTIVATE=4

$dir=Split-Path -Parent $MyInvocation.MyCommand.Path
$settingsFile=Join-Path $dir 'settings.json'
$weightsFile=Join-Path $dir 'weights.json'
$weightsDefaultsFile=Join-Path $dir 'weights.defaults.json'
$log="$env:LOCALAPPDATA\Temp\sts2overlay\render-debug.log";"" > $log
$engineLog="$env:LOCALAPPDATA\Temp\sts2overlay\clone-debug.log"
function wl($m){$m|Out-File $log -Append}

# ---- single instance ----
$script:mtx=New-Object System.Threading.Mutex($false,"STS2MapPathOverlay")
if(-not $script:mtx.WaitOne(0)){exit}

# ---- engine (node overlay.mjs) lifecycle ----
$script:engineProc=$null;$script:gamePid=0
function Ensure-Engine{
  $game=Get-Process SlayTheSpire2 -ErrorAction SilentlyContinue|Select-Object -First 1
  if(-not $game){
    if($script:engineProc -and -not $script:engineProc.HasExited){$script:engineProc.Kill()}
    $script:engineProc=$null;$script:gamePid=0;return
  }
  $running=($script:engineProc -and -not $script:engineProc.HasExited)
  if($running -and $script:gamePid -eq $game.Id){return}
  if($running){$script:engineProc.Kill()}
  # free the port from stale engines
  Get-NetTCPConnection -LocalPort 19999 -State Listen -ErrorAction SilentlyContinue|ForEach-Object{
    if($_.OwningProcess -ne $PID){Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue}
  }
  $psi=New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName="node";$psi.Arguments="`"$dir\overlay.mjs`" $($game.Id)"
  $psi.CreateNoWindow=$true;$psi.UseShellExecute=$false;$psi.WorkingDirectory=$dir
  try{$script:engineProc=[System.Diagnostics.Process]::Start($psi);$script:gamePid=$game.Id;wl "engine started for game pid $($game.Id)"}
  catch{wl "engine start failed: $_"}
}

# ---- settings ----
# defensiveColor: path tint while the HP-adaptive defensive profile is active
$defaults=@{enabled=$true;pathColor='#FFC828';defensiveColor='#FF5555';lineWidth=3;circleScale=100;opacity=100;showLetters=$true}
$script:cfg=$defaults.Clone()
$script:cfgMtime=0
function Load-Settings{
  try{
    $fi=Get-Item $settingsFile -ErrorAction Stop
    if($fi.LastWriteTimeUtc.Ticks -eq $script:cfgMtime){return}
    $script:cfgMtime=$fi.LastWriteTimeUtc.Ticks
    $j=Get-Content $settingsFile -Raw|ConvertFrom-Json
    foreach($k in $defaults.Keys){ if($null -ne $j.$k){$script:cfg[$k]=$j.$k} }
  }catch{}
  # sanitize — corrupt values must not blank the overlay
  if($script:cfg.pathColor -notmatch '^#[0-9A-Fa-f]{6}$'){$script:cfg.pathColor=$defaults.pathColor}
  if($script:cfg.defensiveColor -notmatch '^#[0-9A-Fa-f]{6}$'){$script:cfg.defensiveColor=$defaults.defensiveColor}
  if([int]$script:cfg.lineWidth -lt 1){$script:cfg.lineWidth=$defaults.lineWidth}
  if([int]$script:cfg.circleScale -lt 50){$script:cfg.circleScale=$defaults.circleScale}
  if([int]$script:cfg.opacity -lt 20){$script:cfg.opacity=$defaults.opacity}
  if($null -eq $script:cfg.enabled){$script:cfg.enabled=$true}
  if($null -eq $script:cfg.showLetters){$script:cfg.showLetters=$true}
  Rebuild-Pens
}
function Save-Settings{
  $script:cfg|ConvertTo-Json|Set-Content $settingsFile
  $script:cfgMtime=0;Load-Settings
}
function Hex2Color($hex,$alpha){
  try{$c=[System.Drawing.ColorTranslator]::FromHtml($hex);[System.Drawing.Color]::FromArgb($alpha,$c.R,$c.G,$c.B)}
  catch{[System.Drawing.Color]::FromArgb($alpha,255,200,40)}
}
$script:pp=$null;$script:pl=$null;$script:ppD=$null;$script:plD=$null
function Rebuild-Pens{
  foreach($p in @($script:pp,$script:pl,$script:ppD,$script:plD)){if($p){$p.Dispose()}}
  $lw=[double]$script:cfg.lineWidth
  $script:pp =New-Object System.Drawing.Pen((Hex2Color $script:cfg.pathColor 240),($lw+1))
  $script:pl =New-Object System.Drawing.Pen((Hex2Color $script:cfg.pathColor 200),$lw)
  $script:ppD=New-Object System.Drawing.Pen((Hex2Color $script:cfg.defensiveColor 240),($lw+1))
  $script:plD=New-Object System.Drawing.Pen((Hex2Color $script:cfg.defensiveColor 200),$lw)
}
$fs=New-Object System.Drawing.Font("Consolas",11,[System.Drawing.FontStyle]::Bold)
$typeChar=@{monster='M';elite='E';rest_site='R';shop='S';treasure='T';unknown='?';boss='B';ancient='A'}
Load-Settings

# ---- routing defaults (single source: weights.defaults.json) ----
# Canonical documented defaults; also the fallback if weights.defaults.json is
# missing/corrupt. Kept in sync with DEFAULT_CONFIG in overlay.mjs.
$script:wDefaultsAll=@{
  weights=@{monster=1;elite=5;rest_site=3;shop=2;unknown=2;treasure=0;boss=0;ancient=0}
  goldAware=@{enabled=$true;minUsefulGold=75;fullValueGold=250}
  hpAdaptive=@{enabled=$true;thresholdPct=40;defensive=@{rest_site=99;shop=6;unknown=3;monster=1;elite=0}}
}
function Get-WeightDefaults{
  try{
    $j=Get-Content $weightsDefaultsFile -Raw|ConvertFrom-Json
    $w=@{};$j.weights.PSObject.Properties|ForEach-Object{$w[$_.Name]=[int]$_.Value}
    $dv=@{};$j.hpAdaptive.defensive.PSObject.Properties|ForEach-Object{$dv[$_.Name]=[int]$_.Value}
    if($w.Count -lt 1){throw "empty"}
    return @{
      weights=$w
      goldAware=@{enabled=[bool]$j.goldAware.enabled;minUsefulGold=[int]$j.goldAware.minUsefulGold;fullValueGold=[int]$j.goldAware.fullValueGold}
      hpAdaptive=@{enabled=[bool]$j.hpAdaptive.enabled;thresholdPct=[int]$j.hpAdaptive.thresholdPct;defensive=$dv}
    }
  }catch{ return $script:wDefaultsAll }
}

# ---- main canvas (click-through) ----
$f=New-Object System.Windows.Forms.Form
$f.Text="";$f.FormBorderStyle='None';$f.ShowInTaskbar=$false;$f.TopMost=$true
$f.BackColor=[System.Drawing.Color]::Magenta;$f.TransparencyKey=[System.Drawing.Color]::Magenta
$f.StartPosition='Manual';$f.Width=10;$f.Height=10;$f.Location=New-Object System.Drawing.Point(0,0)
$f.Add_Shown({
  $h=$f.Handle;$s=[W32]::GetWindowLong($h,$GWL_EXSTYLE)
  # WS_EX_TRANSPARENT = clicks pass through; WS_EX_NOACTIVATE = never steals focus
  [W32]::SetWindowLong($h,$GWL_EXSTYLE,$s -bor $WS_EX_TRANSPARENT -bor $WS_EX_TOOLWINDOW -bor $WS_EX_NOACTIVATE)
  [W32]::SetWindowPos($h,$HWND_TOPMOST,0,0,0,0,$SWP_NOMOVE -bor $SWP_NOSIZE -bor $SWP_SHOWWINDOW -bor $SWP_NOACTIVATE)
})
$f.Show()
$bgc=[System.Drawing.BufferedGraphicsManager]::Current
$scr=$f.CreateGraphics()
$buf=$bgc.Allocate($scr,$f.ClientRectangle)
$g=$buf.Graphics

# ---- floating settings button (clickable, right edge) ----
$btn=New-Object System.Windows.Forms.Form
$btn.Text="";$btn.FormBorderStyle='None';$btn.ShowInTaskbar=$false;$btn.TopMost=$true
$btn.StartPosition='Manual';$btn.Width=34;$btn.Height=90
$btn.BackColor=[System.Drawing.Color]::FromArgb(30,30,40)
$btnLbl=New-Object System.Windows.Forms.Label
$btnLbl.Text="P`nA`nT`nH";$btnLbl.ForeColor=[System.Drawing.Color]::FromArgb(255,200,40)
$btnLbl.Font=New-Object System.Drawing.Font("Consolas",10,[System.Drawing.FontStyle]::Bold)
$btnLbl.TextAlign='MiddleCenter';$btnLbl.Dock='Fill';$btnLbl.Cursor='Hand'
$btn.Controls.Add($btnLbl)
$script:dlg=$null
$btnLbl.Add_Click({ try { Show-SettingsDialog } catch { wl "dlg error: $_" } })
# Create handle once; WS_EX_NOACTIVATE = clickable without stealing game focus.
# Never use .Show()/.Hide() after this — they activate the window (focus flap!).
# Toggle strictly via ShowWindow(SW_SHOWNOACTIVATE / SW_HIDE).
$btn.Show()
$s=[W32]::GetWindowLong($btn.Handle,$GWL_EXSTYLE)
[W32]::SetWindowLong($btn.Handle,$GWL_EXSTYLE,$s -bor $WS_EX_TOOLWINDOW -bor $WS_EX_NOACTIVATE)
[W32]::ShowWindow($btn.Handle,$SW_HIDE)

# ---- settings dialog ----
# IMPORTANT: WinForms event handlers fire AFTER the creating function returns —
# local variables are gone by then. All controls the handlers touch MUST live in
# $script: scope ($script:ui), never in function locals.
$script:ui=$null
function Show-SettingsDialog{
  wl "Show-SettingsDialog called"
  if($script:dlg -and -not $script:dlg.IsDisposed){$script:dlg.Activate();$script:dlg.BringToFront();return}
  $d=New-Object System.Windows.Forms.Form
  $script:dlg=$d
  $script:ui=@{}
  # TopMost so it shows over the (fullscreen) game; but drop TopMost when it
  # loses focus so it doesn't float over the browser when you alt-tab away.
  $d.Text="Map Path Overlay Settings";$d.TopMost=$true;$d.FormBorderStyle='FixedDialog';$d.ShowInTaskbar=$true
  $d.Add_Activated({$this.TopMost=$true})
  $d.Add_Deactivate({$this.TopMost=$false})
  $d.MaximizeBox=$false;$d.MinimizeBox=$false;$d.ClientSize=New-Object System.Drawing.Size(330,640);$d.AutoScroll=$true
  $d.BackColor=[System.Drawing.Color]::FromArgb(30,30,40);$d.ForeColor=[System.Drawing.Color]::White
  $y=12
  function nl($t,$ry){$l=New-Object System.Windows.Forms.Label;$l.Text=$t;$l.Left=12;$l.Top=$ry;$l.Width=140;$l}

  $c=New-Object System.Windows.Forms.CheckBox;$c.Text="Overlay enabled";$c.Left=12;$c.Top=$y;$c.Width=200;$c.Checked=[bool]$script:cfg.enabled
  $d.Controls.Add($c);$script:ui.en=$c;$y+=28

  $d.Controls.Add((nl "Path color" $y))
  $c=New-Object System.Windows.Forms.Button;$c.Left=160;$c.Top=($y-4);$c.Width=60;$c.Height=24
  $c.BackColor=(Hex2Color $script:cfg.pathColor 255);$c.FlatStyle='Flat'
  $c.Add_Click({
    $cd=New-Object System.Windows.Forms.ColorDialog;$cd.Color=$script:ui.col.BackColor
    if($cd.ShowDialog() -eq 'OK'){$script:ui.col.BackColor=$cd.Color}
  })
  $d.Controls.Add($c);$script:ui.col=$c;$y+=30

  $d.Controls.Add((nl "Line width" $y))
  $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=160;$c.Top=($y-4);$c.Width=60;$c.Minimum=1;$c.Maximum=10;$c.Value=[decimal][Math]::Min(10,[Math]::Max(1,[int]$script:cfg.lineWidth))
  $d.Controls.Add($c);$script:ui.lw=$c;$y+=30

  $d.Controls.Add((nl "Circle size %" $y))
  $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=160;$c.Top=($y-4);$c.Width=60;$c.Minimum=50;$c.Maximum=200;$c.Value=[decimal][Math]::Min(200,[Math]::Max(50,[int]$script:cfg.circleScale))
  $d.Controls.Add($c);$script:ui.cs=$c;$y+=30

  $d.Controls.Add((nl "Opacity %" $y))
  $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=160;$c.Top=($y-4);$c.Width=60;$c.Minimum=20;$c.Maximum=100;$c.Value=[decimal][Math]::Min(100,[Math]::Max(20,[int]$script:cfg.opacity))
  $d.Controls.Add($c);$script:ui.op=$c;$y+=30

  $c=New-Object System.Windows.Forms.CheckBox;$c.Text="Show room type letters";$c.Left=12;$c.Top=$y;$c.Width=220;$c.Checked=[bool]$script:cfg.showLetters
  $d.Controls.Add($c);$script:ui.lt=$c;$y+=32

  $hdr=New-Object System.Windows.Forms.Label;$hdr.Text="--- Room weights (higher = prefer) ---";$hdr.Left=12;$hdr.Top=$y;$hdr.Width=300
  $d.Controls.Add($hdr);$y+=22
  # Two columns: Normal profile vs Survival (low-HP defensive reroute) profile.
  $lh=New-Object System.Windows.Forms.Label;$lh.Text="Normal";$lh.Left=150;$lh.Top=$y;$lh.Width=60;$d.Controls.Add($lh)
  $lh=New-Object System.Windows.Forms.Label;$lh.Text="Low HP";$lh.Left=250;$lh.Top=$y;$lh.Width=70;$d.Controls.Add($lh);$y+=20
  # treasure excluded: chests are guaranteed on every route at the same floor,
  # so weighting them can never change the path choice
  $wDefaults=@{monster=1;elite=5;rest_site=3;shop=2;treasure=0;unknown=2;boss=0;ancient=0}
  $gaDefaults=@{enabled=$true;minUsefulGold=75;fullValueGold=250}
  $hpDefaults=@{enabled=$true;thresholdPct=40;defensive=@{rest_site=99;shop=6;unknown=3;monster=1;elite=0}}
  $script:ui.wCur=$wDefaults.Clone();$script:ui.gaCur=$gaDefaults.Clone();$script:ui.hpCur=$hpDefaults.Clone()
  try{
    $wj=Get-Content $weightsFile -Raw|ConvertFrom-Json
    $wSec=if($wj.weights){$wj.weights}else{$wj} # legacy flat format
    foreach($k in $wDefaults.Keys){if($null -ne $wSec.$k){$script:ui.wCur[$k]=[int]$wSec.$k}}
    foreach($k in @('enabled','minUsefulGold','fullValueGold')){if($null -ne $wj.goldAware.$k){$script:ui.gaCur[$k]=$wj.goldAware.$k}}
    foreach($k in @('enabled','thresholdPct')){if($null -ne $wj.hpAdaptive.$k){$script:ui.hpCur[$k]=$wj.hpAdaptive.$k}}
    # start from defaults so any key missing in an old weights.json still shows a value
    if($wj.hpAdaptive.defensive){$dv=$script:ui.hpCur.defensive.Clone();$wj.hpAdaptive.defensive.PSObject.Properties|ForEach-Object{$dv[$_.Name]=[int]$_.Value};$script:ui.hpCur.defensive=$dv}
  }catch{}
  $script:ui.w=@{};$script:ui.hpW=@{}
  foreach($k in @('monster','elite','rest_site','shop','unknown')){
    $lb=New-Object System.Windows.Forms.Label;$lb.Text=$k;$lb.Left=12;$lb.Top=$y;$lb.Width=130;$d.Controls.Add($lb)
    $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=150;$c.Top=($y-4);$c.Width=60;$c.Minimum=0;$c.Maximum=999;$c.Value=[decimal][Math]::Min(999,[Math]::Max(0,[int]$script:ui.wCur[$k]))
    $d.Controls.Add($c);$script:ui.w[$k]=$c
    $hv=if($null -ne $script:ui.hpCur.defensive[$k]){[int]$script:ui.hpCur.defensive[$k]}else{0}
    $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=250;$c.Top=($y-4);$c.Width=60;$c.Minimum=0;$c.Maximum=999;$c.Value=[decimal][Math]::Min(999,[Math]::Max(0,$hv))
    $d.Controls.Add($c);$script:ui.hpW[$k]=$c;$y+=27
  }

  # --- FEATURE: gold-aware shop weighting ---
  $hdr=New-Object System.Windows.Forms.Label;$hdr.Text="--- Gold-aware shop weight ---";$hdr.Left=12;$hdr.Top=$y;$hdr.Width=280
  $d.Controls.Add($hdr);$y+=22
  $c=New-Object System.Windows.Forms.CheckBox;$c.Text="Scale shop weight by current gold";$c.Left=12;$c.Top=$y;$c.Width=240;$c.Checked=[bool]$script:ui.gaCur.enabled
  $d.Controls.Add($c);$script:ui.gaEn=$c;$y+=26
  $d.Controls.Add((nl "Shop worthless below (gold)" $y))
  $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=200;$c.Top=($y-4);$c.Width=60;$c.Minimum=0;$c.Maximum=999;$c.Value=[decimal][int]$script:ui.gaCur.minUsefulGold
  $d.Controls.Add($c);$script:ui.gaMin=$c;$y+=27
  $d.Controls.Add((nl "Shop fully valued at (gold)" $y))
  $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=200;$c.Top=($y-4);$c.Width=60;$c.Minimum=1;$c.Maximum=999;$c.Value=[decimal][int]$script:ui.gaCur.fullValueGold
  $d.Controls.Add($c);$script:ui.gaFull=$c;$y+=29

  # --- FEATURE: HP-adaptive profile ---
  $hdr=New-Object System.Windows.Forms.Label;$hdr.Text="--- Low-HP defensive reroute ---";$hdr.Left=12;$hdr.Top=$y;$hdr.Width=280
  $d.Controls.Add($hdr);$y+=22
  $hint=New-Object System.Windows.Forms.Label;$hint.Text="Uses the 'Low HP' weight column above.";$hint.Left=12;$hint.Top=$y;$hint.Width=300;$hint.ForeColor=[System.Drawing.Color]::Silver
  $d.Controls.Add($hint);$y+=20
  $c=New-Object System.Windows.Forms.CheckBox;$c.Text="Reroute defensively at low HP";$c.Left=12;$c.Top=$y;$c.Width=240;$c.Checked=[bool]$script:ui.hpCur.enabled
  $d.Controls.Add($c);$script:ui.hpEn=$c;$y+=26
  $d.Controls.Add((nl "Trigger below HP %" $y))
  $c=New-Object System.Windows.Forms.NumericUpDown;$c.Left=200;$c.Top=($y-4);$c.Width=60;$c.Minimum=5;$c.Maximum=95;$c.Value=[decimal][int]$script:ui.hpCur.thresholdPct
  $d.Controls.Add($c);$script:ui.hpThr=$c;$y+=29

  # Reset to defaults: repopulate every control from the documented defaults
  # (appearance from $defaults, routing from weights.defaults.json). Does NOT
  # persist — the user reviews, then Save writes / Cancel discards.
  $c=New-Object System.Windows.Forms.Button;$c.Text="Reset to defaults";$c.Left=12;$c.Top=($y+4);$c.Width=120
  $c.BackColor=[System.Drawing.Color]::FromArgb(60,60,80);$c.FlatStyle='Flat'
  $c.Add_Click({
    try{
      $u=$script:ui
      $clamp={param($ctl,$v)$ctl.Value=[decimal][Math]::Min($ctl.Maximum,[Math]::Max($ctl.Minimum,[int]$v))}
      # appearance (settings.json)
      $u.en.Checked=[bool]$defaults.enabled
      $u.col.BackColor=(Hex2Color $defaults.pathColor 255)
      & $clamp $u.lw $defaults.lineWidth
      & $clamp $u.cs $defaults.circleScale
      & $clamp $u.op $defaults.opacity
      $u.lt.Checked=[bool]$defaults.showLetters
      # routing (weights.defaults.json)
      $wd=Get-WeightDefaults
      foreach($k in @($u.w.Keys)){ if($null -ne $wd.weights[$k]){ & $clamp $u.w[$k] $wd.weights[$k] } }
      $u.wCur=$wd.weights.Clone()               # carries boss/ancient/treasure through Save
      foreach($k in @($u.hpW.Keys)){ if($null -ne $wd.hpAdaptive.defensive[$k]){ & $clamp $u.hpW[$k] $wd.hpAdaptive.defensive[$k] } }
      $u.gaEn.Checked=[bool]$wd.goldAware.enabled
      & $clamp $u.gaMin $wd.goldAware.minUsefulGold
      & $clamp $u.gaFull $wd.goldAware.fullValueGold
      $u.hpEn.Checked=[bool]$wd.hpAdaptive.enabled
      & $clamp $u.hpThr $wd.hpAdaptive.thresholdPct
    }catch{wl "reset error: $_"}
  })
  $d.Controls.Add($c)

  $c=New-Object System.Windows.Forms.Button;$c.Text="Save";$c.Left=150;$c.Top=($y+4);$c.Width=80
  $c.BackColor=[System.Drawing.Color]::FromArgb(60,60,80);$c.FlatStyle='Flat'
  $c.Add_Click({
    try{
      $u=$script:ui
      $script:cfg.enabled=$u.en.Checked
      $script:cfg.pathColor='#{0:X2}{1:X2}{2:X2}' -f $u.col.BackColor.R,$u.col.BackColor.G,$u.col.BackColor.B
      $script:cfg.lineWidth=[int]$u.lw.Value
      $script:cfg.circleScale=[int]$u.cs.Value
      $script:cfg.opacity=[int]$u.op.Value
      $script:cfg.showLetters=$u.lt.Checked
      Save-Settings
      $w=@{}
      foreach($k in $u.w.Keys){$w[$k]=[int]$u.w[$k].Value}
      $w.boss=[int]$u.wCur['boss'];$w.ancient=[int]$u.wCur['ancient'];$w.treasure=[int]$u.wCur['treasure']
      $dfn=@{}
      foreach($k in $u.hpW.Keys){$dfn[$k]=[int]$u.hpW[$k].Value}
      $out=@{
        weights=$w
        goldAware=@{enabled=$u.gaEn.Checked;minUsefulGold=[int]$u.gaMin.Value;fullValueGold=[int]$u.gaFull.Value}
        hpAdaptive=@{enabled=$u.hpEn.Checked;thresholdPct=[int]$u.hpThr.Value;defensive=$dfn}
      }
      $out|ConvertTo-Json -Depth 4|Set-Content $weightsFile
      $script:dlg.Close()
    }catch{wl "save error: $_"}
  })
  $d.Controls.Add($c)
  $c=New-Object System.Windows.Forms.Button;$c.Text="Cancel";$c.Left=238;$c.Top=($y+4);$c.Width=70
  $c.BackColor=[System.Drawing.Color]::FromArgb(60,60,80);$c.FlatStyle='Flat'
  $c.Add_Click({$script:dlg.Close()})
  $d.Controls.Add($c)
  $d.StartPosition='CenterScreen'
  $d.Show()
  $d.Activate();$d.BringToFront();[void][W32]::SetForegroundWindow($d.Handle)
  wl "dialog shown at ($($d.Left),$($d.Top)) size ($($d.Width)x$($d.Height)) controls=$($d.Controls.Count)"
}

# ---- system tray ----
$script:running=$true
$bmp=New-Object System.Drawing.Bitmap(16,16)
$gi=[System.Drawing.Graphics]::FromImage($bmp)
$gi.SmoothingMode='AntiAlias'
$ip=New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255,255,200,40),2)
$gi.DrawEllipse($ip,2,2,11,11);$gi.DrawLine($ip,5,11,11,5)
$gi.Dispose();$ip.Dispose()
$ni=New-Object System.Windows.Forms.NotifyIcon
$ni.Icon=[System.Drawing.Icon]::FromHandle($bmp.GetHicon())
$ni.Text="STS2 Map Path Overlay"
$menu=New-Object System.Windows.Forms.ContextMenuStrip
$miSet=$menu.Items.Add("Settings...")
$miSet.Add_Click({ try { Show-SettingsDialog } catch { wl "dlg error: $_" } })
$miEn=New-Object System.Windows.Forms.ToolStripMenuItem("Overlay enabled")
$miEn.Checked=[bool]$script:cfg.enabled;$miEn.CheckOnClick=$true
$miEn.Add_Click({ $script:cfg.enabled=$this.Checked; Save-Settings })
[void]$menu.Items.Add($miEn)
[void]$menu.Items.Add("-")
$miLogE=$menu.Items.Add("Engine log")
$miLogE.Add_Click({ Start-Process notepad $engineLog })
$miLogR=$menu.Items.Add("Renderer log")
$miLogR.Add_Click({ Start-Process notepad $log })
[void]$menu.Items.Add("-")
$miExit=$menu.Items.Add("Exit")
$miExit.Add_Click({ $script:running=$false })
$ni.ContextMenuStrip=$menu
$ni.Add_DoubleClick({ try { Show-SettingsDialog } catch { wl "dlg error: $_" } })
$ni.Visible=$true

# ---- main loop ----
$wc=New-Object System.Net.WebClient
$dc=0
$btnVisible=$false
$hideCount=0
$tick=0
$frameMs=16  # updated from engine's pollMs (which follows the game's fps_limit)
[void][W32]::timeBeginPeriod(1)  # 1ms sleep resolution; default 15.6ms caps at ~64fps
Ensure-Engine
while($script:running -and $f.Visible){
  if((++$tick % 30) -eq 0){Ensure-Engine}  # ~2s watchdog: game appear/restart/engine crash
  try{
    Load-Settings
    $j=$wc.DownloadString("http://127.0.0.1:19999/positions")|ConvertFrom-Json
    $x=[int]$j.x;$y=[int]$j.y;$w=[int]$j.w;$h=[int]$j.h;$z=$j.zoom
    if($w -gt 0 -and ($w -ne $f.Width -or $h -ne $f.Height)){
      $sz=$f.Size;$sz.Width=$w;$sz.Height=$h;$f.Size=$sz
      $buf.Dispose();$scr.Dispose()
      $scr=$f.CreateGraphics();$buf=$bgc.Allocate($scr,$f.ClientRectangle);$g=$buf.Graphics
    }
    if($x -ne $f.Left -or $y -ne $f.Top){[W32]::SetWindowPos($f.Handle,$HWND_TOPMOST,$x,$y,0,0,$SWP_NOSIZE -bor $SWP_SHOWWINDOW -bor $SWP_NOACTIVATE)}

    # Show while OUR context has focus: the game itself, or our own settings
    # dialog (opening settings pulls focus off the game, but you're still
    # looking at the game, so the overlay must stay). Any OTHER app focused
    # (browser, etc.) -> hide.
    $ourDlgFocused=($script:dlg -and -not $script:dlg.IsDisposed -and $script:dlg.Visible -and $script:dlg.ContainsFocus)
    $showNow=[bool]$script:cfg.enabled -and $j.mapOpen -and ($j.focused -or $ourDlgFocused)
    # debounce: hide only after 5 consecutive hidden frames (~330ms) to survive focus flaps
    if($showNow){$hideCount=0}else{$hideCount++}
    $show=$showNow -or ($hideCount -lt 5 -and $btnVisible)

    $g.Clear([System.Drawing.Color]::Magenta)
    if($show){
      $f.Opacity=[double]$script:cfg.opacity/100.0
      # clip under HUD bar
      $ct=[int]([double]$j.clipTop*$z)
      if($ct -gt 0){$g.SetClip((New-Object System.Drawing.Rectangle(0,$ct,$w,($h-$ct))))}
      # defensive profile (low HP reroute) draws in the defensive color
      $penLine=$script:pl;$penCirc=$script:pp
      if($j.profile -eq 'defensive'){$penLine=$script:plD;$penCirc=$script:ppD}
      $pline=@($j.mapPath)
      for($i=1;$i -lt $pline.Count;$i++){
        $g.DrawLine($penLine,$pline[$i-1].x*$z,$pline[$i-1].y*$z,$pline[$i].x*$z,$pline[$i].y*$z)
      }
      $csc=[double]$script:cfg.circleScale/100.0
      foreach($n in @($j.mapNodes)){
        $cx=($n.x+$n.width/2)*$z;$cy=($n.y+$n.height/2)*$z
        $r=[Math]::Max($n.width,$n.height)*$z*0.65*$csc
        if($r -lt 12){$r=12};if($r -gt 140){$r=140}
        $g.DrawEllipse($penCirc,$cx-$r,$cy-$r,$r*2,$r*2)
        if($script:cfg.showLetters -and $n.type -and $typeChar.ContainsKey([string]$n.type)){
          $g.DrawString($typeChar[[string]$n.type],$fs,[System.Drawing.Brushes]::White,$cx+$r*0.72,$cy-$r-8)
        }
      }
      $g.ResetClip()
      # settings button: right edge, centered. Hidden while our own dialog holds
      # focus (button is TopMost and would otherwise cover the dialog).
      if($ourDlgFocused){
        if($btnVisible){[W32]::ShowWindow($btn.Handle,$SW_HIDE);$btnVisible=$false}
      } else {
        if(-not $btnVisible){[W32]::ShowWindow($btn.Handle,$SW_SHOWNOACTIVATE);$btnVisible=$true}
        $bx=$x+$w-$btn.Width-4;$by=$y+[int]($h/2)-[int]($btn.Height/2)
        if($btn.Left -ne $bx -or $btn.Top -ne $by){[W32]::SetWindowPos($btn.Handle,$HWND_TOPMOST,$bx,$by,0,0,$SWP_NOSIZE -bor $SWP_NOACTIVATE)}
      }
    } else {
      if($btnVisible){[W32]::ShowWindow($btn.Handle,$SW_HIDE);$btnVisible=$false}
    }
    $buf.Render($scr)
    $dc++
  }catch{
    # engine down/unreachable: clear stale frame, hide button
    try{
      if($btnVisible){[W32]::ShowWindow($btn.Handle,$SW_HIDE);$btnVisible=$false}
      $g.Clear([System.Drawing.Color]::Magenta);$buf.Render($scr)
    }catch{}
  }
  if($j -and $j.pollMs){$frameMs=[Math]::Max(4,[int]$j.pollMs)}
  [System.Windows.Forms.Application]::DoEvents()
  Start-Sleep -Milliseconds $frameMs
}

# ---- cleanup ----
try{if($script:engineProc -and -not $script:engineProc.HasExited){$script:engineProc.Kill()}}catch{}
$ni.Visible=$false;$ni.Dispose()
try{$f.Close();$btn.Close()}catch{}
$script:mtx.ReleaseMutex()
