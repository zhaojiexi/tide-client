[CmdletBinding(DefaultParameterSetName='Local')]
param(
    [Parameter(ParameterSetName='Local')][switch]$Initialize,
    [Parameter(Mandatory,ParameterSetName='Actions')][switch]$FromGitHub
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Security
$root = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)
$keyDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'TideMayhemPublisher'
$secret = Join-Path $keyDir 'signing-key.dpapi'
$public = Join-Path $root 'native\update-key.xml'
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider(3072)
$rsa.PersistKeyInCsp = $false
try {
    if ($Initialize) {
        if ((Test-Path -LiteralPath $secret) -or (Test-Path -LiteralPath $public)) {
            throw 'Signing identity already exists. Never replace the key of an existing client.'
        }
        [void][IO.Directory]::CreateDirectory($keyDir)
        $bytes = [Security.Cryptography.ProtectedData]::Protect($rsa.ExportCspBlob($true), $null, 'CurrentUser')
        $stream = [IO.File]::Open($secret, 'CreateNew', 'Write', 'None')
        try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
        [IO.File]::WriteAllText($public, $rsa.ToXmlString($false), $utf8)
        Write-Output 'Initialized a user-protected release key and exported only its public part.'
        return
    }
    $blob = $null
    try {
        if ($FromGitHub) {
            if ($env:GITHUB_ACTIONS -cne 'true' -or
                $env:GITHUB_WORKFLOW_REF -cne 'zhaojiexi/tide-client/.github/workflows/release.yml@refs/heads/main' -or
                $env:GITHUB_REPOSITORY -cne 'zhaojiexi/tide-client' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
                $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:GITHUB_ACTOR -cne 'zhaojiexi' -or
                $env:GITHUB_TRIGGERING_ACTOR -cne 'zhaojiexi' -or $env:GITHUB_JOB -cnotin @('check','publish')) {
                throw 'Signing requires the owner-approved manual release workflow on main.'
            }
            if ([string]::IsNullOrWhiteSpace($env:TIDE_SIGNING_KEY)) { throw 'Missing protected environment signing secret.' }
            $blob = [Convert]::FromBase64String($env:TIDE_SIGNING_KEY)
        } else {
            if (-not (Test-Path -LiteralPath $secret)) {
                throw 'Use GitHub Actions > Release Tide from main, or sign with the original Windows publisher account.'
            }
            $blob = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret), $null, 'CurrentUser')
        }
        $rsa.ImportCspBlob($blob)
    } finally {
        if ($FromGitHub) { $env:TIDE_SIGNING_KEY = $null }
        if ($null -ne $blob) { [Array]::Clear($blob,0,$blob.Length) }
    }
    if ($rsa.PublicOnly -or $rsa.KeySize -ne 3072) { throw 'Unexpected signing key type.' }
    if ($rsa.ToXmlString($false) -cne [IO.File]::ReadAllText($public).Trim()) { throw 'Signing identity mismatch.' }
    $version = [IO.File]::ReadAllText((Join-Path $root 'VERSION')).Trim()
    $exe = Join-Path $root ('bin\' + (-join [char[]](0x6F6E,0x6C50,0x6D77,0x6597)) + '.exe')
    if ($version -notmatch '^\d+\.\d+\.\d+$' -or [Reflection.AssemblyName]::GetAssemblyName($exe).Version.ToString() -ne "$version.0") {
        throw 'Build the current version before signing.'
    }
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    $size = (Get-Item -LiteralPath $exe).Length
    $body = "TideMayhem|stable|win-x64|TideMayhem-win-x64.exe|$version|$size|$hash"
    $signature = [Convert]::ToBase64String($rsa.SignData($utf8.GetBytes($body), 'SHA256'))
    $metadata = [ordered]@{ version = $version; size = $size; sha256 = $hash; signature = $signature }
    [IO.File]::WriteAllText((Join-Path $root 'bin\tide-update.json'), ($metadata | ConvertTo-Json -Compress), $utf8)
    Write-Output "Signed TideMayhem $version ($size bytes), SHA256 $hash"
} finally { $rsa.Dispose() }
