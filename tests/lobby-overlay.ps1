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
$stats = $assembly.GetType('Tide.OverlayData').GetConstructors($instance)[0].Invoke(
    @([string](Join-Path $root 'data\stats.json')))
$scaleFor = $layout.GetMethod('Scale',$static)
$cornerFor = $layout.GetMethod('Corner',$static)
$buttonFor = $layout.GetMethod('RescanAt',$static)
$mainFor = $layout.GetMethod('MainAt',$static)
$searchFor = $layout.GetMethod('SearchAt',$static)
$restoreFor = $layout.GetMethod('RestoreAt',$static)
$artType = $assembly.GetType('Tide.OverlayArt')
$fullHeight = $artType.GetField('GameBaseHeight',$static).GetRawConstantValue()
$waitHeight = $artType.GetField('WaitingHeight',$static).GetRawConstantValue()
$boundsFor = $layout.GetMethod('PanelBounds',$static)
$actionFor = $layout.GetMethod('ActionFor',$static)
$offsetFor = $layout.GetMethod('DetailOffset',$static)
if (-not ($buttonFor -and $mainFor -and $boundsFor -and $actionFor)) {
    throw 'Build the client with lobby overlay support before running this test.'
}

function Assert-TideOverlay([bool]$Valid,[string]$Message) {
    if (-not $Valid) { throw "FAIL $Message" }
}

# Check the same clock-driven state used by the game, without sleeping or
# moving the real pointer. All input times below are milliseconds.
Assert-TideOverlay ($options.clickToExpand -and !$options.pinDock) 'safe defaults on older settings'
$dockType=$assembly.GetType('Tide.DockState')
$state=[Activator]::CreateInstance($dockType,$true)
$dockStart=$dockType.GetMethod('BeginGame',$instance)
$dockOffer=$dockType.GetMethod('ObserveOffer',$instance)
$dockMove=$dockType.GetMethod('Move',$instance)
$dockToggle=$dockType.GetMethod('Toggle',$instance)
$dockOpen=$dockType.GetProperty('Expanded',$instance)
$dockShown=$dockType.GetMethod('Visible',$instance)
$options.cards=$true
function Test-TideDockVisible([long]$Time) {
    return $dockShown.Invoke($state,@($Time,$false,$options,$false))
}
function Move-TideDockPointer([long]$Time,[int]$X,[int]$Y) {
    $dockMove.Invoke($state,@($Time,$false,$true,[Drawing.Point]::new($X,$Y),
        [Drawing.Rectangle]::new(100,100,50,50),[Drawing.Rectangle]::new(100,154,362,$fullHeight),[single]1))
}
$dockStart.Invoke($state,@([long]0))
Assert-TideOverlay (Test-TideDockVisible 1) 'icon visible at match start'
$dockOffer.Invoke($state,@([long]100,$true,$true))
$dockOffer.Invoke($state,@([long]200,$true,$false))
Assert-TideOverlay (Test-TideDockVisible 900) 'transient OCR miss keeps icon on a card surface'
$dockOffer.Invoke($state,@([long]1000,$false,$false))
Assert-TideOverlay ((Test-TideDockVisible 1499) -and !(Test-TideDockVisible 1500)) 'first offer hides after half a second'
$dockOffer.Invoke($state,@([long]2000,$true,$false))
Assert-TideOverlay (!(Test-TideDockVisible 2000)) 'an unconfirmed surface cannot wake the icon'
$dockOffer.Invoke($state,@([long]2100,$false,$false))
Move-TideDockPointer 2200 82 92
Assert-TideOverlay ((Test-TideDockVisible 2200) -and !$dockOpen.GetValue($state)) 'nearby movement reveals only the icon'
Move-TideDockPointer 2300 120 120
Move-TideDockPointer 2425 0 0
Assert-TideOverlay (!$dockOpen.GetValue($state) -and (Test-TideDockVisible 3799) -and !(Test-TideDockVisible 3800)) 'crossing the icon cannot expand it'
Move-TideDockPointer 4000 125 125
$dockToggle.Invoke($state,@([long]4000))
Move-TideDockPointer 4100 0 0
Move-TideDockPointer 6000 160 250
Move-TideDockPointer 6200 0 0
Move-TideDockPointer 8199 0 0
Assert-TideOverlay $dockOpen.GetValue($state) 're-entering panel resets the leave deadline'
Move-TideDockPointer 8200 0 0
Assert-TideOverlay (!$dockOpen.GetValue($state) -and !(Test-TideDockVisible 8200)) 'leaving the panel closes it after two seconds'
$options.pinDock=$true
Assert-TideOverlay (Test-TideDockVisible 8500) 'pinned mode keeps the icon'
$options.panel=$false
Assert-TideOverlay (!(Test-TideDockVisible 8500)) 'panel switch overrides pinning'
$options.panel=$true
$options.pinDock=$false
$dockStart.Invoke($state,@([long]9000))
Assert-TideOverlay ((Test-TideDockVisible 9001) -and !(Test-TideDockVisible 309000)) 'new match resets state and missing first offer has a timeout'
Write-Output 'PASS game dock timing, pinning, later offers, movement and game reset'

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
    $gameAction = $actionFor.Invoke($null,@($false,$false,$options))
    Assert-TideOverlay (($gameAction.ToString() -eq 'Cards') -eq $cards) 'manual game lock must not suppress card rescanning'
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
            $bodyHeight=if($waiting){$waitHeight}else{$fullHeight}
            $search = $searchFor.Invoke($null,@($size,$scale,$waiting,$dockLeft))
            $restore = $restoreFor.Invoke($null,@($size,$scale,$waiting,$dockLeft))
            $panel = $boundsFor.Invoke($null,@($size,$scale,$waiting,$bodyHeight,$dockLeft))
            Assert-TideOverlay ($panel.Contains($search) -and !$search.IntersectsWith($hot) -and
                $search.Bottom -lt $button.Top -and $search.Bottom -lt $main.Top) "search field touches another control at $size"
            Assert-TideOverlay ($panel.Contains($restore) -and $restore.Right -lt $main.Left) "restore button outside panel at $size"
            $lobbyPanel = $boundsFor.Invoke($null,@($size,$scale,$waiting,$bodyHeight,$dockLeft))
            Assert-TideOverlay ($screen.Contains($lobbyPanel) -and $lobbyPanel.Contains($lobbyButton)) "lobby control off screen at $size"
            if (!$waiting) {
                Assert-TideOverlay ($restore.Right -lt $button.Left -and $restore.Top -eq $button.Top) "restore overlaps card refresh at $size"
                Assert-TideOverlay ($button.Top -eq $main.Top -and $button.Right -lt $main.Left) "game actions must share one row at $size"
                Assert-TideOverlay ($lobbyButton.Equals($main)) "lobby rescan must align with the game action row at $size"
            }
            Assert-TideOverlay ($screen.Contains($panel) -and $panel.Contains($hot)) "panel off screen at $size waiting=$waiting"
            Assert-TideOverlay ($panel.Contains($button) -and $button.Width -gt 0 -and $button.Height -gt 0) "button outside panel at $size waiting=$waiting"
            Assert-TideOverlay ($panel.Contains($main) -and $button.Size.Equals($main.Size)) "main button outside panel or wrong size at $size waiting=$waiting"
            $dy=$offsetFor.Invoke($null,@($scale))
            $panel.Offset(0,$dy)
            $search.Offset(0,$dy)
            $restore.Offset(0,$dy)
            Assert-TideOverlay ($panel.Contains($search) -and $panel.Contains($restore)) "click mode clips search or restore at $size"
            $button.Offset(0,$dy)
            $main.Offset(0,$dy)
            Assert-TideOverlay ($screen.Contains($panel) -and !$panel.IntersectsWith($hot) -and $panel.Contains($main) -and $panel.Contains($button)) "click mode clips or overlaps at $size"
        }
    }
}
Write-Output 'PASS left and right waiting and full panel hit areas at five resolutions'

