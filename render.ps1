# STS2 Map Path Overlay — renderer
# - transparent click-through canvas (never blocks game input)
# - draws ONLY the optimal path (gold circles + line + type letters), only while map open
# - clips drawing under the game's top HUD bar (clipTop from engine)
# - hides when STS2 unfocused (unless our settings UI is in use)
# - floating settings button on right edge -> settings dialog (colors, weights, etc.)
Add-Type -AssemblyName System.Windows.Forms,System.Drawing,PresentationFramework,PresentationCore,WindowsBase,System.Xaml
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
# WPF helpers (settings dialog). Script-scope so event handlers can reach them
# after Show-SettingsDialog returns.
function BrushFromHex($hex){
  try{$h=([string]$hex).TrimStart('#');[System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb([Convert]::ToByte($h.Substring(0,2),16),[Convert]::ToByte($h.Substring(2,2),16),[Convert]::ToByte($h.Substring(4,2),16)))}
  catch{[System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(255,200,40))}
}
function HexFromBrush($b){'#{0:X2}{1:X2}{2:X2}' -f $b.Color.R,$b.Color.G,$b.Color.B}
function PInt($t,$mn,$mx,$def){$v=0;$s=([string]$t) -replace '[^\-0-9]','';if(-not [int]::TryParse($s,[ref]$v)){$v=$def};[int][Math]::Min($mx,[Math]::Max($mn,$v))}
# WPF "DoEvents": drain the dispatcher queue so a non-modal WPF window stays
# responsive inside our manual DoEvents render loop.
function Update-Wpf{
  $frame=New-Object System.Windows.Threading.DispatcherFrame
  $null=[System.Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke([System.Windows.Threading.DispatcherPriority]::Background,[System.Windows.Threading.DispatcherOperationCallback]{param($f)$f.Continue=$false;return $null},$frame)
  [System.Windows.Threading.Dispatcher]::PushFrame($frame)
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
  hpAdaptive=@{enabled=$true;thresholdPct=40;panicPct=15;defensive=@{rest_site=99;shop=6;unknown=3;monster=1;elite=-100}}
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
      hpAdaptive=@{enabled=[bool]$j.hpAdaptive.enabled;thresholdPct=[int]$j.hpAdaptive.thresholdPct;panicPct=[int]$j.hpAdaptive.panicPct;defensive=$dv}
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
  if($script:dlg -and $script:dlg.IsVisible){$script:dlg.Activate();return}
  $script:ui=@{}

  # ---- load current routing values (+ defaults) ----
  # treasure/boss/ancient excluded from UI: treasure is guaranteed on every route
  # at the same floor; boss/ancient are fixed endpoints, so none can change a choice.
  $wDefaults=@{monster=1;elite=5;rest_site=3;shop=2;treasure=0;unknown=2;boss=0;ancient=0}
  $gaDefaults=@{enabled=$true;minUsefulGold=75;fullValueGold=250}
  $hpDefaults=@{enabled=$true;thresholdPct=40;panicPct=15;defensive=@{rest_site=99;shop=6;unknown=3;monster=1;elite=-100}}
  $script:ui.wCur=$wDefaults.Clone();$script:ui.gaCur=$gaDefaults.Clone();$script:ui.hpCur=$hpDefaults.Clone()
  try{
    $wj=Get-Content $weightsFile -Raw|ConvertFrom-Json
    $wSec=if($wj.weights){$wj.weights}else{$wj} # legacy flat format
    foreach($k in $wDefaults.Keys){if($null -ne $wSec.$k){$script:ui.wCur[$k]=[int]$wSec.$k}}
    foreach($k in @('enabled','minUsefulGold','fullValueGold')){if($null -ne $wj.goldAware.$k){$script:ui.gaCur[$k]=$wj.goldAware.$k}}
    foreach($k in @('enabled','thresholdPct','panicPct')){if($null -ne $wj.hpAdaptive.$k){$script:ui.hpCur[$k]=$wj.hpAdaptive.$k}}
    if($wj.hpAdaptive.defensive){$dv=$script:ui.hpCur.defensive.Clone();$wj.hpAdaptive.defensive.PSObject.Properties|ForEach-Object{$dv[$_.Name]=[int]$_.Value};$script:ui.hpCur.defensive=$dv}
  }catch{}

  # ---- build the WPF window from settings.xaml ----
  try{
    [xml]$xaml=Get-Content (Join-Path $dir 'settings.xaml') -Raw -Encoding UTF8
    $win=[Windows.Markup.XamlReader]::Load((New-Object System.Xml.XmlNodeReader $xaml))
  }catch{ wl "xaml load error: $_"; $script:dlg=$null; return }
  $script:dlg=$win
  $u=$script:ui
  foreach($n in @('tgEnabled','swPath','swDef','numLineWidth','numCircle','numOpacity','tgLetters','wMonster','wElite','wRest','wShop','wUnknown','tgGold','gMin','gFull','tgHp','hpFear','hpPanic','pMonster','pElite','pRest','pShop','pUnknown','btnReset','btnSave','btnCancel','btnClose')){ $u[$n]=$win.FindName($n) }
  $u.w=@{monster=$u.wMonster;elite=$u.wElite;rest_site=$u.wRest;shop=$u.wShop;unknown=$u.wUnknown}
  $u.hpW=@{monster=$u.pMonster;elite=$u.pElite;rest_site=$u.pRest;shop=$u.pShop;unknown=$u.pUnknown}

  # ---- populate ----
  $u.tgEnabled.IsChecked=[bool]$script:cfg.enabled
  $u.swPath.Background=BrushFromHex $script:cfg.pathColor
  $u.swDef.Background=BrushFromHex $script:cfg.defensiveColor
  $u.numLineWidth.Text=[string][int]$script:cfg.lineWidth
  $u.numCircle.Text=[string][int]$script:cfg.circleScale
  $u.numOpacity.Text=[string][int]$script:cfg.opacity
  $u.tgLetters.IsChecked=[bool]$script:cfg.showLetters
  foreach($k in $u.w.Keys){$u.w[$k].Text=[string][int]$u.wCur[$k]}
  $u.tgGold.IsChecked=[bool]$u.gaCur.enabled
  $u.gMin.Text=[string][int]$u.gaCur.minUsefulGold
  $u.gFull.Text=[string][int]$u.gaCur.fullValueGold
  $u.tgHp.IsChecked=[bool]$u.hpCur.enabled
  $u.hpFear.Text=[string][int]$u.hpCur.thresholdPct
  $u.hpPanic.Text=[string][int]$u.hpCur.panicPct
  foreach($k in $u.hpW.Keys){$hv=if($null -ne $u.hpCur.defensive[$k]){[int]$u.hpCur.defensive[$k]}else{0};$u.hpW[$k].Text=[string]$hv}

  # ---- color pickers (WinForms ColorDialog seeded from the current swatch) ----
  $u.swPath.Add_Click({$cd=New-Object System.Windows.Forms.ColorDialog;$b=$script:ui.swPath.Background;$cd.Color=[System.Drawing.Color]::FromArgb($b.Color.R,$b.Color.G,$b.Color.B);if($cd.ShowDialog() -eq 'OK'){$script:ui.swPath.Background=[System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb($cd.Color.R,$cd.Color.G,$cd.Color.B))}})
  $u.swDef.Add_Click({$cd=New-Object System.Windows.Forms.ColorDialog;$b=$script:ui.swDef.Background;$cd.Color=[System.Drawing.Color]::FromArgb($b.Color.R,$b.Color.G,$b.Color.B);if($cd.ShowDialog() -eq 'OK'){$script:ui.swDef.Background=[System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb($cd.Color.R,$cd.Color.G,$cd.Color.B))}})

  # ---- Reset to defaults (does not persist until Save) ----
  $u.btnReset.Add_Click({
    try{
      $u=$script:ui
      $u.tgEnabled.IsChecked=[bool]$defaults.enabled
      $u.swPath.Background=BrushFromHex $defaults.pathColor
      $u.swDef.Background=BrushFromHex $defaults.defensiveColor
      $u.numLineWidth.Text=[string][int]$defaults.lineWidth
      $u.numCircle.Text=[string][int]$defaults.circleScale
      $u.numOpacity.Text=[string][int]$defaults.opacity
      $u.tgLetters.IsChecked=[bool]$defaults.showLetters
      $wd=Get-WeightDefaults
      foreach($k in $u.w.Keys){ if($null -ne $wd.weights[$k]){ $u.w[$k].Text=[string][int]$wd.weights[$k] } }
      $u.wCur=$wd.weights.Clone()               # carries boss/ancient/treasure through Save
      foreach($k in $u.hpW.Keys){ if($null -ne $wd.hpAdaptive.defensive[$k]){ $u.hpW[$k].Text=[string][int]$wd.hpAdaptive.defensive[$k] } }
      $u.tgGold.IsChecked=[bool]$wd.goldAware.enabled
      $u.gMin.Text=[string][int]$wd.goldAware.minUsefulGold
      $u.gFull.Text=[string][int]$wd.goldAware.fullValueGold
      $u.tgHp.IsChecked=[bool]$wd.hpAdaptive.enabled
      $u.hpFear.Text=[string][int]$wd.hpAdaptive.thresholdPct
      $u.hpPanic.Text=[string][int]$wd.hpAdaptive.panicPct
    }catch{wl "reset error: $_"}
  })

  # ---- Save ----
  $u.btnSave.Add_Click({
    try{
      $u=$script:ui
      $script:cfg.enabled=[bool]$u.tgEnabled.IsChecked
      $script:cfg.pathColor=HexFromBrush $u.swPath.Background
      $script:cfg.defensiveColor=HexFromBrush $u.swDef.Background
      $script:cfg.lineWidth=PInt $u.numLineWidth.Text 1 10 3
      $script:cfg.circleScale=PInt $u.numCircle.Text 50 200 100
      $script:cfg.opacity=PInt $u.numOpacity.Text 20 100 100
      $script:cfg.showLetters=[bool]$u.tgLetters.IsChecked
      Save-Settings
      Rebuild-Pens   # apply path/defensive color + width changes live
      $w=@{}
      foreach($k in $u.w.Keys){$w[$k]=PInt $u.w[$k].Text 0 999 0}
      $w.boss=[int]$u.wCur['boss'];$w.ancient=[int]$u.wCur['ancient'];$w.treasure=[int]$u.wCur['treasure']
      $dfn=@{}
      foreach($k in $u.hpW.Keys){$dfn[$k]=PInt $u.hpW[$k].Text -999 999 0}
      $out=@{
        weights=$w
        goldAware=@{enabled=[bool]$u.tgGold.IsChecked;minUsefulGold=(PInt $u.gMin.Text 0 999 75);fullValueGold=(PInt $u.gFull.Text 1 999 250)}
        hpAdaptive=@{enabled=[bool]$u.tgHp.IsChecked;thresholdPct=(PInt $u.hpFear.Text 5 95 40);panicPct=(PInt $u.hpPanic.Text 0 90 15);defensive=$dfn}
      }
      $out|ConvertTo-Json -Depth 4|Set-Content $weightsFile
      $script:dlg.Close()
    }catch{wl "save error: $_"}
  })

  $u.btnCancel.Add_Click({$script:dlg.Close()})
  $u.btnClose.Add_Click({$script:dlg.Close()})
  $win.Add_KeyDown({param($s,$e) if($e.Key -eq 'Escape'){$script:dlg.Close()}})
  $win.Add_Closed({$script:dlg=$null})

  # fly-out: dock to the right edge; height auto-fits content (SizeToContent) up
  # to the working-screen height, then the inner ScrollViewer takes over.
  $wa=[System.Windows.SystemParameters]::WorkArea
  $win.MaxHeight=$wa.Height;$win.Top=$wa.Top;$win.Left=$wa.Right-$win.Width
  # non-modal so the render loop keeps running; Update-Wpf (in the loop) pumps it
  $win.Show();$win.Activate()
  wl "settings dialog shown"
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
    if($x -ne $f.Left -or $y -ne $f.Top){
      [W32]::SetWindowPos($f.Handle,$HWND_TOPMOST,$x,$y,0,0,$SWP_NOSIZE -bor $SWP_SHOWWINDOW -bor $SWP_NOACTIVATE)
    }elseif(($tick % 15) -eq 0 -and -not ($script:dlg -and $script:dlg.IsVisible)){
      # Re-assert z-order even when position is unchanged: quitting+relaunching the
      # game spawns a new window at the same spot that would otherwise cover us, so
      # the overlay appears to "disappear" until relaunched. (Skip while the settings
      # fly-out is open so we don't cover it.)
      [W32]::SetWindowPos($f.Handle,$HWND_TOPMOST,0,0,0,0,$SWP_NOMOVE -bor $SWP_NOSIZE -bor $SWP_NOACTIVATE)
    }

    # Show while OUR context has focus: the game itself, or our own settings
    # dialog (opening settings pulls focus off the game, but you're still
    # looking at the game, so the overlay must stay). Any OTHER app focused
    # (browser, etc.) -> hide.
    $ourDlgFocused=($script:dlg -and $script:dlg.IsVisible -and $script:dlg.IsActive)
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
  if($script:dlg -and $script:dlg.IsVisible){Update-Wpf}  # keep the WPF settings window responsive
  Start-Sleep -Milliseconds $frameMs
}

# ---- cleanup ----
try{if($script:engineProc -and -not $script:engineProc.HasExited){$script:engineProc.Kill()}}catch{}
$ni.Visible=$false;$ni.Dispose()
try{$f.Close();$btn.Close()}catch{}
$script:mtx.ReleaseMutex()
