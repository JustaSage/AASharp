#Requires -Version 7.0
# SPDX-License-Identifier: CC0-1.0
# Opt-in live Windows test. Only fixture builds, a new directory and verified
# x64 packages. MAA owns extraction, its updater and the relaunch.
param(
    [Parameter(Mandatory)][string] $FixtureExe,
    [Parameter(Mandatory)][string] $PreviousFixture,
    [Parameter(Mandatory)][string] $MaaZip,
    [string] $TestDir = (Join-Path ([IO.Path]::GetTempPath()) ('AA# OTA ' + [guid]::NewGuid().ToString('N')))
)
$ErrorActionPreference = 'Stop'
if ($env:MAA_GUI_EXE -or $env:DOTNET_STARTUP_HOOKS) { throw 'A clean test shell is required.' }
$TestDir = [IO.Path]::GetFullPath($TestDir)
if (Test-Path -LiteralPath $TestDir) { throw 'Use a new, isolated test directory.' }
$FixtureExe = (Resolve-Path -LiteralPath $FixtureExe).ProviderPath
$PreviousFixture = (Resolve-Path -LiteralPath $PreviousFixture).ProviderPath
$MaaZip = (Resolve-Path -LiteralPath $MaaZip).ProviderPath
$table = Get-Content -LiteralPath "$PSScriptRoot/../../maa-arknights-assistant/cli/MaaUpgrade.json" -Raw | ConvertFrom-Json
$pins = $table.architectures.x64
$name = 'MAAComponent-OTA-v6.23.3_v6.23.4-win-x64.zip'
$otaHash = '70c03ad9ed2dc6987f9ce9e4f27a53c322e62e43d85094078254c149b489421c'
if ($table.previous -ne 'v6.23.3' -or $table.current -ne 'v6.23.4' -or
    (Get-FileHash -LiteralPath $MaaZip).Hash -ne $pins.previous_archive) { throw 'Expected the verified 6.23.3 x64 ZIP.' }

$root = Join-Path $TestDir 'Programs/AASharp'
$folder = Join-Path $root 'MAA'
$maa = Join-Path $folder 'MAA.exe'
$gui = Join-Path $folder 'config/gui.new.json'
$pointer = Join-Path $root 'current.json'
$owner = Join-Path $folder '.aasharp-owner.json'
$manifest = Join-Path $folder '.aasharp-package.json'
$notes = Join-Path $folder 'data/CHANGELOG.md'
$pictures = Join-Path $folder 'cache/contributor'
. "$PSScriptRoot/FixtureMcp.ps1"

function Get-InstalledTestImage([string] $Source) {
    $record = Get-Content -LiteralPath $pointer -Raw | ConvertFrom-Json
    $hash = (Get-FileHash -LiteralPath $Source).Hash
    if ($record.sha256 -ne $hash -or $record.path -ne (Join-Path $root "versions/$hash/aa#.exe") -or
        (Get-FileHash -LiteralPath $record.path).Hash -ne $hash) { throw 'Unexpected fixture installation.' }
    $record.path
}
function Assert-StoppedFixture {
    if ((Get-Process -Name MAA,MAA.Updater -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -in @($maa,(Join-Path $folder 'MAA.Updater.exe')) }) -or
        (Test-Path -LiteralPath "$TestDir/workflow.json") -or
        (Get-ChildItem -LiteralPath $TestDir -Recurse -Attributes ReparsePoint -Force | Select-Object -First 1)) {
        throw 'Expected an idle, unlinked test directory.'
    }
    $origin = Get-Content -LiteralPath $owner -Raw | ConvertFrom-Json
    if ($origin.owner -cne 'JustaSage.AASharp' -or $origin.directory -ne $folder -or
        $origin.version -ne $table.previous -or $origin.archive_sha256 -ne $pins.previous_archive -or
        $origin.files_sha256 -ne (Get-FileHash -LiteralPath $manifest).Hash) { throw 'Original receipt changed.' }
}

