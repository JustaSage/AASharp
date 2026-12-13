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
$version = '0.3.0-preview.9+f2375e9232aacd349a340dca0445bd9902dbb380'
$release = $version.Split('+')[0]
$pins = @{
    x64   = '5b23cc8e9e7c42866de9b28a31bff6d56f646bd2f1b510cb162c3e298d9fac55'
    arm64 = '86f0656e36739ea8e2fb625517ea3467044d9c0a8f8e1a9340b0e2a23a0f4f1e'
}
$temp = $null
$package = $null
$stage = 'platform'
$failure = 'UNSUPPORTED_PLATFORM'
$hint = 'AA# requires Windows x64 or ARM64 with Windows PowerShell 5.1 or PowerShell 7.'
$installed = $false
$pendingStep = $null
$skillSync = $null

# Cover process creation as well as execution. A native program can wait
# before it even enters Main, so a timeout after Start() alone is too late.
# Keep input as values. Never run the argument list through a shell.
function Invoke-AASharpProcess {
    param(
        [string] $Program,
        [string[]] $Arguments,
        [int] $TimeoutMs,
        [switch] $Queue
    )
    $runner = [PowerShell]::Create()
    $async = $null
    try {
        $invoke = {
            param($Program, [string[]] $Arguments, $Queue, $Until)
            $ErrorActionPreference = 'Stop'
            if ([DateTime]::UtcNow -gt $Until) { return }
            if ($Queue) {
                $proc = Start-Process -FilePath $Program -ArgumentList 'bootstrap','--queue' -WindowStyle Hidden -PassThru
                try {
                    [PSCustomObject]@{ Running = (-not $proc.WaitForExit(1200)) }
                } finally { $proc.Dispose() }
            } else {
                # A native PowerShell pipeline can terminate its child when
                # the short-lived caller exits after a timeout. Own only the
                # process handle and pipes. Keep the caller's user and policy.
                $start = [Diagnostics.ProcessStartInfo]::new($Program)
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardInput = $true
                $start.RedirectStandardOutput = $true
                $start.RedirectStandardError = $true
                $start.StandardOutputEncoding = [Text.Encoding]::UTF8
                # Inherit only the three dedicated streams. Inheriting a
                # second copy of the outer host's pipe delays EOF after timeout.
                $modern = $null -ne $start.PSObject.Properties['InheritedHandles']
                if ($modern) {
                    $start.InheritedHandles = [Runtime.InteropServices.SafeHandle[]]::new(0)
                } elseif ([Console]::IsOutputRedirected -or [Console]::IsErrorRedirected) {
                    # Older runtimes have no explicit handle list. Only during
                    # Start(), keep the caller's own stdout/stderr pipes local.
                    if (-not ('AASharp.Setup.PipeScopeV1' -as [type])) {
                        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace AASharp.Setup {
    public static class PipeScopeV1 {
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int id);
        [DllImport("kernel32.dll")] static extern uint GetFileType(IntPtr h);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetHandleInformation(IntPtr h, out uint flags);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool SetHandleInformation(IntPtr h, uint mask, uint flags);
        static readonly object Gate = new object();
        public static Process Start(ProcessStartInfo info) {
            lock (Gate) {
                var changed = new IntPtr[2];
                int count = 0;
                try {
                    foreach (int id in new int[] { -11, -12 }) {
                        IntPtr handle = GetStdHandle(id);
                        uint flags;
                        if (GetFileType(handle) != 3) continue;
                        if (!GetHandleInformation(handle, out flags)) throw new Win32Exception();
                        if ((flags & 1) == 0) continue;
                        if (!SetHandleInformation(handle, 1, 0)) throw new Win32Exception();
                        changed[count++] = handle;
                    }
                    return Process.Start(info);
                } finally {
                    for (int i=0; i<count; i++) SetHandleInformation(changed[i], 1, 1);
                }
            }
        }
    }
}
'@
                    }
                }
                if ($null -ne $start.PSObject.Properties['ArgumentList']) {
                    foreach ($value in $Arguments) { $start.ArgumentList.Add($value) }
                } else {
                    # Windows PowerShell 5.1 uses .NET Framework. Quote each
                    # argv entry, doubling slashes before quotes and at the end.
                    $quoted = foreach ($value in $Arguments) {
                        $escaped = ($value -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1'
                        '"' + $escaped + '"'
                    }
                    $start.Arguments = $quoted -join ' '
                }
                if ([DateTime]::UtcNow -ge $Until) { return }
                $proc = if (!$modern -and ([Console]::IsOutputRedirected -or [Console]::IsErrorRedirected)) {
                    [AASharp.Setup.PipeScopeV1]::Start($start)
                } else { [Diagnostics.Process]::Start($start) }
                try {
                    $proc.StandardInput.Close()
                    $output = $proc.StandardOutput.ReadToEndAsync()
                    $errors = $proc.StandardError.ReadToEndAsync()
                    $wait = [int][Math]::Max(0.0, ($Until - [DateTime]::UtcNow).TotalMilliseconds)
                    if (!$proc.WaitForExit($wait)) { return }
                    $remaining = [int][Math]::Max(0.0, ($Until - [DateTime]::UtcNow).TotalMilliseconds)
                    if (![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($output,$errors),$remaining)) { return }
                    [PSCustomObject]@{ Output = $output.Result.TrimEnd([char[]](13,10)); ExitCode = $proc.ExitCode }
                } finally { $proc.Dispose() }
            }
        }
        $null = $runner.AddScript($invoke.ToString()).AddArgument($Program).AddArgument($Arguments).AddArgument($Queue.IsPresent).AddArgument([DateTime]::UtcNow.AddMilliseconds($TimeoutMs))
        $async = $runner.BeginInvoke()
        if (-not $async.AsyncWaitHandle.WaitOne($TimeoutMs)) { return $null }
        $results = $runner.EndInvoke($async)
        # Keep the program's structured response, including VERSION_CONFLICT.
        if ($runner.Streams.Error.Count -gt 0) { throw $runner.Streams.Error[0] }
        if ($results.Count -eq 1) { return $results[0] }
        if ($results.Count -gt 1) { throw 'Unexpected number of command receipts.' }
        return $null
    } finally {
        # Never stop or replay an unacknowledged installation. Disposing a
        # still-running pipeline would block this caller again.
        if (-not $async -or $async.IsCompleted) { $runner.Dispose() }
    }
}