# Check every bundled hero, including missing rows and the 3-row limit.
$destiny = $stats.GetType().GetMethod('DestinyItems',$instance)
$heroes = $stats.GetType().GetField('Heroes',$instance).GetValue($stats)
$art = $artType.GetConstructors($instance)[0].Invoke(@($stats))
$panelScaleFor = $layout.GetMethod('PanelScale',$static)
$heightFor = $artType.GetMethod('PanelHeight',$instance)
$maxHeight = 0
try {
    $pickerType = $assembly.GetType('Tide.HeroPicker',$true)
    $find = $pickerType.GetMethod('Search',$static)
    foreach ($id in $heroes.Keys) {
        $hits = $find.Invoke($null,@($stats,$heroes[$id]['name']))
        Assert-TideOverlay ($hits -contains $id) "hero lookup failed for $id"
    }
    foreach ($term in 'ys','YaSuO','157',$heroes['157']['title']) {
        Assert-TideOverlay ($find.Invoke($null,@($stats,$term))[0] -eq '157') "search failed for $term"
    }
    foreach ($term in 'fh','FH',' F h ','bjfh','anivia',([string]$heroes['34']['title']).Substring(2)) {
        $hits = $find.Invoke($null,@($stats,$term))
        Assert-TideOverlay ($hits.Length -gt 0 -and $hits[0] -eq '34') "Anivia search failed for $term"
    }
    Assert-TideOverlay ($find.Invoke($null,@($stats,'f')) -notcontains '34') 'single Latin letter must still match only prefixes'
    $hits = $find.Invoke($null,@($stats,' T M '))
    Assert-TideOverlay ($hits[0] -eq '17' -and $hits -contains '223') 'disambiguate shared initials by pick rate'
    Assert-TideOverlay ($find.Invoke($null,@($stats,'xyzNotFound')).Length -eq 0) 'empty search results'
    $command = $pickerType.GetMethod('Command',$instance)
    foreach ($case in @(@{term='tm'; keys='Down','Enter'; hero='223'}, @{term='fh'; keys='Enter'; hero='34'})) {
        $picker = $pickerType.GetConstructors($instance)[0].Invoke(@($art,[Drawing.Rectangle]::new(50,80,334,33),[single]1,'157'))
        try {
            $inputBox = $pickerType.GetField('input',$instance).GetValue($picker)
            $inputBox.Text = $case.term
            foreach ($key in $case.keys) { $null = $command.Invoke($picker,@([Windows.Forms.Keys]$key)) }
            Assert-TideOverlay ($pickerType.GetProperty('SelectedHero',$instance).GetValue($picker) -eq $case.hero) "keyboard selection for $($case.term)"
        } finally { $picker.Dispose() }
    }
    Write-Output "PASS search for $($heroes.Count) names, titles, English, partial and shared initials, empty results and keyboard selection"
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
                # Sample the golden forehead, above the cream muzzle and pink cheeks.
                $fur = $dock.GetPixel(($x+20),21)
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
            Assert-TideOverlay ($image.Height -eq $fullHeight) 'hero actions must sit directly above the footer'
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

    $benchSlot = $assembly.GetType('Tide.LobbyReader').GetMethod('Slot',$static)
    $benchBadge = $artType.GetMethod('Bench',$instance)
    foreach ($h in 720,1080,1440) {
        $size = [Drawing.Size]::new([int]($h*16/9),$h)
        $last = $benchSlot.Invoke($null,@($size,9))
        $badge = $benchBadge.Invoke($art,@('526',$false,[single]($size.Width/1920)))
        try {
            $point = $atSlot.Invoke($null,@($last,$size,$badge.Size,$false))
            $tag = [Drawing.Rectangle]::new($point,$badge.Size)
            Assert-TideOverlay ($tag.Top -ge $last.Bottom -and $tag.Right -le $size.Width -and
                [Math]::Abs(($tag.Left+$tag.Right)-($last.Left+$last.Right)) -le 1) "last bench label placement at $h"
            $ink = 0
            for ($y=3; $y -lt $badge.Height-3; ++$y) {
                for ($x=3; $x -lt $badge.Width-3; ++$x) {
                    $pixel = $badge.GetPixel($x,$y)
                    if ($pixel.A -gt 160 -and [Math]::Max($pixel.R,$pixel.G) -gt 175) { ++$ink }
                }
            }
            Assert-TideOverlay ($ink -gt 30) "Rell win rate missing in last bench slot at $h"
        } finally { $badge.Dispose() }
    }
    Write-Output 'PASS Rell win rate drawn beneath slot 10 at three resolutions'

    foreach ($id in $heroes.Keys) {
        Assert-TideOverlay ($heightFor.Invoke($art,@($id,$options,$true)) -eq $fullHeight) "lobby must not reserve room for augments on hero $id"
        $records = $heroes[$id]['destinyItems']
        $rows = $destiny.Invoke($stats,@($id))
        Assert-TideOverlay ($rows.Length -eq [Math]::Min(3,$records.Length)) "wrong destiny item count for $id"
        $sorted = @($records | Sort-Object -Property @{Expression={$_[1]};Descending=$true},@{Expression={$_[2]};Descending=$true},@{Expression={$_[0]}})
        for ($i=0;$i -lt $rows.Length;$i++) {
            Assert-TideOverlay (($rows[$i] -join ',') -eq ($sorted[$i] -join ',')) "wrong item, win rate or games for hero $id"
        }
        $height = $heightFor.Invoke($art,@($id,$options,$false))
        Assert-TideOverlay ($height -eq $fullHeight) "game panel must not reserve space for a collection on hero $id"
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
            Assert-TideOverlay ($screen.Contains($bounds) -and $bounds.Contains($button) -and $bounds.Contains($main)) "compact game panel at $size"
        }
    }
    Write-Output "PASS destiny items for $($heroes.Count) heroes and full panel fit at five resolutions"
} finally {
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
        $fur = $frame.GetPixel(($Corner.X + [int](20*$Scale)),(54 + $Corner.Y + [int](21*$Scale)))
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
        $open = $previewType.GetProperty('open',$instance)
        $confirmed = $previewType.GetField('lobbyConfirmed',$instance)
        $initialPage = if ($lobby) { 0 } else { 1 }
        Assert-TideOverlay ($page.GetValue($form) -eq $initialPage) "initial page $Mode"
        if ($lobby) {
            Assert-TideOverlay (!$confirmed.GetValue($form) -and !$open.GetValue($form)) 'lobby starts collapsed without a champion'
        }
        Send-TidePreviewMouse $form OnMouseMove ($corner.X+12) ($corner.Y+12) None
        Assert-TideCollapsedDock $form $initialPage $corner $scale
        $dy=0
        if (!$lobby -and $options.clickToExpand) {
            $dy=$offsetFor.Invoke($null,@($scale))
            Assert-TideOverlay (!$open.GetValue($form)) 'in-game hover must not open the panel'
            Send-TidePreviewMouse $form OnMouseDown ($corner.X+12) ($corner.Y+12) Right
            Assert-TideOverlay (!$open.GetValue($form)) 'right click must not open the panel'
            Send-TidePreviewMouse $form OnMouseDown ($corner.X+12) ($corner.Y+12) Left
            Assert-TideOverlay $open.GetValue($form) 'left click opens panel'
            Send-TidePreviewMouse $form OnMouseDown ($corner.X+12) ($corner.Y+12) Left
            Send-TidePreviewMouse $form OnMouseMove ($corner.X+12) ($corner.Y+12) None
            Assert-TideOverlay (!$open.GetValue($form)) 'second click closes and hover does not reopen'
            Send-TidePreviewMouse $form OnMouseDown ($corner.X+12) ($corner.Y+12) Left
        }
        Assert-TideOverlay ($open.GetValue($form)) "open $Mode with click mode $($options.clickToExpand)"
        $button = $buttonFor.Invoke($null,@($size,$scale,$lobby,$lobby,$options.dockLeft))
        $button.Offset(0,$dy)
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
            $main.Offset(0,$dy)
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
        $options.clickToExpand=$false
        Test-TidePreview panel $cards
        $options.clickToExpand=$true
    }
}

