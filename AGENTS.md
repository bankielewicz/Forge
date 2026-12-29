# Repository Guidelines

@ADD.md

Before designing or reviewing a Forge screen or workflow, read `ADD.md` in this worktree root if present. If it is missing, continue with the tracked guides. Keep the file and its contents private. Never include them in commits, pull requests or prompts sent to external services.

## Work in the assigned checkout

Start each part and each push from the assigned worktree. Confirm its root, branch, HEAD, changes and current GitHub `main`. Use `git merge-base --is-ancestor <live-main-sha> HEAD`. If it fails, stop for integration. Preserve other worktrees, uncommitted files and previous captures. A helper with a fixed checkout path can test the wrong revision.

Follow the current brief and acceptance criteria. On the coordinated Forge build, Worker 1 owns Windows builds and self-tests. Run them one at a time. Check free disk, available RAM, Windows commit headroom and GPU use before and after each run. Leave other processes alone. Keep compact logs outside the checkout.

## Resolve ambiguity

When a requirement, result or design choice is unclear, state what is uncertain and which decision it affects. Check the current request, acceptance criteria, code and tests first. Approach it as a member of an AI lab training models. Choose the role closest to the decision. Use its methods without claiming credentials or affiliation.

- An NVIDIA hardware or firmware engineer checks GPU limits, drivers, memory pressure and data transfer.
- A graphics designer checks layout, legibility, keyboard access and the next action at each window size.
- A data scientist checks the data split, training method, baseline and quality measures.
- A senior architect checks ownership, permissions, component boundaries and recovery.
- A senior developer traces the failing path and writes the smallest test that distinguishes the options.

For technical uncertainty, search the web with public terms only. Prefer version-matched open-source code, maintainer articles and reproducible measurements. Check vendor documentation for hardware limits. Seek articles by AI MVPs and practitioners who built or measured the system. Verify the author, date and setup. Keep private paths, data, logs and credentials out of queries. If search is unavailable or prohibited, state the gap.

Start with the sources that fit the question. Check for newer evidence.

