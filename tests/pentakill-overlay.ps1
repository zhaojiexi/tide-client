# Windows PowerShell 5.1. Load the built EXE without running it or reading
# the user profile. Draw synthetic labels into memory at the real anchors.
param([string]$ExePath,[string]$PreviewPath)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression
$root=(Resolve-Path -LiteralPath (Split-Path -LiteralPath $PSScriptRoot)).Path
if (!$ExePath) {
    $appName=-join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
    $ExePath=Join-Path $root "bin\$appName.exe"
}
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ExePath).Path))
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$site=$app.GetType('Tide.Program').GetField('SiteDirectory',$static)
$data=$app.GetType('Tide.OverlayData')
$ctor=$data.GetConstructors($instance)[0]
$lookup=$data.GetMethod('PentakillCard',$instance)
$artType=$app.GetType('Tide.OverlayArt')
$badge=$artType.GetMethod('PentakillBadge',$instance)
$layout=$app.GetType('Tide.LabelLayout')
$reader=$app.GetType('Tide.CardReader')
function Assert-Pentakill([bool]$ok,[string]$message) {
    if (!$ok) { throw "FAIL $message" }
}

# When a supplemental snapshot is present, check the bundled bytes and
# exercise every published hero, including keys with no sample.
$actual=Join-Path $root 'data\pentakill.json'
if ([IO.File]::Exists($actual)) {
    $zip=[IO.Compression.ZipArchive]::new($app.GetManifestResourceStream('site.zip'))
    try {
        $entry=$zip.GetEntry('data/pentakill.json')
        Assert-Pentakill ($null -ne $entry) 'missing bundled Pentakill file'
        $stream=[IO.StreamReader]::new($entry.Open())
        try { $json=$stream.ReadToEnd() } finally { $stream.Dispose() }
        Assert-Pentakill ($json -ceq [IO.File]::ReadAllText($actual)) 'wrong bundled file'
    } finally { $zip.Dispose() }
    $site.SetValue($null,$root)
    $live=$ctor.Invoke(@([string](Join-Path $root 'data\stats.json')))
    $heroes=$data.GetField('Heroes',$instance).GetValue($live)
    $covered=0
    $rows=0
    foreach ($id in $heroes.Keys) {
        $prior=$rows
        foreach ($skill in @('3170','3171','3172','3173')) {
            if ($lookup.Invoke($live,@($id,$skill))) { ++$rows }
        }
        if ($prior -ne $rows) { ++$covered }
    }
    Write-Output "PASS bundle read, $covered/$($heroes.Count) heroes with $rows skill rates"
}

