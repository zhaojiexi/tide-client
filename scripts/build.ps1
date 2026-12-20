[CmdletBinding()]
param(
    [string]$ContentRoot,
    [string]$OutputDirectory,
    [switch]$Desktop,
    [switch]$Launch
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = Split-Path -LiteralPath $PSScriptRoot
if ($Desktop -and $OutputDirectory) { throw '-Desktop and -OutputDirectory are mutually exclusive.' }
if (-not $ContentRoot) { $ContentRoot = $project }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $project 'bin' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$version = (Get-Content -LiteralPath (Join-Path $project 'VERSION') -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION must contain major.minor.patch' }
$root = (Resolve-Path -LiteralPath $ContentRoot).Path.TrimEnd('\')
$buildRoot = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$package = Join-Path $project 'vendor\webview2.nupkg'
$sdkHash = 'CE932A5FC2E49A050839434EEC3D31F8FF0B7CB8E2FFCC79CB541B256F4B1F2B'
$appName = -join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
$installRoot = if ($Desktop) { $project } else { $buildRoot }
$dest = Join-Path $installRoot "$appName.exe"
$stamp = Join-Path $buildRoot 'build-state.txt'
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId

function Assert-TideDestination {
    if (-not [IO.File]::Exists($dest)) { return }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($dest)
    if (-not $info.FileVersion) { throw "Cannot verify the existing executable version. Kept $dest" }
    $installed = [Version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
    if ($installed -gt [Version]"$version.0") {
        throw "Refusing to replace newer client $installed with $version. Kept $dest"
    }
}

function Get-TideFileDigest {
    param([string]$Path)
    $algorithm = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try { [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
    finally {
        $stream.Dispose()
        $algorithm.Dispose()
    }
}

function Add-SiteFile {
    param([string]$Path, [string]$Name)
    $entry = $site.CreateEntry($Name, [System.IO.Compression.CompressionLevel]::Optimal)
    # A rebuild with the same inputs can reuse the extracted site.
    $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $inputStream = [System.IO.File]::OpenRead($Path)
    $outputStream = $entry.Open()
    try { $inputStream.CopyTo($outputStream) }
    finally {
        $outputStream.Dispose()
        $inputStream.Dispose()
    }
}

function Get-TideWindows {
    Get-Process -Name $appName -ErrorAction SilentlyContinue | Where-Object {
        $_.SessionId -eq $session -and $_.Path -eq $dest -and -not $_.HasExited
    }
}

function Open-TideWindow {
    $existing = Get-TideWindows | Select-Object -First 1
    if ($existing) {
        if (-not ('TideBuild.Window' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace TideBuild {
    public static class Window {
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr window, int mode);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    }
}
'@
        }
        $existing.Refresh()
        $handle = $existing.MainWindowHandle
        if ($handle -ne [IntPtr]::Zero) {
            if ([TideBuild.Window]::IsIconic($handle)) { [void][TideBuild.Window]::ShowWindowAsync($handle, 9) }
            [void][TideBuild.Window]::SetForegroundWindow($handle)
        }
        if (-not $existing.HasExited) {
            Write-Output "Using existing client process $($existing.Id)."
            return
        }
    }
    $launched = Start-Process -FilePath $dest -WorkingDirectory $installRoot -WindowStyle Normal -PassThru
    Write-Output "Started client process $($launched.Id)."
}

# Desktop and release builds share the same cache and staging directory.
$lockHash = [Security.Cryptography.SHA256]::Create()
try { $key = [BitConverter]::ToString($lockHash.ComputeHash([Text.Encoding]::UTF8.GetBytes($stamp.ToUpperInvariant()))) }
finally { $lockHash.Dispose() }
$gate = [Threading.Mutex]::new($false, "Local\TideBuild-$key")
$held = $false
$stage = $null
try {
    try { $held = $gate.WaitOne(30000) }
    catch [Threading.AbandonedMutexException] { $held = $true }
    if (-not $held) { throw 'Another build is still running. Try again shortly.' }
    Assert-TideDestination
    $stage = (New-Item -ItemType Directory -Path (Join-Path $buildRoot ([Guid]::NewGuid().ToString('N')))).FullName
    if ((Get-TideFileDigest $package) -ne $sdkHash) {
        throw 'Unexpected WebView2 SDK package. Verify the SDK before updating the pinned SHA-256.'
    }
    $sdk = [System.IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($name in @('lib/net462/Microsoft.Web.WebView2.Core.dll',
                            'lib/net462/Microsoft.Web.WebView2.WinForms.dll',
                            'runtimes/win-x64/native/WebView2Loader.dll', 'LICENSE.txt', 'NOTICE.txt')) {
            $sdkFile = Join-Path $stage ([System.IO.Path]::GetFileName($name))
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($sdk.GetEntry($name), $sdkFile)
        }
    } finally { $sdk.Dispose() }

    $manifest = Get-Content -LiteralPath (Join-Path $root 'data\manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $data = Get-Item -LiteralPath (Join-Path $root 'data\stats.json')
    if ($manifest.schema -ne 1 -or $manifest.file -ne 'stats.json' -or
        $manifest.size -ne $data.Length -or $manifest.sha256 -ne (Get-TideFileDigest $data.FullName)) {
        throw 'Bundled stats.json does not match data/manifest.json.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $root 'www\index.html'))) { throw 'Missing www/index.html' }
    $archive = Join-Path $stage 'site.zip'
    $site = [System.IO.Compression.ZipFile]::Open($archive, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($folder in @('www', 'assets', 'LICENSES')) {
            $path = Join-Path $root $folder
            if (-not (Test-Path -LiteralPath $path)) { continue }
            foreach ($entry in (Get-ChildItem -LiteralPath $path -File -Recurse | Sort-Object FullName)) {
                Add-SiteFile $entry.FullName $entry.FullName.Substring($root.Length + 1).Replace('\','/')
            }
        }
        Add-SiteFile $data.FullName 'data/stats.json'
        Add-SiteFile (Join-Path $root 'data\manifest.json') 'data/manifest.json'
        $pentakill = Join-Path $root 'data\pentakill.json'
        if ([IO.File]::Exists($pentakill)) { Add-SiteFile $pentakill 'data/pentakill.json' }
        Add-SiteFile (Join-Path $stage 'LICENSE.txt') 'LICENSES/WebView2/LICENSE.txt'
        Add-SiteFile (Join-Path $stage 'NOTICE.txt') 'LICENSES/WebView2/NOTICE.txt'
    } finally { $site.Dispose() }

    $icon = Join-Path $project 'app.ico'
    $cosDomain = Join-Path $project 'cos-domain.txt'
    $hostName = (Get-Content -LiteralPath $cosDomain -Raw -Encoding UTF8).Trim()
    if ($hostName -cne 'disabled' -and ($hostName.Length -gt 128 -or
        $hostName -cnotmatch '^[a-z0-9][a-z0-9-]{0,49}-[0-9]{5,15}\.cos\.[a-z]{2}-[a-z0-9-]{2,32}\.myqcloud\.com$')) {
        throw 'cos-domain.txt requires a Tencent COS bucket host or disabled.'
    }
    # The former pick readers remain available only to standalone offline tests.
    $sources = (Get-ChildItem -LiteralPath (Join-Path $project 'native') -Filter '*.cs' -File |
        Where-Object { $_.Name -notin 'HeldIconReader.cs','HeldTooltipReader.cs','HeldTracker.cs','RecoveryHistory.cs' } |
        Sort-Object Name).FullName
    # Framework csc gives each EXE a new build ID. Compare actual build inputs instead.
    $parts = @($version, $sdkHash, (Get-TideFileDigest $archive), (Get-TideFileDigest $PSCommandPath),
        (Get-TideFileDigest (Join-Path $project 'native\update-key.xml')))
    if (Test-Path -LiteralPath $icon) { $parts += Get-TideFileDigest $icon }
    $parts += Get-TideFileDigest $cosDomain
    foreach ($source in $sources) { $parts += Get-TideFileDigest $source }
    $inputKey = $parts -join '|'
    if ($Launch -and [IO.File]::Exists($dest) -and [IO.File]::Exists($stamp)) {
        $previous = [IO.File]::ReadAllLines($stamp)
        if ($previous.Length -eq 2 -and $previous[0] -ceq $inputKey -and $previous[1] -ceq (Get-TideFileDigest $dest)) {
            Write-Output "Client: $dest"
            Open-TideWindow
            return
        }
    }
    $info = Join-Path $stage 'Version.cs'
    @"
using System.Reflection;
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: AssemblyInformationalVersion("$version")]
[assembly: AssemblyTitle("$appName")]
[assembly: AssemblyProduct("$appName")]
"@ | Set-Content -LiteralPath $info -Encoding UTF8
    $executable = Join-Path $stage "$appName.exe"
    $compilerArgs = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',
        "/out:$executable", '/reference:System.dll', '/reference:System.Core.dll',
        '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll',
        '/reference:System.IO.Compression.dll','/reference:System.IO.Compression.FileSystem.dll',
        '/reference:System.Net.Http.dll','/reference:System.Web.Extensions.dll',
        "/resource:$archive,site.zip", "/resource:$stage\WebView2Loader.dll,WebView2Loader.dll",
        "/resource:$project\native\update-key.xml,update-key.xml")
    $compilerArgs += '/reference:System.Runtime.dll'
    $compilerArgs += "/resource:$cosDomain,cos-domain.txt"
    $compilerArgs += '/reference:System.Runtime.WindowsRuntime.dll'
    foreach ($name in @('Foundation','Globalization','Graphics','Media','Storage')) {
        $compilerArgs += "/reference:$env:WINDIR\System32\WinMetadata\Windows.$name.winmd"
    }
    foreach ($kind in @('Core','WinForms')) {
        $name = "Microsoft.Web.WebView2.$kind.dll"
        $compilerArgs += "/reference:$stage\$name"
        $compilerArgs += "/resource:$stage\$name,$name"
    }
    if (Test-Path -LiteralPath $icon) { $compilerArgs += "/win32icon:$icon" }
    $compilerArgs += $info
    $compilerArgs += $sources
    & $compiler @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw "C# compilation failed ($LASTEXITCODE)." }
    $newHash = Get-TideFileDigest $executable
    Assert-TideDestination
    if ($Launch) {
        # Only ask the window using this exact output path to close, after compilation succeeds.
        foreach ($old in @(Get-TideWindows)) {
            if ($old.HasExited) { continue }
            if (-not $old.CloseMainWindow() -and -not $old.HasExited) {
                throw 'The previous client cannot be closed normally. Its executable was kept.'
            }
            if (-not $old.WaitForExit(10000)) { throw 'Client is still busy. Its executable was kept.' }
        }
    }
    if ([IO.File]::Exists($dest)) {
        for ($attempt = 0; $attempt -lt 12; $attempt++) {
            # A running client may have updated itself while the compiler was busy.
            Assert-TideDestination
            try {
                [IO.File]::Replace($executable, $dest, (Join-Path $stage 'previous.exe'))
                break
            } catch [IO.IOException] {
                if ($attempt -eq 11 -or -not [IO.File]::Exists($executable)) { throw }
                Start-Sleep -Milliseconds 175
            }
        }
    } else { [IO.File]::Move($executable, $dest) }
    [IO.File]::WriteAllLines($stamp, [string[]]@($inputKey, $newHash))
    Write-Output "Client: $dest"
    if ($Launch) { Open-TideWindow }
} finally {
    if ($held) { $gate.ReleaseMutex() }
    $gate.Dispose()
    # This directory is unique to this build, never the caller's output directory.
    if ($stage -and (Split-Path -LiteralPath $stage) -eq $buildRoot -and
        [System.IO.Path]::GetFileName($stage) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage -Force -Recurse
    }
}
