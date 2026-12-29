# CLAUDE.md

@AGENTS.md
@ADD.md

Before designing or reviewing a Forge screen or workflow, read `ADD.md` in this worktree root if present. If it is missing, continue with the tracked guides. Keep the file and its contents private. Never include them in commits, pull requests or prompts sent to external services.

Read the shared rules in `AGENTS.md` in this worktree before you act. This file adds notes for Claude Code. If another session used a different checkout, read both files again here. Confirm the root, branch, HEAD, local changes and live `main` ancestry at each handoff and before a push. Preserve all other worktrees and pending screenshots. Use only helpers that target this checkout.

## Resolve ambiguity

Follow the shared research rules and source links in `AGENTS.md`. State the uncertainty and check the active brief, code and tests. Take the perspective of an AI lab specialist training models. Choose an NVIDIA hardware or firmware engineer for GPU limits, a graphics designer for usability, a data scientist for training quality, a senior architect for system boundaries or a senior developer for implementation.

For unresolved technical questions, search the web with public terms only. Prefer open-source maintainers, reproducible evidence and relevant AI MVP articles. Check the exact llama.cpp or Basalt version and NVIDIA hardware. Separate consumer results from lab benchmarks and local measurements. The llama.cpp benchmark in `AGENTS.md` measures NVIDIA DGX Spark. Check the source for the engine version in use. Cite what changed your recommendation and name the test that can verify it. Report any search limits. Ask about unresolved changes to scope, cost, access or acceptance. Research grants no new approval.

## What this is

Forge is a Windows GUI for llama.cpp's `llama-server`. It starts and stops the server, tunes its options, browses and downloads GGUF models from Hugging Face, sets up a new computer (tools, llama.cpp, a first model, a test), and updates and builds llama.cpp. The main window is in the PowerShell 7 script `Forge.ps1`: a WPF window whose Chat page shows the server's own web page in WebView2. `Start-Forge.cmd` launches it. `lib/` holds the vendored WebView2 SDK DLLs. `docs/` holds the landing page (`index.html`) and the screenshots that the README shows.

Forge ships `lib/Forge.Native.dll` for .NET 8 and the sources in `src/`. The Datasets page can preview public data and download a split. `docs/whats-new.html` covers user-visible changes. The trainer and its tests live in `train/`. The Train page is a placeholder at this base. Follow the accepted plan for each part. Build the live UI from the approved mockups. As each view ships, replace its README and `docs/whats-new.html` pictures with approved captures of the working app. Never use mockups as real screenshots or proof of a feature. Keep actions, selection and task state consistent across Simple, Normal and Developer.

Use Windows 10 or 11, WebView2 Runtime and PowerShell 7.4 or newer for the DLL. The models folder is `-ModelsDir`, else the folder saved by "Change folder" on the Models page, else `C:\Models`.

## Commands and verification

On the coordinated build only Worker 1 runs Windows builds and self-tests. Serialize them. Measure free disk, RAM, Windows commit headroom and GPU use first and after each run. Leave other processes alone.

Use one exclusive folder under `C:\Projects\_buildtmp` per worktree. Derive its name from the full path. Checkouts in different folders can share a name. The markers in `forge-native-build` and `forge-native-tests` identify only the script that made the folder. Check the output path and its owner before reuse. Stop if ownership is unclear, a folder is in use, a path contains a link or an existing output lacks its marker. Never empty the parent. Use .NET SDK 8 or newer. Run these commands individually from the assigned worktree root. Inspect each exit code. The build command applies after changes to `src/`. Wait until Forge and self-tests release the DLL.

```powershell
$worktree = (Get-Item -LiteralPath .).FullName
$bytes = [Text.Encoding]::UTF8.GetBytes($worktree)
$worktreeId = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
$buildDir = Join-Path 'C:\Projects\_buildtmp' ('forge-' + $worktreeId.Substring(0, 24))
pwsh -NoProfile -File .\tools\Build-Native.ps1 -BuildDir $buildDir
pwsh -NoProfile -STA -ExecutionPolicy Bypass -File .\Forge.ps1 -SelfTest
pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-Native.ps1 -BuildDir $buildDir -Threshold 95
python -B -m unittest discover -s train -p "test_*.py"
python -B ./tools/test_guides.py
```

If Windows lacks Python, run these two checks separately in Bash from the worktree root in WSL. The guide test reads the examples without running them.

```bash
python3 -B -m unittest discover -s train -p "test_*.py"
python3 -B ./tools/test_guides.py
```

The `trainer-tests` job reports trainer and guide results in separate steps. Report both. A failure in either step fails the job.

