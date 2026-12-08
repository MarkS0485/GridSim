<#
.SYNOPSIS
    Run the GridSim test suite in small slices, sized for an 8 GB laptop.

.DESCRIPTION
    Reads the build box's shard manifest (tests/shards/shards.json, made by tools/tests/make_shards.py; every
    GridSim.Tests class appears in it exactly once, which ShardManifestTests enforces) and runs the tests one slice
    at a time, one test host at a time. It is the PowerShell twin of tools/tests/run-shards.py, with more control:

      * Slicing.    Each shard is cut further so no slice exceeds -MaxSeconds of measured test time or -MaxClasses
                    classes. Per-class times come from the build box's class-durations.csv when one is found;
                    otherwise a shard's time is shared equally among its classes. Pieces are named s03-1, s03-2...,
                    so names are stable for -From and -Resume.
      * Selection.  -Shard s03,s07 (whole shards or slice names), -Match '*Accel*','Cycle*' (class-name wildcards),
                    -Changed (classes defined in test files changed since -Since, default origin/main), -Project
                    (tests, app, scripting, all).
      * Memory.     A workstation GC (DOTNET_gcServer=0), an optional heap cap on the test host (-HeapLimitMB),
                    xUnit threads (-Threads, default 1), and a free-RAM check before each slice (-MinFreeMB), which
                    waits up to -WaitForMemorySec for memory to come back.
      * Build.      -Build (or a missing test assembly) builds only the selected test projects, one node, no build
                    server or node reuse, then shuts the build servers down to give the memory back.
      * Results.    One TRX per slice in -Results (default TestResults-slices); state.json records each slice's
                    outcome, so -Resume skips the slices that passed and -RerunFailed runs only the ones that failed.

    Nothing here changes what a test asserts: the slices together are the selected classes, unchanged.

.EXAMPLE
    .\tools\tests\Run-TestSlices.ps1 -Plan
    Show the slices (no build, no run).

.EXAMPLE
    .\tools\tests\Run-TestSlices.ps1 -Build -MaxSeconds 120
    Build the test projects, then run everything in slices of at most about two minutes.

.EXAMPLE
    .\tools\tests\Run-TestSlices.ps1 -Match '*Accel*' -Project tests
    Only the accelerator-tier test classes.

.EXAMPLE
    .\tools\tests\Run-TestSlices.ps1 -Changed -Since HEAD~3
    Only the classes in test files changed over the last three commits.

.EXAMPLE
    .\tools\tests\Run-TestSlices.ps1 -Resume -KeepGoing
    Carry on after an interruption, skipping the slices that already passed, and don't stop at a failure.

.NOTES
    Exit codes: 0 all selected slices passed; 1 a slice failed (or a build failed); 2 usage error.
