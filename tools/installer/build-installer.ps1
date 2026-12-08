<#
.SYNOPSIS
  Builds the GridSim Windows installer (a per-user MSI) from this source tree. Windows only.

.DESCRIPTION
  1. Publishes every app into a staging folder (artifacts\installer-stage by default):
       the command line tool and the Avalonia desktop app with their release publish profiles (win-x64), and the
       scripting console, the case editor (console), the case editor (desktop) as self-contained single files with the
       same settings, GridSim.Web as a self-contained folder, and GridSim.Core as a framework-dependent SDK
       (the dll, its XML documentation file and its deps.json).
  2. Lays out data\, schemas\, the licence files, the Web launcher and the environment script beside them, as the
     release archives do.
  3. Runs the WiX build (installer\GridSim.Installer.wixproj) to make
       artifacts\installer\...\GridSim-<version>-win-x64.msi  (version from Directory.Build.props)
     and writes its SHA-256 beside it.
  4. With -Test, installs it silently, checks it, uninstalls it and checks the clean-up (tools\installer\test-installer.ps1).

  It does not sign anything (see the disabled signing step below), uses no network at run time of the installer, and
  needs the network only for NuGet restore (the apps' packages and the WiX packages).

.EXAMPLE
  pwsh tools\installer\build-installer.ps1 -Test

.PARAMETER Configuration
  Build configuration for the publishes and the WiX project. Default Release.

.PARAMETER StageDir
  Staging folder. Default artifacts\installer-stage under the repository root. It is emptied first.

.PARAMETER SkipPublish
  Reuse what is already in the staging folder; run only the WiX build.

.PARAMETER Test
  After building, run the install / uninstall test (installs into the current user's profile).
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$StageDir = '',
    [switch]$SkipPublish,
    [switch]$Test
)

$ErrorActionPreference = 'Stop'

# --- Windows only -------------------------------------------------------------------------------------------------
if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw 'The GridSim installer is Windows only. This script builds an MSI and must run on Windows.'
}

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $StageDir) { $StageDir = Join-Path $repo 'artifacts\installer-stage' }
$StageDir = [System.IO.Path]::GetFullPath($StageDir)
$app = Join-Path $StageDir 'app'
$web = Join-Path $StageDir 'web'
$sdk = Join-Path $StageDir 'sdk'
$work = Join-Path $StageDir '_publish'

function Invoke-Dotnet {
    param([string[]]$DotnetArgs)
    Write-Host "dotnet $($DotnetArgs -join ' ')" -ForegroundColor DarkGray
    & dotnet @DotnetArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($DotnetArgs[0]) failed with exit code $LASTEXITCODE" }
}

function Copy-Published {
    # Copy the files of one publish folder that the install wants: the executable and, when named, extra files.
    param([string]$From, [string]$Exe, [string[]]$Extra = @())
    $src = Join-Path $From $Exe
    if (-not (Test-Path $src)) { throw "$Exe was not produced in $From" }
    Copy-Item $src $app -Force
    foreach ($e in $Extra) { Copy-Item (Join-Path $From $e) $app -Force }
}

