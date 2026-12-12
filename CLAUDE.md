# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Forge is a Windows GUI for llama.cpp's `llama-server`. It starts and stops the server, tunes its options, browses and downloads GGUF models from Hugging Face, sets up a new computer (tools, llama.cpp, a first model, a test), and updates and builds llama.cpp. The whole app is one PowerShell 7 script, `Forge.ps1`: a WPF window whose Chat page shows the server's own web page in WebView2. `Start-Forge.cmd` launches it. `lib/` holds the vendored WebView2 SDK DLLs. `docs/` holds the landing page (`index.html`) and the screenshots that the README shows.

There is no build step, no package manager, no linter configuration and no test framework. Requirements (README): Windows 10 or 11, PowerShell 7, the WebView2 Runtime. The models folder is `-ModelsDir`, else the folder saved by "Change folder" on the Models page, else `C:\Models`.

## Commands

```
.\Start-Forge.cmd [-RepoDir <llama.cpp folder>] [-ModelsDir <folder>]          # on Windows
pwsh.exe -NoProfile -STA -ExecutionPolicy Bypass -File Forge.ps1 -SelfTest      # from WSL
```

From WSL, `pwsh.exe` runs through interop when the checkout is on a Windows drive (`/mnt/c/...`), and it starts in the Windows path of the current folder. It is a normal Windows process: the Bash sandbox does not limit what it writes or which hosts it reaches.

Test switches (see the `param` block):

- `-SelfTest`: no window. Builds everything, runs the checks at the end of `Forge.ps1`, exits 1 when a check failed. Offline, about one minute. It also runs the real `llama-server.exe` that Forge would use (`$ServerExe`) with `--version`.
- `-SmokeTest`: shows the window for 6 seconds, starts WebView2 on the Chat page, prints `webview: ok` or `webview: FAILED ...`.
- `-Snapshot`: shows the window and rewrites the tracked PNGs in `docs/screenshots/`. The Models picture needs Hugging Face.
- `-BuildTest`: no window. A real `git fetch`, then CMake configure and build of the user's llama.cpp folder; prints the log.
- `-SetupTest 'key=value;key=value'`: fills `$script:setupSim`. Find the keys with `grep -n "setupSim\[" Forge.ps1`. There are two kinds:
  - Simulated states, also in the normal window (which is then a test run, so it saves nothing): a tool name from `$script:setupTools` set to `missing` or `old` (`CMake=missing;Git=old`), `repo=none`, `models=none`, `gpu=<maker>`, `winget=none`, `vsnocpp=<folder>`, and `fake=1;fakecode=<n>` (an install that only echoes and exits with that code).
  - Live tests, only with `-SelfTest`, over the network: `hftest=<owner/repo>` downloads its smallest model into a temp folder (add `runtest=...` to load it and ask it a question), `dltest=<backend>` downloads llama.cpp release programs into a temp folder, `mrepo=` and `mtest=` read Hugging Face for the Models page.

**Run only a plain `-SelfTest` without asking.** Ask the user before a normal start, any other switch, or a live `-SetupTest` key. These open windows on the user's desktop (a normal start beside a Forge that runs shows a message box and waits for OK), write the user's `%LOCALAPPDATA%\Forge\webview` (`-SmokeTest`, `-Snapshot`), change tracked files (`-Snapshot`), fetch and build the user's llama.cpp folder (`-BuildTest`), or download models and programs (live keys).