#>
[CmdletBinding()]
param(
    [ValidateSet('tests', 'app', 'scripting', 'all')]
    [string]$Project = 'all',
    [string[]]$Shard,
    [string[]]$Match,
    [switch]$Changed,
    [string]$Since = 'origin/main',
    [double]$MaxSeconds = 180,
    [int]$MaxClasses = 40,
    [string]$Durations,
    [int]$Threads = 1,
    [int]$HeapLimitMB = 0,
    [int]$MinFreeMB = 1500,
    [int]$WaitForMemorySec = 120,
    [string]$HangTimeout = '20m',
    [string]$Configuration = 'Release',
    [switch]$Build,
    [switch]$SkipBuild,
    [string]$From,
    [switch]$Resume,
    [switch]$RerunFailed,
    [switch]$KeepGoing,
    [switch]$Plan,
    [string]$Results
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

# ---- locations ------------------------------------------------------------------------------------------------
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Manifest = Join-Path $Root 'tests\shards\shards.json'
if (-not $Results) { $Results = Join-Path $Root 'TestResults-slices' }
$StatePath = Join-Path $Results 'state.json'
$Projects = [ordered]@{
    tests     = 'tests\GridSim.Tests\GridSim.Tests.csproj'
    app       = 'tests\GridSim.App.Tests\GridSim.App.Tests.csproj'
    scripting = 'tests\GridSim.Scripting.Tests\GridSim.Scripting.Tests.csproj'
}
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Fail-Usage([string]$why) {
    Write-Host "error: $why" -ForegroundColor Red
    exit 2
}

if (-not (Test-Path $Manifest)) { Fail-Usage "no shard manifest at $Manifest (generate it with tools/tests/make_shards.py)" }
if ($Resume -and $RerunFailed) { Fail-Usage '-Resume and -RerunFailed are exclusive' }
if ($MaxSeconds -le 0 -or $MaxClasses -lt 1 -or $Threads -lt 0) { Fail-Usage '-MaxSeconds > 0, -MaxClasses >= 1 and -Threads >= 0' }

# ---- per-class durations ----------------------------------------------------------------------------------------
# class-durations.csv (build box): class,tests,passed,skipped,seconds with the SHORT class name. Look in the given
# path, then the repo's tests/shards.
$durationBySimple = @{}
$durationCandidates = @($Durations, (Join-Path $Root 'tests\shards\class-durations.csv')) |
    Where-Object { $_ -and (Test-Path $_) }
$durationSource = 'shard average'
if ($durationCandidates) {
    $durationSource = $durationCandidates[0]
    foreach ($row in (Import-Csv $durationSource)) {
        $sec = 0.0
        if ([double]::TryParse($row.seconds, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$sec)) {
            $durationBySimple[$row.class] = $sec
        }
    }
}

function Simple-Name([string]$full) {
    # Ns.Outer+Inner -> Outer+Inner ; Ns.Class -> Class
    $i = $full.LastIndexOf('.')
    if ($i -ge 0) { return $full.Substring($i + 1) }
    return $full
}

# ---- the manifest, as classes with times -------------------------------------------------------------------------
$m = Get-Content $Manifest -Raw -Encoding UTF8 | ConvertFrom-Json
$classRows = New-Object System.Collections.Generic.List[object]
foreach ($s in $m.shards) {
    $share = 0.0
    if ($s.classes.Count -gt 0) { $share = [double]$s.seconds / $s.classes.Count }
    foreach ($c in $s.classes) {
        $simple = Simple-Name $c
        $sec = $share
        if ($durationBySimple.ContainsKey($simple)) { $sec = $durationBySimple[$simple] }
        elseif ($durationBySimple.Count -gt 0) { $sec = 5.0 }   # a class the timing run never saw (new): assume short
        $classRows.Add([pscustomobject]@{ Shard = $s.name; Class = $c; Simple = $simple; Seconds = $sec })
    }
}

# ---- selection --------------------------------------------------------------------------------------------------
$selected = $classRows
if ($Shard) {
    # A shard name selects the whole shard; a slice name (s03-2) is applied after slicing, below.
    $wholeShards = $Shard | Where-Object { $_ -notmatch '-\d+$' }
    $sliceNames = $Shard | Where-Object { $_ -match '-\d+$' }
    $parents = @($wholeShards) + @($sliceNames | ForEach-Object { $_ -replace '-\d+$', '' })
    $unknown = $parents | Where-Object { $_ -and -not ($m.shards.name -contains $_) }
    if ($unknown) { Fail-Usage ("no such shard: " + ($unknown -join ', ') + " (see -Plan)") }
    $selected = $selected | Where-Object { $parents -contains $_.Shard }
}
if ($Match) {
    $selected = $selected | Where-Object {
        $row = $_
        @($Match | Where-Object { $row.Simple -like $_ -or $row.Class -like $_ }).Count -gt 0
    }
}
if ($Changed) {
    Push-Location $Root
    try {
        $files = @(git diff --name-only "$Since" -- tests 2>$null) + @(git diff --name-only -- tests 2>$null) +
                 @(git ls-files --others --exclude-standard -- tests 2>$null)
    } finally { Pop-Location }
    $files = $files | Where-Object { $_ -like '*.cs' } | Sort-Object -Unique
    $names = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($f in $files) {
        $p = Join-Path $Root $f
        if (-not (Test-Path $p)) { continue }
        foreach ($mm in [regex]::Matches((Get-Content $p -Raw -Encoding UTF8), '\bclass\s+([A-Za-z_][A-Za-z0-9_]*)')) {
            [void]$names.Add($mm.Groups[1].Value)
        }
    }
    Write-Host ("changed since {0}: {1} test file(s), {2} class name(s)" -f $Since, @($files).Count, $names.Count)
    $selected = $selected | Where-Object { $names.Contains(($_.Simple -split '\+')[-1]) -or $names.Contains(($_.Simple -split '\+')[0]) }
}
$selected = @($selected | ForEach-Object { $_ })
# The App and Scripting projects are not in the manifest: each runs whole as one slice, unless a class selection
# was made (then only GridSim.Tests runs).
$classSelection = [bool]($Shard -or $Match -or $Changed)

# ---- slicing ---------------------------------------------------------------------------------------------------
$slices = New-Object System.Collections.Generic.List[object]
if ($Project -in @('tests', 'all')) {
    foreach ($group in ($selected | Group-Object Shard)) {
        $pieces = New-Object System.Collections.Generic.List[object]
        $cur = New-Object System.Collections.Generic.List[object]
        $curSec = 0.0
        foreach ($row in $group.Group) {
            if ($cur.Count -gt 0 -and (($curSec + $row.Seconds) -gt $MaxSeconds -or $cur.Count -ge $MaxClasses)) {
                $pieces.Add($cur); $cur = New-Object System.Collections.Generic.List[object]; $curSec = 0.0
            }
            $cur.Add($row); $curSec += $row.Seconds
        }
        if ($cur.Count -gt 0) { $pieces.Add($cur) }
        for ($i = 0; $i -lt $pieces.Count; $i++) {
            $name = $group.Name
            if ($pieces.Count -gt 1) { $name = '{0}-{1}' -f $group.Name, ($i + 1) }
            $sec = ($pieces[$i] | Measure-Object Seconds -Sum).Sum
            $slices.Add([pscustomobject]@{
                Name = $name; Project = $Projects['tests']; Classes = @($pieces[$i] | ForEach-Object { $_.Class }); Seconds = $sec
            })
        }
    }
    if ($Shard) {
        $sliceNames = @($Shard | Where-Object { $_ -match '-\d+$' })
        $wholeShards = @($Shard | Where-Object { $_ -notmatch '-\d+$' })
        $kept = @($slices | Where-Object { ($sliceNames -contains $_.Name) -or ($wholeShards -contains ($_.Name -replace '-\d+$', '')) })
        $slices = New-Object System.Collections.Generic.List[object]
        foreach ($k in $kept) { $slices.Add($k) }
    }
}
if (-not $classSelection) {
    foreach ($extra in @('app', 'scripting')) {
        if ($Project -in @($extra, 'all')) {
            $slices.Add([pscustomobject]@{ Name = $extra; Project = $Projects[$extra]; Classes = @(); Seconds = [double]::NaN })
        }
    }
}
if ($slices.Count -eq 0) { Write-Host 'nothing selected.'; exit 0 }

# ---- state (resume / rerun-failed / from) ----------------------------------------------------------------------
$state = @{}
if (Test-Path $StatePath) {
    $raw = Get-Content $StatePath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($p in $raw.PSObject.Properties) { $state[$p.Name] = $p.Value }
}
$todo = $slices.ToArray()
if ($From) {
    $at = -1
    for ($i = 0; $i -lt $todo.Count; $i++) { if ($todo[$i].Name -eq $From) { $at = $i; break } }
    if ($at -lt 0) { Fail-Usage "-From $From is not one of the selected slices (see -Plan)" }
    $todo = $todo[$at..($todo.Count - 1)]
}
if ($Resume) { $todo = @($todo | Where-Object { -not ($state.ContainsKey($_.Name) -and $state[$_.Name].result -eq 'passed') }) }
if ($RerunFailed) { $todo = @($todo | Where-Object { $state.ContainsKey($_.Name) -and $state[$_.Name].result -ne 'passed' }) }

# ---- plan ------------------------------------------------------------------------------------------------------
$totalClasses = ($todo | ForEach-Object { $_.Classes.Count } | Measure-Object -Sum).Sum
$knownSec = ($todo | Where-Object { -not [double]::IsNaN($_.Seconds) } | Measure-Object Seconds -Sum).Sum
Write-Host ("{0} slice(s), {1} class(es), ~{2:N0} s of measured test time (build box; a laptop is slower). Times from: {3}" -f `
    $todo.Count, $totalClasses, $knownSec, $durationSource)
if ($Plan) {
    $todo | ForEach-Object {
        $t = if ([double]::IsNaN($_.Seconds)) { 'whole project' } else { '{0,6:N0} s' -f $_.Seconds }
        $st = if ($state.ContainsKey($_.Name)) { $state[$_.Name].result } else { '' }
        '{0,-10} {1,-14} {2,4} classes  {3}' -f $_.Name, $t, $_.Classes.Count, $st
    } | Write-Host
    exit 0
}
if ($todo.Count -eq 0) { Write-Host 'nothing left to run.'; exit 0 }

# ---- build ------------------------------------------------------------------------------------------------------
function Test-AssemblyFor([string]$proj) {
    $name = [IO.Path]::GetFileNameWithoutExtension($proj)
    $dir = Join-Path $Root (Join-Path (Split-Path $proj -Parent) "bin\$Configuration")
    return [bool](Get-ChildItem -Path $dir -Filter "$name.dll" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1)
}
$needed = @($todo | ForEach-Object { $_.Project } | Sort-Object -Unique)
$toBuild = @($needed | Where-Object { $Build -or -not (Test-AssemblyFor $_) })
if ($toBuild.Count -gt 0 -and $SkipBuild) { Fail-Usage ("not built: " + ($toBuild -join ', ') + " (drop -SkipBuild)") }
foreach ($proj in $toBuild) {
    Write-Host ">> build $proj ($Configuration, one node, no build server)" -ForegroundColor Cyan
    $eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { & dotnet build (Join-Path $Root $proj) -c $Configuration -m:1 -nodeReuse:false -p:UseSharedCompilation=false -v:minimal --nologo }
    finally { $ErrorActionPreference = $eap }
    $rc = $LASTEXITCODE
    & dotnet build-server shutdown *> $null   # give the compiler servers' memory back before the tests start
    if ($rc -ne 0) { Write-Host "build failed: $proj (exit $rc)" -ForegroundColor Red; exit 1 }
}

# ---- run --------------------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $Results | Out-Null
$env:DOTNET_gcServer = '0'
$env:DOTNET_GCgen0size = $null
if ($HeapLimitMB -gt 0) { $env:DOTNET_GCHeapHardLimit = '0x{0:X}' -f ([int64]$HeapLimitMB * 1MB) } else { $env:DOTNET_GCHeapHardLimit = $null }

function Get-FreeMB {
    try { return [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024) } catch { return [int]::MaxValue }
}

function Save-State {
    $json = $state | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText($StatePath, $json, $Utf8NoBom)
}

function Read-Trx([string]$path) {
    if (-not (Test-Path $path)) { return $null }
    try {
        [xml]$x = Get-Content $path -Raw -Encoding UTF8
        $c = $x.TestRun.ResultSummary.Counters
        $failedNames = @($x.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq 'Failed' } | ForEach-Object { $_.testName })
        return [pscustomobject]@{ Total = [int]$c.total; Passed = [int]$c.passed; Failed = [int]$c.failed; NotExecuted = [int]$c.notExecuted; FailedTests = $failedNames }
    } catch { return $null }
}

$summary = New-Object System.Collections.Generic.List[object]
$failed = New-Object System.Collections.Generic.List[string]
$n = 0
foreach ($slice in $todo) {
    $n++
    # Memory gate: wait for RAM to come back rather than start a test host the laptop cannot hold.
    $free = Get-FreeMB
    $waited = 0
    while ($free -lt $MinFreeMB -and $waited -lt $WaitForMemorySec) {
        if ($waited -eq 0) { Write-Host ("   low memory: {0:N0} MB free < {1:N0} MB; waiting up to {2} s" -f $free, $MinFreeMB, $WaitForMemorySec) -ForegroundColor Yellow }
        Start-Sleep -Seconds 5; $waited += 5; $free = Get-FreeMB
    }

    $trxName = "$($slice.Name).trx"
    $trxPath = Join-Path $Results $trxName
    if (Test-Path $trxPath) { Remove-Item $trxPath -Force }
    $testArgs = @('test', (Join-Path $Root $slice.Project), '-c', $Configuration, '--no-build', '--nologo',
              '--logger', "trx;LogFileName=$trxName", '--results-directory', $Results)
    if ($HangTimeout) { $testArgs += @('--blame-hang-timeout', $HangTimeout) }
    if ($slice.Classes.Count -gt 0) {
        # The filter goes in a run-settings file, never on the command line (a long shard passes Windows' 32,767-
        # character limit). "FullyQualifiedName~Ns.Class." with the trailing dot, as run-shards.py does, so a class
        # never matches a longer class that starts with its name.
        $flt = ($slice.Classes | ForEach-Object { 'FullyQualifiedName~' + $_ + '.' }) -join '|'
        $rs = Join-Path $Results "$($slice.Name).runsettings"
        $xmlFlt = [Security.SecurityElement]::Escape($flt)
        [IO.File]::WriteAllText($rs, "<RunSettings><RunConfiguration><TestCaseFilter>$xmlFlt</TestCaseFilter></RunConfiguration></RunSettings>`n", $Utf8NoBom)
        $testArgs += @('--settings', $rs)
    }
    if ($Threads -gt 0) { $testArgs += @('--', "xunit.maxParallelThreads=$Threads") }

    $label = if ($slice.Classes.Count -gt 0) { "$($slice.Classes.Count) classes" } else { 'whole project' }
    Write-Host ("[{0}/{1}] >> {2} ({3}; {4:N0} MB free)" -f $n, $todo.Count, $slice.Name, $label, $free) -ForegroundColor Cyan
    $sw = [Diagnostics.Stopwatch]::StartNew()
    # Windows PowerShell 5.1 turns a native command's stderr into error records; under 'Stop' the first failing test's
    # output would end the whole run. The exit code is what counts, so run dotnet under 'Continue'.
    $eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { & dotnet @testArgs } finally { $ErrorActionPreference = $eap }
    $rc = $LASTEXITCODE
    $sw.Stop()

    $t = Read-Trx $trxPath
    $result = if ($rc -eq 0) { 'passed' } else { 'failed' }
    $row = [pscustomobject]@{
        Slice = $slice.Name; Result = $result; Seconds = [math]::Round($sw.Elapsed.TotalSeconds, 1)
        Total = if ($t) { $t.Total } else { $null }; Passed = if ($t) { $t.Passed } else { $null }; Failed = if ($t) { $t.Failed } else { $null }
    }
    $summary.Add($row)
    # An if-expression unrolls a one-element array into a bare string, which state.json would then hold as a string;
    # a typed variable keeps it an array.
    [string[]]$failedList = @()
    if ($t) { $failedList = @($t.FailedTests) }
    $state[$slice.Name] = [pscustomobject]@{
        result = $result; exit = $rc; seconds = $row.Seconds; total = $row.Total; failed = $row.Failed
        failedTests = $failedList; at = (Get-Date).ToString('o')
    }
    Save-State
    if ($rc -ne 0) {
        $failed.Add($slice.Name)
        if ($t -and $t.FailedTests) { $t.FailedTests | Select-Object -First 10 | ForEach-Object { Write-Host "     FAILED $_" -ForegroundColor Red } }
        if (-not $KeepGoing) { Write-Host "stopping at the first failed slice (use -KeepGoing to run the rest)." -ForegroundColor Red; break }
    }
}

# ---- summary ----------------------------------------------------------------------------------------------------
Write-Host ''
$summary | Format-Table -AutoSize | Out-String | Write-Host
$tot = ($summary | Where-Object { $_.Total -ne $null } | Measure-Object Total -Sum).Sum
$fl = ($summary | Where-Object { $_.Failed -ne $null } | Measure-Object Failed -Sum).Sum
Write-Host ("{0} slice(s) run, {1} test(s), {2} failed. Results: {3}" -f $summary.Count, $tot, $fl, $Results)
if ($failed.Count -gt 0) {
    Write-Host ("failed slices: {0}  (rerun them with -RerunFailed)" -f ($failed -join ', ')) -ForegroundColor Red
    exit 1
}
exit 0
