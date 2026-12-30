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
# The stand-in has a name of its own: OpenSix takes a running larp.exe for the game and refuses to install.
# Problems would also show a message box; the tests read them from the log and the status file instead.
$env:OPENSIX_NO_MESSAGES = "1"
$larpFake = Join-Path $repo "artifacts\plugins-build\test\fake_larp.exe"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("opensix-larp-test-" + [guid]::NewGuid().ToString("N"))
$game = "$work\game"
New-Item -ItemType Directory -Force "$work\larp\bin", "$work\larp\logs", "$game\pack\story000", "$game\mods\pack\story000", "$game\mods\data\ttdb", "$game\data\ttdb" | Out-Null
Copy-Item $larpFake "$work\larp\bin\larp-standin.exe"
Copy-Item (Join-Path $repo "artifacts\plugins\gta6-larp\xinput1_4.dll") "$work\larp\bin"
# OpenSix takes a plugin that doesn't name this store for one from before it made room for added files (ModsFolder.KeepsStoreSizes).
Check "larp plugin names the game's store of particle dictionaries" (
    [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes("$work\larp\bin\xinput1_4.dll")).Contains("PtFxAssetStore"))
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
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" "\\?\$game\pack\story000\story000.rpf" "$game\data\ttdb\peds.ttpf" "$game\common.rpf" 2>&1 | Out-String
Write-Host "--- larp xinput1_4.dll"
Write-Host $output.Trim()
Check "larp archive goes to mods" ($output -match 'packs.rpf => MODS packs copy \[size 15\]')
Check "larp nested path and \\?\ form go to mods" ($output -match 'story000.rpf => MODS story copy')
Check "larp loose files go to mods too" ($output -match 'peds.ttpf => MODS textures')
Check "larp file without a mods copy stays" ($output -match 'common.rpf => ORIGINAL common')
Check "larp controller calls reach the system" ($output -match 'xinput => system')
Check "larp log lists the redirect" ((Get-Content "$work\larp\logs\opensix-mods.log" -Raw) -match 'mods\\packs.rpf')
Check "larp tells plugins that the console isn't open" ($output -match 'console open => 0')
Check "larp console is off without a console.ini" ((Get-Content "$work\larp\logs\opensix-mods.log" -Raw) -match 'Console: off \(no key in .*console\.ini\)')
$status = Get-Content "$work\larp\logs\opensix-status.txt" -Raw
Check "larp status names the game folder" ($status -match [regex]::Escape("game_dir=$game") -and $status -notmatch 'problem=')
$loader = Get-Content "$game\mods\opensix\state\loader.txt" -Raw
Check "larp records where it runs from in the mods folder" ($loader -match [regex]::Escape("folder=$work\larp\bin") -and $loader -match 'version=\d+\.\d+\.\d+')
# Without a mods folder nothing is hooked; the log says why.
Remove-Item -Recurse -Force "$game\mods", "$work\larp\logs\opensix-mods.log"
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Check "larp without a mods folder reads the originals" ($output -match 'packs.rpf => ORIGINAL packs' -and $output -match 'xinput => system')
Check "larp without a mods folder says so in the log" ((Get-Content "$work\larp\logs\opensix-mods.log" -Raw) -match 'There is no mods folder')
Check "larp without an asi folder loads no plugins" (-not (Test-Path "$work\larp\logs\opensix-asi.log"))

# ASI plugins in <game>\asi load once the game image is mapped, with no "mods" folder needed.
$testAsi = Join-Path $repo "artifacts\plugins-build\test\test_asi.dll"
New-Item -ItemType Directory -Force "$game\asi" | Out-Null
Copy-Item $testAsi "$game\asi\test.asi"
Copy-Item $testAsi "$work\larp\bin\larp-image-test.dll"
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Write-Host "--- larp ASI loader"
Write-Host $output.Trim()
$asiLog = Get-Content "$work\larp\logs\opensix-asi.log" -Raw
Write-Host $asiLog.Trim()
Check "larp loads asi plugins after the game image" ($output -match 'asi test.asi \(image: yes\)')
Check "larp asi log lists the plugin" ($asiLog -match 'larp-image-test.dll' -and $asiLog -match 'Loaded ".*\\asi\\test.asi"')
Check "larp with asi plugins still reaches the system" ($output -match 'packs.rpf => ORIGINAL packs' -and $output -match 'xinput => system')

