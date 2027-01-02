# Forge Desktop 0.1.0-beta.1

Ask a local model about one text file and check its answer against the lines it cites. Save what you expect a good answer to say. Try a second response style and switch back without asking the model a third time.

Use `Forge.Desktop.exe` for the C# beta. `Start-Forge.cmd` still opens the [PowerShell app](../../README.md) for model management. [Build the beta](#build-from-source) or [plan a download offline](#plan-a-download-offline).

## Before you begin

- The app targets Windows 10 build 17763 or later, including Windows 11. These steps use x64. To build from source, use the .NET 10 SDK and PowerShell 7. A framework-dependent build needs the .NET 10 Desktop Runtime.
- The formatted answer uses the Microsoft Edge WebView2 Runtime. Choose **Show plain text** to select the same words in a Windows text field. Forge shows plain text automatically if the viewer cannot start.
- For a reply, use a trusted local llama.cpp server with one model already loaded and no key requirement. The beta connects to `127.0.0.1` on the port you choose. It cannot send an API key or select a model in a router. The server started by the PowerShell app may require a key. Keep its protection in place.
- Use a regular UTF-8 `.md` or `.txt` file with at most 32 KiB and 400 lines. Choose a local file that is available offline, without links, junctions or other names for the same file. The model needs room for the question, the numbered text and a reply.

**Use this file** checks the file through Windows, including a file selected from WSL. Windows may be unable to report the owner even when the path is correct. Forge stops that read if it cannot verify the file.

**Read with WSL…** is a separate choice for a WSL file. Use it only with a distribution you trust. The reader runs on x64 Linux. It needs .NET 10 at `/usr/bin/dotnet` and access to the app folder through the standard drive mount, such as `/mnt/c`. Choose a file owned by your regular Linux user on the root file system of that distribution. Files on other mounts and files owned by root do not qualify. Forge verifies the owner and file identity before and after reading the open file. It runs without a shell and installs nothing.

You can choose a file and plan a download without a server. Checking a model or sending a question needs a running server.

## Try a question you can check

Create a text file with two lines. Use a new filename in a folder you control.

```text
A customer can return a lamp within 30 days.
After 30 days, offer a repair.
```

1. Select **Ask about a file**. Choose **Browse...** or enter a full Windows path. You can also select **WSL** and enter the distribution and exact Linux path, including letter case. Choose **Use this file** for Windows verification. Opening a WSL folder in Windows can start the distribution.

   For WSL files, including ones from **Browse...**, you can instead choose **Read with WSL…**. Confirm the distribution and path to let Forge run its C# reader. Forge checks the same file again during review, before sending and after the reply. Cancel the prompt to leave the reader closed. Choosing the file sends nothing to a model.
2. Enter the server port (default `8080`) and select **Check server**. This checks the model without sending your file. Enter "What can I offer on day 45?" Choose **Concise**, then **Review request**. You can cancel here without sending anything.
3. Review the file, question, model, port and response style. **Send once** sends the question, all the numbered lines, the model name and instructions. Forge leaves the path out. The server may keep logs. **Stop** discards a late reply. It cannot take back text the server has received.
4. Select **Show the passage**. Line 2 supports a repair. The passage comes from the copy used for this reply. Forge checks that the line exists. You decide whether it supports the answer.
5. Type the answer you expect, such as "Offer a repair." Choose **Review case**, pick a new `.forgecase` file on a local Windows drive and check the exact text. Choose **Save case**. Forge leaves existing files alone.
6. Select **Review Explain** to see a second request. Approve it only if you want to send the question and file again. Compare both answers and passages. Choose **Keep Concise** or **Use Explain**. After switching, **Go back to Concise** restores the first choice without a request.

## Move between tasks

Use **Menu** or **Ctrl+K** to find a task. Press **Escape** to return. On a wide Home or Project page, closing the menu leaves four shortcuts on the left. Point to an icon for its name or use **Tab** to reach it. The calculator keeps the full width. Choose **Resume project** on Home to get back to your question. Simple, Normal and Developer show the same work with different amounts of detail. **Colors** lets you preview a theme. Select **Use colors** to keep it for this session.

## What a case saves

Closing Forge clears the replies. A saved case omits the model name. **Open a case** shows the saved question, expected answer, response style, reference and source fingerprint. A `.forgecase` file is readable JSON. It includes the file name and folder, and the distribution for a WSL file. Anyone who can read the case can see those details and what you wrote. Treat it as private. Forge does not automatically include the source text or model replies. Opening a case never opens the source. While a case opens, your previous fields are locked. Choose **Stop** to keep editing the previous project. Choose the source and check the model again before sending another request. To use the WSL reader, confirm the distribution and file again.

| If this happens | What to do |
| --- | --- |
| Windows cannot verify a WSL file | Check the distribution and exact path. If you trust the distribution, choose **Read with WSL…** and review the named file. |
| The WSL reader is unavailable | Check that the distribution uses x64 Linux and already has .NET 10. Keep the complete app folder together on a drive the distribution can read. You can also choose a local Windows file you have permission to share. |
| The file changed | Read the changed file. Select it again and review the new request. |
| The server asks for a key | Keep its protection in place. This beta cannot send a key. Your draft stays in the window. You can plan a download offline. |
| The server is asleep, busy or missing | Check the model and port in your server app. Then check again in Forge Desktop. |
| The file does not fit the model context | Make a shorter copy. Select that copy and review it before sending. |
| The citation is missing or outside the text | Ask for a specific passage. Inspect the next reply before saving a case. |
| The case name is taken | Pick another name. Keep the earlier case. |

## Plan a download offline

