#requires -Version 7.0
# Forge: start and stop llama-server, tune it, keep llama.cpp up to date, and show its chat page.
param(
    [string]$RepoDir = '',   # llama.cpp folder; empty: the saved one, then the parent folder
    [string]$ModelsDir = 'C:\Models',
    [switch]$SelfTest,   # build everything, print the command line, do not show the window
    [switch]$SmokeTest,  # show the window, start the embedded browser, close after a few seconds
    [switch]$BuildTest,  # no window: fetch, then configure and build, and print the log
    [switch]$Snapshot,   # show the window, save a picture of each page to docs\screenshots, close
    [switch]$Tray,       # start with no window: Forge waits in the tray (Start with Windows starts it so)
    [string]$SetupTest = ''  # test only: show tools as missing or old, for example 'CMake=missing;Git=old;repo=none'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase

$lib = Join-Path $PSScriptRoot 'lib'
Add-Type -Path (Join-Path $lib 'Microsoft.Web.WebView2.Core.dll')
Add-Type -Path (Join-Path $lib 'Microsoft.Web.WebView2.Wpf.dll')
[Microsoft.Web.WebView2.Core.CoreWebView2Environment]::SetLoaderDllFolderPath($lib)

# Forge's own C# is in src\ and ships compiled as lib\Forge.Native.dll (tools\Build-Native.ps1), so a normal start
# compiles nothing. Bitdefender refused some of this code when PowerShell compiled it in memory, and a virus scanner
# on another computer may do the same. When the DLL is missing, cannot load, or is made for a newer .NET than this
# PowerShell runs on, Forge compiles the source as before, in the same parts (the job last and alone, in
# Initialize-KillJob).
$script:nativeDir = Join-Path $PSScriptRoot 'src'
$script:nativeDll = Join-Path $lib 'Forge.Native.dll'
$script:nativeError = ''      # why the DLL was not used, or ''

# The SHA-256 of the source of the DLL: the project file and each .cs file, in name order, each name and its text
# with LF line ends. The build writes it beside the DLL (lib\Forge.Native.sha256); the self test compares.
function Get-NativeSourceHash([string]$dir = $script:nativeDir) {
    $names = [string[]]@(Get-ChildItem -LiteralPath $dir -File | Where-Object { $_.Extension -in '.cs', '.csproj' } | ForEach-Object { $_.Name })
    [Array]::Sort($names, [StringComparer]::Ordinal)
    $sb = [System.Text.StringBuilder]::new()
    foreach ($n in $names) { [void]$sb.Append($n).Append("`n").Append([System.IO.File]::ReadAllText((Join-Path $dir $n)).Replace("`r`n", "`n")).Append("`n") }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $h = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($sb.ToString())) } finally { $sha.Dispose() }
    return ([BitConverter]::ToString($h) -replace '-', '').ToLowerInvariant()
}

# Loads the classes: 'lib' when the DLL gave them, else 'source'. A check gives other values.
function Import-ForgeNative([string]$dll = $script:nativeDll, [string]$dir = $script:nativeDir, [int]$major = [Environment]::Version.Major) {
    if ($major -lt 8) { $script:nativeError = "the DLL is made for .NET 8, this PowerShell runs on .NET $major" }
    elseif (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { $script:nativeError = "$dll is missing" }
    else {
        try { Add-Type -Path $dll; return 'lib' } catch { $script:nativeError = "$dll did not load: $_" }
    }
    if (-not ('LlamaProcRunner' -as [type])) { Add-Type -TypeDefinition ([System.IO.File]::ReadAllText((Join-Path $dir 'LlamaNative.cs'))) }
    if (-not ('LlamaGui.FinalPath' -as [type])) { Add-Type -TypeDefinition ([System.IO.File]::ReadAllText((Join-Path $dir 'FinalPath.cs'))) }
    # the rules (FitReport and the files that come after it) have no window code and no call into Windows; one
    # compile for all of them, so that one can use the classes of another
    $rules = @(Get-ChildItem -LiteralPath $dir -File | Where-Object { $_.Extension -eq '.cs' -and $_.Name -notin 'LlamaNative.cs', 'FinalPath.cs', 'KillJob.cs' } | ForEach-Object { $_.FullName })
    if ($rules.Count -and -not ('FitReport' -as [type])) { Add-Type -Path $rules }
    return 'source'
}
$script:nativeFrom = Import-ForgeNative
# The self test: 'check' runs the three checks that need the loaded DLL, 'skip' lists them as one skipped part. They
# run where the DLL loaded, and where it is demanded (GitHub: a DLL that is not used must fail there); else a
# computer that cannot use the DLL (an older PowerShell, a scanner) passes with the fallback (nit 3 of the review).
function Get-NativeCheckMode([string]$from, [bool]$demanded) {
    if ($from -eq 'lib') { return 'check' }
    if ($demanded) { return 'check' }
    return 'skip'
}

$dataDir = Join-Path $env:LOCALAPPDATA 'Forge'
$settingsFile = Join-Path $dataDir 'settings.json'
$profilesFile = Join-Path $dataDir 'profiles.json'
# The self test ends with a check that the user's data folder holds what it held here, before Forge did
# anything: a test run writes and deletes nothing there, also not while it starts. Names, sizes and
# times; the folder of the embedded page (webview) is left out.
function Get-DataFolderPrint([string]$root) {
    $root = [System.IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    if (-not (Test-Path -LiteralPath $root)) { return '(no folder)' }
    $items = foreach ($top in @(Get-ChildItem -LiteralPath $root -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'webview' })) {
        $top
        if ($top.PSIsContainer) { Get-ChildItem -LiteralPath $top.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    }
    return ((@('(folder)') + @($items | ForEach-Object { '{0}|{1}|{2}' -f $_.FullName.Substring($root.Length), $(if ($_.PSIsContainer) { 'dir' } else { $_.Length }), $_.LastWriteTimeUtc.Ticks } | Sort-Object)) -join "`n")
}
$script:selfDataRoot = $dataDir
$script:selfDataPrint = if ($SelfTest) { Get-DataFolderPrint $dataDir } else { '' }
# Start with Windows (plan item 4) writes one value under this key. HKCU: no admin rights are needed.
$script:runKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run'
$script:runValueName = 'Forge'
# The values under HKCU Run that belong to Forge, as text: its own name, and any value that starts a Forge.ps1.
# Other programs change their own values at any time, so their values are not in the print. The self test
# compares the print of its start with the print at its end (G-5: a test run writes nothing in the registry).
# A key that is not there and a key with no value of Forge give the same print: on a new Windows profile,
# another program makes the empty key at any time (seen on the runner of GitHub).
function Get-RunKeyPrint {
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($script:runKeyPath, $false)
    if (-not $k) { return '(no value of Forge)' }
    try {
        $own = foreach ($n in $k.GetValueNames()) {
            $v = [string]$k.GetValue($n, '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if ($n -eq $script:runValueName -or $v -like '*Forge.ps1*') { '{0}|{1}|{2}' -f $n, $k.GetValueKind($n), $v }
        }
        if (-not @($own).Count) { return '(no value of Forge)' }
        return (@($own | Sort-Object) -join "`n")
    } finally { $k.Dispose() }
}
$script:selfRunPrint = if ($SelfTest) { try { Get-RunKeyPrint } catch { "error: $_" } } else { '' }
# A test run (-SelfTest, -SmokeTest, -BuildTest, -Snapshot, -SetupTest) reads the user's files, but writes
# none of them: each writer in the data folder asks Test-UserFileBlocked first. The folder is kept here
# once, so a test that points a file somewhere else cannot open the user's folder by mistake.
# One exception: -SmokeTest and -Snapshot open the embedded page with its own folder (webview).
$script:testRun = [bool]($SelfTest -or $SmokeTest -or $BuildTest -or $Snapshot -or $SetupTest)
$script:userDataDir = [System.IO.Path]::GetFullPath($dataDir).TrimEnd('\') + '\'
function Test-UserFileBlocked([string]$path) {
    if (-not $script:testRun) { return $false }
    $full = try { [System.IO.Path]::GetFullPath($path) } catch { return $true }
    return ($full.TrimEnd('\') + '\').StartsWith($script:userDataDir, [System.StringComparison]::OrdinalIgnoreCase)
}
# A test run writes nothing in the registry either (G-5). Set-Autostart asks this first. A check can stand it
# in; the registry writer does not use it (it reads $script:testRun itself).
function Test-RegistryBlocked { return [bool]$script:testRun }
# One Forge for each user session (review finding 3): two windows would share the staging folders of a
# programs download, the part files of a model download and the settings. A named semaphore with one place
# is the lock: the first Forge holds it, and Windows frees it when that Forge ends, also after a crash.
# (A mutex belongs to one thread, so a check in the same thread could not hold it against itself.)
# The lock is one for each data folder: two Forges with two data folders share no file.
$script:oneForgeName = 'Local\Forge-' + [System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes([System.IO.Path]::GetFullPath($dataDir).ToLowerInvariant()))).Substring(0, 16)
function Get-OneForgeLock([string]$name) {
    $sem = [System.Threading.Semaphore]::new(1, 1, $name)
    if ($sem.WaitOne(0)) { return $sem }
    $sem.Dispose()
    return $null
}

# True while a Forge holds the lock. It only looks: it does not take the lock.
function Test-ForgeRuns([string]$name = $script:oneForgeName) {
    $s = $null
    if ([System.Threading.Semaphore]::TryOpenExisting($name, [ref]$s)) { $s.Dispose(); return $true }
    return $false
}

# An OK box. A self test and a build test have no person to read it: the text goes to the Update log.
function Show-Note([string]$text, [string]$title, $owner = $null) {
    if ($SelfTest -or $BuildTest) { try { Add-UpdLog "note (not shown in a test): $text" } catch { }; return }
    if ($owner) { [void][Windows.MessageBox]::Show($owner, $text, $title, 'OK', 'Information') }
    else { [void][Windows.MessageBox]::Show($text, $title, 'OK', 'Information') }
}

# The Forge that holds the lock also waits for a named event: a second start sets it, and the first Forge shows
# its window, also when the window waits in the tray. The name is the name of the lock with -show: one for each
# data folder (a semaphore and an event cannot share a name). Auto reset: one signal shows the window one time.
function Get-ShowSignalName([string]$lockName = $script:oneForgeName) { return $lockName + '-show' }
function New-ShowSignal([string]$name) { return [System.Threading.EventWaitHandle]::new($false, [System.Threading.EventResetMode]::AutoReset, $name) }

# The second start: True when a Forge of this data folder waits for the signal and got it. A Forge that runs as
# administrator refuses a normal start (no access); then the old way is used.
function Send-ShowSignal([string]$name) {
    $h = $null
    try {
        if (-not [System.Threading.EventWaitHandle]::TryOpenExisting($name, [ref]$h)) { return $false }
        return [bool]$h.Set()
    } catch { return $false } finally { if ($h) { $h.Dispose() } }
}

# The program that the user just started may bring a window to the front; a Forge that waits in the tray may
# not. So this start waits until the window of the other Forge shows (3 s at most), then brings it to the front
# as before item 4.
# The other Forge in a list of pwsh.exe processes: its command line has Forge.ps1 and no test switch of the param
# block (a self test, a smoke test, a build test, a snapshot, a setup test is never chosen: review of pull request
# #2). Among the others, the first that has a window within $tries rounds of 100 ms ($hasWindow; 30: 3 s); with
# none, the first of them, as before. $null when there is none.
function Select-OtherForge($list, [scriptblock]$hasWindow, [int]$tries = 30) {
    $cands = @($list | Where-Object { $_.ProcessId -ne $PID -and [string]$_.CommandLine -like '*Forge.ps1*' -and [string]$_.CommandLine -notmatch '(?i)\s-(SelfTest|SmokeTest|BuildTest|Snapshot|SetupTest)\b' })
    if (-not $cands.Count) { return $null }
    for ($i = 0; $i -lt $tries; $i++) {
        foreach ($c in $cands) { if (& $hasWindow $c.ProcessId) { return $c } }
        Start-Sleep -Milliseconds 100
    }
    return $cands[0]
}
function Set-OtherForgeFront {
    try {
        $all = Get-CimInstance Win32_Process -Filter "Name = 'pwsh.exe'" -ErrorAction Stop
        $other = Select-OtherForge $all { param($id) try { (Get-Process -Id $id -ErrorAction Stop).MainWindowHandle -ne [IntPtr]::Zero } catch { $false } }
        if (-not $other) { return }
        [void](New-Object -ComObject WScript.Shell).AppActivate([int]$other.ProcessId)
    } catch { }
}

# A second start: the Forge that runs shows its window (also from the tray), and this start ends. A start at
# login (-Tray) shows nothing: the Forge that runs stays as it is.
function Show-OtherForge {
    if ($Tray) { return }
    if (Send-ShowSignal (Get-ShowSignalName)) { Set-OtherForgeFront; return }
    # a Forge from before item 4 waits for no signal: the old way
    Show-Note 'Forge already runs. Its window comes to the front when you press OK.' 'Forge'
    Set-OtherForgeFront
}

# a test run takes no part: it writes nothing, and it can run beside the Forge of the user. It makes no show
# event either, so it can never take the signal that a second start gives to the Forge of the user.
$script:showSignal = $null
if (-not $script:testRun) {
    $script:oneForge = Get-OneForgeLock $script:oneForgeName
    if (-not $script:oneForge) { Show-OtherForge; exit 0 }
    # an event that cannot be made does not stop the start: a second start then shows the old box
    try { $script:showSignal = New-ShowSignal (Get-ShowSignalName) } catch { $script:showSignal = $null }
}

# A test run does not make the data folder either: on a new computer it finds no files and leaves none.
if (-not (Test-UserFileBlocked $dataDir)) { New-Item -ItemType Directory -Force -Path $dataDir | Out-Null }

# First start of Forge: take a copy of what the prototype kept (settings, the API key, the chats of
# the embedded page). Copy only. Nothing in the old folder changes, and nothing here is replaced.
function Copy-PrototypeData([string]$fromDir, [string]$toDir) {
    foreach ($n in 'settings.json', 'api-key.txt', 'webview') {
        $from = Join-Path $fromDir $n; $to = Join-Path $toDir $n
        if (Test-UserFileBlocked $to) { continue }     # a test run does not write the files of the user
        try { if ((Test-Path -LiteralPath $from) -and -not (Test-Path -LiteralPath $to)) { Copy-Item -LiteralPath $from -Destination $to -Recurse } } catch { }
    }
}
$oldDataDir = Join-Path $env:LOCALAPPDATA 'LlamaServerGui'
Copy-PrototypeData $oldDataDir $dataDir

$keyFile = Join-Path $dataDir 'api-key.txt'
$repoUrl = 'https://github.com/ggml-org/llama.cpp.git'
$saved = try { Get-Content $settingsFile -Raw -ErrorAction Stop | ConvertFrom-Json } catch { $null }

function Test-IsRepo([string]$dir) {
    return [bool]($dir -and (Test-Path -LiteralPath (Join-Path $dir '.git')) -and (Test-Path -LiteralPath (Join-Path $dir 'CMakeLists.txt')) -and (Test-Path -LiteralPath (Join-Path $dir 'tools\server')))
}

# LlamaGui.FinalPath (src\FinalPath.cs): the final path of an open folder, every link and junction followed.

# One spelling for one folder. Checks that compare folders then cannot be passed with a second
# path to the same place.
function Get-CanonicalDir([string]$dir) {
    if (-not $dir) { return '' }
    $full = [System.IO.Path]::GetFullPath($dir)
    if (Test-Path -LiteralPath $full) {
        # A folder that exists must get its final path. Without it, two paths to one folder
        # could look like two folders, so the caller gets an error and does not use the folder.
        $final = [LlamaGui.FinalPath]::Get($full)
        if (-not $final) { throw "Windows did not give the real path of $full" }
        $full = $final
    }
    $root = [System.IO.Path]::GetPathRoot($full)
    if ($full.Length -gt $root.Length) { $full = $full.TrimEnd('\', '/') }
    return $full
}

# the server program always comes from the repository folder
# Ready programs that Setup downloaded from a release are kept here, apart from a llama.cpp folder.
$script:ProgramsDir = Join-Path $dataDir 'llama'

# A build in the llama.cpp folder comes first. Without one, the downloaded programs are used.
function Set-ServerExe {
    $built = if ($script:RepoDir) { Join-Path $script:RepoDir 'build-win\bin\llama-server.exe' } else { '' }
    $ready = Join-Path $script:ProgramsDir 'bin\llama-server.exe'
    $script:ServerExe = if ($built -and (Test-Path -LiteralPath $built)) { $built } elseif (Test-Path -LiteralPath $ready) { $ready } else { $built }
}

function Set-RepoDir([string]$dir) {
    try { $dir = Get-CanonicalDir $dir }
    catch {
        # no folder is better than a folder this window cannot identify
        $script:repoError = "Not used: $_"
        $script:RepoDir = ''; $script:ServerExe = ''; $script:backupMade = $false
        return $false
    }
    if ($dir -ne $script:RepoDir) { $script:backupMade = $false }
    $script:RepoDir = $dir
    Set-ServerExe
    return $true
}

$script:repoError = ''
$found = @($RepoDir, $saved.RepoDir, (Split-Path $PSScriptRoot -Parent), $PSScriptRoot) | Where-Object { $_ -and (Test-IsRepo $_) } | Select-Object -First 1
[void](Set-RepoDir ([string]$found))

# One random key, as plain ASCII with no BOM: the server uses each line of the file as it is.
function New-ApiKey([string]$path = $keyFile) {
    if (Test-UserFileBlocked $path) { throw "A test run does not write the API key file of the user ($path)." }
    $key = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
    [System.IO.File]::WriteAllText($path, $key + "`n", [System.Text.ASCIIEncoding]::new())
}

# the first key in the file, or '' when there is none
function Get-ApiKey([string]$path = $keyFile) {
    if (-not (Test-Path $path)) { return '' }
    $line = Get-Content -Path $path | Where-Object { $_ -and -not $_.StartsWith('#') } | Select-Object -First 1
    return "$line".Trim()
}

# Some .gguf files are not models: "imatrix" files hold data that was used to make the model files,
# and "mtp-" files are a small helper part (a prediction layer) that goes with a model.
function Test-NotAModelName([string]$name) { return [bool]($name -match '(?i)(^|[._-])imatrix\.gguf$' -or $name -match '(?i)^mtp-') }

# The repository of a checked file, while its record still fits the file (size and time of writing); else ''.
function Get-RecordRepo($rec, $fi) {
    if ($rec -and $fi -and $fi.Length -eq [long]$rec.size -and $fi.LastWriteTimeUtc.Ticks -eq [long]$rec.written) { return [string]$rec.repo }
    return ''
}

# The picture file of a model file, now: a checked model file gets only a picture file checked for the same
# repository, and a model file with no record only a picture file with no record, as before the records (an
# old folder can hold the files of two publishers). With none, the server runs the model without images: a
# wrong picture file is worse than none. Start asks again (Get-ServerArgs): a file can change after a scan.
function Get-ModelMmproj([string]$modelPath, $recs = $null) {
    if (-not $modelPath) { return $null }
    $fi = Get-Item -LiteralPath $modelPath -ErrorAction Ignore
    if (-not $fi) { return $null }
    if ($null -eq $recs) { $recs = (Get-ModelsData).files }
    $mrepo = Get-RecordRepo $recs[$fi.FullName] $fi
    $mm = Get-ChildItem -LiteralPath $fi.DirectoryName -Filter 'mmproj*.gguf' -File -ErrorAction Ignore | Where-Object { (Get-RecordRepo $recs[$_.FullName] $_) -eq $mrepo } | Select-Object -First 1
    if ($mm) { return $mm.FullName }
    return $null
}

# The folder and the names are read literally: PowerShell reads "[" and "]" in a -Path or a -like pattern as a pattern.
function Get-Models([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir)) { return @() }
    $all = Get-ChildItem -LiteralPath $dir -Recurse -Filter *.gguf -File
    # the records of checked files (Set-FileRecord) tell which picture file belongs to which model file
    $recs = (Get-ModelsData).files
    $list = foreach ($f in $all) {
        if ($f.Name -like 'mmproj*' -or (Test-NotAModelName $f.Name)) { continue }
        $parts = @($f)
        $name = $f.BaseName
        # llama.cpp writes the two numbers with %05d: ASCII digits only (\d also takes other digits)
        if ($f.Name -match '^(.*)-([0-9]{5})-of-([0-9]{5})\.gguf$') {
            if ($Matches[2] -ne '00001') { continue }
            $name = $Matches[1]
            $stem = [System.Management.Automation.WildcardPattern]::Escape($name)
            $parts = @($all | Where-Object { $_.DirectoryName -eq $f.DirectoryName -and $_.Name -like "$stem-*-of-$($Matches[3]).gguf" })
        }
        # the picture file by the rule of Get-ModelMmproj; Start asks the rule again
        $mmproj = Get-ModelMmproj $f.FullName $recs
        $gb = ($parts | Measure-Object Length -Sum).Sum / 1GB
        $label = '{0}  ({1:N1} GB, {2} part{3}{4})' -f $name, $gb, $parts.Count, $(if ($parts.Count -ne 1) { 's' }), $(if ($mmproj) { ', vision' })
        [pscustomobject]@{ Label = $label; Path = $f.FullName; Mmproj = $mmproj; Name = $name }
    }
    # two publishers can have one file name (<models>\owner\name): such labels also show the folder
    $dups = @($list | Group-Object Name | Where-Object Count -gt 1 | ForEach-Object Name)
    foreach ($m in @($list)) { if ($m.Name -in $dups) { $m.Label += '  [' + (Split-Path $m.Path).Substring($dir.TrimEnd('\').Length).TrimStart('\') + ']' } }
    return @($list)
}

[xml]$xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Forge" Width="1360" Height="900" MinWidth="1000" MinHeight="640"
        Background="#14161A" Foreground="#F2F3F5" FontFamily="Inter, Segoe UI Variable Text, Segoe UI" FontSize="13.5" UseLayoutRounding="True">
  <Window.Resources>
    <SolidColorBrush x:Key="Bg" Color="#14161A"/>
    <SolidColorBrush x:Key="Panel" Color="#1C1F25"/>
    <SolidColorBrush x:Key="Raised" Color="#23272F"/>
    <SolidColorBrush x:Key="Line" Color="#2E333D"/>
    <SolidColorBrush x:Key="Line2" Color="#3A404C"/>
    <SolidColorBrush x:Key="Text" Color="#F2F3F5"/>
    <SolidColorBrush x:Key="Soft" Color="#C9CDD6"/>
    <SolidColorBrush x:Key="Muted" Color="#A3A9B5"/>
    <SolidColorBrush x:Key="Ember" Color="#FF8A3D"/>
    <SolidColorBrush x:Key="EmberText" Color="#1A1206"/>
    <FontFamily x:Key="Mono">JetBrains Mono, Cascadia Mono, Consolas</FontFamily>
    <FontFamily x:Key="Head">Space Grotesk, Segoe UI Variable Display, Segoe UI</FontFamily>

    <Style x:Key="Flag" TargetType="TextBlock">
      <Setter Property="FontFamily" Value="{StaticResource Mono}"/><Setter Property="FontSize" Value="11.5"/>
      <Setter Property="Foreground" Value="{StaticResource Muted}"/><Setter Property="VerticalAlignment" Value="Center"/><Setter Property="Margin" Value="8,0,0,0"/>
    </Style>
    <Style x:Key="Hint" TargetType="TextBlock">
      <Setter Property="Foreground" Value="{StaticResource Muted}"/><Setter Property="FontSize" Value="12.5"/><Setter Property="TextWrapping" Value="Wrap"/>
    </Style>
    <Style x:Key="Cap" TargetType="TextBlock">
      <Setter Property="Foreground" Value="{StaticResource Muted}"/><Setter Property="FontSize" Value="11.5"/>
    </Style>
    <Style x:Key="H1" TargetType="TextBlock">
      <Setter Property="FontFamily" Value="{StaticResource Head}"/><Setter Property="FontSize" Value="24"/><Setter Property="FontWeight" Value="SemiBold"/>
    </Style>
    <Style x:Key="H2" TargetType="TextBlock">
      <Setter Property="FontFamily" Value="{StaticResource Head}"/><Setter Property="FontSize" Value="15.5"/><Setter Property="FontWeight" Value="SemiBold"/><Setter Property="Margin" Value="0,0,0,12"/>
    </Style>
    <Style x:Key="Card" TargetType="Border">
      <Setter Property="Background" Value="{StaticResource Panel}"/><Setter Property="BorderBrush" Value="{StaticResource Line}"/>
      <Setter Property="BorderThickness" Value="1"/><Setter Property="CornerRadius" Value="12"/><Setter Property="Padding" Value="18,16"/>
    </Style>

    <Style TargetType="Button">
      <Setter Property="Background" Value="{StaticResource Raised}"/><Setter Property="Foreground" Value="{StaticResource Text}"/>
      <Setter Property="BorderBrush" Value="{StaticResource Line2}"/><Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Padding" Value="16,0"/><Setter Property="MinHeight" Value="36"/><Setter Property="Margin" Value="0,0,8,0"/><Setter Property="FontWeight" Value="Medium"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
        <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8" Padding="{TemplateBinding Padding}">
          <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
      </ControlTemplate></Setter.Value></Setter>
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter Property="Background" Value="#2D323C"/></Trigger>
        <Trigger Property="IsPressed" Value="True"><Setter Property="Background" Value="#1F2329"/></Trigger>
        <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.42"/></Trigger>
      </Style.Triggers>
    </Style>
    <Style x:Key="Pri" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
      <Setter Property="Background" Value="{StaticResource Ember}"/><Setter Property="Foreground" Value="{StaticResource EmberText}"/>
      <Setter Property="BorderBrush" Value="{StaticResource Ember}"/><Setter Property="FontWeight" Value="SemiBold"/>
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter Property="Background" Value="#FFA061"/></Trigger>
        <Trigger Property="IsPressed" Value="True"><Setter Property="Background" Value="#E87424"/></Trigger>
      </Style.Triggers>
    </Style>

    <Style TargetType="TextBox">
      <Setter Property="Background" Value="{StaticResource Bg}"/><Setter Property="Foreground" Value="{StaticResource Text}"/>
      <Setter Property="BorderBrush" Value="{StaticResource Line2}"/><Setter Property="CaretBrush" Value="{StaticResource Text}"/>
      <Setter Property="SelectionBrush" Value="{StaticResource Ember}"/><Setter Property="Padding" Value="8,7"/><Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox">
        <Border x:Name="b" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="8">
          <ScrollViewer x:Name="PART_ContentHost" Margin="0"/></Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="{StaticResource Ember}"/></Trigger>
          <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>

    <Style TargetType="CheckBox">
      <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="MinHeight" Value="24"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
        <StackPanel Orientation="Horizontal" Background="Transparent">
          <Border x:Name="box" Width="18" Height="18" CornerRadius="4" BorderThickness="1" BorderBrush="{StaticResource Line2}" Background="{StaticResource Bg}" VerticalAlignment="Center">
            <Path x:Name="tick" Data="M3.5 9.2 7.2 12.6 14 5.2" Stroke="#1A1206" StrokeThickness="2.2" Visibility="Collapsed"/></Border>
          <ContentPresenter Margin="10,0,0,0" VerticalAlignment="Center"/>
        </StackPanel>
        <ControlTemplate.Triggers>
          <Trigger Property="IsChecked" Value="True"><Setter TargetName="box" Property="Background" Value="{StaticResource Ember}"/><Setter TargetName="box" Property="BorderBrush" Value="{StaticResource Ember}"/><Setter TargetName="tick" Property="Visibility" Value="Visible"/></Trigger>
          <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="#FFC79A"/></Trigger>
          <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>

    <Style x:Key="Row" TargetType="Button">
      <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="Cursor" Value="Hand"/><Setter Property="Background" Value="Transparent"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
        <Border x:Name="bd" Background="{TemplateBinding Background}" BorderBrush="{StaticResource Line}" BorderThickness="0,0,0,1" Padding="14,8">
          <ContentPresenter HorizontalAlignment="Left"/></Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="bd" Property="Background" Value="#23272F"/></Trigger>
          <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="bd" Property="BorderBrush" Value="#FF8A3D"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key="NavGroup" TargetType="TextBlock">
      <Setter Property="Foreground" Value="{StaticResource Muted}"/><Setter Property="FontSize" Value="11.5"/>
      <Setter Property="FontWeight" Value="SemiBold"/><Setter Property="MinHeight" Value="16"/>
      <Setter Property="Margin" Value="12,12,0,4"/>
    </Style>
    <Style x:Key="Nav" TargetType="RadioButton">
      <Setter Property="Foreground" Value="{StaticResource Soft}"/><Setter Property="Margin" Value="0,0,0,4"/><Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RadioButton">
        <Border x:Name="b" CornerRadius="8" Padding="12,10" Background="Transparent">
          <StackPanel Orientation="Horizontal">
            <Path x:Name="ico" Data="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}" Stroke="{StaticResource Soft}" StrokeThickness="1.6" StrokeLineJoin="Round" StrokeStartLineCap="Round" StrokeEndLineCap="Round" Width="20" Height="20" Margin="0,0,12,0"/>
            <ContentPresenter VerticalAlignment="Center"/>
          </StackPanel></Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="#20242B"/></Trigger>
          <Trigger Property="IsChecked" Value="True"><Setter TargetName="b" Property="Background" Value="#2A2F38"/><Setter TargetName="ico" Property="Stroke" Value="{StaticResource Ember}"/><Setter Property="Foreground" Value="#FFFFFF"/><Setter Property="FontWeight" Value="SemiBold"/></Trigger>
          <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="b" Property="Background" Value="#262B33"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>

    <Style TargetType="ComboBoxItem">
      <Setter Property="Foreground" Value="{StaticResource Text}"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem">
        <Border x:Name="b" Padding="10,7" Background="Transparent" CornerRadius="6"><ContentPresenter/></Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="b" Property="Background" Value="#2D323C"/></Trigger>
          <Trigger Property="IsSelected" Value="True"><Setter Property="FontWeight" Value="SemiBold"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style TargetType="ComboBox">
      <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="MinHeight" Value="36"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
        <Grid>
          <ToggleButton x:Name="tb" Focusable="False" ClickMode="Press" IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
            <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
              <Border x:Name="b" Background="#14161A" BorderBrush="#3A404C" BorderThickness="1" CornerRadius="8">
                <Path HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,12,0" Data="M0 0 5 5 10 0" Stroke="#A3A9B5" StrokeThickness="1.6"/></Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#596170"/></Trigger>
                <Trigger Property="IsChecked" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="#FF8A3D"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></ToggleButton.Template>
          </ToggleButton>
          <ContentPresenter IsHitTestVisible="False" Margin="12,0,32,0" VerticalAlignment="Center" Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}" ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}" ContentStringFormat="{TemplateBinding SelectionBoxItemStringFormat}"/>
          <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False" IsOpen="{TemplateBinding IsDropDownOpen}" PopupAnimation="None">
            <Border Background="#23272F" BorderBrush="#3A404C" BorderThickness="1" CornerRadius="8" Padding="4" Margin="0,4,0,0" MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}" MaxHeight="320">
              <ScrollViewer VerticalScrollBarVisibility="Auto"><ItemsPresenter/></ScrollViewer></Border>
          </Popup>
        </Grid>
        <ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger></ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>

    <Style x:Key="SliderThumb" TargetType="Thumb">
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Thumb"><Ellipse Width="16" Height="16" Fill="#FF8A3D"/></ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key="SliderPage" TargetType="RepeatButton">
      <Setter Property="Focusable" Value="False"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style TargetType="Slider">
      <Setter Property="MinHeight" Value="24"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Slider">
        <Grid VerticalAlignment="Center">
          <Border Height="4" CornerRadius="2" Background="#3A404C"/>
          <Track x:Name="PART_Track">
            <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource SliderPage}" Command="Slider.DecreaseLarge"/></Track.DecreaseRepeatButton>
            <Track.Thumb><Thumb Style="{StaticResource SliderThumb}"/></Track.Thumb>
            <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource SliderPage}" Command="Slider.IncreaseLarge"/></Track.IncreaseRepeatButton>
          </Track>
        </Grid>
      </ControlTemplate></Setter.Value></Setter>
    </Style>

    <Style x:Key="BarThumb" TargetType="Thumb">
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Thumb"><Border CornerRadius="4" Background="#4A5160" Margin="2"/></ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style TargetType="ScrollBar">
      <Setter Property="Width" Value="12"/><Setter Property="Background" Value="Transparent"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
        <Track x:Name="PART_Track" IsDirectionReversed="True">
          <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource SliderPage}" Command="ScrollBar.PageUpCommand"/></Track.DecreaseRepeatButton>
          <Track.Thumb><Thumb Style="{StaticResource BarThumb}"/></Track.Thumb>
          <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource SliderPage}" Command="ScrollBar.PageDownCommand"/></Track.IncreaseRepeatButton>
        </Track>
      </ControlTemplate></Setter.Value></Setter>
      <Style.Triggers>
        <Trigger Property="Orientation" Value="Horizontal">
          <Setter Property="Width" Value="Auto"/><Setter Property="Height" Value="12"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
            <Track x:Name="PART_Track">
              <Track.DecreaseRepeatButton><RepeatButton Style="{StaticResource SliderPage}" Command="ScrollBar.PageLeftCommand"/></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Style="{StaticResource BarThumb}"/></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Style="{StaticResource SliderPage}" Command="ScrollBar.PageRightCommand"/></Track.IncreaseRepeatButton>
            </Track>
          </ControlTemplate></Setter.Value></Setter>
        </Trigger>
      </Style.Triggers>
    </Style>
  </Window.Resources>

  <DockPanel Background="{StaticResource Bg}">
    <Border DockPanel.Dock="Top" Background="{StaticResource Panel}" BorderBrush="{StaticResource Line}" BorderThickness="0" Padding="18,11">
      <DockPanel>
        <StackPanel DockPanel.Dock="Left" Orientation="Horizontal" Margin="0,0,24,0" VerticalAlignment="Center">
          <Border Width="28" Height="28" CornerRadius="7" Background="{StaticResource Ember}"><Path Fill="#1A1206" Data="M7 10h14v3h-4v2.5c0 1.4 1.1 2.5 2.5 2.5H21v2H9v-2h1.5c1.4 0 2.5-1.1 2.5-2.5V13H7z"/></Border>
          <TextBlock Text="Forge" FontFamily="{StaticResource Head}" FontSize="20" FontWeight="Bold" Margin="10,0,0,0" VerticalAlignment="Center"/>
        </StackPanel>
        <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Center">
          <Border x:Name="StatePill" Background="#2A2F38" CornerRadius="14" Padding="12,5" Margin="0,0,12,0" VerticalAlignment="Center"><TextBlock x:Name="StateText" Text="Stopped" FontWeight="Medium"/></Border>
          <Button x:Name="StartBtn" Content="Start" Style="{StaticResource Pri}"/>
          <Button x:Name="StopBtn" Content="Stop" IsEnabled="False" Margin="0"/>
        </StackPanel>
        <Button x:Name="RescanBtn" DockPanel.Dock="Right" Content="Rescan" Margin="8,0,20,0"/>
        <ComboBox x:Name="ModelBox" DisplayMemberPath="Label" VerticalAlignment="Center" MaxWidth="560" HorizontalAlignment="Stretch"/>
      </DockPanel>
    </Border>
    <ProgressBar x:Name="TopLoadBar" DockPanel.Dock="Top" Height="3" Minimum="0" Maximum="100" Value="0" Background="{StaticResource Line}" Foreground="{StaticResource Ember}" BorderThickness="0"/>
    <Border DockPanel.Dock="Bottom" Background="{StaticResource Panel}" BorderBrush="{StaticResource Line}" BorderThickness="0,1,0,0" Padding="18,7">
      <DockPanel TextElement.FontFamily="{StaticResource Mono}" TextElement.FontSize="12" TextElement.Foreground="{StaticResource Soft}">
        <TextBlock x:Name="VramText" DockPanel.Dock="Right" Text="GPU memory: -"/>
        <TextBlock x:Name="VerText" DockPanel.Dock="Right" Text="llama.cpp: -" Margin="0,0,28,0"/>
        <TextBlock x:Name="SpeedText" Text="Speed: -"/>
      </DockPanel>
    </Border>
    <Border DockPanel.Dock="Left" Width="212" BorderBrush="{StaticResource Line}" BorderThickness="0,0,1,0" Padding="12,16">
      <StackPanel x:Name="NavList">
        <TextBlock Text="RUN" Style="{StaticResource NavGroup}" Margin="12,2,0,4"/>
        <RadioButton x:Name="NavServer" GroupName="nav" Style="{StaticResource Nav}" Tag="M3 4h14v5H3zM3 11h14v5H3zM6 6.5h.1M6 13.5h.1" Content="Server" IsChecked="True"/>
        <RadioButton x:Name="NavPerf" GroupName="nav" Style="{StaticResource Nav}" Tag="M4 14a6 6 0 1 1 12 0M10 14l3-4" Content="Performance"/>
        <RadioButton x:Name="NavChat" GroupName="nav" Style="{StaticResource Nav}" Tag="M3.5 4.5h13v9h-7l-3.5 3v-3h-2.5z" Content="Chat and Code"/>
        <TextBlock Text="MODELS AND DATA" Style="{StaticResource NavGroup}"/>
        <RadioButton x:Name="NavModels" GroupName="nav" Style="{StaticResource Nav}" Tag="M4 6l6-3 6 3-6 3zM4 10l6 3 6-3M4 14l6 3 6-3" Content="Models"/>
        <RadioButton x:Name="NavDatasets" GroupName="nav" Style="{StaticResource Nav}" Tag="M4 5.5C4 4.1 6.7 3 10 3s6 1.1 6 2.5S13.3 8 10 8 4 6.9 4 5.5zM4 5.5v9C4 15.9 6.7 17 10 17s6-1.1 6-2.5v-9M4 10c0 1.4 2.7 2.5 6 2.5s6-1.1 6-2.5" Content="Datasets"/>
        <RadioButton x:Name="NavTrain" GroupName="nav" Style="{StaticResource Nav}" Tag="M2.5 8 10 4.5 17.5 8 10 11.5zM6 9.8v3.4c0 1 1.8 1.8 4 1.8s4-.8 4-1.8V9.8" Content="Train"/>
        <TextBlock Text="THIS COMPUTER" Style="{StaticResource NavGroup}"/>
        <RadioButton x:Name="NavUpdate" GroupName="nav" Style="{StaticResource Nav}" Tag="M10 3v9M6.5 8.5 10 12l3.5-3.5M4 16h12" Content="Update"/>
        <RadioButton x:Name="NavSetup" GroupName="nav" Style="{StaticResource Nav}" Tag="M4 10.5l4 4 8-9" Content="Setup"/>
      </StackPanel>
    </Border>
    <Grid>
      <!-- Server -->
      <Grid x:Name="PageServer" Margin="26,22">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <StackPanel Grid.Row="0" Margin="0,0,0,16"><TextBlock Text="Server" Style="{StaticResource H1}"/><TextBlock Text="Start the model, watch it load, and read what the server says." Foreground="{StaticResource Muted}" Margin="0,3,0,0"/></StackPanel>
        <Border Grid.Row="1" Style="{StaticResource Card}" Margin="0,0,0,14">
          <DockPanel>
            <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Center"><Button x:Name="OpenBrowserBtn" Content="Open in browser"/><Button x:Name="OpenChatBtn" Content="Open chat" Margin="0"/></StackPanel>
            <StackPanel DockPanel.Dock="Right" Margin="0,0,36,0" VerticalAlignment="Center"><TextBlock Text="ADDRESS" Style="{StaticResource Cap}"/><TextBlock x:Name="AddrText" Text="http://127.0.0.1:8080" FontFamily="{StaticResource Mono}" FontSize="14" Margin="0,4,0,0"/></StackPanel>
            <StackPanel><TextBlock Text="STATE" Style="{StaticResource Cap}"/>
              <StackPanel Orientation="Horizontal" Margin="0,7,0,0"><Border x:Name="ChipStopped" CornerRadius="13" Padding="12,4" Margin="0,0,8,0" BorderThickness="1" BorderBrush="{StaticResource Line}"><TextBlock x:Name="ChipTextStopped" Text="Stopped" Foreground="{StaticResource Muted}"/></Border><Border x:Name="ChipLoading" CornerRadius="13" Padding="12,4" Margin="0,0,8,0" BorderThickness="1" BorderBrush="{StaticResource Line}"><TextBlock x:Name="ChipTextLoading" Text="Loading" Foreground="{StaticResource Muted}"/></Border><Border x:Name="ChipReady" CornerRadius="13" Padding="12,4" Margin="0,0,8,0" BorderThickness="1" BorderBrush="{StaticResource Line}"><TextBlock x:Name="ChipTextReady" Text="Ready" Foreground="{StaticResource Muted}"/></Border><Border x:Name="ChipFailed" CornerRadius="13" Padding="12,4" Margin="0,0,8,0" BorderThickness="1" BorderBrush="{StaticResource Line}"><TextBlock x:Name="ChipTextFailed" Text="Failed" Foreground="{StaticResource Muted}"/></Border></StackPanel>
              <Grid Margin="0,12,28,0">
              <StackPanel x:Name="LoadPanel" Visibility="Hidden">
                <ProgressBar x:Name="LoadBar" Height="8" Minimum="0" Maximum="100" Value="0" Background="#2E333D" Foreground="#FF8A3D" BorderThickness="0"/>
                <TextBlock x:Name="LoadText" Text=" " Style="{StaticResource Hint}" Margin="0,6,0,0"/>
              </StackPanel>
              <StackPanel x:Name="LivePanel" Visibility="Hidden">
                <TextBlock x:Name="LiveText" Text=" " FontFamily="{StaticResource Mono}" FontSize="12.5" TextWrapping="Wrap"/>
                <TextBlock x:Name="SlotsText" Text=" " Style="{StaticResource Hint}" TextWrapping="Wrap" Margin="0,5,0,0"/>
                <TextBlock x:Name="GpuTookText" Text="" Style="{StaticResource Hint}" TextWrapping="Wrap" Margin="0,5,0,0" Visibility="Collapsed"/>
              </StackPanel>
              <StackPanel x:Name="FailPanel" Visibility="Collapsed">
                <TextBlock x:Name="FailText" Text=" " Foreground="#FF8A7A" TextWrapping="Wrap"/>
                <TextBlock x:Name="FailRemedy" Text=" " Style="{StaticResource Hint}" TextWrapping="Wrap" Margin="0,5,0,0"/>
              </StackPanel></Grid></StackPanel>
          </DockPanel>
        </Border>
        <Border Grid.Row="2" Style="{StaticResource Card}" Margin="0,0,0,14">
          <DockPanel>
            <Button x:Name="GoPerfBtn" DockPanel.Dock="Right" Content="Change settings" Margin="0" VerticalAlignment="Bottom"/>
            <Button x:Name="CopyBtn" DockPanel.Dock="Right" Content="Copy" Margin="12,0,8,0" VerticalAlignment="Bottom"/>
            <StackPanel><TextBlock Text="COMMAND LINE" Style="{StaticResource Cap}"/>
              <TextBox x:Name="CmdBox" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" TextWrapping="Wrap" MaxHeight="74" VerticalScrollBarVisibility="Auto" Margin="0,6,0,0"/>
              <DockPanel x:Name="ModelSetPanel" Visibility="Collapsed" Margin="0,8,0,0"><Button x:Name="ModelSetBtn" DockPanel.Dock="Right" Content="Use them" Margin="8,0,0,0"/><TextBlock x:Name="ModelSetText" Text=" " Style="{StaticResource Hint}" TextWrapping="Wrap" VerticalAlignment="Center"/></DockPanel></StackPanel>
          </DockPanel>
        </Border>
        <Border Grid.Row="3" Style="{StaticResource Card}" Margin="0,0,0,14">
          <DockPanel>
            <StackPanel DockPanel.Dock="Right" Margin="12,0,0,0" VerticalAlignment="Top">
              <ComboBox x:Name="ConnectToolBox" Width="160" SelectedIndex="0"><ComboBoxItem Content="Claude Code"/><ComboBoxItem Content="opencode"/><ComboBoxItem Content="Continue"/><ComboBoxItem Content="Other (OpenAI API)"/></ComboBox>
              <Button x:Name="ConnectCopyBtn" Content="Copy" Margin="0,8,0,0"/>
            </StackPanel>
            <StackPanel><TextBlock Text="CONNECT A CODING TOOL" Style="{StaticResource Cap}"/>
              <TextBlock x:Name="ConnectInfoText" Text=" " Style="{StaticResource Hint}" TextWrapping="Wrap" Margin="0,6,0,0"/>
              <TextBox x:Name="ConnectBox" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" TextWrapping="NoWrap" MaxHeight="130" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto" Margin="0,6,0,0"/></StackPanel>
          </DockPanel>
        </Border>
        <Border Grid.Row="4" Style="{StaticResource Card}" Padding="0">
          <DockPanel>
            <Border DockPanel.Dock="Top" BorderBrush="{StaticResource Line}" BorderThickness="0,0,0,1" Padding="18,10">
              <DockPanel><Button x:Name="ClearBtn" DockPanel.Dock="Right" Content="Clear" Margin="14,0,0,0"/>
                <Button x:Name="CopyStartBtn" DockPanel.Dock="Right" Content="Copy the last start" Margin="14,0,0,0" ToolTip="Copies what happened at the last start (Server, Setup test or speed test), with no key."/>
                <CheckBox x:Name="HideChk" DockPanel.Dock="Right" Content="Hide 'unused tensor' lines" IsChecked="True" VerticalAlignment="Center"/>
                <TextBox x:Name="LogFilterBox" DockPanel.Dock="Right" Width="210" Padding="8,4" Margin="0,0,20,0" VerticalAlignment="Center" ToolTip="Show only the lines that hold each of these words. Empty: all lines."/>
                <TextBlock DockPanel.Dock="Right" Text="Show lines with" Foreground="{StaticResource Muted}" VerticalAlignment="Center" Margin="0,0,8,0"/>
                <TextBlock Text="Log" Style="{StaticResource H2}" Margin="0" VerticalAlignment="Center"/></DockPanel></Border>
            <TextBox x:Name="LogBox" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" Background="Transparent" BorderThickness="0" Padding="14,10" TextWrapping="NoWrap" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto"/>
          </DockPanel>
        </Border>
      </Grid>

      <!-- Performance -->
      <ScrollViewer x:Name="PagePerf" Visibility="Collapsed" VerticalScrollBarVisibility="Auto">
        <StackPanel Margin="26,22">
          <DockPanel Margin="0,0,0,16">
            <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Bottom">
              <TextBlock Text="Profile" Foreground="{StaticResource Muted}" VerticalAlignment="Center" Margin="0,0,8,0"/>
              <ComboBox x:Name="ProfileBox" Width="190" Margin="0,0,8,0"/>
              <TextBox x:Name="ProfileName" Width="150" Margin="0,0,8,0" VerticalContentAlignment="Center"/>
              <Button x:Name="SaveProfileBtn" Content="Save profile"/>
              <Button x:Name="DeleteProfileBtn" Content="Delete" Margin="0"/>
            </StackPanel>
            <StackPanel><TextBlock Text="Performance settings" Style="{StaticResource H1}"/><TextBlock Text="Changes take effect at the next start of the server." Foreground="{StaticResource Muted}" Margin="0,3,0,0"/></StackPanel>
          </DockPanel>
          <Border Style="{StaticResource Card}" Margin="0,0,0,16">
            <DockPanel>
              <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Top">
                <Button x:Name="SpeedTestBtn" Content="Find the fastest settings" Style="{StaticResource Pri}"/>
                <Button x:Name="SpeedTestCancelBtn" Content="Cancel" Visibility="Collapsed"/>
                <Button x:Name="SpeedTestUseBtn" Content="Use these settings" Visibility="Collapsed" Margin="0"/>
              </StackPanel>
              <StackPanel><TextBlock Text="FIND THE FASTEST SETTINGS" Style="{StaticResource Cap}"/>
                <TextBlock x:Name="SpeedTestText" Text="Loads the model one time for each set of values, at the context size of this page, and measures the speed. The context size does not change." Style="{StaticResource Hint}" TextWrapping="Wrap" Margin="0,6,0,0"/>
                <TextBox x:Name="SpeedTestBox" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" TextWrapping="NoWrap" Visibility="Collapsed" MaxHeight="190" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto" Margin="0,8,0,0"/></StackPanel>
            </DockPanel>
          </Border>
          <Grid>
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <StackPanel Grid.Column="0">
              <Border Style="{StaticResource Card}" Margin="0,0,0,16"><StackPanel>
                <TextBlock Text="GPU and memory" Style="{StaticResource H2}"/>
                <StackPanel Margin="0,0,0,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--n-cpu-moe" Style="{StaticResource Flag}"/><TextBlock Text="Expert layers kept on the CPU" FontWeight="Medium"/></DockPanel>
  <DockPanel Margin="0,5,0,3"><TextBox x:Name="MoeBox" DockPanel.Dock="Right" Width="90" Margin="12,0,0,0" Text="32" FontFamily="{StaticResource Mono}" TextAlignment="Right"/>
    <Slider x:Name="MoeSlider" Minimum="0" Maximum="99" TickFrequency="1" IsSnapToTickEnabled="True" VerticalAlignment="Center"/></DockPanel>
  <TextBlock Text="Lower is faster and uses more GPU memory." Style="{StaticResource Hint}"/>
</StackPanel>
                <StackPanel Margin="0,0,0,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-ngl" Style="{StaticResource Flag}"/><TextBlock Text="Layers on the GPU" FontWeight="Medium"/></DockPanel>
  <DockPanel Margin="0,5,0,3"><TextBox x:Name="NglBox" DockPanel.Dock="Right" Width="90" Margin="12,0,0,0" Text="99" FontFamily="{StaticResource Mono}" TextAlignment="Right"/>
    <Slider x:Name="NglSlider" Minimum="0" Maximum="99" TickFrequency="1" IsSnapToTickEnabled="True" VerticalAlignment="Center"/></DockPanel>
  <TextBlock Text="99 puts all layers on the GPU. auto lets llama.cpp fit the model to the memory; set Expert layers on the CPU to 0 with it." Style="{StaticResource Hint}"/>
</StackPanel>
                <StackPanel Margin="0,0,0,12">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-fa on" Style="{StaticResource Flag}"/><CheckBox x:Name="FaChk" Content="Flash attention" IsChecked="True" FontWeight="Medium"/></DockPanel>
  <TextBlock Text="Less memory and more speed on CUDA." Style="{StaticResource Hint}" Margin="28,2,0,0"/>
</StackPanel>
                <StackPanel Margin="0,0,0,12">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--mmproj" Style="{StaticResource Flag}"/><CheckBox x:Name="VisionChk" Content="Images" IsChecked="True" FontWeight="Medium"/></DockPanel>
  <TextBlock Text="Uses the mmproj file beside the model. Off frees GPU memory." Style="{StaticResource Hint}" Margin="28,2,0,0"/>
</StackPanel>
              </StackPanel></Border>
              <Border Style="{StaticResource Card}" Margin="0,0,0,16"><StackPanel>
                <TextBlock Text="Coding tools" Style="{StaticResource H2}"/>
                <StackPanel Margin="0,0,0,12">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--tools all" Style="{StaticResource Flag}"/><CheckBox x:Name="ToolsChk" Content="Let the model use files and commands" FontWeight="Medium"/></DockPanel>
  <TextBlock Text="The model can read and write files and run commands as your Windows user." Style="{StaticResource Hint}" Margin="28,2,0,0"/>
</StackPanel>
                <Border Background="#2B2211" BorderBrush="#6B4A16" BorderThickness="1" CornerRadius="10" Padding="12,10"><StackPanel>
                  <TextBlock Text="Risk" Foreground="#F5CD6B" FontWeight="SemiBold"/>
                  <TextBlock Text="Do not give the server a public address (a tunnel) while the tools are on. Each request can then change this computer." Foreground="#E6D9B8" TextWrapping="Wrap"/></StackPanel></Border>
              </StackPanel></Border>
              <Border Style="{StaticResource Card}" Margin="0,0,0,16"><StackPanel>
                <TextBlock Text="API key" Style="{StaticResource H2}"/>
                <StackPanel Margin="0,0,0,12">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--api-key-file" Style="{StaticResource Flag}"/><CheckBox x:Name="KeyChk" Content="Require an API key" FontWeight="Medium"/></DockPanel>
  <TextBlock Text="Apps must send the key. The chat page asks for it one time." Style="{StaticResource Hint}" Margin="28,2,0,0"/>
</StackPanel>
                <DockPanel Margin="0,0,0,8"><Button x:Name="CopyKeyBtn" DockPanel.Dock="Right" Content="Copy key" Margin="0"/><Button x:Name="NewKeyBtn" DockPanel.Dock="Right" Content="New key"/>
                  <TextBlock x:Name="KeyPathText" Text="-" FontFamily="{StaticResource Mono}" FontSize="12" Foreground="{StaticResource Soft}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/></DockPanel>
                <TextBlock Text="Forge sends the key only to the server that it started: for the loading progress, and for the speed and the slots while it runs." Style="{StaticResource Hint}"/>
              </StackPanel></Border>
            </StackPanel>
            <StackPanel Grid.Column="2">
              <Border Style="{StaticResource Card}" Margin="0,0,0,16"><StackPanel>
                <TextBlock Text="CPU and context" Style="{StaticResource H2}"/>
                <StackPanel Margin="0,0,0,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-t" Style="{StaticResource Flag}"/><TextBlock Text="Threads" FontWeight="Medium"/></DockPanel>
  <DockPanel Margin="0,5,0,3"><TextBox x:Name="ThreadsBox" DockPanel.Dock="Right" Width="90" Margin="12,0,0,0" Text="12" FontFamily="{StaticResource Mono}" TextAlignment="Right"/>
    <Slider x:Name="ThreadsSlider" Minimum="1" Maximum="64" TickFrequency="1" IsSnapToTickEnabled="True" VerticalAlignment="Center"/></DockPanel>
  <TextBlock Text="One for each physical core is a good start." Style="{StaticResource Hint}"/>
</StackPanel>
                <StackPanel Margin="0,0,0,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-c" Style="{StaticResource Flag}"/><TextBlock Text="Context size" FontWeight="Medium"/></DockPanel>
  <DockPanel Margin="0,5,0,3"><TextBox x:Name="CtxBox" DockPanel.Dock="Right" Width="90" Margin="12,0,0,0" Text="32768" FontFamily="{StaticResource Mono}" TextAlignment="Right"/>
    <Slider x:Name="CtxSlider" Minimum="4096" Maximum="262144" TickFrequency="4096" IsSnapToTickEnabled="True" VerticalAlignment="Center"/></DockPanel>
  <TextBlock Text="How much text the model holds at one time." Style="{StaticResource Hint}"/>
</StackPanel>
                <DockPanel Margin="0,0,0,6">
                  <StackPanel DockPanel.Dock="Left" Width="110" Margin="0,0,12,0"><TextBlock Text="Port" FontWeight="Medium"/><TextBox x:Name="PortBox" Text="8080" Margin="0,5,0,0" FontFamily="{StaticResource Mono}"/></StackPanel>
                  <StackPanel><DockPanel><TextBlock DockPanel.Dock="Right" Text="any other option" Style="{StaticResource Flag}"/><TextBlock Text="Extra options" FontWeight="Medium"/></DockPanel><TextBox x:Name="ExtraBox" Margin="0,5,0,0" FontFamily="{StaticResource Mono}"/></StackPanel>
                </DockPanel>
                <TextBlock Text="A key or token in the extra options stops the start. Use the API key card." Style="{StaticResource Hint}" Margin="0,0,0,12"/>
                <StackPanel Margin="0,0,0,12">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--spec-type draft-mtp" Style="{StaticResource Flag}"/><CheckBox x:Name="MtpChk" Content="Speculative decoding" FontWeight="Medium"/></DockPanel>
  <TextBlock Text="Experimental. Uses the prediction layer in the model." Style="{StaticResource Hint}" Margin="28,2,0,0"/>
</StackPanel>
              </StackPanel></Border>
              <Border Style="{StaticResource Card}" Margin="0,0,0,16"><StackPanel>
                <TextBlock Text="Generation defaults" Style="{StaticResource H2}" Margin="0,0,0,4"/>
                <TextBlock Text="Empty = the default of the server. The settings in the chat page, and an app that sends its own, come first." Style="{StaticResource Hint}" Margin="0,0,0,12"/>
                <WrapPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--temp" Style="{StaticResource Flag}"/><TextBlock Text="Temperature" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_Temp" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="default 0.80; lower = more exact" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--top-k" Style="{StaticResource Flag}"/><TextBlock Text="Top-k" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_TopK" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="default 40; 0 = off" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--top-p" Style="{StaticResource Flag}"/><TextBlock Text="Top-p" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_TopP" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="default 0.95; 1.0 = off" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--min-p" Style="{StaticResource Flag}"/><TextBlock Text="Min-p" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_MinP" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="default 0.05; 0.0 = off" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <TextBlock Text="Repeat penalty" FontWeight="Medium"/>
  <TextBox x:Name="T_RepeatPenalty" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--repeat-penalty" Style="{StaticResource Flag}" VerticalAlignment="Top"/><TextBlock Text="1.0 = off" Style="{StaticResource Hint}"/></DockPanel>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <TextBlock Text="Presence penalty" FontWeight="Medium"/>
  <TextBox x:Name="T_PresencePenalty" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--presence-penalty" Style="{StaticResource Flag}"/><TextBlock Text="0.0 = off" Style="{StaticResource Hint}"/></DockPanel>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-n" Style="{StaticResource Flag}"/><TextBlock Text="Maximum reply length" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_Predict" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="tokens; -1 = no limit" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--reasoning" Style="{StaticResource Flag}"/><TextBlock Text="Reasoning" FontWeight="Medium"/></DockPanel>
  <ComboBox x:Name="T_Reasoning" SelectedIndex="0" Margin="0,5,0,3"><ComboBoxItem Content="(default)"/><ComboBoxItem Content="auto"/><ComboBoxItem Content="on"/><ComboBoxItem Content="off"/></ComboBox>
  <TextBlock Text="how the model thinks before it answers" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <TextBlock Text="Reasoning budget" FontWeight="Medium"/>
  <TextBox x:Name="T_ReasoningBudget" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--reasoning-budget" Style="{StaticResource Flag}" VerticalAlignment="Top"/><TextBlock Text="tokens; -1 = no limit, 0 = none" Style="{StaticResource Hint}"/></DockPanel>
</StackPanel>
                </WrapPanel>
              </StackPanel></Border>
              <Border Style="{StaticResource Card}" Margin="0,0,0,16"><StackPanel>
                <DockPanel><CheckBox x:Name="AdvChk" DockPanel.Dock="Right" Content="Show"/><TextBlock Text="Advanced" Style="{StaticResource H2}" Margin="0"/></DockPanel>
                <TextBlock Text="Batch sizes, caches, parallel requests, priority and idle unload. Empty = the default of the server." Style="{StaticResource Hint}" Margin="0,4,0,0"/>
                <WrapPanel x:Name="AdvPanel" Visibility="Collapsed" Margin="0,12,0,0">
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-b" Style="{StaticResource Flag}"/><TextBlock Text="Batch size" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_Batch" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="tokens for each prompt batch" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-ub" Style="{StaticResource Flag}"/><TextBlock Text="Physical batch size" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_UBatch" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="larger uses more GPU memory" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--fit-target" Style="{StaticResource Flag}"/><TextBlock Text="GPU memory to keep free" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_FitTarget" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="MiB; counts only when Layers on the GPU is auto" Style="{StaticResource Hint}" TextWrapping="Wrap"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-tb" Style="{StaticResource Flag}"/><TextBlock Text="Batch threads" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_ThreadsBatch" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="empty = same as Threads" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <TextBlock Text="Prompt cache in RAM" FontWeight="Medium"/>
  <TextBox x:Name="T_CacheRam" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--cache-ram" Style="{StaticResource Flag}" VerticalAlignment="Top"/><TextBlock Text="MiB; -1 = no limit, 0 = off" Style="{StaticResource Hint}"/></DockPanel>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--cache-reuse" Style="{StaticResource Flag}"/><TextBlock Text="Cache reuse" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_CacheReuse" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="smallest chunk to use again" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-np" Style="{StaticResource Flag}"/><TextBlock Text="Parallel requests" FontWeight="Medium"/></DockPanel>
  <TextBox x:Name="T_Parallel" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <TextBlock Text="each one gets a share of the context" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <TextBlock Text="Unload when idle" FontWeight="Medium"/>
  <TextBox x:Name="T_SleepIdle" Margin="0,5,0,3" FontFamily="{StaticResource Mono}"/>
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--sleep-idle-seconds" Style="{StaticResource Flag}" VerticalAlignment="Top"/><TextBlock Text="seconds; -1 = never" Style="{StaticResource Hint}"/></DockPanel>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-ctk" Style="{StaticResource Flag}"/><TextBlock Text="Context cache type K" FontWeight="Medium"/></DockPanel>
  <ComboBox x:Name="T_CacheTypeK" SelectedIndex="0" Margin="0,5,0,3"><ComboBoxItem Content="(default)"/><ComboBoxItem Content="f16"/><ComboBoxItem Content="q8_0"/><ComboBoxItem Content="q4_0"/></ComboBox>
  <TextBlock Text="q8_0 uses half the memory of f16" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="-ctv" Style="{StaticResource Flag}"/><TextBlock Text="Context cache type V" FontWeight="Medium"/></DockPanel>
  <ComboBox x:Name="T_CacheTypeV" SelectedIndex="0" Margin="0,5,0,3"><ComboBoxItem Content="(default)"/><ComboBoxItem Content="f16"/><ComboBoxItem Content="q8_0"/><ComboBoxItem Content="q4_0"/></ComboBox>
  <TextBlock Text="keep it the same as K" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--prio" Style="{StaticResource Flag}"/><TextBlock Text="Process priority" FontWeight="Medium"/></DockPanel>
  <ComboBox x:Name="T_Prio" SelectedIndex="0" Margin="0,5,0,3"><ComboBoxItem Content="(default)"/><ComboBoxItem Content="low"/><ComboBoxItem Content="normal"/><ComboBoxItem Content="medium"/><ComboBoxItem Content="high"/></ComboBox>
  <TextBlock Text="high can slow other programs" Style="{StaticResource Hint}"/>
</StackPanel>
<StackPanel Width="218" Margin="0,0,16,14">
  <DockPanel><TextBlock DockPanel.Dock="Right" Text="--load-mode" Style="{StaticResource Flag}"/><TextBlock Text="Load mode" FontWeight="Medium"/></DockPanel>
  <ComboBox x:Name="T_LoadMode" SelectedIndex="0" Margin="0,5,0,3"><ComboBoxItem Content="(default)"/><ComboBoxItem Content="none"/><ComboBoxItem Content="mmap"/><ComboBoxItem Content="mlock"/><ComboBoxItem Content="mmap+mlock"/><ComboBoxItem Content="dio"/></ComboBox>
  <TextBlock Text="none gives exact loading progress; (default) is auto" Style="{StaticResource Hint}"/>
</StackPanel>
                </WrapPanel>
              </StackPanel></Border>
            </StackPanel>
          </Grid>
        </StackPanel>
      </ScrollViewer>

      <!-- Update -->
      <Grid x:Name="PageUpdate" Visibility="Collapsed" Margin="26,22">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <DockPanel Grid.Row="0" Margin="0,0,0,16">
          <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Bottom">
            <TextBlock Text="Follow" Foreground="{StaticResource Muted}" VerticalAlignment="Center" Margin="0,0,8,0"/>
            <ComboBox x:Name="ChannelBox" SelectedIndex="0" Width="290" Margin="0,0,18,0">
              <ComboBoxItem Content="Releases (stable, for example v1.1.1)"/>
              <ComboBoxItem Content="Development code (newest, not stable)"/>
            </ComboBox>
            <CheckBox x:Name="CheckStartChk" Content="Check at each start" IsChecked="True" VerticalAlignment="Center"/>
          </StackPanel>
          <StackPanel><TextBlock Text="Update" Style="{StaticResource H1}"/><TextBlock Text="Get a newer llama.cpp and build it for this computer." Foreground="{StaticResource Muted}" Margin="0,3,0,0"/></StackPanel>
        </DockPanel>
        <Border Grid.Row="1" x:Name="UpdPill" Background="#2A2F38" BorderBrush="{StaticResource Line}" BorderThickness="1" CornerRadius="12" Padding="18,14" Margin="0,0,0,14">
          <DockPanel>
            <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Center"><Button x:Name="CheckBtn" Content="Check now"/><Button x:Name="UpdBtn" Content="Update and build" Style="{StaticResource Pri}"/><Button x:Name="GoBackBtn" Content="Go back" IsEnabled="False" ToolTip="Put the programs of the previous build back"/><Button x:Name="GoForwardBtn" Content="Go forward" IsEnabled="False" Visibility="Collapsed" ToolTip="Put back the build that Go back replaced"/><Button x:Name="CancelBtn" Content="Cancel" IsEnabled="False" Margin="0"/></StackPanel>
            <TextBlock x:Name="UpdText" Text="-" FontFamily="{StaticResource Head}" FontSize="17" FontWeight="SemiBold" VerticalAlignment="Center" TextWrapping="Wrap" Margin="0,0,16,0"/>
          </DockPanel>
        </Border>
        <Grid Grid.Row="2" Margin="0,0,0,14">
          <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
          <Border Grid.Column="0" Style="{StaticResource Card}">
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width="78"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
              <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
              <TextBlock Grid.ColumnSpan="2" Text="Versions" Style="{StaticResource H2}"/>
              <TextBlock Grid.Row="1" Text="FOLDER" Style="{StaticResource Cap}" VerticalAlignment="Center"/>
              <DockPanel Grid.Row="1" Grid.Column="1" Margin="0,0,0,8"><Button x:Name="BrowseBtn" DockPanel.Dock="Right" Content="Browse" Margin="8,0,0,0"/><TextBox x:Name="RepoBox" FontFamily="{StaticResource Mono}" FontSize="12"/></DockPanel>
              <TextBlock Grid.Row="2" Text="FROM" Style="{StaticResource Cap}"/><TextBlock Grid.Row="2" Grid.Column="1" x:Name="OriginText" Text="-" FontFamily="{StaticResource Mono}" FontSize="12" Margin="0,0,0,7" TextWrapping="Wrap"/>
              <TextBlock Grid.Row="3" Text="BUILT" Style="{StaticResource Cap}"/><TextBlock Grid.Row="3" Grid.Column="1" x:Name="BuiltText" Text="-" FontFamily="{StaticResource Mono}" FontSize="12" Margin="0,0,0,7" TextWrapping="Wrap"/>
              <TextBlock Grid.Row="4" Text="SOURCE" Style="{StaticResource Cap}"/><TextBlock Grid.Row="4" Grid.Column="1" x:Name="SourceText" Text="-" FontFamily="{StaticResource Mono}" FontSize="12" Margin="0,0,0,7" TextWrapping="Wrap"/>
              <TextBlock Grid.Row="5" Text="REMOTE" Style="{StaticResource Cap}"/><TextBlock Grid.Row="5" Grid.Column="1" x:Name="RemoteText" Text="-" FontFamily="{StaticResource Mono}" FontSize="12" Margin="0,0,0,7" TextWrapping="Wrap"/>
              <TextBlock Grid.Row="6" Text="CHECKED" Style="{StaticResource Cap}"/><TextBlock Grid.Row="6" Grid.Column="1" x:Name="CheckedText" Text="not yet" FontSize="12.5" TextWrapping="Wrap"/>
            </Grid>
          </Border>
          <Border Grid.Column="2" Style="{StaticResource Card}">
            <DockPanel>
              <DockPanel DockPanel.Dock="Top" Margin="0,0,0,8"><Button x:Name="CopyFixBtn" DockPanel.Dock="Right" Content="Copy the fix commands" Margin="0"/><TextBlock Text="Tools for clone and build" Style="{StaticResource H2}" Margin="0" VerticalAlignment="Center"/></DockPanel>
              <TextBox x:Name="PreBox" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" Background="Transparent" BorderThickness="0" Padding="0" Height="150" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto"/>
            </DockPanel>
          </Border>
        </Grid>
        <Border Grid.Row="3" Style="{StaticResource Card}" Margin="0,0,0,14">
          <DockPanel><TextBlock DockPanel.Dock="Top" Text="New commits" Style="{StaticResource H2}" Margin="0,0,0,6"/>
            <TextBox x:Name="CommitsBox" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" Background="Transparent" BorderThickness="0" Padding="0" Height="74" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto"/></DockPanel>
        </Border>
        <Border Grid.Row="4" Style="{StaticResource Card}" Padding="0">
          <DockPanel>
            <Border DockPanel.Dock="Top" BorderBrush="{StaticResource Line}" BorderThickness="0,0,0,1" Padding="18,12">
              <DockPanel><TextBlock Text="Progress" Style="{StaticResource H2}" Margin="0,0,16,0" VerticalAlignment="Center"/>
                <ProgressBar x:Name="UpdProgress" Height="8" Minimum="0" Maximum="100" Value="0" Background="#2E333D" Foreground="#FF8A3D" BorderThickness="0" VerticalAlignment="Center"/></DockPanel></Border>
            <TextBox x:Name="UpdLog" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" Background="Transparent" BorderThickness="0" Padding="14,10" TextWrapping="NoWrap" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto"/>
          </DockPanel>
        </Border>
      </Grid>

      <!-- Models -->
      <Grid x:Name="PageModels" Visibility="Collapsed" Margin="26,22">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
        <DockPanel Grid.Row="0" Margin="0,0,0,14">
          <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Bottom">
            <TextBox x:Name="ModelsSearchBox" Width="280" FontSize="13" VerticalContentAlignment="Center"/>
            <Button x:Name="ModelsSearchBtn" Content="Search" Margin="8,0,0,0"/>
          </StackPanel>
          <StackPanel><TextBlock Text="Models" Style="{StaticResource H1}"/><TextBlock Text="Find a model on Hugging Face that fits this computer, and download it." Foreground="{StaticResource Muted}" Margin="0,3,0,0"/></StackPanel>
        </DockPanel>
        <DockPanel Grid.Row="1" Margin="0,0,0,12">
          <CheckBox x:Name="ModelsFitsChk" DockPanel.Dock="Right" Content="Fits only" VerticalAlignment="Center"/>
          <WrapPanel x:Name="ModelsTabs"/>
        </DockPanel>
        <Border Grid.Row="2" Background="#2A2F38" BorderBrush="{StaticResource Line}" BorderThickness="1" CornerRadius="12" Padding="18,11" Margin="0,0,0,12">
          <StackPanel>
            <DockPanel>
              <Button x:Name="ModelsCancelBtn" DockPanel.Dock="Right" Content="Stop the download" Visibility="Collapsed" Margin="12,0,0,0" VerticalAlignment="Center"/>
              <TextBlock x:Name="ModelsText" Text="-" FontWeight="SemiBold" FontSize="14.5" VerticalAlignment="Center" TextWrapping="Wrap"/>
            </DockPanel>
            <ProgressBar x:Name="ModelsProgress" Visibility="Collapsed" Height="6" Minimum="0" Maximum="100" Value="0" Background="#2E333D" Foreground="#FF8A3D" BorderThickness="0" Margin="0,9,0,0"/>
          </StackPanel>
        </Border>
        <Grid Grid.Row="3">
          <Grid.ColumnDefinitions><ColumnDefinition Width="5*"/><ColumnDefinition Width="14"/><ColumnDefinition Width="7*"/></Grid.ColumnDefinitions>
          <Border Grid.Column="0" Style="{StaticResource Card}" Padding="0"><ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel x:Name="ModelsList"/></ScrollViewer></Border>
          <Border Grid.Column="2" Style="{StaticResource Card}" Padding="0"><ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel x:Name="ModelsDetail"/></ScrollViewer></Border>
        </Grid>
        <DockPanel Grid.Row="4" Margin="2,10,0,0">
          <Button x:Name="ModelsOpenBtn" DockPanel.Dock="Right" Content="Open folder" Margin="8,0,0,0"/>
          <Button x:Name="ModelsDirBtn" DockPanel.Dock="Right" Content="Change folder" Margin="8,0,0,0"/>
          <TextBlock x:Name="ModelsDirText" Text="" FontFamily="{StaticResource Mono}" FontSize="12" Foreground="{StaticResource Soft}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
        </DockPanel>
      </Grid>

      <!-- Datasets -->
      <Grid x:Name="PageDatasets" Visibility="Collapsed" Margin="26,22">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <DockPanel Grid.Row="0" Margin="0,0,0,14">
          <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Bottom" Margin="12,0,0,0">
            <TextBox x:Name="DatasetsSearchBox" AutomationProperties.Name="Search for datasets" Width="280" FontSize="13" VerticalContentAlignment="Center"/>
            <Button x:Name="DatasetsSearchBtn" Content="Search" Margin="8,0,0,0"/>
          </StackPanel>
          <StackPanel>
            <TextBlock Text="Datasets" Style="{StaticResource H1}"/>
            <TextBlock Text="Find data on Hugging Face that a training run can use, and download it." Foreground="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,3,0,0"/>
          </StackPanel>
        </DockPanel>
        <DockPanel Grid.Row="1" Margin="0,0,0,12">
          <CheckBox x:Name="DatasetsReadyChk" DockPanel.Dock="Right" Content="Ready only" VerticalAlignment="Center"/>
          <WrapPanel x:Name="DatasetsTabs"/>
        </DockPanel>
        <Border Grid.Row="2" Background="#2A2F38" BorderBrush="{StaticResource Line}" BorderThickness="1" CornerRadius="12" Padding="18,11" Margin="0,0,0,12">
          <TextBlock x:Name="DatasetsText" FontWeight="SemiBold" FontSize="14.5" TextWrapping="Wrap"/>
        </Border>
        <Grid Grid.Row="3">
          <Grid.ColumnDefinitions><ColumnDefinition Width="5*"/><ColumnDefinition Width="14"/><ColumnDefinition Width="7*"/></Grid.ColumnDefinitions>
          <Border Grid.Column="0" Style="{StaticResource Card}" Padding="0">
            <DockPanel>
              <TextBlock x:Name="DatasetsTitle" DockPanel.Dock="Top" FontWeight="SemiBold" FontSize="16.5" Margin="16,12"/>
              <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel x:Name="DatasetsList"/></ScrollViewer>
            </DockPanel>
          </Border>
        </Grid>
      </Grid>

      <!-- Train -->
      <Grid x:Name="PageTrain" Visibility="Collapsed" Margin="26,22">
        <StackPanel VerticalAlignment="Top">
          <TextBlock Text="Train" Style="{StaticResource H1}"/>
          <TextBlock x:Name="TrainText" Text="Teach a model with your own examples. The result runs in Forge." Foreground="{StaticResource Muted}" Margin="0,3,0,0"/>
        </StackPanel>
      </Grid>

      <!-- Setup -->
      <Grid x:Name="PageSetup" Visibility="Collapsed" Margin="26,22">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
        <DockPanel Grid.Row="0" Margin="0,0,0,14">
          <Button x:Name="SetupCheckBtn" DockPanel.Dock="Right" Content="Check again" VerticalAlignment="Bottom" Margin="0"/>
          <StackPanel><TextBlock Text="Setup" Style="{StaticResource H1}"/><TextBlock Text="What this computer has, and what it needs to run a model." Foreground="{StaticResource Muted}" Margin="0,3,0,0"/></StackPanel>
        </DockPanel>
        <StackPanel Grid.Row="1" Orientation="Horizontal" Margin="0,0,0,14">
          <Border x:Name="SetupStep1" CornerRadius="12" Padding="12,4" Margin="0,0,8,0" BorderBrush="{StaticResource Line2}" BorderThickness="1"><TextBlock x:Name="SetupStepText1" Text="1  Tools"/></Border>
          <Border x:Name="SetupStep2" CornerRadius="12" Padding="12,4" Margin="0,0,8,0" BorderBrush="{StaticResource Line2}" BorderThickness="1"><TextBlock x:Name="SetupStepText2" Text="2  llama.cpp"/></Border>
          <Border x:Name="SetupStep3" CornerRadius="12" Padding="12,4" Margin="0,0,8,0" BorderBrush="{StaticResource Line2}" BorderThickness="1"><TextBlock x:Name="SetupStepText3" Text="3  Model"/></Border>
          <Border x:Name="SetupStep4" CornerRadius="12" Padding="12,4" Margin="0,0,8,0" BorderBrush="{StaticResource Line2}" BorderThickness="1"><TextBlock x:Name="SetupStepText4" Text="4  Test"/></Border>
        </StackPanel>
        <Border Grid.Row="2" x:Name="SetupPill" Background="#2A2F38" BorderBrush="{StaticResource Line}" BorderThickness="1" CornerRadius="12" Padding="18,14" Margin="0,0,0,14">
          <DockPanel>
            <Button x:Name="SetupNextBtn" DockPanel.Dock="Right" Content="Open the Update page" Style="{StaticResource Pri}" Margin="0" VerticalAlignment="Center"/>
            <Button x:Name="SetupAllBtn" DockPanel.Dock="Right" Content="Install all" Visibility="Collapsed" VerticalAlignment="Center"/>
            <Button x:Name="SetupTestBtn" DockPanel.Dock="Right" Content="Run the test" Visibility="Collapsed" VerticalAlignment="Center"/>
            <Button x:Name="SetupReportBtn" DockPanel.Dock="Right" Content="Save the report" VerticalAlignment="Center"/>
            <TextBlock x:Name="SetupText" Text="-" FontFamily="{StaticResource Head}" FontSize="17" FontWeight="SemiBold" VerticalAlignment="Center" TextWrapping="Wrap" Margin="0,0,16,0"/>
          </DockPanel>
        </Border>
        <Border Grid.Row="3" Style="{StaticResource Card}" Padding="0">
          <DockPanel>
            <StackPanel x:Name="SetupSourcePanel" DockPanel.Dock="Top" Visibility="Collapsed">
              <Grid Margin="18,14,18,6">
                <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="14"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <Border Grid.Column="0" BorderBrush="{StaticResource Line2}" BorderThickness="1" CornerRadius="10" Padding="14,12">
                  <StackPanel><RadioButton x:Name="SetupSrcBuild" GroupName="setupsrc" Foreground="{StaticResource Text}" VerticalContentAlignment="Center" Content="Build for this computer" FontWeight="SemiBold" FontSize="15"/>
                    <TextBlock x:Name="SetupSrcBuildText" Text="-" Style="{StaticResource Hint}" Margin="0,6,0,0"/></StackPanel></Border>
                <Border Grid.Column="2" BorderBrush="{StaticResource Line2}" BorderThickness="1" CornerRadius="10" Padding="14,12">
                  <StackPanel><RadioButton x:Name="SetupSrcDownload" GroupName="setupsrc" Foreground="{StaticResource Text}" VerticalContentAlignment="Center" Content="Download ready programs" FontWeight="SemiBold" FontSize="15"/>
                    <TextBlock x:Name="SetupSrcDownloadText" Text="-" Style="{StaticResource Hint}" Margin="0,6,0,0"/></StackPanel></Border>
              </Grid>
              <DockPanel Margin="18,6,18,14">
                <TextBlock DockPanel.Dock="Left" Text="Folder for a build" Foreground="{StaticResource Muted}" VerticalAlignment="Center" Margin="0,0,10,0"/>
                <TextBox x:Name="SetupFolderBox" Text="C:\llama.cpp" FontFamily="{StaticResource Mono}" FontSize="12"/>
              </DockPanel>
              <Border BorderBrush="{StaticResource Line}" BorderThickness="0,1,0,0"/>
            </StackPanel>
            <StackPanel x:Name="SetupTestPanel" DockPanel.Dock="Top" Visibility="Collapsed">
              <DockPanel Margin="18,12,18,10">
                <Button x:Name="SetupUseBtn" DockPanel.Dock="Right" Content="Use these settings" Visibility="Collapsed" Margin="0"/>
                <TextBlock Text="Test" Style="{StaticResource H2}" Margin="0" VerticalAlignment="Center"/>
              </DockPanel>
              <StackPanel x:Name="SetupTestRows"/>
              <Border BorderBrush="{StaticResource Line}" BorderThickness="0,1,0,0"/>
            </StackPanel>
            <StackPanel x:Name="SetupModelPanel" DockPanel.Dock="Top" Visibility="Collapsed">
              <DockPanel Margin="18,12,18,12">
                <Button x:Name="SetupModelsBtn" DockPanel.Dock="Right" Content="Open the Models page" Style="{StaticResource Pri}" Margin="12,0,0,0"/>
                <TextBlock x:Name="SetupModelHint" Text="" Style="{StaticResource Hint}" VerticalAlignment="Center"/>
              </DockPanel>
              <Border BorderBrush="{StaticResource Line}" BorderThickness="0,1,0,0"/>
            </StackPanel>
            <Border DockPanel.Dock="Top" BorderBrush="{StaticResource Line}" BorderThickness="0,0,0,1" Padding="18,12">
              <DockPanel><TextBlock DockPanel.Dock="Right" x:Name="SetupHwText" Text="-" FontFamily="{StaticResource Mono}" FontSize="12" Foreground="{StaticResource Soft}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                <TextBlock Text="This computer" Style="{StaticResource H2}" Margin="0,0,16,0" VerticalAlignment="Center"/></DockPanel></Border>
            <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel x:Name="SetupRows"/></ScrollViewer>
          </DockPanel>
        </Border>
        <StackPanel Grid.Row="4">
          <TextBox x:Name="SetupLog" Visibility="Collapsed" IsReadOnly="True" FontFamily="{StaticResource Mono}" FontSize="12" Height="96" Margin="0,12,0,0" Padding="12,8" TextWrapping="NoWrap" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto"/>
          <TextBlock x:Name="SetupDiskText" Text="" Style="{StaticResource Hint}" Margin="2,10,0,0"/>
        </StackPanel>
      </Grid>

      <!-- Chat and Code -->
      <Grid x:Name="PageChat" Visibility="Collapsed" Margin="26,22">
        <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <DockPanel Grid.Row="0" Margin="0,0,0,8">
          <StackPanel DockPanel.Dock="Right" Orientation="Horizontal"><Button x:Name="ReloadBtn" Content="Reload"/><Button x:Name="OpenBrowserBtn2" Content="Open in browser" Margin="0"/></StackPanel>
          <Border x:Name="ToolsBadge" DockPanel.Dock="Right" CornerRadius="13" Padding="12,4" Margin="0,0,14,0" Background="#2A2F38" VerticalAlignment="Center"><TextBlock x:Name="ToolsBadgeText" Text="Coding tools: not checked"/></Border>
          <TextBlock Text="Chat and Code" Style="{StaticResource H1}"/>
        </DockPanel>
        <TextBlock Grid.Row="1" Text="The page below comes from the server. The system message and the sampling for a chat are set there: open its Settings, then General." Style="{StaticResource Hint}" Margin="0,0,0,12"/>
        <Border Grid.Row="2" BorderBrush="{StaticResource Line}" BorderThickness="1" CornerRadius="12" Background="#101216" ClipToBounds="True">
          <Grid x:Name="ChatHost">
            <TextBlock x:Name="ChatHint" Text="Start the server to use chat." HorizontalAlignment="Center" VerticalAlignment="Center" Foreground="{StaticResource Muted}" FontSize="15"/>
          </Grid>
        </Border>
      </Grid>
    </Grid>
  </DockPanel>
</Window>
'@

$win = [Windows.Markup.XamlReader]::Load([System.Xml.XmlNodeReader]::new($xaml))
$ui = @{}
foreach ($n in $xaml.SelectNodes('//*[@*[local-name()="Name"]]')) { $ui[$n.Name] = $win.FindName($n.Name) }

$runner = [LlamaProcRunner]::new()
$script:loadLog = [LoadLog]::new()     # the first error lines of the start of the server
$script:startFacts = $null             # Get-MemoryFacts before that start
$runner.SplitOnCr = $false

# The server and the test server end with Forge, however Forge ends (Quit, the console of Start-Forge.cmd closed, a
# kill): right after its start each joins a Windows job that kills it when the last handle of the job closes, and
# Windows closes that handle when Forge ends (review of pull request #2). A server started outside Forge (adopted)
# is never in it. The class is in src\KillJob.cs, in lib\Forge.Native.dll. Without the DLL it is compiled alone:
# Bitdefender refused it in one block with the other classes, and then nothing of Forge loaded. If Windows refuses
# it, Forge starts as before (Initialize-KillJob).
$script:killJob = $null
$script:killJobNote = ''
# Loads the job and gives its hook to the server and the test server. $load gives the job; a check gives a stand-in
# that fails. On any failure the runners get no hook, and one log line says what that means.
function Initialize-KillJob([scriptblock]$load = { if (-not ('LlamaKillJob' -as [type])) { Add-Type -TypeDefinition ([System.IO.File]::ReadAllText((Join-Path $script:nativeDir 'KillJob.cs'))) }; [LlamaKillJob]::new() }) {
    $script:killJob = $null; $script:killJobNote = ''
    $runner.OnStart = $null; $script:testRunner.OnStart = $null
    try {
        $j = & $load
        if (-not $j.KillOnClose) { throw $j.Error }
        $script:killJob = $j
        $runner.OnStart = $j.Hook; $script:testRunner.OnStart = $j.Hook
    } catch {
        $script:killJobNote = "Note: on this computer the server does not end by itself when the console of Forge is closed or Forge is ended by force (Windows refused the job: $_). Quit stops it as before."
        Add-Log $script:killJobNote
    }
}
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$handler.UseProxy = $false
$http = [System.Net.Http.HttpClient]::new($handler)
$http.Timeout = [TimeSpan]::FromMilliseconds(700)
$script:state = 'Stopped'
$script:stopAsked = $false
$script:external = $false   # true when the server was started outside this window
$script:activePort = ''     # port of the server this window tracks
$script:toolsWarned = $false # the tools warning was shown for the current server
$loadProg = [LlamaLoadProgress]::new()
$script:feedStarted = $false   # the progress request for the current start was made
$script:loadMarks = 0          # 25, 50, 75, 100: the last one written to the log
$script:loadModeSet = $false   # the load mode was set to none one time for exact progress
$win.TaskbarItemInfo = [System.Windows.Shell.TaskbarItemInfo]::new()
$script:loadStart = $null      # when the start of the model began
$script:loadTimes = @{}        # model file -> seconds its last load took, for the estimate
$script:speedBlocked = $false # the server refused the request for its numbers (401, 403, 404, 501): ask no more until the next start
$script:stats = $null         # LlamaStats: the client of the checked connection to the server of this window
$script:statsRound = $null    # the request that runs: Kind (metrics or slots) and Task
$script:statsNext = 0         # the tick of the next round of requests
$script:live = $null          # the numbers that the Server page shows (Show-Live)
$script:slotsOff = $false     # the server refused /slots (for example --no-slots): ask no more until the next start
$script:gpuMem = $null        # used and total MiB of the NVIDIA card, from nvidia-smi
$script:statsSleepOld = $false  # Unload when idle on a build that /metrics keeps awake (7492 to 10518): no request for the numbers
$script:keyRequired = $false # the key box, as it was at the last start
$script:startKey = ''       # key given to the server this window started
$script:secretValues = @()  # masked in every log line while set
$script:adopted = $null     # id and start time of the adopted process, the only one Stop may end
$script:hidden = 0
$script:tick = 0
$script:upd = 'unknown'     # state of the Update tab
$script:updBusy = 'checking', 'updating', 'building', 'cloning'

# Other work runs: Setup work, a step of the step runner (an update, a build, a clone, a download), or a busy
# state of the Update tab. A click that starts work refuses then, and the buttons of that work are off (review:
# Download, Continue and Check it were on during a build of llama.cpp, and each click failed).
# (also the speed test of the Performance page, which loads the model in the test server)
function Test-WorkRuns { return [bool]($script:setupBusy -or $script:step -or $script:upd -in $script:updBusy -or $script:speedTest) }

# Setup's own work runs: a download or an install of Setup, a build that Setup follows, or the Setup test.
# The Setup page is not drawn again then (Update-Setup), because that would redraw the buttons of that work.
function Test-SetupRuns { return [bool]($script:setupBusy -or $script:setupFollow -or $script:test) }
$script:lastCheck = ''
$script:web = $null
$script:smokeResult = 'webview: not started'

# No request made here carries an API key: the chat page asks for the key itself. Only two kinds of request
# send the key, both to the server that this window started and on a connection that Open-CheckedConnection
# checked: the loading progress (LlamaLoadProgress) and the live numbers (LlamaStats, Update-Monitor).
function Get-Text([string]$url) {
    $r = $http.GetAsync($url).GetAwaiter().GetResult()
    return [pscustomobject]@{ Code = [int]$r.StatusCode; Body = $r.Content.ReadAsStringAsync().GetAwaiter().GetResult() }
}

# The port as a whole number from 1 to 65535, or 0 when the text is not one (Codex review F3). Each reader
# that builds an address or a command line uses this, never the text of the Port box: a text such as
# 8080@host.example would put another host in an address.
function Get-PortNumber([string]$text = $ui.PortBox.Text) {
    $t = "$text".Trim()
    if ($t -cnotmatch '^[0-9]{1,5}\z') { return 0 }
    $n = [int]$t
    if ($n -lt 1 -or $n -gt 65535) { return 0 }
    return $n
}

# 'ready', 'loading', or 'none'. /health needs no API key, so this also works for protected servers.
function Get-LlamaHealth([string]$port) {
    if (-not (Get-PortNumber $port)) { return 'none' }      # a text that is not a port gets no request
    try {
        $r = Get-Text "http://127.0.0.1:$port/health"
        if ($r.Code -eq 200 -and $r.Body -match '"status"\s*:\s*"ok"') { return 'ready' }
        if ($r.Code -eq 503 -and $r.Body -match 'Loading model' -and $r.Body -match 'unavailable_error') { return 'loading' }
    } catch { }
    return 'none'
}

# Many services answer /health. True only when the server on the port is known to be llama-server:
# a Windows process named llama-server owns the port, or (no Windows owner, e.g. WSL) /props has build_info.
function Test-IsLlamaServer([string]$port, $owner) {
    if (-not (Get-PortNumber $port)) { return $false }
    if ($owner.Found) { return [bool]($owner.Proc -and $owner.Proc.ProcessName -eq 'llama-server') }
    try { return ((Get-Text "http://127.0.0.1:$port/props").Body -match '"build_info"') } catch { return $false }
}

# True only when the process this window started is the one that listens on the port.
# Extra options can move our server to another port or address; then someone else answers here.
function Test-PortIsOurs([string]$port) {
    if ($script:external -or -not $runner.Running) { return $false }
    $c = @(Get-NetTCPConnection -LocalPort ([int]$port) -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalAddress -in '127.0.0.1', '0.0.0.0', '::' })
    return [bool]($c.Count -gt 0 -and @($c | Where-Object { $_.OwningProcess -ne $runner.P.Id }).Count -eq 0)
}

# The process that answers on 127.0.0.1:<port>. Found = a Windows process owns the port.
function Get-PortOwner([string]$port) {
    $c = @(Get-NetTCPConnection -LocalPort ([int]$port) -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalAddress -in '127.0.0.1', '0.0.0.0', '::', '::1' })
    $pick = $c | Sort-Object { [array]::IndexOf(@('127.0.0.1', '0.0.0.0', '::1', '::'), $_.LocalAddress) } | Select-Object -First 1
    if (-not $pick) { return [pscustomobject]@{ Found = $false; Proc = $null } }
    return [pscustomobject]@{ Found = $true; Proc = (Get-Process -Id $pick.OwningProcess -ErrorAction SilentlyContinue) }
}

$script:pages = @{
    Server = 'PageServer'; Perf = 'PagePerf'; Chat = 'PageChat'
    Models = 'PageModels'; Datasets = 'PageDatasets'; Train = 'PageTrain'
    Update = 'PageUpdate'; Setup = 'PageSetup'
}
$script:preShown = $false

function Update-TrainPage {
    # Claim 3 will read the state of the page here.
}

function Show-Page([string]$name) {
    # Checking the entry calls Show-Page again. Let that call open the page once.
    if (-not $ui["Nav$name"].IsChecked) {
        $ui["Nav$name"].IsChecked = $true
        return
    }
    foreach ($k in $script:pages.Keys) { $ui[$script:pages[$k]].Visibility = if ($k -eq $name) { 'Visible' } else { 'Collapsed' } }
    # the tools list fills when the Update page opens for the first time (it takes a few seconds)
    if ($name -eq 'Update' -and -not $script:preShown) {
        $script:preShown = $true
        try {
            if ($script:RepoDir) { Show-Prerequisites (Get-Prerequisites 'build' $script:RepoDir) }
            else { Show-Prerequisites (Get-Prerequisites 'clone' ([System.IO.Path]::GetPathRoot($env:SystemRoot))) }
        } catch { }
    }
    # the first request to Hugging Face goes out when the Models page opens, never at the start of Forge
    if ($name -eq 'Models') {
        # Read the hardware again when the GPU was not usable or not known: a driver update can change
        # that. The facts are replaced, never cleared: Setup reads them too. The list and the details are
        # drawn again when the facts differ from the ones they were drawn with (Setup can change them).
        if ($script:setupHw -and $script:setupHw.Offload -ne $true) { $script:hwKey = '#stale' }
        $sig = Get-HwSignature (Get-ModelsHw)
        try {
            if ($script:mTab -and $script:mListSig -ne $sig) { Update-ModelsView }
            # only the model that is still selected: a model the user left is not shown again
            if ($script:mShown -and $script:mShown -eq $script:mSelected -and $script:mDetailSig -ne $sig -and $script:hfCache.ContainsKey($script:mShown)) { Show-ModelDetail $script:hfCache[$script:mShown] }
        } catch { }
        $ui.ModelsDirText.Text = "Models folder: $ModelsDir"
        if (-not $script:mTab) { try { Open-ModelsTab 'Coding' } catch { $ui.ModelsText.Text = "Failed: $_" } }
    }
    # Open the first tab only when the Datasets page opens for the first time.
    if ($name -eq 'Datasets' -and -not $script:dTab) {
        try { Open-DatasetsTab 'Chat' } catch { $ui.DatasetsText.Text = "Failed: $_" }
    }
    # Read the state each time the Train page opens.
    if ($name -eq 'Train') {
        try { Update-TrainPage } catch { $ui.TrainText.Text = "Failed: $_" }
    }
    # the Setup checks run when the page opens for the first time (they take a few seconds)
    if ($name -eq 'Setup' -and -not $script:setupShown) {
        $script:setupShown = $true
        try { Update-Setup } catch { $ui.SetupText.Text = "The check failed: $_" }
    }
}

function Set-ToolsBadge([string]$text, [string]$color) {
    $ui.ToolsBadgeText.Text = $text
    $ui.ToolsBadge.Background = [Windows.Media.BrushConverter]::new().ConvertFromString($color)
}

# ---- more server options, from one table ----
# Empty = the option is not passed, so the server uses its own default.
# Kind: int, float, or enum (Map: shown word -> value for the server).
$script:tune = @(
    @{ Name = 'Temp';            Label = 'Temperature';          Flag = '--temp';               Kind = 'float'; Min = 0;    Max = 5 }
    @{ Name = 'TopK';            Label = 'Top-k';                Flag = '--top-k';              Kind = 'int';   Min = 0;    Max = 100000 }
    @{ Name = 'TopP';            Label = 'Top-p';                Flag = '--top-p';              Kind = 'float'; Min = 0;    Max = 1 }
    @{ Name = 'MinP';            Label = 'Min-p';                Flag = '--min-p';              Kind = 'float'; Min = 0;    Max = 1 }
    @{ Name = 'RepeatPenalty';   Label = 'Repeat penalty';       Flag = '--repeat-penalty';     Kind = 'float'; Min = 0;    Max = 5 }
    @{ Name = 'PresencePenalty'; Label = 'Presence penalty';     Flag = '--presence-penalty';   Kind = 'float'; Min = -2;   Max = 2 }
    @{ Name = 'Predict';         Label = 'Maximum reply length'; Flag = '-n';                   Kind = 'int';   Min = -1;   Max = 10000000 }
    @{ Name = 'Reasoning';       Label = 'Reasoning';            Flag = '--reasoning';          Kind = 'enum';  Map = @{ auto = 'auto'; on = 'on'; off = 'off' } }
    @{ Name = 'ReasoningBudget'; Label = 'Reasoning budget';     Flag = '--reasoning-budget';   Kind = 'int';   Min = -1;   Max = 10000000 }
    @{ Name = 'Batch';           Label = 'Batch size';           Flag = '-b';                   Kind = 'int';   Min = 1;    Max = 1000000 }
    @{ Name = 'UBatch';          Label = 'Physical batch size';  Flag = '-ub';                  Kind = 'int';   Min = 1;    Max = 1000000 }
    # the MiB of GPU memory that llama.cpp keeps free when it fits the layers (-ngl auto); empty: 1024, its default
    @{ Name = 'FitTarget';       Label = 'GPU memory to keep free'; Flag = '--fit-target';       Kind = 'int';   Min = 0;    Max = 65536 }
    @{ Name = 'ThreadsBatch';    Label = 'Batch threads';        Flag = '-tb';                  Kind = 'int';   Min = 1;    Max = 1024 }
    @{ Name = 'CacheRam';        Label = 'Prompt cache in RAM';  Flag = '--cache-ram';          Kind = 'int';   Min = -1;   Max = 4194304 }
    @{ Name = 'CacheReuse';      Label = 'Cache reuse';          Flag = '--cache-reuse';        Kind = 'int';   Min = 0;    Max = 10000000 }
    @{ Name = 'Parallel';        Label = 'Parallel requests';    Flag = '-np';                  Kind = 'int';   Min = 1;    Max = 256 }
    @{ Name = 'SleepIdle';       Label = 'Unload when idle';     Flag = '--sleep-idle-seconds'; Kind = 'int';   Min = -1;   Max = 31536000 }
    @{ Name = 'CacheTypeK';      Label = 'Context cache type K'; Flag = '-ctk';                 Kind = 'enum';  Map = @{ f16 = 'f16'; q8_0 = 'q8_0'; q4_0 = 'q4_0' } }
    @{ Name = 'CacheTypeV';      Label = 'Context cache type V'; Flag = '-ctv';                 Kind = 'enum';  Map = @{ f16 = 'f16'; q8_0 = 'q8_0'; q4_0 = 'q4_0' } }
    @{ Name = 'Prio';            Label = 'Process priority';     Flag = '--prio';               Kind = 'enum';  Map = @{ low = '-1'; normal = '0'; medium = '1'; high = '2' } }
    @{ Name = 'LoadMode';        Label = 'Load mode';            Flag = '--load-mode';          Kind = 'enum';  Map = @{ none = 'none'; mmap = 'mmap'; mlock = 'mlock'; 'mmap+mlock' = 'mmap+mlock'; dio = 'dio' } }
)

# the text of one of these settings as the user sees it; '' when it is not set
function Get-TuneText($d) {
    $c = $ui["T_$($d.Name)"]
    if ($d.Kind -eq 'enum') { if ($c.SelectedIndex -le 0) { return '' } else { return [string]$c.SelectedItem.Content } }
    return $c.Text.Trim()
}

function Get-TuneValues {
    $h = [ordered]@{}
    foreach ($d in $script:tune) { $t = Get-TuneText $d; if ($t) { $h[$d.Name] = $t } }
    return $h
}

function Set-TuneValues($values) {
    foreach ($d in $script:tune) {
        $v = if ($null -ne $values) { [string]$values.($d.Name) } else { '' }
        $c = $ui["T_$($d.Name)"]
        if ($d.Kind -eq 'enum') {
            $c.SelectedIndex = 0
            for ($i = 1; $i -lt $c.Items.Count; $i++) { if ([string]$c.Items[$i].Content -eq $v) { $c.SelectedIndex = $i } }
        } else { $c.Text = $v }
    }
}

# Args = what goes on the command line. Errors = one text for each value that is not valid.
# Numbers use a point as the decimal sign, on every Windows language setting.
function Get-TuneArgs {
    $list = @(); $errors = @()
    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    foreach ($d in $script:tune) {
        $t = Get-TuneText $d
        if (-not $t) { continue }
        if ($d.Kind -eq 'enum') {
            # the load mode goes on the command line one time: the extra options win if they name it
            if ($d.Name -eq 'LoadMode' -and $ui.ExtraBox.Text -match '(^|\s)(--load[-_]mode|-lm)(\s|=|$)') { continue }
            if ($d.Map.ContainsKey($t)) { $list += @($d.Flag, $d.Map[$t]) } else { $errors += "$($d.Label): '$t' is not a choice." }
            continue
        }
        $v = 0.0
        $style = if ($d.Kind -eq 'int') { [System.Globalization.NumberStyles]::AllowLeadingSign } else { [System.Globalization.NumberStyles]'AllowLeadingSign, AllowDecimalPoint' }
        if (-not [double]::TryParse($t, $style, $inv, [ref]$v) -or $v -lt $d.Min -or $v -gt $d.Max) {
            $errors += "$($d.Label): use a $(if ($d.Kind -eq 'int') { 'whole number' } else { 'number with a point, for example 0.7,' }) from $($d.Min) to $($d.Max)."
            continue
        }
        $list += @($d.Flag, $(if ($d.Kind -eq 'int') { ([long]$v).ToString($inv) } else { $v.ToString('0.####', $inv) }))
    }
    return [pscustomobject]@{ Args = $list; Errors = $errors }
}

# ---- profiles: a named set of the performance settings ----
# The API key choice and the coding tools are not in a profile, so a switch of profile cannot
# take the key away or turn the tools on. The extra options are kept without a key or token.
# True when the text holds a word that looks like an option that gives the model tools, or says
# where the tools run. Forge does not know which options take a value, so it cannot tell an option
# from the value of another one (an alias named "--agent"). So the text is never taken apart:
# extra options with such a word are left out of a profile as a whole, and a profile never
# replaces extra options that hold one.
function Test-HasToolsWord([string]$text) {
    foreach ($t in ($text.Trim() -split '\s+' | Where-Object { $_ })) {
        $name = ($t.Trim('"', "'") -split '=', 2)[0].Trim('"', "'").Replace('_', '-').ToLowerInvariant()
        if ($name -match '^-{1,2}(no-)?(ag|agent|tools|tools-runtime|ui-agent|mcp-[a-z-]+|ui-mcp-[a-z-]+|webui-mcp-[a-z-]+)$') { return $true }
        # options that load more options from another place: a preset file, or a Hugging Face
        # repository that can hold a preset. Either can turn tools on.
        if ($name -match '^-{1,2}(models-preset|hf|hfr|hf-repo)$') { return $true }
    }
    return $false
}

function Get-Profiles {
    try { $o = Get-Content -LiteralPath $script:profilesFile -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable } catch { $o = $null }
    if ($o -is [System.Collections.IDictionary]) { return $o } else { return @{} }
}

function Get-ProfileData {
    return [ordered]@{
        Moe = $ui.MoeBox.Text; Ctx = $ui.CtxBox.Text; Ngl = $ui.NglBox.Text; Threads = $ui.ThreadsBox.Text
        Vision = [bool]$ui.VisionChk.IsChecked; Fa = [bool]$ui.FaChk.IsChecked; Mtp = [bool]$ui.MtpChk.IsChecked
        Extra = $(if (Test-HasToolsWord $ui.ExtraBox.Text) { '' } else { Get-ExtraForFile $ui.ExtraBox.Text }); Tune = (Get-TuneValues)
    }
}

function Set-ProfileData($p) {
    $ui.MoeBox.Text = [string]$p.Moe; $ui.CtxBox.Text = [string]$p.Ctx; $ui.NglBox.Text = [string]$p.Ngl; $ui.ThreadsBox.Text = [string]$p.Threads
    $ui.VisionChk.IsChecked = [bool]$p.Vision; $ui.FaChk.IsChecked = [bool]$p.Fa; $ui.MtpChk.IsChecked = [bool]$p.Mtp
    # the extra options change only when neither side holds a tools word; see Test-HasToolsWord
    $new = Get-ExtraForFile ([string]$p.Extra)
    if (Test-HasToolsWord $ui.ExtraBox.Text) { Add-Log 'The extra options hold a tools option, so the profile did not change them.' }
    elseif (Test-HasToolsWord $new) { Add-Log 'The profile holds a tools option in its extra options. They were not used.' }
    else { $ui.ExtraBox.Text = $new }
    Set-TuneValues $p.Tune
}

function Save-Profile([string]$name) {
    if (Test-UserFileBlocked $script:profilesFile) { return }     # a test run does not write the file of the user
    $all = Get-Profiles
    $all[$name] = Get-ProfileData
    $all | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $script:profilesFile -Encoding utf8
}

function Remove-Profile([string]$name) {
    if (Test-UserFileBlocked $script:profilesFile) { return }     # a test run does not write the file of the user
    $all = Get-Profiles
    $all.Remove($name)
    $all | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $script:profilesFile -Encoding utf8
}

function Update-ProfileBox([string]$select) {
    $script:profileLoading = $true
    $ui.ProfileBox.Items.Clear()
    foreach ($n in ((Get-Profiles).Keys | Sort-Object)) { [void]$ui.ProfileBox.Items.Add([string]$n) }
    if ($select -and $ui.ProfileBox.Items.Contains($select)) { $ui.ProfileBox.SelectedItem = $select }
    $script:profileLoading = $false
}

# The layer count as llama.cpp reads it. llama.cpp knows the words "auto" and "all" only in lower case
# (common/arg.cpp), and any other word stops the server. A typed "AUTO" or "All" goes in lower case.
function Get-LayersArg([string]$text) {
    $t = $text.Trim()
    if ($t -match '^(auto|all)$') { return $t.ToLowerInvariant() }
    return $t
}

# the context size, the layers, the expert layers and the threads, as llama.cpp reads them
function Get-CoreArgs {
    return [string[]]@('-c', $ui.CtxBox.Text.Trim(), '-ngl', (Get-LayersArg $ui.NglBox.Text), '--n-cpu-moe', $ui.MoeBox.Text.Trim(), '-t', $ui.ThreadsBox.Text.Trim())
}

function Get-ServerArgs([switch]$NoExtra) {
    $m = $ui.ModelBox.SelectedItem
    if (-not $m) { return @() }
    $a = @('-m', $m.Path)
    # the picture file now, not as the scan of the model box found it: a file can change after the scan
    $mm = if ($ui.VisionChk.IsChecked) { Get-ModelMmproj ([string]$m.Path) } else { $null }
    if ($mm) { $a += @('--mmproj', $mm) }
    $a += '--jinja'
    if ($ui.FaChk.IsChecked) { $a += @('-fa', 'on') }
    $a += @(Get-CoreArgs)
    $pn = Get-PortNumber
    $a += @('--host', '127.0.0.1', '--port', $(if ($pn) { [string]$pn } else { 'not-valid' }), '--metrics')
    # always passed when the box is ticked: Start makes sure the file holds a key
    if ($ui.KeyChk.IsChecked) { $a += @('--api-key-file', $keyFile) }
    if ($ui.ToolsChk.IsChecked) { $a += @('--tools', 'all') }
    if ($ui.MtpChk.IsChecked) { $a += @('--spec-type', 'draft-mtp') }
    $a += @((Get-TuneArgs).Args)
    $extra = if ($NoExtra) { '' } else { $ui.ExtraBox.Text.Trim() }
    if ($extra) { $a += ($extra -split '\s+') }
    return $a
}

# True when the server will have its file and command tools, however that was asked for:
# the checkbox, the extra options (--tools, --agent, -ag) or the environment it inherits.
function Test-ToolsOn($list) {
    foreach ($t in @($list)) {
        $name = ("$t".Trim('"', "'") -split '=', 2)[0].Replace('_', '-').ToLowerInvariant()
        if ($name -in '--tools', '--agent', '-ag', '--mcp-servers-config', '--mcp-servers-json') { return $true }
    }
    foreach ($v in $env:LLAMA_ARG_TOOLS, $env:LLAMA_ARG_AGENT) {
        if ($v -and $v.Trim().ToLowerInvariant() -notin '0', 'false', 'off', 'no') { return $true }
    }
    return $false
}

# Ask the running server itself. This also covers tools turned on by a config.ini file or by
# MCP servers, which the options and the environment do not show.
function Show-ToolsWarning([string]$port) {
    if ($script:toolsWarned) { return }
    $script:toolsWarned = $true
    # a server that this window started with a key refuses the question: do not send it
    $code = if (-not $script:external -and $script:keyRequired) { 401 } else { try { (Get-Text "http://127.0.0.1:$port/tools").Code } catch { 0 } }
    # the server answers 403 only when it has no tools; every other answer gets a warning
    if ($code -eq 403) { Add-Log 'Coding tools are off (the server reports none).'; Set-ToolsBadge 'Coding tools are off' '#173A2B'; return }
    if ($code -eq 200) {
        Set-ToolsBadge 'Coding tools are on' '#3D3013'
        Add-Log 'Coding tools are on (the server reports them; check config.ini and the MCP settings): requests to this server can change files and run commands. Do not give it a public address (tunnel) in this state.'
        return
    }
    Set-ToolsBadge 'Coding tools may be on' '#3D3013'
    $why = if ($code -eq 401) { 'the server has an API key, and this window does not send it' } else { "the server did not answer the question (HTTP $code)" }
    Add-Log "Coding tools may be on: $why. A config.ini file can turn them on. Check before you give the server a public address (tunnel)."
}

function Format-CommandLine([switch]$MaskSecrets, [string[]]$Arguments = $null) {
    # With a key in the extra options, none of them are shown: a quoted key can span several words,
    # so masking word by word could leave a part of it. Start refuses these options anyway.
    $dropExtra = $MaskSecrets -and (Test-HasSecret $ui.ExtraBox.Text)
    # $Arguments: the list that Start launches, shown as it is (the extra options are its last words);
    # with none, the list that the boxes give now
    $list = @(if ($null -ne $Arguments) {
        $n = if ($dropExtra -and $ui.ExtraBox.Text.Trim()) { @($ui.ExtraBox.Text.Trim() -split '\s+').Count } else { 0 }
        $Arguments | Select-Object -First ([Math]::Max(0, $Arguments.Count - $n))
    } else { Get-ServerArgs -NoExtra:$dropExtra })
    if ($dropExtra) { $list += '[extra options not shown: they hold a key or token]' }
    $quoted = $list | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    # the path is read as it is: "[" and "]" in a -Path are a pattern
    $exe = if ($ServerExe -and (Test-Path -LiteralPath $ServerExe)) { (Resolve-Path -LiteralPath $ServerExe).Path } else { 'llama-server.exe' }
    return ('"{0}" {1}' -f $exe, ($quoted -join ' '))
}

function Update-CommandLine { $ui.CmdBox.Text = Format-CommandLine -MaskSecrets; try { Update-ConnectCard } catch { }; try { Update-ModelSettingsOffer } catch { }; try { Update-SpeedUseBtn } catch { } }

# ---- Connect a coding tool (plan item 1) ----
# A block for each tool, from the boxes of the Server page as Start uses them. A block never holds the key:
# with the key box on, it reads the first key of the key file when it runs, by the rule of Get-ApiKey (Bryan,
# 2026-12-09: no key on the clipboard; Codex review F8). The server takes the key from Authorization or from
# X-Api-Key, and it names its model by the file name.
# A block holds values of this computer (a model file name, the key file path) as literal text in the format
# of its tool (Codex review F2, gate G-11). PowerShell: a single-quoted string. PowerShell also ends such a
# string at a typographic single quote, so each one is doubled too.
function ConvertTo-PsLiteral([string]$s) { return "'" + ($s -replace '[''\u2018\u2019\u201A\u201B]', '$0$0') + "'" }
# JSON (opencode): \u escapes for the quote, the backslash, control characters, and { }. opencode fills in
# {env:...} and {file:...} in its file (its documentation does not say before or after it reads the JSON);
# the escape is a precaution, so a name with such a text is not filled in when it is done in the text.
function ConvertTo-JsonText([string]$s) { return '"' + ($s -replace '["\\{}\x00-\x1f\x7f]', { '\u{0:x4}' -f [int][char]$_.Value }) + '"' }
# YAML (Continue): a double-quoted string with escapes for the quote, the backslash, control characters, and
# $ { }. Continue fills in ${{ ... }} in its file (its documentation shows secrets so); the escape is the
# same precaution.
function ConvertTo-YamlText([string]$s) { return '"' + ($s -replace '["\\${}\x00-\x1f\x7f-\x9f\u2028\u2029\ufeff]', { $n = [int][char]$_.Value; if ($n -lt 256) { '\x{0:x2}' -f $n } else { '\u{0:x4}' -f $n } }) + '"' }

# Port 0: the port is not valid. Then there is no address, no block and no Copy (Codex review F3).
function Get-ConnectFacts {
    $port = Get-PortNumber
    $model = if ($ui.ModelBox.SelectedItem) { [System.IO.Path]::GetFileName([string]$ui.ModelBox.SelectedItem.Path) } else { '' }
    $ctx = $ui.CtxBox.Text.Trim(); $np = ([string]$ui['T_Parallel'].Text).Trim()
    # Parallel empty: the server makes 4 slots that share the context, so one request can use all of it.
    # A Parallel value N: each slot gets the context divided by N.
    # 9 digits at most: a longer number is no [int], and the card must not stop on it
    $one = if ($ctx -notmatch '^\d{1,9}$') { 0 } elseif ($np -match '^\d{1,9}$' -and [int]$np -gt 1) { [int][Math]::Floor([int]$ctx / [int]$np) } else { [int]$ctx }
    $base = if ($port) { "http://127.0.0.1:$port" } else { '' }
    return [pscustomobject]@{ Port = $port; OpenAI = $(if ($port) { "$base/v1" } else { '' }); Anthropic = $base; Model = $model; OneRequest = $one; Key = [bool]$ui.KeyChk.IsChecked }
}

function Get-ConnectBlock([string]$tool, $f) {
    if (-not $f.Port) { return '# No block: the port on the Server page is not a whole number from 1 to 65535.' }
    $m = if ($f.Model) { $f.Model } else { 'the-model' }
    $readKey = '"$(Get-Content -LiteralPath ' + (ConvertTo-PsLiteral $keyFile) + ' | Where-Object { $_ -and -not $_.StartsWith(''#'') } | Select-Object -First 1)".Trim()'
    $lines = switch ($tool) {
        'Claude Code' {
            '# Claude Code, in PowerShell 7: run these lines. Claude Code then uses the model of Forge.'
            '$env:ANTHROPIC_BASE_URL = ' + (ConvertTo-PsLiteral $f.Anthropic)
            if ($f.Key) { '$env:ANTHROPIC_AUTH_TOKEN = ' + $readKey } else { '$env:ANTHROPIC_AUTH_TOKEN = ''none''   # the server has no key; Claude Code wants some value' }
            '$env:ANTHROPIC_MODEL = ' + (ConvertTo-PsLiteral $m)
            '$env:ANTHROPIC_DEFAULT_HAIKU_MODEL = ' + (ConvertTo-PsLiteral $m)
            '$env:CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = ''1'''
            'claude'
        }
        'opencode' {
            '# opencode: put this in %USERPROFILE%\.config\opencode\opencode.json, or in opencode.json of the project.'
            '{'
            '  "$schema": "https://opencode.ai/config.json",'
            '  "provider": {'
            '    "forge": {'
            '      "npm": "@ai-sdk/openai-compatible",'
            '      "name": "Forge llama-server",'
            ('      "options": { "baseURL": ' + (ConvertTo-JsonText $f.OpenAI) + $(if ($f.Key) { ', "apiKey": "{env:FORGE_API_KEY}"' }) + ' },')
            ('      "models": { ' + (ConvertTo-JsonText $m) + ': { "name": ' + (ConvertTo-JsonText $m) + ' } }')
            '    }'
            '  }'
            '}'
            if ($f.Key) { '# then start opencode in PowerShell 7; the key is read from the key file:'; '$env:FORGE_API_KEY = ' + $readKey } else { '# then start opencode:' }
            'opencode'
        }
        'Continue' {
            '# Continue (VS Code): add this model to %USERPROFILE%\.continue\config.yaml'
            'models:'
            '  - name: Forge llama-server'
            '    provider: openai'
            ('    model: ' + (ConvertTo-YamlText $m))
            ('    apiBase: ' + (ConvertTo-YamlText $f.OpenAI))
            if ($f.Key) {
                '    apiKey: ${{ secrets.FORGE_API_KEY }}'
                '# Continue reads a key only from a .env file. Put the line FORGE_API_KEY=<the first line of the key file that is not empty or a comment>'
                ('# in %USERPROFILE%\.continue\.env, then start VS Code again. The key file: ' + $keyFile)
            }
        }
        default {
            '# Any tool that speaks the OpenAI API'
            ('Base URL:  ' + $f.OpenAI)
            ('Model:     ' + $m)
            if ($f.Key) { 'API key:   the first line of ' + $keyFile + ' that is not empty or a comment' } else { 'API key:   none: the server has no key (a tool that wants one can get any text)' }
        }
    }
    return (@($lines) -join "`r`n")
}

function Update-ConnectCard {
    $tool = [string]$ui.ConnectToolBox.SelectedItem.Content
    if (-not $tool) { $tool = 'Claude Code' }
    $f = Get-ConnectFacts
    $ui.ConnectBox.Text = Get-ConnectBlock $tool $f
    $ui.ConnectCopyBtn.IsEnabled = [bool]$f.Port
    if (-not $f.Port) { $ui.ConnectInfoText.Text = 'The port on the Server page is not a whole number from 1 to 65535, so there is no address. Correct the port. Copy is off until then.'; return }
    $one = if ($f.OneRequest) { $f.OneRequest.ToString('N0', [Globalization.CultureInfo]::InvariantCulture) + ' tokens for one request' } else { 'the context of the model, set by the server' }
    $ui.ConnectInfoText.Text = "OpenAI address $($f.OpenAI)   |   Anthropic address $($f.Anthropic)   |   context: $one   |   only this computer can connect"
}

# The box and the log show the command line that Start launches: the same list of arguments, so a file that
# changes in between (a picture file) cannot make them differ.
function Show-StartCommand([string[]]$arguments) {
    $shown = Format-CommandLine -MaskSecrets -Arguments $arguments
    $ui.CmdBox.Text = $shown
    Add-Log ('> ' + $shown)
}

function Set-State([string]$s, [string]$text) {
    $script:state = $s
    $ui.FailPanel.Visibility = 'Collapsed'
    # the GPU memory of a load shows from its Ready (Show-GpuTook) until the next state
    $ui.GpuTookText.Visibility = 'Collapsed'; $ui.GpuTookText.Text = ''
    # the lines of a load that reached Ready are no cause of an end later
    if ($s -eq 'Ready' -and $script:loadLog) { $script:loadLog.Reset() }
    $ui.StateText.Text = $text
    $colors = @{ Stopped = '#2A2F38'; Loading = '#3D3013'; Ready = '#173A2B'; Failed = '#421C19' }
    $brush = [Windows.Media.BrushConverter]::new()
    $ui.StatePill.Background = $brush.ConvertFromString($colors[$s])
    foreach ($n in $colors.Keys) {
        $ui["Chip$n"].Background = $brush.ConvertFromString($(if ($n -eq $s) { $colors[$n] } else { '#00000000' }))
        $ui["ChipText$n"].Foreground = $brush.ConvertFromString($(if ($n -eq $s) { '#FFFFFF' } else { '#A3A9B5' }))
    }
    if ($s -ne 'Loading') { $loadProg.Stop(); Set-LoadDisplay $false $null '' }
    $addr = Get-ServerAddress
    $ui.AddrText.Text = if ($addr) { $addr } else { 'The port is not valid' }
    $busy = $s -in 'Loading', 'Ready'
    $ui.StartBtn.IsEnabled = -not $busy
    $ui.StopBtn.IsEnabled = $busy
    $ui.ModelBox.IsEnabled = -not $busy
    # stays editable for an outside server: a new port lets go of it
    $ui.PortBox.IsEnabled = (-not $busy) -or $script:external
    # the live numbers: only while Ready; each other state ends the requests for them (plan AC-3.5)
    if ($s -ne 'Ready') { Stop-Monitor }
    Show-Live
}

# A line that the server printed. The reader ends a server line only at a line feed, so a value
# with a carriage return in it stays on its line and is masked with it. No line is hidden by a
# guess. A key with a line feed in it would print over two lines; this window does not start a
# server with such a key (see Test-KeyHasControlChar), so that case does not occur here.
# The first error lines of the start are kept as they come (LoadLog, src\LoadDiagnosis.cs): the cause of a failed
# load is read from them, not from the last lines.
function Add-ServerLog([string]$line) {
    Add-Log $line
    Add-LaunchLine $line
    $script:loadLog.Add($line)
}

# The memory of the computer at a start (plan claim 2): CIM and nvidia-smi, as the live numbers read them, and no
# new call into Windows. A value that cannot be read stays -1. The largest programs are read only for a failure.
function Get-MemoryFacts {
    $f = [MemoryFacts]::new()
    try {
        $os = Get-CimInstance Win32_OperatingSystem -Property FreeVirtualMemory, TotalVirtualMemorySize, FreePhysicalMemory, TotalVisibleMemorySize -ErrorAction Stop
        $f.CommitFreeMiB = [long][Math]::Floor([double]$os.FreeVirtualMemory / 1024); $f.CommitLimitMiB = [long][Math]::Floor([double]$os.TotalVirtualMemorySize / 1024)
        $f.RamFreeMiB = [long][Math]::Floor([double]$os.FreePhysicalMemory / 1024); $f.RamTotalMiB = [long][Math]::Floor([double]$os.TotalVisibleMemorySize / 1024)
    } catch { }
    if ($script:nvidiaSmi) {
        try {
            $rows = @(& $script:nvidiaSmi '--query-gpu=memory.free,memory.total' '--format=csv,noheader,nounits' | Where-Object { "$_".Trim() })
            $f.GpuCount = $rows.Count
            if ($rows.Count) { $v = "$($rows[0])" -split ','; $f.GpuFreeMiB = [long]$v[0].Trim(); $f.GpuTotalMiB = [long]$v[1].Trim() }
        } catch { }
    }
    return $f
}
# the programs with the most private memory, as "name 62.0 GB"
function Get-LargestPrograms([int]$count = 2) {
    try { return [string[]]@(Get-Process | Sort-Object PrivateMemorySize64 -Descending | Select-Object -First $count | ForEach-Object { '{0} {1}' -f $_.ProcessName, [LoadDiagnosis]::Gb($_.PrivateMemorySize64 / 1MB) }) } catch { return [string[]]@() }
}
# The record of the last start (plan claim 5): one, in memory only, never in a file (LC-5.3). Each starter writes
# it: the facts before, the arguments after the masks, the question about the memory and its answer, the result and
# the cause. The question is asked one time for a start; the speed test gives it to the record of each of its loads.
# GpuTookMiB: the GPU memory that the server of Start took at Ready (Show-GpuTook).
$script:lastLaunch = $null
$script:launchProblems = @()
function New-LaunchRecord([string]$For, [string]$Arguments, $Facts, [string]$Which = '') {
    $script:lastLaunch = [pscustomobject]@{
        When = (Get-Date).ToUniversalTime(); For = $For; Which = $Which
        Build = $(if ($script:built) { [string]$script:built.Build } else { '' })
        Arguments = (Protect-LogText $Arguments); Before = $Facts; Problems = @($script:launchProblems)
        Result = 'loading'; ExitCode = $null; Seconds = $null; Failure = $null
        FitLines = [System.Collections.Generic.List[string]]::new(); GpuTookMiB = $null
    }
    $script:launchProblems = @()
}
# a line of the load: the lines of the placement are kept for the copy
function Add-LaunchLine([string]$line) {
    $r = $script:lastLaunch
    if ($r -and $r.Result -eq 'loading' -and $r.FitLines.Count -lt 300 -and $line -match 'MiB|layers to GPU|failed to fit') { $r.FitLines.Add($line) }
}
# the end of the load: ready, exited (with its cause) or stopped by the user. Only a record that still loads changes.
function Set-LaunchResult([string]$For, [string]$Result, $ExitCode = $null, $Failure = $null) {
    $r = $script:lastLaunch
    if (-not $r -or $r.For -ne $For -or $r.Result -ne 'loading') { return }
    $r.Result = $Result; $r.ExitCode = $ExitCode; $r.Failure = $Failure
    $r.Seconds = [Math]::Round(((Get-Date).ToUniversalTime() - $r.When).TotalSeconds, 1)
}
# the record as text: each part goes through the masks of Add-Log (G-17)
function Format-LastLaunch {
    $r = $script:lastLaunch
    if (-not $r) { return '' }
    $where = switch ($r.For) { 'Start' { 'Server page' } 'SetupTest' { 'Setup test' } default { "speed test$(if ($r.Which) { ', ' + $r.Which })" } }
    $gb = { param($free, $total) if ($free -ge 0 -and $total -ge 0) { "$([LoadDiagnosis]::Gb($free)) of $([LoadDiagnosis]::Gb($total)) free" } else { 'not known' } }
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("Forge, last start: $($r.When.ToString('yyyy-MM-dd HH:mm', [Globalization.CultureInfo]::InvariantCulture)) UTC ($where)")
    $lines.Add("llama.cpp build $(if ($r.Build) { $r.Build } else { 'not known' })")
    $lines.Add("arguments: $($r.Arguments)")
    $f = $r.Before
    if ($f) { $lines.Add("before: GPU $(& $gb $f.GpuFreeMiB $f.GpuTotalMiB), commit $(& $gb $f.CommitFreeMiB $f.CommitLimitMiB), RAM $(& $gb $f.RamFreeMiB $f.RamTotalMiB)") }
    foreach ($q in $r.Problems) { $lines.Add("question: $q (answer: start anyway)") }
    $secs = if ($null -ne $r.Seconds) { " after $($r.Seconds.ToString([Globalization.CultureInfo]::InvariantCulture)) s" } else { '' }
    $lines.Add('result: ' + $(switch ($r.Result) { 'exited' { "exited with code $($r.ExitCode)$secs" } 'ready' { "ready$secs" } 'stopped' { "stopped by the user$secs" } 'same' { "stopped by Forge: the placement of an earlier set$secs" } 'timeout' { 'did not load in 15 minutes' } default { 'still loading' } }))
    if ($r.Failure) {
        $lines.Add("cause: $($r.Failure.Text) $($r.Failure.Remedy)".TrimEnd())
        if ($r.Failure.Line -and $r.Failure.Line -cne $r.Failure.Text) { $lines.Add("first error: $($r.Failure.Line)") }
    }
    if ($null -ne $r.GpuTookMiB) { $lines.Add("GPU memory at Ready: the server took $([LoadDiagnosis]::Gb($r.GpuTookMiB))") }
    if ($r.FitLines.Count) {
        $fit = [FitReport]::Parse($r.FitLines)
        foreach ($d in $fit.Devices) { $lines.Add("placement: $($d.Name): $($d.Layers) layers$(if ($d.Overflowing -ge 0) { " ($($d.Overflowing) overflowing)" }), $($d.UsedMiB) MiB used, $($d.FreeMiB) MiB free") }
        if ($fit.GpuLayers -ge 0) { $lines.Add("offloaded: $($fit.GpuLayers) of $($fit.Layers) layers to the GPU") }
        if ($fit.FitRefusal) { $lines.Add("fit refused: $($fit.FitRefusal)") }
    }
    return (@($lines | ForEach-Object { Protect-LogText $_ }) -join "`r`n")
}
function Copy-LastLaunch {
    if (-not $script:lastLaunch) { Add-Log 'There is no start to copy yet.'; return }
    & $script:setClipboard (Format-LastLaunch)
    Add-Log 'The record of the last start is on the clipboard.'
}
# One cause for a failed load: the one call of the server, the Setup test and the speed test, so the same log and
# the same facts give the same text (LC-2.3). Each text goes through the masks of Add-Log here (G-17).
function Get-LoadFailure($log, [int]$exitCode, $facts) {
    if (-not $facts) { $facts = [MemoryFacts]::new() }
    $facts.LargestPrograms = Get-LargestPrograms
    $r = [LoadDiagnosis]::Classify($log, $exitCode, $facts)
    $r.Text = Protect-LogText $r.Text; $r.Remedy = Protect-LogText $r.Remedy; $r.Line = Protect-LogText $r.Line
    return $r
}
# the cause and the remedy as one text, for a row of the Setup test and of the speed test
function Format-LoadFailure($f) { return "$($f.Text) $($f.Remedy)".Trim() }
# the State card in Failed, and the same words in the log
function Show-LoadFailure($f) {
    $ui.FailText.Text = $f.Text
    $ui.FailRemedy.Text = if ($f.Remedy) { $f.Remedy } else { ' ' }
    $ui.FailPanel.Visibility = 'Visible'
    Add-Log ('Forge: ' + $f.Text.Substring(0, 1).ToLowerInvariant() + $f.Text.Substring(1) + $(if ($f.Remedy) { ' ' + $f.Remedy }))
}

# True when the file is missing or holds no key line at all (only empty lines and comments).
# Only then may a new key be written without a question: a file with any other content is the
# user's, and is never replaced by a start.
function Test-KeyFileEmpty([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return $true }
    try { $bytes = [System.IO.File]::ReadAllBytes($path) } catch { return $false }
    # every kind of line end counts here (also a carriage return alone, as old Mac files have), so
    # a key after a comment is found whatever program wrote the file
    foreach ($k in ([System.Text.Encoding]::Latin1.GetString($bytes) -split '[\r\n]+')) {
        if ($k -and -not $k.StartsWith('#')) { return $false }
    }
    return $true
}

# '' when every key line of the file is usable, else what is wrong. The server takes each line
# that is not empty and does not start with '#' as one key, with all its characters.
function Get-KeyFileProblem([string]$path) {
    try { $bytes = [System.IO.File]::ReadAllBytes($path) } catch { return "The key file $path cannot be read." }
    $bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) -or ($bytes.Length -ge 2 -and (($bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) -or ($bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF)))
    if ($bom) { return "The key file $path starts with a byte order mark, which becomes a part of the first key. Save it as plain ASCII, or press New key." }
    if ($bytes -contains 0) { return "The key file $path is not plain text (it holds zero bytes)." }
    # each byte as one character, so nothing is decoded away before the check
    $text = [System.Text.Encoding]::Latin1.GetString($bytes)
    # The server ends a line only at a line feed. A carriage return that is not a part of a Windows
    # line end stays inside the line: a file with such line ends is one long line to the server.
    if ($text -match "`r(?!`n)") { return "The key file $path holds a carriage return that is not a part of a Windows line end. The server does not read such a file as separate lines." }
    $n = 0
    foreach ($line in ($text -split "`n")) {
        $n++
        $k = if ($line.EndsWith("`r")) { $line.Substring(0, $line.Length - 1) } else { $line }   # Windows line end
        if (-not $k -or $k.StartsWith('#')) { continue }
        if (Test-KeyHasControlChar $k) { return "Line $n of the key file $path holds a control character (a tab, or a stray carriage return)." }
        if ($k -ne $k.Trim()) { return "Line $n of the key file $path starts or ends with a space, which becomes a part of the key." }
    }
    return ''
}

# a key or token with a line break or another control character cannot be masked in a log
function Test-KeyHasControlChar([string]$value) { return [bool]($value -match '[\x00-\x1F\x7F]') }

# A connection to the port whose server side is held by the process $serverPid that started at $serverStart,
# or $null. The connection is opened first and looked up after, so the answer is about this very connection
# and not about who listened a moment before. The start time makes sure that it is the same process, not a
# new one with an old id (plan AC-3.1); a call without a start time gets no connection. The caller sends the
# API key on it and nowhere else. The lookup takes about 0.4 s.
function Open-CheckedConnection([int]$port, [int]$serverPid, [datetime]$serverStart) {
    $sock = [System.Net.Sockets.Socket]::new([System.Net.Sockets.AddressFamily]::InterNetwork, [System.Net.Sockets.SocketType]::Stream, [System.Net.Sockets.ProtocolType]::Tcp)
    try {
        $sock.Connect([System.Net.IPAddress]::Loopback, $port)
        $mine = $sock.LocalEndPoint.Port
        $rows = @(Get-NetTCPConnection -LocalPort $port -RemotePort $mine -ErrorAction SilentlyContinue | Where-Object { $_.LocalAddress -eq '127.0.0.1' })
        if ($rows.Count -eq 1 -and $serverPid -gt 0 -and [int]$rows[0].OwningProcess -eq $serverPid) {
            $p = Get-Process -Id $serverPid -ErrorAction SilentlyContinue
            if ($p -and $p.StartTime -eq $serverStart) { return $sock }
        }
    } catch { }
    $sock.Dispose()
    return $null
}

# The loading bar. Three sources, the best one that is there:
# 1. the progress the server sends (exact with --load-mode none),
# 2. the time the last load of the same model and load mode took,
# 3. only the time that went by.
# It shows in four places: the thin bar under the top bar (every page), the line in the State
# card, the text of the Chat page, and the taskbar button.
function Get-LoadKey { return "$($script:loadModel)|$(Get-TuneText ($script:tune | Where-Object { $_.Name -eq 'LoadMode' }))" }

function Set-LoadDisplay([bool]$on, $pct, [string]$text) {
    if (-not $on) {
        $ui.TopLoadBar.IsIndeterminate = $false; $ui.TopLoadBar.Value = 0
        $ui.LoadBar.IsIndeterminate = $false; $ui.LoadPanel.Visibility = 'Hidden'
        $win.TaskbarItemInfo.ProgressState = 'None'
        if (-not $script:web -or $script:web.Visibility -ne 'Visible') { $ui.ChatHint.Text = 'Start the server to use chat.' }
        return
    }
    $ui.LoadPanel.Visibility = 'Visible'
    $ui.LoadText.Text = $text
    $ui.ChatHint.Text = $text
    if ($null -eq $pct) {
        $ui.TopLoadBar.IsIndeterminate = $true; $ui.LoadBar.IsIndeterminate = $true
        $win.TaskbarItemInfo.ProgressState = 'Indeterminate'
    } else {
        $ui.TopLoadBar.IsIndeterminate = $false; $ui.LoadBar.IsIndeterminate = $false
        $ui.TopLoadBar.Value = $pct; $ui.LoadBar.Value = $pct
        $win.TaskbarItemInfo.ProgressState = 'Normal'; $win.TaskbarItemInfo.ProgressValue = $pct / 100
    }
}

function Update-LoadBar {
    if ($script:state -ne 'Loading') {
        if ($ui.LoadPanel.Visibility -eq 'Visible') { Set-LoadDisplay $false $null '' }
        return
    }
    $sec = if ($script:loadStart) { [int]((Get-Date) - $script:loadStart).TotalSeconds } else { 0 }
    $names = @{ text_model = 'the model'; mmproj_model = 'the image part'; spec_model = 'the draft model' }
    if ($loadProg.Status -eq 200 -and $loadProg.StageCount -gt 0) {
        $pct = [Math]::Min(100, [Math]::Max(0, 100 * ($loadProg.StageIndex + $loadProg.Value) / $loadProg.StageCount))
        $what = if ($names[$loadProg.Stage]) { $names[$loadProg.Stage] } else { 'the model' }
        Set-LoadDisplay $true $pct ('Loading {0}: part {1} of {2}, {3:N0}% of this part. {4} s so far.' -f $what, ($loadProg.StageIndex + 1), $loadProg.StageCount, (100 * $loadProg.Value), $sec)
        $ui.StateText.Text = 'Loading model... {0:N0}%' -f $pct
        # marks in the log, so a pasted log shows if the figures followed the real load
        foreach ($m in 25, 50, 75, 100) { if ($pct -ge $m -and $script:loadMarks -lt $m) { $script:loadMarks = $m; Add-Log "Loading: $m% after $sec s (from the server)." } }
        return
    }
    $last = if ($script:loadModel -and -not $script:external) { [double]$script:loadTimes[(Get-LoadKey)] } else { 0 }
    $why = if ($loadProg.Status -in 401, 403) { ' The server did not give its progress to this window.' } else { '' }
    if ($last -ge 1) {
        $pct = [Math]::Min(95, 100 * $sec / $last)
        Set-LoadDisplay $true $pct "Loading: $sec s so far, approximately $([Math]::Max(0, [int]($last - $sec))) s left. This is an estimate from the last load ($([int]$last) s).$why"
        $ui.StateText.Text = 'Loading model... about {0:N0}%' -f $pct
    } else {
        Set-LoadDisplay $true $null "Loading: $sec s so far.$why"
    }
}

# the lines of the log, each one after the masks of Add-Log; the log filter reads only these
$script:logLines = [System.Collections.Generic.List[string]]::new()

# The masks of the log: each text that leaves Forge (the log, a cause, a row of a test) goes through them.
function Protect-LogText([string]$line) {
    # the server can echo its arguments, for example in an error about one of them
    foreach ($v in $script:secretValues) { if ($v) { $line = $line.Replace($v, '***') } }
    # also by name, for a value that is printed in another form than it was typed
    $line = $line -replace '(?i)(bearer\s+)[^\s"'',;*]{4,}', '$1***'
    # the server's trace prints "api_keys: ****" and the last 4 characters of each key; a key of
    # 4 characters shows in full there, so the stars and what follows them are masked as one
    # A key can hold any character (a semicolon, a space), so after the 4 stars of the server
    # the rest of the line is masked. The server prints nothing else on that line.
    $line = $line -replace '(?i)((?:api[-_ ]?keys?|hf[-_ ]?tokens?)["'']?\s*[:=]\s*["'']?)\*{4,}.*$', '$1***'
    $line = $line -replace '(?i)((?:api[-_ ]?keys?|hf[-_ ]?tokens?)["'']?\s*[:=]\s*["'']?)[^\s"'',;*=:]{4,}', '$1***'
    $line = $line -replace '(?i)(--(?:api[-_]key|hf[-_]token)\s+["'']?)[^\s"'',;*-][^\s"'',;*]{3,}', '$1***'
    # A name with no sign after it ("API key abc...", "api keys: ..."): mask only a word that looks
    # like a key (12 or more characters with a digit), so plain words and file names stay.
    $line = $line -replace '(?i)((?:api[-_ ]?key|hf[-_ ]?token)(?![-_]file)\w*["'']?\s*[:=]?\s*["'']?)(?=[^\s"'',;*=:]*\d)[^\s"'',;*=:\\/.]{12,}', '$1***'
    return $line
}

function Add-Log([string]$line) {
    $line = Protect-LogText $line
    if ($ui.HideChk.IsChecked -and $line -match 'unused tensor') { $script:hidden++; return }
    # The line goes in the list after the masks above, so the filtered view cannot show a key that the
    # full view masks (plan AC-3.4).
    $script:logLines.Add($line)
    if ($script:logLines.Count -gt 20000) { $script:logLines.RemoveRange(0, 10000) }
    if (-not (Test-LogLineShown $line)) { return }
    if ($ui.LogBox.Text.Length -gt 400000) { $ui.LogBox.Text = $ui.LogBox.Text.Substring(200000) }
    $ui.LogBox.AppendText($line + "`r`n")
    $ui.LogBox.ScrollToEnd()
}

# The log filter (plan item 3): a line shows when it holds each word of the filter box, case ignored.
# The words are plain text, not a pattern. An empty box shows every line.
function Get-LogFilterWords { return @("$($ui.LogFilterBox.Text)".Trim() -split '\s+' | Where-Object { $_ }) }
function Test-LogLineShown([string]$line, [string[]]$words = (Get-LogFilterWords)) {
    foreach ($w in $words) { if ($line.IndexOf($w, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) { return $false } }
    return $true
}

# draws the log box again from the kept lines, after a change of the filter
function Show-LogLines {
    $words = Get-LogFilterWords
    $sb = [System.Text.StringBuilder]::new()
    foreach ($l in $script:logLines) { if (Test-LogLineShown $l $words) { [void]$sb.Append($l).Append("`r`n") } }
    $t = $sb.ToString()
    # the limit of Add-Log, cut at the start of a line
    if ($t.Length -gt 400000) { $t = $t.Substring($t.IndexOf("`n", $t.Length - 200000) + 1) }
    $ui.LogBox.Text = $t
    $ui.LogBox.ScrollToEnd()
}

function Show-Chat {
    if (-not $script:web) {
        $script:web = [Microsoft.Web.WebView2.Wpf.WebView2]::new()
        $props = [Microsoft.Web.WebView2.Wpf.CoreWebView2CreationProperties]::new()
        $props.UserDataFolder = Join-Path $dataDir 'webview'
        $script:web.CreationProperties = $props
        $script:web.DefaultBackgroundColor = [System.Drawing.Color]::FromArgb(20, 20, 20)
        $script:web.Add_CoreWebView2InitializationCompleted({
            param($s, $e)
            $script:smokeResult = if ($e.IsSuccess) { 'webview: ok' } else { 'webview: FAILED ' + $e.InitializationException.Message }
        })
        [void]$ui.ChatHost.Children.Add($script:web)
    }
    $script:web.Visibility = 'Visible'
    $ui.ChatHint.Visibility = 'Collapsed'
}

function Open-Chat([string]$url) {
    Show-Chat
    $script:web.Source = [Uri]$url
}

function Hide-Chat {
    Set-ToolsBadge 'Coding tools: not checked' '#2A2F38'
    $ui.ChatHint.Text = 'Start the server to use chat.'
    if ($script:web) { $script:web.Visibility = 'Collapsed' }
    $ui.ChatHint.Visibility = 'Visible'
}

# Secret values must not reach the settings file or the log.
# llama-server reads '_' in an option name as '-', so names are compared the same way.
$script:secretOptions = '--api-key', '--hf-token', '-hft'

function Test-SecretOption([string]$token) {
    $name = ($token.Trim('"', "'") -split '=', 2)[0].Trim('"', "'").Replace('_', '-').ToLowerInvariant()
    return $name -in $script:secretOptions
}

# $Mode 'mask' keeps the option and shows *** for its value, 'remove' drops both
function Edit-Secrets([string]$text, [string]$Mode) {
    $out = [System.Collections.Generic.List[string]]::new()
    $skipNext = $false
    foreach ($t in ($text.Trim() -split '\s+' | Where-Object { $_ })) {
        if ($skipNext) { $skipNext = $false; if ($Mode -eq 'mask') { $out.Add('***') }; continue }
        if (Test-SecretOption $t) {
            if ($t.Contains('=')) { if ($Mode -eq 'mask') { $out.Add(($t -split '=', 2)[0] + '=***') } }
            else { $skipNext = $true; if ($Mode -eq 'mask') { $out.Add($t) } }
            continue
        }
        $out.Add($t)
    }
    return ($out -join ' ')
}
# the secret values in a list of arguments, so they can be masked wherever they show up
function Get-SecretValues($list) {
    $list = @($list)
    for ($i = 0; $i -lt $list.Count; $i++) {
        if (-not (Test-SecretOption $list[$i])) { continue }
        if ($list[$i].Contains('=')) { ($list[$i] -split '=', 2)[1].Trim('"') }
        elseif ($i + 1 -lt $list.Count) { $list[$i + 1].Trim('"') }
    }
}
# The extra options as they can go into a file. With a key or token in them, nothing is kept:
# a quoted key can span several words, so a removal word by word could leave a part of it.
function Get-ExtraForFile([string]$text) { if (Test-HasSecret $text) { return '' } else { return $text.Trim() } }
function Hide-ApiKey([string]$text) { return Edit-Secrets $text 'mask' }
function Remove-ApiKey([string]$text) { return Edit-Secrets $text 'remove' }
function Test-HasSecret([string]$text) { return [bool]@($text.Trim() -split '\s+' | Where-Object { $_ -and (Test-SecretOption $_) }).Count }

# 'release' = the newest release tag (vX.Y.Z). 'dev' = the newest commit of the default branch;
# that code changes each day and names itself "-dev".
function Get-Channel { if ($ui.ChannelBox.SelectedIndex -eq 1) { return 'dev' } else { return 'release' } }

# While the box holds a key or token, the file keeps the extra options it had before, so the
# other options are not lost at the next start. The log says this one time.
$script:savedExtra = ''
$script:extraNoteShown = $false
function Get-ExtraToSave {
    if (Test-HasSecret $ui.ExtraBox.Text) {
        if (-not $script:extraNoteShown) {
            $script:extraNoteShown = $true
            Add-Log 'The extra options hold a key or token, so they are not saved. The settings file keeps the extra options from before.'
        }
        # whatever was kept from before, a text with a key in it never goes to the file
        if (Test-HasSecret $script:savedExtra) { $script:savedExtra = '' }
        return $script:savedExtra
    }
    $script:extraNoteShown = $false
    $script:savedExtra = $ui.ExtraBox.Text.Trim()
    return $script:savedExtra
}

# ---- Settings for each model (plan item 2; decision of 2026-12-09: Forge shows them, Bryan presses Use) ----
# A start that reached Ready keeps the values of the Performance page that the model ran with. When that
# model is selected again and the boxes differ, the command line card offers them; only Use puts them in the
# boxes. Never the extra options or the key: only these values, and only values that look like values when
# they are read back.
$script:modelSettings = @{}
$script:modelSetFields = 'Ctx', 'Ngl', 'Moe', 'Threads', 'UBatch', 'Fa', 'CacheTypeK', 'CacheTypeV', 'FitTarget'
# what a load of the model took, in MiB: no box shows these, Use puts them in none, and they make no offer
# CommitByMode: the commit memory of the last load in each load mode, as one text "none=26624;mmap=11878" (a text,
# so the copy of Save-StartSnapshot and ConvertTo-Json keep it whole). settings.json of 2026-12-10 had CommitMiB with
# CommitMode: Read-ModelSettings reads it as the number of that mode and does not write the two names again.
$script:modelMemFields = 'TestGpuMiB', 'CommitByMode'
# the load modes of llama-server, and "default" for a start with none on its command line
$script:loadModeWords = 'default', 'none', 'mmap', 'mlock', 'mmap+mlock', 'dio'
# The pairs of a CommitByMode text: a mode of $script:loadModeWords and a number of 1 to 7 digits over 0; the
# others are dropped. The last pair of a mode wins.
function Get-CommitPairs([string]$text) {
    $d = @{}
    foreach ($pair in ($text -split ';')) {
        $k = $pair.IndexOf('=')
        if ($k -le 0) { continue }
        $m = $pair.Substring(0, $k); $n = $pair.Substring($k + 1)
        if ($m -cin $script:loadModeWords -and $n -match '^\d{1,7}$' -and [long]$n -gt 0) { $d[$m] = $n }
    }
    return $d
}
# the text of the pairs, in the order of $script:loadModeWords
function Format-CommitPairs($d) {
    return (@($script:loadModeWords | Where-Object { $d.ContainsKey($_) } | ForEach-Object { "$_=$($d[$_])" }) -join ';')
}
# the values that llama-server takes for --load-mode (b13039); "auto" is its default
$script:serverLoadModes = 'auto', 'none', 'mmap', 'mlock', 'mmap+mlock', 'dio'
# The load mode of a start: the one that its command line gets (section 7 of the brief, rule 2). The gate and the
# record of a start both ask this one function, when the start takes its arguments. When the extra options name a
# load mode, Get-TuneArgs does not pass the box. llama-server (b13039) takes no "--name=value", reads each word
# strictly, and its one option with two values takes two numbers. So in a load that reaches Ready, a separate
# --load-mode (or --load_mode, -lm) with a mode word after it is the option, and the last one wins; any other is the
# value of another option (an alias named "--load-mode") and sets nothing. With none on the command line, Start
# gets the mode of LLAMA_ARG_LOAD_MODE, as Start passes the environment of Forge to the server; else the mode is
# "default" (auto).
# $SpeedTest: the loads of the speed test. They run in the mode that the controls of Forge give the next Start
# (Start-SpeedTest puts it on their command line, as they get no extra options), and they get no LLAMA_ARG_* names
# (Get-TestEnv).
function Get-LaunchLoadMode([switch]$SpeedTest) {
    $extra = [string]$ui.ExtraBox.Text
    $mode = ''
    if ($extra -match '(^|\s)(--load[-_]mode|-lm)(\s|=|$)') {
        $l = @($extra.Trim() -split '\s+')
        for ($i = 0; $i + 1 -lt $l.Count; $i++) {
            if ($l[$i] -cmatch '^(--load[-_]mode|-lm)$' -and $l[$i + 1] -cin $script:serverLoadModes) { $mode = $l[$i + 1] }
        }
    } else {
        $d = $script:tune | Where-Object { $_.Name -eq 'LoadMode' }
        $t = Get-TuneText $d
        if ($t -and $d.Map.ContainsKey($t)) { $mode = [string]$d.Map[$t] }
    }
    if (-not $mode -and -not $SpeedTest -and [string]$env:LLAMA_ARG_LOAD_MODE -cin $script:serverLoadModes) { $mode = [string]$env:LLAMA_ARG_LOAD_MODE }
    return $(if (-not $mode -or $mode -ceq 'auto') { 'default' } else { $mode })
}
function Get-ModelSettingsNow {
    $k = $ui['T_CacheTypeK']; $v = $ui['T_CacheTypeV']
    return [pscustomobject]@{ Ctx = $ui.CtxBox.Text.Trim(); Ngl = $ui.NglBox.Text.Trim(); Moe = $ui.MoeBox.Text.Trim(); Threads = $ui.ThreadsBox.Text.Trim()
        UBatch = ([string]$ui['T_UBatch'].Text).Trim(); Fa = [string][bool]$ui.FaChk.IsChecked; FitTarget = ([string]$ui['T_FitTarget'].Text).Trim()
        CacheTypeK = $(if ($k.SelectedIndex -gt 0) { [string]$k.SelectedItem.Content } else { '' }); CacheTypeV = $(if ($v.SelectedIndex -gt 0) { [string]$v.SelectedItem.Content } else { '' })
        Saved = (Get-Date).ToUniversalTime().ToString('o') }
}
# a whole number can have a minus sign (-1 in the layers or the threads box)
function Test-ModelSetValue([string]$v) { return $v -match '^(-?\d{1,7}|auto|all|True|False|f16|q8_0|q4_0|)$' }
# the saved settings of the models from settings.json: at most 50, each with only the known values
function Read-ModelSettings($obj) {
    $out = @{}
    if (-not $obj) { return $out }
    foreach ($pr in @($obj.PSObject.Properties | Select-Object -First 50)) {
        $o = [ordered]@{}; $ok = $true
        foreach ($f in $script:modelSetFields) { $v = [string]$pr.Value.$f; if (-not (Test-ModelSetValue $v)) { $ok = $false }; $o[$f] = $v }
        # a number is digits; CommitByMode keeps the whole pairs. A record of 2026-12-10 (CommitMiB with CommitMode)
        # gives the number of that mode; a number with no mode matches no start.
        $v = [string]$pr.Value.TestGpuMiB; $o['TestGpuMiB'] = if ($v -match '^\d{1,7}$') { $v } else { '' }
        $c = if ($pr.Value.PSObject.Properties['CommitByMode']) { [string]$pr.Value.CommitByMode } else { "$([string]$pr.Value.CommitMode)=$([string]$pr.Value.CommitMiB)" }
        $o['CommitByMode'] = Format-CommitPairs (Get-CommitPairs $c)
        # ConvertFrom-Json gives a time for such a text: write it back in the one form, so the oldest record is found
        $sv = $pr.Value.Saved
        $o['Saved'] = if ($sv -is [datetime]) { $sv.ToUniversalTime().ToString('o') } else { [string]$sv }
        if ($ok) { $out[[string]$pr.Name] = [pscustomobject]$o }
    }
    return $out
}
function Format-ModelSettings($m) {
    $parts = @()
    foreach ($pair in @(@('Ctx', '-c'), @('Ngl', '-ngl'), @('Moe', '--n-cpu-moe'), @('Threads', '-t'), @('UBatch', '-ub'), @('CacheTypeK', '-ctk'), @('CacheTypeV', '-ctv'), @('FitTarget', '--fit-target'))) { if ([string]$m.($pair[0])) { $parts += "$($pair[1]) $($m.($pair[0]))" } }
    if ([string]$m.Fa -eq 'True') { $parts += '-fa on' }
    return ($parts -join ' ')
}
# Start keeps the values that it launches with, and writes nothing (Codex review F7): a start can still be
# refused, or fail to load. The record changes only when the server of this window reaches Ready
# (Save-StartSnapshot, from Update-Status); an adopted server writes none.
$script:startSnapshot = $null
# the values of a start, and its load mode, which goes with the commit memory of the record
function Get-StartSnapshot {
    $path = [string]$ui.ModelBox.SelectedItem.Path
    if (-not $path) { return $null }
    return [pscustomobject]@{ Path = $path; Values = (Get-ModelSettingsNow); Mode = (Get-LaunchLoadMode) }
}
function Save-StartSnapshot {
    $snap = $script:startSnapshot; $script:startSnapshot = $null
    if (-not $snap) { return }
    # the memory of the load: the private memory of the server at Ready was the commit memory that the load took,
    # within 0.4 GB (section 7 of the brief, 2026-12-10). A reading that fails keeps the number of before.
    $old = if ($script:modelSettings.ContainsKey([string]$snap.Path)) { $script:modelSettings[[string]$snap.Path] } else { $null }
    foreach ($f in $script:modelMemFields) { $snap.Values | Add-Member -NotePropertyName $f -NotePropertyValue $(if ($old) { [string]$old.$f } else { '' }) -Force }
    $commit = Get-ServerCommitMiB
    # the number of the mode of this start; the numbers of the other modes stay as they were
    if ($commit -gt 0) { $d = Get-CommitPairs $snap.Values.CommitByMode; $d[[string]$snap.Mode] = [string]$commit; $snap.Values.CommitByMode = Format-CommitPairs $d }
    Save-ModelSettingsNow $snap
    try { Save-Settings } catch { }
}
# LC-1.6: at Ready, the GPU memory that the server took (the free GPU memory before the start minus now), on the
# State card and in the record of the start. Under 85 percent of the GPU memory of the set at the speed test
# (TestGpuMiB of the record of the model) the text says that less of the model is on the GPU. No number: no text.
# Get-MemoryFacts reads the free memory of the first NVIDIA card only, and TestGpuMiB is the sum of the buffers of all
# the cards (FitReport). So with more than one card there is no number: no text, and nothing in the record.
function Show-GpuTook {
    $before = if ($script:startFacts) { [long]$script:startFacts.GpuFreeMiB } else { [long]-1 }
    $nowFacts = Get-MemoryFacts
    $now = [long]$nowFacts.GpuFreeMiB
    # a reading before that failed (-1) gives a number under 0, and so no text
    $took = if ($now -ge 0 -and $nowFacts.GpuCount -eq 1) { $before - $now } else { [long]-1 }
    $test = [long]-1
    if ($script:loadModel -and $script:modelSettings.ContainsKey([string]$script:loadModel)) {
        $v = [string]$script:modelSettings[[string]$script:loadModel].TestGpuMiB
        if ($v -match '^\d{1,9}$') { $test = [long]$v }
    }
    $text = [LaunchCheck]::GpuTook($took, $test)
    if ($script:lastLaunch -and $took -ge 0) { $script:lastLaunch.GpuTookMiB = $took }
    if ($text) { $ui.GpuTookText.Text = $text; $ui.GpuTookText.Visibility = 'Visible' }
    else { $ui.GpuTookText.Text = ''; $ui.GpuTookText.Visibility = 'Collapsed' }
}
# the private memory of the server of this window in MiB, or -1
function Get-ServerCommitMiB {
    try { $p = $script:runner.P; $p.Refresh(); return [long][Math]::Floor([double]$p.PrivateMemorySize64 / 1MB) } catch { return [long]-1 }
}
# The commit memory before a start (LC-3.3): a warning, one question, the last one. True when the start goes on.
# The largest programs are read only when there is a warning. The record of the model gives the number of its
# last load with the load mode of this start (Get-LaunchLoadMode); with none, the floor decides.
function Confirm-LaunchMemory([string]$For) {
    $f = [LaunchFacts]::new(); $f.For = $For
    $f.Memory = Get-MemoryFacts
    $path = [string]$ui.ModelBox.SelectedItem.Path
    $f.LastLoadCommits = if ($path -and $script:modelSettings.ContainsKey($path)) { [string]$script:modelSettings[$path].CommitByMode } else { '' }
    $f.LoadMode = Get-LaunchLoadMode -SpeedTest:($For -eq 'SpeedTest')
    if (-not @([LaunchCheck]::Evaluate($f, 'memory')).Count) { return $true }
    $f.Memory.LargestPrograms = Get-LargestPrograms
    $w = @([LaunchCheck]::Evaluate($f, 'memory'))[0]
    $text = Protect-LogText ($w.Lines -join ' ')
    if (Confirm-User "$text Start anyway?" 'Forge') {
        if ($For -eq 'Start') { Add-Log "Forge: $text" }
        $script:launchProblems = @($w.Lines[0])
        return $true
    }
    $no = 'Not started: the commit memory of Windows is low.'
    if ($For -eq 'Start') { Add-Log $no } else { $ui.SpeedTestText.Text = $no }
    return $false
}
# the record of one model (at most 50 models, the oldest goes)
function Save-ModelSettingsNow($snap) {
    if (-not $snap -or -not $snap.Path) { return }
    $script:modelSettings[[string]$snap.Path] = $snap.Values
    while ($script:modelSettings.Count -gt 50) { $old = @($script:modelSettings.GetEnumerator() | Sort-Object { [string]$_.Value.Saved } | Select-Object -First 1)[0].Key; $script:modelSettings.Remove($old) }
    Update-ModelSettingsOffer
}
function Update-ModelSettingsOffer {
    $path = [string]$ui.ModelBox.SelectedItem.Path
    $saved = if ($path -and $script:modelSettings.ContainsKey($path)) { $script:modelSettings[$path] } else { $null }
    $differs = [bool]($saved -and ((Format-ModelSettings $saved) -cne (Format-ModelSettings (Get-ModelSettingsNow))))
    $ui.ModelSetPanel.Visibility = if ($differs) { 'Visible' } else { 'Collapsed' }
    if ($differs) { $ui.ModelSetText.Text = "This model ran with: $(Format-ModelSettings $saved). Use them, or keep the boxes as they are." }
}
function Use-ModelSettings {
    $path = [string]$ui.ModelBox.SelectedItem.Path
    if (-not $path -or -not $script:modelSettings.ContainsKey($path)) { return }
    $m = $script:modelSettings[$path]
    $ui.CtxBox.Text = [string]$m.Ctx; $ui.NglBox.Text = [string]$m.Ngl; $ui.MoeBox.Text = [string]$m.Moe; $ui.ThreadsBox.Text = [string]$m.Threads; $ui['T_UBatch'].Text = [string]$m.UBatch; $ui['T_FitTarget'].Text = [string]$m.FitTarget
    $ui.FaChk.IsChecked = ([string]$m.Fa -eq 'True')
    foreach ($pair in @(@('T_CacheTypeK', [string]$m.CacheTypeK), @('T_CacheTypeV', [string]$m.CacheTypeV))) { $c = $ui[$pair[0]]; $c.SelectedIndex = 0; for ($i = 1; $i -lt $c.Items.Count; $i++) { if ([string]$c.Items[$i].Content -eq $pair[1]) { $c.SelectedIndex = $i } } }
    Update-CommandLine
    Add-Log "The settings that this model ran with are in the boxes: $(Format-ModelSettings $m)."
}

function Save-Settings {
    if (Test-UserFileBlocked $settingsFile) { return }     # a test run does not write the file of the user
    Get-SettingsJson | Set-Content -Path $settingsFile -Encoding utf8
}
# the text of settings.json (a check reads it back: a test run writes no file)
function Get-SettingsJson {
    @{
        Model = $ui.ModelBox.SelectedItem.Path; Moe = $ui.MoeBox.Text; Ctx = $ui.CtxBox.Text; Ngl = $ui.NglBox.Text
        Threads = $ui.ThreadsBox.Text; Port = $ui.PortBox.Text; Extra = (Get-ExtraToSave)
        Vision = [bool]$ui.VisionChk.IsChecked; Fa = [bool]$ui.FaChk.IsChecked; Tools = [bool]$ui.ToolsChk.IsChecked; Mtp = [bool]$ui.MtpChk.IsChecked; Key = [bool]$ui.KeyChk.IsChecked
        RepoDir = $script:RepoDir; CheckAtStart = [bool]$ui.CheckStartChk.IsChecked; LastCheck = $script:lastCheck
        Channel = (Get-Channel); LoadTimes = $script:loadTimes; PerModel = $script:modelSettings; LoadModeSet = $true; Tune = (Get-TuneValues); Profile = [string]$ui.ProfileBox.SelectedItem; Advanced = [bool]$ui.AdvChk.IsChecked
    } | ConvertTo-Json
}

function Restore-Settings {
    if (-not (Test-Path $settingsFile)) { return }
    try {
        $s = Get-Content $settingsFile -Raw | ConvertFrom-Json
        $ui.MoeBox.Text = $s.Moe; $ui.CtxBox.Text = $s.Ctx; $ui.NglBox.Text = $s.Ngl
        $ui.ThreadsBox.Text = $s.Threads; $ui.PortBox.Text = $s.Port; $ui.ExtraBox.Text = $s.Extra
        # an older or hand-changed file can hold a key in its extra options: do not keep it to write back
        $script:savedExtra = if (Test-HasSecret ([string]$s.Extra)) { '' } else { [string]$s.Extra }
        $ui.VisionChk.IsChecked = $s.Vision; $ui.FaChk.IsChecked = $s.Fa; $ui.ToolsChk.IsChecked = $s.Tools; $ui.MtpChk.IsChecked = $s.Mtp
        $ui.KeyChk.IsChecked = [bool]$s.Key
        if ($null -ne $s.CheckAtStart) { $ui.CheckStartChk.IsChecked = [bool]$s.CheckAtStart }
        $script:lastCheck = [string]$s.LastCheck
        $ui.ChannelBox.SelectedIndex = if ($s.Channel -eq 'dev') { 1 } else { 0 }
        # seconds only, and only for a few models: nothing else from the file is used
        if ($s.LoadTimes) { foreach ($pr in @($s.LoadTimes.PSObject.Properties | Select-Object -First 50)) { $v = 0.0; if ([double]::TryParse([string]$pr.Value, [ref]$v) -and $v -ge 1 -and $v -lt 86400) { $script:loadTimes[[string]$pr.Name] = $v } } }
        Set-TuneValues $s.Tune
        $script:modelSettings = Read-ModelSettings $s.PerModel
        $script:loadModeSet = [bool]$s.LoadModeSet
        $ui.AdvChk.IsChecked = [bool]$s.Advanced
        $script:savedProfile = [string]$s.Profile
        $match = $ui.ModelBox.Items | Where-Object { $_.Path -eq $s.Model } | Select-Object -First 1
        if ($match) { $ui.ModelBox.SelectedItem = $match }
        # the saved settings of the models came after the boxes and the model: draw the offer again
        Update-ModelSettingsOffer
    } catch { }
}

# The model box keeps the model that was selected, when it is still there: a download or a new
# folder must not change the model of the next Start without a word.
# $signature: what Sync-Models read just before; each read keeps it, so Sync-Models sees the next change
function Update-Models($signature = $null) {
    $sig = if ($signature -is [string]) { $signature } else { Get-ModelsSignature $ModelsDir }
    # the folder is read before the box changes: a read that fails keeps the box, and no signature, so the next
    # focus reads again
    try { $found = @(Get-Models $ModelsDir) }
    catch { if ($script:modelsBoxDir -cne [string]$ModelsDir) { $ui.ModelBox.Items.Clear(); $script:modelsBoxDir = [string]$ModelsDir }; throw }
    $keep = [string]$ui.ModelBox.SelectedItem.Path
    $ui.ModelBox.Items.Clear()
    foreach ($m in $found) { [void]$ui.ModelBox.Items.Add($m) }
    $pick = -1
    if ($keep) { for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $keep) { $pick = $i; break } } }
    if ($pick -lt 0 -and $ui.ModelBox.Items.Count -gt 0) { $pick = 0 }
    if ($pick -ge 0) { $ui.ModelBox.SelectedIndex = $pick }
    $script:modelsSignature = $sig
    $script:modelsBoxDir = [string]$ModelsDir
}

# The names, sizes and times of the .gguf files of the folder: a change of the folder changes this text.
function Get-ModelsSignature([string]$dir) {
    if (-not $dir -or -not (Test-Path -LiteralPath $dir)) { return '' }
    return (@(Get-ChildItem -LiteralPath $dir -Recurse -Filter *.gguf -File -ErrorAction SilentlyContinue | Sort-Object FullName | ForEach-Object { '{0}|{1}|{2}' -f $_.FullName, $_.Length, $_.LastWriteTimeUtc.Ticks }) -join "`n")
}
# Update-Models for Rescan and the focus of the window: when the selected model is gone, the log names it and the
# model that the box shows now (LC-4.2)
function Update-ModelBox($signature = $null) {
    $before = [string]$ui.ModelBox.SelectedItem.Path
    Update-Models $signature
    if ($before -and [string]$ui.ModelBox.SelectedItem.Path -cne $before -and -not (Test-Path -LiteralPath $before)) {
        Add-Log "The selected model is not in $ModelsDir any more: $before"
        Add-Log $(if ($ui.ModelBox.SelectedItem) { "The box shows $($ui.ModelBox.SelectedItem.Name) now." } else { 'The box shows no model now.' })
    }
}
# When the window gets the focus (LC-4.1, 4.3): the folder is read one time in 5 seconds at most, and not while a
# server loads or runs (the Connect card keeps the name of the model that runs) or other work runs
$script:modelsScanned = [datetime]::MinValue
$script:modelsSignature = ''
$script:modelsBoxDir = ''               # the folder whose models the box shows
function Sync-Models {
    if (((Get-Date) - $script:modelsScanned).TotalSeconds -lt 5) { return }
    if ($script:state -in 'Loading', 'Ready' -or (Test-WorkRuns) -or $script:dl) { return }
    $script:modelsScanned = Get-Date
    $now = Get-ModelsSignature $ModelsDir
    if ($now -ceq $script:modelsSignature) { return }
    Update-ModelBox $now
}
$script:onActivated = { try { Sync-Models } catch { } }

# bin is a mix of two builds (a build failed, and its rollback too): Start, the Setup test and the speed test refuse
$script:restoreRefusal = 'Not started: the last build failed and the old programs could not be put back. Press Build again on the Update tab.'
# The facts of a start for the gate (src\LaunchCheck.cs): the flags of the work, the boxes and the files, read one
# time for one step of a starter. $modelPath: the model that the Setup flow gives to its test.
function Get-LaunchFacts([string]$For, [string]$modelPath = '') {
    $f = [LaunchFacts]::new()
    $f.For = $For
    $f.SpeedTestRuns = [bool]$script:speedTest; $f.SetupTestRuns = [bool]$script:test
    $f.DownloadRuns = [bool]($script:dl -and $script:dl.Backend -ne 'model'); $f.UpdateRuns = [bool]($script:upd -in $script:updBusy)
    $f.WorkRuns = Test-WorkRuns; $f.RestoreNeeded = [bool](Test-RestoreNeeded); $f.ServerRuns = $script:state -in 'Loading', 'Ready'
    $f.RestoreText = $script:restoreRefusal; $f.DamagedText = $script:damagedText
    $f.PortValid = [bool](Get-PortNumber)
    $f.ServerExe = [string]$script:ServerExe
    $f.ProgramThere = [bool]($f.ServerExe -and (Test-Path -LiteralPath $f.ServerExe))
    $f.ProgramWhole = if ($f.ProgramThere) { [bool](Test-ProgramFile $f.ServerExe) } else { $true }
    $f.KeyInOptions = [bool](Test-HasSecret $ui.ExtraBox.Text)
    $f.TuneErrors = [string[]]@((Get-TuneArgs).Errors)
    $f.ModelsDir = [string]$ModelsDir
    $f.ModelGiven = [bool]$modelPath
    if (-not $modelPath -and $ui.ModelBox.SelectedItem) { $modelPath = [string]$ui.ModelBox.SelectedItem.Path }
    $f.ModelSelected = [bool]$modelPath
    $f.ModelPath = $modelPath
    # LC-3.2: each file of the start is on the disk: the model, each part of a split model, and the picture file
    # that the scan found for the selected model when Images is on (Start and the speed test load it)
    $f.ModelThere = $f.ModelSelected -and (Test-Path -LiteralPath $modelPath -PathType Leaf)
    if ($f.ModelThere) { $f.MissingParts = [string[]]@([LaunchCheck]::ModelParts($modelPath) | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Leaf) }) }
    if ($For -ne 'SetupTest' -and -not $f.ModelGiven -and $ui.VisionChk.IsChecked -and $ui.ModelBox.SelectedItem -and $ui.ModelBox.SelectedItem.Mmproj) {
        $f.PictureFile = [string]$ui.ModelBox.SelectedItem.Mmproj
        $f.PictureThere = Test-Path -LiteralPath $f.PictureFile -PathType Leaf
    }
    $f.ContextValid = $ui.CtxBox.Text.Trim() -match '^\d+$'
    return $f
}
# The first refusal of the gate for this step, shown where the starter showed it before: Start in the log and,
# for some, in the state; a test in its status line. True when the start must stop.
function Test-LaunchRefused([string]$For, [string]$Step, [string]$modelPath = '') {
    $p = @([LaunchCheck]::Evaluate((Get-LaunchFacts $For $modelPath), $Step) | Where-Object { $_.Severity -eq [Severity]::Refuse } | Select-Object -First 1)
    if (-not $p.Count) { return $false }
    $p = $p[0]
    switch ($For) {
        'Start' { foreach ($l in $p.Lines) { Add-Log $l }; if ($p.State) { Set-State 'Failed' $p.State } }
        'SetupTest' { $ui.SetupText.Text = $p.Text }
        'SpeedTest' { $ui.SpeedTestText.Text = $p.Text }
    }
    # a file that is gone: the box shows the models folder as it is now
    if ($p.Id -in 'model file', 'model part', 'picture file') { Update-Models }
    return $true
}

function Start-Server {
    $script:launchProblems = @()     # a start that ended early leaves no question for this one
    # the work that runs, the port, the program, a key in the extra options (the command line can repeat it, so the
    # key must come from a file) and the settings: the gate, in the order of before
    if (Test-LaunchRefused 'Start' 'work') { return }
    # A ticked box must never give a server without a key. The key is read into memory one time;
    # that value is what the server gets, so a later change to the file cannot remove it.
    $script:keyRequired = [bool]$ui.KeyChk.IsChecked
    $script:startKey = ''
    if ($script:keyRequired) {
        if (Test-KeyFileEmpty $keyFile) {
            try { New-ApiKey; Add-Log "There was no API key. Created one in $keyFile" } catch { }
        }
        $script:startKey = Get-ApiKey
        if (-not $script:startKey) {
            Add-Log "Not started: an API key is required, and $keyFile holds no usable key. Press New key to replace the file."
            Set-State 'Failed' 'Not started: no API key'
            return
        }
    }
    # The keys the server will use: every line of the key file (the server reads each line as it
    # is, not only the first), and LLAMA_API_KEY from the environment, which the server always
    # reads. One with a control character is refused; the log could not mask it. HF_TOKEN is not
    # checked: a start from a local model file does not use it.
    $problem = ''
    if ($script:keyRequired) { $problem = Get-KeyFileProblem $keyFile }
    if (-not $problem -and $env:LLAMA_API_KEY -and (Test-KeyHasControlChar $env:LLAMA_API_KEY)) { $problem = 'The key in the environment value LLAMA_API_KEY holds a line break or another control character.' }
    if ($problem) {
        Add-Log "Not started: $problem Use a key of normal characters."
        Set-State 'Failed' 'Not started: key not usable'
        return
    }
    if (Test-LaunchRefused 'Start' 'model') { return }
    $a = Remove-UnknownFitTarget (Get-ServerArgs) $ServerExe 'Start'
    Save-Settings
    $script:stopAsked = $false
    $port = [string](Get-PortNumber)
    if ((Get-LlamaHealth $port) -ne 'none') { Add-Log "A llama-server already runs on port $port."; return }
    if (-not (Confirm-LaunchMemory 'Start')) { return }
    $script:external = $false
    $script:activePort = $port
    $script:warnedPort = $false
    $script:speedBlocked = $false
    # --api-key takes a comma-separated list, and the server can print one key at a time.
    # Keys can also come from the environment the server inherits.
    $raw = @(Get-SecretValues $a) + @($env:LLAMA_API_KEY, $env:HF_TOKEN)
    $raw += $script:startKey
    # the key file can hold more than one key; the server uses each line, so each one is masked
    if ($script:keyRequired) { try { $raw += @(Get-Content -LiteralPath $keyFile | Where-Object { $_ -and -not $_.StartsWith('#') }) } catch { } }
    $script:secretValues = @($raw | Where-Object { $_ } | ForEach-Object { $_; $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique | Sort-Object Length -Descending)
    $script:hidden = 0
    # the box and the log show the list of arguments that the server gets
    Show-StartCommand $a
    $script:toolsWarned = [bool](Test-ToolsOn $a)
    if ($script:toolsWarned) { Set-ToolsBadge 'Coding tools are on' '#3D3013' }
    if ($script:toolsWarned) { Add-Log 'Coding tools are on: requests to this server can change files and run commands. Do not give it a public address (tunnel) in this state.' }

    # Unload when idle on a llama.cpp build that /metrics keeps awake: the live numbers are not asked for this start
    $script:statsSleepOld = [bool]((Get-SleepIdleSeconds $a) -and (Test-MetricsKeepAwake $(if ($script:built) { $script:built } else { Get-BuiltVersion })))
    $script:startFacts = Get-MemoryFacts
    $script:loadLog.Reset()
    # the path is read as it is, as the Setup test and the speed test read it: "[" and "]" in a -Path are a pattern
    $exe = (Resolve-Path -LiteralPath $ServerExe).Path
    $runner.Start($exe, [string[]]$a, (Split-Path $exe), $script:startKey)
    if ($runner.JobError) { Add-Log "Note: this server does not end by itself if Forge is ended by force ($($runner.JobError))." }
    New-LaunchRecord 'Start' (Format-CommandLine -MaskSecrets -Arguments $a) $script:startFacts
    $script:startSnapshot = Get-StartSnapshot
    $script:loadStart = Get-Date
    $script:loadModel = if ($ui.ModelBox.SelectedItem) { [string]$ui.ModelBox.SelectedItem.Path } else { '' }
    $script:loadMarks = 0
    $loadProg.Stop()               # also drops what an earlier load left
    # No key: ask for the progress now; the reader waits until the server answers.
    # With a key: the request is made later, in Update-Status, after this server owns the port.
    $script:feedStarted = $false
    if (-not $script:keyRequired -and $port -match '^\d{1,5}$') { $loadProg.Start("http://127.0.0.1:$port/models/sse"); $script:feedStarted = $true }
    Set-State 'Loading' 'Loading model...'
    Update-LoadBar
}

function Stop-Server {
    $script:stopAsked = $true
    Set-LaunchResult 'Start' 'stopped'
    if ($script:external) {
        # end only the process pinned at adoption, if it is still the same one
        $p = if ($script:adopted) { Get-Process -Id $script:adopted.Id -ErrorAction SilentlyContinue }
        if (-not $p -or $p.ProcessName -ne 'llama-server' -or $p.StartTime -ne $script:adopted.StartTime) {
            Add-Log "The server on port $($script:activePort) is not a process this window can stop. Stop it where it was started."
            $script:stopAsked = $false
            return
        }
        $answer = [Windows.MessageBox]::Show($win, "This server was not started from this window.`n`nStop llama-server (process $($p.Id)) on port $($script:activePort)?", 'Stop server', 'YesNo', 'Warning')
        if ($answer -ne 'Yes') { $script:stopAsked = $false; return }
        # only this one process: what an outside server started is not ours to end
        Add-Log "Stopping llama-server (process $($p.Id))"
        $p.Kill()
        $script:external = $false
        $script:adopted = $null
    }
    $runner.Stop()
    Hide-Chat
    Set-State 'Stopped' 'Stopped'
    $ui.SpeedText.Text = 'Speed: -'
}

# ---- the live numbers of the server (plan item 3) ----
# Forge asks /metrics and /slots only of the server that this window started: the same process (id and start
# time) holds the server side of the connection (plan AC-3.1). The key goes with them when that server needs
# one (Bryan, 2026-12-09: "Yes, only to the server that this window started"). The lookup of the owner of a
# connection takes about 0.4 s, so the checked connection is kept for the next requests; the server ends it
# after 100 requests or 5 s with no request, and a new checked connection is made then. Since build 10519
# (947fd9bb2), /metrics neither wakes a sleeping server (--sleep-idle-seconds, Unload when idle) nor counts as
# work for it, but /slots does both: so /slots is asked only while /metrics shows a request in work. Builds 7492
# to 10518 woke the server for /metrics too: with Unload when idle on such a build, nothing is asked
# (Test-MetricsKeepAwake). While the server is not Ready, nothing is asked (AC-3.5).
function Test-MonitorOwn { return [bool]($script:state -eq 'Ready' -and -not $script:external -and $script:activePort -and $runner.Running) }
function Get-MonitorKey { if ($script:keyRequired) { return $script:startKey } else { return '' } }
# Old: a round had no answer, so the numbers shown are those of the answer before, until the next answer
function New-LiveNumbers { return [pscustomobject]@{ Gen = $null; Prompt = $null; Slots = $null; Note = ''; SlotsNote = ''; RamUsed = $null; RamTotal = $null; Old = $false } }

# The seconds of Unload when idle in a list of server arguments ("--sleep-idle-seconds N" or "=N"; the last one
# counts, as for the server), else 0.
function Get-SleepIdleSeconds([string[]]$arguments) {
    $last = 0
    for ($i = 0; $i -lt $arguments.Count; $i++) {
        $t = [string]$arguments[$i]; $v = $null
        if ($t -ceq '--sleep-idle-seconds' -and $i + 1 -lt $arguments.Count) { $v = [string]$arguments[$i + 1] }
        elseif ($t.StartsWith('--sleep-idle-seconds=', [System.StringComparison]::Ordinal)) { $v = $t.Substring(21) }
        $n = 0
        if ($null -ne $v -and [int]::TryParse($v, [ref]$n)) { $last = $n }
    }
    return [Math]::Max(0, $last)
}

# llama.cpp builds 7492 to 10518 woke a sleeping server for /metrics and counted that as work (947fd9bb2, build
# 10519, changed it): with Unload when idle, a request each 3 s would keep the model loaded.
function Test-MetricsKeepAwake($ver) {
    $b = 0
    if (-not $ver -or -not [int]::TryParse([string]$ver.Build, [ref]$b)) { return $false }
    return ($b -ge 7492 -and $b -lt 10519)
}

function Stop-Stats {
    if ($script:stats) { try { $script:stats.Dispose() } catch { } }
    $script:stats = $null
    $script:statsRound = $null
}

# no client, no request, no numbers: the server is not Ready, or it starts again
function Stop-Monitor {
    Stop-Stats
    $script:live = $null
    $script:statsNext = 0
    $script:slotsOff = $false
}

# One value of /metrics: lines "llamacpp:<name> <value>". $null when the line is not there.
function Get-MetricValue([string]$text, [string]$name) {
    if ($text -cmatch "(?m)^llamacpp:$([regex]::Escape($name))[ \t]+(\S+)[ \t]*\r?$") {
        $v = 0.0
        if ([double]::TryParse($Matches[1], [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$v)) { return $v }
    }
    return $null
}

# The two speeds are gauges of the server over the time since the last request for /metrics, so they are 0
# after a time with no work. requests_processing and requests_deferred tell if a request is in work.
function Read-ServerMetrics([string]$text) {
    $gen = Get-MetricValue $text 'predicted_tokens_seconds'
    $pr = Get-MetricValue $text 'prompt_tokens_seconds'
    if ($null -eq $gen -and $null -eq $pr) { return $null }
    return [pscustomobject]@{ Gen = [double]$gen; Prompt = [double]$pr; Busy = [int](Get-MetricValue $text 'requests_processing'); Deferred = [int](Get-MetricValue $text 'requests_deferred') }
}

# /slots: one entry for each slot. A slot is busy while is_processing is true; n_prompt_tokens is what its
# context holds now (the prompt and the tokens made so far), n_ctx the size of its context. Older builds lack
# some fields: a missing number stays unknown ($null), not 0. The body can hold the text of the prompts
# (LLAMA_SERVER_SLOTS_DEBUG), so it is never shown or logged.
function Read-ServerSlots([string]$json) {
    try {
        $all = @($json | ConvertFrom-Json -ErrorAction Stop)
        if (-not $all.Count -or @($all | Where-Object { $_ -isnot [pscustomobject] }).Count) { return $null }
        $num = { param($o, [string]$n) $v = $o.$n; if ($v -is [long] -or $v -is [int] -or $v -is [double]) { [long]$v } else { $null } }
        $busy = @($all | Where-Object { $_.is_processing -eq $true })
        $pick = $null; $most = -1
        foreach ($b in $busy) { $u = & $num $b 'n_prompt_tokens'; if ($null -ne $u -and $u -gt $most) { $most = $u; $pick = $b } }
        return [pscustomobject]@{ Busy = $busy.Count; Idle = $all.Count - $busy.Count
            Used = $(if ($pick) { & $num $pick 'n_prompt_tokens' } else { $null }); Ctx = $(if ($pick) { & $num $pick 'n_ctx' } else { $null }) }
    } catch { return $null }
}

function Format-SlotsText($sl) {
    if (-not $sl) { return 'Slots: -' }
    $inv = [Globalization.CultureInfo]::InvariantCulture
    $held = if ($null -ne $sl.Used -and $null -ne $sl.Ctx) { '{0} of {1} tokens' -f ([long]$sl.Used).ToString('N0', $inv), ([long]$sl.Ctx).ToString('N0', $inv) } else { '' }
    if ($sl.Busy -gt 0) {
        $t = "Slots: $($sl.Busy) busy, $($sl.Idle) idle."
        if ($held) { $t += $(if ($sl.Busy -eq 1) { " The busy slot holds $held." } else { " The fullest busy slot holds $held." }) }
        return $t
    }
    if ($held) { return "Slots: all idle. At the last look, a busy slot held $held." }
    return 'Slots: all idle.'
}

# One answer to /metrics. True when /slots is to be asked next: only while a request is in work, because a
# request for /slots wakes a sleeping server and counts as work for it.
function Receive-Metrics([string[]]$res) {
    $code = [int]$res[0]
    $script:live.Old = $false
    if ($code -in 401, 403, 404, 501) {
        # refused (for example a key in the extra options that is not the key of this start): ask no more
        # until the next start
        $script:speedBlocked = $true
        Stop-Stats
        $script:live.Note = "Speed: not shown, the server refused the request (HTTP $code)."
        return $false
    }
    if ($code -ne 200) { $script:live.Note = "Speed: not shown, the server answered HTTP $code."; return $false }
    $m = Read-ServerMetrics $res[1]
    if (-not $m) { $script:live.Note = 'Speed: not shown, the answer of the server holds no speed.'; return $false }
    $script:live.Note = ''
    # 0 means no work since the last request: the speed of the last work stays
    if ($m.Gen -gt 0) { $script:live.Gen = $m.Gen }
    if ($m.Prompt -gt 0) { $script:live.Prompt = $m.Prompt }
    $busy = $m.Busy -gt 0 -or $m.Deferred -gt 0
    if (-not $busy) {
        # no work: /slots is not asked, so a note of a passing answer goes (the note of a refusal stays)
        if (-not $script:slotsOff) { $script:live.SlotsNote = '' }
        $old = $script:live.Slots
        $script:live.Slots = [pscustomobject]@{ Busy = 0; Idle = $(if ($old) { $old.Busy + $old.Idle } else { 0 }); Used = $(if ($old) { $old.Used } else { $null }); Ctx = $(if ($old) { $old.Ctx } else { $null }) }
    }
    return ($busy -and -not $script:slotsOff)
}

# One answer to /slots. A refusal (for example --no-slots) stops the requests for /slots until the next start, as
# for /metrics. Another code (a 503 of a busy moment) shows a note, and the next round asks again.
function Receive-Slots([string[]]$res) {
    $code = [int]$res[0]
    $script:live.Old = $false
    if ($code -in 401, 403, 404, 501) { $script:slotsOff = $true; $script:live.SlotsNote = "Slots: not shown, the server answered HTTP $code (for example, it was started with --no-slots)."; return }
    if ($code -ne 200) { $script:live.SlotsNote = "Slots: not shown now, the server answered HTTP $code. Forge asks again."; return }
    $script:live.SlotsNote = ''
    $sl = Read-ServerSlots $res[1]
    if (-not $sl) { return }
    if ($sl.Busy -eq 0 -and $script:live.Slots) { $sl.Used = $script:live.Slots.Used; $sl.Ctx = $script:live.Slots.Ctx }
    $script:live.Slots = $sl
}

function Update-RamNumbers {
    if (Test-WindowHidden) { return }      # nobody sees the memory while the window is hidden
    try {
        $os = Get-CimInstance Win32_OperatingSystem -Property FreePhysicalMemory, TotalVisibleMemorySize -ErrorAction Stop
        $script:live.RamTotal = [double]$os.TotalVisibleMemorySize / 1MB
        $script:live.RamUsed = ([double]$os.TotalVisibleMemorySize - [double]$os.FreePhysicalMemory) / 1MB
    } catch { }
}

# GPU memory in GB with one decimal: the same text in the card and in the bar, in each language of Windows (G-8)
function Format-GpuGb([double]$mib) { return ($mib / 1024).ToString('N1', [Globalization.CultureInfo]::InvariantCulture) }

# the memory of this computer: it needs no request to the server
function Format-MemoryText($l) {
    $inv = [Globalization.CultureInfo]::InvariantCulture
    $parts = [System.Collections.Generic.List[string]]::new()
    # the format and its values in their own parentheses: in a method call, a comma separates the arguments
    if ($script:gpuMem) { $parts.Add(('GPU {0} / {1} GB' -f (Format-GpuGb $script:gpuMem[0]), (Format-GpuGb $script:gpuMem[1]))) }
    if ($l.RamTotal) { $parts.Add(('RAM {0} / {1} GB' -f ([double]$l.RamUsed).ToString('N0', $inv), ([double]$l.RamTotal).ToString('N0', $inv))) }
    return ($parts -join '   ')
}

function Format-LiveText($l) {
    $inv = [Globalization.CultureInfo]::InvariantCulture
    $parts = [System.Collections.Generic.List[string]]::new()
    if ($l.Note) { $parts.Add($l.Note) } else {
        $parts.Add('Generation ' + $(if ($l.Gen) { ([double]$l.Gen).ToString('N1', $inv) + ' t/s' } else { '-' }))
        $parts.Add('Prompt ' + $(if ($l.Prompt) { ([double]$l.Prompt).ToString('N1', $inv) + ' t/s' } else { '-' }))
    }
    $mem = Format-MemoryText $l
    if ($mem) { $parts.Add($mem) }
    if ($l.Old) { $parts.Add('(old: the server did not answer. Forge asks again in 30 s.)') }
    return ($parts -join '   ')
}

# The card of the Server page and the bar at the bottom show the same numbers.
function Show-Live {
    $hid = if ($script:hidden) { "   |   $($script:hidden) log lines hidden" } else { '' }
    if ($script:state -ne 'Ready') {
        if ([string]$ui.LivePanel.Visibility -ne 'Hidden') { $ui.LivePanel.Visibility = 'Hidden' }
        $ui.SpeedText.Text = "Speed: -$hid"
        return
    }
    $ui.LivePanel.Visibility = 'Visible'
    if ($script:external) {
        $mem = Format-MemoryText $(if ($script:live) { $script:live } else { New-LiveNumbers })
        $ui.LiveText.Text = if ($mem) { $mem } else { ' ' }
        $ui.SlotsText.Text = 'Forge shows the speed and the slots only for a server that it started.'
        $ui.SpeedText.Text = "Speed: not shown for a server that Forge did not start$hid"
        return
    }
    $l = if ($script:live) { $script:live } else { New-LiveNumbers }
    $ui.LiveText.Text = Format-LiveText $l
    $ui.SlotsText.Text = if ($l.SlotsNote) { $l.SlotsNote } else { Format-SlotsText $l.Slots }
    $inv = [Globalization.CultureInfo]::InvariantCulture
    $ui.SpeedText.Text = if ($l.Note) { $l.Note + $hid } elseif ($l.Gen -or $l.Prompt) {
        'Speed: generation {0} t/s, prompt {1} t/s{2}{3}' -f $(if ($l.Gen) { ([double]$l.Gen).ToString('N1', $inv) } else { '-' }), $(if ($l.Prompt) { ([double]$l.Prompt).ToString('N1', $inv) } else { '-' }), $(if ($l.Old) { ' (old)' } else { '' }), $hid
    } else { "Speed: -$hid" }
}

# Each second (Update-Status): reads a round that is complete, else starts the next round each 3 s. A round is
# /metrics, then /slots only while a request is in work.
function Update-Monitor {
    try {
        if (-not (Test-MonitorOwn)) {
            if ($script:stats -or $script:statsRound) { Stop-Stats }
            # a server started outside Forge gets no request, but the memory of this computer is shown
            if ($script:state -eq 'Ready' -and $script:external -and $script:tick -ge $script:statsNext) {
                $script:statsNext = $script:tick + 3
                if (-not $script:live) { $script:live = New-LiveNumbers }
                Update-RamNumbers
            }
            Show-Live
            return
        }
        $r = $script:statsRound
        if ($r) {
            if (-not $r.Task.IsCompleted) { return }
            $script:statsRound = $null
            $res = $r.Task.Result
            if ($res[0] -eq '0') {
                # No answer. The end of the connection is normal (the server ends it after 100 requests): the next
                # round makes a new checked one. Any other failure waits 30 s, so a server that does not answer
                # costs no lookup each 3 s.
                $spent = [bool]($script:stats -and $script:stats.Spent)
                Stop-Stats
                if (-not $spent) {
                    $script:statsNext = $script:tick + 30
                    # the numbers stay, and the card and the bar say that they are old until the next answer
                    if ($script:live) { $script:live.Old = $true }
                }
            } elseif ($r.Kind -eq 'metrics') {
                if ((Receive-Metrics $res) -and $script:stats -and -not $script:stats.Spent) {
                    $script:statsRound = [pscustomobject]@{ Kind = 'slots'; Task = $script:stats.Get("http://127.0.0.1:$($script:activePort)/slots", (Get-MonitorKey)) }
                }
            } else { Receive-Slots $res }
            # the server said that it ends this connection: the next round makes a new checked one
            if ($script:stats -and $script:stats.Spent -and -not $script:statsRound) { Stop-Stats }
            Show-Live
            return
        }
        if ($script:tick -lt $script:statsNext) { return }
        $script:statsNext = $script:tick + 3
        if (-not $script:live) { $script:live = New-LiveNumbers }
        Update-RamNumbers
        if ($script:speedBlocked) { Show-Live; return }
        if ($script:statsSleepOld) {
            $script:live.Note = 'Speed: not asked. On this llama.cpp build (older than 10519) a request for the numbers keeps the model loaded, and Unload when idle is on. Update llama.cpp to see them.'
            Show-Live
            return
        }
        if (-not $script:stats) {
            $sock = Open-CheckedConnection ([int]$script:activePort) ([int]$runner.P.Id) $runner.P.StartTime
            if (-not $sock) {
                $script:live.Note = 'Speed: not asked, the port is not held by the server that this window started. Forge tries again in 30 s.'
                $script:statsNext = $script:tick + 30
                Show-Live
                return
            }
            $script:stats = [LlamaStats]::new($sock)
        }
        $script:statsRound = [pscustomobject]@{ Kind = 'metrics'; Task = $script:stats.Get("http://127.0.0.1:$($script:activePort)/metrics", (Get-MonitorKey)) }
    } catch {
        Stop-Stats; $script:statsNext = $script:tick + 30
        if ($script:live) { $script:live.Old = $true }
    }
}

function Update-Status {
    $line = $null
    while ($runner.Lines.TryDequeue([ref]$line)) { Add-ServerLog $line }
    $script:tick++

    if ($script:state -in 'Stopped', 'Failed') {
        # adopt a llama-server that was started outside this window; a port that is not valid gets no request
        $pn = Get-PortNumber
        if (-not $pn) { return }
        $port = [string]$pn
        $h = Get-LlamaHealth $port
        if ($h -eq 'none') { return }
        $owner = Get-PortOwner $port
        if (-not (Test-IsLlamaServer $port $owner)) { return }
        $script:adopted = if ($owner.Found) { [pscustomobject]@{ Id = $owner.Proc.Id; StartTime = $owner.Proc.StartTime } } else { $null }
        $script:external = $true
        $script:speedBlocked = $false
        # a newly adopted server gets its own tools check, also when it is still loading
        $script:toolsWarned = $false
        $script:keyRequired = $false
        $script:activePort = $port
        $script:stopAsked = $false
        Add-Log "Found a llama-server on port $port that this window did not start. Its log is not shown here."
        if ($h -eq 'ready') {
            Set-State 'Ready' 'Ready (started outside)'
            Show-ToolsWarning $port
            Open-Chat "http://127.0.0.1:$port/"
        } else {
            $script:loadStart = Get-Date
            $script:loadMarks = 0
            if ($port -match '^\d{1,5}$') { $loadProg.Start("http://127.0.0.1:$port/models/sse") }
            Set-State 'Loading' 'Loading model... (started outside)'
        }
        return
    }
    $port = $script:activePort

    if ($script:state -in 'Loading', 'Ready') {
        if (-not $script:external -and -not $runner.Running) {
            if (-not $script:stopAsked) {
                # the last lines can come after the process ended
                try { $runner.WaitOutput(2000) } catch { }
                while ($runner.Lines.TryDequeue([ref]$line)) { Add-ServerLog $line }
                Hide-Chat
                # after Ready the memory facts of the start are old: no cause of memory then (the facts stay)
                $factsNow = if ($script:state -eq 'Loading') { $script:startFacts } else { $null }
                Set-State 'Failed' ("Exited with code {0}" -f $runner.ExitCode)
                $failNow = Get-LoadFailure $script:loadLog $runner.ExitCode $factsNow
                Show-LoadFailure $failNow
                Set-LaunchResult 'Start' 'exited' $runner.ExitCode $failNow
                # the lines gave their cause; the next start keeps its own
                $script:loadLog.Reset()
            }
            return
        }
        # The one request that carries the API key: the loading progress of the server this window
        # started. It is made one time, and only when that server is the owner of the port.
        if ($script:state -eq 'Loading' -and -not $script:external -and $script:keyRequired -and -not $script:feedStarted -and $script:startKey -and $port -match '^\d{1,5}$') {
            if (Test-PortIsOurs $port) {
                $script:feedStarted = $true
                $sock = Open-CheckedConnection ([int]$port) ([int]$runner.P.Id) $runner.P.StartTime
                if ($sock) { $loadProg.Start("http://127.0.0.1:$port/models/sse", $script:startKey, $sock) }
                else { Add-Log 'The loading progress was not asked for: the connection was not to the server started here. The bar shows an estimate.' }
            }
        }
        $h = Get-LlamaHealth $port
        if ($h -eq 'ready' -and $script:state -ne 'Ready') {
            if (-not $script:external -and -not (Test-PortIsOurs $port)) {
                if (-not $script:warnedPort) { Add-Log "Port $port is answered by another process, not the server started here. Check --port and --host in the extra options."; $script:warnedPort = $true }
                return
            }
            if (-not $script:external -and $script:keyRequired) {
                $probe = try { (Get-Text "http://127.0.0.1:$port/v1/models").Code } catch { 0 }
                if ($probe -ne 401) {
                    Add-Log "Stopped: an API key is required, but the server answered a request without one (HTTP $probe)."
                    $script:stopAsked = $true
                    $runner.Stop()
                    Hide-Chat
                    Set-State 'Failed' 'Stopped: key not enforced'
                    return
                }
                Add-Log 'Checked: the server refuses a request without the key. The "Invalid API Key" line above is from this one check.'
            }
            if (-not $script:external -and $script:loadStart -and $script:loadModel) {
                $took = ((Get-Date) - $script:loadStart).TotalSeconds
                if ($took -ge 1 -and $took -lt 86400) { $script:loadTimes[(Get-LoadKey)] = [Math]::Round($took, 1); try { Save-Settings } catch { } }
                Add-Log ("The model was ready after {0:N1} s." -f $took)
            }
            if (-not $script:external) { Save-StartSnapshot }
            if (-not $script:external) { Set-LaunchResult 'Start' 'ready' }
            if (-not $script:external) { Clear-WentBack }
            Set-State 'Ready' $(if ($script:external) { 'Ready (started outside)' } else { 'Ready' })
            if (-not $script:external) { Show-GpuTook }
            Show-ToolsWarning $port
            Open-Chat "http://127.0.0.1:$port/"
        }
        if ($h -eq 'none' -and $script:external) {
            $script:external = $false
            $script:adopted = $null
            Hide-Chat
            Set-State 'Stopped' 'Stopped'
            Add-Log "The outside server on port $port is gone."
            return
        }
        # the live numbers of the Server page (plan item 3): only of the server that this window started
        Update-Monitor
    }
    Update-GpuNumbers
}

$script:nvidiaSmi = (Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue).Source

# ---------------------------------------------------------------------------
# Version check, update, clone and build
# ---------------------------------------------------------------------------

$task = [LlamaProcRunner]::new()                    # git and cmake run here, one step at a time
$script:steps = [System.Collections.Generic.List[object]]::new()
$script:step = $null
$script:taskCancel = $false
$script:onDone = $null
$script:onFail = $null
$script:onCancel = $null
$script:vcEnv = $null
$script:backupMade = $false
# Repository folders whose rollback failed in this session: bin can be a mix there, and Start is
# refused until a build completes. Kept for each folder, so one repository does not change another.
$script:failedDirs = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
# The mark is a file, so a restart of the window does not forget it.
function Get-RestoreMark { if ($script:RepoDir) { return (Join-Path $script:RepoDir 'build-win\restore-needed.txt') } else { return '' } }
# Three signs, any one is enough: the flag of this session, the mark beside bin, the mark inside the copy.
function Test-RestoreNeeded {
    if (-not $script:RepoDir) { return $false }
    if ($script:failedDirs.Contains($script:RepoDir)) { return $true }
    $keep = Join-Path $script:RepoDir 'build-win\bin.before-update\keep-this-copy.txt'
    return [bool]((Test-Path -LiteralPath (Get-RestoreMark)) -or (Test-Path -LiteralPath $keep))
}
function Clear-RestoreMarks {
    if (-not $script:RepoDir) { return }
    [void]$script:failedDirs.Remove($script:RepoDir)
    foreach ($f in (Get-RestoreMark), (Join-Path $script:RepoDir 'build-win\bin.before-update\keep-this-copy.txt'), (Join-Path $script:RepoDir 'build-win\bin\keep-this-copy.txt')) {
        if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force }
    }
}
$script:cancelAfter = $false
$script:built = $null
$script:source = $null
$script:pre = @()
$script:gitExe = (Get-Command git.exe -ErrorAction Ignore).Source

function Add-UpdLog([string]$line) {
    if ($line -match '^\s*([0-9a-fA-F]{64})\s*$') { $script:lastHash = $Matches[1].ToLowerInvariant() }
    if ($script:setupBusy -or $script:setupFollow) {
        # winget draws progress bars with block characters; they are not useful in a log
        if ($line.IndexOf([char]0x2588) -ge 0 -or $line.IndexOf([char]0x2592) -ge 0 -or $line -notmatch '[A-Za-z0-9]') { return }
        if ($ui.SetupLog.Text.Length -gt 100000) { $ui.SetupLog.Text = $ui.SetupLog.Text.Substring(50000) }
        $ui.SetupLog.AppendText($line + "`r`n"); $ui.SetupLog.ScrollToEnd()
    }
    if ($ui.UpdLog.Text.Length -gt 400000) { $ui.UpdLog.Text = $ui.UpdLog.Text.Substring(200000) }
    $ui.UpdLog.AppendText($line + "`r`n")
    $ui.UpdLog.ScrollToEnd()
}

# Yes/No question. A test run has no person to answer, so it gets No.
function Confirm-User([string]$text, [string]$title) {
    if ($SelfTest -or $BuildTest) { Add-UpdLog "question (answered No in a test): $text"; return $false }
    return ([Windows.MessageBox]::Show($win, $text, $title, 'YesNo', 'Question') -eq 'Yes')
}

# Arguments for every git call. Windows git sees mode-bit changes in a clone made by WSL git;
# core.filemode=false turns that check off for the call and leaves the repository config alone.
# core.autocrlf=input keeps the line ends as they are in the repository, so files that an update
# writes look the same to Windows git and to WSL git.
function Get-GitArgs { return @('-C', $script:RepoDir, '-c', 'core.filemode=false', '-c', 'core.autocrlf=input') + $args }

function Invoke-GitText {
    if (-not $script:gitExe -or -not $script:RepoDir) { return @() }
    $a = Get-GitArgs @args
    return @(& $script:gitExe @a 2>$null)
}

# A program file that Forge may start to read its version or its options: a Windows program whose MZ and PE
# headers are there, and whose sections lie inside the file (Codex review F1, RC-1.4). A cut-off or damaged
# file is not started. Not covered: a whole program that misses a DLL (Windows can show an error box then).
function Test-ProgramFile([string]$path) {
    try {
        $fi = [System.IO.FileInfo]::new($path)
        if (-not $fi.Exists -or $fi.Length -lt 512) { return $false }
        $fs = [System.IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
        try {
            $br = [System.IO.BinaryReader]::new($fs)
            if ($br.ReadUInt16() -ne 0x5A4D) { return $false }
            $fs.Position = 0x3C; $pe = [long]$br.ReadInt32()
            if ($pe -lt 64 -or $pe + 24 -gt $fi.Length) { return $false }
            $fs.Position = $pe
            if ($br.ReadUInt32() -ne 0x00004550) { return $false }
            $fs.Position = $pe + 6; $nsec = [int]$br.ReadUInt16()
            $fs.Position = $pe + 20; $opt = [long]$br.ReadUInt16()
            $table = $pe + 24 + $opt
            if ($nsec -lt 1 -or $nsec -gt 96 -or $table + 40 * $nsec -gt $fi.Length) { return $false }
            $end = [long]0
            for ($i = 0; $i -lt $nsec; $i++) {
                $fs.Position = $table + 40 * $i + 16
                $raw = [long]$br.ReadUInt32(); $ptr = [long]$br.ReadUInt32()
                if ($raw -gt 0 -and $ptr + $raw -gt $end) { $end = $ptr + $raw }
            }
            return ($end -le $fi.Length)
        } finally { $fs.Dispose() }
    } catch { return $false }
}
# the start of a program for a version or option read (a check puts a stand-in here)
$script:startProbe = { param($psi) [System.Diagnostics.Process]::Start($psi) }
$script:damagedText = 'The llama-server.exe of this computer is damaged: its headers are cut off. Build again on the Update tab, or download the programs again on the Setup page.'

# what the program says about itself: version, build number, commit
function Get-BuiltVersion {
    if (-not $ServerExe -or -not (Test-Path -LiteralPath $ServerExe)) { return $null }
    if (-not (Test-ProgramFile $ServerExe)) { return $null }
    try {
        $psi = [System.Diagnostics.ProcessStartInfo]::new($ServerExe)
        $psi.ArgumentList.Add('--version')
        $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $p = & $script:startProbe $psi
        $out = $p.StandardOutput.ReadToEndAsync(); $err = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit(20000)) { $p.Kill($true); return $null }
        $text = $out.GetAwaiter().GetResult() + "`n" + $err.GetAwaiter().GetResult()
        if ($text -match 'version:\s*(\S+)\s*\(build\s+(\d+),\s*commit\s+([0-9a-fA-F]+)\)') {
            return [pscustomobject]@{ Version = $Matches[1]; Build = $Matches[2]; Commit = $Matches[3].ToLowerInvariant() }
        }
    } catch { }
    return $null
}

# what the folder holds; reads local data only
function Get-SourceVersion {
    if (-not $script:gitExe -or -not $script:RepoDir) { return $null }
    $head = [string](Invoke-GitText rev-parse HEAD | Select-Object -First 1)
    if (-not $head) { return $null }
    $default = [string](Invoke-GitText symbolic-ref --short refs/remotes/origin/HEAD | Select-Object -First 1)
    $behind = 0; $log = @()
    if ($default) {
        $behind = [int]([string](Invoke-GitText rev-list --count "HEAD..$default" | Select-Object -First 1))
        if ($behind -gt 0) { $log = @(Invoke-GitText log --oneline -n 20 "HEAD..$default") }
    }
    # a release is a tag that is only vX.Y.Z; tags with more text after it are not stable releases
    $release = [string](Invoke-GitText tag -l 'v*' --sort=-v:refname | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } | Select-Object -First 1)
    $relCommit = ''; $relNewer = 0; $relPast = 0; $relLog = @()
    if ($release) {
        $relCommit = ([string](Invoke-GitText rev-parse "$release^{commit}" | Select-Object -First 1)).ToLowerInvariant()
        $relNewer = [int]([string](Invoke-GitText rev-list --count "HEAD..$release" | Select-Object -First 1))
        $relPast = [int]([string](Invoke-GitText rev-list --count "$release..HEAD" | Select-Object -First 1))
        if ($relNewer -gt 0) { $relLog = @(Invoke-GitText log --oneline -n 20 "HEAD..$release") }
    }
    return [pscustomobject]@{
        Release   = $release                                  # newest stable release tag, or ''
        AtRelease = [bool]($release -and $relCommit -eq $head.ToLowerInvariant())
        RelNewer  = $relNewer                                 # commits the release has and the folder does not
        RelPast   = $relPast                                  # commits the folder has after the release
        RelLog    = $relLog
        Head     = $head.ToLowerInvariant()
        Describe = [string](Invoke-GitText describe --tags --match 'v*' | Select-Object -First 1)
        Branch   = [string](Invoke-GitText rev-parse --abbrev-ref HEAD | Select-Object -First 1)
        Default  = $default                                   # origin/master in the official repository
        Origin   = [string](Invoke-GitText config --get remote.origin.url | Select-Object -First 1)
        Dirty    = @(Invoke-GitText status --porcelain -uno)   # tracked files only
        Behind   = $behind
        Log      = $log
    }
}

# The 64-bit Visual Studio variables, read one time. cmake and ninja need them; the 32-bit
# environment makes the CUDA compiler check fail.
function Get-VcEnvironment {
    if ($script:vcEnv) { return $script:vcEnv }
    try {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (-not (Test-Path -LiteralPath $vswhere)) { return $null }
        $vs = [string](& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
        if (-not $vs) { return $null }
        $bat = Join-Path $vs.Trim() 'VC\Auxiliary\Build\vcvars64.bat'
        # the path goes into one cmd line, so it must not hold a character that cmd reads as syntax
        if (-not (Test-Path -LiteralPath $bat) -or $bat -match '["&|<>^%!]') { return $null }
        $psi = [System.Diagnostics.ProcessStartInfo]::new($env:ComSpec)
        $psi.Arguments = '/d /s /c ""' + $bat + '" >nul 2>&1 && set"'
        $psi.RedirectStandardOutput = $true; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $text = $p.StandardOutput.ReadToEnd()
        $p.WaitForExit()
        $table = @{}
        foreach ($line in ($text -split "`r?`n")) {
            $i = $line.IndexOf('=')
            if ($i -gt 0) { $table[$line.Substring(0, $i)] = $line.Substring($i + 1) }
        }
        if ($table['VSCMD_ARG_TGT_ARCH'] -ne 'x64') { return $null }
        $table['__VsPath'] = $vs.Trim()
        $script:vcEnv = $table
        return $table
    } catch { return $null }
}

# full path of a tool: first in the Visual Studio environment, then on the normal PATH
function Find-Tool([string]$name) {
    $paths = @()
    if ($script:vcEnv) { $paths += ($script:vcEnv['Path'] -split ';') }
    $paths += ($env:Path -split ';')
    foreach ($d in $paths) {
        if (-not $d) { continue }
        $f = Join-Path $d $name
        if (Test-Path -LiteralPath $f -PathType Leaf) { return $f }
    }
    return ''
}

# A tool that was installed while Forge runs is not on the PATH that Forge got at its start.
# Read the PATH of the computer and of the user again; keep the entries this process has.
function Update-ProcessPath {
    # an install (a driver, a toolkit) can change the GPUs that llama.cpp sees
    $script:devCache = @{}
    $have = @($env:Path -split ';' | Where-Object { $_ })
    $new = @(([Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')) -split ';' | Where-Object { $_ })
    $add = @($new | Where-Object { $_ -notin $have })
    if ($add.Count) { $env:Path = (($have + $add) -join ';') }
    # an installer also sets these; a build needs them
    foreach ($n in 'VULKAN_SDK', 'CUDA_PATH') {
        $v = [Environment]::GetEnvironmentVariable($n, 'Machine')
        if ($v -and -not [Environment]::GetEnvironmentVariable($n, 'Process')) { [Environment]::SetEnvironmentVariable($n, $v, 'Process') }
    }
    $script:vcEnv = $null
    if (-not $script:gitExe) { $script:gitExe = (Get-Command git.exe -ErrorAction Ignore).Source }
    if (-not $script:nvidiaSmi) { $script:nvidiaSmi = (Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue).Source }
}

function Get-FreeGB([string]$dir) {
    try { return [System.IO.DriveInfo]::new([System.IO.Path]::GetPathRoot($dir)).AvailableFreeSpace / 1GB } catch { return 0 }
}

# The checklist. $for is 'build' or 'clone'. Required = the step cannot run without it.
function Get-Prerequisites([string]$for, [string]$dir) {
    $list = [System.Collections.Generic.List[object]]::new()
    $add = { param($name, $ok, $required, $detail, $fix) $list.Add([pscustomobject]@{ Name = $name; Ok = [bool]$ok; Required = $required; Detail = $detail; Fix = $fix }) }
    & $add 'Git' $script:gitExe $true $script:gitExe 'winget install --id Git.Git -e'
    if ($for -eq 'build') {
        $vc = Get-VcEnvironment
        & $add 'Visual Studio C++ tools, 64-bit' $vc $true $(if ($vc) { $vc['__VsPath'] }) 'Visual Studio Installer: add the workload "Desktop development with C++"'
        $cmake = Find-Tool 'cmake.exe'
        & $add 'CMake' $cmake $true $cmake 'winget install --id Kitware.CMake -e'
        $ninja = Find-Tool 'ninja.exe'
        & $add 'Ninja' $ninja $true $ninja 'winget install --id Ninja-build.Ninja -e'
        $nvcc = Find-Tool 'nvcc.exe'
        & $add 'CUDA toolkit' $nvcc $false $nvcc 'https://developer.nvidia.com/cuda-downloads (without it: a CPU-only build)'
        $drv = if ($script:nvidiaSmi) { try { [string](& $script:nvidiaSmi '--query-gpu=driver_version' '--format=csv,noheader' | Select-Object -First 1) } catch { '' } } else { '' }
        & $add 'NVIDIA driver' $drv $false "driver $drv" 'https://www.nvidia.com/drivers'
    }
    $need = if ($for -eq 'clone') { 3 } else { 2 }
    $free = Get-FreeGB $dir
    & $add 'Free disk space' ($free -ge $need) $true ('{0:N1} GB free, {1} GB necessary' -f $free, $need) 'Make space on the drive'
    return $list
}

function Show-Prerequisites($list) {
    $script:pre = @($list)
    $lines = foreach ($x in $script:pre) {
        $mark = if ($x.Ok) { 'found  ' } elseif ($x.Required) { 'MISSING' } else { 'note   ' }
        '{0}  {1}: {2}' -f $mark, $x.Name, $(if ($x.Ok) { $x.Detail } else { $x.Fix })
    }
    $ui.PreBox.Text = ($lines -join "`r`n")
}

# programs that run from the build folder; Windows locks their files, so a build would fail
function Get-BuildFolderUsers {
    if (-not $script:RepoDir) { return @() }
    $bin = (Join-Path $script:RepoDir 'build-win\bin') + '\'
    # the path of a live process is read one time: a process that ends between two reads gives null at the second,
    # and a method call on it threw. Path is a property of the type data: a process that ended gives null there, it
    # does not throw (PowerShell gives null for a getter that fails), and counts as no user.
    return @(Get-Process | Where-Object { $path = $_.Path; $path -and $path.StartsWith($bin, [System.StringComparison]::OrdinalIgnoreCase) })
}

function Set-Upd([string]$state, [string]$text) {
    $script:upd = $state
    $ui.UpdText.Text = $text
    $color = switch ($state) { 'current' { '#173A2B' } 'behind' { '#3D3013' } 'stale' { '#3D3013' } 'failed' { '#421C19' } 'none' { '#421C19' } default { '#2A2F38' } }
    $ui.UpdPill.Background = [Windows.Media.BrushConverter]::new().ConvertFromString($color)
    $busy = $state -in $script:updBusy
    $ui.UpdBtn.Content = switch ($state) { 'none' { 'Clone' } 'stale' { 'Build' } 'failed' { 'Build again' } default { 'Update and build' } }
    $ui.UpdBtn.IsEnabled = $state -in 'none', 'behind', 'stale', 'failed'
    $ui.CheckBtn.IsEnabled = (-not $busy) -and $state -ne 'none'
    $ui.CancelBtn.IsEnabled = $busy
    $ui.BrowseBtn.IsEnabled = -not $busy
    $ui.RepoBox.IsReadOnly = $state -ne 'none'
    if (-not $busy) { $ui.UpdProgress.Value = 0 }
}

# Read the built and the source version again and set the state from them. No network.
function Update-Versions {
    if (-not $script:RepoDir) {
        $script:built = $null; $script:source = $null
        foreach ($n in 'OriginText', 'BuiltText', 'SourceText', 'RemoteText') { $ui[$n].Text = '-' }
        $ui.OriginText.Text = $repoUrl
        if (-not $ui.RepoBox.Text) { $ui.RepoBox.Text = 'C:\llama.cpp' }
        Set-ServerExe
        $ready = Get-BuiltVersion
        $ui.VerText.Text = if ($ready) { "llama.cpp: $($ready.Version) build $($ready.Build) (ready programs)" } else { 'llama.cpp: not found' }
        $ui.BuiltText.Text = if ($ready) { '{0} | build {1} | ready programs from a release' -f $ready.Version, $ready.Build } else { '-' }
        $ui.CommitsBox.Text = ''
        Set-Upd 'none' $(if ($ready) { 'Ready programs are in use. To build your own, clone llama.cpp.' } else { 'No llama.cpp folder. Clone it, or Browse to one that exists.' })
        if ($script:repoError) { Add-UpdLog $script:repoError; $script:repoError = '' }
        return
    }
    $ui.RepoBox.Text = $script:RepoDir
    Set-ServerExe
    $script:built = Get-BuiltVersion
    $script:source = Get-SourceVersion
    $b = $script:built; $s = $script:source
    $ui.BuiltText.Text = if ($b) { '{0} | build {1} | commit {2}' -f $b.Version, $b.Build, $b.Commit } else { 'no build yet' }
    if (-not $s) {
        $ui.SourceText.Text = if ($script:gitExe) { 'not readable' } else { 'Git is not installed' }
        $ui.VerText.Text = 'llama.cpp: ' + $(if ($b) { "$($b.Version) build $($b.Build)" } else { 'no build' })
        Set-Upd 'unknown' 'Cannot read the source version'
        return
    }
    $ui.OriginText.Text = $s.Origin
    $ui.SourceText.Text = '{0} | branch {1}{2}' -f $s.Describe, $s.Branch, $(if ($s.Dirty.Count) { " | $($s.Dirty.Count) changed files" })
    $ch = Get-Channel
    $ui.RemoteText.Text = '{0}: {1} | newest release: {2}' -f $(if ($s.Default) { $s.Default } else { 'no default branch' }), $(if ($s.Behind) { "$($s.Behind) new commits" } else { 'no new commits' }), $(if ($s.Release) { $s.Release } else { 'none found' })
    $ui.CheckedText.Text = if ($script:lastCheck) { $script:lastCheck } else { 'not yet (the counts are from the last fetch)' }
    $stale = (-not $b) -or (-not $s.Head.StartsWith($b.Commit))
    $name = if ($b) { "$($b.Version) build $($b.Build)" } else { 'no build' }
    $note = ''; $button = ''
    if ($ch -eq 'dev') {
        $ui.CommitsBox.Text = ($s.Log -join "`r`n") + $(if ($s.Behind -gt $s.Log.Count) { "`r`n... $($s.Behind - $s.Log.Count) more" })
        if ($s.Behind) { $note = " ($($s.Behind) behind)" }
    } elseif (-not $s.Release) {
        $ui.CommitsBox.Text = 'No release tag found. Press Check now.'
    } elseif ($s.AtRelease) {
        $ui.CommitsBox.Text = "The folder is at release $($s.Release)."
    } elseif ($s.RelNewer -gt 0 -and $s.RelPast -eq 0) {
        $ui.CommitsBox.Text = ($s.RelLog -join "`r`n") + $(if ($s.RelNewer -gt $s.RelLog.Count) { "`r`n... $($s.RelNewer - $s.RelLog.Count) more" })
        $note = " (release $($s.Release) is available)"; $button = "Update to release $($s.Release) and build"
    } else {
        $ui.CommitsBox.Text = "The folder holds development code: $($s.RelPast) commits after release $($s.Release).`r`nA switch to the release goes back to $($s.Release). It leaves those $($s.RelPast) commits out.`r`nNo file of yours is deleted."
        $note = " (development code, after $($s.Release))"; $button = "Switch to release $($s.Release) and build"
    }
    $ui.VerText.Text = "llama.cpp: $name" + $(if ($stale -and $b) { ' (source is newer or older than the build)' } else { $note })
    if (Test-RestoreNeeded) { Set-Upd 'failed' 'The last build failed and the old programs are not back: build again.' }
    elseif ($stale) { Set-Upd 'stale' $(if ($b) { 'The source and the build are not the same version' } else { 'The source is not built yet' }) }
    elseif ($ch -eq 'dev') {
        if ($s.Behind) { Set-Upd 'behind' "$($s.Behind) commits behind the development code" }
        else { Set-Upd 'current' 'Up to date with the development code (not a stable release)' }
    }
    elseif (-not $s.Release) { Set-Upd 'unknown' 'No release found. Press Check now.' }
    elseif ($s.AtRelease) { Set-Upd 'current' "Up to date: release $($s.Release)" }
    elseif ($button -like 'Update*') { Set-Upd 'behind' "Release $($s.Release) is available"; $ui.UpdBtn.Content = $button }
    else { Set-Upd 'behind' "Development code, $($s.RelPast) commits after release $($s.Release)"; $ui.UpdBtn.Content = $button }
}

# ---------------------------------------------------------------------------
# Setup: what this computer has, and what it needs. This part only reads.
# ---------------------------------------------------------------------------

# One entry for each tool. Winget names were found with "winget show" on 2026-12-08.
# Min is set only where llama.cpp states a smallest version (CMakeLists.txt: CMake 3.14).
# SizeGB is the size on the disk after the install, measured on one computer; 0 = small.
$script:setupTools = @(
    @{ Name = 'PowerShell 7';            Exe = 'pwsh.exe';       Winget = 'Microsoft.PowerShell';              Need = 'run';   Min = '7.0';  SizeGB = 0 }
    @{ Name = 'WebView2 Runtime';        Exe = '';               Winget = 'Microsoft.EdgeWebView2Runtime';     Need = 'run';   Min = '';     SizeGB = 0 }
    @{ Name = 'Git';                     Exe = 'git.exe';        Winget = 'Git.Git';                           Need = 'clone'; Min = '';     SizeGB = 0 }
    @{ Name = 'Visual Studio C++ tools'; Exe = '';               Winget = 'Microsoft.VisualStudio.BuildTools'; Need = 'build'; Min = '';     SizeGB = 6.0 }
    @{ Name = 'CMake';                   Exe = 'cmake.exe';      Winget = 'Kitware.CMake';                     Need = 'build'; Min = '3.14'; SizeGB = 0 }
    @{ Name = 'Ninja';                   Exe = 'ninja.exe';      Winget = 'Ninja-build.Ninja';                 Need = 'build'; Min = '';     SizeGB = 0 }
    @{ Name = 'CUDA toolkit';            Exe = 'nvcc.exe';       Winget = 'Nvidia.CUDA';                       Need = 'nvidia'; Min = '';    SizeGB = 4.8 }
    @{ Name = 'Vulkan SDK';              Exe = 'glslc.exe';      Winget = 'KhronosGroup.VulkanSDK';            Need = 'vulkan'; Min = '';    SizeGB = 0 }
    @{ Name = 'NVIDIA driver';           Exe = 'nvidia-smi.exe'; Winget = '';                                  Need = 'nvidia'; Min = '';    SizeGB = 0; Page = 'https://www.nvidia.com/drivers' }
)
$script:setupSourceGB = 1.0     # the clone of llama.cpp
$script:setupBuildGB = 0.9      # the build folder
$script:setupShown = $false
$script:setupRows = @()
$script:setupNext = ''
$script:setupFile = Join-Path $dataDir 'setup.json'

# -SetupTest 'CMake=missing;Git=old;repo=none' -> @{ CMake = 'missing'; Git = 'old'; repo = 'none' }
$script:setupSim = @{}
foreach ($pair in ($SetupTest -split ';')) {
    $kv = $pair -split '=', 2
    if ($kv.Count -eq 2 -and $kv[0].Trim()) { $script:setupSim[$kv[0].Trim()] = $kv[1].Trim() }
}

# the first number with dots in a text: 'git version 2.56.1.windows.2' -> 2.56.1
function Get-VersionIn([string]$text) {
    if ($text -match '(\d+(?:\.\d+){1,3})') { return $Matches[1] }
    return ''
}

# true when $have is smaller than $min; an empty or unreadable text is never "old"
function Test-VersionOld([string]$have, [string]$min) {
    $a = $null; $b = $null
    if (-not $have -or -not $min) { return $false }
    if (-not [version]::TryParse((Get-VersionIn $have), [ref]$a) -or -not [version]::TryParse($min, [ref]$b)) { return $false }
    return $a -lt $b
}

# The WebView2 Runtime writes its version to the registry (the "pv" value of its EdgeUpdate client key).
function Get-WebView2Version {
    $id = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    foreach ($root in "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$id", "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$id", "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$id") {
        try {
            $v = [string](Get-ItemProperty -LiteralPath $root -Name pv -ErrorAction Stop).pv
            if ($v -and $v -ne '0.0.0.0') { return $v }
        } catch { }
    }
    return ''
}

# runs a tool with one argument and gives its first output line that holds a version; '' when it fails or takes too long
function Get-ToolLine([string]$exe, [string]$argument) {
    try {
        $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
        $psi.ArgumentList.Add($argument)
        $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $out = $p.StandardOutput.ReadToEndAsync()
        $err = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit(8000)) { try { $p.Kill() } catch { }; return '' }
        return [string]((($out.Result + "`n" + $err.Result) -split "`r?`n") | Where-Object { $_ -match '\d+\.\d+' } | Select-Object -First 1)
    } catch { return '' }
}

# runs a program with its arguments and gives all it wrote; '' when it fails or takes too long
function Get-ToolOutput([string]$exe, [string[]]$arguments, [int]$ms = 8000) {
    if (-not (Test-ProgramFile $exe)) { return '' }       # the programs of llama.cpp only; a broken file is not started
    try {
        $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
        foreach ($x in $arguments) { $psi.ArgumentList.Add($x) }
        $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $p = & $script:startProbe $psi
        $out = $p.StandardOutput.ReadToEndAsync(); $err = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit($ms)) { try { $p.Kill() } catch { }; return '' }
        return ($out.Result + "`n" + $err.Result)
    } catch { return '' }
}

# The devices in the answer of "llama-server -lv 5 --list-devices", for example:
#   CUDA0: NVIDIA GeForce RTX 5070 (12199 MiB, 11035 MiB free)
# A device that does not give its memory has TotalMiB 0. At -lv 5 the Vulkan part also writes
#   ggml_vulkan: 1 = AMD Radeon(TM) Graphics (AMD proprietary driver) | uma: 1 | ...
# and uma 1 marks a GPU in the processor: it shares the system memory and reports a part of it.
function Read-DeviceList([string]$text) {
    $lines = $text -split "`r?`n"
    $uma = @{}
    foreach ($l in $lines) { if ($l -match 'ggml_vulkan: (\d+) = .*\| uma: (\d)') { $uma["Vulkan$($Matches[1])"] = ($Matches[2] -eq '1') } }
    foreach ($l in $lines) {
        if ($l -match '^\s*([A-Za-z]+)(\d+):\s*(.+?)(?:\s*\((\d+)\s*MiB,\s*(\d+)\s*MiB free\))?\s*$') {
            $key = $Matches[1] + $Matches[2]
            [pscustomobject]@{ Backend = $Matches[1]; Index = [int]$Matches[2]; Name = $Matches[3]; TotalMiB = [int]$Matches[4]; FreeMiB = [int]$Matches[5]; Integrated = [bool]$uma[$key] }
        }
    }
}

# The devices that llama.cpp puts layers on: the graphics cards, and a GPU in the processor only
# when there is no card (src/llama.cpp: "add integrated GPUs only if no discrete GPUs were found").
function Select-UsedDevices($list) {
    $cards = @($list | Where-Object { -not $_.Integrated })
    if ($cards.Count) { return $cards }
    return @($list)
}

# Name and memory of the devices that llama.cpp uses. The memory of graphics cards adds up: llama.cpp
# spreads the layers over them. A GPU in the processor shares the system memory: its memory is a part
# of the RAM, so it counts once (the largest), and Shared tells the fit not to add the RAM on top.
function Get-GpuSummary($list) {
    $used = @(Select-UsedDevices $list)
    if (-not $used.Count) { return [pscustomobject]@{ Name = ''; VramMiB = 0; Shared = $false } }
    $shared = -not @($used | Where-Object { -not $_.Integrated }).Count
    $mib = if ($shared) { [int](($used | Measure-Object TotalMiB -Maximum).Maximum) } else { [int](($used | Measure-Object TotalMiB -Sum).Sum) }
    $name = if ($shared) { $used[0].Name } else { ($used | ForEach-Object { $_.Name }) -join ' + ' }
    return [pscustomobject]@{ Name = $name; VramMiB = $mib; Shared = [bool]$shared }
}

# path, size and time of a program file: a new build or download gives a new key
function Get-ProgramKey([string]$exe) {
    if (-not $exe -or -not (Test-Path -LiteralPath $exe)) { return '' }
    $fi = Get-Item -LiteralPath $exe
    return "$($fi.FullName)|$($fi.Length)|$($fi.LastWriteTimeUtc.Ticks)"
}

# The GPUs that a server program can use. $null when there is no program: then it is not known.
# The answer is kept for each program file, because the call takes some seconds.
$script:devCache = @{}
function Get-GpuDevices([string]$exe) {
    $key = Get-ProgramKey $exe
    if (-not $key) { return $null }
    if ($script:devCache.ContainsKey($key)) { return $script:devCache[$key] }
    $text = Get-ToolOutput $exe @('-lv', '5', '--list-devices') 30000
    $r = [pscustomobject]@{ List = @(Read-DeviceList $text) }
    # Keep only a list with devices. An empty or failed answer is asked again the next time:
    # a new driver can make the GPU usable without a change to the program file.
    if ($text -match 'Available devices' -and $r.List.Count) { $script:devCache[$key] = $r }
    return $r
}

# true when the server program lists a GPU device of this kind ('cuda' or 'vulkan'); a CPU kind needs none
function Test-ProgramsSeeGpu([string]$exe, [string]$backend) {
    if ($backend -notin 'cuda', 'vulkan') { return $true }
    return [bool]@(Read-DeviceList (Get-ToolOutput $exe @('--list-devices') 30000) | Where-Object { $_.Backend -eq $backend }).Count
}

# the name of the card of the maker that was found, not the first card (that can be the GPU in the processor)
function Select-GpuName($controllers, [string]$maker) {
    $want = switch ($maker) { 'nvidia' { 'NVIDIA' } 'amd' { 'AMD|Radeon|Advanced Micro' } 'intel' { 'Intel' } default { '' } }
    $pick = @($controllers | Where-Object { $want -and "$($_.Name) $($_.AdapterCompatibility)" -match $want } | Select-Object -First 1)
    if ($pick.Count) { return [string]$pick[0].Name }
    $first = @($controllers | Select-Object -First 1)
    if ($first.Count) { return [string]$first[0].Name }
    return ''
}

# GPU maker and memory, RAM, and the free space of the drive that $dir is on
function Get-Hardware([string]$dir) {
    $gpus = @(try { Get-CimInstance Win32_VideoController -ErrorAction Stop | Where-Object { $_.Name -notmatch 'Basic|Remote|Virtual|Parsec|Meta' } } catch { })
    $names = @($gpus | ForEach-Object { [string]$_.Name })
    $all = ($names + @($gpus | ForEach-Object { [string]$_.AdapterCompatibility })) -join ' '
    $maker = if ($all -match 'NVIDIA') { 'nvidia' } elseif ($all -match 'AMD|Radeon|Advanced Micro') { 'amd' } elseif ($all -match 'Intel') { 'intel' } else { 'none' }
    # Name and memory of the GPU come from the server program: it is what llama.cpp itself uses,
    # for NVIDIA, AMD and Intel cards. Win32_VideoController stops at 4 GB, so it gives no memory.
    $devs = Get-GpuDevices $script:ServerExe
    $vram = 0; $gpuName = ''; $shared = $false
    if ($devs -and $devs.List.Count) {
        $sum = Get-GpuSummary $devs.List
        $vram = $sum.VramMiB; $gpuName = $sum.Name; $shared = $sum.Shared
    } elseif (-not $devs -and $script:nvidiaSmi) {
        # no program yet: nvidia-smi gives the memory of an NVIDIA card
        try {
            $top = @(& $script:nvidiaSmi '--query-gpu=name,memory.total' '--format=csv,noheader,nounits' | ForEach-Object { $p = "$_" -split ','; if ($p.Count -ge 2) { [pscustomobject]@{ Name = $p[0].Trim(); MiB = [int]$p[-1].Trim() } } } | Sort-Object MiB -Descending | Select-Object -First 1)
            if ($top.Count) { $vram = $top[0].MiB; $gpuName = $top[0].Name }
        } catch { }
    }
    if (-not $gpuName) { $gpuName = Select-GpuName $gpus $maker }
    # Offload: llama.cpp can put layers on a GPU. $null when no program is there yet.
    $offload = if ($devs) { [bool]$devs.List.Count } else { $null }
    $ram = try { [math]::Round((Get-CimInstance Win32_ComputerSystem -ErrorAction Stop).TotalPhysicalMemory / 1GB) } catch { 0 }
    $h = [pscustomobject]@{ Maker = $maker; Gpus = $names; GpuName = $gpuName; VramMiB = $vram; Shared = [bool]$shared; Offload = $offload; RamGB = $ram; FreeGB = (Get-FreeGB $dir) }
    if ($script:setupSim['gpu']) { $h.Maker = $script:setupSim['gpu']; if ($h.Maker -ne 'nvidia') { $h.VramMiB = 0; $h.GpuName = ''; $h.Offload = $null } }
    # an AMD or Intel card with no llama.cpp program yet: its memory is not known (-1), not zero
    if ($h.VramMiB -eq 0 -and $null -eq $h.Offload -and $h.Maker -in 'amd', 'intel') { $h.VramMiB = -1 }
    return $h
}

function Format-Hardware($h) {
    $gpu = if ($h.GpuName) { $h.GpuName } else { 'no GPU found' }
    if ($h.VramMiB) { $gpu += (' {0:N0} GB' -f ($h.VramMiB / 1024)) }
    if ($h.GpuName -and $h.Offload -eq $false) { $gpu += ' (the llama.cpp programs do not use it)' }
    if ($h.Shared) { $gpu += ' (shares the system memory)' }
    return ('{0}  |  {1} GB RAM  |  {2:N0} GB free' -f $gpu, $h.RamGB, $h.FreeGB)
}

# A Visual Studio that has no C++ tools. winget then says that it is installed, but a build cannot
# run. The C++ workload is added in the Visual Studio Installer (Modify). That needs administrator
# rights, so Forge opens the installer and does not run it with arguments.
function Get-VsWithoutCpp {
    if ($script:setupSim['vsnocpp']) { return $script:setupSim['vsnocpp'] }
    try {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (-not (Test-Path -LiteralPath $vswhere)) { return '' }
        # only the products that can take the C++ tools; "-products *" also finds SQL Server Management Studio
        $ids = 'Microsoft.VisualStudio.Product.Community', 'Microsoft.VisualStudio.Product.Professional', 'Microsoft.VisualStudio.Product.Enterprise', 'Microsoft.VisualStudio.Product.BuildTools'
        $all = @(& $vswhere -products $ids -property installationPath | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
        $cpp = @(& $vswhere -products $ids -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
        $lack = @($all | Where-Object { $_ -notin $cpp })
        if ($lack.Count) { return $lack[0] }
    } catch { }
    return ''
}

# One row for each tool: State is 'found', 'missing' or 'old'. Needed says if this computer needs the tool.
function Get-SetupTools($hw) {
    $vc = Get-VcEnvironment
    $rows = foreach ($t in $script:setupTools) {
        $path = ''; $ver = ''
        switch ($t.Name) {
            'PowerShell 7'            { $path = (Get-Process -Id $PID).Path; $ver = [string]$PSVersionTable.PSVersion }
            'WebView2 Runtime'        { $ver = Get-WebView2Version; $path = $ver }
            'Visual Studio C++ tools' { if ($vc) { $path = $vc['__VsPath']; $ver = [string]$vc['VCToolsVersion'] } }
            'NVIDIA driver'           { if ($script:nvidiaSmi) { $path = $script:nvidiaSmi; $ver = try { ([string](& $script:nvidiaSmi '--query-gpu=driver_version' '--format=csv,noheader' | Select-Object -First 1)).Trim() } catch { '' } } }
            'Git'                     { $path = $script:gitExe; if ($path) { $ver = Get-VersionIn (Get-ToolLine $path '--version') } }
            default                   { $path = Find-Tool $t.Exe; if ($path) { $ver = Get-VersionIn (Get-ToolLine $path '--version') } }
        }
        $state = if (-not $path) { 'missing' } elseif (Test-VersionOld $ver $t.Min) { 'old' } else { 'found' }
        if ($script:setupSim[$t.Name]) { $state = $script:setupSim[$t.Name]; if ($state -eq 'missing') { $ver = '' } }
        $needed = switch ($t.Need) { 'nvidia' { $hw.Maker -eq 'nvidia' } 'vulkan' { $hw.Maker -in 'amd', 'intel' } default { $true } }
        $command = if ($t.Winget) { "winget $(if ($state -eq 'old') { 'upgrade' } else { 'install' }) --id $($t.Winget) -e --source winget" } else { '' }
        if ($t.Name -eq 'Visual Studio C++ tools' -and $command) { $command += ' --override "--passive --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"' }
        $installer = ''; $vsPath = ''
        if ($t.Name -eq 'Visual Studio C++ tools' -and $state -eq 'missing') {
            # Visual Studio is there without C++: winget would only answer "installed already"
            $vsPath = Get-VsWithoutCpp
            if ($vsPath) { $command = ''; $installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vs_installer.exe' }
        }
        [pscustomobject]@{ Name = $t.Name; State = $state; Version = $ver; Min = $t.Min; Need = $t.Need; Needed = $needed; Command = $command; Page = [string]$t.Page; SizeGB = $t.SizeGB; Installer = $installer; VsPath = $vsPath }
    }
    return @($rows)
}

# GB that the open steps will write: tools that are missing, the source and the build
function Get-SetupDiskNeed($rows, [bool]$hasRepo, [bool]$hasPrograms) {
    $gb = 0.0
    foreach ($r in $rows) { if ($r.Needed -and $r.State -eq 'missing') { $gb += $r.SizeGB } }
    if (-not $hasRepo) { $gb += $script:setupSourceGB }
    if (-not $hasPrograms) { $gb += $script:setupBuildGB }
    return $gb
}

function Get-SetupState {
    try { return (Get-Content -LiteralPath $script:setupFile -Raw -ErrorAction Stop | ConvertFrom-Json) } catch { return $null }
}

function Save-SetupState([string]$step, [bool]$done) {
    if (Test-UserFileBlocked $script:setupFile) { return }     # a test run does not write the file of the user
    try { [pscustomobject]@{ step = $step; done = $done } | ConvertTo-Json | Set-Content -LiteralPath $script:setupFile -Encoding utf8 } catch { }
}

# Setup opens by itself only for a new user: no llama.cpp folder, and Setup was not completed before.
function Test-SetupWanted([string]$repoDir, $state) {
    if ($repoDir) { return $false }
    if ($state -and $state.done) { return $false }
    return $true
}

function Set-SetupStep([int]$now) {
    $brush = [Windows.Media.BrushConverter]::new()
    foreach ($i in 1..4) {
        $bg = if ($i -eq $now) { '#3D3013' } else { '#00000000' }
        $fg = if ($i -lt $now) { '#5FD39A' } elseif ($i -eq $now) { '#FFD9B8' } else { '#A3A9B5' }
        $ui["SetupStep$i"].Background = $brush.ConvertFromString($bg)
        $ui["SetupStepText$i"].Foreground = $brush.ConvertFromString($fg)
    }
}

# draws one line for each tool
$script:setupRowBtns = [System.Collections.Generic.List[object]]::new()     # the Install and Update buttons of the rows
function Show-SetupRows($rows) {
    $brush = [Windows.Media.BrushConverter]::new()
    $ui.SetupRows.Children.Clear(); $script:setupRowBtns.Clear()
    foreach ($r in $rows) {
        $grid = [Windows.Controls.Grid]::new()
        foreach ($w in '92', '*', 'Auto') {
            $col = [Windows.Controls.ColumnDefinition]::new()
            $col.Width = if ($w -eq '*') { [Windows.GridLength]::new(1, 'Star') } elseif ($w -eq 'Auto') { [Windows.GridLength]::Auto } else { [Windows.GridLength]::new([double]$w) }
            $grid.ColumnDefinitions.Add($col)
        }
        $label = if (-not $r.Needed -and $r.State -ne 'found') { 'not needed' } else { $r.State }
        $color = switch ($label) { 'found' { '#5FD39A' } 'missing' { '#FF8A7A' } 'old' { '#F2C14E' } default { '#A3A9B5' } }
        $st = [Windows.Controls.TextBlock]::new(); $st.Text = $label; $st.FontWeight = 'SemiBold'; $st.VerticalAlignment = 'Center'
        $st.Foreground = $brush.ConvertFromString($color)
        $grid.Children.Add($st) | Out-Null
        $mid = [Windows.Controls.StackPanel]::new(); $mid.VerticalAlignment = 'Center'
        $nm = [Windows.Controls.TextBlock]::new(); $nm.Text = $r.Name; $nm.FontWeight = 'Medium'
        $mid.Children.Add($nm) | Out-Null
        $detail = if ($r.State -eq 'found') { "version $($r.Version)" }
                  elseif ($r.State -eq 'old') { "version $($r.Version), necessary $($r.Min) or newer" }
                  elseif (-not $r.Needed) { 'not necessary for the GPU of this computer' }
                  elseif ($r.Installer) { 'no C++ tools: press the button, then Modify, and add Desktop development with C++' }
                  elseif ($r.Command) { $r.Command }
                  else { $r.Page }
        if ($r.State -eq 'missing' -and $r.Needed -and $r.SizeGB -and -not $r.Installer) { $detail += ('   ({0:N1} GB on the disk)' -f $r.SizeGB) }
        $dt = [Windows.Controls.TextBlock]::new(); $dt.Text = $detail; $dt.FontSize = 12; $dt.TextTrimming = 'CharacterEllipsis'
        $dt.FontFamily = $win.FindResource('Mono'); $dt.Foreground = $win.FindResource('Muted'); $dt.Margin = [Windows.Thickness]::new(0, 2, 12, 0)
        $mid.Children.Add($dt) | Out-Null
        [Windows.Controls.Grid]::SetColumn($mid, 1); $grid.Children.Add($mid) | Out-Null
        if ($r.Needed -and $r.State -ne 'found' -and ($r.Command -or $r.Page -or $r.Installer)) {
            $b = [Windows.Controls.Button]::new(); $b.Margin = [Windows.Thickness]::new(0); $b.VerticalAlignment = 'Center'
            $canRun = [bool]($r.Command -and $script:wingetExe)
            $b.Content = if ($canRun) { if ($r.State -eq 'old') { 'Update' } else { 'Install' } } elseif ($r.Command) { 'Copy the command' } elseif ($r.Installer) { 'Open the Visual Studio Installer' } else { 'Open the download page' }
            if ($canRun) { $b.Style = $win.FindResource('Pri') }
            # Install and Update start work: they follow the test of their click (Update-SetupNext sets them)
            $b.IsEnabled = if ($canRun) { -not (Test-WorkRuns) } else { -not $script:setupBusy }
            if ($canRun) { $script:setupRowBtns.Add($b) }
            $b.Tag = $r
            $b.Add_Click({
                param($sender, $e)
                $row = $sender.Tag
                if ($row.Command -and $script:wingetExe) { Start-ToolInstall $row }
                elseif ($row.Command) { [Windows.Clipboard]::SetText($row.Command); $ui.SetupText.Text = "The command for $($row.Name) is on the clipboard. Run it in a terminal, then press Check again." }
                elseif ($row.Installer) {
                    if (Test-Path -LiteralPath $row.Installer) { Start-Process -FilePath $row.Installer; $ui.SetupText.Text = 'In the Visual Studio Installer, press Modify, select Desktop development with C++, and install. Then press Check again.' }
                    else { $ui.SetupText.Text = 'The Visual Studio Installer was not found. Open it from the Start menu, press Modify, and select Desktop development with C++.' }
                }
                elseif ($row.Page -match '^https://') { Start-Process $row.Page }
            })
            [Windows.Controls.Grid]::SetColumn($b, 2); $grid.Children.Add($b) | Out-Null
        }
        $line = [Windows.Controls.Border]::new(); $line.BorderBrush = $win.FindResource('Line'); $line.BorderThickness = [Windows.Thickness]::new(0, 0, 0, 1)
        $line.Padding = [Windows.Thickness]::new(18, 9, 18, 9); $line.Child = $grid
        $ui.SetupRows.Children.Add($line) | Out-Null
    }
}

# what Setup says for a set of rows; a function of its own, so the self test can read it
function Get-SetupSummary($rows, [bool]$hasRepo, [bool]$hasPrograms, [int]$models) {
    $open = @($rows | Where-Object { $_.Needed -and $_.State -ne 'found' })
    # the tools to run Forge always matter; the build tools only decide if a build is possible
    $blocking = @($open | Where-Object { $_.Need -eq 'run' })
    $buildNeeds = @($open | Where-Object { $_.Need -ne 'run' } | ForEach-Object { $_.Name })
    $mk = { param($step, $text, $next) [pscustomobject]@{ Step = $step; Text = $text; Next = $next; BuildNeeds = $buildNeeds } }
    if ($blocking.Count) { return (& $mk 1 "$($blocking.Count) of $($rows.Count) items need your attention: $(($blocking | ForEach-Object { $_.Name }) -join ', ')." '') }
    if (-not $hasPrograms) {
        $what = if ($buildNeeds.Count) { "Get llama.cpp next. A build needs $(if ($buildNeeds.Count -eq 1) { '1 more tool' } else { "$($buildNeeds.Count) more tools" }); ready programs need none." }
                elseif ($hasRepo) { 'The tools are ready. llama.cpp is not built yet.' }
                else { 'The tools are ready. Get llama.cpp next.' }
        return (& $mk 2 $what 'Start')
    }
    if ($models -eq 0) { return (& $mk 3 "The programs are ready. No model was found in $ModelsDir." '') }
    return (& $mk 4 'This computer is ready. Select a model and press Start.' 'Server')
}

function Update-Setup {
    $ui.SetupText.Text = 'Checking this computer...'
    $win.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Render)
    $repo = if ($script:setupSim['repo'] -eq 'none') { '' } else { $script:RepoDir }
    $dir = if ($repo) { $repo } else { [System.IO.Path]::GetPathRoot($env:SystemRoot) }
    Set-ServerExe
    $hw = Get-Hardware $dir
    $rows = Get-SetupTools $hw
    $script:setupRows = $rows
    $hasPrograms = [bool]($script:setupSim['repo'] -ne 'none' -and $script:ServerExe -and (Test-Path -LiteralPath $script:ServerExe))
    $script:setupHw = $hw; $script:hwKey = Get-ProgramKey $script:ServerExe; $script:setupHasRepo = [bool]$repo
    $models = if ($script:setupSim['models'] -eq 'none') { 0 } else { $ui.ModelBox.Items.Count }
    $sum = Get-SetupSummary $rows ([bool]$repo) $hasPrograms $models
    $ui.SetupHwText.Text = Format-Hardware $hw
    Show-SetupRows $rows
    Set-SetupStep $sum.Step
    $ui.SetupText.Text = $sum.Text
    $script:setupNext = $sum.Next
    $ui.SetupTestBtn.Visibility = if ($sum.Step -eq 4) { 'Visible' } else { 'Collapsed' }
    $many = @(Get-InstallList $rows)
    $ui.SetupAllBtn.Visibility = if ($many.Count -ge 2 -and -not $script:setupBusy) { 'Visible' } else { 'Collapsed' }
    $ui.SetupAllBtn.Content = "Install all $($many.Count)"
    # step 3: a first model
    # from step 3 on, also when models are there: the user can get one more at any time
    $ui.SetupModelPanel.Visibility = if ($sum.Step -ge 3) { 'Visible' } else { 'Collapsed' }
    if ($sum.Step -ge 3) { $ui.SetupModelHint.Text = if ($sum.Step -eq 3) { "Get a first model on the Models page. It shows which files fit this computer. The files go to $ModelsDir." } else { 'To get more models, open the Models page.' } }
    # step 2: how to get llama.cpp
    $ui.SetupSourcePanel.Visibility = if ($sum.Step -eq 2) { 'Visible' } else { 'Collapsed' }
    if ($sum.Step -eq 2) {
        $backend = Get-ReadyBackend $hw.Maker
        $canBuild = -not $sum.BuildNeeds.Count
        $ui.SetupSrcBuild.IsEnabled = $canBuild
        $ui.SetupSrcBuildText.Text = if (-not $canBuild) { "Install first: $($sum.BuildNeeds -join ', ')." }
            elseif ($repo) { "Compiles the llama.cpp folder $repo for this computer. The first build takes 15 to 30 minutes." }
            else { 'Clones llama.cpp (approximately 700 MB) and compiles it for this computer. The first build takes 15 to 30 minutes.' }
        $ui.SetupSrcDownloadText.Text = "Gets the newest release, made for $($backend.ToUpper()). No compiler is necessary. Releases only."
        if (-not $ui.SetupSrcBuild.IsChecked -and -not $ui.SetupSrcDownload.IsChecked) { if ($canBuild) { $ui.SetupSrcBuild.IsChecked = $true } else { $ui.SetupSrcDownload.IsChecked = $true } }
        if (-not $canBuild -and $ui.SetupSrcBuild.IsChecked) { $ui.SetupSrcDownload.IsChecked = $true }
        $ui.SetupFolderBox.IsEnabled = -not $repo
        if ($repo) { $ui.SetupFolderBox.Text = $repo }
    }
    $need = Get-SetupDiskNeed $rows ([bool]$repo) $hasPrograms
    $ui.SetupDiskText.Text = if ($need -gt 0) {
        $ok = $hw.FreeGB -ge $need
        ('Disk space for the open steps: approximately {0:N1} GB, without a model. Free: {1:N0} GB. {2}' -f $need, $hw.FreeGB, $(if ($ok) { 'That is sufficient.' } else { 'That is not sufficient: make space first.' }))
    } else { '' }
    Save-SetupState ([string]$sum.Step) ($sum.Step -eq 4)
    Update-SetupNext
}

# ---- Setup: ready programs from a llama.cpp release ----

$script:setupFollow = $false      # Setup started a clone or a build; its page shows the progress
$script:dl = $null                # the download that runs: Assets, Index, Dir, Release, Tag
$script:releaseApi = 'https://api.github.com/repos/ggml-org/llama.cpp/releases'
$script:releaseFiles = 'https://github.com/ggml-org/llama.cpp/releases/download/'

# the kind of ready programs for a GPU maker: NVIDIA gets CUDA, AMD and Intel get Vulkan
function Get-ReadyBackend([string]$maker) {
    if ($maker -eq 'nvidia') { return 'cuda' }
    if ($maker -in 'amd', 'intel') { return 'vulkan' }
    return 'cpu'
}

# '13' -> 13.0 and '12.4' -> 12.4: [version] needs two parts. A text that is not a version sorts last.
function ConvertTo-SortVersion([string]$text) {
    $v = $null
    if ($text -match '^\d+$') { $text += '.0' }
    if ([version]::TryParse($text, [ref]$v)) { return $v }
    return [version]'99999.0'
}

# Picks the zip files of one release for a backend. An asset is used only when its name is plain,
# its address is on the release page of llama.cpp, and it has a SHA-256 digest to compare with.
# CUDA: the smallest CUDA version on offer, because it runs with the most drivers; its runtime zip comes too.
function Select-ReleaseAssets($assets, [string]$backend) {
    $good = @($assets | Where-Object {
        [string]$_.name -match '^[A-Za-z0-9._-]+\.zip$' -and
        ([string]$_.browser_download_url).StartsWith($script:releaseFiles, [StringComparison]::Ordinal) -and
        ([string]$_.browser_download_url).EndsWith('/' + $_.name, [StringComparison]::Ordinal) -and
        [string]$_.digest -match '^sha256:[0-9a-fA-F]{64}$' -and [long]$_.size -gt 0
    })
    if ($backend -eq 'cuda') {
        $main = @($good | Where-Object { $_.name -match '^llama-.*-bin-win-cuda-(\d+(\.\d+)*)-x64\.zip$' } | Sort-Object { ConvertTo-SortVersion (($_.name -replace '^.*-cuda-', '') -replace '-x64\.zip$', '') } | Select-Object -First 1)
        if (-not $main.Count) { return @() }
        $ver = ($main[0].name -replace '^.*-cuda-', '') -replace '-x64\.zip$', ''
        $rt = @($good | Where-Object { $_.name -eq "cudart-llama-bin-win-cuda-$ver-x64.zip" })
        if (-not $rt.Count) { return @() }
        return @($main[0], $rt[0])
    }
    $kind = if ($backend -eq 'vulkan') { 'vulkan' } else { 'cpu' }
    return @($good | Where-Object { $_.name -match "^llama-.*-bin-win-$kind-x64\.zip$" } | Select-Object -First 1)
}

# Asks GitHub for the newest release. Its programs are on a second release that the file nightly-tag.txt names.
function Get-ReleaseDownloads([string]$backend) {
    $head = @{ 'User-Agent' = 'Forge'; 'Accept' = 'application/vnd.github+json' }
    $latest = Invoke-RestMethod -Uri "$($script:releaseApi)/latest" -Headers $head -TimeoutSec 25
    $release = [string]$latest.tag_name
    if ($release -notmatch '^v\d+\.\d+\.\d+$') { throw "the newest release has an unknown name: $release" }
    $assets = @($latest.assets); $tag = $release
    $pointer = @($assets | Where-Object { $_.name -eq 'nightly-tag.txt' -and ([string]$_.browser_download_url).StartsWith($script:releaseFiles, [StringComparison]::Ordinal) } | Select-Object -First 1)
    if ($pointer.Count) {
        $tag = ([string](Invoke-RestMethod -Uri $pointer[0].browser_download_url -Headers @{ 'User-Agent' = 'Forge' } -TimeoutSec 25)).Trim()
        if ($tag -notmatch '^b\d{1,9}$') { throw 'the release names its programs in a way that Forge does not know' }
        $assets = @((Invoke-RestMethod -Uri "$($script:releaseApi)/tags/$tag" -Headers $head -TimeoutSec 25).assets)
    }
    $pick = @(Select-ReleaseAssets $assets $backend)
    if (-not $pick.Count) { throw "release $release has no programs for $backend that Forge can check" }
    return [pscustomobject]@{ Release = $release; Tag = $tag; Backend = $backend; Assets = $pick }
}

# one message for a network error, in plain words
function Get-NetworkHelp([string]$site, $err) {
    return "Forge cannot get data from $site. Check the network connection, a proxy or a firewall, then try again. ($err)"
}

function Remove-SetupTemp {
    foreach ($n in 'download', 'bin.new') {
        $d = Join-Path $script:ProgramsDir $n
        if (Test-UserFileBlocked $d) { continue }     # a test run does not delete the files of the user
        if (Test-Path -LiteralPath $d) { try { Remove-Item -LiteralPath $d -Recurse -Force } catch { } }
    }
}

function Stop-SetupWork([string]$text) {
    $wasModel = [bool]($script:dl -and $script:dl.Backend -eq 'model')
    $script:dl = $null; $script:setupBusy = $false
    # the list and the details show the files as they are now (review: the details kept the buttons off)
    if ($wasModel) { Set-ModelsStatus $text; Show-ModelsBusy $false; try { Update-ModelsView } catch { }; try { Update-ShownDetail } catch { }; return }
    Remove-SetupTemp
    try { Update-Setup } catch { }
    $ui.SetupText.Text = $text
}

# The files are down and unpacked in bin.new. Check them, then put them in place as one folder.
# the programs that run from a folder; Windows does not let that folder move
function Get-ProgramsUsers([string]$dir) {
    $prefix = $dir.TrimEnd('\') + '\'
    return @(Get-Process -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -and $_.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) } catch { $false } })
}

function Complete-ProgramsDownload {
    if (Test-UserFileBlocked $script:ProgramsDir) { Stop-SetupWork 'A test run does not replace the programs in the data folder of the user.'; return }
    $d = $script:dl
    $new = Join-Path $script:ProgramsDir 'bin.new'; $bin = Join-Path $script:ProgramsDir 'bin'; $old = Join-Path $script:ProgramsDir 'bin.before'
    try {
        $exe = Join-Path $new 'llama-server.exe'
        if (-not (Test-Path -LiteralPath $exe)) { Stop-SetupWork 'The download holds no llama-server.exe. Nothing changed.'; return }
        if (-not (Test-ProgramFile $exe)) { Stop-SetupWork 'The downloaded llama-server.exe is not a whole program file. Nothing changed.'; return }
        $line = Get-ToolLine $exe '--version'
        if (-not $line) {
            $why = if ($d.Backend -eq 'cuda') { ' The NVIDIA driver can be too old for it: update the driver, or build for this computer.' } else { '' }
            Stop-SetupWork "The downloaded programs do not start on this computer. Nothing changed.$why"; return
        }
        # checked now, not only at the start: a server can start from the old programs during the download
        $users = @(Get-ProgramsUsers $bin)
        if ($users.Count) {
            Stop-SetupWork ('The new programs are ready, but these programs run from {0}: {1}. Stop them, then download again. Nothing changed.' -f $bin, (($users | ForEach-Object { "$($_.ProcessName) (process $($_.Id))" }) -join ', '))
            return
        }
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force }
        if (Test-Path -LiteralPath $bin) { Move-Item -LiteralPath $bin -Destination $old }
        try { Move-Item -LiteralPath $new -Destination $bin }
        catch {
            if ((Test-Path -LiteralPath $old) -and -not (Test-Path -LiteralPath $bin)) { Move-Item -LiteralPath $old -Destination $bin }
            throw
        }
    } catch {
        # every way out of this function must end the Setup work, or the window stays busy
        $where = if (-not (Test-Path -LiteralPath (Join-Path $bin 'llama-server.exe')) -and (Test-Path -LiteralPath (Join-Path $old 'llama-server.exe'))) { " The old programs are in $old." } else { '' }
        Stop-SetupWork ("The new programs could not be put in place: {0}{1}" -f $_.Exception.Message, $where)
        return
    }
    try { Set-Content -LiteralPath (Join-Path $script:ProgramsDir 'release.txt') -Value "$($d.Release) $($d.Tag) $($d.Backend)" -Encoding ascii } catch { }
    Add-UpdLog "Ready programs of release $($d.Release) ($($d.Backend)) are in $bin"
    $script:dl = $null; $script:setupBusy = $false
    Remove-SetupTemp
    Set-ServerExe
    try { Update-Versions } catch { }
    try { Update-Setup } catch { }
    if (-not (Test-ProgramsSeeGpu (Join-Path $bin 'llama-server.exe') $d.Backend)) {
        $ui.SetupText.Text = "The programs run, but they do not see the GPU. Update the graphics driver and press Check again, or build for this computer."
        Add-UpdLog 'The downloaded programs list no GPU device.'
    }
}

function Start-ProgramsDownload([string]$backend, [switch]$Confirmed) {
    if (Test-UserFileBlocked $script:ProgramsDir) { $ui.SetupText.Text = 'A test run does not replace the programs in the data folder of the user.'; return }
    if (Test-WorkRuns) { $ui.SetupText.Text = 'Another task runs now. Try again when it is complete.'; return }
    $bin = Join-Path $script:ProgramsDir 'bin'
    if (@(Get-ProgramsUsers $bin).Count) { $ui.SetupText.Text = 'Stop the server first: it runs from the programs that the download replaces.'; return }
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'; $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
    if (-not (Test-Path -LiteralPath $curl) -or -not (Test-Path -LiteralPath $tar)) { $ui.SetupText.Text = 'This Windows has no curl.exe or tar.exe. Build for this computer instead.'; return }
    $ui.SetupText.Text = 'Asking GitHub for the newest release...'
    $win.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Render)
    try { $rel = Get-ReleaseDownloads $backend } catch { $ui.SetupText.Text = Get-NetworkHelp 'GitHub' $_; return }
    $mb = [math]::Round((($rel.Assets | Measure-Object size -Sum).Sum) / 1MB)
    if ((Get-FreeGB $script:ProgramsDir) * 1024 -lt $mb * 3) { $ui.SetupText.Text = "Not sufficient disk space: the download and its files need approximately $([math]::Round($mb * 3 / 1024, 1)) GB."; return }
    if (-not $Confirmed -and -not (Confirm-User "Download the ready programs of release $($rel.Release)?`n`nFor: $($backend.ToUpper())`nFiles: $(($rel.Assets | ForEach-Object { $_.name }) -join ', ')`nSize: $mb MB`nFrom: github.com/ggml-org/llama.cpp`n`nForge compares each file with the checksum that GitHub gives." 'Setup')) { try { Update-Setup } catch { }; return }
    Remove-SetupTemp
    $down = Join-Path $script:ProgramsDir 'download'; $new = Join-Path $script:ProgramsDir 'bin.new'
    New-Item -ItemType Directory -Force -Path $down, $new | Out-Null
    $script:dl = [pscustomobject]@{ Assets = $rel.Assets; Index = 0; Dir = $down; Release = $rel.Release; Tag = $rel.Tag; Backend = $backend }
    $script:setupBusy = $true
    try {
        $ui.SetupLog.Visibility = 'Visible'
        $list = [System.Collections.Generic.List[object]]::new()
        for ($i = 0; $i -lt $rel.Assets.Count; $i++) {
            $a = $rel.Assets[$i]; $file = Join-Path $down $a.name
            $list.Add((New-Step "download $($a.name)" $curl ([string[]]@('--location', '--fail', '--silent', '--show-error', '--proto', '=https', '--proto-redir', '=https', '--output', $file, [string]$a.browser_download_url)) $down $null {
                # the file must be the one that GitHub lists: same size, same SHA-256
                $a = $script:dl.Assets[$script:dl.Index]; $file = Join-Path $script:dl.Dir $a.name
                if ((Get-Item -LiteralPath $file).Length -ne [long]$a.size) { throw "$($a.name) has the wrong size" }
                $ui.SetupText.Text = "Checking $($a.name)..."
                $win.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Render)
                if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne ([string]$a.digest).Substring(7).ToUpperInvariant()) { throw "$($a.name) does not match its checksum" }
                Add-UpdLog "$($a.name): size and checksum are correct."
                $script:dl.Index++
            }))
        }
        foreach ($a in $rel.Assets) {
            # tar refuses an entry that points out of the target folder
            $list.Add((New-Step "unpack $($a.name)" $tar ([string[]]@('-xf', (Join-Path $down $a.name), '-C', $new)) $down $null $null))
        }
        Start-Steps $list { Complete-ProgramsDownload } {
            param($s, $code)
            # code -1: a check of Forge failed (size, checksum) or a step could not start; that is not a network error
            $why = if ($code -eq -1 -and $script:stepError) { Format-StepError } elseif ($s.Show -like 'download*') { Get-NetworkHelp 'GitHub' "curl code $code" } else { "A step failed: $($s.Show)." }
            Stop-SetupWork "$why Nothing changed."
        } { Stop-SetupWork 'The download was cancelled. Nothing changed.' }
    } catch { Stop-SetupWork "The download could not start: $($_.Exception.Message)" }
}

$script:staleTicks = 0

# Setup is busy only while something runs: a step, the test, or steps that wait to start. A flag that
# stays on with nothing running is stale (for example after an error): clear it after 3 timer ticks.
function Clear-StaleBusy {
    if ($script:setupBusy -and -not $script:step -and -not $script:test -and $script:steps.Count -eq 0) {
        $script:staleTicks++
        if ($script:staleTicks -ge 3) { $script:staleTicks = 0; Stop-SetupWork 'The last step ended without a result. Nothing runs now, so you can try again.' }
    } else { $script:staleTicks = 0 }
}

# One place draws the Next button and the buttons that start work. While work runs, Next is Cancel,
# and it shows only when the work can stop (an installer runs to its end).
function Update-SetupNext {
    $running = Test-SetupRuns
    if ($running) {
        $canStop = [bool]($script:test -or ($script:step -and ($script:setupFollow -or -not $script:step.NoCancel)))
        $label = 'Cancel'
        $vis = if ($canStop) { 'Visible' } else { 'Collapsed' }
    } else {
        $label = if ($script:setupNext -eq 'Server') { 'Open the Server page' } else { 'Start' }
        $vis = if ($script:setupNext) { 'Visible' } else { 'Collapsed' }
    }
    if ([string]$ui.SetupNextBtn.Content -ne $label) { $ui.SetupNextBtn.Content = $label }
    if ([string]$ui.SetupNextBtn.Visibility -ne $vis) { $ui.SetupNextBtn.Visibility = $vis }
    foreach ($b in 'SetupCheckBtn', 'SetupUseBtn') { if ($ui[$b].IsEnabled -eq $running) { $ui[$b].IsEnabled = -not $running } }
    # The buttons that start work follow the test of their click (Test-WorkRuns): Test, Install all, the
    # Install and Update buttons of the tool rows, and Start. Cancel and a page button work at any time.
    $free = -not (Test-WorkRuns)
    foreach ($b in 'SetupTestBtn', 'SetupAllBtn') { $on = $free -and -not $running; if ($ui[$b].IsEnabled -ne $on) { $ui[$b].IsEnabled = $on } }
    foreach ($b in $script:setupRowBtns) { if ($b.IsEnabled -ne $free) { $b.IsEnabled = $free } }
    $nextOn = $running -or $free -or $script:setupNext -ne 'Start'
    if ($ui.SetupNextBtn.IsEnabled -ne $nextOn) { $ui.SetupNextBtn.IsEnabled = $nextOn }
}

# runs on the task timer: the size of the file that curl writes, and the state of a clone or build that Setup started
function Update-SetupProgress {
    if ($script:dl -and $script:setupBusy -and $script:step -and $script:step.Show -like 'download*') {
        $a = $script:dl.Assets[[math]::Min($script:dl.Index, $script:dl.Assets.Count - 1)]
        $onDisk = if ($script:dl.Backend -eq 'model') { $a.name + '.part' } else { $a.name }
        $have = try { (Get-Item -LiteralPath (Join-Path $script:dl.Dir $onDisk) -ErrorAction Stop).Length } catch { 0 }
        $line = 'Downloading {0}: {1:N0} of {2:N0} MB' -f $a.name, ($have / 1MB), ([long]$a.size / 1MB)
        if ($script:dl.Backend -eq 'model') { $ui.ModelsText.Text = $line; $ui.ModelsProgress.Value = 100 * $have / [Math]::Max(1, [long]$a.size) } else { $ui.SetupText.Text = $line }
    }
    if ($script:setupFollow) {
        if ($script:upd -in $script:updBusy -or $script:step) { $ui.SetupText.Text = $ui.UpdText.Text }
        else { $script:setupFollow = $false; try { Update-Setup } catch { } }
    }
}

# the Start button of step 2
function Start-SetupSource {
    # Get-ModelsHw never gives nothing: without a maker the download would be the CPU build on a GPU computer
    if ($ui.SetupSrcDownload.IsChecked) { Start-ProgramsDownload (Get-ReadyBackend (Get-ModelsHw).Maker); return }
    if (Test-WorkRuns) { $ui.SetupText.Text = 'Another task runs now. Try again when it is complete.'; return }
    $ui.SetupLog.Visibility = 'Visible'
    $script:setupFollow = $true
    if ($script:RepoDir) { Start-Build }
    else { $ui.RepoBox.Text = $ui.SetupFolderBox.Text.Trim(); Start-Clone }
    # a refusal or a "No" leaves nothing running
    if ($script:upd -notin $script:updBusy -and -not $script:step) { $script:setupFollow = $false; $ui.SetupText.Text = 'Not started. The log below has the reason.' }
    Update-SetupNext
}



# ---- Setup: the test, the starting settings and the report ----

$script:test = $null              # the test that runs: Port, Model, Ngl, Started, Rows
$script:testRows = @()
$script:testSettings = $null
$script:testCtx = 4096            # the context size of the test server; the test row names it
$script:testRunner = [LlamaProcRunner]::new()
$script:testRunner.SplitOnCr = $false

# The test server has a fixed start: one model, this computer only, a free port, a small context.
# It gets no API key, no extra options and no llama.cpp settings from the environment (Get-TestEnv).
# --no-agent turns off the tools of a config.ini, and the test asks GET /tools before its question.
# No -ngl: llama.cpp then fits the model to the free memory of the GPU itself. Its --fit is on by
# default, and it stops when the layer count is set. A test run can force a count (0: the CPU only).
function Get-TestArgs([string]$model, [int]$port, [int]$ngl = -1, [bool]$noAgent = $false) {
    # -lv 4: llama.cpp prints the layer count that it chose ("offloaded N/M layers to GPU") only at this level
    $a = @('-m', $model, '--host', '127.0.0.1', '--port', [string]$port, '-c', [string]$script:testCtx, '-lv', '4')
    if ($ngl -ge 0) { $a += @('-ngl', [string]$ngl) }
    # llama.cpp reads a config.ini first, then the environment, then the command line: this one wins
    if ($noAgent) { $a += '--no-agent' }
    return [string[]]$a
}

# The environment of the test server: Forge's own, without any llama.cpp setting. llama.cpp reads each
# LLAMA_ARG_* name as an option (common/arg.cpp): LLAMA_ARG_TOOLS or LLAMA_ARG_AGENT turn tools on, and
# LLAMA_ARG_N_GPU_LAYERS changes what the test measures. A null value removes the name (LlamaProcRunner).
function Get-TestEnv {
    $e = @{ LLAMA_API_KEY = $null }
    foreach ($n in [Environment]::GetEnvironmentVariables().Keys) { if ("$n" -like 'LLAMA_ARG_*') { $e["$n"] = $null } }
    return $e
}

# True when the answer of "<program> <option> [<value>] --version" shows that the program knows the option:
# llama-server stops with "error: invalid argument: <option>" at an option that it does not know.
function Test-OptionAccepted([string]$output) {
    return [bool]($output -match '(?m)^version:' -and $output -notmatch 'invalid argument')
}

# A llama-server that does not know --fit-target stops at it: the value of the Performance page is left out then,
# and the log says so. The program is asked only when the list has the option (Test-ServerOption runs it one time).
function Remove-UnknownFitTarget([string[]]$arguments, [string]$exe, [string]$who) {
    $i = [array]::IndexOf([string[]]$arguments, '--fit-target')
    if ($i -lt 0 -or (Test-ServerOption $exe '--fit-target' '1024')) { return [string[]]$arguments }
    Add-Log "Forge: this llama-server does not know --fit-target. $who leaves GPU memory to keep free out."
    $l = [System.Collections.Generic.List[string]]::new([string[]]$arguments); $l.RemoveRange($i, [Math]::Min(2, $l.Count - $i))
    return [string[]]$l
}
# --no-agent came to llama.cpp on 2026-06-19, and an older program stops at it. Asked once for each program.
# An option that takes a value gets a sample value ($value): llama-server reads the next word as the value of the
# option (common/arg.cpp), so "--fit-target --version" stops at "--version" as a number, and --version never runs.
$script:optionCache = @{}
function Test-ServerOption([string]$exe, [string]$option, [string]$value = '') {
    $key = "$(Get-ProgramKey $exe)|$option|$value"
    $ask = if ($value) { [string[]]@($option, $value, '--version') } else { [string[]]@($option, '--version') }
    if (-not $script:optionCache.ContainsKey($key)) { $script:optionCache[$key] = Test-OptionAccepted (Get-ToolOutput $exe $ask 15000) }
    return [bool]$script:optionCache[$key]
}

# The test row for the answer of GET /tools. Only 403 means "no tools": llama-server answers 403 when it
# has neither tools nor MCP servers (tools/server/server.cpp). --no-agent does not remove MCP servers,
# so the test asks the server itself, and it stops at any other answer.
function Get-TestToolsRow([int]$code) {
    if ($code -eq 403) { return [pscustomobject]@{ State = 'ok'; Name = 'Tools are off'; Detail = 'the server answered 403 to /tools' } }
    if ($code -eq 200) { return [pscustomobject]@{ State = 'failed'; Name = 'The test server has tools on'; Detail = 'a config.ini (in %APPDATA%\llama.cpp or %PROGRAMDATA%\llama.cpp) or an MCP setting turns them on' } }
    $why = if ($code -eq 404) { 'this llama.cpp gives no answer at /tools: update llama.cpp, then test again' } else { "the server answered /tools with code $code" }
    return [pscustomobject]@{ State = 'failed'; Name = 'Forge cannot tell if the test server has tools on'; Detail = $why }
}

# the question goes out in the background, on a client of its own: this computer only, no proxy
$script:testClient = $null; $script:testCts = $null
function Start-TestQuestion([int]$port, [string]$text = 'Say hello in one short sentence.', [int]$max = 48) {
    if (-not $script:testClient) {
        $handler = [System.Net.Http.SocketsHttpHandler]::new(); $handler.UseProxy = $false
        $script:testClient = [System.Net.Http.HttpClient]::new($handler)
        $script:testClient.Timeout = [TimeSpan]::FromSeconds(200)
    }
    $body = @{ messages = @(@{ role = 'user'; content = $text }); max_tokens = $max } | ConvertTo-Json -Depth 5
    $content = [System.Net.Http.StringContent]::new($body, [System.Text.Encoding]::UTF8, 'application/json')
    $script:testCts = [System.Threading.CancellationTokenSource]::new()
    return $script:testClient.PostAsync("http://127.0.0.1:$port/v1/chat/completions", $content, $script:testCts.Token)
}

function Get-FreePort {
    $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $l.Start(); $p = $l.LocalEndpoint.Port; $l.Stop()
    return $p
}

# Starting values for the Performance page. The layer count is "auto" and no expert layers are put
# on the CPU by force: llama.cpp then fits the model to the free memory itself (its --fit stops when
# either one is set). The context size is the user's, and Setup does not change it: coding work needs
# a large context. The fit keeps a context size that is set, and moves layers to the CPU to make room.
function Get-StartSettings {
    $cores = try { [int]((Get-CimInstance Win32_Processor -ErrorAction Stop | Measure-Object NumberOfCores -Sum).Sum) } catch { 0 }
    if ($cores -lt 1) { $cores = [Math]::Max(1, [int]([Environment]::ProcessorCount / 2)) }
    return [pscustomobject]@{
        Ngl = 'auto'
        Moe = '0'
        Threads = $cores
    }
}

function Add-TestRow([string]$state, [string]$name, [string]$detail) {
    $script:testRows += [pscustomobject]@{ State = $state; Name = $name; Detail = $detail }
}

function Show-TestRows {
    $brush = [Windows.Media.BrushConverter]::new()
    $ui.SetupTestRows.Children.Clear()
    foreach ($r in $script:testRows) {
        $grid = [Windows.Controls.Grid]::new()
        foreach ($w in 92, 0) {
            $col = [Windows.Controls.ColumnDefinition]::new()
            $col.Width = if ($w) { [Windows.GridLength]::new([double]$w) } else { [Windows.GridLength]::new(1, 'Star') }
            $grid.ColumnDefinitions.Add($col)
        }
        $color = switch ($r.State) { 'ok' { '#5FD39A' } 'failed' { '#FF8A7A' } default { '#F2C14E' } }
        $st = [Windows.Controls.TextBlock]::new(); $st.Text = $r.State; $st.FontWeight = 'SemiBold'; $st.VerticalAlignment = 'Center'; $st.Foreground = $brush.ConvertFromString($color)
        $grid.Children.Add($st) | Out-Null
        $mid = [Windows.Controls.StackPanel]::new()
        $nm = [Windows.Controls.TextBlock]::new(); $nm.Text = $r.Name; $nm.FontWeight = 'Medium'
        $dt = [Windows.Controls.TextBlock]::new(); $dt.Text = $r.Detail; $dt.FontSize = 12; $dt.TextWrapping = 'Wrap'
        $dt.FontFamily = $win.FindResource('Mono'); $dt.Foreground = $win.FindResource('Muted'); $dt.Margin = [Windows.Thickness]::new(0, 2, 0, 0)
        $mid.Children.Add($nm) | Out-Null; if ($r.Detail) { $mid.Children.Add($dt) | Out-Null }
        [Windows.Controls.Grid]::SetColumn($mid, 1); $grid.Children.Add($mid) | Out-Null
        $line = [Windows.Controls.Border]::new(); $line.BorderBrush = $win.FindResource('Line'); $line.BorderThickness = [Windows.Thickness]::new(0, 1, 0, 0)
        $line.Padding = [Windows.Thickness]::new(18, 8, 18, 8); $line.Child = $grid
        $ui.SetupTestRows.Children.Add($line) | Out-Null
    }
    $ui.SetupTestPanel.Visibility = if ($script:testRows.Count) { 'Visible' } else { 'Collapsed' }
}

function Stop-SetupTest([string]$text, [bool]$passed) {
    Set-LaunchResult 'SetupTest' 'stopped'
    try { if ($script:testCts) { $script:testCts.Cancel() } } catch { }
    try { $script:testRunner.Stop() } catch { }
    $script:test = $null; $script:setupBusy = $false
    Show-TestRows
    $ui.SetupUseBtn.Visibility = if ($passed -and $script:testSettings) { 'Visible' } else { 'Collapsed' }
    Update-SetupNext
    $ui.SetupText.Text = $text
}

# $modelPath and $ngl are given only by a test run; normally the selected model and the GPU are used
function Start-SetupTest([string]$modelPath = '', [int]$ngl = -1) {
    $script:launchProblems = @()     # this test asks no question about the memory
    if (Test-LaunchRefused 'SetupTest' 'work' $modelPath) { return }
    Set-ServerExe
    if (Test-LaunchRefused 'SetupTest' 'model' $modelPath) { return }
    if (-not $modelPath) { $modelPath = [string]$ui.ModelBox.SelectedItem.Path }
    $hw = Get-Hardware (Split-Path $modelPath)
    $port = Get-FreePort
    $script:testRows = @(); $script:testSettings = $null
    $ui.SetupUseBtn.Visibility = 'Collapsed'
    $exe = (Resolve-Path -LiteralPath $script:ServerExe).Path
    $noAgent = Test-ServerOption $exe '--no-agent'
    $facts = Get-MemoryFacts
    try { $script:testRunner.Start($exe, (Get-TestArgs $modelPath $port $ngl $noAgent), (Split-Path $exe), '', (Get-TestEnv)) }
    catch { Add-TestRow 'failed' 'llama-server did not start' "$_"; Stop-SetupTest 'The test failed: the server program did not start.' $false; return }
    New-LaunchRecord 'SetupTest' ("`"$exe`" " + ((Get-TestArgs $modelPath $port $ngl $noAgent | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' ')) $facts
    $script:test = [pscustomobject]@{ Port = $port; Model = $modelPath; Ngl = $ngl; Started = Get-Date; Hw = $hw; LoadLog = [LoadLog]::new(); Facts = $facts
        Offloaded = -1; Layers = 0; Ask = $null; Asked = $null }
    $script:setupBusy = $true
    $ui.SetupLog.Visibility = 'Visible'
    Update-SetupNext
    Add-TestRow 'ok' 'llama-server started' "port $port, this computer only, no API key, no llama.cpp settings from the environment$(if ($noAgent) { ', --no-agent' })"
    Show-TestRows
    $ui.SetupText.Text = 'The test loads the model...'
}

# runs on the task timer while a test is open
function Update-SetupTest {
    $t = $script:test
    if (-not $t) { return }
    $line = $null
    while ($script:testRunner.Lines.TryDequeue([ref]$line)) {
        # the layer count that llama.cpp chose; read as the lines come
        if ($line -match 'offloaded (\d+)/(\d+) layers to GPU') { $t.Offloaded = [int]$Matches[1]; $t.Layers = [int]$Matches[2] }
        $t.LoadLog.Add($line); Add-LaunchLine $line
        if ($ui.SetupLog.Text.Length -gt 100000) { $ui.SetupLog.Text = $ui.SetupLog.Text.Substring(50000) }
        $ui.SetupLog.AppendText($line + "`r`n"); $ui.SetupLog.ScrollToEnd()
    }
    $secs = [int]((Get-Date) - $t.Started).TotalSeconds
    if (-not $script:testRunner.Running) {
        # the last lines can come after the process ended
        try { $script:testRunner.WaitOutput(2000) } catch { }
        while ($script:testRunner.Lines.TryDequeue([ref]$line)) { $t.LoadLog.Add($line); Add-LaunchLine $line; $ui.SetupLog.AppendText($line + "`r`n") }
        $failNow = Get-LoadFailure $t.LoadLog $script:testRunner.ExitCode $t.Facts
        Set-LaunchResult 'SetupTest' 'exited' $script:testRunner.ExitCode $failNow
        Add-TestRow 'failed' 'The server stopped before the model was ready' (Format-LoadFailure $failNow)
        Stop-SetupTest 'The test failed. The log below has the reason.' $false; return
    }
    if ($t.Ask) { Receive-TestAnswer $t; return }
    if ($secs -gt 900) { Set-LaunchResult 'SetupTest' 'timeout'; Add-TestRow 'failed' 'The model did not load in 15 minutes' ''; Stop-SetupTest 'The test failed: the load took too long.' $false; return }
    $h = Get-LlamaHealth ([string]$t.Port)
    if ($h -ne 'ready') { $ui.SetupText.Text = "The test loads the model... $secs s"; return }
    Set-LaunchResult 'SetupTest' 'ready'
    # the answer must come from the server that this test started
    $owner = Get-PortOwner ([string]$t.Port)
    if (-not $owner.Found -or -not $owner.Proc -or $owner.Proc.Id -ne $script:testRunner.P.Id) {
        Add-TestRow 'failed' 'Another program answered on the test port' ''; Stop-SetupTest 'The test failed: another program uses the test port. Run the test again.' $false; return
    }
    Add-TestRow 'ok' 'The model loaded' "$secs seconds"
    # the server says itself whether it has tools: a config.ini or an MCP setting can turn them on
    $toolsCode = try { (Get-Text "http://127.0.0.1:$($t.Port)/tools").Code } catch { 0 }
    $tr = Get-TestToolsRow $toolsCode
    Add-TestRow $tr.State $tr.Name $tr.Detail
    if ($tr.State -ne 'ok') { Stop-SetupTest 'The test stopped: its server can have tools on. The row above tells why.' $false; return }
    $gpuMiB = 0
    if ($script:nvidiaSmi) {
        try { foreach ($l in @(& $script:nvidiaSmi '--query-compute-apps=pid,used_memory' '--format=csv,noheader,nounits')) { $kv = "$l" -split ','; if ($kv.Count -ge 2 -and [int]$kv[0].Trim() -eq $script:testRunner.P.Id) { $gpuMiB = [int]$kv[1].Trim() } } } catch { }
    }
    $mem = if ($gpuMiB -gt 0) { ', {0:N1} GB of GPU memory in use by the test' -f ($gpuMiB / 1024) } else { '' }
    if ($t.Layers -gt 0) {
        if ($t.Offloaded -ge $t.Layers) { Add-TestRow 'ok' 'Layers on the GPU' ("all {0}{1}" -f $t.Layers, $mem) }
        elseif ($t.Offloaded -gt 0) { Add-TestRow 'note' 'Layers on the GPU' ("{0} of {1}; the others run on the CPU, slower{2}" -f $t.Offloaded, $t.Layers, $mem) }
        else { Add-TestRow 'note' 'The model runs on the CPU' 'llama.cpp put no layers on the GPU' }
    } elseif ($t.Hw.Offload -eq $false) {
        Add-TestRow 'note' 'The model runs on the CPU' 'the llama.cpp programs on this computer use no GPU'
    } else { Add-TestRow 'note' 'The GPU use could not be read' 'the test goes on' }
    $t.Ask = Start-TestQuestion $t.Port
    $t.Asked = Get-Date
    $ui.SetupText.Text = 'The test asks one question...'
}

# runs on the task timer while the question of the test is open
function Receive-TestAnswer($t) {
    if (-not $t.Ask.IsCompleted) {
        $wait = [int]((Get-Date) - $t.Asked).TotalSeconds
        if ($wait -gt 180) { Add-TestRow 'failed' 'The model did not answer in 3 minutes' ''; Stop-SetupTest 'The test failed: the model loaded, but it did not answer.' $false }
        else { $ui.SetupText.Text = "The test asks one question... $wait s" }
        return
    }
    try {
        if ($t.Ask.IsFaulted -or $t.Ask.IsCanceled) { throw $(if ($t.Ask.Exception) { $t.Ask.Exception.GetBaseException().Message } else { 'the request was stopped' }) }
        $res = $t.Ask.Result
        $txt = $res.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if (-not $res.IsSuccessStatusCode) { throw "the server answered with code $([int]$res.StatusCode)" }
        $r = $txt | ConvertFrom-Json
        $msg = $r.choices[0].message
        $text = ([string]$msg.content).Trim(); if (-not $text) { $text = ([string]$msg.reasoning_content).Trim() }
        if ($text.Length -gt 90) { $text = $text.Substring(0, 90) + '...' }
        $speed = try { [double]$r.timings.predicted_per_second } catch { 0 }
        if (-not $text) { throw 'the answer was empty' }
        Add-TestRow 'ok' 'The model answered' ('"{0}"{1}' -f ($text -replace '\s+', ' '), $(if ($speed -gt 0) { '   {0:N0} tokens each second' -f $speed }))
    } catch {
        Add-TestRow 'failed' 'The model did not answer' "$_"; Stop-SetupTest 'The test failed: the model loaded, but it did not answer.' $false; return
    }
    $script:testSettings = Get-StartSettings
    Add-TestRow 'note' 'Starting settings for this computer' "layers on the GPU: auto (llama.cpp fits the model to the memory), expert layers on the CPU: 0, threads $($script:testSettings.Threads). Press 'Use these settings' to put them on the Performance page. The context size stays at $($ui.CtxBox.Text.Trim()). The test used $($script:testCtx): a larger context leaves less GPU memory for layers, so the speed can be lower."
    Stop-SetupTest 'The test passed. This computer runs the model.' $true
}

# only these three fields change; the context size, the API key, the tools and the extra options stay
# as they are. The text names each change, so the user sees the values that were there before.
# ---- Find the fastest settings (plan item 2): the speed test ----
# One load of the test server for each set of values, with the arguments of Start at the context size of the
# Context box, on a server with no tools (it asks /tools before its question). The sets come from SpeedPlan
# (src\SpeedPlan.cs): first llama.cpp fits the layers (-ngl auto, --n-cpu-moe 0) with less and less GPU memory kept
# free (--fit-target 1024, 512, 256), then the values of the boxes, then -ub 2048 and the KV types q8_0 on the best
# placement. Only a load shows that a set fits. The context size is never a value of the test (rule of 2026-12-08).
# A set that does not load is not offered.
$script:speedPrompt = ('Forge measures how fast this model reads a long prompt and writes an answer on this computer. ' * 24).Trim()
# Each load has the arguments of Start (Bryan, 2026-12-09: "From the list of Start, with the values of the
# set"; Codex review F6): the picture file, the threads, the batch sizes and the other values of the
# Performance page, as Start passes them, from a list that Start-SpeedTest takes one time. Not passed: the
# key, the tools and the extra options. The test has its own port on 127.0.0.1, and one slot, so its one
# request gets the whole context; -lv 4 gives the layer count.
function Get-SpeedArgs([string[]]$base, [int]$port, $set, [bool]$noAgent = $false) {
    $a = [System.Collections.Generic.List[string]]::new()
    $drop = @{ '--api-key-file' = 1; '--tools' = 1; '--host' = 1; '--port' = 1; '--fit-target' = 1 }
    for ($i = 0; $i -lt @($base).Count; $i++) {
        $x = [string]$base[$i]
        if ($drop.ContainsKey($x)) { $i += $drop[$x]; continue }
        $a.Add($x)
    }
    $vals = [ordered]@{ '-ngl' = [string]$set.Ngl; '--n-cpu-moe' = [string]$set.Moe; '-ub' = [string]$set.UBatch; '-fa' = 'on'; '-ctk' = [string]$set.Kv; '-ctv' = [string]$set.Kv; '-np' = '1' }
    foreach ($k in $vals.Keys) {
        $j = $a.IndexOf([string]$k)
        if ($j -ge 0 -and $j + 1 -lt $a.Count) { $a[$j + 1] = $vals[$k] } else { $a.Add([string]$k); $a.Add($vals[$k]) }
    }
    # the free memory of a fitted set; the box of the Performance page does not count in the test
    if ($set.FitTargetMiB -ge 0) { $a.AddRange([string[]]@('--fit-target', [string]$set.FitTargetMiB)) }
    $a.AddRange([string[]]@('--host', '127.0.0.1', '--port', [string]$port, '-lv', '4'))
    if ($noAgent) { $a.Add('--no-agent') }
    return [string[]]$a
}
# the speed of one answer, from the timings that llama-server adds to it
function Read-SpeedTimings([string]$json) {
    $r = try { $json | ConvertFrom-Json } catch { $null }
    if (-not $r -or -not $r.timings) { return $null }
    # timings with no generation speed gave no speed: no timings, not the speed 0
    if ($null -eq $r.timings.predicted_per_second) { return $null }
    return [pscustomobject]@{ Prompt = [double]$r.timings.prompt_per_second; Gen = [double]$r.timings.predicted_per_second }
}
# the GPU memory of a load, from the buffer lines of llama.cpp ("CUDA0 model buffer size = 9876.54 MiB"). The
# buffers of the CPU and of the host (CPU, CPU_Mapped, CUDA_Host) do not count. FitReport (src\FitReport.cs) has
# the rule; it also reads the placement lines of the fit.
function Read-LoadMemory([string[]]$lines) {
    return [FitReport]::Parse([string[]]@($lines)).GpuBufferMiB
}
# the GPU memory of a load of the speed test: -1 when no buffer line came (not read), so that it wins no mark
function Get-SpeedGpuMiB($buffers) {
    $b = @(@($buffers) | Where-Object { $_ })
    if (-not $b.Count) { return [double]-1 }
    return [double](Read-LoadMemory $b)
}
# the marked row of the table (SpeedPlan.Mark), or null
function Get-SpeedBest($rows) {
    $plan = [System.Collections.Generic.List[SpeedRow]]::new()
    foreach ($r in @($rows)) { if ($r -and $r.R) { $plan.Add($r.R) } }
    $m = [SpeedPlan]::Mark($plan)
    if (-not $m) { return $null }
    return @($rows | Where-Object { $_.R -eq $m })[0]
}
# Use: the layers, the expert layers, -ub, flash attention and the KV types of the set; the context size stays (G-9).
# A set that llama.cpp fitted writes auto, 0 and its free memory (decision 1 of the plan): llama.cpp fits again at
# each start. The other values of the Performance page stay too (Set-TuneValues would clear them).
function Use-SpeedResult($row) {
    if (-not $row -or -not $row.R) { return '' }
    $set = $row.R.Set
    $fitted = $set.Ngl -ceq 'auto' -and $set.Moe -ceq '0'
    $changed = [System.Collections.Generic.List[string]]::new()
    $boxes = @(@{ Box = 'NglBox'; Value = $set.Ngl; Name = 'layers on the GPU' }, @{ Box = 'MoeBox'; Value = $set.Moe; Name = 'expert layers on the CPU' }, @{ Box = 'T_UBatch'; Value = $set.UBatch; Name = 'physical batch size' })
    if ($fitted) { $boxes += @{ Box = 'T_FitTarget'; Value = $(if ($set.FitTargetMiB -ge 0) { [string]$set.FitTargetMiB } else { '' }); Name = 'GPU memory to keep free' } }
    foreach ($f in $boxes) {
        $old = ([string]$ui[$f.Box].Text).Trim(); $new = [string]$f.Value
        if ($old -cne $new) { $changed.Add("$($f.Name) from $(if ($old) { $old } else { 'empty' }) to $(if ($new) { $new } else { 'empty' })") }
        $ui[$f.Box].Text = $new
    }
    if (-not $ui.FaChk.IsChecked) { $ui.FaChk.IsChecked = $true; $changed.Add('flash attention on') }
    foreach ($k in @(@{ Box = 'T_CacheTypeK'; Name = 'cache type K' }, @{ Box = 'T_CacheTypeV'; Name = 'cache type V' })) {
        $c = $ui[$k.Box]; $old = if ($c.SelectedIndex -gt 0) { [string]$c.SelectedItem.Content } else { '' }
        for ($i = 1; $i -lt $c.Items.Count; $i++) { if ([string]$c.Items[$i].Content -eq [string]$set.Kv) { $c.SelectedIndex = $i } }
        if ($old -ne [string]$set.Kv) { $changed.Add("$($k.Name) to $($set.Kv)") }
    }
    # LC-1.6: the GPU memory of the set goes into the record of the model, for the State card at Ready. A memory that
    # was not read (-1) writes nothing. With no record, the record is made from the page as it is now.
    $path = if ($ui.ModelBox.SelectedItem) { [string]$ui.ModelBox.SelectedItem.Path } else { '' }
    if ($path -and $row.R.GpuMiB -ge 0) {
        if (-not $script:modelSettings.ContainsKey($path)) {
            $rec = Get-ModelSettingsNow
            foreach ($f in $script:modelMemFields) { $rec | Add-Member -NotePropertyName $f -NotePropertyValue '' -Force }
            $script:modelSettings[$path] = $rec
        }
        $script:modelSettings[$path] | Add-Member -NotePropertyName TestGpuMiB -NotePropertyValue ([string][long][Math]::Round($row.R.GpuMiB)) -Force
    }
    Save-Settings
    Update-CommandLine
    $ctx = "The context size stays at $($ui.CtxBox.Text.Trim())."
    if ($changed.Count) { return "Performance page: $($changed -join ', '). $ctx This applies at the next start of the server." }
    return "The Performance page already has these settings. $ctx"
}

# The run: the test server loads the model one time for each set, and answers one long question. A load
# that stops, or that does not complete in 15 minutes, is a set that does not fit.
$script:speedTest = $null; $script:speedBest = $null
# the state of one run of the test. Plan: the rows for SpeedPlan; Rows: the rows of the table (each with its SpeedRow
# in R); Set: the set that loads now; Load: the number of loads so far. The boxes of the layers are taken one time.
function New-SpeedTestState([string]$exe, [string]$model, [string]$ctx, [string[]]$base, [string]$mmproj, [bool]$noAgent, [bool]$fitOpt, [string]$boxNgl, [string]$boxMoe, $problems = @()) {
    return [pscustomobject]@{ Problems = @($problems); Exe = $exe; Model = $model; Ctx = $ctx; Base = $base; Mmproj = $mmproj; NoAgent = $noAgent
        FitOpt = $fitOpt; BoxNgl = $boxNgl; BoxMoe = $boxMoe; Note = $(if ($fitOpt) { '' } else { 'This llama-server does not know --fit-target: llama.cpp fits the layers one time, with 1024 MiB free (its default).' })
        Plan = [System.Collections.Generic.List[SpeedRow]]::new(); Rows = [System.Collections.Generic.List[object]]::new(); Set = $null; Load = 0
        Port = 0; Started = $null; Ask = $null; Asked = $null; Readings = [System.Collections.Generic.List[double]]::new(); Prompts = [System.Collections.Generic.List[double]]::new()
        Buffers = [System.Collections.Generic.List[string]]::new(); Lines = [System.Collections.Generic.List[string]]::new(); LoadLog = [LoadLog]::new(); Facts = $null }
}
# one row of the table. $readings: the speeds of the questions (the first is the warm-up), for the lowest and highest.
function New-SpeedResultRow($set, [bool]$loaded, [string]$why, [double]$gen = 0, [double]$prompt = 0, [double]$mib = 0, $fit = $null, $readings = @(), [switch]$Same) {
    $r = [SpeedRow]::new(); $r.Set = $set; $r.Loaded = $loaded; $r.Gen = $gen; $r.Prompt = $prompt; $r.GpuMiB = $mib; $r.Fit = $fit; $r.SamePlacement = [bool]$Same
    $counted = @(@($readings) | Select-Object -Skip 1)
    if ($counted.Count) { $r.GenLow = ($counted | Measure-Object -Minimum).Minimum; $r.GenHigh = ($counted | Measure-Object -Maximum).Maximum } else { $r.GenLow = $gen; $r.GenHigh = $gen }
    return [pscustomobject]@{ R = $r; Label = [SpeedPlan]::Label($set); Loaded = $loaded; Why = $why; Gen = $gen; Prompt = $prompt; GpuGB = [Math]::Round($mib / 1024, 1); Placement = [SpeedPlan]::Placement($r) }
}
function Add-SpeedRow($set, [bool]$loaded, [string]$why, [double]$gen = 0, [double]$prompt = 0, [double]$mib = 0, $fit = $null, $readings = @(), [switch]$Same) {
    $row = New-SpeedResultRow $set $loaded $why $gen $prompt $mib $fit $readings -Same:$Same
    $script:speedTest.Plan.Add($row.R); $script:speedTest.Rows.Add($row)
}
function Start-SpeedTest {
    $script:launchProblems = @()
    if (Test-LaunchRefused 'SpeedTest' 'work') { return }
    Set-ServerExe
    if (Test-LaunchRefused 'SpeedTest' 'model') { return }
    if (-not (Confirm-LaunchMemory 'SpeedTest')) { return }
    $model = [string]$ui.ModelBox.SelectedItem.Path
    $ctx = $ui.CtxBox.Text.Trim()
    # the arguments of Start, taken one time: a box that changes during the test does not change its loads
    $base = [string[]]@(Get-ServerArgs -NoExtra)
    # the load mode of the extra options: the box is not on the list then (Get-TuneArgs), and the extra options are not
    $lm = Get-LaunchLoadMode -SpeedTest
    if ($ui.ExtraBox.Text -match '(^|\s)(--load[-_]mode|-lm)(\s|=|$)' -and $lm -ne 'default') { $base += @('--load-mode', $lm) }
    $mi = [array]::IndexOf($base, '--mmproj')
    $exe = (Resolve-Path -LiteralPath $script:ServerExe).Path
    $script:speedTest = New-SpeedTestState $exe $model $ctx $base $(if ($mi -ge 0 -and $mi + 1 -lt $base.Count) { $base[$mi + 1] } else { '' }) (Test-ServerOption $exe '--no-agent') (Test-ServerOption $exe '--fit-target' '1024') (Get-LayersArg $ui.NglBox.Text) $ui.MoeBox.Text $script:launchProblems
    $script:speedBest = $null
    $ui.SpeedTestUseBtn.Visibility = 'Collapsed'; $ui.SpeedTestCancelBtn.Visibility = 'Visible'; $ui.SpeedTestBox.Visibility = 'Visible'
    Start-NextSpeedLoad
}
# Stops the test server and waits until its process ended (15 s at most), then drops its last lines. The next
# load must not start before that: the old process can still hold GPU memory, and its lines would count for
# the next load (review of pull request #2). A question that still runs is cancelled.
function Stop-SpeedServer {
    try { if ($script:testCts) { $script:testCts.Cancel() } } catch { }
    try { $script:testRunner.Stop() } catch { }
    try { if ($script:testRunner.P) { [void]$script:testRunner.P.WaitForExit(15000) } } catch { }
    try { $script:testRunner.WaitOutput(3000) } catch { }
    $gone = $null
    try { while ($script:testRunner.Lines.TryDequeue([ref]$gone)) { } } catch { }
}
function Start-NextSpeedLoad {
    $t = $script:speedTest
    Stop-SpeedServer
    $set = [SpeedPlan]::Next($t.Plan, $t.BoxNgl, $t.BoxMoe, $t.FitOpt)
    if (-not $set) { $t.Set = $null; Complete-SpeedTest; return }
    $t.Set = $set; $t.Load++
    $t.Port = Get-FreePort; $t.Started = Get-Date; $t.Ask = $null; $t.Readings.Clear(); $t.Prompts.Clear(); $t.Buffers.Clear(); $t.Lines.Clear(); $t.LoadLog.Reset(); $t.Facts = Get-MemoryFacts
    $spArgs = Get-SpeedArgs $t.Base $t.Port $set $t.NoAgent
    $script:launchProblems = @($t.Problems)     # the one question of the test, in the record of each load
    New-LaunchRecord 'SpeedTest' ("`"$($t.Exe)`" " + (($spArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' ')) $t.Facts "load $($t.Load) of at most $([SpeedPlan]::MaxLoads)"
    try { $script:testRunner.Start($t.Exe, $spArgs, (Split-Path $t.Exe), '', (Get-TestEnv)) }
    catch { Add-SpeedRow $set $false "the server did not start: $_"; Start-NextSpeedLoad; return }
    Show-SpeedTable "Load $($t.Load) of at most $([SpeedPlan]::MaxLoads)..."
}
# runs on the 300 ms timer while the speed test runs
function Update-SpeedTest {
    $t = $script:speedTest
    if (-not $t -or -not $t.Set) { return }
    $set = $t.Set
    $n = "Load $($t.Load) of at most $([SpeedPlan]::MaxLoads)"
    $line = $null; $placed = $false
    while ($script:testRunner.Lines.TryDequeue([ref]$line)) {
        if ($line -match 'buffer size') { $t.Buffers.Add($line) }
        if ($line -match 'MiB used') { $placed = $true }
        $t.Lines.Add($line); $t.LoadLog.Add($line); Add-LaunchLine $line
    }
    # a fitted set whose fit line has the MiB of an earlier set: the same placement, so it stops at once, no measurement
    if ($placed -and $set.Kind -eq 'fitted' -and -not $t.Ask) {
        $fit = [FitReport]::Parse($t.Lines)
        $same = [SpeedPlan]::SamePlacement($t.Plan, $fit)
        if ($same -ge 0) {
            Set-LaunchResult 'SpeedTest' 'same'
            Add-SpeedRow $set $false "the same placement as $([SpeedPlan]::Label($t.Plan[$same].Set)): stopped, no measurement" 0 0 0 $fit -Same
            Start-NextSpeedLoad; return
        }
    }
    if ($t.Ask) {
        if (-not $t.Ask.IsCompleted) {
            if (((Get-Date) - $t.Asked).TotalSeconds -gt 180) { Add-SpeedRow $set $true 'no answer in 3 minutes'; Start-NextSpeedLoad }
            return
        }
        $tm = $null
        try { if (-not $t.Ask.IsFaulted -and -not $t.Ask.IsCanceled -and $t.Ask.Result.IsSuccessStatusCode) { $tm = Read-SpeedTimings ($t.Ask.Result.Content.ReadAsStringAsync().GetAwaiter().GetResult()) } } catch { }
        if ($tm) {
            $t.Readings.Add($tm.Gen); $t.Prompts.Add($tm.Prompt)
            # three questions; the first is a warm-up and does not count (section 7 of the brief)
            if ($t.Readings.Count -lt 3) { Send-SpeedQuestion $t; Show-SpeedTable "${n}: question $($t.Readings.Count + 1) of 3..."; return }
            Add-SpeedRow $set $true '' ([SpeedPlan]::Speed($t.Readings)) ([SpeedPlan]::Speed($t.Prompts)) (Get-SpeedGpuMiB @($t.Buffers)) ([FitReport]::Parse($t.Lines)) @($t.Readings)
        }
        elseif (-not $script:testRunner.Running) { Add-SpeedRow $set $false 'the server stopped during the question' }
        else { Add-SpeedRow $set $true 'the answer had no timings' }
        Start-NextSpeedLoad; return
    }
    $secs = [int]((Get-Date) - $t.Started).TotalSeconds
    if (-not $script:testRunner.Running) {
        # the last lines can come after the process ended
        try { $script:testRunner.WaitOutput(2000) } catch { }
        while ($script:testRunner.Lines.TryDequeue([ref]$line)) { if ($line -match 'buffer size') { $t.Buffers.Add($line) }; $t.Lines.Add($line); $t.LoadLog.Add($line); Add-LaunchLine $line }
        $failNow = Get-LoadFailure $t.LoadLog $script:testRunner.ExitCode $t.Facts
        Set-LaunchResult 'SpeedTest' 'exited' $script:testRunner.ExitCode $failNow
        Add-SpeedRow $set $false (Format-LoadFailure $failNow)
        Start-NextSpeedLoad; return
    }
    if ($secs -gt 900) { Set-LaunchResult 'SpeedTest' 'timeout'; Add-SpeedRow $set $false 'it did not load in 15 minutes'; Start-NextSpeedLoad; return }
    if ((Get-LlamaHealth ([string]$t.Port)) -ne 'ready') { Show-SpeedTable "${n}: $secs s"; return }
    Set-LaunchResult 'SpeedTest' 'ready'
    # the answer must come from the server that this test started
    $owner = Get-PortOwner ([string]$t.Port)
    if (-not $owner.Found -or -not $owner.Proc -or $owner.Proc.Id -ne $script:testRunner.P.Id) { Add-SpeedRow $set $false 'another program answered on the test port'; Start-NextSpeedLoad; return }
    # Tools off: only an answer of 403 at /tools says so, as for the Setup test. Any other answer stops the whole
    # test before a question (Codex review F5): a config.ini with MCP servers can turn tools on.
    $toolsRow = Get-TestToolsRow $(try { (Get-Text "http://127.0.0.1:$($t.Port)/tools").Code } catch { 0 })
    if ($toolsRow.State -ne 'ok') {
        Add-SpeedRow $set $true "stopped before the question: $($toolsRow.Name)"
        Complete-SpeedTest "The test stopped: $($toolsRow.Name) ($($toolsRow.Detail)). No question was sent." -Stopped
        return
    }
    Send-SpeedQuestion $t
    Show-SpeedTable "${n}: it loaded, and it answers..."
}
# one question; each one starts with its number, so no question takes its prompt from the cache of the one before
function Send-SpeedQuestion($t) {
    $t.Ask = Start-TestQuestion $t.Port ("Question $($t.Readings.Count + 1). " + $script:speedPrompt + ' Now write a story of five sentences about a lighthouse.') 128
    $t.Asked = Get-Date
}
function Complete-SpeedTest([string]$text = 'The test is complete.', [switch]$Stopped) {
    Stop-SpeedServer
    $t = $script:speedTest; $script:speedTest = $null
    if (-not $t) { return }
    # a test that stopped offers no set
    $script:speedBest = if ($Stopped) { $null } else { Get-SpeedBest $t.Rows }
    $note = [SpeedPlan]::MarkNote($t.Plan)
    $script:speedFor = [pscustomobject]@{ Model = [string]$t.Model; Ctx = [string]$t.Ctx; Mmproj = [string]$t.Mmproj }
    $ui.SpeedTestCancelBtn.Visibility = 'Collapsed'
    $ui.SpeedTestUseBtn.Visibility = if ($script:speedBest) { 'Visible' } else { 'Collapsed' }
    # with no marked set, the summary says whether a set loaded: a set that loaded and gave no speed (a question that
    # failed) names its reason (nit 6 of the review of 25a830f). It never says that the sets loaded: some may not have.
    # A measured row whose answers gave the speed 0 has no reason: then the sentence says that.
    $noSpeed = @($t.Rows | Where-Object { $_.Loaded -and $_.Gen -le 0 })
    $done = if ($Stopped) { $text } elseif ($script:speedBest) { "$text The marked set (>) is the best one that loaded. Use these settings writes it on this page.$(if ($note) { ' ' + $note })" }
            elseif ($noSpeed.Count) { "$text No set gave a speed. $(if ($noSpeed[0].Why) { "The test question failed: $($noSpeed[0].Why.TrimEnd('.'))." } else { 'The answers of the test question gave a speed of 0.' })" }
            else { "$text No set loaded at this context size." }
    $script:speedDoneText = if ($t.Note) { "$done $($t.Note)" } else { $done }
    Show-SpeedTable $script:speedDoneText $t
    Update-SpeedUseBtn
}
# Use these settings fits only the model, the context size and the picture file of the test (Codex review F6):
# for another one, the test measured nothing. The button and its click both ask this.
$script:speedFor = $null; $script:speedDoneText = ''
function Test-SpeedResultFits {
    $f = $script:speedFor
    if (-not $f -or -not $script:speedBest) { return $false }
    $model = [string]$ui.ModelBox.SelectedItem.Path
    $mm = if ($ui.VisionChk.IsChecked -and $model) { [string](Get-ModelMmproj $model) } else { '' }
    return ($model -ceq $f.Model -and $ui.CtxBox.Text.Trim() -ceq $f.Ctx -and $mm -ceq $f.Mmproj)
}
$script:speedUseOff = 'Use these settings is off: the model, the context size or Images changed after the test. Put them back, or run the test again.'
function Update-SpeedUseBtn {
    if (-not $script:speedBest -or $ui.SpeedTestUseBtn.Visibility -ne 'Visible') { return }
    $ok = Test-SpeedResultFits
    if ($ui.SpeedTestUseBtn.IsEnabled -ne $ok) { $ui.SpeedTestUseBtn.IsEnabled = $ok }
    # the page says why the button is off, and the text of the test comes back when it is on again
    if (-not $ok -and $ui.SpeedTestText.Text -cne $script:speedUseOff) { $ui.SpeedTestText.Text = $script:speedUseOff }
    elseif ($ok -and $ui.SpeedTestText.Text -ceq $script:speedUseOff) { $ui.SpeedTestText.Text = $script:speedDoneText }
}
function Stop-SpeedTest {
    if (-not $script:speedTest) { return }
    Set-LaunchResult 'SpeedTest' 'stopped'
    try { if ($script:testCts) { $script:testCts.Cancel() } } catch { }
    Complete-SpeedTest 'The test was cancelled.' -Stopped
}
function Show-SpeedTable([string]$status, $t = $script:speedTest) {
    if ($status) { $ui.SpeedTestText.Text = $status }
    if (-not $t) { return }
    $best = Get-SpeedBest $t.Rows
    $inv = [Globalization.CultureInfo]::InvariantCulture
    $lines = [System.Collections.Generic.List[string]]::new()
    # the mark is the sign "> " at the start of its row, so a narrow window shows it too; the other rows and the
    # header start with two spaces, and the column of the labels stays straight
    $lines.Add('  set                                  generation (low to high)    prompt t/s   GPU       what llama.cpp did')
    foreach ($r in $t.Rows) {
        $head = $(if ($r -eq $best) { '> ' } else { '  ' }) + ('{0,-36}' -f $r.Label)
        $row = if ($r.R.SamePlacement) { "$head stopped: $($r.Why)" -replace 'stopped: stopped: ', 'stopped: ' }
               elseif (-not $r.Loaded) { "$head did not load: $($r.Why)" }
               elseif ($r.Gen -le 0) { "$head loaded, no speed: $($r.Why)" }
               else { [string]::Format($inv, '{0} {1,5:N1} t/s ({2:N1} to {3:N1})   {4,9:N1}   {5}   {6}', $head, $r.Gen, $r.R.GenLow, $r.R.GenHigh, $r.Prompt, $(if ($r.R.GpuMiB -lt 0) { 'GPU not read' } else { [string]::Format($inv, '{0,4:N1} GB', $r.GpuGB) }), $r.Placement) }
        $lines.Add($row)
    }
    $ui.SpeedTestBox.Text = $lines -join "`r`n"
}
# the button follows the test of its click (Test-WorkRuns), and a server that runs
function Update-SpeedTestBtn {
    $on = (-not (Test-WorkRuns)) -and $script:state -notin 'Loading', 'Ready'
    if ($ui.SpeedTestBtn.IsEnabled -ne $on) { $ui.SpeedTestBtn.IsEnabled = $on }
}

function Set-StartSettings {
    if (-not $script:testSettings) { return }
    $changed = [System.Collections.Generic.List[string]]::new()
    foreach ($f in @(
            @{ Box = 'NglBox'; Value = $script:testSettings.Ngl; Name = 'layers on the GPU' },
            @{ Box = 'MoeBox'; Value = $script:testSettings.Moe; Name = 'expert layers on the CPU' },
            @{ Box = 'ThreadsBox'; Value = $script:testSettings.Threads; Name = 'threads' })) {
        # written each time, and compared with case: llama.cpp does not read "AUTO" as "auto"
        $old = $ui[$f.Box].Text.Trim(); $new = [string]$f.Value
        if ($old -cne $new) { $changed.Add("$($f.Name) from $(if ($old) { $old } else { 'empty' }) to $new") }
        $ui[$f.Box].Text = $new
    }
    Save-Settings
    $ui.SetupUseBtn.Visibility = 'Collapsed'
    $ctx = "The context size stays at $($ui.CtxBox.Text.Trim())."
    $ui.SetupText.Text = if ($changed.Count) { "Performance page: $($changed -join ', '). $ctx This applies at the next start of the server." } else { "The Performance page already has these settings. $ctx" }
}

# a text for a person who helps: tools, versions, hardware, the test and the end of the log. No key is in it.
function Get-SetupReport {
    $hw = if ($script:setupHw) { $script:setupHw } else { Get-Hardware ([System.IO.Path]::GetPathRoot($env:SystemRoot)) }
    $rows = if ($script:setupRows.Count) { $script:setupRows } else { Get-SetupTools $hw }
    $ver = Get-BuiltVersion
    $note = Get-Content -LiteralPath (Join-Path $script:ProgramsDir 'release.txt') -ErrorAction Ignore | Select-Object -First 1
    $out = [System.Collections.Generic.List[string]]::new()
    $out.Add("Forge setup report, $(Get-Date -Format 'yyyy-MM-dd HH:mm')")
    $out.Add("Windows: $([Environment]::OSVersion.Version)")
    $out.Add("Hardware: $(Format-Hardware $hw)")
    $out.Add(''); $out.Add('Tools:')
    foreach ($r in $rows) { $out.Add(('  {0,-8} {1}  {2}' -f $(if (-not $r.Needed -and $r.State -ne 'found') { 'n/a' } else { $r.State }), $r.Name, $r.Version)) }
    $out.Add(''); $out.Add("Server program: $(if ($script:ServerExe) { $script:ServerExe } else { 'none' })")
    $out.Add("Version: $(if ($ver) { "$($ver.Version) build $($ver.Build) commit $($ver.Commit)" } else { 'does not run or is not there' })")
    if ($note) { $out.Add("Ready programs: $note") }
    $out.Add("llama.cpp folder: $(if ($script:RepoDir) { $script:RepoDir } else { 'none' })")
    $out.Add("Models found: $($ui.ModelBox.Items.Count) in $ModelsDir")
    $out.Add(''); $out.Add('Test:')
    if ($script:testRows.Count) { foreach ($r in $script:testRows) { $out.Add(('  {0,-7} {1}  {2}' -f $r.State, $r.Name, $r.Detail)) } } else { $out.Add('  not run') }
    $out.Add(''); $out.Add('End of the Setup log:')
    foreach ($l in @(($ui.SetupLog.Text -split "`r?`n") | Where-Object { $_ } | Select-Object -Last 60)) { $out.Add("  $l") }
    return ($out -join "`r`n")
}

function Save-SetupReport {
    $dlg = [Microsoft.Win32.SaveFileDialog]::new()
    $dlg.FileName = 'Forge-setup-report.txt'; $dlg.Filter = 'Text file (*.txt)|*.txt'
    $dlg.InitialDirectory = [Environment]::GetFolderPath('Desktop')
    if (-not $dlg.ShowDialog($win)) { return }
    Set-Content -LiteralPath $dlg.FileName -Value (Get-SetupReport) -Encoding utf8
    $ui.SetupText.Text = "The report is in $($dlg.FileName)"
}

# ---------------------------------------------------------------------------
# The Models page: lists from Hugging Face, the details of one model, favorites,
# the models on this computer, and the download of a model.
# All requests run in the background; the task timer reads the answers.
# Forge sends no key and no account data to Hugging Face.
# ---------------------------------------------------------------------------

$script:hfSite = 'https://huggingface.co'
$script:hfDataSite = 'https://datasets-server.huggingface.co'
$script:hfClient = $null
$script:hfJobs = @{}                # kind -> the one request of that kind that is open
$script:hfCache = @{}               # repo -> its details, for this session (never a failure)
$script:hfFail = @{}                # repo -> why its details could not be read, and when
$script:hfReadme = @{}              # repo -> the start of its model page as plain text ('' = it has none)
$script:hfReadmeFail = @{}          # repo -> $true: the last request for its description failed
$script:hfSlowUntil = [datetime]::MinValue   # after a 429: no background request before this time
$script:mExcerpt = $null; $script:mExcerptRepo = ''; $script:mShown = ''
$script:fitQueue = [System.Collections.Generic.Queue[string]]::new()
$script:mTab = ''; $script:mQuery = ''; $script:mCursor = ''; $script:mSelected = ''
$script:mItems = @()
$script:lastHash = ''
$script:modelsFile = Join-Path $dataDir 'models.json'
$script:mTabs = [ordered]@{ Coding = 'Coding'; Trending = 'Trending'; Downloads = 'Most downloaded'; Likes = 'Most liked'; Updated = 'Updated'; Favorites = 'Favorites'; Local = 'On this computer' }

# owner/name, with the characters that Hugging Face permits; nothing that can change the address
function Test-HfName([string]$text) {
    return [bool]($text -match '^[A-Za-z0-9][A-Za-z0-9._-]{0,95}/[A-Za-z0-9][A-Za-z0-9._-]{0,95}$' -and $text -notmatch '\.\.')
}

# search words: letters, digits, spaces and . _ - only, so nothing else gets into the address
function Test-HfQuery([string]$text) { return [bool]($text -match '^[A-Za-z0-9][A-Za-z0-9 ._-]{1,59}$') }

# ---- the file with the favorites and the models folder ----

function Get-ModelsData {
    $d = @{ modelsDir = ''; favorites = @(); parts = @{}; files = @{} }
    try {
        $o = Get-Content -LiteralPath $script:modelsFile -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable
        if ($o.modelsDir -is [string]) { $d.modelsDir = $o.modelsDir }
        # an entry that is not a plain owner/name is dropped
        $d.favorites = @($o.favorites | Where-Object { $_ -is [System.Collections.IDictionary] -and (Test-HfName ([string]$_.repo)) } | ForEach-Object { @{ repo = [string]$_.repo; saved = [string]$_.saved } })
        if ($o.parts -is [System.Collections.IDictionary]) { foreach ($k in $o.parts.Keys) { if (Test-HfName ([string]$o.parts[$k])) { $d.parts[[string]$k] = [string]$o.parts[$k] } } }
        # the record of a checked file (Set-FileRecord); a record that is not complete is dropped
        if ($o.files -is [System.Collections.IDictionary]) {
            foreach ($k in $o.files.Keys) {
                $r = $o.files[$k]
                try {
                    if ($r -is [System.Collections.IDictionary] -and (Test-HfName ([string]$r.repo)) -and [string]$r.sha256 -cmatch '^[0-9a-f]{64}$') {
                        $d.files[[string]$k] = @{ repo = [string]$r.repo; sha256 = [string]$r.sha256; size = [long]$r.size; written = [long]$r.written }
                    }
                } catch { }
            }
        }
    } catch { }
    return $d
}

function Save-ModelsData($d) {
    if (Test-UserFileBlocked $script:modelsFile) { return }     # a test run does not write the file of the user
    $d | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $script:modelsFile -Encoding utf8
}

function Get-Favorites { return @((Get-ModelsData).favorites | ForEach-Object { $_.repo }) }

function Set-Favorite([string]$repo, [bool]$on) {
    if (-not (Test-HfName $repo)) { return }
    $d = Get-ModelsData
    $d.favorites = @($d.favorites | Where-Object { $_.repo -ne $repo })
    if ($on) { $d.favorites = @(@{ repo = $repo; saved = (Get-Date -Format 'yyyy-MM-dd') }) + $d.favorites }
    Save-ModelsData $d
}

function Set-PartSource([string]$partPath, [string]$repo) {
    $d = Get-ModelsData
    if ($repo) { $d.parts[$partPath] = $repo } else { $d.parts.Remove($partPath) }
    Save-ModelsData $d
}

# The folder of a model: <models folder>\<owner>\<name>, as on huggingface.co/<owner>/<name>. Two
# publishers can use one repository name and one file name, so the owner is a part of the folder.
function Get-ModelDir([string]$repo) {
    if (-not (Test-HfName $repo)) { throw "not a model name: $repo" }
    $o, $n = $repo -split '/'
    return (Join-Path (Join-Path $ModelsDir $o) $n)
}

# Before 2026-12-08 Forge put a model in <models folder>\<name>, without the owner.
function Get-LegacyModelDir([string]$repo) { return (Join-Path $ModelsDir ($repo -split '/')[1]) }

# The record of a file that certutil checked: its repository, SHA-256, size and time of writing. A file
# counts as a file of a model only with a record of that model, and only while it stays as it was.
function Set-FileRecord([string]$path, [string]$repo, [string]$sha, [long]$size) {
    $it = Get-Item -LiteralPath $path -ErrorAction Stop
    $d = Get-ModelsData
    $d.files[$path] = @{ repo = $repo; sha256 = $sha.ToLowerInvariant(); size = $size; written = $it.LastWriteTimeUtc.Ticks }
    Save-ModelsData $d
}

function Test-FileRecord($rec, [string]$repo, $f, [string]$path) {
    if (-not $rec -or $rec.repo -ne $repo -or [string]$rec.sha256 -cne ([string]$f.sha).ToLowerInvariant() -or [long]$rec.size -ne [long]$f.size) { return $false }
    $it = Get-Item -LiteralPath $path -ErrorAction Ignore
    return [bool]($it -and $it.Length -eq [long]$f.size -and $it.LastWriteTimeUtc.Ticks -eq [long]$rec.written)
}

# One row for each file that a model needs: its parts and, for a vision model with no picture file in
# its folder, the picture file (mmproj) of the repository. The details, the download, the disk check and
# Check it read these rows (review findings 2, 4 and 5). State: verified (a record fits), unknown (a file
# with no record), part, check (a full part: only certutil is left), restart (a part too large) or missing.
# Dir is <models>\owner\name, or the old <models>\name when Check it found every part of the model there.
# Other: files with these names in the old folder that no record ties to this model.
function Get-ModelFileState($model, [string]$repo) {
    $new = Get-ModelDir $repo; $old = Get-LegacyModelDir $repo
    $rec = (Get-ModelsData).files
    $oldOk = @($model.Files).Count -gt 0 -and @($model.Files | Where-Object { $p = Join-Path $old $_.name; -not (Test-FileRecord $rec[$p] $repo $_ $p) }).Count -eq 0
    $dir = if ($oldOk) { $old } else { $new }
    $need = @($model.Files)
    # The picture file (mmproj) of a vision model: a picture file of this repository with a fitting record in
    # the folder counts. Else the one that Select-Mmproj chose is required. Any other mmproj file can belong to
    # another model, so it does not count (review: a model was ready with the picture file of another model).
    $hd = if ($script:hfCache.ContainsKey($repo)) { $script:hfCache[$repo] } else { $null }
    $mmAll = @($hd.Mmprojs | Where-Object { $_ })
    $mmOk = @($mmAll | Where-Object { $p = Join-Path $dir $_.name; Test-FileRecord $rec[$p] $repo $_ $p })
    if ($hd.Mmproj -and -not $mmOk.Count) { $need += $hd.Mmproj }
    $rows = foreach ($f in $need) {
        $final = Join-Path $dir $f.name; $part = $final + '.part'
        $have = if (Test-Path -LiteralPath $part) { [long](Get-Item -LiteralPath $part).Length } else { [long]0 }
        $state = if (Test-Path -LiteralPath $final) { if (Test-FileRecord $rec[$final] $repo $f $final) { 'verified' } else { 'unknown' } }
                 elseif (Test-Path -LiteralPath $part) { switch (Get-PartAction $have ([long]$f.size)) { 'check' { 'check' } 'restart' { 'restart' } default { 'part' } } }
                 else { 'missing' }
        [pscustomobject]@{ Name = $f.name; Rel = $f.rel; Size = [long]$f.size; Sha = $f.sha; Path = $final; Have = $have; State = $state }
    }
    $other = if ($oldOk) { @() } else {
        @($model.Files | ForEach-Object {
            $p = Join-Path $old $_.name
            if ((Test-Path -LiteralPath $p) -and -not (Test-FileRecord $rec[$p] $repo $_ $p)) { [pscustomobject]@{ Name = $_.name; Size = [long]$_.size; Sha = $_.sha; Path = $p } }
        })
    }
    # another picture file of this repository in the folder, with no fitting record: Check it reads it
    if (-not $mmOk.Count) {
        $other = @($other) + @($mmAll | Where-Object { $_.name -ne $hd.Mmproj.name } | ForEach-Object {
            $p = Join-Path $dir $_.name
            if ((Test-Path -LiteralPath $p) -and -not (Test-FileRecord $rec[$p] $repo $_ $p)) { [pscustomobject]@{ Name = $_.name; Size = [long]$_.size; Sha = $_.sha; Path = $p } }
        })
    }
    return [pscustomobject]@{ Dir = $dir; Rows = @($rows); Other = @($other) }
}

# The bytes that a download still needs on the disk (review finding 5): a checked file stays, a full part
# needs only certutil, curl goes on at the end of a part, and the rest comes in full. A part counts also
# next to a file with no fitting record: the old files stay until every new file passed (Complete-ModelSwap),
# so an update needs the space of the old and the new files together.
function Get-DownloadNeed($rows) {
    $need = [long]0
    foreach ($r in @($rows)) {
        if ($r.State -eq 'verified') { continue }
        $need += if ($r.Have -gt 0) { switch (Get-PartAction $r.Have $r.Size) { 'check' { 0 } 'restart' { $r.Size } default { $r.Size - $r.Have } } } else { $r.Size }
    }
    return $need
}

# ---- pure helpers: text and numbers ----

function Format-Count([double]$n) {
    if ($n -ge 1e9) { return ('{0:N1} B' -f ($n / 1e9)) }
    if ($n -ge 1e6) { return ('{0:N1} M' -f ($n / 1e6)) }
    if ($n -ge 1e3) { return ('{0:N0} k' -f ($n / 1e3)) }
    return ('{0:N0}' -f $n)
}

# The age of a date in words. ConvertFrom-Json gives a DateTime for a date in the answer; a text is read as UTC.
# Whole days, months and years count, so 14 hours is "today".
function Format-Age($when) {
    $t = $null
    if ($when -is [datetime]) { $t = if ($when.Kind -eq 'Unspecified') { [datetime]::SpecifyKind($when, 'Utc') } else { $when.ToUniversalTime() } }
    else {
        $v = [datetime]::MinValue
        $style = [System.Globalization.DateTimeStyles]::AdjustToUniversal -bor [System.Globalization.DateTimeStyles]::AssumeUniversal
        if (-not [datetime]::TryParse([string]$when, [cultureinfo]::InvariantCulture, $style, [ref]$v)) { return '' }
        $t = $v
    }
    $days = [int][math]::Floor(([datetime]::UtcNow - $t).TotalDays)
    if ($days -lt 1) { return 'today' }
    if ($days -lt 60) { return $(if ($days -eq 1) { '1 day ago' } else { "$days days ago" }) }
    $months = [int][math]::Floor($days / 30)
    if ($days -lt 730) { return "$months months ago" }
    return "$([int][math]::Floor($days / 365)) years ago"
}

# The start of a model page as plain text. The text comes from a stranger:
# Forge never renders it, and never gives it to the browser part.
function Get-PlainExcerpt([string]$markdown, [int]$max = 600) {
    $t = $markdown -replace '(?s)\A\s*---.*?\n---', ' '
    # an HTML tag can be long (a picture with a long address); [^>]* has no limit and no backtracking
    $t = $t -replace '(?s)<!--.*?-->', ' ' -replace '(?s)```.*?```', ' ' -replace '<[A-Za-z/!][^>]*>', ' ' -replace '<[A-Za-z/!][^>]*$', ' '
    $t = $t -replace '!\[[^\]]*\]\([^)]*\)', ' ' -replace '\[([^\]]*)\]\([^)]*\)', '$1' -replace '\[([^\]]*)\]\[[^\]]*\]', '$1'
    $t = $t -replace '[#*_`>|~]', ' ' -replace '[\x00-\x1F\x7F]', ' ' -replace '\s+', ' '
    $t = $t.Trim()
    if ($t.Length -gt $max) { $t = $t.Substring(0, $max).TrimEnd() + '...' }
    return $t
}

# what to do with a part file before a download: 'download', 'check' (it is complete) or 'restart' (it is not this file)
function Get-PartAction([long]$have, [long]$size) {
    if ($have -eq $size) { return 'check' }
    if ($have -gt $size) { return 'restart' }
    return 'download'
}

# ---- pure helpers: the answers of Hugging Face ----

# $sort: trendingScore, downloads, likes or lastModified. The gguf data of each entry comes with the list.
function Get-HfListUri([string]$sort, [string]$query, [string]$cursor) {
    if ($sort -notin 'trendingScore', 'downloads', 'likes', 'lastModified') { $sort = 'downloads' }
    $u = "$($script:hfSite)/api/models?filter=gguf&sort=$sort&direction=-1&limit=30" + '&expand[]=gguf&expand[]=pipeline_tag&expand[]=gated&expand[]=downloads&expand[]=likes&expand[]=lastModified'
    if ($query -and (Test-HfQuery $query)) { $u += '&search=' + [uri]::EscapeDataString($query) }
    if ($cursor -match '^[A-Za-z0-9%=_.~+/-]{1,2000}$') { $u += '&cursor=' + $cursor }
    return $u
}

# the cursor of the next page, from the Link header: <...&cursor=XYZ>; rel="next"
function Get-HfNextCursor([string]$link) {
    if ($link -match '<[^>]*[?&]cursor=([^&>]+)[^>]*>\s*;\s*rel="next"') { return $Matches[1] }
    return ''
}

function Get-HfFlags($gguf, [string]$pipeline, $gated) {
    $tpl = [string]$gguf.chat_template
    return [pscustomobject]@{
        Chat = [bool]$tpl
        Tools = [bool]($tpl -match '\btools?\b|tool_call')      # the chat template has a part for tool calls
        Vision = $pipeline -eq 'image-text-to-text'
        Gated = [bool]($gated -and "$gated" -ne 'False')
        Arch = [string]$gguf.architecture
        Ctx = [long]$(if ("$($gguf.context_length)" -match '^\d+$') { $gguf.context_length } else { 0 })
        Params = [double]$(if ("$($gguf.total)" -match '^\d+$') { $gguf.total } else { 0 })
    }
}

# The entries of a list that Forge can run as a chat or coding model: they have a chat template.
# $loose (a search): also keep a model whose list data shows no chat template, when its task is one
# that writes text, or when it gives no task. An allow-list: embedding, image and audio models stay out.
$script:textTasks = @('', 'text-generation', 'text2text-generation', 'image-text-to-text', 'conversational', 'any-to-any')
function Select-HfList($entries, [bool]$loose = $false) {
    return @($entries | Where-Object { -not $_.private -and (Test-HfName ([string]$_.id)) } | ForEach-Object {
        $f = Get-HfFlags $_.gguf ([string]$_.pipeline_tag) $_.gated
        if ($f.Chat -or ($loose -and [string]$_.pipeline_tag -in $script:textTasks)) { [pscustomobject]@{ Repo = [string]$_.id; Downloads = [double]$_.downloads; Likes = [double]$_.likes; Updated = $_.lastModified; Flags = $f } }
    })
}

# For the Coding tab: the models of a list page that can call tools. Models with "code" or "dev" in
# the name come first; the order inside each group stays (most downloaded first).
function Select-CodingModels($items) {
    $tools = @($items | Where-Object { $_.Flags.Tools })
    $named = @($tools | Where-Object { $_.Repo -match '(?i)code|coder|coding|devstral|dev-' })
    return @($named) + @($tools | Where-Object { $_ -notin $named })
}

# The GGUF files of a model: in its top folder, or one folder down (some models keep each size in a folder).
# A file is used only when its path is plain and it has a SHA-256. "name" is the file name on this computer,
# "rel" is its path on Hugging Face. When two files have the same name, the one in the top folder is used.
function Select-HfFiles($entries) {
    $all = @($entries | Where-Object {
        $_.type -eq 'file' -and [string]$_.path -match '^(?:[A-Za-z0-9][A-Za-z0-9._-]*/)?[A-Za-z0-9][A-Za-z0-9._-]*\.gguf$' -and [string]$_.path -notmatch '\.\.' -and [long]$_.size -gt 0 -and [string]$_.lfs.oid -match '^[0-9a-fA-F]{64}$'
    } | ForEach-Object { [pscustomobject]@{ name = ([string]$_.path -split '/')[-1]; rel = [string]$_.path; size = [long]$_.size; sha = ([string]$_.lfs.oid).ToLowerInvariant() } })
    $seen = @{}
    foreach ($f in ($all | Sort-Object { $_.rel -match '/' }, rel)) { if (-not $seen.ContainsKey($f.name)) { $seen[$f.name] = $f } }
    return @($seen.Values | Sort-Object name)
}

# One entry for each model: the parts of a split model go together. Files for images (mmproj) and imatrix data are not models.
function Group-HfModels($files) {
    $groups = [ordered]@{}
    foreach ($f in ($files | Sort-Object name)) {
        if ($f.name -like 'mmproj*' -or (Test-NotAModelName $f.name)) { continue }
        $key = if ($f.name -match '^(.*)-\d{5}-of-(\d{5})\.gguf$') { "$($Matches[1])|$($Matches[2])" } else { $f.name }
        if (-not $groups.Contains($key)) { $groups[$key] = [System.Collections.Generic.List[object]]::new() }
        $groups[$key].Add($f)
    }
    $out = foreach ($k in $groups.Keys) {
        $parts = @($groups[$k]); $want = if ($k -match '\|(\d{5})$') { [int]$Matches[1] } else { 1 }
        if ($parts.Count -ne $want) { continue }          # a split model with a part missing
        [pscustomobject]@{ Name = ($k -replace '\|\d{5}$', '') -replace '\.gguf$', ''; Files = $parts; Bytes = [long](($parts | Measure-Object size -Sum).Sum) }
    }
    return @($out | Sort-Object Bytes)
}

# 'fits' = all of it on the GPU; 'partly' = GPU and RAM together; 'too large'. The file size plus 15% for the work memory.
function Get-ModelFit([long]$bytes, [int]$vramMiB, [int]$ramGB, [bool]$shared = $false) {
    $need = $bytes * 1.15
    $gpu = [math]::Max(0.0, ([double]$vramMiB * 1MB) - 1GB)          # the desktop uses approximately 1 GB
    $ram = [math]::Max(0.0, ([double]$ramGB * 1GB) * 0.8)
    if ($vramMiB -gt 0 -and $need -le $gpu) { return [pscustomobject]@{ State = 'fits'; Text = 'all of it goes on the GPU' } }
    # a GPU in the processor uses the RAM: the two parts are not added, the larger one is the limit
    $total = if ($shared) { [math]::Max($gpu, $ram) } else { $gpu + $ram }
    if ($need -le $total) { return [pscustomobject]@{ State = 'partly'; Text = $(if ($vramMiB -gt 0) { 'part of it goes to the RAM, slower' } elseif ($vramMiB -lt 0) { 'the GPU memory is known after llama.cpp is installed' } else { 'runs from the RAM on the CPU' }) } }
    return [pscustomobject]@{ State = 'too large'; Text = 'more than the GPU memory and the RAM together' }
}

# The model of a list that is best for this computer: the largest one that fits on the GPU,
# else the largest one that fits with the RAM. $null when all are too large.
function Get-BestFit($models, $hw) {
    foreach ($want in 'fits', 'partly') {
        $pick = @($models | Where-Object { (Get-ModelFit $_.Bytes $hw.VramMiB $hw.RamGB ([bool]$hw.Shared)).State -eq $want } | Sort-Object Bytes -Descending | Select-Object -First 1)
        if ($pick.Count) { return [pscustomobject]@{ State = $want; Model = $pick[0] } }
    }
    return $null
}

# the picture file that goes with a vision model: the f16 one when there is a choice, else the smallest
function Select-Mmproj($files) {
    $mm = @($files | Where-Object { $_.name -like 'mmproj*' })
    if (-not $mm.Count) { return $null }
    $f16 = @($mm | Where-Object { $_.name -match '(?i)f16' } | Select-Object -First 1)
    if ($f16.Count) { return $f16[0] }
    return ($mm | Sort-Object size | Select-Object -First 1)
}

# The details of one model, from /api/models/<repo>?blobs=true (sizes and SHA-256 of all files in one answer).
function Convert-HfDetail($o) {
    $repo = [string]$o.id
    if (-not (Test-HfName $repo)) { return $null }
    $entries = @($o.siblings | ForEach-Object { [pscustomobject]@{ type = 'file'; path = [string]$_.rfilename; size = $_.size; lfs = [pscustomobject]@{ oid = [string]$_.lfs.sha256 } } })
    $files = @(Select-HfFiles $entries)
    $lic = [string]$o.cardData.license; if ($lic.Length -gt 40) { $lic = $lic.Substring(0, 40) }
    $base = @($o.cardData.base_model | ForEach-Object { [string]$_ } | Where-Object { Test-HfName $_ } | Select-Object -First 2) -join ', '
    return [pscustomobject]@{
        Repo = $repo; License = ($lic -replace '[^A-Za-z0-9 ._+-]', ''); Base = $base
        Downloads = [double]$o.downloads; Likes = [double]$o.likes; Updated = $o.lastModified
        Flags = (Get-HfFlags $o.gguf ([string]$o.pipeline_tag) $o.gated)
        Models = @(Group-HfModels $files); Mmproj = (Select-Mmproj $files); Mmprojs = @($files | Where-Object { $_.name -like 'mmproj*' })
    }
}

# the test runs use this; the page asks in the background
function Get-HfModels([string]$repo) {
    if (-not (Test-HfName $repo)) { throw 'the name must have the form owner/name' }
    $o = Invoke-RestMethod -Uri "$($script:hfSite)/api/models/$repo`?blobs=true" -Headers @{ 'User-Agent' = 'Forge' } -TimeoutSec 25
    $d = Convert-HfDetail $o
    if (-not $d) { throw 'the answer names a different model' }
    $script:hfCache[$repo] = $d
    return @($d.Models)
}

# ---- the list of datasets ----

$script:dTabs = 'Chat', 'Questions', 'Code', 'Most downloaded'
$script:dTab = ''; $script:dQuery = ''; $script:dCursor = ''; $script:dStatus = ''
$script:dItems = @()
$script:dByName = @{}    # one row per name in this list, including names to keep private
$script:dCache = @{}     # only final viewer answers, by owner/name
$script:dQueue = [System.Collections.Generic.Queue[object]]::new()
$script:dSlowUntil = [datetime]::MinValue

# Apply the same limit to the Link header and to the address of the next page.
function Test-DatasetCursor([string]$cursor) { return $cursor -cmatch '^[A-Za-z0-9%=_.~+/-]{1,2000}\z' }

# Each tab asks a fixed question. Only Search uses the words in the box.
function Get-DatasetListUri([string]$tab, [string]$query, [string]$cursor) {
    $search = ''
    switch -CaseSensitive ($tab) {
        'Chat'            { $filter = 'task_categories:text-generation' }
        'Questions'       { $filter = 'task_categories:question-answering' }
        'Code'            { $filter = 'task_categories:text-generation'; $search = 'code' }
        'Most downloaded' { $filter = 'modality:text' }
        'Search'          {
            $filter = 'modality:text'
            if (Test-HfQuery $query) { $search = [uri]::EscapeDataString($query) }
        }
        default { return '' }
    }
    $u = "$($script:hfSite)/api/datasets?filter=$filter&sort=downloads&direction=-1&limit=30" + '&expand[]=gated&expand[]=downloads&expand[]=likes&expand[]=tags&expand[]=private'
    if ($search) { $u += '&search=' + $search }
    if (Test-DatasetCursor $cursor) { $u += '&cursor=' + $cursor }
    return $u
}

function Test-DatasetRepo($name) {
    return ($name -is [string] -and (Test-HfName $name) -and $name -notmatch '\s')
}

# The trainer also treats the four separators from U+001C to U+001F as spaces.
function Test-DatasetName($name) {
    return ($name -is [string] -and $name -cmatch '[^\s\x1c-\x1f]')
}

function Select-DatasetList($entries, [switch]$IncludePrivate) {
    foreach ($entry in $entries) {
        if (-not (Test-DatasetRepo $entry.id)) { continue }
        if ($entry.private -and -not $IncludePrivate) { continue }
        $gated = ($entry.gated -is [bool] -and $entry.gated) -or ($entry.gated -is [string] -and $entry.gated -cin 'auto', 'manual')
        $hasText = $false; $other = ''; $license = ''
        foreach ($tag in $entry.tags) {
            if ($tag -isnot [string]) { continue }
            if ($tag -ceq 'modality:text') { $hasText = $true }
            if (-not $other) {
                switch -CaseSensitive ($tag) {
                    'modality:image'   { $other = 'images' }
                    'modality:audio'   { $other = 'audio' }
                    'modality:video'   { $other = 'video' }
                    'modality:tabular' { $other = 'tables' }
                }
            }
            if (-not $license -and $tag -cmatch '^license:([A-Za-z0-9._+-]{1,40})\z') { $license = $Matches[1] }
        }
        $downloads = 0L; $likes = 0L
        [void][long]::TryParse([string]$entry.downloads, [ref]$downloads)
        [void][long]::TryParse([string]$entry.likes, [ref]$likes)
        [pscustomobject]@{
            Repo = $entry.id; Downloads = $downloads; Likes = $likes; Gated = $gated; Private = [bool]$entry.private
            HasText = $hasText; Other = $other; License = $license
            Failures = 0; RetryAt = [datetime]::MinValue
        }
    }
}

# Read only the names in a viewer map. An array has properties of its own, such as Length.
function Get-DatasetFields($map) {
    if ($map -is [System.Collections.IDictionary]) {
        foreach ($entry in $map.GetEnumerator()) {
            [pscustomobject]@{ Name = $entry.Key; Value = $entry.Value }
        }
    } elseif ($map -is [System.Management.Automation.PSCustomObject]) {
        $map.PSObject.Properties
    }
}

function Test-DatasetText($feature) {
    $type = $null; $dtype = $null
    foreach ($part in (Get-DatasetFields $feature)) {
        if ($part.Name.Equals('_type')) { $type = $part.Value }
        if ($part.Name.Equals('dtype')) { $dtype = $part.Value }
    }
    return ($type -is [string] -and $type.Equals('Value') -and
        $dtype -is [string] -and ($dtype.Equals('string') -or $dtype.Equals('large_string')))
}

# The viewer describes a chat list with one object. A Sequence has a different shape.
function Convert-DatasetFeatures($features) {
    foreach ($field in (Get-DatasetFields $features)) {
        $value = $field.Value
        $column = [Column]::new()
        $column.Name = $field.Name
        $column.Type = 'other'
        if (Test-DatasetText $value) {
            $column.Type = 'string'
        } elseif ($value -is [array] -and $value.Count -eq 1 -and
            ($value[0] -is [System.Collections.IDictionary] -or $value[0] -is [System.Management.Automation.PSCustomObject])) {
            $column.Type = 'list'
            $column.ItemFields = @(foreach ($part in (Get-DatasetFields $value[0])) {
                if (Test-DatasetText $part.Value) { $part.Name }
            })
        }
        $column
    }
}

# Keep the splits and columns of the same config. Use the first if there is no default.
function Convert-DatasetInfo($answer) {
    $config = $null
    foreach ($part in (Get-DatasetFields $answer.dataset_info)) {
        if (-not $config) { $config = $part }
        if ($part.Name.Equals('default')) { $config = $part; break }
    }
    if (-not $config) {
        if ($answer.pending.Count) { return $null }
        return @{ NoParquet = $true; Shape = [DatasetShape]::Read($null, $true, $false, $false, $false) }
    }
    $columns = [Column[]]@(Convert-DatasetFeatures $config.Value.features)
    $splits = @(foreach ($split in (Get-DatasetFields $config.Value.splits)) {
        [pscustomobject]@{ Name = $split.Name; Rows = $split.Value.num_examples }
    })
    $preview = $null
    foreach ($split in $splits) {
        if (-not (Test-DatasetName $split.Name)) { continue }
        if ($null -eq $preview) { $preview = $split.Name }
        if ($split.Name.Equals('train')) { $preview = $split.Name; break }
    }
    return [pscustomobject]@{
        Config = $config.Name; Columns = $columns; Splits = $splits; PreviewSplit = $preview
        Shape = [DatasetShape]::Read($columns, $true, $true, $false, $false)
    }
}

# Only the checked list name and the config and split from info can form an address.
function Test-DatasetViewer($item, $info) {
    if (-not (Test-DatasetRepo $item.Repo) -or $item.Private -or $item.Gated -or
        $item.HasText -isnot [bool] -or -not $item.HasText) { return $false }
    $listed = $script:dByName[$item.Repo]
    if ($listed.Private -or $listed.Gated -or $script:dCache[$item.Repo].Shape.Mark -eq 'NeedsToken') { return $false }
    return (-not $info.NoParquet -and $info.Shape.Mark -ne 'NeedsToken' -and
        (Test-DatasetName $info.Config) -and (Test-DatasetName $info.PreviewSplit))
}

function Get-DatasetParquetUri($item, $info) {
    if (-not (Test-DatasetViewer $item $info)) { return '' }
    return "$($script:hfDataSite)/parquet?dataset=" + [uri]::EscapeDataString($item.Repo)
}

function Get-DatasetPreviewUri($item, $info) {
    if (-not (Test-DatasetViewer $item $info)) { return '' }
    return "$($script:hfDataSite)/first-rows?dataset=" + [uri]::EscapeDataString($item.Repo) +
        '&config=' + [uri]::EscapeDataString($info.Config) + '&split=' + [uri]::EscapeDataString($info.PreviewSplit)
}

# Keep the exact names and JSON types. Add rejects a repeated key. Use the fields before closing the document.
function Get-DatasetJsonFields($element) {
    $fields = [System.Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
    foreach ($field in $element.EnumerateObject()) { $fields.Add($field.Name, $field.Value) }
    return $fields
}

# A failed answer gives null. Only a complete list can say that the config has no files.
function Convert-DatasetParquet($a, $item, $info) {
    if ($a.Ok -isnot [bool] -or -not $a.Ok -or $a.Code -ne 200 -or $a.Text -isnot [string] -or
        -not (Test-DatasetViewer $item $info)) { return $null }
    $doc = $null
    try {
        $doc = [System.Text.Json.JsonDocument]::Parse($a.Text)
        $root = Get-DatasetJsonFields $doc.RootElement
        if ($root['partial'].GetBoolean() -or $root['pending'].GetArrayLength() -or $root['failed'].GetArrayLength()) { return $null }
        $bySplit = [System.Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
        foreach ($s in $info.Splits) {
            if (-not (Test-DatasetName $s.Name)) { continue }
            $bySplit.Add($s.Name, [pscustomobject]@{
                Name = $s.Name; Rows = $s.Rows; Bytes = 0L; Files = [System.Collections.Generic.List[object]]::new()
            })
        }
        $seen = [System.Collections.Generic.Dictionary[object,long]]::new()
        $hasFiles = $false
        foreach ($entry in $root['parquet_files'].EnumerateArray()) {
            $file = Get-DatasetJsonFields $entry
            if (-not $item.Repo.Equals($file['dataset'].GetString())) { return $null }
            $config = $file['config'].GetString(); $split = $file['split'].GetString()
            $name = $file['filename'].GetString(); $size = $file['size'].GetInt64()
            if (-not (Test-DatasetName $config) -or -not (Test-DatasetName $split) -or
                -not (Test-DatasetName $name) -or $name -match '[/\\:\x00]' -or $name -in '.', '..' -or $size -le 0) { return $null }
            $key = [Tuple]::Create($config, $split, $name)
            if ($seen.ContainsKey($key)) {
                if ($seen[$key] -ne $size) { return $null }
                continue
            }
            $seen.Add($key, $size)
            if (-not $config.Equals($info.Config)) { continue }
            $part = $bySplit[$split]
            if (-not $part -or $part.Bytes -gt ([long]::MaxValue - $size)) { return $null }
            $part.Bytes += $size
            $part.Files.Add([pscustomobject]@{ Name = $name; Bytes = $size })
            $hasFiles = $true
        }
        # Keep the order of info. Do not report a size for a split missing from a nonempty config.
        $splits = @($bySplit.psbase.Values)
        foreach ($part in $splits) {
            if ($hasFiles -and -not $part.Files.Count) { return $null }
        }
        return [pscustomobject]@{
            Repo = $item.Repo; Config = $info.Config; Columns = $info.Columns
            Splits = $splits; PreviewSplit = $info.PreviewSplit; NoParquet = -not $hasFiles
            Shape = [DatasetShape]::Read($info.Columns, $item.HasText, $hasFiles, $item.Gated, $false)
        }
    } catch { return $null }
    finally { if ($doc) { $doc.Dispose() } }
}

# Read a cell as text only. In particular, a date with an offset must stay the same string.
function Get-DatasetJsonText($element) {
    if ($element.ValueKind -eq 'String') { return $element.GetString() }
    return ''
}

# Stop at a whole character. Save the last position so the cut can include the mark.
function Get-DatasetClip([string]$text, [int]$room) {
    $end = 0; $used = 0
    while ($end -lt $text.Length -and $used -lt $room) {
        $last = $end
        if ([char]::IsSurrogatePair($text, $end)) { $end++ }
        $end++; $used++
    }
    if ($end -lt $text.Length) { $text = $text.Substring(0, $last) + [char]0x2026 }
    return @{ Text = $text; Used = $used }
}

# One limit for the whole row. Give any space left by a short side to the other one.
function Limit-DatasetCells([string[]]$cells) {
    $room = 200
    if ($cells.Count -eq 1) { return ,([string[]]@((Get-DatasetClip $cells[0] $room).Text)) }
    $left = Get-DatasetClip $cells[0] ($room / 2)
    $right = Get-DatasetClip $cells[1] ($room - $left.Used)
    if ($left.Used + $right.Used -lt $room) { $left = Get-DatasetClip $cells[0] ($room - $right.Used) }
    return ,([string[]]@($left.Text, $right.Text))
}

function Get-DatasetChatText($chat) {
    if ($chat.ValueKind -ne 'Array') { return '' }
    $user = $false; $assistant = $false; $side = 0; $parts = @('', '')
    foreach ($message in $chat.EnumerateArray()) {
        if ($message.ValueKind -ne 'Object') { return '' }
        $fields = Get-DatasetJsonFields $message
        $role = ''
        foreach ($key in 'role', 'from') {
            $other = if ($key -eq 'role') { 'content' } else { 'value' }
            $name = Get-DatasetJsonText $fields[$key]
            $text = Get-DatasetJsonText $fields[$other]
            if (-not (Test-DatasetName $text)) { continue }
            if ($name.Equals('user') -or $name.Equals('human')) { $role = 'user'; $user = $true; break }
            if ($name.Equals('assistant') -or $name.Equals('gpt')) { $role = 'assistant'; $assistant = $true; break }
            if ($name.Equals('system')) { $role = 'system'; break }
        }
        if (-not $role) { return '' }
        # Reserve space for the first reply even when the first message is long.
        if ($user -and $assistant) { $side = 1 }
        # Even 200 pairs of surrogates fit in 400 code units. Check later roles but keep no more text.
        if ($parts[$side].Length -gt 400) { continue }
        if ($parts[0]) { $parts[$side] += "`n" }
        $parts[$side] += $role + ': ' + $text
    }
    if (-not $user -or -not $assistant) { return '' }
    return ((Limit-DatasetCells $parts) -join '')
}

# Display only. The caller may supply a pair to preview before saving the choice.
function Convert-DatasetPreview($a, $item, $info, [DatasetShape]$shape = $info.Shape) {
    if ($a.Ok -isnot [bool] -or -not $a.Ok -or $a.Code -ne 200 -or $a.Text -isnot [string] -or
        -not (Test-DatasetViewer $item $info)) { return $null }
    $doc = $null
    try {
        $doc = [System.Text.Json.JsonDocument]::Parse($a.Text)
        $root = Get-DatasetJsonFields $doc.RootElement
        if (-not $item.Repo.Equals($root['dataset'].GetString()) -or
            -not $info.Config.Equals($root['config'].GetString()) -or
            -not $info.PreviewSplit.Equals($root['split'].GetString()) -or $root['rows'].ValueKind -ne 'Array') { return $null }

        # Only type descriptions go to the info reader. Names and cells never pass through date conversion.
        $features = [System.Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)
        foreach ($entry in $root['features'].EnumerateArray()) {
            $field = Get-DatasetJsonFields $entry
            $type = $field['type'].GetRawText() | ConvertFrom-Json -AsHashtable -NoEnumerate
            $features.Add($field['name'].GetString(), $type)
        }
        $columns = [Column[]]@(Convert-DatasetFeatures $features)
        $fields = @()
        if ($shape.Mark -eq 'Ready') {
            $current = [DatasetShape]::Read($columns, $true, $true, $false, $false, $shape.Ask, $shape.Answer)
            if ($current.Kind -cne $shape.Kind) { return $null }
            if ($shape.Kind -eq 'pairs') {
                if (-not $current.Ask.Equals($shape.Ask) -or -not $current.Answer.Equals($shape.Answer)) { return $null }
                $fields = @($shape.Ask, $shape.Answer)
            } else {
                if (-not $current.Column.Equals($shape.Column)) { return $null }
                $fields = @($shape.Column)
            }
        }
        $rows = @()
        foreach ($entry in $root['rows'].EnumerateArray()) {
            if ($rows.Count -eq 3 -or -not $fields.Count) { break }
            $row = Get-DatasetJsonFields $entry
            $values = Get-DatasetJsonFields $row['row']
            if ($shape.Kind -eq 'chat') {
                $cells = [string[]]@(Get-DatasetChatText $values[$shape.Column])
            } elseif ($shape.Kind -eq 'pairs') {
                $ask = Get-DatasetJsonText $values[$shape.Ask]
                $answer = Get-DatasetJsonText $values[$shape.Answer]
                $cells = Limit-DatasetCells @($ask, $answer)
            } else {
                $cells = Limit-DatasetCells @((Get-DatasetJsonText $values[$shape.Column]))
            }
            $rows += [pscustomobject]@{ Cells = $cells }
        }
        return [pscustomobject]@{ Columns = $columns; Fields = $fields; Rows = $rows }
    } catch { return $null }
    finally { if ($doc) { $doc.Dispose() } }
}

function Get-DatasetRow($item, $info) {
    $shape = $info.Shape
    $downloads = (Format-Count $item.Downloads).Replace(' ', '')
    if (-not $shape) {
        if ($item.Failures -ge 3) { return @{ State = ''; Sub = 'Hugging Face did not answer for this dataset.' } }
        return @{ State = '...'; Sub = "$downloads downloads" }
    }
    switch ($shape.Mark) {
        'Ready' {
            $state = 'ready'
            $kind = switch ($shape.Kind) { 'chat' { 'chat' } 'pairs' { 'questions' } 'text' { 'plain text' } }
            $sub = "$kind $([char]0xB7) $downloads downloads"
        }
        'NeedsMapping' {
            $state = 'needs mapping'
            $count = @($info.Columns | Where-Object { $_.Name -and $_.Type -eq 'string' }).Count
            $words = 'zero', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine', 'ten'
            if ($count -le 10) { $count = $words[$count] }
            $sub = "$count text columns"
        }
        'NeedsToken' { $state = 'needs your token'; $sub = 'gated' }
        'NotForTraining' {
            $state = 'not for training'
            $sub = if ($item.Other -and -not $info.NoParquet) { $item.Other } else { $shape.Why }
        }
    }
    return [pscustomobject]@{ State = $state; Sub = $sub }
}

# A gate or a lack of text takes precedence over columns saved from an earlier list.
function Get-DatasetInfo($item) {
    if ($item.Gated) { return @{ Shape = [DatasetShape]::Read($null, $true, $true, $true, $false) } }
    if (-not $item.HasText) { return @{ Shape = [DatasetShape]::Read($null, $false, $true, $false, $false) } }
    return $script:dCache[$item.Repo]
}

function Reset-DatasetList {
    $script:dItems = @()
    $script:dByName = @{}
    $script:dQueue.Clear()
    # Let an open viewer request finish. A tab change must not start a second one.
    [void]$script:hfJobs.Remove('dlist')
}

function Add-DatasetEntries($entries) {
    foreach ($item in (Select-DatasetList $entries -IncludePrivate)) {
        $existing = $script:dByName[$item.Repo]
        if ($existing) {
            # The queue and an open job hold this same row. A repeat can only restrict access.
            if ($item.Gated) { $existing.Gated = $true }
            if ($item.Private -and -not $existing.Private) {
                $existing.Private = $true
                $script:dItems = @($script:dItems | Where-Object { -not $_.Private })
            }
            continue
        }
        $script:dByName[$item.Repo] = $item
        if ($item.Private) { continue }
        $script:dItems += $item
        if (-not (Get-DatasetInfo $item)) { $script:dQueue.Enqueue($item) }
    }
}

function Receive-DatasetInfo($a, $item) {
    # A 429 pauses all viewer starts, even after a change of list or access.
    if ($a.Code -eq 429) { $script:dSlowUntil = (Get-Date).AddMinutes(1) }
    $listed = $script:dByName[$item.Repo]
    if ($item.Gated -or $item.Private -or $listed.Gated -or $listed.Private) { return }

    $info = $null
    if ($a.Ok) {
        # Keep the order and case of names such as text and Text in the same answer.
        try { $info = Convert-DatasetInfo ($a.Text | ConvertFrom-Json -AsHashtable -NoEnumerate) } catch { }
    } elseif ($a.Code -in 501, 404) {
        $info = @{ NoParquet = $true; Shape = [DatasetShape]::Read($null, $true, $false, $false, $false) }
    } elseif ($a.Code -in 401, 403) {
        $info = @{ Shape = [DatasetShape]::Read($null, $true, $true, $true, $false) }
    }
    if ($info) { $script:dCache[$item.Repo] = $info; return }

    if ($a.Code -ne 429) {
        $item.Failures++
        if ($item.Failures -ge 3) { return }
        $item.RetryAt = (Get-Date).AddMinutes(2)
    }
    if ($item -in $script:dItems) { $script:dQueue.Enqueue($item) }
}

function Start-NextDatasetInfo {
    if (-not $script:dQueue.Count -or $script:hfJobs.ContainsKey('dinfo') -or (Get-Date) -lt $script:dSlowUntil) { return }
    # Look at each row at most once on this tick. Let another row go first during a wait.
    $now = Get-Date
    for ($left = $script:dQueue.Count; $left -gt 0; $left--) {
        $item = $script:dQueue.Dequeue()
        if ($item.Private -or (Get-DatasetInfo $item) -or -not (Test-HfName $item.Repo)) { continue }
        if ($now -lt $item.RetryAt) { $script:dQueue.Enqueue($item); continue }
        $done = {
            param($a, $row)
            Receive-DatasetInfo $a $row
            if ($script:dTab -and $row.Repo -in $script:dItems.Repo) { Update-DatasetsView }
        }
        try {
            Start-HfJob 'dinfo' "$($script:hfDataSite)/info?dataset=$($item.Repo)" $done $item
        } catch {
            # A failed start has no task. Give it the same wait and limit as a network failure.
            & $done @{ Ok = $false; Code = 0 } $item
        }
        break
    }
}

# Keep a list error or a wait message while a viewer answer changes a row.
function Set-DatasetsStatus([string]$text) {
    $script:dStatus = $text
    $ui.DatasetsText.Text = $text
}

function Show-DatasetsTabs {
    $brush = [Windows.Media.BrushConverter]::new()
    $ui.DatasetsTabs.Children.Clear()
    foreach ($tab in $script:dTabs) {
        $b = [Windows.Controls.Button]::new()
        $b.Content = $tab; $b.Tag = $tab; $b.Margin = [Windows.Thickness]::new(0, 0, 6, 0)
        if ($tab -eq $script:dTab) { $b.Background = $brush.ConvertFromString('#3D3013'); $b.Foreground = $brush.ConvertFromString('#FFD9B8') }
        $b.Add_Click({ param($sender, $e) try { Open-DatasetsTab ([string]$sender.Tag) } catch { Set-DatasetsStatus "Failed: $_" } })
        [void]$ui.DatasetsTabs.Children.Add($b)
    }
    $ui.DatasetsTitle.Text = if ($script:dTab -eq 'Search') { "Search: $($script:dQuery)" } else { $script:dTab }
}

function Open-DatasetsTab([string]$tab, [string]$query = '') {
    if ($tab -cnotin $script:dTabs -and $tab -cne 'Search') { return }
    if ($tab -eq 'Search' -and -not (Test-HfQuery $query)) {
        Set-DatasetsStatus 'Type search words with letters, digits and spaces.'
        return
    }
    Reset-DatasetList
    $script:dTab = $tab; $script:dQuery = $query; $script:dCursor = ''
    Show-DatasetsTabs
    Request-DatasetsPage
}

function Start-DatasetsSearch {
    Open-DatasetsTab 'Search' $ui.DatasetsSearchBox.Text.Trim()
}

function Request-DatasetsPage {
    $uri = Get-DatasetListUri $script:dTab $script:dQuery $script:dCursor
    if (-not $uri -or $script:hfJobs.ContainsKey('dlist')) { return }
    Set-DatasetsStatus 'Asking Hugging Face...'
    try {
        Start-HfJob 'dlist' $uri { param($a, $address) Receive-DatasetsPage $a $address } $uri
    } catch {
        Set-DatasetsStatus 'Forge could not ask Hugging Face for datasets. Try again.'
    }
    Update-DatasetsView
}

function Receive-DatasetsPage($a, [string]$address) {
    # An old tab, search or cursor cannot add rows to the new list.
    if ($address -cne (Get-DatasetListUri $script:dTab $script:dQuery $script:dCursor)) { return }
    if (-not $a.Ok) {
        Set-DatasetsStatus (Get-HfProblem $a 'dataset')
    } else {
        try {
            $entries = $a.Text | ConvertFrom-Json -NoEnumerate
            if ($entries -isnot [array]) { throw 'Expected a list.' }
            Add-DatasetEntries $entries
            $next = Get-HfNextCursor $a.Link
            $script:dCursor = if (Test-DatasetCursor $next) { $next } else { '' }
            $script:dStatus = ''
        } catch { Set-DatasetsStatus 'Hugging Face gave an answer that Forge cannot read.' }
    }
    Update-DatasetsView
}

function Update-DatasetsView {
    $ui.DatasetsList.Children.Clear()
    $shown = 0; $ready = 0
    foreach ($item in $script:dItems) {
        $info = Get-DatasetInfo $item
        if ($info.Shape.Mark -eq 'Ready') { $ready++ }
        elseif ($ui.DatasetsReadyChk.IsChecked) { continue }
        $shown++
        $row = Get-DatasetRow $item $info
        $color = if ($row.State -in 'needs mapping', 'needs your token') { Get-FitColor 'partly' } else { Get-FitColor $row.State }
        # Give the whole first line to the name. Keep the mark beside its note below.
        $lines = [Windows.Controls.Grid]::new()
        foreach ($width in [Windows.GridLength]::Auto, [Windows.GridLength]::new(1, 'Star')) {
            $col = [Windows.Controls.ColumnDefinition]::new(); $col.Width = $width
            $lines.ColumnDefinitions.Add($col)
            $line = [Windows.Controls.RowDefinition]::new(); $line.Height = [Windows.GridLength]::Auto
            $lines.RowDefinitions.Add($line)
        }
        $title = New-ModelsLine $item.Repo '' 13.5 'Medium'
        $title.TextWrapping = 'Wrap'; $title.TextTrimming = 'None'
        $title.Margin = [Windows.Thickness]::new(0, 0, 0, 3)
        [Windows.Controls.Grid]::SetColumnSpan($title, 2)
        [void]$lines.Children.Add($title)
        $mark = New-ModelsLine $row.State $color 12 'SemiBold'
        if ($row.State) { $mark.Margin = [Windows.Thickness]::new(0, 0, 8, 0) }
        [Windows.Controls.Grid]::SetRow($mark, 1)
        [void]$lines.Children.Add($mark)
        $note = New-ModelsLine $row.Sub '#A3A9B5' 12 ''
        $note.TextWrapping = 'Wrap'; $note.TextTrimming = 'None'
        [Windows.Controls.Grid]::SetRow($note, 1); [Windows.Controls.Grid]::SetColumn($note, 1)
        [void]$lines.Children.Add($note)
        $b = [Windows.Controls.Button]::new()
        $b.Content = $lines; $b.Style = $win.FindResource('Row'); $b.Margin = [Windows.Thickness]::new(0)
        $b.Focusable = $false; $b.IsHitTestVisible = $false
        [void]$ui.DatasetsList.Children.Add($b)
    }
    if ($script:dCursor -and -not $script:hfJobs.ContainsKey('dlist')) {
        $more = [Windows.Controls.Button]::new(); $more.Content = 'More'; $more.Margin = [Windows.Thickness]::new(14, 10, 14, 10)
        $more.Add_Click({ try { Request-DatasetsPage } catch { Set-DatasetsStatus "Failed: $_" } })
        [void]$ui.DatasetsList.Children.Add($more)
    }
    if (-not $script:dStatus) {
        $noun = if ($shown -eq 1) { 'dataset' } else { 'datasets' }
        $verb = if ($ready -eq 1) { 'is' } else { 'are' }
        $ui.DatasetsText.Text = "$shown $noun in this list. $ready $verb ready for a training run."
    }
}

# ---- the background requests ----

# One open request for each kind. A new request of a kind replaces the old one: its answer is never read.
function Start-HfJob([string]$kind, [string]$uri, [scriptblock]$done, $state) {
    if (-not $script:hfClient) {
        $script:hfHandler = [System.Net.Http.HttpClientHandler]::new()
        $script:hfHandler.UseCookies = $false
        $script:hfClient = [System.Net.Http.HttpClient]::new($script:hfHandler)
        $script:hfClient.Timeout = [TimeSpan]::FromSeconds(25)
        [void]$script:hfClient.DefaultRequestHeaders.UserAgent.TryParseAdd('Forge')
    }
    $script:hfJobs[$kind] = [pscustomobject]@{ Task = $script:hfClient.GetAsync($uri); Done = $done; State = $state }
}

function Read-HfAnswer($task) {
    if ($task.IsFaulted -or $task.IsCanceled) {
        $why = if ($task.Exception) { $task.Exception.GetBaseException().Message } else { 'the request took too long' }
        return [pscustomobject]@{ Ok = $false; Code = 0; Text = ''; Link = ''; Error = $why }
    }
    $r = $task.Result
    $text = try { $r.Content.ReadAsStringAsync().GetAwaiter().GetResult() } catch { '' }
    $link = ''; $vals = $null
    if ($r.Headers.TryGetValues('Link', [ref]$vals)) { $link = ($vals -join ', ') }
    $code = [int]$r.StatusCode
    $r.Dispose()
    return [pscustomobject]@{ Ok = ($code -ge 200 -and $code -lt 300); Code = $code; Text = $text; Link = $link; Error = "Hugging Face answered with code $code" }
}

# one message for an answer that failed, in plain words
function Get-HfProblem($a, [string]$what = 'model') {
    if ($a.Code -eq 429) { return 'Hugging Face asks to slow down. Wait a minute, then try again.' }
    if ($a.Code -in 401, 403) { return "This $what needs a Hugging Face account. Forge sends no account data, so it cannot read it." }
    if ($a.Code -eq 404) { return "Hugging Face does not have this $what." }
    return "Forge cannot get data from Hugging Face. Check the network connection, a proxy or a firewall, then try again. ($($a.Error))"
}

# runs on the task timer
function Update-HfJobs {
    foreach ($kind in @($script:hfJobs.Keys)) {
        $j = $script:hfJobs[$kind]
        if (-not $j.Task.IsCompleted) { continue }
        $script:hfJobs.Remove($kind)
        try { & $j.Done (Read-HfAnswer $j.Task) $j.State } catch {
            if ($kind -in 'dlist', 'dinfo') { Set-DatasetsStatus "Failed: $_" }
            else { $ui.ModelsText.Text = "Failed: $_" }
        }
    }
    # the file sizes of the models in the list, one request at a time; none for a minute after a 429
    if (-not $script:hfJobs.ContainsKey('fit') -and (Get-Date) -ge $script:hfSlowUntil) {
        while ($script:fitQueue.Count) {
            $repo = $script:fitQueue.Dequeue()
            if ($script:hfCache.ContainsKey($repo)) { continue }
            # a model that failed a short time ago waits for a new selection or a new list
            if ($script:hfFail.ContainsKey($repo) -and ((Get-Date) - $script:hfFail[$repo].When).TotalMinutes -lt 2) { continue }
            Start-HfJob 'fit' "$($script:hfSite)/api/models/$repo`?blobs=true" {
                param($a, $repo)
                Receive-Detail $a $repo -Background
                if ($repo -eq $script:mSelected -and $script:mShown -ne $repo) { Show-SelectedDetail $repo }
                Update-ModelsView
            } $repo
            break
        }
    }
    Start-NextDatasetInfo
}

# Keeps the details of a model, or why they could not be read. A failure never goes into hfCache:
# a new selection asks again, and after a 429 the background requests wait one minute.
function Receive-Detail($a, [string]$repo, [switch]$Background) {
    $d = $null
    if ($a.Ok) { try { $d = Convert-HfDetail ($a.Text | ConvertFrom-Json) } catch { } }
    if ($d -and $d.Repo -ne $repo) { $d = $null }
    if ($d) { $script:hfCache[$repo] = $d; [void]$script:hfFail.Remove($repo); return }
    if ($a.Code -eq 429) {
        # the queue waits one minute and then goes on; a background request goes back in the queue
        $script:hfSlowUntil = (Get-Date).AddMinutes(1)
        Set-ModelsStatus 'Hugging Face asks to slow down. Forge waits one minute before it reads more file sizes; a model that you select is read at once.'
        if ($Background) { $script:fitQueue.Enqueue($repo); return }
    }
    $why = if ($a.Ok) { 'Hugging Face gave an answer that Forge cannot read.' } else { Get-HfProblem $a }
    $script:hfFail[$repo] = [pscustomobject]@{ Problem = $why; Code = $a.Code; When = Get-Date }
}

# Keeps the start of a model page. Only a 404 means "no description"; another failure is not kept,
# so the next selection asks again.
function Receive-Readme($a, [string]$repo) {
    if ($a.Ok) { $script:hfReadme[$repo] = Get-PlainExcerpt $a.Text; [void]$script:hfReadmeFail.Remove($repo) }
    elseif ($a.Code -eq 404) { $script:hfReadme[$repo] = ''; [void]$script:hfReadmeFail.Remove($repo) }
    else { $script:hfReadmeFail[$repo] = $true }
    if ($script:mExcerpt -and $script:mExcerptRepo -eq $repo) { $script:mExcerpt.Text = Get-ExcerptText $repo }
}

function Get-ExcerptText([string]$repo) {
    if ($script:hfReadme.ContainsKey($repo)) { if ($script:hfReadme[$repo]) { return $script:hfReadme[$repo] } else { return 'This model page has no description.' } }
    if ($script:hfReadmeFail.ContainsKey($repo)) { return 'The description could not be read. Select the model again to try again.' }
    return 'Reading the description...'
}

# what the list shows for a model: its fit, 'not readable', or '...' while Forge reads it
function Get-ListState([string]$repo, $hw) {
    $d = $script:hfCache[$repo]
    if ($d) { $best = Get-BestFit $d.Models $hw; if ($best) { return $best.State } else { return 'too large' } }
    if ($script:hfFail.ContainsKey($repo)) { return 'not readable' }
    return '...'
}

# the right side for the selected model: its details, why they could not be read, or a wait
function Show-SelectedDetail([string]$repo) {
    if ($repo -ne $script:mSelected) { return }
    if ($script:hfCache.ContainsKey($repo)) { Show-ModelDetail $script:hfCache[$repo]; return }
    $p = $ui.ModelsDetail; $p.Children.Clear(); $script:mExcerpt = $null; $script:mExcerptRepo = ''; $script:mShown = ''
    $name = New-ModelsLine $repo '' 17 'SemiBold'; $name.TextWrapping = 'Wrap'; $name.TextTrimming = 'None'; $name.Margin = [Windows.Thickness]::new(18, 14, 18, 4)
    $p.Children.Add($name) | Out-Null
    if ($script:hfFail.ContainsKey($repo)) {
        $p.Children.Add((New-DetailText $script:hfFail[$repo].Problem '#F2C14E')) | Out-Null
        $b = [Windows.Controls.Button]::new(); $b.Content = 'Try again'; $b.HorizontalAlignment = 'Left'; $b.Margin = [Windows.Thickness]::new(18, 6, 18, 14); $b.Tag = $repo
        $b.Add_Click({ param($sender, $e) try { Select-Model ([string]$sender.Tag) } catch { $ui.ModelsText.Text = "Failed: $_" } })
        $p.Children.Add($b) | Out-Null
    } else {
        $p.Children.Add((New-DetailText "Reading $repo ..." '#A3A9B5')) | Out-Null
    }
}

# ---- the page ----

function Set-ModelsStatus([string]$text) { $ui.ModelsText.Text = $text }

function Show-ModelsBusy([bool]$on) {
    $ui.ModelsCancelBtn.Visibility = if ($on) { 'Visible' } else { 'Collapsed' }
    $ui.ModelsProgress.Visibility = if ($on) { 'Visible' } else { 'Collapsed' }
    if ($on) { $ui.ModelsProgress.Value = 0 }
}

# read again when the server program changes (a download or a build): its devices give the GPU memory
$script:hwKey = ''
$script:mListSig = ''; $script:mDetailSig = ''     # the facts that the list and the details were drawn with
$script:mActionBtns = [System.Collections.Generic.List[object]]::new()     # Download, Continue and Check it in the details

# the facts that a fit label depends on, as one text
function Get-HwSignature($hw) { return "$($hw.VramMiB)|$($hw.Shared)|$($hw.Offload)|$($hw.RamGB)" }
function Get-ModelsHw {
    $key = Get-ProgramKey $script:ServerExe
    if (-not $script:setupHw -or $script:hwKey -ne $key) { $script:setupHw = Get-Hardware ([System.IO.Path]::GetPathRoot($env:SystemRoot)); $script:hwKey = $key }
    return $script:setupHw
}

function Show-ModelsTabs {
    $brush = [Windows.Media.BrushConverter]::new()
    $ui.ModelsTabs.Children.Clear()
    $favs = @(Get-Favorites).Count
    foreach ($k in $script:mTabs.Keys) {
        $b = [Windows.Controls.Button]::new()
        $b.Content = if ($k -eq 'Favorites' -and $favs) { "Favorites $favs" } else { $script:mTabs[$k] }
        $b.Margin = [Windows.Thickness]::new(0, 0, 6, 0); $b.Tag = $k
        if ($k -eq $script:mTab) { $b.Background = $brush.ConvertFromString('#3D3013'); $b.Foreground = $brush.ConvertFromString('#FFD9B8') }
        $b.Add_Click({ param($sender, $e) try { Open-ModelsTab ([string]$sender.Tag) } catch { $ui.ModelsText.Text = "Failed: $_" } })
        $ui.ModelsTabs.Children.Add($b) | Out-Null
    }
    if ($script:mTab -eq 'Search') {
        $t = [Windows.Controls.TextBlock]::new(); $t.Text = "Search: $($script:mQuery)"; $t.VerticalAlignment = 'Center'; $t.Margin = [Windows.Thickness]::new(8, 0, 0, 0)
        $t.Foreground = $brush.ConvertFromString('#FFD9B8')
        $ui.ModelsTabs.Children.Add($t) | Out-Null
    }
}

function Open-ModelsTab([string]$tab, [string]$query = '') {
    $script:mTab = $tab; $script:mQuery = $query; $script:mCursor = ''; $script:mItems = @(); $script:mSelected = ''
    $script:fitQueue.Clear(); [void]$script:hfJobs.Remove('list'); [void]$script:hfJobs.Remove('fit')
    # the pane is empty now: no model is shown, so nothing may draw its details again
    $ui.ModelsDetail.Children.Clear(); $script:mShown = ''; $script:mExcerpt = $null; $script:mExcerptRepo = ''; $script:mDetailSig = ''
    Show-ModelsTabs
    if ($tab -eq 'Local') { Update-ModelsView; Set-ModelsStatus "The models in $ModelsDir."; return }
    if ($tab -eq 'Favorites') {
        $script:mItems = @(Get-Favorites | ForEach-Object { [pscustomobject]@{ Repo = $_; Downloads = 0; Likes = 0; Updated = ''; Flags = $null } })
        foreach ($i in $script:mItems) { $script:fitQueue.Enqueue($i.Repo) }
        Update-ModelsView
        Set-ModelsStatus $(if ($script:mItems.Count) { "$($script:mItems.Count) favorites." } else { 'No favorites yet. Select a model and press Favorite.' })
        return
    }
    Request-ModelsPage
}

function Request-ModelsPage {
    $sort = switch ($script:mTab) { 'Trending' { 'trendingScore' } 'Likes' { 'likes' } 'Updated' { 'lastModified' } default { 'downloads' } }
    # Hugging Face has no list of coding models. This tab takes the most downloaded models and keeps
    # those that can call tools, because the coding tools of Forge need that. See Select-CodingModels.
    $query = $script:mQuery
    Set-ModelsStatus 'Asking Hugging Face...'
    Update-ModelsView
    Start-HfJob 'list' (Get-HfListUri $sort $query $script:mCursor) { param($a, $tab) Receive-ModelsPage $a $tab } $script:mTab
}

function Receive-ModelsPage($a, [string]$tab) {
    if ($tab -ne $script:mTab) { return }
    if (-not $a.Ok) { Set-ModelsStatus (Get-HfProblem $a); return }
    $new = @(); $all = 0
    try { $entries = @($a.Text | ConvertFrom-Json | ForEach-Object { $_ }); $all = $entries.Count; $new = @(Select-HfList $entries ($script:mTab -eq 'Search')) } catch { Set-ModelsStatus 'Hugging Face gave an answer that Forge cannot read.'; return }
    if ($script:mTab -eq 'Coding') { $new = @(Select-CodingModels $new) }
    $have = @($script:mItems | ForEach-Object { $_.Repo })
    $new = @($new | Where-Object { $_.Repo -notin $have })
    $script:mItems = @($script:mItems) + $new
    $script:mCursor = Get-HfNextCursor $a.Link
    foreach ($i in $new) { $script:fitQueue.Enqueue($i.Repo) }
    Update-ModelsView
    $what = switch ($script:mTab) { 'Coding' { 'models that can call tools, which coding needs. Most downloaded first; models made for code are at the top' } 'Trending' { 'models that many people get now' } 'Likes' { 'models with the most likes' } 'Updated' { 'models, newest change first' } 'Search' { "models for '$($script:mQuery)', most downloaded first" } default { 'models, most downloaded first' } }
    Set-ModelsStatus $(if ($script:mItems.Count) { "$($script:mItems.Count) $what." } elseif ($all) { 'This page of the list holds no chat or coding model. Press More.' } else { 'Hugging Face has no model for this.' })
}

function Start-ModelsSearch {
    $q = $ui.ModelsSearchBox.Text.Trim() -replace '^https://huggingface\.co/', ''
    if (Test-HfName $q) { Open-ModelsTab 'Search' (($q -split '/')[1] -replace '[^A-Za-z0-9._-]', ' '); Select-Model $q; return }
    if (-not (Test-HfQuery $q)) { Set-ModelsStatus 'Type search words with letters, digits and spaces, or a name in the form owner/name.'; return }
    Open-ModelsTab 'Search' $q
}

function New-ModelsLine([string]$text, [string]$color, [double]$size, [string]$weight) {
    $t = [Windows.Controls.TextBlock]::new(); $t.Text = $text; $t.FontSize = $size; $t.TextTrimming = 'CharacterEllipsis'
    if ($weight) { $t.FontWeight = $weight }
    if ($color) { $t.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString($color) }
    return $t
}

function Get-FitColor([string]$state) { switch ($state) { 'fits' { '#5FD39A' } 'ready' { '#5FD39A' } 'partly' { '#F2C14E' } 'stopped' { '#F2C14E' } 'too large' { '#FF8A7A' } default { '#A3A9B5' } } }

# the left side: the list of the open tab
function Update-ModelsView {
    $ui.ModelsList.Children.Clear()
    $hw = Get-ModelsHw
    $script:mListSig = Get-HwSignature $hw
    $favs = @(Get-Favorites)
    $rows = @()
    if ($script:mTab -eq 'Local') {
        $rows = @(Get-LocalModels | ForEach-Object { [pscustomobject]@{ Key = $_.Path; Title = $_.Title; State = $_.State; Sub = $_.Sub } })
    } else {
        foreach ($i in $script:mItems) {
            $d = $script:hfCache[$i.Repo]; $state = Get-ListState $i.Repo $hw
            if ($ui.ModelsFitsChk.IsChecked -and $state -in 'too large', 'not readable') { continue }
            $f = if ($d -and $d.Flags) { $d.Flags } else { $i.Flags }
            $bits = @()
            if ($i.Downloads) { $bits += "$(Format-Count $i.Downloads) downloads" }
            $age = Format-Age $(if ($i.Updated) { $i.Updated } elseif ($d) { $d.Updated }); if ($age) { $bits += $age }
            if ($f) { if ($f.Gated) { $bits += 'needs an account' }; if ($f.Tools) { $bits += 'tools' }; if ($f.Vision) { $bits += 'images' } }
            $rows += [pscustomobject]@{ Key = $i.Repo; Title = $(if ($i.Repo -in $favs) { "* $($i.Repo)" } else { $i.Repo }); State = $state; Sub = ($bits -join '   ') }
        }
    }
    $brush = [Windows.Media.BrushConverter]::new()
    foreach ($r in $rows) {
        $sp = [Windows.Controls.StackPanel]::new()
        $sp.Children.Add((New-ModelsLine $r.Title '' 13.5 'Medium')) | Out-Null
        $line = [Windows.Controls.StackPanel]::new(); $line.Orientation = 'Horizontal'; $line.Margin = [Windows.Thickness]::new(0, 2, 0, 0)
        $st = New-ModelsLine $r.State (Get-FitColor $r.State) 12 'SemiBold'; $st.Margin = [Windows.Thickness]::new(0, 0, 10, 0)
        $line.Children.Add($st) | Out-Null; $line.Children.Add((New-ModelsLine $r.Sub '#A3A9B5' 12 '')) | Out-Null
        $sp.Children.Add($line) | Out-Null
        $b = [Windows.Controls.Button]::new(); $b.Content = $sp; $b.Tag = $r.Key
        $b.Style = $win.FindResource('Row'); $b.Margin = [Windows.Thickness]::new(0)
        $b.Background = $brush.ConvertFromString($(if ($r.Key -eq $script:mSelected) { '#2A2F38' } else { '#00000000' }))
        $b.Add_Click({ param($sender, $e) try { Select-Model ([string]$sender.Tag) } catch { $ui.ModelsText.Text = "Failed: $_" } })
        $ui.ModelsList.Children.Add($b) | Out-Null
    }
    if ($script:mCursor -and $script:mTab -notin 'Local', 'Favorites') {
        $more = [Windows.Controls.Button]::new(); $more.Content = 'More'; $more.Margin = [Windows.Thickness]::new(14, 10, 14, 10)
        $more.Add_Click({ try { Request-ModelsPage } catch { $ui.ModelsText.Text = "Failed: $_" } })
        $ui.ModelsList.Children.Add($more) | Out-Null
    }
    if (-not $rows.Count -and $script:mTab -eq 'Local') { $ui.ModelsList.Children.Add((New-ModelsLine "  No model in $ModelsDir yet." '#A3A9B5' 13 '')) | Out-Null }
}

# the models and the stopped downloads in the models folder
function Get-LocalModels {
    $out = @()
    foreach ($m in @(Get-Models $ModelsDir)) { $out += [pscustomobject]@{ Path = [string]$m.Path; Title = [string]$m.Label; State = 'ready'; Sub = (Split-Path (Split-Path $m.Path) -Leaf); Part = $false } }
    if (Test-Path -LiteralPath $ModelsDir) {
        foreach ($f in @(Get-ChildItem -LiteralPath $ModelsDir -Recurse -Filter '*.gguf.part' -File -ErrorAction Ignore)) {
            $out += [pscustomobject]@{ Path = $f.FullName; Title = ($f.Name -replace '\.part$', ''); State = 'stopped'; Sub = ('{0:N1} GB on the disk' -f ($f.Length / 1GB)); Part = $true }
        }
    }
    return $out
}

function Select-Model([string]$key) {
    $script:mSelected = $key
    Update-ModelsView
    if ($script:mTab -eq 'Local' -and -not (Test-HfName $key)) { Show-LocalDetail $key; return }
    if (-not (Test-HfName $key)) { return }
    if (-not $script:hfCache.ContainsKey($key)) {
        # a new selection asks again, also after a failure
        [void]$script:hfFail.Remove($key)
        Start-HfJob 'detail' "$($script:hfSite)/api/models/$key`?blobs=true" { param($a, $repo) Receive-Detail $a $repo; Show-SelectedDetail $repo; Update-ModelsView } $key
    }
    if (-not $script:hfReadme.ContainsKey($key)) {
        [void]$script:hfReadmeFail.Remove($key)
        Start-HfJob 'readme' "$($script:hfSite)/$key/raw/main/README.md" { param($a, $repo) Receive-Readme $a $repo } $key
    }
    Show-SelectedDetail $key
}

function New-DetailText([string]$text, [string]$color) {
    $t = [Windows.Controls.TextBlock]::new(); $t.Text = $text; $t.TextWrapping = 'Wrap'; $t.Margin = [Windows.Thickness]::new(18, 6, 18, 6)
    if ($color) { $t.Foreground = [Windows.Media.BrushConverter]::new().ConvertFromString($color) }
    return $t
}

function New-DetailRule {
    $b = [Windows.Controls.Border]::new(); $b.BorderBrush = $win.FindResource('Line'); $b.BorderThickness = [Windows.Thickness]::new(0, 1, 0, 0); $b.Margin = [Windows.Thickness]::new(0, 6, 0, 0)
    return $b
}

# the right side: one model of Hugging Face
function Show-ModelDetail($d) {
    $p = $ui.ModelsDetail; $p.Children.Clear(); $script:mExcerpt = $null; $script:mExcerptRepo = ''; $script:mShown = $d.Repo; $script:mActionBtns.Clear()
    $head = [Windows.Controls.DockPanel]::new(); $head.Margin = [Windows.Thickness]::new(18, 14, 18, 4)
    $isFav = $d.Repo -in @(Get-Favorites)
    $fav = [Windows.Controls.Button]::new(); $fav.Content = if ($isFav) { '* Favorite: on' } else { 'Favorite' }; $fav.Margin = [Windows.Thickness]::new(10, 0, 0, 0); $fav.Tag = $d.Repo
    $fav.Add_Click({ param($sender, $e) try { $r = [string]$sender.Tag; Set-Favorite $r (-not ($r -in @(Get-Favorites))); Show-ModelsTabs; Update-ModelsView; if ($script:hfCache.ContainsKey($r)) { Show-ModelDetail $script:hfCache[$r] } } catch { $ui.ModelsText.Text = "Failed: $_" } })
    [Windows.Controls.DockPanel]::SetDock($fav, 'Right'); $head.Children.Add($fav) | Out-Null
    $name = New-ModelsLine $d.Repo '' 17 'SemiBold'; $name.TextWrapping = 'Wrap'; $name.TextTrimming = 'None'; $name.VerticalAlignment = 'Center'
    $head.Children.Add($name) | Out-Null
    $p.Children.Add($head) | Out-Null
    $f = $d.Flags
    $tags = @(); if ($f.Tools) { $tags += 'tool calls (for coding tools)' }; if ($f.Vision -or $d.Mmproj) { $tags += 'images' }; if ($f.Arch) { $tags += "architecture $($f.Arch)" }
    if ($tags.Count) { $p.Children.Add((New-DetailText ($tags -join '   |   ') '#FFD9B8')) | Out-Null }
    $facts = @()
    if ($d.License) { $facts += "Licence: $($d.License)" }
    if ($f.Params) { $facts += "Parameters: $(Format-Count $f.Params)" }
    if ($f.Ctx) { $facts += ('Context: {0:N0} tokens' -f $f.Ctx) }
    $facts += "Downloads: $(Format-Count $d.Downloads)   Likes: $(Format-Count $d.Likes)"
    $age = Format-Age $d.Updated; if ($age) { $facts += "Updated: $age" }
    if ($d.Base) { $facts += "Made from: $($d.Base)" }
    $ft = New-DetailText ($facts -join "`n") '#C9CDD6'; $ft.FontSize = 12.5; $ft.FontFamily = $win.FindResource('Mono'); $ft.LineHeight = 19
    $p.Children.Add($ft) | Out-Null
    $ex = New-DetailText (Get-ExcerptText $d.Repo) '#A3A9B5'; $ex.FontSize = 12.5
    $script:mExcerpt = $ex; $script:mExcerptRepo = $d.Repo; $p.Children.Add($ex) | Out-Null
    $p.Children.Add((New-DetailRule)) | Out-Null
    if ($f.Gated) {
        $p.Children.Add((New-DetailText 'This model needs a Hugging Face account and an agreement on its page. Forge sends no account data, so it cannot download it.' '#F2C14E')) | Out-Null
    } elseif (-not $d.Models.Count) {
        $p.Children.Add((New-DetailText 'This model has no GGUF file that Forge can use. Search for its name to find GGUF versions.' '#F2C14E')) | Out-Null
    } else {
        $hw = Get-ModelsHw
        $script:mDetailSig = Get-HwSignature $hw
        foreach ($m in $d.Models) {
            $fit = Get-ModelFit $m.Bytes $hw.VramMiB $hw.RamGB ([bool]$hw.Shared)
            # one answer for the details, the download, the disk check and Check it (Get-ModelFileState)
            $fs = Get-ModelFileState $m $d.Repo
            $here = @($fs.Rows | Where-Object { $_.State -ne 'verified' }).Count -eq 0
            $part = @($fs.Rows | Where-Object { $_.State -eq 'verified' -or $_.Have -gt 0 }).Count -gt 0
            $checks = @($fs.Other) + @($fs.Rows | Where-Object { $_.State -eq 'unknown' })
            $grid = [Windows.Controls.Grid]::new()
            foreach ($w in '84', '*', 'Auto') {
                $col = [Windows.Controls.ColumnDefinition]::new()
                $col.Width = if ($w -eq '*') { [Windows.GridLength]::new(1, 'Star') } elseif ($w -eq 'Auto') { [Windows.GridLength]::Auto } else { [Windows.GridLength]::new([double]$w) }
                $grid.ColumnDefinitions.Add($col)
            }
            $state = if ($here) { 'ready' } else { $fit.State }
            $st = New-ModelsLine $state (Get-FitColor $state) 13 'SemiBold'; $st.VerticalAlignment = 'Center'
            $grid.Children.Add($st) | Out-Null
            $mid = [Windows.Controls.StackPanel]::new(); $mid.VerticalAlignment = 'Center'
            $mn = New-ModelsLine $m.Name '' 13.5 'Medium'; $mn.TextWrapping = 'Wrap'; $mn.TextTrimming = 'None'
            $mid.Children.Add($mn) | Out-Null
            $sub = ('{0:N1} GB{1}   {2}' -f ($m.Bytes / 1GB), $(if ($m.Files.Count -gt 1) { ", $($m.Files.Count) parts" }), $(if ($here) { 'on this computer' } elseif ($part) { '{0:N1} GB left to download   {1}' -f ((Get-DownloadNeed $fs.Rows) / 1GB), $fit.Text } else { $fit.Text }))
            $mid.Children.Add((New-ModelsLine $sub '#A3A9B5' 12 '')) | Out-Null
            [Windows.Controls.Grid]::SetColumn($mid, 1); $grid.Children.Add($mid) | Out-Null
            if (-not $here -and $fit.State -ne 'too large') {
                $b = [Windows.Controls.Button]::new(); $b.Margin = [Windows.Thickness]::new(8, 0, 0, 0); $b.VerticalAlignment = 'Center'
                $b.Content = if ($part) { 'Continue' } else { 'Download' }
                if ($fit.State -eq 'fits' -or $part) { $b.Style = $win.FindResource('Pri') }
                $b.IsEnabled = -not (Test-WorkRuns); $script:mActionBtns.Add($b)
                $b.Tag = [pscustomobject]@{ Model = $m; Repo = $d.Repo }
                $b.Add_Click({ param($sender, $e) try { Start-ModelDownload $sender.Tag.Model $sender.Tag.Repo } catch { $ui.ModelsText.Text = "Failed: $_" } })
                [Windows.Controls.Grid]::SetColumn($b, 2); $grid.Children.Add($b) | Out-Null
            }
            $line = [Windows.Controls.Border]::new(); $line.BorderBrush = $win.FindResource('Line'); $line.BorderThickness = [Windows.Thickness]::new(0, 0, 0, 1)
            $line.Padding = [Windows.Thickness]::new(18, 8, 18, 8); $line.Child = $grid
            $p.Children.Add($line) | Out-Null
            # a file with one of these names that no record ties to this model: Check it reads it
            if ($checks.Count) {
                $differs = @($checks | Where-Object { $script:otherSource[$_.Path] -eq $d.Repo })
                $text = if ($differs.Count) { 'The file {0} is not a file of this model: its SHA-256 is different. A download of this model goes into {1}.' -f $differs[0].Path, (Get-ModelDir $d.Repo) }
                        else { 'A file with this name is in {0}. Forge cannot tell if it came from this publisher.' -f (Split-Path $checks[0].Path) }
                $p.Children.Add((New-DetailText $text '#F2C14E')) | Out-Null
                if (-not $differs.Count) {
                    $cb = [Windows.Controls.Button]::new(); $cb.Content = 'Check it'; $cb.HorizontalAlignment = 'Left'; $cb.Margin = [Windows.Thickness]::new(18, 0, 18, 8)
                    $cb.IsEnabled = -not (Test-WorkRuns); $script:mActionBtns.Add($cb)
                    $cb.Tag = [pscustomobject]@{ Model = $m; Repo = $d.Repo }
                    $cb.Add_Click({ param($sender, $e) try { Start-ModelCheck $sender.Tag.Model $sender.Tag.Repo } catch { $ui.ModelsText.Text = "Failed: $_" } })
                    $p.Children.Add($cb) | Out-Null
                }
            }
        }
    }
    $open = [Windows.Controls.Button]::new(); $open.Content = 'Open on Hugging Face'; $open.HorizontalAlignment = 'Left'; $open.Margin = [Windows.Thickness]::new(18, 12, 18, 14); $open.Tag = $d.Repo
    # the address is made from a checked owner/name only
    $open.Add_Click({ param($sender, $e) $r = [string]$sender.Tag; if (Test-HfName $r) { Start-Process "https://huggingface.co/$r" } })
    $p.Children.Add($open) | Out-Null
}

# the right side: one model or one stopped download on this computer
function Show-LocalDetail([string]$path) {
    $p = $ui.ModelsDetail; $p.Children.Clear(); $script:mExcerpt = $null; $script:mExcerptRepo = ''; $script:mShown = ''
    $item = Get-LocalModels | Where-Object { $_.Path -eq $path } | Select-Object -First 1
    if (-not $item) { return }
    $name = New-ModelsLine $item.Title '' 17 'SemiBold'; $name.TextWrapping = 'Wrap'; $name.TextTrimming = 'None'; $name.Margin = [Windows.Thickness]::new(18, 14, 18, 4)
    $p.Children.Add($name) | Out-Null
    $pt = New-DetailText $path '#C9CDD6'; $pt.FontSize = 12; $pt.FontFamily = $win.FindResource('Mono'); $p.Children.Add($pt) | Out-Null
    $row = [Windows.Controls.StackPanel]::new(); $row.Orientation = 'Horizontal'; $row.Margin = [Windows.Thickness]::new(18, 8, 18, 14)
    if ($item.Part) {
        $repo = [string](Get-ModelsData).parts[$path]
        $p.Children.Add((New-DetailText 'This download stopped before its end. The part on the disk stays; the download continues there.' '#F2C14E')) | Out-Null
        if (Test-HfName $repo) {
            $b = [Windows.Controls.Button]::new(); $b.Content = 'Show its model to continue'; $b.Style = $win.FindResource('Pri'); $b.Tag = $repo
            $b.Add_Click({ param($sender, $e) try { $r = [string]$sender.Tag; Open-ModelsTab 'Search' (($r -split '/')[1] -replace '[^A-Za-z0-9._-]', ' '); Select-Model $r } catch { $ui.ModelsText.Text = "Failed: $_" } })
            $row.Children.Add($b) | Out-Null
        } else { $p.Children.Add((New-DetailText 'Forge does not know where this file came from. Search for its model, then press Continue there.' '#A3A9B5')) | Out-Null }
    } else {
        $b = [Windows.Controls.Button]::new(); $b.Content = 'Use this model'; $b.Style = $win.FindResource('Pri'); $b.Tag = $path
        $b.Add_Click({
            param($sender, $e)
            foreach ($m in $ui.ModelBox.Items) { if ($m.Path -eq [string]$sender.Tag) { $ui.ModelBox.SelectedItem = $m; Set-ModelsStatus 'This model is selected in the box at the top. Press Start to run it.'; break } }
        })
        $row.Children.Add($b) | Out-Null
    }
    $o = [Windows.Controls.Button]::new(); $o.Content = 'Open its folder'; $o.Tag = (Split-Path $path)
    $o.Add_Click({ param($sender, $e) try { Start-Process explorer.exe -ArgumentList ('"' + [string]$sender.Tag + '"') } catch { } })
    $row.Children.Add($o) | Out-Null
    $p.Children.Add($row) | Out-Null
}

# The details show the files of the models folder as they were when they were drawn. Draw them again when
# that changed: at the end of a download or a check, and with a new models folder (review: they still said
# ready, or kept the buttons of a stopped download off). Only the selected model, or on the Local tab its
# file. This sends no request to Hugging Face (Select-Model does).
function Update-ShownDetail {
    $k = $script:mSelected
    if (-not $k) { return }
    if ($script:mTab -eq 'Local' -and -not (Test-HfName $k)) { Show-LocalDetail $k; return }
    if (Test-HfName $k) { Show-SelectedDetail $k }
}

# The Download, Continue and Check it buttons work only when no other work runs: Test-WorkRuns, the test of
# their click. Work starts and ends while the details stay (a download, the Setup test, a tool install, the
# programs, an update or a build of llama.cpp), so the 300 ms timer sets the buttons, as Update-SetupNext
# does for the buttons of the Setup page.
function Update-DetailButtons {
    $on = -not (Test-WorkRuns)
    foreach ($b in $script:mActionBtns) { if ($b.IsEnabled -ne $on) { $b.IsEnabled = $on } }
}

function Select-ModelsDir {
    if ($script:setupBusy) { Set-ModelsStatus 'A download runs now. Change the folder when it is complete.'; return }
    $dlg = [Microsoft.Win32.OpenFolderDialog]::new()
    $dlg.Title = 'Folder for the models'
    if (Test-Path -LiteralPath $ModelsDir) { $dlg.InitialDirectory = $ModelsDir }
    if (-not $dlg.ShowDialog($win)) { return }
    Set-ModelsDir $dlg.FolderName
}

# A new models folder. Each part of the window that shows the models of the folder is drawn again: the model
# box, the list, the details, and the Setup page, which counts the models and names the folder (review).
function Set-ModelsDir([string]$dir) {
    if ($script:setupBusy) { Set-ModelsStatus 'A download runs now. Change the folder when it is complete.'; return }
    $script:ModelsDir = $dir
    $d = Get-ModelsData; $d.modelsDir = $script:ModelsDir; Save-ModelsData $d
    $ui.ModelsDirText.Text = "Models folder: $ModelsDir"
    Update-Models
    Update-ModelsView
    try { Update-ShownDetail } catch { }
    # not while Setup work runs, as Check again: the page catches up when that work ends (Update-SetupProgress)
    if ($script:setupShown -and -not (Test-SetupRuns)) { try { Update-Setup } catch { } }
    Set-ModelsStatus "The models folder is now $ModelsDir. Files in the old folder stay where they are."
}

# ---- the download of one model ----

# The last step of a model download (Codex review F4): the checks keep each new file as a part, and this
# moves all of them when every file passed, so a stop never leaves the files of two versions. Before the
# first move, each part must still be the file that certutil read (size and time of writing), and no
# program may hold an installed file open. A move that fails puts back the files that moved. The records
# are written after the last move. Not covered: Forge stopped by force between two moves.
$script:moveFile = { param([string]$from, [string]$to) [System.IO.File]::Move($from, $to) }
function Complete-ModelSwap($dl) {
    $set = @($dl.Checked)
    foreach ($c in $set) {
        $it = Get-Item -LiteralPath $c.Part -ErrorAction Ignore
        if (-not $it -or $it.Length -ne $c.Size -or $it.LastWriteTimeUtc.Ticks -ne $c.Written) { throw "$($c.Name).part changed after its check. No installed file changed." }
        $old = $c.Final + '.forge-old'
        if (Test-Path -LiteralPath $old) {
            try { Remove-Item -LiteralPath $old -Force } catch { throw "Forge cannot remove $($c.Name).forge-old of an earlier update: a program uses it. No installed file changed." }
        }
        if (Test-Path -LiteralPath $c.Final) {
            try { $h = [System.IO.File]::Open($c.Final, 'Open', 'Read', 'None'); $h.Dispose() }
            catch { throw "A program uses $($c.Name) now. Stop that program, for example a server that runs this model. No installed file changed, and the checked new files wait as parts." }
        }
    }
    $moved = [System.Collections.Generic.List[object]]::new()
    try {
        foreach ($c in $set) {
            $m = [pscustomobject]@{ C = $c; Old = $false; New = $false }; $moved.Add($m)
            if (Test-Path -LiteralPath $c.Final) { & $script:moveFile $c.Final ($c.Final + '.forge-old'); $m.Old = $true }
            & $script:moveFile $c.Part $c.Final; $m.New = $true
        }
    } catch {
        $e = $_.Exception; if ($e.InnerException) { $e = $e.InnerException }
        $why = $e.Message.Trim(); if ($why -notmatch '[.!?]$') { $why += '.' }
        $lost = 0
        # put back what moved, the last move first
        for ($i = $moved.Count - 1; $i -ge 0; $i--) {
            $m = $moved[$i]
            try {
                if ($m.New) { [System.IO.File]::Move($m.C.Final, $m.C.Part) }
                if ($m.Old) { [System.IO.File]::Move($m.C.Final + '.forge-old', $m.C.Final) }
            } catch { $lost++; Add-UpdLog "Could not put back $($m.C.Name): $($_.Exception.Message)" }
        }
        if ($lost) { throw "Forge could not put the new files in place: $why It could not put back $lost old file(s): the log names them. Each file is in the folder, as .forge-old or .part." }
        throw "Forge could not put the new files in place: $why No installed file changed."
    }
    foreach ($c in $set) {
        Remove-Item -LiteralPath ($c.Final + '.forge-old') -Force -ErrorAction Ignore
        Set-PartSource $c.Part ''
        # the record ties the checked file to this model (Test-FileRecord)
        Set-FileRecord $c.Final $dl.Tag $c.Sha $c.Size
    }
    Add-UpdLog "The $($set.Count) checked file(s) are in place."
}

function Start-ModelDownload($model, [string]$repo, [switch]$Confirmed) {
    if (Test-WorkRuns) { Set-ModelsStatus 'Another task runs now. Try again when it is complete.'; return }
    if (-not (Test-HfName $repo)) { return }
    $curl = Join-Path $env:SystemRoot 'System32\curl.exe'; $cert = Join-Path $env:SystemRoot 'System32\certutil.exe'
    if (-not (Test-Path -LiteralPath $curl) -or -not (Test-Path -LiteralPath $cert)) { Set-ModelsStatus 'This Windows has no curl.exe or certutil.exe. Download the file in a browser, and put it in the models folder.'; return }
    # one answer for the details, the download, the disk check and Check it (Get-ModelFileState): the files
    # that this model still needs in its own folder, with the picture file (mmproj) of a vision model
    $fs = Get-ModelFileState $model $repo
    $dir = $fs.Dir
    $files = @($fs.Rows | Where-Object { $_.State -ne 'verified' })
    if (-not $files.Count) { Set-ModelsStatus "$($model.Name) is on this computer already."; return }
    $mm = @($files | Where-Object { $_.Name -like 'mmproj*' })
    $need = Get-DownloadNeed $fs.Rows; $total = [long](($fs.Rows | Measure-Object Size -Sum).Sum)
    if ((Get-FreeGB $dir) * 1GB -lt $need * 1.02) { Set-ModelsStatus ('Not sufficient disk space: the download needs {0:N1} GB more on the drive of {1}.' -f ($need / 1GB), $ModelsDir); return }
    if (-not $Confirmed -and -not (Confirm-User ("Download this model?`n`n{0}{4}`nFrom: huggingface.co/{1}`nTo: {2}`nSize: {3:N1} GB   {5:N1} GB are here   {6:N1} GB to download`n`nA download that stops continues at the same place the next time." -f $model.Name, $repo, $dir, ($total / 1GB), $(if ($mm.Count) { "`nWith: $($mm[0].Name) (for images)" }), (($total - $need) / 1GB), ($need / 1GB)) 'Models')) { return }
    try { New-Item -ItemType Directory -Force -Path $dir | Out-Null } catch { Set-ModelsStatus "Cannot make the folder $dir : $_"; return }
    # A file with no fitting record stays where it is (Hugging Face can have a newer file with the same name):
    # the download writes a new part, and the parts replace the files only after certutil checked all of them.
    $script:dl = [pscustomobject]@{ Assets = $files; Index = 0; Dir = $dir; Release = $model.Name; Tag = $repo; Backend = 'model'; Checked = [System.Collections.Generic.List[object]]::new() }
    $script:setupBusy = $true
    try {
        Show-ModelsBusy $true
        Set-ModelsStatus "Starting the download of $($model.Name)..."
        $list = [System.Collections.Generic.List[object]]::new()
        foreach ($f in $files) {
            $part = Join-Path $dir ($f.name + '.part'); $final = Join-Path $dir $f.name
            $have = if (Test-Path -LiteralPath $part) { (Get-Item -LiteralPath $part).Length } else { 0 }
            $action = Get-PartAction $have $f.size
            if ($action -eq 'restart') { Remove-Item -LiteralPath $part -Force }
            Set-PartSource $part $repo
            if ($action -ne 'check') {
                $url = "$($script:hfSite)/$repo/resolve/main/$(if ($f.rel) { $f.rel } else { $f.name })"
                # "--continue-at -" goes on where a file on the disk stops
                $list.Add((New-Step "download $($f.name)" $curl ([string[]]@('--location', '--fail', '--silent', '--show-error', '--proto', '=https', '--proto-redir', '=https', '--continue-at', '-', '--output', $part, $url)) $dir $null {
                    $f = $script:dl.Assets[$script:dl.Index]; $part = Join-Path $script:dl.Dir ($f.name + '.part')
                    if ((Get-Item -LiteralPath $part).Length -ne $f.size) { throw "$($f.name) has the wrong size" }
                    Set-ModelsStatus "Checking $($f.name)..."
                    $script:lastHash = ''
                }))
            }
            # certutil prints the SHA-256 on a line of its own; Add-UpdLog keeps it in $script:lastHash. A checked
            # file stays a part, with its size and time of writing. After the check of the last file, one step
            # moves them all (Complete-ModelSwap), so a stop never leaves files of two versions (Codex review F4).
            $list.Add((New-Step "checksum of $($f.name)" $cert ([string[]]@('-hashfile', $part, 'SHA256')) $dir $null {
                $f = $script:dl.Assets[$script:dl.Index]; $part = Join-Path $script:dl.Dir ($f.name + '.part')
                if ($script:lastHash -ne $f.sha) {
                    Remove-Item -LiteralPath $part -Force -ErrorAction Ignore
                    Set-PartSource $part ''
                    throw "$($f.name) does not match its checksum. The file was removed."
                }
                $it = Get-Item -LiteralPath $part
                $script:dl.Checked.Add([pscustomobject]@{ Name = $f.name; Part = $part; Final = (Join-Path $script:dl.Dir $f.name); Sha = $f.sha; Size = [long]$f.size; Written = $it.LastWriteTimeUtc.Ticks })
                Add-UpdLog "$($f.name): size and checksum are correct."
                $script:lastHash = ''
                $script:dl.Index++
                if ($script:dl.Index -ge @($script:dl.Assets).Count) { Complete-ModelSwap $script:dl }
            }))
        }
        $script:lastHash = ''
        Start-Steps $list {
            $name = $script:dl.Release
            $script:dl = $null; $script:setupBusy = $false
            Show-ModelsBusy $false
            Update-Models
            try { Update-ModelsView } catch { }; try { Update-ShownDetail } catch { }
            if ($script:setupShown) { try { Update-Setup } catch { } }
            Set-ModelsStatus "The model $name is ready. Select it in the box at the top, then press Start."
        } {
            param($s, $code)
            $why = if ($code -eq -1 -and $script:stepError) {
                       $t = Format-StepError
                       if ($t -match 'checksum') { "$t Download it again." } else { "$t Press Continue to try again." }
                   }
                   elseif ($s.Show -like 'download*') { "The download stopped (curl code $code). Check the network connection, then press Continue. The part that is on the disk stays." }
                   elseif ($s.Show -like 'checksum*') { "Forge could not compute the checksum of the file (certutil code $code). The part on the disk stays: press Continue to try again." }
                   else { "A step failed: $($s.Show)." }
            Stop-SetupWork $why
        } { Stop-SetupWork 'The download was stopped. Press Continue to go on at the same place.' }
    } catch { Stop-SetupWork "The download could not start: $($_.Exception.Message)" }
}

# Check it: certutil reads the files that have the names of this model's files but no record of it, and
# compares each SHA-256 with the one of Hugging Face. A match writes the record; a difference is kept in
# $script:otherSource, and the details then say that the file came from another source.
$script:otherSource = @{}
function Start-ModelCheck($model, [string]$repo) {
    if (Test-WorkRuns) { Set-ModelsStatus 'Another task runs now. Try again when it is complete.'; return }
    if (-not (Test-HfName $repo)) { return }
    $cert = Join-Path $env:SystemRoot 'System32\certutil.exe'
    if (-not (Test-Path -LiteralPath $cert)) { Set-ModelsStatus 'This Windows has no certutil.exe, so Forge cannot check the file.'; return }
    $fs = Get-ModelFileState $model $repo
    $items = @(@($fs.Other) + @($fs.Rows | Where-Object { $_.State -eq 'unknown' }))
    if (-not $items.Count) { return }
    $script:dl = [pscustomobject]@{ Assets = $items; Index = 0; Dir = (Split-Path $items[0].Path); Release = $model.Name; Tag = $repo; Backend = 'model' }
    $script:setupBusy = $true
    try {
        Show-ModelsBusy $true
        $list = [System.Collections.Generic.List[object]]::new()
        foreach ($it in $items) {
            $list.Add((New-Step "check $($it.Name)" $cert ([string[]]@('-hashfile', $it.Path, 'SHA256')) (Split-Path $it.Path) $null {
                $c = $script:dl.Assets[$script:dl.Index]
                if ($script:lastHash -and $script:lastHash -ceq ([string]$c.Sha).ToLowerInvariant()) {
                    Set-FileRecord $c.Path $script:dl.Tag $c.Sha $c.Size
                    [void]$script:otherSource.Remove($c.Path)
                    Add-UpdLog "$($c.Name): the SHA-256 is the one of $($script:dl.Tag)."
                } else {
                    $script:otherSource[$c.Path] = $script:dl.Tag
                    Add-UpdLog "$($c.Name): the SHA-256 is not the one of $($script:dl.Tag). The file came from another source."
                }
                $script:lastHash = ''
                $script:dl.Index++
            }))
        }
        $script:lastHash = ''
        Set-ModelsStatus "Checking $($items.Count) file(s) of $($model.Name). A large file takes some minutes..."
        Start-Steps $list {
            $script:dl = $null; $script:setupBusy = $false
            Show-ModelsBusy $false
            Update-Models
            try { Update-ModelsView } catch { }; try { Update-ShownDetail } catch { }
            Set-ModelsStatus 'The check is complete. The details show the result.'
        } { param($s, $code) Stop-SetupWork "Forge could not compute the checksum of the file (certutil code $code)." } { Stop-SetupWork 'The check was stopped.' }
    } catch { Stop-SetupWork "The check could not start: $($_.Exception.Message)" }
}

# ---- Setup: install or update one tool with winget ----

$script:setupBusy = $false
$script:buildCuda = 'OFF'; $script:buildVulkan = 'OFF'    # set by Test-BuildReady before each build
$script:wingetExe = (Get-Command winget.exe -ErrorAction Ignore).Source
if ($script:setupSim['winget'] -eq 'none') { $script:wingetExe = '' }

# The arguments for winget. The package name comes from the table only, never from typed text.
function Get-InstallArgs([string]$toolName, [string]$state) {
    $t = $script:setupTools | Where-Object { $_.Name -eq $toolName } | Select-Object -First 1
    if (-not $t -or -not $t.Winget) { return @() }
    $verb = if ($state -eq 'old') { 'upgrade' } else { 'install' }
    $list = @($verb, '--id', $t.Winget, '-e', '--source', 'winget', '--accept-source-agreements', '--accept-package-agreements', '--disable-interactivity')
    if ($t.Name -eq 'Visual Studio C++ tools') { $list += @('--override', '--passive --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended') }
    return $list
}

# What an exit code of winget means (winget-cli, doc "returnCodes.md"): ok, restart, cancelled or failed.
function Get-InstallOutcome([int]$code) {
    switch ($code) {
        0           { return 'ok' }
        -1978335189 { return 'ok' }          # no applicable update found
        -1978335135 { return 'ok' }          # the package is installed already
        -1978334963 { return 'ok' }          # another version is installed already
        -1978334967 { return 'restart' }     # restart to finish the installation
        -1978334966 { return 'restart' }     # restart, then try again
        -1978334965 { return 'restart' }     # the installer starts a restart
        -1978334964 { return 'cancelled' }   # the user cancelled the installer
        default     { return 'failed' }
    }
}

# the tools that winget can install or update now, in the order of the list
function Get-InstallList($rows) {
    if (-not $script:wingetExe) { return @() }
    return @($rows | Where-Object { $_.Needed -and $_.State -ne 'found' -and -not $_.Installer -and (Get-InstallArgs $_.Name $_.State).Count })
}

# "Install all": one question that shows each command, then the installs run one after the other
function Start-AllInstalls([switch]$Confirmed) {
    $list = @(Get-InstallList $script:setupRows)
    if (-not $list.Count) { return }
    if (-not $Confirmed) {
        $show = ($list | ForEach-Object { "winget " + ((Get-InstallArgs $_.Name $_.State | Select-Object -First 3) -join ' ') + "   ($($_.Name))" }) -join "`n"
        if (-not (Confirm-User "Install these $($list.Count) tools, one after the other?`n`n$show`n`nEach command accepts the licence terms of its package for you. Windows can ask for permission for each one. If one install fails or needs a restart, the others wait." 'Setup')) { return }
    }
    $script:installQueue = [System.Collections.Generic.List[string]]::new()
    foreach ($r in $list) { $script:installQueue.Add($r.Name) }
    Start-QueuedInstall
}

function Start-QueuedInstall {
    while ($script:installQueue -and $script:installQueue.Count) {
        $name = $script:installQueue[0]; $script:installQueue.RemoveAt(0)
        $row = $script:setupRows | Where-Object { $_.Name -eq $name -and $_.Needed -and $_.State -ne 'found' -and -not $_.Installer } | Select-Object -First 1
        if ($row) { Start-ToolInstall $row -Confirmed; return }      # a tool that is found now is skipped
    }
}

function Complete-ToolInstall([string]$name, [int]$code, [string]$why = '') {
    $script:setupBusy = $false
    $outcome = Get-InstallOutcome $code
    try { Update-ProcessPath; Update-Setup } catch { }
    if ($outcome -eq 'ok' -and $script:installQueue -and $script:installQueue.Count) { Start-QueuedInstall; if ($script:setupBusy) { return } }
    elseif ($outcome -ne 'ok' -and $script:installQueue -and $script:installQueue.Count) {
        Add-UpdLog "Not installed after this: $($script:installQueue -join ', ')."
        $script:installQueue.Clear()
    }
    $now = $script:setupRows | Where-Object { $_.Name -eq $name } | Select-Object -First 1
    if ($outcome -eq 'restart') {
        $ui.SetupText.Text = "Restart Windows to complete the install of $name. Then start Forge again: Setup continues here."
    } elseif ($outcome -eq 'cancelled') {
        $ui.SetupText.Text = "The install of $name was cancelled. Nothing changed."
    } elseif ($outcome -eq 'failed' -and $why) {
        $ui.SetupText.Text = "The install of $name did not run: $why"
    } elseif ($outcome -eq 'failed') {
        $ui.SetupText.Text = "The install of $name failed (winget code $code). The log below has the reason."
    } elseif ($now -and $now.State -ne 'found') {
        # winget says it is done, but this window does not find the tool yet
        if ($now.Installer) { $ui.SetupText.Text = "Visual Studio is installed, but without the C++ tools. Press 'Open the Visual Studio Installer', then Modify, and select Desktop development with C++. Then press Check again." }
        elseif ($code -in -1978335135, -1978334963) { $ui.SetupText.Text = "winget reports that $name is installed already, but Forge does not find it. Close Forge and start it again. If it is still missing, repair or install $name again." }
        else { $ui.SetupText.Text = "$name is installed, but Forge does not find it yet. Close Forge and start it again." }
    }
}

function Start-ToolInstall($row, [switch]$Confirmed) {
    if (Test-WorkRuns) { $ui.SetupText.Text = 'Another task runs now. Try again when it is complete.'; return }
    $list = Get-InstallArgs $row.Name $row.State
    if (-not $list.Count -or -not $script:wingetExe) { return }
    $show = 'winget ' + (($list | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' ')
    if (-not $Confirmed) {
        $size = if ($row.SizeGB) { "`n`nThis tool needs approximately $($row.SizeGB) GB on the disk." } else { '' }
        if (-not (Confirm-User "Install $($row.Name)?`n`nForge runs this command:`n$show`n`nThe command accepts the licence terms of the package for you. Windows can ask for permission.$size" 'Setup')) { return }
    }
    $exe = $script:wingetExe; $arguments = [string[]]$list
    if ($script:setupSim['fake']) {
        # a test run: no install, only an exit code
        $exe = $env:ComSpec; $arguments = [string[]]@('/d', '/c', "echo fake install of $($row.Name)& exit /b $([int]$script:setupSim['fakecode'])")
    }
    $script:setupBusy = $true
    try {
        $script:setupTool = $row.Name
        $ui.SetupLog.Visibility = 'Visible'
        $ui.SetupText.Text = "Installing $($row.Name)... Do not close this window."
        Show-SetupRows $script:setupRows                 # the buttons go off while the install runs
        # an installer must run to its end, so this step cannot be cancelled
        Start-Steps @(New-Step $show $exe $arguments ([System.IO.Path]::GetPathRoot($env:SystemRoot)) $null $null -noCancel) {
            Complete-ToolInstall $script:setupTool 0
        } {
            param($s, $code)
            Complete-ToolInstall $script:setupTool ([int]$code) $(if ($code -eq -1) { Format-StepError } else { '' })
        } {
            Complete-ToolInstall $script:setupTool -1978334964
        }
    } catch { $script:setupBusy = $false; $ui.SetupText.Text = "The install could not start: $($_.Exception.Message)"; try { Show-SetupRows $script:setupRows } catch { } }
}

# ---- the step runner ----

# $noCancel: the step writes the source folder (git merge). It always runs to its end;
# a kill in the middle can leave files half written and a lock file in .git.
function New-Step([string]$show, [string]$exe, [string[]]$arguments, [string]$cwd, $env, [scriptblock]$ok, [switch]$noCancel) {
    return [pscustomobject]@{ Show = $show; Exe = $exe; Args = $arguments; Cwd = $cwd; Env = $env; Ok = $ok; NoCancel = [bool]$noCancel }
}

# Runs a done, fail or cancel callback of the step runner. A callback that throws must not leave a
# task marked as running: Setup work ends with Stop-SetupWork, and an update shows its real state.
function Invoke-StepCallback([scriptblock]$block, [object[]]$params) {
    try { & $block @params }
    catch {
        $err = $_.Exception.Message
        Add-UpdLog "Stopped: $err"
        if (($script:setupBusy -or $script:dl) -and -not $script:step -and -not $script:test) {
            try { Stop-SetupWork "Stopped: $err" } catch { $script:setupBusy = $false; $script:dl = $null }
        }
        if ($script:upd -in $script:updBusy -and -not $script:step) {
            try { Update-Versions } catch { try { Set-Upd 'failed' "Stopped: $err" } catch { } }
        }
    }
}

# the error of the last step that failed in Forge itself (a check after the step, or a start), as one sentence
function Format-StepError {
    $t = [string]$script:stepError
    if ($t -and $t -notmatch '[.!?]$') { $t += '.' }
    return $t
}

function Start-Steps($list, [scriptblock]$done, [scriptblock]$fail, [scriptblock]$cancel) {
    $script:stepError = ''
    $script:steps.Clear()
    foreach ($x in $list) { $script:steps.Add($x) }
    $script:onDone = $done; $script:onFail = $fail; $script:onCancel = $cancel
    $script:taskCancel = $false
    $script:cancelAfter = $false
    Start-NextStep
}

function Start-NextStep {
    if ($script:steps.Count -eq 0) {
        $script:step = $null
        $d = $script:onDone; $script:onDone = $null
        if ($d) { Invoke-StepCallback $d @() }
        return
    }
    $s = $script:steps[0]; $script:steps.RemoveAt(0)
    Add-UpdLog ('> ' + $s.Show)
    try {
        $task.Protected = [bool]$s.NoCancel
        $task.Start($s.Exe, [string[]]$s.Args, $s.Cwd, '', $s.Env)
        $script:step = $s
    } catch {
        $script:step = $null; $script:steps.Clear()
        $task.Protected = $false
        Add-UpdLog "Could not start: $_"
        $inner = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { $_.Exception.Message }
        $script:stepError = "$($s.Show) could not start: $inner"
        if ($script:onFail) { Invoke-StepCallback $script:onFail @($s, -1) }
    }
}

# runs on a timer: moves the task output to the log and starts the next step
function Update-Tasks {
    $line = $null
    while ($task.Lines.TryDequeue([ref]$line)) {
        Add-UpdLog $line
        if ($script:upd -eq 'building' -and $line -match '^\[(\d+)/(\d+)\]') {
            $ui.UpdProgress.Value = 100 * [int]$Matches[1] / [Math]::Max(1, [int]$Matches[2])
            $ui.UpdText.Text = "Building $($Matches[1]) / $($Matches[2])"
        }
    }
    if (-not $script:step -or $task.Running) { return }
    # lets the last output lines arrive; bounded, because a child that outlives the step can hold the pipe open
    [void]$task.P.WaitForExit(2000)
    $task.WaitOutput(2000)
    while ($task.Lines.TryDequeue([ref]$line)) { Add-UpdLog $line }
    $s = $script:step; $script:step = $null
    $task.Protected = $false
    $code = $task.ExitCode
    if ($script:taskCancel) {
        $script:steps.Clear(); $script:taskCancel = $false
        Add-UpdLog 'Cancelled.'
        if ($script:onCancel) { Invoke-StepCallback $script:onCancel @() }
    } elseif ($code -eq 0 -and $script:cancelAfter) {
        # Cancel came while a step that must not be killed ran: stop here, after it
        $script:steps.Clear(); $script:cancelAfter = $false
        Add-UpdLog 'Cancelled after the source update. The source is complete; it is not built yet.'
        if ($script:onCancel) { Invoke-StepCallback $script:onCancel @() }
    } elseif ($code -eq 0) {
        try { if ($s.Ok) { & $s.Ok } }
        catch {
            $script:steps.Clear()
            Add-UpdLog "Stopped: $_"
            $script:stepError = $_.Exception.Message
            if ($script:onFail) { Invoke-StepCallback $script:onFail @($s, -1) }
            return
        }
        Start-NextStep
    } else {
        $script:steps.Clear()
        Add-UpdLog "Stopped with exit code $code."
        if ($script:onFail) { Invoke-StepCallback $script:onFail @($s, $code) }
    }
}

function Stop-Task {
    if (-not $script:step) { return }
    if ($script:step.NoCancel) {
        $script:cancelAfter = $true
        Add-UpdLog 'Git writes the source files now. This step runs to its end, then the update stops.'
        return
    }
    $script:taskCancel = $true
    $task.Stop()                                # the step and all its child processes
}

# ---- check ----

# only the default branch and the tags: the repository has hundreds of other branches
function Get-FetchArgs {
    $default = [string](Invoke-GitText symbolic-ref --short refs/remotes/origin/HEAD | Select-Object -First 1)
    $branch = $default -replace '^origin/', ''
    if ($branch -and $branch -match '^[A-Za-z0-9._/-]+$') { return @('fetch', '--tags', 'origin', $branch) }
    return @('fetch', '--tags', 'origin')
}

function Start-Check {
    # the speed test loads programs from bin: no work of the Update tab starts under it (nit 1 of the review)
    if ($script:speedTest) { Add-UpdLog 'Another task runs now. Try again when it is complete.'; return }
    if ($script:setupBusy) { Add-UpdLog 'Setup installs a tool now. Try again when it is complete.'; return }
    if ($script:upd -in $script:updBusy -or -not $script:RepoDir) { return }
    if (-not $script:gitExe) { Add-UpdLog 'Git is not installed, so the remote check cannot run.'; return }
    Set-Upd 'checking' 'Checking the remote...'
    $after = {
        Update-Versions
    }
    $fetch = Get-FetchArgs
    Start-Steps @(New-Step ('git ' + ($fetch -join ' ')) $script:gitExe (Get-GitArgs @fetch) $script:RepoDir $null {
        $script:lastCheck = (Get-Date).ToString('yyyy-MM-dd HH:mm')
        Save-Settings
    }) $after {
        Update-Versions
        $ui.CheckedText.Text = 'could not check (no network?). The count is from the last fetch.'
    } $after
}

# ---- build ----

# all checks before a build; false = the build must not start (the reason is in the log)
# Which GPU support a build gets: 'cuda', 'vulkan' or 'cpu'. A build that exists keeps its choice.
# Ask holds a question when the answer is 'cpu' on a computer that has a GPU.
function Get-BuildBackend([string]$maker, [bool]$hasCuda, [bool]$hasVulkan, [string]$cachedCuda, [string]$cachedVulkan) {
    $mk = { param($n, $ask) [pscustomobject]@{ Name = $n; Ask = $ask } }
    if ($cachedCuda -eq 'ON' -and $hasCuda) { return (& $mk 'cuda' '') }
    if ($cachedVulkan -eq 'ON' -and $hasVulkan) { return (& $mk 'vulkan' '') }
    if ($cachedCuda -eq 'OFF' -and $cachedVulkan -ne 'ON') { return (& $mk 'cpu' '') }
    if ($hasCuda -and $maker -in 'nvidia', 'none') { return (& $mk 'cuda' '') }
    if ($hasVulkan -and $maker -in 'amd', 'intel') { return (& $mk 'vulkan' '') }
    if ($maker -eq 'nvidia') { return (& $mk 'cpu' "The CUDA toolkit was not found.`n`nBuild for the CPU only? The model then does not use the GPU.") }
    if ($maker -in 'amd', 'intel') { return (& $mk 'cpu' "The Vulkan SDK was not found.`n`nBuild for the CPU only? The model then does not use the GPU.") }
    return (& $mk 'cpu' '')
}

function Test-BuildReady {
    Set-Upd $script:upd 'Checking the tools...'
    $win.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Render)
    $list = Get-Prerequisites 'build' $script:RepoDir
    Show-Prerequisites $list
    $missing = @($list | Where-Object { -not $_.Ok -and $_.Required })
    if ($missing) {
        foreach ($m in $missing) { Add-UpdLog "Missing: $($m.Name). Fix: $($m.Fix)" }
        return $false
    }
    # keep the choice of the build that exists; a new build uses CUDA when the toolkit is there
    $cache = Join-Path $script:RepoDir 'build-win\CMakeCache.txt'
    $cached = if (Test-Path -LiteralPath $cache) { [string](Select-String -LiteralPath $cache -Pattern '^GGML_CUDA:BOOL=(\w+)' | Select-Object -First 1 | ForEach-Object { $_.Matches[0].Groups[1].Value }) } else { '' }
    $cachedV = if (Test-Path -LiteralPath $cache) { [string](Select-String -LiteralPath $cache -Pattern '^GGML_VULKAN:BOOL=(\w+)' | Select-Object -First 1 | ForEach-Object { $_.Matches[0].Groups[1].Value }) } else { '' }
    $maker = (Get-Hardware $script:RepoDir).Maker
    $b = Get-BuildBackend $maker ([bool](Find-Tool 'nvcc.exe')) ([bool]((Find-Tool 'glslc.exe') -and $env:VULKAN_SDK)) $cached $cachedV
    if ($b.Ask -and -not (Confirm-User $b.Ask 'Build')) { Add-UpdLog 'Not built: no GPU toolkit.'; return $false }
    $script:buildCuda = if ($b.Name -eq 'cuda') { 'ON' } else { 'OFF' }
    $script:buildVulkan = if ($b.Name -eq 'vulkan') { 'ON' } else { 'OFF' }
    Add-UpdLog "The build is for: $($b.Name)."
    if ($script:state -in 'Loading', 'Ready') {
        if (-not (Confirm-User "The server must stop before the build, because Windows locks its files.`n`nStop the server now?" 'Build')) { Add-UpdLog 'Not built: the server runs.'; return $false }
        Stop-Server
    }
    for ($i = 0; $i -lt 10 -and (Get-BuildFolderUsers).Count; $i++) { Start-Sleep -Milliseconds 300 }
    $users = Get-BuildFolderUsers
    if ($users.Count) {
        Add-UpdLog ('Not built: these programs run from the build folder. Close them, then build again: ' + (($users | ForEach-Object { "$($_.ProcessName) (process $($_.Id))" }) -join ', '))
        return $false
    }
    return $true
}

# The copy of the programs (bin.before-update) counts only with its manifest (Codex review F1): the name and
# the size of each file, written after the last file was copied. Go back and the rollback of a failed build
# use a copy only when each file of its manifest is there with that size.
$script:copyManifestName = 'forge-copy-manifest.txt'
function Write-CopyManifest([string]$dir) {
    $root = [System.IO.Path]::GetFullPath($dir).TrimEnd('\') + '\'
    $lines = foreach ($f in @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force)) {
        $rel = $f.FullName.Substring($root.Length)
        if ($rel -ieq $script:copyManifestName) { continue }
        "$rel`t$($f.Length)"
    }
    [System.IO.File]::WriteAllLines((Join-Path $dir $script:copyManifestName), [string[]]@($lines), [System.Text.UTF8Encoding]::new($false))
}
function Test-CopyManifest([string]$dir) {
    if (-not $dir) { return $false }
    $m = [System.IO.Path]::Combine($dir, $script:copyManifestName)
    if (-not [System.IO.File]::Exists($m)) { return $false }
    $n = 0; $server = $false
    try {
        foreach ($line in [System.IO.File]::ReadAllLines($m)) {
            if (-not $line) { continue }
            $p = $line -split "`t"
            if ($p.Count -ne 2 -or $p[1] -cnotmatch '^[0-9]{1,15}\z' -or -not $p[0] -or [System.IO.Path]::IsPathRooted($p[0]) -or $p[0] -match '(^|[\\/])\.\.([\\/]|$)') { return $false }
            $fi = [System.IO.FileInfo]::new([System.IO.Path]::Combine($dir, $p[0]))
            if (-not $fi.Exists -or $fi.Length -ne [long]$p[1]) { return $false }
            if ($p[0] -ieq 'llama-server.exe') { $server = $true }
            $n++
        }
    } catch { return $false }
    return ($n -gt 0 -and $server)
}
# the copy of a folder, and the remove of a folder after a swap (a check puts a stand-in here)
$script:copyFolder = { param([string]$from, [string]$to) Copy-Item -LiteralPath $from -Destination $to -Recurse }
$script:removeFolder = { param([string]$dir) Remove-Item -LiteralPath $dir -Recurse -Force }
# the name of the earlier copy while the new copy moves in: bin.before-update.earlier
$script:copySideSuffix = '.earlier'

# A swap of the copy that stopped between its two moves (Forge ended, or the move in and the move back both
# failed) leaves no bin.before-update, the earlier copy in the side folder and the new copy in .new. This puts the
# earlier copy back. Only that state has a .new beside the side folder: Backup-Programs removes a side folder that
# is left before it copies. A side folder that is left after Go back or a rollback (no .new) is a copy of two builds
# back, and it stays where it is (round 3 of the review of 25a830f). The repair asks that .new is there, not that
# its manifest can be read: a scanner can hold that file open (the Codex review of 781886f).
function Repair-ProgramsCopy([switch]$AtStart, [bool]$TestRun = $script:testRun) {
    if (-not $script:RepoDir) { return }
    # a test run renames nothing in the llama.cpp folder of the user at its start: the checks call this on a temp
    # folder, and pass -TestRun $false for the start of a window that is no test run
    if ($AtStart -and $TestRun) { return }
    $old = Join-Path $script:RepoDir 'build-win\bin.before-update'
    $side = "$old$($script:copySideSuffix)"
    # a complete copy is in place: nothing to repair (the move would fail anyway, and say so in the log)
    if (Test-Path -LiteralPath $old) { return }
    if (-not (Test-CopyManifest $side) -or -not (Test-Path -LiteralPath "$old.new")) { return }
    try {
        [System.IO.Directory]::Move($side, $old)
        Add-UpdLog "The last copy of the programs stopped before it was complete. Put the earlier copy back in $old"
    } catch {
        # never a throw: at the start it would stop Forge before its window shows, and in Backup-Programs the stop
        # right after the call ends the build
        Add-UpdLog "Could not put the earlier copy of the programs back from $side : $_"
    }
}

# a build that stops in the middle leaves new DLLs beside an old program, so keep a copy
function Backup-Programs {
    $script:backupMade = $false; $script:wentBackGoes = $false
    $bin = Join-Path $script:RepoDir 'build-win\bin'
    $old = Join-Path $script:RepoDir 'build-win\bin.before-update'
    Repair-ProgramsCopy
    # With no bin.before-update and a .new beside the side folder, the side folder is the earlier copy that the
    # repair could not put back (a file of it is held open or gone, or a move was refused): the build stops before
    # each early return, so no build runs while the earlier copy waits there, and nothing is removed. Its text tells
    # no one to remove the copy, which can be whole. A side folder with no manifest file is no copy (Codex review F1:
    # a copy counts only with its manifest), for example the bin.before-update of an older Forge: it goes as a
    # leftover does.
    $side = "$old$($script:copySideSuffix)"
    if (-not (Test-Path -LiteralPath $old) -and (Test-Path -LiteralPath $side) -and (Test-Path -LiteralPath "$old.new") -and [System.IO.File]::Exists((Join-Path $side $script:copyManifestName))) {
        throw "the earlier copy of the programs is in $side and could not be put back. Close the program that uses it, then build again. If no program uses it, move that folder out of build-win and keep it (it can still be the earlier build, but Go back does not use it there), then build again. The Update log of that build says whether it keeps a copy of the programs in bin as its way back."
    }
    # After a rollback that failed, bin can be a mix and the copy is the last build that works.
    # Keep that copy: it stays the one to put back until a build completes.
    if (Test-RestoreNeeded) {
        if (Test-CopyManifest $old) {
            $script:backupMade = $true
            Add-UpdLog "Kept the earlier copy of the programs in $old"
        } else {
            Add-UpdLog 'There is no complete copy to keep. This build has no way back.'
        }
        if (Test-WentBack) { Add-UpdLog 'The build that Go back replaced stays in bin.went-back: this build made no new copy.' }
        return
    }
    # no programs in bin (a first build of a new clone): the line says only what Forge knows here, not what a later
    # step (Go back) will do. It sets no backupMade: a failed build that rolls back by itself here would be new (Bryan
    # decides it).
    if (-not (Test-Path -LiteralPath (Join-Path $bin 'llama-server.exe'))) {
        if (Test-CopyManifest $old) { Add-UpdLog "There is no llama-server.exe in bin, so this build makes no copy of the programs. A complete earlier copy is in $old" }
        else { Add-UpdLog 'There is no llama-server.exe in bin, so this build makes no copy of the programs.' }
        return
    }
    # replace the copy only with programs that run
    if (-not (Get-BuiltVersion)) {
        if (Test-CopyManifest $old) { $script:backupMade = $true; Add-UpdLog "The programs in bin do not run. Kept the earlier copy in $old" }
        else { Add-UpdLog 'The programs in bin do not run, and there is no complete earlier copy. This build has no way back.' }
        if (Test-WentBack) { Add-UpdLog 'The build that Go back replaced stays in bin.went-back: this build made no new copy.' }
        return
    }
    # The copy goes to a folder of its own, and the manifest comes last: a copy that stops before its manifest
    # leaves the earlier copy as it was (Codex review F1). Then the swap: the earlier copy steps aside, the new copy
    # moves in, and the earlier copy is removed last. A move in that fails puts the earlier copy back. So Forge
    # removes a complete copy only when the new complete copy is in place (round 3 of the review of 25a830f).
    $new = "$old.new"
    # a side folder that is left (its remove failed) goes before the copy: so a .new never stands beside it (the
    # earlier copy that the repair could not take stopped the build above)
    if (Test-Path -LiteralPath $side) { Remove-Item -LiteralPath $side -Recurse -Force }
    if (Test-Path -LiteralPath $new) { Remove-Item -LiteralPath $new -Recurse -Force }
    & $script:copyFolder $bin $new
    Write-CopyManifest $new
    $aside = $false
    if (Test-Path -LiteralPath $old) { [System.IO.Directory]::Move($old, $side); $aside = $true }   # fails as a whole if a file is in use
    try { [System.IO.Directory]::Move($new, $old) }
    catch {
        $e = $_
        # when this move fails too, Repair-ProgramsCopy puts the earlier copy back at the next build or start
        if ($aside) { try { [System.IO.Directory]::Move($side, $old) } catch { } }
        throw $e
    }
    $script:backupMade = $true
    Add-UpdLog "Kept a copy of the programs in $old"
    if ($aside) {
        try { & $script:removeFolder $side }
        catch { Add-UpdLog "Could not remove the earlier copy in $side ($($_.Exception.Message)). The next build removes it." }
    }
    # The new complete copy is the way back, so the build that Go back kept can go (RC-1.6): when this build
    # completes (Complete-Build), not now. A build that fails keeps it, and Go forward still works.
    $script:wentBackGoes = $true
}
$script:wentBackGoes = $false
# the end of a build that completed
function Complete-Build {
    $script:backupMade = $false
    Clear-RestoreMarks
    if ($script:wentBackGoes) { $script:wentBackGoes = $false; Remove-WentBack }
    Add-UpdLog 'Build complete.'
    Update-Versions
}

# Put the copy back as the whole folder. A copy over the top would leave the files that only
# the failed build made, beside the old ones.
function Restore-Folder([string]$bin, [string]$old) {
    if (-not (Test-Path -LiteralPath $old)) { throw "the copy $old is gone" }
    $bad = "$bin.failed-build"
    if (Test-Path -LiteralPath $bad) { Remove-Item -LiteralPath $bad -Recurse -Force }
    if (Test-Path -LiteralPath $bin) { [System.IO.Directory]::Move($bin, $bad) }      # fails as a whole if a file is in use
    try { [System.IO.Directory]::Move($old, $bin) }
    catch {
        if (Test-Path -LiteralPath $bad) { [System.IO.Directory]::Move($bad, $bin) }   # nothing lost: the failed build stays in place
        throw
    }
    # the earlier build is in bin now: a failed build that cannot be removed is a line in the log, not an error
    if (Test-Path -LiteralPath $bad) {
        try { & $script:removeFolder $bad }
        catch { Add-UpdLog "Could not remove the failed build in $bad ($($_.Exception.Message)). The next rollback removes it first." }
    }
}

# Go back: the complete copy of the programs from before the last build (bin.before-update) goes back in
# place of bin, as a whole. A build that completes keeps that copy, and the next build replaces it
# (Backup-Programs). The build that Go back replaces stays as bin.went-back (Bryan, 2026-12-09: "Forge keeps
# it as bin.went-back until the old build reaches Ready"): Go forward puts it back.
function Test-PreviousBuild {
    if (-not $script:RepoDir) { return $false }
    return (Test-CopyManifest (Join-Path $script:RepoDir 'build-win\bin.before-update'))
}
function Start-GoBack([switch]$Confirmed) {
    if (Test-WorkRuns) { Add-UpdLog 'Another task runs now. Try again when it is complete.'; return }
    if (-not (Test-PreviousBuild)) { Add-UpdLog 'There is no complete copy of a previous build to go back to.'; return }
    $bin = Join-Path $script:RepoDir 'build-win\bin'; $old = Join-Path $script:RepoDir 'build-win\bin.before-update'; $went = Join-Path $script:RepoDir 'build-win\bin.went-back'
    if (Test-Path -LiteralPath $went) { Add-UpdLog "$went holds the build of an earlier Go back. Press Go forward first, or move that folder."; return }
    $users = @(Get-BuildFolderUsers)
    if ($users.Count) { Add-UpdLog "Stop the programs of this build first: $(($users | ForEach-Object { $_.ProcessName }) -join ', ')."; return }
    # After a build that failed and a rollback that failed, bin is a mix of two builds. Go back then does what
    # the rollback could not: the copy goes back and the mix is removed. The mix is never kept as bin.went-back,
    # where Go forward could put it back with no mark (review of pull request #2).
    $mix = Test-RestoreNeeded
    $ask = if ($mix) { "Put the copy of the last build that works back?`n`nThe programs in bin are a mix of two builds (a build failed). They are removed." }
           else { "Go back to the previous build?`n`nThe programs of the current build stay in bin.went-back until the previous build reaches Ready. Go forward puts them back." }
    if (-not $Confirmed -and -not (Confirm-User $ask 'Go back')) { return }
    try {
        if ($mix) {
            Restore-Folder $bin $old
            Clear-RestoreMarks
            Add-UpdLog 'The copy of the last build that works is back. The programs of the failed build were a mix of two builds, and are removed.'
        } else {
            [System.IO.Directory]::Move($bin, $went)                # fails as a whole if a file is in use
            try { [System.IO.Directory]::Move($old, $bin) } catch { [System.IO.Directory]::Move($went, $bin); throw }
            Clear-RestoreMarks
            Add-UpdLog 'The programs of the previous build are back. The Update tab shows them as older than the source. The programs that Go back replaced stay in bin.went-back until this build reaches Ready: Go forward puts them back.'
        }
    } catch { Add-UpdLog "Could not go back: $_" }
    Set-ServerExe
    try { Update-Versions } catch { }
}
# Go forward (RC-1.6): the build that Go back replaced goes back to bin, and the older build is the copy
# again, so Go back works again.
function Test-WentBack {
    if (-not $script:RepoDir) { return $false }
    return [System.IO.File]::Exists((Join-Path $script:RepoDir 'build-win\bin.went-back\llama-server.exe'))
}
function Start-GoForward([switch]$Confirmed) {
    if (Test-WorkRuns) { Add-UpdLog 'Another task runs now. Try again when it is complete.'; return }
    if (-not (Test-WentBack)) { Add-UpdLog 'There is no build that Go back replaced.'; return }
    $bin = Join-Path $script:RepoDir 'build-win\bin'; $old = Join-Path $script:RepoDir 'build-win\bin.before-update'; $went = Join-Path $script:RepoDir 'build-win\bin.went-back'
    if (Test-Path -LiteralPath $old) { Add-UpdLog "Go forward puts the build of now in $old, and that folder is there. Move it, then press Go forward again."; return }
    $users = @(Get-BuildFolderUsers)
    if ($users.Count) { Add-UpdLog "Stop the programs of this build first: $(($users | ForEach-Object { $_.ProcessName }) -join ', ')."; return }
    if (-not $Confirmed -and -not (Confirm-User "Go forward to the build that Go back replaced?`n`nThe build of now becomes the copy again, so Go back works again." 'Go forward')) { return }
    try {
        [System.IO.Directory]::Move($bin, $old)
        try { [System.IO.Directory]::Move($went, $bin) } catch { [System.IO.Directory]::Move($old, $bin); throw }
        Add-UpdLog 'The build that Go back replaced is back. The previous build is the copy again.'
    } catch { Add-UpdLog "Could not go forward: $_" }
    Set-ServerExe
    try { Update-Versions } catch { }
}
function Remove-WentBack {
    if (-not $script:RepoDir) { return }
    $went = Join-Path $script:RepoDir 'build-win\bin.went-back'
    if (Test-Path -LiteralPath $went) {
        try { Remove-Item -LiteralPath $went -Recurse -Force; Add-UpdLog 'Removed bin.went-back, the build that Go back replaced.' } catch { Add-UpdLog "Could not remove $went : $_" }
    }
}
# the server of this window reached Ready with the programs of bin: the build that Go back put there works,
# so the build that it replaced can go
function Clear-WentBack {
    if (-not $script:RepoDir -or -not $script:ServerExe) { return }
    $binDir = (Join-Path $script:RepoDir 'build-win\bin').TrimEnd('\') + '\'
    if ($script:ServerExe.StartsWith($binDir, [System.StringComparison]::OrdinalIgnoreCase)) { Remove-WentBack }
}
# the 300 ms timer: Go back works only with a complete copy, Go forward only with bin.went-back, and both only
# when no work runs (the test of their click)
function Update-GoBackBtn([switch]$Timer) {
    # the timer reads the files of the copy only while the Update page shows; the clicks test for themselves
    if ($Timer -and [string]$ui.PageUpdate.Visibility -ne 'Visible') { return }
    $free = -not (Test-WorkRuns)
    $on = $free -and (Test-PreviousBuild)
    if ($ui.GoBackBtn.IsEnabled -ne $on) { $ui.GoBackBtn.IsEnabled = $on }
    $fwd = Test-WentBack
    $vis = if ($fwd) { 'Visible' } else { 'Collapsed' }
    if ([string]$ui.GoForwardBtn.Visibility -ne $vis) { $ui.GoForwardBtn.Visibility = $vis }
    $fon = $free -and $fwd
    if ($ui.GoForwardBtn.IsEnabled -ne $fon) { $ui.GoForwardBtn.IsEnabled = $fon }
}

function Restore-Programs {
    if (-not $script:backupMade) { return }
    $script:backupMade = $false
    $bin = Join-Path $script:RepoDir 'build-win\bin'
    $old = Join-Path $script:RepoDir 'build-win\bin.before-update'
    try {
        if (-not (Test-CopyManifest $old)) { throw "the copy $old is not complete" }
        Restore-Folder $bin $old
        Clear-RestoreMarks
        Add-UpdLog 'The programs from before the build are back.'
    } catch {
        Add-UpdLog "Could not put the old programs back: $_"
        Add-UpdLog "Do not start the server from this build. The copy, if it is still there, is in $old. Press Build again to make a complete build."
        [void]$script:failedDirs.Add($script:RepoDir)
        $note = 'The last build failed and the old programs could not be put back. This copy is the last build that works. Build again from the Update tab.'
        try { $note | Set-Content -LiteralPath (Get-RestoreMark) -Encoding ascii } catch { }
        try { if (Test-Path -LiteralPath $old) { $note | Set-Content -LiteralPath (Join-Path $old 'keep-this-copy.txt') -Encoding ascii } } catch { }
    }
}

function Start-Build([switch]$Checked) {
    # the speed test loads programs from bin: no work of the Update tab starts under it (nit 1 of the review)
    if ($script:speedTest) { Add-UpdLog 'Another task runs now. Try again when it is complete.'; return }
    if ($script:setupBusy) { Add-UpdLog 'Setup installs a tool now. Try again when it is complete.'; return }
    if ($script:upd -in $script:updBusy -and -not $Checked) { return }
    if (-not $Checked -and -not (Test-BuildReady)) { Update-Versions; return }
    try { Backup-Programs } catch { Add-UpdLog "Not built: could not copy the programs first: $_"; Update-Versions; return }
    $cmake = Find-Tool 'cmake.exe'
    $dir = $script:RepoDir
    # the version text has "-dev" unless the folder is exactly at a release tag
    $exact = [string](Invoke-GitText describe --tags --exact-match --match 'v*' | Select-Object -First 1)
    $isDev = if ($exact -match '^v\d+\.\d+\.\d+$') { 'OFF' } else { 'ON' }
    $configure = @('-S', $dir, '-B', (Join-Path $dir 'build-win'), '-G', 'Ninja', "-DGGML_CUDA=$($script:buildCuda)", "-DGGML_VULKAN=$($script:buildVulkan)", '-DCMAKE_BUILD_TYPE=Release', "-DLLAMA_BUILD_IS_DEV=$isDev")
    $build = @('--build', (Join-Path $dir 'build-win'), '-j')
    Set-Upd 'building' 'Building...'
    Start-Steps @(
        (New-Step ("cmake " + ($configure -join ' ')) $cmake $configure $dir $script:vcEnv $null),
        (New-Step ("cmake " + ($build -join ' ')) $cmake $build $dir $script:vcEnv $null)
    ) {
        Complete-Build
    } {
        Restore-Programs
        Update-Versions
        Set-Upd 'failed' 'Build failed. The error is in the log below.'
    } {
        Restore-Programs
        Update-Versions
        if (Test-RestoreNeeded) { Set-Upd 'failed' 'Cancelled. The old programs could not be put back: build again.' }
    }
}

# ---- update ----

function Start-Update {
    # the speed test loads programs from bin: no work of the Update tab starts under it (nit 1 of the review)
    if ($script:speedTest) { Add-UpdLog 'Another task runs now. Try again when it is complete.'; return }
    if ($script:setupBusy) { Add-UpdLog 'Setup installs a tool now. Try again when it is complete.'; return }
    if ($script:upd -in $script:updBusy) { return }
    $s = Get-SourceVersion
    if (-not $s -or -not $s.Default) { Add-UpdLog 'Not updated: cannot read the repository.'; return }
    if ($s.Dirty.Count) {
        Add-UpdLog 'Not updated: these tracked files have local changes. The update never overwrites them:'
        foreach ($d in ($s.Dirty | Select-Object -First 30)) { Add-UpdLog "  $d" }
        return
    }
    $ch = Get-Channel
    $defaultName = $s.Default -replace '^origin/', ''
    if ($ch -eq 'dev' -and $s.Branch -ne 'HEAD' -and $s.Branch -ne $defaultName) {
        Add-UpdLog "Not updated: the folder is on branch '$($s.Branch)'. The update works only on '$defaultName' or on a release."
        return
    }
    if ($ch -eq 'release') {
        if (-not $s.Release) { Add-UpdLog 'Not updated: no release tag found. Press Check now.'; return }
        if ($s.RelPast -gt 0 -and -not (Confirm-User "Go back to release $($s.Release)?`n`nThe folder holds development code, $($s.RelPast) commits after that release. The switch leaves those changes out. None of your own files is deleted." 'Switch to the release')) { return }
    }
    if (-not (Test-BuildReady)) { Update-Versions; return }
    Set-Upd 'updating' 'Getting the source...'
    $back = { Update-Versions }
    $fetch = Get-FetchArgs
    $script:updChannel = $ch
    # No reset, no clean, no stash. Untracked files stay. --no-overwrite-ignore makes git stop, and
    # change nothing, when a step would replace a file that is ignored (git replaces those by default).
    Start-Steps @(
        (New-Step ('git ' + ($fetch -join ' ')) $script:gitExe (Get-GitArgs @fetch) $script:RepoDir $null {
            # the fetch can bring a newer release or branch tip, so the next steps come from fresh data
            $now = Get-SourceVersion
            $name = $now.Default -replace '^origin/', ''
            if ($script:updChannel -eq 'release') {
                if ($now.Release -notmatch '^v\d+\.\d+\.\d+$') { throw 'no release tag after the fetch' }
                $script:steps.Insert(0, (New-Step "git checkout --detach $($now.Release)" $script:gitExe (Get-GitArgs checkout --no-overwrite-ignore --detach $now.Release) $script:RepoDir $null $null -noCancel))
            } else {
                $i = 0
                if ($now.Branch -ne $name) {
                    $script:steps.Insert($i++, (New-Step "git checkout $name" $script:gitExe (Get-GitArgs checkout --no-overwrite-ignore $name) $script:RepoDir $null $null -noCancel))
                }
                $script:steps.Insert($i, (New-Step "git merge --ff-only $($now.Default)" $script:gitExe (Get-GitArgs merge --ff-only --no-overwrite-ignore $now.Default) $script:RepoDir $null $null -noCancel))
            }
        })
    ) {
        $script:lastCheck = (Get-Date).ToString('yyyy-MM-dd HH:mm')
        Save-Settings
        Start-Build -Checked
    } $back $back
}

# ---- clone ----

function Start-Clone {
    # the speed test loads programs from bin: no work of the Update tab starts under it (nit 1 of the review)
    if ($script:speedTest) { Add-UpdLog 'Another task runs now. Try again when it is complete.'; return }
    if ($script:setupBusy) { Add-UpdLog 'Setup installs a tool now. Try again when it is complete.'; return }
    if ($script:upd -in $script:updBusy) { return }
    $target = $ui.RepoBox.Text.Trim().TrimEnd('\')
    if (-not [System.IO.Path]::IsPathFullyQualified($target)) { Add-UpdLog 'Type a full folder path for the clone, for example C:\llama.cpp'; return }
    if (Test-IsRepo $target) {
        if (Set-RepoDir $target) { Save-Settings }
        Update-Versions
        return
    }
    if ((Test-Path -LiteralPath $target) -and @(Get-ChildItem -LiteralPath $target -Force | Select-Object -First 1).Count) {
        Add-UpdLog "Not cloned: $target exists and is not empty."
        return
    }
    $parent = Split-Path $target -Parent
    if (-not $parent -or -not (Test-Path -LiteralPath $parent)) { Add-UpdLog "Not cloned: the folder $parent does not exist."; return }
    $list = Get-Prerequisites 'clone' $parent
    Show-Prerequisites $list
    $missing = @($list | Where-Object { -not $_.Ok -and $_.Required })
    if ($missing) { foreach ($m in $missing) { Add-UpdLog "Missing: $($m.Name). Fix: $($m.Fix)" }; return }
    if (-not (Confirm-User "Clone llama.cpp?`n`nFrom: $repoUrl`nTo: $target`n`nThis downloads approximately 700 MB." 'Clone')) { return }
    Set-Upd 'cloning' 'Cloning...'
    $script:cloneTarget = $target
    # a full clone: the build number is the count of all commits, a shallow clone gives a wrong one
    $script:cloneDone = $false
    Start-Steps @(New-Step "git clone $repoUrl $target" $script:gitExe @('-c', 'core.autocrlf=input', 'clone', '--progress', $repoUrl, $target) $parent $null {
        $script:cloneDone = $true
        Add-UpdLog 'Clone complete.'
        # the clone is on the disk; if this window cannot identify the folder, stop here
        if (-not (Set-RepoDir $script:cloneTarget)) { throw "this window cannot use the folder $($script:cloneTarget)" }
        Save-Settings
        # a clone holds the development code. With Releases selected, go to the newest release first.
        if ((Get-Channel) -eq 'release') {
            $now = Get-SourceVersion
            if ($now -and $now.Release -match '^v\d+\.\d+\.\d+$' -and -not $now.AtRelease) {
                $script:steps.Insert(0, (New-Step "git checkout --detach $($now.Release)" $script:gitExe (Get-GitArgs checkout --no-overwrite-ignore --detach $now.Release) $script:RepoDir $null $null -noCancel))
            } elseif (-not $now -or -not $now.Release) {
                throw 'no release tag found in the clone. Select "Development code", or press Check now.'
            }
        }
    }) {
        Update-Versions
        $what = if ((Get-Channel) -eq 'release' -and $script:source.AtRelease) { "release $($script:source.Release)" } else { 'the development code' }
        if (Confirm-User "The clone is complete and holds $what.`n`nBuild it now? The first build can take 15 to 30 minutes." 'Build') { Start-Build }
    } {
        Update-Versions
        if ($script:cloneDone) { Add-UpdLog 'The clone is complete, but the next step failed. No build was started.' }
        else { Add-UpdLog "The clone did not finish. Delete $($script:cloneTarget) before the next try." }
    } {
        Update-Versions
        if ($script:cloneDone) { Add-UpdLog 'Cancelled after the clone. No build was started.' }
        else { Add-UpdLog "The clone was cancelled. Delete $($script:cloneTarget) before the next try." }
    }
}

function Select-RepoFolder {
    $dlg = [Microsoft.Win32.OpenFolderDialog]::new()
    $dlg.Title = 'The llama.cpp folder, or an empty folder for a new clone'
    if (-not $dlg.ShowDialog($win)) { return }
    $dir = $dlg.FolderName
    if ($script:state -in 'Loading', 'Ready') { Add-UpdLog 'Stop the server before you change the folder.'; return }
    if (Test-IsRepo $dir) {
        $ok = Set-RepoDir $dir
        if ($ok) { Save-Settings }
        Update-Versions
        Update-CommandLine
        if ($ok) { Add-UpdLog "Now using $($script:RepoDir)" }
    } else {
        Add-UpdLog "$dir is not a llama.cpp folder. Clone into it, or Browse again."
        [void](Set-RepoDir '')
        Update-Versions
        $ui.RepoBox.Text = $dir
    }
}

# ---- the tray and Start with Windows (plan item 4) ----

# The window runs until it closes for real (Quit, or Close with no tray). ShowDialog cannot do this: WPF ends a
# ShowDialog when its window hides (Window.Hide calls DoDialogHide), and Close with the tray hides the window.
# So Forge shows the window and runs a frame of the dispatcher itself. Only Closed ends the frame.
function Start-ForgeLoop($w = $win, [switch]$Hidden) {
    $script:mainFrame = [Windows.Threading.DispatcherFrame]::new()
    $w.Add_Closed({ $script:mainFrame.Continue = $false })
    if (-not $Hidden) { $w.Show() }
    [Windows.Threading.Dispatcher]::PushFrame($script:mainFrame)
}

# The two registry calls of Forge. Checks replace them with stand-ins, so no check reaches the registry. The
# writer also refuses by itself in a test run: it reads $script:testRun, which no check changes, so a check that
# stands in Test-RegistryBlocked still cannot reach the registry through it.
$script:readRunValue = {
    param([string]$name)
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($script:runKeyPath, $false)
    if (-not $k) { return '' }
    try { return [string]$k.GetValue($name, '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) } finally { $k.Dispose() }
}
$script:writeRunValue = {
    param([string]$name, [string]$value)    # an empty value removes the name
    if ($script:testRun) { throw 'A test run writes nothing in the registry.' }
    $k = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($script:runKeyPath, $true)
    try {
        if ($value) { $k.SetValue($name, $value, [Microsoft.Win32.RegistryValueKind]::String) } else { $k.DeleteValue($name, $false) }
    } finally { $k.Dispose() }
}
$script:forgeScript = [System.IO.Path]::GetFullPath($PSCommandPath)

# The pwsh that Windows starts at login: this one. A pwsh from the Microsoft Store lives in a folder whose name
# changes with each update; its alias in WindowsApps does not change.
function Get-LoginPwsh([string]$exe = [Environment]::ProcessPath, [string]$alias = (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\pwsh.exe')) {
    if ($exe -like '*\WindowsApps\Microsoft.PowerShell*' -and (Test-Path -LiteralPath $alias)) { return $alias }
    return $exe
}

# The command that Windows runs at login. Both paths are in double quotes (a Windows path cannot hold one, and
# neither path ends with a backslash, so no quote is escaped). The options of pwsh come before -File: after it,
# pwsh gives each word to the script, and -Tray is for the script. -ExecutionPolicy Bypass as in Start-Forge.cmd
# (this computer has RemoteSigned). The form of the start is here only: a hand test at login decides it.
function Get-AutostartCommand([string]$pwsh = (Get-LoginPwsh), [string]$ps1 = $script:forgeScript) {
    return ('"{0}" -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "{1}" -Tray' -f $pwsh, $ps1)
}

# The Forge.ps1 that a value starts, or '' when the value does not have the form that Forge writes.
function Get-AutostartScript([string]$value) {
    if ($value -match '\s-File\s+"([^"]+)"\s+-Tray\s*$') { return $Matches[1] }
    return ''
}

# 'none': no value. 'mine': the value starts this Forge.ps1 (Windows paths ignore case). 'other': anything else.
function Get-AutostartState([string]$value, [string]$ps1 = $script:forgeScript) {
    if (-not $value) { return 'none' }
    $s = Get-AutostartScript $value
    if (-not $s) { return 'other' }
    try { $same = [string]::Equals([System.IO.Path]::GetFullPath($s), [System.IO.Path]::GetFullPath($ps1), [System.StringComparison]::OrdinalIgnoreCase) } catch { $same = $false }
    if ($same) { return 'mine' } else { return 'other' }
}

# Start with Windows on or off (the tray menu). One value, and only its own (AC-4.2): off removes the value only
# when it starts this Forge.ps1. On asks before it replaces the value of another program, or of another
# Forge.ps1 that is still there. A test run writes nothing (AC-4.1, G-5). Returns what it did.
function Set-Autostart([bool]$on) {
    $now = [string](& $script:readRunValue $script:runValueName)
    $state = Get-AutostartState $now
    $want = ''
    if (-not $on) {
        if ($state -ne 'mine') { return 'kept' }
    } else {
        $want = Get-AutostartCommand
        if ($now -ceq $want) { return 'kept' }
        if ($want.Length -gt 260) {
            Add-Log "Start with Windows stays off: its command has $($want.Length) characters, and Windows runs a command of 260 characters at most. Move Forge to a folder with a shorter path."
            return 'refused'
        }
        if ($state -eq 'other') {
            $other = Get-AutostartScript $now
            $ask = if (-not $other) { "Windows starts another program with the name $($script:runValueName) when you log in:`n$now`n`nReplace it with this Forge?" }
                   elseif (Test-Path -LiteralPath $other) { "Windows starts another Forge when you log in:`n$other`n`nStart this Forge instead?`n$($script:forgeScript)" }
                   else { '' }
            if ($ask -and -not (Confirm-User $ask 'Start with Windows')) { return 'no' }
        }
    }
    if (Test-RegistryBlocked) { Add-Log 'A test run does not change Start with Windows.'; return 'test run' }
    & $script:writeRunValue $script:runValueName $want
    if ($on) { Add-Log 'Start with Windows is on. When you log in, Windows starts this Forge in the tray.'; return 'set' }
    Add-Log 'Start with Windows is off.'
    return 'removed'
}

# At start: a value that starts a Forge.ps1 that is not there any more (Forge was moved). Windows then starts
# nothing at login. Forge only says so: the value is not its own, and a program that Windows starts from the Run
# key must not write that key (Microsoft Learn).
function Get-AutostartNote([string]$value = [string](& $script:readRunValue $script:runValueName)) {
    $s = Get-AutostartScript $value
    if ($s -and -not (Test-Path -LiteralPath $s)) { return "Start with Windows starts $s, which is not there any more. To start this Forge with Windows, turn on Start with Windows in the menu of the tray icon." }
    return ''
}

# Show the window: also from the tray, also when it was never shown (a start with -Tray), and to the front.
# Never from inside Closing: WPF refuses Show while a window closes.
function Show-ForgeWindow($w = $win) {
    $w.Show()
    if ($w.WindowState -eq 'Minimized') { $w.WindowState = 'Normal' }
    [void]$w.Activate()
    # Windows lets a program that the user did not just use only flash its taskbar button. Topmost for a moment
    # puts the window on top of the others all the same.
    $w.Topmost = $true; $w.Topmost = $false
}

# A second start asked for the window: show it. True when there was a signal.
function Receive-ShowSignal($signal = $script:showSignal, $w = $win) {
    if (-not $signal -or -not $signal.WaitOne(0)) { return $false }
    Show-ForgeWindow $w
    return $true
}

# Close with the tray on: the window hides, and the server and every job keep running. Quit in the tray menu
# (and Close when there is no tray) asks the questions that Close asked before item 4, then ends Forge.
$script:trayOn = $false       # true while the icon is in the tray (Part 5)
$script:quitting = $false     # set by Quit: this Close ends Forge
function Test-CloseHides { return [bool]($script:trayOn -and -not $script:quitting) }

# The questions of Close before item 4, in the same order and with the same answers. True: the window may close,
# and each job that ran is stopped. False: the window stays.
function Confirm-Quit {
    if ($script:speedTest) {
        if (-not (Confirm-User "The speed test of the Performance page runs now.`n`nStop it and close the window?" 'Close')) { return $false }
        Stop-SpeedTest
    }
    if ($script:setupBusy -or $script:test) {
        if ($script:step -and $script:step.NoCancel -and -not $script:setupFollow) {
            # an installer must run to its end
            Show-Note 'Setup installs a tool now. Wait until the install is complete, then close the window.' 'Close' $win
            return $false
        }
        if ($script:step -or $script:test) {
            $what = if ($script:test) { 'The Setup test runs now.' } elseif ($script:dl -and $script:dl.Backend -eq 'model') { 'A model download runs now. It continues at the same place the next time.' } else { 'A download runs now.' }
            if (-not (Confirm-User "$what`n`nStop it and close the window?" 'Close')) { return $false }
            if ($script:test) { try { $script:testRunner.Stop() } catch { }; $script:test = $null }
            if ($script:step) { $script:taskCancel = $true; $task.Stop(); if ($task.P) { [void]$task.P.WaitForExit(5000) } }
        }
        # nothing runs now; a download of programs leaves no half files (a model keeps its part file)
        $wasPrograms = [bool]($script:dl -and $script:dl.Backend -ne 'model')
        $script:dl = $null; $script:setupBusy = $false
        if ($wasPrograms) { Remove-SetupTemp }
    }
    if ($script:step -and $script:step.NoCancel) {
        Show-Note 'Git writes the source files now. Wait a moment, then close the window.' 'Close' $win
        return $false
    }
    if ($script:upd -in $script:updBusy) {
        if (-not (Confirm-User "An update or a build runs.`n`nStop it and close the window?" 'Close')) { return $false }
        if ($script:step -and $script:step.NoCancel) {
            Show-Note 'Git writes the source files now. Wait a moment, then close the window.' 'Close' $win
            return $false
        }
        $wasBuild = $script:upd -eq 'building'
        $task.Stop()
        if ($task.P) { [void]$task.P.WaitForExit(5000) }
        if ($wasBuild) { Restore-Programs }
    }
    return $true
}

# What ends with Forge: the loading progress, the timers, the server and the server of the Setup test.
function Stop-ForgeRun {
    $loadProg.Stop()
    $timer.Stop(); $taskTimer.Stop(); $runner.Stop(); try { $script:testRunner.Stop() } catch { }
}

# The Closing event of the window, as a function, so a check can give it event data of its own.
function Invoke-Closing($e) {
    if (Test-CloseHides) {
        $e.Cancel = $true
        # WPF refuses Show while a window closes, and a Hide inside this event changes its closing state: the
        # window hides just after the event.
        [void][Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke([Action]{ Hide-ForgeWindow })
        return
    }
    if (-not (Confirm-Quit)) { $e.Cancel = $true; $script:quitting = $false; return }
    Stop-ForgeRun
}

function Hide-ForgeWindow($w = $win) { $w.Hide(); Show-TrayTip }

# Quit (the tray menu): ask as Close asks, then end. The questions need the window, and WPF refuses Show inside
# Closing, so the window shows first when a job runs. With no job, a window in the tray closes as it is.
function Invoke-Quit($w = $win) {
    $script:quitting = $true
    if ((Test-WorkRuns) -or $script:test) { Show-ForgeWindow $w }
    $w.Close()
}

# ---- the tray icon (plan item 4, part 5) ----
$script:trayIcon = $null              # the NotifyIcon, or $null
$script:trayText = ''             # the tooltip that is set now
$script:trayTipShown = $false     # the tip of the first hide was shown (one time for each run)

# The icon is in every normal run and in no test run (Bryan, 2026-12-09). The flag is a parameter, so a check can
# ask both answers without changing $script:testRun.
function Test-TrayWanted([bool]$testRun = $script:testRun) { return -not $testRun }

# The one function that makes the icon. A check replaces it with a stand-in, so no check puts an icon in the tray.
# It also refuses by itself in a test run (as the registry writer does). The NotifyIcon of System.Windows.Forms
# runs on the dispatcher of the window: the frame of Start-ForgeLoop pumps its messages, so it needs no loop.
function New-TrayIcon {
    if ($script:testRun) { throw 'A test run puts no icon in the tray.' }
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $n = [System.Windows.Forms.NotifyIcon]::new()
    $n.Icon = New-TrayIconImage
    $n.Text = 'Forge'
    return $n
}

# The picture, drawn in memory (no file): an orange disc (the Ember of the window) with the F of Forge in the dark
# of the window, clear outside the disc.
function New-TrayBitmap([int]$size = 32) {
    Add-Type -AssemblyName System.Drawing
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $disc = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 255, 138, 61))
    $ink = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 20, 22, 26))
    $font = [System.Drawing.Font]::new('Segoe UI', [single]($size * 0.6), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $fmt = [System.Drawing.StringFormat]::new()
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.FillEllipse($disc, 1, 1, $size - 2, $size - 2)
        $fmt.Alignment = [System.Drawing.StringAlignment]::Center
        $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
        $g.DrawString('F', $font, $ink, [System.Drawing.RectangleF]::new(0, 0, $size, $size), $fmt)
    } finally { $fmt.Dispose(); $font.Dispose(); $ink.Dispose(); $disc.Dispose(); $g.Dispose() }
    return $bmp
}

# The Icon of that picture. An Icon made from a handle does not own it, so one icon handle stays until Forge ends.
function New-TrayIconImage {
    $bmp = New-TrayBitmap
    try { return [System.Drawing.Icon]::FromHandle($bmp.GetHicon()) } finally { $bmp.Dispose() }
}

# The address that the Server page shows (ADDRESS) and that the tray menu copies: one function for both (G-8).
# the window tracks a server: its own (Loading or Ready), or an outside one, also one that still loads (the state
# stays Stopped then). Only then is the address that of $script:activePort (nit 5 of the review of 25a830f).
function Test-ServerTracked { return [bool]($script:external -or $script:state -in 'Loading', 'Ready') }
function Get-ServerAddress {
    $pa = if ($script:activePort -and (Test-ServerTracked)) { $script:activePort } else { Get-PortNumber }
    if ($pa) { return "http://127.0.0.1:$pa" }
    return ''
}

# The header line of the menu and the tooltip: "Forge", the state of the server, and the generation speed of the
# last work for a server that this window started (the middle dot is [char]0x00B7: this file is ASCII).
function Get-TrayHeader {
    $dot = [string][char]0x00B7
    $word = switch ($script:state) { 'Ready' { 'server runs' } 'Loading' { 'server loads' } 'Failed' { 'server failed' } default { 'server stopped' } }
    $speed = ''
    if ($script:state -eq 'Ready' -and -not $script:external -and $script:live -and $script:live.Gen -gt 0) {
        $speed = " $dot " + ([Math]::Round([double]$script:live.Gen)).ToString('F0', [Globalization.CultureInfo]::InvariantCulture) + ' t/s'
        if ($script:live.Old) { $speed += ' (old)' }
    }
    return "Forge $dot $word$speed"
}

# The items of the menu as data: id, text, on or off, check mark. The state and the registry are read here.
function Get-TrayModel {
    $auto = $false
    try { $auto = (Get-AutostartState ([string](& $script:readRunValue $script:runValueName))) -eq 'mine' } catch { }
    return @(
        [pscustomobject]@{ Id = 'header';    Text = (Get-TrayHeader);   Enabled = $false;                                      Checked = $false }
        [pscustomobject]@{ Id = 'open';      Text = 'Open Forge';       Enabled = $true;                                       Checked = $false }
        [pscustomobject]@{ Id = 'stop';      Text = 'Stop the server';  Enabled = [bool]($script:state -in 'Loading', 'Ready'); Checked = $false }
        [pscustomobject]@{ Id = 'copy';      Text = 'Copy the address'; Enabled = [bool](Get-ServerAddress);                   Checked = $false }
        [pscustomobject]@{ Id = 'autostart'; Text = 'Start with Windows'; Enabled = $true;                                     Checked = $auto }
        [pscustomobject]@{ Id = 'quit';      Text = 'Quit';             Enabled = $true;                                       Checked = $false }
    )
}

# The menu of the icon. It is made from the model, and it reads the model again each time it opens. The id of an
# item is in its Tag, and its Click reads it from the sender (a loop variable would hold the last id).
function New-TrayMenu {
    Add-Type -AssemblyName System.Windows.Forms
    $menu = [System.Windows.Forms.ContextMenuStrip]::new()
    foreach ($m in (Get-TrayModel)) {
        $item = [System.Windows.Forms.ToolStripMenuItem]::new($m.Text)
        $item.Tag = $m.Id
        $item.Enabled = $m.Enabled
        $item.Checked = $m.Checked
        if ($m.Id -ne 'header') { $item.Add_Click({ param($sender, $e) Invoke-TrayAction ([string]$sender.Tag) }) }
        [void]$menu.Items.Add($item)
    }
    $menu.Add_Opening({ param($sender, $e) try { Update-TrayMenu $sender } catch { } })
    return $menu
}

function Update-TrayMenu($menu) {
    foreach ($m in (Get-TrayModel)) {
        foreach ($item in $menu.Items) {
            if ([string]$item.Tag -ceq $m.Id) { $item.Text = $m.Text; $item.Enabled = $m.Enabled; $item.Checked = $m.Checked }
        }
    }
}

# Start with Windows from the menu: on when it is not this Forge's value, else off. The question of Set-Autostart
# (another program has the value) needs the window.
function Switch-Autostart {
    $now = [string](& $script:readRunValue $script:runValueName)
    $state = Get-AutostartState $now
    $on = $state -ne 'mine'
    if ($on -and $state -eq 'other') { Show-ForgeWindow }
    return (Set-Autostart $on)
}

# What an item does. Stop for a server that Forge did not start asks in a box, so the window shows first.
function Invoke-TrayAction([string]$id) {
    try {
        switch ($id) {
            'open' { Show-ForgeWindow }
            'stop' { if ($script:external) { Show-ForgeWindow }; Stop-Server }
            'copy' { $a = Get-ServerAddress; if ($a) { & $script:setClipboard $a } }
            'autostart' { [void](Switch-Autostart) }
            'quit' { Invoke-Quit }
        }
    } catch { Add-Log "The tray menu failed: $_" }
}

# Makes the icon, in a normal run only. When anything fails it leaves $script:trayOn false: Close then ends Forge
# as before, because a window that hides with no icon could never come back. A left click opens the window.
function Initialize-Tray {
    if ($script:trayIcon) { return $true }
    if (-not (Test-TrayWanted)) { return $false }
    $n = $null
    try {
        $n = New-TrayIcon
        $n.ContextMenuStrip = New-TrayMenu
        $n.Add_MouseClick({ param($sender, $e) if ([string]$e.Button -ceq 'Left') { try { Show-ForgeWindow } catch { } } })
        $n.Text = Get-TrayHeader
        $n.Visible = $true
        $script:trayIcon = $n; $script:trayText = [string]$n.Text; $script:trayOn = $true
        return $true
    } catch {
        Add-Log "The tray icon is not there ($_). Close ends Forge, as before."
        try { if ($n) { $n.Visible = $false; $n.Dispose() } } catch { }
        $script:trayIcon = $null; $script:trayOn = $false
        return $false
    }
}

# Hides and disposes the icon, so that no ghost icon stays in the tray after Forge ends (the end of the file calls
# this in a finally).
function Remove-TrayIcon {
    $n = $script:trayIcon
    $script:trayIcon = $null; $script:trayOn = $false
    if (-not $n) { return }
    try { $n.Visible = $false } catch { }
    try { if ($n.ContextMenuStrip) { $n.ContextMenuStrip.Dispose() } } catch { }
    try { $n.Dispose() } catch { }
}

# The tooltip follows the header, each second (the tick of $timer). It is set only when it changed.
function Update-TrayText {
    if (-not $script:trayIcon) { return }
    $t = Get-TrayHeader
    if ($t -cne $script:trayText) { $script:trayIcon.Text = $t; $script:trayText = $t }
}

# One tip at the first hide of a run: Forge is still there.
function Show-TrayTip {
    if (-not $script:trayIcon -or $script:trayTipShown) { return }
    $script:trayTipShown = $true
    try { $script:trayIcon.ShowBalloonTip(8000, 'Forge', 'Forge keeps running in the tray. A server that runs stays on. Click the icon to open the window. Quit ends Forge.', 'Info') } catch { }
}

# A start with -Tray shows no window, but only when the icon is there to bring it back.
function Test-StartHidden { return [bool]($Tray -and $script:trayOn) }

# True while the window is hidden in the tray. A self test never has the tray on, so it is never true there.
function Test-WindowHidden { return [bool]($script:trayOn -and -not $win.IsVisible) }

# The memory of the NVIDIA card, each 3 s. Nobody sees it while the window is hidden, so nothing is read then. The
# health check and /metrics go on: the menu shows the speed, and a server that ends must show.
# the used and total MiB of the NVIDIA card: the number of the State card and the text of the bar at the bottom
function Show-GpuNumbers([int]$used, [int]$total) {
    $script:gpuMem = @($used, $total)
    $ui.VramText.Text = 'GPU memory: {0} / {1} GB' -f (Format-GpuGb $used), (Format-GpuGb $total)
}
function Update-GpuNumbers {
    if ($script:tick % 3 -ne 0 -or -not $script:nvidiaSmi -or (Test-WindowHidden)) { return }
    try {
        $v = (& $script:nvidiaSmi '--query-gpu=memory.used,memory.total' '--format=csv,noheader,nounits' | Select-Object -First 1) -split ','
        Show-GpuNumbers ([int]$v[0].Trim()) ([int]$v[1].Trim())
    } catch { }
}

if (-not $PSBoundParameters.ContainsKey('ModelsDir')) {
    $savedDir = [string](Get-ModelsData).modelsDir
    if ($savedDir -and (Test-Path -LiteralPath $savedDir -PathType Container)) { $ModelsDir = $savedDir }
}
Update-Models
if (-not (Test-Path $settingsFile)) {
    $cores = try { [int]((Get-CimInstance Win32_Processor -ErrorAction Stop | Measure-Object NumberOfCores -Sum).Sum) } catch { 0 }
    if ($cores -ge 1) { $ui.ThreadsBox.Text = [string]$cores }
    # A new user: llama.cpp fits the model to the memory itself. The values in the window (99 layers,
    # 32 expert layers on the CPU) suit one large model; set, they stop that fit for all others.
    $ui.NglBox.Text = 'auto'; $ui.MoeBox.Text = '0'
}
Restore-Settings
# One time: exact loading progress needs --load-mode none (llama.cpp also names it as the faster
# mode when expert layers stay on the CPU). The user can set it back in Performance, Advanced.
if (-not $script:loadModeSet) {
    $script:loadModeSet = $true
    if (-not (Get-TuneText ($script:tune | Where-Object { $_.Name -eq 'LoadMode' })) -and $ui.ExtraBox.Text -notmatch '(^|\s)(--load[-_]mode|-lm)(\s|=|$)') {
        $ui.T_LoadMode.SelectedIndex = 1
        $script:loadModeNote = $true
    }
}
Update-CommandLine
Set-State 'Stopped' 'Stopped'
if ($script:nativeFrom -ne 'lib') { Add-Log "Note: Forge compiled its C# at start, because lib\Forge.Native.dll was not used ($($script:nativeError))." }
Initialize-KillJob
try { $autoNote = Get-AutostartNote; if ($autoNote) { Add-Log $autoNote } } catch { }
if ($script:loadModeNote) { Add-Log 'Load mode is now "none", for exact loading progress. To set it back: Performance, Advanced, Load mode.'; try { Save-Settings } catch { } }
Repair-ProgramsCopy -AtStart
Update-Versions
# remember the folder, so the window still finds it after the GUI moves out of the repository
if ($script:RepoDir -and $script:RepoDir -ne [string]$saved.RepoDir) { Save-Settings }

foreach ($name in 'MoeBox', 'CtxBox', 'NglBox', 'ThreadsBox', 'PortBox', 'ExtraBox') { $ui[$name].Add_TextChanged({ Update-CommandLine }) }
$ui.PortBox.Add_TextChanged({
    if ($script:external -and [string](Get-PortNumber) -ne $script:activePort) {
        Add-Log "Let go of the outside server on port $($script:activePort)."
        $script:external = $false
        $script:adopted = $null
        Hide-Chat
        Set-State 'Stopped' 'Stopped'
    }
    # with no server tracked, the address of the Server page follows the port box (Set-State writes it otherwise)
    if (-not (Test-ServerTracked)) {
        $addr = Get-ServerAddress
        $ui.AddrText.Text = if ($addr) { $addr } else { 'The port is not valid' }
    }
})
foreach ($name in 'VisionChk', 'FaChk', 'ToolsChk', 'MtpChk') { $ui[$name].Add_Click({ Update-CommandLine }) }
$ui.ModelBox.Add_SelectionChanged({ Update-CommandLine })
$ui.KeyChk.Add_Click({
    if ($ui.KeyChk.IsChecked -and (Test-KeyFileEmpty $keyFile)) { New-ApiKey; Add-Log "Created an API key in $keyFile" }
    if ($script:state -in 'Loading', 'Ready') { Add-Log 'The API key setting takes effect at the next start.' }
    Update-CommandLine
})
$ui.NewKeyBtn.Add_Click({
    # ask whenever the file holds anything but empty lines and comments, also when its first line
    # is not a usable key: other lines can be keys that apps use
    if (-not (Test-KeyFileEmpty $keyFile)) {
        $answer = [Windows.MessageBox]::Show($win, "Replace the API key file?`n`nEvery key in the file is removed and one new key is written. Apps that use an old key stop working. A running server keeps the old key until it is restarted.", 'New key', 'YesNo', 'Warning')
        if ($answer -ne 'Yes') { return }
    }
    New-ApiKey
    Add-Log "Created an API key in $keyFile"
    Update-CommandLine
})
$ui.CopyKeyBtn.Add_Click({
    $k = Get-ApiKey
    if (-not $k) { Add-Log 'There is no API key yet. Press New key.'; return }
    [Windows.Clipboard]::SetText($k)
    Add-Log 'The API key is on the clipboard.'
})
$ui.RescanBtn.Add_Click({ Update-ModelBox; Update-CommandLine })
# Copy gives the command line as Start would run it now (secrets masked), not an older text of the box: a file
# can change after the last update of the box, for example the picture file. The clipboard is one step, so the
# self test can take the text and leave the clipboard of the user alone.
$script:setClipboard = { param([string]$text) [Windows.Clipboard]::SetText($text) }
$ui.CopyBtn.Add_Click({ Update-CommandLine; & $script:setClipboard $ui.CmdBox.Text })
$ui.ConnectToolBox.Add_SelectionChanged({ param($sender, $e) $e.Handled = $true; try { Update-ConnectCard } catch { } })
$ui.ConnectCopyBtn.Add_Click({ Update-ConnectCard; if ((Get-ConnectFacts).Port) { & $script:setClipboard $ui.ConnectBox.Text } })
$ui.SpeedTestBtn.Add_Click({ try { Start-SpeedTest } catch { $ui.SpeedTestText.Text = "Failed: $_" } })
$ui.SpeedTestCancelBtn.Add_Click({ try { Stop-SpeedTest } catch { $ui.SpeedTestText.Text = "Failed: $_" } })
$ui.ModelSetBtn.Add_Click({ try { Use-ModelSettings } catch { Add-Log "Failed: $_" } })
$ui.SpeedTestUseBtn.Add_Click({ try { if (-not (Test-SpeedResultFits)) { $ui.SpeedTestText.Text = $script:speedUseOff; return }; $ui.SpeedTestText.Text = Use-SpeedResult $script:speedBest; $ui.SpeedTestUseBtn.Visibility = 'Collapsed' } catch { $ui.SpeedTestText.Text = "Failed: $_" } })
$ui.ClearBtn.Add_Click({ $ui.LogBox.Clear(); $script:logLines.Clear() })
$ui.CopyStartBtn.Add_Click({ try { Copy-LastLaunch } catch { Add-Log "Copy failed: $_" } })
$ui.LogFilterBox.Add_TextChanged({ try { Show-LogLines } catch { } })
$ui.StartBtn.Add_Click({ try { Start-Server } catch { Add-Log "Start failed: $_"; Set-State 'Failed' 'Start failed' } })
$ui.StopBtn.Add_Click({ Stop-Server })
$ui.CheckBtn.Add_Click({ try { Start-Check } catch { Add-UpdLog "Check failed: $_"; Update-Versions } })
$ui.UpdBtn.Add_Click({
    try {
        switch ($script:upd) {
            'none'   { Start-Clone }
            'behind' { Start-Update }
            'stale'  { Start-Build }
            'failed' { Start-Build }
        }
    } catch { Add-UpdLog "Failed: $_"; Update-Versions }
})
$ui.CancelBtn.Add_Click({ Stop-Task })
$ui.GoBackBtn.Add_Click({ try { Start-GoBack } catch { Add-UpdLog "Failed: $_" } })
$ui.GoForwardBtn.Add_Click({ try { Start-GoForward } catch { Add-UpdLog "Failed: $_" } })
$ui.BrowseBtn.Add_Click({ try { Select-RepoFolder } catch { Add-UpdLog "Failed: $_" } })
$ui.CheckStartChk.Add_Click({ Save-Settings })

# pages
if ($SelfTest) {
    # Catch an early request even before the first page check installs its stand-in.
    $dsBootJob = ${function:Start-HfJob}; $script:dsBootCalls = @()
    ${function:Start-HfJob} = { param($kind, $uri) $script:dsBootCalls += "$kind $uri" }
}
foreach ($k in $script:pages.Keys) { $ui["Nav$k"].Add_Checked({ param($sender, $e) Show-Page ($sender.Name.Substring(3)) }) }
$ui.OpenChatBtn.Add_Click({ Show-Page 'Chat' })
$ui.GoPerfBtn.Add_Click({ Show-Page 'Perf' })
$openBrowser = {
    $port = $script:activePort
    if ($script:state -ne 'Ready' -or $port -notmatch '^\d{1,5}$') { Add-Log 'The server is not ready, so there is no page to open.'; return }
    Start-Process "http://127.0.0.1:$port/"
}
$ui.OpenBrowserBtn.Add_Click($openBrowser)
$ui.OpenBrowserBtn2.Add_Click($openBrowser)
$ui.ReloadBtn.Add_Click({ if ($script:web -and $script:state -eq 'Ready') { try { $script:web.Reload() } catch { } } })
$ui.KeyPathText.Text = $keyFile
$ui.AdvChk.Add_Click({ $ui.AdvPanel.Visibility = if ($ui.AdvChk.IsChecked) { 'Visible' } else { 'Collapsed' }; Save-Settings })
$ui.AdvPanel.Visibility = if ($ui.AdvChk.IsChecked) { 'Visible' } else { 'Collapsed' }

# a slider writes into its box; the box stays the value that is used
function Sync-Slider([string]$boxName) {
    $sl = $ui[$boxName -replace 'Box$', 'Slider']; $n = 0
    if ([int]::TryParse($ui[$boxName].Text.Trim(), [ref]$n)) {
        $c = [Math]::Min($sl.Maximum, [Math]::Max($sl.Minimum, $n))
        if ($sl.Value -ne $c) { $sl.Value = $c }
    }
}
$ui.ThreadsSlider.Maximum = [Math]::Max(2, [Environment]::ProcessorCount)
foreach ($b in 'MoeBox', 'NglBox', 'ThreadsBox', 'CtxBox') {
    Sync-Slider $b
    $ui[$b].Add_TextChanged({ param($sender, $e) Sync-Slider $sender.Name })
    $ui[$b -replace 'Box$', 'Slider'].Add_ValueChanged({
        param($sender, $e)
        # only when the user moves the slider: a typed value that is between two steps must stay
        if (-not ($sender.IsMouseCaptureWithin -or $sender.IsKeyboardFocusWithin)) { return }
        $box = $ui[$sender.Name -replace 'Slider$', 'Box']; $v = [string][int]$sender.Value
        if ($box.Text -ne $v) { $box.Text = $v }
    })
}

# the generation and advanced fields
foreach ($d in $script:tune) {
    $c = $ui["T_$($d.Name)"]
    if ($d.Kind -eq 'enum') { $c.Add_SelectionChanged({ param($sender, $e) $e.Handled = $true; Update-CommandLine }) }
    else { $c.Add_TextChanged({ Update-CommandLine }) }
}

# profiles
$script:profileLoading = $false
Update-ProfileBox $script:savedProfile
$ui.ProfileBox.Add_SelectionChanged({
    param($sender, $e)
    $e.Handled = $true
    if ($script:profileLoading -or -not $ui.ProfileBox.SelectedItem) { return }
    $name = [string]$ui.ProfileBox.SelectedItem
    $p = (Get-Profiles)[$name]
    if ($p) { Set-ProfileData $p; $ui.ProfileName.Text = $name; Update-CommandLine; Save-Settings; Add-Log "Profile '$name' is set. It takes effect at the next start." }
})
$ui.SaveProfileBtn.Add_Click({
    $name = $ui.ProfileName.Text.Trim()
    if (-not $name) { $name = [string]$ui.ProfileBox.SelectedItem }
    if ($name -notmatch '^[\w][\w .\-]{0,39}$') { Add-Log 'Type a name for the profile: letters, digits, spaces, points and hyphens, 40 at most.'; return }
    if (Test-HasSecret $ui.ExtraBox.Text) {
        Add-Log 'The profile was not saved: the extra options hold a key or token, and a profile cannot hold one.'
        Add-Log 'Remove the key from the extra options (the API key card is the place for it), then save again. Your other options stay.'
        Show-Page 'Server'
        return
    }
    if (Test-HasToolsWord $ui.ExtraBox.Text) {
        # no option is dropped without a clear answer: the user sees what the profile will not hold
        # With a key or token in the box, none of the text is shown: a quoted key can span several
        # words, so masking word by word could leave a part of it on the screen.
        $shown = if (Test-HasSecret $ui.ExtraBox.Text) { '(not shown here: the extra options also hold a key or token)' } else { $ui.ExtraBox.Text.Trim() }
        if (-not (Confirm-User "The extra options hold an option that can give the model tools, or that loads other options:`n`n$shown`n`nA profile cannot hold these. Save the profile WITHOUT the extra options?`n`nNo = nothing is saved. Move the other options to the fields above, then save again." 'Profile')) {
            Add-Log 'The profile was not saved.'
            return
        }
    }
    try {
        Save-Profile $name; Update-ProfileBox $name; Save-Settings
        Add-Log "Profile '$name' is saved. The API key choice and the coding tools are not a part of a profile."
        if (Test-HasToolsWord $ui.ExtraBox.Text) { Add-Log 'This profile holds no extra options. The extra options in the box did not change.' }
    }
    catch { Add-Log "Could not save the profile: $_" }
})
$ui.DeleteProfileBtn.Add_Click({
    $name = [string]$ui.ProfileBox.SelectedItem
    if (-not $name) { return }
    if (-not (Confirm-User "Delete the profile '$name'?" 'Profile')) { return }
    try { Remove-Profile $name; Update-ProfileBox ''; $ui.ProfileName.Text = ''; Save-Settings } catch { Add-Log "Could not delete the profile: $_" }
})
$ui.ChannelBox.Add_SelectionChanged({
    param($sender, $e)
    $e.Handled = $true                       # must not reach the handler of the tabs
    try { Save-Settings; if ($script:upd -notin $script:updBusy) { Update-Versions } } catch { }
})
$ui.SetupCheckBtn.Add_Click({
    # a check while work runs would redraw the buttons of that work
    if (Test-SetupRuns) { return }
    try { Update-ProcessPath; Update-Setup } catch { $ui.SetupText.Text = "The check failed: $_" }
})
$ui.SetupAllBtn.Add_Click({ try { Start-AllInstalls } catch { $ui.SetupText.Text = "Failed: $_" } })
$ui.SetupTestBtn.Add_Click({ try { Start-SetupTest } catch { $ui.SetupText.Text = "Failed: $_" } })
$ui.SetupUseBtn.Add_Click({ try { Set-StartSettings } catch { $ui.SetupText.Text = "Failed: $_" } })
$ui.SetupReportBtn.Add_Click({ try { Save-SetupReport } catch { $ui.SetupText.Text = "Failed: $_" } })
$ui.SetupModelsBtn.Add_Click({ Show-Page 'Models' })
$ui.ModelsSearchBtn.Add_Click({ try { Start-ModelsSearch } catch { $ui.ModelsText.Text = "Failed: $_" } })
$ui.ModelsSearchBox.Add_KeyDown({ param($sender, $e) if ($e.Key -eq 'Return') { $e.Handled = $true; try { Start-ModelsSearch } catch { $ui.ModelsText.Text = "Failed: $_" } } })
$ui.ModelsFitsChk.Add_Click({ try { Update-ModelsView } catch { } })
$ui.DatasetsSearchBtn.Add_Click({ try { Start-DatasetsSearch } catch { Set-DatasetsStatus "Failed: $_" } })
$ui.DatasetsSearchBox.Add_KeyDown({ param($sender, $e) if ($e.Key -eq 'Return') { $e.Handled = $true; try { Start-DatasetsSearch } catch { Set-DatasetsStatus "Failed: $_" } } })
$ui.DatasetsReadyChk.Add_Click({ try { Update-DatasetsView } catch { Set-DatasetsStatus "Failed: $_" } })
$ui.ModelsCancelBtn.Add_Click({ Stop-Task })
$ui.ModelsOpenBtn.Add_Click({ try { if (Test-Path -LiteralPath $ModelsDir) { Start-Process explorer.exe -ArgumentList ('"' + $ModelsDir + '"') } else { $ui.ModelsText.Text = "The folder $ModelsDir does not exist yet. A download makes it." } } catch { } })
$ui.ModelsDirBtn.Add_Click({ try { Select-ModelsDir } catch { $ui.ModelsText.Text = "Failed: $_" } })
$ui.SetupNextBtn.Add_Click({
    try {
        # the state decides, not the text on the button
        if ($script:test) { Add-TestRow 'note' 'The test was cancelled' ''; Stop-SetupTest 'The test was cancelled.' $false }
        elseif ($script:setupBusy -or $script:setupFollow) { if ($script:step -and ($script:setupFollow -or -not $script:step.NoCancel)) { Stop-Task } }
        elseif ($script:setupNext -eq 'Start') { Start-SetupSource }
        elseif ($script:setupNext) { Show-Page $script:setupNext }
    } catch { $ui.SetupText.Text = "Failed: $_" }
})
$ui.CopyFixBtn.Add_Click({
    $fix = @($script:pre | Where-Object { -not $_.Ok } | ForEach-Object { "$($_.Name): $($_.Fix)" })
    if ($fix) { [Windows.Clipboard]::SetText(($fix -join "`r`n")); Add-UpdLog 'The fix commands are on the clipboard.' }
    else { Add-UpdLog 'No tool is missing.' }
})

$timer = [Windows.Threading.DispatcherTimer]::new()
$timer.Interval = [TimeSpan]::FromSeconds(1)
$timer.Add_Tick({ try { Update-Status } catch { }; try { Update-TrayText } catch { } })
$taskTimer = [Windows.Threading.DispatcherTimer]::new()
$taskTimer.Interval = [TimeSpan]::FromMilliseconds(300)
$taskTimer.Add_Tick({ try { Update-Tasks } catch { Add-UpdLog "Task error: $_" }; try { Update-LoadBar } catch { }; try { Update-SetupProgress } catch { }; try { Update-SetupTest } catch { }; try { Update-HfJobs } catch { }; try { Clear-StaleBusy } catch { }; try { Update-SetupNext } catch { }; try { Update-DetailButtons } catch { }; try { Update-GoBackBtn -Timer } catch { }; try { Update-SpeedTest } catch { $ui.SpeedTestText.Text = "Failed: $_" }; try { Update-SpeedTestBtn } catch { }; try { [void](Receive-ShowSignal) } catch { } })
# The docs (README.md, CHANGELOG.md, docs\): the local targets of the links and pictures of a Markdown or HTML text.
# Markdown [text](target) and ![text](target), and HTML href="..." and src="...". A web link (http:, https:,
# mailto:) and a link to a place on the page (#name) are not local.
function Get-DocLinks([string]$text) {
    $t = [System.Collections.Generic.List[string]]::new()
    foreach ($m in [regex]::Matches($text, '!?\[[^\]]*\]\(\s*([^)\s]+)(?:\s+"[^"]*")?\s*\)')) { $t.Add($m.Groups[1].Value) }
    foreach ($m in [regex]::Matches($text, '(?i)\b(?:href|src)\s*=\s*"([^"]*)"')) { $t.Add($m.Groups[1].Value) }
    return @($t | Where-Object { $_ -and $_ -notmatch '^(?i)(https?|mailto):' -and -not $_.StartsWith('#') } | Select-Object -Unique)
}
# Each local target of a text whose file is not there, from the folder of that file. For file#name only the file
# counts. Each part of the path must be equal by case to a name that the folder holds: GitHub Pages tells Perf.png
# from perf.png, Windows does not. $root is the root of the site of the file (GitHub Pages serves docs\ as its root):
# a link that leaves it, or that starts with / (the root of the host), gives 404 there.
function Get-DocLinkProblems([string]$text, [string]$dir, [string]$root = $dir) {
    $out = [System.Collections.Generic.List[string]]::new()
    $top = [System.IO.Path]::GetFullPath($root).TrimEnd('\')
    foreach ($link in @(Get-DocLinks $text)) {
        $cur = $dir; $ok = $link -notmatch '^[\\/]'   # a browser reads \ as /
        foreach ($part in (($link -split '#', 2)[0] -split '[\\/]')) {
            if (-not $ok) { break }
            if (-not $part -or $part -eq '.') { continue }
            if ($part -eq '..') {
                if ([System.IO.Path]::GetFullPath($cur).TrimEnd('\') -ieq $top) { $ok = $false; break }
                $cur = Split-Path $cur -Parent; continue
            }
            $names = @(Get-ChildItem -LiteralPath $cur -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
            if ($names -cnotcontains $part) { $ok = $false; break }
            $cur = Join-Path $cur $part
        }
        if (-not $ok) { $out.Add($link) }
    }
    return @($out)
}
# The pictures that -Snapshot writes into docs\screenshots (Setup-VS only with -SetupTest 'vsnocpp=...'). The block of
# -Snapshot writes no other name, and the self test checks that the docs show no other picture.
$script:snapshotPictures = @('Loading-Server', 'Loading-Chat', 'Server', 'Ready-Server', 'Failed-Server', 'Perf', 'Perf-SpeedTest', 'Update', 'Chat', 'Models', 'Setup', 'Setup-VS', 'Setup-Source', 'Setup-Model', 'Perf-Generation')
# The sample states of the pictures Ready-Server, Failed-Server and Perf-SpeedTest: each fills the window from sample
# data through the functions of the window. No server starts, no request goes out, no file is written. Each
# Show-Sample* returns what it changed, and its Reset-Sample* puts that back.
function Get-SampleKeep {
    return [pscustomobject]@{ State = $script:state; StateText = $ui.StateText.Text; Live = $script:live; Gpu = $script:gpuMem; External = $script:external
        StartFacts = $script:startFacts; LoadModel = $script:loadModel; LastLaunch = $script:lastLaunch; Hidden = $script:hidden
        LogText = $ui.LogBox.Text; LogLines = [string[]]$script:logLines.ToArray(); VramText = $ui.VramText.Text
        LivePanel = $ui.LivePanel.Visibility; LiveText = $ui.LiveText.Text; SlotsText = $ui.SlotsText.Text; SpeedText = $ui.SpeedText.Text
        TookVis = $ui.GpuTookText.Visibility; TookText = $ui.GpuTookText.Text; FailPanel = $ui.FailPanel.Visibility; FailText = $ui.FailText.Text; FailRemedy = $ui.FailRemedy.Text
        SpeedTest = $script:speedTest; SpeedBest = $script:speedBest; SpeedFor = $script:speedFor; SpeedDone = $script:speedDoneText
        SpeedTestText = $ui.SpeedTestText.Text; SpeedTestBox = $ui.SpeedTestBox.Text; BoxVis = $ui.SpeedTestBox.Visibility; UseVis = $ui.SpeedTestUseBtn.Visibility; UseOn = $ui.SpeedTestUseBtn.IsEnabled; CancelVis = $ui.SpeedTestCancelBtn.Visibility }
}
function Restore-SampleKeep($k) {
    $script:live = $k.Live; $script:gpuMem = $k.Gpu; $script:external = $k.External; $script:startFacts = $k.StartFacts; $script:loadModel = $k.LoadModel
    $script:lastLaunch = $k.LastLaunch; $script:hidden = $k.Hidden
    Set-State $k.State $k.StateText
    $ui.VramText.Text = $k.VramText
    $ui.LivePanel.Visibility = $k.LivePanel; $ui.LiveText.Text = $k.LiveText; $ui.SlotsText.Text = $k.SlotsText; $ui.SpeedText.Text = $k.SpeedText
    $ui.GpuTookText.Visibility = $k.TookVis; $ui.GpuTookText.Text = $k.TookText; $ui.FailPanel.Visibility = $k.FailPanel; $ui.FailText.Text = $k.FailText; $ui.FailRemedy.Text = $k.FailRemedy
    $script:speedTest = $k.SpeedTest; $script:speedBest = $k.SpeedBest; $script:speedFor = $k.SpeedFor; $script:speedDoneText = $k.SpeedDone
    $ui.SpeedTestText.Text = $k.SpeedTestText; $ui.SpeedTestBox.Text = $k.SpeedTestBox; $ui.SpeedTestBox.Visibility = $k.BoxVis; $ui.SpeedTestUseBtn.Visibility = $k.UseVis; $ui.SpeedTestUseBtn.IsEnabled = $k.UseOn; $ui.SpeedTestCancelBtn.Visibility = $k.CancelVis
    $script:logLines.Clear(); $script:logLines.AddRange($k.LogLines); $ui.LogBox.Text = $k.LogText
}
# Ready: the live numbers of a card with 12 GB, the slots, and the GPU memory that the server took (Show-GpuTook,
# with a stand-in for the reading of the GPU only during that call)
function Show-SampleReady {
    $k = Get-SampleKeep
    $script:external = $false; $script:hidden = 0; $script:lastLaunch = $null; $script:loadModel = ''
    Set-State 'Ready' 'Ready'
    Show-GpuNumbers 10394 12227
    $l = New-LiveNumbers; $l.Gen = 42.7; $l.Prompt = 611.3; $l.RamUsed = 21; $l.RamTotal = 64
    # the context of the Context size box when it is a number, and the 4 slots that the server makes by default
    $ctx = 0; if (-not [int]::TryParse($ui.CtxBox.Text.Trim(), [ref]$ctx) -or $ctx -le 0) { $ctx = 32768 }
    # the busy slot holds 3,412 tokens, or half of a smaller context: never more than it has
    $l.Slots = [pscustomobject]@{ Busy = 1; Idle = 3; Used = [Math]::Min(3412, [int][Math]::Floor($ctx / 2)); Ctx = $ctx }
    $script:live = $l
    Show-Live
    $before = [MemoryFacts]::new(); $before.GpuFreeMiB = 11035; $before.GpuTotalMiB = 12227; $script:startFacts = $before
    $keepFacts = ${function:Get-MemoryFacts}
    try {
        ${function:Get-MemoryFacts} = { $n = [MemoryFacts]::new(); $n.GpuFreeMiB = 1106; $n.GpuTotalMiB = 12227; $n.GpuCount = 1; $n }
        Show-GpuTook
    } finally { ${function:Get-MemoryFacts} = $keepFacts }
    # lines that llama-server prints at the default level, from the format strings of the build of 2026-12-11
    # (tools\server\server-common.h: the prefix "srv  " or "slot " and the first 12 letters of the function), in the order
    # of a start of that build (server_run_instance: the load, "model loaded", then the listening line); the last ones
    # are those of the busy slot, with the speed of the sample
    $sampleLines = @('load_tensors: offloaded 42/42 layers to GPU', 'srv  server_run_i: model loaded', 'srv  server_on_li: listening on http://127.0.0.1:8080',
        'slot launch_slot_: id  0 | task 12 | processing task, is_child = 0',
        [string]::Format([Globalization.CultureInfo]::InvariantCulture, 'slot print_timing: id  0 | task 12 | n_gen = {0,6}, tg = {1,6:F2} t/s, tg_3s = {1,6:F2} t/s', 512, $l.Gen))
    foreach ($line in $sampleLines) { Add-Log $line }
    return $k
}
function Reset-SampleReady($k) { Restore-SampleKeep $k }
# the lines of a load on a GPU with too little free memory, and the diagnosis of LoadDiagnosis for them (the samples of
# the Failed state and of the set of the speed test that did not load)
$script:sampleFailLines = @('0.00.700.000 I load_tensors: offloaded 42/42 layers to GPU', '0.00.968.863 E ggml_backend_cuda_buffer_type_alloc_buffer: allocating 8469.32 MiB on device 0: cudaMalloc failed: out of memory')
function Get-SampleLoadFailure {
    $log = [LoadLog]::new()
    foreach ($line in $script:sampleFailLines) { $log.Add($line) }
    $f = [MemoryFacts]::new(); $f.GpuFreeMiB = 5000; $f.GpuTotalMiB = 12227; $f.GpuCount = 1; $f.CommitFreeMiB = 30720; $f.CommitLimitMiB = 127386
    return [LoadDiagnosis]::Classify($log, 1, $f)
}
# Failed: the cause and its remedy from LoadDiagnosis for the lines of a GPU with too little free memory
function Show-SampleFailed {
    $k = Get-SampleKeep
    $fail = Get-SampleLoadFailure
    Set-State 'Failed' 'Failed'
    foreach ($line in $script:sampleFailLines) { Add-Log $line }
    Show-LoadFailure $fail
    return $k
}
function Reset-SampleFailed($k) { Restore-SampleKeep $k }
# A speed test that is complete, for the model and the context of the boxes (so Use these settings is on): a marked
# set, a set with the placement of an earlier one, a set that did not load, and two measured sets
function Show-SampleSpeedTest {
    $k = Get-SampleKeep
    $model = if ($ui.ModelBox.SelectedItem) { [string]$ui.ModelBox.SelectedItem.Path } else { '' }
    $mm = if ($ui.VisionChk.IsChecked -and $model) { [string](Get-ModelMmproj $model) } else { '' }
    # the table shows, as Start-SpeedTest shows it (it is hidden until a test runs)
    $ui.SpeedTestBox.Visibility = 'Visible'
    $script:speedTest = New-SpeedTestState 'llama-server.exe' $model $ui.CtxBox.Text.Trim() @() $mm $false $true 'auto' '0'
    $mk = { param($kind, $ngl, $moe, $ub, $kv, $target) $x = [SpeedSet]::new(); $x.Kind = $kind; $x.Ngl = $ngl; $x.Moe = $moe; $x.UBatch = $ub; $x.Kv = $kv; $x.FitTargetMiB = $target; $x }
    $fit = [FitReport]::Parse([string[]]@('common_params_fit_impl:   - CUDA0 (NVIDIA GeForce RTX 4070): 41 layers (29 overflowing),  9929 MiB used,  1105 MiB free', 'load_tensors: offloaded 42/42 layers to GPU'))
    Add-SpeedRow (& $mk 'fitted' 'auto' '0' '512' 'f16' 1024) $true '' 31.0 600.2 9929 $fit @(5.1, 30.5, 31.5)
    Add-SpeedRow (& $mk 'fitted' 'auto' '0' '512' 'f16' 512) $false 'the same placement as auto, 1024 MiB free: stopped, no measurement' 0 0 0 $fit -Same
    Add-SpeedRow (& $mk 'yours' '99' '0' '512' 'f16' -1) $false (Format-LoadFailure (Get-SampleLoadFailure))
    Add-SpeedRow (& $mk 'ub' 'auto' '0' '2048' 'f16' 1024) $true '' 32.4 655.4 10240 $fit @(5.3, 32.1, 32.6)
    Add-SpeedRow (& $mk 'kv' 'auto' '0' '512' 'q8_0' 1024) $true '' 30.2 590.8 9300 $fit @(5.0, 29.9, 30.6)
    Complete-SpeedTest
    return $k
}
function Reset-SampleSpeedTest($k) { Restore-SampleKeep $k }

$win.Add_Closing({ param($sender, $e) Invoke-Closing $e })
$win.Add_Activated($script:onActivated)

if ($SelfTest) {
    ${function:Start-HfJob} = $dsBootJob
    # A check that must hold. It prints "check ok" or "check FAILED"; one FAILED check makes the
    # self test end with exit code 1, so a regression cannot pass as a line that nobody reads.
    $script:selfFailed = [System.Collections.Generic.List[string]]::new()
    function Assert-Check([bool]$ok, [string]$name) {
        if ($ok) { "check ok: $name" } else { $script:selfFailed.Add($name); "check FAILED: $name" }
    }
    # A part that needs this computer (the server program of a llama.cpp folder) and cannot run here, as
    # on a clean runner of GitHub: it prints "skipped:" with the reason, and the last lines list it. A skip
    # is never a pass: it is not a check.
    $script:selfSkips = [System.Collections.Generic.List[string]]::new()
    function Skip-SelfPart([string]$what, [string]$why) { $script:selfSkips.Add("$what ($why)"); "skipped: $what ($why)" }
    # No check starts a file that is not a program, also when Test-ProgramFile is a stand-in. Windows can show a
    # dialog for such a file ("Unsupported 16-Bit Application") and wait for a click, so the self test would wait
    # until it is stopped. Each start for a version or an option read goes through $script:startProbe. Here the
    # self test puts a guard on it: the real test of the headers, kept before any stand-in, runs first, and a file
    # that fails it is not started. The guard keeps the file name and the callers; a check near the end lists them.
    $script:selfPeTest = ${function:Test-ProgramFile}
    $script:selfRealProbe = $script:startProbe
    $script:selfBadStarts = [System.Collections.Generic.List[string]]::new()
    $script:startProbe = { param($psi)
        if (-not (& $script:selfPeTest $psi.FileName)) {
            $from = @(Get-PSCallStack | Select-Object -Skip 1 -First 4 | ForEach-Object { $_.Command }) -join ' < '
            $script:selfBadStarts.Add("$([System.IO.Path]::GetFileName(([string]$psi.FileName).TrimEnd('\'))) from $from")
            throw 'the self test starts no file that is not a program'
        }
        & $script:selfRealProbe $psi }
    # Plan item 4: the new functions that a check needs. On a copy without them, the check fails at once and
    # changes nothing: it swaps no function, queues no work and calls no old function in their place (an old
    # function can show a box, or reach the Forge of the user).
    function Get-MissingFunctions([string[]]$names) { return @($names | Where-Object { -not (Get-Command -Name $_ -CommandType Function -ErrorAction Ignore) }) }
    $script:selfHasServer = [bool]($ServerExe -and (Test-Path -LiteralPath $ServerExe))
    $script:selfForgeRan = Test-ForgeRuns              # a Forge window of this data folder can write it
    # Keep the start state before any check opens a page.
    Assert-Check ($script:dTab -ceq '') "Datasets has no tab before a page opens (TR-1.2e, tab [$script:dTab])"
    $navStart = $ui.NavServer.IsChecked -and $ui.PageServer.Visibility -eq 'Visible' -and
        $ui.PageDatasets.Visibility -eq 'Collapsed' -and $ui.PageTrain.Visibility -eq 'Collapsed'
    "models: $($ui.ModelBox.Items.Count)"
    "command: $(Format-CommandLine)"
    "nvidia-smi: $($script:nvidiaSmi)"
    $lp = [LlamaLoadProgress]::new()
    $lp.Feed('data: {"model":"m","event":"model_status","data":{"status":"loading","progress":{"stages":["text_model","mmproj_model"],"current":"text_model","value":0.5}}}')
    $a1 = "$($lp.Stage) $($lp.StageIndex)/$($lp.StageCount) $($lp.Value)"
    $lp.Feed('data: {"data":{"status":"loading","progress":{"stages":["text_model","mmproj_model"],"current":"mmproj_model","value":7}}}')
    $a2 = "$($lp.Stage) $($lp.StageIndex)/$($lp.StageCount) $($lp.Value)"
    $lp.Feed('data: {"data":{"status":"loading","progress":{"stages":["a"],"current":"<b>bad name</b>","value":"x"}}}'); $a3 = "[$($lp.Stage)] $($lp.Value)"
    $lp.Feed('not json {'); $lp.Feed(''); $lp.Feed('data: {"data":{"status":"loaded"}}')
    "load events: [$a1] [$a2] bad name and value: $a3 | after loaded: $($lp.Value)"
    $lp.Stop(); "after a stop nothing of the old load is left: status=$($lp.Status) stages=$($lp.StageCount) value=$($lp.Value)"
    # a real listener in this process. Asked for with another process id: no connection is given, so no key can go out
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0); $listener.Start()
    $lport = $listener.LocalEndpoint.Port
    $c1 = Open-CheckedConnection $lport 999999 (Get-Date)
    "connection to a listener of another process: given=$([bool]$c1)"
    if ($listener.Pending()) { $listener.AcceptTcpClient().Close() }
    # asked for with the right process id (this one): the connection is given and the request goes out on it
    $c2 = Open-CheckedConnection $lport $PID (Get-Process -Id $PID).StartTime
    "connection to a listener of the expected process: given=$([bool]$c2)"
    $got = ''
    if ($c2) {
        $lp.Start("http://127.0.0.1:$lport/models/sse", 'test-key-not-real', $c2)
        Start-Sleep -Milliseconds 900
        if ($listener.Pending()) { $cl = $listener.AcceptTcpClient(); $cl.ReceiveTimeout = 500; $buf = [byte[]]::new(2048); try { $n = $cl.GetStream().Read($buf, 0, 2048); $got = [System.Text.Encoding]::ASCII.GetString($buf, 0, $n) } catch { }; $cl.Close() }
    }
    "on that connection: request arrived=$($got -match 'GET /models/sse') with the key=$($got -match 'Bearer test-key-not-real') | other connections waiting=$($listener.Pending())"
    $lp.Stop(); $listener.Stop()
    $keepTimes = $script:loadTimes; $script:loadTimes = @{}
    $script:state = 'Loading'; $script:loadStart = (Get-Date).AddSeconds(-5); $script:external = $false; $script:loadMarks = 0
    $script:loadModel = if ($ui.ModelBox.SelectedItem) { [string]$ui.ModelBox.SelectedItem.Path } else { 'm' }
    $loadProg.Feed('data: {"data":{"status":"loading","progress":{"stages":["text_model","mmproj_model"],"current":"text_model","value":0.5}}}'); $loadProg.Status = 200
    $ui.LogBox.Clear(); Update-LoadBar
    "bar from the server: top=$([int]$ui.TopLoadBar.Value)% card=$([int]$ui.LoadBar.Value)% taskbar=$($win.TaskbarItemInfo.ProgressState) chat=[$($ui.ChatHint.Text)] log=[$($ui.LogBox.Text.Trim())]"
    $loadProg.Status = 401; $loadProg.StageCount = 0
    $script:loadTimes[(Get-LoadKey)] = 20.0
    Update-LoadBar; "bar from the last load: $([int]$ui.TopLoadBar.Value)% | $($ui.LoadText.Text)"
    $script:loadTimes = @{}
    Update-LoadBar; "bar with no data: moving=$($ui.TopLoadBar.IsIndeterminate) | $($ui.LoadText.Text)"
    $loadProg.Status = 0; $script:state = 'Stopped'; $script:loadStart = $null
    Update-LoadBar; "when not loading: card line=$($ui.LoadPanel.Visibility) top=$([int]$ui.TopLoadBar.Value) taskbar=$($win.TaskbarItemInfo.ProgressState) chat=[$($ui.ChatHint.Text)]"
    $script:loadTimes = $keepTimes; $ui.LogBox.Clear()
    "load key holds the model and the mode: $((Get-LoadKey) -replace '^.*\\', '')"
    $keepExtra2 = $ui.ExtraBox.Text; $keepMode = $ui.T_LoadMode.SelectedIndex
    $ui.T_LoadMode.SelectedIndex = 1; $ui.ExtraBox.Text = ''; $one = ((Get-TuneArgs).Args -join ' ')
    $ui.ExtraBox.Text = '--load-mode mmap'; $two = ((Get-TuneArgs).Args -join ' ')
    $ui.ExtraBox.Text = $keepExtra2; $ui.T_LoadMode.SelectedIndex = $keepMode
    "load mode from the field: [$one] | not a second time when the extra options name it: [$two]"
    # Setup: the rules, with made-up rows (no tool runs)
    "setup opens for a new user: $(Test-SetupWanted '' $null) | not with a folder: $(Test-SetupWanted 'C:\x' $null) | not after it is done: $(Test-SetupWanted '' ([pscustomobject]@{ done = $true }))"
    "version old: 3.9 < 3.14 $(Test-VersionOld 'cmake version 3.9.1' '3.14') | 4.5 $(Test-VersionOld 'cmake version 4.5.0' '3.14') | no minimum $(Test-VersionOld '1.0' '') | unreadable $(Test-VersionOld 'abc' '3.14')"
    $mk = { param($n, $s, $need) [pscustomobject]@{ Name = $n; State = $s; Need = $need; Needed = $true; SizeGB = 2.0 } }
    $r1 = @((& $mk 'Git' 'found' 'clone'), (& $mk 'CMake' 'missing' 'build'), (& $mk 'WebView2 Runtime' 'found' 'run'))
    $s1 = Get-SetupSummary $r1 $false $false 0; $s2 = Get-SetupSummary $r1 $true $true 0; $s3 = Get-SetupSummary $r1 $true $true 2
    $r2 = @((& $mk 'Git' 'found' 'clone'), (& $mk 'WebView2 Runtime' 'missing' 'run'))
    $s4 = Get-SetupSummary $r2 $true $true 2; $s5 = Get-SetupSummary @((& $mk 'Git' 'found' 'clone')) $false $false 0
    "setup steps: build tool missing, no programs $($s1.Step) -> $($s1.Next), a build needs [$($s1.BuildNeeds -join ',')] | same with programs $($s2.Step) | with models $($s3.Step) | run tool missing $($s4.Step) | tools ready, no folder $($s5.Step) -> $($s5.Next), a build needs [$($s5.BuildNeeds -join ',')]"
    $dg = 'sha256:' + ('ab' * 32); $base = $script:releaseFiles + 'b1/'
    $mkA = { param($n, $url, $digest) [pscustomobject]@{ name = $n; browser_download_url = $(if ($url) { $url } else { $base + $n }); digest = $digest; size = 5 } }
    $fake = @((& $mkA 'llama-b1-bin-win-cuda-13.5-x64.zip' '' $dg), (& $mkA 'llama-b1-bin-win-cuda-12.4-x64.zip' '' $dg), (& $mkA 'cudart-llama-bin-win-cuda-12.4-x64.zip' '' $dg), (& $mkA 'cudart-llama-bin-win-cuda-13.5-x64.zip' '' $dg),
              (& $mkA 'llama-b1-bin-win-vulkan-x64.zip' '' $dg), (& $mkA 'llama-b1-bin-win-cpu-x64.zip' 'https://example.com/llama-b1-bin-win-cpu-x64.zip' $dg), (& $mkA 'llama-b1-bin-win-cpu-arm64.zip' '' $dg))
    "release files: cuda [$((Select-ReleaseAssets $fake 'cuda' | ForEach-Object { $_.name }) -join ', ')] | vulkan [$((Select-ReleaseAssets $fake 'vulkan' | ForEach-Object { $_.name }) -join ', ')] | cpu from another site [$((Select-ReleaseAssets $fake 'cpu' | ForEach-Object { $_.name }) -join ', ')] | no checksum [$((Select-ReleaseAssets @((& $mkA 'llama-b1-bin-win-vulkan-x64.zip' '' '')) 'vulkan' | ForEach-Object { $_.name }) -join ', ')]"
    $f13 = @((& $mkA 'llama-b1-bin-win-cuda-13-x64.zip' '' $dg), (& $mkA 'cudart-llama-bin-win-cuda-13-x64.zip' '' $dg), (& $mkA 'llama-b1-bin-win-cuda-12.4-x64.zip' '' $dg), (& $mkA 'cudart-llama-bin-win-cuda-12.4-x64.zip' '' $dg))
    "cuda versions with one part: with 12.4 [$((Select-ReleaseAssets $f13 'cuda' | ForEach-Object { $_.name }) -join ', ')] | 13 only [$((Select-ReleaseAssets @($f13[0], $f13[1]) 'cuda' | ForEach-Object { $_.name }) -join ', ')] | sort keys $(ConvertTo-SortVersion '13') $(ConvertTo-SortVersion '12.4') $(ConvertTo-SortVersion 'x')"
    "hf names: ok $(Test-HfName 'ggml-org/gemma-3-1b-it-GGUF') | no owner $(Test-HfName 'model') | dots $(Test-HfName 'a/..') | a path $(Test-HfName 'a/b/c') | a query $(Test-HfName 'a/b?x=1') | a space $(Test-HfName 'a/b c')"
    $sha = 'cd' * 32
    $mkF = { param($path, $size, $oid, $type) [pscustomobject]@{ type = $(if ($type) { $type } else { 'file' }); path = $path; size = $size; lfs = [pscustomobject]@{ oid = $oid } } }
    $ent = @((& $mkF 'm-Q4.gguf' 8GB $sha), (& $mkF 'm-Q8-00001-of-00002.gguf' 10GB $sha), (& $mkF 'm-Q8-00002-of-00002.gguf' 9GB $sha), (& $mkF 'm-F16-00001-of-00003.gguf' 40GB $sha),
             (& $mkF 'mmproj-m.gguf' 1GB $sha), (& $mkF 'sub/m-Q2.gguf' 2GB $sha), (& $mkF 'm-Q3.gguf' 3GB ''), (& $mkF 'README.md' 100 $sha), (& $mkF 'dir.gguf' 5 $sha 'directory'))
    $gm = Group-HfModels (Select-HfFiles $ent)
    $hwT = [pscustomobject]@{ VramMiB = 12288; RamGB = 96 }; $ms = @([pscustomobject]@{ Name = 'a'; Bytes = 3GB }, [pscustomobject]@{ Name = 'b'; Bytes = 8GB }, [pscustomobject]@{ Name = 'c'; Bytes = 40GB })
    "best fit: 12 GB GPU -> $((Get-BestFit $ms $hwT).Model.Name) $((Get-BestFit $ms $hwT).State) | no GPU, 8 GB RAM -> $((Get-BestFit $ms ([pscustomobject]@{ VramMiB = 0; RamGB = 8 })).Model.Name) | all too large -> [$(Get-BestFit @([pscustomobject]@{ Name = 'z'; Bytes = 900GB }) $hwT)]"
    "search words: ok $(Test-HfQuery 'gemma 3n e4b') | a slash $(Test-HfQuery 'a/b') | an ampersand $(Test-HfQuery 'a&filter=x') | one letter $(Test-HfQuery 'a')"
    $sub = Select-HfFiles @((& $mkF 'Q4/big-Q4-00001-of-00002.gguf' 1GB $sha), (& $mkF 'Q4/big-Q4-00002-of-00002.gguf' 40GB $sha), (& $mkF 'MTP/mtp-big-Q8.gguf' 4GB $sha), (& $mkF 'mtp-big-Q8.gguf' 4GB $sha), (& $mkF 'a/b/deep.gguf' 1GB $sha), (& $mkF '../up.gguf' 1GB $sha), (& $mkF 'Q4/..gguf' 1GB $sha))
    "files in folders: [$(($sub | ForEach-Object { $_.rel }) -join ', ')] | models: [$((Group-HfModels $sub | ForEach-Object { '{0} {1:N0} GB' -f $_.Name, ($_.Bytes / 1GB) }) -join ', ')] | helper file is not a model: $(Test-NotAModelName 'mtp-Qwen3.8-Flash-Next-Q8_0.gguf')"
    "not a model: $(Test-NotAModelName 'Lynx-E4B-CyberAgent.imatrix.gguf') $(Test-NotAModelName 'imatrix.gguf') | a model: $(Test-NotAModelName 'Lynx-E4B-CyberAgent.i1-Q4_K_M.gguf') $(Test-NotAModelName 'm-Q4.gguf')"
    "hf list without it: $((Group-HfModels (Select-HfFiles @((& $mkF 'x.imatrix.gguf' 5MB $sha), (& $mkF 'x.i1-Q4_K_M.gguf' 4GB $sha))) | ForEach-Object { $_.Name }) -join ', ')"
    "hf files: $(($gm | ForEach-Object { '{0}={1:N0}GB/{2}' -f $_.Name, ($_.Bytes / 1GB), $_.Files.Count }) -join ' | ') (not listed: a part set with parts missing, mmproj, a file with no checksum)"
    "fit with a GPU in the processor (16 GB of 32 GB RAM): 8 GB $((Get-ModelFit 8GB 16384 32 $true).State) | 20 GB $((Get-ModelFit 20GB 16384 32 $true).State) | 30 GB $((Get-ModelFit 30GB 16384 32 $true).State) (as a card: $((Get-ModelFit 30GB 16384 32).State))"
    $igpu = [pscustomobject]@{ Backend = 'Vulkan'; Index = 0; Name = 'AMD Radeon(TM) Graphics'; TotalMiB = 78173; FreeMiB = 74000; Integrated = $true }
    $card = [pscustomobject]@{ Backend = 'Vulkan'; Index = 1; Name = 'NVIDIA GeForce RTX 5070'; TotalMiB = 11943; FreeMiB = 11000; Integrated = $false }
    $gs = { param($l) $x = Get-GpuSummary $l; '{0} {1} MiB shared {2}' -f $x.Name, $x.VramMiB, $x.Shared }
    "gpu summary: card and processor [$(& $gs @($igpu, $card))] | processor only [$(& $gs @($igpu))] | processor seen twice [$(& $gs @($igpu, $igpu))] | two cards [$(& $gs @($card, $card))] | none [$(& $gs @())]"
    $script:devCache['made-up key'] = [pscustomobject]@{ List = @() }; Update-ProcessPath
    "device lists after Check again: $($script:devCache.Count) kept"
    "gpu memory not known yet: 8 GB -> $((Get-ModelFit 8GB -1 32).State), $((Get-ModelFit 8GB -1 32).Text)"
    "model fit on 12 GB + 96 GB: 8 GB $((Get-ModelFit 8GB 12288 96).State) | 14 GB $((Get-ModelFit 14GB 12288 96).State) | 120 GB $((Get-ModelFit 120GB 12288 96).State) | no GPU, 8 GB: $((Get-ModelFit 8GB 0 32).State), $((Get-ModelFit 8GB 0 32).Text)"
    # the Models page: its rules, with made-up answers (no network)
    $tplTools = '{%- if tools %}tools here{%- endif %}'
    $mkL = { param($id, $tpl, $gated, $pipe, $private) [pscustomobject]@{ id = $id; downloads = 1234567; likes = 42; lastModified = '2026-12-01T00:00:00.000Z'; gated = $gated; private = [bool]$private; pipeline_tag = $pipe; gguf = [pscustomobject]@{ chat_template = $tpl; architecture = 'qwen35'; context_length = 262144; total = 35000000000 } } }
    $fakeList = @((& $mkL 'a/coder-GGUF' $tplTools $false 'text-generation'), (& $mkL 'b/image-GGUF' '' $false 'text-to-image'), (& $mkL 'c/gated-GGUF' 'x' 'manual' 'image-text-to-text'), (& $mkL 'no-owner' 'x' $false ''), (& $mkL 'd/private-GGUF' 'x' $false '' $true))
    $selL = @(Select-HfList $fakeList)
    "models list: kept [$(($selL | ForEach-Object { $_.Repo }) -join ', ')] of 5 (no chat template, a bad name and a private one are out) | tools: $($selL[0].Flags.Tools) | needs an account: $($selL[1].Flags.Gated) | images: $($selL[1].Flags.Vision)"
    $mkC = { param($id, $tools) [pscustomobject]@{ Repo = $id; Flags = [pscustomobject]@{ Tools = $tools } } }
    "coding list: [$((Select-CodingModels @((& $mkC 'a/General-GGUF' $true), (& $mkC 'b/No-Tools-Coder-GGUF' $false), (& $mkC 'c/Some-Coder-GGUF' $true), (& $mkC 'd/Chat-GGUF' $true)) | ForEach-Object { $_.Repo }) -join ', ')] (code names first; the one with no tool support is out)"
    "models list for a search: kept [$((Select-HfList $fakeList $true | ForEach-Object { $_.Repo }) -join ', ')] (the image model stays out)"
    "models uri: $((Get-HfListUri 'trendingScore' 'gemma 4b' 'abc%3D') -replace '&expand\[\]=[a-zA-Z_]+', '') | bad sort -> $(((Get-HfListUri 'x; rm' '' '') -split '&')[1]) | bad query is left out: $(-not ((Get-HfListUri 'likes' 'a&b=c' '') -match 'search='))"
    "next page: [$(Get-HfNextCursor '<https://huggingface.co/api/models?filter=gguf&cursor=eyJ4IjoxfQ%3D%3D>; rel="next"')] | none: [$(Get-HfNextCursor '')]"
    "long tag: [$(Get-PlainExcerpt ('Run it here: <img width="900" alt="x" src="https://example.com/' + ('a' * 900) + '"> Done.'))] | open tag at the end: [$(Get-PlainExcerpt ('Text <img src="' + ('b' * 50)))]"
    "excerpt: [$(Get-PlainExcerpt "---`nlicense: mit`n---`n# Title`n<script>alert(1)</script> **Bold** [a link](https://evil.example/x) ![pic](p.png) text`u{7} end" 80)] | cap: $((Get-PlainExcerpt ('word ' * 400)).Length)"
    "part file: smaller $(Get-PartAction 5 10) | complete $(Get-PartAction 10 10) | larger $(Get-PartAction 11 10) | none $(Get-PartAction 0 10)"
    "numbers: $(Format-Count 17046819) | $(Format-Count 2588) | $(Format-Count 35000000000) | age $(Format-Age ([datetime]::UtcNow.AddDays(-3).ToString('o'))) | bad date [$(Format-Age 'x')]"
    $sha = 'cd' * 32
    $mkS = { param($n, $size, $h) [pscustomobject]@{ rfilename = $n; size = $size; lfs = [pscustomobject]@{ sha256 = $h } } }
    $fakeDetail = [pscustomobject]@{ id = 'a/coder-GGUF'; downloads = 5; likes = 1; lastModified = '2026-12-01T00:00:00.000Z'; gated = $false; pipeline_tag = 'image-text-to-text'
        cardData = [pscustomobject]@{ license = 'apache-2.0<b>'; base_model = @('x/base', 'bad name') }; gguf = [pscustomobject]@{ chat_template = $tplTools; architecture = 'qwen35'; context_length = 262144; total = 9000000000 }
        siblings = @((& $mkS 'coder-Q4_K_M.gguf' 5GB $sha), (& $mkS 'coder-Q8_0.gguf' 9GB $sha), (& $mkS 'coder.imatrix.gguf' 5MB $sha), (& $mkS 'mmproj-coder-f16.gguf' 800MB $sha), (& $mkS 'mmproj-coder-Q8.gguf' 500MB $sha), (& $mkS 'sub/x.gguf' 1GB $sha), (& $mkS 'README.md' 100 '')) }
    $cd = Convert-HfDetail $fakeDetail
    "model detail: $($cd.Repo) | licence [$($cd.License)] | made from [$($cd.Base)] | models [$(($cd.Models | ForEach-Object { $_.Name }) -join ', ')] | picture file [$($cd.Mmproj.name)] | tools $($cd.Flags.Tools)"
    "a detail with a different name is refused: $($null -eq (Convert-HfDetail ([pscustomobject]@{ id = '../x'; siblings = @() })))"
    # the order of answers: a description before the details; a failure, then a new try; a 429
    $ans = { param($ok, $code, $text) [pscustomobject]@{ Ok = $ok; Code = $code; Text = $text; Link = ''; Error = "code $code" } }
    $keepSite = $script:hfSite; $script:hfSite = 'http://127.0.0.1:9'     # no request leaves this computer in this test
    $keepDataSite = $script:hfDataSite; $script:hfDataSite = 'http://127.0.0.1:9'

    # The five questions have fixed addresses. A name of a tab is never part of the address.
    $dsPrefix = "$($script:hfSite)/api/datasets?filter="
    $dsFields = '&sort=downloads&direction=-1&limit=30&expand[]=gated&expand[]=downloads&expand[]=likes&expand[]=tags&expand[]=private'
    $dsChatUri = $dsPrefix + 'task_categories:text-generation' + $dsFields
    $dsTextUri = $dsPrefix + 'modality:text' + $dsFields
    $dsUris = [ordered]@{
        Chat = $dsChatUri
        Questions = $dsPrefix + 'task_categories:question-answering' + $dsFields
        Code = $dsChatUri + '&search=code'
        'Most downloaded' = $dsTextUri
        Search = $dsTextUri + '&search=two%20words'
    }
    $dsBadUris = @()
    $dsMissing = Get-MissingFunctions 'Get-DatasetListUri'
    if ($dsMissing) { $dsBadUris += $dsMissing } else {
        foreach ($dsKey in $dsUris.Keys) {
            $dsUri = Get-DatasetListUri $dsKey 'two words' ''
            if ($dsUri -cne $dsUris[$dsKey]) { $dsBadUris += "$dsKey [$dsUri]" }
        }
    }
    Assert-Check (-not $dsBadUris.Count) "each dataset tab has its own address and a search escapes spaces (C1-a, wrong addresses [$($dsBadUris -join ', ')])"
    $dsRejected = @()
    if ($dsMissing) { $dsRejected += $dsMissing } else {
        foreach ($dsQuery in 'a&b', 'one#two', 'a&filter=x', 'a/b', 'a', ('c' * 61)) {
            if ((Get-DatasetListUri 'Search' $dsQuery 'bad&more') -cne $dsTextUri) { $dsRejected += $dsQuery }
        }
        if ((Get-DatasetListUri 'Chat' '' 'ab%3D') -cne ($dsChatUri + '&cursor=ab%3D')) { $dsRejected += 'good cursor lost' }
        if ((Get-DatasetListUri 'Chat&extra' 'words' '') -cne '') { $dsRejected += 'bad tab' }
    }
    Assert-Check (-not $dsRejected.Count) "dataset addresses keep a good cursor and drop bad words, cursors and tabs (C1-a, errors [$($dsRejected -join ', ')])"

    # Only the fields that the list asks for. No tag or name can supply markup.
    $dsEntries = @'
[
    {"id":"a/one","private":false,"gated":false,"downloads":1800000,"likes":7,"tags":["modality:text","modality:audio","modality:image","license:cc-by-4.0","license:other"]},
    {"id":"b/two","gated":"auto","tags":["modality:image","license:<bad>"]},
    {"id":"c/three","gated":"manual","tags":["modality:video","modality:text-more","license:a_b+c"]},
    {"id":"d/four","gated":true,"tags":["modality:tabular"]},
    {"id":"e/five","gated":false,"tags":["modality:other","Modality:text","license:12345678901234567890123456789012345678901"]},
    {"id":"f/hidden","private":true},{"id":"g/../bad"},{"id":"h/<bad>"}
]
'@ | ConvertFrom-Json
    $dsRows = @()
    if (-not (Get-MissingFunctions 'Select-DatasetList')) { $dsRows = @(Select-DatasetList $dsEntries) }
    $dsNames = $dsRows.Repo -join ','
    $dsGates = $dsRows.Gated -join ','
    Assert-Check ($dsNames -ceq 'a/one,b/two,c/three,d/four,e/five' -and $dsGates -ceq 'False,True,True,True,False' -and $dsRows[0].Downloads -eq 1800000 -and $dsRows[0].Likes -eq 7) "the dataset list keeps public names, counts and gates (C1-b, names [$dsNames], gated [$dsGates], counts [$($dsRows[0].Downloads), $($dsRows[0].Likes)])"
    $dsTags = ($dsRows | ForEach-Object { "$($_.HasText)/$($_.Other)/$($_.License)" }) -join ','
    Assert-Check ($dsTags -ceq 'True/audio/cc-by-4.0,False/images/,False/video/a_b+c,False/tables/,False//') "only exact dataset tags and short plain licences count (C1-b, tags [$dsTags])"

    # Viewer answers with the two chat formats, other columns and more than one config.
    $dsPairs = '{"dataset_info":{"main":{"features":{"question":{"_type":"Value","dtype":"string"},"answer":{"_type":"Value","dtype":"large_string"}},"splits":{"train":{"num_examples":7473},"test":{"num_examples":1319}}}},"pending":[]}'
    $dsPlain = '{"dataset_info":{"first":{"features":{}},"default":{"features":{"text":{"_type":"Value","dtype":"string"}},"splits":{"train":{"num_examples":42}}}}}'
    $dsMessages = '{"dataset_info":{"messages":{"features":{"messages":[{"role":{"_type":"Value","dtype":"string"},"content":{"_type":"Value","dtype":"large_string"}}]}},"table":{"features":{}}}}'
    $dsConversations = '{"dataset_info":{"default":{"features":{"conversations":[{"from":{"_type":"Value","dtype":"string"},"value":{"_type":"Value","dtype":"string"},"weight":{"_type":"Value","dtype":"float64"}}]}}}}'
    $dsMapping = '{"dataset_info":{"main":{"features":{"subject":{"_type":"Value","dtype":"string"},"body":{"_type":"Value","dtype":"string"},"reply":{"_type":"Value","dtype":"large_string"},"id":{"_type":"Value","dtype":"int64"}}}}}'
    $dsOther = '{"dataset_info":{"main":{"features":{"messages":{"_type":"Sequence","feature":{"role":{"_type":"Value","dtype":"string"},"content":{"_type":"Value","dtype":"string"}}},"text":{"_type":"Value","dtype":"bool"},"a":[1],"b":[{},{}],"c":[]}}}}'
    $dsAnswers = @(); $dsLines = @()
    $dsMissing = Get-MissingFunctions 'Convert-DatasetFeatures', 'Convert-DatasetInfo', 'Get-DatasetRow'
    if (-not $dsMissing) {
        foreach ($dsJson in $dsPairs, $dsPlain, $dsMessages, $dsConversations, $dsMapping, $dsOther) {
            $dsInfo = Convert-DatasetInfo ($dsJson | ConvertFrom-Json)
            $dsAnswers += $dsInfo
            $dsLines += Get-DatasetRow $dsRows[0] $dsInfo
        }
    }
    $dsKinds = ($dsAnswers | ForEach-Object { "$($_.Shape.Mark)/$($_.Shape.Kind)" }) -join ','
    Assert-Check ($dsKinds -ceq 'Ready/pairs,Ready/text,Ready/chat,Ready/chat,NeedsMapping/,NotForTraining/') "the dataset mark comes from its columns (C1-c, marks [$dsKinds], missing [$dsMissing])"
    $dsConfigs = $dsAnswers.Config -join ','
    $dsSplits = ($dsAnswers[0].Splits | ForEach-Object { "$($_.Name)=$($_.Rows)" }) -join ','
    Assert-Check ($dsConfigs -ceq 'main,default,messages,default,main,main' -and $dsSplits -ceq 'train=7473,test=1319' -and $dsAnswers[1].Splits[0].Rows -eq 42) "the default config wins, else the first, and keeps its splits (C1-c, configs [$dsConfigs], rows [$dsSplits])"
    $dsFieldsSeen = @($dsAnswers[2].Columns.ItemFields) + @($dsAnswers[3].Columns.ItemFields) -join ','
    $dsTypes = $dsAnswers[5].Columns.Type -join ','
    Assert-Check ($dsFieldsSeen -ceq 'role,content,from,value' -and $dsTypes -ceq 'other,other,other,other,other') "only text fields of one item count for chat, never a Sequence (C1-c, fields [$dsFieldsSeen], other types [$dsTypes])"
    $dsWords = $dsLines.State -join ','
    $dsNotes = $dsLines.Sub -join ','
    $dsCount = ('{0:N1}M downloads' -f 1.8)
    $dsDot = [char]0xB7
    Assert-Check ($dsWords -ceq 'ready,ready,ready,ready,needs mapping,not for training' -and $dsNotes -ceq "questions $dsDot $dsCount,plain text $dsDot $dsCount,chat $dsDot $dsCount,chat $dsDot $dsCount,three text columns,audio") "dataset rows explain each mark and count only text columns (C1-c, marks [$dsWords], notes [$($dsNotes.Replace([string]$dsDot, '[dot]'))])"
    $dsCounts = @()
    if (-not $dsMissing) {
        foreach ($dsN in 2, 10, 11) {
            $dsCols = [ordered]@{}
            foreach ($nCol in 1..$dsN) { $dsCols["col$nCol"] = @{ _type = 'Value'; dtype = 'string' } }
            $dsWide = @{ dataset_info = @{ main = @{ features = $dsCols } } } | ConvertTo-Json -Depth 6 | ConvertFrom-Json
            $dsCounts += (Get-DatasetRow $dsRows[0] (Convert-DatasetInfo $dsWide)).Sub
        }
    }
    Assert-Check (($dsCounts -join ',') -ceq 'two text columns,ten text columns,11 text columns') "the mapping note uses words up to ten columns (C1-c, notes [$($dsCounts -join ', ')])"

    # Keep each job open until the check supplies its answer. A second start is visible in the call list.
    $dsKeepCalls = $script:dsCalls
    $dsStartJob = {
        param($kind, $uri, $done, $state)
        $script:dsCalls += "$kind $uri"
        $script:hfJobs[$kind] = [pscustomobject]@{ Task = @{ IsCompleted = $false }; Done = $done; State = $state }
    }
    $dsFinish = {
        param($kind, $a)
        $job = $script:hfJobs[$kind]
        if ($job) { $script:hfJobs.Remove($kind); & $job.Done $a $job.State }
    }
    $dsEntry = { param($name) [pscustomobject]@{ id = $name; tags = @('modality:text') } }
    $dsKeepJob = ${function:Start-HfJob}; $dsKeepJobs = $script:hfJobs
    $dsKeepItems = $script:dItems; $dsKeepQueue = $script:dQueue; $dsKeepCache = $script:dCache; $dsKeepSlow = $script:dSlowUntil
    $dsKeepNames = $script:dByName
    $dsMissing = Get-MissingFunctions 'Add-DatasetEntries', 'Get-DatasetInfo', 'Receive-DatasetInfo', 'Reset-DatasetList'
    $dsLocal = @(); $dsFirst = ''; $dsPause = $false; $dsAfter = ''; $dsFinal = @(); $dsRetries = @(); $dsNext = ''
    try {
        ${function:Start-HfJob} = $dsStartJob
        $script:hfJobs = @{}; $script:dsCalls = @()
        $script:dCache = @{ 'd/gate' = $dsAnswers[0] }
        $script:dQueue = [System.Collections.Generic.Queue[object]]::new()
        $script:dSlowUntil = [datetime]::MinValue
        if (-not $dsMissing) {
            Reset-DatasetList
            Add-DatasetEntries @(
                @{ id = 'd/gate'; tags = @('modality:text'); gated = 'auto' }
                @{ id = 'd/locked'; tags = @('modality:text'); gated = 'manual' }
                @{ id = 'd/photo'; tags = @('modality:image') }
            )
            Update-HfJobs
            foreach ($dsItem in $script:dItems) {
                $dsLine = Get-DatasetRow $dsItem (Get-DatasetInfo $dsItem)
                $dsLocal += "$($dsLine.State)/$($dsLine.Sub)"
            }
        }
        Assert-Check (($dsLocal -join ',') -ceq 'needs your token/gated,needs your token/gated,not for training/images' -and $script:dsCalls.Count -eq 0) "gates beat cached columns and neither gated data nor images ask the viewer (C1-d, marks [$($dsLocal -join ', ')], calls [$($script:dsCalls)], missing [$dsMissing])"

        $dsInfoUri = "dinfo $($script:hfDataSite)/info?dataset="
        if (-not $dsMissing) {
            $script:hfJobs.Clear(); $script:dsCalls = @()
            Reset-DatasetList
            $dsTwo = @((& $dsEntry 'd/one'), (& $dsEntry 'd/two'))
            Add-DatasetEntries $dsTwo
            Update-HfJobs; Update-HfJobs
            $dsFirst = $script:dsCalls -join ','
        }
        Assert-Check ($dsFirst -ceq ($dsInfoUri + 'd/one')) "two ticks start just one viewer request while it is open (C1-e, calls [$dsFirst])"
        if (-not $dsMissing) {
            & $dsFinish 'dinfo' (& $ans $false 429 '')
            Update-HfJobs
            $dsWait = ($script:dSlowUntil - (Get-Date)).TotalSeconds
            $dsPause = $dsWait -gt 55 -and $dsWait -le 60 -and $script:dsCalls.Count -eq 1
            $script:dSlowUntil = [datetime]::MinValue
            Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPlain)
            Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPairs)
            Reset-DatasetList; Add-DatasetEntries $dsTwo; Update-HfJobs
            $dsAfter = ($script:dsCalls -replace '^.*dataset=', '') -join ','
        }
        Assert-Check ($dsPause -and $dsAfter -ceq 'd/one,d/two,d/one' -and $script:dCache['d/one'].Shape.Kind -eq 'pairs' -and $script:dCache['d/two'].Shape.Kind -eq 'text') "a 429 pauses the queue for a minute, then both answers are kept (C1-e, pause $dsPause, calls [$dsAfter])"

        # A final answer stays in the cache even on a new list.
        if (-not $dsMissing) {
            foreach ($dsCode in 501, 404, 401, 403, 200) {
                $script:dsCalls = @(); $script:hfJobs.Clear()
                $dsOne = & $dsEntry "d/c$dsCode"
                Reset-DatasetList; Add-DatasetEntries $dsOne; Update-HfJobs
                $dsBody = if ($dsCode -eq 200) { '{"dataset_info":{},"pending":[]}' } else { '{"error":"not available"}' }
                & $dsFinish 'dinfo' (& $ans ($dsCode -eq 200) $dsCode $dsBody)
                Reset-DatasetList; Add-DatasetEntries $dsOne; Update-HfJobs
                $dsItem = $script:dItems[0]
                $dsLine = Get-DatasetRow $dsItem (Get-DatasetInfo $dsItem)
                $dsFinal += "$dsCode $($script:dsCalls.Count) $($dsLine.State) $($dsLine.Sub)"
            }
        }
        $dsNoFiles = '1 not for training Hugging Face has no Parquet files for it.'
        $dsGate = '1 needs your token gated'
        Assert-Check (($dsFinal -join ',') -ceq "501 $dsNoFiles,404 $dsNoFiles,401 $dsGate,403 $dsGate,200 $dsNoFiles") "a viewer with no files or no access gives a final mark (C1-e, code, calls and row [$($dsFinal -join ', ')])"

        # Advance the time of the next try instead of waiting two minutes.
        if (-not $dsMissing) {
            foreach ($dsCode in 0, 503, 200) {
                $script:dsCalls = @(); $script:hfJobs.Clear()
                $dsOne = & $dsEntry "d/retry$dsCode"
                Reset-DatasetList; Add-DatasetEntries $dsOne
                $dsItem = $script:dItems[0]
                $dsWaits = 0
                foreach ($dsTry in 1..3) {
                    Update-HfJobs
                    & $dsFinish 'dinfo' (& $ans ($dsCode -eq 200) $dsCode '{"dataset_info":{},"pending":[{"config":"main"}]}')
                    Update-HfJobs
                    $dsInfo = Get-DatasetInfo $dsItem
                    $dsLine = Get-DatasetRow $dsItem $dsInfo
                    $dsWait = ($dsItem.RetryAt - (Get-Date)).TotalSeconds
                    if (-not $dsInfo -and $dsLine.State -eq '...' -and $dsWait -gt 115 -and $dsWait -le 120 -and $script:dsCalls.Count -eq $dsTry) { $dsWaits++ }
                    $dsItem.RetryAt = [datetime]::MinValue
                }
                Update-HfJobs
                $dsTries = $script:dsCalls.Count
                $dsEnd = -not $dsInfo -and -not $dsLine.State -and $dsLine.Sub -ceq 'Hugging Face did not answer for this dataset.'
                Reset-DatasetList; Add-DatasetEntries $dsOne; Update-HfJobs
                $dsRetries += "$dsCode/$dsWaits/$dsTries/$dsEnd/$($script:dsCalls.Count)"
                & $dsFinish 'dinfo' (& $ans $true 200 $dsPairs)
            }
        }
        Assert-Check (($dsRetries -join ',') -ceq '0/2/3/True/4,503/2/3/True/4,200/2/3/True/4') "network, server and pending answers wait two minutes and stop after three tries until a new list (C1-e, code/waits/tries/end/after reload [$($dsRetries -join ', ')])"
        if (-not $dsMissing) {
            $script:dsCalls = @(); $script:hfJobs.Clear()
            Reset-DatasetList; Add-DatasetEntries @((& $dsEntry 'd/slow'), (& $dsEntry 'd/next'))
            Update-HfJobs; & $dsFinish 'dinfo' (& $ans $false 503 '')
            Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPairs); Update-HfJobs
            $dsNext = ($script:dsCalls -replace '^.*dataset=', '') -join ','
        }
        Assert-Check ($dsNext -ceq 'd/slow,d/next') "another row can get its mark while one waits (C1-e, calls [$dsNext])"
    } finally {
        ${function:Start-HfJob} = $dsKeepJob; $script:hfJobs = $dsKeepJobs
        $script:dItems = $dsKeepItems; $script:dQueue = $dsKeepQueue; $script:dCache = $dsKeepCache; $script:dSlowUntil = $dsKeepSlow
        $script:dByName = $dsKeepNames
    }

    # Open the real page, but keep the list and viewer jobs on this computer.
    $dsKeepTab = $script:dTab; $dsKeepQuery = $script:dQuery; $dsKeepCursor = $script:dCursor; $dsKeepStatus = $script:dStatus
    $dsKeepText = $ui.DatasetsText.Text; $dsKeepModels = $ui.ModelsText.Text
    $dsClick = { param($button) if ($button) { $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)) } }
    $dsReadRows = {
        foreach ($b in $ui.DatasetsList.Children) {
            if ($b.Content -is [Windows.Controls.StackPanel]) {
                $top = $b.Content.Children[0].Children
                [pscustomobject]@{ Title = $top[1]; Mark = $top[0]; Note = $b.Content.Children[1] }
            }
            if ($b.Content -is [Windows.Controls.Grid]) {
                $cells = $b.Content.Children
                [pscustomobject]@{ Title = $cells[0]; Mark = $cells[1]; Note = $cells[2] }
            }
        }
    }
    $dsListText = @'
[
    {"id":"d/questions","tags":["modality:text","license:<Run>"],"downloads":1800000},
    {"id":"d/text","tags":["modality:text"],"downloads":3800000},
    {"id":"d/choose","tags":["modality:text"]},
    {"id":"d/gated","tags":["modality:text"],"gated":"auto"},
    {"id":"d/photo","tags":["modality:image","modality:text<Button>","license:<bad>"]},
    {"id":"d/<Button>","tags":["modality:text"]},
    {"id":"d/hidden","tags":["modality:text"],"private":true}
]
'@
    $dsPage = & $ans $true 200 $dsListText
    $dsPage.Link = '<https://example.invalid/a?cursor=abc%3D>; rel="next"'
    $dsStartText = ''; $dsPending = ''; $dsFiltered = ''; $dsStatus = ''; $dsMoreUri = ''; $dsTabStatus = ''
    $dsVisible = @(); $dsShown = @(); $dsUnsafe = @(); $dsAddresses = ''; $dsMoreNames = ''; $dsSearch = ''; $dsBadCalls = -1
    try {
        ${function:Start-HfJob} = $dsStartJob; $script:dsCalls = @(); $script:hfJobs = @{}
        $script:dCache = @{}; $script:dQueue = [System.Collections.Generic.Queue[object]]::new()
        $script:dSlowUntil = [datetime]::MinValue
        $ui.ModelsText.Text = 'Keep the Models status'
        Show-Page 'Server'
        $dsBefore = @($script:dsBootCalls) + @($script:dsCalls)
        Show-Page 'Datasets'
        $dsFirstCall = $script:dsCalls -join ','
        $dsStartText = $ui.DatasetsText.Text
        Show-Page 'Server'; Show-Page 'Datasets'
        Assert-Check ($dsBefore.Count -eq 0 -and $dsFirstCall -ceq "dlist $dsChatUri" -and $script:dsCalls.Count -eq 1) "only the first visit to Datasets asks for Chat (C1-g, before [$dsBefore], first [$dsFirstCall], calls $($script:dsCalls.Count))"
        $dsTabs = $ui.DatasetsTabs.Children.Content -join ','
        Assert-Check ($dsTabs -ceq 'Chat,Questions,Code,Most downloaded' -and $ui.DatasetsReadyChk.Content -ceq 'Ready only' -and $ui.DatasetsSearchBtn.Content -ceq 'Search' -and $dsStartText -ceq 'Asking Hugging Face...') "the Datasets page shows four tabs, search and the ready filter (C1-f, tabs [$dsTabs], status [$dsStartText])"

        if ($ui.DatasetsList) {
            & $dsFinish 'dlist' $dsPage
            $ui.DatasetsReadyChk.IsChecked = $true; & $dsClick $ui.DatasetsReadyChk
            $dsPending = "$(@(& $dsReadRows).Count) $($ui.DatasetsText.Text)"
            foreach ($dsBody in $dsPairs, $dsPlain, $dsMapping) {
                Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsBody)
            }
            Update-HfJobs
            $dsVisible = @(& $dsReadRows)
            $dsFiltered = $ui.DatasetsText.Text
            $ui.DatasetsReadyChk.IsChecked = $false; & $dsClick $ui.DatasetsReadyChk
            $dsShown = @(& $dsReadRows)
            $dsStatus = $ui.DatasetsText.Text
            foreach ($dsRow in $dsShown) {
                foreach ($dsPart in $dsRow.Title, $dsRow.Mark, $dsRow.Note) {
                    if ($dsPart -isnot [Windows.Controls.TextBlock] -or $dsPart.Text -match '[<>]') { $dsUnsafe += 'row' }
                }
            }
            $dsAddresses = $script:dsCalls -join ','
            $dsMore = $ui.DatasetsList.Children | Where-Object { $_.Content -eq 'More' }
            & $dsClick $dsMore
            $dsMoreUri = $script:dsCalls[-1]
            & $dsFinish 'dlist' (& $ans $true 200 '[{"id":"d/text"},{"id":"d/new"},{"id":"d/new"}]')
            $dsMoreNames = $script:dItems.Repo -join ','
        }
        Assert-Check ($dsPending -ceq '0 0 datasets in this list. 0 are ready for a training run.' -and ($dsVisible.Title.Text -join ',') -ceq 'd/questions,d/text' -and $dsFiltered -ceq '2 datasets in this list. 2 are ready for a training run.') "Ready only hides waiting and other rows and counts the rows shown (C1-f, pending [$dsPending], visible [$($dsVisible.Title.Text -join ',')], status [$dsFiltered])"
        $dsMarks = $dsShown.Mark.Text -join ','
        Assert-Check ($dsMarks -ceq 'ready,ready,needs mapping,needs your token,not for training' -and $dsShown[0].Note.Text -ceq "questions $dsDot $dsCount" -and $dsShown[2].Note.Text -ceq 'three text columns' -and $dsStatus -ceq '5 datasets in this list. 2 are ready for a training run.') "the list draws the two lines and counts all five marks (C1-f, marks [$dsMarks], status [$dsStatus])"
        Assert-Check (-not $dsUnsafe.Count -and $dsShown.Count -eq 5 -and -not $script:dItems[0].License -and $dsAddresses -ceq "dlist $dsChatUri,$($dsInfoUri)d/questions,$($dsInfoUri)d/text,$($dsInfoUri)d/choose") "names, tags and licences with markup stay out of the text and addresses (C1-h, unsafe [$dsUnsafe], calls [$dsAddresses])"
        Assert-Check ($dsMoreUri -ceq "dlist $dsChatUri&cursor=abc%3D" -and $dsMoreNames -ceq 'd/questions,d/text,d/choose,d/gated,d/photo,d/new' -and -not $script:dCursor) "More follows only the cursor and appends each new name once (C1-f, request [$dsMoreUri], rows [$dsMoreNames])"

        if ($ui.DatasetsList) {
            & $dsClick $ui.DatasetsTabs.Children[1]
            $dsTabStatus = "$($script:dTab)/$($script:dItems.Count)/$($ui.DatasetsList.Children.Count)/$($script:dsCalls[-1])"
            $dsOldJob = $script:hfJobs['dlist']
            $ui.DatasetsSearchBox.Text = ' two words '; & $dsClick $ui.DatasetsSearchBtn
            $dsSearch = $script:dsCalls[-1]
            if ($dsOldJob) { & $dsOldJob.Done $dsPage $dsOldJob.State }
            $dsBeforeBad = $script:dsCalls.Count
            $ui.DatasetsSearchBox.Text = 'bad&more'; & $dsClick $ui.DatasetsSearchBtn
            Open-DatasetsTab 'wrong'
            $dsBadCalls = $script:dsCalls.Count - $dsBeforeBad
        }
        Assert-Check ($dsTabStatus -ceq "Questions/0/0/dlist $($dsUris.Questions)" -and $dsSearch -ceq "dlist $($dsUris.Search)" -and $script:dTab -ceq 'Search' -and -not $script:dItems.Count -and $dsBadCalls -eq 0) "a new tab forgets old rows and late answers, and only a valid search asks (C1-f, tab [$dsTabStatus], search [$dsSearch], bad calls $dsBadCalls)"

        & $dsFinish 'dlist' (& $ans $false 404 '')
        $dsProblem = $ui.DatasetsText.Text
        $dsAccount = 'This dataset needs a Hugging Face account. Forge sends no account data, so it cannot read it.'
        $dsDenied = Get-HfProblem (& $ans $false 401 '') 'dataset'
        $dsForbidden = Get-HfProblem (& $ans $false 403 '') 'dataset'
        $dsOldWords = (Get-HfProblem (& $ans $false 401 '')) -ceq $dsAccount.Replace('dataset', 'model') -and (Get-HfProblem (& $ans $false 404 '')) -ceq 'Hugging Face does not have this model.'
        Assert-Check ($dsProblem -ceq 'Hugging Face does not have this dataset.' -and $ui.ModelsText.Text -ceq 'Keep the Models status' -and $dsAccount -ceq $dsDenied -and $dsAccount -ceq $dsForbidden -and $dsOldWords) "a missing or gated dataset has its own message and Models keeps its words (C1-i, list [$dsProblem], 401 [$dsDenied], 403 [$dsForbidden], old words $dsOldWords)"
        $dsErrors = @()
        foreach ($dsJobKind in 'dlist', 'dinfo') {
            $script:hfJobs[$dsJobKind] = @{ Task = @{ IsCompleted = $true; IsCanceled = $true }; Done = { param($a, $which) throw $which }; State = $dsJobKind }
            Update-HfJobs
            $dsErrors += $ui.DatasetsText.Text
        }
        Assert-Check (($dsErrors -join ',') -ceq 'Failed: dlist,Failed: dinfo' -and $ui.ModelsText.Text -ceq 'Keep the Models status') "a failed dataset job leaves the Models status alone (C1-i, dataset errors [$dsErrors], Models [$($ui.ModelsText.Text)])"

        # Use the page and its jobs for each new list. More keeps the cache, queue and open request.
        $dsReviewList = {
            param($json, $link = $dsPage.Link)
            $script:hfJobs.Clear(); $script:dsCalls = @(); $script:dCache = @{}
            $script:dSlowUntil = [datetime]::MinValue
            $ui.DatasetsReadyChk.IsChecked = $false
            Open-DatasetsTab 'Chat'
            $reply = & $ans $true 200 $json
            $reply.Link = $link
            & $dsFinish 'dlist' $reply
        }
        $dsReviewMore = {
            param($json, $link = '')
            & $dsClick ($ui.DatasetsList.Children | Where-Object { $_.Content -eq 'More' })
            $reply = & $ans $true 200 $json
            $reply.Link = $link
            & $dsFinish 'dlist' $reply
        }
        $dsInfoCalls = { ($script:dsCalls -clike 'dinfo *' -creplace '^dinfo .*/info\?dataset=', '') -join ',' }
        $dsPublic = '[{"id":"d/x","tags":["modality:text"],"gated":false,"downloads":42}]'
        $dsLocked = '[{"id":"d/x","gated":"manual"}]'
        $dsPrivate = '[{"id":"d/x","private":true}]'
        & $dsReviewList '[{"id":"d/first","tags":["modality:text"]},{"id":"d/x","tags":["modality:text"]},{"id":"d/photo","tags":["modality:image"]}]'
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPairs)
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPlain)
        $dsBeforeMore = $ui.DatasetsText.Text
        & $dsReviewMore '[{"id":"d/x","gated":"auto"},{"id":"d/x","gated":false}]'
        Update-HfJobs
        $dsAll = @(& $dsReadRows)
        $dsAfterMore = $ui.DatasetsText.Text
        $ui.DatasetsReadyChk.IsChecked = $true; & $dsClick $ui.DatasetsReadyChk
        $dsOnly = @(& $dsReadRows)
        $dsMoreOk = ($dsAll.Title.Text -join ',') -ceq 'd/first,d/x,d/photo' -and $dsAll[1].Mark.Text -ceq 'needs your token' -and $dsAll[1].Note.Text -ceq 'gated'
        $dsMoreOk = $dsMoreOk -and $dsBeforeMore -ceq '3 datasets in this list. 2 are ready for a training run.' -and $dsAfterMore -ceq '3 datasets in this list. 1 is ready for a training run.'
        $dsMoreOk = $dsMoreOk -and ($dsOnly.Title.Text -join ',') -ceq 'd/first' -and $ui.DatasetsText.Text -ceq '1 dataset in this list. 1 is ready for a training run.'
        $dsMoreNote = ([string]$dsAll[1].Note.Text).Replace([string]$dsDot, '[dot]')
        Assert-Check ($dsMoreOk -and $script:dCache['d/x'].Shape.Kind -ceq 'text' -and (& $dsInfoCalls) -ceq 'd/first,d/x') "a gate on More overrides saved columns in place (C1R-more, names [$($dsAll.Title.Text)], row [$($dsAll[1].Mark.Text)/$dsMoreNote], before [$dsBeforeMore], after [$dsAfterMore], filtered [$($dsOnly.Title.Text) $($ui.DatasetsText.Text)], calls [$(& $dsInfoCalls)])"

        # A gate belongs to this list. The next one can use a saved answer again.
        Open-DatasetsTab 'Questions'; & $dsFinish 'dlist' (& $ans $true 200 $dsPublic)
        Update-HfJobs
        $dsFresh = @(& $dsReadRows)
        Assert-Check ($dsFresh.Count -eq 1 -and $dsFresh[0].Title.Text -ceq 'd/x' -and $dsFresh[0].Mark.Text -ceq 'ready' -and (& $dsInfoCalls) -ceq 'd/first,d/x') "a fresh public list can use the saved answer (C1R-fresh, row [$($dsFresh.Title.Text) $($dsFresh.Mark.Text)], calls [$(& $dsInfoCalls)])"

        & $dsReviewList '[{"id":"d/x","tags":["modality:text"]},{"id":"d/x","gated":"manual"},{"id":"d/y","gated":true},{"id":"d/y","tags":["modality:text"],"gated":false}]'
        Update-HfJobs
        $dsSame = @(& $dsReadRows)
        Assert-Check (($dsSame.Title.Text -join ',') -ceq 'd/x,d/y' -and ($dsSame.Mark.Text -join ',') -ceq 'needs your token,needs your token' -and -not (& $dsInfoCalls)) "a gate wins in either order in one answer (C1R-same, names [$($dsSame.Title.Text)], marks [$($dsSame.Mark.Text)], calls [$(& $dsInfoCalls)])"

        & $dsReviewList $dsPublic
        & $dsReviewMore '[{"id":"d/x","gated":true},{"id":"d/next","tags":["modality:text"]}]'
        Update-HfJobs
        $dsQueued = @(& $dsReadRows)
        Assert-Check ($dsQueued[0].Mark.Text -ceq 'needs your token' -and (& $dsInfoCalls) -ceq 'd/next') "the viewer skips a queued name that became gated (C1R-queued, marks [$($dsQueued.Mark.Text)], calls [$(& $dsInfoCalls)])"

        & $dsReviewList $dsPublic
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $false 503 '')
        & $dsReviewMore $dsLocked
        $script:dItems[0].RetryAt = [datetime]::MinValue
        Update-HfJobs
        $dsWaiting = @(& $dsReadRows)
        Assert-Check ($dsWaiting[0].Mark.Text -ceq 'needs your token' -and (& $dsInfoCalls) -ceq 'd/x' -and $script:dItems[0].Failures -eq 1 -and -not $script:dQueue.Count) "a gate stops a waiting retry (C1R-wait, mark [$($dsWaiting.Mark.Text)], calls [$(& $dsInfoCalls)], failures $($script:dItems[0].Failures), queued $($script:dQueue.Count))"

        $dsLate = @()
        foreach ($dsCode in 200, 503, 429) {
            & $dsReviewList $dsPublic
            Update-HfJobs; & $dsReviewMore $dsLocked
            & $dsFinish 'dinfo' (& $ans ($dsCode -eq 200) $dsCode $dsPlain)
            Update-HfJobs
            $dsLateRow = @(& $dsReadRows)
            $dsLate += "$dsCode/$($dsLateRow.Mark.Text)/$(& $dsInfoCalls)/$($script:dCache.Count)/$($script:dItems[0].Failures)/$($script:dQueue.Count)/$($script:dSlowUntil -gt (Get-Date))"
        }
        $dsLateEnd = 'needs your token/d/x/0/0/0'
        Assert-Check (($dsLate -join ',') -ceq "200/$dsLateEnd/False,503/$dsLateEnd/False,429/$dsLateEnd/True") "a late reply cannot fill or retry a gated row and 429 still pauses other starts (C1R-late, code/mark/calls/cache/failures/queue/pause [$($dsLate -join ', ')])"

        & $dsReviewList $dsPublic
        & $dsReviewMore $dsPublic $dsPage.Link
        $dsQueueSize = $script:dQueue.Count
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPlain)
        & $dsReviewMore '[{"id":"d/x"}]'
        Update-HfJobs
        $dsKept = @(& $dsReadRows)
        Assert-Check ($dsQueueSize -eq 1 -and $dsKept.Count -eq 1 -and $dsKept[0].Mark.Text -ceq 'ready' -and $dsKept[0].Note.Text -ceq "plain text $dsDot 42 downloads" -and (& $dsInfoCalls) -ceq 'd/x') "a public repeat keeps one request and a bare name keeps the answer (C1R-public, queued $dsQueueSize, mark [$($dsKept.Mark.Text)], downloads $($script:dItems[0].Downloads), calls [$(& $dsInfoCalls)])"

        & $dsReviewList $dsPublic
        $dsWaitKept = @()
        foreach ($dsTry in 1..3) {
            Update-HfJobs; & $dsFinish 'dinfo' (& $ans $false 503 '')
            $dsUntil = $script:dItems[0].RetryAt
            & $dsReviewMore $dsPublic $dsPage.Link
            Update-HfJobs
            $dsWaitKept += "$($script:dItems[0].Failures)/$($script:dItems[0].RetryAt -eq $dsUntil)/$($script:dQueue.Count)"
            $script:dItems[0].RetryAt = [datetime]::MinValue
        }
        Update-HfJobs
        Assert-Check (($dsWaitKept -join ',') -ceq '1/True/1,2/True/1,3/True/0' -and (& $dsInfoCalls) -ceq 'd/x,d/x,d/x') "a public repeat keeps the wait and the three failure limit (C1R-limit, failures/same time/queue [$dsWaitKept], calls [$(& $dsInfoCalls)])"

        & $dsReviewList $dsPublic
        & $dsReviewMore $dsPrivate $dsPage.Link
        & $dsReviewMore $dsPublic
        Update-HfJobs
        $dsHidden = @(& $dsReadRows)
        Assert-Check (-not $dsHidden.Count -and -not $script:dItems.Count -and -not (& $dsInfoCalls)) "a private repeat hides the row for the rest of this list (C1R-private, names [$($dsHidden.Title.Text)], calls [$(& $dsInfoCalls)])"
        & $dsReviewList $dsPrivate
        & $dsReviewMore $dsPublic
        Update-HfJobs
        $dsPrivateFirst = "$($script:dItems.Count)/$(& $dsInfoCalls)"
        & $dsReviewList $dsPublic
        Update-HfJobs; & $dsReviewMore $dsPrivate
        & $dsFinish 'dinfo' (& $ans $true 200 $dsPlain)
        Update-HfJobs
        Assert-Check ($dsPrivateFirst -ceq '0/' -and -not @(& $dsReadRows).Count -and -not $script:dCache.Count -and -not $script:dQueue.Count -and (& $dsInfoCalls) -ceq 'd/x') "private names stay out in either order even with an open request (C1R-private-first, first rows/calls [$dsPrivateFirst], late rows $($script:dItems.Count), cache $($script:dCache.Count), queue $($script:dQueue.Count), calls [$(& $dsInfoCalls)])"

        # Read the same feature through the helper and through a raw viewer reply.
        $dsReviewInfo = {
            param($json)
            & $dsReviewList $dsPublic ''
            Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $json)
            Update-HfJobs
            $script:dCache['d/x']
        }
        $dsCheckFeature = {
            param($feature, [switch]$Chat)
            $fields = '"text":' + $feature
            if ($Chat) { $fields = '"messages":[{"role":{"_type":"Value","dtype":"string"},"content":' + $feature + '}]' }
            $json = '{"dataset_info":{"main":{"features":{' + $fields + '}}}}'
            $direct = Convert-DatasetInfo ($json | ConvertFrom-Json)
            $raw = & $dsReviewInfo $json
            foreach ($info in $direct, $raw) {
                "$($info.Columns.Type)/$($info.Columns.ItemFields -join '+')/$($info.Shape.Mark)/$($info.Shape.Kind)"
            }
        }
        $dsBadType = @(); $dsBadChat = @()
        foreach ($dsFeature in '{"_type":["Value"],"dtype":"string"}', '{"_type":["Other","Value"],"dtype":"string"}') {
            $dsBadType += & $dsCheckFeature $dsFeature
            $dsBadChat += & $dsCheckFeature $dsFeature -Chat
        }
        $dsNotText = 'other//NotForTraining/'
        $dsNotChat = 'list/role/NotForTraining/'
        Assert-Check (($dsBadType -join ',') -ceq ((@($dsNotText) * 4) -join ',')) "a list of type names cannot make text ready (C1R-list-type, helper and reply [$dsBadType])"
        Assert-Check (($dsBadChat -join ',') -ceq ((@($dsNotChat) * 4) -join ',')) "a list of type names cannot supply chat content (C1R-list-item, helper and reply [$dsBadChat])"

        $dsWrongType = @()
        foreach ($dsFeature in '{"_type":1,"dtype":"string"}', '{"_type":"Value","dtype":1}', '{"_type":"Value","dtype":["string"]}', '{"_type":"Value","dtype":[0,"large_string"]}', '{"_type":"value","dtype":"string"}', '{"_type":"Value","dtype":"String"}') {
            $dsResult = @(& $dsCheckFeature $dsFeature) + @(& $dsCheckFeature $dsFeature -Chat)
            if (($dsResult -join ',') -cne "$dsNotText,$dsNotText,$dsNotChat,$dsNotChat") { $dsWrongType += "$dsFeature [$dsResult]" }
        }
        Assert-Check (-not $dsWrongType.Count) "type and dtype must be strings with the right case in text and chat (C1R-dtype, errors [$dsWrongType])"
        $dsKeyCase = @(& $dsCheckFeature '{"_Type":"Value","dtype":"string"}') + @(& $dsCheckFeature '{"_type":"Value","Dtype":"string"}')
        Assert-Check (($dsKeyCase -join ',') -ceq ((@($dsNotText) * 4) -join ',')) "the names of the two type fields are exact (C1R-key-case, helper and reply [$dsKeyCase])"
        $dsGoodTypes = @(& $dsCheckFeature '{"_type":"Value","dtype":"string"}') + @(& $dsCheckFeature '{"_type":"Value","dtype":"large_string"}')
        Assert-Check (($dsGoodTypes -join ',') -ceq ((@('string//Ready/text') * 4) -join ',')) "both scalar string types give ready text (C1R-good-types, helper and reply [$dsGoodTypes])"

        $dsCase = & $dsReviewInfo '{"dataset_info":{"main":{"features":{"text":{"_type":"Value","dtype":"string"},"Text":{"_type":"Value","dtype":"int64"}}}}}'
        $dsCaseNames = ($dsCase.Columns | ForEach-Object { "$($_.Name)=$($_.Type)" }) -join ','
        $dsCaseRow = @(& $dsReadRows)
        $dsCaseOk = $dsCaseNames -ceq 'text=string,Text=other' -and $dsCase.Shape.Mark -eq 'Ready' -and $dsCase.Shape.Kind -ceq 'text' -and $dsCaseRow[0].Mark.Text -ceq 'ready'
        Assert-Check ($dsCaseOk -and (& $dsInfoCalls) -ceq 'd/x' -and -not $script:dItems[0].Failures -and -not $script:dQueue.Count) "one viewer reply keeps text and Text apart (C1R-json-names, columns [$dsCaseNames], row [$($dsCaseRow.Mark.Text)/$($dsCase.Shape.Kind)], calls [$(& $dsInfoCalls)], failures $($script:dItems[0].Failures), queue $($script:dQueue.Count))"
        $dsReverse = & $dsReviewInfo '{"dataset_info":{"main":{"features":{"Text":{"_type":"Value","dtype":"string"},"text":{"_type":"Value","dtype":"int64"}}}}}'
        Assert-Check (($dsReverse.Columns.Name -join ',') -ceq 'Text,text' -and $dsReverse.Shape.Mark -eq 'NotForTraining') "only the exact column name text qualifies (C1R-column-case, names [$($dsReverse.Columns.Name)], mark [$($dsReverse.Shape.Mark)])"

        $dsNamesInfo = & $dsReviewInfo '{"dataset_info":{"Default":{"features":{}},"default":{"features":{"Count":{},"Keys":{},"":{},"messages":[{"role":{"_type":"Value","dtype":"string"},"Role":{"_type":"Value","dtype":"large_string"},"content":{"_type":"Value","dtype":"string"}}]},"splits":{"train":{"num_examples":4},"Train":{"num_examples":3},"Count":{"num_examples":2},"Keys":{"num_examples":1}}}}}'
        $dsNameList = $dsNamesInfo.Columns.Name -join ','
        $dsParts = ($dsNamesInfo.Columns | Where-Object { $_.Name -ceq 'messages' }).ItemFields -join ','
        $dsSplitList = ($dsNamesInfo.Splits | ForEach-Object { "$($_.Name)=$($_.Rows)" }) -join ','
        $dsNamesOk = $dsNamesInfo.Config -ceq 'default' -and $dsNamesInfo.Shape.Kind -ceq 'chat' -and $dsNameList -ceq 'Count,Keys,,messages' -and $dsParts -ceq 'role,Role,content'
        Assert-Check ($dsNamesOk -and $dsSplitList -ceq 'train=4,Train=3,Count=2,Keys=1') "the exact default keeps column, item and split names in order (C1R-map-names, config [$($dsNamesInfo.Config)], kind [$($dsNamesInfo.Shape.Kind)], columns [$dsNameList], fields [$dsParts], splits [$dsSplitList])"
        $dsFirstMap = & $dsReviewInfo '{"dataset_info":{"Keys":{"features":{"":{"_type":"Value","dtype":"string"},"left":{"_type":"Value","dtype":"string"},"right":{"_type":"Value","dtype":"string"}}},"keys":{},"Count":{}}}'
        $dsFirstRow = @(& $dsReadRows)
        Assert-Check ($dsFirstMap.Config -ceq 'Keys' -and ($dsFirstMap.Columns.Name -join ',') -ceq ',left,right' -and $dsFirstRow[0].Note.Text -ceq 'two text columns') "the first config wins and an empty name adds no usable column (C1R-first-map, config [$($dsFirstMap.Config)], names [$($dsFirstMap.Columns.Name -join ',')], note [$($dsFirstRow.Note.Text)])"

        $dsPendingMaps = @()
        foreach ($dsMap in '{}', '[]') {
            $dsPendingInfo = & $dsReviewInfo ('{"dataset_info":' + $dsMap + ',"pending":[{"config":"main"}]}')
            $dsPendingRow = @(& $dsReadRows)
            $dsSeconds = ($script:dItems[0].RetryAt - (Get-Date)).TotalSeconds
            $dsPendingMaps += "$dsMap/$($dsPendingInfo.Config)/$($dsPendingRow.Mark.Text)/$($script:dCache.Count)/$($script:dItems[0].Failures)/$($script:dQueue.Count)/$($dsSeconds -gt 115 -and $dsSeconds -le 120)/$(& $dsInfoCalls)"
        }
        Assert-Check (($dsPendingMaps -join ',') -ceq '{}//.../0/1/1/True/d/x,[]//.../0/1/1/True/d/x') "pending without a config waits two minutes with no final mark (C1R-pending, map/config/mark/cache/failures/queue/wait/calls [$dsPendingMaps])"
        $dsEmptyInfo = & $dsReviewInfo '{"dataset_info":[],"pending":[]}'
        Assert-Check (-not $dsEmptyInfo.Config -and $dsEmptyInfo.Shape.Why -ceq 'Hugging Face has no Parquet files for it.' -and -not $script:dQueue.Count) "an empty config list without pending means no files (C1R-empty-info, config [$($dsEmptyInfo.Config)], reason [$($dsEmptyInfo.Shape.Why)], queue $($script:dQueue.Count))"
        $dsEmptyFields = & $dsReviewInfo '{"dataset_info":{"main":{"features":[],"splits":[]}}}'
        Assert-Check ($dsEmptyFields.Config -ceq 'main' -and $dsEmptyFields.Shape.Mark -eq 'NotForTraining' -and -not $dsEmptyFields.Columns.Count -and -not $dsEmptyFields.Splits.Count) "empty arrays cannot supply field or split names (C1R-empty-fields, columns [$($dsEmptyFields.Columns.Name)], splits [$($dsEmptyFields.Splits.Name)], mark [$($dsEmptyFields.Shape.Mark)])"
        $dsOneItem = & $dsReviewInfo $dsConversations
        $dsSequence = & $dsReviewInfo $dsOther
        Assert-Check ($dsOneItem.Shape.Kind -ceq 'chat' -and ($dsOneItem.Columns.ItemFields -join ',') -ceq 'from,value' -and ($dsSequence.Columns.Type -join ',') -ceq 'other,other,other,other,other') "a chat item needs one object and a Sequence stays other in a reply (C1R-chat, fields [$($dsOneItem.Columns.ItemFields)], others [$($dsSequence.Columns.Type)])"

        # Inspect the actual control tree, apart from the reader used by the other checks.
        $dsLongName = ('a' * 96) + '/' + ('b' * 96)
        & $dsReviewList ('[{"id":"' + $dsLongName + '","tags":["modality:text"],"downloads":42},{"id":"d/map","tags":["modality:text"]},{"id":"d/lock","gated":"auto"},{"id":"d/photo","tags":["modality:image"]}]') ''
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPlain)
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsMapping)
        $dsButton = $ui.DatasetsList.Children[0]
        $dsTree = $dsButton.Content
        $dsPositions = @(); $dsContentOk = $false; $dsWrapOk = $false
        $dsLayout = "$($dsTree.GetType().Name) with $($dsTree.Children.Count) children"
        if ($dsTree -is [Windows.Controls.Grid] -and $dsTree.Children.Count -eq 3) {
            foreach ($dsCell in $dsTree.Children) {
                $dsPositions += "$([Windows.Controls.Grid]::GetRow($dsCell))/$([Windows.Controls.Grid]::GetColumn($dsCell))/$([Windows.Controls.Grid]::GetColumnSpan($dsCell))"
            }
            $dsNameBlock, $dsMarkBlock, $dsNoteBlock = $dsTree.Children
            $dsContentOk = $dsTree.RowDefinitions.Count -eq 2 -and $dsTree.ColumnDefinitions.Count -eq 2 -and $dsNameBlock.Text -ceq $dsLongName
            $dsContentOk = $dsContentOk -and $dsMarkBlock.Text -ceq 'ready' -and $dsNoteBlock.Text -ceq "plain text $dsDot 42 downloads"
            $dsTree.Measure([Windows.Size]::new(240, [double]::PositiveInfinity))
            $dsWrapOk = $dsNameBlock.TextWrapping -eq 'Wrap' -and $dsNameBlock.TextTrimming -eq 'None' -and $dsNameBlock.DesiredSize.Height -gt 2 * $dsNameBlock.FontSize
            $dsLayout += ", name length $($dsNameBlock.Text.Length), wrap $($dsNameBlock.TextWrapping), trim $($dsNameBlock.TextTrimming), mark [$($dsMarkBlock.Text)]"
        } elseif ($dsTree -is [Windows.Controls.StackPanel]) {
            $dsTop = $dsTree.Children[0].Children
            $dsLayout += ", top mark [$($dsTop[0].Text)], name length $($dsTop[1].Text.Length), wrap $($dsTop[1].TextWrapping)"
        }
        Assert-Check (($dsPositions -join ',') -ceq '0/0/2,1/0/1,1/1/1' -and $dsContentOk -and $dsWrapOk) "the full name wraps above the mark and its note (C1R-board, $dsLayout, row/column/span [$dsPositions], content $dsContentOk, wrapped $dsWrapOk)"
        $dsColors = (@(& $dsReadRows) | ForEach-Object { "$($_.Mark.Text)=$($_.Mark.Foreground.Color)" }) -join ','
        Assert-Check ($dsColors -ceq 'ready=#FF5FD39A,needs mapping=#FFF2C14E,needs your token=#FFF2C14E,not for training=#FFA3A9B5' -and $dsButton.Style -eq $win.FindResource('Row') -and -not $dsButton.IsHitTestVisible -and -not $dsButton.Focusable) "the list keeps the row style and mark colors with no selection (C1R-colors, marks [$dsColors], focus $($dsButton.Focusable), clicks $($dsButton.IsHitTestVisible))"

        # Fail before the job has a task. Move each wait back to test the next start.
        & $dsReviewList $dsPublic
        $dsStarts = [System.Collections.Generic.List[datetime]]::new()
        $dsAttempts = @(); $dsEscaped = 0; $dsListThrew = $false
        try {
            ${function:Start-HfJob} = {
                param($kind, $uri, $done, $state)
                $script:dsCalls += "$kind $uri"
                if ($kind -eq 'dinfo') { $dsStarts.Add((Get-Date)) }
                throw 'Keep this remote text off the page.'
            }
            foreach ($dsTry in 1..3) {
                $dsTick = Get-Date
                try { Update-HfJobs } catch { $dsEscaped++ }
                $dsEndTick = Get-Date
                $dsItem = $script:dItems[0]
                $dsTimed = $dsStarts.Count -eq $dsTry -and $dsStarts[-1] -ge $dsTick -and $dsStarts[-1] -le $dsEndTick
                $dsWaitSet = $dsTimed -and $dsItem.RetryAt -ge $dsStarts[-1].AddMinutes(2) -and $dsItem.RetryAt -le $dsEndTick.AddMinutes(2)
                try { Update-HfJobs } catch { $dsEscaped++ }
                $dsAttempts += "$($dsStarts.Count)/$dsTimed/$($dsItem.Failures)/$dsWaitSet/$($script:dQueue.Count)"
                $dsItem.RetryAt = [datetime]::MinValue
            }
            try { Update-HfJobs } catch { $dsEscaped++ }
            $dsStopped = @(& $dsReadRows)
            $dsStopOk = $dsStopped.Count -eq 1 -and $dsStopped[0].Mark.Text -ceq '' -and $dsStopped[0].Note.Text -ceq 'Hugging Face did not answer for this dataset.'
            $dsTryOk = ($dsAttempts -join ',') -ceq '1/True/1/True/1,2/True/2/True/1,3/True/3/False/0' -and -not $dsEscaped -and -not $script:hfJobs.Count
            Assert-Check ($dsTryOk -and $dsStopOk -and (& $dsInfoCalls) -ceq 'd/x,d/x,d/x' -and $ui.ModelsText.Text -ceq 'Keep the Models status') "a viewer start failure waits twice and ends on the row (C1R-dispatch, starts/on tick/failures/wait/queue [$dsAttempts], calls [$(& $dsInfoCalls)], escaped $dsEscaped, jobs $($script:hfJobs.Count), row [$($dsStopped.Mark.Text)/$($dsStopped.Note.Text)], Models [$($ui.ModelsText.Text)])"

            try { Open-DatasetsTab 'Questions' } catch { $dsListThrew = $true }
            $dsListError = $ui.DatasetsText.Text
            $dsListOk = -not $dsListThrew -and -not $script:hfJobs.Count -and -not $ui.DatasetsList.Children.Count -and $script:dsCalls[-1] -ceq "dlist $($dsUris.Questions)"
            Assert-Check ($dsListOk -and $dsListError -ceq 'Forge could not ask Hugging Face for datasets. Try again.' -and $ui.ModelsText.Text -ceq 'Keep the Models status') "a list start failure ends the wait in plain words (C1R-list-start, escaped $dsListThrew, status [$dsListError], children $($ui.DatasetsList.Children.Count), jobs $($script:hfJobs.Count), Models [$($ui.ModelsText.Text)])"
        } finally {
            ${function:Start-HfJob} = $dsStartJob
        }

        # A bad cursor cannot start More. A second visit keeps a populated list.
        $dsBadChatUri = Get-DatasetListUri 'Chat' '' 'bad&more'
        & $dsReviewList $dsPublic '<https://example.invalid/a?cursor=bad#part>; rel="next"'
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPlain)
        $dsMoreCount = @($ui.DatasetsList.Children | Where-Object { $_.Content -eq 'More' }).Count
        Assert-Check ($dsBadChatUri -ceq $dsChatUri -and -not $script:dCursor -and -not $dsMoreCount) "Chat drops a bad cursor and a fragment gives no More (C1R-cursor, address [$dsBadChatUri], cursor [$($script:dCursor)], buttons $dsMoreCount)"
        $dsPopulated = @(& $dsReadRows)
        Show-Page 'Server'; Show-Page 'Datasets'; Update-HfJobs
        $dsAgain = @(& $dsReadRows)
        $dsSameRow = $dsPopulated.Count -eq 1 -and $dsAgain.Count -eq 1 -and $dsAgain[0].Title.Text -ceq 'd/x' -and $dsAgain[0].Mark.Text -ceq 'ready' -and $dsAgain[0].Note.Text -ceq $dsPopulated[0].Note.Text
        Assert-Check ($dsSameRow -and $script:dTab -ceq 'Chat' -and ($script:dsCalls -join ',') -ceq "dlist $dsChatUri,$($dsInfoUri)d/x") "a return to a populated Chat keeps its rows and makes no new request (C1R-return, names [$($dsAgain.Title.Text)], marks [$($dsAgain.Mark.Text)], calls [$($script:dsCalls)])"

        # A tab change keeps the old viewer job open until its reply arrives.
        & $dsReviewList $dsPublic
        Update-HfJobs
        $dsOldRow = $script:hfJobs['dinfo'].State
        Open-DatasetsTab 'Questions'
        & $dsFinish 'dlist' (& $ans $true 200 '[{"id":"d/y","tags":["modality:text"]}]')
        Update-HfJobs
        $dsHeld = "$(& $dsInfoCalls)/$($script:hfJobs['dinfo'].State.Repo)/$($script:dQueue.Count)"
        & $dsFinish 'dinfo' (& $ans $false 503 '')
        $dsOldRow.RetryAt = [datetime]::MinValue
        Update-HfJobs
        $dsNextJob = $script:hfJobs['dinfo'].State.Repo
        & $dsFinish 'dinfo' (& $ans $true 200 $dsPairs)
        Update-HfJobs
        $dsNewRows = @(& $dsReadRows)
        $dsTabOk = $dsHeld -ceq 'd/x/d/x/1' -and $dsNextJob -ceq 'd/y' -and (& $dsInfoCalls) -ceq 'd/x,d/y' -and -not $script:dQueue.Count -and -not $script:hfJobs.Count
        Assert-Check ($dsTabOk -and ($dsNewRows.Title.Text -join ',') -ceq 'd/y' -and $dsNewRows[0].Mark.Text -ceq 'ready') "only the new tab asks after a late viewer failure (C1R-switch, calls/open/queued [$dsHeld], next [$dsNextJob], calls [$(& $dsInfoCalls)], rows [$($dsNewRows.Title.Text) $($dsNewRows.Mark.Text)], queue $($script:dQueue.Count))"
        & $dsReviewList $dsPublic
        Update-HfJobs; Open-DatasetsTab 'Questions'
        & $dsFinish 'dlist' (& $ans $true 200 $dsLocked)
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsPlain)
        Update-HfJobs
        $dsNewGate = @(& $dsReadRows)
        Assert-Check ($dsNewGate.Count -eq 1 -and $dsNewGate[0].Mark.Text -ceq 'needs your token' -and $dsNewGate[0].Note.Text -ceq 'gated' -and (& $dsInfoCalls) -ceq 'd/x' -and -not $script:dCache.Count) "a late success cannot undo a gate on the next tab (C1R-switch-gate, mark [$($dsNewGate.Mark.Text)], note [$($dsNewGate.Note.Text)], calls [$(& $dsInfoCalls)], cache $($script:dCache.Count))"

        & $dsReviewList $dsPublic
        $dsDelays = @()
        foreach ($dsCode in 429, 503, 200, 0) {
            Update-HfJobs
            $dsTick = Get-Date
            & $dsFinish 'dinfo' (& $ans ($dsCode -eq 200) $dsCode '{"dataset_info":{},"pending":[{"config":"main"}]}')
            Update-HfJobs
            $dsItem = $script:dItems[0]
            $dsRetry = if ($dsCode -eq 429) { $script:dSlowUntil } else { $dsItem.RetryAt }
            $dsDelay = 0
            foreach ($dsSec in 60, 120) {
                if ($dsRetry -ge $dsTick.AddSeconds($dsSec) -and $dsRetry -le (Get-Date).AddSeconds($dsSec)) { $dsDelay = $dsSec }
            }
            $dsDelays += "$dsCode/$($dsItem.Failures)/$dsDelay/$($script:dQueue.Count)/$($script:hfJobs.Count)"
            $script:dSlowUntil = [datetime]::MinValue; $dsItem.RetryAt = [datetime]::MinValue
        }
        Update-HfJobs
        $dsEndRow = @(& $dsReadRows)
        $dsBeforeReload = & $dsInfoCalls
        Open-DatasetsTab 'Chat'; & $dsFinish 'dlist' (& $ans $true 200 $dsPublic)
        Update-HfJobs
        $dsLimitOk = ($dsDelays -join ',') -ceq '429/0/60/1/0,503/1/120/1/0,200/2/120/1/0,0/3/0/0/0' -and $dsEndRow[0].Note.Text -ceq 'Hugging Face did not answer for this dataset.'
        Assert-Check ($dsLimitOk -and $dsBeforeReload -ceq 'd/x,d/x,d/x,d/x' -and (& $dsInfoCalls) -ceq 'd/x,d/x,d/x,d/x,d/x') "a 429 costs no try before a 503, pending and a network failure (C1R-delays, code/failures/seconds/queue/jobs [$dsDelays], before reload [$dsBeforeReload], after [$(& $dsInfoCalls)])"

        $dsReasons = @()
        foreach ($dsCode in 501, 404, 200) {
            & $dsReviewList '[{"id":"d/mixed","tags":["modality:text","modality:tabular"]}]'
            Update-HfJobs; & $dsFinish 'dinfo' (& $ans ($dsCode -eq 200) $dsCode '{"dataset_info":{},"pending":[]}')
            Update-HfJobs
            $dsMixed = @(& $dsReadRows)
            $dsReasons += "$($dsMixed[0].Mark.Text)/$($dsMixed[0].Note.Text)"
        }
        $dsNoParquet = 'not for training/Hugging Face has no Parquet files for it.'
        Assert-Check (($dsReasons -join ',') -ceq ((@($dsNoParquet) * 3) -join ',')) "a text dataset with another modality shows why the files are missing (C1R-parquet, 501, 404 and no config [$($dsReasons -join ', ')])"
        & $dsReviewList '[{"id":"d/mixed","tags":["modality:text","modality:audio"]},{"id":"d/i","tags":["modality:image"]},{"id":"d/a","tags":["modality:audio"]},{"id":"d/v","tags":["modality:video"]},{"id":"d/t","tags":["modality:tabular"]}]'
        Update-HfJobs; & $dsFinish 'dinfo' (& $ans $true 200 $dsOther)
        Update-HfJobs
        $dsKindsShown = @(& $dsReadRows)
        Assert-Check (($dsKindsShown.Note.Text -join ',') -ceq 'audio,images,audio,video,tables' -and (& $dsInfoCalls) -ceq 'd/mixed') "unknown columns and rows without text keep their own labels (C1R-modality, notes [$($dsKindsShown.Note.Text)], calls [$(& $dsInfoCalls)])"
    } finally {
        ${function:Start-HfJob} = $dsKeepJob; $script:hfJobs = $dsKeepJobs
        $script:dItems = $dsKeepItems; $script:dQueue = $dsKeepQueue; $script:dCache = $dsKeepCache; $script:dSlowUntil = $dsKeepSlow
        $script:dTab = $dsKeepTab; $script:dQuery = $dsKeepQuery; $script:dCursor = $dsKeepCursor; $script:dStatus = $dsKeepStatus
        $script:dByName = $dsKeepNames
        $script:dsCalls = $dsKeepCalls
        $ui.DatasetsText.Text = $dsKeepText; $ui.ModelsText.Text = $dsKeepModels
        if ($ui.DatasetsList) {
            $ui.DatasetsList.Children.Clear(); $ui.DatasetsTabs.Children.Clear()
            $ui.DatasetsSearchBox.Text = ''; $ui.DatasetsReadyChk.IsChecked = $false; $ui.DatasetsTitle.Text = ''
        }
        Show-Page 'Server'
    }

    # Keep both sites local. A reader must not start a job or change the list.
    function Invoke-WithDatasetSample([string]$part, [scriptblock]$body) {
        $site = $script:hfSite; $viewer = $script:hfDataSite
        $start = ${function:Start-HfJob}; $jobs = $script:hfJobs; $calls = $script:dsCalls
        $items = $script:dItems; $names = $script:dByName; $cache = $script:dCache
        $queue = $script:dQueue; $pause = $script:dSlowUntil
        try {
            $script:hfSite = 'http://127.0.0.1:9'; $script:hfDataSite = 'http://127.0.0.1:9'
            ${function:Start-HfJob} = $dsStartJob; $script:hfJobs = @{}; $script:dsCalls = @()
            $script:dItems = @(); $script:dByName = @{}; $script:dCache = @{}
            $script:dQueue = [System.Collections.Generic.Queue[object]]::new()
            $script:dSlowUntil = [datetime]::MinValue
            & $body
            Assert-Check (-not $script:dsCalls.Count -and -not $script:hfJobs.Count -and -not $script:dQueue.Count) "the $part checks start no request (C2a-$part-local)"
        } catch {
            Assert-Check $false "the $part checks finish without an error (C2a-$part, line $($_.InvocationInfo.ScriptLineNumber), $($_.Exception.GetType().Name))"
        } finally {
            $script:hfSite = $site; $script:hfDataSite = $viewer
            ${function:Start-HfJob} = $start; $script:hfJobs = $jobs; $script:dsCalls = $calls
            $script:dItems = $items; $script:dByName = $names; $script:dCache = $cache
            $script:dQueue = $queue; $script:dSlowUntil = $pause
        }
    }

    Invoke-WithDatasetSample 'files' {
        $item = Select-DatasetList @{ id = 'd/sample'; tags = @('modality:text') }
        $readInfo = { param($json) Convert-DatasetInfo ($json | ConvertFrom-Json -AsHashtable -NoEnumerate) }
        $info = & $readInfo @'
{"dataset_info":{"main":{"features":{"question":{"_type":"Value","dtype":"string"},"answer":{"_type":"Value","dtype":"string"}},
"splits":{"train":{"num_examples":7473,"num_bytes":3990538},"test":{"num_examples":1319,"num_bytes":719293}}},"socratic":{}}}
'@
        $other = & $readInfo '{"dataset_info":{"Default":{},"default":{"splits":{"test":{},"Train":{},"train":{}}}}}'
        $first = & $readInfo '{"dataset_info":{"x #&\u00e9":{"splits":{"a &b#\u00e9":{},"Train":{}}},"y":{}}}'
        Assert-Check ($info.Config -ceq 'main' -and $other.Config -ceq 'default' -and ($other.Splits.Name -join ',') -ceq 'test,Train,train') 'the viewer keeps the config and split order from info (C2a-order)'
        Assert-Check ($other.PreviewSplit -ceq 'train' -and $first.PreviewSplit -ceq "a &b#$([char]233)") "a preview uses train or the first split (C2a-split, train [$($other.PreviewSplit)], first length [$($first.PreviewSplit.Length)])"

        $missing = Get-MissingFunctions 'Get-DatasetParquetUri', 'Get-DatasetPreviewUri', 'Convert-DatasetParquet'
        $fileUri = ''; $rowUri = ''; $badUri = -1
        if (-not $missing) {
            $fileUri = Get-DatasetParquetUri $item $first
            $rowUri = Get-DatasetPreviewUri $item $first
            $badUri = 0
            foreach ($name in '', '../data', 'd/a?x', "d/a`n", 'd/name#', 'd/b&c', 'd/x/y', @('d/name')) {
                $bad = @{ Repo = $name; HasText = $true }
                if ((Get-DatasetParquetUri $bad $info) -or (Get-DatasetPreviewUri $bad $info)) { $badUri++ }
            }
            foreach ($key in 'Gated', 'Private', 'HasText') {
                $bad = @{ Repo = $item.Repo; HasText = $true }; $bad[$key] = $key -ne 'HasText'
                if ((Get-DatasetParquetUri $bad $info) -or (Get-DatasetPreviewUri $bad $info)) { $badUri++ }
            }
            foreach ($json in '{}', '{"":{"splits":{"train":{}}}}', '{"a":{"splits":{}}}', '{"b":{"splits":{" ":{},"":{}}}}') {
                $bad = & $readInfo ('{"dataset_info":' + $json + '}')
                if ((Get-DatasetParquetUri $item $bad) -or (Get-DatasetPreviewUri $item $bad)) { $badUri++ }
            }
        }
        Assert-Check ($fileUri -ceq 'http://127.0.0.1:9/parquet?dataset=d%2Fsample' -and $rowUri -ceq 'http://127.0.0.1:9/first-rows?dataset=d%2Fsample&config=x%20%23%26%C3%A9&split=a%20%26b%23%C3%A9') "both viewer addresses escape each value (C2a-uris, missing [$missing])"
        Assert-Check ($badUri -eq 0) "no address without access, a checked name, a config and a split (C2a-no-uri, bad [$badUri])"

        $files = @'
{"parquet_files":[
{"dataset":"d/sample","config":"main","split":"test","filename":"0.parquet","size":419088},
{"dataset":"d/sample","config":"main","split":"train","filename":"0.parquet","size":2306545,"url":"https://example.invalid/unused"},
{"dataset":"d/sample","config":"socratic","split":"train","filename":"1.parquet","size":2677259},
{"dataset":"d/sample","config":"socratic","split":"test","filename":"1.parquet","size":486995}],
"pending":[],"failed":[],"partial":false}
'@
        $one = & $readInfo '{"dataset_info":{"main":{"splits":{"train":{"num_examples":4}}}}}'
        $entry = '{"dataset":"d/sample","config":"main","split":"train","filename":"a.parquet","size":7}'
        $wrap = { param($entries) '{"parquet_files":[' + $entries + '],"pending":[],"failed":[],"partial":false}' }
        $parse = { param($json) if (-not $missing) { Convert-DatasetParquet (& $ans $true 200 $json) $item $one } }
        $result = if (-not $missing) { Convert-DatasetParquet (& $ans $true 200 $files) $item $info }
        $sizes = ($result.Splits | ForEach-Object { "$($_.Name)=$($_.Rows)/$($_.Bytes)" }) -join ','
        Assert-Check ($sizes -ceq 'train=7473/2306545,test=1319/419088' -and $result.Shape.Kind -ceq 'pairs' -and $result.Config -ceq 'main' -and $result.PreviewSplit -ceq 'train' -and ($result | ConvertTo-Json -Depth 8) -notmatch 'unused|url') "each split counts only its own Parquet files (C2a-size, rows and bytes [$sizes])"
        $second = $entry.Replace('a.parquet', 'A.parquet')
        $third = $entry.Replace('a.parquet', 'a #&\u00e9.parquet').Replace(':7', ':9')
        $parts = & $parse (& $wrap "$entry,$second,$entry,$third")
        $partList = ($parts.Splits.Files | ForEach-Object { "$($_.Name)=$($_.Bytes)" }) -join ','
        Assert-Check ($parts.Splits.Bytes -eq 23 -and $partList -ceq "a.parquet=7,A.parquet=7,a #&$([char]233).parquet=9") "equal lengths count by exact name and a duplicate counts once (C2a-parts, bytes [$($parts.Splits.Bytes)])"
        $none = & $parse (& $wrap '')
        $elsewhere = & $parse (& $wrap $entry.Replace('"main"', '"Main"'))
        Assert-Check ($none.NoParquet -and $elsewhere.NoParquet -and $none.Shape.Why -ceq 'Hugging Face has no Parquet files for it.' -and $elsewhere.Shape.Mark -eq 'NotForTraining') 'only a complete answer can confirm no files for this config (C2a-none)'

        $envelope = & $wrap $entry
        $invalid = @('', '{', '{}', '[]', 'null', '{"parquet_files":[]}', $envelope.Replace('false','true'),
            $envelope.Replace('false','"false"'), $envelope.Replace('false','null'), $envelope.Replace('false','false,"partial":true'),
            $envelope.Replace('false','false,"partial":false'), $envelope.Replace(',"partial":false',''),
            $envelope.Replace('"pending":[],',''), $envelope.Replace('"failed":[],',''),
            $envelope.Replace('"pending":[]','"pending":[{}]'), $envelope.Replace('"failed":[]','"failed":[{}]'),
            $envelope.Replace('[]','{}'), $envelope.Replace('[]','null'), $envelope.Replace("[$entry]",'{}'),
            $envelope.Replace("[$entry]",'null'), $envelope.Replace($entry,'null'), $envelope.Replace($entry,'[]'))
        $wrong = @($entry.Replace('d/sample','D/sample'), $entry.Replace('"dataset":"d/sample",',''),
            $entry.Replace('"main"','["main"]'), $entry.Replace('"train"','"Train"'), $entry.Replace('"train"','""'),
            $entry.Replace('"a.parquet"','["a.parquet"]'), $entry.Replace('"a.parquet"','" "'), $entry.Replace('a.parquet','dir/file'),
            $entry.Replace('a.parquet','dir\\file'), $entry.Replace('a.parquet','..'), $entry.Replace('a.parquet','C:file'),
            $entry.Replace(':7',':8'), $entry.Replace('d/sample','d/other').Replace('main','other'))
        $numbers = '0','-1','1.0','1e2','"7"','[7]','true','null','9223372036854775808'
        $accepted = @(-1,-1,-1); $failedRead = $false; $maxSize = $null
        if (-not $missing) {
            $accepted = @(0,0,0)
            foreach ($json in $invalid) { if ($null -ne (& $parse $json)) { $accepted[0]++ } }
            foreach ($bad in $wrong) { if ($null -ne (& $parse (& $wrap "$entry,$bad"))) { $accepted[1]++ } }
            foreach ($value in $numbers) { if ($null -ne (& $parse (& $wrap $entry.Replace(':7',":$value")))) { $accepted[2]++ } }
            $max = $second.Replace(':7', ':9223372036854775807')
            $maxSize = (& $parse (& $wrap $max)).Splits.Bytes
            if ($null -ne (& $parse (& $wrap "$entry,$max"))) { $accepted[2]++ }
            $failedRead = $null -eq (Convert-DatasetParquet (& $ans $false 503 $envelope) $item $one)
        }
        Assert-Check ($failedRead -and $accepted[0] -eq 0) "failed, partial, pending and malformed replies give no size or mark (C2a-envelope, accepted $($accepted[0]))"
        Assert-Check ($accepted[1] -eq 0) "each file must match and have a safe name and consistent size (C2a-metadata, accepted $($accepted[1]))"
        Assert-Check ($accepted[2] -eq 0 -and $maxSize -eq [long]::MaxValue) "lengths and totals must be positive whole bytes in range (C2a-bytes, accepted $($accepted[2]))"

        $marks = foreach ($repo in 'toy/chat','other/plain') {
            $row = Select-DatasetList @{ id = $repo; tags = @('modality:text') }
            $script:dCache[$repo] = $info
            $shape = (Get-DatasetInfo $row).Shape
            "$($shape.Mark)/$($shape.Kind)"
            $row.Gated = $true
            (Get-DatasetInfo $row).Shape.Mark
            $row.Gated = $false; $row.HasText = $false
            (Get-DatasetInfo $row).Shape.Mark
        }
        Assert-Check (($marks -join ',') -ceq 'Ready/pairs,NeedsToken,NotForTraining,Ready/pairs,NeedsToken,NotForTraining') "identical columns give the same mark under unrelated names and respect access (C2a-11a, marks [$($marks -join ',')])"
    }

    Invoke-WithDatasetSample 'preview' {
        $item = Select-DatasetList @{ id = 'd/sample'; tags = @('modality:text') }
        $info = Convert-DatasetInfo ('{"dataset_info":{"main":{"splits":{"train":{}},"features":{"text":{"dtype":"string","_type":"Value"},"Text":{"dtype":"large_string","_type":"Value"},"Keys":{"dtype":"string","_type":"Value"},"Count":{"dtype":"string","_type":"Value"}}}}}' | ConvertFrom-Json -AsHashtable -NoEnumerate)
        $pair = [DatasetShape]::Read($info.Columns, $true, $true, $false, $false, 'Text', 'text')
        $keys = [DatasetShape]::Read($info.Columns, $true, $true, $false, $false, 'Count', 'Keys')
        $missing = Get-MissingFunctions 'Convert-DatasetPreview'
        $read = {
            param($json, $shape)
            if (-not $missing) { Convert-DatasetPreview (& $ans $true 200 $json) $item $info $shape }
        }
        $sample = @'
{"dataset":"d/sample","config":"main","split":"train","features":[
{"feature_idx":0,"name":"Keys","type":{"dtype":"string","_type":"Value"}},
{"feature_idx":1,"name":"text","type":{"dtype":"string","_type":"Value"}},
{"feature_idx":2,"name":"Count","type":{"dtype":"string","_type":"Value"}},
{"feature_idx":3,"name":"Text","type":{"dtype":"large_string","_type":"Value"}}],
"rows":[
{"row_idx":0,"row":{"text":"reply","Keys":"2026-01-02T03:04:05.670+05:30","Text":"<Run>\"{0}\" & $(x)</Run>","Count":"  keep  "},"truncated_cells":[]},
{"row_idx":1,"row":{"Text":"next","text":"last","keys":"other","Count":42},"truncated_cells":[]},
{"row_idx":2,"row":{"Text":["list"],"text":3,"Keys":"key"},"truncated_cells":[]},
{"row_idx":3,"row":{"Text":"fourth","text":"extra"},"truncated_cells":[]}],"truncated":false}
'@
        $view = & $read $sample $pair
        $named = & $read $sample $keys
        $order = $view.Columns.Name -join ','
        Assert-Check ($order -ceq 'Keys,text,Count,Text' -and ($view.Columns.Type -join ',') -ceq 'string,string,string,string' -and $view.Rows.Count -eq 3) "a preview keeps feature order and takes just three rows (C2a-fields, names [$order], rows [$($view.Rows.Count)])"
        Assert-Check ($view -and ($view.Fields -join ',') -ceq 'Text,text' -and ($view.Rows[0].Cells -join '|') -ceq '<Run>"{0}" & $(x)</Run>|reply' -and ($view.Rows[1].Cells -join '|') -ceq 'next|last') 'the selected question comes before its answer with markup, quotes and braces intact (C2a-question)'
        Assert-Check ($named -and ($named.Rows[0].Cells -join '|') -ceq '  keep  |2026-01-02T03:04:05.670+05:30') 'Count and Keys preserve spaces and the exact time and offset (C2a-time)'
        Assert-Check ($named -and $view -and ($named.Rows[1].Cells -join '|') -ceq '|' -and ($named.Rows[2].Cells -join '|') -ceq '|key' -and ($view.Rows[2].Cells -join '|') -ceq '|') 'missing or differently named fields, numbers and lists are empty cells (C2a-cells)'
        $refused = 0
        foreach ($bad in $sample.Replace('d/sample','D/sample'), $sample.Replace('main','Main'), $sample.Replace('train','Train'),
            $sample.Replace('"main"','["main"]'), $sample.Replace('"rows":','"Rows":'), $sample.Replace('"dataset":','"id":'),
            $sample.Replace('"Keys","type"','"Count","type"'), '{}', '{') {
            if (-not $missing -and $null -eq (& $read $bad $pair)) { $refused++ }
        }
        Assert-Check ($refused -eq 9 -and $null -eq (Convert-DatasetPreview (& $ans $false 503 $sample) $item $info)) "a preview needs the exact dataset, config and split and a good reply (C2a-identity, refused [$refused])"

        $mark = [string][char]0x2026
        $symbol = [char]::ConvertFromUtf32(0x1f642)
        $textRows = {
            param($a, $b, $c)
            $rows = @(foreach ($value in $a, $b, $c) { @{ row = @{ text = $value }; row_idx = 0; truncated_cells = @() } })
            $json = $sample.Substring(0, $sample.IndexOf('"rows":')) + '"rows":' + (ConvertTo-Json -InputObject $rows -Depth 5 -Compress) + '}'
            & $read $json $info.Shape
        }
        $limits = & $textRows ('a' * 199) ('b' * 200) ('c' * 201)
        $bounded = $limits -and $limits.Rows[0].Cells[0] -ceq ('a' * 199) -and $limits.Rows[1].Cells[0] -ceq ('b' * 200) -and $limits.Rows[2].Cells[0] -ceq (('c' * 199) + $mark)
        Assert-Check $bounded "only the 201 character row is cut and its mark fits inside 200 (C2a-limit, missing [$missing])"
        $unicode = & $textRows (('a' * 198) + $symbol + 'xy') (('b' * 199) + $symbol) (('c' * 199) + $symbol + 'z')
        Assert-Check ($unicode -and $unicode.Rows[0].Cells[0] -ceq (('a' * 198) + $symbol + $mark) -and $unicode.Rows[1].Cells[0] -ceq (('b' * 199) + $symbol) -and $unicode.Rows[2].Cells[0] -ceq (('c' * 199) + $mark)) 'a Unicode pair at the cut stays together and counts once (C2a-unicode)'
        $long = $sample.Replace('next',('q' * 210)).Replace('last',('a' * 210)).Replace('reply',('b' * 220))
        $shared = & $read $long $pair
        $literal = '<Run>"{0}" & $(x)</Run>'
        $both = $shared -and ($shared.Rows[1].Cells -join '|') -ceq (('q' * 99) + $mark + '|' + ('a' * 99) + $mark)
        Assert-Check ($both -and $shared.Rows[0].Cells[0] -ceq $literal -and $shared.Rows[0].Cells[1] -ceq (('b' * (199 - $literal.Length)) + $mark)) 'both long cells keep a share and a short cell leaves room for the other (C2a-share)'

        $chat = @'
{"dataset":"d/sample","config":"main","split":"train","features":[{"feature_idx":0,"name":"messages",
"type":[{"role":{"dtype":"string","_type":"Value"},"content":{"dtype":"string","_type":"Value"}}]}],"rows":[
{"row_idx":0,"row":{"messages":[{"role":"system","content":"plain"},{"role":"user","content":"<b>","from":"gpt","value":"unused"},{"role":"bad","content":"unused","from":"gpt","value":"{ok}"}]},"truncated_cells":[]},
{"row_idx":1,"row":{"messages":[{"role":"user","content":["no"],"from":"human","value":"ask"},{"role":"assistant","content":"\u001c","from":"gpt","value":"answer"}]},"truncated_cells":[]},
{"row_idx":2,"row":{"messages":[{"role":"user","value":"mixed"},{"role":"assistant","content":"no"}]},"truncated_cells":[]}],"truncated":false}
'@
        $chatInfo = Convert-DatasetInfo ('{"dataset_info":{"main":{"splits":{"train":{}},"features":{"messages":[{"role":{"dtype":"string","_type":"Value"},"content":{"dtype":"string","_type":"Value"}}]}}}}' | ConvertFrom-Json -AsHashtable -NoEnumerate)
        $talk = & $read $chat $chatInfo.Shape
        Assert-Check ($talk -and $talk.Rows[0].Cells[0] -ceq "system: plain`nuser: <b>`nassistant: {ok}" -and $talk.Rows[1].Cells[0] -ceq "user: ask`nassistant: answer" -and $talk.Rows[2].Cells[0] -ceq '') 'a chat tries each complete pair in order and keeps plain roles and text (C2a-chat)'
        $longChat = & $read $chat.Replace('"ask"',('"' + ('x' * 250) + '"')).Replace('"answer"','"ok"') $chatInfo.Shape
        $tail = "`nassistant: ok"
        Assert-Check ($longChat -and $longChat.Rows[1].Cells[0] -ceq ('user: ' + ('x' * (193 - $tail.Length)) + $mark + $tail)) 'a long user message leaves room for the assistant inside 200 characters (C2a-chat-limit)'
    }

    $script:mTab = 'Search'; $script:mSelected = 'a/coder-GGUF'
    [void]$script:hfCache.Remove('a/coder-GGUF'); [void]$script:hfReadme.Remove('a/coder-GGUF')
    Show-SelectedDetail 'a/coder-GGUF'
    Receive-Readme (& $ans $true 200 "# Coder`nA model that writes code.") 'a/coder-GGUF'
    Receive-Detail (& $ans $true 200 ($fakeDetail | ConvertTo-Json -Depth 6)) 'a/coder-GGUF'
    Show-SelectedDetail 'a/coder-GGUF'
    "description before the details: [$($script:mExcerpt.Text)] | shown for: $($script:mExcerptRepo)"
    [void]$script:hfReadme.Remove('a/coder-GGUF'); Receive-Readme (& $ans $false 0 '') 'a/coder-GGUF'
    $rf1 = $script:mExcerpt.Text; Receive-Readme (& $ans $false 404 '') 'a/coder-GGUF'
    "description failures: network [$rf1] | 404 [$($script:mExcerpt.Text)]"
    $hwT2 = [pscustomobject]@{ VramMiB = 12288; RamGB = 96 }
    Receive-Detail (& $ans $false 0 '') 'b/fail-GGUF'
    $f1 = "in hfCache: $($script:hfCache.ContainsKey('b/fail-GGUF')), list: $(Get-ListState 'b/fail-GGUF' $hwT2)"
    Select-Model 'b/fail-GGUF'; $f2 = "failure cleared: $(-not $script:hfFail.ContainsKey('b/fail-GGUF')), list: $(Get-ListState 'b/fail-GGUF' $hwT2), a request is open: $($script:hfJobs.ContainsKey('detail'))"
    Assert-Check ($null -ne $script:hfHandler -and -not $script:hfHandler.UseCookies) "the client for the lists sends no cookies (C1-a, UseCookies [$($script:hfHandler.UseCookies)])"
    # Inspect the handler on the client already made by the loopback check above.
    $dsHandlerMatch = $false
    foreach ($dsField in [System.Net.Http.HttpMessageInvoker].GetFields([Reflection.BindingFlags]'Instance,NonPublic')) {
        if ($dsField.FieldType -eq [System.Net.Http.HttpMessageHandler] -and $script:hfClient) {
            $dsHandlerMatch = [object]::ReferenceEquals($dsField.GetValue($script:hfClient), $script:hfHandler)
        }
    }
    Assert-Check ($dsHandlerMatch -and $null -ne $script:hfHandler -and -not $script:hfHandler.UseCookies) "the shared client holds the handler with cookies off (C1R-handler, same instance $dsHandlerMatch, cookies $($script:hfHandler.UseCookies))"
    $script:hfJobs.Clear()
    Receive-Detail (& $ans $true 200 ($fakeDetail | ConvertTo-Json -Depth 6)) 'a/coder-GGUF'
    "a failure, then a new try: $f1 | after a new selection: $f2 | a later success: $(Get-ListState 'a/coder-GGUF' $hwT2)"
    $script:fitQueue.Clear(); $script:fitQueue.Enqueue('c/two')
    Receive-Detail (& $ans $false 429 '') 'c/one' -Background
    "a 429 in the background: queue [$($script:fitQueue.ToArray() -join ', ')] | marked as failed $($script:hfFail.ContainsKey('c/one')) | wait $([int]($script:hfSlowUntil - (Get-Date)).TotalSeconds) s | no fit request starts: $(Update-HfJobs; -not $script:hfJobs.ContainsKey('fit'))"
    Receive-Detail (& $ans $false 429 '') 'c/sel'
    "a 429 for a selected model: the pane can show it $($script:hfFail.ContainsKey('c/sel'))"
    # The Models page and the hardware facts. Each check tests one part, so another part cannot hide it.
    $script:hfCache['a/coder-GGUF'] = Convert-HfDetail $fakeDetail
    $key = Get-ProgramKey $script:ServerExe
    $mkHw = { param($vram, $ram, $off) [pscustomobject]@{ Maker = 'nvidia'; Gpus = @(); GpuName = ''; VramMiB = $vram; Shared = $false; Offload = $off; RamGB = $ram; FreeGB = 1 } }
    $hwOld = & $mkHw 0 4 $false             # a GPU that does not work: the fit counts 4 GB of RAM only
    $hwNew = & $mkHw 12288 96 $true         # the same computer after a driver update
    $rowState = { if ($ui.ModelsList.Children.Count) { $ui.ModelsList.Children[0].Content.Children[1].Children[0].Text } else { '(no row)' } }
    $toSearch = { $script:mTab = 'Search'; $script:mItems = @([pscustomobject]@{ Repo = 'a/coder-GGUF'; Downloads = 1; Likes = 0; Updated = ''; Flags = $null }) }
    # 1. a GPU that did not work: opening the page reads the hardware again and draws the list with it
    & $toSearch; $script:setupHw = $hwOld; $script:hwKey = $key
    Update-ModelsView; $before = & $rowState
    Show-Page 'Models'
    Assert-Check ($script:setupHw -ne $hwOld) 'opening Models reads the hardware again when the GPU did not work'
    Assert-Check ($script:mListSig -eq (Get-HwSignature $script:setupHw) -and (& $rowState) -eq (Get-ListState 'a/coder-GGUF' $script:setupHw)) "the list is drawn with the new facts (before [$before], after [$(& $rowState)])"
    Assert-Check ([bool](Get-ModelsHw).Maker) 'the hardware facts always have a GPU maker, so Setup downloads for the GPU'
    # 2. Setup saw the new facts first: they are stored, but the list was drawn with the old ones
    $script:setupHw = $hwOld; Update-ModelsView
    $script:setupHw = $hwNew; $script:hwKey = $key          # what Check again on the Setup page does
    Show-Page 'Models'
    Assert-Check ($script:mListSig -eq (Get-HwSignature $hwNew) -and (& $rowState) -eq 'fits') "the list is drawn again when Setup saw the new facts first (after [$(& $rowState)])"
    # 3. a change of tab forgets the shown model
    $script:mSelected = 'a/coder-GGUF'; Show-ModelDetail $script:hfCache['a/coder-GGUF']
    Open-ModelsTab 'Local'
    Assert-Check ($script:mShown -eq '' -and $script:mDetailSig -eq '' -and $ui.ModelsDetail.Children.Count -eq 0) 'a change of tab forgets the shown model'
    # 4. only the selected model is drawn again: here another model is selected
    & $toSearch; $script:setupHw = $hwNew; $script:hwKey = $key
    $script:mSelected = 'b/other-GGUF'; $script:mShown = 'a/coder-GGUF'; $script:mDetailSig = 'old'; $ui.ModelsDetail.Children.Clear()
    Show-Page 'Models'
    Assert-Check ($ui.ModelsDetail.Children.Count -eq 0) 'the details of a model the user left are not drawn again'
    # 5. the positive case: the selected model is drawn again with the new facts
    $script:mSelected = 'a/coder-GGUF'; $script:mShown = 'a/coder-GGUF'; $script:mDetailSig = 'old'; $ui.ModelsDetail.Children.Clear()
    Show-Page 'Models'
    Assert-Check ($ui.ModelsDetail.Children.Count -gt 0 -and $script:mDetailSig -eq (Get-HwSignature $hwNew)) 'the selected model is drawn again with the new facts'

    # The order comes from the menu. The table of pages has no order (TR-1.1).
    $navButtons = @($ui.NavList.Children | Where-Object { $_ -is [Windows.Controls.RadioButton] })
    $navOrder = $(foreach ($item in $ui.NavList.Children) {
        if ($item -is [Windows.Controls.RadioButton]) { $item.Name }
        elseif ($item -is [Windows.Controls.TextBlock]) { "[$($item.Text)]" }
        else { '?' }
    }) -join ' '
    $navWant = '[RUN] NavServer NavPerf NavChat [MODELS AND DATA] NavModels NavDatasets NavTrain [THIS COMPUTER] NavUpdate NavSetup'
    Assert-Check ($ui.NavList.Children.Count -eq 11 -and $navButtons.Count -eq 8 -and $navOrder -ceq $navWant) "the menu has three labels and eight entries in order (TR-1.1a, saw $navOrder)"
    $navMissing = @(
        foreach ($keyNav in $script:pages.Keys) {
            if ("Nav$keyNav" -cnotin $navButtons.Name) { "Nav$keyNav" }
            if ($script:pages[$keyNav] -cne "Page$keyNav" -or -not $ui[$script:pages[$keyNav]]) { "Page$keyNav" }
        }
        foreach ($button in $navButtons) {
            if ($button.Name -cnotlike 'Nav?*' -or $button.Name.Substring(3) -cnotin $script:pages.Keys) { "key for $($button.Name)" }
        }
    )
    Assert-Check ($navMissing.Count -eq 0) "each page has a menu entry and a root, and each entry has a page key (TR-1.1b, missing [$($navMissing -join ', ')])"

    # Models has a tab with test data. Skip the first checks of Update and Setup while we visit every page.
    $navKeepPre = $script:preShown; $navKeepSetup = $script:setupShown
    $navKeepTab = $script:dTab
    $navKeepOpen = ${function:Open-DatasetsTab}; $navKeepUpdate = ${function:Update-TrainPage}
    $navErrors = @()
    $navState = { param([string]$page)
        $shown = @($script:pages.Values | Where-Object { $ui[$_].Visibility -eq 'Visible' })
        $marked = @($navButtons | Where-Object { $_.IsChecked } | ForEach-Object { $_.Name })
        if (($shown -join ',') -cne "Page$page" -or ($marked -join ',') -cne "Nav$page") {
            "$page showed [$($shown -join ',')] and checked [$($marked -join ',')]"
        }
    }
    try {
        $script:preShown = $true; $script:setupShown = $true
        # Count the calls without asking Hugging Face or starting work on the Train page.
        $script:dTab = ''; $script:navTabs = @(); $script:navTrainCalls = 0
        ${function:Open-DatasetsTab} = { param([string]$tab) $script:navTabs += $tab; $script:dTab = $tab }
        ${function:Update-TrainPage} = { $script:navTrainCalls++ }
        foreach ($keyNav in $script:pages.Keys) { if ($keyNav -ne 'Datasets') { Show-Page $keyNav } }
        $navBefore = $script:navTabs.Count
        Show-Page 'Datasets'
        $navFirst = $script:navTabs.Count
        Show-Page 'Server'; Show-Page 'Datasets'
        Assert-Check ($navKeepOpen -and $navBefore -eq 0 -and $navFirst -eq 1 -and $script:navTabs.Count -eq 1 -and $script:navTabs[0] -ceq 'Chat') "only the first visit to Datasets opens the Chat tab (TR-1.2f, calls before $navBefore, first $navFirst, tabs [$($script:navTabs -join ', ')])"

        $script:navTrainCalls = 0
        foreach ($keyNav in $script:pages.Keys) { if ($keyNav -ne 'Train') { Show-Page $keyNav } }
        $navBefore = $script:navTrainCalls
        Show-Page 'Train'
        $navFirst = $script:navTrainCalls
        Show-Page 'Server'; Show-Page 'Train'
        Assert-Check ($navKeepUpdate -and $navBefore -eq 0 -and $navFirst -eq 1 -and $script:navTrainCalls -eq 2) "Train updates once each time it opens and never on another page (TR-1.2g, calls before $navBefore, first $navFirst, second $script:navTrainCalls)"

        foreach ($keyNav in $script:pages.Keys) {
            Show-Page $keyNav
            $navErrors += @(& $navState $keyNav)
        }
        Show-Page 'Server'
        if ($ui.NavDatasets) { $ui.NavDatasets.IsChecked = $true }
        $navErrors += @(& $navState 'Datasets')
    } finally {
        if ($navKeepOpen) { ${function:Open-DatasetsTab} = $navKeepOpen } else { Remove-Item -LiteralPath function:Open-DatasetsTab -ErrorAction Ignore }
        if ($navKeepUpdate) { ${function:Update-TrainPage} = $navKeepUpdate } else { Remove-Item -LiteralPath function:Update-TrainPage -ErrorAction Ignore }
        $script:dTab = $navKeepTab
        $script:preShown = $navKeepPre; $script:setupShown = $navKeepSetup
        Show-Page 'Server'
    }
    Assert-Check ($navStart -and $navErrors.Count -eq 0) "Server starts checked, Show-Page shows and checks just one page, and checking Datasets opens it (TR-1.1c, start $navStart, errors [$($navErrors -join ' | ')])"

    # 6. Setup's download choice, with the stored facts empty (the worst case). The GPU maker is made up
    #    (setupSim gpu), so the check does not depend on this computer: a choice that ignores the GPU, or
    #    that always takes the CPU build, fails at least one of the two makers.
    $origDownload = ${function:Start-ProgramsDownload}
    ${function:Start-ProgramsDownload} = { param([string]$backend, [switch]$Confirmed) $script:seenBackend = $backend }
    $keepSim6 = $script:setupSim; $keepSrc = $ui.SetupSrcDownload.IsChecked; $ui.SetupSrcDownload.IsChecked = $true
    $seen6 = @{}
    try {
        foreach ($maker in 'nvidia', 'amd') {
            $script:setupSim = @{ gpu = $maker }; $script:setupHw = $null; $script:seenBackend = ''
            Start-SetupSource
            $seen6[$maker] = $script:seenBackend
        }
    } finally { ${function:Start-ProgramsDownload} = $origDownload; $ui.SetupSrcDownload.IsChecked = $keepSrc; $script:setupSim = $keepSim6 }
    Assert-Check ($seen6['nvidia'] -eq 'cuda' -and $seen6['amd'] -eq 'vulkan') "Setup's ready programs follow the GPU with no stored facts (nvidia took [$($seen6['nvidia'])], amd took [$($seen6['amd'])])"
    $script:setupHw = Get-Hardware ([System.IO.Path]::GetPathRoot($env:SystemRoot)); $script:hwKey = $key
    Show-Page 'Server'; $script:mTab = ''; $script:mItems = @(); $script:mSelected = ''; $script:mShown = ''
    $script:fitQueue.Clear()
    $script:hfSlowUntil = [datetime]::MinValue; $script:hfSite = $keepSite; $script:mSelected = ''; $script:mTab = ''
    $script:hfDataSite = $keepDataSite
    $now = [datetime]::UtcNow
    $jsonDate = ('{"d":"' + $now.AddDays(-3).ToString('yyyy-MM-ddTHH:mm:ss.fffZ') + '"}' | ConvertFrom-Json).d
    "age: 14 hours [$(Format-Age $now.AddHours(-14))] | 36 hours [$(Format-Age $now.AddHours(-36))] | from JSON, 3 days [$(Format-Age $jsonDate)] | text [$(Format-Age $now.AddDays(-45).ToString('o'))] | 400 days [$(Format-Age $now.AddDays(-400))] | 800 days [$(Format-Age $now.AddDays(-800))] | bad [$(Format-Age 'x')]"
    "search filter: kept [$((Select-HfList @((& $mkL 'e/embed-GGUF' '' $false 'feature-extraction'), (& $mkL 'f/plain-GGUF' '' $false $null), (& $mkL 'g/sim-GGUF' '' $false 'sentence-similarity'), (& $mkL 'h/tts-GGUF' '' $false 'text-to-speech'), (& $mkL 'i/gen-GGUF' '' $false 'text-generation')) $true | ForEach-Object { $_.Repo }) -join ', ')]"
    if ($ui.ModelBox.Items.Count -ge 2) {
        $origSel = $ui.ModelBox.SelectedIndex
        $ui.ModelBox.SelectedIndex = $ui.ModelBox.Items.Count - 1; $want = $ui.ModelBox.SelectedItem.Path
        Update-Models
        "model box after a new scan: the same model $($ui.ModelBox.SelectedItem.Path -eq $want)"
        $ui.ModelBox.SelectedIndex = $origSel
    }
    $keepMf = $script:modelsFile; $tempMf = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-' + [guid]::NewGuid().ToString('N') + '.json'); $script:modelsFile = $tempMf
    Set-Favorite 'a/coder-GGUF' $true; Set-Favorite 'b/other-GGUF' $true; Set-Favorite 'bad name' $true; Set-Favorite 'a/coder-GGUF' $false
    $fav1 = (Get-Favorites) -join ', '
    Set-Content -LiteralPath $script:modelsFile -Value '{"modelsDir":"C:\\M","favorites":[{"repo":"ok/name"},{"repo":"../../evil"},{"repo":"a/b?x=1"},"text"],"parts":{"C:\\M\\f.part":"ok/name","C:\\M\\g.part":"bad name"}}' -Encoding utf8
    $md = Get-ModelsData
    "favorites: after add, add, bad, remove [$fav1] | a changed file keeps [$(($md.favorites | ForEach-Object { $_.repo }) -join ', ')] and parts [$($md.parts.Count)] | folder [$($md.modelsDir)]"
    Remove-Item -LiteralPath $tempMf -Force -ErrorAction Ignore; $script:modelsFile = $keepMf
    # Review finding 3: one Forge for each user session. A lock name of this test stands in for the one of
    # Forge: while one start holds it, a second start gets none; after the holder ends, a start gets it.
    $lockName = 'Local\Forge-selftest-' + [guid]::NewGuid().ToString('N')
    $lockFree = Test-ForgeRuns $lockName
    $lockFirst = Get-OneForgeLock $lockName
    $lockSecond = Get-OneForgeLock $lockName
    $lockSeen = Test-ForgeRuns $lockName
    if ($lockFirst) { $lockFirst.Dispose() }          # the first Forge ends with no release, as in a crash
    $lockGone = Test-ForgeRuns $lockName
    $lockThird = Get-OneForgeLock $lockName
    Assert-Check ($null -ne $lockFirst -and $null -eq $lockSecond -and $null -ne $lockThird -and -not $lockFree -and $lockSeen -and -not $lockGone) "a second Forge start finds the first, and a start after it ends runs (first: $($null -ne $lockFirst), second: $($null -ne $lockSecond), after the first ended: $($null -ne $lockThird) | seen: before $lockFree, while held $lockSeen, after $lockGone)"
    if ($lockThird) { $lockThird.Dispose() }
    "this test run takes no part in the one-window lock: $($null -eq $script:oneForge)"
    # Review findings 2, 4 and 5: a model counts as here only with its own checked files. A temp models
    # folder and a temp models file stand in for the user's; two owners use one name and one file name.
    $keepMd = $script:ModelsDir; $keepMf3 = $script:modelsFile; $keepSelM = [string]$ui.ModelBox.SelectedItem.Path
    $mRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-test-' + [guid]::NewGuid().ToString('N'))
    $tempMf3 = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-' + [guid]::NewGuid().ToString('N') + '.json')
    New-Item -ItemType Directory -Force -Path $mRoot | Out-Null
    $repoA = 'owner-a/Foo-GGUF'; $repoB = 'owner-b/Foo-GGUF'; $repoC = 'owner-c/Vis-GGUF'; $repoD = 'owner-d/Big-GGUF'
    try {
        $script:ModelsDir = $mRoot; $script:modelsFile = $tempMf3
        $fileBytes = [byte[]](1, 2, 3)
        $shaA = [System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($fileBytes)).ToLowerInvariant()
        $mkD = { param($repo, $files) Convert-HfDetail ([pscustomobject]@{ id = $repo; downloads = 1; likes = 0; lastModified = '2026-12-01T00:00:00.000Z'; gated = $false; pipeline_tag = 'text-generation'
            cardData = [pscustomobject]@{ license = 'mit'; base_model = @() }; gguf = [pscustomobject]@{ chat_template = ''; architecture = 'x'; context_length = 4096; total = 1 }
            siblings = @($files | ForEach-Object { & $mkS $_[0] $_[1] $_[2] }) }) }
        $dA = & $mkD $repoA @(, @('Foo-Q4_K_M.gguf', 3, $shaA)); $dB = & $mkD $repoB @(, @('Foo-Q4_K_M.gguf', 3, ('b' * 64)))
        foreach ($x in $dA, $dB) { $script:hfCache[$x.Repo] = $x }
        # the file of owner a, where 9b54289 put it: <models>\Foo-GGUF, with no owner and no record
        $oldFile = Join-Path $mRoot 'Foo-GGUF\Foo-Q4_K_M.gguf'
        New-Item -ItemType Directory -Force -Path (Split-Path $oldFile) | Out-Null; [System.IO.File]::WriteAllBytes($oldFile, $fileBytes)
        $fsB = Get-ModelFileState $dB.Models[0] $repoB
        Assert-Check (@($fsB.Rows | Where-Object State -ne 'verified').Count -gt 0 -and $fsB.Other.Count -eq 1) "a file with the name of another owner's file is not this model's file (owner b: [$(($fsB.Rows | ForEach-Object State) -join ', ')], other files [$($fsB.Other.Count)])"
        Assert-Check ((Get-ModelDir $repoB) -eq (Join-Path $mRoot 'owner-b\Foo-GGUF')) "a new download goes into the folder of its owner ($((Get-ModelDir $repoB).Substring($mRoot.Length)))"
        # Check it: certutil reads the old file; it is the file of owner a, not of owner b
        $pumpM = { for ($i = 0; $i -lt 150 -and ($script:step -or $script:steps.Count -or $script:setupBusy); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks } }
        Start-ModelCheck $dA.Models[0] $repoA; & $pumpM
        $fsA = Get-ModelFileState $dA.Models[0] $repoA
        Start-ModelCheck $dB.Models[0] $repoB; & $pumpM
        $fsB2 = Get-ModelFileState $dB.Models[0] $repoB
        Assert-Check ($fsA.Dir -eq (Split-Path $oldFile) -and @($fsA.Rows | Where-Object State -ne 'verified').Count -eq 0 -and @($fsB2.Rows | Where-Object State -eq 'verified').Count -eq 0 -and $script:otherSource[$oldFile] -eq $repoB) "Check it ties a file to the model whose SHA-256 it has (owner a: [$(($fsA.Rows | ForEach-Object State) -join ', ')] in $(Split-Path $fsA.Dir -Leaf), owner b: [$(($fsB2.Rows | ForEach-Object State) -join ', ')], another source for owner b: $($script:otherSource[$oldFile] -eq $repoB))"
        # a vision model: the model file is here and checked; the picture file stopped as a part
        $dC = & $mkD $repoC @(@('Vis-Q4_K_M.gguf', 3, $shaA), @('mmproj-Vis-f16.gguf', 3, ('c' * 64))); $script:hfCache[$repoC] = $dC
        $dirC = Get-ModelDir $repoC; New-Item -ItemType Directory -Force -Path $dirC | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $dirC 'Vis-Q4_K_M.gguf'), $fileBytes); Set-FileRecord (Join-Path $dirC 'Vis-Q4_K_M.gguf') $repoC $shaA 3
        [System.IO.File]::WriteAllBytes((Join-Path $dirC 'mmproj-Vis-f16.gguf.part'), [byte[]](1))
        $fsC = Get-ModelFileState $dC.Models[0] $repoC
        Assert-Check (@($fsC.Rows | Where-Object State -ne 'verified').Count -gt 0 -and @($fsC.Rows | Where-Object { $_.Name -like 'mmproj*' -and $_.State -eq 'part' }).Count -eq 1) "a stopped picture file keeps the model from ready ([$(($fsC.Rows | ForEach-Object { "$($_.Name)=$($_.State)" }) -join ', ')])"
        # a continued download: 35 of 40 bytes are here, then all 40
        $dD = & $mkD $repoD @(, @('Big-Q4_K_M.gguf', 40, ('d' * 64))); $script:hfCache[$repoD] = $dD
        $dirD = Get-ModelDir $repoD; New-Item -ItemType Directory -Force -Path $dirD | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $dirD 'Big-Q4_K_M.gguf.part'), [byte[]]::new(35))
        $needPart = Get-DownloadNeed (Get-ModelFileState $dD.Models[0] $repoD).Rows
        [System.IO.File]::WriteAllBytes((Join-Path $dirD 'Big-Q4_K_M.gguf.part'), [byte[]]::new(40))
        $needFull = Get-DownloadNeed (Get-ModelFileState $dD.Models[0] $repoD).Rows
        Assert-Check ($needPart -eq 5 -and $needFull -eq 0) "a continued download needs only the bytes left (35 of 40 here: $needPart | a full part: $needFull)"
        # a download keeps a file with no fitting record until a checked file replaces it; offline, as the
        # Models checks are: nothing answers at 127.0.0.1:9, so the download fails at once
        $dE = & $mkD 'owner-e/Keep-GGUF' @(, @('Keep-Q4_K_M.gguf', 3, ('e' * 64))); $script:hfCache['owner-e/Keep-GGUF'] = $dE
        $dirE = Get-ModelDir 'owner-e/Keep-GGUF'; New-Item -ItemType Directory -Force -Path $dirE | Out-Null
        $keepModelFile = Join-Path $dirE 'Keep-Q4_K_M.gguf'; [System.IO.File]::WriteAllBytes($keepModelFile, $fileBytes)
        $keepSite = $script:hfSite; $script:hfSite = 'http://127.0.0.1:9'
        try { Start-ModelDownload $dE.Models[0] 'owner-e/Keep-GGUF' -Confirmed; & $pumpM } finally { $script:hfSite = $keepSite }
        $keptBytes = (Test-Path -LiteralPath $keepModelFile) -and (([System.IO.File]::ReadAllBytes($keepModelFile)) -join ',') -eq ($fileBytes -join ',')
        Assert-Check $keptBytes "a download keeps a file with no fitting record until a checked file replaces it (the file is there with its bytes: $keptBytes | page says: $($ui.ModelsText.Text))"
        # a vision model with the picture file of another model in its folder is not ready; a picture file of
        # its own repository counts once Check it found its SHA-256, and the model box gives it that one
        $repoF = 'owner-f/Pic-GGUF'
        $dF = & $mkD $repoF @(@('Pic-Q4.gguf', 3, $shaA), @('mmproj-Pic-f16.gguf', 3, ('f' * 64)), @('mmproj-Pic-f32.gguf', 3, $shaA)); $script:hfCache[$repoF] = $dF
        $dirF = Get-ModelDir $repoF; New-Item -ItemType Directory -Force -Path $dirF | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $dirF 'Pic-Q4.gguf'), $fileBytes); Set-FileRecord (Join-Path $dirF 'Pic-Q4.gguf') $repoF $shaA 3
        [System.IO.File]::WriteAllBytes((Join-Path $dirF 'mmproj-Other.gguf'), $fileBytes)
        $readyF1 = @((Get-ModelFileState $dF.Models[0] $repoF).Rows | Where-Object State -ne 'verified').Count -eq 0
        [System.IO.File]::WriteAllBytes((Join-Path $dirF 'mmproj-Pic-f32.gguf'), $fileBytes)
        Start-ModelCheck $dF.Models[0] $repoF; & $pumpM
        $readyF2 = @((Get-ModelFileState $dF.Models[0] $repoF).Rows | Where-Object State -ne 'verified').Count -eq 0
        Assert-Check (-not $readyF1 -and $readyF2) "a picture file counts only as a checked file of the repository of the model (with the picture file of another model: ready $readyF1 | after Check it of its own: ready $readyF2)"
        $pairF = [string]@(Get-Models $mRoot | Where-Object { $_.Path -eq (Join-Path $dirF 'Pic-Q4.gguf') })[0].Mmproj
        Assert-Check ($pairF -eq (Join-Path $dirF 'mmproj-Pic-f32.gguf')) "the model box gives a model the checked picture file of its repository ([$([System.IO.Path]::GetFileName($pairF))])"
        # the model box gives a picture file only with a record of the same repository as the model file
        $dirH = Join-Path $mRoot 'mix\Mix-GGUF'; New-Item -ItemType Directory -Force -Path $dirH | Out-Null
        foreach ($n in 'Mix-Q4.gguf', 'mmproj-a.gguf') { [System.IO.File]::WriteAllBytes((Join-Path $dirH $n), $fileBytes) }
        Set-FileRecord (Join-Path $dirH 'Mix-Q4.gguf') 'owner-h/Mix-GGUF' $shaA 3
        $pairH1 = [string]@(Get-Models $mRoot | Where-Object { $_.Path -eq (Join-Path $dirH 'Mix-Q4.gguf') })[0].Mmproj
        [System.IO.File]::WriteAllBytes((Join-Path $dirH 'Free-Q4.gguf'), $fileBytes)
        Set-FileRecord (Join-Path $dirH 'mmproj-a.gguf') 'owner-h/Mix-GGUF' $shaA 3
        $pairH2 = [string]@(Get-Models $mRoot | Where-Object { $_.Path -eq (Join-Path $dirH 'Free-Q4.gguf') })[0].Mmproj
        $pairH3 = [string]@(Get-Models $mRoot | Where-Object { $_.Path -eq (Join-Path $dirH 'Mix-Q4.gguf') })[0].Mmproj
        Assert-Check (-not $pairH1 -and -not $pairH2 -and $pairH3 -eq (Join-Path $dirH 'mmproj-a.gguf')) "the model box gives a picture file only with a record of the same repository as the model file (checked model, unchecked picture file: [$([System.IO.Path]::GetFileName($pairH1))] | unchecked model, picture file of a checked model: [$([System.IO.Path]::GetFileName($pairH2))] | both checked: [$([System.IO.Path]::GetFileName($pairH3))])"
        # a picture file that changed after its check: its record no longer fits, so a checked model does not get it
        [System.IO.File]::WriteAllBytes((Join-Path $dirH 'mmproj-a.gguf'), [byte[]](1, 2, 3, 4))
        $pairH4 = [string]@(Get-Models $mRoot | Where-Object { $_.Path -eq (Join-Path $dirH 'Mix-Q4.gguf') })[0].Mmproj
        Assert-Check (-not $pairH4) "a picture file that changed after its check is not given to a checked model ([$([System.IO.Path]::GetFileName($pairH4))])"
        # Start asks for the picture file again: a file that changed after the scan of the model box is not passed
        $dirJ = Join-Path $mRoot 'owner-j\Look-GGUF'; New-Item -ItemType Directory -Force -Path $dirJ | Out-Null
        foreach ($n in 'Look-Q4.gguf', 'mmproj-Look-f16.gguf') { [System.IO.File]::WriteAllBytes((Join-Path $dirJ $n), $fileBytes); Set-FileRecord (Join-Path $dirJ $n) 'owner-j/Look-GGUF' $shaA 3 }
        $keepVision = $ui.VisionChk.IsChecked; $ui.VisionChk.IsChecked = $true
        Update-Models
        $itemJ = @($ui.ModelBox.Items | Where-Object { $_.Path -eq (Join-Path $dirJ 'Look-Q4.gguf') })[0]
        $ui.ModelBox.SelectedItem = $itemJ
        $argsJ1 = @(Get-ServerArgs)
        [System.IO.File]::WriteAllBytes((Join-Path $dirJ 'mmproj-Look-f16.gguf'), [byte[]](9, 9, 9, 9))
        $argsJ2 = @(Get-ServerArgs)
        $ui.VisionChk.IsChecked = $keepVision
        $mmJ1 = if ($argsJ1 -contains '--mmproj') { $argsJ1[[array]::IndexOf($argsJ1, '--mmproj') + 1] } else { '' }
        Assert-Check ($mmJ1 -eq (Join-Path $dirJ 'mmproj-Look-f16.gguf') -and $argsJ2 -notcontains '--mmproj' -and $itemJ.Mmproj) "Start passes a picture file only while it still fits its check (before the change: [$([System.IO.Path]::GetFileName($mmJ1))] | after the change: --mmproj $($argsJ2 -contains '--mmproj') | the scan still has [$([System.IO.Path]::GetFileName([string]$itemJ.Mmproj))])"
        # Copy gives the command line as Start would run it now, not an older text of the box
        [System.IO.File]::WriteAllBytes((Join-Path $dirJ 'mmproj-Look-f16.gguf'), $fileBytes); Set-FileRecord (Join-Path $dirJ 'mmproj-Look-f16.gguf') 'owner-j/Look-GGUF' $shaA 3
        $ui.VisionChk.IsChecked = $true; Update-CommandLine
        $boxBefore = $ui.CmdBox.Text -match '--mmproj'
        [System.IO.File]::WriteAllBytes((Join-Path $dirJ 'mmproj-Look-f16.gguf'), [byte[]](8, 8, 8, 8))
        $keepClip = $script:setClipboard; $script:copiedText = ''
        $script:setClipboard = { param([string]$text) $script:copiedText = $text }
        try { $ui.CopyBtn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)) } finally { $script:setClipboard = $keepClip; $ui.VisionChk.IsChecked = $keepVision }
        Assert-Check ($boxBefore -and $script:copiedText -and $script:copiedText -notmatch '--mmproj') "Copy gives the command line as Start would run it now (the box had --mmproj: $boxBefore | the copy has it: $($script:copiedText -match '--mmproj') | a copy was made: $([bool]$script:copiedText))"
        # Start shows and logs the list of arguments that it launches, also when a file changes in between. A
        # server cannot start in a self test, so the check also reads the code of Start-Server.
        [System.IO.File]::WriteAllBytes((Join-Path $dirJ 'mmproj-Look-f16.gguf'), $fileBytes); Set-FileRecord (Join-Path $dirJ 'mmproj-Look-f16.gguf') 'owner-j/Look-GGUF' $shaA 3
        $ui.VisionChk.IsChecked = $true
        $argsK = @(Get-ServerArgs)
        [System.IO.File]::WriteAllBytes((Join-Path $dirJ 'mmproj-Look-f16.gguf'), [byte[]](7, 7, 7, 7))
        $logBeforeK = $ui.LogBox.Text.Length
        Show-StartCommand $argsK
        $ui.VisionChk.IsChecked = $keepVision
        $loggedK = $ui.LogBox.Text.Substring($logBeforeK)
        $startBody = (Get-Command Start-Server).ScriptBlock.ToString()
        $startUses = $startBody -match 'Show-StartCommand \$a' -and $startBody -notmatch 'Update-CommandLine'
        Assert-Check ($argsK -contains '--mmproj' -and $ui.CmdBox.Text -match '--mmproj' -and $loggedK -match '--mmproj' -and $startUses) "Start shows and logs the arguments that it launches (launch list has --mmproj: $($argsK -contains '--mmproj') | box: $($ui.CmdBox.Text -match '--mmproj') | log: $($loggedK -match '--mmproj') | Start-Server shows its own list: $startUses)"
        # a replacement download that stopped: the old file stays, and its part counts
        $repoG = 'owner-g/Swap-GGUF'
        $dG = & $mkD $repoG @(, @('Swap-Q4.gguf', 40, ('9' * 64))); $script:hfCache[$repoG] = $dG
        $dirG = Get-ModelDir $repoG; New-Item -ItemType Directory -Force -Path $dirG | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $dirG 'Swap-Q4.gguf'), $fileBytes)
        [System.IO.File]::WriteAllBytes((Join-Path $dirG 'Swap-Q4.gguf.part'), [byte[]]::new(35))
        $needSwap = Get-DownloadNeed (Get-ModelFileState $dG.Models[0] $repoG).Rows
        [System.IO.File]::WriteAllBytes((Join-Path $dirG 'Swap-Q4.gguf.part'), [byte[]]::new(40))
        $needSwapFull = Get-DownloadNeed (Get-ModelFileState $dG.Models[0] $repoG).Rows
        Assert-Check ($needSwap -eq 5 -and $needSwapFull -eq 0) "a replacement download that stopped needs only the bytes left (35 of 40: $needSwap | a full part: $needSwapFull)"
        # Codex review F4: an update of a split model replaces its files only when every new file passed, so
        # a stop leaves no files of two versions. Installed: two parts and a picture file with fitting records
        # of an older version. New: full parts, so certutil alone runs (no network, as the checks above).
        $repoU = 'owner-u/Upd-GGUF'
        $newU = @([byte[]](4, 5, 6), [byte[]](7, 8, 9), [byte[]](10, 11, 12))
        $shaU = @($newU | ForEach-Object { [System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([byte[]]$_)).ToLowerInvariant() })
        $namesU = 'Upd-Q4-00001-of-00002.gguf', 'Upd-Q4-00002-of-00002.gguf', 'mmproj-Upd-f16.gguf'
        $dU = & $mkD $repoU @(@($namesU[0], 3, $shaU[0]), @($namesU[1], 3, $shaU[1]), @($namesU[2], 3, $shaU[2])); $script:hfCache[$repoU] = $dU
        $dirU = Get-ModelDir $repoU; New-Item -ItemType Directory -Force -Path $dirU | Out-Null
        $pathsU = @($namesU | ForEach-Object { Join-Path $dirU $_ })
        $oldBytesU = $fileBytes -join ','
        $setOldU = { foreach ($p in $pathsU) { Remove-Item -LiteralPath "$p.part" -Force -ErrorAction Ignore; [System.IO.File]::WriteAllBytes($p, $fileBytes); Set-FileRecord $p $repoU $shaA 3 } }
        $putPartsU = { param($second) for ($i = 0; $i -lt 3; $i++) { [System.IO.File]::WriteAllBytes("$($pathsU[$i]).part", $(if ($i -eq 1) { [byte[]]$second } else { $newU[$i] })) } }
        $stateU = {
            $recU = (Get-ModelsData).files
            [pscustomobject]@{
                Bytes = @($pathsU | ForEach-Object { if (Test-Path -LiteralPath $_) { ([System.IO.File]::ReadAllBytes($_)) -join ',' } else { 'none' } })
                Shas = @($pathsU | ForEach-Object { [string]$recU[$_].sha256 })
                Parts = @($pathsU | Where-Object { Test-Path -LiteralPath "$_.part" }).Count
                OldLeft = @($pathsU | Where-Object { Test-Path -LiteralPath "$_.forge-old" }).Count
            }
        }
        $oldSetU = { param($u) @($u.Bytes | Where-Object { $_ -ne $oldBytesU }).Count -eq 0 -and @($u.Shas | Where-Object { $_ -ne $shaA }).Count -eq 0 -and $u.OldLeft -eq 0 }
        $keepSiteU = $script:hfSite; $script:hfSite = 'http://127.0.0.1:9'
        try {
            # 1. the second part fails its check: no installed file changes, and the checked first part stays
            & $setOldU; & $putPartsU ([byte[]](0, 0, 0))
            Start-ModelDownload $dU.Models[0] $repoU -Confirmed; & $pumpM
            $u1 = & $stateU
            Assert-Check ((& $oldSetU $u1) -and (Test-Path -LiteralPath "$($pathsU[0]).part")) "an update that stops after the first part keeps the old set (installed: [$($u1.Bytes -join ' | ')], old [$oldBytesU] | records of the old version: $(@($u1.Shas | Where-Object { $_ -eq $shaA }).Count) of 3 | the checked first part stays: $(Test-Path -LiteralPath "$($pathsU[0]).part") | page says: $($ui.ModelsText.Text))"
            # 2. Continue with a good second part: the last check moves all three files, then writes their records
            & $putPartsU $newU[1]
            Start-ModelDownload $dU.Models[0] $repoU -Confirmed; & $pumpM
            $u2 = & $stateU
            $rowU = @(Get-Models $mRoot | Where-Object { $_.Path -eq $pathsU[0] })
            $newOkU = (($u2.Bytes -join '|') -eq (($newU | ForEach-Object { $_ -join ',' }) -join '|')) -and (($u2.Shas -join '|') -eq ($shaU -join '|'))
            Assert-Check ($newOkU -and $u2.Parts -eq 0 -and $u2.OldLeft -eq 0 -and $rowU.Count -eq 1 -and [string]$rowU[0].Mmproj -eq $pathsU[2]) "Continue replaces all files of the update when every file passed (installed: [$($u2.Bytes -join ' | ')] | records of the new version: $newOkU | parts left: $($u2.Parts), old files left: $($u2.OldLeft) | the model box: $($rowU.Count) row, picture file [$([System.IO.Path]::GetFileName([string]$rowU[0].Mmproj))])"
            # 3. a program holds an installed file open: the swap moves nothing, and the page names the file
            & $setOldU; & $putPartsU $newU[1]
            $holdU = [System.IO.File]::Open($pathsU[1], 'Open', 'Read', 'None')
            try { Start-ModelDownload $dU.Models[0] $repoU -Confirmed; & $pumpM } finally { $holdU.Dispose() }
            $u3 = & $stateU
            Assert-Check ((& $oldSetU $u3) -and $u3.Parts -eq 3 -and $ui.ModelsText.Text -clike "*A program uses $($namesU[1])*Continue*") "an update with an installed file in use changes no installed file, and names the file (installed: [$($u3.Bytes -join ' | ')] | old records: $(@($u3.Shas | Where-Object { $_ -eq $shaA }).Count) of 3 | parts kept: $($u3.Parts) | page says: $($ui.ModelsText.Text))"
            # 4. a move fails after the first file moved: the files that moved go back (a stand-in for the move)
            & $setOldU; & $putPartsU $newU[1]
            $keepMoveU = $script:moveFile; $script:moveCallsU = 0
            $script:moveFile = { param([string]$from, [string]$to) $script:moveCallsU++; if ($script:moveCallsU -eq 3) { throw 'a stand-in for a move that fails' }; [System.IO.File]::Move($from, $to) }
            try { Start-ModelDownload $dU.Models[0] $repoU -Confirmed; & $pumpM } finally { $script:moveFile = $keepMoveU }
            $u4 = & $stateU
            Assert-Check ((& $oldSetU $u4) -and $u4.Parts -eq 3 -and $script:moveCallsU -eq 3 -and $ui.ModelsText.Text -clike '*No installed file changed*') "a move that fails puts back the files that moved (moves tried: $($script:moveCallsU) | installed: [$($u4.Bytes -join ' | ')] | parts kept: $($u4.Parts), old files left: $($u4.OldLeft) | page says: $($ui.ModelsText.Text))"
            # 5. a part that changes after its check is not moved: the swap compares its size and time of writing
            & $setOldU; & $putPartsU $newU[1]
            $touchedU = $false
            Start-ModelDownload $dU.Models[0] $repoU -Confirmed
            for ($i = 0; $i -lt 150 -and ($script:step -or $script:steps.Count -or $script:setupBusy); $i++) {
                Start-Sleep -Milliseconds 100; Update-Tasks
                if (-not $touchedU -and $script:dl -and @($script:dl.Checked).Count -eq 1) { [System.IO.File]::WriteAllBytes("$($pathsU[0]).part", [byte[]](6, 6, 6)); $touchedU = $true }
            }
            $u5 = & $stateU
            Assert-Check ($touchedU -and (& $oldSetU $u5) -and $ui.ModelsText.Text -clike '*changed after its check*') "a part that changed after its check is not moved (changed: $touchedU | installed: [$($u5.Bytes -join ' | ')] | page says: $($ui.ModelsText.Text))"
            # 6. the disk check of an update asks for the new files in full: the old files stay until the swap
            & $setOldU
            $needU = Get-DownloadNeed (Get-ModelFileState $dU.Models[0] $repoU).Rows
            Assert-Check ($needU -eq 9) "the disk check of an update counts the new files beside the old ones (need: $needU bytes, want 9)"
        } finally { $script:hfSite = $keepSiteU }
        # the model box: one file name from two owners
        foreach ($o in 'owner-x', 'owner-y') { $dx = Join-Path $mRoot "$o\Dup-GGUF"; New-Item -ItemType Directory -Force -Path $dx | Out-Null; [System.IO.File]::WriteAllBytes((Join-Path $dx 'Dup-Q4.gguf'), $fileBytes) }
        $dupLabels = @(Get-Models $mRoot | Where-Object { $_.Path -like '*Dup-Q4.gguf' } | ForEach-Object Label)
        Assert-Check ($dupLabels.Count -eq 2 -and ($dupLabels -join ' ') -match 'owner-x\\Dup-GGUF' -and ($dupLabels -join ' ') -match 'owner-y\\Dup-GGUF') "the model box shows the folder when two owners have one file name ([$($dupLabels -join ' | ')])"
        # The details are drawn again when what they show changed (review). The hardware facts are fixed,
        # so the fit does not depend on this computer. $paneBtns finds the buttons of the drawn details.
        $script:setupHw = $hwNew; $script:hwKey = $key
        $keepTabD = $script:mTab; $keepSelD = $script:mSelected
        $paneBtns = {
            $out = @(); $todo = [System.Collections.Generic.Stack[object]]::new()
            foreach ($c in $ui.ModelsDetail.Children) { $todo.Push($c) }
            while ($todo.Count) {
                $e = $todo.Pop()
                if ($e -is [Windows.Controls.Button]) { $out += $e }
                elseif ($e -is [Windows.Controls.Panel]) { foreach ($c in $e.Children) { $todo.Push($c) } }
                elseif ($e -is [Windows.Controls.Border] -and $e.Child) { $todo.Push($e.Child) }
            }
            @($out | Where-Object { [string]$_.Content -in 'Download', 'Continue', 'Check it', 'Use this model' })
        }
        try {
            # 1. a download that stops: the details are drawn again, and Continue works (review: the buttons
            #    that were drawn during the download stayed off). Offline: nothing answers at 127.0.0.1:9.
            $repoS = 'owner-s/Stop-GGUF'
            $dS = & $mkD $repoS @(, @('Stop-Q4.gguf', 40, ('5' * 64))); $script:hfCache[$repoS] = $dS
            $dirS = Get-ModelDir $repoS; New-Item -ItemType Directory -Force -Path $dirS | Out-Null
            [System.IO.File]::WriteAllBytes((Join-Path $dirS 'Stop-Q4.gguf.part'), [byte[]]::new(10))
            $script:mTab = 'Search'; $script:mSelected = $repoS; Show-ModelDetail $dS
            $keepSiteS = $script:hfSite; $script:hfSite = 'http://127.0.0.1:9'
            try {
                Start-ModelDownload $dS.Models[0] $repoS -Confirmed
                Show-ModelDetail $dS                  # drawn during the download, as a click on Favorite does
                $busyS = @(& $paneBtns)
                & $pumpM
            } finally { $script:hfSite = $keepSiteS }
            $afterS = @(& $paneBtns)
            $offS = @($busyS | Where-Object { -not $_.IsEnabled }).Count
            $newS = [bool]($afterS.Count -and -not ($busyS -contains $afterS[0]))
            Assert-Check ($busyS.Count -and $offS -eq $busyS.Count -and $newS -and @($afterS | Where-Object { -not $_.IsEnabled }).Count -eq 0 -and [string]$afterS[0].Content -ceq 'Continue') "a download that stops draws the details again, and Continue works (during the download: $($busyS.Count) button(s), $offS off | after: [$((@($afterS | ForEach-Object { "$($_.Content) on=$($_.IsEnabled)" })) -join ', ')], drawn again: $newS | page says: $($ui.ModelsText.Text))"
            # 2. work on the Setup page ends (the test, a tool install, the programs): the 300 ms timer sets
            #    the buttons from $script:setupBusy, also in details that were drawn during that work
            $script:setupBusy = $true; Show-ModelDetail $dS
            $btnT = @(& $paneBtns); $offT = @($btnT | Where-Object { -not $_.IsEnabled }).Count
            $script:setupBusy = $false; Update-DetailButtons
            $onT = @($btnT | Where-Object { $_.IsEnabled }).Count
            $script:setupBusy = $true; Update-DetailButtons
            $offT2 = @($btnT | Where-Object { -not $_.IsEnabled }).Count
            $script:setupBusy = $false; Update-DetailButtons
            Assert-Check ($btnT.Count -and $offT -eq $btnT.Count -and $onT -eq $btnT.Count -and $offT2 -eq $btnT.Count) "the buttons of the details follow the end and the start of other work ($($btnT.Count) button(s): drawn during work, off $offT | work ended, on $onT | work started, off $offT2)"
            # 3. Check it that ends: the details are drawn again with its result
            $repoK = 'owner-k/Kit-GGUF'
            $dK = & $mkD $repoK @(, @('Kit-Q4.gguf', 3, $shaA)); $script:hfCache[$repoK] = $dK
            $dirK = Get-ModelDir $repoK; New-Item -ItemType Directory -Force -Path $dirK | Out-Null
            [System.IO.File]::WriteAllBytes((Join-Path $dirK 'Kit-Q4.gguf'), $fileBytes)
            $script:mSelected = $repoK; Show-ModelDetail $dK
            $checkK = @(& $paneBtns | Where-Object { [string]$_.Content -ceq 'Check it' }).Count
            Start-ModelCheck $dK.Models[0] $repoK; & $pumpM
            $leftK = @(& $paneBtns)
            Assert-Check ($checkK -eq 1 -and $leftK.Count -eq 0) "Check it draws the details again with its result (Check it before: $checkK | buttons after, for a ready model: [$((@($leftK | ForEach-Object Content)) -join ', ')])"
            # 4. a new models folder: the details of the selected model are drawn again for that folder
            #    (review: they still said ready for a model of the old folder)
            $script:mSelected = $repoA; Show-ModelDetail $dA
            $readyA = @(& $paneBtns).Count -eq 0
            $emptyDir = Join-Path $mRoot 'empty'; New-Item -ItemType Directory -Force -Path $emptyDir | Out-Null
            $keepUS = ${function:Update-Setup}; $keepShown = $script:setupShown; $script:usCalls = 0
            try {
                ${function:Update-Setup} = { $script:usCalls++ }
                $script:setupShown = $true
                Set-ModelsDir $emptyDir
            } finally { ${function:Update-Setup} = $keepUS; $script:setupShown = $keepShown }
            $dlA = @(& $paneBtns | Where-Object { [string]$_.Content -ceq 'Download' }).Count
            Assert-Check ($readyA -and $dlA -eq 1) "a new models folder draws the details again (ready in the old folder: $readyA | Download buttons in the empty folder: $dlA)"
            # 5. the Setup page counts the models in the box and names the folder: it is drawn again too
            Assert-Check ($script:usCalls -eq 1) "a new models folder draws the Setup page again when it was open (calls: $($script:usCalls))"
            # 6. the Local tab: a new models folder shows no file of the old folder (its "Use this model" did
            #    nothing, as the box has only the models of the new folder)
            $script:ModelsDir = $mRoot; Update-Models
            $script:mTab = 'Local'; Select-Model $oldFile
            $useBefore = @(& $paneBtns | Where-Object { [string]$_.Content -ceq 'Use this model' }).Count
            Set-ModelsDir $emptyDir
            $useAfter = @(& $paneBtns | Where-Object { [string]$_.Content -ceq 'Use this model' }).Count
            Assert-Check ($useBefore -eq 1 -and $useAfter -eq 0) "a new models folder draws the Local details again (Use this model for a file of the old folder: before $useBefore | after $useAfter)"
            # 7. an update or a build of llama.cpp, or another step: the buttons are off, as their click refuses
            #    then (review: they were on during a build, and each click failed)
            $keepUpdU = $script:upd
            try {
                $script:mTab = 'Search'; $script:mSelected = $repoS
                $script:upd = 'building'; Show-ModelDetail $dS
                $btnU = @(& $paneBtns); $drawnU = @($btnU | Where-Object { -not $_.IsEnabled }).Count
                Start-ModelDownload $dS.Models[0] $repoS -Confirmed; $refusedU = $ui.ModelsText.Text -clike 'Another task runs now*'
                $script:upd = 'current'; Update-DetailButtons; $onU = @($btnU | Where-Object { $_.IsEnabled }).Count
                $script:step = [pscustomobject]@{ Show = 'a made-up step' }; Update-DetailButtons; $offU = @($btnU | Where-Object { -not $_.IsEnabled }).Count
            } finally { $script:upd = $keepUpdU; $script:step = $null; Update-DetailButtons }
            Assert-Check ($btnU.Count -and $drawnU -eq $btnU.Count -and $refusedU -and $onU -eq $btnU.Count -and $offU -eq $btnU.Count) "the buttons of the details are off during a build or another step, as their click refuses then ($($btnU.Count) button(s): drawn during a build, off $drawnU | the click refuses: $refusedU | the build ended, on $onU | a step runs, off $offU)"
            # 8. a build that Setup follows runs with no setupBusy: a new models folder does not draw the Setup
            #    page then, as Check again does not (review of 9d43f0d)
            $keepUS8 = ${function:Update-Setup}; $keepShown8 = $script:setupShown; $keepFollow8 = $script:setupFollow; $script:usCalls8 = 0
            try {
                ${function:Update-Setup} = { $script:usCalls8++ }
                $script:setupShown = $true; $script:setupFollow = $true
                Set-ModelsDir $mRoot
            } finally { ${function:Update-Setup} = $keepUS8; $script:setupShown = $keepShown8; $script:setupFollow = $keepFollow8 }
            Assert-Check ($script:usCalls8 -eq 0 -and $script:ModelsDir -eq $mRoot) "a new models folder does not draw the Setup page while a build that Setup follows runs (calls: $($script:usCalls8) | folder changed: $($script:ModelsDir -eq $mRoot))"
        } finally {
            $script:mTab = $keepTabD; $script:mSelected = $keepSelD
            if (-not $script:dl) { $script:setupBusy = $false }
            $ui.ModelsDetail.Children.Clear(); $script:mShown = ''; $script:mActionBtns.Clear()
            $ui.ModelsDirText.Text = "Models folder: $keepMd"
        }
    } finally {
        foreach ($k in $repoA, $repoB, $repoC, $repoD, 'owner-e/Keep-GGUF', 'owner-f/Pic-GGUF', 'owner-g/Swap-GGUF', 'owner-s/Stop-GGUF', 'owner-k/Kit-GGUF') { [void]$script:hfCache.Remove($k) }
        $script:otherSource.Clear()
        $script:ModelsDir = $keepMd; $script:modelsFile = $keepMf3; Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $keepSelM) { $ui.ModelBox.SelectedIndex = $i; break } }
        Remove-Item -LiteralPath $mRoot -Recurse -Force -ErrorAction Ignore
        Remove-Item -LiteralPath $tempMf3 -Force -ErrorAction Ignore
    }
    $pumpHf = { param($max) for ($i = 0; $i -lt $max -and ($script:hfJobs.Count -or $script:fitQueue.Count); $i++) { Start-Sleep -Milliseconds 100; Update-HfJobs } }
    if ($script:setupSim['mrepo']) {
        try {
            $mr = @(Get-HfModels $script:setupSim['mrepo']); $hwR = Get-Hardware ([System.IO.Path]::GetPathRoot($env:SystemRoot))
            "files of $($script:setupSim['mrepo']): $(($mr | ForEach-Object { '{0} {1:N0} GB x{2} [{3}]' -f $_.Name, ($_.Bytes / 1GB), $_.Files.Count, (Get-ModelFit $_.Bytes $hwR.VramMiB $hwR.RamGB).State }) -join ' | ') || picture file: $($script:hfCache[$script:setupSim['mrepo']].Mmproj.name)"
        } catch { "mrepo failed: $_" }
    }
    if ($script:setupSim['mtest']) {
        # the real page: the Coding tab, the fit of each model, then the details of the first one
        try {
            $script:setupHw = Get-Hardware ([System.IO.Path]::GetPathRoot($env:SystemRoot))
            Open-ModelsTab 'Coding'; & $pumpHf 400
            $states = @($script:mItems | ForEach-Object { Get-ListState $_.Repo $script:setupHw } | Group-Object | ForEach-Object { "$($_.Name) $($_.Count)" }) -join ', '
            "models page, Coding: $($script:mItems.Count) models | $states | more pages: $([bool]$script:mCursor) | status: $($ui.ModelsText.Text)"
            "first three: $(($script:mItems | Select-Object -First 3 | ForEach-Object { "$($_.Repo) tools=$($_.Flags.Tools)" }) -join ' | ')"
            Select-Model $script:mItems[0].Repo; & $pumpHf 200
            $dd = $script:hfCache[$script:mItems[0].Repo]
            $ddx = Get-ExcerptText $dd.Repo
            "details of $($dd.Repo): licence [$($dd.License)] | $($dd.Models.Count) files | description $($ddx.Length) characters: [$($ddx.Substring(0, [Math]::Min(90, $ddx.Length)))] | shown: $($script:mExcerpt.Text -eq $ddx) | rows drawn: $($ui.ModelsDetail.Children.Count)"
            Open-ModelsTab 'Trending'; & $pumpHf 400; $nTrend = $script:mItems.Count
            Open-ModelsTab 'Search' 'cellgemma e4b'; & $pumpHf 400
            "other tabs: Trending $nTrend | Search 'cellgemma e4b' $($script:mItems.Count): $(($script:mItems | Select-Object -First 2 | ForEach-Object { $_.Repo }) -join ', ') | On this computer: $(@(Get-LocalModels).Count)"
            # a late answer for another tab writes nothing
            Open-ModelsTab 'Likes'; Open-ModelsTab 'Local'; & $pumpHf 100
            "after a fast change to On this computer: list rows $($ui.ModelsList.Children.Count) = local models $(@(Get-LocalModels).Count) | open requests $($script:hfJobs.Count)"
        } catch { "models page test failed: $_" }
        $script:mTab = ''
    }
    # The live tests use a temp models folder and a temp programs folder. These put the folders, the
    # selected model and the server program back after the test, also when a download fails.
    function Invoke-WithTempModels([scriptblock]$body) {
        $keepModels = $script:ModelsDir; $keepSel = [string]$ui.ModelBox.SelectedItem.Path
        $tempModels = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-hftest-' + [guid]::NewGuid().ToString('N'))
        $keepMfT = $script:modelsFile; $tempMfT = $tempModels + '.json'
        $script:ModelsDir = $tempModels; $script:modelsFile = $tempMfT
        try { & $body }
        finally {
            # only the temp folder and the temp models file of this test go, whatever the variables hold now
            try { Remove-Item -LiteralPath $tempModels -Recurse -Force -ErrorAction Stop } catch { }
            try { Remove-Item -LiteralPath $tempMfT -Force -ErrorAction Stop } catch { }
            $script:modelsFile = $keepMfT
            $script:ModelsDir = $keepModels; Update-Models
            for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $keepSel) { $ui.ModelBox.SelectedIndex = $i; break } }
        }
    }
    function Invoke-WithTempPrograms([scriptblock]$body) {
        $keepDir = $script:ProgramsDir; $keepExe = $script:ServerExe
        $tempPrograms = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-dltest-' + [guid]::NewGuid().ToString('N'))
        $script:ProgramsDir = $tempPrograms
        New-Item -ItemType Directory -Force -Path $tempPrograms | Out-Null
        try { & $body }
        finally {
            # only the temp folder of this test goes, whatever the programs folder is now
            try { Remove-Item -LiteralPath $tempPrograms -Recurse -Force -ErrorAction Stop } catch { }
            $script:ProgramsDir = $keepDir; $script:ServerExe = $keepExe; Set-ServerExe
        }
    }
    # A download that fails. Two made-up models in a temp folder, the second one selected, so the check
    # does not depend on this computer; the failing test first empties the model box, as a download does.
    $realModels = $script:ModelsDir; $realSel = [string]$ui.ModelBox.SelectedItem.Path; $realProg = $script:ProgramsDir; $realExe = $script:ServerExe
    $fakeModels = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-test-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $fakeModels | Out-Null
    foreach ($n in 'fake-a.gguf', 'fake-b.gguf') { [System.IO.File]::WriteAllBytes((Join-Path $fakeModels $n), [byte[]](1, 2, 3)) }
    try {
        $script:ModelsDir = $fakeModels; Update-Models; $ui.ModelBox.SelectedIndex = 1
        $selBefore = [string]$ui.ModelBox.SelectedItem.Path
        try { Invoke-WithTempModels { Update-Models; throw 'a download that fails' } } catch { }
        $selAfter = [string]$ui.ModelBox.SelectedItem.Path
        Assert-Check ($script:ModelsDir -eq $fakeModels -and $selBefore -and $selAfter -eq $selBefore) "a failed model download puts the models folder and the selected model back (folder [$([System.IO.Path]::GetFileName($script:ModelsDir))], model [$([System.IO.Path]::GetFileName($selAfter))])"
        try { Invoke-WithTempPrograms { throw 'a download that fails' } } catch { }
        Assert-Check ($script:ProgramsDir -eq $realProg -and $script:ServerExe -eq $realExe) "a failed programs download puts the programs folder and the server program back (folder [$($script:ProgramsDir)])"
    } finally {
        $script:ProgramsDir = $realProg; $script:ServerExe = $realExe
        $script:ModelsDir = $realModels; Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $realSel) { $ui.ModelBox.SelectedIndex = $i; break } }
        Remove-Item -LiteralPath $fakeModels -Recurse -Force -ErrorAction Ignore
    }
    if ($script:setupSim['hftest']) {
        # a real file list, and a real download of the smallest model into a temp folder
        try {
            $real = @(Get-HfModels $script:setupSim['hftest'])
            "hf lookup ($($script:setupSim['hftest'])): $($real.Count) models, smallest $($real[0].Name) $([math]::Round($real[0].Bytes / 1MB)) MB"
            Invoke-WithTempModels {
                $script:setupHw = Get-Hardware ([System.IO.Path]::GetTempPath())
                $waitDl = { for ($i = 0; $i -lt 6000 -and ($script:step -or $script:setupBusy); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks; Update-SetupProgress } }
                Start-ModelDownload $real[0] $script:setupSim['hftest'] -Confirmed; & $waitDl
                $got = @(Get-ChildItem -LiteralPath $ModelsDir -Recurse -File -ErrorAction Ignore)
                "hf download test: files [$(($got | ForEach-Object { "$($_.Name) $([math]::Round($_.Length / 1MB)) MB" }) -join ', ')] | page says: $($ui.ModelsText.Text)"
                "hf download test state: $(((Get-ModelFileState $real[0] $script:setupSim['hftest']).Rows | ForEach-Object { "$($_.Name)=$($_.State)" }) -join ', ') | folder: $((Get-ModelFileState $real[0] $script:setupSim['hftest']).Dir.Substring($ModelsDir.Length))"
                if ($got.Count) {
                    # the case of a stop during the checksum: the part file is complete. The next run must go to the check.
                    $logBefore = $ui.UpdLog.Text.Length
                    Move-Item -LiteralPath $got[0].FullName -Destination ($got[0].FullName + '.part')
                    Start-ModelDownload $real[0] $script:setupSim['hftest'] -Confirmed; & $waitDl
                    $logNew = $ui.UpdLog.Text.Substring($logBefore)
                    "a complete part file: downloaded again: $($logNew -match '> download ') | checked: $($logNew -match 'size and checksum are correct') | the model file is back: $(Test-Path -LiteralPath $got[0].FullName) | page says: $($ui.ModelsText.Text)"
                    # a part file that is damaged: the checksum must refuse it and remove it
                    Move-Item -LiteralPath $got[0].FullName -Destination ($got[0].FullName + '.part')
                    $fs = [System.IO.File]::Open($got[0].FullName + '.part', 'Open', 'ReadWrite'); $fs.Position = 1000; $fs.WriteByte(1); $fs.WriteByte(2); $fs.Close()
                    Start-ModelDownload $real[0] $script:setupSim['hftest'] -Confirmed; & $waitDl
                    "a damaged file: part removed: $(-not (Test-Path -LiteralPath ($got[0].FullName + '.part'))) | no model file: $(-not (Test-Path -LiteralPath $got[0].FullName)) | page says: $($ui.ModelsText.Text)"
                    Start-ModelDownload $real[0] $script:setupSim['hftest'] -Confirmed; & $waitDl
                    $got = @(Get-ChildItem -LiteralPath $ModelsDir -Recurse -File -Filter '*.gguf' -ErrorAction Ignore)
                }
                if ($script:setupSim['runtest'] -and $got.Count) {
                    # the real test, on the CPU (-ngl 0), with the small model that was just downloaded
                    # runtest=gpu: no forced layer count, so llama.cpp fits the model to the free GPU memory
                    Start-SetupTest $got[0].FullName $(if ($script:setupSim['runtest'] -eq 'gpu') { -1 } else { 0 })
                    for ($i = 0; $i -lt 3000 -and $script:test; $i++) { Start-Sleep -Milliseconds 200; Update-SetupTest }
                    "setup test rows: $(($script:testRows | ForEach-Object { "[$($_.State)] $($_.Name): $($_.Detail)" }) -join ' || ')"
                    "setup test end: $($ui.SetupText.Text) | test server still runs: $($script:testRunner.Running) | suggested: ngl $($script:testSettings.Ngl) moe $($script:testSettings.Moe) threads $($script:testSettings.Threads)"
                    $rep = Get-SetupReport
                    "setup report: $(@($rep -split "`n").Count) lines | has the test: $($rep -match 'The model answered') | has a key word: $($rep -match 'api[-_ ]?key\s*[:=]')"
                }
            }
        } catch { "hf test failed: $_" }
    }
    "ready backend: nvidia $(Get-ReadyBackend 'nvidia') | amd $(Get-ReadyBackend 'amd') | intel $(Get-ReadyBackend 'intel') | none $(Get-ReadyBackend 'none')"
    if ($script:setupSim['dltest']) {
        # a real download of the small CPU programs into a temp folder, through the real steps
        Invoke-WithTempPrograms {
            try { $relReal = Get-ReleaseDownloads 'cuda'; "release lookup: $($relReal.Release) -> $($relReal.Tag) | cuda files: $(($relReal.Assets | ForEach-Object { $_.name }) -join ', ')" } catch { "release lookup failed: $_" }
            Start-ProgramsDownload $script:setupSim['dltest'] -Confirmed
            for ($i = 0; $i -lt 1800 -and ($script:step -or $script:setupBusy); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks; Update-SetupProgress }
            $got = Join-Path $script:ProgramsDir 'bin\llama-server.exe'
            "download test ($($script:setupSim['dltest'])): server program there: $(Test-Path -LiteralPath $got) | it says: $(if (Test-Path -LiteralPath $got) { Get-ToolLine $got '--version' }) | note: $(Get-Content -LiteralPath (Join-Path $script:ProgramsDir 'release.txt') -ErrorAction Ignore) | temp files left: $(@(Get-ChildItem -LiteralPath $script:ProgramsDir -Directory | Where-Object { $_.Name -in 'download', 'bin.new' }).Count) | page says: $($ui.SetupText.Text)"
            if (Test-Path -LiteralPath $got) { "sees the GPU: cuda $(Test-ProgramsSeeGpu $got 'cuda') | vulkan $(Test-ProgramsSeeGpu $got 'vulkan') | cpu kind needs none $(Test-ProgramsSeeGpu $got 'cpu')" }
            if (Test-Path -LiteralPath $got) { "download test devices: $((& $got --list-devices 2>&1 | ForEach-Object { "$_".Trim() } | Where-Object { $_ -match 'CUDA|Vulkan|Available devices|error' }) -join ' / ')" }
            if (Test-Path -LiteralPath $got) {
                $parsed = @(Read-DeviceList (Get-ToolOutput $got @('-lv', '5', '--list-devices') 30000))
                "parsed devices: [$(($parsed | ForEach-Object { '{0}{1}={2} {3} MiB{4}' -f $_.Backend, $_.Index, $_.Name, $_.TotalMiB, $(if ($_.Integrated) { ' (in the processor)' }) }) -join ' | ')] | used: [$((Select-UsedDevices $parsed | ForEach-Object { $_.Name }) -join ' + ')]"
                $gd = Get-GpuDevices $got
                "device list of the downloaded programs: $($gd.List.Count) devices, kept for the session: $($script:devCache.ContainsKey((Get-ProgramKey $got)))"
                # a swap that fails: a file held open in bin stops the move of the folder. Setup must not stay busy.
                $hold = [System.IO.File]::Open($got, 'Open', 'Read', 'None')
                try {
                    Start-ProgramsDownload $script:setupSim['dltest'] -Confirmed
                    for ($i = 0; $i -lt 1800 -and ($script:step -or $script:setupBusy); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks; Update-SetupProgress }
                    "a swap that fails: busy after it $($script:setupBusy) | a step runs $([bool]$script:step) | page says: $($ui.SetupText.Text) | the old programs are in place: $(Test-Path -LiteralPath $got) | temp folders left: $(@(Get-ChildItem -LiteralPath $script:ProgramsDir -Directory | Where-Object { $_.Name -in 'download', 'bin.new' }).Count)"
                } finally { $hold.Close() }
            }
        }
        "after the test the server program is: $($script:ServerExe)"
    }
    "setup disk: $(Get-SetupDiskNeed $r1 $false $false) GB with all open | $(Get-SetupDiskNeed $r1 $true $true) GB for the tool only"
    $hwReal = Get-Hardware ([System.IO.Path]::GetPathRoot($env:SystemRoot)); $rowsReal = Get-SetupTools $hwReal
    "setup hardware: $($hwReal.Maker) | $(Format-Hardware $hwReal) | llama.cpp can use a GPU: $($hwReal.Offload)"
    $dl1 = @(Read-DeviceList "Available devices:`n  CUDA0: NVIDIA GeForce RTX 5070 (12199 MiB, 11035 MiB free)`n  Vulkan1: AMD Radeon(TM) Graphics (2048 MiB, 1900 MiB free)`n  SYCL0: Intel(R) Arc(TM) Graphics`n")
    $vkText = "0.00.329.019 D ggml_vulkan: Found 2 Vulkan devices:`n0.00.332.966 D ggml_vulkan: 0 = NVIDIA GeForce RTX 5070 (NVIDIA) | uma: 0 | rebar: 1 | fp16: 1`n0.00.336.146 D ggml_vulkan: 1 = AMD Radeon(TM) Graphics (AMD proprietary driver) | uma: 1 | rebar: 1`nAvailable devices:`n  Vulkan0: NVIDIA GeForce RTX 5070 (11943 MiB, 11175 MiB free)`n  Vulkan1: AMD Radeon(TM) Graphics (78173 MiB, 74264 MiB free)`n"
    $vk = @(Read-DeviceList $vkText)
    "vulkan devices: [$(($vk | ForEach-Object { '{0}{1} in the processor: {2}' -f $_.Backend, $_.Index, $_.Integrated }) -join ' | ')] | used with a card: [$((Select-UsedDevices $vk | ForEach-Object { $_.Name }) -join ' + ')] | used with no card: [$((Select-UsedDevices @($vk[1]) | ForEach-Object { $_.Name }) -join ' + ')]"
    "device list: $(($dl1 | ForEach-Object { '{0}{1}={2} {3} MiB' -f $_.Backend, $_.Index, $_.Name, $_.TotalMiB }) -join ' | ') | header only: $(@(Read-DeviceList 'Available devices:').Count)"
    $ctl = @([pscustomobject]@{ Name = 'AMD Radeon(TM) Graphics'; AdapterCompatibility = 'Advanced Micro Devices, Inc.' }, [pscustomobject]@{ Name = 'NVIDIA GeForce RTX 5070'; AdapterCompatibility = 'NVIDIA' })
    "gpu name with the GPU of the processor first: nvidia -> $(Select-GpuName $ctl 'nvidia') | amd -> $(Select-GpuName $ctl 'amd') | none -> $(Select-GpuName $ctl 'none')"
    "test start: auto [$((Get-TestArgs 'C:\m.gguf' 5001) -join ' ')] | forced [$((Get-TestArgs 'C:\m.gguf' 5001 0) -join ' ')] | with --no-agent [$((Get-TestArgs 'C:\m.gguf' 5001 -1 $true) -join ' ')]"
    # The Setup test server gets no llama.cpp setting from the environment of Forge (review finding 1).
    # A child of the real runner, with the environment of the test, prints what it sees.
    $keepToolsEnv = $env:LLAMA_ARG_TOOLS; $env:LLAMA_ARG_TOOLS = 'get_info'
    try {
        $envRunner = [LlamaProcRunner]::new()
        $envRunner.Start($env:ComSpec, [string[]]@('/d', '/c', 'set LLAMA_'), [System.IO.Path]::GetTempPath(), '', (Get-TestEnv))
        $seenEnv = [System.Collections.Generic.List[string]]::new(); $envLine = $null
        for ($i = 0; $i -lt 100 -and ($envRunner.Running -or $seenEnv.Count -eq 0); $i++) { Start-Sleep -Milliseconds 50; while ($envRunner.Lines.TryDequeue([ref]$envLine)) { $seenEnv.Add($envLine) } }
        $badEnv = @($seenEnv | Where-Object { $_ -match '^LLAMA_(ARG_|API_KEY)' })
        Assert-Check ($seenEnv.Count -gt 0 -and $badEnv.Count -eq 0) "the Setup test server gets no llama.cpp settings from the environment (the child saw [$($seenEnv -join ' | ')])"
    } finally { $env:LLAMA_ARG_TOOLS = $keepToolsEnv }
    $toolsRows = foreach ($c in 403, 200, 404, 401, 0) { (Get-TestToolsRow $c).State }
    Assert-Check (($toolsRows -join ' ') -ceq 'ok failed failed failed failed') "the Setup test goes on only when /tools answers 403 (403, 200, 404, 401, none -> $($toolsRows -join ', '))"
    $optRows = @((Test-OptionAccepted "version: 1.1.1-dev (build 13039, commit e07f2c6cb)`nbuilt with MSVC"), (Test-OptionAccepted 'error: invalid argument: --no-agent'), (Test-OptionAccepted ''))
    Assert-Check (($optRows -join ' ') -ceq 'True False False') "an option counts as known only when the program prints its version ($($optRows -join ', '))"
    # Review of pull request #3, item 1: llama-server reads the word after an option that takes a value as that value
    # (common/arg.cpp), so "--fit-target --version" stops with "invalid stoull argument". Test-ServerOption gives such
    # an option a sample value. The real Test-ServerOption and Remove-UnknownFitTarget run; Get-ToolOutput is a stand-in
    # that answers as llama-server does, and Get-ProgramKey gives a key with no file.
    $keepTo = @{ Tool = ${function:Get-ToolOutput}; Key = ${function:Get-ProgramKey}; Cache = $script:optionCache }
    $to = [ordered]@{}; $toErr = ''
    try {
        $script:optionCache = @{}; $script:toCalls = [System.Collections.Generic.List[string]]::new()
        ${function:Get-ProgramKey} = { param([string]$exe) "key of $exe" }
        ${function:Get-ToolOutput} = { param([string]$exe, [string[]]$arguments, [int]$ms = 8000) $script:toCalls.Add($arguments -join ' ')
            if ($arguments.Count -ge 2 -and $arguments[0] -ceq '--fit-target' -and $arguments[1] -ceq '--version') { return "error while handling argument `"--fit-target`": invalid stoull argument" }
            "version: 1.1.1-dev (build 13039, commit e07f2c6cb)`nbuilt with MSVC" }
        $toExe = 'C:\forge-test\llama-server.exe'
        $to.Kept = (Remove-UnknownFitTarget ([string[]]@('-m', 'x.gguf', '--fit-target', '512', '-c', '4096')) $toExe 'Start') -join ' '
        $to.Again = (Remove-UnknownFitTarget ([string[]]@('--fit-target', '256')) $toExe 'The speed test') -join ' '
        $to.NoValue = "$(Test-ServerOption $toExe '--no-agent') $(Test-ServerOption $toExe '--no-agent')"
        # the answer with a value is not the answer with none: the key of the cache has the value
        $to.Bare = "$(Test-ServerOption $toExe '--fit-target')"
        $to.Calls = $script:toCalls -join ' | '
    } catch { $toErr = "$_" } finally {
        ${function:Get-ToolOutput} = $keepTo.Tool; ${function:Get-ProgramKey} = $keepTo.Key; $script:optionCache = $keepTo.Cache
    }
    $toWant = [ordered]@{ Kept = '-m x.gguf --fit-target 512 -c 4096'; Again = '--fit-target 256'; NoValue = 'True True'; Bare = 'False'; Calls = '--fit-target 1024 --version | --no-agent --version | --fit-target --version' }
    $toDiff = @($toWant.Keys | Where-Object { [string]$to[$_] -cne [string]$toWant[$_] } | ForEach-Object { "$_ [$($to[$_])], want [$($toWant[$_])]" })
    Assert-Check (-not $toErr -and $toDiff.Count -eq 0) "an option that takes a value is asked with a sample value, one time for each program (item 1 of the review; error: [$toErr] | differs: $($toDiff -join ' ; '))"
    # The same on the real program, when there is one: the answer for --fit-target agrees with its --help text. An old
    # build that does not know the option passes too. With no program nothing is compared. A program that is here
    # but gives no help text fails: then nothing was compared, and the check must not pass.
    $fitHelp = if ($script:ServerExe -and (Test-Path -LiteralPath $script:ServerExe)) { Get-ToolOutput $script:ServerExe @('--help') 15000 } else { $null }
    if ($null -eq $fitHelp) { Assert-Check $true 'the answer for --fit-target agrees with --help (no llama-server here: not compared)' }
    elseif ($fitHelp -notmatch '(?m)^\s*-h,\s+--help') { Assert-Check $false 'the answer for --fit-target agrees with --help (this llama-server gave no help text, so nothing was compared)' }
    else {
        $fitInHelp = $fitHelp -match '--fit-target(?![\w-])'; $fitKnown = Test-ServerOption $script:ServerExe '--fit-target' '1024'
        Assert-Check ($fitInHelp -eq $fitKnown) "the answer for --fit-target agrees with --help of this llama-server (in the help text: $fitInHelp | Test-ServerOption: $fitKnown)"
    }
    # Review of pull request #3, item 4: brackets in the name of the models folder or of a model. PowerShell reads "[" and
    # "]" in a -Path or a -like pattern as a pattern: "Models [fast]" matches "Models f", and not itself. Get-Models lists
    # the models of the folder itself, the part count of a split model with "[" in its name is right, the signature of the
    # folder has the same files, and Update-Models puts the models in the box. The folders are made with .NET, not with a
    # -Path. Then the folder step of Start-ModelDownload (New-Item -Path) in such a folder, with no network.
    $bkRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-test-' + [guid]::NewGuid().ToString('N'))
    $bkDir = Join-Path $bkRoot 'Models [fast]'
    $keepBk = @{ Dir = $script:ModelsDir; Sel = [string]$ui.ModelBox.SelectedItem.Path; Sig = $script:modelsSignature }
    $bk = [ordered]@{}; $bkErr = ''
    try {
        foreach ($d in $bkDir, (Join-Path $bkRoot 'Models f')) { [void][System.IO.Directory]::CreateDirectory($d) }
        foreach ($n in 'Fast-Q4.gguf', 'Big [x]-00001-of-00002.gguf', 'Big [x]-00002-of-00002.gguf') { [System.IO.File]::WriteAllBytes((Join-Path $bkDir $n), [byte[]](1, 2, 3)) }
        [System.IO.File]::WriteAllBytes((Join-Path $bkRoot 'Models f\Other-Q4.gguf'), [byte[]](1, 2, 3))
        # a folder whose pattern matches no other folder: Test-Path of the pattern says False for it
        [void][System.IO.Directory]::CreateDirectory((Join-Path $bkRoot 'Alone [q]')); [System.IO.File]::WriteAllBytes((Join-Path $bkRoot 'Alone [q]\Solo-Q4.gguf'), [byte[]](1, 2, 3))
        $bk.Alone = (@(Get-Models (Join-Path $bkRoot 'Alone [q]') | ForEach-Object { $_.Name }) -join ' | ')
        $bkList = @(Get-Models $bkDir)
        $bk.Names = (@($bkList | ForEach-Object { $_.Name } | Sort-Object) -join ' | ')
        $bk.Parts = [string](@($bkList | Where-Object { $_.Name -ceq 'Big [x]' }) | ForEach-Object { $_.Label -replace '^.*, (\d+) parts?\).*$', '$1' })
        $bkSig = @((Get-ModelsSignature $bkDir) -split "`n" | Where-Object { $_ } | ForEach-Object { ($_ -split '\|')[0] })
        $bk.Signature = "$($bkSig.Count) files | the models are in it: $(@($bkList | Where-Object { $bkSig -contains $_.Path }).Count) of $($bkList.Count)"
        $script:ModelsDir = $bkDir; Update-Models
        $bk.Box = (@($ui.ModelBox.Items | ForEach-Object { $_.Name } | Sort-Object) -join ' | ')
        # the folder step of Start-ModelDownload: the same call, in the folder of a model under "Models [fast]"
        $bkNew = Join-Path $bkDir 'owner\Fast-GGUF'
        New-Item -ItemType Directory -Force -Path $bkNew | Out-Null
        $bk.NewFolder = "$([System.IO.Directory]::Exists($bkNew)) | folders under the root: $(@([System.IO.Directory]::GetDirectories($bkRoot, '*', 'AllDirectories') | ForEach-Object { $_.Substring($bkRoot.Length + 1) } | Sort-Object) -join ', ')"
    } catch { $bkErr = "$_" } finally {
        $script:ModelsDir = $keepBk.Dir; Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $keepBk.Sel) { $ui.ModelBox.SelectedIndex = $i; break } }
        if ([System.IO.Directory]::Exists($bkRoot)) { [System.IO.Directory]::Delete($bkRoot, $true) }
    }
    $bkWant = [ordered]@{ Alone = 'Solo-Q4'; Names = 'Big [x] | Fast-Q4'; Parts = '2'; Signature = '3 files | the models are in it: 2 of 2'; Box = 'Big [x] | Fast-Q4'
        NewFolder = 'True | folders under the root: Alone [q], Models [fast], Models [fast]\owner, Models [fast]\owner\Fast-GGUF, Models f' }
    $bkDiff = @($bkWant.Keys | Where-Object { [string]$bk[$_] -cne [string]$bkWant[$_] } | ForEach-Object { "$_ [$($bk[$_])], want [$($bkWant[$_])]" })
    Assert-Check (-not $bkErr -and $bkDiff.Count -eq 0) "a models folder and a model with brackets in the name: the list, the part count, the signature, the box and a download folder (item 4 of the review; error: [$bkErr] | differs: $($bkDiff -join ' ; '))"
    # Finding 9: llama.cpp writes the numbers of a split model with %05d, so only ASCII digits make a split name. Regex \d
    # also takes other digits, such as the full-width digits (U+FF10 to U+FF19). A file whose count or part number has
    # such digits is one model with its own name. The names are made from character codes: this file stays ASCII.
    $fwDigits = { param([string]$ascii) -join @($ascii.ToCharArray() | ForEach-Object { [char](0xFF10 + [int][string]$_) }) }
    $fwRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-test-' + [guid]::NewGuid().ToString('N'))
    $fwSeen = ''; $fwWant = ''; $fwErr = ''; $fwFacts = ''
    try {
        [void][System.IO.Directory]::CreateDirectory($fwRoot)
        $fwNames = @(('Wide-00001-of-' + (& $fwDigits '00002')), ('Wide2-' + (& $fwDigits '00002') + '-of-00002'))
        foreach ($n in $fwNames) { [System.IO.File]::WriteAllBytes((Join-Path $fwRoot ($n + '.gguf')), [byte[]](1, 2, 3)) }
        $fwSeen = (@(Get-Models $fwRoot | ForEach-Object { $n = $_.Label -replace '^.*, (\d+) parts?\).*$', '$1'; $_.Name + ' (' + $n + ')' } | Sort-Object) -join ' | ')
        $fwWant = (@($fwNames | ForEach-Object { "$_ (1)" } | Sort-Object) -join ' | ')
        # the C# half (LaunchCheck.Split): the checks before a start throw nothing for such a file, and it stands alone
        $fwFacts = (@(foreach ($n in $fwNames) { try { $lf = Get-LaunchFacts 'Start' (Join-Path $fwRoot ($n + '.gguf')); "$($lf.ModelThere) $(@($lf.MissingParts).Count)" } catch { 'threw' } }) -join ' | ')
    } catch { $fwErr = "$_" } finally { if ([System.IO.Directory]::Exists($fwRoot)) { [System.IO.Directory]::Delete($fwRoot, $true) } }
    Assert-Check (-not $fwErr -and $fwSeen -ceq $fwWant -and $fwFacts -ceq 'True 0 | True 0') "a file name with digits that are not ASCII in its part numbers is one model with its own name, and the checks before a start throw nothing for it (finding 9; error: [$fwErr] | start checks: [$fwFacts], want [True 0 | True 0] | seen: [$($fwSeen.Length) chars, $(@($fwSeen -split ' \| ').Count) models], want [$($fwWant.Length) chars, 2 models] | equal: $($fwSeen -ceq $fwWant))"
    # Find the fastest settings (plan claim 1, LC-1.1 to 1.5), offline: the arguments of each set, the speed, the
    # memory, Use. The sets come from SpeedPlan (src\SpeedPlan.cs, unit tests in SpeedPlanTests.cs).
    $keepSpeed = @{ Ctx = $ui.CtxBox.Text; Ngl = $ui.NglBox.Text; Moe = $ui.MoeBox.Text; Ub = $ui['T_UBatch'].Text; Fa = $ui.FaChk.IsChecked; K = $ui['T_CacheTypeK'].SelectedIndex; V = $ui['T_CacheTypeV'].SelectedIndex; Fit = $ui['T_FitTarget'].Text }
    try {
        $ui.CtxBox.Text = '64768'; $ui.NglBox.Text = '99'; $ui.MoeBox.Text = '32'; $ui['T_UBatch'].Text = ''; $ui.FaChk.IsChecked = $false; $ui['T_CacheTypeK'].SelectedIndex = 0; $ui['T_CacheTypeV'].SelectedIndex = 0; $ui['T_FitTarget'].Text = '2048'
        $baseT = @('-m', 'C:\m\Big.gguf', '--jinja', '-c', '64768', '-ngl', '99', '--n-cpu-moe', '32', '-t', '12', '--fit-target', '2048', '--host', '127.0.0.1', '--port', '8080', '--metrics')
        $planT = [System.Collections.Generic.List[SpeedRow]]::new()
        $setF = [SpeedPlan]::Next($planT, '99', '32', $true)
        $aF = ' ' + ((Get-SpeedArgs $baseT 8123 $setF $true) -join ' ') + ' '
        $failT = [SpeedRow]::new(); $failT.Set = $setF; $planT.Add($failT)
        $setY = [SpeedPlan]::Next($planT, '99', '32', $true)
        $aY = ' ' + ((Get-SpeedArgs $baseT 8123 $setY $true) -join ' ') + ' '
        $fitOnce = @(($aF.Trim() -split ' ') | Where-Object { $_ -ceq '--fit-target' }).Count
        Assert-Check ($aF -match ' -c 64768 ' -and $aF -match ' -ngl auto ' -and $aF -match ' --n-cpu-moe 0 ' -and $aF -match ' --fit-target 1024 ' -and $fitOnce -eq 1 -and $aY -match ' -c 64768 ' -and $aY -match ' -ngl 99 ' -and $aY -match ' --n-cpu-moe 32 ' -and $aY -notmatch '--fit-target') "the speed test lets llama.cpp fit the layers first, whatever the boxes hold, then loads the values of the boxes (LC-1.1, 1.4; fitted: $($aF.Trim()) | yours: $($aY.Trim()))"
        $tm = Read-SpeedTimings '{"choices":[{"message":{"content":"ok"}}],"timings":{"prompt_n":412,"prompt_per_second":655.25,"predicted_n":128,"predicted_per_second":36.5}}'
        Assert-Check ($tm -and $tm.Prompt -eq 655.25 -and $tm.Gen -eq 36.5 -and $null -eq (Read-SpeedTimings 'not json')) "the tune reads the speed of each load (prompt $($tm.Prompt), generation $($tm.Gen))"
        $memLines = @('load_tensors:        CUDA0 model buffer size =  9000.50 MiB', 'load_tensors:   CPU_Mapped model buffer size = 20000.00 MiB', 'llama_kv_cache:      CUDA0 KV buffer size =  1500.00 MiB', 'sched_reserve:      CUDA0 compute buffer size =   499.50 MiB', 'sched_reserve:  CUDA_Host compute buffer size =    80.00 MiB')
        $memT = Read-LoadMemory $memLines
        Assert-Check ($memT -eq 11000) "the tune counts the GPU memory of a load, not the memory of the CPU ($memT MiB)"
        # the rule of today, kept before FitReport (src\FitReport.cs) reads it: decimals add up, any GPU backend
        # counts, the debug and warning lines of a compute buffer ("is", "of", no "=") do not, the case of the
        # letters does not matter, and a line can end with a CR
        $memLines2 = @("load_tensors:      Vulkan0 model buffer size =  1234.25 MiB`r", 'llama_context:      cuda1 compute buffer size =    10.50 MiB', 'sched_reserve:      CUDA0 compute buffer size is   499.5000 MiB, matches expectation of 499.5000 MiB', 'sched_reserve:      CUDA0 compute buffer size of   499.5000 MiB, does not match expectation of 400.0000 MiB', 'load_tensors:          CPU model buffer size =   100.00 MiB', 'not a buffer line')
        $memT2 = Read-LoadMemory $memLines2; $memT3 = Read-LoadMemory @()
        Assert-Check ($memT2 -eq 1244.75 -and $memT3 -eq 0) "the tune counts each GPU buffer line of llama.cpp, and nothing else ($memT2 MiB, want 1244.75 | no lines: $memT3)"
        # the mark (LC-1.3): within 40 percent, the set that uses the least GPU memory; a set that does not load gets none
        $rowsT = @((New-SpeedResultRow $setF $true '' 31.0 600 9929), (New-SpeedResultRow $setY $false 'out of memory' 99.0 0 0), (New-SpeedResultRow $setF $true '' 36.2 650 10685))
        $bestT = Get-SpeedBest $rowsT; $noneT = Get-SpeedBest @((New-SpeedResultRow $setF $false 'out of memory' 99.0 0 0))
        Assert-Check ($bestT -eq $rowsT[0] -and $null -eq $noneT) "the mark goes to the set within 40 percent that uses the least GPU memory, never to a set that does not load (marked: $(if ($bestT) { $bestT.Gen } else { 'none' }) | when no set loads: $(if ($noneT) { $noneT.Gen } else { 'none' }))"
        # Use (LC-1.5): the row of the boxes as before; a fitted row writes auto, 0 and its free memory; -c stays (G-9)
        $setU = [SpeedSet]::new(); $setU.Kind = 'yours'; $setU.Ngl = '99'; $setU.Moe = '28'; $setU.UBatch = '2048'; $setU.Kv = 'q8_0'; $setU.FitTargetMiB = -1
        $msgU = Use-SpeedResult (New-SpeedResultRow $setU $true '' 30.0 600 9000)
        $useY = $ui.CtxBox.Text -ceq '64768' -and $ui.NglBox.Text -ceq '99' -and $ui.MoeBox.Text -ceq '28' -and $ui['T_UBatch'].Text -ceq '2048' -and [string]$ui['T_CacheTypeK'].SelectedItem.Content -eq 'q8_0' -and $ui.FaChk.IsChecked -and $ui['T_FitTarget'].Text -ceq '2048' -and $msgU -match 'stays at 64768'
        $setW = [SpeedSet]::new(); $setW.Kind = 'ub'; $setW.Ngl = 'auto'; $setW.Moe = '0'; $setW.UBatch = '2048'; $setW.Kv = 'f16'; $setW.FitTargetMiB = 512
        $msgW = Use-SpeedResult (New-SpeedResultRow $setW $true '' 36.0 650 10393)
        $useW = $ui.CtxBox.Text -ceq '64768' -and $ui.NglBox.Text -ceq 'auto' -and $ui.MoeBox.Text -ceq '0' -and $ui['T_FitTarget'].Text -ceq '512' -and [string]$ui['T_CacheTypeK'].SelectedItem.Content -eq 'f16' -and $msgW -match 'layers on the GPU from 99 to auto' -and $msgW -match 'expert layers on the CPU from 28 to 0' -and $msgW -match 'GPU memory to keep free from 2048 to 512' -and $msgW -match 'stays at 64768'
        Assert-Check ($useY -and $useW) "Use these settings writes the set and keeps the context size; a fitted set writes auto, 0 and its free memory (the boxes: $useY | $msgU | fitted: $useW | $msgW)"
    } finally {
        $ui.CtxBox.Text = $keepSpeed.Ctx; $ui.NglBox.Text = $keepSpeed.Ngl; $ui.MoeBox.Text = $keepSpeed.Moe; $ui['T_FitTarget'].Text = $keepSpeed.Fit; $ui['T_UBatch'].Text = $keepSpeed.Ub; $ui.FaChk.IsChecked = $keepSpeed.Fa; $ui['T_CacheTypeK'].SelectedIndex = $keepSpeed.K; $ui['T_CacheTypeV'].SelectedIndex = $keepSpeed.V
    }
    # the speed test (plan AC-2.4): it is work, it waits for other work, Start waits for it; the table. The
    # context box is empty here, so no load can start, even in a copy without a guard.
    $keepSt = @{ Upd = $script:upd; St = $script:speedTest; Text = $ui.SpeedTestText.Text; Ctx = $ui.CtxBox.Text; Box = $ui.SpeedTestBox.Text }
    try {
        $ui.CtxBox.Text = ''; $script:speedTest = $null; $script:upd = 'building'
        Update-SpeedTestBtn; $btnB = $ui.SpeedTestBtn.IsEnabled
        Start-SpeedTest; $refusedB = $ui.SpeedTestText.Text -clike 'Another task runs now*'; $startedB = [bool]$script:speedTest
        $script:upd = 'current'; Update-SpeedTestBtn; $btnF = $ui.SpeedTestBtn.IsEnabled -or $script:state -in 'Loading', 'Ready'
        Assert-Check (-not $btnB -and $refusedB -and -not $startedB -and $btnF) "the tune waits for other work (button during a build: $btnB | refused: $refusedB | started: $startedB | button after it: $btnF)"
        $script:speedTest = [pscustomobject]@{ Index = 0; Sets = @(); Rows = [System.Collections.Generic.List[object]]::new() }
        $isWork = Test-WorkRuns; Update-SpeedTestBtn; $btnRun = $ui.SpeedTestBtn.IsEnabled
        $lbS = $ui.LogBox.Text.Length; Start-Server; $saidS = $ui.LogBox.Text.Substring($lbS) -match 'the speed test of the Performance page runs'
        $script:speedTest = $null
        Assert-Check ($isWork -and -not $btnRun -and $saidS) "the speed test counts as work, and Start waits for it (work: $isWork | its button: $btnRun | Start refused: $saidS)"
        # the table (LC-1.4): the set, the speed with the lowest and highest reading, the GPU memory, what llama.cpp did
        $tf = [SpeedSet]::new(); $tf.Kind = 'fitted'; $tf.Ngl = 'auto'; $tf.Moe = '0'; $tf.UBatch = '512'; $tf.Kv = 'f16'; $tf.FitTargetMiB = 1024
        $tf2 = [SpeedSet]::new(); $tf2.Kind = 'fitted'; $tf2.Ngl = 'auto'; $tf2.Moe = '0'; $tf2.UBatch = '512'; $tf2.Kv = 'f16'; $tf2.FitTargetMiB = 512
        $ty = [SpeedSet]::new(); $ty.Kind = 'yours'; $ty.Ngl = '0'; $ty.Moe = '95'; $ty.UBatch = '512'; $ty.Kv = 'f16'; $ty.FitTargetMiB = -1
        $fitS = [FitReport]::Parse([string[]]@('common_params_fit_impl:   - CUDA0 (NVIDIA GeForce RTX 4070): 41 layers (29 overflowing),  9929 MiB used,  1105 MiB free', 'load_tensors: offloaded 42/42 layers to GPU'))
        $cpuS = [FitReport]::Parse([string[]]@('load_tensors: offloaded 0/42 layers to GPU'))
        $rowsS = @((New-SpeedResultRow $tf $true '' 31.0 600 9929 $fitS @(5.0, 30.5, 31.5)), (New-SpeedResultRow $tf2 $false 'the same placement as auto, 1024 MiB free: stopped, no measurement' 0 0 0 $fitS -Same),
            (New-SpeedResultRow $ty $true '' 9.8 90 600 $cpuS @(9.0, 9.7, 9.9)), (New-SpeedResultRow $tf2 $false 'Likely cause: out of memory.' 0 0 0),
            (New-SpeedResultRow $ty $true '' 5.0 50 -1))
        Show-SpeedTable 'done' ([pscustomobject]@{ Rows = $rowsS })
        $tbl = @($ui.SpeedTestBox.Text -split "`r`n")
        $sSeen = [ordered]@{
            # the mark is the sign "> " at the start of its row (each other row and the header start with two spaces), so a
            # narrow window shows it; no mark at the end of a row
            Marked = @($tbl | Where-Object { $_.StartsWith('> ') }).Count -eq 1 -and @($tbl | Where-Object { $_.StartsWith('> ') })[0] -match '^> auto, 1024 MiB free\s' -and @($tbl | Where-Object { -not $_.StartsWith('> ') -and -not $_.StartsWith('  ') }).Count -eq 0 -and $tbl[0].StartsWith('  set ') -and -not ($tbl -match 'marked')
            Fitted = [bool](@($tbl | Where-Object { $_ -match '^> auto, 1024 MiB free\s+31\.0 t/s \(30\.5 to 31\.5\).*9\.7 GB.*41 layers on the GPU, the experts of 29 off the GPU' }).Count)
            Same = [bool](@($tbl | Where-Object { $_ -match '^  auto, 512 MiB free\s+stopped: the same placement as auto, 1024 MiB free' }).Count)
            Cpu = [bool](@($tbl | Where-Object { $_ -match '^  yours: -ngl 0, moe 95\s+9\.8 t/s.*the CPU only: no layer is on the GPU' }).Count)
            Failed = [bool](@($tbl | Where-Object { $_ -match '^  auto, 512 MiB free\s+did not load: Likely cause: out of memory\.' }).Count)
            # a load with no buffer line: its GPU memory was not read (-1), and the table says so
            Unread = [bool](@($tbl | Where-Object { $_ -match '^  yours: -ngl 0, moe 95\s+5\.0 t/s.*GPU not read' }).Count) -and (Get-SpeedGpuMiB @()) -eq -1 -and (Get-SpeedGpuMiB @('load_tensors:        CUDA0 model buffer size =  9000.00 MiB')) -eq 9000 }
        Assert-Check (@($sSeen.Values | Where-Object { -not $_ }).Count -eq 0) "the table names each set, its speed, its GPU memory and what llama.cpp did, and marks one set (LC-1.4; $(@($sSeen.Keys | ForEach-Object { "$_ $($sSeen[$_])" }) -join ' | ') | $($tbl -join ' / '))"
    } finally {
        $script:upd = $keepSt.Upd; $script:speedTest = $keepSt.St; $ui.SpeedTestText.Text = $keepSt.Text; $ui.CtxBox.Text = $keepSt.Ctx; $ui.SpeedTestBox.Text = $keepSt.Box; Update-SpeedTestBtn
    }
    # Codex review F5 and F6 (RC-4.1 to RC-4.4), offline: a stand-in runner keeps the arguments of each load and
    # starts nothing; stand-ins answer /health, the port owner and /tools, and count the questions.
    $spDir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-test-' + [guid]::NewGuid().ToString('N'))
    $keepSp = @{ MemF = ${function:Get-MemoryFacts}; Runner = $script:testRunner; Exe = $script:ServerExe; SetExe = ${function:Set-ServerExe}; PeOk = ${function:Test-ProgramFile}; Opt = ${function:Test-ServerOption}; Health = ${function:Get-LlamaHealth}
        Owner = ${function:Get-PortOwner}; Text = ${function:Get-Text}; Ask = ${function:Start-TestQuestion}; Models = $script:ModelsDir; Sel = [string]$ui.ModelBox.SelectedItem.Path
        Vision = $ui.VisionChk.IsChecked; Thr = $ui.ThreadsBox.Text; Mtp = $ui.MtpChk.IsChecked; Key = $ui.KeyChk.IsChecked; Tools = $ui.ToolsChk.IsChecked; Extra = $ui.ExtraBox.Text
        Np = $ui['T_Parallel'].Text; Ctx = $ui.CtxBox.Text; Ngl = $ui.NglBox.Text; Moe = $ui.MoeBox.Text; Port = $ui.PortBox.Text; Temp = $ui['T_Temp'].Text; Status = $ui.SpeedTestText.Text; Box = $ui.SpeedTestBox.Text
        Ms = $script:modelSettings; Best = $script:speedBest; For = $script:speedFor; UseVis = $ui.SpeedTestUseBtn.Visibility; UseOn = $ui.SpeedTestUseBtn.IsEnabled; Ub = $ui['T_UBatch'].Text; Fa = $ui.FaChk.IsChecked; K = $ui['T_CacheTypeK'].SelectedIndex; V = $ui['T_CacheTypeV'].SelectedIndex }
    $fakeRun = [pscustomobject]@{ Running = $false; ExitCode = 0; P = [pscustomobject]@{ Id = 4242 }; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new(); Calls = [System.Collections.Generic.List[object]]::new(); Stops = 0 }
    $fakeRun | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) $this.Calls.Add([string[]]$arguments); $this.Running = $true }
    $fakeRun | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Stops++; $this.Running = $false }
    $argOf = { param($list, $flag) $l = @($list); $i = [array]::IndexOf($l, $flag); if ($i -ge 0 -and $i + 1 -lt $l.Count) { [string]$l[$i + 1] } else { $null } }
    try {
        New-Item -ItemType Directory -Force -Path $spDir | Out-Null
        foreach ($n in 'Spd-Q4.gguf', 'mmproj-Spd-f16.gguf') { [System.IO.File]::WriteAllBytes((Join-Path $spDir $n), [byte[]](1, 2, 3)) }
        $script:ModelsDir = $spDir; Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq (Join-Path $spDir 'Spd-Q4.gguf')) { $ui.ModelBox.SelectedIndex = $i } }
        $ui.VisionChk.IsChecked = $true; $ui.ThreadsBox.Text = '7'; $ui.MtpChk.IsChecked = $true; $ui.KeyChk.IsChecked = $true; $ui.ToolsChk.IsChecked = $true
        $ui.ExtraBox.Text = '--seed 5'; $ui['T_Parallel'].Text = '4'; $ui.CtxBox.Text = '4096'; $ui.NglBox.Text = '99'; $ui.MoeBox.Text = '0'; $ui.PortBox.Text = '8099'
        $script:testRunner = $fakeRun; $script:ServerExe = [System.IO.Path]::GetTempPath()
        ${function:Set-ServerExe} = { }
        ${function:Test-ProgramFile} = { param([string]$path) $true }
        $script:spAsked = [System.Collections.Generic.List[string]]::new()
        ${function:Test-ServerOption} = { param([string]$exe, [string]$option, [string]$value) $script:spAsked.Add("$option $value".Trim()); $true }
        ${function:Get-LlamaHealth} = { param([string]$port) 'ready' }
        ${function:Get-PortOwner} = { param([string]$port) [pscustomobject]@{ Found = $true; Proc = [pscustomobject]@{ Id = 4242 } } }
        ${function:Get-Text} = { param([string]$url) if ($script:toolsAnswer -eq 0) { throw 'a stand-in: no answer' }; [pscustomobject]@{ Code = $script:toolsAnswer; Body = '' } }
        ${function:Start-TestQuestion} = { param([int]$port, [string]$text, [int]$max) $script:questions++; $null }
        ${function:Get-MemoryFacts} = { [MemoryFacts]::new() }    # free memory not known: no question
        # RC-4.3: a load has the arguments of Start with the values of the set
        $script:toolsAnswer = 403; $script:questions = 0
        Start-SpeedTest
        $a1 = if ($fakeRun.Calls.Count) { @($fakeRun.Calls[0]) } else { @() }
        Stop-SpeedTest
        $mmWant = Join-Path $spDir 'mmproj-Spd-f16.gguf'
        $argsOk = [ordered]@{
            mmproj = (& $argOf $a1 '--mmproj') -eq $mmWant; threads = (& $argOf $a1 '-t') -ceq '7'; mtp = (& $argOf $a1 '--spec-type') -ceq 'draft-mtp'
            noKey = $a1 -notcontains '--api-key-file'; noTools = $a1 -notcontains '--tools'; noExtra = $a1 -notcontains '--seed'
            host = (& $argOf $a1 '--host') -ceq '127.0.0.1' -and @($a1 | Where-Object { $_ -ceq '--port' }).Count -eq 1 -and (& $argOf $a1 '--port') -cne '8099'
            slot = (& $argOf $a1 '-np') -ceq '1' -and @($a1 | Where-Object { $_ -ceq '-np' }).Count -eq 1
            set = (& $argOf $a1 '-ngl') -ceq 'auto' -and (& $argOf $a1 '--n-cpu-moe') -ceq '0' -and (& $argOf $a1 '--fit-target') -ceq '1024' -and (& $argOf $a1 '-ub') -ceq '512' -and (& $argOf $a1 '-fa') -ceq 'on' -and (& $argOf $a1 '-ctk') -ceq 'f16' -and (& $argOf $a1 '-ctv') -ceq 'f16'
            ctx = (& $argOf $a1 '-c') -ceq '4096'
            asked = ($script:spAsked -join ' | ') -ceq '--no-agent | --fit-target 1024'
        }
        $argsBad = @($argsOk.Keys | Where-Object { -not $argsOk[$_] })
        Assert-Check ($a1.Count -gt 0 -and $argsBad.Count -eq 0) "a load of the speed test has the arguments of Start with the values of the set (not as wanted: [$($argsBad -join ', ')] | load 1: $($a1 -join ' '))"
        # Part D (LC-1.3): each set asks 3 questions (each a new text, so no prompt comes from the cache); the first does
        # not count, and the speed is the median of the others. The next fitted set keeps less memory free. A fitted set
        # whose fit line has the MiB of an earlier set stops at once, with no measurement; then the boxes load.
        $script:toolsAnswer = 403; $script:questions = 0; $script:qTexts = [System.Collections.Generic.List[string]]::new()
        $script:speedAnswers = [System.Collections.Generic.Queue[double]]::new([double[]]@(5.0, 28.0, 32.0))
        ${function:Start-TestQuestion} = { param([int]$port, [string]$text, [int]$max) $script:questions++; $script:qTexts.Add($text.Substring(0, 12))
            $g = if ($script:speedAnswers.Count) { $script:speedAnswers.Dequeue() } else { 50.0 }; $resp = [System.Net.Http.HttpResponseMessage]::new([System.Net.HttpStatusCode]::OK)
            $resp.Content = [System.Net.Http.StringContent]::new('{"choices":[{"message":{"content":"ok"}}],"timings":{"prompt_per_second":' + (600 + $g) + ',"predicted_per_second":' + $g + '}}')
            [System.Threading.Tasks.Task]::FromResult($resp) }
        $calls0 = $fakeRun.Calls.Count; $q3 = [ordered]@{}
        Start-SpeedTest
        $fitLine = 'common_params_fit_impl:   - CUDA0 (NVIDIA GeForce RTX 4070): 41 layers (29 overflowing),  9929 MiB used,  1105 MiB free'
        $fakeRun.Lines.Enqueue($fitLine); $fakeRun.Lines.Enqueue('load_tensors:        CUDA0 model buffer size =  9000.00 MiB')
        for ($k = 0; $k -lt 4; $k++) { Update-SpeedTest }
        $r1 = $script:speedTest.Rows[0]
        $q3.Row = "$($r1.Loaded) $($r1.Gen) $($r1.R.GenLow) $($r1.R.GenHigh) $($r1.GpuGB) $($r1.R.Fit.UsedMiB)"
        $q3.Questions = "$($script:questions) $(@($script:qTexts | Select-Object -Unique).Count)"
        $a2 = @($fakeRun.Calls[$fakeRun.Calls.Count - 1])
        $q3.Load2 = "$(& $argOf $a2 '-ngl') $(& $argOf $a2 '--n-cpu-moe') $(& $argOf $a2 '--fit-target') | loads $($fakeRun.Calls.Count - $calls0)"
        $rec2 = $script:lastLaunch; $fakeRun.Lines.Enqueue($fitLine); Update-SpeedTest
        $r2 = $script:speedTest.Rows[1]
        $a3 = @($fakeRun.Calls[$fakeRun.Calls.Count - 1])
        $q3.Same = "$($r2.Loaded) $($r2.R.SamePlacement) $($r2.Gen) $($r2.R.Gen) | $($r2.Why) | $($rec2.Which): $($rec2.Result)"
        $q3.Load3 = "$(& $argOf $a3 '-ngl') $(& $argOf $a3 '--n-cpu-moe') $(@($a3) -contains '--fit-target') | loads $($fakeRun.Calls.Count - $calls0) | $($ui.SpeedTestText.Text)"
        # the load of the boxes gives no buffer line: its GPU memory was not read (-1), not 0 (question a of the lead)
        for ($k = 0; $k -lt 4; $k++) { Update-SpeedTest }
        $r3 = $script:speedTest.Rows[2]
        $q3.Unread = "$($r3.Loaded) $($r3.Gen) $($r3.R.GpuMiB)"
        Stop-SpeedTest
        # a llama-server that does not know --fit-target: one fitted set with no --fit-target, and the test says so
        ${function:Test-ServerOption} = { param([string]$exe, [string]$option) $option -ne '--fit-target' }
        $calls0 = $fakeRun.Calls.Count; Start-SpeedTest
        $a4 = @($fakeRun.Calls[$fakeRun.Calls.Count - 1])
        $q3.NoOption = "$(& $argOf $a4 '-ngl') $(@($a4) -contains '--fit-target') | $($fakeRun.Calls.Count - $calls0) | $($script:speedTest.Note)"
        Stop-SpeedTest
        # review of pull request #3, item 2: a layer word typed as "AUTO" or "All" goes to the loads of the test in lower
        # case, as it goes to Start (Get-LayersArg): llama.cpp stops at "AUTO". One fitted set, then the next set.
        $ngSeen = foreach ($typed in 'AUTO', 'All') {
            $ui.NglBox.Text = $typed; $script:speedAnswers = [System.Collections.Generic.Queue[double]]::new([double[]]@(5.0, 28.0, 32.0))
            $calls0 = $fakeRun.Calls.Count; Start-SpeedTest; $ngBox = $script:speedTest.BoxNgl
            $fakeRun.Lines.Enqueue($fitLine); $fakeRun.Lines.Enqueue('load_tensors:        CUDA0 model buffer size =  9000.00 MiB')
            for ($k = 0; $k -lt 4; $k++) { Update-SpeedTest }
            $ngLast = @($fakeRun.Calls[$fakeRun.Calls.Count - 1])
            "$typed -> box $ngBox, load $($fakeRun.Calls.Count - $calls0): -ngl $(& $argOf $ngLast '-ngl')"
            Stop-SpeedTest
        }
        $ui.NglBox.Text = '99'
        Assert-Check (($ngSeen -join ' ; ') -ceq 'AUTO -> box auto, load 2: -ngl auto ; All -> box all, load 2: -ngl all') "the speed test gives the layer word of the box in lower case (item 2 of the review; seen: $($ngSeen -join ' ; '))"
        ${function:Test-ServerOption} = { param([string]$exe, [string]$option) $true }
        ${function:Start-TestQuestion} = { param([int]$port, [string]$text, [int]$max) $script:questions++; $null }
        $q3Want = [ordered]@{ Row = 'True 30 28 32 8.8 9929'; Questions = '3 3'; Load2 = 'auto 0 512 | loads 2'
            Same = 'False True 0 0 | the same placement as auto, 1024 MiB free: stopped, no measurement | load 2 of at most 7: same'
            Load3 = '99 0 False | loads 3 | Load 3 of at most 7...'; Unread = 'True 50 -1'
            NoOption = 'auto False | 1 | This llama-server does not know --fit-target: llama.cpp fits the layers one time, with 1024 MiB free (its default).' }
        $q3Diff = @($q3Want.Keys | Where-Object { [string]$q3[$_] -cne [string]$q3Want[$_] } | ForEach-Object { "$_ [$($q3[$_])], want [$($q3Want[$_])]" })
        Assert-Check ($q3Diff.Count -eq 0) "the speed test asks three questions for each set, tries less free memory, and stops a set with the placement of an earlier one (differs: $($q3Diff -join ' ; '))"
        # RC-4.1 and RC-4.2: the speed test asks /tools before its question; any answer but 403 stops the whole run
        $toolsRes = [ordered]@{}
        foreach ($code in 200, 404, 0, 403) {
            $script:toolsAnswer = $code; $script:questions = 0
            Start-SpeedTest
            $stops0 = $fakeRun.Stops
            Update-SpeedTest
            $toolsRes["$code"] = [pscustomobject]@{ Asked = $script:questions; Runs = [bool]$script:speedTest; Stopped = $fakeRun.Stops -gt $stops0; Text = $ui.SpeedTestText.Text }
            if ($script:speedTest) { Stop-SpeedTest }
        }
        $stoppedAll = @('200', '404', '0' | Where-Object { $toolsRes[$_].Asked -eq 0 -and -not $toolsRes[$_].Runs -and $toolsRes[$_].Stopped -and $toolsRes[$_].Text -match 'No question was sent' }).Count -eq 3
        Assert-Check ($stoppedAll -and $toolsRes['403'].Asked -eq 1 -and $toolsRes['403'].Runs) "the speed test asks /tools before its question, and any answer but 403 stops it (200, 404, none: $(@('200', '404', '0' | ForEach-Object { "asked $($toolsRes[$_].Asked), runs $($toolsRes[$_].Runs)" }) -join ' / ') | 403: asked $($toolsRes['403'].Asked), runs $($toolsRes['403'].Runs))"
        # a value of the Performance page that Start refuses also stops the speed test before a load
        $calls0 = $fakeRun.Calls.Count; $ui['T_Temp'].Text = 'not-a-number'
        Start-SpeedTest
        $tuneRefused = $ui.SpeedTestText.Text -clike 'Correct the Performance settings first*' -and $fakeRun.Calls.Count -eq $calls0 -and -not $script:speedTest
        $ui['T_Temp'].Text = $keepSp.Temp
        if ($script:speedTest) { Stop-SpeedTest }
        Assert-Check $tuneRefused "the speed test refuses a value that Start refuses (refused before a load: $tuneRefused | page says: $($ui.SpeedTestText.Text))"
        # RC-4.4: Use these settings fits only the model, the context size and the picture file of the test
        $script:toolsAnswer = 403
        Start-SpeedTest
        $tU = $script:speedTest
        $setU4 = [SpeedSet]::new(); $setU4.Kind = 'yours'; $setU4.Ngl = '99'; $setU4.Moe = '4'; $setU4.UBatch = '2048'; $setU4.Kv = 'f16'; $setU4.FitTargetMiB = -1
        Add-SpeedRow $setU4 $true '' 30.0 600.0 5120
        Complete-SpeedTest
        $useOn1 = $ui.SpeedTestUseBtn.Visibility -eq 'Visible' -and $ui.SpeedTestUseBtn.IsEnabled
        $ui.CtxBox.Text = '8192'; $useCtx = $ui.SpeedTestUseBtn.IsEnabled; $textOff = $ui.SpeedTestText.Text -match 'is off'
        $moeBefore = $ui.MoeBox.Text
        $ui.SpeedTestUseBtn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        $clickRefused = $ui.MoeBox.Text -ceq $moeBefore -and $ui.SpeedTestUseBtn.Visibility -eq 'Visible'
        $ui.CtxBox.Text = '4096'; $useBack = $ui.SpeedTestUseBtn.IsEnabled; $textBack = $ui.SpeedTestText.Text.Contains('The marked set (>) is the best one that loaded')
        $ui.VisionChk.IsChecked = $false; $ui.VisionChk.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent)); $useImages = $ui.SpeedTestUseBtn.IsEnabled
        $ui.VisionChk.IsChecked = $true; $ui.VisionChk.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        [System.IO.File]::WriteAllBytes((Join-Path $spDir 'Other-Q4.gguf'), [byte[]](1, 2, 3)); Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq (Join-Path $spDir 'Other-Q4.gguf')) { $ui.ModelBox.SelectedIndex = $i } }
        $useModel = $ui.SpeedTestUseBtn.IsEnabled
        Assert-Check ($useOn1 -and -not $useCtx -and $textOff -and $clickRefused -and $useBack -and $textBack -and -not $useImages -and -not $useModel) "Use these settings is off when the model, the context size or Images changed after the test (after the test: $useOn1 | other context: $useCtx, the page says why: $textOff, its click refused: $clickRefused | context back: $useBack, the text of the test is back: $textBack | Images off: $useImages | another model: $useModel)"
        # Use writes TestGpuMiB, the GPU memory of the set at the test, into the record of the model (LC-1.6)
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq (Join-Path $spDir 'Spd-Q4.gguf')) { $ui.ModelBox.SelectedIndex = $i } }
        $script:modelSettings = @{}
        [void](Use-SpeedResult $script:speedBest)
        $useGpu = [string]$script:modelSettings[(Join-Path $spDir 'Spd-Q4.gguf')].TestGpuMiB
        # a set whose GPU memory was not read (-1) writes no number: the one of before stays
        [void](Use-SpeedResult (New-SpeedResultRow $script:speedBest.R.Set $true '' 30.0 600 -1))
        $useGpu2 = [string]$script:modelSettings[(Join-Path $spDir 'Spd-Q4.gguf')].TestGpuMiB
        Assert-Check ($useGpu -ceq '5120' -and $useGpu2 -ceq '5120') "Use these settings writes the GPU memory of the set into the record of the model, and nothing for a memory not read (TestGpuMiB: [$useGpu], want [5120] | after a set not read: [$useGpu2], want [5120])"
    } finally {
        if ($script:speedTest) { try { Stop-SpeedTest } catch { $script:speedTest = $null } }
        $script:testRunner = $keepSp.Runner; $script:ServerExe = $keepSp.Exe
        ${function:Set-ServerExe} = $keepSp.SetExe; ${function:Test-ProgramFile} = $keepSp.PeOk; ${function:Test-ServerOption} = $keepSp.Opt; ${function:Get-LlamaHealth} = $keepSp.Health
        ${function:Get-PortOwner} = $keepSp.Owner; ${function:Get-Text} = $keepSp.Text; ${function:Start-TestQuestion} = $keepSp.Ask; ${function:Get-MemoryFacts} = $keepSp.MemF
        $ui.VisionChk.IsChecked = $keepSp.Vision; $ui.ThreadsBox.Text = $keepSp.Thr; $ui.MtpChk.IsChecked = $keepSp.Mtp; $ui.KeyChk.IsChecked = $keepSp.Key; $ui.ToolsChk.IsChecked = $keepSp.Tools
        $ui.ExtraBox.Text = $keepSp.Extra; $ui['T_Parallel'].Text = $keepSp.Np; $ui.CtxBox.Text = $keepSp.Ctx; $ui.NglBox.Text = $keepSp.Ngl; $ui.MoeBox.Text = $keepSp.Moe; $ui.PortBox.Text = $keepSp.Port; $ui['T_Temp'].Text = $keepSp.Temp
        $ui['T_UBatch'].Text = $keepSp.Ub; $ui.FaChk.IsChecked = $keepSp.Fa; $ui['T_CacheTypeK'].SelectedIndex = $keepSp.K; $ui['T_CacheTypeV'].SelectedIndex = $keepSp.V
        $script:modelSettings = $keepSp.Ms; $script:speedBest = $keepSp.Best; $script:speedFor = $keepSp.For; $ui.SpeedTestUseBtn.Visibility = $keepSp.UseVis; $ui.SpeedTestUseBtn.IsEnabled = $keepSp.UseOn
        $script:ModelsDir = $keepSp.Models; Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $keepSp.Sel) { $ui.ModelBox.SelectedIndex = $i; break } }
        $ui.SpeedTestText.Text = $keepSp.Status; $ui.SpeedTestBox.Text = $keepSp.Box
        Remove-Item -LiteralPath $spDir -Recurse -Force -ErrorAction Ignore
    }
    # settings for each model (plan AC-2.6): a model shows the settings that it ran with, and only Use puts
    # them in the boxes; Start keeps them; only plain values come back from settings.json
    $keepMs = @{ Ms = $script:modelSettings; Models = $script:ModelsDir; Sel = [string]$ui.ModelBox.SelectedItem.Path; Ctx = $ui.CtxBox.Text; Ngl = $ui.NglBox.Text; Moe = $ui.MoeBox.Text; Thr = $ui.ThreadsBox.Text; Ub = $ui['T_UBatch'].Text; Fa = $ui.FaChk.IsChecked; K = $ui['T_CacheTypeK'].SelectedIndex; V = $ui['T_CacheTypeV'].SelectedIndex }
    $msModels = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-test-' + [guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Force -Path $msModels | Out-Null
        foreach ($n in 'Alpha-Q4.gguf', 'Beta-Q4.gguf') { [System.IO.File]::WriteAllBytes((Join-Path $msModels $n), [byte[]](1, 2, 3)) }
        $script:ModelsDir = $msModels; Update-Models
        $alpha = (Join-Path $msModels 'Alpha-Q4.gguf')
        $script:modelSettings = @{ $alpha = [pscustomobject]@{ Ctx = '32768'; Ngl = '40'; Moe = '8'; Threads = '10'; UBatch = '1024'; Fa = 'True'; CacheTypeK = 'q8_0'; CacheTypeV = 'q8_0'; Saved = '2026-12-09T00:00:00Z' } }
        $ui.CtxBox.Text = '64768'; $ui.NglBox.Text = '99'; $ui.MoeBox.Text = '32'; $ui.ThreadsBox.Text = '12'; $ui['T_UBatch'].Text = ''; $ui.FaChk.IsChecked = $false; $ui['T_CacheTypeK'].SelectedIndex = 0; $ui['T_CacheTypeV'].SelectedIndex = 0
        # select another model, then this one, as a user does
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -ne $alpha) { $ui.ModelBox.SelectedIndex = $i; break } }
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $alpha) { $ui.ModelBox.SelectedIndex = $i } }
        $offered = $ui.ModelSetPanel.Visibility -eq 'Visible' -and $ui.ModelSetText.Text -match '-c 32768' -and $ui.ModelSetText.Text -match '--n-cpu-moe 8'
        $kept = $ui.CtxBox.Text -ceq '64768' -and $ui.MoeBox.Text -ceq '32'
        Use-ModelSettings
        $used = $ui.CtxBox.Text -ceq '32768' -and $ui.MoeBox.Text -ceq '8' -and $ui['T_UBatch'].Text -ceq '1024' -and $ui.FaChk.IsChecked -and [string]$ui['T_CacheTypeK'].SelectedItem.Content -eq 'q8_0' -and $ui.ModelSetPanel.Visibility -ne 'Visible'
        Assert-Check ($offered -and $kept -and $used) "a model shows its settings and changes nothing until Use (offered: $offered | boxes kept: $kept | after Use: $used)"
        # Codex review F7 (RC-5.1): a refused start keeps the record of the model. A stand-in answers /health, so
        # Start refuses at the port. The program path is a folder, which cannot run, so no server can start.
        $ui.ModelBox.SelectedIndex = @(0..($ui.ModelBox.Items.Count - 1) | Where-Object { $ui.ModelBox.Items[$_].Path -ne $alpha })[0]
        $betaPath = [string]$ui.ModelBox.SelectedItem.Path
        $recF = { [pscustomobject]@{ Ctx = '8192'; Ngl = '10'; Moe = '4'; Threads = '6'; UBatch = ''; Fa = 'False'; CacheTypeK = ''; CacheTypeV = ''; Saved = '2026-12-09T00:00:00Z' } }
        $script:modelSettings[$betaPath] = & $recF
        $ui.MoeBox.Text = '20'
        $keepF = @{ Health = ${function:Get-LlamaHealth}; PeOk = ${function:Test-ProgramFile}; Exe = $script:ServerExe; Key = $ui.KeyChk.IsChecked; State = $script:state }
        $logF = $ui.LogBox.Text.Length; $script:startSnapshot = $null
        try {
            ${function:Get-LlamaHealth} = { param([string]$port) 'ready' }
            ${function:Test-ProgramFile} = { param([string]$path) $true }
            $script:ServerExe = [System.IO.Path]::GetTempPath(); $ui.KeyChk.IsChecked = $false
            Start-Server
        } finally { ${function:Get-LlamaHealth} = $keepF.Health; ${function:Test-ProgramFile} = $keepF.PeOk; $script:ServerExe = $keepF.Exe; $ui.KeyChk.IsChecked = $keepF.Key; if ($script:state -ne $keepF.State) { Set-State $keepF.State $keepF.State } }
        $refusedF = $ui.LogBox.Text.Substring($logF) -match 'already runs on port'
        Assert-Check ($refusedF -and [string]$script:modelSettings[$betaPath].Moe -ceq '4' -and -not $script:startSnapshot) "a refused start keeps the record of the model (Start refused at the port: $refusedF | expert layers in the record: [$([string]$script:modelSettings[$betaPath].Moe)], want 4 | a snapshot kept: $([bool]$script:startSnapshot))"
        # RC-5.2: Ready of the server of this window writes the values of its start: a snapshot at the start, then a
        # change of a box, then Ready. Update-Status needs a running server for that state change, so the check
        # calls what Update-Status calls, and reads where Update-Status and Start call it.
        $ui.MoeBox.Text = '20'; $script:startSnapshot = Get-StartSnapshot
        $ui.MoeBox.Text = '30'
        Save-StartSnapshot
        $statusBody = ${function:Update-Status}.ToString(); $startBody = ${function:Start-Server}.ToString()
        $readyCalls = $statusBody -match 'if \(-not \$script:external\) \{ Save-StartSnapshot \}'
        $startOrder = $startBody -notmatch 'Save-ModelSettingsNow' -and $startBody.IndexOf('$script:startSnapshot = Get-StartSnapshot') -gt $startBody.IndexOf('$runner.Start(')
        Assert-Check ([string]$script:modelSettings[$betaPath].Moe -ceq '20' -and -not $script:startSnapshot -and $readyCalls -and $startOrder) "Ready writes the values of the start to the record of the model (expert layers: [$([string]$script:modelSettings[$betaPath].Moe)], want 20 | Update-Status calls it for the server of this window only: $readyCalls | Start keeps a snapshot after the launch: $startOrder)"
        # RC-5.3: an adopted server (started outside Forge) writes no record, also when it was loading and then
        # becomes Ready. Stand-ins answer /health, the port owner and the llama-server test; no request leaves.
        $script:modelSettings[$betaPath] = & $recF
        $ui.MoeBox.Text = '20'; $script:startSnapshot = Get-StartSnapshot      # as a start that was refused before
        $keepA = @{ Health = ${function:Get-LlamaHealth}; Owner = ${function:Get-PortOwner}; IsLlama = ${function:Test-IsLlamaServer}; Tools = ${function:Show-ToolsWarning}; Chat = ${function:Open-Chat}; Text = ${function:Get-Text}
            State = $script:state; Port = $ui.PortBox.Text; External = $script:external; Adopted = $script:adopted; Active = $script:activePort; KeyReq = $script:keyRequired; ToolsW = $script:toolsWarned; SpeedB = $script:speedBlocked; StopA = $script:stopAsked }
        $script:healthAnswer = 'loading'; $adoptedF = $false; $readyF = $false
        try {
            ${function:Get-LlamaHealth} = { param([string]$port) $script:healthAnswer }
            ${function:Get-PortOwner} = { param([string]$port) [pscustomobject]@{ Found = $false; Proc = $null } }
            ${function:Test-IsLlamaServer} = { param([string]$port, $owner) $true }
            ${function:Show-ToolsWarning} = { param([string]$port) }
            ${function:Open-Chat} = { param([string]$url) }
            ${function:Get-Text} = { param([string]$url) throw 'a stand-in: no request' }
            $ui.PortBox.Text = '8099'; Set-State 'Stopped' 'Stopped'
            Update-Status
            $adoptedF = $script:external -and $script:state -eq 'Loading'
            $script:healthAnswer = 'ready'
            Update-Status
            $readyF = $script:state -eq 'Ready'
        } finally {
            ${function:Get-LlamaHealth} = $keepA.Health; ${function:Get-PortOwner} = $keepA.Owner; ${function:Test-IsLlamaServer} = $keepA.IsLlama
            ${function:Show-ToolsWarning} = $keepA.Tools; ${function:Open-Chat} = $keepA.Chat; ${function:Get-Text} = $keepA.Text
            $script:external = $keepA.External; $script:adopted = $keepA.Adopted; $script:activePort = $keepA.Active; $script:keyRequired = $keepA.KeyReq
            $script:toolsWarned = $keepA.ToolsW; $script:speedBlocked = $keepA.SpeedB; $script:stopAsked = $keepA.StopA
            Set-State $keepA.State $keepA.State; $ui.PortBox.Text = $keepA.Port
        }
        Assert-Check ($adoptedF -and $readyF -and [string]$script:modelSettings[$betaPath].Moe -ceq '4' -and $script:startSnapshot) "an adopted server writes no record of the model (adopted while loading: $adoptedF | then Ready: $readyF | expert layers: [$([string]$script:modelSettings[$betaPath].Moe)], want 4 | the snapshot of the refused start stays unused: $([bool]$script:startSnapshot))"
        $script:startSnapshot = $null
        $ui.MoeBox.Text = '20'; Save-ModelSettingsNow (Get-StartSnapshot)
        $readBack = Read-ModelSettings ([pscustomobject]@{ 'C:\m\ok.gguf' = [pscustomobject]@{ Ctx = '8192'; Ngl = 'auto'; Moe = '0'; Threads = ''; UBatch = ''; Fa = 'False'; CacheTypeK = ''; CacheTypeV = '' }; 'C:\m\bad.gguf' = [pscustomobject]@{ Ctx = '8192 --api-key x'; Ngl = '99'; Moe = '0'; Threads = ''; UBatch = ''; Fa = 'False'; CacheTypeK = ''; CacheTypeV = '' } })
        Assert-Check ($readBack.ContainsKey('C:\m\ok.gguf') -and -not $readBack.ContainsKey('C:\m\bad.gguf')) "the saved settings of a model hold only plain values (read back: [$(@($readBack.Keys) -join ', ')])"
        $jsonMs = (Get-SettingsJson | ConvertFrom-Json).PerModel
        $jsonMoe = if ($jsonMs) { [string]$jsonMs.$betaPath.Moe } else { '' }
        Assert-Check ($jsonMoe -ceq '20') "the settings file keeps the settings of each model (expert layers read back: [$jsonMoe])"
    } finally {
        $script:modelSettings = $keepMs.Ms; $script:ModelsDir = $keepMs.Models; Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $keepMs.Sel) { $ui.ModelBox.SelectedIndex = $i; break } }
        $ui.CtxBox.Text = $keepMs.Ctx; $ui.NglBox.Text = $keepMs.Ngl; $ui.MoeBox.Text = $keepMs.Moe; $ui.ThreadsBox.Text = $keepMs.Thr; $ui['T_UBatch'].Text = $keepMs.Ub; $ui.FaChk.IsChecked = $keepMs.Fa; $ui['T_CacheTypeK'].SelectedIndex = $keepMs.K; $ui['T_CacheTypeV'].SelectedIndex = $keepMs.V
        Remove-Item -LiteralPath $msModels -Recurse -Force -ErrorAction Ignore
    }
    if ($script:ServerExe -and (Test-Path -LiteralPath $script:ServerExe)) { "this llama-server knows --no-agent: $(Test-ServerOption $script:ServerExe '--no-agent') | a made-up option: $(Test-ServerOption $script:ServerExe '--no-such-forge-option')" }
    $ss1 = Get-StartSettings
    "start settings: ngl $($ss1.Ngl) moe $($ss1.Moe) threads $($ss1.Threads) | has a context size: $($null -ne $ss1.PSObject.Properties['Ctx'])"
    # "Use these settings" changes the layers, the expert layers and the threads, never the context size.
    # Save-Settings writes to a file of this test, not to the user's settings; the boxes are put back after.
    $keepSettingsFile = $script:settingsFile; $keepTs = $script:testSettings
    $keepBoxes = @($ui.NglBox.Text, $ui.MoeBox.Text, $ui.CtxBox.Text, $ui.ThreadsBox.Text)
    $tempSettings = Join-Path ([System.IO.Path]::GetTempPath()) ("forge-settings-test-{0}.json" -f [guid]::NewGuid().ToString('N'))
    $script:settingsFile = $tempSettings
    try {
        $ui.NglBox.Text = '99'; $ui.MoeBox.Text = '32'; $ui.CtxBox.Text = '65536'; $ui.ThreadsBox.Text = '1'
        $script:testSettings = $ss1; Set-StartSettings
        $savedCtx = try { [string](Get-Content -LiteralPath $script:settingsFile -Raw | ConvertFrom-Json).Ctx } catch { '' }
        Assert-Check ($ui.CtxBox.Text -ceq '65536' -and $savedCtx -ceq '65536' -and $ui.NglBox.Text -ceq 'auto' -and $ui.MoeBox.Text -ceq '0') "'Use these settings' keeps the context size (box [$($ui.CtxBox.Text)], saved [$savedCtx], ngl [$($ui.NglBox.Text)], moe [$($ui.MoeBox.Text)])"
        "use these settings says: $($ui.SetupText.Text)"
        # a layer count typed as "AUTO": the button writes "auto" and names the change
        $ui.NglBox.Text = 'AUTO'; $script:testSettings = $ss1; Set-StartSettings
        Assert-Check ($ui.NglBox.Text -ceq 'auto' -and $ui.SetupText.Text -clike '*from AUTO to auto*') "'Use these settings' writes the layer word in lower case (box [$($ui.NglBox.Text)], says [$($ui.SetupText.Text)])"
        # the options that go to llama.cpp have the layer words in lower case, however they were typed
        $ngl = foreach ($typed in ' AUTO ', 'All', '42') { $ui.NglBox.Text = $typed; $ca = @(Get-CoreArgs); $ca[[array]::IndexOf($ca, '-ngl') + 1] }
        Assert-Check (($ngl -join ' ') -ceq 'auto all 42') "llama.cpp gets the layer words in lower case (AUTO, All, 42 -> [$($ngl -join ', ')])"
    } finally {
        Remove-Item -LiteralPath $tempSettings -Force -ErrorAction Ignore
        $script:settingsFile = $keepSettingsFile; $script:testSettings = $keepTs
        $ui.NglBox.Text = $keepBoxes[0]; $ui.MoeBox.Text = $keepBoxes[1]; $ui.CtxBox.Text = $keepBoxes[2]; $ui.ThreadsBox.Text = $keepBoxes[3]
    }
    # A test run writes none of the user's files. A temp folder stands in for the data folder here,
    # so a copy of Forge without the guards writes there, and never to the user's files.
    $keepPaths = @{ Ud = $script:userDataDir; Sf = $script:settingsFile; Pf = $script:profilesFile; Su = $script:setupFile; Mf = $script:modelsFile; Pd = $script:ProgramsDir; Busy = $script:setupBusy; Dl = $script:dl }
    $fakeData = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-data-test-' + [guid]::NewGuid().ToString('N'))
    $fakeOld = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-olddata-test-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $fakeData, $fakeOld | Out-Null
    try {
        $script:userDataDir = $fakeData.TrimEnd('\') + '\'
        $script:settingsFile = Join-Path $fakeData 'settings.json'; $script:profilesFile = Join-Path $fakeData 'profiles.json'
        $script:setupFile = Join-Path $fakeData 'setup.json'; $script:modelsFile = Join-Path $fakeData 'models.json'; $script:ProgramsDir = Join-Path $fakeData 'llama'
        Save-Settings
        Assert-Check (-not (Test-Path -LiteralPath $script:settingsFile)) 'a test run does not write the settings of the user'
        Save-Profile 'selftest'; $afterSave = Test-Path -LiteralPath $script:profilesFile
        Remove-Profile 'selftest'; $afterRemove = Test-Path -LiteralPath $script:profilesFile
        Assert-Check (-not $afterSave -and -not $afterRemove) "a test run does not write the profiles of the user (written by save: $afterSave, by remove: $afterRemove)"
        Save-SetupState '2' $false
        Assert-Check (-not (Test-Path -LiteralPath $script:setupFile)) 'a test run does not write the Setup state of the user'
        Save-ModelsData @{ modelsDir = ''; favorites = @(); parts = @{} }
        Assert-Check (-not (Test-Path -LiteralPath $script:modelsFile)) 'a test run does not write the models file of the user'
        $keyErr = try { New-ApiKey (Join-Path $fakeData 'api-key.txt'); '' } catch { "$_" }
        Assert-Check ($keyErr -and -not (Test-Path -LiteralPath (Join-Path $fakeData 'api-key.txt'))) "a test run does not write the API key file of the user ($keyErr)"
        [System.IO.File]::WriteAllText((Join-Path $fakeOld 'settings.json'), '{}')
        $protoTo = Join-Path $fakeData 'proto'; New-Item -ItemType Directory -Force -Path $protoTo | Out-Null     # its own folder: no other check writes there
        Copy-PrototypeData $fakeOld $protoTo
        Assert-Check (-not (Test-Path -LiteralPath (Join-Path $protoTo 'settings.json'))) 'a test run does not copy the settings of the prototype into the data folder of the user'
        # busy, so a copy of Forge without the guard stops at the next test, before any network or file
        $script:setupBusy = $true; Start-ProgramsDownload 'cpu' -Confirmed
        Assert-Check ($ui.SetupText.Text -clike 'A test run does not replace the programs*' -and -not (Test-Path -LiteralPath $script:ProgramsDir)) "a test run does not replace the programs of the user (page says [$($ui.SetupText.Text)])"
        # the end of Setup work removes the half files of a programs download, but not in a test run
        foreach ($n in 'download', 'bin.new') { New-Item -ItemType Directory -Force -Path (Join-Path $script:ProgramsDir $n) | Out-Null; [System.IO.File]::WriteAllText((Join-Path $script:ProgramsDir "$n\part.txt"), 'x') }
        $script:dl = [pscustomobject]@{ Backend = 'cpu' }; $script:setupBusy = $true; Stop-SetupWork 'a made-up end of Setup work'
        $kept = @('download', 'bin.new' | Where-Object { Test-Path -LiteralPath (Join-Path $script:ProgramsDir "$_\part.txt") })
        Assert-Check ($kept.Count -eq 2) "a test run does not delete the half files of a programs download of the user (kept: [$($kept -join ', ')])"
        # the swap of the programs moves and deletes folders: not in a test run
        New-Item -ItemType Directory -Force -Path (Join-Path $script:ProgramsDir 'bin.before') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $script:ProgramsDir 'bin.before\keep.txt'), 'x')
        $script:dl = [pscustomobject]@{ Backend = 'cpu'; Release = 'test'; Tag = 'test' }; $script:setupBusy = $true; Complete-ProgramsDownload
        Assert-Check ($ui.SetupText.Text -clike 'A test run does not replace the programs*' -and (Test-Path -LiteralPath (Join-Path $script:ProgramsDir 'bin.before\keep.txt'))) "a test run does not swap the programs of the user (page says [$($ui.SetupText.Text)])"
    } finally {
        $script:userDataDir = $keepPaths.Ud; $script:settingsFile = $keepPaths.Sf; $script:profilesFile = $keepPaths.Pf
        $script:setupFile = $keepPaths.Su; $script:modelsFile = $keepPaths.Mf; $script:ProgramsDir = $keepPaths.Pd; $script:setupBusy = $keepPaths.Busy; $script:dl = $keepPaths.Dl
        Remove-Item -LiteralPath $fakeData, $fakeOld -Recurse -Force -ErrorAction Ignore
    }
    "setup tools: $(($rowsReal | ForEach-Object { "$($_.Name)=$($_.State) $($_.Version)" }) -join ' | ')"
    "setup winget names: $((@($script:setupTools | Where-Object { $_.Winget -and $_.Winget -notmatch '^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$' }).Count)) bad"
    $bb = { param($m, $c, $v, $cc, $cv) (Get-BuildBackend $m $c $v $cc $cv).Name }
    "backend: nvidia+cuda $(& $bb 'nvidia' $true $false '' '') | amd+vulkan $(& $bb 'amd' $false $true '' '') | intel no sdk $(& $bb 'intel' $false $false '' '') asks $([bool](Get-BuildBackend 'intel' $false $false '' '').Ask) | nvidia no cuda asks $([bool](Get-BuildBackend 'nvidia' $false $false '' '').Ask) | no gpu $(& $bb 'none' $false $false '' '') | kept cpu build $(& $bb 'nvidia' $true $false 'OFF' '') | kept vulkan build $(& $bb 'amd' $false $true 'OFF' 'ON')"
    "install args: $((Get-InstallArgs 'CMake' 'missing') -join ' ') | old: $((Get-InstallArgs 'CMake' 'old')[0]) | no package: [$((Get-InstallArgs 'NVIDIA driver' 'missing') -join ' ')] | unknown tool: [$((Get-InstallArgs 'x; calc' 'missing') -join ' ')]"
    "install outcomes: 0 $(Get-InstallOutcome 0) | installed already $(Get-InstallOutcome -1978335135) | no update $(Get-InstallOutcome -1978335189) | restart $(Get-InstallOutcome -1978334967) | cancelled $(Get-InstallOutcome -1978334964) | other $(Get-InstallOutcome 1)"
    # a fake install through the real step runner: exit code 0, then a restart code
    $keepSim2 = $script:setupSim; $keepWinget = $script:wingetExe
    $waitTask = { for ($i = 0; $i -lt 100 -and ($script:step -or $script:setupBusy); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks } }
    $fakeRow = [pscustomobject]@{ Name = 'CMake'; State = 'missing'; SizeGB = 0 }
    $script:wingetExe = 'winget.exe'
    $script:setupSim = @{ fake = '1'; fakecode = '0' }
    Start-ToolInstall $fakeRow -Confirmed; $busyDuring = $script:setupBusy; & $waitTask
    $t1 = "busy during $busyDuring, after $($script:setupBusy) | log has the line: $($ui.SetupLog.Text -match 'fake install of CMake')"
    $script:setupSim = @{ fake = '1'; fakecode = '-1978334967' }
    Start-ToolInstall $fakeRow -Confirmed; & $waitTask
    $t2 = $ui.SetupText.Text
    $script:setupBusy = $true; $before = $ui.UpdLog.Text.Length; Start-Check; Start-Clone; $script:setupBusy = $false
    # A1 (nit 1 of the review of 25a830f): while the speed test runs, each of the four starts of the Update tab writes
    # one line and starts nothing. A temp folder that is no repository and no git: on the code before, each start
    # ends at its own early tests, so nothing reaches the llama.cpp folder of the user.
    $keepA1 = [pscustomobject]@{ Speed = $script:speedTest; Repo = $script:RepoDir; Git = $script:gitExe; Upd = $script:upd; Box = $ui.RepoBox.Text }
    $a1Dir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-a1-test-' + [guid]::NewGuid().ToString('N'))
    $a1 = [ordered]@{}; $a1Err = ''
    try {
        New-Item -ItemType Directory -Path $a1Dir | Out-Null
        $script:RepoDir = $a1Dir; $script:gitExe = $null; $script:upd = 'current'; $ui.RepoBox.Text = Join-Path $a1Dir 'clone-here'
        $script:speedTest = [pscustomobject]@{ Note = 'a stand-in for a speed test that runs' }
        foreach ($a1s in 'Start-Check', 'Start-Build', 'Start-Update', 'Start-Clone') {
            $a1lb = $ui.UpdLog.Text.Length
            & $a1s
            $a1[$a1s] = $ui.UpdLog.Text.Substring($a1lb) -ceq "Another task runs now. Try again when it is complete.`r`n" -and $script:upd -eq 'current' -and -not $script:step -and -not (Test-Path -LiteralPath (Join-Path $a1Dir 'clone-here'))
        }
        # with no speed test a start goes on: the clone reaches its own test of the folder
        $script:speedTest = $null; $ui.RepoBox.Text = 'not-a-full-path'; $a1lb = $ui.UpdLog.Text.Length
        Start-Clone; $a1.NoSpeedTest = $ui.UpdLog.Text.Substring($a1lb).Contains('Type a full folder path for the clone')
    } catch { $a1Err = "$_" } finally {
        $script:speedTest = $keepA1.Speed; $script:RepoDir = $keepA1.Repo; $script:gitExe = $keepA1.Git; $script:upd = $keepA1.Upd; $ui.RepoBox.Text = $keepA1.Box
        Remove-Item -LiteralPath $a1Dir -Recurse -Force -ErrorAction Ignore
    }
    Assert-Check (-not $a1Err -and @($a1.Values | Where-Object { -not $_ }).Count -eq 0) "while the speed test runs, Check, Build, Update and Clone each write one line and start nothing (A1; $(@($a1.Keys | ForEach-Object { "$_ $($a1[$_])" }) -join ' | ')$(if ($a1Err) { " | error: $a1Err" }))"
    # A2 (nit 5 of the review of 25a830f): after the server stops, the address of the Server page and of "Copy the
    # address" follow the port box; while the window tracks a server (its own, or an outside one, also one that still
    # loads in the state Stopped) they keep the port of that server
    $keepA2 = [pscustomobject]@{ State = $script:state; StateText = $ui.StateText.Text; Ext = $script:external; Port = $script:activePort; Box = $ui.PortBox.Text }
    $a2 = [ordered]@{}; $a2Err = ''
    try {
        $script:external = $false; Set-State 'Stopped' 'Stopped'; $script:activePort = '8123'; $ui.PortBox.Text = '8124'
        $a2.Stopped = "$(Get-ServerAddress) | $($ui.AddrText.Text)"
        $ui.PortBox.Text = '8125'; $script:activePort = '8123'; Set-State 'Ready' 'Ready'; $ui.PortBox.Text = '8126'
        $a2.Own = "$(Get-ServerAddress) | $($ui.AddrText.Text)"
        Set-State 'Stopped' 'Stopped'; $ui.PortBox.Text = '8127'; $script:external = $true; $script:activePort = '8123'
        $a2.Outside = "$(Get-ServerAddress)"
    } catch { $a2Err = "$_" } finally {
        $script:external = $false; $script:activePort = $keepA2.Port; $ui.PortBox.Text = $keepA2.Box; $script:external = $keepA2.Ext
        Set-State $keepA2.State $keepA2.StateText
    }
    $a2Want = [ordered]@{ Stopped = 'http://127.0.0.1:8124 | http://127.0.0.1:8124'; Own = 'http://127.0.0.1:8123 | http://127.0.0.1:8123'; Outside = 'http://127.0.0.1:8123' }
    $a2Diff = @($a2Want.Keys | Where-Object { [string]$a2[$_] -cne $a2Want[$_] } | ForEach-Object { "$_ [$($a2[$_])], want [$($a2Want[$_])]" })
    Assert-Check (-not $a2Err -and $a2Diff.Count -eq 0) "after a stop the address follows the port box, and a tracked server keeps its port (A2; differs: $($a2Diff -join ' ; ')$(if ($a2Err) { " | error: $a2Err" }))"
    # A3 (found by the lead): the path of each process is read one time, so a process that ends while
    # Get-BuildFolderUsers reads it makes nothing throw. A stand-in for Get-Process: "gone" gives a path in bin at the
    # first read and null at the next (it ended after the one read, so it counts by that read); "ended" fails at its
    # read, as a process that ended before it (PowerShell gives null for it: it counts as no user); "runs" runs from bin; "other" from elsewhere.
    $keepA3 = $script:RepoDir; $a3 = [ordered]@{}; $a3Err = ''
    try {
        $script:RepoDir = Join-Path ([System.IO.Path]::GetTempPath()) 'forge-a3-test'
        $a3Bin = Join-Path $script:RepoDir 'build-win\bin'
        ${function:Get-Process} = {
            $gone = [pscustomobject]@{ ProcessName = 'gone'; Reads = 0 }
            $gone | Add-Member -MemberType ScriptProperty -Name Path -Value { $this.Reads++; if ($this.Reads -eq 1) { Join-Path $a3Bin 'llama-server.exe' } else { $null } }
            $gone
            $ended = [pscustomobject]@{ ProcessName = 'ended' }
            $ended | Add-Member -MemberType ScriptProperty -Name Path -Value { throw 'a stand-in: the process has exited' }
            $ended
            [pscustomobject]@{ ProcessName = 'runs'; Path = (Join-Path $a3Bin 'llama-cli.exe') }
            [pscustomobject]@{ ProcessName = 'other'; Path = 'C:\Windows\notepad.exe' }
        }
        $a3Users = $null; $a3Throw = ''
        try { $a3Users = @(Get-BuildFolderUsers) } catch { $a3Throw = $_.Exception.Message }
        $a3.NoThrow = -not $a3Throw
        $a3.Users = (@($a3Users | ForEach-Object { $_.ProcessName }) -join ',') -ceq 'gone,runs'
    } catch { $a3Err = "$_" } finally {
        Remove-Item -LiteralPath function:Get-Process -ErrorAction Ignore
        $script:RepoDir = $keepA3
    }
    Assert-Check (-not $a3Err -and $a3.NoThrow -and $a3.Users) "a process that ends while the users of the build folder are read makes nothing throw, and each path is read one time (A3; throws: [$a3Throw] | users: [$(@($a3Users | ForEach-Object { $_.ProcessName }) -join ',')], want [gone,runs]$(if ($a3Err) { " | error: $a3Err" }))"
    "fake install: $t1 | restart code says: $t2"
    # "Install all" with fake installs: three tools in a row; then a failure in the middle stops the rest
    $script:installQueue = $null
    $mkR = { param($n) [pscustomobject]@{ Name = $n; State = 'missing'; Needed = $true; SizeGB = 0 } }
    $ui.SetupLog.Text = ''
    $script:setupSim = @{ fake = '1'; fakecode = '0'; CMake = 'missing'; Ninja = 'missing'; Git = 'missing' }
    $script:setupRows = @((& $mkR 'Git'), (& $mkR 'CMake'), (& $mkR 'Ninja'), (& $mkR 'NVIDIA driver'))
    "install list: $((Get-InstallList $script:setupRows | ForEach-Object { $_.Name }) -join ', ') (the driver has no package)"
    Start-AllInstalls -Confirmed
    for ($i = 0; $i -lt 300 -and ($script:step -or $script:setupBusy); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks }
    $ran = @([regex]::Matches($ui.SetupLog.Text, 'fake install of (\w+)') | ForEach-Object { $_.Groups[1].Value })
    $ui.SetupLog.Text = ''
    $script:setupSim['fakecode'] = '5'
    Start-AllInstalls -Confirmed
    for ($i = 0; $i -lt 300 -and ($script:step -or $script:setupBusy); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks }
    $ran2 = @([regex]::Matches($ui.SetupLog.Text, 'fake install of (\w+)') | ForEach-Object { $_.Groups[1].Value })
    "install all: ran [$($ran -join ', ')] | with a failure: ran [$($ran2 -join ', ')], queue left $($script:installQueue.Count), busy $($script:setupBusy)"
    "visual studio without c++ on this computer (real vswhere): [$(Get-VsWithoutCpp)]"
    # Visual Studio without the C++ tools: no winget button, not in Install all, and its own message
    $script:setupSim = @{ vsnocpp = 'C:\VS\BuildTools'; 'Visual Studio C++ tools' = 'missing' }
    $vsRow = (Get-SetupTools ([pscustomobject]@{ Maker = 'nvidia' })) | Where-Object { $_.Name -eq 'Visual Studio C++ tools' }
    $vsList = @(Get-InstallList @($vsRow)).Count
    Complete-ToolInstall 'Visual Studio C++ tools' -1978335135
    "visual studio without c++: command [$($vsRow.Command)] | installer $([bool]$vsRow.Installer) | in Install all $vsList | message: $($ui.SetupText.Text.Substring(0, [Math]::Min(70, $ui.SetupText.Text.Length)))"
    $script:setupSim = @{}
    "update waits for an install: $($ui.UpdLog.Text.Substring($before) -match 'Setup installs a tool now')"
    $script:setupSim = $keepSim2; $script:wingetExe = $keepWinget
    # the busy state of Setup follows what runs
    $keepNext = $script:setupNext; $tmpDir = [System.IO.Path]::GetTempPath()
    $pumpSteps = { for ($i = 0; $i -lt 80 -and ($script:step -or $script:steps.Count); $i++) { Start-Sleep -Milliseconds 100; Update-Tasks } }
    $script:setupBusy = $true; $script:step = $null; $script:test = $null; $script:steps.Clear(); $script:staleTicks = 0
    Clear-StaleBusy; Clear-StaleBusy; $b2 = $script:setupBusy; Clear-StaleBusy
    "stale busy: still busy after 2 ticks $b2, after 3 $($script:setupBusy)"
    $script:setupBusy = $true; $before = $ui.UpdLog.Text.Length
    Start-Steps @(New-Step 'a made-up step' $env:ComSpec ([string[]]@('/d', '/c', 'exit 0')) $tmpDir $null $null) { throw 'a made-up error in a callback' } { } { }
    & $pumpSteps
    "a callback that throws: busy after it $($script:setupBusy) | the log has it: $($ui.UpdLog.Text.Substring($before) -match 'Stopped: a made-up error')"
    $script:failSeen = ''
    Start-Steps @(New-Step 'download y.zip' $env:ComSpec ([string[]]@('/d', '/c', 'exit 0')) $tmpDir $null { throw 'y.zip has the wrong size' }) { } { param($s, $code) $script:failSeen = "$code $(Format-StepError)" } { }
    & $pumpSteps
    Start-Steps @(New-Step 'download z.zip' "$tmpDir\no-such-program.exe" ([string[]]@()) $tmpDir $null $null) { } { param($s, $code) $script:failSeen += " | $code $(Format-StepError)" } { }
    & $pumpSteps
    "failure text: [$($script:failSeen.Substring(0, [Math]::Min(150, $script:failSeen.Length)))]"
    $script:setupNext = 'Start'
    $script:setupBusy = $true; $script:step = New-Step 'download x' 'x.exe' ([string[]]@()) $tmpDir $null $null
    Update-SetupNext; $c1 = "$($ui.SetupNextBtn.Content)/$($ui.SetupNextBtn.Visibility), Check again on: $($ui.SetupCheckBtn.IsEnabled)"
    $ui.SetupCheckBtn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
    Update-Setup; $c2 = "$($ui.SetupNextBtn.Content)/$($ui.SetupNextBtn.Visibility)"
    $script:step = New-Step 'install x' 'x.exe' ([string[]]@()) $tmpDir $null $null -noCancel; Update-SetupNext; $c3 = "$($ui.SetupNextBtn.Visibility)"
    $script:step = $null; $script:setupBusy = $false; Update-SetupNext; $c4 = "$($ui.SetupNextBtn.Content), Check again on: $($ui.SetupCheckBtn.IsEnabled)"
    "next button: download runs $c1 | after Check again $c2 | installer runs $c3 | idle $c4"
    # The buttons that start work are off while other work runs, as their click refuses then (review: they
    # were on during a build of llama.cpp). CMake is made up as missing; no button is pressed.
    $keepSimW = $script:setupSim; $keepWingetW = $script:wingetExe; $keepUpdW = $script:upd
    $stateW = { "test $($ui.SetupTestBtn.IsEnabled), all $($ui.SetupAllBtn.IsEnabled), start $($ui.SetupNextBtn.IsEnabled), rows on $(@($script:setupRowBtns | Where-Object { $_.IsEnabled }).Count) of $($script:setupRowBtns.Count)" }
    try {
        $script:setupSim = @{ CMake = 'missing' }; $script:wingetExe = $env:ComSpec; $script:setupNext = 'Start'
        $script:upd = 'building'
        Show-SetupRows @(Get-SetupTools ([pscustomobject]@{ Maker = 'nvidia' }))
        $nW = $script:setupRowBtns.Count; $drawnW = @($script:setupRowBtns | Where-Object { $_.IsEnabled }).Count
        Update-SetupNext; $offW = & $stateW
        $script:upd = 'current'; Update-SetupNext; $onW = & $stateW
        $script:upd = 'building'; Update-SetupNext; $offW2 = & $stateW
    } finally { $script:setupSim = $keepSimW; $script:wingetExe = $keepWingetW; $script:upd = $keepUpdW; Update-SetupNext }
    $wantOff = "test False, all False, start False, rows on 0 of $nW"
    Assert-Check ($nW -gt 0 -and $drawnW -eq 0 -and $offW -ceq $wantOff -and $onW -ceq "test True, all True, start True, rows on $nW of $nW" -and $offW2 -ceq $wantOff) "the buttons of the Setup page that start work are off during a build of llama.cpp (rows drawn during it, on: $drawnW of $nW | build: $offW | none: $onW | build again: $offW2)"
    $script:setupNext = $keepNext
    $lb = $ui.LogBox.Text.Length
    $script:test = [pscustomobject]@{ Port = 1 }; Start-Server; $script:test = $null
    $script:dl = [pscustomobject]@{ Backend = 'cpu' }; Start-Server; $script:dl = $null
    "server start refused: during the test $($ui.LogBox.Text.Substring($lb) -match 'Setup test runs its own server') | during a programs download $($ui.LogBox.Text.Substring($lb) -match 'replaces the server programs')"
    # every control the script uses must be in the window; the timers swallow errors, so check here
    $text = Get-Content -LiteralPath $PSCommandPath -Raw
    $used = @([regex]::Matches($text, '\$ui\.([A-Za-z_][A-Za-z_0-9]*)') | ForEach-Object { $_.Groups[1].Value }) + @([regex]::Matches($text, "\`$ui\['([A-Za-z_0-9]+)'\]") | ForEach-Object { $_.Groups[1].Value }) | Sort-Object -Unique
    $missing = @($used | Where-Object { $_ -notin 'Keys', 'Values', 'Count' -and -not $ui[$_] })
    "controls used: $($used.Count) | missing: [$($missing -join ', ')]"
    $missingTune = @($script:tune | Where-Object { -not $ui["T_$($_.Name)"] } | ForEach-Object { $_.Name })
    "tune controls: $($script:tune.Count) | missing: [$($missingTune -join ', ')]"
    $keepTune = Get-TuneValues
    Set-TuneValues $null
    $base = Format-CommandLine
    "empty fields add nothing: $((Get-TuneArgs).Args.Count -eq 0)"
    Set-TuneValues @{ Temp = '0.7'; TopK = '40'; Reasoning = 'off'; Prio = 'high'; CacheTypeK = 'q8_0'; Predict = '-1'; Parallel = '2'; LoadMode = 'none' }
    "set fields give: $((Get-TuneArgs).Args -join ' ') | errors: $((Get-TuneArgs).Errors.Count)"
    $flagArgs = [string[]](@((Get-TuneArgs).Args) + '--version')
    if ($script:selfHasServer) {
        $fp = Start-Process -FilePath $ServerExe -ArgumentList $flagArgs -NoNewWindow -PassThru -Wait -RedirectStandardOutput ([System.IO.Path]::GetTempFileName()) -RedirectStandardError ([System.IO.Path]::GetTempFileName())
        "the server accepts these flags: exit code $($fp.ExitCode)"
    } else { Skip-SelfPart 'the server accepts the flags of the Performance page' 'no server program' }
    Set-TuneValues @{ Temp = '0,7'; TopP = '1.5'; TopK = 'abc' }
    "bad values: args=[$((Get-TuneArgs).Args -join ' ')] errors=$((Get-TuneArgs).Errors.Count): $((Get-TuneArgs).Errors -join ' / ')"
    $keepFile = $script:profilesFile
    $tempPf = Join-Path ([System.IO.Path]::GetTempPath()) ("forge-profiles-test-{0}.json" -f [guid]::NewGuid().ToString('N'))
    $script:profilesFile = $tempPf
    Set-TuneValues @{ Temp = '0.2'; Reasoning = 'on' }
    $keepExtra = $ui.ExtraBox.Text; $ui.ExtraBox.Text = '-np 3 --api-key "abc def ghi"'
    Save-Profile 'Test quoted'
    $script:savedExtra = '-np 7 --slots'; $ui.ExtraBox.Text = '-np 3 --api-key "abc def ghi"'
    "settings keep the earlier extra options while a key is in the box: [$(Get-ExtraToSave)]"
    $ui.ExtraBox.Text = '-np 4'; "and take the new ones when the key is gone: [$(Get-ExtraToSave)]"
    $ui.ExtraBox.Text = '-np 3 --api-key "abc def ghi"'; $ui.LogBox.Clear()
    $script:savedExtra = '--slots --api_key old-key'; "a kept text with a key is not written back: [$(Get-ExtraToSave)]"
    "quoted key leaves nothing in the file: extra=[$(((Get-Profiles)['Test quoted']).Extra)] part of key in file: $((Get-Content $script:profilesFile -Raw) -match 'abc|def|ghi')"
    Remove-Profile 'Test quoted'
    $ui.ExtraBox.Text = '-np 3'
    Save-Profile 'Test one'
    $ui.ExtraBox.Text = '-np 3 --tools all --api-key s3cret --AGENT --mcp_servers_config C:\m.json -b 64'
    Save-Profile 'Test two'
    "profile from extra options with tools: extra=[$(((Get-Profiles)['Test two']).Extra)]"
    $ui.ExtraBox.Text = '--models-dir C:\models -np 2'
    Save-Profile 'Test three'; "models-dir and -np stay in a profile: [$(((Get-Profiles)['Test three']).Extra)]"; Remove-Profile 'Test three'
    $ui.ExtraBox.Text = '-a --agent --slots'
    Set-ProfileData ([ordered]@{ Moe = '1'; Ctx = '4096'; Ngl = '1'; Threads = '1'; Extra = '-np 9'; Tune = @{} })
    "words that load other options count: $(Test-HasToolsWord '--models_preset C:\p.ini') $(Test-HasToolsWord '-hf user/repo') $(Test-HasToolsWord '--hf-repo=user/repo') | plain: $(Test-HasToolsWord '-np 2 --slots -hff file.gguf') $(Test-HasToolsWord '--models-dir C:\models -np 2')"
    "alias named --agent stays whole: [$($ui.ExtraBox.Text)]"
    $ui.ExtraBox.Text = '--slots'
    Set-ProfileData ([ordered]@{ Moe = '1'; Ctx = '4096'; Ngl = '1'; Threads = '1'; Extra = '-np 9 --tools all'; Tune = @{} })
    "profile with a tools option is not used: [$($ui.ExtraBox.Text)]"
    Set-ProfileData ([ordered]@{ Moe = '1'; Ctx = '4096'; Ngl = '1'; Threads = '1'; Extra = '-np 9'; Tune = @{} })
    "plain profile is used: [$($ui.ExtraBox.Text)]"
    $ui.LogBox.Clear()
    Remove-Profile 'Test two'
    Set-TuneValues @{ Temp = '0.2'; Reasoning = 'on' }
    Set-TuneValues $null; $ui.ExtraBox.Text = ''
    Set-ProfileData (Get-Profiles)['Test one']
    "profile round trip: tune=[$((Get-TuneArgs).Args -join ' ')] extra=[$($ui.ExtraBox.Text)] file has the key: $((Get-Content $script:profilesFile -Raw) -match 's3cret') | has Key or Tools: $((Get-Content $script:profilesFile -Raw) -match '"(Key|Tools)"')"
    Remove-Profile 'Test one'; "profiles after delete: $((Get-Profiles).Count)"
    Remove-Item -LiteralPath $tempPf -Force
    $script:profilesFile = $keepFile; $ui.ExtraBox.Text = $keepExtra
    Set-TuneValues $keepTune
    "command line is as before the test: $((Format-CommandLine) -eq $base -or $keepTune.Count -gt 0)"
    "repo: $($script:RepoDir) | exe: $ServerExe"
    "built: $($ui.BuiltText.Text)"
    "source: $($ui.SourceText.Text)"
    "remote: $($ui.RemoteText.Text) | origin: $($ui.OriginText.Text)"
    $keepCh = $ui.ChannelBox.SelectedIndex
    foreach ($i in 0, 1) {
        $ui.ChannelBox.SelectedIndex = $i; Update-Versions
        "channel $(Get-Channel): state=$($script:upd) | pill: $($ui.UpdText.Text) | button: $($ui.UpdBtn.Content) enabled=$($ui.UpdBtn.IsEnabled) | bar: $($ui.VerText.Text)"
    }
    "release info: newest=$($script:source.Release) at=$($script:source.AtRelease) newer=$($script:source.RelNewer) past=$($script:source.RelPast)"
    $ui.ChannelBox.SelectedIndex = $keepCh; Update-Versions
    Show-Prerequisites (Get-Prerequisites 'build' $script:RepoDir)
    "tools:`n$($ui.PreBox.Text)"
    "vc env: arch=$($script:vcEnv['VSCMD_ARG_TGT_ARCH']) vars=$($script:vcEnv.Count)"
    "build folder users: $((Get-BuildFolderUsers | ForEach-Object { $_.ProcessName }) -join ', ')"
    "is repo (temp folder): $(Test-IsRepo ([System.IO.Path]::GetTempPath()))"
    $t = Join-Path ([System.IO.Path]::GetTempPath()) ("llamagui-restore-test-{0}" -f [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path "$t\bin", "$t\old" | Out-Null
    'new' | Set-Content "$t\bin\a.txt"; 'new only' | Set-Content "$t\bin\c.txt"; 'old' | Set-Content "$t\old\a.txt"; 'old' | Set-Content "$t\old\b.txt"
    Restore-Folder "$t\bin" "$t\old"
    "restore: files=[$((Get-ChildItem "$t\bin" -Name) -join ',')] a=$(Get-Content "$t\bin\a.txt") leftovers=[$((Get-ChildItem $t -Name) -join ',')]"
    Remove-Item -LiteralPath $t -Recurse -Force
    $task.Protected = $true; $task.Stop(); "protected runner ignores Stop: $($task.Protected)"; $task.Protected = $false
    "restore mark: $(Get-RestoreMark) present=$(Test-RestoreNeeded)"
    [void]$script:failedDirs.Add($script:RepoDir); $one = Test-RestoreNeeded
    $keepDir = $script:RepoDir; $script:RepoDir = 'C:\other-repo'; $other = Test-RestoreNeeded; $script:RepoDir = $keepDir
    [void]$script:failedDirs.Remove($script:RepoDir)
    # Codex review F1 (RC-1.4): Forge starts no program file to read its version or its options before the file
    # passes a check of its headers. A stand-in for the start counts the starts; nothing starts here.
    $peDir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-pe-test-' + [guid]::NewGuid().ToString('N'))
    $keepPe = @{ Exe = $script:ServerExe; Start = $script:startProbe; Cache = $script:optionCache; Runner = $script:runner; TestRunner = $script:testRunner; SetExe = ${function:Set-ServerExe}
        State = $script:state; Active = $script:activePort; SetupText = $ui.SetupText.Text; SpeedText = $ui.SpeedTestText.Text }
    try {
        $peBytes = [System.IO.File]::ReadAllBytes((Join-Path $env:SystemRoot 'System32\where.exe'))
        $peFiles = [ordered]@{ text = [System.Text.Encoding]::ASCII.GetBytes('not a program'); cut = [byte[]]$peBytes[0..([int]($peBytes.Length / 2))]; mz = [byte[]](@(77, 90) + @(0) * 1022); whole = $peBytes }
        foreach ($k in @($peFiles.Keys)) { $d = Join-Path $peDir $k; New-Item -ItemType Directory -Force -Path $d | Out-Null; [System.IO.File]::WriteAllBytes((Join-Path $d 'llama-server.exe'), [byte[]]$peFiles[$k]) }
        $verdicts = @(@($peFiles.Keys) | ForEach-Object { Test-ProgramFile (Join-Path $peDir "$_\llama-server.exe") })
        $script:probeStarts = 0
        $script:startProbe = { param($psi) $script:probeStarts++; throw 'a stand-in: nothing starts' }
        $script:optionCache = @{}
        foreach ($k in 'text', 'cut', 'mz') { $bad = Join-Path $peDir "$k\llama-server.exe"; $script:ServerExe = $bad; [void](Get-BuiltVersion); [void](Get-ToolOutput $bad @('--version') 1000) }
        $badStarts = $script:probeStarts
        $script:ServerExe = Join-Path $peDir 'whole\llama-server.exe'; [void](Get-BuiltVersion)
        $goodStarts = $script:probeStarts - $badStarts
        Assert-Check ((($verdicts -join ' ') -ceq 'False False False True') -and $badStarts -eq 0 -and $goodStarts -eq 1) "a broken program file is not started to read its version (headers of a text file, a cut-off program, MZ only, a whole program: $($verdicts -join ', ') | starts for the broken ones: $badStarts | for the whole one: $goodStarts)"
        # G-12: Start, the Setup test and the speed test start no such file either. Stand-ins for the two runners
        # count the starts; nothing starts here.
        $fakeG = [pscustomobject]@{ Running = $false; ExitCode = 0; P = [pscustomobject]@{ Id = 4243 }; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new(); Calls = 0 }
        $fakeG | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) $this.Calls++; $this.Running = $true }
        $fakeG | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Running = $false }
        $script:runner = $fakeG; $script:testRunner = $fakeG; ${function:Set-ServerExe} = { }
        $script:ServerExe = Join-Path $peDir 'text\llama-server.exe'
        $logG = $ui.LogBox.Text.Length
        Start-Server; $saidStart = $ui.LogBox.Text.Substring($logG) -match 'is not a whole program file'
        Start-SetupTest; $saidSetup = $ui.SetupText.Text -match 'is damaged'
        Start-SpeedTest; $saidSpeed = $ui.SpeedTestText.Text -match 'is damaged'
        Assert-Check ($fakeG.Calls -eq 0 -and $saidStart -and $saidSetup -and $saidSpeed) "Start, the Setup test and the speed test start no program file that fails the check of its headers (starts: $($fakeG.Calls) | Start refused: $saidStart | Setup test: $saidSetup | speed test: $saidSpeed)"
    } finally {
        $script:ServerExe = $keepPe.Exe; $script:startProbe = $keepPe.Start; $script:optionCache = $keepPe.Cache
        $script:runner = $keepPe.Runner; $script:testRunner = $keepPe.TestRunner; ${function:Set-ServerExe} = $keepPe.SetExe
        $script:test = $null; $script:speedTest = $null; $script:setupBusy = $false; $script:activePort = $keepPe.Active
        if ($script:state -ne $keepPe.State) { Set-State $keepPe.State $keepPe.State }
        $ui.SetupText.Text = $keepPe.SetupText; $ui.SpeedTestText.Text = $keepPe.SpeedText
        if ($null -ne $logG -and $ui.LogBox.Text.Length -ge $logG) { $ui.LogBox.Text = $ui.LogBox.Text.Substring(0, $logG) }
        Remove-Item -LiteralPath $peDir -Recurse -Force -ErrorAction Ignore
    }
    # Go back (plan AC-5.5, remediation claim 1), in a temp llama.cpp folder: nothing in the folder of the user changes
    $keepRepoG = $script:RepoDir; $keepUpdG = $script:upd; $keepGbv = ${function:Get-BuiltVersion}; $keepCopyG = $script:copyFolder; $keepExeG = $script:ServerExe
    $keepRmG = $script:removeFolder; $script:gHold = $null
    $gRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-goback-test-' + [guid]::NewGuid().ToString('N'))
    $gBin = Join-Path $gRoot 'build-win\bin'; $gOld = Join-Path $gRoot 'build-win\bin.before-update'; $gWent = Join-Path $gRoot 'build-win\bin.went-back'
    $mkBuild = {
        foreach ($d in $gBin, $gOld, $gWent, "$gOld.new", "$gOld.earlier", "$gBin.failed-build") { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction Ignore }
        foreach ($d in $gBin, $gOld) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
        Set-Content -LiteralPath (Join-Path $gBin 'llama-server.exe') -Value 'new' -Encoding ascii
        Set-Content -LiteralPath (Join-Path $gBin 'only-in-new.dll') -Value 'new' -Encoding ascii
        Set-Content -LiteralPath (Join-Path $gOld 'llama-server.exe') -Value 'old' -Encoding ascii
        Set-Content -LiteralPath (Join-Path $gOld 'ggml-old.dll') -Value 'old dll' -Encoding ascii
        Write-CopyManifest $gOld
    }
    $readBin = { $f = Join-Path $gBin 'llama-server.exe'; if (Test-Path -LiteralPath $f) { (Get-Content -LiteralPath $f -Raw).Trim() } else { '(no program)' } }
    try {
        $script:RepoDir = $gRoot
        # the files here are text, not programs: Forge must not start one to read its version
        ${function:Get-BuiltVersion} = { $null }
        # 1. a build runs: Go back refuses, and its button is off
        & $mkBuild; $script:upd = 'building'; Update-GoBackBtn; $btnBusy = $ui.GoBackBtn.IsEnabled
        Start-GoBack -Confirmed; $busyKept = (& $readBin) -eq 'new'
        $script:upd = 'current'; Update-GoBackBtn; $btnFree = $ui.GoBackBtn.IsEnabled
        Assert-Check (-not $btnBusy -and $busyKept -and $btnFree) "go back waits for other work (button during a build: $btnBusy | the new build stays: $busyKept | button after it: $btnFree)"
        # 2. Go back puts the copy back as a whole (no file of the new build stays in bin, and the copy is used
        #    up), and keeps the build that it replaced as bin.went-back, with Go forward (RC-1.3)
        Start-GoBack -Confirmed
        $back = (& $readBin) -eq 'old'; $noNew = -not (Test-Path -LiteralPath (Join-Path $gBin 'only-in-new.dll')); $usedUp = -not (Test-Path -LiteralPath $gOld)
        $wentKept = (Test-Path -LiteralPath (Join-Path $gWent 'only-in-new.dll')) -and (Get-Content -LiteralPath (Join-Path $gWent 'llama-server.exe') -Raw).Trim() -eq 'new'
        Update-GoBackBtn; $btnAfter = $ui.GoBackBtn.IsEnabled; $fwdOn = $ui.GoForwardBtn.IsEnabled -and $ui.GoForwardBtn.Visibility -eq 'Visible'
        Assert-Check ($back -and $noNew -and $usedUp -and -not $btnAfter -and $wentKept -and $fwdOn) "go back puts the previous build back as a whole, and keeps the build that it replaced (old program back: $back | no file of the new build in bin: $noNew | copy used up: $usedUp | button after: $btnAfter | bin.went-back holds the new build: $wentKept | Go forward on: $fwdOn)"
        # 3. RC-1.1: Go back and the rollback of a failed build use a copy only when its manifest lists each file
        #    with its size: a copy with no manifest, or with a file of another size, is no build to go back to
        & $mkBuild; Remove-Item -LiteralPath (Join-Path $gOld $script:copyManifestName) -Force
        Update-GoBackBtn; $btnNoList = $ui.GoBackBtn.IsEnabled
        Start-GoBack -Confirmed; $noListKept = (& $readBin) -eq 'new'
        & $mkBuild; Set-Content -LiteralPath (Join-Path $gOld 'ggml-old.dll') -Value 'o' -Encoding ascii
        Update-GoBackBtn; $btnCut = $ui.GoBackBtn.IsEnabled
        Start-GoBack -Confirmed; $cutKept = (& $readBin) -eq 'new'
        $script:backupMade = $true; Restore-Programs; $rollKept = (& $readBin) -eq 'new'
        Clear-RestoreMarks
        Assert-Check (-not $btnNoList -and $noListKept -and -not $btnCut -and $cutKept -and $rollKept) "go back refuses a copy without its manifest (no manifest: button $btnNoList, the current build stays $noListKept | a file of another size: button $btnCut, stays $cutKept | the rollback of a failed build refuses it too: $rollKept)"
        # 4. RC-1.2: the copy goes to a folder of its own and the manifest comes last: a copy that stops after its
        #    first file leaves the earlier copy as it was (a stand-in for the copy)
        & $mkBuild
        ${function:Get-BuiltVersion} = { [pscustomobject]@{ Version = 'x'; Build = '1'; Commit = 'abc' } }
        $script:copyFolder = { param([string]$from, [string]$to) New-Item -ItemType Directory -Force -Path $to | Out-Null; Copy-Item -LiteralPath (Join-Path $from 'llama-server.exe') -Destination $to; throw 'a stand-in for a copy that stops' }
        $stopErr = ''; try { Backup-Programs } catch { $stopErr = $_.Exception.Message }
        $earlierKept = (Test-CopyManifest $gOld) -and (Get-Content -LiteralPath (Join-Path $gOld 'llama-server.exe') -Raw).Trim() -eq 'old' -and -not $script:backupMade
        $script:copyFolder = $keepCopyG
        try { Backup-Programs } catch { }
        $newCopy = (Test-CopyManifest $gOld) -and (Test-Path -LiteralPath (Join-Path $gOld 'only-in-new.dll')) -and -not (Test-Path -LiteralPath "$gOld.new") -and $script:backupMade
        $script:backupMade = $false
        Assert-Check ($stopErr -and $earlierKept -and $newCopy) "a copy that stops before its manifest leaves the earlier copy as it was (the swap after it: checks A to F; stopped: $([bool]$stopErr) | the earlier copy is whole: $earlierKept | the next copy is whole, with no part folder left: $newCopy)"
        # 5. RC-1.6: Go forward puts the replaced build back, and the old build is the copy again; a Ready of a
        #    server from bin, or the next build, removes bin.went-back
        & $mkBuild; ${function:Get-BuiltVersion} = { $null }
        Start-GoBack -Confirmed; Start-GoForward -Confirmed
        $fwdBack = (& $readBin) -eq 'new' -and (Test-Path -LiteralPath (Join-Path $gBin 'only-in-new.dll')) -and (Test-PreviousBuild) -and -not (Test-Path -LiteralPath $gWent)
        Start-GoBack -Confirmed; $wentThere = Test-Path -LiteralPath $gWent
        $script:ServerExe = Join-Path $gBin 'llama-server.exe'; Clear-WentBack
        $readyGone = -not (Test-Path -LiteralPath $gWent)
        $readyCallsW = ${function:Update-Status}.ToString() -match 'if \(-not \$script:external\) \{ Clear-WentBack \}'
        & $mkBuild; Start-GoBack -Confirmed
        ${function:Get-BuiltVersion} = { $null }
        try { Backup-Programs } catch { }; $noRunKept = Test-Path -LiteralPath $gWent; $script:backupMade = $false
        ${function:Get-BuiltVersion} = { [pscustomobject]@{ Version = 'x'; Build = '1'; Commit = 'abc' } }
        try { Backup-Programs } catch { }; $buildKept = Test-Path -LiteralPath $gWent
        if (Get-Command Complete-Build -ErrorAction Ignore) { try { Complete-Build } catch { } }
        $buildGone = $buildKept -and -not (Test-Path -LiteralPath $gWent); $script:backupMade = $false
        Update-GoBackBtn; $fwdOff = -not $ui.GoForwardBtn.IsEnabled -and $ui.GoForwardBtn.Visibility -ne 'Visible'
        Assert-Check ($fwdBack -and $wentThere -and $readyGone -and $readyCallsW -and $noRunKept -and $buildGone -and $fwdOff) "go forward puts the replaced build back, and a Ready or the next complete copy removes bin.went-back (Go forward: $fwdBack | Ready of a server from bin removes it: $readyGone, Update-Status calls it for the server of this window: $readyCallsW | a build with no new copy keeps it: $noRunKept | the next complete copy removes it: $buildGone | Go forward off after: $fwdOff)"
        # Round 3 of the review of 25a830f: the swap of the copy. The earlier copy steps aside (bin.before-update.earlier),
        # the new copy moves in, and the side copy goes last. A stop at any line leaves a whole earlier copy, or Forge
        # puts it back (Repair-ProgramsCopy). Files are held open with a real handle that does not share delete, as a
        # virus scanner holds them; a remove that fails is a stand-in ($script:removeFolder).
        $gSide = "$gOld.earlier"
        $gRun = { [pscustomobject]@{ Version = 'x'; Build = '1'; Commit = 'abc' } }
        $gShow = { param($c) @($c.Keys | ForEach-Object { "$_ $($c[$_])" }) -join ' | ' }
        $gIsOld = { param($d) (Test-CopyManifest $d) -and (Get-Content -LiteralPath (Join-Path $d 'llama-server.exe') -Raw).Trim() -eq 'old' }
        $gIsNew = { param($d) (Test-CopyManifest $d) -and (Test-Path -LiteralPath (Join-Path $d 'only-in-new.dll')) }
        $gClean = { -not (Test-Path -LiteralPath "$gOld.new") -and -not (Test-Path -LiteralPath $gSide) }
        $gFailOn = { param([string]$suffix) $script:gFailSuffix = $suffix; $script:removeFolder = { param([string]$dir) if ($dir.EndsWith($script:gFailSuffix)) { throw 'a stand-in for a remove that fails' }; Remove-Item -LiteralPath $dir -Recurse -Force } }
        # A (row 3, the finding): the move in fails, because a file of the new copy is held open
        $chkA = [ordered]@{}; $errA = ''
        try {
            & $mkBuild; ${function:Get-BuiltVersion} = $gRun
            $script:copyFolder = { param([string]$from, [string]$to) Copy-Item -LiteralPath $from -Destination $to -Recurse; $script:gHold = [System.IO.File]::Open((Join-Path $to 'only-in-new.dll'), 'Open', 'Read', 'Read') }
            $aErr = ''; try { Backup-Programs } catch { $aErr = $_.Exception.Message }
            $chkA.Error = [bool]$aErr; $chkA.NotMade = -not $script:backupMade; $chkA.Earlier = & $gIsOld $gOld
            $chkA.Prev = Test-PreviousBuild; Update-GoBackBtn; $chkA.Button = $ui.GoBackBtn.IsEnabled
            $script:gHold.Dispose(); $script:gHold = $null; $script:copyFolder = $keepCopyG
            $nErr = ''; try { Backup-Programs } catch { $nErr = $_.Exception.Message }
            $chkA.Next = -not $nErr -and (& $gIsNew $gOld) -and (& $gClean)
        } catch { $errA = "$_" } finally { if ($script:gHold) { $script:gHold.Dispose(); $script:gHold = $null }; $script:copyFolder = $keepCopyG; $script:backupMade = $false }
        Assert-Check (-not $errA -and @($chkA.Values | Where-Object { -not $_ }).Count -eq 0) "a move of the new copy that fails leaves the earlier copy whole and in place, and Go back on (A; $(& $gShow $chkA)$(if ($errA) { " | error: $errA" }))"
        # B (row 2): the earlier copy cannot step aside, because one of its files is held open
        $chkB = [ordered]@{}; $errB = ''
        try {
            & $mkBuild; ${function:Get-BuiltVersion} = $gRun
            $script:gHold = [System.IO.File]::Open((Join-Path $gOld 'ggml-old.dll'), 'Open', 'Read', 'Read')
            $bErr = ''; try { Backup-Programs } catch { $bErr = $_.Exception.Message }
            $chkB.Error = [bool]$bErr; $chkB.NotMade = -not $script:backupMade; $chkB.Earlier = & $gIsOld $gOld; $chkB.NoSide = -not (Test-Path -LiteralPath $gSide)
        } catch { $errB = "$_" } finally { if ($script:gHold) { $script:gHold.Dispose(); $script:gHold = $null }; $script:backupMade = $false }
        Assert-Check (-not $errB -and @($chkB.Values | Where-Object { -not $_ }).Count -eq 0) "an earlier copy with a file held open stays whole, and the copy ends with an error (B; $(& $gShow $chkB)$(if ($errB) { " | error: $errB" }))"
        # C (row 4): Forge ended between the two moves. The repair puts the earlier copy back; in a test run the call
        # at the start of the window changes nothing
        $chkC = [ordered]@{}; $errC = ''
        try {
            & $mkBuild; ${function:Get-BuiltVersion} = $gRun
            [System.IO.Directory]::Move($gOld, $gSide)
            Copy-Item -LiteralPath $gBin -Destination "$gOld.new" -Recurse; Write-CopyManifest "$gOld.new"
            Repair-ProgramsCopy -AtStart
            $chkC.TestRunSkips = -not (Test-Path -LiteralPath $gOld) -and (Test-Path -LiteralPath $gSide)
            $chkC.StartCalls = [bool]((Get-Content -LiteralPath $PSCommandPath -Raw) -match '(?m)^Repair-ProgramsCopy -AtStart\r?\nUpdate-Versions\r?$')
            $lbC = $ui.UpdLog.Text.Length
            Repair-ProgramsCopy
            $chkC.Back = (& $gIsOld $gOld) -and -not (Test-Path -LiteralPath $gSide)
            $chkC.Prev = Test-PreviousBuild; Update-GoBackBtn; $chkC.Button = $ui.GoBackBtn.IsEnabled
            $chkC.Log = $ui.UpdLog.Text.Substring($lbC).Contains($gOld)
            $cErr = ''; try { Backup-Programs } catch { $cErr = $_.Exception.Message }
            $chkC.Next = -not $cErr -and (& $gIsNew $gOld) -and (& $gClean)
            # the next build puts the earlier copy back first: a copy that then stops leaves it whole in place
            $gRow4 = { & $mkBuild; [System.IO.Directory]::Move($gOld, $gSide); Copy-Item -LiteralPath $gBin -Destination "$gOld.new" -Recurse; Write-CopyManifest "$gOld.new" }
            & $gRow4
            $script:copyFolder = { param([string]$from, [string]$to) throw 'a stand-in for a copy that stops' }
            try { Backup-Programs } catch { }
            $script:copyFolder = $keepCopyG
            $chkC.BuildFirst = & $gIsOld $gOld
            # a repair that fails (a file of the side copy is held open) stops the build, and the side copy stays whole
            & $gRow4
            $script:gHold = [System.IO.File]::Open((Join-Path $gSide 'ggml-old.dll'), 'Open', 'Read', 'Read')
            $rErr = ''; try { Backup-Programs } catch { $rErr = $_.Exception.Message }
            $script:gHold.Dispose(); $script:gHold = $null
            $chkC.RepairFails = [bool]$rErr -and (& $gIsOld $gSide) -and -not $script:backupMade
            # the call at the start of a window that is no test run (-TestRun $false; $script:testRun stays): it repairs, and
            # a repair that fails there (a file of the side copy is held) writes its line and does not throw
            & $gRow4
            Repair-ProgramsCopy -AtStart -TestRun $false
            $chkC.StartRepairs = (& $gIsOld $gOld) -and -not (Test-Path -LiteralPath $gSide)
            & $gRow4
            $script:gHold = [System.IO.File]::Open((Join-Path $gSide 'ggml-old.dll'), 'Open', 'Read', 'Read')
            $lbS = $ui.UpdLog.Text.Length; $sErr = ''
            try { Repair-ProgramsCopy -AtStart -TestRun $false } catch { $sErr = $_.Exception.Message }
            $script:gHold.Dispose(); $script:gHold = $null
            $chkC.StartHeldLogs = -not $sErr -and $ui.UpdLog.Text.Substring($lbS).Contains($gSide) -and (& $gIsOld $gSide)
        } catch { $errC = "$_" } finally { if ($script:gHold) { $script:gHold.Dispose(); $script:gHold = $null }; $script:copyFolder = $keepCopyG; $script:backupMade = $false }
        Assert-Check (-not $errC -and @($chkC.Values | Where-Object { -not $_ }).Count -eq 0) "a swap that stopped between its two moves: Forge puts the earlier copy back, and not in a test run (C; $(& $gShow $chkC)$(if ($errC) { " | error: $errC" }))"
        # D (row 5): the remove of the side copy fails after the move in: no error, and the next copy removes it.
        # Rule 1: a whole side copy beside a whole bin.before-update never goes over it.
        $chkD = [ordered]@{}; $errD = ''
        try {
            & $mkBuild; ${function:Get-BuiltVersion} = $gRun; & $gFailOn '.earlier'
            $lbD = $ui.UpdLog.Text.Length
            $dErr = ''; try { Backup-Programs } catch { $dErr = $_.Exception.Message }
            $chkD.NoError = -not $dErr; $chkD.Made = $script:backupMade; $chkD.NewCopy = & $gIsNew $gOld
            $chkD.Log = $ui.UpdLog.Text.Substring($lbD).Contains($gSide)
            $script:removeFolder = $keepRmG; $script:backupMade = $false
            try { Backup-Programs } catch { }
            $chkD.LeftoverGone = (& $gIsNew $gOld) -and (& $gClean)
            & $mkBuild; Copy-Item -LiteralPath $gOld -Destination $gSide -Recurse
            Set-Content -LiteralPath (Join-Path $gSide 'llama-server.exe') -Value 'older' -Encoding ascii; Write-CopyManifest $gSide
            Copy-Item -LiteralPath $gBin -Destination "$gOld.new" -Recurse; Write-CopyManifest "$gOld.new"
            $lbD1 = $ui.UpdLog.Text.Length
            Repair-ProgramsCopy
            # and it tries nothing: no line that it could not put a copy back
            $chkD.Rule1 = (& $gIsOld $gOld) -and (Test-Path -LiteralPath $gSide) -and -not $ui.UpdLog.Text.Substring($lbD1).Contains('Could not put the earlier copy')
        } catch { $errD = "$_" } finally { $script:removeFolder = $keepRmG; $script:backupMade = $false }
        Assert-Check (-not $errD -and @($chkD.Values | Where-Object { -not $_ }).Count -eq 0) "a side copy that cannot be removed is a line in the log, and never goes over a whole copy (D; $(& $gShow $chkD)$(if ($errD) { " | error: $errD" }))"
        # F (row 6): row 5 with a side copy that is still whole, then Go back: the repair takes no copy of two builds
        # back, Go forward works, and Go back is on again after it
        $chkF = [ordered]@{}; $errF = ''
        try {
            & $mkBuild; ${function:Get-BuiltVersion} = $gRun; & $gFailOn '.earlier'
            try { Backup-Programs } catch { }; $script:backupMade = $false
            $chkF.Row5 = (& $gIsNew $gOld) -and (& $gIsOld $gSide)
            Start-GoBack -Confirmed
            Repair-ProgramsCopy
            $chkF.NoCopy = -not (Test-Path -LiteralPath $gOld) -and -not (Test-PreviousBuild)
            Start-GoForward -Confirmed
            $chkF.Forward = (& $readBin) -eq 'new' -and -not (Test-Path -LiteralPath $gWent)
            Update-GoBackBtn; $chkF.BackOn = $ui.GoBackBtn.IsEnabled
            $script:removeFolder = $keepRmG
            try { Backup-Programs } catch { }
            $chkF.Next = (& $gIsNew $gOld) -and (& $gClean)
        } catch { $errF = "$_" } finally { $script:removeFolder = $keepRmG; $script:backupMade = $false }
        Assert-Check (-not $errF -and @($chkF.Values | Where-Object { -not $_ }).Count -eq 0) "a side copy left by a stopped remove is not put back after Go back, and both buttons keep working (F; $(& $gShow $chkF)$(if ($errF) { " | error: $errF" }))"
        # G (a finding of the Codex review of 781886f): row 4 while a scanner holds a manifest open. The earlier copy in
        # the side folder is never removed as a leftover: with the manifest of .new held, the repair still puts it back;
        # with its own manifest held, the build stops and each of its files stays
        $chkG = [ordered]@{}; $errG = ''
        try {
            & $mkBuild; ${function:Get-BuiltVersion} = $gRun
            [System.IO.Directory]::Move($gOld, $gSide); Copy-Item -LiteralPath $gBin -Destination "$gOld.new" -Recurse; Write-CopyManifest "$gOld.new"
            $script:gHold = [System.IO.File]::Open((Join-Path "$gOld.new" $script:copyManifestName), 'Open', 'Read', 'None')
            $gErr1 = ''; try { Backup-Programs } catch { $gErr1 = $_.Exception.Message }
            $script:gHold.Dispose(); $script:gHold = $null
            $chkG.NewHeld = (& $gIsOld $gOld) -and (Test-PreviousBuild)
            # a file whose name comes before the manifest: a remove meets it first
            & $mkBuild; Set-Content -LiteralPath (Join-Path $gOld 'a-first.dll') -Value 'old' -Encoding ascii; Write-CopyManifest $gOld
            [System.IO.Directory]::Move($gOld, $gSide); Copy-Item -LiteralPath $gBin -Destination "$gOld.new" -Recurse; Write-CopyManifest "$gOld.new"
            $script:gHold = [System.IO.File]::Open((Join-Path $gSide $script:copyManifestName), 'Open', 'Read', 'None')
            $gErr2 = ''; try { Backup-Programs } catch { $gErr2 = $_.Exception.Message }
            $script:gHold.Dispose(); $script:gHold = $null
            $chkG.SideHeld = [bool]$gErr2 -and (& $gIsOld $gSide) -and -not $script:backupMade
            # its text tells no one to remove or delete the copy: it can be whole (a move refused for another reason). The
            # path is taken out first: a temp folder can have such a word in its name. And what it says holds: with the
            # folder moved out, the next build keeps a copy of the programs in bin as its way back.
            $gText = $gErr2.Replace($gSide, '')
            $chkG.KeepText = $gText -notmatch '(?i)remove|delete' -and $gText.Contains('move that folder out of build-win') -and $gText.Contains('The Update log of that build says whether it keeps a copy of the programs in bin as its way back')
            $gOut = "$gRoot\moved-out"; [System.IO.Directory]::Move($gSide, $gOut)
            $gErr5 = ''; try { Backup-Programs } catch { $gErr5 = $_.Exception.Message }
            $chkG.MovedOut = -not $gErr5 -and $script:backupMade -and (& $gIsNew $gOld) -and (& $gClean) -and (& $gIsOld $gOut)
            # and with programs in bin that do not run, the log of the build says that it has no way back
            $script:backupMade = $false; Remove-Item -LiteralPath $gOld -Recurse -Force
            ${function:Get-BuiltVersion} = { $null }; $lbG = $ui.UpdLog.Text.Length
            $gErr6 = ''; try { Backup-Programs } catch { $gErr6 = $_.Exception.Message }
            ${function:Get-BuiltVersion} = $gRun
            $chkG.NoRunSaid = -not $gErr6 -and -not $script:backupMade -and $ui.UpdLog.Text.Substring($lbG).Contains('This build has no way back.')
            # with no llama-server.exe in bin (a first build of a new clone) the line says only what Forge knows: this
            # build makes no copy, and a complete earlier copy is there or is not. It sets no backupMade, and it never
            # says "no way back", "Kept" or what Go back will do (the lead, 2026-12-11)
            # (bin holds another program, as after a build that stopped before llama-server.exe was linked)
            $gExe = Join-Path $gBin 'llama-server.exe'; $gExeKeep = Get-Content -LiteralPath $gExe -Raw; Remove-Item -LiteralPath $gExe -Force
            $gCli = Join-Path $gBin 'llama-cli.exe'; Set-Content -LiteralPath $gCli -Value 'cli' -Encoding ascii
            $lbG2 = $ui.UpdLog.Text.Length; $gErr7 = ''; try { Backup-Programs } catch { $gErr7 = $_.Exception.Message }
            $gLog7 = $ui.UpdLog.Text.Substring($lbG2)
            $chkG.NoExeNone = -not $gErr7 -and -not $script:backupMade -and $gLog7.Contains('There is no llama-server.exe in bin, so this build makes no copy of the programs.') -and -not $gLog7.Contains('no programs') -and -not $gLog7.Contains('way back') -and -not $gLog7.Contains('Kept') -and -not $gLog7.Contains('Go back')
            Copy-Item -LiteralPath $gOut -Destination $gOld -Recurse
            $lbG3 = $ui.UpdLog.Text.Length; $gErr8 = ''; try { Backup-Programs } catch { $gErr8 = $_.Exception.Message }
            $gLog8 = $ui.UpdLog.Text.Substring($lbG3).Replace($gOld, '<copy>')
            $chkG.NoExeKept = -not $gErr8 -and -not $script:backupMade -and (Test-PreviousBuild) -and $gLog8.Contains('so this build makes no copy of the programs. A complete earlier copy is in <copy>') -and -not $gLog8.Contains('Go back') -and -not $gLog8.Contains('Kept') -and -not $gLog8.Contains('way back')
            $script:backupMade = $false; Remove-Item -LiteralPath $gOld -Recurse -Force
            Set-Content -LiteralPath $gExe -Value $gExeKeep.Trim() -Encoding ascii; Remove-Item -LiteralPath $gCli -Force
            Copy-Item -LiteralPath $gBin -Destination $gOld -Recurse; Write-CopyManifest $gOld
            $script:backupMade = $false; Remove-Item -LiteralPath $gOld -Recurse -Force; [System.IO.Directory]::Move($gOut, $gSide)
            Copy-Item -LiteralPath $gBin -Destination "$gOld.new" -Recurse; Write-CopyManifest "$gOld.new"
            Repair-ProgramsCopy; $chkG.ThenBack = (& $gIsOld $gOld) -and (Test-PreviousBuild)
            # the same with programs in bin that do not run (an early return of Backup-Programs): the build stops too
            & $mkBuild; Set-Content -LiteralPath (Join-Path $gOld 'a-first.dll') -Value 'old' -Encoding ascii; Write-CopyManifest $gOld
            [System.IO.Directory]::Move($gOld, $gSide); Copy-Item -LiteralPath $gBin -Destination "$gOld.new" -Recurse; Write-CopyManifest "$gOld.new"
            ${function:Get-BuiltVersion} = { $null }
            $script:gHold = [System.IO.File]::Open((Join-Path $gSide $script:copyManifestName), 'Open', 'Read', 'None')
            $gErr3 = ''; try { Backup-Programs } catch { $gErr3 = $_.Exception.Message }
            $script:gHold.Dispose(); $script:gHold = $null
            $chkG.NoRunStops = [bool]$gErr3 -and (& $gIsOld $gSide)
            # a side folder with no manifest file (the bin.before-update of an older Forge) is no earlier copy: it goes
            # as a leftover, and the build makes its copy (before, each build stopped with no end)
            ${function:Get-BuiltVersion} = $gRun
            & $gRow4; Remove-Item -LiteralPath (Join-Path $gSide $script:copyManifestName) -Force
            $gErr4 = ''; try { Backup-Programs } catch { $gErr4 = $_.Exception.Message }
            $chkG.NoManifestGoes = -not $gErr4 -and (& $gIsNew $gOld) -and (& $gClean)
        } catch { $errG = "$_" } finally { if ($script:gHold) { $script:gHold.Dispose(); $script:gHold = $null }; $script:backupMade = $false }
        Assert-Check (-not $errG -and @($chkG.Values | Where-Object { -not $_ }).Count -eq 0) "a manifest held open never makes the earlier copy in the side folder go (G; $(& $gShow $chkG)$(if ($errG) { " | error: $errG" }))"
        # E (case e): the last remove of Restore-Folder fails, after the earlier build is back in bin: the programs
        # are back, no mark is set, and the log names the leftover
        $chkE = [ordered]@{}; $errE = ''
        try {
            & $mkBuild; & $gFailOn '.failed-build'
            $lbE = $ui.UpdLog.Text.Length
            $script:backupMade = $true; Restore-Programs
            $logE = $ui.UpdLog.Text.Substring($lbE)
            $chkE.Back = (& $readBin) -eq 'old'; $chkE.NoMarks = -not (Test-RestoreNeeded) -and -not (Test-Path -LiteralPath (Get-RestoreMark))
            $chkE.Said = $logE.Contains('The programs from before the build are back.'); $chkE.Leftover = $logE.Contains("$gBin.failed-build")
        } catch { $errE = "$_" } finally { $script:removeFolder = $keepRmG; $script:backupMade = $false; Clear-RestoreMarks }
        Assert-Check (-not $errE -and @($chkE.Values | Where-Object { -not $_ }).Count -eq 0) "a failed build that cannot be removed after the rollback is a line in the log, not a failed rollback (E; $(& $gShow $chkE)$(if ($errE) { " | error: $errE" }))"
    } finally {
        ${function:Get-BuiltVersion} = $keepGbv; $script:copyFolder = $keepCopyG; $script:removeFolder = $keepRmG
        if ($script:gHold) { $script:gHold.Dispose(); $script:gHold = $null }
        $script:RepoDir = $keepRepoG; $script:upd = $keepUpdG; $script:ServerExe = $keepExeG; Set-ServerExe
        try { Update-Versions } catch { }
        Update-GoBackBtn
        Remove-Item -LiteralPath $gRoot -Recurse -Force -ErrorAction Ignore
    }
    "one spelling: [$(Get-CanonicalDir 'C:\llama.cpp-git\')] [$(Get-CanonicalDir 'c:\LLAMA.CPP-GIT\gui-prototype\..')] [$(Get-CanonicalDir 'C:\LLAMA~1.CPP\.')] [$(Get-CanonicalDir '')]"
    "failed rollback is per folder: this folder=$one, another folder=$other, after clear=$(Test-RestoreNeeded)"
    "merge step is not cancellable: $((New-Step 'x' 'x' @('x') 'x' $null $null -noCancel).NoCancel) | other steps: $((New-Step 'x' 'x' @('x') 'x' $null $null).NoCancel)"
    $f = Get-FetchArgs
    "fetch step args: $((Get-GitArgs @f | ForEach-Object { "[$_]" }) -join ' ')"
    "merge step args: $((Get-GitArgs merge --ff-only $script:source.Default | ForEach-Object { "[$_]" }) -join ' ')"
    "release step args: $((Get-GitArgs checkout --no-overwrite-ignore --detach $script:source.Release | ForEach-Object { "[$_]" }) -join ' ')"
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("llamagui-key-test-{0}.txt" -f [guid]::NewGuid().ToString('N'))
    New-ApiKey $tmp
    $bytes = [System.IO.File]::ReadAllBytes($tmp); $k1 = Get-ApiKey $tmp
    New-ApiKey $tmp; $k2 = Get-ApiKey $tmp
    Remove-Item $tmp
    "key file: {0} bytes, key length {1}, hex only {2}, first byte is hex digit {3}, second key differs {4}" -f $bytes.Length, $k1.Length, ($k1 -match '^[0-9a-f]+$'), ([char]$bytes[0] -match '[0-9a-f]'), ($k1 -ne $k2)
    "health 8080: $(Get-LlamaHealth '8080')"
    "health 135 (not llama): $(Get-LlamaHealth '135')"
    $o = Get-PortOwner '8080'
    "owner 8080: found=$($o.Found) name=$($o.Proc.ProcessName) id=$($o.Proc.Id)"
    "is llama-server 8080: $(Test-IsLlamaServer '8080' $o)"
    foreach ($t in '-np 2 --api-key s3cret --slots', '--api_key s3cret', '--API_KEY=s3cret -np 2', '-hft s3cret', '--hf_token s3cret --api-key') {
        "secret test: [{0}] | [{1}] | {2}" -f (Hide-ApiKey $t), (Remove-ApiKey $t), (Test-HasSecret $t)
    }
    $ui.ExtraBox.Text = '--api_key s3cret --slots'
    "tools on: {0} {1} {2} {3} | off: {4} {5}" -f (Test-ToolsOn @('--tools', 'all')), (Test-ToolsOn @('--TOOLS=read_file')), (Test-ToolsOn @('-ag')), (Test-ToolsOn @('--agent')), (Test-ToolsOn @('-np', '2', '--no-agent')), (Test-ToolsOn @())
    $env:LLAMA_ARG_TOOLS = 'all'; "tools on from environment: $(Test-ToolsOn @())"; $env:LLAMA_ARG_TOOLS = $null
    "refuses quoted: $(Test-HasSecret '"--api_key" "abc def"') $(Test-HasSecret "'--API-KEY=abc'") plain: $(Test-HasSecret '-np 2 --api-key-file C:\k.txt')"
    "masked command tail: $((Format-CommandLine -MaskSecrets) -replace '^.*--metrics', '...')"
    $ui.ExtraBox.Text = '-np 2 --api-key "abc def ghi" --slots'
    "quoted key preview: $($ui.CmdBox.Text -replace '^.*--metrics', '...')"
    $ui.ExtraBox.Text = '--api_key s3cret --slots'
    $script:secretValues = @(Get-SecretValues (Get-ServerArgs))
    Add-Log 'error: invalid argument: --api_key=s3cret and again s3cret'
    "server echo in log: $($ui.LogBox.Text.Trim())"
    $ui.ExtraBox.Text = '--api-key=s3cret2,other9'
    $script:secretValues = @('s3cret2,other9', 's3cret2', 'other9')
    $ui.LogBox.Clear(); Add-Log 'error while handling argument "--api-key=s3cret2,other9"'
    Add-Log 'srv: loaded key other9 ; api_key: "unknownA1" ; Authorization: Bearer tok12345 ; --api-key-file C:\keys.txt'
    Add-Log 'The API key setting takes effect. File C:\Users\x\AppData\Local\Forge\api-key.txt ; --api-key-file C:\Forge\api-key.txt ; --api_key zzzz9999'
    Add-Log 'srv main: api_keys: ****abcd'
    Add-Log 'srv main: api_keys: ****;abc'
    Add-Log 'srv main: api_keys: ****a b,'
    Add-Log 'srv main: api_keys: 2 keys loaded'
    Add-ServerLog ("T srv main: api_keys: ****a`rbc")
    foreach ($l in 'ok', 'ab', 'error: failed to bind port 8080') { Add-ServerLog $l }
    $kf = Join-Path ([System.IO.Path]::GetTempPath()) ("forge-keyfile-test-{0}.txt" -f [guid]::NewGuid().ToString('N'))
    $r = foreach ($body in "goodkey123`n", "# note`r`ngoodkey123`r`nsecond-key`r`n", "goodkey123`n`tsecond`n", "good`rkey`n", "goodkey123 `n") { [System.IO.File]::WriteAllText($kf, $body, [System.Text.ASCIIEncoding]::new()); [bool](Get-KeyFileProblem $kf) }
    "key file problems (want False False True True True): $($r -join ' ')"
    [System.IO.File]::WriteAllBytes($kf, [byte[]](0xEF, 0xBB, 0xBF, 0x6B, 0x65, 0x79, 0x31, 0x0A)); $bomProblem = [bool](Get-KeyFileProblem $kf)
    [System.IO.File]::WriteAllText($kf, "   `nrealkey1`n", [System.Text.ASCIIEncoding]::new()); $spaceFirst = Test-KeyFileEmpty $kf
    [System.IO.File]::WriteAllText($kf, "# only a note`n`n", [System.Text.ASCIIEncoding]::new()); $onlyNote = Test-KeyFileEmpty $kf
    Remove-Item -LiteralPath $kf -Force
    [System.IO.File]::WriteAllText($kf, "# note`rrealkey1`rkey2`r", [System.Text.ASCIIEncoding]::new()); "file with carriage-return line ends and keys is not empty: $(-not (Test-KeyFileEmpty $kf)) | a start refuses it: $([bool](Get-KeyFileProblem $kf)) ($(Get-KeyFileProblem $kf))"
    Remove-Item -LiteralPath $kf -Force
    "byte order mark is a problem: $bomProblem | file with a blank first line is not empty (not replaced): $(-not $spaceFirst) | file with only a note is empty: $onlyNote | missing file is empty: $(Test-KeyFileEmpty $kf)"
    $sv = @('aaaa1111', 'bbbb2222', 'cc', 'aaaa1111') | Where-Object { $_ } | Select-Object -Unique | Sort-Object Length -Descending
    "keys of the same length all stay for masking: $($sv -join ',')"
    "key check: line feed=$(Test-KeyHasControlChar "ab`ncd") carriage return=$(Test-KeyHasControlChar "ab`rcd") tab=$(Test-KeyHasControlChar "ab`tcd") normal=$(Test-KeyHasControlChar 'Abc-123_xyz.~!')"
    Add-Log 'API key: onlyletterskey ; api keys = alsoletters ; hf_token:"lettersagain" ; API key: abcd'
    Add-Log 'loaded API key 3f9a1c0d7e2b4a6c8d0e ; api keys: 77aa88bb99cc00dd ; hf token hf_Abc123Def456Ghi ; API key in C:\Users\b\AppData\Local\Forge\api-key.txt'
    "server echo in log: $($ui.LogBox.Text.Trim())"
    $ui.ExtraBox.Text = ''
    if ($script:selfHasServer) {
        $exe = (Resolve-Path -LiteralPath $ServerExe).Path
        $runner.Start($exe, [string[]]@('--version'), (Split-Path $exe), '')
        $runner.P.WaitForExit(20000) | Out-Null
        Start-Sleep -Milliseconds 300
        $line = $null; $n = 0
        while ($runner.Lines.TryDequeue([ref]$line)) { if ($n++ -lt 2) { "server says: $line" } }
        "exit code: $($runner.ExitCode)"
    } else { Skip-SelfPart 'llama-server --version' 'no server program' }
    # the print of the start was taken before Forge did anything, so a change while it started counts too.
    # A Forge window of this data folder can write it during the test: such a change is not counted.
    $nowPrint = Get-DataFolderPrint $script:selfDataRoot
    $printDiff = @(Compare-Object @($script:selfDataPrint -split "`n") @($nowPrint -split "`n") | Select-Object -First 3 | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }) -join '; '
    if ($nowPrint -cne $script:selfDataPrint -and ($script:selfForgeRan -or (Test-ForgeRuns))) {
        "data folder check not counted: the folder changed while a Forge window of it ran, and that window can write it (changed: $printDiff)"
    } else {
        Assert-Check ($nowPrint -ceq $script:selfDataPrint) "the self test and its start wrote and deleted nothing in the data folder of the user$(if ($printDiff) { " (changed: $printDiff)" })"
    }
    # Plan item 4, G-5: the values of Forge under HKCU Run are the same as before Forge started. A tripwire: no
    # check writes there (the check of AC-4.1 is the proof), but a new start step could. A Forge window of this data
    # folder can change its own value meanwhile (the tray menu): such a change is not counted.
    $miss2d = Get-MissingFunctions 'Get-RunKeyPrint'
    if ($miss2d) {
        Assert-Check $false "the self test and its start wrote nothing under HKCU Run (missing: $($miss2d -join ', '))"
    } else {
        $nowRun = try { Get-RunKeyPrint } catch { "error: $_" }
        $runShown = "before: $($script:selfRunPrint -replace "`n", '; ') | now: $($nowRun -replace "`n", '; ')"
        if ($nowRun -cne $script:selfRunPrint -and ($script:selfForgeRan -or (Test-ForgeRuns))) {
            "Run key check not counted: the value changed while a Forge window of this data folder ran ($runShown)"
        } else {
            Assert-Check ($nowRun -ceq $script:selfRunPrint) "the self test and its start wrote nothing under HKCU Run ($runShown)"
        }
    }
    # Connect a coding tool (plan AC-1.1 to AC-1.7). The boxes are set here and put back after.
    $keepConn = @{ Port = $ui.PortBox.Text; Ctx = $ui.CtxBox.Text; Np = $ui['T_Parallel'].Text; Key = $ui.KeyChk.IsChecked; Tool = $ui.ConnectToolBox.SelectedIndex; KeyFile = $keyFile; Clip = $script:setClipboard
        Models = $script:ModelsDir; Sel = [string]$ui.ModelBox.SelectedItem.Path }
    # a model of its own, so the checks do not depend on the models of this computer (a runner has none)
    $connModels = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-models-test-' + [guid]::NewGuid().ToString('N'))
    $tempKey = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-connect-test-' + [guid]::NewGuid().ToString('N') + '.txt')
    $madeKey = 'forge-made-up-key-' + [guid]::NewGuid().ToString('N')
    try {
        [System.IO.File]::WriteAllText($tempKey, $madeKey); $script:keyFile = $tempKey
        New-Item -ItemType Directory -Force -Path $connModels | Out-Null; [System.IO.File]::WriteAllBytes((Join-Path $connModels 'Connect-Q4.gguf'), [byte[]](1, 2, 3))
        $script:ModelsDir = $connModels; Update-Models; $ui.ModelBox.SelectedIndex = 0
        $ui.PortBox.Text = '8099'; $ui.CtxBox.Text = '64768'; $ui['T_Parallel'].Text = ''; $ui.KeyChk.IsChecked = $true
        $connTools = @('Claude Code', 'opencode', 'Continue', 'Other (OpenAI API)')
        $blocks = @{}; foreach ($t in $connTools) { $blocks[$t] = Get-ConnectBlock $t (Get-ConnectFacts) }
        $ui.ConnectToolBox.SelectedIndex = 0; Update-ConnectCard
        # AC-1.1: the port of the Port box, in both addresses and in each block
        $noPort = @($connTools | Where-Object { $blocks[$_] -notmatch '127\.0\.0\.1:8099' })
        Assert-Check ($ui.ConnectInfoText.Text -match 'http://127\.0\.0\.1:8099/v1 ' -and $ui.ConnectInfoText.Text -match 'http://127\.0\.0\.1:8099 ' -and $noPort.Count -eq 0) "the Connect card follows the port (blocks without port 8099: [$($noPort -join ', ')])"
        # AC-1.2: Claude Code gets the Anthropic address with no /v1, and the key as a Bearer token
        $cc = $blocks['Claude Code']
        Assert-Check ($cc -match "ANTHROPIC_BASE_URL = 'http://127\.0\.0\.1:8099'" -and $cc -match 'ANTHROPIC_AUTH_TOKEN = ' -and $cc -notmatch 'ANTHROPIC_API_KEY' -and $cc -match "ANTHROPIC_MODEL = 'Connect-Q4\.gguf'") 'the Claude Code block sends the key in a header that the server reads, and names the model as the server does'
        # AC-1.3: no block holds the key; each one reads the key file when it runs, and Copy gives the block
        $script:copiedText = ''; $script:setClipboard = { param([string]$text) $script:copiedText = $text }
        $ui.ConnectCopyBtn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        $withKey = @(@($connTools | Where-Object { $blocks[$_].Contains($madeKey) }) + @(if ($script:copiedText.Contains($madeKey)) { 'Copy' }))
        Assert-Check ($withKey.Count -eq 0 -and $script:copiedText -ceq $ui.ConnectBox.Text -and $cc.Contains($tempKey)) "a copied block holds no key (with the key: [$($withKey -join ', ')] | Copy gives the block: $($script:copiedText -ceq $ui.ConnectBox.Text))"
        # AC-1.6: with the key box off, no block names the key file
        $ui.KeyChk.IsChecked = $false
        $named = @($connTools | Where-Object { $b = Get-ConnectBlock $_ (Get-ConnectFacts); $b.Contains('api-key.txt') -or $b.Contains($tempKey) })
        Assert-Check ($named.Count -eq 0) "a server with no key gets blocks with no key (blocks that name the key file: [$($named -join ', ')])"
        # AC-1.7: the context of one request: all of it with Parallel empty, a share with a Parallel value
        $ui['T_Parallel'].Text = ''; Update-ConnectCard; $c1 = $ui.ConnectInfoText.Text
        $ui['T_Parallel'].Text = '4'; Update-ConnectCard; $c4 = $ui.ConnectInfoText.Text
        Assert-Check ($c1 -match '64,768 tokens for one request' -and $c4 -match '16,192 tokens for one request') 'the Connect card shows the context of one request (Parallel empty, and 4)'
        # AC-1.4: only this computer can connect
        Assert-Check ((@(Get-ServerArgs) -join ' ') -match '--host 127\.0\.0\.1 ' -and $c1 -match 'only this computer can connect') 'only this computer can connect (--host 127.0.0.1)'
        # Codex review F2 and F8 (RC-2.1, RC-2.3, RC-2.4): a model name and a key file path with the signs of
        # PowerShell, JSON and YAML come back from each block as the same literal text, and a block reads the
        # first key of a key file with a comment, an empty line and two keys. The PowerShell lines of the blocks
        # run here with $env: replaced by variables; the JSON is read by ConvertFrom-Json, the YAML strings by
        # a reader of double-quoted YAML.
        $hostile = 'ev il''"$(Write-Output INJECTED)`x#${{ secrets.A }}{env:B}' + [char]0x2019 + 'q.gguf'
        $hostDir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-connect-test-' + [guid]::NewGuid().ToString('N') + '\it''s $(k) `#x')
        $hostKey = Join-Path $hostDir 'api-key.txt'; $keyOne = 'key-one-' + [guid]::NewGuid().ToString('N')
        New-Item -ItemType Directory -Force -Path $hostDir | Out-Null
        [System.IO.File]::WriteAllText($hostKey, "# a comment`n`n$keyOne`nkey-two`n")
        $script:keyFile = $hostKey; $ui.KeyChk.IsChecked = $true; $ui.PortBox.Text = '8099'
        $fH = Get-ConnectFacts; $fH.Model = $hostile
        $hb = @{}; foreach ($t in $connTools) { $hb[$t] = Get-ConnectBlock $t $fH }
        $psOut = $null; $psErr = ''
        try {
            $psLines = @(@(($hb['Claude Code'] + "`r`n" + $hb['opencode']) -split "`r`n") | Where-Object { $_ -clike '$env:*' }) -creplace '^\$env:', '$$blk_'
            $psOut = & ([scriptblock]::Create(($psLines -join "`n") + "`n" + '[pscustomobject]@{ Model = $blk_ANTHROPIC_MODEL; Haiku = $blk_ANTHROPIC_DEFAULT_HAIKU_MODEL; Url = $blk_ANTHROPIC_BASE_URL; Token = $blk_ANTHROPIC_AUTH_TOKEN; OcKey = $blk_FORGE_API_KEY }'))
        } catch { $psErr = $_.Exception.Message }
        $ocLines = @($hb['opencode'] -split "`r`n"); $j0 = [array]::IndexOf($ocLines, '{'); $j1 = [array]::LastIndexOf($ocLines, '}')
        $ocRaw = if ($j0 -ge 0 -and $j1 -gt $j0) { $ocLines[$j0..$j1] -join "`n" } else { '' }
        $oc = try { $ocRaw | ConvertFrom-Json -AsHashtable } catch { $null }
        $ocNames = @(if ($oc) { $oc.provider.forge.models.Keys })
        $jsonOk = $ocNames.Count -eq 1 -and $ocNames[0] -ceq $hostile -and [string]$oc.provider.forge.models[$hostile].name -ceq $hostile -and [string]$oc.provider.forge.options.baseURL -ceq 'http://127.0.0.1:8099/v1' -and ([regex]::Matches($ocRaw, '\{env:')).Count -eq 1
        $yv = @{}
        foreach ($l in @($hb['Continue'] -split "`r`n")) {
            if ($l -cmatch '^    (model|apiBase): "((?:[^"\\]|\\.)*)"$') {
                $yk = $Matches[1]; $yt = $Matches[2]
                $yv[$yk] = $yt -replace '\\(x[0-9a-fA-F]{2}|u[0-9a-fA-F]{4}|["\\/])', { $g = $_.Groups[1].Value; if ($g.Length -gt 1) { [string][char][Convert]::ToInt32($g.Substring(1), 16) } else { $g } }
            }
        }
        $yamlOk = [string]$yv['model'] -ceq $hostile -and [string]$yv['apiBase'] -ceq 'http://127.0.0.1:8099/v1' -and ([regex]::Matches($hb['Continue'], '\$\{\{')).Count -eq 1
        $otherOk = @($hb['Other (OpenAI API)'] -split "`r`n") -ccontains ('Model:     ' + $hostile)
        Assert-Check ($psOut -and $psOut.Model -ceq $hostile -and $psOut.Haiku -ceq $hostile -and $psOut.Url -ceq 'http://127.0.0.1:8099' -and $jsonOk -and $yamlOk -and $otherOk) "a model name with the signs of PowerShell, JSON and YAML comes back as literal text from each block (PowerShell: $(if ($psOut) { "[$($psOut.Model)]" } else { "did not run: $psErr" }) | JSON: $jsonOk | YAML: $yamlOk | Other: $otherOk)"
        $wordsOk = $hb['Continue'] -match 'the first line of the key file that is not empty or a comment' -and $hb['Other (OpenAI API)'] -match 'the first line of .+ that is not empty or a comment'
        Assert-Check ($psOut -and $psOut.Token -ceq $keyOne -and $psOut.OcKey -ceq $keyOne -and $wordsOk) "a block reads the first key of a key file with a comment, an empty line and two keys (Claude Code gets the first key: $($psOut.Token -ceq $keyOne) | opencode: $($psOut.OcKey -ceq $keyOne) | the words of Continue and Other: $wordsOk)"
        # Codex review F3 (RC-2.2): a port that is not a whole number from 1 to 65535 gives no address. The card
        # says why and Copy is off, and the adopt check of Update-Status sends no request (a stand-in for Get-Text).
        $keepGetText = ${function:Get-Text}; $keepStateP = $script:state; $script:textCalls = [System.Collections.Generic.List[string]]::new()
        $cardBad = @(); $sentBad = @()
        try {
            ${function:Get-Text} = { param([string]$url) $script:textCalls.Add($url); throw 'a stand-in: no request' }
            foreach ($bp in '8080@attacker.example', '0', '70000', '80 80', '-1', '0x50') {
                $ui.PortBox.Text = $bp; Update-ConnectCard
                $script:copiedText = ''
                $ui.ConnectCopyBtn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
                if ($ui.ConnectCopyBtn.IsEnabled -or $script:copiedText -or $ui.ConnectInfoText.Text -notmatch 'port' -or ($ui.ConnectInfoText.Text + $ui.ConnectBox.Text) -match '127\.0\.0\.1|attacker') { $cardBad += $bp }
                $script:state = 'Stopped'; $n0 = $script:textCalls.Count
                Update-Status
                if ($script:textCalls.Count -ne $n0) { $sentBad += $bp }
            }
        } finally { ${function:Get-Text} = $keepGetText; $script:state = $keepStateP; $ui.PortBox.Text = '8099' }
        Assert-Check ($cardBad.Count -eq 0 -and $sentBad.Count -eq 0) "a port that is not a whole number from 1 to 65535 gives no address and no request (the card took: [$($cardBad -join ', ')] | the adopt check sent a request for: [$($sentBad -join ', ')])"
        # Start refuses such a port before it reads the server program or sends a request (no server starts here:
        # the program path is empty while Start runs, so a Start without this check stops at the program)
        $keepExeP = $script:ServerExe; $logP = $ui.LogBox.Text.Length; $n0 = $script:textCalls.Count
        try {
            ${function:Get-Text} = { param([string]$url) $script:textCalls.Add($url); throw 'a stand-in: no request' }
            $script:ServerExe = ''; $ui.PortBox.Text = '8080@attacker.example'
            Start-Server
        } finally { ${function:Get-Text} = $keepGetText; $script:ServerExe = $keepExeP; $ui.PortBox.Text = '8099'; if ($script:state -ne $keepStateP) { Set-State $keepStateP $keepStateP } }
        $startLogP = $ui.LogBox.Text.Substring($logP)
        Assert-Check ($startLogP -match 'Not started: the port must be a whole number from 1 to 65535' -and $script:textCalls.Count -eq $n0 -and $script:activePort -ne '8080@attacker.example') "Start refuses a port that is not a whole number from 1 to 65535 (log: [$($startLogP.Trim())] | requests: $($script:textCalls.Count - $n0))"
    } finally {
        $script:keyFile = $keepConn.KeyFile; $script:setClipboard = $keepConn.Clip
        $ui.PortBox.Text = $keepConn.Port; $ui.CtxBox.Text = $keepConn.Ctx; $ui['T_Parallel'].Text = $keepConn.Np; $ui.KeyChk.IsChecked = $keepConn.Key; $ui.ConnectToolBox.SelectedIndex = $keepConn.Tool
        $script:ModelsDir = $keepConn.Models; Update-Models
        for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $keepConn.Sel) { $ui.ModelBox.SelectedIndex = $i; break } }
        Remove-Item -LiteralPath $tempKey -Force -ErrorAction Ignore
        Remove-Item -LiteralPath $connModels -Recurse -Force -ErrorAction Ignore
        if ($hostDir) { Remove-Item -LiteralPath (Split-Path $hostDir) -Recurse -Force -ErrorAction Ignore }
    }
    # Plan item 3, AC-3.4: the log filter shows only the lines that hold each typed word (case ignored), new
    # lines too, and it reads the lines after Add-Log masked them, so a key stays masked in the filtered view.
    # Clear also empties the kept lines.
    $keepLF = [pscustomobject]@{ Sv = $script:secretValues; Log = $ui.LogBox.Text }
    $fKey = 'sk-filter-test-' + [guid]::NewGuid().ToString('N').Substring(0, 12)
    $fShown = ''; $fMore = ''; $fAll = ''; $fErr = ''
    try {
        $script:secretValues = @($fKey)
        $ui.LogFilterBox.Text = ''
        $ui.ClearBtn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        Add-Log 'srv  load_model: loading the model'
        Add-Log "srv  send_error: task 7: the request is larger than the context, key $fKey"
        Add-Log 'srv  update_slots: all slots are idle'
        $ui.LogFilterBox.Text = 'ERROR larger'
        $fShown = $ui.LogBox.Text
        Add-Log "srv  send_error: task 8: larger than the context again, key $fKey"
        Add-Log 'srv  update_slots: an error of another kind'
        $fMore = $ui.LogBox.Text
        $ui.LogFilterBox.Text = ''
        $fAll = $ui.LogBox.Text
    } catch { $fErr = "$_" } finally {
        try { $ui.LogFilterBox.Text = '' } catch { }
        $script:secretValues = $keepLF.Sv
        $ui.LogBox.Text = $keepLF.Log
    }
    $fl1 = @($fShown -split "`r`n" | Where-Object { $_ }); $fl2 = @($fMore -split "`r`n" | Where-Object { $_ }); $fl3 = @($fAll -split "`r`n" | Where-Object { $_ })
    $fKeyShown = ($fShown + $fMore + $fAll).Contains($fKey)
    $fOk = -not $fErr -and $fl1.Count -eq 1 -and $fl1[0] -match 'task 7' -and $fl1[0] -match '\*\*\*' -and $fl2.Count -eq 2 -and $fl2[1] -match 'task 8' -and $fl3.Count -eq 5 -and -not $fKeyShown
    Assert-Check $fOk "the log filter shows only the lines with each typed word, and no key (filtered: $($fl1.Count), want 1 | with two new lines: $($fl2.Count), want 2 | all after Clear: $($fl3.Count), want 5 | key shown: $fKeyShown$(if ($fErr) { " | error: $fErr" }))"
    # Plan item 3: saved answers of llama-server, in the form of tools/server/server-task.cpp (to_metrics) and
    # tools/server/server-context.cpp (server_slot::to_json) of e07f2c6cb. The counters have other values than
    # the two speeds, so a reader of the wrong line gets a wrong number.
    $sampleMetricsBusy = (@('# HELP llamacpp:prompt_tokens_total Number of prompt tokens processed, excluding cached tokens', '# TYPE llamacpp:prompt_tokens_total counter', 'llamacpp:prompt_tokens_total 21904',
        '# HELP llamacpp:prompt_seconds_total Total time spent processing prompts', '# TYPE llamacpp:prompt_seconds_total counter', 'llamacpp:prompt_seconds_total 33.4352',
        '# HELP llamacpp:tokens_predicted_total Number of generation tokens processed', '# TYPE llamacpp:tokens_predicted_total counter', 'llamacpp:tokens_predicted_total 1203',
        '# HELP llamacpp:tokens_predicted_seconds_total Total time spent generating tokens', '# TYPE llamacpp:tokens_predicted_seconds_total counter', 'llamacpp:tokens_predicted_seconds_total 33.2311',
        '# HELP llamacpp:n_tokens_max Largest observed sequence length (prompt + generation)', '# TYPE llamacpp:n_tokens_max counter', 'llamacpp:n_tokens_max 23107',
        '# HELP llamacpp:prompt_tokens_seconds Average prompt throughput in tokens/s', '# TYPE llamacpp:prompt_tokens_seconds gauge', 'llamacpp:prompt_tokens_seconds 655.123',
        '# HELP llamacpp:predicted_tokens_seconds Average generation throughput in tokens/s', '# TYPE llamacpp:predicted_tokens_seconds gauge', 'llamacpp:predicted_tokens_seconds 36.2',
        '# HELP llamacpp:requests_processing Number of requests processing', '# TYPE llamacpp:requests_processing gauge', 'llamacpp:requests_processing 1',
        '# HELP llamacpp:requests_deferred Number of requests deferred', '# TYPE llamacpp:requests_deferred gauge', 'llamacpp:requests_deferred 0') -join "`n") + "`n"
    $sampleMetricsIdle = (@('llamacpp:prompt_tokens_total 25000', 'llamacpp:prompt_seconds_total 38.1', 'llamacpp:tokens_predicted_total 1500', 'llamacpp:tokens_predicted_seconds_total 41.4',
        'llamacpp:n_tokens_max 25300', 'llamacpp:prompt_tokens_seconds 0', 'llamacpp:predicted_tokens_seconds 0', 'llamacpp:requests_processing 0', 'llamacpp:requests_deferred 0') -join "`n") + "`n"
    $sampleSlotsBusy = '[{"id":0,"n_ctx":64768,"speculative":false,"is_processing":true,"id_task":12,"n_prompt_tokens":21904,"n_prompt_tokens_processed":2048,"n_prompt_tokens_cache":19856,"params":{"n_predict":-1},"next_token":[{"has_next_token":true,"has_new_line":false,"n_remain":-1,"n_decoded":120}]},' +
        '{"id":1,"n_ctx":64768,"speculative":false,"is_processing":false,"id_task":9,"n_prompt_tokens":30000,"n_prompt_tokens_processed":30000,"n_prompt_tokens_cache":0,"params":{"n_predict":-1},"next_token":[{"has_next_token":false,"has_new_line":false,"n_remain":-1,"n_decoded":800}]},' +
        '{"id":2,"n_ctx":64768,"speculative":false,"is_processing":false},{"id":3,"n_ctx":64768,"speculative":false,"is_processing":false}]'
    $sampleSlots2Busy = '[{"id":0,"n_ctx":64768,"is_processing":true,"id_task":12,"n_prompt_tokens":21904},{"id":1,"n_ctx":64768,"is_processing":false,"id_task":9,"n_prompt_tokens":50000},' +
        '{"id":2,"n_ctx":64768,"is_processing":false},{"id":3,"n_ctx":64768,"is_processing":true,"id_task":14,"n_prompt_tokens":40000}]'
    $sampleSlotsOld = '[{"id":0,"n_ctx":4096,"is_processing":true,"id_task":3},{"id":1,"n_ctx":4096,"is_processing":false}]'
    # helpers for the checks on real connections; each wait has an end, so a check fails and never hangs
    $waitPending = { param($l, [int]$ms) $end = [DateTime]::UtcNow.AddMilliseconds($ms); while (-not $l.Pending() -and [DateTime]::UtcNow -lt $end) { Start-Sleep -Milliseconds 20 }; $l.Pending() }
    $readHead = { param($st) $buf = [byte[]]::new(8192); $sb = [System.Text.StringBuilder]::new(); try { while (-not $sb.ToString().Contains("`r`n`r`n")) { $n = $st.Read($buf, 0, $buf.Length); if ($n -le 0) { break }; [void]$sb.Append([System.Text.Encoding]::ASCII.GetString($buf, 0, $n)) } } catch { }; $sb.ToString() }
    $answer = { param($st, [string]$body, [string]$type) $b = [System.Text.Encoding]::UTF8.GetBytes($body); $h = [System.Text.Encoding]::ASCII.GetBytes("HTTP/1.1 200 OK`r`nContent-Type: $type`r`nContent-Length: $($b.Length)`r`n`r`n"); $st.Write($h, 0, $h.Length); $st.Write($b, 0, $b.Length); $st.Flush() }
    $waitRound = { param([int]$ms) $end = [DateTime]::UtcNow.AddMilliseconds($ms); while ($script:statsRound -and -not $script:statsRound.Task.IsCompleted -and [DateTime]::UtcNow -lt $end) { Start-Sleep -Milliseconds 20 } }
    # true when the other side closed the connection with no byte sent (an end, or a reset), false on a byte or a timeout
    $closedNoBytes = { param($st, [int]$ms) $st.ReadTimeout = $ms; try { return ($st.Read([byte[]]::new(64), 0, 64) -eq 0) } catch { $se = $_.Exception; while ($se -and $se -isnot [System.Net.Sockets.SocketException]) { $se = $se.InnerException }; return [bool]($se -and $se.SocketErrorCode -eq 'ConnectionReset') } }
    # Plan item 3, AC-3.1 and AC-3.5, on real connections in this process (127.0.0.1 only). A stand-in for the
    # runner names this process as the server, and a listener plays the server. The live numbers go out only on a
    # connection that Open-CheckedConnection checked, with the key: /metrics, then /slots (a request is in work),
    # on that one connection. The port of the Port box gets nothing. When the server ends, the connection closes
    # and no new one comes. A connection that the server closed is not made again without a check. A process
    # with another id, or with this id and another start time, gets no byte.
    $keepM = [pscustomobject]@{ Runner = $script:runner; Health = ${function:Get-LlamaHealth}; Text = ${function:Get-Text}; State = $script:state; Port = $ui.PortBox.Text
        Active = $script:activePort; External = $script:external; KeyReq = $script:keyRequired; Key = $script:startKey; Tick = $script:tick; Stop = $script:stopAsked; Blocked = $script:speedBlocked }
    $mKey = 'sk-live-test-' + [guid]::NewGuid().ToString('N').Substring(0, 12)
    $meStart = (Get-Process -Id $PID).StartTime
    $mL1 = $null; $mL2 = $null; $mErr = ''
    $mR = @{ Req1 = ''; Req2 = ''; Shown = ''; Slots = ''; Bar = ''; L1More = $null; L2Got = $null; Closed = $null; AfterStop = $null; Reconnect = $null; OtherPid = 'not run'; OtherStart = 'not run'; SlotsIdle = $null }
    try {
        ${function:Get-LlamaHealth} = { param([string]$port) if ($script:state -eq 'Ready') { 'ready' } else { 'none' } }
        ${function:Get-Text} = { param([string]$url) throw 'a stand-in: no request' }
        $mL1 = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0); $mL1.Start(); $mP1 = $mL1.LocalEndpoint.Port
        $mL2 = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0); $mL2.Start(); $mP2 = $mL2.LocalEndpoint.Port
        $fakeM = [pscustomobject]@{ Running = $true; ExitCode = 0; P = [pscustomobject]@{ Id = $PID; StartTime = $meStart }; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new() }
        $fakeM | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) }
        $fakeM | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Running = $false }
        $script:runner = $fakeM
        $script:external = $false; $script:activePort = [string]$mP1; $ui.PortBox.Text = [string]$mP2
        $script:keyRequired = $true; $script:startKey = $mKey; $script:stopAsked = $false; $script:speedBlocked = $false
        Set-State 'Stopped' 'Stopped'; Set-State 'Ready' 'Ready'
        $script:tick = 0
        Update-Status                                   # the first round: /metrics
        if (& $waitPending $mL1 5000) {
            $mC1 = $mL1.AcceptTcpClient(); $st1 = $mC1.GetStream(); $st1.ReadTimeout = 5000
            $mR.Req1 = & $readHead $st1
            & $answer $st1 $sampleMetricsBusy 'text/plain; version=0.0.4'
            & $waitRound 5000
            Update-Status                               # reads /metrics: a request is in work, so /slots comes next
            $mR.Req2 = & $readHead $st1
            & $answer $st1 $sampleSlotsBusy 'application/json; charset=utf-8'
            & $waitRound 5000
            Update-Status                               # reads /slots
            $mR.Shown = $ui.LiveText.Text; $mR.Slots = $ui.SlotsText.Text; $mR.Bar = $ui.SpeedText.Text
            $mR.L1More = $mL1.Pending(); $mR.L2Got = $mL2.Pending()
            # the server ends: Update-Status sets Failed, and the connection of the numbers closes
            $fakeM.Running = $false
            Update-Status
            $mR.Closed = & $closedNoBytes $st1 3000
            foreach ($i in 1..4) { Update-Status }
            $mR.AfterStop = $mL1.Pending() -or $mL2.Pending()
            $mC1.Close()
        }
        # a connection that the server closed: the client makes no new one by itself
        $fakeM.Running = $true; $script:stopAsked = $false
        Set-State 'Stopped' 'Stopped'; Set-State 'Ready' 'Ready'
        Update-Status
        if (& $waitPending $mL1 5000) {
            $mC3 = $mL1.AcceptTcpClient(); $st3 = $mC3.GetStream(); $st3.ReadTimeout = 5000
            [void](& $readHead $st3); & $answer $st3 $sampleMetricsIdle 'text/plain; version=0.0.4'
            & $waitRound 5000
            Update-Status                               # reads /metrics: nothing in work, so no /slots
            $mR.SlotsIdle = [bool]$script:statsRound
            $mC3.Close()                                # the server ends this connection
            $script:statsNext = 0
            Update-Status                               # the next round: its request finds the connection closed
            & $waitRound 5000
            Update-Status                               # reads the failure
            Start-Sleep -Milliseconds 300
            $mR.Reconnect = $mL1.Pending()
        }
        # another process holds the server side: first a process with another id, then a process with this id
        # and another start time (a new process with an old id)
        foreach ($case in @(@{ Name = 'OtherPid'; Id = 4; Start = $meStart }, @{ Name = 'OtherStart'; Id = $PID; Start = $meStart.AddMinutes(-5) })) {
            if ($mL1.Pending()) { $mL1.AcceptTcpClient().Close() }
            $fakeM.P = [pscustomobject]@{ Id = $case.Id; StartTime = $case.Start }
            Set-State 'Stopped' 'Stopped'; Set-State 'Ready' 'Ready'
            Update-Status
            $got = 'no connection'
            if (& $waitPending $mL1 5000) { $cs = $mL1.AcceptTcpClient(); $got = if (& $closedNoBytes $cs.GetStream() 3000) { 'closed with no byte' } else { 'bytes or open' }; $cs.Close() }
            $mR[$case.Name] = "$got | said not asked: $($ui.LiveText.Text -match 'not asked')"
        }
    } catch { $mErr = "$_" } finally {
        try { if (Get-Command Stop-Monitor -ErrorAction Ignore) { Stop-Monitor } } catch { }
        foreach ($l in $mL1, $mL2) { if ($l) { try { $l.Stop() } catch { } } }
        $script:runner = $keepM.Runner; ${function:Get-LlamaHealth} = $keepM.Health; ${function:Get-Text} = $keepM.Text
        $script:activePort = $keepM.Active; $script:external = $keepM.External; $script:keyRequired = $keepM.KeyReq; $script:startKey = $keepM.Key
        $script:tick = $keepM.Tick; $script:stopAsked = $keepM.Stop; $script:speedBlocked = $keepM.Blocked
        Set-State $keepM.State $keepM.State; $ui.PortBox.Text = $keepM.Port
    }
    $mBearer = "(?m)^Authorization: Bearer $([regex]::Escape($mKey))\r?$"
    $okReq = $mR.Req1 -match '^GET /metrics HTTP/1\.1' -and $mR.Req1 -match $mBearer -and $mR.Req2 -match '^GET /slots HTTP/1\.1' -and $mR.Req2 -match $mBearer
    $okShown = $mR.Shown -match 'Generation 36\.2 t/s   Prompt 655\.1 t/s' -and $mR.Slots -ceq 'Slots: 1 busy, 3 idle. The busy slot holds 21,904 of 64,768 tokens.' -and $mR.Bar -match '^Speed: generation 36\.2 t/s, prompt 655\.1 t/s' -and $mR.Shown -match 'RAM \d+ / \d+ GB'
    $okConn = $mR.L1More -eq $false -and $mR.L2Got -eq $false -and $mR.Closed -eq $true -and $mR.AfterStop -eq $false -and $mR.Reconnect -eq $false -and $mR.SlotsIdle -eq $false
    $okOther = $mR.OtherPid -ceq 'closed with no byte | said not asked: True' -and $mR.OtherStart -ceq 'closed with no byte | said not asked: True'
    Assert-Check (-not $mErr -and $okReq -and $okShown -and $okConn -and $okOther) "the live numbers come only from the server of this window, with its key, on one checked connection, and stop with it (two requests with the key: $okReq | shown: [$($mR.Shown)] [$($mR.Slots)] [$($mR.Bar)] | a second connection: $($mR.L1More) | to the Port box port: $($mR.L2Got) | closed when the server ended: $($mR.Closed) | a connection after: $($mR.AfterStop) | a new connection without a check: $($mR.Reconnect) | /slots while idle: $($mR.SlotsIdle) | another id: $($mR.OtherPid) | another start time: $($mR.OtherStart)$(if ($mErr) { " | error: $mErr" }))"
    # Plan item 3, AC-3.1 (which server): the monitor gives Open-CheckedConnection the port of the server that this
    # window started, with the id and the start time of its process, never the port of the Port box. It asks
    # nothing of a server started outside Forge, of a server that loads, of a stopped one, or after a refusal.
    # After a failed check it waits 30 s. A stand-in records each call; nothing connects.
    $keepR = [pscustomobject]@{ Occ = ${function:Open-CheckedConnection}; Runner = $script:runner; Health = ${function:Get-LlamaHealth}; Text = ${function:Get-Text}; State = $script:state; Port = $ui.PortBox.Text
        Active = $script:activePort; External = $script:external; Tick = $script:tick; Stop = $script:stopAsked; Blocked = $script:speedBlocked; KeyReq = $script:keyRequired
        Key = $script:startKey; Feed = $script:feedStarted; Ours = ${function:Test-PortIsOurs} }
    $script:occCalls = [System.Collections.Generic.List[string]]::new(); $rErr = ''; $rSeen = @{}
    try {
        ${function:Open-CheckedConnection} = { param([int]$port, [int]$serverPid, [datetime]$serverStart) $script:occCalls.Add("$port|$serverPid|$($serverStart.ToString('s'))"); return $null }
        ${function:Get-LlamaHealth} = { param([string]$port) $script:healthNow }
        ${function:Get-Text} = { param([string]$url) $script:occCalls.Add("text $url"); throw 'a stand-in: no request' }
        $fakeR = [pscustomobject]@{ Running = $true; ExitCode = 0; P = [pscustomobject]@{ Id = 4242; StartTime = [datetime]'2026-12-09T10:00:00' }; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new() }
        $fakeR | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) }
        $fakeR | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Running = $false }
        $script:runner = $fakeR; $script:activePort = '8123'; $ui.PortBox.Text = '8124'; $script:external = $false; $script:stopAsked = $false; $script:speedBlocked = $false; $script:keyRequired = $false
        $script:healthNow = 'ready'; Set-State 'Stopped' 'Stopped'; Set-State 'Ready' 'Ready'; $script:tick = 100
        Update-Status; $rSeen.First = ($script:occCalls -join ', ')
        foreach ($i in 1..20) { Update-Status }
        $rSeen.During = $script:occCalls.Count
        $script:tick += 30; Update-Status; $rSeen.After = $script:occCalls.Count
        $script:speedBlocked = $true; $script:tick += 60; Update-Status; $rSeen.Blocked = $script:occCalls.Count
        $script:speedBlocked = $false; $script:occCalls.Clear()
        # an outside server is adopted from Stopped, as Update-Status does: the numbers of the server before are gone
        Set-State 'Stopped' 'Stopped'; $script:external = $true; Set-State 'Ready' 'Ready (started outside)'; foreach ($i in 1..6) { $script:tick += 3; Update-Status }
        $rSeen.Outside = $script:occCalls.Count; $rSeen.OutsideText = $ui.SlotsText.Text; $rSeen.OutsideMem = $ui.LiveText.Text
        $script:external = $false; $script:healthNow = 'loading'; Set-State 'Loading' 'Loading model...'; foreach ($i in 1..6) { $script:tick += 3; Update-Status }
        $rSeen.Loading = $script:occCalls.Count
        $script:healthNow = 'none'; Set-State 'Stopped' 'Stopped'; foreach ($i in 1..6) { $script:tick += 3; Update-Status }
        $rSeen.Stopped = $script:occCalls.Count
        # the loading progress of a start with a key (the one other request with the key): the same port, id and start time
        ${function:Test-PortIsOurs} = { param([string]$port) $true }
        $script:healthNow = 'loading'; Set-State 'Loading' 'Loading model...'
        $script:keyRequired = $true; $script:startKey = 'sk-progress-test'; $script:feedStarted = $false; $script:occCalls.Clear()
        Update-Status; $rSeen.Progress = ($script:occCalls -join ', ')
        # a round with no answer that did not end the connection (for example, the time ran out): no new lookup for 30 s
        $script:failTask = [System.Threading.Tasks.Task]::FromResult([string[]]@('0', ''))
        $fakeS = [pscustomobject]@{ Spent = $false }
        $fakeS | Add-Member -MemberType ScriptMethod -Name Get -Value { param($url, $key) $script:failTask }
        $fakeS | Add-Member -MemberType ScriptMethod -Name Dispose -Value { }
        $script:keyRequired = $false; $script:healthNow = 'ready'; Set-State 'Stopped' 'Stopped'; Set-State 'Ready' 'Ready'; $script:occCalls.Clear()
        $script:stats = $fakeS
        Update-Status; Update-Status
        foreach ($i in 1..10) { Update-Status }
        $rSeen.FailWait = $script:occCalls.Count
    } catch { $rErr = "$_" } finally {
        try { Stop-Monitor } catch { }
        ${function:Open-CheckedConnection} = $keepR.Occ; $script:runner = $keepR.Runner; ${function:Get-LlamaHealth} = $keepR.Health; ${function:Get-Text} = $keepR.Text
        $script:activePort = $keepR.Active; $script:external = $keepR.External; $script:tick = $keepR.Tick; $script:stopAsked = $keepR.Stop; $script:speedBlocked = $keepR.Blocked; $script:keyRequired = $keepR.KeyReq
        $script:startKey = $keepR.Key; $script:feedStarted = $keepR.Feed; ${function:Test-PortIsOurs} = $keepR.Ours
        Set-State $keepR.State $keepR.State; $ui.PortBox.Text = $keepR.Port
    }
    $rOk = -not $rErr -and $rSeen.First -ceq '8123|4242|2026-12-09T10:00:00' -and $rSeen.During -eq 1 -and $rSeen.After -eq 2 -and $rSeen.Blocked -eq 2 -and $rSeen.Outside -eq 0 -and $rSeen.OutsideText -ceq 'Forge shows the speed and the slots only for a server that it started.' -and $rSeen.OutsideMem -match 'RAM \d+ / \d+ GB' -and $rSeen.FailWait -eq 0 -and $rSeen.Loading -eq 0 -and $rSeen.Stopped -eq 0 -and $rSeen.Progress -ceq '8123|4242|2026-12-09T10:00:00'
    Assert-Check $rOk "the live numbers ask only the port, id and start time of the server of this window, never a server started outside, and wait after a failed check (first: [$($rSeen.First)] | in the next 20 s: $($rSeen.During), want 1 | after 30 s: $($rSeen.After), want 2 | after a refusal: $($rSeen.Blocked), want 2 | started outside: $($rSeen.Outside) [$($rSeen.OutsideText)] [$($rSeen.OutsideMem)] | after a round with no answer: $($rSeen.FailWait), want 0 | loading: $($rSeen.Loading) | stopped: $($rSeen.Stopped) | the loading progress with a key: [$($rSeen.Progress)]$(if ($rErr) { " | error: $rErr" }))"
    # The two texts of Forge for "unknown model architecture" (src/llama.cpp:374 with src/llama-model.cpp:436): the
    # log has each one time after that server ended. Recorded before they move into the table of the causes (Part B).
    $keepU = [pscustomobject]@{ Runner = $script:runner; State = $script:state; External = $script:external; Stop = $script:stopAsked; Port = $script:activePort }
    $uSeen = @{}; $uErr = ''
    try {
        foreach ($uCase in @(@{ Name = 'NotAModel'; Line = "0.00.900.100 E llama_model_load: error loading model: unknown model architecture: ''"; Text = 'Forge: this file is not a model (for example an "imatrix" data file). Select a different file.' },
                             @{ Name = 'TooOld'; Line = "0.00.900.100 E llama_model_load: error loading model: unknown model architecture: 'qwen9'"; Text = 'Forge: this llama.cpp is too old for this model, or the file is not a model. Update llama.cpp, or select a different file.' })) {
            $fakeU = [pscustomobject]@{ Running = $true; ExitCode = 1; P = [pscustomobject]@{ Id = 4243; StartTime = [datetime]'2026-12-10T10:00:00' }; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new() }
            $fakeU | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Running = $false }
            $script:runner = $fakeU; $script:external = $false; $script:stopAsked = $false; $script:activePort = '8123'
            Set-State 'Loading' 'Loading model...'
            $uBefore = @($script:logLines | Where-Object { $_ -ceq $uCase.Text }).Count
            $fakeU.Lines.Enqueue("0.00.090.874 I srv    load_model: loading model 'C:\m\x.gguf'"); $fakeU.Lines.Enqueue($uCase.Line); $fakeU.Lines.Enqueue('0.01.064.763 E srv  server_run_i: exiting due to model loading error')
            $fakeU.Running = $false
            Update-Status; Update-Status
            $uSeen[$uCase.Name] = "$(@($script:logLines | Where-Object { $_ -ceq $uCase.Text }).Count - $uBefore) $($script:state)"
        }
    } catch { $uErr = "$_" } finally {
        $script:runner = $keepU.Runner; $script:external = $keepU.External; $script:stopAsked = $keepU.Stop; $script:activePort = $keepU.Port
        Set-State $keepU.State $keepU.State
    }
    Assert-Check (-not $uErr -and $uSeen.NotAModel -ceq '1 Failed' -and $uSeen.TooOld -ceq '1 Failed') "the log gives the text of Forge for an unknown model architecture one time after the server ended (not a model: [$($uSeen.NotAModel)] | too old: [$($uSeen.TooOld)], want 1 Failed$(if ($uErr) { " | error: $uErr" }))"
    # Part B (plan claim 2, LC-2.2, 2.3, 2.4): one cause for a failed load. The server, the Setup test and the speed
    # test show the same text for the same log and the same facts. The first error line decides, also when 200
    # lines follow; a line that the table does not know shows after the masks. Stand-ins give the runners, the
    # memory facts and the largest programs; no server starts and nothing is measured.
    $keepD = [pscustomobject]@{ Runner = $script:runner; TestRunner = $script:testRunner; Test = $script:test; Speed = $script:speedTest; State = $script:state; External = $script:external; Stop = $script:stopAsked
        Port = $script:activePort; Facts = ${function:Get-MemoryFacts}; Top = ${function:Get-LargestPrograms}; Secrets = $script:secretValues; Rows = $script:testRows; SetupText = $ui.SetupText.Text; Busy = $script:setupBusy
        LoadLog = $script:loadLog; StartFacts = $script:startFacts; SpText = $ui.SpeedTestText.Text; SpBox = $ui.SpeedTestBox.Text; SpBest = $script:speedBest; SpFor = $script:speedFor; SpDone = $script:speedDoneText; Cts = $script:testCts }
    $dSeen = [ordered]@{}; $dErr = ''
    try {
        ${function:Get-MemoryFacts} = { $f = [MemoryFacts]::new(); $f.GpuFreeMiB = 10146; $f.GpuTotalMiB = 12227; $f.GpuCount = 1; $f.CommitFreeMiB = 1946; $f.CommitLimitMiB = 127386; $f.RamFreeMiB = 30720; $f.RamTotalMiB = 97587; $f }
        ${function:Get-LargestPrograms} = { @('vmmemWSL 62.0 GB', 'sqlservr 28.2 GB') }
        $script:secretValues = @('made-up-secret-7713')
        # the error lines of the saved log inkling-cuda-oom-gpu-had-room (tests\Forge.Native.Tests\logs), then 200 more
        $dOom = @('0.00.781.085 W load: special_eos_id is not in special_eog_ids - the tokenizer config may be incorrect', '0.00.968.863 E ggml_backend_cuda_buffer_type_alloc_buffer: allocating 8469.32 MiB on device 0: cudaMalloc failed: out of memory', '0.00.968.870 E ggml_backend_buft_alloc_buffer_n_default: failed to allocate CUDA0 buffer of size 8880730240', '0.01.063.214 E llama_model_load: error loading model: unable to allocate CUDA0 buffer') + @(1..200 | ForEach-Object { "0.01.064.$_ E srv  later error line $_" })
        $dKey = @('0.00.100.000 E srv  load_model: a new failure near made-up-secret-7713', '0.00.200.000 E srv  server_run_i: exiting due to model loading error')
        $dCases = @(@{ Name = 'oom'; Lines = $dOom; Text = 'Likely cause: Windows had too little commit memory left. The load asked for 8.3 GB on the GPU, and the GPU had 9.9 GB free. Windows had 1.9 GB of commit memory free of 124.4 GB. The largest programs: vmmemWSL 62.0 GB, sqlservr 28.2 GB.'; Remedy = 'Stop a program that holds memory, make the page file larger, or set Load mode to mmap (it needs less commit memory, but reads a prompt at less than half the speed).' },
                    @{ Name = 'key'; Lines = $dKey; Text = '0.00.100.000 E srv  load_model: a new failure near ***'; Remedy = 'The log has the details.' })
        $mkFake = { param($lines) $f = [pscustomobject]@{ Running = $false; ExitCode = 1; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new(); P = $null }
            $f.P = [pscustomobject]@{ Id = 4245; StartTime = [datetime]'2026-12-10T10:00:00' } | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value { param($ms) $true } -PassThru
            $f | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Running = $false }
            $f | Add-Member -MemberType ScriptMethod -Name WaitOutput -Value { param($ms) }
            $f | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) }
            foreach ($l in $lines) { $f.Lines.Enqueue($l) }; $f }
        foreach ($c in $dCases) {
            # the server of this window
            $script:runner = & $mkFake $c.Lines; $script:external = $false; $script:stopAsked = $false; $script:activePort = '8123'
            $script:loadLog = [LoadLog]::new(); $script:startFacts = Get-MemoryFacts
            Set-State 'Loading' 'Loading model...'
            Update-Status; Update-Status
            $dSeen["$($c.Name) server"] = "$($script:state) | $($ui.FailText.Text) | $($ui.FailRemedy.Text) | $($ui.FailPanel.Visibility)"
            $dSeen["$($c.Name) server log"] = @($script:logLines | Where-Object { $_ -ceq ('Forge: ' + $c.Text.Substring(0, 1).ToLowerInvariant() + $c.Text.Substring(1) + ' ' + $c.Remedy) }).Count
            # the Setup test
            $script:testRunner = & $mkFake $c.Lines; $script:testRows = @()
            $script:test = [pscustomobject]@{ Port = 8124; Model = 'C:\m\x.gguf'; Ngl = -1; Started = Get-Date; Hw = $null; LoadLog = [LoadLog]::new(); Facts = (Get-MemoryFacts); Offloaded = -1; Layers = 0; Ask = $null; Asked = $null }
            Update-SetupTest
            $dSeen["$($c.Name) setup"] = [string](@($script:testRows | Where-Object { $_.State -eq 'failed' } | Select-Object -Last 1).Detail)
            # the speed test
            $script:testRunner = & $mkFake $c.Lines
            $script:speedTest = New-SpeedTestState 'C:\x\llama-server.exe' 'C:\m\x.gguf' '4096' ([string[]]@('-m', 'C:\m\x.gguf', '-c', '4096')) '' $false $true '99' '0'
            $script:speedTest.Set = [SpeedPlan]::Next($script:speedTest.Plan, '99', '0', $true); $script:speedTest.Load = 1; $script:speedTest.Port = 8125; $script:speedTest.Started = Get-Date; $script:speedTest.Facts = (Get-MemoryFacts)
            $script:testCts = [System.Threading.CancellationTokenSource]::new()
            $dSpeed = $script:speedTest
            Update-SpeedTest
            $dSeen["$($c.Name) speed"] = [string]$dSpeed.Rows[0].Why
        }
        # a server that was Ready and ends later: the lines of its load are no cause; the State card hides the cause
        # in each other state
        $script:runner = & $mkFake @(); $script:runner.ExitCode = 3
        $script:loadLog = [LoadLog]::new(); Set-State 'Loading' 'Loading model...'
        $script:loadLog.Add('0.00.100.000 E srv  load_model: a line of the load that did not stop it')
        Set-State 'Ready' 'Ready'
        Update-Status
        $dSeen.LaterEnd = "$($script:state) | $($ui.FailText.Text)"
        # a failure after Ready (Part C): the facts of the start are old then, so no cause of memory; they stay for the record
        $script:runner = & $mkFake @(); $script:runner.ExitCode = 1
        $script:loadLog = [LoadLog]::new(); $script:startFacts = Get-MemoryFacts
        Set-State 'Loading' 'Loading model...'; Set-State 'Ready' 'Ready'
        $script:runner.Lines.Enqueue('0.09.968.863 E ggml_backend_cuda_buffer_type_alloc_buffer: allocating 8469.32 MiB on device 0: cudaMalloc failed: out of memory')
        Update-Status
        $dSeen.ReadyOom = "$($script:state) | $($ui.FailText.Text) | facts kept: $([bool]$script:startFacts)"
        Set-State 'Stopped' 'Stopped'; $dSeen.Hidden = [string]$ui.FailPanel.Visibility
    } catch { $dErr = "$_" } finally {
        $script:runner = $keepD.Runner; $script:testRunner = $keepD.TestRunner; $script:test = $keepD.Test; $script:speedTest = $keepD.Speed; $script:external = $keepD.External; $script:stopAsked = $keepD.Stop; $script:activePort = $keepD.Port
        ${function:Get-MemoryFacts} = $keepD.Facts; ${function:Get-LargestPrograms} = $keepD.Top; $script:secretValues = $keepD.Secrets; $script:testRows = $keepD.Rows; $script:setupBusy = $keepD.Busy; $script:loadLog = $keepD.LoadLog; $script:startFacts = $keepD.StartFacts
        $script:speedBest = $keepD.SpBest; $script:speedFor = $keepD.SpFor; $script:speedDoneText = $keepD.SpDone; $script:testCts = $keepD.Cts
        Set-State $keepD.State $keepD.State; Show-TestRows; $ui.SetupText.Text = $keepD.SetupText; $ui.SpeedTestText.Text = $keepD.SpText; $ui.SpeedTestBox.Text = $keepD.SpBox
    }
    $dWant = [ordered]@{}
    foreach ($c in $dCases) {
        $dWant["$($c.Name) server"] = "Failed | $($c.Text) | $($c.Remedy) | Visible"; $dWant["$($c.Name) server log"] = 1
        $dWant["$($c.Name) setup"] = "$($c.Text) $($c.Remedy)"; $dWant["$($c.Name) speed"] = "$($c.Text) $($c.Remedy)"
    }
    $dWant.LaterEnd = 'Failed | Exited with code 3'; $dWant.Hidden = 'Collapsed'
    $dWant.ReadyOom = 'Failed | The GPU could not allocate 8.3 GB. The free memory of that GPU is not known. | facts kept: True'
    $dBad = @(foreach ($k in $dWant.Keys) { if ([string]$dSeen[$k] -cne [string]$dWant[$k]) { "$k [$($dSeen[$k])], want [$($dWant[$k])]" } })
    $dLeak = @($dSeen.Values | Where-Object { "$_" -match 'made-up-secret-7713' }).Count
    Assert-Check (-not $dErr -and $dBad.Count -eq 0 -and $dLeak -eq 0) "a failed load gives one cause, the same text for the server, the Setup test and the speed test; the first error line decides when 200 lines follow; an unknown line shows after the masks; the lines of a load that reached Ready are no cause (differs: $(if ($dBad.Count) { $dBad -join ' ; ' } else { 'none' }) | the key shows: $dLeak times$(if ($dErr) { " | error: $dErr" }))"
    # Get-MemoryFacts reads CIM and nvidia-smi, as the live numbers do; a value that it cannot read stays -1
    $keepMf = @{ Smi = $script:nvidiaSmi; Cim = ${function:Get-CimInstance} }; $mf = @{}; $mfErr = ''
    try {
        ${function:Get-CimInstance} = { param($ClassName, $Property, $ErrorAction) [pscustomobject]@{ FreeVirtualMemory = 1992704; TotalVirtualMemorySize = 130443264; FreePhysicalMemory = 31457280; TotalVisibleMemorySize = 99929088 } }
        $script:nvidiaSmi = { param($a, $b) '10146, 12227' }
        $f1 = Get-MemoryFacts; $mf.One = "$($f1.GpuFreeMiB) $($f1.GpuTotalMiB) $($f1.GpuCount) $($f1.CommitFreeMiB) $($f1.CommitLimitMiB) $($f1.RamFreeMiB) $($f1.RamTotalMiB)"
        $script:nvidiaSmi = { param($a, $b) '10146, 12227'; '8000, 8192' }
        $f2 = Get-MemoryFacts; $mf.Two = "$($f2.GpuCount)"
        $script:nvidiaSmi = $null; ${function:Get-CimInstance} = { param($ClassName, $Property, $ErrorAction) throw 'a stand-in: no CIM' }
        $f3 = Get-MemoryFacts; $mf.None = "$($f3.GpuFreeMiB) $($f3.GpuCount) $($f3.CommitFreeMiB) $($f3.RamTotalMiB)"
        $mf.Top = @(Get-LargestPrograms).Count
    } catch { $mfErr = "$_" } finally { $script:nvidiaSmi = $keepMf.Smi; ${function:Get-CimInstance} = $keepMf.Cim }
    Assert-Check (-not $mfErr -and $mf.One -ceq '10146 12227 1 1946 127386 30720 97587' -and $mf.Two -ceq '2' -and $mf.None -ceq '-1 -1 -1 -1' -and $mf.Top -eq 2) "Get-MemoryFacts reads the GPU, the commit memory and the RAM, and -1 for what it cannot read (one card: [$($mf.One)] | two cards: [$($mf.Two)] | nothing: [$($mf.None)] | the largest programs: $($mf.Top)$(if ($mfErr) { " | error: $mfErr" }))"
    # Part C (plan claim 3, LC-3.1): what the three starters refuse today, text by text and in order, recorded on
    # 25a830f before the gate takes them. Each condition of a refusal is made true, the starter runs, and the top
    # condition is taken away, until the starter launches. Stand-ins give the runners, the program file, the
    # key, the port and the health; a temp models folder gives the model. No server starts.
    $keepG = [pscustomobject]@{ LoadModeEnv = $env:LLAMA_ARG_LOAD_MODE; Runner = $script:runner; TestRunner = $script:testRunner; Load = $script:loadProg; Exe = $script:ServerExe; Dir = $script:ModelsDir; Speed = $script:speedTest; Test = $script:test; Dl = $script:dl; Upd = $script:upd
        Busy = $script:setupBusy; State = $script:state; Port = $ui.PortBox.Text; Extra = $ui.ExtraBox.Text; Ub = $ui['T_UBatch'].Text; Key = $ui.KeyChk.IsChecked; Ctx = $ui.CtxBox.Text; Vision = $ui.VisionChk.IsChecked
        SetupText = $ui.SetupText.Text; SpeedText = $ui.SpeedTestText.Text; Active = $script:activePort; External = $script:external; Rows = $script:testRows; Cts = $script:testCts; SpBest = $script:speedBest; SpFor = $script:speedFor
        Fn = @{}; Secrets = $script:secretValues; KeyReq = $script:keyRequired; StartKey = $script:startKey
        ModelSet = $script:modelSettings; Snap = $script:startSnapshot; LoadMode = $ui['T_LoadMode'].SelectedIndex; Built = $script:built; Last = $script:lastLaunch; Clip = $script:setClipboard; Log = $script:loadLog; StartFacts = $script:startFacts }
    foreach ($n in 'Test-RestoreNeeded', 'Test-ProgramFile', 'Set-ServerExe', 'Get-LlamaHealth', 'Get-ApiKey', 'Test-KeyFileEmpty', 'Get-KeyFileProblem', 'Test-ServerOption', 'Get-MemoryFacts', 'Get-LargestPrograms', 'Confirm-User', 'Get-ServerArgs') { $keepG.Fn[$n] = (Get-Item "function:$n").ScriptBlock }
    # the checks do not depend on the environment of the person who runs them: Start takes the load mode of this name
    $env:LLAMA_ARG_LOAD_MODE = $null
    $gDir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-gate-test-' + [guid]::NewGuid().ToString('N'))
    $gSeen = [ordered]@{}; $mSeen = [ordered]@{}; $fSeen = [ordered]@{}; $gErr = ''
    try {
        New-Item -ItemType Directory -Path $gDir | Out-Null
        $gExe = Join-Path $gDir 'llama-server.exe'; [System.IO.File]::WriteAllBytes($gExe, [byte[]](1, 2, 3))
        $gModel = Join-Path $gDir 'Gate-Q4.gguf'; [System.IO.File]::WriteAllBytes($gModel, [byte[]](1, 2, 3))
        $script:ModelsDir = $gDir; Update-Models
        $script:gStarts = 0
        $mkG = { $f = [pscustomobject]@{ Running = $false; ExitCode = 0; JobError = ''; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new(); P = [pscustomobject]@{ Id = 4246; StartTime = [datetime]'2026-12-10T10:00:00' } }
            $f | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) $script:gStarts++; $script:gArgs = @($arguments); $this.Running = $true }
            $f | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Running = $false }
            $f | Add-Member -MemberType ScriptMethod -Name WaitOutput -Value { param($ms) }
            $f.P | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value { param($ms) $true }; $f }
        $fakeLoadG = [pscustomobject]@{}; $fakeLoadG | Add-Member ScriptMethod Stop { }; $fakeLoadG | Add-Member ScriptMethod Start { param($url, $key, $sock) }
        $script:loadProg = $fakeLoadG
        ${function:Test-RestoreNeeded} = { [bool]$script:gOn['restore'] }
        ${function:Test-ProgramFile} = { param([string]$path) -not $script:gOn['damaged'] }
        ${function:Set-ServerExe} = { $script:ServerExe = if ($script:gOn['exe']) { Join-Path $script:gDirNow 'none\llama-server.exe' } else { Join-Path $script:gDirNow 'llama-server.exe' } }
        ${function:Get-LlamaHealth} = { param([string]$port) if ($script:gOn['port in use']) { 'ready' } else { 'none' } }
        ${function:Get-ApiKey} = { if ($script:gOn['no key']) { '' } else { 'made-up-gate-key-4417' } }
        ${function:Test-KeyFileEmpty} = { param([string]$path) $false }
        ${function:Get-KeyFileProblem} = { param([string]$path) if ($script:gOn['key problem']) { 'The key file has a line that is not usable.' } else { '' } }
        ${function:Test-ServerOption} = { param([string]$exe, [string]$option) $false }
        ${function:Get-MemoryFacts} = { [MemoryFacts]::new() }
        # the program file of this part is 3 bytes and Test-ProgramFile says True for it: a read of its devices or its
        # version must not start it (Start-SetupTest asks Get-Hardware, which asks the devices of the program)
        $keepProbeG = $script:startProbe; $script:startProbe = { param($psi) throw 'a stand-in: nothing starts in the checks of the starters' }
        $script:gDirNow = $gDir
        # puts the window in the state of the conditions that are on
        $applyG = {
            $o = $script:gOn
            $script:speedTest = if ($o['speed test']) { [pscustomobject]@{ StandIn = $true } } else { $null }
            $script:test = if ($o['setup test']) { [pscustomobject]@{ Port = 1 } } else { $null }
            $script:dl = if ($o['download']) { [pscustomobject]@{ Backend = 'cpu' } } else { $null }
            $script:upd = if ($o['work']) { 'building' } else { $null }
            $script:setupBusy = $false
            $ui.PortBox.Text = if ($o['port']) { 'x' } else { '8131' }
            & ${function:Set-ServerExe}
            $ui.ExtraBox.Text = if ($o['key in options']) { '--api-key sk-made-up-77' } else { '' }
            $ui['T_UBatch'].Text = if ($o['setting']) { 'abc' } else { '' }
            $ui.KeyChk.IsChecked = [bool]($o['no key'] -or $o['key problem'])
            $ui.CtxBox.Text = if ($o['context']) { 'x' } else { '4096' }
            if ($o['no model']) { $ui.ModelBox.SelectedIndex = -1 } else { for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $gModel) { $ui.ModelBox.SelectedIndex = $i } } }
            if ($o['running']) { if ($script:state -ne 'Loading') { Set-State 'Loading' 'Loading model...' } } elseif ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        }
        $gOrder = @{
            Start = @('speed test', 'setup test', 'download', 'work', 'restore', 'port', 'exe', 'damaged', 'key in options', 'setting', 'no key', 'key problem', 'no model', 'port in use')
            SetupTest = @('work', 'restore', 'running', 'exe', 'damaged', 'no model')
            SpeedTest = @('work', 'restore', 'running', 'exe', 'damaged', 'no model', 'context', 'setting')
        }
        foreach ($who in 'Start', 'SetupTest', 'SpeedTest') {
            $script:gOn = @{}; foreach ($c in $gOrder[$who]) { $script:gOn[$c] = $true }
            foreach ($c in @($gOrder[$who]) + @('(none)')) {
                $script:runner = & $mkG; $script:testRunner = & $mkG; $script:gStarts = 0
                & $applyG
                $logBefore = $script:logLines.Count
                switch ($who) {
                    'Start' {
                        # the error lines of an earlier start are no cause of this one (Part B: reset at each start)
                        $script:loadLog.Reset(); $script:loadLog.Add('0.00.000.001 E an error line of an earlier start')
                        Start-Server
                        $said = if ($c -eq '(none)') { "(launched), error lines kept: $($script:loadLog.ErrorLines.Count)" } else { (@($script:logLines | Select-Object -Skip $logBefore) -join ' / ') }
                        $gSeen["$who $c"] = "$said | $($ui.StateText.Text) | starts $($script:gStarts)"
                    }
                    'SetupTest' { $ui.SetupText.Text = ''; Start-SetupTest; $gSeen["$who $c"] = "$($ui.SetupText.Text) | starts $($script:gStarts)" }
                    'SpeedTest' { $ui.SpeedTestText.Text = ''; Start-SpeedTest; $gSeen["$who $c"] = "$($ui.SpeedTestText.Text -replace '(?s)\r?\n.*$', '') | starts $($script:gStarts)" }
                }
                # after a launch: back to no work
                try { if ($script:speedTest -and -not $script:speedTest.StandIn) { $script:speedTest = $null } } catch { }
                $script:test = $null; $script:setupBusy = $false; $script:upd = $null; $script:speedTest = $null
                if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
                if ($c -ne '(none)') { $script:gOn[$c] = $false }
            }
        }
        # a file of the start is gone after the scan: the model file, a part of a split model, the picture file
        # (Images on). Today the tests say the text of no model, and Start has no such refusal.
        $gBig1 = Join-Path $gDir 'Big-Q4-00001-of-00002.gguf'; $gBig2 = Join-Path $gDir 'Big-Q4-00002-of-00002.gguf'; $gPic = Join-Path $gDir 'mmproj-Gate-f16.gguf'
        $script:gOn = @{}
        foreach ($gone in 'file gone', 'part gone', 'picture gone') {
            foreach ($who in 'Start', 'SetupTest', 'SpeedTest') {
                if ($who -eq 'SetupTest' -and $gone -eq 'picture gone') { continue }
                $script:runner = & $mkG; $script:testRunner = & $mkG; $script:gStarts = 0
                foreach ($fp in $gModel, $gBig1, $gBig2, $gPic) { [System.IO.File]::WriteAllBytes($fp, [byte[]](1, 2, 3)) }
                Update-Models; & $applyG
                $gSel = if ($gone -eq 'part gone') { $gBig1 } else { $gModel }
                for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Path -eq $gSel) { $ui.ModelBox.SelectedIndex = $i } }
                $ui.VisionChk.IsChecked = ($gone -eq 'picture gone')
                Remove-Item -LiteralPath $(switch ($gone) { 'file gone' { $gModel } 'part gone' { $gBig2 } default { $gPic } }) -Force
                $logBefore = $script:logLines.Count
                switch ($who) {
                    'Start' { Start-Server; $said = if ($script:gStarts) { '(launched)' } else { (@($script:logLines | Select-Object -Skip $logBefore) -join ' / ') }; $said = "$said | $($ui.StateText.Text)" }
                    'SetupTest' { $ui.SetupText.Text = ''; Start-SetupTest; $said = $ui.SetupText.Text }
                    'SpeedTest' { $ui.SpeedTestText.Text = ''; Start-SpeedTest; $said = $ui.SpeedTestText.Text -replace '(?s)\r?\n.*$', '' }
                }
                $inBox = [bool]@($ui.ModelBox.Items | Where-Object { $_.Path -eq $gSel -and ($gone -ne 'picture gone' -or $_.Mmproj) }).Count
                $gSeen["$who $gone"] = "$said | starts $($script:gStarts) | in the box: $inBox"
                $script:test = $null; $script:setupBusy = $false; $script:speedTest = $null
                if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
            }
        }
        # Part C (LC-3.3, 3.4): the commit memory warns, last, one question for Start and one for the speed test,
        # and refuses nothing by itself (G-18): No stops the start, Yes starts. With a record of the model, the record
        # decides; with none, the floor. Load mode mmap has a remedy with no mmap in it.
        $script:gOn = @{}; [System.IO.File]::WriteAllBytes($gModel, [byte[]](1, 2, 3)); Update-Models
        $script:gAsked = [System.Collections.Generic.List[string]]::new()
        ${function:Get-LargestPrograms} = { param([int]$count = 2) @('vmmemWSL 62.0 GB', 'sqlservr 28.2 GB') }
        ${function:Get-MemoryFacts} = { $f = [MemoryFacts]::new(); $f.CommitFreeMiB = $script:gFree; $f.CommitLimitMiB = 127386; $f }
        ${function:Confirm-User} = { param([string]$text, [string]$title) $script:gAsked.Add($text); $script:gYes }
        foreach ($mc in @(@{ Name = 'record, short, No'; Free = 1946; Rec = '27853'; Yes = $false }, @{ Name = 'record, short, Yes'; Free = 1946; Rec = '27853'; Yes = $true },
                @{ Name = 'record, enough'; Free = 30720; Rec = '27853'; Yes = $false }, @{ Name = 'no record, short'; Free = 1946; Rec = ''; Yes = $false },
                @{ Name = 'no record, enough'; Free = 29082; Rec = ''; Yes = $false }, @{ Name = 'mmap, short'; Free = 1946; Rec = '27853'; Yes = $false; Mmap = $true })) {
            foreach ($who in 'Start', 'SpeedTest') {
                $script:runner = & $mkG; $script:testRunner = & $mkG; $script:gStarts = 0
                & $applyG
                $ui['T_LoadMode'].SelectedIndex = if ($mc.Mmap) { 2 } else { 0 }
                $script:modelSettings = @{}
                if ($mc.Rec) { $rec = Get-ModelSettingsNow; $rec | Add-Member -NotePropertyName TestGpuMiB -NotePropertyValue ''; $rec | Add-Member -NotePropertyName CommitByMode -NotePropertyValue "$(if ($mc.Mmap) { 'mmap' } else { 'default' })=$($mc.Rec)"; $script:modelSettings[$gModel] = $rec }
                $script:gFree = $mc.Free; $script:gYes = $mc.Yes; $script:gAsked.Clear()
                $logBefore = $script:logLines.Count
                switch ($who) {
                    'Start' { Start-Server; $said = @($script:logLines | Select-Object -Skip $logBefore | Where-Object { $_ -match 'commit memory' }) -join ' / ' }
                    'SpeedTest' { $ui.SpeedTestText.Text = ''; Start-SpeedTest; $said = $ui.SpeedTestText.Text -replace '(?s)\r?\n.*$', '' }
                }
                $mSeen["$who $($mc.Name)"] = "asked $($script:gAsked.Count): $($script:gAsked -join ' ') | starts $($script:gStarts) | $said"
                $script:test = $null; $script:setupBusy = $false; $script:speedTest = $null
                if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
            }
        }
        $ui['T_LoadMode'].SelectedIndex = 0
        # Bryan, 2026-12-10 (section 7 of the brief): the number holds only for the load mode of its load. The mode of a
        # start is the one of its command line: for Start the extra options win over the box; the loads of the speed
        # test get no extra options. The gate and the record of the start find it in one way.
        foreach ($mc in @(@{ Name = 'extra wins'; Who = 'Start'; Extra = '--load-mode mmap'; Box = 1; Free = 20480; Rec = 'mmap=27853' },
                # a note of the lead on 6c540e9: the loads of the speed test run in the load mode that the controls of Forge
                # give the next Start: a valid --load-mode of the extra options wins over the box; LLAMA_ARG_* stay out
                @{ Name = 'speed, extra wins'; Who = 'SpeedTest'; Extra = '--load-mode mmap'; Box = 1; Free = 20480; Rec = 'mmap=27853' },
                @{ Name = 'speed, the last of the extra'; Who = 'SpeedTest'; Extra = '--load-mode none --threads 8 --load-mode mmap'; Box = 0; Free = 20480; Rec = 'mmap=27853' },
                @{ Name = 'speed, the box'; Who = 'SpeedTest'; Extra = ''; Box = 1; Free = 20480; Rec = 'none=27853' },
                @{ Name = 'speed, alias'; Who = 'SpeedTest'; Extra = '--alias --load-mode=mmap'; Box = 1; Free = 20480; Rec = 'default=27853' },
                @{ Name = 'other mode'; Who = 'Start'; Extra = ''; Box = 2; Free = 20480; Rec = 'none=27853' },
                @{ Name = 'other mode, short'; Who = 'Start'; Extra = ''; Box = 2; Free = 1946; Rec = 'none=27853' },
                @{ Name = 'record of before'; Who = 'Start'; Extra = ''; Box = 0; Free = 20480; Rec = '' },
                # llama-server b13039 takes no "--name=value", reads each word strictly, and its only option with two
                # values takes two numbers. So for a load that reaches Ready, a separate --load-mode (or -lm) with a mode
                # word after it is the option; any other --load-mode is the value of another option and sets no mode.
                @{ Name = 'alias ='; Who = 'Start'; Extra = '--alias --load-mode=mmap'; Box = 1; Free = 20480; Rec = 'default=27853' },
                @{ Name = 'alias =, then options'; Who = 'Start'; Extra = '--alias --load-mode=mmap --threads 8'; Box = 1; Free = 20480; Rec = 'default=27853' },
                @{ Name = 'value not a mode'; Who = 'Start'; Extra = '--load-mode fast'; Box = 1; Free = 20480; Rec = 'default=27853' },
                @{ Name = 'upper case'; Who = 'Start'; Extra = '--load-mode MMAP'; Box = 1; Free = 20480; Rec = 'default=27853' },
                @{ Name = 'auto'; Who = 'Start'; Extra = '--load-mode auto'; Box = 1; Free = 20480; Rec = 'default=27853' },
                @{ Name = 'after a value'; Who = 'Start'; Extra = '--threads 8 --load-mode mmap'; Box = 1; Free = 20480; Rec = 'mmap=27853' },
                @{ Name = 'short, after a value'; Who = 'Start'; Extra = '-ngl 99 -lm mmap'; Box = 1; Free = 20480; Rec = 'mmap=27853' },
                @{ Name = 'alias, then the option'; Who = 'Start'; Extra = '--alias --load-mode --load-mode mmap'; Box = 1; Free = 20480; Rec = 'mmap=27853' },
                @{ Name = 'the option, then an alias'; Who = 'Start'; Extra = '--load-mode mmap --alias --load-mode'; Box = 1; Free = 20480; Rec = 'mmap=27853' },
                @{ Name = 'alias, then other options'; Who = 'Start'; Extra = '--alias --load-mode --threads 8'; Box = 1; Free = 20480; Rec = 'default=27853' },
                # Start passes the environment of Forge to the server: with no load mode on the command line, the server
                # takes LLAMA_ARG_LOAD_MODE (common/arg.cpp). The speed test removes it (Get-TestEnv).
                @{ Name = 'env'; Who = 'Start'; Extra = ''; Box = 0; Free = 20480; Rec = 'mmap=27853'; Env = 'mmap' },
                @{ Name = 'env, alias'; Who = 'Start'; Extra = '--alias --load-mode=none'; Box = 1; Free = 20480; Rec = 'mmap=27853'; Env = 'mmap' },
                @{ Name = 'env auto'; Who = 'Start'; Extra = ''; Box = 0; Free = 20480; Rec = 'default=27853'; Env = 'auto' },
                @{ Name = 'env, the box wins'; Who = 'Start'; Extra = ''; Box = 1; Free = 20480; Rec = 'mmap=27853'; Env = 'mmap' },
                @{ Name = 'env, the extra options win'; Who = 'Start'; Extra = '--load-mode none'; Box = 0; Free = 20480; Rec = 'mmap=27853'; Env = 'mmap' },
                # one number for each load mode (Bryan, 2026-12-11): loads with none, one with mmap, then none again
                @{ Name = 'each mode, back to none'; Who = 'Start'; Extra = ''; Box = 1; Free = 20480; Rec = 'none=26624;mmap=11878' },
                @{ Name = 'each mode, mmap'; Who = 'Start'; Extra = ''; Box = 2; Free = 20480; Rec = 'none=26624;mmap=11878' },
                @{ Name = 'each mode, only others'; Who = 'Start'; Extra = ''; Box = 2; Free = 1946; Rec = 'default=30000;none=26624' },
                @{ Name = 'env, speed test'; Who = 'SpeedTest'; Extra = ''; Box = 0; Free = 20480; Rec = 'default=27853'; Env = 'mmap' })) {
            $script:runner = & $mkG; $script:testRunner = & $mkG; $script:gStarts = 0
            & $applyG
            $ui.ExtraBox.Text = $mc.Extra; $ui['T_LoadMode'].SelectedIndex = $mc.Box; $env:LLAMA_ARG_LOAD_MODE = $mc.Env
            # the record: one number for each load mode (Bryan, 2026-12-11)
            $rec = Get-ModelSettingsNow; $rec | Add-Member -NotePropertyName TestGpuMiB -NotePropertyValue ''; $rec | Add-Member -NotePropertyName CommitByMode -NotePropertyValue $mc.Rec
            $script:modelSettings = @{}; $script:modelSettings[$gModel] = $rec
            $script:gFree = $mc.Free; $script:gYes = $true; $script:gAsked.Clear(); $script:startSnapshot = $null; $script:gArgs = @()
            if ($mc.Who -eq 'Start') { Start-Server } else { $ui.SpeedTestText.Text = ''; Start-SpeedTest }
            # the load mode on the command line of the first load of the speed test ("-": none)
            $gLm = [array]::IndexOf([string[]]$script:gArgs, '--load-mode'); $gLm = if ($gLm -ge 0) { $script:gArgs[$gLm + 1] } else { '-' }
            $mSeen["mode: $($mc.Name)"] = "asked $($script:gAsked.Count): $($script:gAsked -join ' ') | starts $($script:gStarts)$(if ($mc.Who -eq 'Start') { " | record mode: $($script:startSnapshot.Mode)" } else { " | load mode: $gLm" })"
            $script:test = $null; $script:setupBusy = $false; $script:speedTest = $null
            if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        }
        $ui.ExtraBox.Text = ''; $ui['T_LoadMode'].SelectedIndex = 0; $env:LLAMA_ARG_LOAD_MODE = $null
        # Part D (LC-1.5, G-8): FitTarget is a row of $script:tune (--fit-target, MiB, 0 to 65536). The command line, the
        # snapshot of a start, the record of the model and its offer read it. A llama-server that does not know
        # --fit-target does not get it, and the log says so (the stand-in Test-ServerOption of this block says no).
        & $applyG; $script:modelSettings = @{}; $dSeen = [ordered]@{}
        $ui['T_FitTarget'].Text = '512'
        $dSeen.Args = [string](((Get-TuneArgs).Args -join ' ') -match '(^| )--fit-target 512( |$)')
        $ui['T_FitTarget'].Text = '70000'; $dSeen.Bad = ((Get-TuneArgs).Errors -join ' '); $ui['T_FitTarget'].Text = '512'
        $dSnap = Get-ModelSettingsNow; $dSeen.Snapshot = [string]$dSnap.FitTarget; $dSeen.Format = [string]((Format-ModelSettings $dSnap) -match '(^| )--fit-target 512( |$)')
        $script:modelSettings[$gModel] = $dSnap
        $dSeen.RoundTrip = [string](Read-ModelSettings ((Get-SettingsJson | ConvertFrom-Json).PerModel))[$gModel].FitTarget
        $ui['T_FitTarget'].Text = ''; Update-ModelSettingsOffer; $dSeen.Offer = [string]$ui.ModelSetPanel.Visibility
        Use-ModelSettings; $dSeen.Use = [string]$ui['T_FitTarget'].Text
        foreach ($dKnows in $false, $true) {
            ${function:Test-ServerOption} = if ($dKnows) { { param([string]$exe, [string]$option) $true } } else { { param([string]$exe, [string]$option) $false } }
            $script:runner = & $mkG; $script:testRunner = & $mkG; $script:gStarts = 0; $script:gArgs = @(); $script:gYes = $true; $script:gFree = 30720; $script:gAsked.Clear()
            $dLog = $script:logLines.Count
            Start-Server
            $dSeen["Start, knows $dKnows"] = "passed: $(@($script:gArgs) -contains '--fit-target') | starts $($script:gStarts) | $(@($script:logLines | Select-Object -Skip $dLog | Where-Object { $_ -match 'does not know --fit-target' }) -join ' / ')"
            if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        }
        # Part C of the review fixes: the path of the server program is read as it is. PowerShell reads "[" and "]" in a
        # -Path as a pattern: "llama [x]" matches "llama x", and "solo [q]" matches no folder. Start gives the runner the
        # program and its folder, and the command line shows the program. The files are 3 bytes, made with .NET; the
        # runner is a stand-in, so nothing starts.
        $scSeen = [ordered]@{}; $keepScExe = ${function:Set-ServerExe}; ${function:Set-ServerExe} = { }
        try {
            foreach ($d in 'llama [x]', 'llama x', 'solo [q]') { [void][System.IO.Directory]::CreateDirectory((Join-Path $gDir $d)); [System.IO.File]::WriteAllBytes((Join-Path $gDir "$d\llama-server.exe"), [byte[]](1, 2, 3)) }
            foreach ($d in 'llama [x]', 'solo [q]') {
                $script:ServerExe = Join-Path $gDir "$d\llama-server.exe"
                $scRun = & $mkG; $scRun | Add-Member -MemberType NoteProperty -Name Got -Value 'no start'
                $scRun | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key) $this.Got = "$exe | $cwd"; $this.Running = $true } -Force
                $script:runner = $scRun
                $scStart = try { Start-Server; $scRun.Got.Replace($gDir + '\', '') } catch { "threw: $($_.Exception.Message.Split([char]10)[0])" }
                $scLine = Format-CommandLine
                $scShown = if ($scLine -match '^"([^"]*)"') { $Matches[1].Replace($gDir + '\', '') } else { $scLine }
                $scSeen[$d] = "start: $scStart | shown: $scShown"
                if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
            }
        } finally { ${function:Set-ServerExe} = $keepScExe; & $keepScExe }
        $scWant = [ordered]@{ 'llama [x]' = 'start: llama [x]\llama-server.exe | llama [x] | shown: llama [x]\llama-server.exe'
            'solo [q]' = 'start: solo [q]\llama-server.exe | solo [q] | shown: solo [q]\llama-server.exe' }
        $scDiff = @($scWant.Keys | Where-Object { [string]$scSeen[$_] -cne [string]$scWant[$_] } | ForEach-Object { "$_ [$($scSeen[$_])], want [$($scWant[$_])]" })
        Assert-Check ($scDiff.Count -eq 0) "Start and the command line read the path of the server program as it is, with brackets in a folder name (part C of the review fixes; differs: $($scDiff -join ' ; '))"
        ${function:Test-ServerOption} = { param([string]$exe, [string]$option) $false }
        $ui['T_FitTarget'].Text = ''; $script:modelSettings = @{}
        $dWant = [ordered]@{ Args = 'True'; Bad = 'GPU memory to keep free: use a whole number from 0 to 65536.'; Snapshot = '512'; Format = 'True'
            RoundTrip = '512'; Offer = 'Visible'; Use = '512'
            'Start, knows False' = 'passed: False | starts 1 | Forge: this llama-server does not know --fit-target. Start leaves GPU memory to keep free out.'
            'Start, knows True' = 'passed: True | starts 1 | ' }
        $dDiff = @($dWant.Keys | Where-Object { [string]$dSeen[$_] -cne [string]$dWant[$_] } | ForEach-Object { "$_ [$($dSeen[$_])], want [$($dWant[$_])]" })
        Assert-Check ($dDiff.Count -eq 0) "FitTarget reaches the command line, the snapshot, the record and its offer, and only a program that knows it (differs: $($dDiff -join ' ; '))"
        # the record: CommitMiB is the private memory of the server at Ready (section 7 of the brief: within 0.4 GB of
        # the commit memory that the load took), kept beside the settings of the model and read back from settings.json
        & $applyG; $script:modelSettings = @{}
        $script:runner = & $mkG
        $script:runner.P | Add-Member -NotePropertyName PrivateMemorySize64 -NotePropertyValue ([long]27853 * 1MB + 5)
        $script:runner.P | Add-Member -MemberType ScriptMethod -Name Refresh -Value { }
        # with its load mode (the box at mmap here)
        $ui['T_LoadMode'].SelectedIndex = 2
        $script:startSnapshot = Get-StartSnapshot; Save-StartSnapshot
        $mSeen.Record = [string]$script:modelSettings[$gModel].CommitByMode
        $mBack = Read-ModelSettings ((Get-SettingsJson | ConvertFrom-Json).PerModel)
        $mSeen.RoundTrip = "$($mBack[$gModel].CommitByMode) | $($mBack[$gModel].Ctx)"
        # a reading that fails keeps the number of before and its mode, also when this start has another mode
        $ui['T_LoadMode'].SelectedIndex = 1
        $script:runner.P.PrivateMemorySize64 = 0
        $script:startSnapshot = Get-StartSnapshot; Save-StartSnapshot
        $mSeen.Kept = [string]$script:modelSettings[$gModel].CommitByMode
        # an alias named "--load-mode=mmap": the load has the default mode, and its reading is saved with it
        $script:runner.P.PrivateMemorySize64 = [long]30000 * 1MB; $ui.ExtraBox.Text = '--alias --load-mode=mmap'
        $script:startSnapshot = Get-StartSnapshot; Save-StartSnapshot
        $mSeen.AliasSaved = [string]$script:modelSettings[$gModel].CommitByMode
        $ui.ExtraBox.Text = ''
        # one number for each load mode: a Ready sets the number of its mode and leaves the others
        $ui['T_LoadMode'].SelectedIndex = 1; $script:runner.P.PrivateMemorySize64 = [long]26624 * 1MB
        $script:startSnapshot = Get-StartSnapshot; Save-StartSnapshot
        $ui['T_LoadMode'].SelectedIndex = 2; $script:runner.P.PrivateMemorySize64 = [long]11878 * 1MB
        $script:startSnapshot = Get-StartSnapshot; Save-StartSnapshot
        $mSeen.EachMode = [string]$script:modelSettings[$gModel].CommitByMode
        $mJson = (Get-SettingsJson | ConvertFrom-Json).PerModel.$gModel
        $mSeen.Shape = (@($mJson.PSObject.Properties.Name | Where-Object { $_ -like 'Commit*' -or $_ -like 'TestGpu*' } | Sort-Object) -join ' ') + ' = ' + $mJson.CommitByMode
        $mSeen.EachRoundTrip = [string](Read-ModelSettings ((Get-SettingsJson | ConvertFrom-Json).PerModel))[$gModel].CommitByMode
        $ui['T_LoadMode'].SelectedIndex = 0
        # a value that is not a number is not kept; the settings of the model are
        $mBad = Read-ModelSettings ([pscustomobject]@{ $gModel = [pscustomobject]@{ Ctx = '4096'; CommitMiB = '12 GB'; TestGpuMiB = '-3'; CommitMode = 'fast' } })
        $mSeen.Bad = "[$($mBad[$gModel].CommitByMode)] [$($mBad[$gModel].TestGpuMiB)] $($mBad[$gModel].Ctx) | old names: $(@($mBad[$gModel].PSObject.Properties.Name) -contains 'CommitMiB') $(@($mBad[$gModel].PSObject.Properties.Name) -contains 'CommitMode')"
        # settings.json of 2026-12-10 (CommitMiB with CommitMode): the number of that mode
        $mSeen.ModeWord = [string](Read-ModelSettings ([pscustomobject]@{ $gModel = [pscustomobject]@{ Ctx = '4096'; CommitMiB = '11878'; CommitMode = 'mmap+mlock' } }))[$gModel].CommitByMode
        # settings.json of before (a number with no mode): it matches no start
        $mSeen.NoMode = '[' + [string](Read-ModelSettings ([pscustomobject]@{ $gModel = [pscustomobject]@{ Ctx = '4096'; CommitMiB = '27853' } }))[$gModel].CommitByMode + ']'
        # the shape of now: a pair whose mode is not a known word, or whose number is not digits over 0, is dropped
        $mSeen.Pairs = [string](Read-ModelSettings ([pscustomobject]@{ $gModel = [pscustomobject]@{ Ctx = '4096'; CommitByMode = 'mmap=11878;fast=100;none=26624;dio=12 GB;mlock=0;=5;default;MMAP=3' } }))[$gModel].CommitByMode
        # only the memory differs: no offer; Use puts it into no box
        $script:modelSettings[$gModel].CommitByMode = 'none=99999'
        Update-ModelSettingsOffer; $mSeen.Offer = [string]$ui.ModelSetPanel.Visibility
        Use-ModelSettings
        $mSeen.Use = [bool](@($ui.CtxBox.Text, $ui.NglBox.Text, $ui.MoeBox.Text, $ui.ThreadsBox.Text, [string]$ui['T_UBatch'].Text) -contains '99999')
        # Part F (plan claim 5, LC-5.1 to 5.3): each starter writes the record of its start, in memory only; the button
        # copies it after the masks. A made-up key is in the arguments of Start and in an error line of the Setup test.
        $script:gOn = @{}; [System.IO.File]::WriteAllBytes($gModel, [byte[]](1, 2, 3)); Update-Models; $script:modelSettings = @{}
        $script:built = [pscustomobject]@{ Version = '13039'; Build = '13039'; Commit = 'e07f2c6cb' }
        ${function:Get-MemoryFacts} = { $f = [MemoryFacts]::new(); $f.GpuFreeMiB = 10146; $f.GpuTotalMiB = 12227; $f.GpuCount = 1; $f.CommitFreeMiB = 1946; $f.CommitLimitMiB = 127386; $f.RamFreeMiB = 30720; $f.RamTotalMiB = 97587; $f }
        ${function:Confirm-User} = { param([string]$text, [string]$title) $true }
        ${function:Get-ServerArgs} = { param([switch]$NoExtra) [string[]]@('-m', $gModel, '--api-key', 'made-up-gate-key-4417', '-c', '4096', '--port', '8131') }
        $script:gCopied = ''; $script:setClipboard = { param([string]$text) $script:gCopied = $text }
        $fCopy = { $script:gCopied = ''; $ui.CopyStartBtn.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent)); ([string]$script:gCopied).Replace($gDir, '<dir>') -replace 'after \d+(\.\d+)? s', 'after N s' -replace 'last start: [0-9-]+ [0-9:]+ UTC', 'last start: <time> UTC' }
        # no start yet: the button says so and copies nothing
        $script:lastLaunch = $null; $l0 = $script:logLines.Count
        $fSeen.None = "[$(& $fCopy)] $(@($script:logLines | Select-Object -Skip $l0) -join ' / ')"
        # Start: the server ends while it loads
        $script:runner = & $mkG; $script:testRunner = & $mkG; & $applyG
        Start-Server
        $script:runner.ExitCode = 1; $script:runner.Running = $false
        foreach ($l in '0.00.500.000 I llama_params_fit_impl:   - CUDA0 (NVIDIA GeForce RTX 4070):  41 layers (33 overflowing),   7832 MiB used,   3202 MiB free', '0.00.968.863 E ggml_backend_cuda_buffer_type_alloc_buffer: allocating 8469.32 MiB on device 0: cudaMalloc failed: out of memory', '0.01.000.000 E srv  load_model: a later line near made-up-gate-key-4417') { $script:runner.Lines.Enqueue($l) }
        Update-Status
        $fSeen.Start = & $fCopy
        $fSeen.Kept = [string]$script:lastLaunch.Result
        # the Setup test: its first error line holds the key
        if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        $script:testRunner = & $mkG; & $applyG
        Start-SetupTest
        $script:testRunner.ExitCode = 1; $script:testRunner.Running = $false
        $script:testRunner.Lines.Enqueue('0.00.100.000 E srv  load_model: a new failure near made-up-gate-key-4417')
        Update-SetupTest
        $fSeen.Setup = & $fCopy
        # a Setup test whose load takes more than 15 minutes was not stopped by the user
        $script:testRunner = & $mkG; & $applyG
        Start-SetupTest
        $script:test.Started = (Get-Date).AddSeconds(-901)
        Update-SetupTest
        $fSeen.SetupLate = & $fCopy
        # lead remark 1: a Start that ends early after the question ("start anyway") leaves no question for the record
        # of the next start, here a Setup test, which asks none
        if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        $script:runner = & $mkG; $script:runner | Add-Member -Force -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) throw 'a stand-in: the program did not start' }
        & $applyG
        try { Start-Server } catch { }
        if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        $script:testRunner = & $mkG; & $applyG
        Start-SetupTest
        $fSeen.AfterThrow = & $fCopy
        # lead remark 2: the lines that come after the process ended are lines of the load too
        $fLate = { $this.Lines.Enqueue('0.00.500.000 I llama_params_fit_impl:   - CUDA0 (NVIDIA GeForce RTX 4070):  41 layers (33 overflowing),   7832 MiB used,   3202 MiB free')
            $this.Lines.Enqueue('0.00.600.000 W llama_params_fit: failed to fit params to free device memory: n_gpu_layers already set by user') }
        $script:testRunner.ExitCode = 1; $script:testRunner.Running = $false
        $script:testRunner | Add-Member -Force -MemberType ScriptMethod -Name WaitOutput -Value $fLate
        Update-SetupTest
        $fSeen.SetupLateLines = & $fCopy
        # the speed test: load 1 ends, load 2 is stopped by the user. The boxes of the layers are not auto and 0, so a
        # second load (the values of the boxes) comes after a fitted load that ends (SpeedPlan).
        $script:testRunner = & $mkG; & $applyG
        $fKeepNgl = $ui.NglBox.Text; $fKeepMoe = $ui.MoeBox.Text; $ui.NglBox.Text = '99'; $ui.MoeBox.Text = '0'
        Start-SpeedTest
        $ui.NglBox.Text = $fKeepNgl; $ui.MoeBox.Text = $fKeepMoe
        $fRec1 = $script:lastLaunch
        $script:testRunner.ExitCode = 3; $script:testRunner.Running = $false
        $script:testRunner | Add-Member -Force -MemberType ScriptMethod -Name WaitOutput -Value $fLate
        Update-SpeedTest
        Stop-SpeedTest
        $fSeen.Speed = & $fCopy
        $fLast = $script:lastLaunch; $script:lastLaunch = $fRec1; $fSeen.SpeedLoad1 = & $fCopy; $script:lastLaunch = $fLast
        # in memory only (LC-5.3): settings.json holds no part of it
        $fSeen.Settings = [bool]((Get-SettingsJson) -match 'made-up-gate-key|last start|lastLaunch')
        # Ready needs a server that answers, so the check reads where each starter writes it: after the record of the
        # model (Start), and after the answer of /health (the two tests)
        $fSeen.Ready = '{0} {1} {2}' -f [bool](${function:Update-Status}.ToString() -match "Save-StartSnapshot \}\s+if \(-not \`$script:external\) \{ Set-LaunchResult 'Start' 'ready' \}"),
            [bool](${function:Update-SetupTest}.ToString() -match "if \(\`$h -ne 'ready'\) \{[^\n]*\}\s+Set-LaunchResult 'SetupTest' 'ready'"),
            [bool](${function:Update-SpeedTest}.ToString() -match "-ne 'ready'\) \{ Show-SpeedTable[^\n]*\}\s+Set-LaunchResult 'SpeedTest' 'ready'")
    } catch { $gErr = "$_ at $($_.InvocationInfo.ScriptLineNumber)" } finally {
        foreach ($n in $keepG.Fn.Keys) { Set-Item "function:$n" $keepG.Fn[$n] }
        $env:LLAMA_ARG_LOAD_MODE = $keepG.LoadModeEnv
        $script:runner = $keepG.Runner; $script:testRunner = $keepG.TestRunner; $script:loadProg = $keepG.Load; $script:ServerExe = $keepG.Exe; $script:speedTest = $keepG.Speed; $script:test = $keepG.Test; $script:dl = $keepG.Dl; $script:upd = $keepG.Upd
        $script:setupBusy = $keepG.Busy; $ui.PortBox.Text = $keepG.Port; $ui.ExtraBox.Text = $keepG.Extra; $ui['T_UBatch'].Text = $keepG.Ub; $ui.KeyChk.IsChecked = $keepG.Key; $ui.CtxBox.Text = $keepG.Ctx; $ui.VisionChk.IsChecked = $keepG.Vision
        $ui.SetupText.Text = $keepG.SetupText; $ui.SpeedTestText.Text = $keepG.SpeedText; $script:activePort = $keepG.Active; $script:external = $keepG.External; $script:testRows = $keepG.Rows; $script:testCts = $keepG.Cts; $script:speedBest = $keepG.SpBest; $script:speedFor = $keepG.SpFor
        $script:secretValues = $keepG.Secrets; $script:keyRequired = $keepG.KeyReq; $script:startKey = $keepG.StartKey
        if ($keepProbeG) { $script:startProbe = $keepProbeG }
        $script:built = $keepG.Built; $script:lastLaunch = $keepG.Last; $script:setClipboard = $keepG.Clip; $script:loadLog = $keepG.Log; $script:startFacts = $keepG.StartFacts
        $script:modelSettings = $keepG.ModelSet; $script:startSnapshot = $keepG.Snap; $ui['T_LoadMode'].SelectedIndex = $keepG.LoadMode; Update-ModelSettingsOffer
        if ($script:state -ne $keepG.State) { Set-State $keepG.State $keepG.State }
        $script:ModelsDir = $keepG.Dir; Update-Models
        Remove-Item -LiteralPath $gDir -Recurse -Force -ErrorAction Ignore
    }
    # the texts with no temp folder and no user folder in them (the repository is public)
    # the number of the sets of the speed test depends on the computer: the check is not about it
    foreach ($k in @($gSeen.Keys)) { $gSeen[$k] = ([string]$gSeen[$k]).Replace($gDir, '<dir>').Replace($keyFile, '<key file>') -replace 'Load 1 of (at most )?\d+\.\.\.', 'Load 1 of N...' }
    foreach ($k in @($mSeen.Keys)) { $mSeen[$k] = [string]$mSeen[$k] -replace 'Load 1 of (at most )?\d+\.\.\.', 'Load 1 of N...' }
    $gRun = 'Not started: the last build failed and the old programs could not be put back. Press Build again on the Update tab.'
    $gDamaged = 'The llama-server.exe of this computer is damaged: its headers are cut off. Build again on the Update tab, or download the programs again on the Setup page.'
    $gGone = 'Not started: the model file is not on the disk:'; $gPart = 'Not started: a part of the model is not on the disk:'; $gAgain = 'Forge read the models folder again. Select a model.'
    $gPicGone = 'Not started: the picture file is not on the disk:'; $gPicAgain = 'Forge read the models folder again. Put the file back, or turn Images off.'
    $gWant = [ordered]@{
        'Start speed test' = 'Not started: the speed test of the Performance page runs its own server now. Wait until it is complete, or cancel it. | Stopped | starts 0'
        'Start setup test' = 'Not started: the Setup test runs its own server now. Wait until the test is complete, or cancel it on the Setup page. | Stopped | starts 0'
        'Start download' = 'Not started: Setup replaces the server programs now. Wait until that download is complete. | Stopped | starts 0'
        'Start work' = 'Not started: an update or a build runs. See the Update tab. | Stopped | starts 0'
        'Start restore' = "$gRun | Stopped | starts 0"
        'Start port' = 'Not started: the port must be a whole number from 1 to 65535. | Not started: port not valid | starts 0'
        'Start exe' = 'llama-server.exe not found: <dir>\none\llama-server.exe. See the Update tab. | Stopped | starts 0'
        'Start damaged' = "Not started: <dir>\llama-server.exe is not a whole program file. $gDamaged | Not started: program damaged | starts 0"
        'Start key in options' = 'Not started: the extra options hold a key or token (--api-key, --hf-token). / Put the key in a text file and use --api-key-file <file>. For a Hugging Face token, set HF_TOKEN in Windows. | Not started: key in options | starts 0'
        'Start setting' = 'Not started: Physical batch size: use a whole number from 1 to 1000000. / Correct the value in Performance settings, or make the field empty. | Not started: a setting is not valid | starts 0'
        'Start no key' = 'Not started: an API key is required, and <key file> holds no usable key. Press New key to replace the file. | Not started: no API key | starts 0'
        'Start key problem' = 'Not started: The key file has a line that is not usable. Use a key of normal characters. | Not started: key not usable | starts 0'
        'Start no model' = 'No model found in <dir> | Stopped | starts 0'
        'Start port in use' = 'A llama-server already runs on port 8131. | Stopped | starts 0'
        'Start (none)' = '(launched), error lines kept: 0 | Loading model... | starts 1'
        'SetupTest work' = 'Another task runs now. Try again when it is complete. | starts 0'
        'SetupTest restore' = "$gRun | starts 0"
        'SetupTest running' = 'Stop the server first. The test loads the model a second time, and the memory is not sufficient for two. | starts 0'
        'SetupTest exe' = 'There is no llama-server.exe to test. | starts 0'
        'SetupTest damaged' = "$gDamaged | starts 0"
        'SetupTest no model' = 'Select a model in the box at the top first. | starts 0'
        'SetupTest (none)' = 'The test loads the model... | starts 1'
        'SpeedTest work' = 'Another task runs now. Try again when it is complete. | starts 0'
        'SpeedTest restore' = "$gRun | starts 0"
        'SpeedTest running' = 'Stop the server first: the test loads the model, and the memory is not sufficient for two. | starts 0'
        'SpeedTest exe' = 'There is no llama-server.exe to test. | starts 0'
        'SpeedTest damaged' = "$gDamaged | starts 0"
        'SpeedTest no model' = 'Select a model in the box at the top first. | starts 0'
        'SpeedTest context' = 'Set the context size on this page first: the test loads at that size. | starts 0'
        'SpeedTest setting' = 'Correct the Performance settings first, as for Start: Physical batch size: use a whole number from 1 to 1000000. | starts 0'
        'SpeedTest (none)' = 'Load 1 of N... | starts 1'
        # LC-3.2 (Part C): a file of the start that is gone is refused with its path, for each starter, and the box
        # shows the models folder as it is now. The Setup test does not load the picture file.
        'Start file gone' = "$gGone <dir>\Gate-Q4.gguf / $gAgain | Not started: file not found | starts 0 | in the box: False"
        'SetupTest file gone' = "$gGone <dir>\Gate-Q4.gguf $gAgain | starts 0 | in the box: False"
        'SpeedTest file gone' = "$gGone <dir>\Gate-Q4.gguf $gAgain | starts 0 | in the box: False"
        'Start part gone' = "$gPart <dir>\Big-Q4-00002-of-00002.gguf / $gAgain | Not started: file not found | starts 0 | in the box: True"
        'SetupTest part gone' = "$gPart <dir>\Big-Q4-00002-of-00002.gguf $gAgain | starts 0 | in the box: True"
        'SpeedTest part gone' = "$gPart <dir>\Big-Q4-00002-of-00002.gguf $gAgain | starts 0 | in the box: True"
        'Start picture gone' = "$gPicGone <dir>\mmproj-Gate-f16.gguf / $gPicAgain | Not started: file not found | starts 0 | in the box: False"
        'SpeedTest picture gone' = "$gPicGone <dir>\mmproj-Gate-f16.gguf $gPicAgain | starts 0 | in the box: False"
    }
    $gBad = @(foreach ($k in $gWant.Keys) { if ([string]$gSeen[$k] -cne [string]$gWant[$k]) { "$k [$($gSeen[$k])], want [$($gWant[$k])]" } })
    if ($gSeen.Count -ne $gWant.Count) { $gBad += "recorded $($gSeen.Count) cases, want $($gWant.Count)" }
    Assert-Check (-not $gErr -and $gBad.Count -eq 0) "each starter refuses with the texts of today, in their order, and starts no server then (differs: $(if ($gBad.Count) { $gBad -join ' ; ' } else { 'none' })$(if ($gErr) { " | error: $gErr" }))"
    $mAsk = 'Windows has 1.9 GB of commit memory free. The last load of this model with the default load mode took 27.2 GB. The largest programs: vmmemWSL 62.0 GB, sqlservr 28.2 GB.'
    $mAskM = 'Windows has 1.9 GB of commit memory free. The last load of this model with load mode mmap took 27.2 GB. The largest programs: vmmemWSL 62.0 GB, sqlservr 28.2 GB.'
    $mTop = 'The largest programs: vmmemWSL 62.0 GB, sqlservr 28.2 GB.'; $mFixM = 'Stop a program that holds memory, or make the page file larger.'
    $mFix = 'Stop a program that holds memory, make the page file larger, or set Load mode to mmap (it needs less commit memory, but reads a prompt at less than half the speed).'
    # in the default mode the remedy does not promise the gain of mmap (a note of the lead on 6c540e9)
    $mFixD = 'Stop a program that holds memory, or make the page file larger. Load mode mmap needs less commit memory, but the default load mode is most often mmap already.'
    $wD = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with the default load mode took 27.2 GB. $mTop $mFixD Start anyway? | starts 1 | record mode: default"
    $wM = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with load mode mmap took 27.2 GB. $mTop $mFixM Start anyway? | starts 1 | record mode: mmap"
    $mNo = 'Not started: the commit memory of Windows is low.'
    $mFloor = 'Windows has 1.9 GB of commit memory free. No load of this model is known; under 4.0 GB a load is likely to fail. The largest programs: vmmemWSL 62.0 GB, sqlservr 28.2 GB.'
    $mWant = [ordered]@{
        'Start record, short, No' = "asked 1: $mAsk $mFixD Start anyway? | starts 0 | $mNo"
        'SpeedTest record, short, No' = "asked 1: $mAsk $mFixD Start anyway? | starts 0 | $mNo"
        'Start record, short, Yes' = "asked 1: $mAsk $mFixD Start anyway? | starts 1 | Forge: $mAsk $mFixD"
        'SpeedTest record, short, Yes' = "asked 1: $mAsk $mFixD Start anyway? | starts 1 | Load 1 of N..."
        'Start record, enough' = 'asked 0:  | starts 1 | '
        'SpeedTest record, enough' = 'asked 0:  | starts 1 | Load 1 of N...'
        'Start no record, short' = "asked 1: $mFloor $mFixD Start anyway? | starts 0 | $mNo"
        'SpeedTest no record, short' = "asked 1: $mFloor $mFixD Start anyway? | starts 0 | $mNo"
        'Start no record, enough' = 'asked 0:  | starts 1 | '
        'SpeedTest no record, enough' = 'asked 0:  | starts 1 | Load 1 of N...'
        'Start mmap, short' = "asked 1: $mAskM Stop a program that holds memory, or make the page file larger. Start anyway? | starts 0 | $mNo"
        'SpeedTest mmap, short' = "asked 1: $mAskM Stop a program that holds memory, or make the page file larger. Start anyway? | starts 0 | $mNo"
        'mode: extra wins' = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with load mode mmap took 27.2 GB. $mTop $mFixM Start anyway? | starts 1 | record mode: mmap"
        'mode: speed, extra wins' = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with load mode mmap took 27.2 GB. $mTop $mFixM Start anyway? | starts 1 | load mode: mmap"
        'mode: speed, the last of the extra' = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with load mode mmap took 27.2 GB. $mTop $mFixM Start anyway? | starts 1 | load mode: mmap"
        'mode: speed, the box' = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with load mode none took 27.2 GB. $mTop $mFix Start anyway? | starts 1 | load mode: none"
        'mode: speed, alias' = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with the default load mode took 27.2 GB. $mTop $mFixD Start anyway? | starts 1 | load mode: -"
        'mode: other mode' = 'asked 0:  | starts 1 | record mode: mmap'
        'mode: other mode, short' = "asked 1: Windows has 1.9 GB of commit memory free. No load of this model with load mode mmap is known; under 4.0 GB a load is likely to fail. $mTop $mFixM Start anyway? | starts 1 | record mode: mmap"
        'mode: record of before' = 'asked 0:  | starts 1 | record mode: default'
        'mode: alias =' = $wD
        'mode: alias =, then options' = $wD
        'mode: value not a mode' = $wD
        'mode: upper case' = $wD
        'mode: auto' = $wD
        'mode: after a value' = $wM
        'mode: short, after a value' = $wM
        'mode: alias, then the option' = $wM
        'mode: the option, then an alias' = $wM
        'mode: alias, then other options' = $wD
        'mode: each mode, back to none' = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with load mode none took 26.0 GB. $mTop $mFix Start anyway? | starts 1 | record mode: none"
        'mode: each mode, mmap' = 'asked 0:  | starts 1 | record mode: mmap'
        'mode: each mode, only others' = "asked 1: Windows has 1.9 GB of commit memory free. No load of this model with load mode mmap is known; under 4.0 GB a load is likely to fail. $mTop $mFixM Start anyway? | starts 1 | record mode: mmap"
        'mode: env' = $wM
        'mode: env, alias' = $wM
        'mode: env auto' = $wD
        'mode: env, the box wins' = 'asked 0:  | starts 1 | record mode: none'
        'mode: env, the extra options win' = 'asked 0:  | starts 1 | record mode: none'
        'mode: env, speed test' = "asked 1: Windows has 20.0 GB of commit memory free. The last load of this model with the default load mode took 27.2 GB. $mTop $mFixD Start anyway? | starts 1 | load mode: -"
        Record = 'mmap=27853'; RoundTrip = 'mmap=27853 | 4096'; Kept = 'mmap=27853'; AliasSaved = 'default=30000;mmap=27853'
        EachMode = 'default=30000;none=26624;mmap=11878'; Shape = 'CommitByMode TestGpuMiB = default=30000;none=26624;mmap=11878'; EachRoundTrip = 'default=30000;none=26624;mmap=11878'
        Bad = '[] [] 4096 | old names: False False'; ModeWord = 'mmap+mlock=11878'; NoMode = '[]'; Pairs = 'none=26624;mmap=11878'; Offer = 'Collapsed'; Use = 'False'
    }
    $mBadList = @(foreach ($k in $mWant.Keys) { if ([string]$mSeen[$k] -cne [string]$mWant[$k]) { "$k [$($mSeen[$k])], want [$($mWant[$k])]" } })
    Assert-Check (-not $gErr -and $mBadList.Count -eq 0) "the commit memory asks one question, last, and refuses nothing by itself; the record of a load keeps its commit memory beside the settings of the model (differs: $(if ($mBadList.Count) { $mBadList -join ' ; ' } else { 'none' })$(if ($gErr) { " | error: $gErr" }))"
    # each text holds these lines (the time and the seconds vary), and no key
    $fNeed = [ordered]@{
        None = @('[] There is no start to copy yet.')
        Start = @('Forge, last start: <time> UTC (Server page)', 'llama.cpp build 13039', 'arguments: "<dir>\llama-server.exe" -m <dir>\Gate-Q4.gguf --api-key *** -c 4096 --port 8131',
            'before: GPU 9.9 GB of 11.9 GB free, commit 1.9 GB of 124.4 GB free, RAM 30.0 GB of 95.3 GB free',
            'question: Windows has 1.9 GB of commit memory free. No load of this model is known; under 4.0 GB a load is likely to fail.', '(answer: start anyway)',
            'result: exited with code 1 after N s', 'cause: Likely cause: Windows had too little commit memory left.', 'first error: 0.00.968.863 E ggml_backend_cuda_buffer_type_alloc_buffer: allocating 8469.32 MiB on device 0: cudaMalloc failed: out of memory',
            'placement: CUDA0 (NVIDIA GeForce RTX 4070): 41 layers (33 overflowing), 7832 MiB used, 3202 MiB free')
        Setup = @('Forge, last start: <time> UTC (Setup test)', 'result: exited with code 1 after N s', 'cause: 0.00.100.000 E srv  load_model: a new failure near ***')
        SetupLate = @('Forge, last start: <time> UTC (Setup test)', 'result: did not load in 15 minutes')
        Speed = @('Forge, last start: <time> UTC (speed test, load 2 of ', 'result: stopped by the user after N s', 'question: Windows has 1.9 GB of commit memory free.')
        SpeedLoad1 = @('(speed test, load 1 of ', 'result: exited with code 3', 'question: Windows has 1.9 GB of commit memory free.', 'placement: CUDA0 (NVIDIA GeForce RTX 4070): 41 layers (33 overflowing), 7832 MiB used, 3202 MiB free', 'fit refused: n_gpu_layers already set by user')
        AfterThrow = @('Forge, last start: <time> UTC (Setup test)')
        SetupLateLines = @('result: exited with code 1', 'placement: CUDA0 (NVIDIA GeForce RTX 4070): 41 layers (33 overflowing), 7832 MiB used, 3202 MiB free', 'fit refused: n_gpu_layers already set by user')
    }
    $fBad = @(foreach ($k in $fNeed.Keys) { foreach ($n in $fNeed[$k]) { if (-not ([string]$fSeen[$k]).Contains($n)) { "$k lacks [$n]" } }; if ([string]$fSeen[$k] -match 'made-up-gate-key-4417') { "$k holds the key" } })
    if ($fSeen.Kept -cne 'exited') { $fBad += "the result of Start: [$($fSeen.Kept)]" }
    if (([string]$fSeen.AfterThrow).Contains('question:')) { $fBad += 'the Setup test after a Start that ended early holds the question of that Start' }
    if ($fSeen.Settings -ne $false) { $fBad += 'settings.json holds a part of the record' }
    if ($fSeen.Ready -cne 'True True True') { $fBad += "the result ready is written by: [$($fSeen.Ready)]" }
    foreach ($k in 'Start', 'Setup', 'SetupLate', 'AfterThrow', 'SetupLateLines', 'Speed', 'SpeedLoad1') { "copied ($k): $(([string]$fSeen[$k]) -replace "`r?`n", ' | ')" }
    Assert-Check (-not $gErr -and $fBad.Count -eq 0) "each starter writes the record of its start in memory, and Copy the last start copies it with no key (missing: $(if ($fBad.Count) { $fBad -join ' ; ' } else { 'none' })$(if ($gErr) { " | error: $gErr" }))"
    # Part E (plan claim 4, LC-4.1 to 4.3): the model box follows the models folder. The self test shows no window, so
    # the Activated event does not fire: the check calls the script block that the event calls, and reads the line
    # that adds it. A stand-in counts the reads of the folder.
    $eDir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-sync-test-' + [guid]::NewGuid().ToString('N'))
    $keepE = [pscustomobject]@{ Dir = $script:ModelsDir; State = $script:state; Speed = $script:speedTest; Dl = $script:dl; Scanned = $script:modelsScanned; Sig = $script:modelsSignature; SigFn = ${function:Get-ModelsSignature}; GetModels = ${function:Get-Models} }
    $eSeen = [ordered]@{}; $eErr = ''
    try {
        New-Item -ItemType Directory -Path $eDir | Out-Null
        foreach ($n in 'Alpha-Q4.gguf', 'Beta-Q4.gguf') { [System.IO.File]::WriteAllBytes((Join-Path $eDir $n), [byte[]](1, 2, 3)) }
        if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        $script:ModelsDir = $eDir; Update-Models
        $script:modelsSignature = Get-ModelsSignature $eDir
        $script:eScans = 0; $script:eSigReal = ${function:Get-ModelsSignature}
        ${function:Get-ModelsSignature} = { param([string]$dir) $script:eScans++; & $script:eSigReal $dir }
        $eBox = { (@($ui.ModelBox.Items | ForEach-Object { $_.Name }) -join ',') + ' | ' + [string]$ui.ModelBox.SelectedItem.Name }
        $eLog = { param($from) (@($script:logLines | Select-Object -Skip $from) -join ' / ').Replace($eDir, '<dir>') }
        $eSel = { param($name) for ($i = 0; $i -lt $ui.ModelBox.Items.Count; $i++) { if ($ui.ModelBox.Items[$i].Name -eq $name) { $ui.ModelBox.SelectedIndex = $i } } }
        & $eSel 'Beta-Q4'
        # LC-4.1: a file added shows after the window gets the focus
        $script:modelsScanned = [datetime]::MinValue
        [System.IO.File]::WriteAllBytes((Join-Path $eDir 'Gamma-Q4.gguf'), [byte[]](1, 2, 3))
        $l0 = $script:logLines.Count; & $script:onActivated
        $eSeen.Added = "$(& $eBox) | scans $($script:eScans) | log: $(& $eLog $l0)"
        # LC-4.3: one read in 5 seconds at most
        [System.IO.File]::WriteAllBytes((Join-Path $eDir 'Delta-Q4.gguf'), [byte[]](1, 2, 3))
        & $script:onActivated
        $eSeen.Soon = "$(& $eBox) | scans $($script:eScans)"
        # LC-4.2: the selected model is gone: the log names it and the model that the box shows now
        $script:modelsScanned = (Get-Date).AddSeconds(-6)
        Remove-Item -LiteralPath (Join-Path $eDir 'Beta-Q4.gguf') -Force
        $l0 = $script:logLines.Count; & $script:onActivated
        $eSeen.Gone = "$(& $eBox) | scans $($script:eScans) | log: $(& $eLog $l0)"
        # a read by another way (a download that ends, the gate) keeps what it saw too: a model that came so and is then
        # deleted while it is selected goes from the box
        [System.IO.File]::WriteAllBytes((Join-Path $eDir 'Eps-Q4.gguf'), [byte[]](1, 2, 3)); Update-Models; & $eSel 'Eps-Q4'
        Remove-Item -LiteralPath (Join-Path $eDir 'Eps-Q4.gguf') -Force
        $script:modelsScanned = (Get-Date).AddSeconds(-6)
        $l0 = $script:logLines.Count; & $script:onActivated
        $eSeen.OtherRead = "$(& $eBox) | log: $(& $eLog $l0)"
        # a read that fails keeps the box as it was, and the next focus reads again
        ${function:Get-Models} = { param([string]$dir) throw 'a stand-in: the folder cannot be read' }
        [System.IO.File]::WriteAllBytes((Join-Path $eDir 'Zeta-Q4.gguf'), [byte[]](1, 2, 3))
        $script:modelsScanned = (Get-Date).AddSeconds(-6); & $script:onActivated
        $eSeen.ReadFails = & $eBox
        ${function:Get-Models} = $keepE.GetModels
        $script:modelsScanned = (Get-Date).AddSeconds(-6); & $script:onActivated
        $eSeen.ReadAgain = & $eBox
        # a read of another folder that fails empties the box: no model of the old folder stays there to start
        ${function:Get-Models} = { param([string]$dir) throw 'a stand-in: the folder cannot be read' }
        $script:ModelsDir = Join-Path $eDir 'other'
        try { Update-Models } catch { }
        $eSeen.OtherFolderFails = & $eBox
        # the new folder can be read later: the next focus fills the box
        $eOther = Join-Path $eDir 'other'; New-Item -ItemType Directory -Path $eOther | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $eOther 'Other-Q4.gguf'), [byte[]](1, 2, 3))
        ${function:Get-Models} = $keepE.GetModels
        $script:modelsScanned = (Get-Date).AddSeconds(-6); & $script:onActivated
        $eSeen.OtherFolderLater = & $eBox
        Remove-Item -LiteralPath $eOther -Recurse -Force
        $script:ModelsDir = $eDir; Update-Models
        # LC-4.3: no read while a server loads or runs, or other work runs (the Connect card keeps the model that runs)
        foreach ($st in 'Loading', 'Ready', 'speed test', 'download') {
            $script:modelsScanned = [datetime]::MinValue
            if ($st -in 'Loading', 'Ready') { Set-State $st $st } elseif ($st -eq 'speed test') { $script:speedTest = [pscustomobject]@{ StandIn = $true } } else { $script:dl = [pscustomobject]@{ Backend = 'model' } }
            [System.IO.File]::WriteAllBytes((Join-Path $eDir "New-$($st -replace ' ', '')-Q4.gguf"), [byte[]](1, 2, 3))
            $n0 = $script:eScans; & $script:onActivated
            $eSeen[$st] = "scans $($script:eScans - $n0) | shows the new file: $([bool]@($ui.ModelBox.Items | Where-Object { $_.Name -like 'New-*' }).Count)"
            Remove-Item -LiteralPath (Join-Path $eDir "New-$($st -replace ' ', '')-Q4.gguf") -Force
            $script:speedTest = $null; $script:dl = $null; if ($script:state -ne 'Stopped') { Set-State 'Stopped' 'Stopped' }
        }
        # LC-4.2 for Rescan
        & $eSel 'Gamma-Q4'
        Remove-Item -LiteralPath (Join-Path $eDir 'Gamma-Q4.gguf') -Force
        $l0 = $script:logLines.Count
        $ui.RescanBtn.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        $eSeen.Rescan = "$(& $eBox) | log: $(& $eLog $l0)"
        # a Rescan with the selected model there says nothing
        $l0 = $script:logLines.Count
        $ui.RescanBtn.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent))
        $eSeen.Quiet = "log: $(& $eLog $l0)"
        $eSeen.Event = [bool]((Get-Content -LiteralPath $PSCommandPath -Raw) -cmatch '(?m)^\$win\.Add_Activated\(\$script:onActivated\)\r?$')
    } catch { $eErr = "$_ at $($_.InvocationInfo.ScriptLineNumber)" } finally {
        if ($keepE.SigFn) { Set-Item function:Get-ModelsSignature $keepE.SigFn }
        ${function:Get-Models} = $keepE.GetModels
        $script:speedTest = $keepE.Speed; $script:dl = $keepE.Dl; $script:modelsScanned = $keepE.Scanned; $script:modelsSignature = $keepE.Sig
        if ($script:state -ne $keepE.State) { Set-State $keepE.State $keepE.State }
        $script:ModelsDir = $keepE.Dir; Update-Models
        Remove-Item -LiteralPath $eDir -Recurse -Force -ErrorAction Ignore
    }
    $eWant = [ordered]@{
        Added = 'Alpha-Q4,Beta-Q4,Gamma-Q4 | Beta-Q4 | scans 1 | log: '
        Soon = 'Alpha-Q4,Beta-Q4,Gamma-Q4 | Beta-Q4 | scans 1'
        Gone = 'Alpha-Q4,Delta-Q4,Gamma-Q4 | Alpha-Q4 | scans 2 | log: The selected model is not in <dir> any more: <dir>\Beta-Q4.gguf / The box shows Alpha-Q4 now.'
        Loading = 'scans 0 | shows the new file: False'; Ready = 'scans 0 | shows the new file: False'; 'speed test' = 'scans 0 | shows the new file: False'; download = 'scans 0 | shows the new file: False'
        OtherRead = 'Alpha-Q4,Delta-Q4,Gamma-Q4 | Alpha-Q4 | log: The selected model is not in <dir> any more: <dir>\Eps-Q4.gguf / The box shows Alpha-Q4 now.'
        ReadFails = 'Alpha-Q4,Delta-Q4,Gamma-Q4 | Alpha-Q4'; ReadAgain = 'Alpha-Q4,Delta-Q4,Gamma-Q4,Zeta-Q4 | Alpha-Q4'; OtherFolderFails = ' | '; OtherFolderLater = 'Other-Q4 | Other-Q4'
        Rescan = 'Alpha-Q4,Delta-Q4,Zeta-Q4 | Alpha-Q4 | log: The selected model is not in <dir> any more: <dir>\Gamma-Q4.gguf / The box shows Alpha-Q4 now.'
        Quiet = 'log: '; Event = 'True'
    }
    $eBad = @(foreach ($k in $eWant.Keys) { if ([string]$eSeen[$k] -cne [string]$eWant[$k]) { "$k [$($eSeen[$k])], want [$($eWant[$k])]" } })
    Assert-Check (-not $eErr -and $eBad.Count -eq 0) "the model box follows the models folder when the window gets the focus, one read in 5 seconds at most and none while a server or other work runs; a selected model that is gone is named in the log (differs: $(if ($eBad.Count) { $eBad -join ' ; ' } else { 'none' })$(if ($eErr) { " | error: $eErr" }))"
    # Plan item 3, AC-3.2: the speed comes from a saved /metrics sample (the two gauges, not the counters). A 0
    # after a time with no work keeps the speed of the last work. /slots is asked only while a request is in work
    # (a request for /slots wakes a sleeping server). A refusal stops the requests until the next start. The bar
    # at the bottom shows the same numbers.
    $keepS = [pscustomobject]@{ Live = $script:live; State = $script:state; External = $script:external; Blocked = $script:speedBlocked; SlotsOff = $script:slotsOff; Gpu = $script:gpuMem; Hidden = $script:hidden }
    $sErr = ''; $sR = @{}
    try {
        $mb = Read-ServerMetrics $sampleMetricsBusy; $sR.Parse = "$($mb.Gen) $($mb.Prompt) $($mb.Busy)"
        $sR.None = $null -eq (Read-ServerMetrics 'not metrics')
        $keepCul = [System.Globalization.CultureInfo]::CurrentCulture
        try { [System.Globalization.CultureInfo]::CurrentCulture = 'de-DE'; $sR.Gb = Format-GpuGb 11673; $sR.Here = '{0:N1}' -f 11.4 } finally { [System.Globalization.CultureInfo]::CurrentCulture = $keepCul }
        $script:external = $false; $script:speedBlocked = $false; $script:slotsOff = $false; $script:gpuMem = @(11673, 12227); $script:hidden = 0
        Set-State 'Ready' 'Ready'
        $script:live = New-LiveNumbers; $script:live.RamUsed = 41.2; $script:live.RamTotal = 95.3
        $sR.AskBusy = Receive-Metrics @('200', $sampleMetricsBusy)
        $sR.AskIdle = Receive-Metrics @('200', $sampleMetricsIdle)
        Show-Live; $sR.Text = $ui.LiveText.Text; $sR.Bar = $ui.SpeedText.Text
        $sR.Ask401 = Receive-Metrics @('401', '{"error":{"code":401,"message":"Invalid API Key","type":"authentication_error"}}')
        $sR.Blocked = $script:speedBlocked
        Show-Live; $sR.Text401 = $ui.LiveText.Text
    } catch { $sErr = "$_" } finally {
        $script:live = $keepS.Live; $script:external = $keepS.External; $script:speedBlocked = $keepS.Blocked; $script:slotsOff = $keepS.SlotsOff; $script:gpuMem = $keepS.Gpu; $script:hidden = $keepS.Hidden
        Set-State $keepS.State $keepS.State
    }
    $sWant = 'Generation 36.2 t/s   Prompt 655.1 t/s   GPU 11.4 / 11.9 GB   RAM 41 / 95 GB'
    $sOk = -not $sErr -and $sR.Parse -ceq '36.2 655.123 1' -and $sR.None -and $sR.AskBusy -eq $true -and $sR.AskIdle -eq $false -and $sR.Text -ceq $sWant -and $sR.Bar -ceq 'Speed: generation 36.2 t/s, prompt 655.1 t/s' -and $sR.Ask401 -eq $false -and $sR.Blocked -eq $true -and $sR.Text401 -match '^Speed: not shown, the server refused the request \(HTTP 401\)\.' -and $sR.Gb -ceq '11.4' -and $sR.Here -ceq '11,4'
    Assert-Check $sOk "the live numbers read the speed from /metrics, keep the speed of the last work, and ask /slots only while a request is in work (read: [$($sR.Parse)], want [36.2 655.123 1] | /slots asked: busy $($sR.AskBusy), idle $($sR.AskIdle) | shown: [$($sR.Text)] | bar: [$($sR.Bar)] | after HTTP 401: asked $($sR.Ask401), stopped $($sR.Blocked) [$($sR.Text401)] | GPU GB with German Windows: [$($sR.Gb)] (the language gives [$($sR.Here)])$(if ($sErr) { " | error: $sErr" }))"
    # Plan item 3, AC-3.3: busy slots and the tokens that they hold come from a saved /slots sample. Idle slots do
    # not count as busy; the fullest busy slot gives the tokens; an older build without those fields shows no
    # number instead of 0; a body that is not /slots gives no slots; after the work, the last numbers stay; a
    # refusal says why.
    $keepT = [pscustomobject]@{ Live = $script:live; SlotsOff = $script:slotsOff }
    $tErr = ''; $tR = @{}
    try {
        $tR.One = Format-SlotsText (Read-ServerSlots $sampleSlotsBusy)
        $tR.Two = Format-SlotsText (Read-ServerSlots $sampleSlots2Busy)
        $tR.Old = Format-SlotsText (Read-ServerSlots $sampleSlotsOld)
        $tR.Bad = $null -eq (Read-ServerSlots 'not json {')
        $script:slotsOff = $false; $script:live = New-LiveNumbers
        Receive-Slots @('200', $sampleSlotsBusy); [void](Receive-Metrics @('200', $sampleMetricsIdle))
        $tR.After = Format-SlotsText $script:live.Slots
        Receive-Slots @('501', '{"error":{"code":501,"message":"This server does not support slots endpoint. Start it with `--slots`","type":"not_supported_error"}}')
        $tR.Off = "$($script:slotsOff) $($script:live.SlotsNote)"
    } catch { $tErr = "$_" } finally { $script:live = $keepT.Live; $script:slotsOff = $keepT.SlotsOff }
    $tOk = -not $tErr -and $tR.One -ceq 'Slots: 1 busy, 3 idle. The busy slot holds 21,904 of 64,768 tokens.' -and $tR.Two -ceq 'Slots: 2 busy, 2 idle. The fullest busy slot holds 40,000 of 64,768 tokens.' -and $tR.Old -ceq 'Slots: 1 busy, 1 idle.' -and $tR.Bad -and $tR.After -ceq 'Slots: all idle. At the last look, a busy slot held 21,904 of 64,768 tokens.' -and $tR.Off -match '^True Slots: not shown, the server answered HTTP 501'
    Assert-Check $tOk "the live numbers read busy slots and their tokens from /slots (one busy: [$($tR.One)] | two busy: [$($tR.Two)] | an older build: [$($tR.Old)] | not /slots: $($tR.Bad) | after the work: [$($tR.After)] | refused: [$($tR.Off)]$(if ($tErr) { " | error: $tErr" }))"
    # Review of item 3 (llama.cpp 7492 to 10518 woke a sleeping server for /metrics, 947fd9bb2): with Unload when
    # idle on such a build, the live numbers ask nothing. The seconds come from the arguments of Start (the last one
    # counts), the build from the server program.
    $keepW = [pscustomobject]@{ Occ = ${function:Open-CheckedConnection}; Runner = $script:runner; Health = ${function:Get-LlamaHealth}; State = $script:state; Active = $script:activePort
        External = $script:external; Tick = $script:tick; Old = $script:statsSleepOld; Blocked = $script:speedBlocked }
    $wErr = ''; $wR = @{}
    try {
        $wR.Secs = '{0} {1} {2} {3}' -f (Get-SleepIdleSeconds @('-m', 'x.gguf', '--sleep-idle-seconds', '600')), (Get-SleepIdleSeconds @('--sleep-idle-seconds=30')), (Get-SleepIdleSeconds @('--sleep-idle-seconds', '600', '--sleep-idle-seconds', '-1')), (Get-SleepIdleSeconds @('-c', '4096'))
        $wR.Builds = (@(7491, 7492, 10518, 10519, 13039) | ForEach-Object { Test-MetricsKeepAwake ([pscustomobject]@{ Build = [string]$_ }) }) -join ' '
        $wR.NoVer = Test-MetricsKeepAwake $null
        $wR.Start = [bool](${function:Start-Server}.ToString() -match '\$script:statsSleepOld = \[bool\]\(\(Get-SleepIdleSeconds \$a\) -and \(Test-MetricsKeepAwake')
        # the monitor with the mark: no lookup, no request, and the card says why
        $script:wCalls = 0
        ${function:Open-CheckedConnection} = { param([int]$port, [int]$serverPid, [datetime]$serverStart) $script:wCalls++; return $null }
        ${function:Get-LlamaHealth} = { param([string]$port) 'ready' }
        $fakeW = [pscustomobject]@{ Running = $true; ExitCode = 0; P = [pscustomobject]@{ Id = 4242; StartTime = [datetime]'2026-12-09T10:00:00' }; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new() }
        $fakeW | Add-Member -MemberType ScriptMethod -Name Stop -Value { $this.Running = $false }
        $script:runner = $fakeW; $script:activePort = '8123'; $script:external = $false; $script:speedBlocked = $false
        Set-State 'Stopped' 'Stopped'; Set-State 'Ready' 'Ready'
        $script:statsSleepOld = $true; $script:tick = 0
        foreach ($i in 1..7) { Update-Status }
        $wR.Calls = $script:wCalls; $wR.Text = $ui.LiveText.Text
    } catch { $wErr = "$_" } finally {
        try { Stop-Monitor } catch { }
        ${function:Open-CheckedConnection} = $keepW.Occ; $script:runner = $keepW.Runner; ${function:Get-LlamaHealth} = $keepW.Health
        $script:activePort = $keepW.Active; $script:external = $keepW.External; $script:tick = $keepW.Tick; $script:statsSleepOld = $keepW.Old; $script:speedBlocked = $keepW.Blocked
        Set-State $keepW.State $keepW.State
    }
    $wOk = -not $wErr -and $wR.Secs -ceq '600 30 0 0' -and $wR.Builds -ceq 'False True True False False' -and $wR.NoVer -eq $false -and $wR.Start -and $wR.Calls -eq 0 -and $wR.Text -match '^Speed: not asked\. On this llama\.cpp build'
    Assert-Check $wOk "the live numbers ask nothing when Unload when idle is on and the llama.cpp build wakes a sleeping server for /metrics (seconds: [$($wR.Secs)], want [600 30 0 0] | builds 7491 7492 10518 10519 13039: [$($wR.Builds)] | no version: $($wR.NoVer) | Start sets the mark: $($wR.Start) | lookups: $($wR.Calls), want 0 | card: [$($wR.Text)]$(if ($wErr) { " | error: $wErr" }))"
    # Plan item 4: the run ends when the window closes, and not before (ShowDialog ended when its window hid).
    # A stand-in window: Show counts, Add_Closed keeps the handler. Two operations run inside the frame; the
    # second is the Closed event. A watchdog ends a frame that nothing ends, and the queue is emptied after each
    # round, so a broken loop can neither hang the test nor leave work for a later check.
    $miss1 = Get-MissingFunctions 'Start-ForgeLoop'
    $loopOut = @(); $loopErr = ''
    if (-not $miss1) {
        foreach ($hid in $false, $true) {
            $script:loopLog = [System.Collections.Generic.List[string]]::new()
            $script:loopWin = [pscustomobject]@{ Shows = 0; OnClosed = $null }
            $script:loopWin | Add-Member ScriptMethod Show { $this.Shows++ }
            $script:loopWin | Add-Member ScriptMethod Add_Closed { param($h) $this.OnClosed = $h }
            $dog = [Windows.Threading.DispatcherTimer]::new()
            $dog.Interval = [TimeSpan]::FromSeconds(5)
            $dog.Add_Tick({ $script:loopLog.Add('watchdog'); if ($script:mainFrame) { $script:mainFrame.Continue = $false } })
            $disp = [Windows.Threading.Dispatcher]::CurrentDispatcher
            try {
                [void]$disp.BeginInvoke([Action]{ $script:loopLog.Add('runs') })
                [void]$disp.BeginInvoke([Action]{ $script:loopLog.Add('closed'); if ($script:loopWin.OnClosed) { & $script:loopWin.OnClosed $script:loopWin ([EventArgs]::Empty) } })
                $dog.Start()
                Start-ForgeLoop $script:loopWin -Hidden:$hid
                $script:loopLog.Add('returned')
            } catch { $loopErr = "$_" } finally {
                $dog.Stop()
                $disp.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)     # nothing of this round stays queued
            }
            $loopOut += "hidden=$hid shows=$($script:loopWin.Shows) [$($script:loopLog -join ',')]"
        }
    }
    Assert-Check (-not $miss1 -and -not $loopErr -and ($loopOut -join ' | ') -ceq 'hidden=False shows=1 [runs,closed,returned] | hidden=True shows=0 [runs,closed,returned]') "the window runs until Closed, and a start in the tray shows no window ($($loopOut -join ' | ')$(if ($miss1) { " | missing: $($miss1 -join ', ')" })$(if ($loopErr) { " | error: $loopErr" }))"
    # Plan item 4, AC-4.1: a test run writes no value under HKCU Run. Set-Autostart runs with the real guard of a
    # test run and with recording stand-ins for the two registry calls: on, and off with the value of this Forge.
    # The log is put back after.
    $miss2a = Get-MissingFunctions 'Set-Autostart', 'Get-AutostartCommand', 'Get-AutostartState', 'Get-AutostartScript', 'Test-RegistryBlocked', 'Get-LoginPwsh'
    $script:regCalls = [System.Collections.Generic.List[string]]::new(); $regErr = ''; $rOn = ''; $rOff = ''
    if (-not $miss2a) {
        $keepReg = [pscustomobject]@{ R = $script:readRunValue; W = $script:writeRunValue; Box = $ui.LogBox.Text; Lines = @($script:logLines) }
        try {
            $script:writeRunValue = { param([string]$name, [string]$value) $script:regCalls.Add("write $name") }
            $script:readRunValue = { param([string]$name) '' }
            $rOn = Set-Autostart $true
            $script:readRunValue = { param([string]$name) Get-AutostartCommand }
            $rOff = Set-Autostart $false
        } catch { $regErr = "$_" } finally {
            $script:readRunValue = $keepReg.R; $script:writeRunValue = $keepReg.W
            $ui.LogBox.Text = $keepReg.Box; $script:logLines.Clear(); $script:logLines.AddRange([string[]]$keepReg.Lines)
        }
    }
    Assert-Check (-not $miss2a -and -not $regErr -and $script:regCalls.Count -eq 0 -and $rOn -eq 'test run' -and $rOff -eq 'test run') "a test run writes no value under HKCU Run (on: $rOn | off: $rOff | writes: $($script:regCalls.Count)$(if ($miss2a) { " | missing: $($miss2a -join ', ')" })$(if ($regErr) { " | error: $regErr" }))"
    # Plan item 4, AC-4.2: off removes only the value that starts this Forge, and on writes only that one name. A
    # Run key in memory holds OneDrive and a value named Forge: this Forge, the same in lower case, a Forge.ps1 that
    # was moved, a Forge.ps1.bak, another program, and another script that is there (pwsh.exe, a file that exists:
    # the check writes no file). Both registry calls and the guard are stand-ins (the real writer refuses by itself
    # in a test run). Questions are answered No. The log is put back after.
    $miss2b = Get-MissingFunctions 'Set-Autostart', 'Get-AutostartCommand', 'Get-AutostartState', 'Get-AutostartScript', 'Test-RegistryBlocked', 'Get-LoginPwsh'
    $bad2 = @(); $err2 = ''
    if (-not $miss2b) {
        $keepReg = [pscustomobject]@{ R = $script:readRunValue; W = $script:writeRunValue; B = ${function:Test-RegistryBlocked}; S = $script:forgeScript; Box = $ui.LogBox.Text; Lines = @($script:logLines) }
        try {
            $mine = Get-AutostartCommand
            $rows = @(
                @{ N = 'this Forge, off';                  V = $mine;                                     On = $false; Want = 'removed' }
                @{ N = 'this Forge in lower case, off';    V = $mine.ToLowerInvariant();                  On = $false; Want = 'removed' }
                @{ N = 'a moved Forge, off';               V = (Get-AutostartCommand -ps1 'C:\Gone\Forge.ps1'); On = $false; Want = 'kept' }
                @{ N = 'Forge.ps1.bak, off';               V = (Get-AutostartCommand -ps1 ($script:forgeScript + '.bak')); On = $false; Want = 'kept' }
                @{ N = 'another program, off';             V = '"C:\Program Files\Forge\forge.exe" --hidden'; On = $false; Want = 'kept' }
                @{ N = 'no value, on';                     V = '';                                        On = $true;  Want = 'set' }
                @{ N = 'a moved Forge, on';                V = (Get-AutostartCommand -ps1 'C:\Gone\Forge.ps1'); On = $true; Want = 'set' }
                @{ N = 'another script that is there, on'; V = (Get-AutostartCommand -ps1 ([Environment]::ProcessPath)); On = $true; Want = 'no' }
                @{ N = 'another program, on';              V = '"C:\Program Files\Forge\forge.exe" --hidden'; On = $true; Want = 'no' }
                @{ N = 'this Forge, on';                   V = $mine;                                     On = $true;  Want = 'kept' }
            )
            ${function:Test-RegistryBlocked} = { $false }
            $script:readRunValue = { param([string]$name) [string]$script:memRun[$name] }
            $script:writeRunValue = { param([string]$name, [string]$value) $script:memRunNames.Add($name); if ($value) { $script:memRun[$name] = $value } else { $script:memRun.Remove($name) } }
            foreach ($row in $rows) {
                $script:memRun = @{ OneDrive = '"C:\OneDrive\OneDrive.exe" /background' }
                if ($row.V) { $script:memRun['Forge'] = $row.V }
                $script:memRunNames = [System.Collections.Generic.List[string]]::new()
                $r = Set-Autostart $row.On
                $after = [string]$script:memRun['Forge']
                $ok = $r -eq $row.Want -and $script:memRun['OneDrive'] -ceq '"C:\OneDrive\OneDrive.exe" /background' -and @($script:memRunNames | Where-Object { $_ -cne 'Forge' }).Count -eq 0
                $ok = $ok -and $(switch ($row.Want) { 'removed' { -not $script:memRun.ContainsKey('Forge') } 'set' { $after -ceq $mine } default { $after -ceq [string]$row.V } })
                if (-not $ok) { $bad2 += "$($row.N): $r" }
            }
            # a command longer than 260 characters is refused, and nothing is written
            $script:memRun = @{}; $script:memRunNames = [System.Collections.Generic.List[string]]::new()
            $script:forgeScript = 'C:\' + ('d' * 220) + '\Forge.ps1'
            $rLong = Set-Autostart $true
            if ($rLong -ne 'refused' -or $script:memRunNames.Count) { $bad2 += "a long path, on: $rLong" }
        } catch { $err2 = "$_" } finally {
            $script:readRunValue = $keepReg.R; $script:writeRunValue = $keepReg.W; ${function:Test-RegistryBlocked} = $keepReg.B; $script:forgeScript = $keepReg.S
            $ui.LogBox.Text = $keepReg.Box; $script:logLines.Clear(); $script:logLines.AddRange([string[]]$keepReg.Lines)
        }
    }
    Assert-Check (-not $miss2b -and -not $err2 -and $bad2.Count -eq 0) "Start with Windows removes only the value of this Forge, writes only its own name, and asks before it replaces another (wrong: [$($bad2 -join '; ')]$(if ($miss2b) { " | missing: $($miss2b -join ', ')" })$(if ($err2) { " | error: $err2" }))"
    # Plan item 4: the command of Start with Windows, with spaces in both paths, gives back its Forge.ps1. The pwsh
    # of the Microsoft Store is started through its alias. A value whose Forge.ps1 is gone gives a note at start.
    $miss2c = Get-MissingFunctions 'Get-AutostartCommand', 'Get-AutostartScript', 'Get-LoginPwsh', 'Get-AutostartNote'
    $cmdErr = ''; $cmd = ''; $back = ''; $pw1 = ''; $pw2 = ''; $n1 = ''; $n2 = ''
    if (-not $miss2c) {
        try {
            $cmd = Get-AutostartCommand 'C:\Program Files\PowerShell\7\pwsh.exe' 'C:\My Tools\Forge\Forge.ps1'
            $back = Get-AutostartScript $cmd
            $pw1 = Get-LoginPwsh 'C:\Program Files\WindowsApps\Microsoft.PowerShell_7.6.11.0_x64__8wekyb3d8bbwe\pwsh.exe' $script:forgeScript
            $pw2 = Get-LoginPwsh 'C:\Program Files\PowerShell\7\pwsh.exe' $script:forgeScript
            $n1 = Get-AutostartNote (Get-AutostartCommand -ps1 'C:\Gone\Forge.ps1')
            $n2 = Get-AutostartNote (Get-AutostartCommand)
        } catch { $cmdErr = "$_" }
    }
    $wantCmd = '"C:\Program Files\PowerShell\7\pwsh.exe" -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "C:\My Tools\Forge\Forge.ps1" -Tray'
    Assert-Check (-not $miss2c -and -not $cmdErr -and $cmd -ceq $wantCmd -and $back -ceq 'C:\My Tools\Forge\Forge.ps1' -and $pw1 -ceq $script:forgeScript -and $pw2 -ceq 'C:\Program Files\PowerShell\7\pwsh.exe' -and $n1 -match 'C:\\Gone\\Forge\.ps1' -and -not $n2) "the command of Start with Windows quotes both paths and gives back its Forge.ps1 ([$cmd] | Store pwsh: $($pw1 -ceq $script:forgeScript) | note for a moved Forge: $([bool]$n1), for this one: $([bool]$n2)$(if ($miss2c) { " | missing: $($miss2c -join ', ')" })$(if ($cmdErr) { " | error: $cmdErr" }))"
    # Plan item 4, AC-4.3: a second start shows the Forge that waits in the tray, and ends. A second pwsh runs the
    # functions of the second start as this file has them (their text), with a lock name of this test only: the
    # event of the user's data folder is never used, so the test cannot show the Forge of the user. This Forge then
    # shows a stand-in window (hidden and minimized), one time for one signal.
    $miss3a = Get-MissingFunctions 'New-ShowSignal', 'Get-ShowSignalName', 'Send-ShowSignal', 'Receive-ShowSignal', 'Show-ForgeWindow'
    $sig = $null; $childCode = 'not run'; $childErr = ''; $sigErr = ''; $before = $null; $first = $null; $second = $null; $namesOk = $false
    $script:fakeShown = [pscustomobject]@{ Visibility = 'Hidden'; WindowState = 'Minimized'; Topmost = $false; Shows = 0; Activations = 0 }
    $script:fakeShown | Add-Member ScriptMethod Show { $this.Shows++; $this.Visibility = 'Visible' }
    $script:fakeShown | Add-Member ScriptMethod Activate { $this.Activations++; $true }
    if (-not $miss3a) {
        $sigLock = 'Local\Forge-selftest-' + [guid]::NewGuid().ToString('N').Substring(0, 12)
        try {
            $namesOk = (Get-ShowSignalName 'Local\Forge-a') -cne (Get-ShowSignalName 'Local\Forge-b') -and (Get-ShowSignalName $sigLock) -cne $sigLock
            $sig = New-ShowSignal (Get-ShowSignalName $sigLock)
            $before = Receive-ShowSignal $sig $script:fakeShown          # no signal yet: nothing shows
            $code = "`$ErrorActionPreference = 'Stop'`n" +
                "function Get-ShowSignalName {`n$(${function:Get-ShowSignalName})`n}`n" +
                "function Send-ShowSignal {`n$(${function:Send-ShowSignal})`n}`n" +
                "if (Send-ShowSignal (Get-ShowSignalName $(ConvertTo-PsLiteral $sigLock))) { exit 0 }`nexit 3"
            $psi = [System.Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
            foreach ($a in '-NoProfile', '-NonInteractive', '-EncodedCommand', [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))) { $psi.ArgumentList.Add($a) }
            $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
            $p = [System.Diagnostics.Process]::Start($psi)
            if ($p.WaitForExit(30000)) { $childCode = [string]$p.ExitCode; $childErr = $p.StandardError.ReadToEnd().Trim() } else { $p.Kill($true); $childCode = 'did not end' }
            $first = Receive-ShowSignal $sig $script:fakeShown
            $second = Receive-ShowSignal $sig $script:fakeShown
        } catch { $sigErr = "$_" } finally { if ($sig) { $sig.Dispose() } }
    }
    $fs = $script:fakeShown
    Assert-Check (-not $miss3a -and -not $sigErr -and $before -eq $false -and $childCode -eq '0' -and $first -eq $true -and $second -eq $false -and $fs.Shows -eq 1 -and $fs.Visibility -eq 'Visible' -and $fs.WindowState -eq 'Normal' -and $fs.Activations -eq 1 -and -not $fs.Topmost -and $namesOk) "a second start shows the Forge that waits in the tray, and ends (second start: exit $childCode$(if ($childErr) { " ($childErr)" }) | shown: $($fs.Shows) time(s), $($fs.Visibility), $($fs.WindowState) | a second show needs a second signal: $($second -eq $false) | one name for each data folder: $namesOk$(if ($miss3a) { " | missing: $($miss3a -join ', ')" })$(if ($sigErr) { " | error: $sigErr" }))"
    # The second start: no box when the Forge that runs got the signal, the old box (in a self test only a line in
    # the Update log) when no Forge waits for one, and nothing at all for a start at login (-Tray). Stand-ins for
    # the signal and for the front, so the Forge of the user is never touched. On a copy without the new functions
    # the check stops before it calls Show-OtherForge: the old one shows a box and brings the Forge of the user to
    # the front.
    $miss3b = Get-MissingFunctions 'Show-Note', 'Send-ShowSignal', 'Set-OtherForgeFront', 'Get-ShowSignalName'
    $script:ssLog = [System.Collections.Generic.List[string]]::new(); $ssOut = @(); $ssErr = ''
    if (-not $miss3b) {
        $keepSS = [pscustomobject]@{ Send = ${function:Send-ShowSignal}; Front = ${function:Set-OtherForgeFront}; Tray = $Tray }
        try {
            ${function:Set-OtherForgeFront} = { $script:ssLog.Add('front') }
            ${function:Send-ShowSignal} = { param([string]$name) $script:ssLog.Add($(if ($name -ceq (Get-ShowSignalName)) { 'signal' } else { "signal to $name" })); $script:ssGot }
            foreach ($c in @(@{ T = $false; Got = $true }, @{ T = $false; Got = $false }, @{ T = $true; Got = $true })) {
                $script:ssLog.Clear(); $script:ssGot = $c.Got; $script:Tray = $c.T
                $n0 = $ui.UpdLog.Text.Length
                Show-OtherForge
                $note = $ui.UpdLog.Text.Substring($n0) -match 'note \(not shown in a test\): Forge already runs'
                $ssOut += "tray=$($c.T) got=$($c.Got) [$($script:ssLog -join ',')]$(if ($note) { ' note' })"
            }
        } catch { $ssErr = "$_" } finally { ${function:Send-ShowSignal} = $keepSS.Send; ${function:Set-OtherForgeFront} = $keepSS.Front; $script:Tray = $keepSS.Tray }
    }
    Assert-Check (-not $miss3b -and -not $ssErr -and ($ssOut -join ' | ') -ceq 'tray=False got=True [signal,front] | tray=False got=False [signal,front] note | tray=True got=True []') "a second start shows no box when the Forge that runs got the signal ($($ssOut -join ' | ')$(if ($miss3b) { " | missing: $($miss3b -join ', ')" })$(if ($ssErr) { " | error: $ssErr" }))"
    # B5 (from before pull request #2, in its review): the Forge that a second start brings to the front is never a test
    # run (a command line with a test switch of the param block, such as one of these self tests), and among the others
    # the one that has a window after the signal wins. A list and a stand-in for "has a window"; no command line is
    # printed.
    $b5 = [ordered]@{}; $b5Err = ''
    try {
        $b5P = { param($id, $cmd) [pscustomobject]@{ ProcessId = $id; CommandLine = $cmd } }
        $b5Normal = 'pwsh.exe -NoProfile -File C:\Forge\Forge.ps1'
        $b5Win = { param($id) $id -in $script:b5Windows }
        $script:b5Windows = @(101, 102)
        $b5.TestFirst = [string](Select-OtherForge @((& $b5P 101 'pwsh.exe -STA -File C:\Forge\Forge.ps1 -SelfTest'), (& $b5P 102 $b5Normal)) $b5Win).ProcessId
        $b5.OnlyTests = [string](Select-OtherForge @((& $b5P 101 'pwsh.exe -File C:\Forge\Forge.ps1 -SmokeTest'), (& $b5P 102 'pwsh.exe -File C:\Forge\Forge.ps1 -SetupTest "repo=none"')) $b5Win).ProcessId
        $script:b5Windows = @(104)
        $b5.Window = [string](Select-OtherForge @((& $b5P 103 $b5Normal), (& $b5P 104 "$b5Normal -Tray")) $b5Win).ProcessId
        # none has a window: the first of the others, as before (one try, so the check does not wait 3 s)
        $script:b5Windows = @()
        $b5.NoWindow = [string](Select-OtherForge @((& $b5P 105 'pwsh.exe -File C:\Forge\Forge.ps1 -BuildTest'), (& $b5P 106 $b5Normal), (& $b5P 107 $b5Normal)) $b5Win 1).ProcessId
    } catch { $b5Err = "$_" }
    $b5Want = [ordered]@{ TestFirst = '102'; OnlyTests = ''; Window = '104'; NoWindow = '106' }
    $b5Diff = @($b5Want.Keys | Where-Object { [string]$b5[$_] -cne $b5Want[$_] } | ForEach-Object { "$_ [$($b5[$_])], want [$($b5Want[$_])]" })
    Assert-Check (-not $b5Err -and $b5Diff.Count -eq 0) "a second start brings no test run to the front, and among the others the one with a window (B5; differs: $($b5Diff -join ' ; ')$(if ($b5Err) { " | error: $b5Err" }))"
    # The wiring of the second start, read from this file as the check of the controls reads it (a timer swallows
    # its errors, and no check starts a real second Forge). The Forge that holds the lock makes the show event: a
    # test run makes none, so no check could see a missing line. The task timer asks for the signal each 300 ms.
    # Without the first, no second start can show the window. Without the second, nothing shows it.
    $wireText = Get-Content -LiteralPath $PSCommandPath -Raw
    $tickLine = [regex]::Match($wireText, '(?m)^\$taskTimer\.Add_Tick\(.*$').Value
    $lockBlock = [regex]::Match($wireText, '(?s)if \(-not \$script:testRun\) \{\r?\n    \$script:oneForge = Get-OneForgeLock.*?\r?\n\}\r?\n').Value
    $wireTick = $tickLine -match 'Receive-ShowSignal'; $wireEvent = $lockBlock -match 'New-ShowSignal \(Get-ShowSignalName\)'; $wireSecond = $lockBlock -match 'Show-OtherForge; exit 0'
    Assert-Check ($wireTick -and $wireEvent -and $wireSecond) "the Forge that holds the lock makes the show event, and the task timer asks for the signal (timer: $wireTick | event: $wireEvent | second start: $wireSecond)"
    # Plan item 4, AC-4.4: with the tray on, Close hides the window, asks nothing and stops nothing. Quit asks the
    # questions of Close (a self test answers No) and stops nothing on No; with no job, Quit ends at once.
    # Stand-ins: the hide, the end of the run, the speed test, the server runner, the loading progress, Show and a
    # window whose Close raises Invoke-Closing. No box can show: Confirm-User and Show-Note only write the Update
    # log in a self test. The flags of the other jobs are cleared here and put back after.
    $miss4 = Get-MissingFunctions 'Invoke-Closing', 'Invoke-Quit', 'Confirm-Quit', 'Stop-ForgeRun', 'Hide-ForgeWindow', 'Test-CloseHides', 'Show-ForgeWindow'
    $script:calls4 = [System.Collections.Generic.List[string]]::new(); $out4 = @(); $err4 = ''
    if (-not $miss4) {
        $keep4 = [pscustomobject]@{ Tray = $script:trayOn; Quit = $script:quitting; Speed = $script:speedTest; Runner = $runner; Load = $loadProg
            SetupBusy = $script:setupBusy; Step = $script:step; Test = $script:test; Upd = $script:upd
            Hide = ${function:Hide-ForgeWindow}; End = ${function:Stop-ForgeRun}; StopSpeed = ${function:Stop-SpeedTest}; Show = ${function:Show-ForgeWindow} }
        try {
            $script:setupBusy = $false; $script:step = $null; $script:test = $null; $script:upd = ''     # no other job runs here
            $script:in4 = $false      # true while the Closing event runs: WPF refuses a Hide inside it
            ${function:Hide-ForgeWindow} = { param($w) $script:calls4.Add($(if ($script:in4) { 'hide inside the event' } else { 'hide' })) }
            ${function:Stop-ForgeRun} = { $script:calls4.Add('end') }
            ${function:Stop-SpeedTest} = { $script:calls4.Add('stop speed test') }
            ${function:Show-ForgeWindow} = { param($w) $script:calls4.Add('show') }
            $fakeRunner = [pscustomobject]@{}; $fakeRunner | Add-Member ScriptMethod Stop { $script:calls4.Add('server stop') }
            $fakeLoad = [pscustomobject]@{}; $fakeLoad | Add-Member ScriptMethod Stop { $script:calls4.Add('progress stop') }
            $script:runner = $fakeRunner; $script:loadProg = $fakeLoad
            $fakeWin4 = [pscustomobject]@{}
            $fakeWin4 | Add-Member ScriptMethod Close { $ev = [System.ComponentModel.CancelEventArgs]::new(); Invoke-Closing $ev; $script:calls4.Add("closed=$(-not $ev.Cancel)") }
            $script:speedTest = [pscustomobject]@{ StandIn = $true }       # a speed test runs
            $script:trayOn = $true
            foreach ($case4 in 'close', 'quit', 'quit idle') {
                $script:calls4.Clear(); $n0 = $ui.UpdLog.Text.Length
                if ($case4 -eq 'close') {
                    $script:quitting = $false
                    $e4 = [System.ComponentModel.CancelEventArgs]::new()
                    $script:in4 = $true; try { Invoke-Closing $e4 } finally { $script:in4 = $false }
                    [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)   # the hide after the event
                    $script:calls4.Add("closed=$(-not $e4.Cancel)")
                } else {
                    if ($case4 -eq 'quit idle') { $script:speedTest = $null }
                    Invoke-Quit $fakeWin4
                }
                $asked = $ui.UpdLog.Text.Substring($n0) -match 'question \(answered No in a test\): The speed test'
                $out4 += "${case4}: [$($script:calls4 -join ',')]$(if ($asked) { ' asked' }) quitting=$($script:quitting)"
            }
        } catch { $err4 = "$_" } finally {
            $script:trayOn = $keep4.Tray; $script:quitting = $keep4.Quit; $script:speedTest = $keep4.Speed; $script:runner = $keep4.Runner; $script:loadProg = $keep4.Load
            $script:setupBusy = $keep4.SetupBusy; $script:step = $keep4.Step; $script:test = $keep4.Test; $script:upd = $keep4.Upd
            ${function:Hide-ForgeWindow} = $keep4.Hide; ${function:Stop-ForgeRun} = $keep4.End; ${function:Stop-SpeedTest} = $keep4.StopSpeed; ${function:Show-ForgeWindow} = $keep4.Show
        }
    }
    $want4 = 'close: [hide,closed=False] quitting=False | quit: [show,closed=False] asked quitting=False | quit idle: [end,closed=True] quitting=True'
    Assert-Check (-not $miss4 -and -not $err4 -and ($out4 -join ' | ') -ceq $want4) "with the tray on, Close hides and keeps the server, and Quit asks before it stops work ($($out4 -join ' | ')$(if ($miss4) { " | missing: $($miss4 -join ', ')" })$(if ($err4) { " | error: $err4" }))"
    # Plan item 4, AC-4.4: Quit asks the questions that Close asked before item 4, with the same words and in the same
    # order. Confirm-Quit is the code that moved out of the Closing handler. A self test answers No, so a case ends at
    # its first question and stops nothing. The flags of the jobs are cleared before each case; they and the logs
    # are put back after. Every call that stops a job is a stand-in that only records (the runner of git and cmake,
    # the runner of the Setup test, Restore-Programs, Remove-SetupTemp and Stop-SpeedTest): a copy that lost a
    # question fails here and reaches no real runner and no folder of the user.
    $miss4b = Get-MissingFunctions 'Confirm-Quit'
    $bad4b = @(); $err4b = ''
    if (-not $miss4b) {
        $keep4b = [pscustomobject]@{ Speed = $script:speedTest; SetupBusy = $script:setupBusy; Step = $script:step; Test = $script:test; Upd = $script:upd; Dl = $script:dl; Follow = $script:setupFollow; UpdLog = $ui.UpdLog.Text; SetupLog = $ui.SetupLog.Text
            Task = $task; TestRunner = $script:testRunner; Restore = ${function:Restore-Programs}; Temp = ${function:Remove-SetupTemp}; StopSpeed = ${function:Stop-SpeedTest} }
        try {
            $script:stops4b = [System.Collections.Generic.List[string]]::new()
            $fakeTask4b = [pscustomobject]@{ P = $null }; $fakeTask4b | Add-Member ScriptMethod Stop { $script:stops4b.Add('task') }
            $fakeTest4b = [pscustomobject]@{}; $fakeTest4b | Add-Member ScriptMethod Stop { $script:stops4b.Add('test server') }
            $script:task = $fakeTask4b; $script:testRunner = $fakeTest4b
            ${function:Restore-Programs} = { $script:stops4b.Add('restore programs') }
            ${function:Remove-SetupTemp} = { $script:stops4b.Add('remove setup temp') }
            ${function:Stop-SpeedTest} = { $script:stops4b.Add('speed test') }
            $cases4b = @(
                @{ N = 'nothing runs';       Kind = '';         Text = '';                                                                                  Set = { } }
                @{ N = 'speed test';         Kind = 'question'; Text = 'The speed test of the Performance page runs now.';                                  Set = { $script:speedTest = [pscustomobject]@{} } }
                @{ N = 'Setup test';         Kind = 'question'; Text = 'The Setup test runs now.';                                                          Set = { $script:setupBusy = $true; $script:test = [pscustomobject]@{} } }
                @{ N = 'model download';     Kind = 'question'; Text = 'A model download runs now. It continues at the same place the next time.';        Set = { $script:setupBusy = $true; $script:step = [pscustomobject]@{ NoCancel = $false }; $script:dl = [pscustomobject]@{ Backend = 'model' } } }
                @{ N = 'programs download';  Kind = 'question'; Text = 'A download runs now.';                                                              Set = { $script:setupBusy = $true; $script:step = [pscustomobject]@{ NoCancel = $false }; $script:dl = [pscustomobject]@{ Backend = 'cpu' } } }
                @{ N = 'an installer';       Kind = 'note';     Text = 'Setup installs a tool now. Wait until the install is complete, then close the window.'; Set = { $script:setupBusy = $true; $script:step = [pscustomobject]@{ NoCancel = $true } } }
                @{ N = 'git writes files';   Kind = 'note';     Text = 'Git writes the source files now. Wait a moment, then close the window.';           Set = { $script:step = [pscustomobject]@{ NoCancel = $true } } }
                @{ N = 'update or build';    Kind = 'question'; Text = 'An update or a build runs.';                                                        Set = { $script:upd = 'building' } }
                @{ N = 'speed test, update'; Kind = 'question'; Text = 'The speed test of the Performance page runs now.';                                  Set = { $script:speedTest = [pscustomobject]@{}; $script:upd = 'building' } }
                @{ N = 'download, update';   Kind = 'question'; Text = 'A download runs now.';                                                              Set = { $script:setupBusy = $true; $script:step = [pscustomobject]@{ NoCancel = $false }; $script:dl = [pscustomobject]@{ Backend = 'cpu' }; $script:upd = 'building' } }
            )
            foreach ($c4 in $cases4b) {
                $script:speedTest = $null; $script:setupBusy = $false; $script:step = $null; $script:test = $null; $script:upd = ''; $script:dl = $null; $script:setupFollow = $false
                & $c4.Set
                $script:stops4b.Clear()
                $n0 = $ui.UpdLog.Text.Length
                $r4 = Confirm-Quit
                $asked4 = @([regex]::Matches($ui.UpdLog.Text.Substring($n0), '(?m)^(question|note) \((?:answered No|not shown) in a test\): ([^\r\n]*)') | ForEach-Object { "$($_.Groups[1].Value): $($_.Groups[2].Value)" })
                $want4b = if ($c4.Kind) { "$($c4.Kind): $($c4.Text)" } else { '' }
                if ([bool]$r4 -ne (-not $c4.Kind) -or ($asked4 -join '|') -cne $want4b -or $script:stops4b.Count) { $bad4b += "$($c4.N): $r4 [$($asked4 -join ' / ')]$(if ($script:stops4b.Count) { " stopped: $($script:stops4b -join ',')" })" }
            }
        } catch { $err4b = "$_" } finally {
            $script:speedTest = $keep4b.Speed; $script:setupBusy = $keep4b.SetupBusy; $script:step = $keep4b.Step; $script:test = $keep4b.Test; $script:upd = $keep4b.Upd; $script:dl = $keep4b.Dl; $script:setupFollow = $keep4b.Follow
            $ui.UpdLog.Text = $keep4b.UpdLog; $ui.SetupLog.Text = $keep4b.SetupLog
            $script:task = $keep4b.Task; $script:testRunner = $keep4b.TestRunner
            ${function:Restore-Programs} = $keep4b.Restore; ${function:Remove-SetupTemp} = $keep4b.Temp; ${function:Stop-SpeedTest} = $keep4b.StopSpeed
        }
    }
    Assert-Check (-not $miss4b -and -not $err4b -and $bad4b.Count -eq 0) "Quit asks the questions that Close asked, with the same words and in the same order (wrong: [$($bad4b -join '; ')]$(if ($miss4b) { " | missing: $($miss4b -join ', ')" })$(if ($err4b) { " | error: $err4b" }))"
    # Plan item 4: the real Stop-ForgeRun and Hide-ForgeWindow on stand-ins, and the Closing handler as this file has it.
    # What ends with Forge: the loading progress, the server and the server of the Setup test (the timers do not run in
    # a self test, so their Stop changes nothing). The hide is the Hide of the window that it is given. A check cannot
    # close the real window, so it reads the line of the handler, as the check of the controls reads this file.
    $miss4c = Get-MissingFunctions 'Stop-ForgeRun', 'Hide-ForgeWindow'
    $script:calls4c = [System.Collections.Generic.List[string]]::new(); $err4c = ''
    if (-not $miss4c) {
        $keep4c = [pscustomobject]@{ Runner = $runner; Load = $loadProg; TestRunner = $script:testRunner }
        try {
            $f1 = [pscustomobject]@{}; $f1 | Add-Member ScriptMethod Stop { $script:calls4c.Add('server') }
            $f2 = [pscustomobject]@{}; $f2 | Add-Member ScriptMethod Stop { $script:calls4c.Add('progress') }
            $f3 = [pscustomobject]@{}; $f3 | Add-Member ScriptMethod Stop { $script:calls4c.Add('test server') }
            $f4 = [pscustomobject]@{}; $f4 | Add-Member ScriptMethod Hide { $script:calls4c.Add('window hidden') }
            $script:runner = $f1; $script:loadProg = $f2; $script:testRunner = $f3
            Stop-ForgeRun
            Hide-ForgeWindow $f4
        } catch { $err4c = "$_" } finally { $script:runner = $keep4c.Runner; $script:loadProg = $keep4c.Load; $script:testRunner = $keep4c.TestRunner }
    }
    $closeLine = [regex]::Match((Get-Content -LiteralPath $PSCommandPath -Raw), '(?m)^\$win\.Add_Closing\(.*$').Value.TrimEnd()
    Assert-Check (-not $miss4c -and -not $err4c -and (($script:calls4c | Sort-Object) -join ',') -ceq 'progress,server,test server,window hidden' -and $closeLine -ceq '$win.Add_Closing({ param($sender, $e) Invoke-Closing $e })') "what ends with Forge ends the progress, the server and the server of the Setup test, the hide hides its window, and the Closing event calls Invoke-Closing ([$(($script:calls4c | Sort-Object) -join ',')] | handler: $closeLine$(if ($miss4c) { " | missing: $($miss4c -join ', ')" })$(if ($err4c) { " | error: $err4c" }))"
    # ---- Plan item 4, part 5: the tray icon and its menu ----
    # No check here puts an icon in the tray, shows a window or a box, writes the registry or reaches the clipboard. The
    # hook that makes the icon is a stand-in before the first call of Initialize-Tray (the real one also refuses in a
    # test run), and Show-ForgeWindow, Stop-Server, Invoke-Quit, Set-Autostart, the clipboard hook, both registry hooks
    # and the window of Hide-ForgeWindow are stand-ins wherever a check can reach them. On a copy that lacks the new
    # functions each check stops at once and calls none of the old functions.
    $trayNew = 'New-TrayIcon', 'New-TrayBitmap', 'New-TrayIconImage', 'Get-TrayHeader', 'Get-ServerAddress', 'Get-TrayModel', 'New-TrayMenu', 'Update-TrayMenu', 'Switch-Autostart', 'Invoke-TrayAction', 'Test-TrayWanted', 'Initialize-Tray', 'Remove-TrayIcon', 'Update-TrayText', 'Show-TrayTip', 'Test-StartHidden', 'Test-WindowHidden', 'Update-GpuNumbers'
    $missTray = Get-MissingFunctions $trayNew
    $missTrayText = if ($missTray) { " | missing: $($missTray -join ', ')" } else { '' }
    $keepLog5 = [pscustomobject]@{ Box = $ui.LogBox.Text; Lines = @($script:logLines) }
    # the icon: made in a normal run only, one time, left click opens, removed with no ghost
    $outA = @(); $errA = ''
    $script:madeIcons = [System.Collections.Generic.List[object]]::new(); $script:trayCalls = [System.Collections.Generic.List[string]]::new()
    if (-not $missTray) {
        $keepA = [pscustomobject]@{ Hook = ${function:New-TrayIcon}; Wanted = ${function:Test-TrayWanted}; Menu = ${function:New-TrayMenu}; Show = ${function:Show-ForgeWindow}; Tray = $script:trayIcon; On = $script:trayOn; Text = $script:trayText }
        try {
            $makerA = {
                $f = [pscustomobject]@{ Visible = $false; Text = ''; ContextMenuStrip = $null; Disposed = 0; Tips = 0; OnClick = $null }
                $f | Add-Member ScriptMethod Dispose { $this.Disposed++ }
                $f | Add-Member ScriptMethod ShowBalloonTip { param($ms, $title, $text, $icon) $this.Tips++ }
                $f | Add-Member ScriptMethod Add_MouseClick { param($h) $this.OnClick = $h }
                $script:madeIcons.Add($f)
                $f
            }
            ${function:New-TrayIcon} = $makerA
            ${function:Show-ForgeWindow} = { param($w) $script:trayCalls.Add('show') }
            $script:trayIcon = $null; $script:trayOn = $false
            $r = Initialize-Tray
            $outA += "test run: $r made=$($script:madeIcons.Count) on=$($script:trayOn)"
            $outA += "wanted: $(& $keepA.Wanted $true) $(& $keepA.Wanted $false) $(& $keepA.Wanted)"
            ${function:Test-TrayWanted} = { $true }
            $r = Initialize-Tray
            $f = if ($script:madeIcons.Count) { $script:madeIcons[0] } else { $null }
            $ids = if ($f -and $f.ContextMenuStrip) { @($f.ContextMenuStrip.Items | ForEach-Object { [string]$_.Tag }) -join ',' } else { '' }
            $outA += "normal run: $r made=$($script:madeIcons.Count) visible=$($f.Visible) on=$($script:trayOn) menu=$ids named=$([bool]($f.Text -like 'Forge*'))"
            if ($f -and $f.OnClick) {
                $script:trayCalls.Clear()
                & $f.OnClick $f ([pscustomobject]@{ Button = 'Right' }); & $f.OnClick $f ([pscustomobject]@{ Button = 'Left' })
                $outA += "clicks: [$($script:trayCalls -join ',')]"
            } else { $outA += 'clicks: no handler' }
            $r = Initialize-Tray
            $outA += "again: $r made=$($script:madeIcons.Count)"
            Remove-TrayIcon
            $outA += "removed: visible=$($f.Visible) disposed=$($f.Disposed) on=$($script:trayOn) tray=$(if ($script:trayIcon) { 'set' } else { 'null' })"
            ${function:New-TrayIcon} = { throw 'no taskbar' }
            $r = Initialize-Tray
            $outA += "no icon: $r on=$($script:trayOn) tray=$(if ($script:trayIcon) { 'set' } else { 'null' })"
            ${function:New-TrayIcon} = $makerA; ${function:New-TrayMenu} = { throw 'no menu' }
            $n0 = $script:madeIcons.Count
            $r = Initialize-Tray
            $g = if ($script:madeIcons.Count -gt $n0) { $script:madeIcons[$n0] } else { $null }
            $outA += "no menu: $r disposed=$($g.Disposed) on=$($script:trayOn) tray=$(if ($script:trayIcon) { 'set' } else { 'null' })"
        } catch { $errA = "$_" } finally {
            if ($script:trayIcon) { try { Remove-TrayIcon } catch { } }
            ${function:New-TrayIcon} = $keepA.Hook; ${function:Test-TrayWanted} = $keepA.Wanted; ${function:New-TrayMenu} = $keepA.Menu; ${function:Show-ForgeWindow} = $keepA.Show
            $script:trayIcon = $keepA.Tray; $script:trayOn = $keepA.On; $script:trayText = $keepA.Text
            $ui.LogBox.Text = $keepLog5.Box; $script:logLines.Clear(); $script:logLines.AddRange([string[]]$keepLog5.Lines)
        }
    }
    $wantA = 'test run: False made=0 on=False | wanted: False True False | normal run: True made=1 visible=True on=True menu=header,open,stop,copy,autostart,quit named=True | clicks: [show] | again: True made=1 | removed: visible=False disposed=1 on=False tray=null | no icon: False on=False tray=null | no menu: False disposed=1 on=False tray=null'
    Assert-Check (-not $missTray -and -not $errA -and ($outA -join ' | ') -ceq $wantA) "the tray icon is made in a normal run only, one time, opens the window on a left click, and goes away with no ghost ($($outA -join ' | ')$missTrayText$(if ($errA) { " | error: $errA" }))"
    # the header and the items of the menu, and the menu that follows them when it opens
    $badB = @(); $errB = ''
    if (-not $missTray) {
        $keepB = [pscustomobject]@{ State = $script:state; Live = $script:live; External = $script:external; Port = $script:activePort; PortText = $ui.PortBox.Text; Read = $script:readRunValue }
        $menuB = $null
        try {
            $dot = [string][char]0x00B7
            $script:external = $false; $script:activePort = $null; $ui.PortBox.Text = '8080'
            $script:readRunValue = { param([string]$name) '' }
            $rowsB = @(
                @{ N = 'stopped';         S = 'Stopped'; Gen = 36.4;  Ext = $false; H = "Forge $dot server stopped";         Stop = $false }
                @{ N = 'loading';         S = 'Loading'; Gen = 36.4;  Ext = $false; H = "Forge $dot server loads";           Stop = $true }
                @{ N = 'ready, speed';    S = 'Ready';   Gen = 36.4;  Ext = $false; H = "Forge $dot server runs $dot 36 t/s"; Stop = $true }
                @{ N = 'ready, no speed'; S = 'Ready';   Gen = $null; Ext = $false; H = "Forge $dot server runs";             Stop = $true }
                @{ N = 'outside server';  S = 'Ready';   Gen = 36.4;  Ext = $true;  H = "Forge $dot server runs";             Stop = $true }
                @{ N = 'failed';          S = 'Failed';  Gen = 36.4;  Ext = $false; H = "Forge $dot server failed";           Stop = $false }
            )
            foreach ($row in $rowsB) {
                $script:state = $row.S; $script:external = $row.Ext; $script:live = New-LiveNumbers; $script:live.Gen = $row.Gen
                $m = @(Get-TrayModel)
                $stopOn = [bool]($m | Where-Object { $_.Id -ceq 'stop' }).Enabled
                if ((Get-TrayHeader) -cne $row.H -or $m[0].Text -cne $row.H -or $stopOn -ne $row.Stop) { $badB += "$($row.N): [$(Get-TrayHeader)] stop=$stopOn" }
            }
            $script:state = 'Ready'; $script:external = $false; $script:live = New-LiveNumbers; $script:live.Gen = 36.4
            $m = @(Get-TrayModel)
            $order = ($m | ForEach-Object { $_.Id }) -join ','
            $texts = ($m | Select-Object -Skip 1 | ForEach-Object { $_.Text }) -join ' / '
            if ($order -cne 'header,open,stop,copy,autostart,quit' -or $texts -cne 'Open Forge / Stop the server / Copy the address / Start with Windows / Quit') { $badB += "items: $order | $texts" }
            if ($m[0].Enabled -or -not $m[1].Enabled -or -not $m[5].Enabled) { $badB += 'the header is on, or Open Forge or Quit is off' }
            $copyOn = [bool]($m | Where-Object { $_.Id -ceq 'copy' }).Enabled
            $a1 = Get-ServerAddress; $script:activePort = '9090'; $a2 = Get-ServerAddress; $script:activePort = $null
            $ui.PortBox.Text = 'abc'; $a3 = Get-ServerAddress; $copyOff = [bool](@(Get-TrayModel) | Where-Object { $_.Id -ceq 'copy' }).Enabled
            if (-not $copyOn -or $copyOff -or $a1 -cne 'http://127.0.0.1:8080' -or $a2 -cne 'http://127.0.0.1:9090' -or $a3 -cne '') { $badB += "address: [$a1] [$a2] [$a3] copy on=$copyOn off=$copyOff" }
            $ui.PortBox.Text = '8080'
            $mine = Get-AutostartCommand
            foreach ($v in @(@{ N = 'no'; V = ''; Want = $false }, @{ N = 'this Forge'; V = $mine; Want = $true }, @{ N = 'another program'; V = '"C:\Program Files\Forge\forge.exe" --hidden'; Want = $false })) {
                $script:memV = $v.V; $script:readRunValue = { param([string]$name) $script:memV }
                $chk = [bool](@(Get-TrayModel) | Where-Object { $_.Id -ceq 'autostart' }).Checked
                if ($chk -ne $v.Want) { $badB += "Start with Windows with $($v.N) value: checked=$chk" }
            }
            # the real menu: it follows the state when it opens (the event is raised by hand, the menu is never shown)
            $script:memV = ''; $script:state = 'Stopped'; $script:live = $null
            $menuB = New-TrayMenu
            $off0 = [bool]$menuB.Items[2].Enabled
            $script:state = 'Ready'; $script:live = New-LiveNumbers; $script:live.Gen = 36.4; $script:memV = $mine
            [void][System.Windows.Forms.ToolStripDropDown].GetMethod('OnOpening', [System.Reflection.BindingFlags]'Instance,NonPublic').Invoke($menuB, @([System.ComponentModel.CancelEventArgs]::new()))
            if ($off0 -or -not $menuB.Items[2].Enabled -or $menuB.Items[0].Text -cne "Forge $dot server runs $dot 36 t/s" -or -not $menuB.Items[4].Checked) { $badB += "the menu after it opens: stop off before=$off0 now=$($menuB.Items[2].Enabled) header=[$($menuB.Items[0].Text)] checked=$($menuB.Items[4].Checked)" }
            # G-8: the Server page and the menu share one address
            if (${function:Set-State}.ToString() -notmatch 'Get-ServerAddress') { $badB += 'Set-State makes its own address' }
        } catch { $errB = "$_" } finally {
            if ($menuB) { $menuB.Dispose() }
            $script:state = $keepB.State; $script:live = $keepB.Live; $script:external = $keepB.External; $script:activePort = $keepB.Port; $ui.PortBox.Text = $keepB.PortText; $script:readRunValue = $keepB.Read
            $ui.LogBox.Text = $keepLog5.Box; $script:logLines.Clear(); $script:logLines.AddRange([string[]]$keepLog5.Lines)
        }
    }
    Assert-Check (-not $missTray -and -not $errB -and $badB.Count -eq 0) "the menu of the tray icon has the header with the state and the speed, the five items, and follows the server when it opens (wrong: [$($badB -join '; ')]$missTrayText$(if ($errB) { " | error: $errB" }))"
    # what each id does, and that each item calls its action with its own id
    $badC = @(); $errC = ''
    if (-not $missTray) {
        $keepC = [pscustomobject]@{ Show = ${function:Show-ForgeWindow}; Stop = ${function:Stop-Server}; Quit = ${function:Invoke-Quit}; Auto = ${function:Set-Autostart}; Act = ${function:Invoke-TrayAction}; Clip = $script:setClipboard; Read = $script:readRunValue
            External = $script:external; Port = $script:activePort; PortText = $ui.PortBox.Text; State = $script:state; Live = $script:live }
        $menuC = $null
        try {
            $script:actCalls = [System.Collections.Generic.List[string]]::new()
            ${function:Show-ForgeWindow} = { param($w) $script:actCalls.Add('show') }
            ${function:Stop-Server} = { $script:actCalls.Add('stop') }
            ${function:Invoke-Quit} = { param($w) $script:actCalls.Add('quit') }
            ${function:Set-Autostart} = { param([bool]$on) $script:actCalls.Add("autostart $(if ($on) { 'on' } else { 'off' })"); 'set' }
            $script:setClipboard = { param([string]$text) $script:actCalls.Add("copy $text") }
            $script:activePort = $null
            $mine = Get-AutostartCommand; $other = '"C:\Program Files\Forge\forge.exe" --hidden'
            $casesC = @(
                @{ N = 'open';                 Id = 'open';      Ext = $false; P = '8080'; V = '';    Want = 'show' }
                @{ N = 'stop';                 Id = 'stop';      Ext = $false; P = '8080'; V = '';    Want = 'stop' }
                @{ N = 'stop, outside server'; Id = 'stop';      Ext = $true;  P = '8080'; V = '';    Want = 'show,stop' }
                @{ N = 'copy';                 Id = 'copy';      Ext = $false; P = '8080'; V = '';    Want = 'copy http://127.0.0.1:8080' }
                @{ N = 'copy, no port';        Id = 'copy';      Ext = $false; P = 'abc';  V = '';    Want = '' }
                @{ N = 'autostart on';         Id = 'autostart'; Ext = $false; P = '8080'; V = '';    Want = 'autostart on' }
                @{ N = 'autostart off';        Id = 'autostart'; Ext = $false; P = '8080'; V = $mine; Want = 'autostart off' }
                @{ N = 'autostart, other';     Id = 'autostart'; Ext = $false; P = '8080'; V = $other; Want = 'show,autostart on' }
                @{ N = 'quit';                 Id = 'quit';      Ext = $false; P = '8080'; V = '';    Want = 'quit' }
                @{ N = 'an id of no item';     Id = 'nothing';   Ext = $false; P = '8080'; V = '';    Want = '' }
            )
            foreach ($c in $casesC) {
                $script:actCalls.Clear(); $script:external = $c.Ext; $ui.PortBox.Text = $c.P; $script:memV = $c.V
                $script:readRunValue = { param([string]$name) $script:memV }
                Invoke-TrayAction $c.Id
                if (($script:actCalls -join ',') -cne $c.Want) { $badC += "$($c.N): [$($script:actCalls -join ',')]" }
            }
            # each item calls Invoke-TrayAction with its own id (the id is read from the sender)
            $script:clickIds = [System.Collections.Generic.List[string]]::new()
            ${function:Invoke-TrayAction} = { param([string]$id) $script:clickIds.Add($id) }
            $script:external = $false; $ui.PortBox.Text = '8080'; $script:state = 'Ready'; $script:memV = ''
            $menuC = New-TrayMenu
            foreach ($item in $menuC.Items) { $item.PerformClick() }
            if (($script:clickIds -join ',') -cne 'open,stop,copy,autostart,quit') { $badC += "the items called: [$($script:clickIds -join ',')]" }
        } catch { $errC = "$_" } finally {
            if ($menuC) { $menuC.Dispose() }
            ${function:Show-ForgeWindow} = $keepC.Show; ${function:Stop-Server} = $keepC.Stop; ${function:Invoke-Quit} = $keepC.Quit; ${function:Set-Autostart} = $keepC.Auto; ${function:Invoke-TrayAction} = $keepC.Act
            $script:setClipboard = $keepC.Clip; $script:readRunValue = $keepC.Read; $script:external = $keepC.External; $script:activePort = $keepC.Port; $ui.PortBox.Text = $keepC.PortText; $script:state = $keepC.State; $script:live = $keepC.Live
            $ui.LogBox.Text = $keepLog5.Box; $script:logLines.Clear(); $script:logLines.AddRange([string[]]$keepLog5.Lines)
        }
    }
    Assert-Check (-not $missTray -and -not $errC -and $badC.Count -eq 0) "each item of the tray menu does its own action: open, stop, copy the address, Start with Windows on or off, quit (wrong: [$($badC -join '; ')]$missTrayText$(if ($errC) { " | error: $errC" }))"
    # the one tip at the first hide of a run
    $outE = @(); $errE = ''
    if (-not $missTray) {
        $keepE = [pscustomobject]@{ Tray = $script:trayIcon; Shown = $script:trayTipShown }
        try {
            $fw = [pscustomobject]@{ Hides = 0 }; $fw | Add-Member ScriptMethod Hide { $this.Hides++ }
            $ft = [pscustomobject]@{ Tips = 0 }; $ft | Add-Member ScriptMethod ShowBalloonTip { param($ms, $title, $text, $icon) $this.Tips++ }
            $script:trayIcon = $ft; $script:trayTipShown = $false
            Hide-ForgeWindow $fw; Hide-ForgeWindow $fw
            $outE += "with the icon: hides=$($fw.Hides) tips=$($ft.Tips)"
            $script:trayIcon = $null; $script:trayTipShown = $false
            Hide-ForgeWindow $fw
            $outE += "no icon: hides=$($fw.Hides) tips=$($ft.Tips) shown=$($script:trayTipShown)"
        } catch { $errE = "$_" } finally { $script:trayIcon = $keepE.Tray; $script:trayTipShown = $keepE.Shown }
    }
    Assert-Check (-not $missTray -and -not $errE -and ($outE -join ' | ') -ceq 'with the icon: hides=2 tips=1 | no icon: hides=3 tips=1 shown=False') "the window hides each time, and the tip of the tray shows one time for each run, only with an icon ($($outE -join ' | ')$missTrayText$(if ($errE) { " | error: $errE" }))"
    # a start with -Tray starts hidden only when the icon is there; while hidden, no nvidia-smi and no RAM read
    $outF = @(); $outG = @(); $errG = ''
    if (-not $missTray) {
        $keepG = [pscustomobject]@{ Tray = $Tray; On = $script:trayOn; Smi = $script:nvidiaSmi; Tick = $script:tick; Gpu = $script:gpuMem; Vram = $ui.VramText.Text; Live = $script:live }
        try {
            foreach ($c in @(@{ T = $true; On = $true }, @{ T = $true; On = $false }, @{ T = $false; On = $true }, @{ T = $false; On = $false })) {
                $script:Tray = $c.T; $script:trayOn = $c.On
                $outF += "$($c.T)/$($c.On)=$(Test-StartHidden)"
            }
            $script:Tray = $keepG.Tray
            $script:smiCalls = 0; $script:cimCalls = 0
            $script:nvidiaSmi = { param($a, $b) $script:smiCalls++; '1000, 2000' }
            ${function:Get-CimInstance} = { param($ClassName, $Property, $ErrorAction) $script:cimCalls++; [pscustomobject]@{ TotalVisibleMemorySize = 2097152; FreePhysicalMemory = 1048576 } }
            $script:tick = 3
            foreach ($on in $true, $false) {
                $script:trayOn = $on; $script:smiCalls = 0; $script:cimCalls = 0; $script:live = New-LiveNumbers; $script:gpuMem = $null
                # the text of the bar at the bottom follows a read (Show-GpuNumbers), and stays as it was without one
                $ui.VramText.Text = 'GPU memory: before'
                Update-GpuNumbers; Update-RamNumbers
                $outG += "tray=$on hidden=$(Test-WindowHidden) smi=$($script:smiCalls) ram reads=$($script:cimCalls) gpu=$($script:gpuMem -join '/') ram=$($script:live.RamUsed) bar=$($ui.VramText.Text)"
            }
            # the health check and /metrics stay: neither Update-Status nor Update-Monitor asks if the window is hidden
            $statusBody = ${function:Update-Status}.ToString(); $monitorBody = ${function:Update-Monitor}.ToString()
            $outG += "Update-Status asks: $($statusBody -match 'Test-WindowHidden') and reads the GPU in a function: $($statusBody -match 'Update-GpuNumbers') | Update-Monitor asks: $($monitorBody -match 'Test-WindowHidden'), reads the RAM at $(([regex]::Matches($monitorBody, 'Update-RamNumbers')).Count) places"
        } catch { $errG = "$_" } finally {
            Remove-Item -LiteralPath Function:\Get-CimInstance -ErrorAction Ignore
            $script:Tray = $keepG.Tray; $script:trayOn = $keepG.On; $script:nvidiaSmi = $keepG.Smi; $script:tick = $keepG.Tick; $script:gpuMem = $keepG.Gpu; $ui.VramText.Text = $keepG.Vram; $script:live = $keepG.Live
        }
    }
    Assert-Check (-not $missTray -and ($outF -join ' ') -ceq 'True/True=True True/False=False False/True=False False/False=False') "a start with -Tray starts hidden only when the icon is there ($($outF -join ' ')$missTrayText)"
    $wantG = 'tray=True hidden=True smi=0 ram reads=0 gpu= ram= bar=GPU memory: before | tray=False hidden=False smi=1 ram reads=1 gpu=1000/2000 ram=1 bar=GPU memory: 1.0 / 2.0 GB | Update-Status asks: False and reads the GPU in a function: True | Update-Monitor asks: False, reads the RAM at 2 places'
    Assert-Check (-not $missTray -and -not $errG -and ($outG -join ' | ') -ceq $wantG) "while the window is hidden, Forge skips the nvidia-smi and the RAM reads and keeps the health check and /metrics ($($outG -join ' | ')$missTrayText$(if ($errG) { " | error: $errG" }))"
    # the picture of the icon is drawn in memory: an orange disc with a letter F, clear outside the disc
    $outH = ''; $errH = ''
    if (-not $missTray) {
        $bmpH = $null; $icoH = $null
        try {
            $bmpH = New-TrayBitmap
            $clear = 0; $ink = 0; $orange = 0
            foreach ($y in 0..($bmpH.Height - 1)) { foreach ($x in 0..($bmpH.Width - 1)) {
                $p = $bmpH.GetPixel($x, $y)
                if ($p.A -eq 0) { $clear++ } elseif ($p.A -gt 200 -and $p.R -lt 90 -and $p.G -lt 90 -and $p.B -lt 90) { $ink++ } elseif ($p.A -gt 250 -and $p.R -gt 230 -and $p.G -gt 110 -and $p.G -lt 160 -and $p.B -lt 90) { $orange++ }
            } }
            $icoH = New-TrayIconImage
            $outH = "size=$($bmpH.Width)x$($bmpH.Height) corner alpha=$($bmpH.GetPixel(0, 0).A) clear>=100:$($clear -ge 100) orange>=300:$($orange -ge 300) letter>=15:$($ink -ge 15) icon=$($icoH.Width)x$($icoH.Height)"
        } catch { $errH = "$_" } finally { if ($bmpH) { $bmpH.Dispose() }; if ($icoH) { $icoH.Dispose() } }
    }
    Assert-Check (-not $missTray -and -not $errH -and $outH -ceq 'size=32x32 corner alpha=0 clear>=100:True orange>=300:True letter>=15:True icon=32x32') "the picture of the tray icon is drawn in memory: an orange disc with an F, clear outside the disc ($outH$missTrayText$(if ($errH) { " | error: $errH" }))"
    # the wiring, read from this file (a timer and the start swallow their errors, and no check starts a real Forge)
    $wireText5 = Get-Content -LiteralPath $PSCommandPath -Raw
    $tickLine5 = [regex]::Match($wireText5, '(?m)^\$timer\.Add_Tick\(.*$').Value
    $wireTimer = $tickLine5 -match 'Update-TrayText'
    $wireStart = $wireText5 -match '(?m)^\[void\]\(Initialize-Tray\)\r?\n\$timer\.Start\(\)\r?\n\$taskTimer\.Start\(\)\r?\ntry \{ Start-ForgeLoop -Hidden:\(Test-StartHidden\) \} finally \{ Remove-TrayIcon \}\r?$'
    $wireRender = ($wireText5 -match '(?sm)^if \(-not \$SmokeTest -and -not \$Snapshot\) \{\r?\n    \$win\.Add_ContentRendered\(\{.*?Start-Check.*?Show-Page ''Setup''.*?\}\)\r?\n\}') -and -not ($wireText5 -match '(?m)^(?!\s).*CheckStartChk.*Start-Check')
    Assert-Check ($wireTimer -and $wireStart -and $wireRender) "the tray is wired: the tooltip follows each second, the icon is made before the loop and removed in a finally, and the check for a new llama.cpp and the jump to Setup wait for the first render, which a start in the tray does not reach until the window shows (timer: $wireTimer | start: $wireStart | render: $wireRender)"
    # Review of pull request #2, finding 1: after a build that failed and a rollback that failed, bin is a mix of
    # two builds. Go back then puts the copy back as a rollback does: the mix is not kept, so Go forward cannot
    # put it back.
    $keepV1 = [pscustomobject]@{ Repo = $script:RepoDir; Gbv = ${function:Get-BuiltVersion}; Failed = @($script:failedDirs) }
    $vRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-goback-test-' + [guid]::NewGuid().ToString('N'))
    $v1 = @{}; $v1Err = ''
    try {
        foreach ($d in 'bin', 'bin.before-update') { New-Item -ItemType Directory -Force -Path (Join-Path $vRoot "build-win\$d") | Out-Null }
        Set-Content -LiteralPath (Join-Path $vRoot 'build-win\bin\llama-server.exe') -Value 'mix' -Encoding ascii
        Set-Content -LiteralPath (Join-Path $vRoot 'build-win\bin.before-update\llama-server.exe') -Value 'old' -Encoding ascii
        Write-CopyManifest (Join-Path $vRoot 'build-win\bin.before-update')
        $script:RepoDir = $vRoot; ${function:Get-BuiltVersion} = { $null }
        Set-Content -LiteralPath (Get-RestoreMark) -Value 'mark' -Encoding ascii
        $v1.Needed = Test-RestoreNeeded
        Start-GoBack -Confirmed
        $v1.Bin = (Get-Content -LiteralPath (Join-Path $vRoot 'build-win\bin\llama-server.exe') -Raw).Trim()
        $v1.Went = Test-Path -LiteralPath (Join-Path $vRoot 'build-win\bin.went-back')
        $v1.Mark = Test-RestoreNeeded
        Start-GoForward -Confirmed
        $v1.After = (Get-Content -LiteralPath (Join-Path $vRoot 'build-win\bin\llama-server.exe') -Raw).Trim()
    } catch { $v1Err = "$_" } finally {
        ${function:Get-BuiltVersion} = $keepV1.Gbv; [void]$script:failedDirs.Remove($vRoot); $script:RepoDir = $keepV1.Repo; Set-ServerExe
        try { Update-Versions } catch { }
        Remove-Item -LiteralPath $vRoot -Recurse -Force -ErrorAction Ignore
    }
    Assert-Check (-not $v1Err -and $v1.Needed -and $v1.Bin -ceq 'old' -and -not $v1.Went -and -not $v1.Mark -and $v1.After -ceq 'old') "go back from a mix of two builds does not keep the mix for Go forward (bin after Go back: [$($v1.Bin)] | the mix kept as bin.went-back: $($v1.Went) | mark left: $($v1.Mark) | bin after Go forward: [$($v1.After)]$(if ($v1Err) { " | error: $v1Err" }))"
    # Findings 2 and the speed test nits: the next load starts only after the server of the load before ended and
    # its last lines are gone; a server that ends during the question is a set that does not fit; the table has
    # one number format; a cancelled test offers no set.
    $keepV2 = [pscustomobject]@{ Runner = $script:testRunner; Test = $script:speedTest; Best = $script:speedBest; For = $script:speedFor; Done = $script:speedDoneText; Cts = $script:testCts
        Text = $ui.SpeedTestText.Text; Box = $ui.SpeedTestBox.Text; BoxV = $ui.SpeedTestBox.Visibility; UseV = $ui.SpeedTestUseBtn.Visibility; CanV = $ui.SpeedTestCancelBtn.Visibility; Cul = [System.Globalization.CultureInfo]::CurrentCulture }
    $v2 = @{}; $v2Err = ''
    try {
        $script:v2Log = [System.Collections.Generic.List[string]]::new(); $script:v2AtStart = -1
        $fake2 = [pscustomobject]@{ Running = $true; ExitCode = 1; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new(); P = $null }
        $fake2.P = [pscustomobject]@{ Id = 4244 } | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value { param($ms) $script:v2Log.Add('wait'); $true } -PassThru
        $fake2 | Add-Member -MemberType ScriptMethod -Name Stop -Value { $script:v2Log.Add('stop'); $this.Lines.Enqueue('old server: buffer size = 999.00 MiB') }
        $fake2 | Add-Member -MemberType ScriptMethod -Name WaitOutput -Value { param($ms) $script:v2Log.Add('output') }
        $fake2 | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) $script:v2Log.Add('start'); $script:v2AtStart = $this.Lines.Count }
        $script:testRunner = $fake2
        $script:speedTest = New-SpeedTestState 'C:\x\llama-server.exe' 'C:\m\x.gguf' '4096' ([string[]]@('-m', 'C:\m\x.gguf', '-c', '4096')) '' $false $true '99' '0'
        $cts2 = [System.Threading.CancellationTokenSource]::new(); $script:testCts = $cts2
        Start-NextSpeedLoad
        $v2.Order = $script:v2Log -join ' '; $v2.AtStart = $script:v2AtStart; $v2.Cancelled = $cts2.IsCancellationRequested
        # the server ends during the question
        $script:speedTest.Ask = [System.Threading.Tasks.Task]::FromException[System.Net.Http.HttpResponseMessage]([System.Exception]::new('the connection ended')); $script:speedTest.Asked = Get-Date
        $fake2.Running = $false
        Update-SpeedTest
        $r0 = $script:speedTest.Rows[0]; $v2.Died = "$($r0.Loaded) $($r0.Why)"
        # a row with speeds, shown with the German number format of Windows
        $setV2 = [SpeedSet]::new(); $setV2.Kind = 'yours'; $setV2.Ngl = '99'; $setV2.Moe = '32'; $setV2.UBatch = '512'; $setV2.Kv = 'f16'; $setV2.FitTargetMiB = -1
        Add-SpeedRow $setV2 $true '' 30.5 655.4 11673.6
        [System.Globalization.CultureInfo]::CurrentCulture = 'de-DE'
        Show-SpeedTable 'x'
        [System.Globalization.CultureInfo]::CurrentCulture = $keepV2.Cul
        $v2.Table = [bool]($ui.SpeedTestBox.Text -match '30\.5 t/s.*655\.4.*11\.4 GB') -and -not ($ui.SpeedTestBox.Text -match '30,5')
        # Cancel offers no set
        Stop-SpeedTest
        $v2.Offer = [bool]$script:speedBest -or [string]$ui.SpeedTestUseBtn.Visibility -eq 'Visible'
    } catch { $v2Err = "$_" } finally {
        [System.Globalization.CultureInfo]::CurrentCulture = $keepV2.Cul
        $script:testRunner = $keepV2.Runner; $script:speedTest = $keepV2.Test; $script:speedBest = $keepV2.Best; $script:speedFor = $keepV2.For; $script:speedDoneText = $keepV2.Done; $script:testCts = $keepV2.Cts
        $ui.SpeedTestText.Text = $keepV2.Text; $ui.SpeedTestBox.Text = $keepV2.Box; $ui.SpeedTestBox.Visibility = $keepV2.BoxV; $ui.SpeedTestUseBtn.Visibility = $keepV2.UseV; $ui.SpeedTestCancelBtn.Visibility = $keepV2.CanV
    }
    Assert-Check (-not $v2Err -and $v2.Order -ceq 'stop wait output start' -and $v2.AtStart -eq 0 -and $v2.Cancelled) "the next load of the speed test starts after the server before ended and its lines are gone (order: [$($v2.Order)], want [stop wait output start] | old lines at the start: $($v2.AtStart) | question cancelled: $($v2.Cancelled)$(if ($v2Err) { " | error: $v2Err" }))"
    Assert-Check (-not $v2Err -and $v2.Died -ceq 'False the server stopped during the question' -and $v2.Table -and $v2.Offer -eq $false) "the speed test: a server that ends during the question does not fit, the table has one number format, and Cancel offers no set (row: [$($v2.Died)] | table: $($v2.Table) | a set offered after Cancel: $($v2.Offer)$(if ($v2Err) { " | error: $v2Err" }))"
    # B3 (nit 6 of the review of 25a830f): the summary of a test with no marked set says what happened. No set loaded:
    # the text of before. A set loaded but none gave a speed: it says so, with the reason of the first such row, and it
    # never says that the sets loaded (some may not have: round 2 of Part B).
    $keepB3 = [pscustomobject]@{ Test = $script:speedTest; Best = $script:speedBest; For = $script:speedFor; Done = $script:speedDoneText; Text = $ui.SpeedTestText.Text; Box = $ui.SpeedTestBox.Text; Use = $ui.SpeedTestUseBtn.Visibility; Cancel = $ui.SpeedTestCancelBtn.Visibility }
    $b3 = [ordered]@{}; $b3Err = ''
    try {
        $b3Set = [SpeedSet]::new(); $b3Set.Kind = 'fitted'; $b3Set.Ngl = 'auto'; $b3Set.Moe = '0'; $b3Set.UBatch = '512'; $b3Set.Kv = 'f16'; $b3Set.FitTargetMiB = 1024
        $script:speedTest = New-SpeedTestState 'x.exe' 'C:\m\B3-Q4.gguf' '512' @() '' $false $true 'auto' '0'
        Add-SpeedRow $b3Set $false 'Likely cause: out of memory.'
        Complete-SpeedTest; $b3.NoneLoaded = $script:speedDoneText
        $script:speedTest = New-SpeedTestState 'x.exe' 'C:\m\B3-Q4.gguf' '512' @() '' $false $true 'auto' '0'
        Add-SpeedRow $b3Set $false 'Likely cause: out of memory.'
        Add-SpeedRow $b3Set $true 'the answer had no timings' 0 0 5120
        Add-SpeedRow $b3Set $true 'no answer in 3 minutes' 0 0 5120
        Complete-SpeedTest; $b3.LoadedNoSpeed = $script:speedDoneText
        # a set that loaded and whose answers gave the speed 0: a measured row with the reason '' (round 2 of Part B)
        $script:speedTest = New-SpeedTestState 'x.exe' 'C:\m\B3-Q4.gguf' '512' @() '' $false $true 'auto' '0'
        Add-SpeedRow $b3Set $true '' 0 0 5120 $null @(0.0, 0.0, 0.0)
        Complete-SpeedTest; $b3.SpeedZero = $script:speedDoneText
        # an answer whose timings have no generation speed gave no speed (not the speed 0): it is an answer with no
        # timings (a finding of the stop-time review of d3b1401)
        $b3.NoGenField = [string](Read-SpeedTimings '{"timings":{"prompt_per_second":600.5}}')
        $b3.GenZero = [string](Read-SpeedTimings '{"timings":{"prompt_per_second":600.5,"predicted_per_second":0}}').Gen
    } catch { $b3Err = "$_" } finally {
        $script:speedTest = $keepB3.Test; $script:speedBest = $keepB3.Best; $script:speedFor = $keepB3.For; $script:speedDoneText = $keepB3.Done
        $ui.SpeedTestText.Text = $keepB3.Text; $ui.SpeedTestBox.Text = $keepB3.Box; $ui.SpeedTestUseBtn.Visibility = $keepB3.Use; $ui.SpeedTestCancelBtn.Visibility = $keepB3.Cancel
    }
    $b3Want = [ordered]@{ NoneLoaded = 'The test is complete. No set loaded at this context size.'
        LoadedNoSpeed = 'The test is complete. No set gave a speed. The test question failed: the answer had no timings.'
        SpeedZero = 'The test is complete. No set gave a speed. The answers of the test question gave a speed of 0.'
        NoGenField = ''; GenZero = '0' }
    $b3Diff = @($b3Want.Keys | Where-Object { [string]$b3[$_] -cne $b3Want[$_] } | ForEach-Object { "$_ [$($b3[$_])], want [$($b3Want[$_])]" })
    Assert-Check (-not $b3Err -and $b3Diff.Count -eq 0) "the summary of a speed test with no marked set says whether a set loaded, and why no set gave a speed (B3; differs: $($b3Diff -join ' ; ')$(if ($b3Err) { " | error: $b3Err" }))"
    # Part D (LC-1.6): at Ready the State card gives the GPU memory that the server took (Show-GpuTook, called by
    # Update-Status after Set-State Ready): the free GPU memory before the start minus at Ready. Under 85 percent of
    # TestGpuMiB of the record of the model it says that less of the model is on the GPU. The record of the last start
    # keeps the number (GpuTookMiB), and its copy shows it. Stand-ins for the two readings; no window shows.
    $keepGt = [pscustomobject]@{ Facts = ${function:Get-MemoryFacts}; StartFacts = $script:startFacts; Ms = $script:modelSettings; Model = $script:loadModel; Last = $script:lastLaunch; State = $script:state; StateText = $ui.StateText.Text }
    $gt = [ordered]@{}; $gtErr = ''
    try {
        $gtModel = 'C:\m\Gt-Q4.gguf'; $script:loadModel = $gtModel
        ${function:Get-MemoryFacts} = { $f = [MemoryFacts]::new(); $f.GpuFreeMiB = $script:gtAfter; $f.GpuTotalMiB = 12227; $f.GpuCount = $script:gtCount; $f }
        $gtBefore = { param($free) $f = [MemoryFacts]::new(); $f.GpuFreeMiB = $free; $f.GpuTotalMiB = 12227; $f }
        $gtRec = { param($test) $script:modelSettings = @{}; if ($null -ne $test) { $r = [pscustomobject]@{ Ctx = '4096'; TestGpuMiB = $test; CommitByMode = '' }; $script:modelSettings[$gtModel] = $r } }
        $gtCase = { param($name, $before, $after, $test, $count = 1)
            & $gtRec $test; $script:startFacts = & $gtBefore $before; $script:gtAfter = $after; $script:gtCount = $count
            New-LaunchRecord 'Start' 'llama-server.exe -m x' $script:startFacts
            Set-State 'Ready' 'Ready'; Show-GpuTook
            $gt[$name] = "$($ui.GpuTookText.Visibility) | $($ui.GpuTookText.Text) | record: $($script:lastLaunch.GpuTookMiB)" }
        & $gtCase 'no record' 11035 1106 $null
        & $gtCase 'under 85' 11035 1106 '12000'
        & $gtCase 'over 85' 11035 1106 '11000'
        & $gtCase 'no number' -1 -1 '12000'
        & $gtCase 'no number now' 11035 -1 '12000'
        & $gtCase 'no number before' -1 1106 '12000'
        & $gtCase 'not digits' 11035 1106 'abc'
        # review of pull request #3, item 3: nvidia-smi gives the free memory of the first card only, and TestGpuMiB is
        # the sum of the buffers of all the cards. With two cards the numbers do not compare: no text, no number.
        & $gtCase 'two cards' 11035 1106 '12000' 2
        & $gtCase 'before the copy' 11035 1106 '12000'
        $gt.CopyLine = [string]((Format-LastLaunch) -split "`n" | Where-Object { $_ -match 'GPU memory' })
        Set-State 'Stopped' 'Stopped'; $gt.Stopped = [string]$ui.GpuTookText.Visibility
        $gt.Called = [bool](${function:Update-Status}.ToString() -match "Set-State 'Ready'[^\n]*\n\s*if \(-not \`$script:external\) \{ Show-GpuTook \}")
    } catch { $gtErr = "$_" } finally {
        ${function:Get-MemoryFacts} = $keepGt.Facts; $script:startFacts = $keepGt.StartFacts; $script:modelSettings = $keepGt.Ms; $script:loadModel = $keepGt.Model; $script:lastLaunch = $keepGt.Last
        Set-State $keepGt.State $keepGt.StateText
    }
    $gtWarn = 'The server took 9.7 GB of GPU memory. Less of the model is on the GPU than at the speed test: 9.7 GB now, 11.7 GB then. Another program can hold GPU memory, or the settings changed.'
    $gtWant = [ordered]@{ 'no record' = 'Visible | The server took 9.7 GB of GPU memory. | record: 9929'; 'under 85' = "Visible | $gtWarn | record: 9929"
        'over 85' = 'Visible | The server took 9.7 GB of GPU memory. | record: 9929'; 'no number' = 'Collapsed |  | record: '; 'no number now' = 'Collapsed |  | record: '; 'no number before' = 'Collapsed |  | record: '; 'not digits' = 'Visible | The server took 9.7 GB of GPU memory. | record: 9929'; 'two cards' = 'Collapsed |  | record: '
        'before the copy' = "Visible | $gtWarn | record: 9929"; CopyLine = 'GPU memory at Ready: the server took 9.7 GB'; Stopped = 'Collapsed'; Called = 'True' }
    $gtDiff = @($gtWant.Keys | Where-Object { [string]$gt[$_] -cne [string]$gtWant[$_] } | ForEach-Object { "$_ [$($gt[$_])], want [$($gtWant[$_])]" })
    Assert-Check (-not $gtErr -and $gtDiff.Count -eq 0) "at Ready the State card gives the GPU memory that the server took, and warns under 85 percent of the speed test (LC-1.6; error: [$gtErr] | differs: $($gtDiff -join ' ; '))"
    # The nits of the settings: a record with -1 comes back; Saved keeps its text; a context of 11 digits does not
    # stop the Connect card; a downloaded program file is checked before it is started; the 300 ms timer reads
    # the copy only while the Update page shows.
    $keepV3 = [pscustomobject]@{ Ctx = $ui.CtxBox.Text; Tpb = ${function:Test-PreviousBuild}; Vis = $ui.PageUpdate.Visibility }
    $v3 = @{}; $v3Err = ''
    try {
        $rec3 = '{"C:\\\\m\\\\a.gguf":{"Ctx":"4096","Ngl":"-1","Moe":"","Threads":"-1","UBatch":"","Fa":"True","CacheTypeK":"","CacheTypeV":"","Saved":"2026-12-09T10:00:00.0000000Z"}}' | ConvertFrom-Json
        $got3 = Read-ModelSettings $rec3
        $one3 = @($got3.Values)[0]
        $v3.Neg = "$($got3.Count) $($one3.Ngl) $($one3.Threads)"; $v3.Saved = [string]$one3.Saved
        $v3.Bad = "$(Test-ModelSetValue '--1') $(Test-ModelSetValue '-') $(Test-ModelSetValue '-x')"
        $ui.CtxBox.Text = '99999999999'
        $v3.Facts = try { [string](Get-ConnectFacts).OneRequest } catch { "threw: $_" }
        $ui.CtxBox.Text = $keepV3.Ctx
        $body3 = ${function:Complete-ProgramsDownload}.ToString(); $i1 = $body3.IndexOf('Test-ProgramFile $exe'); $i2 = $body3.IndexOf('Get-ToolLine $exe')
        $v3.Pe = $i1 -ge 0 -and $i2 -gt $i1
        $script:v3Calls = 0; ${function:Test-PreviousBuild} = { $script:v3Calls++; $false }
        $ui.PageUpdate.Visibility = 'Collapsed'; Update-GoBackBtn -Timer; $v3.Hidden = $script:v3Calls
        $ui.PageUpdate.Visibility = 'Visible'; Update-GoBackBtn -Timer; $v3.Shown = $script:v3Calls
        $v3.Wired = [bool]((Get-Content -LiteralPath $PSCommandPath -Raw) -match 'try \{ Update-GoBackBtn -Timer \} catch')
    } catch { $v3Err = "$_" } finally {
        $ui.CtxBox.Text = $keepV3.Ctx; ${function:Test-PreviousBuild} = $keepV3.Tpb; $ui.PageUpdate.Visibility = $keepV3.Vis
        try { Update-GoBackBtn } catch { }
    }
    Assert-Check (-not $v3Err -and $v3.Neg -ceq '1 -1 -1' -and $v3.Saved -ceq '2026-12-09T10:00:00.0000000Z' -and $v3.Bad -ceq 'False False False' -and $v3.Facts -ceq '0' -and $v3.Pe -and $v3.Hidden -eq 0 -and $v3.Shown -eq 1 -and $v3.Wired) "the review nits: a record with -1 comes back with the text of its time, a context of 11 digits gives no number, a downloaded program is checked before its start, and the timer reads the copy only on the Update page (record: [$($v3.Neg)] | Saved: [$($v3.Saved)] | not values: [$($v3.Bad)] | one request: [$($v3.Facts)] | checked first: $($v3.Pe) | reads hidden $($v3.Hidden), shown $($v3.Shown), wired $($v3.Wired)$(if ($v3Err) { " | error: $v3Err" }))"
    # Review of pull request #2, round 2, finding 1: a hard end of Forge (the console of Start-Forge.cmd closed, a
    # kill) left llama-server running. The server and the test server join a job that kills them when its last
    # handle closes, so they end with Forge. The check uses a job of its own and a harmless child (a pwsh that
    # sleeps) through the real Start of LlamaProcRunner: it never starts llama-server, and Forge's job stays open.
    $j1 = @{}; $j1Err = ''; $j1Job = $null; $j1Run = $null
    try {
        $j1.Shared = [bool]($script:killJob -and $runner.OnStart -and $script:testRunner.OnStart -and [object]::ReferenceEquals($runner.OnStart.Target, $script:killJob) -and [object]::ReferenceEquals($script:testRunner.OnStart.Target, $script:killJob))
        $j1.Task = $null -eq $task.OnStart
        $j1.Flag = [bool]$script:killJob.KillOnClose
        $j1Job = [LlamaKillJob]::new()
        $j1Run = [LlamaProcRunner]::new(); $j1Run.OnStart = $j1Job.Hook
        $j1Run.Start((Get-Process -Id $PID).Path, [string[]]@('-NoProfile', '-NonInteractive', '-Command', 'Start-Sleep -Seconds 30'), [System.IO.Path]::GetTempPath(), '')
        $j1.In = $j1Job.Contains($j1Run.P); $j1.JobError = $j1Run.JobError
        Start-Sleep -Milliseconds 300
        $j1.Before = $j1Run.Running
        $j1Job.Close()
        $j1.Ended = $j1Run.P.WaitForExit(5000)
    } catch { $j1Err = "$_" } finally {
        try { if ($j1Run -and $j1Run.Running) { $j1Run.P.Kill($true) } } catch { }
        try { if ($j1Job) { $j1Job.Close() } } catch { }
    }
    Assert-Check (-not $j1Err -and $j1.Shared -and $j1.Task -and $j1.Flag -and $j1.In -and -not $j1.JobError -and $j1.Before -and $j1.Ended) "the server and the test server end with Forge however it ends: they join a job that kills them when it closes, the step runner does not (the two server runners use Forge's job: $($j1.Shared) | the step runner has none: $($j1.Task) | kill on close: $($j1.Flag) | a child in the job: $($j1.In)$(if ($j1.JobError) { " [$($j1.JobError)]" }) | ran: $($j1.Before) | ended when the job closed: $($j1.Ended)$(if ($j1Err) { " | error: $j1Err" }))"
    # The same finding: when Windows refuses the job (Bitdefender refused such a block once), Forge starts as before,
    # the runners get no hook, and one log line says so. A stand-in takes the place of the load.
    $j2 = @{}; $j2Err = ''
    $keepJ2 = [pscustomobject]@{ Job = $script:killJob; Hook = $runner.OnStart; THook = $script:testRunner.OnStart; Note = $script:killJobNote }
    try {
        $logBeforeJ2 = $ui.LogBox.Text.Length
        Initialize-KillJob { throw 'refused (a stand-in of the check)' }
        $j2.Job = $null -eq $script:killJob
        $j2.Hooks = $null -eq $runner.OnStart -and $null -eq $script:testRunner.OnStart -and $null -eq $task.OnStart
        $j2.Log = $ui.LogBox.Text.Substring($logBeforeJ2).Trim()
        # a start with no hook still works
        $j2Run = [LlamaProcRunner]::new()
        $j2Run.Start($env:ComSpec, [string[]]@('/d', '/c', 'exit 0'), [System.IO.Path]::GetTempPath(), '')
        $j2.Ran = $j2Run.P.WaitForExit(5000) -and -not $j2Run.JobError
    } catch { $j2Err = "$_" } finally {
        $script:killJob = $keepJ2.Job; $script:killJobNote = $keepJ2.Note
        try { $runner.OnStart = $keepJ2.Hook; $script:testRunner.OnStart = $keepJ2.THook } catch { }
    }
    Assert-Check (-not $j2Err -and $j2.Job -and $j2.Hooks -and $j2.Ran -and $j2.Log -match 'does not end by itself when the console of Forge is closed' -and $j2.Log -match 'refused \(a stand-in of the check\)') "when Windows refuses the job, Forge starts as before and says so in one log line (no job: $($j2.Job) | no hooks: $($j2.Hooks) | a start with no hook: $($j2.Ran) | log: [$($j2.Log)]$(if ($j2Err) { " | error: $j2Err" }))"
    # Review of pull request #2, round 2, finding 2: after a build that failed and a rollback that failed, bin is a
    # mix of two builds. The Setup test and the speed test refuse then, as Start does. Stand-ins: the mark, the
    # program (a folder) and the test runner, so nothing can start.
    $keepR2 = [pscustomobject]@{ Trn = ${function:Test-RestoreNeeded}; Twr = ${function:Test-WorkRuns}; Sse = ${function:Set-ServerExe}; Exe = $script:ServerExe; Runner = $script:testRunner
        State = $script:state; SetupText = $ui.SetupText.Text; SpeedText = $ui.SpeedTestText.Text }
    $r2 = @{}; $r2Err = ''
    try {
        $script:r2Starts = 0
        $fakeR2 = [pscustomobject]@{ Running = $false; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new(); P = $null; OnStart = $null }
        $fakeR2 | Add-Member -MemberType ScriptMethod -Name Start -Value { param($exe, $arguments, $cwd, $key, $envs) $script:r2Starts++ }
        $fakeR2 | Add-Member -MemberType ScriptMethod -Name Stop -Value { }
        $script:testRunner = $fakeR2
        ${function:Test-RestoreNeeded} = { $true }; ${function:Test-WorkRuns} = { $false }; ${function:Set-ServerExe} = { }
        $script:ServerExe = [System.IO.Path]::GetTempPath()
        Set-State 'Stopped' 'Stopped'
        Start-SetupTest 'C:\forge-no-such-model.gguf'
        $r2.Setup = $ui.SetupText.Text; $r2.SetupRuns = $null -ne $script:test
        Start-SpeedTest
        $r2.Speed = $ui.SpeedTestText.Text; $r2.SpeedRuns = $null -ne $script:speedTest
        $r2.Starts = $script:r2Starts
    } catch { $r2Err = "$_" } finally {
        if ($script:speedTest) { try { Stop-SpeedTest } catch { }; $script:speedTest = $null }
        if ($script:test) { $script:test = $null; $script:setupBusy = $false }
        ${function:Test-RestoreNeeded} = $keepR2.Trn; ${function:Test-WorkRuns} = $keepR2.Twr; ${function:Set-ServerExe} = $keepR2.Sse; $script:ServerExe = $keepR2.Exe; $script:testRunner = $keepR2.Runner
        Set-State $keepR2.State $keepR2.State; $ui.SetupText.Text = $keepR2.SetupText; $ui.SpeedTestText.Text = $keepR2.SpeedText
    }
    $r2Want = 'Not started: the last build failed and the old programs could not be put back. Press Build again on the Update tab.'
    Assert-Check (-not $r2Err -and $r2.Setup -ceq $r2Want -and $r2.Speed -ceq $r2Want -and -not $r2.SetupRuns -and -not $r2.SpeedRuns -and $r2.Starts -eq 0) "the Setup test and the speed test refuse a bin that is a mix of two builds, as Start does (Setup: [$($r2.Setup)] | speed test: [$($r2.Speed)] | a test runs: $($r2.SetupRuns) $($r2.SpeedRuns) | starts: $($r2.Starts)$(if ($r2Err) { " | error: $r2Err" }))"
    # Review of pull request #2, round 2, finding 3: only a refusal of /slots (401, 403, 404, 501) stops the requests
    # until the next start. Another code (a 503) shows a note, the next round asks again, and the next answer clears
    # the note; a time with no work clears it too, but never the note of a refusal.
    $keepQ3 = [pscustomobject]@{ Live = $script:live; SlotsOff = $script:slotsOff }
    $q3 = @{}; $q3Err = ''
    try {
        $script:slotsOff = $false; $script:live = New-LiveNumbers
        Receive-Slots @('503', '{"error":{"code":503,"message":"Loading model","type":"unavailable_error"}}')
        $q3.Busy = "$($script:slotsOff) [$($script:live.SlotsNote)]"
        Receive-Slots @('200', $sampleSlotsBusy)
        $q3.Back = "[$($script:live.SlotsNote)] $(Format-SlotsText $script:live.Slots)"
        Receive-Slots @('503', 'x'); [void](Receive-Metrics @('200', $sampleMetricsIdle))
        $q3.Idle = "[$($script:live.SlotsNote)]"
        Receive-Slots @('404', '{"error":{"code":404,"message":"Not found","type":"not_found_error"}}')
        [void](Receive-Metrics @('200', $sampleMetricsIdle))
        $q3.Off = "$($script:slotsOff) [$($script:live.SlotsNote)]"
    } catch { $q3Err = "$_" } finally { $script:live = $keepQ3.Live; $script:slotsOff = $keepQ3.SlotsOff }
    $q3Ok = -not $q3Err -and $q3.Busy -match '^False \[Slots: not shown now, the server answered HTTP 503\. Forge asks again\.\]$' -and $q3.Back -ceq '[] Slots: 1 busy, 3 idle. The busy slot holds 21,904 of 64,768 tokens.' -and $q3.Idle -ceq '[]' -and $q3.Off -match '^True \[Slots: not shown, the server answered HTTP 404'
    Assert-Check $q3Ok "only a refusal of /slots stops its requests until the next start; another answer shows a note and the next round asks again (HTTP 503: [$($q3.Busy)] | the next answer: [$($q3.Back)] | no work: [$($q3.Idle)] | HTTP 404: [$($q3.Off)]$(if ($q3Err) { " | error: $q3Err" }))"
    # Review of pull request #2, round 2, finding 4: a round with no answer waits 30 s, and the card and the bar say
    # that the numbers are old until the next answer. The end of a connection that the server ended (Spent) is no
    # failure: no wait, no note. Stand-ins: the server of this window and the connection; nothing is asked.
    $keepQ4 = [pscustomobject]@{ Live = $script:live; State = $script:state; External = $script:external; Active = $script:activePort; Runner = $script:runner; Stats = $script:stats; Round = $script:statsRound
        Tick = $script:tick; Next = $script:statsNext; Blocked = $script:speedBlocked; SlotsOff = $script:slotsOff; Gpu = $script:gpuMem; Hidden = $script:hidden }
    $q4 = @{}; $q4Err = ''
    try {
        $script:runner = [pscustomobject]@{ Running = $true; P = $null; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new() }
        Set-State 'Ready' 'Ready'; $script:external = $false; $script:activePort = '8123'; $script:speedBlocked = $false; $script:slotsOff = $false; $script:gpuMem = $null; $script:hidden = 0
        $script:live = New-LiveNumbers; $script:live.Gen = 36.2; $script:live.Prompt = 655.1
        $noAnswer = [System.Threading.Tasks.Task]::FromResult([string[]]@('0', ''))
        $mkStats = { param($spent) [pscustomobject]@{ Spent = $spent } | Add-Member -MemberType ScriptMethod -Name Dispose -Value { } -PassThru }
        $script:tick = 100; $script:stats = & $mkStats $false; $script:statsRound = [pscustomobject]@{ Kind = 'slots'; Task = $noAnswer }
        Update-Monitor
        $q4.Wait = $script:statsNext - $script:tick; $q4.Text = $ui.LiveText.Text; $q4.Bar = $ui.SpeedText.Text
        [void](Receive-Metrics @('200', $sampleMetricsIdle)); Show-Live
        $q4.After = $ui.LiveText.Text
        $script:statsNext = 0; $script:stats = & $mkStats $true; $script:statsRound = [pscustomobject]@{ Kind = 'metrics'; Task = $noAnswer }
        Update-Monitor
        $q4.SpentWait = $script:statsNext; $q4.SpentText = $ui.LiveText.Text
    } catch { $q4Err = "$_" } finally {
        $script:live = $keepQ4.Live; $script:external = $keepQ4.External; $script:activePort = $keepQ4.Active; $script:runner = $keepQ4.Runner; $script:stats = $keepQ4.Stats; $script:statsRound = $keepQ4.Round
        $script:tick = $keepQ4.Tick; $script:statsNext = $keepQ4.Next; $script:speedBlocked = $keepQ4.Blocked; $script:slotsOff = $keepQ4.SlotsOff; $script:gpuMem = $keepQ4.Gpu; $script:hidden = $keepQ4.Hidden
        Set-State $keepQ4.State $keepQ4.State
    }
    $q4Old = 'Generation 36.2 t/s   Prompt 655.1 t/s   (old: the server did not answer. Forge asks again in 30 s.)'
    $q4Ok = -not $q4Err -and $q4.Wait -eq 30 -and $q4.Text -ceq $q4Old -and $q4.Bar -ceq 'Speed: generation 36.2 t/s, prompt 655.1 t/s (old)' -and $q4.After -ceq 'Generation 36.2 t/s   Prompt 655.1 t/s' -and $q4.SpentWait -eq 0 -and $q4.SpentText -ceq 'Generation 36.2 t/s   Prompt 655.1 t/s'
    Assert-Check $q4Ok "a round with no answer waits 30 s and says that the numbers are old until the next answer; the end of a connection does not (wait: $($q4.Wait), want 30 | card: [$($q4.Text)] | bar: [$($q4.Bar)] | after the next answer: [$($q4.After)] | a connection that ended: wait $($q4.SpentWait), [$($q4.SpentText)]$(if ($q4Err) { " | error: $q4Err" }))"
    # Finding 4 of round 2, also in the tray and after a round that threw: the header of the tray menu marks old
    # numbers, and a failure in Update-Monitor (it waits 30 s too) marks them old. Stand-ins: the server and the
    # checked connection (it throws); nothing is asked.
    $keepQ5 = [pscustomobject]@{ Live = $script:live; State = $script:state; External = $script:external; Active = $script:activePort; Runner = $script:runner; Stats = $script:stats; Round = $script:statsRound
        Tick = $script:tick; Next = $script:statsNext; Blocked = $script:speedBlocked; Occ = ${function:Open-CheckedConnection}; SleepOld = $script:statsSleepOld }
    $q5 = @{}; $q5Err = ''
    try {
        $script:runner = [pscustomobject]@{ Running = $true; P = $null; Lines = [System.Collections.Concurrent.ConcurrentQueue[string]]::new() }
        Set-State 'Ready' 'Ready'; $script:external = $false; $script:activePort = '8123'; $script:speedBlocked = $false; $script:statsSleepOld = $false
        $script:live = New-LiveNumbers; $script:live.Gen = 36.2
        $q5.Fresh = Get-TrayHeader
        $script:live.Old = $true; $q5.Old = Get-TrayHeader; $script:live.Old = $false
        ${function:Open-CheckedConnection} = { throw 'a stand-in of the check' }
        $script:stats = $null; $script:statsRound = $null; $script:tick = 100; $script:statsNext = 0
        Update-Monitor
        $q5.Wait = $script:statsNext - $script:tick; $q5.Thrown = $script:live.Old
    } catch { $q5Err = "$_" } finally {
        $script:live = $keepQ5.Live; $script:external = $keepQ5.External; $script:activePort = $keepQ5.Active; $script:runner = $keepQ5.Runner; $script:stats = $keepQ5.Stats; $script:statsRound = $keepQ5.Round
        $script:tick = $keepQ5.Tick; $script:statsNext = $keepQ5.Next; $script:speedBlocked = $keepQ5.Blocked; ${function:Open-CheckedConnection} = $keepQ5.Occ; $script:statsSleepOld = $keepQ5.SleepOld
        Set-State $keepQ5.State $keepQ5.State
    }
    $q5Dot = [string][char]0x00B7
    $q5Ok = -not $q5Err -and $q5.Fresh -ceq "Forge $q5Dot server runs $q5Dot 36 t/s" -and $q5.Old -ceq "Forge $q5Dot server runs $q5Dot 36 t/s (old)" -and $q5.Wait -eq 30 -and $q5.Thrown -eq $true
    Assert-Check $q5Ok "the tray marks old numbers, and a round that failed marks them old too (tray: [$($q5.Fresh)], old: [$($q5.Old)] | a round that threw: wait $($q5.Wait), old $($q5.Thrown)$(if ($q5Err) { " | error: $q5Err" }))"
    # B1 (nit 3 of the review of 25a830f): the rule of the three checks that need the loaded DLL. On GitHub
    # (GITHUB_ACTIONS is 'true') the DLL is demanded, so a DLL that is not used fails there; on a computer where it
    # cannot be used (an older PowerShell, a scanner) the three checks that need it loaded (the two below, and the
    # load check of the build script, B2) are one skipped part with the reason. The cases of
    # the rule run on every computer, so its mutants fail also where the DLL loads.
    $nmCases = [ordered]@{}; $nmErr = ''
    try { foreach ($nmC in @(@('lib', $false), @('lib', $true), @('source', $true), @('source', $false))) { $nmCases["$($nmC[0]) demanded=$($nmC[1])"] = Get-NativeCheckMode $nmC[0] $nmC[1] } } catch { $nmErr = "$_" }
    $nmWant = [ordered]@{ 'lib demanded=False' = 'check'; 'lib demanded=True' = 'check'; 'source demanded=True' = 'check'; 'source demanded=False' = 'skip' }
    $nmDiff = @($nmWant.Keys | Where-Object { [string]$nmCases[$_] -cne $nmWant[$_] } | ForEach-Object { "$_ [$($nmCases[$_])], want [$($nmWant[$_])]" })
    Assert-Check (-not $nmErr -and $nmDiff.Count -eq 0) "the checks of the loaded DLL run where it loaded and on GitHub, and are one skipped part elsewhere (B1; differs: $($nmDiff -join ' ; ')$(if ($nmErr) { " | error: $nmErr" }))"
    $nmMode = Get-NativeCheckMode $script:nativeFrom ($env:GITHUB_ACTIONS -eq 'true')
    if ($nmMode -eq 'skip') { Skip-SelfPart 'the three checks that need a DLL that this PowerShell can load' $script:nativeError }
    # Round 3 (Bryan, 2026-12-10): Forge's C# comes from lib\Forge.Native.dll, a .NET SDK build of src\, so a normal
    # start compiles nothing (a virus scanner refused some of it compiled in memory). Each class is from that file.
    $n1Dll = Join-Path $lib 'Forge.Native.dll'
    $n1Loc = foreach ($n1T in 'LlamaProcRunner', 'LlamaLoadProgress', 'LlamaStats', 'LlamaKillJob', 'LlamaGui.FinalPath', 'FitReport', 'FitDevice', 'LoadDiagnosis', 'LoadLog', 'MemoryFacts', 'LaunchLimits', 'LaunchCheck', 'LaunchFacts', 'LaunchProblem', 'Severity', 'SpeedPlan', 'SpeedSet', 'SpeedRow') { $n1Ty = $n1T -as [type]; "$n1T=$(if ($n1Ty) { $n1Ty.Assembly.Location } else { 'none' })" }
    $n1Bad = @($n1Loc | Where-Object { ($_ -split '=', 2)[1] -ne $n1Dll })
    if ($nmMode -eq 'check') { Assert-Check ($script:nativeFrom -eq 'lib' -and $n1Bad.Count -eq 0) "the C# of Forge comes from lib\Forge.Native.dll, so a normal start compiles nothing (from: [$($script:nativeFrom)] | .NET $([Environment]::Version) | not from the DLL: [$($n1Bad -join ' ')]$(if ($script:nativeError) { " | $($script:nativeError)" }))" }
    # The DLL matches the source: the hash that the build wrote beside it equals the hash of src\ now. Line ends do
    # not count (a checkout can give CRLF); a change of a .cs file or of the project file counts.
    $n2 = @{}; $n2Err = ''; $n2Dir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-native-test-' + [guid]::NewGuid().ToString('N'))
    try {
        # the record: "source <hash>" and "dll <hash>", one per line
        $n2Rec = @{}; foreach ($n2L in [System.IO.File]::ReadAllLines((Join-Path $lib 'Forge.Native.sha256'))) { $n2P = $n2L.Trim() -split '\s+', 2; if ($n2P.Count -eq 2) { $n2Rec[$n2P[0]] = $n2P[1] } }
        $n2.Recorded = [string]$n2Rec['source']; $n2.DllRec = [string]$n2Rec['dll']
        $n2.DllNow = (Get-FileHash -LiteralPath (Join-Path $lib 'Forge.Native.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
        $n2.Now = Get-NativeSourceHash (Join-Path $PSScriptRoot 'src')
        New-Item -ItemType Directory -Path $n2Dir | Out-Null
        Copy-Item -Path (Join-Path $PSScriptRoot 'src\*') -Destination $n2Dir
        $n2Cs = Join-Path $n2Dir 'LlamaNative.cs'; $n2Proj = Join-Path $n2Dir 'Forge.Native.csproj'
        $n2Text = [System.IO.File]::ReadAllText($n2Cs)
        [System.IO.File]::WriteAllText($n2Cs, $n2Text.Replace("`r`n", "`n").Replace("`n", "`r`n")); $n2.Crlf = Get-NativeSourceHash $n2Dir
        [System.IO.File]::WriteAllText($n2Cs, $n2Text + "// a change`n"); $n2.Changed = Get-NativeSourceHash $n2Dir
        [System.IO.File]::WriteAllText($n2Cs, $n2Text)
        [System.IO.File]::WriteAllText($n2Proj, [System.IO.File]::ReadAllText($n2Proj) + "<!-- a change -->`n"); $n2.Proj = Get-NativeSourceHash $n2Dir
    } catch { $n2Err = "$_" } finally { Remove-Item -LiteralPath $n2Dir -Recurse -Force -ErrorAction Ignore }
    Assert-Check (-not $n2Err -and $n2.Recorded -match '^[0-9a-f]{64}$' -and $n2.Now -ceq $n2.Recorded -and $n2.DllRec -match '^[0-9a-f]{64}$' -and $n2.DllNow -ceq $n2.DllRec -and $n2.Crlf -ceq $n2.Now -and $n2.Changed -ne $n2.Now -and $n2.Proj -ne $n2.Now) "lib\Forge.Native.dll matches src\ (the hash of its build: [$($n2.Recorded)] | of src\ now: [$($n2.Now)] | the DLL is the one of that build: $($n2.DllRec -and $n2.DllNow -ceq $n2.DllRec) | with CRLF: same $($n2.Crlf -ceq $n2.Now) | a changed .cs: differs $($n2.Changed -ne $n2.Now) | a changed project: differs $($n2.Proj -ne $n2.Now)$(if ($n2Err) { " | error: $n2Err" }))$(if ($n2.Now -and $n2.Now -cne $n2.Recorded) { ' | build it again: tools\Build-Native.ps1' })"
    # B2 (nit 4 of the review of 25a830f): the load check of tools\Build-Native.ps1 takes the path of the DLL as data,
    # so a folder such as O'Brien does not break it; and lib\ changes only after the new DLL passed it. The two
    # functions come from the script itself (its syntax tree), as the script takes Get-NativeSourceHash from here. The
    # folders are in TEMP: this check runs on GitHub too. No compile runs here, only a load in a new process.
    # it needs a DLL that this PowerShell can load in a new process: where the DLL cannot be used, it is a part of
    # the one skipped part (round 2 of Part B; on GitHub it runs, as the other two)
    if ($nmMode -eq 'check') {
        $b2 = [ordered]@{}; $b2Err = ''; $b2Dir = Join-Path ([System.IO.Path]::GetTempPath()) ("forge-b2-test-O'Brien-" + [guid]::NewGuid().ToString('N'))
        try {
            $b2Ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'tools\Build-Native.ps1'), [ref]$null, [ref]$null)
            foreach ($b2N in 'Test-NativeDllLoads', 'Publish-NativeDll') {
                $b2F = $b2Ast.Find({ param($x) $x -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $x.Name -eq $b2N }, $true)
                if (-not $b2F) { throw "$b2N is not in tools\Build-Native.ps1" }
                . ([scriptblock]::Create($b2F.Extent.Text))
            }
            New-Item -ItemType Directory -Path (Join-Path $b2Dir 'out') | Out-Null; New-Item -ItemType Directory -Path (Join-Path $b2Dir 'lib') | Out-Null
            $b2Good = Join-Path $b2Dir 'Forge.Native.dll'; Copy-Item -LiteralPath (Join-Path $lib 'Forge.Native.dll') -Destination $b2Good
            $b2.Apostrophe = (Test-NativeDllLoads $b2Good) -eq $true
            # a new DLL that does not load: lib\ stays as it was, and the publish ends with an error
            $b2Lib = Join-Path $b2Dir 'lib'; $b2Old = Join-Path $b2Lib 'Forge.Native.dll'; $b2Rec = Join-Path $b2Lib 'Forge.Native.sha256'
            [System.IO.File]::WriteAllText($b2Old, 'the DLL of before'); [System.IO.File]::WriteAllText($b2Rec, "the record of before`n")
            $b2Bad = Join-Path $b2Dir 'out\Forge.Native.dll'; [System.IO.File]::WriteAllText($b2Bad, 'not a program file')
            $b2E = ''; try { Publish-NativeDll $b2Bad $b2Lib ('0' * 64) } catch { $b2E = $_.Exception.Message }
            $b2.BadKept = [bool]$b2E -and [System.IO.File]::ReadAllText($b2Old) -ceq 'the DLL of before' -and [System.IO.File]::ReadAllText($b2Rec) -ceq "the record of before`n"
            # a good one goes in, with its record
            Publish-NativeDll $b2Good $b2Lib ('a' * 64)
            $b2H = (Get-FileHash -LiteralPath $b2Good -Algorithm SHA256).Hash.ToLowerInvariant()
            $b2.GoodIn = (Get-FileHash -LiteralPath $b2Old -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $b2H -and [System.IO.File]::ReadAllText($b2Rec) -ceq "source $('a' * 64)`ndll $b2H`n"
        } catch { $b2Err = "$_" } finally {
            Remove-Item -LiteralPath function:Test-NativeDllLoads, function:Publish-NativeDll -ErrorAction Ignore
            Remove-Item -LiteralPath $b2Dir -Recurse -Force -ErrorAction Ignore
        }
        Assert-Check (-not $b2Err -and @($b2.Values | Where-Object { -not $_ }).Count -eq 0 -and $b2.Count -eq 3) "the build script checks a new DLL in a folder with an apostrophe, and changes lib\ only after the check (B2; $(@($b2.Keys | ForEach-Object { "$_ $($b2[$_])" }) -join ' | ')$(if ($b2Err) { " | error: $b2Err" }))"
    }
    # When the DLL is missing, cannot load, or is made for a newer .NET, Forge compiles the source as before. The
    # classes are loaded already, so here no compile runs: the check shows the choice and the reason.
    $n3 = @{}; $n3Err = ''; $keepN3 = $script:nativeError; $n3Bad = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-native-test-' + [guid]::NewGuid().ToString('N') + '.dll')
    try {
        $n3.Missing = "$(Import-ForgeNative 'C:\forge-no-such-folder\Forge.Native.dll') [$($script:nativeError)]"
        $n3.Old = "$(Import-ForgeNative -major 7) [$($script:nativeError)]"
        [System.IO.File]::WriteAllText($n3Bad, 'not a program file')
        $script:nativeError = ''; $n3.Bad = "$(Import-ForgeNative $n3Bad) [$(if ($script:nativeError) { 'an error' })]"
        $n3.Types = [bool](('LlamaProcRunner' -as [type]) -and ('LlamaGui.FinalPath' -as [type]) -and ('FitReport' -as [type]) -and ('LoadDiagnosis' -as [type]) -and ('LaunchCheck' -as [type]))
    } catch { $n3Err = "$_" } finally { $script:nativeError = $keepN3; Remove-Item -LiteralPath $n3Bad -Force -ErrorAction Ignore }
    Assert-Check (-not $n3Err -and $n3.Missing -match '^source \[.*is missing\]$' -and $n3.Old -match '^source \[the DLL is made for \.NET 8, this PowerShell runs on \.NET 7\]$' -and $n3.Bad -ceq 'source [an error]' -and $n3.Types) "without a DLL that loads, Forge compiles its C# as before (missing: [$($n3.Missing)] | an older .NET: [$($n3.Old)] | not a DLL: [$($n3.Bad)] | classes there: $($n3.Types)$(if ($n3Err) { " | error: $n3Err" }))"
    # The DLL that runs was built from src\ as it is now: the build writes the hash of src\ into the DLL itself, so a
    # record beside it that was changed by hand cannot hide an old DLL (a review at the end of a session).
    $n4 = @{}; $n4Err = ''
    try {
        $n4A = @([LlamaProcRunner].Assembly.GetCustomAttributes([System.Reflection.AssemblyMetadataAttribute], $false) | Where-Object { $_.Key -eq 'ForgeSourceHash' })
        $n4.Built = if ($n4A.Count -eq 1) { [string]$n4A[0].Value } else { "$($n4A.Count) values" }
        $n4.Now = Get-NativeSourceHash (Join-Path $PSScriptRoot 'src')
    } catch { $n4Err = "$_" }
    if ($nmMode -eq 'check') { Assert-Check (-not $n4Err -and $script:nativeFrom -eq 'lib' -and $n4.Built -match '^[0-9a-f]{64}$' -and $n4.Built -ceq $n4.Now) "the DLL that runs was built from src\ as it is now (the hash in the DLL: [$($n4.Built)] | of src\ now: [$($n4.Now)]$(if ($n4Err) { " | error: $n4Err" }))$(if ($n4.Now -and $n4.Built -cne $n4.Now) { ' | build it again: tools\Build-Native.ps1' })" }
    # The hint of the API key card says where the key goes (out of date since #2: the speed and the slots of the server
    # that this window started are asked with the key, and the status bar shows the speed). Read from the XAML.
    $kh = [regex]::Match((Get-Content -LiteralPath $PSCommandPath -Raw), 'Text="([^"]*Forge sends the key[^"]*)"').Groups[1].Value
    Assert-Check ($kh -and $kh.Contains('only to the server that it started') -and $kh.Contains('the loading progress') -and $kh.Contains('the speed and the slots') -and $kh -notmatch 'does not show the speed') "the hint of the API key card names each request that sends the key, and does not say that the speed does not show ([$kh])"
    # Part D (docs, a): Get-DocLinkProblems gives each local link or picture of a Markdown or HTML text whose file is
    # not there. A web link and a link to a place on the page do not count; for file#name only the file counts; the
    # name must be equal by case too (GitHub Pages tells Perf.png from perf.png, Windows does not). No network.
    $dlDir = Join-Path ([System.IO.Path]::GetTempPath()) ('forge-doclinks-test-' + [guid]::NewGuid().ToString('N'))
    $dl = [ordered]@{}; $dlErr = ''
    try {
        New-Item -ItemType Directory -Path (Join-Path $dlDir 'screenshots') | Out-Null
        foreach ($dlF in 'screenshots\Perf.png', 'CHANGELOG.md', 'page.html') { [System.IO.File]::WriteAllText((Join-Path $dlDir $dlF), 'x') }
        $dlT = { param($t) (@(Get-DocLinkProblems $t $dlDir) -join ',') }
        $dl.Good = & $dlT '[All changes](CHANGELOG.md)'
        $dl.MissingPic = & $dlT 'Text ![a picture](screenshots/Gone.png) text'
        $dl.Web = & $dlT '[w](https://example.com/x.png) <a href="http://example.com/y">y</a> [m](mailto:a@example.com)'
        $dl.Anchor = & $dlT '[up](#start) <a href="#features">f</a>'
        $dl.FileAnchorThere = & $dlT '<a href="page.html#features">f</a>'
        $dl.FileAnchorGone = & $dlT '<a href="gone.html#features">f</a>'
        $dl.MdPicture = & $dlT '![Performance](screenshots/Perf.png)'
        $dl.HtmlSrc = & $dlT '<img src="screenshots/Gone2.png" alt="x">'
        $dl.HtmlHref = & $dlT '<a href="gone2.html">x</a>'
        $dl.Case = & $dlT '![p](screenshots/perf.png)'
        # the root of the site: GitHub Pages serves docs\ as its root, so a page there cannot reach a file above it, and
        # a link that starts with / goes to the root of the host
        New-Item -ItemType Directory -Path (Join-Path $dlDir 'docs') | Out-Null
        $dlSub = Join-Path $dlDir 'docs'
        $dl.ClimbsOut = @(Get-DocLinkProblems '[c](../CHANGELOG.md)' $dlSub $dlSub) -join ','
        $dl.RootHigher = @(Get-DocLinkProblems '[c](../CHANGELOG.md)' $dlSub $dlDir) -join ','
        $dl.HostRoot = & $dlT '![p](/screenshots/Perf.png)'
        # a browser reads \ as /: a link that starts with \ goes to the root of the host too
        $dl.HostRootBack = & $dlT '<img src="\screenshots\Perf.png">'
    } catch { $dlErr = "$_" } finally { Remove-Item -LiteralPath $dlDir -Recurse -Force -ErrorAction Ignore }
    $dlWant = [ordered]@{ Good = ''; MissingPic = 'screenshots/Gone.png'; Web = ''; Anchor = ''; FileAnchorThere = ''; FileAnchorGone = 'gone.html#features'
        MdPicture = ''; HtmlSrc = 'screenshots/Gone2.png'; HtmlHref = 'gone2.html'; Case = 'screenshots/perf.png'
        ClimbsOut = '../CHANGELOG.md'; RootHigher = ''; HostRoot = '/screenshots/Perf.png'; HostRootBack = '\screenshots\Perf.png' }
    $dlDiff = @($dlWant.Keys | Where-Object { [string]$dl[$_] -cne $dlWant[$_] } | ForEach-Object { "$_ [$($dl[$_])], want [$($dlWant[$_])]" })
    Assert-Check (-not $dlErr -and $dlDiff.Count -eq 0) "the check of the links of the docs finds each local file that is not there, by case too (D-a; differs: $($dlDiff -join ' ; ')$(if ($dlErr) { " | error: $dlErr" }))"
    # Part D (b): README.md, CHANGELOG.md and the two pages of docs\ are there, and each local link and picture works
    $dbFiles = 'README.md', 'CHANGELOG.md', 'docs\index.html', 'docs\whats-new.html'
    $dbGone = @(); $dbBad = @(); $dbErr = ''
    try {
        foreach ($dbF in $dbFiles) {
            $dbP = Join-Path $PSScriptRoot $dbF
            if (-not (Test-Path -LiteralPath $dbP -PathType Leaf)) { $dbGone += $dbF; continue }
            # the root of each file: the folder of the repository for the two Markdown files, docs\ for the pages
            $dbRoot = if ($dbF.StartsWith('docs\')) { Join-Path $PSScriptRoot 'docs' } else { $PSScriptRoot }
            foreach ($dbX in @(Get-DocLinkProblems ([System.IO.File]::ReadAllText($dbP)) (Split-Path $dbP) $dbRoot)) { $dbBad += "$dbF -> $dbX" }
        }
    } catch { $dbErr = "$_" }
    Assert-Check (-not $dbErr -and -not $dbGone -and -not $dbBad) "the README, the changelog and the pages of docs\ are there, and each local link and picture of them works (D-b; not there: [$($dbGone -join ', ')] | links to no file: [$($dbBad -join ' ; ')]$(if ($dbErr) { " | error: $dbErr" }))"
    # Part D (c): each picture of docs\screenshots that these files show is one that -Snapshot writes, so each one can
    # be made again. -Snapshot and this check both read the list $script:snapshotPictures.
    $dcOff = @(); $dcErr = ''; $dcStand = ''
    $dcOffOf = { param([string]$text) foreach ($dcL in @(Get-DocLinks $text)) {
            $dcM = [regex]::Match(($dcL -split '#', 2)[0], '(?:^|/)screenshots/([^/]+)\.png$')
            if ($dcM.Success -and $script:snapshotPictures -cnotcontains $dcM.Groups[1].Value) { "$($dcM.Groups[1].Value).png" } } }
    try {
        foreach ($dcF in $dbFiles) {
            $dcP = Join-Path $PSScriptRoot $dcF
            if (-not (Test-Path -LiteralPath $dcP -PathType Leaf)) { continue }
            foreach ($dcX in @(& $dcOffOf ([System.IO.File]::ReadAllText($dcP)))) { $dcOff += "$dcF -> $dcX" }
        }
        # a stand-in text: a picture that -Snapshot does not write, and a name of the list in another case
        $dcStand = @(& $dcOffOf '![a](docs/screenshots/Not-Made.png) <img src="screenshots/ready-server.png"> ![b](docs/screenshots/Perf.png)') -join ','
    } catch { $dcErr = "$_" }
    Assert-Check (-not $dcErr -and -not $dcOff -and $dcStand -ceq 'Not-Made.png,ready-server.png') "each picture that the docs show is one that -Snapshot writes (D-c; not written by -Snapshot: [$($dcOff -join ' ; ')] | a stand-in text: [$dcStand], want [Not-Made.png,ready-server.png]$(if ($dcErr) { " | error: $dcErr" }))"
    # Part D (section 4): the three sample states of -Snapshot fill the State card and the speed test from sample data
    # (no server, no request, no file), and each reset puts each control back as it was.
    $sdRead = { "$($script:state) | $($ui.StateText.Text) | $($ui.VramText.Text) | $($ui.LivePanel.Visibility) | $($ui.LiveText.Text) | $($ui.SlotsText.Text) | $($ui.SpeedText.Text) | $($ui.GpuTookText.Visibility) | $($ui.GpuTookText.Text) | $($ui.FailPanel.Visibility) | $($ui.FailText.Text) | $($ui.FailRemedy.Text) | $($ui.SpeedTestText.Text) | $($ui.SpeedTestBox.Text) | $($ui.SpeedTestBox.Visibility) | $($ui.SpeedTestUseBtn.Visibility) | $($ui.LogBox.Text.Length) | $($script:logLines.Count) | $([bool]$script:speedBest) | $([bool]$script:speedTest) | $([bool]$script:live)" }
    $sd = [ordered]@{}; $sdErr = ''; $sdBoxV = $ui.SpeedTestBox.Visibility
    try {
        # as in a window that ran no speed test: the table is hidden (-Snapshot runs in such a window)
        $ui.SpeedTestBox.Visibility = 'Collapsed'
        $sdBefore = & $sdRead
        $sdK = Show-SampleReady
        # the log of the sample: lines that llama-server prints at the default level, none that says that all slots
        # are idle while the card shows a busy slot, and the last one a line of the busy slot with the speed of the sample
        $sdNew = @($script:logLines | Select-Object -Skip $sdK.LogLines.Count)
        # the order of a start of this build (server_run_instance): the load, "model loaded", then the listening line
        $sdIdx = { param($w) for ($i = 0; $i -lt $sdNew.Count; $i++) { if ($sdNew[$i].Contains($w)) { return $i } }; return -1 }
        $sd.ReadyOrder = (& $sdIdx 'load_tensors:') -ge 0 -and (& $sdIdx 'load_tensors:') -lt (& $sdIdx 'model loaded') -and (& $sdIdx 'model loaded') -lt (& $sdIdx 'listening on')
        $sd.ReadyLog = $sdNew.Count -ge 2 -and -not ($sdNew -match 'all slots are idle') -and $sdNew[-1] -cmatch '^slot print_timing: id  0 \| task \d+ \| n_gen = +\d+, tg =  42\.70 t/s' -and $sdNew[-2] -cmatch '^slot launch_slot_: id  0 \| task \d+ \| processing task'
        $sd.Ready = $script:state -ceq 'Ready' -and $ui.LiveText.Text -match 'Generation \d' -and $ui.LiveText.Text -match 'GPU ' -and $ui.LiveText.Text -match 'RAM ' -and $ui.SlotsText.Text -match '^Slots: ' -and [string]$ui.GpuTookText.Visibility -eq 'Visible' -and $ui.GpuTookText.Text -match 'The server took'
        Reset-SampleReady $sdK; $sd.ReadyBack = (& $sdRead) -ceq $sdBefore
        # a small Context size: the busy slot never holds more tokens than it has
        $sdCtx = $ui.CtxBox.Text
        try {
            $ui.CtxBox.Text = '2048'; $sdK = Show-SampleReady
            $sdM = [regex]::Match($ui.SlotsText.Text, 'holds ([\d,]+) of ([\d,]+) tokens')
            $sd.SlotFits = $sdM.Success -and [long]($sdM.Groups[1].Value -replace ',', '') -le [long]($sdM.Groups[2].Value -replace ',', '') -and $sdM.Groups[2].Value -ceq '2,048'
            Reset-SampleReady $sdK
        } finally { $ui.CtxBox.Text = $sdCtx }
        $sdK = Show-SampleFailed
        $sd.Failed = $script:state -ceq 'Failed' -and [string]$ui.FailPanel.Visibility -eq 'Visible' -and $ui.FailText.Text -match 'GPU had too little free memory' -and $ui.FailRemedy.Text -match '\S'
        Reset-SampleFailed $sdK; $sd.FailedBack = (& $sdRead) -ceq $sdBefore
        $sdK = Show-SampleSpeedTest
        $sdRows = @($ui.SpeedTestBox.Text -split "`r`n")
        $sd.SpeedTest = [bool](@($sdRows | Where-Object { $_.StartsWith('> ') }).Count) -and [bool](@($sdRows | Where-Object { $_.EndsWith('did not load: ' + (Format-LoadFailure (Get-SampleLoadFailure)), [System.StringComparison]::Ordinal) }).Count) -and [bool](@($sdRows | Where-Object { $_ -match 'stopped: the same placement' }).Count) -and $sdRows.Count -ge 5 -and [string]$ui.SpeedTestBox.Visibility -eq 'Visible' -and [string]$ui.SpeedTestUseBtn.Visibility -eq 'Visible'
        Reset-SampleSpeedTest $sdK; $sd.SpeedTestBack = (& $sdRead) -ceq $sdBefore
    } catch { $sdErr = "$_" } finally { $ui.SpeedTestBox.Visibility = $sdBoxV }
    Assert-Check (-not $sdErr -and @($sd.Values | Where-Object { -not $_ }).Count -eq 0 -and $sd.Count -eq 9) "the sample states of -Snapshot show Ready, Failed and a speed test, and each reset puts the controls back (D-4; $(@($sd.Keys | ForEach-Object { "$_ $($sd[$_])" }) -join ' | ')$(if ($sdErr) { " | error: $sdErr" }))"
    # The guard on the real start is in place, and it asks the real test of the headers: with a stand-in for
    # Test-ProgramFile that says True, a path with no file is refused by the guard, so nothing starts (a path with no
    # file cannot show the dialog, also when the guard is missing). Then: no check started such a file.
    $guardWhy = ''; $keepPeGuard = ${function:Test-ProgramFile}
    try {
        ${function:Test-ProgramFile} = { param([string]$path) $true }
        [void](& $script:startProbe ([System.Diagnostics.ProcessStartInfo]::new((Join-Path ([System.IO.Path]::GetTempPath()) ('forge-no-file-' + [guid]::NewGuid().ToString('N') + '\llama-server.exe')))))
    } catch { $guardWhy = $_.Exception.Message } finally { ${function:Test-ProgramFile} = $keepPeGuard }
    $guardSeen = $script:selfBadStarts.Count -ge 1 -and $script:selfBadStarts[$script:selfBadStarts.Count - 1] -clike 'llama-server.exe from *'
    if ($guardSeen) { $script:selfBadStarts.RemoveAt($script:selfBadStarts.Count - 1) }
    Assert-Check ($guardWhy -ceq 'the self test starts no file that is not a program' -and $guardSeen -and $script:selfBadStarts.Count -eq 0) "no check of the self test starts a file that is not a program, also with a stand-in for Test-ProgramFile (guard: [$guardWhy] | refused starts: $($script:selfBadStarts.Count)$(if ($script:selfBadStarts.Count) { ': ' + ($script:selfBadStarts -join '; ') }))"
    # each part that needs the server program is listed when it could not run (plan AC-5.2)
    $wantSkips = $(if ($script:selfHasServer) { 0 } else { 2 }) + $(if ($nmMode -eq 'skip') { 1 } else { 0 })
    "skipped parts: $($script:selfSkips.Count)$(if ($script:selfSkips.Count) { ': ' + ($script:selfSkips -join '; ') })"
    Assert-Check ($script:selfSkips.Count -eq $wantSkips) "the self test lists each part that it skipped (server program: $($script:selfHasServer) | want $wantSkips, listed $($script:selfSkips.Count))"
    "checks failed: $($script:selfFailed.Count)$(if ($script:selfFailed.Count) { ': ' + ($script:selfFailed -join '; ') })"
    if ($script:selfFailed.Count) { exit 1 }
    # an explicit code: the code of the last program that ran (git, in a folder that is no repository) must not decide it
    exit 0
}

if ($BuildTest) {
    # the real steps with no window: fetch, then configure and build. Questions get the answer No.
    $pump = { $n = 0; while (($script:step -or $script:steps.Count) -and $n++ -lt 12000) { Start-Sleep -Milliseconds 300; Update-Tasks } }
    Start-Check; & $pump
    "after check: state=$($script:upd) | $($ui.RemoteText.Text) | checked: $($ui.CheckedText.Text)"
    Start-Build; & $pump
    "after build: state=$($script:upd) | pill: $($ui.UpdText.Text) | built: $($ui.BuiltText.Text)"
    "--- log ---"
    $ui.UpdLog.Text
    return
}

if ($Snapshot) {
    $win.Add_ContentRendered({
        $dir = Join-Path $PSScriptRoot 'docs\screenshots'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $ui.AdvChk.IsChecked = $true; $ui.AdvPanel.Visibility = 'Visible'
        $shoot = {
            param($name)
            # each name is one of the list (the self test checks that the docs show only those)
            if ($script:snapshotPictures -cnotcontains $name) { throw "-Snapshot writes no picture named $name" }
            $win.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
            $root = $win.Content
            $bmp = [Windows.Media.Imaging.RenderTargetBitmap]::new([int]$root.ActualWidth, [int]$root.ActualHeight, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
            $bmp.Render($root)
            $enc = [Windows.Media.Imaging.PngBitmapEncoder]::new()
            $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
            $fs = [System.IO.File]::Create((Join-Path $dir "$name.png")); $enc.Save($fs); $fs.Close()
        }
        # the loading state, drawn from a sample event (no server runs)
        Set-State 'Loading' 'Loading model...'
        $script:loadStart = (Get-Date).AddSeconds(-7); $script:loadMarks = 100
        $loadProg.Feed('data: {"data":{"status":"loading","progress":{"stages":["text_model","mmproj_model"],"current":"text_model","value":0.84}}}'); $loadProg.Status = 200
        Update-LoadBar
        Show-Page 'Server'; & $shoot 'Loading-Server'
        Show-Page 'Chat'; & $shoot 'Loading-Chat'
        $loadProg.Status = 0; $loadProg.StageCount = 0
        Set-State 'Stopped' 'Stopped'
        foreach ($p in 'Server', 'Perf', 'Update', 'Chat') { Show-Page $p; & $shoot $p }
        # the three sample states (no server, no request, no file): the timer of the window waits meanwhile, so no
        # check of /health or of the live numbers changes them
        $timer.Stop()
        Show-Page 'Server'
        $k = Show-SampleReady; & $shoot 'Ready-Server'; Reset-SampleReady $k
        $k = Show-SampleFailed; & $shoot 'Failed-Server'; Reset-SampleFailed $k
        Show-Page 'Perf'
        $k = Show-SampleSpeedTest; & $shoot 'Perf-SpeedTest'; Reset-SampleSpeedTest $k
        $timer.Start()
        Show-Page 'Models'
        for ($i = 0; $i -lt 100 -and (-not $script:mItems.Count -or $script:hfJobs.Count -or $script:fitQueue.Count); $i++) { Start-Sleep -Milliseconds 150; Update-HfJobs }
        if ($script:mItems.Count) {
            Select-Model $script:mItems[0].Repo
            for ($i = 0; $i -lt 60 -and $script:hfJobs.Count; $i++) { Start-Sleep -Milliseconds 150; Update-HfJobs }
        }
        & $shoot 'Models'
        # Setup, as a new user sees it (the states are made up, no tool is changed)
        $keepSim = $script:setupSim
        $script:setupSim = @{ repo = 'none'; models = 'none'; 'Visual Studio C++ tools' = 'missing'; CMake = 'missing'; 'CUDA toolkit' = 'missing' }
        $script:setupShown = $false
        Show-Page 'Setup'; & $shoot 'Setup'
        if ($SetupTest -match 'vsnocpp') {
            $script:setupSim = @{ repo = 'none'; models = 'none'; vsnocpp = 'C:\VS\BuildTools'; 'Visual Studio C++ tools' = 'missing' }
            Update-Setup; & $shoot 'Setup-VS'
        }
        $script:setupSim = @{ repo = 'none'; models = 'none' }
        $ui.SetupSrcDownload.IsChecked = $false
        Update-Setup; & $shoot 'Setup-Source'
        $script:setupSim = @{ models = 'none' }
        Update-Setup; & $shoot 'Setup-Model'
        $script:setupSim = $keepSim; $script:setupShown = $false
        # the lower part of the Performance page: the card Generation defaults from its heading down, found by its
        # place on the page (the card of the speed test above it made a fixed offset show another part)
        Show-Page 'Perf'
        $scroll = $win.FindName('PagePerf'); $scroll.UpdateLayout()
        $find = { param($o) if ($o -is [Windows.Controls.TextBlock] -and $o.Text -ceq 'Generation defaults') { return $o }; foreach ($c in [Windows.LogicalTreeHelper]::GetChildren($o)) { if ($c -is [Windows.DependencyObject]) { $r = & $find $c; if ($r) { return $r } } } }
        $head = & $find $scroll
        if ($head) { $scroll.ScrollToVerticalOffset([Math]::Max(0, $head.TranslatePoint([Windows.Point]::new(0, 0), $scroll.Content).Y - 6)) }
        $scroll.UpdateLayout()
        & $shoot 'Perf-Generation'
        $win.Close()
    })
}

if ($SmokeTest) {
    $win.Add_ContentRendered({
        Show-Page 'Chat'
        Open-Chat 'about:blank'
        $close = [Windows.Threading.DispatcherTimer]::new()
        $close.Interval = [TimeSpan]::FromSeconds(6)
        $close.Add_Tick({ $win.Close() })
        $close.Start()
    })
}

if (-not $SmokeTest -and -not $Snapshot) {
    $win.Add_ContentRendered({
        if ($ui.CheckStartChk.IsChecked -and $script:RepoDir -and $script:gitExe) { try { Start-Check } catch { } }
        if ($SetupTest -or (Test-SetupWanted $script:RepoDir (Get-SetupState))) { Show-Page 'Setup' }
    })
}
[void](Initialize-Tray)
$timer.Start()
$taskTimer.Start()
try { Start-ForgeLoop -Hidden:(Test-StartHidden) } finally { Remove-TrayIcon }
if ($SmokeTest) { $script:smokeResult }
