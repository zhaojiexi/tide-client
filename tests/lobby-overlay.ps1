# Run with Windows PowerShell 5.1 after building the client. The preview form
# stays hidden. All mouse events are synthetic and go directly to this form.
param([string]$ExePath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$root = (Resolve-Path -LiteralPath (Split-Path -LiteralPath $PSScriptRoot)).Path
if (-not $ExePath) {
    $appName = -join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
    $ExePath = Join-Path $root "bin\$appName.exe"
}
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ExePath).Path))
$static = [Reflection.BindingFlags]'Static,Public,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$assembly.GetType('Tide.Program').GetField('SiteDirectory',$static).SetValue($null,[string]$root)
$layout = $assembly.GetType('Tide.LabelLayout')
$previewType = $assembly.GetType('Tide.OverlayPreview')
$options = [Activator]::CreateInstance($assembly.GetType('Tide.OverlayOptions'),$true)
$options.hero = '157'
$options.enabled = $true
$options.panel = $true
$options.bench = $true
$options.held = [string[]]@()
$stats = $assembly.GetType('Tide.OverlayData').GetConstructors($instance)[0].Invoke(
    @([string](Join-Path $root 'data\stats.json')))
$scaleFor = $layout.GetMethod('Scale',$static)
$cornerFor = $layout.GetMethod('Corner',$static)
$buttonFor = $layout.GetMethod('RescanAt',$static)
$mainFor = $layout.GetMethod('MainAt',$static)
$boundsFor = $layout.GetMethod('PanelBounds',$static)
$actionFor = $layout.GetMethod('ActionFor',$static)
if (-not ($buttonFor -and $mainFor -and $boundsFor -and $actionFor)) {
    throw 'Build the client with lobby overlay support before running this test.'
}

function Assert-TideOverlay([bool]$Valid,[string]$Message) {
    if (-not $Valid) { throw "FAIL $Message" }
}

# A missing champion needs a hero scan even with card labels turned off.
foreach ($cards in @($false,$true)) {
    $options.cards = $cards
    foreach ($lobby in @($false,$true)) {
        foreach ($waiting in @($false,$true)) {
            $expected = if ($lobby -or $waiting) { 'Hero' } elseif ($cards) { 'Cards' } else { 'None' }
            $actual = $actionFor.Invoke($null,@($lobby,$waiting,$options))
            Assert-TideOverlay ($actual.ToString() -eq $expected) "action lobby=$lobby waiting=$waiting cards=$cards"
        }
    }
    $options.manual = $true
    $locked = $actionFor.Invoke($null,@($true,$false,$options))
    Assert-TideOverlay ($locked.ToString() -eq 'None') 'manual lobby lock prevents hero rescan'
    $options.manual = $false
}
Write-Output 'PASS hero and card actions are independent'

# Exercise minimum client dimensions, common aspect ratios and the scale cap.
foreach ($size in @([Drawing.Size]::new(720,480),[Drawing.Size]::new(1280,720),
                    [Drawing.Size]::new(1920,1080),[Drawing.Size]::new(3440,1440),
                    [Drawing.Size]::new(3840,2160))) {
    $screen = [Drawing.Rectangle]::new([Drawing.Point]::Empty,$size)
    $scale = [single]$scaleFor.Invoke($null,@($size))
    foreach ($dockLeft in @($false,$true)) {
        $corner = $cornerFor.Invoke($null,@($size,$scale,$dockLeft))
        Assert-TideOverlay (($corner.X -lt $size.Width/2) -eq $dockLeft) "dock on wrong edge at $size"
        foreach ($waiting in @($false,$true)) {
            $button = $buttonFor.Invoke($null,@($size,$scale,$waiting,$false,$dockLeft))
            $lobbyButton = $buttonFor.Invoke($null,@($size,$scale,$waiting,$true,$dockLeft))
            $main = $mainFor.Invoke($null,@($size,$scale,$waiting,$dockLeft))
            $side = [int][Math]::Ceiling(50*$scale)
            $hot = [Drawing.Rectangle]::new($corner,[Drawing.Size]::new($side,$side))
            Assert-TideOverlay (!$hot.IntersectsWith($button)) 'hovering the dock must not put the button under the pointer'
            Assert-TideOverlay (!$hot.IntersectsWith($main) -and !$button.IntersectsWith($main)) "main button overlaps another control at $size waiting=$waiting"
            $bodyHeight=if($waiting){96}else{511}
            $panel = $boundsFor.Invoke($null,@($size,$scale,$waiting,$bodyHeight,$dockLeft))
            $lobbyPanel = $boundsFor.Invoke($null,@($size,$scale,$waiting,$bodyHeight,$dockLeft))
            Assert-TideOverlay ($screen.Contains($lobbyPanel) -and $lobbyPanel.Contains($lobbyButton)) "lobby control off screen at $size"
            if (!$waiting) {
                Assert-TideOverlay ($button.Top -eq $main.Top -and $button.Right -lt $main.Left) "game actions must share one row at $size"
                Assert-TideOverlay ($lobbyButton.Equals($main)) "lobby rescan must align with the game action row at $size"
            }
            Assert-TideOverlay ($screen.Contains($panel) -and $panel.Contains($hot)) "panel off screen at $size waiting=$waiting"
            Assert-TideOverlay ($panel.Contains($button) -and $button.Width -gt 0 -and $button.Height -gt 0) "button outside panel at $size waiting=$waiting"
            Assert-TideOverlay ($panel.Contains($main) -and $button.Size.Equals($main.Size)) "main button outside panel or wrong size at $size waiting=$waiting"
        }
    }
}
Write-Output 'PASS left and right waiting and full panel hit areas at five resolutions'

