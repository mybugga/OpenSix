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

# GTA VI through larp: xinput1_4.dll beside larp.exe finds the game folder in larp's options.ini.
$larpFake = Join-Path $repo "artifacts\plugins-build\test\fake_larp.exe"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("opensix-larp-test-" + [guid]::NewGuid().ToString("N"))
$game = "$work\game"
New-Item -ItemType Directory -Force "$work\larp\bin", "$work\larp\logs", "$game\pack\story000", "$game\mods\pack\story000", "$game\mods\data\ttdb", "$game\data\ttdb" | Out-Null
Copy-Item $larpFake "$work\larp\bin\larp.exe"
Copy-Item (Join-Path $repo "artifacts\plugins\gta6-larp\xinput1_4.dll") "$work\larp\bin"
# As larp's own options.ini: UTF-8 with a byte order mark, comment lines, the folder after "game_dir =".
[System.IO.File]::WriteAllText("$work\larp\options.ini", "; larp's options`r`n; game_dir = C:\not\this`r`ngame_dir = $game`r`nframe_rate = 60`r`n", (New-Object System.Text.UTF8Encoding $true))
Set-Content "$game\packs.rpf" "ORIGINAL packs" -NoNewline
New-Item -ItemType Directory -Force "$game\mods" | Out-Null
Set-Content "$game\mods\packs.rpf" "MODS packs copy" -NoNewline
Set-Content "$game\pack\story000\story000.rpf" "ORIGINAL story" -NoNewline
Set-Content "$game\mods\pack\story000\story000.rpf" "MODS story copy" -NoNewline
Set-Content "$game\data\ttdb\peds.ttpf" "ORIGINAL textures" -NoNewline
Set-Content "$game\mods\data\ttdb\peds.ttpf" "MODS textures" -NoNewline
Set-Content "$game\common.rpf" "ORIGINAL common" -NoNewline
$output = & "$work\larp\bin\larp.exe" "$game\packs.rpf" "\\?\$game\pack\story000\story000.rpf" "$game\data\ttdb\peds.ttpf" "$game\common.rpf" 2>&1 | Out-String
Write-Host "--- larp xinput1_4.dll"
Write-Host $output.Trim()
Check "larp archive goes to mods" ($output -match 'packs.rpf => MODS packs copy \[size 15\]')
Check "larp nested path and \\?\ form go to mods" ($output -match 'story000.rpf => MODS story copy')
Check "larp loose files go to mods too" ($output -match 'peds.ttpf => MODS textures')
Check "larp file without a mods copy stays" ($output -match 'common.rpf => ORIGINAL common')
Check "larp controller calls reach the system" ($output -match 'xinput => system')
Check "larp log lists the redirect" ((Get-Content "$work\larp\logs\opensix-mods.log" -Raw) -match 'mods\\packs.rpf')
# Without a mods folder nothing is hooked and no log is written.
Remove-Item -Recurse -Force "$game\mods", "$work\larp\logs\opensix-mods.log"
$output = & "$work\larp\bin\larp.exe" "$game\packs.rpf" 2>&1 | Out-String
Check "larp without a mods folder reads the originals" ($output -match 'packs.rpf => ORIGINAL packs' -and $output -match 'xinput => system' -and -not (Test-Path "$work\larp\logs\opensix-mods.log"))
Check "larp without an asi folder loads no plugins" (-not (Test-Path "$work\larp\logs\opensix-asi.log"))

# ASI plugins in <game>\asi load once the game image is mapped, with no "mods" folder needed.
$testAsi = Join-Path $repo "artifacts\plugins-build\test\test_asi.dll"
New-Item -ItemType Directory -Force "$game\asi" | Out-Null
Copy-Item $testAsi "$game\asi\test.asi"
Copy-Item $testAsi "$work\larp\bin\larp-image-test.dll"
$output = & "$work\larp\bin\larp.exe" "$game\packs.rpf" 2>&1 | Out-String
Write-Host "--- larp ASI loader"
Write-Host $output.Trim()
$asiLog = Get-Content "$work\larp\logs\opensix-asi.log" -Raw
Write-Host $asiLog.Trim()
Check "larp loads asi plugins after the game image" ($output -match 'asi test.asi \(image: yes\)')
Check "larp asi log lists the plugin" ($asiLog -match 'larp-image-test.dll' -and $asiLog -match 'Loaded ".*\\asi\\test.asi"')
Check "larp with asi plugins still reaches the system" ($output -match 'packs.rpf => ORIGINAL packs' -and $output -match 'xinput => system')
Remove-Item -Recurse -Force $work

if ($failures -gt 0) { Write-Host "$failures failed"; exit 1 }
Write-Host "all passed"
