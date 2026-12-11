#requires -Version 7.0
# Runs the unit tests of src\ (tests\Forge.Native.Tests) and measures their line coverage of src\. Needs the .NET
# SDK 8 or newer (dotnet). The build runs in the folder forge-native-tests in -BuildDir, a folder outside this
# repository (on GitHub: RUNNER_TEMP); nothing else in -BuildDir is touched. Exit code 0 only when every test
# passed and the line coverage of src\ in total is -Threshold percent or more.
# Example: pwsh -NoProfile -File tools\Test-Native.ps1 -BuildDir C:\Projects\_buildtmp\forge-native
param([string]$BuildDir = $env:RUNNER_TEMP, [int]$Threshold = 95, [string]$NativeProject = '')
$ErrorActionPreference = 'Stop'
if (-not $BuildDir) { throw 'Give -BuildDir: a folder outside the repository.' }
$root = Split-Path $PSScriptRoot
$BuildDir = [System.IO.Path]::GetFullPath($BuildDir)
$rootFull = [System.IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
if (($BuildDir.TrimEnd('\') + '\').StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { throw "The build folder must be outside the repository: $BuildDir" }

# Only a folder that this script made is emptied: it holds the mark file.
$work = Join-Path $BuildDir 'forge-native-tests'
$mark = Join-Path $work 'made-by-Test-Native.txt'
if (Test-Path -LiteralPath $work) {
    if (-not (Test-Path -LiteralPath $mark -PathType Leaf)) { throw "$work exists and was not made by this script. Remove it, or give another -BuildDir." }
    Remove-Item -LiteralPath $work -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $work | Out-Null
[System.IO.File]::WriteAllText($mark, "Made by tools\Test-Native.ps1 of Forge. It removes this folder at its next run.`n")

$proj = Join-Path $root 'tests\Forge.Native.Tests\Forge.Native.Tests.csproj'
# DebugType=portable: coverage needs the symbols of src\ (the shipped DLL, from tools\Build-Native.ps1, has none)
$cov = Join-Path $work 'coverage'
$a = @('test', $proj, '-c', 'Release', '-nologo', '--artifacts-path', (Join-Path $work 'artifacts'), '--results-directory', (Join-Path $work 'results'),
    '/p:DebugType=portable', '/p:CollectCoverage=true', '/p:CoverletOutputFormat=cobertura', "/p:CoverletOutput=$cov\", "/p:Threshold=$Threshold", '/p:ThresholdType=line', '/p:ThresholdStat=total', '/p:Include=[Forge.Native]*')
if ($NativeProject) { $a += "-p:NativeProject=$NativeProject" }
& dotnet @a
$code = $LASTEXITCODE

# the line coverage of each file of src\, from the report
$report = Join-Path $cov 'coverage.cobertura.xml'
if (Test-Path -LiteralPath $report) {
    $x = [xml](Get-Content -LiteralPath $report -Raw)
    $files = @{}
    foreach ($c in $x.SelectNodes('//class')) {
        $f = Split-Path $c.filename -Leaf
        if (-not $files[$f]) { $files[$f] = @{} }
        foreach ($l in $c.SelectNodes('lines/line')) { $n = [int]$l.number; $files[$f][$n] = [bool]($files[$f][$n]) -or ([int]$l.hits -gt 0) }
    }
    $all = 0; $hit = 0
    foreach ($f in ($files.Keys | Sort-Object)) {
        $t = $files[$f].Count; $h = @($files[$f].Values | Where-Object { $_ }).Count; $all += $t; $hit += $h
        $miss = @($files[$f].Keys | Where-Object { -not $files[$f][$_] } | Sort-Object)
        'line coverage {0}: {1:N1}% ({2} of {3}){4}' -f $f, (100.0 * $h / [Math]::Max($t, 1)), $h, $t, $(if ($miss) { "; lines not run: $($miss -join ', ')" } else { '' })
    }
    'line coverage of src in total: {0:N1}% ({1} of {2}), wanted {3}% or more' -f (100.0 * $hit / [Math]::Max($all, 1)), $hit, $all, $Threshold
    # the gate does not trust coverlet alone: no lines, or a total under the threshold, fails here too
    if ($all -eq 0) { 'The report has no lines of src: the coverage was not measured.'; if ($code -eq 0) { $code = 1 } }
    elseif (100.0 * $hit / $all -lt $Threshold) { 'The line coverage of src is under the threshold.'; if ($code -eq 0) { $code = 1 } }
} else {
    'No coverage report: the coverage was not measured.'
    if ($code -eq 0) { $code = 1 }
}
exit $code