# Check every bundled hero, including missing rows and the 3-row limit.
$destiny = $stats.GetType().GetMethod('DestinyItems',$instance)
$heroes = $stats.GetType().GetField('Heroes',$instance).GetValue($stats)
$artType = $assembly.GetType('Tide.OverlayArt')
$art = $artType.GetConstructors($instance)[0].Invoke(@($stats))
$panelScaleFor = $layout.GetMethod('PanelScale',$static)
$heightFor = $artType.GetMethod('PanelHeight',$instance)
$maxHeight = 0
try {
    # Feedback extends toward the center. Sample inside the artwork, away from antialiased edges.
    $renderDock = $artType.GetMethod('Dock',$instance)
    foreach ($dockLeft in @($false,$true)) {
        foreach ($feedback in @($null,'Scanning')) {
            $dock = $renderDock.Invoke($art,@([single]1,$dockLeft,$feedback))
            try {
                $x = if ($dockLeft) { 0 } else { $dock.Width - 50 }
                Assert-TideOverlay ($dock.Height -eq 50 -and ($dock.Width -gt 50) -eq [bool]$feedback) 'dock and scan feedback geometry'
                if ($feedback) { Assert-TideOverlay ($dock.GetPixel(($dock.Width-12-$x),25).A -gt 200) 'scan feedback missing beside icon' }
                $dot = $dock.GetPixel(($x+42),42)
                Assert-TideOverlay ($dot.A -gt 220 -and $dot.G -gt 200 -and $dot.R -lt 160) 'dock status dot missing'
                $fur = $dock.GetPixel(($x+25),30)
                Assert-TideOverlay ($dock.GetPixel(($x+25),5).A -lt 10) 'expected transparency between antlers'
                Assert-TideOverlay ($fur.A -gt 220 -and $fur.R -gt 220 -and $fur.G -gt 160 -and $fur.B -lt 130) 'expected yellow fawn'
            } finally { $dock.Dispose() }
        }
    }
    Write-Output 'PASS transparent yellow fawn, status dot and scan feedback'

    # Compare the actual rendered content through the skill row on Kayle.
    # Only the bottom actions should differ between lobby and game.
    $renderPanel = $artType.GetMethod('Panel',$instance)
    $toolsY = $artType.GetField('GameToolsY',$static).GetRawConstantValue()
    $reference = $null
    foreach ($lobby in @($false,$true)) {
        $image = $renderPanel.Invoke($art,@('10',$options,[single]1,$lobby,$null))
        try {
            Assert-TideOverlay ($image.Height -eq 511) 'hero actions must sit directly above the footer'
            $region = [Drawing.Rectangle]::new(0,0,$image.Width,$toolsY)
            $crop = $image.Clone($region,$image.PixelFormat)
            $stream = [IO.MemoryStream]::new()
            try {
                $crop.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
                $pixels = [Convert]::ToBase64String($stream.ToArray())
                if ($lobby) { Assert-TideOverlay ($pixels -ceq $reference) 'lobby and game equipment, starter and skill rows differ' }
                else { $reference = $pixels }
            } finally { $stream.Dispose(); $crop.Dispose() }
        } finally { $image.Dispose() }
    }
    Write-Output 'PASS compact lobby panel matches game through the skill row'

    $teamSlot = $assembly.GetType('Tide.LobbyReader').GetMethod('TeamSlot',$static)
    $atSlot = $layout.GetMethod('AtSlot',$static)
    $teamBadge = $artType.GetMethod('TeamBadge',$instance)
    foreach ($size in @([Drawing.Size]::new(720,480),[Drawing.Size]::new(1067,600),
                        [Drawing.Size]::new(1280,720),[Drawing.Size]::new(1366,768),
                        [Drawing.Size]::new(1920,1080),[Drawing.Size]::new(3440,1440),
                        [Drawing.Size]::new(3840,2160))) {
        $screen = [Drawing.Rectangle]::new([Drawing.Point]::Empty,$size)
        $bottom = 0
        $badge = $teamBadge.Invoke($art,@('157',$size))
        try {
            for ($row=0; $row -lt 5; $row++) {
                $face = $teamSlot.Invoke($null,@($size,$row))
                $point = $atSlot.Invoke($null,@($face,$size,$badge.Size,$false))
                $tag = [Drawing.Rectangle]::new($point,$badge.Size)
                Assert-TideOverlay ($screen.Contains($tag) -and $tag.Top -ge $face.Bottom -and $bottom -le $face.Top) "team label overlaps portrait or leaves screen at $size row $row"
                Assert-TideOverlay ($tag.Left -ge $face.Left -and $tag.Right -le $face.Right) "team label overlaps spell or name at $size row $row"
                $bottom = $tag.Bottom
            }
        } finally { $badge.Dispose() }
    }
    Write-Output 'PASS five team labels clear neighboring portraits at seven resolutions'

    $options.held = [string[]]@('3081','2','3','4','5','6')
    foreach ($id in $heroes.Keys) {
        Assert-TideOverlay ($heightFor.Invoke($art,@($id,$options,$true)) -eq 511) "lobby must not reserve room for augments on hero $id"
        $records = $heroes[$id]['destinyItems']
        $rows = $destiny.Invoke($stats,@($id))
        Assert-TideOverlay ($rows.Length -eq [Math]::Min(3,$records.Length)) "wrong destiny item count for $id"
        $sorted = @($records | Sort-Object -Property @{Expression={$_[1]};Descending=$true},@{Expression={$_[2]};Descending=$true},@{Expression={$_[0]}})
        for ($i=0;$i -lt $rows.Length;$i++) {
            Assert-TideOverlay (($rows[$i] -join ',') -eq ($sorted[$i] -join ',')) "wrong item, win rate or games for hero $id"
        }
        $height = $heightFor.Invoke($art,@($id,$options,$false))
        Assert-TideOverlay ($height -eq (511+78+40+27*[Math]::Max(1,$rows.Length))) "missing or clipped destiny rows for $id"
        $maxHeight = [Math]::Max($maxHeight,$height)
    }
    foreach ($size in @([Drawing.Size]::new(720,480),[Drawing.Size]::new(1280,720),
                       [Drawing.Size]::new(1920,1080),[Drawing.Size]::new(3440,1440),
                       [Drawing.Size]::new(3840,2160))) {
        $screen = [Drawing.Rectangle]::new([Drawing.Point]::Empty,$size)
        $scale = $panelScaleFor.Invoke($null,@($size,$maxHeight))
        foreach ($dockLeft in @($false,$true)) {
            $bounds = $boundsFor.Invoke($null,@($size,$scale,$false,$maxHeight,$dockLeft))
            $button = $buttonFor.Invoke($null,@($size,$scale,$false,$false,$dockLeft))
            $main = $mainFor.Invoke($null,@($size,$scale,$false,$dockLeft))
            Assert-TideOverlay ($screen.Contains($bounds) -and $bounds.Contains($button) -and $bounds.Contains($main)) "six-held destiny panel at $size"
        }
    }
    Write-Output "PASS destiny items for $($heroes.Count) heroes and full panel fit at five resolutions"
} finally {
    $options.held = [string[]]@()
    $art.Dispose()
}

