#requires -Version 5.1
[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [string] $OutputFolder,
    [Parameter(ParameterSetName = 'Smoke')] [switch] $SmokeTests,
    [Parameter(ParameterSetName = 'Full')] [switch] $Tests
)

$ErrorActionPreference = 'Stop'
if (-not $OutputFolder) { $OutputFolder = Join-Path $PSScriptRoot 'bin' }
if (-not [Environment]::Is64BitOperatingSystem -or -not $env:WINDIR) {
    throw 'HereInk requires 64-bit Windows and .NET Framework 4.8.'
}
$net = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $net 'csc.exe'
$wpf = Join-Path $net 'WPF'
if (-not (Test-Path -LiteralPath $compiler) -or -not (Test-Path -LiteralPath (Join-Path $wpf 'PresentationFramework.dll'))) {
    throw 'The .NET Framework compiler or WPF assemblies could not be found.'
}

# Resolve a relative output folder against the caller's working directory.
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFolder)
$obj = Join-Path $PSScriptRoot 'obj'
$testDir = Join-Path $obj 'tests'
foreach ($path in @($dest, $obj)) { [void][IO.Directory]::CreateDirectory($path) }

$refs = @(
    '/nologo', '/optimize+', '/platform:x64', '/langversion:5', '/codepage:65001',
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Web.Extensions.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', '/r:System.Xaml.dll', '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll', "/r:$wpf\WindowsBase.dll", "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\PresentationFramework.dll", "/r:$wpf\UIAutomationClient.dll", "/r:$wpf\UIAutomationTypes.dll"
)
$shared = @(
    '/win32manifest:src\app.manifest', '/win32icon:obj\HereInk.ico',
    '/resource:src\Bar.xaml,Bar.xaml', '/resource:src\Welcome.xaml,Welcome.xaml',
    '/resource:src\Float.xaml,Float.xaml', '/resource:src\TextEditor.xaml,TextEditor.xaml'
)
$sourceNames = @(
    'Overlay', 'Ink', 'Detail', 'App', 'Follow', 'VoiceMeter', 'FloatingPen',
    'ReadyPen', 'DualPointer', 'VirtualTip', 'TextInput', 'QuickText',
    'ShapeGesture', 'ShapePalette', 'InkOptions', 'Controls', 'Pinning',
    'InteractiveProbe', 'MicMode', 'DailyMode', 'NoteHold', 'LaunchSettings', 'Standby',
    'UpdateDialog', 'UpdateFeed', 'UpdateInstaller', 'Updates'
)
foreach ($name in $sourceNames) { $shared += "src\$name.cs" }

Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler @refs /target:exe /out:obj\MakeIcon.exe tools\MakeIcon.cs
    if ($LASTEXITCODE) { throw 'Icon compiler failed' }
    & .\obj\MakeIcon.exe obj\HereInk.ico
    if ($LASTEXITCODE) { throw 'Icon generation failed' }
    & $compiler @refs /target:winexe /main:HereInk.App "/out:$dest\圈这里.exe" @shared
    if ($LASTEXITCODE) { throw 'Application compiler failed' }
    foreach ($file in @('练习一下.html', '使用说明.txt')) {
        Copy-Item -LiteralPath (Join-Path 'docs' $file) -Destination $dest -Force
    }
    $license = Join-Path $PSScriptRoot 'LICENSE'
    if ((Join-Path $dest 'LICENSE') -ne $license) {
        Copy-Item -LiteralPath $license -Destination $dest -Force
    }
    Write-Output "Built $dest\圈这里.exe"
    if (-not ($Tests -or $SmokeTests)) { return }

    # Both test modes compile every entry point. The smoke suite avoids
    # visible windows, global input registration and live audio devices.
    $all = @(
        'InkTest', 'OverlayTest', 'AppTest', 'ReplyGateTest', 'VoiceMeterTest', 'FollowTest',
        'VoicePathTest', 'ContinueTest', 'GroupTest', 'LabelTest', 'TextInputTest', 'CollisionTest',
        'PresenceTest', 'PointerTest', 'DualLayerTest', 'DualPointerTest', 'QuickTextTest',
        'FigureTest', 'OptionsTest', 'GesturesTest', 'CaptureTest', 'InteractiveTest', 'MicModeTest',
        'RadialTest', 'ShapeCancelTest', 'SweepTest', 'DailyModeTest', 'NoteHoldTest', 'StandbyTest', 'LaunchSettingsTest', 'ButtonMapTest',
        'UpdateFeedTest', 'UpdateInstallerTest', 'UpdateUiTest'
    )
    $smoke = @(
        'InkTest', 'ReplyGateTest', 'VoicePathTest', 'LabelTest', 'DualPointerTest',
        'FigureTest', 'OptionsTest', 'CaptureTest', 'RadialTest', 'SweepTest', 'LaunchSettingsTest',
        'UpdateFeedTest', 'UpdateInstallerTest', 'UpdateUiTest'
    )
    [void][IO.Directory]::CreateDirectory($testDir)
    foreach ($name in $all) {
        & $compiler @refs /target:exe "/main:HereInk.$name" "/out:$testDir\$name.exe" @shared "tests\$name.cs"
        if ($LASTEXITCODE) { throw "$name compiler failed" }
    }
    Write-Output "Compiled $($all.Count) test programs."
    $selected = if ($Tests) { $all } else { $smoke }
    # Keep test renders and other transient files out of the repository root.
    Push-Location -LiteralPath $testDir
    try {
        foreach ($name in $selected) {
            Write-Output "Running $name"
            & ".\$name.exe"
            if ($LASTEXITCODE) { throw "$name failed" }
        }
        Write-Output "Passed $($selected.Count) test programs."
    } finally { Pop-Location }
} finally { Pop-Location }