Push-Location $repo
try {
    if (-not $SkipPublish) {
        if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
        New-Item -ItemType Directory -Force $app, $web, $sdk, $work | Out-Null

        # Same single-file settings as the release publish profiles (src\GridSim.Cli\Properties\PublishProfiles\win-x64.pubxml).
        $single = @('-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true',
                    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
                    '-p:PublishTrimmed=false', '-p:PublishReadyToRun=false', '--nologo')

        # 1. CLI and desktop app: the release profiles, exactly as .github\workflows\release.yml runs them. The output
        #    folder holds the exe plus data\, schemas\, LICENSE.md, THIRD-PARTY-NOTICES.md, dotnet-THIRD-PARTY-NOTICES.txt.
        #    (No SBOM hash is injected: an installer built here is a local build, not an attested release build.)
        Invoke-Dotnet @('publish', 'src/GridSim.Cli', '-c', $Configuration, '-p:PublishProfile=win-x64', '-o', $app, '--nologo')
        $appPub = Join-Path $work 'desktop'
        Invoke-Dotnet @('publish', 'src/GridSim.App.Desktop', '-c', $Configuration, '-p:PublishProfile=win-x64', '-o', $appPub, '--nologo')
        Copy-Item (Join-Path $appPub 'GridSim.App.Desktop.exe') $app -Force
        Get-ChildItem $appPub -Filter 'OFL-*.txt' | Copy-Item -Destination $app -Force

        # 2. The other three console / desktop apps: no publish profile exists, so the same settings are given here.
        foreach ($p in @(
                @{ Proj = 'src/GridSim.Scripting.Console'; Exe = 'gridsim-script.exe'; Extra = @() },
                @{ Proj = 'src/GridSim.SchemaEditor'; Exe = 'GridSim.SchemaEditor.exe'; Extra = @() },
                @{ Proj = 'src/GridSim.SchemaEditor.Gui'; Exe = 'GridSim.SchemaEditor.Gui.exe'; Extra = @() })) {
            $out = Join-Path $work (Split-Path $p.Proj -Leaf)
            Invoke-Dotnet (@('publish', $p.Proj) + $single + @('-o', $out))
            Copy-Published -From $out -Exe $p.Exe
            Get-ChildItem $out -Filter 'OFL-*.txt' -ErrorAction SilentlyContinue | Copy-Item -Destination $app -Force
        }

        # 3. GridSim.Web: self-contained folder (not single file: it serves wwwroot files and appsettings*.json).
        Invoke-Dotnet @('publish', 'src/GridSim.Web', '-c', $Configuration, '-r', 'win-x64', '--self-contained', 'true',
                        '-p:PublishTrimmed=false', '-p:PublishReadyToRun=false', '--nologo', '-o', $web)
        if (-not (Test-Path (Join-Path $web 'GridSim.Web.exe'))) { throw 'GridSim.Web.exe was not produced' }

        # 4. GridSim.Core as an SDK: the dll and its XML documentation (and the deps file), nothing else.
        $corePub = Join-Path $work 'core'
        Invoke-Dotnet @('publish', 'src/GridSim.Core', '-c', $Configuration, '--nologo', '-o', $corePub)
        foreach ($f in 'GridSim.Core.dll', 'GridSim.Core.xml', 'GridSim.Core.deps.json') {
            if (-not (Test-Path (Join-Path $corePub $f))) { throw "$f was not produced by the GridSim.Core publish" }
            Copy-Item (Join-Path $corePub $f) $sdk -Force
        }
        Copy-Item (Join-Path $repo 'installer\sdk-README.txt') (Join-Path $sdk 'README.txt') -Force

        # 5. Licence files beside the Web and SDK folders too; the runtime notices beside the Web app.
        foreach ($f in 'LICENSE.md', 'THIRD-PARTY-NOTICES.md') {
            foreach ($d in $web, $sdk) { Copy-Item (Join-Path $app $f) $d -Force }
        }
        Copy-Item (Join-Path $app 'dotnet-THIRD-PARTY-NOTICES.txt') $web -Force

        # 6. The installer's own files.
        Copy-Item (Join-Path $repo 'installer\gridsim-env.ps1') $app -Force
        Copy-Item (Join-Path $repo 'installer\GridSim-Web.cmd') $app -Force

        # 7. The licence page of the installer: LICENSE.md as RTF (one source for the licence text).
        $text = [System.IO.File]::ReadAllText((Join-Path $repo 'LICENSE.md'), [System.Text.Encoding]::UTF8)
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.Append('{\rtf1\ansi\deff0{\fonttbl{\f0\fmodern Consolas;}}\f0\fs18 ')
        foreach ($ch in $text.ToCharArray()) {
            $c = [int]$ch
            if ($ch -eq '\') { [void]$sb.Append('\\') }
            elseif ($ch -eq '{') { [void]$sb.Append('\{') }
            elseif ($ch -eq '}') { [void]$sb.Append('\}') }
            elseif ($ch -eq "`n") { [void]$sb.Append("\par`n") }
            elseif ($ch -eq "`r") { }
            elseif ($c -gt 126) { $s = if ($c -gt 32767) { $c - 65536 } else { $c }; [void]$sb.Append("\u$s?") }
            else { [void]$sb.Append($ch) }
        }
        [void]$sb.Append('}')
        [System.IO.File]::WriteAllText((Join-Path $StageDir 'License.rtf'), $sb.ToString(), [System.Text.Encoding]::ASCII)

        Remove-Item $work -Recurse -Force

        # Checks: the things the install depends on.
        $need = @('gridsim.exe', 'gridsim-script.exe', 'GridSim.SchemaEditor.exe', 'GridSim.SchemaEditor.Gui.exe',
                  'GridSim.App.Desktop.exe', 'GridSim-Web.cmd', 'gridsim-env.ps1', 'LICENSE.md', 'THIRD-PARTY-NOTICES.md',
                  'data\bundled.sha256', 'data\matpower\lib\case9.m', 'schemas')
        foreach ($n in $need) { if (-not (Test-Path (Join-Path $app $n))) { throw "staging check failed: app\$n is missing" } }

        # The restore for the apps that have no release profile can add a win-x64 section to a packages.lock.json.
        $locks = & git status --porcelain -- '*packages.lock.json' 2>$null
        if ($locks) { Write-Warning "packages.lock.json changed during the publishes (review, do not commit blindly):`n$($locks -join "`n")" }
    }

    # --- WiX build ------------------------------------------------------------------------------------------------
    Invoke-Dotnet @('build', 'installer/GridSim.Installer.wixproj', '-c', $Configuration, "-p:StageDir=$StageDir", '--nologo')

    $msi = Get-ChildItem (Join-Path $repo 'artifacts\installer') -Recurse -Filter 'GridSim-*-win-x64.msi' |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $msi) { throw 'The WiX build finished but no GridSim-*-win-x64.msi was found under artifacts\installer.' }

    # ------------------------------------------------------------------------------------------------------------
    # CODE SIGNING: DISABLED. No code-signing certificate exists today, so the MSI and the exes inside it are unsigned and
    # Windows SmartScreen will warn when the MSI is run ("Windows protected your PC" / unknown publisher). To turn this
    # on later: get a certificate, set $SigningEnabled = $true, and set GRIDSIM_SIGN_THUMBPRINT (certificate in the
    # user's store). The exes inside the MSI must be signed BEFORE the WiX build (sign the files in $app, $web, $sdk
    # after the publishes) and the MSI after it, as the release workflow does for the exes.
    $SigningEnabled = $false
    if ($SigningEnabled) {
        $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
            Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
        & $tool.FullName sign /fd SHA256 /td SHA256 /tr 'http://timestamp.digicert.com' /sha1 $env:GRIDSIM_SIGN_THUMBPRINT $msi.FullName
        if ($LASTEXITCODE -ne 0) { throw 'signtool failed' }
    }
    else {
        Write-Warning 'The installer is NOT code signed (no certificate yet): SmartScreen will warn when it is run.'
    }

    $hash = (Get-FileHash $msi.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path ($msi.FullName + '.sha256') -Value "$hash  $($msi.Name)" -Encoding Ascii
    Write-Host ("Built {0} ({1:N0} MB), sha256 {2}" -f $msi.FullName, ($msi.Length / 1MB), $hash) -ForegroundColor Green

    if ($Test) {
        & (Join-Path $PSScriptRoot 'test-installer.ps1') -Msi $msi.FullName
        if ($LASTEXITCODE -ne 0) { throw 'The installer test failed.' }
    }
}
finally {
    Pop-Location
}
