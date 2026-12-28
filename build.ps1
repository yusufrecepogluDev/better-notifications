# Builds dist\BetterNotifications.exe with the C# compiler that is part of Windows. Nothing to install.
#   .\build.ps1            build
#   .\build.ps1 -Test      build and run the tests
#   .\build.ps1 -Bench     also build Bench.exe, which measures memory and CPU (see tests\Bench.cs)
#   .\build.ps1 -Assets    also redraw the icon and the README pictures
#   .\build.ps1 -OutDir dist2 build into another folder, for when the app is running
param([switch]$Test, [switch]$Bench, [switch]$Assets, [string]$OutDir = 'dist')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wm = "$env:WINDIR\System32\WinMetadata"
$out = Join-Path $root $OutDir
$exe = Join-Path $out 'BetterNotifications.exe'
New-Item -ItemType Directory -Force $out | Out-Null

$refs = @(
  "$fw\System.Runtime.dll", "$fw\System.Management.dll", "$fw\System.Data.dll", "$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll", "$fw\System.Xaml.dll",
  "$fw\WPF\PresentationFramework.dll", "$fw\WPF\PresentationCore.dll", "$fw\WPF\WindowsBase.dll",
  "$fw\WPF\WindowsFormsIntegration.dll", "$fw\WPF\UIAutomationProvider.dll", "$fw\WPF\UIAutomationTypes.dll", "$fw\WPF\UIAutomationClient.dll",
  "$wm\Windows.Foundation.winmd", "$wm\Windows.UI.winmd", "$wm\Windows.ApplicationModel.winmd", "$wm\Windows.Media.winmd", "$wm\Windows.Storage.winmd", "$wm\Windows.Devices.winmd",
  "$fw\System.Runtime.WindowsRuntime.dll", "$fw\System.Runtime.InteropServices.WindowsRuntime.dll"
) | ForEach-Object { "/r:$_" }
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs -Recurse | ForEach-Object { $_.FullName }
$lang = Get-ChildItem (Join-Path $root 'src\lang') -Filter *.ini | ForEach-Object { "/resource:$($_.FullName),lang.$($_.Name)" }
$common = @('/nologo', '/codepage:65001', '/unsafe', '/platform:x64', '/optimize+', '/warn:4') + $refs + $lang + "/resource:$root\src\ui\scene.jpg,scene.jpg" + "/resource:$root\assets\icon.png,icon.png" + "/resource:$root\src\ui\icon-small.png,icon-small.png"

function Invoke-Compiler([string[]]$Arguments) {
  & "$fw\csc.exe" @Arguments
  if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
}
function Start-Tool([string[]]$Arguments) {
  $p = Start-Process $exe -ArgumentList $Arguments -PassThru -Wait
  if ($p.ExitCode -ne 0) { throw "Failed: $Arguments" }
}

$ico = Join-Path $root 'assets\icon.ico'
Invoke-Compiler ($common + @('/target:winexe', "/out:$exe", "/win32manifest:$root\src\app.manifest", "/win32icon:$ico") + $src)
Write-Host "Built $exe"

if ($Test) {
  $testExe = Join-Path $out 'Tests.exe'
  $tests = Get-ChildItem (Join-Path $root 'tests') -Filter *Tests.cs | ForEach-Object { $_.FullName }
  Invoke-Compiler ($common + @('/target:exe', "/out:$testExe", '/main:BetterNotifications.Tests') + $src + $tests)
  # The parts share nothing (see Main in tests\Tests.cs), so they run at the same time
  $parts = @('cards', 'ring', 'island', 'toprow', 'status', 'popups', 'reminders', 'reminderpage', 'clip', 'recent', 'notespage', 'calendar', 'clippage', 'shelfpage', 'net', 'weather', 'weatherwindow', 'lyrics', 'dock', 'wallpaper', 'preview', 'search', 'tools', 'quick', 'tasks', 'time', 'update') + (0..([int](& $testExe '-' count) - 1) | ForEach-Object { "link$_" })
  $runs = foreach ($part in $parts) {
    $log = Join-Path $out "Tests-$part.log"
    $p = Start-Process $testExe -ArgumentList "`"$root\src\lang`"", $part -PassThru -NoNewWindow -RedirectStandardOutput $log
    $null = $p.Handle      # without it the exit code is lost
    [pscustomobject]@{ Part = $part; Process = $p; Log = $log }
  }
  $bad = @()
  foreach ($r in $runs) {
    $r.Process.WaitForExit()
    Get-Content $r.Log -Encoding UTF8 | ForEach-Object { "$($r.Part): $_" } | Write-Host
    if ($r.Process.ExitCode -ne 0) { $bad += $r.Part }
    Remove-Item $r.Log
  }
  Remove-Item $testExe
  if ($bad) { throw "Tests failed: $bad" }
}

if ($Bench) {
  Invoke-Compiler ($common + @('/target:exe', "/out:$out\Bench.exe", '/main:BetterNotifications.Bench', "/win32manifest:$root\src\app.manifest") + $src + "$root\tests\Bench.cs")
  Write-Host "Built $out\Bench.exe"
}

if ($Assets) {
  $a = Join-Path $root 'assets'
  Start-Tool '--make-icon', "`"$ico`""
  foreach ($l in 'en', 'tr') {
    Start-Tool '--make-card', "`"$a\in-game-$l.png`"", $l
    Start-Tool '--make-window', "`"$a\window-whatsapp-$l.png`"", $l, 'apps', '5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App', 'light'
    Start-Tool '--make-window', "`"$a\window-apps-$l.png`"", $l, 'apps', '-', 'light'
    Start-Tool '--make-window', "`"$a\window-card-$l.png`"", $l, 'card', '-', 'dark'
    Start-Tool '--make-window', "`"$a\window-sound-$l.png`"", $l, 'alert', '-', 'dark'
  }
}
