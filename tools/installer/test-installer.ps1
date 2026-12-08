<#
.SYNOPSIS
  Install / uninstall test for the GridSim MSI. Windows only. Installs into the CURRENT USER's profile (no admin
  rights), so run it on the build or test machine, not on a machine whose GridSim you want to keep.

.DESCRIPTION
  Run 1 (clean user): silent install; checks the files, the Start menu shortcuts, PATH, GRIDSIM_HOME, runs
    gridsim --version and a case9 solve from the install folder; upgrades over itself (same version, major upgrade);
    uninstalls; checks that PATH, GRIDSIM_HOME, the shortcuts and the apps are gone and the PATH entries that were there
    before are all still there.
  Run 2 (user already has GRIDSIM_HOME): the value must survive the install and the uninstall untouched.
  Prints PASS / FAIL for each check and exits 1 if any failed. The PATH and GRIDSIM_HOME it started with are put back
  at the end whatever happens.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Msi)

$ErrorActionPreference = 'Stop'
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) { throw 'Windows only.' }
$Msi = (Resolve-Path $Msi).Path
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\GridSim'
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\GridSim'
$logDir = Join-Path $env:TEMP 'gridsim-installer-test'
New-Item -ItemType Directory -Force $logDir | Out-Null

$script:fail = 0
function Check([string]$Name, [bool]$Ok) {
    if ($Ok) { Write-Host "PASS  $Name" -ForegroundColor Green } else { Write-Host "FAIL  $Name" -ForegroundColor Red; $script:fail++ }
}
function Invoke-Msi([string[]]$MsiArgs, [string]$Tag) {
    $log = Join-Path $logDir "$Tag.log"
    $p = Start-Process msiexec.exe -ArgumentList (@($MsiArgs) + @('/qn', '/norestart', '/l*v', "`"$log`"")) -Wait -PassThru
    return $p.ExitCode
}
function Get-UserVar([string]$n) { [Environment]::GetEnvironmentVariable($n, 'User') }
function Get-PathEntries { @((Get-UserVar 'Path') -split ';' | Where-Object { $_ }) }

$origHome = Get-UserVar 'GRIDSIM_HOME'
$origPath = Get-UserVar 'Path'
try {
    # Start from nothing: an earlier GridSim install would hide a bug.
    if (Test-Path (Join-Path $installDir 'gridsim.exe')) {
        Write-Host 'An existing GridSim install was found; uninstalling it first.'
        [void](Invoke-Msi @('/x', "`"$Msi`"") 'pre-uninstall')
    }
    [Environment]::SetEnvironmentVariable('GRIDSIM_HOME', $null, 'User')
    $pathBefore = Get-PathEntries

    Write-Host "`n== Run 1: clean user =="
    $rc = Invoke-Msi @('/i', "`"$Msi`"") 'install'
    Check 'install exit code 0' ($rc -eq 0)
    foreach ($f in @('gridsim.exe', 'gridsim-script.exe', 'GridSim.SchemaEditor.exe', 'GridSim.SchemaEditor.Gui.exe',
                     'GridSim.App.Desktop.exe', 'GridSim-Web.cmd', 'LICENSE.md', 'THIRD-PARTY-NOTICES.md',
                     'data\matpower\lib\case9.m', 'schemas', 'web\GridSim.Web.exe', 'sdk\GridSim.Core.dll', 'sdk\GridSim.Core.xml')) {
        Check "installed: $f" (Test-Path (Join-Path $installDir $f))
    }
    foreach ($s in 'GridSim.lnk', 'GridSim Case Editor.lnk', 'GridSim Scripting Console.lnk', 'GridSim Web (local).lnk') {
        Check "Start menu: $s" (Test-Path (Join-Path $startMenu $s))
    }
    Check 'no desktop shortcut' (-not (Get-ChildItem ([Environment]::GetFolderPath('Desktop')) -Filter 'GridSim*.lnk' -ErrorAction SilentlyContinue))
    Check 'user PATH has the install folder' ((Get-PathEntries | Where-Object { $_.TrimEnd('\') -eq $installDir }).Count -eq 1)
    Check 'GRIDSIM_HOME = install folder' ((Get-UserVar 'GRIDSIM_HOME') -eq $installDir)
    $ver = (& (Join-Path $installDir 'gridsim.exe') --version) -join ''
    Check "gridsim --version answers ($ver)" ($LASTEXITCODE -eq 0 -and $ver -like 'gridsim *')
    $null = & (Join-Path $installDir 'gridsim.exe') case9 --once
    Check 'gridsim case9 --once exits 0 from the install folder' ($LASTEXITCODE -eq 0)
    $null = & (Join-Path $installDir 'GridSim.SchemaEditor.exe') (Join-Path $installDir 'data\uk') --check
    Check 'case editor console --check on data\uk exits 0' ($LASTEXITCODE -eq 0)

    $rc = Invoke-Msi @('/i', "`"$Msi`"") 'upgrade-same-version'
    Check 'major upgrade over itself exit code 0' ($rc -eq 0)
    Check 'after the upgrade PATH still has exactly one entry' ((Get-PathEntries | Where-Object { $_.TrimEnd('\') -eq $installDir }).Count -eq 1)
    Check 'after the upgrade GRIDSIM_HOME is still set' ((Get-UserVar 'GRIDSIM_HOME') -eq $installDir)

    $rc = Invoke-Msi @('/x', "`"$Msi`"") 'uninstall'
    Check 'uninstall exit code 0' ($rc -eq 0)
    Check 'uninstalled: gridsim.exe gone' (-not (Test-Path (Join-Path $installDir 'gridsim.exe')))
    Check 'uninstalled: web app gone' (-not (Test-Path (Join-Path $installDir 'web\GridSim.Web.exe')))
    Check 'uninstalled: Start menu folder gone' (-not (Test-Path $startMenu))
    Check 'uninstalled: PATH entry gone' ((Get-PathEntries | Where-Object { $_.TrimEnd('\') -eq $installDir }).Count -eq 0)
    Check 'uninstalled: PATH otherwise unchanged' ((Get-PathEntries) -join ';' -eq ($pathBefore -join ';'))
    Check 'uninstalled: GRIDSIM_HOME removed' ($null -eq (Get-UserVar 'GRIDSIM_HOME'))
    Check 'uninstalled: installer registry marker gone' (-not (Test-Path 'HKCU:\Software\GridSim\Installer\Env'))

    Write-Host "`n== Run 2: the user already has GRIDSIM_HOME =="
    $mine = 'C:\my\own\gridsim-home'
    [Environment]::SetEnvironmentVariable('GRIDSIM_HOME', $mine, 'User')
    $rc = Invoke-Msi @('/i', "`"$Msi`"") 'install-existing-var'
    Check 'install exit code 0' ($rc -eq 0)
    Check 'GRIDSIM_HOME not overwritten by the install' ((Get-UserVar 'GRIDSIM_HOME') -eq $mine)
    $rc = Invoke-Msi @('/x', "`"$Msi`"") 'uninstall-existing-var'
    Check 'uninstall exit code 0' ($rc -eq 0)
    Check 'GRIDSIM_HOME not removed by the uninstall' ((Get-UserVar 'GRIDSIM_HOME') -eq $mine)

    Write-Host "`n== Run 3: SETGRIDSIMHOME=0 =="
    [Environment]::SetEnvironmentVariable('GRIDSIM_HOME', $null, 'User')
    $rc = Invoke-Msi @('/i', "`"$Msi`"", 'SETGRIDSIMHOME=0') 'install-no-home'
    Check 'install exit code 0' ($rc -eq 0)
    Check 'GRIDSIM_HOME not set when SETGRIDSIMHOME=0' ($null -eq (Get-UserVar 'GRIDSIM_HOME'))
    [void](Invoke-Msi @('/x', "`"$Msi`"") 'uninstall-no-home')
}
finally {
    [void](Invoke-Msi @('/x', "`"$Msi`"") 'cleanup')
    [Environment]::SetEnvironmentVariable('GRIDSIM_HOME', $origHome, 'User')
    [Environment]::SetEnvironmentVariable('Path', $origPath, 'User')
}
Write-Host "`nLogs: $logDir"
if ($script:fail -gt 0) { Write-Host "$script:fail check(s) FAILED" -ForegroundColor Red; exit 1 }
Write-Host 'All checks passed' -ForegroundColor Green
exit 0
