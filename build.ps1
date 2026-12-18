[CmdletBinding()]
param(
    [string]$ContentRoot,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $ContentRoot) { $ContentRoot = $PSScriptRoot }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot 'bin' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION must contain major.minor.patch' }
$root = (Resolve-Path -LiteralPath $ContentRoot).Path.TrimEnd('\')
$buildRoot = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$stage = (New-Item -ItemType Directory -Path (Join-Path $buildRoot ([Guid]::NewGuid().ToString('N')))).FullName
$package = Join-Path $PSScriptRoot 'vendor\webview2.nupkg'
$sdkHash = 'CE932A5FC2E49A050839434EEC3D31F8FF0B7CB8E2FFCC79CB541B256F4B1F2B'
$appName = -join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)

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

try {
    if ((Get-TideFileDigest $package) -ne $sdkHash) {
        throw 'Unexpected WebView2 SDK package. Verify the SDK before updating the pinned SHA-256.'
    }
    $sdk = [System.IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($name in @('lib/net462/Microsoft.Web.WebView2.Core.dll',
                            'lib/net462/Microsoft.Web.WebView2.WinForms.dll',
                            'runtimes/win-x64/native/WebView2Loader.dll', 'LICENSE.txt', 'NOTICE.txt')) {
            $dest = Join-Path $stage ([System.IO.Path]::GetFileName($name))
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($sdk.GetEntry($name), $dest)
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
        Add-SiteFile (Join-Path $stage 'LICENSE.txt') 'LICENSES/WebView2/LICENSE.txt'
        Add-SiteFile (Join-Path $stage 'NOTICE.txt') 'LICENSES/WebView2/NOTICE.txt'
    } finally { $site.Dispose() }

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
        "/resource:$PSScriptRoot\native\update-key.xml,update-key.xml")
    foreach ($kind in @('Core','WinForms')) {
        $name = "Microsoft.Web.WebView2.$kind.dll"
        $compilerArgs += "/reference:$stage\$name"
        $compilerArgs += "/resource:$stage\$name,$name"
    }
    $icon = Join-Path $PSScriptRoot 'app.ico'
    if (Test-Path -LiteralPath $icon) { $compilerArgs += "/win32icon:$icon" }
    $compilerArgs += $info
    $compilerArgs += (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'native') -Filter '*.cs' -File).FullName
    & $compiler @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw "C# compilation failed ($LASTEXITCODE)." }
    $dest = Join-Path $buildRoot "$appName.exe"
    Copy-Item -LiteralPath $executable -Destination $dest -Force
    Get-Item -LiteralPath $dest | Select-Object FullName,Length
} finally {
    # This directory is unique to this build, never the caller's output directory.
    if ((Split-Path -LiteralPath $stage) -eq $buildRoot -and
        [System.IO.Path]::GetFileName($stage) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage -Force -Recurse
    }
}