Add a failing regression test before a behavior change. Record the intended assertion failure, fix it and rerun affected gates on the exact candidate. Preserve all checks. Add native xUnit cases by behavior under `tests/Forge.Native.Tests/*Tests.cs`. Review analyzer warnings. Coverlet must measure at least 95% total line coverage across `src/`. Update the public type lists in both load checks. Rebuild and include `lib/Forge.Native.dll` and `lib/Forge.Native.sha256` with source changes. Confirm both hashes and test the source fallback.

Use `pwsh.exe` in WSL for Windows commands. CI uses Python 3.12. Report the Windows jobs `selftest`, `unit-tests`, `trainer-tests` and the PR-only `trainer-smoke` separately. CPU training and conversion do not prove NVIDIA behavior. Report PASS, FAIL, NOT_RUN or BLOCKED per criterion with the commit or local changes, commands, actual exits, counts, skips and gaps.

A normal start requires permission. The launcher accepts `.\Start-Forge.cmd [-RepoDir <llama.cpp folder>] [-ModelsDir <folder>]`.

From WSL, `pwsh.exe` runs through interop when the checkout is on a Windows drive, and it starts in the Windows path of the current folder. It is a normal Windows process: the Bash sandbox does not limit what it writes or which hosts it reaches.

Test switches (see the `param` block):

- `-SelfTest`: no window. Builds everything, runs the checks at the end of `Forge.ps1`, exits 1 when a check failed. Offline, about one minute. It also runs the real `llama-server.exe` that Forge would use (`$ServerExe`) with `--version`.
- `-SmokeTest`: shows the window for 6 seconds, starts WebView2 on the Chat page, prints `webview: ok` or `webview: FAILED ...`.
- `-Snapshot`: shows the window and rewrites the tracked PNGs in `docs/screenshots/`. The base version can contact Hugging Face. Read the snapshot path on the actual branch before each approved capture.
- `-BuildTest`: no window. A real `git fetch`, then CMake configure and build of the user's llama.cpp folder; prints the log.
- `-SetupTest 'key=value;key=value'`: fills `$script:setupSim`. Find the keys with `grep -n "setupSim\[" Forge.ps1`. There are two kinds:
  - Simulated states, also in the normal window (which is then a test run, so it saves nothing): a tool name from `$script:setupTools` set to `missing` or `old` (`CMake=missing;Git=old`), `repo=none`, `models=none`, `gpu=<maker>`, `winget=none`, `vsnocpp=<folder>`, and `fake=1;fakecode=<n>` (an install that only echoes and exits with that code).
  - Live tests, only with `-SelfTest`, over the network: `hftest=<owner/repo>` downloads its smallest model into a temp folder (add `runtest=...` to load it and ask it a question), `dltest=<backend>` downloads llama.cpp release programs into a temp folder, `mrepo=` and `mtest=` read Hugging Face for the Models page.

**Run only a plain `-SelfTest` without asking.** Ask the user before a normal start, any other switch (including `-Tray`), or a live `-SetupTest` key. Each `-Snapshot` needs separate approval for its revision, inputs and effects. Ask separately for installs, live requests, weight downloads, model loads, real training and publication. These open windows on the user's desktop (a second start can signal the first instance or show a dialog), write the user's `%LOCALAPPDATA%\Forge\webview` (`-SmokeTest`, `-Snapshot`), change tracked files (`-Snapshot`), fetch and build the user's llama.cpp folder (`-BuildTest`), or download models and programs (live keys).

