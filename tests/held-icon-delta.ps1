# All inputs are synthetic HUD crops and the bundled icon atlas.
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$out = (New-Item -ItemType Directory -Force -Path (Join-Path $root 'bin\tests')).FullName
$exe = Join-Path $out 'HeldIconDelta.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$options = @('/nologo','/platform:x64','/optimize+','/codepage:65001',"/out:$exe",
    '/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll')
& $compiler @options (Join-Path $root 'native\HeldIconReader.cs') (Join-Path $root 'native\HeldTracker.cs') (Join-Path $PSScriptRoot 'held-icon-delta.cs')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $exe $root
exit $LASTEXITCODE
