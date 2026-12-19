# Offline Windows PowerShell 5.1 check. Load the client without invoking Main or showing a window.
param([string]$ExePath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Web.Extensions
$root = (Resolve-Path -LiteralPath (Split-Path -LiteralPath $PSScriptRoot)).Path
if (-not $ExePath) {
    $name = -join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
    $ExePath = Join-Path $root "bin\$name.exe"
}
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ExePath).Path))
$static = [Reflection.BindingFlags]'Static,Public,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
$assembly.GetType('Tide.Program',$true).GetField('SiteDirectory',$static).SetValue($null,$root)
$type = $assembly.GetType('Tide.OverlayData',$true)
$top = $type.GetMethod('TopEquipment',$static)
$starts = $type.GetMethod('StarterChoices',$static)
if (!$top -or !$starts) { throw 'Rebuild the client with TopEquipment and StarterChoices before testing.' }
$stats = $type.GetConstructors($instance)[0].Invoke(@([string](Join-Path $root 'data\stats.json')))
$heroes = $type.GetField('Heroes',$instance).GetValue($stats)
$json = [Web.Script.Serialization.JavaScriptSerializer]::new()

function Assert-TideRows($Method,$Hero,[object[]]$Expected,[string]$Case) {
    $actual = $Method.Invoke($null,(,$Hero))
    if ($actual -isnot [object[][]] -or $actual.Length -ne $Expected.Length) {
        throw "FAIL $($Method.Name) $Case expected $($Expected.Length) rows"
    }
    for ($i=0; $i -lt $actual.Length; $i++) {
        $want = $Expected[$i]
        $got = $actual[$i]
        if ($got.Length -ne 3 -or ($got[0] -join ',') -cne ($want[0] -join ',') -or
            $got[1] -ne $want[1] -or $got[2] -ne $want[2]) {
            throw "FAIL $($Method.Name) $Case row $i has different IDs, win rate or sample count"
        }
    }
}

# Compute reference rows independently from the bundled snapshot. Compare entire
# rows so that rates, sample counts and item quantities must stay together.
if ($heroes.Count -lt 173) { throw "Incomplete snapshot: $($heroes.Count) heroes" }
$byGames = @{Expression={$_[2]};Descending=$true}
$byWin = @{Expression={$_[1]};Descending=$true}
foreach ($id in $heroes.Keys) {
    $hero = $heroes[$id]
    $items = @($hero['items'] | Sort-Object -Property $byGames | Select-Object -Skip 4 |
        Where-Object { $_[2] -ge 10000 } | Sort-Object -Property $byWin,$byGames | Select-Object -First 8)
    Assert-TideRows $top $hero $items "hero $id"

    $choices = @($hero['starters'] | Sort-Object -Property $byGames)
    $expected = @()
    if ($choices.Count) {
        $expected += ,$choices[0]
        $main = ($choices[0][0] | Sort-Object) -join ','
        $expected += @($choices | Where-Object {
            $_[2] -ge 3000 -and (($_[0] | Sort-Object) -join ',') -ne $main
        } | Sort-Object -Property $byWin,$byGames | Select-Object -First 1)
    }
    Assert-TideRows $starts $hero $expected "hero $id"
}
Write-Output "PASS equipment and starter rankings for $($heroes.Count) heroes"

# Explicit thresholds and ties, independent of changing live champion statistics.
$cases = $json.DeserializeObject(@'
{
  "gear":{"items":[[9,0.99,9999],[1,0.91,50000],[2,0.92,40000],[3,0.93,30000],
    [4,0.94,20000],[5,0.60,10000],[6,0.60,10001],[7,0.61,10000]]},
  "repeat":{"starters":[[[2,1],0.55,5000],[[1,2],0.99,4500],[[1,1,2],0.62,3000],[[7],0.98,2999]]},
  "tie":{"starters":[[[1],0.77,9000],[[2],0.62,3000],[[3],0.62,4000]]},
  "single":{"starters":[[[5],0.50,2000],[[6],0.99,5]]},
  "empty":{"items":[],"starters":[]}
}
'@)
$rows = $cases['gear']['items']
Assert-TideRows $top $cases['gear'] $rows[7,6,5] 'common items excluded, threshold inclusive, ties by games'
$rows = $cases['repeat']['starters']
Assert-TideRows $starts $cases['repeat'] $rows[0,2] 'ignore order but preserve multiplicity and accept 3000 games'
$rows = $cases['tie']['starters']
Assert-TideRows $starts $cases['tie'] $rows[0,2] 'best alternative even when the most common starter wins more'
Assert-TideRows $starts $cases['single'] (,$cases['single']['starters'][0]) 'no low-sample alternative'
Assert-TideRows $top $cases['empty'] @() 'no items'
Assert-TideRows $starts $cases['empty'] @() 'no starters'
Assert-TideRows $starts $cases['gear'] @() 'optional starters missing'
Write-Output 'PASS sample boundaries, ranking ties, repeated items, alternative selection and missing rows'
