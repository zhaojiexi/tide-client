# Offline team portraits and opening-choice OCR. All local screenshots are optional.
param([string]$Screenshot,[string]$TeamScreenshot,[string]$OpeningScreenshot,[string]$TwoCardScreenshot,[string]$TryndamereScreenshot,[string]$ZiggsScreenshot)
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$out = (New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin\tests')).FullName
$exe = Join-Path $out 'LobbyCards.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @('/nologo','/platform:x64','/optimize+','/codepage:65001',"/out:$exe",
    '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.Runtime.dll','/reference:System.Runtime.WindowsRuntime.dll')
foreach ($name in @('Foundation','Globalization','Graphics','Media','Storage')) {
    $options += "/reference:$env:WINDIR\System32\WinMetadata\Windows.$name.winmd"
}
& $compiler @options (Join-Path $root 'native\LobbyReader.cs') (Join-Path $root 'native\TitleTemplates.cs') (Join-Path $PSScriptRoot 'lobby-cards.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$inputs = @($root)
foreach ($path in @($Screenshot,$TeamScreenshot,$OpeningScreenshot,$TwoCardScreenshot,$TryndamereScreenshot,$ZiggsScreenshot)) {
    if ($path) { $inputs += (Resolve-Path -LiteralPath $path).Path }
    else { $inputs += '-' }
}
& $exe @inputs
exit $LASTEXITCODE