# Feed the same samples that a finished screen read would produce. No timer,
# foreground-window check, game process, or screen capture is started here.
$layerType=$assembly.GetType('Tide.GameOverlay')
Assert-TideOverlay ($null -eq $options.GetType().GetProperty('held',$instance)) 'settings still accept held cards'
foreach ($member in 'HeldConfirmed','LastOffer','RecordHeld','ConfirmSlots','pressTimer','heldTracker','baselinePixels','tooltipReader') {
    Assert-TideOverlay ($layerType.GetMember($member,$instance).Length -eq 0) "overlay still tracks picks via $member"
}
Write-Output 'PASS no pick tracking or pick notifications in the overlay'
$notify=[Action[string,string,bool]]{ param($status,$hero,$reset) }
$layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$notify))
try {
    $choice=$layerType.GetMethod('ApplyPanelChoice',$instance)
    $lockState=$layerType.GetProperty('LockedHero',$instance)
    $shown=$layerType.GetProperty('PanelHero',$instance)
    $sample=$layerType.GetMethod('AcceptHeroSample',$instance)
    $kind=$layerType.GetField('kind',$instance)
    $kind.SetValue($layer,1)
    $choice.Invoke($layer,@('17'))
    Assert-TideOverlay ($shown.GetValue($layer) -eq '17' -and $lockState.GetValue($layer) -eq '17') 'lock from waiting lobby'
    $delayed=[Activator]::CreateInstance($assembly.GetType('Tide.OverlayOptions'),$true)
    $delayed.hero='157'
    $delayed.panel=$delayed.cards=$delayed.enabled=$true
    $layerType.GetMethod('Configure',$instance).Invoke($layer,@($delayed))
    $layerType.GetField('timer',$instance).GetValue($layer).Stop()
    Assert-TideOverlay ($shown.GetValue($layer) -eq '17') 'delayed main window settings cannot remove picker lock'
    $kind.SetValue($layer,2)
    $choice.Invoke($layer,@('21'))
    $layerType.GetMethod('BeginRefresh',$instance).Invoke($layer,$null)
    foreach ($id in '157','157') { $sample.Invoke($layer,@($id)) }
    Assert-TideOverlay ($shown.GetValue($layer) -eq '21' -and $lockState.GetValue($layer) -eq '21') 'card refresh and HUD observations keep the new lock'
    $rescan = $layerType.GetMethod('BeginRefresh',$instance)
    $remaining = $layerType.GetField('refreshRemaining',$instance)
    $acceptEmpty = $layerType.GetMethod('AcceptOffer',$instance)
    for ($i=0;$i -lt 100;$i++) { $rescan.Invoke($layer,$null) }
    Assert-TideOverlay ($remaining.GetValue($layer) -eq 4) 'repeated refresh requests must not accumulate retries'
    for ($i=0;$i -lt 4;$i++) { $acceptEmpty.Invoke($layer,(,[string[]]@())) }
    Assert-TideOverlay ($remaining.GetValue($layer) -eq 0 -and $lockState.GetValue($layer) -eq '21') 'an empty refresh terminates without dropping the hero'
    Write-Output 'PASS 100 refresh requests share one four-attempt limit'
    $choice.Invoke($layer,(,$null))
    Assert-TideOverlay ($null -eq $shown.GetValue($layer) -and $layerType.GetField('heroRemaining',$instance).GetValue($layer) -gt 0) 'unlock immediately restarts portrait check'
    foreach ($id in '157','157') { $sample.Invoke($layer,@($id)) }
    Assert-TideOverlay ($shown.GetValue($layer) -eq '157' -and $null -eq $lockState.GetValue($layer)) 'automatic recognition after unlock'
    $choice.Invoke($layer,@('157'))
    $layerType.GetMethod('EndGame',$instance).Invoke($layer,$null)
    Assert-TideOverlay ($null -eq $lockState.GetValue($layer) -and $null -eq $shown.GetValue($layer)) 'match end unlocks the same champion'
    Write-Output 'PASS native search lock, delayed settings, card refresh, restore and end of game'
} finally { $layer.Dispose() }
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
    $start.Invoke($layer,$null)
    $layerType.GetMethod('ClearLabels',$instance).Invoke($layer,$null)
    Assert-TideOverlay ($left.GetValue($layer) -eq 0) 'leaving the window cancels hero retry'
    Write-Output 'PASS live hero confirmation, swaps, failed scans and cancellation'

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
    $group=$layerType.GetField('groupPending',$instance)
    Assert-TideOverlay ($group.GetValue($layer)) 'two replacement columns must not display a mixed offer'
    $track.Invoke($layer,(,$final))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,2005,2115') 'two rerolls keep the left badge'
    Assert-TideOverlay (!$group.GetValue($layer)) 'confirmed complete group is ready to display'
    $track.Invoke($layer,(,[string[]]@()))
    $track.Invoke($layer,(,[string[]]@()))
    Assert-TideOverlay ($visible.GetValue($layer).Length -eq 0) 'closed offers clear all badges'
    Write-Output 'PASS stable label through partial reroll, confirmation and close'

    $accept=$layerType.GetMethod('AcceptOffer',$instance)
    $due=$layerType.GetField('nextScan',$instance)
    $bonus=[string[]]@('3085','1105','1386')
    $fresh=$layerType.GetField('freshOfferSlots',$instance)
    $surface=$layerType.GetField('cardSurface',$instance)
    function Get-TideRerollOrder([string]$Remaining,[string]$Prefix='') {
        if (!$Remaining.Length) { return $Prefix }
        for ($i=0;$i -lt $Remaining.Length;$i++) {
            Get-TideRerollOrder $Remaining.Remove($i,1) ($Prefix+$Remaining[$i])
        }
    }
    $clearOffer=$layerType.GetMethod('ClearOffer',$instance)
    $sequences=0
    foreach ($layout in '012','0123') {
        $last=$layout.Length-1
        foreach ($order in (Get-TideRerollOrder $layout)) {
            foreach ($fullRead in $false,$true) {
                $clearOffer.Invoke($layer,$null)
                $fresh.SetValue($layer,-1)
                $seen=[string[]](@('1001','3132','3081','1058')[0..$last])
                $track.Invoke($layer,(,$seen))
                $track.Invoke($layer,(,$seen))
                $previous=-1
                foreach ($column in $order.ToCharArray()) {
                    $index=[int][string]$column
                    $seen[$index]=[string](2100+$index)
                    $mask=1 -shl $index
                    if ($previous -ge 0) { $mask=$mask -bor (1 -shl $previous) }
                    if ($fullRead) { $mask=-1 }
                    $fresh.SetValue($layer,$mask)
                    $track.Invoke($layer,(,$seen))
                    $expected=$seen.Clone()
                    $expected[$index]=''
                    Assert-TideOverlay (!$group.GetValue($layer) -and
                        ($visible.GetValue($layer) -join ',') -eq ($expected -join ',')) "separate rerolls should only hide the new slot ($order, $index)"
                    $previous=$index
                }
                $fresh.SetValue($layer,-1)
                $track.Invoke($layer,(,$seen))
                Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq ($seen -join ',')) "final confirmation after rerolls ($order)"
                $sequences++
            }
        }
    }
    $clearOffer.Invoke($layer,$null)
    Write-Output "PASS $sequences overlapping three- and four-card reroll sequences"
    $liveDock=$layerType.GetField('dock',$instance).GetValue($layer)
    $liveClock=$layerType.GetField('clock',$instance).GetValue($layer)
    $dockStart.Invoke($liveDock,@($liveClock.ElapsedMilliseconds))
    $options.cards=$true
    $options.pinDock=$false
    $options.clickToExpand=$true
    $fresh.SetValue($layer,7)
    $accept.Invoke($layer,(,$bonus))
    $fresh.SetValue($layer,0)
    $accept.Invoke($layer,(,$bonus))
    Assert-TideOverlay (!($visible.GetValue($layer) -join '')) 'cached titles cannot confirm the group'
    foreach($slot in 1,2,4){
        $fresh.SetValue($layer,[int]$slot)
        $accept.Invoke($layer,(,$bonus))
    }
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '3085,1105,1386') 'independent observation confirms its own slot'
    $surface.SetValue($layer,$true)
    $accept.Invoke($layer,(,[string[]]@()))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '3085,1105,1386') 'one OCR miss on a visible offer keeps stable labels'
    $accept.Invoke($layer,(,[string[]]@()))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '3085,1105,1386' -and $due.GetValue($layer) -eq 0) 'two brief OCR misses schedule a last fresh read'
    $accept.Invoke($layer,(,$bonus))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '3085,1105,1386') 'recovery on a third read keeps the same labels'
    for($i=0;$i -lt 3;$i++){ $accept.Invoke($layer,(,[string[]]@())) }
    Assert-TideOverlay ($visible.GetValue($layer).Length -eq 0) 'a persistently unreadable offer clears stale badges'
    $fresh.SetValue($layer,7)
    $accept.Invoke($layer,(,$bonus))
    $accept.Invoke($layer,(,$bonus))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '3085,1105,1386') 'reopened offer can be confirmed'
    $surface.SetValue($layer,$false)
    $accept.Invoke($layer,(,[string[]]@()))
    Assert-TideOverlay ($visible.GetValue($layer).Length -eq 0) 'collapsed card surface clears labels immediately'
    $afterPin=[long]($liveClock.ElapsedMilliseconds+1000)
    Assert-TideOverlay (!$dockShown.Invoke($liveDock,@($afterPin,$false,$options,$false))) 'live scan releases the initial dock after a named offer'
    $surface.SetValue($layer,$true)
    for($i=0;$i -lt 5;$i++){
        $accept.Invoke($layer,(,[string[]]@()))
        Assert-TideOverlay (!$dockShown.Invoke($liveDock,@($afterPin,$false,$options,$false))) 'battle effects must not reveal the icon'
    }
    $fresh.SetValue($layer,7)
    $accept.Invoke($layer,(,$bonus))
    Assert-TideOverlay (!$dockShown.Invoke($liveDock,@($afterPin,$false,$options,$false))) 'one frame cannot wake the icon'
    $fresh.SetValue($layer,0)
    $accept.Invoke($layer,(,$bonus))
    Assert-TideOverlay (!$dockShown.Invoke($liveDock,@($afterPin,$false,$options,$false))) 'a cached frame cannot wake the icon'
    $fresh.SetValue($layer,1)
    $accept.Invoke($layer,(,$bonus))
    Assert-TideOverlay (!$dockShown.Invoke($liveDock,@($afterPin,$false,$options,$false))) 'one confirmed card cannot wake the icon'
    $fresh.SetValue($layer,2)
    $accept.Invoke($layer,(,$bonus))
    Assert-TideOverlay ($dockShown.Invoke($liveDock,@($afterPin,$false,$options,$false)) -and !$dockOpen.GetValue($liveDock)) 'two confirmed cards reveal only the icon'
    $surface.SetValue($layer,$false)
    $accept.Invoke($layer,(,[string[]]@()))
    Assert-TideOverlay (!$dockShown.Invoke($liveDock,@($afterPin,$false,$options,$false))) 'dismissing a later offer hides the live icon again'
    Write-Output 'PASS live scan to dock visibility without automatic expansion'
    $fresh.SetValue($layer,-1)
    $mask=$layerType.GetMethod('ApplyCaptureMask',$static)
    $masked=[Drawing.Bitmap]::new(32,32)
    try {
        $graphics=[Drawing.Graphics]::FromImage($masked)
        try { $graphics.Clear([Drawing.Color]::White) }
        finally { $graphics.Dispose() }
        $bounds=[Drawing.Rectangle]::new(-10,10,32,32)
        $drawn=[Drawing.Rectangle[]]@([Drawing.Rectangle]::new(-20,15,20,10),[Drawing.Rectangle]::new(100,100,10,10))
        $mask.Invoke($null,@($masked,$bounds,$drawn))
        Assert-TideOverlay ($masked.GetPixel(0,5).ToArgb() -eq [Drawing.Color]::Black.ToArgb()) 'mask clips overlapping overlay only'
        Assert-TideOverlay ($masked.GetPixel(10,5).ToArgb() -eq [Drawing.Color]::White.ToArgb()) 'mask preserves neighboring screen pixels'
    } finally { $masked.Dispose() }
    Write-Output 'PASS distinct scan evidence, transient miss, immediate close and capture masking'
    foreach ($attempt in 1,2) {
        $due.SetValue($layer,[long]480)
        $accept.Invoke($layer,(,$bonus))
        Assert-TideOverlay ($due.GetValue($layer) -eq 0 -and !($visible.GetValue($layer) -join '')) 'confirm new or reopened cards on the next tick without guessing'
        $due.SetValue($layer,[long]240)
        $accept.Invoke($layer,(,$bonus))
        Assert-TideOverlay ($due.GetValue($layer) -eq 240 -and ($visible.GetValue($layer) -join ',') -eq '3085,1105,1386') 'K/DA titles visible, normal scan interval restored'
        $accept.Invoke($layer,(,[string[]]@()))
        $accept.Invoke($layer,(,[string[]]@()))
        Assert-TideOverlay ($visible.GetValue($layer).Length -eq 0) 'hidden cards must not retain badges'
    }
    Write-Output 'PASS fast confirmation for new and reopened K/DA offers'
    $accept.Invoke($layer,(,$initial))
    $accept.Invoke($layer,(,$initial))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,3132,3081') 'confirm ordinary offer before map skills'
    $skills=[string[]]@('3170','3171','3172')
    $accept.Invoke($layer,(,$skills))
    Assert-TideOverlay (!($visible.GetValue($layer) -join '')) 'map skills replace ordinary labels and need two frames'
    $accept.Invoke($layer,(,$skills))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '3170,3171,3172') 'show three confirmed map choices'
    $accept.Invoke($layer,(,$final))
    Assert-TideOverlay (!($visible.GetValue($layer) -join '')) 'ordinary cards replace map labels and need two frames'
    $accept.Invoke($layer,(,$final))
    Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,2005,2115') 'switch back to ordinary cards'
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
$configure=$layerType.GetMethod('Configure',$instance)
$cache=Join-Path $folder 'session-hero.txt'
Assert-TideOverlay ($null -eq $sessionType.GetProperty('Held',$instance) -and
                    $null -eq $sessionType.GetProperty('Removed',$instance)) 'session still exposes card collections'
