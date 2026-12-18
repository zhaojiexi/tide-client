# Offline only. Use synthetic bitmaps and never save to the user's Pictures folder.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Drawing

function Assert-TideScreenshot([bool]$ok, [string]$message) {
    if (-not $ok) { throw "FAIL $message" }
}

function Assert-TidePng([string]$file, [Drawing.Color]$expected) {
    $png = [Drawing.Bitmap]::new($file)
    try {
        Assert-TideScreenshot ($png.RawFormat.Guid -eq [Drawing.Imaging.ImageFormat]::Png.Guid) 'PNG format'
        Assert-TideScreenshot ($png.Width -eq 7 -and $png.Height -eq 5) 'original dimensions'
        for ($y = 0; $y -lt $png.Height; $y++) {
            for ($x = 0; $x -lt $png.Width; $x++) {
                Assert-TideScreenshot ($png.GetPixel($x,$y).ToArgb() -eq $expected.ToArgb()) "pixel at $x,$y"
            }
        }
    } finally { $png.Dispose() }
}

$source = Join-Path (Split-Path -LiteralPath $PSScriptRoot) 'native\GameScreenshot.cs'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('tide-screenshot-' + [Guid]::NewGuid().ToString('N'))
$root = (New-Item -ItemType Directory -Path $temporary).FullName
$library = Join-Path $root 'GameScreenshot.dll'
$shots = [string](Join-Path $root 'screenshots')
try {
    & $compiler /nologo /target:library /codepage:65001 /reference:System.Drawing.dll "/out:$library" $source
    if ($LASTEXITCODE) { throw "Screenshot compilation failed ($LASTEXITCODE)." }
    $type = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($library)).GetType('Tide.GameScreenshot',$true)
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $pictures = [Environment]::GetFolderPath('MyPictures','DoNotVerify')
    $appName = -join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
    $default = $type.GetProperty('DirectoryPath',$flags).GetValue($null,$null)
    Assert-TideScreenshot ($default -eq [IO.Path]::Combine($pictures,$appName)) 'default Pictures directory'

    $save = $type.GetMethod('Save',$flags)
    $saveAt = $type.GetMethod('SaveAt',$flags)
    $image = [Drawing.Bitmap]::new(7,5)
    $ink = [Drawing.Graphics]::FromImage($image)
    try {
        $ink.Clear([Drawing.Color]::Teal)
        $file = $save.Invoke($null,@($image,$shots))
        Assert-TideScreenshot ([IO.Path]::GetDirectoryName($file) -eq $shots) 'full destination path'
        $prefix = -join [char[]](0x6E38,0x620F,0x622A,0x56FE)
        Assert-TideScreenshot ([IO.Path]::GetFileName($file) -cmatch "^${prefix}_\d{8}_\d{6}_\d{3}\.png$") 'timestamped name'
        Assert-TidePng $file ([Drawing.Color]::Teal)
        Write-Output 'PASS Pictures path, directory creation, timestamped name and lossless 7x5 PNG'

        # A fixed clock makes collisions deterministic even on a slow disk.
        $time = [DateTime]::new(2020,1,2,3,4,5,6)
        $first = $saveAt.Invoke($null,@($image,$shots,$time))
        $ink.Clear([Drawing.Color]::Coral)
        $second = $saveAt.Invoke($null,@($image,$shots,$time))
        $third = $saveAt.Invoke($null,@($image,$shots,$time))
        $stem = Join-Path $shots "${prefix}_20200102_030405_006"
        Assert-TideScreenshot ($first -eq "$stem.png" -and $second -eq "${stem}_1.png" -and $third -eq "${stem}_2.png") 'collision suffixes'
        Assert-TidePng $first ([Drawing.Color]::Teal)
        Assert-TidePng $second ([Drawing.Color]::Coral)
        Assert-TidePng $third ([Drawing.Color]::Coral)
        Write-Output 'PASS three saves at the same millisecond preserved the original and both later PNGs'

        $errorText = ''
        try { [void]$save.Invoke($null,@($image,$file)) }
        catch { $errorText = $_.Exception.ToString() }
        Assert-TideScreenshot ($errorText.Contains($file)) 'error identifies the unwritable destination'
        Assert-TidePng $file ([Drawing.Color]::Teal)
    } finally { $ink.Dispose(); $image.Dispose() }

    # Encoding a disposed image must leave neither a partial PNG nor a temp file.
    $failed = $false
    try { [void]$save.Invoke($null,@($image,$shots)) } catch { $failed = $true }
    Assert-TideScreenshot ($failed -and @(Get-ChildItem -LiteralPath $shots -File -Force).Count -eq 4) 'failed encode cleanup'
    Write-Output 'PASS write errors, intact existing file and failed encode cleanup'
} finally {
    if ([IO.Directory]::Exists($shots)) {
        foreach ($file in [IO.Directory]::GetFiles($shots)) { [IO.File]::Delete($file) }
        [IO.Directory]::Delete($shots,$false)
    }
    [IO.File]::Delete($library)
    [IO.Directory]::Delete($root,$false)
}
