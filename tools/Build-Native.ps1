#requires -Version 7.0
# Builds lib\Forge.Native.dll from src\ (Forge's own C#) and writes lib\Forge.Native.sha256, the hash of the source
# that the self test compares with src\, and the hash of the DLL. Needs the .NET SDK 8 or newer (dotnet). The build
# runs in the folder forge-native-build in -BuildDir, a folder outside this repository: the source is copied there,
# obj and bin stay there, and only the finished DLL comes back to lib\. Nothing else in -BuildDir is touched. A Forge or a self test that runs from this checkout locks lib\Forge.Native.dll: end it first.
# Example: pwsh -NoProfile -File tools\Build-Native.ps1 -BuildDir C:\Projects\_buildtmp\forge-native
param([Parameter(Mandatory)][string]$BuildDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$src = Join-Path $root 'src'
$lib = Join-Path $root 'lib'
$BuildDir = [System.IO.Path]::GetFullPath($BuildDir)
$rootFull = [System.IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
if (($BuildDir.TrimEnd('\') + '\').StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { throw "The build folder must be outside the repository: $BuildDir" }

# A virus scanner looks at each new DLL: it must load in a new process, with each class. The path goes to that
# process in an environment value, as data: a folder such as O'Brien does not break a command text (nit 4 of the
# review of pull request #2). The self test of Forge.ps1 takes this function and the next one from this file.
function Test-NativeDllLoads([string]$dll) {
    $env:FORGE_NATIVE_DLL = [IO.Path]::GetFullPath($dll)
    try {
        & (Get-Process -Id $PID).Path -NoProfile -Command @'
Add-Type -LiteralPath $env:FORGE_NATIVE_DLL
$ErrorActionPreference = 'Stop'
$names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($t in 'LlamaProcRunner', 'LlamaLoadProgress', 'LlamaStats', 'LlamaProcessLine', 'LlamaKillJob',
    'LlamaGui.FinalPath', 'LlamaGui.MoveProof', 'FitReport', 'FitDevice', 'LoadDiagnosis',
    'LoadLog', 'LoadCause', 'LoadFailure', 'MemoryFacts', 'LaunchLimits', 'LaunchCheck',
    'LaunchFacts', 'LaunchProblem', 'Severity', 'SpeedPlan', 'SpeedSet', 'SpeedRow',
    'Column', 'DataMark', 'DatasetShape', 'Recipe', 'TrainPlan', 'TrainFit', 'TrainFitResult',
    'TrainEnd', 'TrainProgress', 'ModelFile', 'ModelSet', 'ModelMark') {
    $type = $t -as [type]
    if (-not $type) { throw ('The DLL has no ' + $t + '.') }
    if (-not $type.IsPublic -or $type.FullName -cne $t -or $type.Assembly.Location -ne $env:FORGE_NATIVE_DLL) {
        throw ($t + ' did not load from this DLL.')
    }
    if (-not $names.Add($t)) { throw ('The load check repeats ' + $t + '.') }
}
$exports = [LlamaProcRunner].Assembly.GetExportedTypes()
if (-not $names.SetEquals([string[]]$exports.FullName)) { throw 'The public types in the DLL do not match the load check.' }
'The DLL loads in a new process.'
'@ | Out-Host
        return ($LASTEXITCODE -eq 0)
    } finally { Remove-Item -LiteralPath Env:FORGE_NATIVE_DLL -ErrorAction Ignore }
}
# lib\ changes only after the new DLL passed the load check where it was built: then the copy, then its record.
function Publish-NativeDll([string]$built, [string]$lib, [string]$hash) {
    if (-not (Test-NativeDllLoads $built)) { throw 'The new DLL did not load. lib is not changed.' }
    $dll = Join-Path $lib 'Forge.Native.dll'
    Copy-Item -LiteralPath $built -Destination $dll -Force
    $dllHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant()
    [System.IO.File]::WriteAllText((Join-Path $lib 'Forge.Native.sha256'), "source $hash`ndll $dllHash`n")
}

# the hash function of Forge.ps1 itself, so that there is one copy of it
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root 'Forge.ps1'), [ref]$null, [ref]$null)
$fn = $ast.Find({ param($a) $a -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $a.Name -eq 'Get-NativeSourceHash' }, $true)
if (-not $fn) { throw 'Get-NativeSourceHash is not in Forge.ps1.' }
. ([scriptblock]::Create($fn.Extent.Text))

# Only a folder that this script made is emptied: it holds the mark file.
$home2 = Join-Path $BuildDir 'forge-native-build'
$mark = Join-Path $home2 'made-by-Build-Native.txt'
if (Test-Path -LiteralPath $home2) {
    if (-not (Test-Path -LiteralPath $mark -PathType Leaf)) { throw "$home2 exists and was not made by this script. Remove it, or give another -BuildDir." }
    Remove-Item -LiteralPath $home2 -Recurse -Force
}
$work = Join-Path $home2 'src'
$out = Join-Path $home2 'out'
foreach ($d in $work, $out) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
[System.IO.File]::WriteAllText($mark, "Made by tools\Build-Native.ps1 of Forge. It removes this folder at its next build.`n")
Copy-Item -Path (Join-Path $src '*') -Destination $work
# the hash of the source that is built goes into the DLL (ForgeSourceHash), from the copy that is built
$hash = Get-NativeSourceHash $work
& dotnet build (Join-Path $work 'Forge.Native.csproj') -c Release -o $out -nologo "-p:ForgeSourceHash=$hash"
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }

# src\ must still be the source that was built, before anything in lib\ is written
if ((Get-NativeSourceHash $src) -cne $hash) { throw 'src changed during the build: build again. lib is not changed.' }
Publish-NativeDll (Join-Path $out 'Forge.Native.dll') $lib $hash
"Built lib\Forge.Native.dll. Source hash: $hash"