$temp=Join-Path $root ('bin\tests\pentakill-'+[Guid]::NewGuid().ToString('N'))
$directory=[IO.Directory]::CreateDirectory((Join-Path $temp 'data')).FullName
$file=Join-Path $directory 'pentakill.json'
$core=Join-Path $directory 'stats.json'
$source='{"schema":1,"patch":"16.24","region":"CN","seq":28,"heroes":{"517":{"3170":[0.459841,23021],"3171":[0.5,115000],"3172":[1,10000,false],"3173":[0.521253,894,true]},"157":{"3170":[0,12],"3171":[1.2,14],"3172":[0.1,0],"3173":[0.5,100,1]}}}'
function New-PentakillFixture([string]$embedded='null') {
    $doc='{"heroes":{"517":{"augments":{"3171":[[0.1,7]]}},"157":{}},"augments":{},"items":{},"date":"2026-12-17","patch":"16.24","matches":99,"pentakill":'+$embedded+'}'
    [IO.File]::WriteAllText($core,$doc)
    return $ctor.Invoke(@([string]$core))
}
try {
    $site.SetValue($null,$temp)
    foreach ($invalid in @($null,'{',$source.Replace('16.24','16.23'),$source.Replace('"seq":28','"seq":28,"level":1'),
        $source.Replace('CN','EUW'),$source.Replace('"schema":1','"schema":2'))) {
        if ($null -ne $invalid) { [IO.File]::WriteAllText($file,$invalid) }
        $stats=New-PentakillFixture
        Assert-Pentakill ($null -eq $lookup.Invoke($stats,@('517','3171'))) 'invalid, missing or incompatible supplement'
    }
    [IO.File]::WriteAllText($file,$source)
    $stats=New-PentakillFixture
    $w=$lookup.Invoke($stats,@('517','3171'))
    Assert-Pentakill ($w[0] -eq 0.5 -and $w[1] -eq 115000) 'W lookup used ordinary augment data'
    Assert-Pentakill ($lookup.Invoke($stats,@('157','3170'))[0] -eq 0) 'genuine zero rate'
    Assert-Pentakill ($null -eq $lookup.Invoke($stats,@('157','3171'))) 'invalid rate'
    Assert-Pentakill ($null -eq $lookup.Invoke($stats,@('157','3172'))) 'missing sample'
    Assert-Pentakill ($null -eq $lookup.Invoke($stats,@('157','3173'))) 'invalid low-sample flag'
    Assert-Pentakill ($lookup.Invoke($stats,@('517','3173'))[2] -eq $true) 'R low sample'
    Assert-Pentakill ($null -eq $lookup.Invoke($stats,@('unknown','3171'))) 'unknown hero'
    $next=$source.Replace('115000','115500')
    $refreshed=New-PentakillFixture ($next.Replace('"seq":28','"seq":29'))
    Assert-Pentakill ($lookup.Invoke($refreshed,@('517','3171'))[1] -eq 115500) 'embedded data precedence'
    $older=New-PentakillFixture ($next.Replace('"seq":28','"seq":27'))
    Assert-Pentakill ($lookup.Invoke($older,@('517','3171'))[1] -eq 115000) 'older cache does not replace newer bundled stats'
    $different=New-PentakillFixture ($next.Replace('16.24','16.23'))
    Assert-Pentakill ($lookup.Invoke($different,@('517','3171'))[1] -eq 115000) 'same-patch fallback'
    Write-Output 'PASS separate cohorts, missing samples, patch checks and embedded updates'
} finally {
    $site.SetValue($null,$root)
    [IO.File]::Delete($file)
    [IO.File]::Delete($core)
    [IO.Directory]::Delete($directory)
    [IO.Directory]::Delete($temp)
}

$art=$artType.GetConstructors($instance)[0].Invoke(@($stats))
try {
    foreach ($size in @([Drawing.Size]::new(720,480),[Drawing.Size]::new(1280,720),
        [Drawing.Size]::new(1920,1080),[Drawing.Size]::new(3440,1440),[Drawing.Size]::new(3840,2160))) {
        $screen=[Drawing.Rectangle]::new([Drawing.Point]::Empty,$size)
        $scale=$layout.GetMethod('Scale',$static).Invoke($null,@($size))
        $band=$reader.GetMethod('Band',$static).Invoke($null,@($size))
        foreach ($count in @(3,4)) {
            $anchors=$reader.GetMethod('Anchors',$static).Invoke($null,@($size,$count))
            $right=0
            for ($i=0;$i -lt $count;$i++) {
                $label=$badge.Invoke($art,@('517',[string](3170+$i),$scale,($i -eq 1)))
                try {
                    $point=$layout.GetMethod('AtCard',$static).Invoke($null,@($anchors[$i],$size,$label.Size))
                    $bounds=[Drawing.Rectangle]::new($point,$label.Size)
                    Assert-Pentakill ($screen.Contains($bounds) -and !$band.IntersectsWith($bounds) -and $bounds.Left -gt $right) "label overlap at $size"
                    $right=$bounds.Right
                } finally { $label.Dispose() }
            }
        }
    }
    Write-Output 'PASS 3 and 4 labels at five screen sizes, title strip clear'
    if ($PreviewPath) {
        $image=[Drawing.Bitmap]::new(765,166)
        $g=[Drawing.Graphics]::FromImage($image)
        try {
            $g.Clear([Drawing.Color]::FromArgb(31,45,68))
            foreach ($row in @(0,1)) {
                for ($i=0;$i -lt 3;$i++) {
                    $hero=if ($row -eq 0 -or $i -eq 2) { '517' } else { '157' }
                    $label=$badge.Invoke($art,@($hero,[string](3170+$i+$row),[single]1.15,($row -eq 0 -and $i -eq 1)))
                    try { $g.DrawImageUnscaled($label,(16+$i*255),(10+$row*80)) } finally { $label.Dispose() }
                }
            }
            $image.Save($PreviewPath,[Drawing.Imaging.ImageFormat]::Png)
        } finally { $g.Dispose(); $image.Dispose() }
    }
} finally { $art.Dispose() }
