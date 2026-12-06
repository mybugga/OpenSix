# Tests the ASI loaders and OpenSix.asi with a stand-in game executable.
#   cmake --build artifacts/plugins-build --config Release
#   powershell -File plugins/tests/run.ps1
$ErrorActionPreference = "Stop"
$repo = Split-Path (Split-Path $PSScriptRoot)
$plugins = Join-Path $repo "artifacts\plugins\gtav"
$fake = Join-Path $repo "artifacts\plugins-build\test\fake_game.exe"
$failures = 0

function Check($name, $condition) {
    if ($condition) { Write-Host "ok   $name" } else { Write-Host "FAIL $name"; $script:failures++ }
}

foreach ($loader in "dinput8.dll", "version.dll") {
    $game = Join-Path ([System.IO.Path]::GetTempPath()) ("opensix-plugin-test-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force "$game\update", "$game\mods\update", "$game\mods\x64" | Out-Null
    Copy-Item $fake "$game\GTA5.exe"
    Copy-Item (Join-Path $plugins $loader) $game
    Copy-Item (Join-Path $plugins "OpenSix.asi") $game
    Set-Content "$game\update\update.rpf" "ORIGINAL update" -NoNewline
    Set-Content "$game\mods\update\update.rpf" "MODS update copy" -NoNewline
    Set-Content "$game\x64a.rpf" "ORIGINAL x64a" -NoNewline
    Set-Content "$game\loose.txt" "ORIGINAL loose" -NoNewline
    New-Item -ItemType Directory -Force "$game\mods" | Out-Null
    Set-Content "$game\mods\loose.txt" "MODS loose" -NoNewline

    Push-Location $game
    $output = & "$game\GTA5.exe" "update/update.rpf" "x64a.rpf" "loose.txt" "$game\update\update.rpf" 2>&1 | Out-String
    Pop-Location
    Write-Host "--- $loader"
    Write-Host $output.Trim()
    Check "$loader loads OpenSix.asi" ((Get-Content "$game\asiloader.log" -Raw) -match 'OpenSix\.asi')
    Check "$loader relative archive path goes to mods" ($output -match 'update/update.rpf => MODS update copy \[size 16\]')
    Check "$loader absolute archive path goes to mods" ($output -match [regex]::Escape("$game\update\update.rpf") + ' => MODS update copy')
    Check "$loader archive without a mods copy stays" ($output -match 'x64a.rpf => ORIGINAL x64a')
    Check "$loader loose files are never redirected" ($output -match 'loose.txt => ORIGINAL loose')
    Check "$loader log lists the redirect" ((Get-Content "$game\OpenSix.log" -Raw) -match 'mods\\update\\update.rpf')
    Remove-Item -Recurse -Force $game
}

# Any other executable only gets the proxy: no plugins, no log.
$other = Join-Path ([System.IO.Path]::GetTempPath()) ("opensix-plugin-test-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $other | Out-Null
Copy-Item $fake "$other\Launcher.exe"
Copy-Item (Join-Path $plugins "version.dll") $other
Copy-Item (Join-Path $plugins "OpenSix.asi") $other
Push-Location $other
& "$other\Launcher.exe" | Out-Null
Pop-Location
Check "other processes are left alone" (-not (Test-Path "$other\asiloader.log") -and -not (Test-Path "$other\OpenSix.log"))
Remove-Item -Recurse -Force $other

if ($failures -gt 0) { Write-Host "$failures failed"; exit 1 }
Write-Host "all passed"
