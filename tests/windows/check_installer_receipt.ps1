#Requires -Version 7.2
# SPDX-License-Identifier: CC0-1.0
# Run the installer in a disposable fixture home. No network, registry or user profile.
param(
    [Parameter(Mandatory)][string] $FixtureExe,
    [Parameter(Mandatory)][string] $PreviousFixture,
    [string] $TestDir = (Join-Path ([IO.Path]::GetTempPath()) ('AA# web check ' + [guid]::NewGuid().ToString('N'))),
    [string] $MaaZip
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($TestDir)
if (Test-Path -LiteralPath $root) { throw 'Use a fresh directory for this test.' }
$null = New-Item -ItemType Directory -Path $root
$fixture = (Get-Item -LiteralPath $FixtureExe).FullName
$older = (Get-Item -LiteralPath $PreviousFixture).FullName
$homePath = Join-Path $root 'fixture-home'
$record = Join-Path $root 'Programs/AASharp/current.json'
$local = Join-Path $root 'installer test.ps1'
$oldRoot = $env:MAA_BRIDGE_DIR
$oldSource = $env:AA_TEST_RELEASE
function Invoke-InstallerFixture {
    $lines = @(& pwsh.exe -NoProfile -NonInteractive -File $local -Json @args)
    if ($LASTEXITCODE -or $lines.Count -ne 1) { throw 'Expected a single JSON receipt.' }
    return $lines[0] | ConvertFrom-Json
}
function Format-FixtureOutcome($Receipt) {
    # Only stable machine fields. Never copy native error text, paths or guide data into CI.
    $code = if ([string]$Receipt.code -cmatch '\A[A-Z][A-Z0-9_]{0,55}\z') { $Receipt.code } else { 'UNKNOWN' }
    $stage = if ([string]$Receipt.stage -cmatch '\A[a-z_]{1,32}\z') { $Receipt.stage } else { 'unknown' }
    $next = if ([string]$Receipt.next_action -cmatch '\A[a-z_]{1,32}\z') { $Receipt.next_action } else { 'unknown' }
    "code=$code stage=$stage next=$next"
}
try {
    $env:MAA_BRIDGE_DIR = $root
    $env:AA_TEST_RELEASE = $fixture
    $previous = & $older --bundle-info | ConvertFrom-Json
    $info = & $fixture --bundle-info | ConvertFrom-Json
    if ($previous.fixture -isnot [bool] -or !$previous.fixture -or
        $info.fixture -isnot [bool] -or !$info.fixture -or $info.architecture -notin 'x64','arm64' -or
        $info.version -cnotmatch '^[0-9a-zA-Z.+-]+$') { throw 'Only AASharpFixture executables are accepted.' }

    # Substitute the package source and trust anchors in this temporary test
    # copy only. The product script has no switch to select test binaries.
    $scriptText = [IO.File]::ReadAllText((Resolve-Path -LiteralPath "$PSScriptRoot/../../packaging/install.ps1"))
    function Set-InstallerFixtureLine([string] $Pattern, [string] $Text) {
        $lines = [regex]::Matches($script:scriptText,$Pattern,'Multiline')
        if ($lines.Count -ne 1) { throw "Installer changed near $Pattern" }
        $script:scriptText = $script:scriptText.Replace($lines[0].Value, $Text)
    }
    $hash = (Get-FileHash -LiteralPath $fixture).Hash.ToLowerInvariant()
    $architecture = $info.architecture.ToLowerInvariant()
    Set-InstallerFixtureLine '^\$version = .+$' ("`$version = '" + $info.version + "'")
    Set-InstallerFixtureLine ("^    $architecture += .+$") ("    $architecture = '$hash'")
    Set-InstallerFixtureLine '^    \$homeDir = .+$' '    $homeDir = $PSScriptRoot'
    Set-InstallerFixtureLine '^        Get-AASharpPackage .+$' '        [IO.File]::Copy($env:AA_TEST_RELEASE,$package)'
    Set-InstallerFixtureLine '\$info\.fixture -ne \$false' '$info.fixture -ne $true'
    [IO.File]::WriteAllText($local,$scriptText)
    foreach ($name in 'doubao','workbuddy') {
        $arg = @{host=$name} | ConvertTo-Json -Compress
        $registered = & $older --json install $arg | ConvertFrom-Json
        if (!$registered.ok -or !$registered.host_link.StartsWith($homePath+'\',[StringComparison]::OrdinalIgnoreCase)) {
            throw 'Expected an isolated previous installation.'
        }
    }
    $personal = Join-Path $registered.host_link 'SKILL.md'
    $official = [IO.File]::ReadAllBytes($personal)
    [IO.File]::AppendAllText($personal,"keep local edits")
    $before = (Get-FileHash -LiteralPath $record).Hash
    $check = Invoke-InstallerFixture -Check
    if ($check.code -ne 'PACKAGE_VERIFIED' -or $check.skill_sync -or $before -ne (Get-FileHash -LiteralPath $record).Hash) {
        throw 'Read-only verification changed the installation.'
    }
    $invalid = !$MaaZip
    if ($invalid) {
        $MaaZip = Join-Path $root 'bad MAA (offline) & fixture.zip'
        [IO.File]::WriteAllText($MaaZip,'synthetic invalid package')
    }
    $reply = Invoke-InstallerFixture -InstallOnly -MaaZip $MaaZip
    if ($reply.skill_sync.updated -ne 1 -or $reply.skill_sync.preserved -ne 1 -or
        $reply.guide_health.matched -ne 1 -or $reply.guide_health.preserved -ne 1 -or
        $reply.guide_health.state -ne 'review' -or !$reply.installed -or $reply.ready) {
        throw ('Missing installer or guide result. ' + (Format-FixtureOutcome $reply))
    }
    if (($reply | ConvertTo-Json -Depth 10) -match 'fixture-home|host_link|keep local edits|guide_restore') {
        throw 'Installer receipt included local files.'
    }
    if ((Test-Path -LiteralPath (Join-Path $root 'workflow.json')) -or
        ![IO.File]::ReadAllText($personal).EndsWith('keep local edits')) { throw 'Unexpected side effect.' }
    if ($invalid) {
        if ($reply.ok -or $reply.code -notin 'MAA_INVALID_PACKAGE','MAA_CHECK_FAILED') {
            throw "The package error was not preserved. $($reply.code)"
        }
        [IO.File]::WriteAllBytes($personal,$official)
    } elseif (!$reply.ok -or $reply.code -ne 'INSTALLED') { throw "Unexpected result $($reply.code)" }

    $after = (Get-FileHash -LiteralPath $record).Hash
    $status = Invoke-InstallerFixture -Status
    if ($after -ne (Get-FileHash -LiteralPath $record).Hash) { throw 'Status changed the installation record.' }
    if ($status.code -ne $reply.code) {
        throw ('Independent status disagrees. Install ' + (Format-FixtureOutcome $reply) + '. Status ' + (Format-FixtureOutcome $status))
    }
    if ($status.skill_sync -or $status.guide_health.matched -ne 1 -or $status.guide_health.outdated -ne [int]$invalid) {
        throw ('Status must recheck the guides without reinstalling. ' + (Format-FixtureOutcome $status))
    }
    Write-Host 'One-line upgrade, local edits, package result and independent status passed.'
    return $reply
} finally {
    $env:MAA_BRIDGE_DIR = $oldRoot
    $env:AA_TEST_RELEASE = $oldSource
}