function New-AASharpTimeout([string] $Step, [bool] $Installed) {
    $retryRead = $Step -in 'verify','status'
    $next = if ($Step -eq 'verify') { 'check_package' } else { 'check_status' }
    $message = if ($Step -eq 'verify') {
        'Package verification did not finish in time. No installation was requested. Check Windows for a prompt.'
    } elseif ($Step -eq 'status') {
        'Status is not available yet. Wait and use -Status again. Do not start another installation.'
    } else {
        'The request may still be running. Check Windows for a prompt, then use -Status. Do not submit it again.'
    }
    [ordered]@{
        ok=$false; installed=$(if ($Step -notin 'install','upgrade') { $Installed })
        ready=$false; state='needs_attention'; stage=$Step
        code=$(if ($retryRead) { 'COMMAND_TIMEOUT' } else { 'RECEIPT_UNKNOWN' })
        next_action=$next; retryable=$retryRead; message=$message
    }
}

function Test-AASharpAccessDenied([Management.Automation.ErrorRecord] $Record) {
    $cause = $Record.Exception.GetBaseException()
    return ($cause -is [UnauthorizedAccessException] -or $cause -is [Security.SecurityException] -or
        $Record.CategoryInfo.Category -eq 'PermissionDenied' -or
        ($cause -is [ComponentModel.Win32Exception] -and $cause.NativeErrorCode -in 5,740,1260))
}

function New-AASharpAccessFailure([string] $Step, [bool] $Installed, [Management.Automation.ErrorRecord] $Record) {
    # Only a checked installation record confirms the installed version.
    # Never include exception text, command arguments or user paths.
    $summary = if ($Installed) { 'AA# is installed.' } else { 'AA# installation could not be confirmed.' }
    $operation = switch ($Step) {
        verify { 'checking the package' }
        verify_installation { 'verifying the installation' }
        download { 'downloading AA#' }
        install { 'installing AA#' }
        upgrade { 'upgrading AA#' }
        status { 'checking setup progress' }
        setup { 'preparing MAA' }
        default { 'checking this PC' }
    }
    $result = [ordered]@{
        ok=$false; installed=$(if ($Installed) { $true }); ready=$false
        state='needs_attention'; stage=$Step; code='PERMISSION_DENIED'
        next_action='review_host_policy'; requires_user=$true; retryable=$false
        message="$summary Access denied while $operation. Check current user and host permissions. Do not reinstall or repeat the request."
    }
    $cause = if ($Record) { $Record.Exception.GetBaseException() }
    if ($cause -is [ComponentModel.Win32Exception] -and $cause.NativeErrorCode -in 5,740,1260) {
        $result['win32_error'] = $cause.NativeErrorCode
    }
    return $result
}