From Home, choose **Plan a download**. Enter the full file size, how much you already have and the free space. The estimate assumes that any existing part belongs to this file. The calculator does not check the disk or download anything.

A number alone means GiB. The units are `GiB`, `MiB`, `KiB` and `B`, in exactly this spelling. A size in `B` is a whole number.
The decimal mark is a period or the decimal sign of Windows, with a digit on each side. Forge refuses signs between groups
of digits. A paste keeps the whole text or changes nothing.

For example, a file has `1.5` GiB, `512 MiB` of it is here, and `2 GiB` is free. Then 1 GiB is left to download.
Forge adds a margin of 2%, so 1,095,216,661 B must be free before the start. After the download 1 GiB stays free.

## Build from source

Run the blocks in order in one PowerShell 7 window, starting in the repository root. Each command runs from a project folder so `global.json` can select the .NET 10 SDK. The first build restores the pinned Microsoft WebView2 SDK (`1.0.4078.44`) and Windows targeting files if needed. The tests restore their own packages. Keep the whole output folder together, including the loader and third-party notices.

Use a local development folder that belongs to you. Follow the [worktree checks](../../AGENTS.md#run-and-build) before writing under `C:\Projects\_buildtmp`. Stop if a folder is a link, owned by someone else or in use. The next block creates a fresh directory with a record of the checkout that owns it. It leaves previous builds alone.

```powershell
$worktree = (Get-Item -LiteralPath .).FullName
$bytes = [Text.Encoding]::UTF8.GetBytes($worktree)
$worktreeId = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
$buildDir = Join-Path 'C:\Projects\_buildtmp' ('forge-' + $worktreeId.Substring(0, 24))
$run = Join-Path $buildDir ('desktop-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
Set-Content -LiteralPath "$run\worktree.txt" -Value $worktree -Encoding utf8 -ErrorAction Stop
```

Build the desktop app. Stop if the build fails.

```powershell
Push-Location -LiteralPath 'desktop\Forge.Desktop' -ErrorAction Stop
try {
    dotnet build Forge.Desktop.csproj -c Release --artifacts-path "$run\app"
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally {
    Pop-Location
}
```

### Start Forge Desktop

This opens a real window. The calculator works without a model. Selecting a file and checking the server are separate actions.

```powershell
& "$run\app\bin\Forge.Desktop\release\Forge.Desktop.exe"
```

### Run the tests

Close the window first. Run each block separately. Each assembly must reach 95% line coverage. The [Windows checks](../../.github/workflows/selftest.yml) verify the counts in each report. The Core tests use simulated model responses. The WPF tests use a hidden window and a stand-in for the embedded browser.

```powershell
Push-Location -LiteralPath 'tests\Forge.Core.Tests' -ErrorAction Stop
try {
    $out = Join-Path $run 'core-tests'
    dotnet test Forge.Core.Tests.csproj -c Release --artifacts-path $out `
        -p:CollectCoverage=true '-p:Include=[Forge.Core]*' `
        -p:CoverletOutputFormat=cobertura "-p:CoverletOutput=$out/coverage" `
        -p:Threshold=95 -p:ThresholdType=line -p:ThresholdStat=total
    if ($LASTEXITCODE -ne 0) { throw 'Core tests failed.' }
} finally {
    Pop-Location
}
```

```powershell
Push-Location -LiteralPath 'tests\Forge.Desktop.Tests' -ErrorAction Stop
try {
    $out = Join-Path $run 'desktop-tests'
    dotnet test Forge.Desktop.Tests.csproj -c Release --artifacts-path $out `
        -p:CollectCoverage=true '-p:Include=[Forge.Desktop]*' `
        -p:CoverletOutputFormat=cobertura "-p:CoverletOutput=$out/coverage" `
        -p:Threshold=95 -p:ThresholdType=line -p:ThresholdStat=total
    if ($LASTEXITCODE -ne 0) { throw 'Desktop tests failed.' }
} finally {
    Pop-Location
}
```

## Reproduce the desktop pictures

Use a fresh window with the default size and Foundry colors. Leave the server unchecked. Capture only the inside of the app window. These views belong to the C# app in `docs/screenshots/desktop`. The PowerShell screenshot command captures a different app.

1. [Desktop-Home-Simple.png](../../docs/screenshots/desktop/Desktop-Home-Simple.png) &middot; Select **Simple** on Home and focus **Ask about a file**.
2. [Desktop-Question-Normal.png](../../docs/screenshots/desktop/Desktop-Question-Normal.png) &middot; Select **Normal**, then **Ask about a file**. Keep the file path empty. Choose **Edit question** and type "What can I offer on day 45?" Focus **Review request** without sending.
3. [Desktop-Home-Developer.png](../../docs/screenshots/desktop/Desktop-Home-Developer.png) &middot; With the question still in the editor, choose **Menu**, then **Home**. Select **Developer** and focus **Resume project**.

## How it is built

- `WorkspaceSession` keeps the current task, layout, colors and calculator. `ProjectFlow` connects window actions to one `ProjectSession` in [Forge.Core](../Forge.Core/ProjectSession.cs).
- `WorkspaceView` manages navigation, review, focus and spoken status. `Looks.xaml` and `Palette` define styles and color roles.
- `WindowsTools` provides the file dialogs and the answer viewer. The app controls permissions. The viewer displays the model's words as text.

## Limits

- A case records the facts you reviewed. Changing a response style does not train or score a model.
- The calculator uses the sizes you type. It does not verify an existing part.
- The hidden tests cover the controls and their behavior. Check actual keyboard focus, pointers, high contrast, screen readers, scaling and WebView2 separately on Windows.
- The right-click menu of a text field uses Windows colors. On another display with different scaling, text can appear softer.
