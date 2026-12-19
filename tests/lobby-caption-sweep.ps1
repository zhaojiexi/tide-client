# Offline. Alpha is the opacity of a black veil, from 0 (normal) to 255 (black).
# .\tests\lobby-caption-sweep.ps1 -Height 720,900,1080 -Alpha 0,150
# With powershell.exe -File, pass comma lists as single strings, e.g. -HeroIds '126,67,115'
param([string[]]$Height = '720', [string[]]$Alpha = '0', [string[]]$HeroIds = @())
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$out = (New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin\tests')).FullName
$exe = Join-Path $out 'LobbyCaptionSweep.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @('/nologo','/platform:x64','/optimize+','/codepage:65001',"/out:$exe",
    '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.Runtime.dll','/reference:System.Runtime.WindowsRuntime.dll')
foreach ($name in @('Foundation','Globalization','Graphics','Media','Storage')) {
    $options += "/reference:$env:WINDIR\System32\WinMetadata\Windows.$name.winmd"
}
& $compiler @options (Join-Path $root 'native\LobbyReader.cs') (Join-Path $root 'native\TitleTemplates.cs') (Join-Path $PSScriptRoot 'lobby-caption-sweep.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$inputs = @($root, ($Height -join ','), ($Alpha -join ','))
if ($HeroIds.Count) { $inputs += ($HeroIds -join ',') }
& $exe @inputs
exit $LASTEXITCODE
