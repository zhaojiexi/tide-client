# Offline, requires the Windows Simplified Chinese OCR language pack.
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$out = (New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin\tests')).FullName
$exe = Join-Path $out 'OfferSweep.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @('/nologo','/platform:x64','/optimize+','/codepage:65001','/main:OfferSweep',"/out:$exe",
    '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.Runtime.dll','/reference:System.Runtime.WindowsRuntime.dll')
foreach ($name in @('Foundation','Globalization','Graphics','Media','Storage')) {
    $options += "/reference:$env:WINDIR\System32\WinMetadata\Windows.$name.winmd"
}
foreach ($name in @('CardReader','OfferIconReader','TitleTemplates')) {
    $options += Join-Path $root "native\$name.cs"
}
& $compiler @options (Join-Path $PSScriptRoot 'offer-icons.cs') (Join-Path $PSScriptRoot 'offer-sweep.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $exe $root (Join-Path $out 'OfferSweep.csv')
exit $LASTEXITCODE
