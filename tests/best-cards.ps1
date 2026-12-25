# Windows PowerShell 5.1. Load the EXE as an assembly, never start the app.
param([string]$ExePath)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Web.Extensions
$root=(Resolve-Path -LiteralPath (Split-Path -LiteralPath $PSScriptRoot)).Path
if (!$ExePath) {
    $appName=-join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)
    $ExePath=Join-Path $root "bin\$appName.exe"
}
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ExePath).Path))
$instance=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$app.GetType('Tide.Program').GetField('SiteDirectory','Static,NonPublic,Public').SetValue($null,$root)
$type=$app.GetType('Tide.OverlayData')
$best=$type.GetMethod('BestCards',$instance)
$cardRank=$type.GetMethod('CardRank',$instance)
if (!$best) { throw 'Missing OverlayData.BestCards. Rebuild the client before running this test.' }
if (!$cardRank) { throw 'Missing OverlayData.CardRank. Rebuild the client before running this test.' }
$stats=$type.GetConstructors($instance)[0].Invoke(@([string](Join-Path $root 'data\stats.json')))
$heroes=$type.GetField('Heroes',$instance).GetValue($stats)

# Lobby colours must agree with the rounded text at each boundary.
$band=$type.GetMethod('LobbyRateBand',[Reflection.BindingFlags]'Static,NonPublic')
foreach ($case in @(@(0.4804,-1),@(0.4805,0),@(0.503,0),@(0.5194,0),@(0.5195,1),@(0.542,1))) {
    if ($band.Invoke($null,@($case[0])) -ne $case[1]) { throw "Wrong lobby colour for $($case[0])" }
}
Write-Output 'PASS lobby win rate bands and display rounding'

# One bit per displayed slot. Comparisons must preserve empty slots and ties.
function Assert-BestCards([string]$hero,[string[]]$ids,[int]$round,[string]$want,[string]$test) {
    $mask=$best.Invoke($stats,@($hero,$ids,$round))
    if ($mask -isnot [bool[]]) { throw "FAIL $test did not return bool[]" }
    $got=-join ($mask | ForEach-Object { [int]$_ })
    if ($got -cne $want) {
        throw "FAIL $test hero=$hero round=$round cards=[$($ids -join ',')] expected [$want] got [$got]"
    }
}

# Check the real four choices against the current snapshot. Compare displayed
# percentages independently so this test remains valid when the snapshot changes.
$offer=[string[]]@('1349','1053','1243','1048')
$nocturne=$heroes['56']['augments']
foreach ($stage in 0..4) {
    $displayed=foreach ($id in $offer) {
        $rows=$nocturne[$id]
        $row=$rows[0]
        if ($stage -lt $rows.Length -and $null -ne $rows[$stage]) { $row=$rows[$stage] }
        $percent=([double]$row[0]*100).ToString('0.0',[Globalization.CultureInfo]::InvariantCulture)
        [double]::Parse($percent,[Globalization.CultureInfo]::InvariantCulture)
    }
    $max=($displayed | Measure-Object -Maximum).Maximum
    $want=-join ($displayed | ForEach-Object { [int]($_ -eq $max) })
    Assert-BestCards '56' $offer $stage $want 'Nocturne'
    Write-Output "PASS Nocturne round $stage [$($displayed -join ', ')] best [$want]"
}