# Plugins written for ScriptHookVI need OpenSix's ScriptHookVI.dll beside larp.exe, which forwards to xinput1_4.dll.
Copy-Item (Join-Path $repo "artifacts\plugins-build\test\test_shv.asi") "$game\asi\test_shv.asi"
$env:OPENSIX_TEST_WAIT_MS = "1000"
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Remove-Item Env:OPENSIX_TEST_WAIT_MS
Check "larp answers a plugin's questions for keys" ($output -match 'asi keys => xinput1_4\.dll')
Check "larp's own questions for keys are answered too" ($output -match 'larp keys => xinput1_4\.dll')
Check "larp without ScriptHookVI.dll can't load ScriptHookVI scripts" ($output -notmatch 'shv test_shv.asi' -and
    (Get-Content "$work\larp\logs\opensix-asi.log" -Raw) -match 'test_shv.asi" failed to load')
Copy-Item (Join-Path $repo "artifacts\plugins\gta6-larp\ScriptHookVI.dll") "$work\larp\bin"
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Write-Host "--- larp ScriptHookVI"
Write-Host $output.Trim()
$asiLog = Get-Content "$work\larp\logs\opensix-asi.log" -Raw
Write-Host $asiLog.Trim()
Check "larp loads OpenSix's ScriptHookVI.dll before the plugins" ($asiLog -match 'ScriptHookVI.dll" \(OpenSix''s, runs ScriptHookVI scripts\)')
Check "larp ScriptHookVI scripts register through xinput1_4.dll" ($output -match 'shv test_shv.asi registered' -and $asiLog -match 'ScriptHookVI: test_shv.asi registered a script')
Check "larp with ScriptHookVI scripts still loads the other plugins" ($output -match 'asi test.asi \(image: yes\)')
# shviReloadPlugins unloads the ScriptHookVI plugins and loads them again; shviRequestUnload unloads them and stops.
$env:OPENSIX_TEST_WAIT_MS = "2000"
$env:OPENSIX_TEST_SHV = "reload"
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
$asiLog = Get-Content "$work\larp\logs\opensix-asi.log" -Raw
Check "larp ScriptHookVI reload loads the script plugin again" ([regex]::Matches($output, 'shv test_shv.asi registered').Count -eq 2 -and
    $asiLog -match 'reloaded, 1 plugins unloaded and 1 loaded')
Check "larp ScriptHookVI reload is over for the scripts it starts" ($output -notmatch 'registered, shutting down 1')
$env:OPENSIX_TEST_SHV = "unload"
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
$asiLog = Get-Content "$work\larp\logs\opensix-asi.log" -Raw
Check "larp ScriptHookVI unload stops and lets go of ScriptHookVI.dll" ($asiLog -match 'stopped, 1 plugins unloaded' -and $asiLog -match 'Let go of ".*ScriptHookVI.dll"')
Remove-Item Env:OPENSIX_TEST_SHV, Env:OPENSIX_TEST_WAIT_MS