Run the full self-test. `Assert-Check <bool> '<name>'` prints `check ok:` or `check FAILED:`. Inspect `checks failed:`, `skipped:` and the process exit code. Informational lines alone do not prove a pass. A new check must stay offline: the Models checks point `$script:hfSite` at `http://127.0.0.1:9` and put it back after. Some actions are a script block in a variable (`$script:moveFile`, `$script:setClipboard`), so a check can put a stand-in there (a move that fails, a clipboard that is not the user's) and put the real one back in `finally`.

The last check (the data folder holds what it held before) is not counted when the folder changed while a Forge window of the same data folder ran, because that window can write the folder. The output then has a line with `data folder check not counted`. Filter for it too: a fix of a writer in the data folder is proved only by a run without that line.

## Architecture

`Forge.ps1` runs from top to bottom, so a function must be defined above the top-level code that calls it. The order:

1. `param`, path validation and `Add-Type` for WPF and WebView2. `Import-ForgeNative` loads the DLL or compiles the C# source fallback. `LlamaLoadProgress` reads `/models/sse`. `LlamaProcRunner` pumps process output into a `ConcurrentQueue`. `Initialize-KillJob` handles the job helper.
2. The data folder, the test-run guard, the lock that permits one Forge for each data folder (a named semaphore: `Get-OneForgeLock`; a second normal start calls `Show-OtherForge` and exits; a test run does not take the lock), the llama.cpp folder (with `LlamaGui.FinalPath`, a C# call for the final path of a folder, used by `Get-CanonicalDir`), the API key, `Get-Models`.
3. The whole window as one XAML here-string. Every element with an `x:Name` is in the `$ui` hashtable (`$ui.StartBtn`, `$ui['T_Temp']`). The pages are elements named `Page<Name>`. `Show-Page` switches them and starts the first work of a page (the Setup checks, the first Hugging Face list).
4. Functions by area, under banner comments: the server and the Performance settings (`$script:tune`, profiles, `Start-Server`, `Stop-Server`, `Update-Status`), `Version check, update, clone and build`, `Setup: ...`, Models, Datasets and their shared transfers, `Setup: install or update one tool with winget`, `the step runner`, then check, build, update and clone.
5. Startup (`Update-Models`, `Restore-Settings`, `Update-Versions`), the event handlers, two timers, the `Closing` handler.
6. The blocks of the test switches, then `$win.ShowDialog()`.

**One thread.** All PowerShell code runs on the WPF dispatcher thread. There are no runspaces and no jobs. Background work is .NET only and fills queues or fields (the code says: "output handlers run on .NET threads, so they only fill a queue; the UI timer drains it"). Two `DispatcherTimer`s poll:

- `$timer`, every second: `Update-Status` moves the server log, checks `/health`, and adopts a `llama-server` that was started outside Forge on the same port.
- `$taskTimer`, every 300 ms: `Update-Tasks` (the step runner), `Update-LoadBar`, `Update-SetupProgress`, `Update-SetupTest`, `Update-HfJobs` (Hugging Face `HttpClient` tasks, one open request per kind), `Clear-StaleBusy`, `Update-SetupNext` and `Update-DetailButtons`. It also updates the speed test, rollback and window requests.

**Processes.** Use `$runner` for the server, `$task` for normal steps and `$script:testRunner` for the Setup test. `Start-TransferStep` creates a runner for each transfer step. `Start-Steps` registers the list and the success, failure and cancel handlers. `Update-Tasks` advances after exit code 0. A step can inspect output and add steps. Preserve `-noCancel` on steps such as a Git checkout, merge or winget install.

**Work and Quit.** Use `Test-WorkBlocked` for shutdown and a pending transfer quit. Gate both actions and button state with `Test-WorkRuns`, including the 300 ms updates. Repeat work and ownership checks after questions and replies. `Test-SetupRuns` prevents a redraw over active Setup controls. Keep the transfer owner, quit request and cleanup together until the runner stops. Hiding the window keeps the task active.

**State** is in `$script:` variables. In a function or an event handler, assign with `$script:`, because a plain assignment makes a local variable.

**Folders.**

- User data is in `%LOCALAPPDATA%\Forge`: settings, profiles, the Setup state, the models file (`models.json`: the models folder, the favorites, the repository of each part file, and the records of the checked files), `datasets.json` for the dataset catalog, `api-key.txt`, `webview\` for the embedded page, and `llama\` for the ready programs that Setup downloads. At start, Forge copies settings, the key and `webview` from the prototype folder `%LOCALAPPDATA%\LlamaServerGui` when they are missing. It changes nothing in that folder.
- The llama.cpp folder is `-RepoDir`, else the saved folder, else the parent folder of Forge, else the Forge folder. It must have `.git`, `CMakeLists.txt` and `tools\server` (`Test-IsRepo`). The build goes to `<repo>\build-win` with Ninja, for CUDA, Vulkan or the CPU, chosen from the GPU and the existing `CMakeCache.txt`.
- The server program is `<repo>\build-win\bin\llama-server.exe` when it exists, else `%LOCALAPPDATA%\Forge\llama\bin\llama-server.exe` (`Set-ServerExe`).

**A new Performance option** is a row in `$script:tune` plus a XAML control named `T_<Name>`: a TextBox, or for an enum a ComboBox whose first item is `(default)`. Validation, the command line, profiles and settings come from the table, and startup wires `$ui["T_<Name>"]` for each row.

## Rules the code keeps

Recent commits fixed breaks of these. Keep them, and prove a fix with an `Assert-Check`.

- **A test run writes and deletes nothing in `%LOCALAPPDATA%\Forge`.** `$script:testRun` is true for every test switch. Each writer and deleter there asks `Test-UserFileBlocked` first: `Save-Settings`, `Save-Profile`, `Remove-Profile`, `Save-SetupState`, `Save-ModelsData`, `New-ApiKey`, `Copy-PrototypeData`, `Start-ProgramsDownload`, `Complete-ProgramsDownload` and `Remove-SetupTemp`. `Save-ModelsData` and `Save-DatasetsData` use `Test-CatalogWriteBlocked` to guard the destination and temporary file. Guard each new writer and delete operation. Keep reads available in tests. Use `Test-RegistryBlocked` for registry changes. See `Invoke-WithTransferFiles` for transfer fixtures. The one exception is `webview` in `-SmokeTest` and `-Snapshot`. The self test ends with a check that compares the folder (names, sizes and times, without `webview`) with a print taken before startup. Checks that need files use temp files and put the real values back in `finally` (`Invoke-WithTempModels`, `Invoke-WithTempPrograms`).
- **Questions.** `Confirm-User` asks a yes/no question, and answers No by itself in `-SelfTest` and `-BuildTest`.
- **API keys.** The key comes from `api-key.txt` (ASCII, no BOM). The command line gets `--api-key-file <path>`, and the value reaches the server in `LLAMA_API_KEY` (`$runner.Start(..., $script:startKey)`). `Start-Server` refuses `--api-key` and `--hf-token` in the extra options. `Add-Log` masks `$script:secretValues` and words that look like keys. Settings and profiles never hold a key. Two clients can send the server key. `LlamaLoadProgress` requests `/models/sse`. `Update-Monitor` uses `LlamaStats` for `/metrics` and `/slots`. Both use `Open-CheckedConnection` to confirm the socket belongs to the server this window started. `Get-Text` and the current public Hugging Face requests send no key or account data. Keep any future Hub token out of child processes, settings, diagnostic text, screenshots and reports.
- **An update loses nothing.** There is no reset, clean or stash: git runs with `--ff-only` and `--no-overwrite-ignore`, and tracked local changes stop the update. A build first copies `build-win\bin` to `bin.before-update`, and puts it back when the build fails or is cancelled. If that fails, `restore-needed.txt` stops Start until a build completes.
- **A model file belongs to a model only with its record.** `Get-ModelDir` uses `<models>\<owner>\<name>`. Keep reads of the old `<models>\<name>` layout. Compare repository, SHA-256, size and write time. Use `Get-ModelFileState` for the details, download, disk estimate and "Check it". Keep checksums, ownership records and the rollback in `Complete-ModelSwap`. Do not assume recovery after a forced exit between moves.
- **Transfers.** Model and split downloads and resumes require NTFS or ReFS with reliable file IDs. Keep fresh drive and file checks after replies and confirmation. Delete retained bytes only with current proof and consent. A `.forge-work` file can still have a writer. Treat a damaged catalog as a separate recovery case.
- **Trainer.** Keep the JSON Lines rules and event reader consistent with `train/forge_train.py`. Keep sample text and credentials out of logs. Preserve memory measurements and the distinction between an estimate and measured use. The CPU smoke job in `.github/workflows/selftest.yml` invokes `tools/Test-Trainer.ps1`.
- **The picture file (mmproj) of a model must be its own.** `Get-ModelMmproj`: the model file and the picture file have records of the same repository, or both have no record. With no match the server gets no `--mmproj`. `Get-ServerArgs` asks again at Start, and Start shows and logs the same list of arguments that it launches (`Show-StartCommand`).
- **The Setup test server takes no settings from outside.** `Get-TestEnv` removes every `LLAMA_ARG_*` name and `LLAMA_API_KEY` from its environment, it gets `--no-agent` when the program knows the option, and the test stops unless `GET /tools` answers 403.
- **A server that Forge did not start** is stopped only after a question, and only when it is the same process (id and start time) that Forge adopted.
- llama.cpp reads `-ngl auto` and `-ngl all` only in lower case (`Get-LayersArg`).

## Conventions and delivery

- Comments, UI text, log lines, the README and commit messages use short, plain sentences in simple words, with no contractions. `Forge.ps1` is ASCII only. `.gitattributes` keeps `*.cmd` CRLF and the other text files LF.
- Indent PowerShell and C# with four spaces. Use same-line opening braces and Verb-Noun function names such as `Start-Server`. Keep named controls in `$ui` and shared state in `$script:`.
- Begin a commit subject with the area, for example `Server: after a stop the address follows the port box`. State the cause, fix and before/after test results. Omit worker and tool credits. A new self-test case must fail with exit code 1 against unchanged production code before the fix.
- Describe the user-visible change, link related issues and include approved real screenshots for UI changes. Keep private plans outside Git. Push only an approved branch. Never force push, push to `main` or rebase published work. The owner handles merge and review resolution.
