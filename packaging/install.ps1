# AA# Windows installer. Review at https://init.aasharp.io/install.ps1
# SPDX-License-Identifier: CC0-1.0
# Runs in the current user account, requires PowerShell 5.1 or later.
[CmdletBinding(DefaultParameterSetName='Setup')]
param(
    [switch] $Json,
    [Parameter(ParameterSetName='Check')][switch] $Check,
    [Parameter(ParameterSetName='Install')][switch] $InstallOnly,
    [Parameter(ParameterSetName='Start')][switch] $Start,
    [Parameter(ParameterSetName='Status')][switch] $Status,
    [Parameter(ParameterSetName='Setup')][Parameter(ParameterSetName='Install')][string] $MaaZip
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$PSNativeCommandUseErrorActionPreference = $false
$version = '0.3.0-preview.8+daa18aea0d9a6653a2d0766c571d6d2f0c34fa4f'
$release = $version.Split('+')[0]
$pins = @{
    x64   = '2e7b3ff5af0f94529a4941217898433038796e0cfbbc130772bb25c7b92d565c'
    arm64 = '9a2430d316c52b76cd5943516e7503cc216b0b2108076ccd17cbc959044678f3'
}
$temp = $null
$package = $null
$stage = 'platform'
$failure = 'UNSUPPORTED_PLATFORM'
$hint = 'AA# requires Windows x64 or ARM64 with Windows PowerShell 5.1 or PowerShell 7.'
$installed = $false

function Write-AASharpStep([string] $Message) {
    if (-not $Json) { Write-Host $Message }
}

function Write-AASharpResult($Result) {
    if ($Json) { ConvertTo-Json -InputObject $Result -Depth 10 -Compress }
    elseif ($Result.message) { Write-Host $Result.message }
    elseif ($Result.code) { Write-Host $Result.code }
}

function Test-AASharpPackage([string] $Path) {
    if (-not [IO.File]::Exists($Path)) { return $false }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Length -le 0 -or $item.Length -gt 256MB -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return $false }
    # Some callers start Windows PowerShell with another host's PSModulePath,
    # where the Get-FileHash script function is unavailable.
    $stream = [IO.File]::OpenRead($Path)
    try {
        $algorithm = [Security.Cryptography.SHA256]::Create()
        try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') -eq $sha }
        finally { $algorithm.Dispose() }
    } finally { $stream.Dispose() }
}

function Get-AASharpPackage([string] $Url, [string] $Target) {
    # Keep the response out of the PowerShell pipeline. Bound the amount of
    # data written, then independently check the release digest before running it.
    Add-Type -AssemblyName System.Net.Http
    $client = New-Object System.Net.Http.HttpClient
    $client.DefaultRequestHeaders.UserAgent.ParseAdd('AASharp-Setup/0.3')
    $client.Timeout = [TimeSpan]::FromMinutes(5)
    $client.MaxResponseContentBufferSize = 256MB
    try {
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            $response = $null
            try {
                $response = $client.GetAsync($Url).GetAwaiter().GetResult()
                $null = $response.EnsureSuccessStatusCode()
                if ($response.RequestMessage.RequestUri.Scheme -ne 'https') { throw 'HTTPS required.' }
                $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
                break
            } catch {
                if ($attempt -eq 3 -or ($response -and [int]$response.StatusCode -in 401,403,404)) { throw }
                Start-Sleep -Seconds $attempt
            } finally { if ($response) { $response.Dispose() } }
        }
        $stream = [IO.File]::Open($Target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
    } finally { $client.Dispose() }
}