# No game folder anywhere: nothing loads, and the log and status file say where it looked and what to set.
[System.IO.File]::WriteAllText("$work\larp\options.ini", "frame_rate = 60`r`n")
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
$log = Get-Content "$work\larp\logs\opensix-mods.log" -Raw
Check "larp without a game folder still reaches the system" ($output -match 'packs.rpf => ORIGINAL packs' -and $output -match 'xinput => system')
Check "larp without a game folder logs where it looked" ($log -match 'game_dir in .*options.ini: \(not set\)' -and $log -match 'PROBLEM: No GTA VI game folder')
Check "larp without a game folder writes the problem to the status file" ((Get-Content "$work\larp\logs\opensix-status.txt" -Raw) -match 'problem=No GTA VI game folder')
# OPENSIX_GAME_DIR names the folder when options.ini doesn't.
New-Item -ItemType Directory -Force "$game\mods" | Out-Null
Set-Content "$game\mods\packs.rpf" "MODS packs copy" -NoNewline
# A bad manifest line is logged with its number and shown; a UTF-16 manifest is reported instead of read as garbage.
Set-Content "$game\mods\opensix-redirects.txt" "# OpenSix`n  redirect 1 2 3`n" -NoNewline
[System.IO.File]::WriteAllText("$game\mods\opensix-vehicles.txt", "myvan contender`r`n", [System.Text.Encoding]::Unicode)
$env:OPENSIX_GAME_DIR = $game
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Remove-Item Env:OPENSIX_GAME_DIR
Check "larp takes the game folder from OPENSIX_GAME_DIR" ($output -match 'packs.rpf => MODS packs copy')
$log = Get-Content "$work\larp\logs\opensix-mods.log" -Raw
$status = Get-Content "$work\larp\logs\opensix-status.txt" -Raw
Check "larp logs a bad manifest line with its number" ($log -match 'Redirects: line 2 of .*opensix-redirects.txt is not valid and was skipped: redirect 1 2 3')
Check "larp shows the bad manifest line" ($status -match 'problem=Line 2 of .*opensix-redirects.txt is not valid')
Check "larp reports a UTF-16 manifest" ($status -match 'problem=.*opensix-vehicles.txt is saved as UTF-16')
Remove-Item "$game\mods\opensix-redirects.txt", "$game\mods\opensix-vehicles.txt"
# One manifest file per owner in mods\opensix\redirects, read in name order: a later line for the same entry wins once,
# and files that aren't *.txt are left alone.
$redirects = "$game\mods\opensix\redirects"
New-Item -ItemType Directory -Force $redirects | Out-Null
$record = "00" * 20
$redirect = "redirect 1122334455667788 40 80 $record 02 0000000000000000"
$add = "add 1122334455667788 02 0000000000000000 73BCB72DCE74F11F=0102030405060708"
Set-Content "$redirects\10-peds.txt" "# owner peds`n# pack peds`n$redirect`n$add`n" -NoNewline
Set-Content "$redirects\30-anim+x.txt" "# owner anim x`n# pack anim x`n$add`nadd 1122334455667788 02 0000000000000000 73BCB72DCE74F11F=1111111111111111`n" -NoNewline
Set-Content "$redirects\90-user.txt" "# pack mine`n$redirect`n" -NoNewline
Set-Content "$redirects\x.txtx" "$redirect`n" -NoNewline
Set-Content "$redirects\y.txt.tmp" "$redirect`n" -NoNewline
$env:OPENSIX_GAME_DIR = $game
$null = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
$log = Get-Content "$work\larp\logs\opensix-mods.log" -Raw
$order = [regex]::Matches($log, 'Manifest: .*\\(\S+)') | ForEach-Object { $_.Groups[1].Value }
Check "larp reads the manifest files in name order" (($order -join ',') -eq '10-peds.txt,30-anim+x.txt,90-user.txt')
Check "larp counts a redirect named twice once" ($log -match 'Redirects: 1 entries')
Check "larp counts an addition named twice once" ($log -match 'Additions: 2 new entries in 1 archive')
# The single manifest of an older OpenSix is read only while the folder has none of its own.
Set-Content "$game\mods\opensix-redirects.txt" "$redirect`n" -NoNewline
$null = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Check "larp ignores the old manifest beside the new ones" ((Get-Content "$work\larp\logs\opensix-mods.log" -Raw) -match 'is from an older OpenSix and is ignored')
Remove-Item -Recurse -Force "$game\mods\opensix"
$null = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Remove-Item Env:OPENSIX_GAME_DIR
$log = Get-Content "$work\larp\logs\opensix-mods.log" -Raw
Check "larp reads the old manifest when there are no new ones" ($log -match 'Manifest: .*opensix-redirects.txt' -and $log -match 'Redirects: 1 entries')
Remove-Item "$game\mods\opensix-redirects.txt"
# A game folder that doesn't exist is a problem, not a silent no-op.
$env:OPENSIX_GAME_DIR = "$work\missing"
$output = & "$work\larp\bin\larp-standin.exe" "$game\packs.rpf" 2>&1 | Out-String
Remove-Item Env:OPENSIX_GAME_DIR
Check "larp reports a game folder that does not exist" ((Get-Content "$work\larp\logs\opensix-status.txt" -Raw) -match 'problem=The GTA VI game folder larp is set to, .*missing, does not exist')
Remove-Item -Recurse -Force $work
Remove-Item Env:OPENSIX_NO_MESSAGES

