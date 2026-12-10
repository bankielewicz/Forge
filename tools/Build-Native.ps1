#requires -Version 7.0
# Builds lib\Forge.Native.dll from src\ (Forge's own C#) and writes lib\Forge.Native.sha256, the hash of the source
# that the self test compares with src\. Needs the .NET SDK 8 or newer (dotnet). The build runs in -BuildDir, a
# folder outside this repository: the source is copied there, obj and bin stay there, and only the finished DLL
# comes back to lib\. A Forge or a self test that runs from this checkout locks lib\Forge.Native.dll: end it first.
# Example: pwsh -NoProfile -File tools\Build-Native.ps1 -BuildDir C:\Projects\_buildtmp\forge-native
param([Parameter(Mandatory)][string]$BuildDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$src = Join-Path $root 'src'
$lib = Join-Path $root 'lib'
$BuildDir = [System.IO.Path]::GetFullPath($BuildDir)
$rootFull = [System.IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
if (($BuildDir.TrimEnd('\') + '\').StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { throw "The build folder must be outside the repository: $BuildDir" }

# the hash function of Forge.ps1 itself, so that there is one copy of it
$ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root 'Forge.ps1'), [ref]$null, [ref]$null)
$fn = $ast.Find({ param($a) $a -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $a.Name -eq 'Get-NativeSourceHash' }, $true)
if (-not $fn) { throw 'Get-NativeSourceHash is not in Forge.ps1.' }
. ([scriptblock]::Create($fn.Extent.Text))

$work = Join-Path $BuildDir 'src'
$out = Join-Path $BuildDir 'out'
foreach ($d in $work, $out) {
    if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $d | Out-Null
}
Copy-Item -Path (Join-Path $src '*') -Destination $work
& dotnet build (Join-Path $work 'Forge.Native.csproj') -c Release -o $out -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }

$dll = Join-Path $lib 'Forge.Native.dll'
Copy-Item -LiteralPath (Join-Path $out 'Forge.Native.dll') -Destination $dll -Force
$hash = Get-NativeSourceHash $src
[System.IO.File]::WriteAllText((Join-Path $lib 'Forge.Native.sha256'), "$hash`n")

# A virus scanner looks at each new DLL: load it in a new process before it ships.
& (Get-Process -Id $PID).Path -NoProfile -Command "Add-Type -Path '$dll'; foreach (`$t in 'LlamaProcRunner', 'LlamaLoadProgress', 'LlamaStats', 'LlamaKillJob', 'LlamaGui.FinalPath') { if (-not (`$t -as [type])) { throw ""The DLL has no `$t."" } }; 'The DLL loads in a new process.'"
if ($LASTEXITCODE -ne 0) { throw 'The new DLL did not load.' }
"Built lib\Forge.Native.dll. Source hash: $hash"
