[CmdletBinding()]
param([switch]$Build, [switch]$Verify)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Build.IsPresent -eq $Verify.IsPresent) { throw 'Choose exactly one of -Build or -Verify.' }
if (-not [Environment]::Is64BitProcess) { throw 'Run in a 64-bit PowerShell process.' }
$root = Split-Path -LiteralPath $PSScriptRoot
$shell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'

function Invoke-TideCheckScript([string]$relativePath) {
    Write-Output "Running $relativePath"
    & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $root $relativePath)
    if ($LASTEXITCODE -ne 0) { throw "$relativePath failed (exit $LASTEXITCODE)." }
}

if ($Build) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $required = @((Join-Path $framework 'csc.exe'), (Join-Path $framework 'System.Runtime.WindowsRuntime.dll'))
    foreach ($name in 'Foundation','Globalization','Graphics','Media','Storage') {
        $required += Join-Path $env:WINDIR "System32\WinMetadata\Windows.$name.winmd"
    }
    foreach ($path in $required) {
        if (-not [IO.File]::Exists($path)) { throw "Missing Windows build prerequisite: $path" }
    }
    Invoke-TideCheckScript 'scripts\build.ps1'
    # No interactive desktop, WebView2 session or Chinese OCR language pack required.
    foreach ($test in 'best-cards','offer-header','panel-equipment','held-icon-delta','held-slots','lobby-bench','recovery-history') {
        Invoke-TideCheckScript "tests\$test.ps1"
    }
    Write-Output 'Build and offline checks passed.'
    return
}

# Use the same parser and embedded public key as the installed updater. The
# verifier runs in its own Windows PowerShell process without CI credentials.
$verifyPackage = {
    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Version Latest
    $root = (Get-Location).Path
    $version = [IO.File]::ReadAllText((Join-Path $root 'VERSION')).Trim()
    $name = -join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
    $exe = [IO.Path]::Combine($root, 'bin', $name + '.exe')
    $raw = [IO.File]::ReadAllBytes((Join-Path $root 'bin\tide-update.json'))
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
    $flags = [Reflection.BindingFlags]'Static,NonPublic,Public'
    $updater = $assembly.GetType('Tide.ReleaseUpdater', $true)
    $package = $updater.GetMethod('VerifyManifest', $flags).Invoke($null, (,$raw))
    $updater.GetMethod('VerifyFile', $flags).Invoke($null, @($exe, $package))
    if ($package.version -cne $version) { throw 'Signed version differs from VERSION.' }
    Write-Output ('Verified TideMayhem ' + $version + ' signature, size, SHA-256 and EXE version.')
}
$start = [Diagnostics.ProcessStartInfo]::new()
$start.FileName = $shell
$start.WorkingDirectory = $root
$start.UseShellExecute = $false
$start.Arguments = '-NoProfile -NonInteractive -Command "' + $verifyPackage.ToString() + '"'
$start.EnvironmentVariables.Clear()
foreach ($key in 'SystemRoot','WINDIR','TEMP','TMP','USERPROFILE','LOCALAPPDATA','APPDATA','ProgramFiles','ProgramData') {
    $value = [Environment]::GetEnvironmentVariable($key)
    if ($value) { $start.EnvironmentVariables[$key] = $value }
}
$child = [Diagnostics.Process]::Start($start)
try {
    $child.WaitForExit()
    if ($child.ExitCode -ne 0) { throw "Update verification failed (exit $($child.ExitCode))." }
} finally { $child.Dispose() }
