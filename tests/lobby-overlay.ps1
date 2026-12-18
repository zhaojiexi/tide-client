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
$buttonFor = $layout.GetMethod('RescanAt',$static,$null,[type[]]@([Drawing.Size],[single],[bool]),$null)
$boundsFor = $layout.GetMethod('PanelBounds',$static)
$actionFor = $layout.GetMethod('ActionFor',$static)
if (-not ($buttonFor -and $boundsFor -and $actionFor)) {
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
    $corner = $cornerFor.Invoke($null,@($size,$scale))
    foreach ($waiting in @($false,$true)) {
        $button = $buttonFor.Invoke($null,@($size,$scale,$waiting))
        $side = [int][Math]::Ceiling(50*$scale)
        $hot = [Drawing.Rectangle]::new($corner,[Drawing.Size]::new($side,$side))
        Assert-TideOverlay (!$hot.IntersectsWith($button)) 'hovering the dock must not put the button under the pointer'
        $panel = $boundsFor.Invoke($null,@($size,$scale,$waiting,$options,$false))
        $lobbyPanel = $boundsFor.Invoke($null,@($size,$scale,$waiting,$options,$true))
        Assert-TideOverlay ($screen.Contains($lobbyPanel) -and $lobbyPanel.Contains($button)) "lobby control off screen at $size"
        Assert-TideOverlay ($screen.Contains($panel) -and $panel.Contains($corner)) "panel off screen at $size waiting=$waiting"
        Assert-TideOverlay ($panel.Contains($button) -and $button.Width -gt 0 -and $button.Height -gt 0) "button outside panel at $size waiting=$waiting"
    }
}
Write-Output 'PASS waiting and full panel hit areas at five resolutions'

function Send-TidePreviewMouse($Form,[string]$Method,[int]$X,[int]$Y,[Windows.Forms.MouseButtons]$Button) {
    # Preview coordinates include a 54-pixel tab bar above the simulated game.
    $eventArgs = [Windows.Forms.MouseEventArgs]::new($Button,1,$X,($Y+54),0)
    $previewType.GetMethod($Method,$instance).Invoke($Form,@($eventArgs))
}

function Test-TidePreview([string]$Mode,[bool]$Cards) {
    $options.cards = $Cards
    $form = $previewType.GetConstructors($instance)[0].Invoke(@($stats,$options,$Mode))
    try {
        $form.ClientSize = [Drawing.Size]::new(1280,774)
        $size = [Drawing.Size]::new($form.ClientSize.Width,($form.ClientSize.Height-54))
        $scale = [single]$scaleFor.Invoke($null,@($size))
        $corner = $cornerFor.Invoke($null,@($size,$scale))
        $lobby = $Mode -eq 'lobby'
        $page = $previewType.GetField('page',$instance)
        $open = $previewType.GetField('open',$instance)
        $confirmed = $previewType.GetField('lobbyConfirmed',$instance)
        $initialPage = if ($lobby) { 0 } else { 1 }
        Assert-TideOverlay ($page.GetValue($form) -eq $initialPage) "initial page $Mode"
        if ($lobby) {
            Assert-TideOverlay (!$confirmed.GetValue($form) -and !$open.GetValue($form)) 'lobby starts collapsed without a champion'
        }
        Send-TidePreviewMouse $form OnMouseMove ($corner.X+12) ($corner.Y+12) None
        Assert-TideOverlay ($open.GetValue($form)) "hover opens $Mode"
        $button = $buttonFor.Invoke($null,@($size,$scale,$lobby))
        $x = $button.X + [int]($button.Width/2)
        $y = $button.Y + [int]($button.Height/2)
        Send-TidePreviewMouse $form OnMouseMove $x $y None
        Send-TidePreviewMouse $form OnMouseDown $x $y Right
        Assert-TideOverlay ($page.GetValue($form) -eq $initialPage -and (!$lobby -or !$confirmed.GetValue($form))) 'right click is ignored'
        Send-TidePreviewMouse $form OnMouseDown $x $y Left
        if ($lobby) {
            Assert-TideOverlay ($confirmed.GetValue($form) -and $page.GetValue($form) -eq 0) 'hero rescan confirms in place'
        } elseif ($Cards) {
            Assert-TideOverlay ($page.GetValue($form) -eq 2) 'card rescan opens card preview'
        } else {
            Assert-TideOverlay ($page.GetValue($form) -eq 1) 'card rescan disabled'
        }
        Assert-TideOverlay (!$form.Visible) 'preview must remain hidden'
        Write-Output "PASS $Mode preview with cards=$Cards"
    } finally { $form.Dispose() }
}

foreach ($cards in @($false,$true)) {
    Test-TidePreview lobby $cards
    Test-TidePreview panel $cards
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
} finally { $layer.Dispose() }
