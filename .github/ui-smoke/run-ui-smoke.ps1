#Requires -Version 7.2
<#
.SYNOPSIS
Runs the UI smoke test of a Windows Terminal dev build.

.DESCRIPTION
Only for a GitHub Actions runner (.github/workflows/ui-smoke.yml): the test
moves the mouse, types, changes the screen resolution and kills every Terminal
of the build under test. It refuses to run anywhere else.

The script finds WindowsTerminal.exe in -BuildDir (unzipping the build if
needed) and makes it portable, compiles probe.cs (the app that runs in every
pane) and the harness (UiSmoke.cs and the *Scenarios.cs files), and runs the
scenarios of -Build. -OutDir gets results.json, summary.md, log.txt, the
screenshots (shots/), what every app received (probes/) and UIA dumps.

The exit code is 0 whenever the harness ran to the end, whatever the verdicts.

.PARAMETER Only
Comma-separated scenario IDs to run, besides the self-check (P0 or M0).
Empty runs them all.
#>
param(
    [Parameter(Mandatory)][ValidateSet('paste', 'mouse')][string] $Build,
    [Parameter(Mandatory)][string] $BuildDir,
    [Parameter(Mandatory)][string] $OutDir,
    [string] $RunDir = (Join-Path ($env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()) 'ui-smoke-run'),
    [string] $Only = $env:UI_SMOKE_ONLY
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

if ($env:GITHUB_ACTIONS -ne 'true') {
    throw 'The UI smoke test takes over the mouse and keyboard. It only runs on a GitHub Actions runner.'
}

New-Item -ItemType Directory -Force -Path $OutDir, $RunDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$RunDir = (Resolve-Path $RunDir).Path

# The build: gh run download already unzips the artifact, which holds the
# zip of the portable build, or the portable build itself.
$exe = Get-ChildItem -Path $BuildDir -Recurse -File -Filter WindowsTerminal.exe | Select-Object -First 1
if (-not $exe) {
    $zip = Get-ChildItem -Path $BuildDir -Recurse -File -Filter *.zip | Select-Object -First 1
    if (-not $zip) {
        throw "Neither WindowsTerminal.exe nor a zip in $BuildDir"
    }
    $unzipped = Join-Path $BuildDir 'unzipped'
    Expand-Archive -Path $zip.FullName -DestinationPath $unzipped -Force
    $exe = Get-ChildItem -Path $unzipped -Recurse -File -Filter WindowsTerminal.exe | Select-Object -First 1
    if (-not $exe) {
        throw "No WindowsTerminal.exe in $($zip.FullName)"
    }
}
$portable = Join-Path $exe.DirectoryName '.portable'
if (-not (Test-Path $portable)) {
    New-Item -ItemType File -Path $portable | Out-Null
}
Write-Host "Terminal: $($exe.FullName) $($exe.VersionInfo.FileVersion)"

# The app in the panes, built with the .NET Framework compiler of Windows.
$probeDir = Join-Path $RunDir 'probe'
New-Item -ItemType Directory -Force -Path $probeDir | Out-Null
$probe = Join-Path $probeDir 'probe.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /optimize+ /target:exe "/out:$probe" (Join-Path $PSScriptRoot 'probe.cs')
if ($LASTEXITCODE -ne 0) {
    throw "csc failed with exit code $LASTEXITCODE"
}

# The harness. With -ReferencedAssemblies, Add-Type no longer references the
# .NET reference assemblies of pwsh by itself, so pass them along with the
# Windows Desktop assemblies it needs (WindowsBase replaces the facade of the
# same name).
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Windows.Forms, System.Drawing
$desktop = @(
    [System.Windows.Automation.AutomationElement]
    [System.Windows.Automation.ControlType]
    [System.Windows.Rect]
    [System.Windows.Forms.Clipboard]
    [System.Drawing.Bitmap]
) | ForEach-Object { $_.Assembly.Location }
# Newer .NET versions put parts of System.Drawing and Windows Forms into
# private assemblies, which the compiler needs to see as well.
$desktopDir = Split-Path -Parent ([System.Windows.Forms.Clipboard].Assembly.Location)
$desktop += 'System.Private.Windows.Core.dll', 'System.Private.Windows.GdiPlus.dll', 'System.Windows.Forms.Primitives.dll' |
    ForEach-Object { Join-Path $desktopDir $_ } | Where-Object { Test-Path $_ }
$desktop = $desktop | Sort-Object -Unique
$desktopNames = $desktop | ForEach-Object { [IO.Path]::GetFileName($_) }
$framework = Get-ChildItem -Path (Join-Path $PSHOME 'ref') -Filter *.dll | Where-Object Name -NotIn $desktopNames | ForEach-Object FullName
$references = @($framework) + @($desktop)
$sources = @('UiSmoke.cs') + @(Get-ChildItem -Path $PSScriptRoot -Filter '*Scenarios.cs' | Sort-Object Name | ForEach-Object Name) |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
Add-Type -Path $sources -ReferencedAssemblies $references -IgnoreWarnings

$summary = Join-Path $OutDir 'summary.md'
try {
    $failed = [UiSmoke.Runner]::Run($Build, $exe.FullName, $probe, $OutDir, $RunDir, $Only)
    Write-Host "$failed scenario(s) failed"
}
finally {
    if ($env:GITHUB_STEP_SUMMARY -and (Test-Path $summary)) {
        Get-Content -Raw -Path $summary | Add-Content -Path $env:GITHUB_STEP_SUMMARY
    }
}
exit 0
