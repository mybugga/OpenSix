# Makes the RSA key pair that signs OpenSix updates, once per project, and gives it to the GitHub repository. Needs gh,
# signed in to the repository, and openssl (Git for Windows has it).
#   powershell -ExecutionPolicy Bypass -File tools/updates/new-update-key.ps1 -Repository owner/repo -Backup <folder outside the repository>
# The private key becomes the Actions secret OPENSIX_UPDATE_KEY and the public key the variable OPENSIX_UPDATE_PUBLIC_KEY.
# Installed copies trust only this pair, so keep the backup: with another key they can no longer update themselves.
param(
    [Parameter(Mandatory)] [string] $Repository,
    [Parameter(Mandatory)] [string] $Backup
)
$ErrorActionPreference = 'Stop'
$openssl = (Get-Command openssl -ErrorAction SilentlyContinue).Source
if (-not $openssl) { $openssl = Join-Path $env:ProgramFiles 'Git\mingw64\bin\openssl.exe' }
$folder = (New-Item -ItemType Directory -Force $Backup).FullName
$private = Join-Path $folder 'opensix-update-private.der'
$public = Join-Path $folder 'opensix-update-public.der'
if (-not (Test-Path $private)) {
    $pem = Join-Path $folder 'opensix-update-private.pem'
    & $openssl genpkey -quiet -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out $pem
    if ($LASTEXITCODE) { throw 'openssl made no key.' }
    & $openssl pkcs8 -topk8 -nocrypt -in $pem -outform DER -out $private
    if ($LASTEXITCODE) { throw 'openssl could not write the key as PKCS#8.' }
    Remove-Item $pem
}
& $openssl pkey -inform DER -in $private -pubout -outform DER -out $public
if ($LASTEXITCODE) { throw "openssl could not read $private." }
# Through a file: Windows PowerShell can put a byte order mark before text it pipes, which spoils the key.
$secret = Join-Path $folder 'secret.env'
try {
    [IO.File]::WriteAllText($secret, "OPENSIX_UPDATE_KEY=" + [Convert]::ToBase64String([IO.File]::ReadAllBytes($private)))
    gh secret set -f $secret --repo $Repository
} finally {
    Remove-Item $secret
}
if ($LASTEXITCODE) { throw "The secret was not set. Run this again: it uses the key in $folder." }
gh variable set OPENSIX_UPDATE_PUBLIC_KEY --repo $Repository --body ([Convert]::ToBase64String([IO.File]::ReadAllBytes($public)))
if ($LASTEXITCODE) { throw "The variable was not set. Run this again: it uses the key in $folder." }
Write-Host "Updates of $Repository are signed from now on. Keep the backup in $folder."