try {
    if ($PSVersionTable.PSVersion -lt [version]'5.1' -or [Environment]::OSVersion.Platform -ne 'Win32NT') { throw $hint }
    $arch = [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE','Machine')
    if (-not $arch) { $arch = $env:PROCESSOR_ARCHITEW6432 }
    if (-not $arch) { $arch = $env:PROCESSOR_ARCHITECTURE }
    if ($arch -eq 'AMD64') { $arch = 'x64' }
    elseif ($arch -eq 'ARM64') { $arch = 'arm64' }
    else { throw $hint }
    $sha = $pins[$arch]
    $homeDir = [Environment]::GetFolderPath('LocalApplicationData')
    $root = Join-Path $homeDir 'Programs\AASharp'
    $exe = Join-Path $root "versions\$sha\aa#.exe"
    $pointer = Join-Path $root 'current.json'
    $name = "AASharp-Setup-win-$arch.exe"
    $stage = 'verify'
    $failure = 'PACKAGE_READ_FAILED'
    $hint = 'AA# could not read the installed package. Check the current user and file access.'
    if (Test-AASharpPackage $exe) {
        $package = $exe
    } elseif ($Status) {
        $failure = 'NOT_INSTALLED'
        $hint = "AA# $release is not installed for this Windows user."
        throw $hint
    } else {
        $stage = 'download'
        $failure = 'DOWNLOAD_FAILED'
        $hint = "Could not download AA#. Check your network or open https://github.com/JustaSage/AASharp/releases/tag/v$release"
        Write-AASharpStep "Downloading AA# $release for Windows $arch..."
        $temp = Join-Path ([IO.Path]::GetTempPath()) ('AASharp-' + [Guid]::NewGuid().ToString('N'))
        $null = New-Item -ItemType Directory -Path $temp
        $package = Join-Path $temp $name
        Get-AASharpPackage "https://github.com/JustaSage/AASharp/releases/download/v$release/$name" $package
        $stage = 'verify'
        $failure = 'DIGEST_MISMATCH'
        $hint = 'AA# did not match the published SHA-256. Nothing was started.'
        if (-not (Test-AASharpPackage $package)) { throw $hint }
    }
    $stage = 'verify'
    $failure = 'INVALID_PACKAGE'
    $hint = 'The AA# installer could not be verified. Check the Windows architecture and release.'
    $info = & $package --bundle-info | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $info.ok -ne $true -or $info.fixture -ne $false -or
        $info.version -ne $version -or $info.architecture -ne $arch -or $info.runtime -ne 'dotnet-single-file') { throw $hint }
    if ($Check) {
        Write-AASharpResult ([ordered]@{ok=$true;ready=$false;state='checked';code='PACKAGE_VERIFIED';architecture=$arch;version=$version;sha256=$sha;message="AA# $release ($arch) verified. No changes made."})
        return
    }
    $stage = 'install'
    $failure = 'INSTALL_FAILED'
    $hint = 'AA# could not finish installing. Check your user folder and available disk space.'
    if (-not $Status) {
        Write-AASharpStep 'Checking installation...'
        $result = & $package install --terminal --json | ConvertFrom-Json
        if ($result.code -eq 'VERSION_CONFLICT') {
            # Native installer verifies that the candidate is strictly newer.
            $result = & $package install --upgrade --json | ConvertFrom-Json
        }
        if ($LASTEXITCODE -ne 0 -or $result.ok -ne $true) {
            if (-not $result.code) { throw $hint }
            if (-not $Json -and $result.code -eq 'DESKTOP_RUNNING') { Write-Host 'Exit MAA when idle, then run the same command again.' }
            else { Write-AASharpResult $result }
            return
        }
    }
    $active = Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($active.path -ne $exe -or $active.sha256 -ne $sha -or $active.version -ne $version -or
        $active.bridge_sha256 -ne $info.bridge_sha256 -or -not (Test-AASharpPackage $exe)) { throw $hint }
    $installed = $true
    $stage = 'setup'
    $failure = 'SETUP_UNCONFIRMED'
    $hint = 'Check AA# setup progress before retrying. No task has been requested.'
    if ($Start) {
        $proc = Start-Process -FilePath $exe -ArgumentList 'bootstrap','--queue' -WindowStyle Hidden -PassThru
        try {
            if (-not $proc.WaitForExit(1200)) {
                Write-AASharpResult ([ordered]@{ok=$true;installed=$true;ready=$false;state='preparing';code='PREPARING';version=$version;next_action='check_status';message='AA# is preparing MAA. Check progress with -Status.'})
                return
            }
        } finally { $proc.Dispose() }
        $Status = $true
    }
    # The installed CLI launches the GUI independently. Keep the exact result
    # of this request, including any prompt that requires the user's attention.
    $options = @('bootstrap')
    if ($Status) { $options += '--status' }
    elseif ($InstallOnly) { $options += '--install-only' }
    if ($MaaZip) { $options += @('--maa-zip', (Get-Item -LiteralPath $MaaZip).FullName) }
    if ($Json) { $options += '--json' }
    if (-not $Status) { Write-AASharpStep 'Preparing MAA. The first download and verification can take several minutes.' }
    $reply = & $exe @options
    if (-not $reply) { throw $hint }
    $reply
} catch {
    if ($_.Exception -is [UnauthorizedAccessException] -or $_.CategoryInfo.Category -eq 'PermissionDenied') {
        $failure = 'PERMISSION_DENIED'
        $hint = 'Access denied. Check the current user and host permissions.'
    }
    Write-AASharpResult ([ordered]@{ok=$false;installed=$installed;ready=$false;state='needs_attention';code=$failure;stage=$stage;message=$hint})
    if (-not $Json) { throw }
} finally {
    if ($temp -and $package -and [IO.Path]::GetDirectoryName($package) -eq $temp) {
        Remove-Item -LiteralPath $package -Force -ErrorAction SilentlyContinue
        if ([IO.Directory]::Exists($temp) -and [IO.Directory]::GetFileSystemEntries($temp).Length -eq 0) {
            [IO.Directory]::Delete($temp, $false)
        }
    }
}