function Send-TidePreviewMouse($Form,[string]$Method,[int]$X,[int]$Y,[Windows.Forms.MouseButtons]$Button) {
    # Preview coordinates include a 54-pixel tab bar above the simulated game.
    $eventArgs = [Windows.Forms.MouseEventArgs]::new($Button,1,$X,($Y+54),0)
    $previewType.GetMethod($Method,$instance).Invoke($Form,@($eventArgs))
}

function Assert-TideCollapsedDock($Form,[int]$Page,$Corner,[single]$Scale) {
    # Draw the collapsed preview off-screen without changing its hover state.
    $frame = [Drawing.Bitmap]::new($Form.ClientSize.Width,$Form.ClientSize.Height)
    $g = [Drawing.Graphics]::FromImage($frame)
    try {
        $previewType.GetMethod('Draw',$instance).Invoke($Form,@($g,$frame.Size,$Page,$false))
        $fur = $frame.GetPixel(($Corner.X + [int](25*$Scale)),(54 + $Corner.Y + [int](30*$Scale)))
        Assert-TideOverlay ($fur.R -gt 220 -and $fur.G -gt 160 -and $fur.B -lt 130) "missing yellow fawn in collapsed preview $Page"
    } finally { $g.Dispose(); $frame.Dispose() }
}

