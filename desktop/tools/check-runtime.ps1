#Requires -Version 7
# Local-only integration check. Uses an isolated settings directory, activation
# event and synthetic hotkey notifications. No global key presses are sent.
param(
    [string] $Publish = "$PSScriptRoot\..\publish\2.0",
    [ValidateRange(1,1000)][int] $Cycles = 5
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if (-not ('ShijianTestWindow' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ShijianTestWindow {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string title);
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    public static IntPtr Panel(int pid) {
        IntPtr h = IntPtr.Zero;
        int owner;
        while ((h=FindWindowEx(IntPtr.Zero, h, null, "拾简")) != IntPtr.Zero)
            if (GetWindowThreadProcessId(h, out owner) != 0 && owner == pid) return h;
        return IntPtr.Zero;
    }
}
'@
}

function Get-TestHostWindow {
    [ShijianTestWindow]::FindWindowEx(-3, 0, 'Shijian.Resident', 'Shijian.Smoke.Activate')
}

function Wait-TestCondition([scriptblock]$Condition, [string]$Failure, [int]$Timeout=5000) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $Condition)) {
        if ($watch.ElapsedMilliseconds -ge $Timeout) { throw $Failure }
        Start-Sleep -Milliseconds 5
    }
}

function Get-TestPanel {
    Get-Process -Name 'Shijian.UI' -ErrorAction SilentlyContinue |
        Where-Object Path -eq "$stage\Shijian.UI.exe"
}

function Start-TestHost {
    $info = [Diagnostics.ProcessStartInfo]::new("$stage\Shijian.exe")
    $info.UseShellExecute = $false
    $info.WindowStyle = 'Hidden'
    $info.Arguments = '--hidden'
    $info.Environment['APPDATA'] = $stage
    $info.Environment['LOCALAPPDATA'] = $stage
    $info.Environment['SHIJIAN_NO_AUTOHIDE'] = '1'
    foreach ($key in 'SHIJIAN_QUERY','SHIJIAN_GLASS_DUMP','SHIJIAN_OPEN_SETTINGS') {
        $null = $info.Environment.Remove($key)
    }
    [Diagnostics.Process]::Start($info)
}

if ((Get-TestHostWindow) -ne 0) { throw 'Another smoke test is running' }
if (!(Test-Path -LiteralPath "$Publish\Shijian.UI.exe")) { throw 'Publish the launcher before testing' }