function Write-AASharpStep([string] $Message) {
    if (-not $Json) { Write-Host $Message }
}

function Write-AASharpResult($Result) {
    # Older native packages can return a denial without a recovery action.
    if ($Result.code -eq 'PERMISSION_DENIED' -and $Result -isnot [Collections.IDictionary]) {
        $Result = New-AASharpAccessFailure $stage $installed $null
    }
    if ($Json) {
        if ($skillSync) {
            if ($Result -is [Collections.IDictionary]) { $Result['skill_sync'] = $skillSync }
            else { Add-Member -InputObject $Result -NotePropertyName skill_sync -NotePropertyValue $skillSync -Force }
        }
        ConvertTo-Json -InputObject $Result -Depth 16 -Compress
    }
    elseif ($Result.message) { Write-Host $Result.message }
    elseif ($Result.code) { Write-Host $Result.code }
}

function Test-AASharpLocalUpgrade($Receipt) {
    # Older packages only report the conflict. Let their own upgrade check decide.
    if ($Receipt.code -ne 'VERSION_CONFLICT') { return $false }
    $relation = $Receipt.PSObject.Properties['version_relation']
    return $null -eq $relation -or ($relation.Value -is [string] -and $relation.Value -ceq 'newer')
}

function Get-AASharpSkillSync($Receipt) {
    # Never forward installation paths, command lines or guide contents.
    if ($Receipt.skills) {
        $summary = [ordered]@{}
        foreach ($field in 'updated','restored','matched','preserved','missing') {
            $count = $Receipt.skills.$field
            if (($count -is [int] -or $count -is [long]) -and $count -ge 0) { $summary[$field] = $count }
        }
        if ($summary.Count) { return $summary }
    }
    if ($Receipt.doubao_skill -in 'matched','conflict','legacy_managed') {
        return [ordered]@{ doubao = $Receipt.doubao_skill }
    }
}

