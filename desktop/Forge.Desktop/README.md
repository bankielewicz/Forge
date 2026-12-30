# Forge Desktop (pilot)

A small WPF window with one task, "Plan a download". You type the size of a file, how much of it is already here
and the free space. The window says how much is left to download, if it fits, and what it assumes.

The pilot works offline and only calculates. It does not read or write files, look at a disk, use the network,
start a program or save a setting. Everything you type or choose lasts until you close the window.
The calculation is in `desktop/Forge.Core`.

## Sizes

A number alone means GiB. The units are `GiB`, `MiB`, `KiB` and `B`, in exactly this spelling. A size in `B` is a whole number.
The decimal mark is a period or the decimal sign of Windows, with a digit on each side. Forge refuses signs between groups
of digits. A paste keeps the whole text or changes nothing.

For example, a file has `1.5` GiB, `512 MiB` of it is here, and `2 GiB` is free. Then 1 GiB is left to download.
Forge adds a margin of 2%, so 1,095,216,661 B must be free before the start. After the download 1 GiB stays free.

## Requirements

- Windows 10 or 11, and PowerShell 7 for the commands
- .NET SDK 10 to build and to test. The `global.json` in each project folder selects it, so each command runs in its folder.
- .NET 10 Desktop Runtime for x64 to run the program. The build does not contain a runtime.

## Build and test

Run each block from the top folder of this checkout, in the same PowerShell window.

The first block finds the build folder of this worktree. It is the one that `AGENTS.md` describes, in `_buildtmp` beside the
checkout. The block stops when the marker of this pilot is missing there. On another computer, do the checks of `AGENTS.md`
and make the folder with its marker first. Each run gets a new folder, so nothing has to be emptied and nothing is written
into the checkout.

```powershell
$worktree = (Get-Item -LiteralPath .).FullName
$bytes = [Text.Encoding]::UTF8.GetBytes($worktree)
$worktreeId = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
$pilotDir = Join-Path (Split-Path $worktree) "_buildtmp\forge-$($worktreeId.Substring(0, 24))\forge-desktop"
if (-not (Test-Path -LiteralPath "$pilotDir\made-by-Forge-desktop.txt")) { throw 'The build folder of this pilot is missing.' }
$run = "$pilotDir\run-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
```

This builds the program.

```powershell
Push-Location desktop\Forge.Desktop
dotnet build -c Release --artifacts-path "$run\app"
Pop-Location
```

This tests the calculation.

```powershell
Push-Location tests\Forge.Core.Tests
dotnet test -c Release --artifacts-path "$run\core-tests"
Pop-Location
```

This tests the window. It shows no window and does not read the clipboard.

```powershell
Push-Location tests\Forge.Desktop.Tests
dotnet test -c Release --artifacts-path "$run\desktop-tests"
Pop-Location
```

The first test run restores the test packages. The program itself needs none.

## Start

This block opens a window, so it is not a part of the tests. It starts the program that the build above made.

```powershell
& "$run\app\bin\Forge.Desktop\release\Forge.Desktop.exe"
```

The window opens in the middle of the main screen. On a screen that is too small for it, it opens at the top left corner.

## How it is built

- `WorkspaceSession` holds the draft, the answer and the layout. All three layouts show this one state in one form.
- `ColorSession` holds the colors in use and the preview. `Palette` has one row for each color role.
- `WorkspaceView` puts the parts in their places and answers each step with focus and spoken words.
- `Looks.xaml` has the control styles. They take every color by its role.

## Limits

- The numbers are estimates from typed sizes. The match of a part that is already here is assumed and never checked.
- The tests use a hidden host. Real focus, pointer use, a screen reader, the high contrast setting of Windows
  and the look on a screen need a check by a person.
- The menu that Windows shows for a right click in a text field keeps its Windows colors.
- On a second screen with another scale, Windows scales the window as a picture, so text can look soft there.
