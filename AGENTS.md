# Repository Guidelines

## Project Structure

Forge is a Windows desktop app for managing llama.cpp. `Start-Forge.cmd` launches `Forge.ps1`, which contains the WPF window, inline XAML, event handlers, and self-tests. The C# helpers in `src/` handle processes, load progress, and Windows APIs. `lib/` ships the compiled helpers and WebView2 libraries. The project site lives in `docs/index.html`, with README images in `docs/screenshots/`.

## Run and Build

Run commands from the repository root on Windows 10 or 11 with the WebView2 Runtime. Use PowerShell 7.4 or newer to load the .NET 8 DLL. Start Forge with the folder containing your GGUF models.

```powershell
.\Start-Forge.cmd -ModelsDir C:\Models
```

After editing `src/`, close Forge and any running self-test to release the DLL. The build and unit tests require .NET SDK 8 or newer and a build directory outside the checkout.

```powershell
pwsh -NoProfile -File .\tools\Build-Native.ps1 -BuildDir "$env:TEMP\ForgeDev"
```

Commit the rebuilt `lib/Forge.Native.dll` and `lib/Forge.Native.sha256` with the source changes. The self-test verifies the source and DLL hashes.

## Coding Style and Naming

Indent PowerShell and C# with four spaces and keep opening braces on the same line. Keep `Forge.ps1` ASCII. Follow `.gitattributes` for LF text and CRLF batch files. Review xUnit analyzer warnings in the `Test-Native.ps1` output.

Name PowerShell functions with Verb-Noun pairs such as `Start-Server`. Define them before top-level calls. Access named XAML controls through `$ui` and use `$script:` for shared state.

## Testing

Write a failing regression test before changing behavior. Run the same two checks as Windows CI.

```powershell
pwsh -NoProfile -STA -ExecutionPolicy Bypass -File .\Forge.ps1 -SelfTest
pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-Native.ps1 -BuildDir "$env:TEMP\ForgeDev" -Threshold 95
```

- Add offline `Assert-Check` calls to the headless `-SelfTest` block in `Forge.ps1`. Use temporary files and restore state in `finally`. Guard writes to `%LOCALAPPDATA%\Forge` with `Test-UserFileBlocked`. Check the exit code and report skipped parts separately.
- Put xUnit tests in `tests/Forge.Native.Tests/*Tests.cs`. Name methods by behavior, such as `Loaded_WithNoStages_KeepsIndexZero`. Coverlet must measure at least 95% total line coverage across `src/`.

## Commits and Pull Requests

Prefix commit subjects with the area, as in `Server: after a stop the address follows the port box`. Explain the cause and fix in the body, with test results before and after the change.

In pull requests, describe the user-visible change and summarize both CI checks. Link related issues and include screenshots for UI changes.
