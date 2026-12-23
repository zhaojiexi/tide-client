# Optional local screenshots of the offers, never copied.
param([string]$DonationScreenshot,[string]$BrassScreenshot,[string]$PuristScreenshot,[string]$PrismaticScreenshot,
      [string]$OverflowScreenshot)
$ErrorActionPreference='Stop'
$root=Split-Path -LiteralPath $PSScriptRoot
$out=(New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin\tests')).FullName
$exe=Join-Path $out 'OfferIcons.exe'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options=@('/nologo','/platform:x64','/optimize+','/codepage:65001',"/out:$exe",
    '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.Runtime.dll','/reference:System.Runtime.WindowsRuntime.dll')
foreach($name in @('Foundation','Globalization','Graphics','Media','Storage')){
    $options+="/reference:$env:WINDIR\System32\WinMetadata\Windows.$name.winmd"
}
foreach($name in @('CardReader','OfferIconReader','TitleTemplates')){ $options+=Join-Path $root "native\$name.cs" }
& $compiler @options (Join-Path $PSScriptRoot 'offer-icons.cs')
if($LASTEXITCODE){exit $LASTEXITCODE}
$files=@()
foreach ($file in @($DonationScreenshot,$BrassScreenshot,$PuristScreenshot,$PrismaticScreenshot,$OverflowScreenshot)) {
    if ($file) { $files+=(Resolve-Path -LiteralPath $file).Path }
    else { $files+='-' }
}
& $exe $root @files
exit $LASTEXITCODE