function Test-TidePreview([string]$Mode,[bool]$Cards) {
    $options.cards = $Cards
    $form = $previewType.GetConstructors($instance)[0].Invoke(@($stats,$options,$Mode))
    try {
        $form.ClientSize = [Drawing.Size]::new(1280,774)
        $size = [Drawing.Size]::new($form.ClientSize.Width,($form.ClientSize.Height-54))
        $scale = [single]$scaleFor.Invoke($null,@($size))
        $corner = $cornerFor.Invoke($null,@($size,$scale,$options.dockLeft))
        $lobby = $Mode -eq 'lobby'
        $page = $previewType.GetField('page',$instance)
        $open = $previewType.GetField('open',$instance)
        $confirmed = $previewType.GetField('lobbyConfirmed',$instance)
        $initialPage = if ($lobby) { 0 } else { 1 }
        Assert-TideOverlay ($page.GetValue($form) -eq $initialPage) "initial page $Mode"
        if ($lobby) {
            Assert-TideOverlay (!$confirmed.GetValue($form) -and !$open.GetValue($form)) 'lobby starts collapsed without a champion'
        }
        Assert-TideCollapsedDock $form $initialPage $corner $scale
        Send-TidePreviewMouse $form OnMouseMove ($corner.X+12) ($corner.Y+12) None
        Assert-TideOverlay ($open.GetValue($form)) "hover opens $Mode"
        $button = $buttonFor.Invoke($null,@($size,$scale,$lobby,$lobby,$options.dockLeft))
        $x = $button.X + [int]($button.Width/2)
        $y = $button.Y + [int]($button.Height/2)
        Send-TidePreviewMouse $form OnMouseMove $x $y None
        Send-TidePreviewMouse $form OnMouseDown $x $y Right
        Assert-TideOverlay ($page.GetValue($form) -eq $initialPage -and (!$lobby -or !$confirmed.GetValue($form))) 'right click is ignored'
        Send-TidePreviewMouse $form OnMouseDown $x $y Left
        if ($lobby) {
            Assert-TideOverlay ($confirmed.GetValue($form) -and $page.GetValue($form) -eq 0) 'hero rescan confirms in place'
            Assert-TideCollapsedDock $form 0 $corner $scale
        } elseif ($Cards) {
            Assert-TideOverlay ($page.GetValue($form) -eq 2) 'card rescan opens card preview'
            Assert-TideCollapsedDock $form 2 $corner $scale
        } else {
            Assert-TideOverlay ($page.GetValue($form) -eq 1) 'card rescan disabled'
        }
        Assert-TideOverlay (!$form.Visible) 'preview must remain hidden'
        if (!$lobby -and !$Cards) {
            $main = $mainFor.Invoke($null,@($size,$scale,$false,$options.dockLeft))
            Send-TidePreviewMouse $form OnMouseDown ($main.X+5) ($main.Y+5) Right
            Assert-TideOverlay (!$form.IsDisposed) 'main button ignores right click'
            Send-TidePreviewMouse $form OnMouseDown ($main.X+5) ($main.Y+5) Left
            Assert-TideOverlay $form.IsDisposed 'main button closes the preview with card labels off'
        }
        Write-Output "PASS $Mode preview with cards=$Cards dockLeft=$($options.dockLeft)"
    } finally { $form.Dispose() }
}

foreach ($cards in @($false,$true)) {
    foreach ($left in @($false,$true)) {
        $options.dockLeft=$left
        Test-TidePreview lobby $cards
        Test-TidePreview panel $cards
    }
}

