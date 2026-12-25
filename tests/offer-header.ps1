# Windows PowerShell 5.1. Exercise the production drawing and layout code in
# memory without starting the application, capturing the screen or opening UI.
param([string]$ExePath)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Drawing
$root=(Resolve-Path -LiteralPath (Split-Path -LiteralPath $PSScriptRoot)).Path
if (!$ExePath) {
    $appName=-join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
    $ExePath=Join-Path $root "bin\$appName.exe"
}
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ExePath).Path))
$static=[Reflection.BindingFlags]'Static,NonPublic,Public'
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$app.GetType('Tide.Program').GetField('SiteDirectory',$static).SetValue($null,$root)
$stats=$app.GetType('Tide.OverlayData').GetConstructors($instance)[0].Invoke(@([string](Join-Path $root 'data\stats.json')))
$artType=$app.GetType('Tide.OverlayArt')
$layout=$app.GetType('Tide.LabelLayout')
$reader=$app.GetType('Tide.CardReader')
$header=$artType.GetMethod('OfferHeader',$instance)
$place=$layout.GetMethod('AtOfferHeader',$static)
if (!$header -or !$place) { throw 'Rebuild the client with offer header support before running this test.' }

function Assert-OfferHeader([bool]$ok,[string]$message) {
    if (!$ok) { throw "FAIL $message" }
}

$art=$artType.GetConstructors($instance)[0].Invoke(@($stats))
try {
    foreach ($size in @([Drawing.Size]::new(1280,720),[Drawing.Size]::new(1600,900),
        [Drawing.Size]::new(1920,1080),[Drawing.Size]::new(3440,1440),[Drawing.Size]::new(3840,2160))) {
        $screen=[Drawing.Rectangle]::new([Drawing.Point]::Empty,$size)
        $scale=$layout.GetMethod('Scale',$static).Invoke($null,@($size))
        $titles=$reader.GetMethod('Band',$static).Invoke($null,@($size))
        $icons=$reader.GetMethod('IconBand',$static).Invoke($null,@($size))
        # The 56px Pentakill badge extends higher than the ordinary 51px badge.
        $badge=$artType.GetMethod('PentakillBadge',$instance).Invoke($art,@('157','3171',$scale,$false))
        try { $badgeSize=$badge.Size } finally { $badge.Dispose() }

        $images=@()
        foreach ($variant in @(@('157',$false),@('157',$true),@('222',$false),@($null,$false))) {
            $tile=$header.Invoke($art,@($variant[0],$variant[1],$scale))
            $stream=[IO.MemoryStream]::new()
            try {
                $tileSize=$tile.Size
                $tile.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
                $pixels=[Convert]::ToBase64String($stream.ToArray())
                Assert-OfferHeader ($images -cnotcontains $pixels) "indistinguishable hero, lock or waiting state at $size"
                $images+=$pixels
            } finally { $stream.Dispose(); $tile.Dispose() }

            foreach ($count in @(3,4)) {
                $base=$reader.GetMethod('Anchors',$static).Invoke($null,@($size,$count))
                $shift=[int]($size.Height*0.04)
                foreach ($dx in @(0,$shift,(-$shift))) {
                    $anchors=[Drawing.Point[]]@(foreach ($p in $base) { [Drawing.Point]::new(($p.X+$dx),$p.Y) })
                    $point=$place.Invoke($null,@($anchors,$size,$tileSize))
                    $bounds=[Drawing.Rectangle]::new($point,$tileSize)
                    $where="$size, $count cards, offset $dx"
                    $center=($anchors[0].X+$anchors[-1].X)/2.0
                    Assert-OfferHeader ([Math]::Abs($bounds.Left+$bounds.Width/2.0-$center) -le 1) "header off center at $where"
                    Assert-OfferHeader ($screen.Contains($bounds)) "header off screen at $where"
                    Assert-OfferHeader (!$icons.IntersectsWith($bounds) -and !$titles.IntersectsWith($bounds)) "header over recognition area at $where"
                    foreach ($anchor in $anchors) {
                        $at=$layout.GetMethod('AtCard',$static).Invoke($null,@($anchor,$size,$badgeSize))
                        Assert-OfferHeader ($bounds.Bottom -le $at.Y) "header not above badge at $where"
                    }
                }
            }
        }
    }
    Write-Output 'PASS offer header hero, lock and waiting states, centered 3/4-card layouts and clear capture areas at five sizes'
} finally { $art.Dispose() }