function Test-AASharpPackage([string] $Path) {
    # File.Exists also returns false on denied access. Do not turn that
    # into a download or a claim that no installation exists.
    try { $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop }
    catch [Management.Automation.ItemNotFoundException] { return $false }
    if ($item.PSIsContainer) { throw 'Expected a package file.' }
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
                if ((Test-AASharpAccessDenied $_) -or $attempt -eq 3 -or
                    ($response -and [int]$response.StatusCode -in 401,403,404)) { throw }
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
    # -Status already requires the installed package with its exact SHA-256.
    # Bootstrap checks the installed record and embedded bridge before reading
    # status. Do not cold-start a second process just to repeat that check.
    if (-not $Status) {
        $checkResult = Invoke-AASharpProcess $package @('--bundle-info') 60000
        if (-not $checkResult) { $pendingStep = 'verify'; throw $hint }
        $info = $checkResult.Output | ConvertFrom-Json
        if ($checkResult.ExitCode -ne 0 -or $info.ok -ne $true -or $info.fixture -ne $false -or
            $info.version -ne $version -or $info.architecture -ne $arch -or $info.runtime -ne 'dotnet-single-file') { throw $hint }
    }
    if ($Check) {
        Write-AASharpResult ([ordered]@{ok=$true;ready=$false;state='checked';code='PACKAGE_VERIFIED';architecture=$arch;version=$version;sha256=$sha;message="AA# $release ($arch) verified. No changes made."})
        return
    }
    $stage = 'install'
    $failure = 'INSTALL_FAILED'
    $hint = 'AA# could not finish installing. Check your user folder and available disk space.'
    if (-not $Status) {
        Write-AASharpStep 'Checking installation...'
        $process = Invoke-AASharpProcess $package @('install','--terminal','--json') 120000
        $pendingStep = 'install'
        if (-not $process) { throw $hint }
        $result = $process.Output | ConvertFrom-Json
        if ($result.ok -isnot [bool] -or (!$result.ok -and !$result.code)) { throw $hint }
        $pendingStep = $null
        if (Test-AASharpLocalUpgrade $result) {
            # Native installer verifies that the candidate is strictly newer.
            $stage = 'upgrade'
            $process = Invoke-AASharpProcess $package @('install','--upgrade','--json') 120000
            $pendingStep = 'upgrade'
            if (-not $process) { throw $hint }
            $result = $process.Output | ConvertFrom-Json
            if ($result.ok -isnot [bool] -or (!$result.ok -and !$result.code)) { throw $hint }
            $pendingStep = $null
        }
        if ($process.ExitCode -ne 0 -or $result.ok -ne $true) {
            if (-not $result.code) { throw $hint }
            if (-not $Json -and $result.code -eq 'DESKTOP_RUNNING') { Write-Host 'Exit MAA when idle, then run the same command again.' }
            else { Write-AASharpResult $result }
            return
        }
        $skillSync = Get-AASharpSkillSync $result
        if ($skillSync.updated -eq 1) { Write-AASharpStep 'Updated one assistant guide.' }
        elseif ($skillSync.updated) { Write-AASharpStep "Updated $($skillSync.updated) assistant guides." }
        if ($skillSync.preserved -or $skillSync.doubao -eq 'conflict') {
            Write-AASharpStep 'Local assistant guides were kept. Check SKILL.md if the assistant follows old instructions.'
        }
    }
    $stage = if ($Status) { 'status' } else { 'verify_installation' }
    $failure = 'INSTALL_RECORD_INVALID'
    $hint = 'The current AA# installation could not be confirmed. Check the version and installation status.'
    $active = Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($active.path -ne $exe -or $active.sha256 -ne $sha -or $active.version -ne $version -or
        $active.bridge_sha256 -notmatch '^[0-9a-f]{64}$' -or
        (-not $Status -and $active.bridge_sha256 -ne $info.bridge_sha256) -or
        -not (Test-AASharpPackage $exe)) { throw $hint }
    $installed = $true
    $stage = if ($Status) { 'status' } else { 'setup' }
    $failure = 'SETUP_UNCONFIRMED'
    $hint = 'Check AA# setup progress before retrying. No task has been requested.'
    if ($Start) {
        $proc = Invoke-AASharpProcess -Program $exe -Queue -TimeoutMs 30000
        if (-not $proc) { $pendingStep = 'setup'; throw $hint }
        if ($proc.Running) {
            Write-AASharpResult ([ordered]@{ok=$true;installed=$true;ready=$false;state='preparing';code='PREPARING';version=$version;next_action='check_status';message='AA# is preparing MAA. Check progress with -Status.'})
            return
        }
        $Status = $true
        $stage = 'status'
    }
    # The installed CLI launches the GUI independently. Keep the exact result
    # of this request, including any prompt that requires the user's attention.
    $options = @('bootstrap')
    if ($Status) { $options += '--status' }
    elseif ($InstallOnly) { $options += '--install-only' }
    if ($MaaZip) { $options += @('--maa-zip', (Get-Item -LiteralPath $MaaZip).FullName) }
    if ($Json) { $options += '--json' }
    if (-not $Status) { Write-AASharpStep 'Preparing MAA. The first download and verification can take several minutes.' }
    $limit = if ($Status) { 30000 } else { 1200000 }
    $process = Invoke-AASharpProcess $exe $options $limit
    if (-not $process) { $pendingStep = if ($Status) { 'status' } else { 'setup' }; throw $hint }
    $reply = $process.Output
    if (-not $Status -and -not $reply) { $pendingStep = 'setup' }
    if (-not $reply) { throw $hint }
    if ($Json) {
        if (-not $Status) { $pendingStep = 'setup' }
        $outcome = $reply | ConvertFrom-Json
        if ($outcome.ok -isnot [bool]) { throw $hint }
        $pendingStep = $null
        Write-AASharpResult $outcome
    } else { $reply }
} catch {
    if ($pendingStep) {
        Write-AASharpResult (New-AASharpTimeout $pendingStep $installed)
        return
    }
    if (Test-AASharpAccessDenied $_) {
        $denied = New-AASharpAccessFailure $stage $installed $_
        if (-not $Json) { throw $denied.message }
        Write-AASharpResult $denied
        return
    }
    Write-AASharpResult ([ordered]@{ok=$false;installed=$installed;ready=$false;state='needs_attention';code=$failure;stage=$stage;message=$hint})
    if (-not $Json) { throw }
} finally {
    if ($temp -and $package -and [IO.Path]::GetDirectoryName($package) -eq $temp -and $pendingStep -notin 'verify','install','upgrade') {
        Remove-Item -LiteralPath $package -Force -ErrorAction SilentlyContinue
        if ([IO.Directory]::Exists($temp) -and [IO.Directory]::GetFileSystemEntries($temp).Length -eq 0) {
            [IO.Directory]::Delete($temp, $false)
        }
    }
}