$stage = [IO.Directory]::CreateTempSubdirectory('Shijian-runtime-').FullName
$hub = 0
$activation = $null
$resident = $null
try {
    & "$PSScriptRoot\..\src\Shijian.Host\build.cmd" $stage smoke
    if ($LASTEXITCODE -ne 0) { throw 'Native host build failed' }
    Get-ChildItem -LiteralPath $Publish -File | Where-Object Name -ne 'Shijian.exe' |
        Copy-Item -Destination $stage -Force
    $null = New-Item -ItemType Directory -Path "$stage\拾简","$stage\Samples\Nested"
    $null = New-Item -ItemType File -Path "$stage\Samples\Nested\ShijianSmoke.lnk"
    @{hotkey='Ctrl+Shift+F23';searchFolders=@("$stage\Samples")} |
        ConvertTo-Json | Set-Content -LiteralPath "$stage\拾简\settings.json" -Encoding utf8NoBOM

    $resident = Start-TestHost
    Wait-TestCondition { (Get-TestHostWindow) -ne 0 } 'No resident'
    $hub = Get-TestHostWindow
    $owner = 0
    $null = [ShijianTestWindow]::GetWindowThreadProcessId($hub, [ref]$owner)
    if ($owner -ne $resident.Id) { $hub = 0; throw 'Wrong resident' }
    if (Get-TestPanel) { throw 'UI started on hidden startup' }
    $activation = [Threading.EventWaitHandle]::OpenExisting('Shijian.Smoke.Activate')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $null = $activation.Set()
    Wait-TestCondition { [bool](Get-TestPanel) } 'No panel process'
    $panel = Get-TestPanel
    Wait-TestCondition { [ShijianTestWindow]::IsWindowVisible([ShijianTestWindow]::Panel($panel.Id)) } 'Not visible'
    $cold = $timer.ElapsedMilliseconds
    $h = [ShijianTestWindow]::Panel($panel.Id)
    $root = [Windows.Automation.AutomationElement]::FromHandle($h)
    $scope = [Windows.Automation.TreeScope]::Descendants
    # Enter on a focused settings button must not be intercepted by the launcher.
    $name = [Windows.Automation.AutomationElement]::NameProperty
    $settings = [Windows.Automation.PropertyCondition]::new($name, '设置')
    $root.FindFirst($scope,$settings).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $hotkey = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'HotkeyBox')
    Wait-TestCondition { $null -ne $root.FindFirst($scope,$hotkey) } 'Settings did not open'
    $root.FindFirst($scope,$hotkey).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue('BadKey')
    $apply = [Windows.Automation.PropertyCondition]::new($name, '应用')
    $root.FindFirst($scope,$apply).SetFocus()
    $null = [ShijianTestWindow]::PostMessage($h,0x100,13,1)
    $null = [ShijianTestWindow]::PostMessage($h,0x101,13,0xC01C0001L)
    $warning = [Windows.Automation.PropertyCondition]::new($name, '无法识别的快捷键：BadKey')
    Wait-TestCondition { $null -ne $root.FindFirst($scope,$warning) } 'Enter did not reach the settings button'
    $null = [ShijianTestWindow]::PostMessage($h,0x100,27,1)
    $search = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'SearchBox')
    Wait-TestCondition { $null -ne $root.FindFirst($scope,$search) } 'Escape did not return to search'
    $box = $root.FindFirst($scope,$search).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $box.SetValue('ShijianSmoke')
    $hit = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, "$stage\Samples\Nested\ShijianSmoke.lnk")
    Wait-TestCondition { $null -ne $root.FindFirst($scope,$hit) } 'No local shortcut'
    $second = Start-TestHost
    if (!$second.WaitForExit(2000) -or @(Get-TestPanel).Count -ne 1) { throw 'Not a singleton' }

    $times = for ($i=0; $i -lt $Cycles; $i++) {
        # The first registered hotkey has id 1 in Host.cpp.
        $null = [ShijianTestWindow]::PostMessage($hub,0x0312,1,0)
        Wait-TestCondition { ![ShijianTestWindow]::IsWindowVisible($h) } 'Toggle did not hide'
        Start-Sleep -Milliseconds 65
        $timer.Restart()
        $null = $activation.Set()
        Wait-TestCondition { [ShijianTestWindow]::IsWindowVisible($h) } 'No warm activation'
        $timer.ElapsedMilliseconds
        Start-Sleep -Milliseconds 75
        if ($box.Current.Value) { throw 'Search was not reset' }
    }

    $null = [ShijianTestWindow]::PostMessage($hub,0x0312,1,0)
    Wait-TestCondition { ![ShijianTestWindow]::IsWindowVisible($h) } 'Last hide failed'
    if (!$panel.WaitForExit(35000)) { throw 'UI did not retire' }
    $resident.Refresh()
    if ($resident.HasExited) { throw 'Unexpected resident exit' }
    $private = (Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess=$($resident.Id)").WorkingSetPrivate
    $timer.Restart()
    $null = $activation.Set()
    Wait-TestCondition { [bool](Get-TestPanel) } 'No new panel'
    $next = Get-TestPanel
    Wait-TestCondition { [ShijianTestWindow]::IsWindowVisible([ShijianTestWindow]::Panel($next.Id)) } 'Restart failed'
    [pscustomobject]@{
        Cycles=$Cycles
        ColdVisibleMs=$cold
        AfterRetirementMs=$timer.ElapsedMilliseconds
        WarmP95Ms=($times | Sort-Object)[[Math]::Ceiling($Cycles*0.95)-1]
        ResidentPrivateMiB=[Math]::Round($private/1MB,2)
        ResidentCommitMiB=[Math]::Round($resident.PrivateMemorySize64/1MB,2)
    }
}
finally {
    if ($activation) { $activation.Dispose() }
    if ($hub -ne 0 -and $resident -and !$resident.HasExited) {
        $null = [ShijianTestWindow]::PostMessage($hub,0x10,0,0)
        $null = $resident.WaitForExit(3000)
    }
    foreach ($ui in (Get-TestPanel)) { $null = $ui.WaitForExit(5000) }
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ((Split-Path $stage -Leaf) -like 'Shijian-runtime-*' -and
        [IO.Path]::GetFullPath($stage).StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