# Feed the same samples that a finished screen read would produce. No timer,
# foreground-window check, game process, or screen capture is started here.
$layerType=$assembly.GetType('Tide.GameOverlay')
$notify=[Action[string,string,bool]]{ param($status,$hero,$reset) }
$layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$notify))
try {
    $start=$layerType.GetMethod('BeginHeroRefresh',$instance)
    $sample=$layerType.GetMethod('AcceptHeroSample',$instance)
    $shown=$layerType.GetProperty('PanelHero',$instance)
    $left=$layerType.GetField('heroRemaining',$instance)
    $kind=$layerType.GetField('kind',$instance)
    $kind.SetValue($layer,1)
    $layerType.GetField('inLobby',$instance).SetValue($layer,$true)
    $layerType.GetField('opt',$instance).SetValue($layer,$options)
    $options.held=[string[]]@('321')
    $start.Invoke($layer,$null)
    $sample.Invoke($layer,@('157'))
    Assert-TideOverlay ($null -eq $shown.GetValue($layer)) 'do not accept a single observation'
    $sample.Invoke($layer,@('21'))
    Assert-TideOverlay ($null -eq $shown.GetValue($layer)) 'do not accept two different observations'
    $sample.Invoke($layer,@('21'))
    Assert-TideOverlay ($shown.GetValue($layer) -eq '21' -and $left.GetValue($layer) -eq 0) 'confirm the same hero twice'
    $start.Invoke($layer,$null)
    $sample.Invoke($layer,@('157'))
    $sample.Invoke($layer,@('157'))
    Assert-TideOverlay ($shown.GetValue($layer) -eq '157') 'a subsequent swap replaces the previous hero'
    $start.Invoke($layer,$null)
    for ($i=0;$i -lt 4;$i++) { $sample.Invoke($layer,(,$null)) }
    Assert-TideOverlay ($null -eq $shown.GetValue($layer) -and $left.GetValue($layer) -eq 0) 'failed lobby retry is bounded and returns to waiting'
    $kind.SetValue($layer,2)
    Assert-TideOverlay ($null -eq $shown.GetValue($layer)) 'a failed retry must not carry a stale champion into the game'
    $start.Invoke($layer,$null)
    $sample.Invoke($layer,@('22'))
    $sample.Invoke($layer,@('22'))
    Assert-TideOverlay ($shown.GetValue($layer) -eq '22' -and $layerType.GetField('hudConfirmed',$instance).GetValue($layer)) 'in-game player confirmation'
    Assert-TideOverlay ($options.held.Count -eq 1 -and $options.held[0] -eq '321') 'hero retries kept held augments'
    $start.Invoke($layer,$null)
    $layerType.GetMethod('ClearLabels',$instance).Invoke($layer,$null)
    Assert-TideOverlay ($left.GetValue($layer) -eq 0) 'leaving the window cancels hero retry'
    Write-Output 'PASS live hero confirmation, swaps, failed scans, cancellation and held records'

    $track=$layerType.GetMethod('Track',$instance)
    $visible=$layerType.GetField('visible',$instance)
    $initial=[string[]]@('1001','3132','3081')
    $partial=[string[]]@('1001','','')
    $final=[string[]]@('1001','2005','2115')
    $track.Invoke($layer,(,$partial))
    Assert-TideOverlay ($visible.GetValue($layer).Length -eq 0) 'one title cannot start an offer'
    $track.Invoke($layer,(,$initial))
    $track.Invoke($layer,(,$initial))
    $track.Invoke($layer,(,$partial))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,,') 'only the stable card remains during a reroll'
    $track.Invoke($layer,(,$final))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,,') 'new cards still need two observations'
    $track.Invoke($layer,(,$final))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,2005,2115') 'two rerolls keep the left badge'
    $track.Invoke($layer,(,[string[]]@()))
    $track.Invoke($layer,(,[string[]]@()))
    Assert-TideOverlay ($visible.GetValue($layer).Length -eq 0) 'closed offers clear all badges'
    Write-Output 'PASS stable label through partial reroll, confirmation and close'

    $accept=$layerType.GetMethod('AcceptOffer',$instance)
    $base=$layerType.GetField('baselineIds',$instance)
    $base.SetValue($layer,$initial)
    $skills=[string[]]@('3170','3171','3172')
    $accept.Invoke($layer,(,$skills))
    Assert-TideOverlay ($null -eq $base.GetValue($layer) -and !($visible.GetValue($layer) -join '')) 'map skill invalidates ordinary baseline and needs two frames'
    $accept.Invoke($layer,(,$skills))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '3170,3171,3172') 'show three confirmed map choices'
    $accept.Invoke($layer,(,$final))
    $accept.Invoke($layer,(,$final))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,2005,2115' -and ($options.held -join ',') -eq '321') 'switch pools without changing held augments'
    Write-Output 'PASS map cards and normal offers remain independent'
} finally { $layer.Dispose() }