There is no way to run one check alone. Most self-test lines only print values for a person to read; some state the wanted value ("want False False True True True"). Only `Assert-Check <bool> '<name>'` decides the result: it prints `check ok:` or `check FAILED:`, and the last line is `checks failed: <n>`. Filter the output for `check FAILED` and `checks failed:`. A new check must stay offline: the Models checks point `$script:hfSite` at `http://127.0.0.1:9` and put it back after. Some actions are a script block in a variable (`$script:moveFile`, `$script:setClipboard`), so a check can put a stand-in there (a move that fails, a clipboard that is not the user's) and put the real one back in `finally`.

The last check (the data folder holds what it held before) is not counted when the folder changed while a Forge window of the same data folder ran, because that window can write the folder. The output then has a line with `data folder check not counted`. Filter for it too: a fix of a writer in the data folder is proved only by a run without that line.

## Architecture

`Forge.ps1` runs from top to bottom, so a function must be defined above the top-level code that calls it. The order:

1. `param`, then `Add-Type` for WPF, WebView2 and two C# classes: `LlamaLoadProgress` (reads `/models/sse` while a model loads) and `LlamaProcRunner` (starts a process and pumps its output into a `ConcurrentQueue`).
2. The data folder, the test-run guard, the lock that permits one Forge for each data folder (a named semaphore: `Get-OneForgeLock`; a second normal start shows a message and ends; a test run does not take the lock), the llama.cpp folder (with `LlamaGui.FinalPath`, a C# call for the final path of a folder, used by `Get-CanonicalDir`), the API key, `Get-Models`.
3. The whole window as one XAML here-string. Every element with an `x:Name` is in the `$ui` hashtable (`$ui.StartBtn`, `$ui['T_Temp']`). The pages are elements named `Page<Name>`. `Show-Page` switches them and starts the first work of a page (the Setup checks, the first Hugging Face list).
4. Functions by area, under banner comments: the server and the Performance settings (`$script:tune`, profiles, `Start-Server`, `Stop-Server`, `Update-Status`), `Version check, update, clone and build`, `Setup: ...`, `The Models page ...`, `Setup: install or update one tool with winget`, `the step runner`, then check, build, update and clone.
5. Startup (`Update-Models`, `Restore-Settings`, `Update-Versions`), the event handlers, two timers, the `Closing` handler.
6. The blocks of the test switches, then `$win.ShowDialog()`.

**One thread.** All PowerShell code runs on the WPF dispatcher thread. There are no runspaces and no jobs. Background work is .NET only and fills queues or fields (the code says: "output handlers run on .NET threads, so they only fill a queue; the UI timer drains it"). Two `DispatcherTimer`s poll:

- `$timer`, every second: `Update-Status` moves the server log, checks `/health`, and adopts a `llama-server` that was started outside Forge on the same port.
- `$taskTimer`, every 300 ms: `Update-Tasks` (the step runner), `Update-LoadBar`, `Update-SetupProgress`, `Update-SetupTest`, `Update-HfJobs` (Hugging Face `HttpClient` tasks, one open request per kind), `Clear-StaleBusy`, `Update-SetupNext` and `Update-DetailButtons`.

**Processes.** There are three `LlamaProcRunner`s: `$runner` (the server), `$task` (git, cmake, winget, and curl, tar and certutil for downloads), and `$script:testRunner` (the server of the Setup test). Long work is a list of steps: `Start-Steps @((New-Step ...), ...) {done} {fail} {cancel}`. `Update-Tasks` starts the next step after exit code 0, and a step's `Ok` block can check the result or insert steps. `-noCancel` marks a step that must run to its end (git checkout and merge, winget installs). The flags `$script:upd` (in `$script:updBusy`), `$script:setupBusy`, `$script:setupFollow` (a build that Setup follows), `$script:step`, `$script:dl` and `$script:test` keep jobs apart. `Start-Server`, the `Start-*` functions and `Closing` check them. Two functions hold the common tests. `Test-WorkRuns`: any work runs. A click that starts work asks it, and the 300 ms timer sets the buttons of that work with it (`Update-SetupNext`, `Update-DetailButtons`), so a new button that starts work needs both. `Test-SetupRuns`: Setup's own work runs, and the Setup page is not drawn again then.

**State** is in `$script:` variables. In a function or an event handler, assign with `$script:`, because a plain assignment makes a local variable.

**Folders.**

- User data is in `%LOCALAPPDATA%\Forge`: settings, profiles, the Setup state, the models file (`models.json`: the models folder, the favorites, the repository of each part file, and the records of the checked files), `api-key.txt`, `webview\` for the embedded page, and `llama\` for the ready programs that Setup downloads. At start, Forge copies settings, the key and `webview` from the prototype folder `%LOCALAPPDATA%\LlamaServerGui` when they are missing. It changes nothing in that folder.
- The llama.cpp folder is `-RepoDir`, else the saved folder, else the parent folder of Forge, else the Forge folder. It must have `.git`, `CMakeLists.txt` and `tools\server` (`Test-IsRepo`). The build goes to `<repo>\build-win` with Ninja, for CUDA, Vulkan or the CPU, chosen from the GPU and the existing `CMakeCache.txt`.
- The server program is `<repo>\build-win\bin\llama-server.exe` when it exists, else `%LOCALAPPDATA%\Forge\llama\bin\llama-server.exe` (`Set-ServerExe`).

**A new Performance option** is a row in `$script:tune` plus a XAML control named `T_<Name>`: a TextBox, or for an enum a ComboBox whose first item is `(default)`. Validation, the command line, profiles and settings come from the table, and startup wires `$ui["T_<Name>"]` for each row.

## Rules the code keeps

Recent commits fixed breaks of these. Keep them, and prove a fix with an `Assert-Check`.

- **A test run writes and deletes nothing in `%LOCALAPPDATA%\Forge`.** `$script:testRun` is true for every test switch. Each writer and deleter there asks `Test-UserFileBlocked` first: `Save-Settings`, `Save-Profile`, `Remove-Profile`, `Save-SetupState`, `Save-ModelsData`, `New-ApiKey`, `Copy-PrototypeData`, `Start-ProgramsDownload`, `Complete-ProgramsDownload` and `Remove-SetupTemp`. A new one must ask too. The one exception is `webview` in `-SmokeTest` and `-Snapshot`. The self test ends with a check that compares the folder (names, sizes and times, without `webview`) with a print taken before startup. Checks that need files use temp files and put the real values back in `finally` (`Invoke-WithTempModels`, `Invoke-WithTempPrograms`).
- **Questions.** `Confirm-User` asks a yes/no question, and answers No by itself in `-SelfTest` and `-BuildTest`.
- **API keys.** The key comes from `api-key.txt` (ASCII, no BOM). The command line gets `--api-key-file <path>`, and the value reaches the server in `LLAMA_API_KEY` (`$runner.Start(..., $script:startKey)`). `Start-Server` refuses `--api-key` and `--hf-token` in the extra options. `Add-Log` masks `$script:secretValues` and words that look like keys. Settings and profiles never hold a key. The only request that sends the key is `LlamaLoadProgress`, one time, on a socket from `Open-CheckedConnection` that is owned by the server this window started. `Get-Text` and the Hugging Face requests send no key and no account data.
- **An update loses nothing.** There is no reset, clean or stash: git runs with `--ff-only` and `--no-overwrite-ignore`, and tracked local changes stop the update. A build first copies `build-win\bin` to `bin.before-update`, and puts it back when the build fails or is cancelled. If that fails, `restore-needed.txt` stops Start until a build completes.
- **A model file belongs to a model only with its record.** A download goes to `<models>\<owner>\<name>` (`Get-ModelDir`). The old layout `<models>\<name>` is still read. After certutil, `Set-FileRecord` writes the repository, SHA-256, size and time of writing of the file to `models.json`. A file counts as "here" only while its record fits (`Test-FileRecord`). `Get-ModelFileState` gives one row for each file that a model needs, and the details, the download, the disk check and "Check it" all read these rows. A download keeps each new file as a `.part`, and `Complete-ModelSwap` moves them only when every file passed, and puts back the moved files when a move fails, so a stopped or failed download leaves no files of two versions. Not covered: Forge stopped by force between two moves.
- **The picture file (mmproj) of a model must be its own.** `Get-ModelMmproj`: the model file and the picture file have records of the same repository, or both have no record. With no match the server gets no `--mmproj`. `Get-ServerArgs` asks again at Start, and Start shows and logs the same list of arguments that it launches (`Show-StartCommand`).
- **The Setup test server takes no settings from outside.** `Get-TestEnv` removes every `LLAMA_ARG_*` name and `LLAMA_API_KEY` from its environment, it gets `--no-agent` when the program knows the option, and the test stops unless `GET /tools` answers 403.
- **A server that Forge did not start** is stopped only after a question, and only when it is the same process (id and start time) that Forge adopted.
- llama.cpp reads `-ngl auto` and `-ngl all` only in lower case (`Get-LayersArg`).

## Conventions (observed)

- Comments, UI text, log lines, the README and commit messages use short, plain sentences in simple words, with no contractions. `Forge.ps1` is ASCII only. `.gitattributes` keeps `*.cmd` CRLF and the other text files LF.
- A commit subject names the area, then says what changed: `Setup: ...`, `Models: ...`, `Self test: ...`, `GPU facts: ...`. The body says what was found, lists the changes, and gives the proof: an `Assert-Check` that fails, with exit code 1, on a copy of `Forge.ps1` without the fix.
