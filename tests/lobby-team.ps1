# Team portraits, independent of the game. Only read the local image when supplied.
param([string]$Screenshot)
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$out = (New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin\tests')).FullName
$exe = Join-Path $out 'LobbyTeam.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @('/nologo','/platform:x64','/optimize+','/codepage:65001',"/out:$exe",
    '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.Runtime.dll','/reference:System.Runtime.WindowsRuntime.dll')
foreach ($name in @('Foundation','Globalization','Graphics','Media','Storage')) {
    $options += "/reference:$env:WINDIR\System32\WinMetadata\Windows.$name.winmd"
}
& $compiler @options (Join-Path $root 'native\LobbyReader.cs') (Join-Path $root 'native\TitleTemplates.cs') (Join-Path $PSScriptRoot 'lobby-team.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$inputs = @($root)
if ($Screenshot) { $inputs += (Resolve-Path -LiteralPath $Screenshot).Path }
& $exe @inputs
exit $LASTEXITCODE
