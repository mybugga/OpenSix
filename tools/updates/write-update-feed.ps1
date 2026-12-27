# Writes update.json, the release feed the app reads (see "Release feed" in docs/FEATURES.md):
#   pwsh tools/updates/write-update-feed.ps1 -Setup OpenSix-1.2.0-setup.exe -Version 1.2.0 -Repository https://github.com/owner/repo -Out update.json
# OPENSIX_UPDATE_KEY (base64 PKCS#8 RSA private key) signs the setup and OPENSIX_UPDATE_PUBLIC_KEY, the key the app was
# built with, checks that signature. Without them the feed only names the version, and the app opens the release page.
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Repository,
    [Parameter(Mandatory)] [string] $Out
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "The version must look like 1.2.0, not '$Version'." }

$feed = [ordered]@{ version = $Version; releaseUrl = "$Repository/releases/tag/v$Version" }
$private = $env:OPENSIX_UPDATE_KEY
$public = $env:OPENSIX_UPDATE_PUBLIC_KEY
if ([bool]$private -ne [bool]$public) { throw 'Set both OPENSIX_UPDATE_KEY and OPENSIX_UPDATE_PUBLIC_KEY, or neither.' }
if ($private) {
    $file = Get-Item $Setup
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToUpperInvariant()
    $message = [Text.Encoding]::UTF8.GetBytes("OpenSix setup`n$Version.0`n$($file.Length)`n$hash`n")
    $read = 0
    $signer = [Security.Cryptography.RSA]::Create()
    $signer.ImportPkcs8PrivateKey([Convert]::FromBase64String($private), [ref]$read)
    $signature = $signer.SignData($message, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $checker = [Security.Cryptography.RSA]::Create()
    $checker.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($public), [ref]$read)
    if (-not $checker.VerifyData($message, $signature, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)) {
        throw 'OPENSIX_UPDATE_KEY and OPENSIX_UPDATE_PUBLIC_KEY are not a pair: installed copies would refuse this update.'
    }
    $feed.installer = [ordered]@{
        url = "$Repository/releases/download/v$Version/$($file.Name)"
        size = $file.Length
        sha256 = $hash
        signature = [Convert]::ToBase64String($signature)
    }
} else {
    Write-Warning 'No update key: installed copies will open the release page instead of updating themselves.'
}
$feed | ConvertTo-Json | Set-Content $Out -Encoding utf8NoBOM