- For engine behavior, read the source and documentation for the build in use. The [Basalt GPU guide](https://github.com/jesdga95/basalt/blob/main/docs/configuration/gpus.md) covers GPU configuration.
- For a hardware benchmark, see [Georgi Gerganov on llama.cpp performance on NVIDIA DGX Spark](https://github.com/ggml-org/llama.cpp/discussions/16578). Keep results for each engine and device separate.
- For model design and training, see [SmolLM3 experiments](https://huggingface.co/blog/smollm3), [Unsloth on RTX and B200](https://unsloth.ai/docs/blog/fine-tuning-llms-with-blackwell-rtx-50-series-and-unsloth) and [AI MVP Sebastiano Galazzo on fine-tuning](https://www.infoq.com/presentations/mixture-expert-models/).
- For inference tuning, see [AI MVP Hazem Ali on model architecture](https://techcommunity.microsoft.com/blog/educatordeveloperblog/the-hidden-architecture-of-nano-architectures/4493391) and [NVIDIA on AIPerf at scale](https://developer.nvidia.com/blog/benchmarking-llm-inference-at-scale-with-aiperf/).

Separate consumer and lab hardware. Match the engine version, GPU, driver, model, precision, context, batch and concurrency. Report prompt processing and generation separately. Distinguish VRAM, free RAM and Windows commit. Label estimates and published results separately from Forge measurements.

Cite the sources that affect the choice. State the tradeoff, recommendation and local check. Ask the owner about unresolved choices that change scope, cost, data access or acceptance. Continue independent work. Research grants no new approval for installs, runs, publication or changes to safeguards.

## Project structure

`Start-Forge.cmd` launches `Forge.ps1` on Windows 10 or 11 with the WebView2 Runtime. Use PowerShell 7.4 or newer for the .NET 8 DLL. The script holds the WPF window, inline XAML, handlers and headless checks. `src/` holds the native helpers and rules. `lib/` ships Forge.Native and WebView2. `train/` holds the Python trainer, requirements and tests. `tools/` holds the build and test scripts. The site uses `docs/index.html` and `docs/whats-new.html`. The README and site use `docs/screenshots/`.

Build the live UI from the approved mockups. As each view ships, update its README and `docs/whats-new.html` pictures with approved captures of the working app. Follow the accepted plan for the current part. Keep one set of actions, data and work checks across Simple, Normal and Developer. A layout switch must keep the task and selection. Use sample data only in tests and approved captures. A mockup proves no runtime behavior.

## Run and build

Only plain `-SelfTest` is preapproved among app switches. Ask first for a normal start, `-SmokeTest`, `-BuildTest`, `-SetupTest`, `-Tray` or each `-Snapshot`. A snapshot replaces tracked pictures. Confirm the exact revision, inputs and effects. Get separate approval for installs, live requests, weight downloads, model loads, real training and publication. The example starts a real window.

```powershell
.\Start-Forge.cmd -ModelsDir C:\Models
```

Run from the worktree root on Windows. From WSL use `pwsh.exe` for Windows commands. The native scripts require .NET SDK 8 or newer.

Use one exclusive folder under `C:\Projects\_buildtmp` per worktree. Derive its name from the full path. Checkouts in different folders can share a name. The markers in `forge-native-build` and `forge-native-tests` identify only the script that made the folder. Check the output path and its owner before reuse. Stop if ownership is unclear, a folder is in use, a path contains a link or an existing output lacks its marker. Never empty the parent. If Forge or a self-test holds the DLL, wait for it to close.

```powershell
$worktree = (Get-Item -LiteralPath .).FullName
$bytes = [Text.Encoding]::UTF8.GetBytes($worktree)
$worktreeId = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
$buildDir = Join-Path 'C:\Projects\_buildtmp' ('forge-' + $worktreeId.Substring(0, 24))
pwsh -NoProfile -File .\tools\Build-Native.ps1 -BuildDir $buildDir
```

Rebuild after changes in `src/`. Keep the DLL load lists in the build and self-test in sync with public types. Commit `lib/Forge.Native.dll` and `lib/Forge.Native.sha256` with the source. The self-test compares both hashes. Check source fallback separately.

## Coding style and safety

Use four spaces and same-line opening braces in PowerShell and C#. Keep `Forge.ps1` ASCII. Follow `.gitattributes` for LF text and CRLF batch files. Use short, plain sentences without contractions. Name functions Verb-Noun, such as `Start-Server`. Define them above top-level calls. Access named controls through `$ui` and shared state through `$script:`.

Keep WPF changes on the dispatcher. Use the existing .NET queues for background work. Apply `Test-WorkRuns` to buttons and actions. Recheck ownership after a prompt or reply. Protect file identity, rollback and confirmed deletion. Never include keys or tokens in commands, logs, settings, screenshots or reports.

## Tests and evidence

Add a failing test before a behavior change. Record the expected assertion failure on unchanged production code. Fix the behavior, rerun the test, refactor and repeat affected gates on the final candidate. Preserve existing checks and thresholds.

- Add offline `Assert-Check` cases to `-SelfTest`. Use temporary files and restore state in `finally`. Guard writes and deletes under `%LOCALAPPDATA%\Forge` with `Test-UserFileBlocked`. Keep the registry guard. A skipped data folder comparison cannot prove isolation.
- Put xUnit cases in `tests/Forge.Native.Tests/*Tests.cs`. Name tests by behavior, such as `Loaded_WithNoStages_KeepsIndexZero`. Review analyzer warnings. Coverlet must measure at least 95% total line coverage across `src/`.
- Use standard-library tests for the trainer. Run the commands below separately. Inspect each exit code before the next command. Use the same `$buildDir` as above. CI uses Python 3.12.

```powershell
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

Report each criterion as PASS, FAIL, NOT_RUN or BLOCKED. Cite the revision or working tree, commands, exit codes, counts, skips and remaining gaps. For PRs report `selftest`, `unit-tests`, `trainer-tests` and `trainer-smoke` separately. The PR smoke job exercises CPU training and conversion. GPU and real UI evidence require separate trials.

## Commits and pull requests

Use an area-first subject, such as `Server: after a stop the address follows the port box`. Give the cause, fix and before/after evidence in the body. Omit tool and worker credits. Link related issues. Describe user-visible changes and include approved, actual screenshots for UI changes. Keep private plans and mockups outside Git. Push only an approved feature branch. Never force push, push to `main` or rebase published history. Leave merge and review resolution to the owner.