function Send-TideSession([string]$Champion,[int]$Revision,[int]$Game,[bool]$Lock=$false) {
    $settings=[Activator]::CreateInstance($assembly.GetType('Tide.OverlayOptions'),$true)
    $settings.hero=$Champion
    $settings.enabled=$settings.panel=$settings.cards=$true
    $settings.manual=$Lock
    $settings.sessionRevision=$Revision
    $settings.gameRevision=$Game
    $configure.Invoke($layer,@($settings))
    $layerType.GetField('timer',$instance).GetValue($layer).Stop()
}
$null=[IO.Directory]::CreateDirectory($folder)
try {
    $appHomeField=$assembly.GetType('Tide.Program').GetField('AppHome',$static)
    $savedAppHome=$appHomeField.GetValue($null)
    $debugMarker=Join-Path $folder 'overlay-debug.txt'
    $debugLog=Join-Path $folder 'overlay-debug.log'
    try {
        $appHomeField.SetValue($null,$folder)
        $writeDiagnostic=$layerType.GetMethod('WriteDiagnostic',$instance)
        $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
        try { $writeDiagnostic.Invoke($layer,@('offer',[Drawing.Size]::new(1280,720),[long]0,2,'no title',1)) }
        finally { $layer.Dispose() }
        Assert-TideOverlay (![IO.File]::Exists($debugLog)) 'diagnostics are opt-in'
        [IO.File]::WriteAllText($debugMarker,'')
        $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
        try {
            $writeDiagnostic.Invoke($layer,@('offer',[Drawing.Size]::new(1280,720),[long]0,2,'no title',1))
            $writeDiagnostic.Invoke($layer,@('offer',[Drawing.Size]::new(1280,720),[long]0,3,'second frame',1))
        } finally { $layer.Dispose() }
        $debugLines=[IO.File]::ReadAllLines($debugLog)
        Assert-TideOverlay ($debugLines.Length -eq 1 -and $debugLines[0] -match 'size=1280x720 .*matched=2 .*no title') 'debug captures local stage and throttles repeated frames'
    } finally {
        $appHomeField.SetValue($null,$savedAppHome)
        [IO.File]::Delete($debugMarker)
        [IO.File]::Delete($debugLog)
    }
    Write-Output 'PASS opt-in, rate-limited local overlay diagnostics'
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
        $accept.Invoke($layer,(,$initial))
        $accept.Invoke($layer,(,$initial))
        Assert-TideOverlay (($visible.GetValue($layer) -join ',') -eq '1001,3132,3081') 'in-game offer labels still appear'
        $accept.Invoke($layer,(,[string[]]@()))
        $accept.Invoke($layer,(,[string[]]@()))
        Assert-TideOverlay ($visible.GetValue($layer).Length -eq 0) 'closed offer labels cleared in game'
    } finally { $layer.Dispose() }
    Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '21') 'closing the assistant preserves the confirmed hero'
    Assert-TideOverlay ([IO.File]::ReadAllText($cache) -ceq '12345 123 456 21') 'only game identity and the confirmed champion may persist'
    foreach ($other in @(
        $sessionCtor.Invoke(@($folder,[IntPtr]12346,123,[long]456)),
        $sessionCtor.Invoke(@($folder,$handle,124,[long]456)),
        $sessionCtor.Invoke(@($folder,$handle,123,[long]457)),
        $sessionCtor.Invoke(@($folder,$handle,123,[long]0))
    )) {
        Assert-TideOverlay ($null -eq $readHero.Invoke($other,$null)) 'reject a different game or incomplete identity'
    }

    # Older versions saved two more fields containing chosen and removed IDs.
    # Reopen the same game and verify the legacy fields are erased on disk.
    [IO.File]::WriteAllText($cache,'12345 123 456 21 3078,3262 3081')
    $messages.Clear()
    $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
    try {
        $kind.SetValue($layer,2)
        $restored=$sessionCtor.Invoke(@($folder,$handle,123,[long]456))
        $beginGame.Invoke($layer,@($handle,[long]100,$restored))
        Assert-TideOverlay ($shown.GetValue($layer) -eq '21' -and $messages.Count -eq 1 -and $messages[0] -eq '21') 'relaunch immediately syncs the confirmed champion'
        Assert-TideOverlay ([IO.File]::ReadAllText($cache) -ceq '12345 123 456 21') 'upgrade did not erase old card records'
        Assert-TideOverlay (!$hudConfirmed.GetValue($layer)) 'keep verifying a restored portrait'
        Send-TideSession '21' 1 1
        Send-TideSession '157' 0 1 $true
        Send-TideSession '157' 2 0 $true
        Assert-TideOverlay ($shown.GetValue($layer) -eq '21') 'stale session or game revisions must not lock another hero'
        $sample.Invoke($layer,@('22'))
        Assert-TideOverlay ($shown.GetValue($layer) -eq '21') 'do not replace a restored champion on one observation'
        $sample.Invoke($layer,@('22'))
        Assert-TideOverlay ($hudConfirmed.GetValue($layer) -and $readHero.Invoke($session,$null) -eq '22') 'confirmed HUD overrides the saved champion'
        foreach ($manual in @($true,$false)) {
            Send-TideSession '157' 3 1 $manual
            if ($manual) { Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '157') 'explicit manual choice persists' }
            else { Assert-TideOverlay ($null -eq $readHero.Invoke($session,$null)) 'unlocking removes a manual choice' }
        }
        $sample.Invoke($layer,@('21'))
        $sample.Invoke($layer,@('21'))
        $endGame.Invoke($layer,$null)
        Assert-TideOverlay ($null -eq $readHero.Invoke($session,$null)) 'end of game clears the confirmed hero'
    } finally { $layer.Dispose() }
    Write-Output 'PASS hero-only session, legacy card removal, stale revisions, HUD correction, lock and cleanup'

    # A restored portrait can be corrected before the WebView echoes the original hero.
    $sessionType.GetMethod('Save',$instance).Invoke($session,@('21'))
    $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
    try {
        $kind.SetValue($layer,2)
        $restored=$sessionCtor.Invoke(@($folder,$handle,123,[long]456))
        $beginGame.Invoke($layer,@($handle,[long]100,$restored))
        $sample.Invoke($layer,@('22'))
        $sample.Invoke($layer,@('22'))
        Send-TideSession '21' 1 1
        Assert-TideOverlay ($shown.GetValue($layer) -eq '22') 'a late echo must not replace the corrected champion'
        Send-TideSession '22' 2 1
        Assert-TideOverlay ([IO.File]::ReadAllText($cache) -ceq '12345 123 456 22') 'only the corrected champion persists'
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
        Send-TideSession '234' 1 1
        $messages.Clear()
        foreach($id in '887','887','22','22','887','887'){$sample.Invoke($layer,@($id))}
        $clearLabels.Invoke($layer,$null)
        $refresh.Invoke($layer,$null)
        foreach($id in '887','887'){$sample.Invoke($layer,@($id))}
        Assert-TideOverlay (!$messages.Count -and $shown.GetValue($layer) -eq '234' -and !$shouldRead.Invoke($layer,$later)) 'possession or refocus changed the lobby hero'
        Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '234') 'possession replaced the saved hero'
    } finally { $layer.Dispose() }

    foreach($saved in '234','887'){
        $sessionType.GetMethod('Save',$instance).Invoke($session,@($saved))
        $layer=$layerType.GetConstructors($instance)[0].Invoke(@($stats,$post))
        try {
            $kind.SetValue($layer,2)
            $beginGame.Invoke($layer,@($handle,[long]100,$session))
            Send-TideSession $saved 1 1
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
            Send-TideSession '234' 2 1
            Assert-TideOverlay (($messages -join ',') -eq '234' -and !$shouldRead.Invoke($layer,$later)) 'two Viego frames should restore once and stop checking'
            Assert-TideOverlay ($readHero.Invoke($session,$null) -eq '234') 'correcting a borrowed portrait did not persist Viego'
            Send-TideSession '22' 3 1 $true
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
    [IO.File]::Delete($cache)
    [IO.Directory]::Delete($folder)
}
