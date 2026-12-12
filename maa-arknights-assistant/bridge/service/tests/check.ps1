# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
# OpenDatabase(..., 0) is read-only. No install, SCM API or real service process.
param([string]$Dotnet = 'dotnet', [ValidateSet('x64')][string]$Architecture='x64')
$ErrorActionPreference='Stop'
$rid="win-$Architecture"
$msi=(Resolve-Path "$PSScriptRoot/../bin/Release/net10.0-windows/$rid/AASharp-Health-$rid.msi").Path
$db=(New-Object -ComObject WindowsInstaller.Installer).OpenDatabase($msi,0)
function ReadRows([string]$table) {
    $v=$db.OpenView('SELECT * FROM ' + [char]96 + $table + [char]96)
    [void]$v.Execute()
    try {
        while($r=$v.Fetch()){
            $n=$r.GetType().InvokeMember('FieldCount','GetProperty',$null,$r,@())
            (1..$n | ForEach-Object {
                $r.GetType().InvokeMember('StringData','GetProperty',$null,$r,@([int]$_))
            }) -join '|'
        }
    } finally { [void]$v.Close() }
}
$files=@(ReadRows 'File')
foreach($notice in 'HealthReadme','RuntimeLicense','RuntimeNotices','ModuleLicense','ModuleCC0','WixLicense'){
    if (@($files | Where-Object { $_.StartsWith("$notice|HealthNotices|") }).Count -ne 1) {
        throw "Missing bundled notice $notice"
    }
}
$install=@(ReadRows 'ServiceInstall')
if ($install.Count -ne 1 -or !$install[0].StartsWith('AASharpHealth|AASharpHealth|AA# Health|16|2|32769|||NT AUTHORITY\LocalService|||HealthBinary|')) {throw 'Service scope, account or type mismatch'}
if ((ReadRows 'ServiceControl') -ne 'ControlHealth|AASharpHealth|163||1|HealthBinary') {throw 'Expected service install, stop and removal'}
if ((ReadRows 'Component') -notcontains 'HealthBinary|{B737763F-2FA9-45DE-916A-0419C6C447AD}|HealthRoot|256||HealthFile') {throw 'Unexpected binary key path'}
if (!((ReadRows 'Directory') -match '^HealthRoot\|ProgramFiles64Folder\|')) {throw 'Service must be below Program Files'}
if ((ReadRows 'MsiServiceConfig') -notcontains 'AASharpHealth.RP|AASharpHealth|5|6|SeChangeNotifyPrivilege|HealthBinary') {throw 'Unexpected service privileges'}
if ((ReadRows 'MsiServiceConfigFailureActions') -ne 'AASharpHealth|AASharpHealth|5|86400|[~]|[~]|1[~]1[~]0|30000[~]120000[~]0|HealthBinary') {throw 'Unexpected recovery command'}
if ((ReadRows 'CustomAction') -ne 'WixUIPrintEula|65|WixUIWixca|PrintEula|') {throw 'Unexpected installer action'}
Write-Output 'Read-only MSI checks passed for LocalService, minimum privileges, recovery and uninstall'
& $Dotnet run --project "$PSScriptRoot/Checks.csproj" -c Release
if ($LASTEXITCODE) {throw 'Health observation tests failed'}
