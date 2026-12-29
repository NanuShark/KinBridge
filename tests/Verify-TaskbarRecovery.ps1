# Interactive desktop integration check. Uses only the KinBar process it starts.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class KinBarShellCheck {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string name,string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr handle,int command);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr handle,uint message,IntPtr w,IntPtr l);
}
"@
$exe=(Resolve-Path (Join-Path $PSScriptRoot '..\src\KinBar.App\bin\Release\net11.0-windows10.0.19041.0\KinBar.App.exe')).Path
if (Get-Process KinBar.App -ErrorAction SilentlyContinue) { throw 'Close KinBar before the desktop test.' }
$tray=[KinBarShellCheck]::FindWindow('Shell_TrayWnd',$null)
if (![KinBarShellCheck]::IsWindowVisible($tray)) { throw 'Test requires a visible Windows taskbar.' }
$root=[Windows.Automation.AutomationElement]::RootElement
function Find-KinBarElement([string]$id) {
    $filter=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$app.Id)
    $match=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    for($i=0;$i -lt 20;$i++) {
        foreach($window in $root.FindAll([Windows.Automation.TreeScope]::Children,$filter)) {
            $item=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,$match)
            if ($item) { $script:matchedWindow = [IntPtr]$window.Current.NativeWindowHandle; return $item }
        }
        Start-Sleep -Milliseconds 200
    }
    throw "Missing control $id"
}
function Invoke-KinBarButton([string]$id) {
    $control=Find-KinBarElement $id
    $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 450
}
function Confirm-KinBarTray([bool]$visible,[string]$step) {
    for ($i=0;$i -lt 30;$i++) {
        if ([KinBarShellCheck]::IsWindowVisible($tray) -eq $visible) { Write-Output "PASS $step"; return }
        Start-Sleep -Milliseconds 200
    }
    throw "Unexpected taskbar state at $step"
}
$app=Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
try {
    Start-Sleep -Seconds 3
    Confirm-KinBarTray $true 'Preview startup'
    Invoke-KinBarButton ClockSettings
    $dock=$script:matchedWindow
    Invoke-KinBarButton ReplaceBtn
    Confirm-KinBarTray $false 'Replacement'

    if (!$dock.ToInt64()) {throw 'Dock not found'}
    $message=[KinBarShellCheck]::RegisterWindowMessage('TaskbarCreated')
    [void][KinBarShellCheck]::PostMessage($dock,$message,[IntPtr]::Zero,[IntPtr]::Zero)
    [void][KinBarShellCheck]::ShowWindowAsync($tray,4)
    Start-Sleep -Milliseconds 1300
    Confirm-KinBarTray $false 'Re-hide after simulated Explorer notification'
    Invoke-KinBarButton PreviewBtn
    Confirm-KinBarTray $true 'Return to Preview'
    Invoke-KinBarButton ReplaceBtn
    Confirm-KinBarTray $false 'Replacement before Guardian exit'
    $helper = Get-CimInstance Win32_Process -Filter "ParentProcessId = $($app.Id)" |
        Where-Object { $_.ExecutablePath -eq $exe -and $_.CommandLine -match '--guardian' } | Select-Object -First 1
    if (!$helper) { throw 'No matching Guardian child' }
    Stop-Process -Id $helper.ProcessId
    Confirm-KinBarTray $true 'UI restoration after forced Guardian exit'
    for ($i=0; $i -lt 20; $i++) {
        if ((Find-KinBarElement ModeBadgeText).Current.Name -eq 'SAFE PREVIEW') {break}
        Start-Sleep -Milliseconds 200
    }
    if ($i -eq 20) { throw 'Mode did not return to Preview after helper stopped' }
    Invoke-KinBarButton ReplaceBtn
    Confirm-KinBarTray $false 'Second replacement'
    Stop-Process -InputObject $app
    $app.WaitForExit()
    Confirm-KinBarTray $true 'Recovery after forced KinBar exit'
    Start-Sleep -Seconds 1
    $app=Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 3
    Confirm-KinBarTray $true 'Restart in Preview'
    Invoke-KinBarButton ClockSettings
    Invoke-KinBarButton ReplaceBtn
    Confirm-KinBarTray $false 'Replacement before normal exit'
    Invoke-KinBarButton ExitButton
    if (!$app.WaitForExit(5000)) {throw 'Shutdown timed out'}
    Confirm-KinBarTray $true 'Normal exit restoration'
} finally {
    if (!$app.HasExited) {Stop-Process -InputObject $app; $app.WaitForExit()}
    Start-Sleep -Milliseconds 1000
    if (![KinBarShellCheck]::IsWindowVisible($tray)) { [void][KinBarShellCheck]::ShowWindowAsync($tray,4) }
}