# Replace only the in-memory test data. The high pair rate and the ordinary
# row for a missing Pentakill skill must never affect the main comparison.
$fixture=[Web.Script.Serialization.JavaScriptSerializer]::new().DeserializeObject(@'
{
  "hero":{
    "augments":{
      "1349":[[0.52011,800],[0.47,25],[0.61,200]],
      "1053":[[0.52043,100],[0.57,55],null],
      "1243":[[0.49,150],[0.48,20],[0.58,40]],
      "1048":[[0.55,95],null,[0.515,60]],
      "1049":[[0.96,0]], "1050":[[0,6]], "1051":[[1.2,25]],
      "3173":[[0.99,9999]]
    },
    "pairs":[[1243,2141,0.98,5000]]
  },
  "mixed":{"augments":{
    "3131":[[0.60,200],[0.99,200]],
    "1004":[[0.60,800]], "900":[[0.60,800]], "1077":[[0.61,199]],
    "1053":[null,[0.98,1000]]
  }},
  "skills":{"999999":{"3170":[0.52004,9000],"3171":[0.52016,1600],"3172":[0.52024,30,true]}}
}
'@)
$hero='999999'
$heroes[$hero]=$fixture['hero']
$heroes['999998']=$fixture['mixed']
$type.GetField('pentakill',$instance).SetValue($stats,$fixture['skills'])

# Board rank is independent of offered slots, selected round and the display
# rounding used for crowns. Check the denominator even for unranked entries.
function Assert-CardRank([string]$champion,[string]$id,[int]$minimum,[int]$expected,[int]$total) {
    $arguments=[object[]]@($champion,$id,$minimum,0)
    $actual=$cardRank.Invoke($stats,$arguments)
    if ($actual -ne $expected -or $arguments[3] -ne $total) {
        throw "FAIL hero=$champion id=$id minimum=$minimum expected $expected/$total got $actual/$($arguments[3])"
    }
}
Assert-CardRank 'unknown' '3131' 200 0 0
Assert-CardRank $hero '1053' 0 2 5
Assert-CardRank $hero '1349' 0 3 5
Assert-CardRank $hero '1050' 0 5 5
Assert-CardRank $hero '3173' 0 0 5
Assert-CardRank $hero '1053' 200 0 1
Assert-CardRank $hero '1349' 200 1 1
Assert-CardRank '999998' '900' 200 1 3
Assert-CardRank '999998' '1004' 200 2 3
Assert-CardRank '999998' '3131' 200 3 3
Assert-CardRank '999998' '1077' 200 0 3
Assert-CardRank '999998' '1053' 200 0 3
Assert-CardRank '999998' 'unknown' 200 0 3
Assert-CardRank '999998' '1077' 0 1 4
Assert-CardRank '999998' '3131' 1000 0 0
Assert-CardRank $hero '1349' 0 3 5
Write-Output 'PASS all-rarity ranks, raw rates, sample filters, ties and hero changes'

Assert-BestCards $hero @() 0 '' 'empty offer'
Assert-BestCards $hero @('','','') 0 '000' 'empty slots'
Assert-BestCards 'unknown' $offer 0 '0000' 'unknown hero'
Assert-BestCards $hero @('1053') 0 '0' 'only one card'
Assert-BestCards $hero @('','1053','unknown') 0 '000' 'only one measured card'
Assert-BestCards $hero @('1349','','1053','1243') 0 '1010' 'displayed tie across empty slot'
Assert-BestCards $hero @('1349','1053','1243') 1 '010' 'round beats overall and pair'
Assert-BestCards $hero @('1349','1048','1243') 1 '010' 'missing round uses overall'
Assert-BestCards $hero @('1349','1053','1243') 2 '100' 'changed round'
Assert-BestCards $hero $offer 0 '0001' 'four cards'
Assert-BestCards $hero @('1349','1053','1243','') 0 '1100' 'reroll removes winner'
Assert-BestCards $hero @('1048','1349','1053','1243') 0 '1000' 'winner moved slots'
Assert-BestCards $hero @('1049','1243','') 0 '000' 'zero sample size is not a measured rate'
Assert-BestCards $hero @('1051','1050','1243') 0 '001' 'invalid rate excluded, measured zero valid'
Write-Output 'PASS ordinary precision, rounds, rerolls, ties, missing and invalid rates'

Assert-BestCards $hero @('3170','3171','3172','3173') 1 '0110' 'two decimals and small-sample tie'
Assert-BestCards $hero @('3173','3170','3171') 2 '001' 'missing skill never uses ordinary data'
Assert-BestCards $hero @('3173','3172','') 0 '000' 'only one measured skill'
Assert-BestCards '56' @('3170','3171','3172','3173') 0 '0000' 'missing skill table for hero'
Write-Output 'PASS Pentakill precision, ties and separate missing samples'