# Use synthetic window identities and an isolated cache. Do not query a game
# process, capture pixels or load the real application profile.
$sessionType=$assembly.GetType('Tide.SessionHero')
$sessionCtor=$sessionType.GetConstructors($instance)[0]
$readHero=$sessionType.GetMethod('Read',$instance)
$beginGame=$layerType.GetMethod('BeginGame',$instance)
$endGame=$layerType.GetMethod('EndGame',$instance)
$hudConfirmed=$layerType.GetField('hudConfirmed',$instance)
$folder=[string](Join-Path $root ('bin\tests\session-'+[Guid]::NewGuid().ToString('N')))
$handle=[IntPtr]12345
$messages=[Collections.Generic.List[string]]::new()
$post=[Action[string,string,bool]]{param($status,$hero,$reset) if ($hero) { $messages.Add($hero) }}
$heldMessages=[Collections.Generic.List[string]]::new()
$onHeld={param($hero,$ids,$revision) $heldMessages.Add("$hero/$revision/"+($ids -join ',')) } -as $layerType.GetField('HeldConfirmed',$instance).FieldType
$configure=$layerType.GetMethod('Configure',$instance)
$savedHeld=$sessionType.GetProperty('Held',$instance)
function Send-TideSession([string]$Champion,[int]$Revision,[int]$Game,[string[]]$Ids=@(),[bool]$Lock=$false) {
    $settings=[Activator]::CreateInstance($assembly.GetType('Tide.OverlayOptions'),$true)
    $settings.hero=$Champion
    $settings.enabled=$settings.panel=$settings.cards=$true
    $settings.manual=$Lock
    $settings.held=$Ids
    $settings.sessionRevision=$Revision
    $settings.gameRevision=$Game
    $configure.Invoke($layer,@($settings))
    $layerType.GetField('timer',$instance).GetValue($layer).Stop()
}
$null=[IO.Directory]::CreateDirectory($folder)
try {
    $session=$sessionCtor.Invoke(@($folder,$handle,123,[long]456))
    $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
    try {
        $kind.SetValue($layer,2)
        $beginGame.Invoke($layer,@($handle,[long]100,$session))
        Assert-TideOverlay ($null -eq $shown.GetValue($layer) -and !$messages.Count) 'cold start ignores the browsed champion'
        $sample.Invoke($layer,@('21'))
        Assert-TideOverlay ($null -eq $readHero.Invoke($session,$null)) 'one sample cannot be persisted'
        $sample.Invoke($layer,@('21'))
        Send-TideSession '21' 2 1
        Send-TideSession '21' 5 1 @('3078','3262','3081')
        Send-TideSession '21' 6 1 @('3078','3262')
    } finally { $layer.Dispose() }
    Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21') 'closing the assistant preserves the confirmed hero'
    Assert-TideOverlay (($savedHeld.GetValue($session) -join ',') -eq '3078,3262') 'persist only the confirmed, non-removed picks in order'
    foreach ($other in @(
        $sessionCtor.Invoke(@($folder,[IntPtr]12346,123,[long]456)),
        $sessionCtor.Invoke(@($folder,$handle,124,[long]456)),
        $sessionCtor.Invoke(@($folder,$handle,123,[long]457)),
        $sessionCtor.Invoke(@($folder,$handle,123,[long]0))
    )) {
        Assert-TideOverlay ($null -eq $readHero.Invoke($other,$null)) 'reject a different game or incomplete identity'
        Assert-TideOverlay (!$savedHeld.GetValue($other).Length) 'a different game must not receive picks'
    }
    $messages.Clear()
    $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
    try {
        $kind.SetValue($layer,2)
        $layerType.GetField('HeldConfirmed',$instance).SetValue($layer,$onHeld)
        $restored=$sessionCtor.Invoke(@($folder,$handle,123,[long]456))
        $beginGame.Invoke($layer,@($handle,[long]100,$restored))
        Assert-TideOverlay ($shown.GetValue($layer) -eq '21' -and $messages.Count -eq 1 -and $messages[0] -eq '21') 'relaunch immediately syncs the confirmed champion'
        Assert-TideOverlay (!$hudConfirmed.GetValue($layer)) 'keep verifying a restored portrait'
        Send-TideSession '21' 0 0
        Assert-TideOverlay (!$heldMessages.Count) 'do not transmit picks before the WebView acknowledges this game'
        Send-TideSession '21' 1 1
        Send-TideSession '21' 1 1
        Assert-TideOverlay ($heldMessages.Count -eq 1 -and $heldMessages[0] -eq '21/1/3078,3262') 'restore once at the acknowledged revision'
        Send-TideSession '21' 3 1 @('3078','3262')
        Send-TideSession '21' 4 1 @('3262')
        Send-TideSession '21' 3 1 @('3078','3262')
        $record=$layerType.GetMethod('RecordHeld',$instance)
        $record.Invoke($layer,@([string[]]@('3078','3081'),[long]1000))
        Assert-TideOverlay ($heldMessages.Count -eq 1) 'manual removals before and after restart block automatic re-addition'
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21' -and ($savedHeld.GetValue($session) -join ',') -eq '3262') 'ignore late, stale WebView snapshots after manual removal'
        Send-TideSession '21' 5 2
        $record.Invoke($layer,@([string[]]@('3078','3262','3081'),[long]1100))
        Assert-TideOverlay ($heldMessages.Count -eq 1 -and $readHero.Invoke($session,$null) -eq '21' -and !$savedHeld.GetValue($session).Length) 'reset removes picks and prevents a HUD re-add'
        $confirm=$layerType.GetMethod('ConfirmSlots',$instance)
        $row=[string[]]@('3170','1063','3081','','','')
        $confirm.Invoke($layer,@($row,[long]2000))
        $confirm.Invoke($layer,@([string[]]@('3170','','3081','1063','',''),[long]2500))
        Assert-TideOverlay ($heldMessages.Count -eq 1) 'reject a moved glyph, a map skill and a removed pick'
        $confirm.Invoke($layer,@($row,[long]12000))
        $confirm.Invoke($layer,@($row,[long]15000))
        Assert-TideOverlay ($heldMessages.Count -eq 1) 'stale observations cannot confirm a pick'
        $confirm.Invoke($layer,@($row,[long]15500))
        Assert-TideOverlay ($heldMessages.Count -eq 2 -and $heldMessages[1] -eq '21/5/1063') 'recover only the stable ordinary pick without a previous offer'
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21' -and ($savedHeld.GetValue($session) -join ',') -eq '1063') 'persist before the WebView responds'
        # An options render queued before the pick can arrive after the
        # native callback. Only an advanced revision may remove this ID.
        Send-TideSession '21' 5 2
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21' -and ($savedHeld.GetValue($session) -join ',') -eq '1063') 'same-revision options erased a confirmed pick'
        Assert-TideOverlay (!($sessionType.GetProperty('Removed',$instance).GetValue($session) -contains '1063')) 'stale echo blocked automatic recovery'
        Send-TideSession '21' 6 2 @('1063')
        Send-TideSession '21' 7 2
        $record.Invoke($layer,@([string[]]@('1063'),[long]17000))
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21' -and !$savedHeld.GetValue($session).Length -and $heldMessages.Count -eq 2) 'newer manual removal still wins'
        $record.Invoke($layer,@([string[]]@('2083'),[long]18000))
        $record.Invoke($layer,@([string[]]@('3131'),[long]18700))
        Send-TideSession '21' 8 2 @('2083')
        Assert-TideOverlay ($heldMessages.Count -eq 5 -and $heldMessages[4] -eq '21/8/2083,3131') 'resend second pick at acknowledged revision'
        Send-TideSession '21' 9 2 @('2083','3131')
        Send-TideSession '21' 10 2 @('3131')
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21' -and ($savedHeld.GetValue($session) -join ',') -eq '3131' -and $heldMessages.Count -eq 5) 'manual removal after a batched acknowledgement'
        $record.Invoke($layer,@([string[]]@('3018'),[long]19000))
        Send-TideSession '21' 11 3
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21' -and !$savedHeld.GetValue($session).Length -and $heldMessages.Count -eq 6) 'reset discards unacknowledged picks'
        Write-Output 'PASS stale same-revision snapshot, acknowledgement and explicit removal'
        Write-Output 'PASS slot recovery across missing offers, cooldown, removals and immediate persistence'
        $sample.Invoke($layer,@('22'))
        Assert-TideOverlay ($shown.GetValue($layer) -eq '21') 'do not replace a restored champion on one observation'
        $sample.Invoke($layer,@('22'))
        Assert-TideOverlay ($hudConfirmed.GetValue($layer) -and $readHero.Invoke($session,$null) -eq '22') 'confirmed HUD overrides the saved champion'
        foreach ($manual in @($true,$false)) {
            Send-TideSession '157' 12 3 @() $manual
            if ($manual) { Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '157') 'explicit manual choice persists' }
            else { Assert-TideOverlay ($null -eq $readHero.Invoke($session,$null)) 'unlocking removes a manual choice' }
        }
        $sample.Invoke($layer,@('21'))
        $sample.Invoke($layer,@('21'))
        $endGame.Invoke($layer,$null)
        Assert-TideOverlay ($null -eq $readHero.Invoke($session,$null)) 'end of game clears the confirmed hero'
    } finally { $layer.Dispose() }
    Write-Output 'PASS same-game hero and picks, revision handshake, manual removals, reset, HUD correction, lock and cleanup'

    # A restored portrait can be corrected before the WebView echoes the original hero.
    $sessionType.GetMethod('Save',$instance).Invoke($session,@('21',[string[]]@('3078','3262'),[string[]]@('3081')))
    $heldMessages.Clear()
    $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
    try {
        $kind.SetValue($layer,2)
        $layerType.GetField('HeldConfirmed',$instance).SetValue($layer,$onHeld)
        $restored=$sessionCtor.Invoke(@($folder,$handle,123,[long]456))
        $beginGame.Invoke($layer,@($handle,[long]100,$restored))
        $sample.Invoke($layer,@('22'))
        $sample.Invoke($layer,@('22'))
        Send-TideSession '21' 1 1
        Assert-TideOverlay (!$heldMessages.Count) 'do not send restored picks to a superseded champion'
        Send-TideSession '22' 2 1
        Send-TideSession '22' 2 1
        Assert-TideOverlay ($heldMessages.Count -eq 1 -and $heldMessages[0] -eq '22/2/3078,3262') 'restore picks once at the corrected champion revision'
        Send-TideSession '22' 4 1 @('3078','3262')
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '22' -and ($savedHeld.GetValue($session) -join ',') -eq '3078,3262') 'persist corrected champion and restored picks'
        Send-TideSession '22' 5 1 @('3262')
        Send-TideSession '22' 4 1 @('3078','3262')
        $record.Invoke($layer,@([string[]]@('3078','3081'),[long]1100))
        Assert-TideOverlay ($heldMessages.Count -eq 1 -and $readHero.Invoke($session,$null) -eq '22' -and ($savedHeld.GetValue($session) -join ',') -eq '3262') 'manual removals before and after correction override stale echoes and HUD reads'
    } finally { $layer.Dispose() }
    Write-Output 'PASS HUD correction before same-game restore acknowledgement'

    # Viego's possessed portrait may persist for many scans. A lobby swap
    # is legitimate, but the in-game temporary portrait is not a swap.
    $shouldRead=$layerType.GetMethod('ShouldReadHud',$instance)
    $refresh=$layerType.GetMethod('BeginRefresh',$instance)
    $clearLabels=$layerType.GetMethod('ClearLabels',$instance)
    $later=@([long]::MaxValue)
    $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
    try {
        $kind.SetValue($layer,1)
        $layerType.GetField('inLobby',$instance).SetValue($layer,$true)
        foreach($id in '234','234','887','887'){$sample.Invoke($layer,@($id))}
        Assert-TideOverlay ($shown.GetValue($layer) -eq '887') 'a lobby trade away from Viego is allowed'
        foreach($id in '234','234'){$sample.Invoke($layer,@($id))}
        $kind.SetValue($layer,2)
        $beginGame.Invoke($layer,@($handle,[long]100,$session))
        Send-TideSession '234' 1 1 @('3078')
        $messages.Clear()
        foreach($id in '887','887','22','22','887','887'){$sample.Invoke($layer,@($id))}
        $clearLabels.Invoke($layer,$null)
        $refresh.Invoke($layer,$null)
        foreach($id in '887','887'){$sample.Invoke($layer,@($id))}
        Assert-TideOverlay (!$messages.Count -and $shown.GetValue($layer) -eq '234' -and !$shouldRead.Invoke($layer,$later)) 'possession or refocus changed the lobby hero'
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '234' -and ($savedHeld.GetValue($session) -join ',') -eq '3078') 'possession replaced the saved hero or picks'
    } finally { $layer.Dispose() }

    foreach($saved in '234','887'){
        $sessionType.GetMethod('Save',$instance).Invoke($session,@($saved,[string[]]@('3078'),[string[]]@('3081')))
        $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
        try {
            $kind.SetValue($layer,2)
            $beginGame.Invoke($layer,@($handle,[long]100,$session))
            Send-TideSession $saved 1 1 @('3078')
            $messages.Clear()
            foreach($id in '887','887'){$sample.Invoke($layer,@($id))}
            if($saved -eq '234'){
                Assert-TideOverlay (!$messages.Count -and $shown.GetValue($layer) -eq '234') 'restart during possession lost Viego'
                continue
            }
            Assert-TideOverlay ($shouldRead.Invoke($layer,$later)) 'restart during possession stopped checking for the real portrait'
            foreach($id in '234','22','22','234'){$sample.Invoke($layer,@($id))}
            Assert-TideOverlay (!$messages.Count -and $shown.GetValue($layer) -eq '887') 'isolated Viego or unrelated portraits must not override a confirmed hero'
            $sample.Invoke($layer,@('234'))
            Send-TideSession '234' 2 1 @('3078')
            Assert-TideOverlay (($messages -join ',') -eq '234' -and !$shouldRead.Invoke($layer,$later)) 'two Viego frames should restore once and stop checking'
            Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '234' -and ($savedHeld.GetValue($session) -join ',') -eq '3078') 'correcting a borrowed portrait lost picks'
            Send-TideSession '22' 3 1 @('3078') $true
            $refresh.Invoke($layer,$null)
            foreach($id in '234','234'){$sample.Invoke($layer,@($id))}
            Assert-TideOverlay ($shown.GetValue($layer) -eq '22' -and !$shouldRead.Invoke($layer,$later)) 'manual selection overrides Viego recovery'
            $endGame.Invoke($layer,$null)
        } finally { $layer.Dispose() }
    }
    $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
    try {
        $kind.SetValue($layer,2)
        $beginGame.Invoke($layer,@($handle,[long]100,$session))
        foreach($id in '887','887'){$sample.Invoke($layer,@($id))}
        for($i=0;$i -lt 12;$i++){$sample.Invoke($layer,@('887'))}
        Assert-TideOverlay (!$shouldRead.Invoke($layer,$later)) 'recheck must be bounded'
        $refresh.Invoke($layer,$null)
        Assert-TideOverlay ($shouldRead.Invoke($layer,@([long]0)) -and $layerType.GetField('refreshRemaining',$instance).GetValue($layer) -gt 0) 'refresh should check the HUD and still read cards'
        foreach($id in '234','234','887','887'){$sample.Invoke($layer,@($id))}
        Assert-TideOverlay ($shown.GetValue($layer) -eq '234') 'manual rescan did not recover Viego'
        $endGame.Invoke($layer,$null)
        $beginGame.Invoke($layer,@($handle,[long]200,$session))
        foreach($id in '887','887'){$sample.Invoke($layer,@($id))}
        Assert-TideOverlay ($shown.GetValue($layer) -eq '887') 'Viego protection carried into the next game'
    } finally { $layer.Dispose() }
    Write-Output 'PASS Viego possession, trades, refocus, restart, recovery, card rescan, manual lock and next match'
} finally {
    [IO.File]::Delete((Join-Path $folder 'session-hero.txt'))
    [IO.Directory]::Delete($folder)
}
