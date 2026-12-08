# gridsim-env.ps1 - installed beside gridsim.exe; run by the GridSim MSI at install and uninstall (as the user).
#
# Sets the per-user variable GRIDSIM_HOME to the install folder, and only if the user has not got one already (user or
# machine scope). It records what it set in HKCU\Software\GridSim\Installer\Env, and on uninstall removes the variable
# only when that record exists and the variable still holds the value it set. A variable the user set is never
# overwritten and never removed. No network, no output files.
#
# Action Set    install: set GRIDSIM_HOME if absent.
# Action Remove uninstall: remove it if this installer set it and it is unchanged.
param(
    [Parameter(Mandatory = $true)][ValidateSet('Set', 'Remove')][string]$Action
)

$ErrorActionPreference = 'Stop'
$varName = 'GRIDSIM_HOME'
$markKey = 'HKCU:\Software\GridSim\Installer\Env'
$home_ = $PSScriptRoot.TrimEnd('\')

try {
    if ($Action -eq 'Set') {
        $user = [Environment]::GetEnvironmentVariable($varName, 'User')
        $machine = [Environment]::GetEnvironmentVariable($varName, 'Machine')
        $recorded = $null
        if (Test-Path $markKey) { $recorded = (Get-ItemProperty -Path $markKey -Name $varName -ErrorAction SilentlyContinue).$varName }
        if ([string]::IsNullOrEmpty($user) -and [string]::IsNullOrEmpty($machine)) {
            [Environment]::SetEnvironmentVariable($varName, $home_, 'User')
            New-Item -Path $markKey -Force | Out-Null
            Set-ItemProperty -Path $markKey -Name $varName -Value $home_
        }
        elseif ($recorded -and $user -eq $recorded -and $recorded -ne $home_) {
            # An upgrade or a reinstall into another folder: the variable is still the one this installer set.
            [Environment]::SetEnvironmentVariable($varName, $home_, 'User')
            Set-ItemProperty -Path $markKey -Name $varName -Value $home_
        }
        # Otherwise the user's own value stays exactly as it is.
    }
    else {
        if (Test-Path $markKey) {
            $recorded = (Get-ItemProperty -Path $markKey -Name $varName -ErrorAction SilentlyContinue).$varName
            $user = [Environment]::GetEnvironmentVariable($varName, 'User')
            if ($recorded -and $user -eq $recorded) {
                [Environment]::SetEnvironmentVariable($varName, $null, 'User')
            }
            Remove-ItemProperty -Path $markKey -Name $varName -ErrorAction SilentlyContinue
            if (-not (Get-Item $markKey).GetValueNames() -and -not (Get-Item $markKey).GetSubKeyNames()) {
                Remove-Item -Path $markKey -ErrorAction SilentlyContinue
            }
        }
    }
}
catch {
    # Never fail the install over a convenience variable.
    exit 0
}