# The in-game console's text handling, on its own.
$consoleTest = Join-Path $repo "artifacts\plugins-build\test\console_test.exe"
Write-Host "--- console"
$output = & $consoleTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "console text handling" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The archive table copies the plugin gives the game, on a made-up table.
$tablesTest = Join-Path $repo "artifacts\plugins-build\test\tables_test.exe"
Write-Host "--- tables"
$output = & $tablesTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "archive table copies" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# Mods' data read straight from their files, on a made-up game folder.
$overlayTest = Join-Path $repo "artifacts\plugins-build\test\overlay_files_test.exe"
Write-Host "--- direct data"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("opensix-direct-test-" + [guid]::NewGuid().ToString("N"))
$output = & $overlayTest $work 2>&1 | Out-String
Write-Host $output.Trim()
Check "mods' data is read from their files" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')
Remove-Item -Recurse -Force $work

# The console's wear command, on a made-up game.
$wearTest = Join-Path $repo "artifacts\plugins-build\test\wear_test.exe"
Write-Host "--- wear"
$output = & $wearTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "console wear command" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The console's seat command, on a made-up game.
$seatTest = Join-Path $repo "artifacts\plugins-build\test\seat_test.exe"
Write-Host "--- seat"
$output = & $seatTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "console seat command" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The holder of the game's script objects, on a made-up game.
$objectsTest = Join-Path $repo "artifacts\plugins-build\test\objects_test.exe"
Write-Host "--- objects"
$output = & $objectsTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "script objects are held" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# When the plugin's work gets its turn, also with other mods' hooks on top of its own.
$scriptTest = Join-Path $repo "artifacts\plugins-build\test\script_test.exe"
Write-Host "--- scripts"
$output = & $scriptTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "the plugin's turn in the game's scripts" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# How key presses are kept for everybody who follows them, on a made-up keyboard.
$keysTest = Join-Path $repo "artifacts\plugins-build\test\keys_test.exe"
Write-Host "--- keys"
$output = & $keysTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "key presses" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The lists of the game's entities, on made-up pools.
$poolsTest = Join-Path $repo "artifacts\plugins-build\test\pools_test.exe"
Write-Host "--- entities"
$output = & $poolsTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "entity lists leave the game its handles" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The mark on the console's vehicles, on a made-up game.
$marksTest = Join-Path $repo "artifacts\plugins-build\test\marks_test.exe"
Write-Host "--- marks"
$output = & $marksTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "spawned vehicles are marked" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The console's weapon command, on a made-up game.
$weaponTest = Join-Path $repo "artifacts\plugins-build\test\weapon_test.exe"
Write-Host "--- weapon"
$output = & $weaponTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "console weapon command" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The console's particle command, on a made-up game.
$particlesTest = Join-Path $repo "artifacts\plugins-build\test\particles_test.exe"
Write-Host "--- particles"
$output = & $particlesTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "console particle command" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The console's animation commands, on a made-up game.
$animTest = Join-Path $repo "artifacts\plugins-build\test\anim_test.exe"
Write-Host "--- animations"
$output = & $animTest 2>&1 | Out-String
Write-Host $output.Trim()
Check "console animation commands" ($LASTEXITCODE -eq 0 -and $output -notmatch 'FAIL')

# The note about known crashes, once for each of the two ways they show.
$crashTest = Join-Path $repo "artifacts\plugins-build\test\crash_test.exe"
foreach ($case in "component", "copy") {
    Write-Host "--- crash note ($case)"
    $output = & $crashTest $case 2>&1 | Out-String
    Write-Host $output.Trim()
    Check "crash note ($case)" ($LASTEXITCODE -eq 0 -and $output -match 'testcar' -and $output -notmatch 'FAIL')
}

if ($failures -gt 0) { Write-Host "$failures failed"; exit 1 }
Write-Host "all passed"
