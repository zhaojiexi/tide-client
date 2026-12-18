# Standalone OCR checks against entirely synthetic HUD crops. Requires Chinese Windows OCR.
$ErrorActionPreference='Stop'
$root=Split-Path -LiteralPath $PSScriptRoot
$out=(New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin\tests')).FullName
$exe=Join-Path $out 'HeldTooltip.exe'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options=@('/nologo','/platform:x64','/optimize+','/codepage:65001',"/out:$exe",
    '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.Runtime.dll','/reference:System.Runtime.WindowsRuntime.dll')
foreach ($name in @('Foundation','Globalization','Graphics','Media','Storage')) {
    $options += "/reference:$env:WINDIR\System32\WinMetadata\Windows.$name.winmd"
}
foreach ($name in @('HeldTooltipReader','HeldIconReader','TitleTemplates')) {
    $options += Join-Path $root "native\$name.cs"
}
& $compiler @options (Join-Path $PSScriptRoot 'held-tooltip.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $exe $root
exit $LASTEXITCODE