$prior = $env:MAA_BRIDGE_DIR
try {
    $env:MAA_BRIDGE_DIR = $TestDir
    $old = & $PreviousFixture --bundle-info | ConvertFrom-Json
    $new = & $FixtureExe --bundle-info | ConvertFrom-Json
    foreach ($build in $old,$new) {
        if ($build.fixture -isnot [bool] -or !$build.fixture -or $build.architecture -ne 'x64') {
            throw 'Both executables must be x64 AASharpFixture builds.'
        }
    }
    if ($old.version -notlike '0.3.0-preview.9+*') { throw 'The old test image must be preview.9.' }
    $exe = $PreviousFixture
    $null = Invoke-FixtureCli install --terminal --json
    $exe = Get-InstalledTestImage $PreviousFixture
    Start-FixtureClient
    try {
        $setup = Invoke-FixtureCli bootstrap --install-only --maa-zip $MaaZip --json
        if (!$setup.tab_ready -or $setup.ready) { throw 'Expected a desktop without game setup.' }
        # Give the old client time to obtain the real changelog. On some hosts
        # this unpatched MAA exits during the first release check.
        Start-Sleep -Seconds 13
    } finally {
        try { Stop-FixtureHost } finally { Close-FixtureClient }
    }
    Assert-StoppedFixture
    $original = (Get-FileHash -LiteralPath $owner).Hash
    $config = Get-Content -LiteralPath $gui -Raw | ConvertFrom-Json
    if (($config.Configurations.PSObject.Properties.Name -join ',') -ne 'Default' -or
        @($config.Timers.List | Where-Object IsEnabled).Count -or
        @($config.Configurations.Default.TaskQueue | Where-Object AccountName).Count -or
        $config.Update.DoNotShowUpdate -or $config.Update.Name -notin @('',$table.current) -or
        $config.Update.UpdatePackage -notin @('',$name)) {
        throw 'Expected a blank test profile and no unrelated pending package.'
    }
    # Retain any partial files from the old test process outside MAA. Require
    # MAA to find, download and register the OTA itself with the new client.
    foreach ($item in $name,($name+'.temp'),'data/CHANGELOG.md') {
        $from = [IO.Path]::GetFullPath((Join-Path $folder $item))
        $to = [IO.Path]::GetFullPath((Join-Path $TestDir ('old-' + (Split-Path $item -Leaf))))
        if (!$from.StartsWith($folder+'\') -or !$to.StartsWith($TestDir+'\') -or (Test-Path -LiteralPath $to)) {
            throw 'Expected paths inside the test directory.'
        }
        if (Test-Path -LiteralPath $from -PathType Leaf) { Move-Item -LiteralPath $from -Destination $to }
    }
    $config.Update.Name = ''
    $config.Update.UpdatePackage = ''
    $config.Update.IsFirstBoot = $false
    $config.Update.CheckOnStartup = $true
    $config.Update.AutoDownloadUpdatePackage = $true
    $config.Update.AutoInstallUpdatePackage = $false
    [IO.File]::WriteAllText($gui,($config | ConvertTo-Json -Depth 100))
    $before = @(Get-ChildItem -LiteralPath $pictures -File -ErrorAction SilentlyContinue).Count
    $exe = $FixtureExe
    $null = Invoke-FixtureCli install --upgrade --json
    $exe = Get-InstalledTestImage $FixtureExe
    if (!(Invoke-FixtureCli self-update --check-rollback --json).can_rollback) { throw 'Expected a usable preview.9 checkpoint.' }
    $file = Join-Path $folder $name
    Start-FixtureClient
    try {
        $result = Invoke-FixtureCli bootstrap --install-only --json
        $live = Invoke-FixtureTool maa_desktop_status
        $oldHost = Get-Process -Id $live.pid
        if (!$result.tab_ready -or !$live.auto_load -or $oldHost.Path -ne $maa -or $live.version -ne $new.version) {
            throw 'Missing AA# in the old MAA host.'
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            if ($oldHost.WaitForExit(1200)) { throw 'Early exit during native program or resource download.' }
            $update = (Invoke-FixtureTool maa_updates).resource_update
            if ($timer.Elapsed.TotalSeconds -ge 180) { throw "Missing native update. Resource state $($update.state)." }
        } while ($timer.Elapsed.TotalSeconds -lt 15 -or $update.state -ne 'applied' -or !(Test-Path -LiteralPath $file))
        $queued = (Invoke-FixtureTool maa_updates).program_update
        if ($queued.running_version -ne $table.previous -or $queued.target_version -ne $table.current -or
            $queued.state -ne 'restart_pending' -or !$queued.known_version) { throw 'MCP missed the pending update.' }
        $message = & $exe --text updates
        if ($LASTEXITCODE -or !($message -match 'v6\.23\.3.*v6\.23\.4.*next launch')) { throw 'Missing restart hint in the CLI.' }
        if ((Invoke-FixtureCli mcp --check --json).code -ne 'LOCAL_MCP_OK') { throw 'Lost the old host.' }
    } finally {
        try { Stop-FixtureHost } finally { Close-FixtureClient }
    }
    Assert-StoppedFixture
    $pending = (Get-Content -LiteralPath $gui -Raw | ConvertFrom-Json).Update
    if ($pending.UpdatePackage -ne $name -or $pending.Name -ne $table.current -or
        (Get-FileHash -LiteralPath $file).Hash -ne $otaHash -or
        (Get-Content -LiteralPath $notes -Raw) -notmatch '@[A-Za-z0-9-]+') {
        throw 'Unexpected package or release notes. Leave the fixture stopped.'
    }
    $notesHash = (Get-FileHash -LiteralPath $notes).Hash
    $checkpoint = (Get-FileHash -LiteralPath $pointer).Hash
    $disk = (Invoke-FixtureCli updates --json).program_update
    $inventory = (Invoke-FixtureCli call maa_inventory).maa.program_update
    foreach ($state in $disk,$inventory) {
        if ($state.source -ne 'saved' -or $state.installed_version -ne $table.previous -or $state.running_version -or
            $state.state -ne 'restart_pending' -or $state.target_version -ne $table.current -or
            ($state | ConvertTo-Json -Compress) -match 'UpdatePackage|\.zip|path|token|cdk') {
            throw 'The saved report leaked details or confused an installed version with a running process.'
        }
    }
    $summary = & $exe --text updates
    if ($LASTEXITCODE -or !($summary -match 'v6\.23\.3 is installed.*v6\.23\.4.*next launch')) {
        throw 'Offline CLI did not identify the scheduled version.'
    }
    $guard = & $exe --json self-update --check-rollback | ConvertFrom-Json
    if ($guard.code -ne 'ROLLBACK_PENDING_UPDATE' -or $guard.can_rollback -or
        $guard.maa_version -ne $table.previous -or $guard.pending_maa_version -ne $table.current -or
        $checkpoint -ne (Get-FileHash -LiteralPath $pointer).Hash) { throw 'Offline check missed the pending version.' }
    Assert-StoppedFixture
    'MAA downloaded the verified OTA, applied game resources and saved the pending package.'
    Start-FixtureClient
    try {
        $result = Invoke-FixtureCli bootstrap --install-only --json
        $live = Invoke-FixtureTool maa_desktop_status
        $process = Get-Process -Id $live.pid
        if (!$result.tab_ready -or $result.ready -or !$live.tab_ready -or !$live.private_maa -or
            !$live.auto_load -or $process.Path -ne $maa -or $live.version -ne $new.version) { throw 'Wrong host after update.' }
        if ($process.WaitForExit(15000)) { throw "Early exit after MAA update. Code $($process.ExitCode)" }
        $check = Invoke-FixtureCli mcp --check --json
        $app = (Invoke-FixtureCli inventory --json).maa
        $running = (Invoke-FixtureTool maa_updates).program_update
        if ($running.running_version -ne $table.current -or $running.state -ne 'no_package' -or $running.target_version) {
            throw 'MCP still reports the old pending package after relaunch.'
        }
        $preview = (Invoke-FixtureRpc tools/call @{name='maa_self_update';arguments=@{view='rollback'}}).structuredContent
        if (!$check.desktop_online -or $check.last_game_check_verified -or $check.code -ne 'LOCAL_MCP_OK' -or
            !$app.registered -or !$app.auto_load -or $app.version -ne $table.current -or
            $preview.code -ne 'ROLLBACK_MAA_VERSION' -or $preview.can_rollback) { throw 'Wrong state after update.' }
        foreach ($files in $pins.program,$table.resources) {
            foreach ($entry in $files.PSObject.Properties) {
                if ((Get-FileHash -LiteralPath (Join-Path $folder $entry.Name)).Hash -ne $entry.Value) {
                    throw 'Updated files do not match the official package.'
                }
            }
        }
        $after = @(Get-ChildItem -LiteralPath $pictures -File -ErrorAction SilentlyContinue).Count
        if ($after -ne $before -or (Get-FileHash -LiteralPath $notes).Hash -ne $notesHash) {
            throw 'Startup changed the changelog or downloaded optional pictures.'
        }
    } finally {
        try { Stop-FixtureHost } finally { Close-FixtureClient }
    }
    Assert-StoppedFixture
    $updated = (Get-Content -LiteralPath $gui -Raw | ConvertFrom-Json).Update
    if ($updated.DoNotShowUpdate -or $updated.UpdatePackage -or $updated.IsFirstBoot -or
        $original -ne (Get-FileHash -LiteralPath $owner).Hash) { throw 'Changed receipt or update preference.' }
    'Native MAA update, relaunch, local MCP, original notes, unchanged picture cache and rollback checks passed.'
} finally {
    $env:MAA_BRIDGE_DIR = $prior
    Write-Host "Fixture files: $TestDir"
}
