<h1 align="center">Forge</h1>

<p align="center">Run local models on Windows and check their answers against your files.</p>

<p align="center"><a href="https://bankielewicz.github.io/Forge/">Website</a> &middot; <a href="https://bankielewicz.github.io/Forge/whats-new.html">New in Forge</a> &middot; <a href="CHANGELOG.md">Changelog</a></p>

## Forge Desktop 0.1.0-beta.1

Ask a local model about one small Windows or WSL text file. Check the lines it cites, save the answer you expect and compare two response styles. You can draft a question or plan a download offline.

For replies, use a trusted local llama.cpp server with one model loaded. The beta cannot send a key. If your server requires a key, leave its protection in place.

**Use this file** asks Windows to verify the file and its owner. For a WSL file, you can also choose **Read with WSL…**. Confirm the distribution and exact path only if you trust that distribution. Forge can start it and run the included C# reader there. This option requires .NET 10 on x64 Linux. You review a separate request before sending any text to the model.

[Build the beta with the .NET 10 SDK](desktop/Forge.Desktop/README.md#build-from-source) &middot; [Try a question](desktop/Forge.Desktop/README.md#try-a-question-you-can-check) &middot; [See the walkthrough](https://bankielewicz.github.io/Forge/whats-new.html#desktop)

<p align="center"><a href="docs/screenshots/desktop/Desktop-Question-Normal.png"><img src="docs/screenshots/desktop/Desktop-Question-Normal.png" alt="Normal layout with the question What can I offer on day 45? Concise is selected and Review request has focus."></a><br>The question is still a draft. Choose a file and check the server before review.</p>

<details>
<summary>See Simple and Developer on Home</summary>

<p align="center"><a href="docs/screenshots/desktop/Desktop-Home-Simple.png"><img src="docs/screenshots/desktop/Desktop-Home-Simple.png" alt="Simple Home with Ask about a file focused above Open a case and Plan a download."></a><br>Start with a file, open a saved case or plan a download.</p>

<p align="center"><a href="docs/screenshots/desktop/Desktop-Home-Developer.png"><img src="docs/screenshots/desktop/Desktop-Home-Developer.png" alt="Developer Home with Resume project focused and a summary of the question, response style, server and file limits."></a><br>Return to the same question and see the server status and file limits.</p>

</details>

## Forge (PowerShell)

`Start-Forge.cmd` opens the PowerShell app. Use it to install llama.cpp, download a model or start a server. The rest of this guide covers that app.

<p align="center">On <strong>Home</strong>, choose a model or press <strong>Ctrl+K</strong> to find a task. <strong>Normal</strong> shows recent activity. Switch to <strong>Simple</strong> to start a chat or <strong>Developer</strong> to inspect the next server start.</p>

<p align="center"><a href="https://bankielewicz.github.io/Forge/whats-new.html#home">Take the Home walkthrough</a></p>

<p align="center"><a href="docs/screenshots/Workspace-Simple.png"><img src="docs/screenshots/Workspace-Simple.png" alt="Simple Home shows a sample model ready to start, Start a chat and three tasks under More ways to use Forge."></a><br>Home in Simple, with sample data. Normal is the default. The <strong>Train</strong> page cannot start a run yet.</p>

## Why

- **Start from nothing.** Setup finds what is missing, installs it, gets llama.cpp and a first model, then tests it.
- **Find a model that fits.** Browse coding and chat models from Hugging Face, see which files fit your memory, download with a checksum.
- **Start, stop, pick a model.** A real progress bar while it loads. A load that fails says why, and what to do.
- **Tune without flags.** GPU layers, context, threads, sampling. Save them as profiles.
- **Stay current.** Update and build llama.cpp, stable or development. A failed build puts the old one back.
- **Chat and code inside.** The server's own chat page, in the same window.
- **Keys kept safe.** One click makes an API key. It stays out of logs and saved settings.

## Screenshots

The screenshots use sample data. Open a group, then select a picture to see it at full size.

<details>
<summary>Home in Developer</summary>
<p>Developer puts the inspector beside the task cards.<br><a href="docs/screenshots/Workspace-Developer.png"><img src="docs/screenshots/Workspace-Developer.png" alt="Developer Home shows Start server, four tasks, a preview of the next start and three memory readings marked Not read yet."></a></p>
<p>Both Home pictures show a stopped server before the first memory reading or speed test. The other screenshots use Normal.</p>
</details>

<details>
<summary>Run the server and chat</summary>
<p>Stopped, with the start command.<br><a href="docs/screenshots/Server.png"><img src="docs/screenshots/Server.png" alt="Server page when stopped, with the sample model, the local address 127.0.0.1:8080 and the full start command"></a></p>
<p>Loading, with the progress in percent.<br><a href="docs/screenshots/Loading-Server.png"><img src="docs/screenshots/Loading-Server.png" alt="Server page while a sample model loads, with the progress bar and the message both at 84 percent"></a></p>
<p>Chat and Code while a model loads.<br><a href="docs/screenshots/Loading-Chat.png"><img src="docs/screenshots/Loading-Chat.png" alt="Chat and Code page during the same load, with a matching progress bar and no conversation"></a></p>
<p>Running, with live speed and memory.<br><a href="docs/screenshots/Ready-Server.png"><img src="docs/screenshots/Ready-Server.png" alt="Server page while the server runs, with speed, GPU memory, RAM and slots on the State card (sample numbers)"></a></p>
<p>A failed load, with its cause and remedy.<br><a href="docs/screenshots/Failed-Server.png"><img src="docs/screenshots/Failed-Server.png" alt="Server page after a failed load. The State card names the cause and a remedy (sample)"></a></p>
<p>Chat and Code before the server starts.<br><a href="docs/screenshots/Chat.png"><img src="docs/screenshots/Chat.png" alt="Chat and Code page with an empty chat that asks you to start the server"></a></p>
</details>

<details>
<summary>Tune the settings</summary>
<p>Performance settings.<br><a href="docs/screenshots/Perf.png"><img src="docs/screenshots/Perf.png" alt="Performance page with the card Find the fastest settings and the first sampling settings"></a></p>
<p>Speed test results.<br><a href="docs/screenshots/Perf-SpeedTest.png"><img src="docs/screenshots/Perf-SpeedTest.png" alt="Five sample settings with three measured speeds, one stopped test and one failed load. Forge marks the set that used 9.1 GB of GPU memory."></a></p>
<p>Sampling and reply settings.<br><a href="docs/screenshots/Perf-Generation.png"><img src="docs/screenshots/Perf-Generation.png" alt="Performance page at the sampling, reply and reasoning settings"></a></p>
</details>

<details>
<summary>Models and datasets</summary>
<p>Choose a model that fits.<br><a href="docs/screenshots/Models.png"><img src="docs/screenshots/Models.png" alt="Models page with the Coding list, sample/code-7b-GGUF and two download choices"></a></p>
<p>Preview a dataset.<br><a href="docs/screenshots/Datasets.png"><img src="docs/screenshots/Datasets.png" alt="Datasets page with sample/support-desk, two question and answer pairs, the train split and Download"></a></p>
</details>

<details>
<summary>Set up and update</summary>
<p>Get ready programs.<br><a href="docs/screenshots/Setup.png"><img src="docs/screenshots/Setup.png" alt="Setup page with ready programs chosen and three missing tools, with the whole Visual Studio command"></a></p>
<p>Build llama.cpp from source.<br><a href="docs/screenshots/Setup-Source.png"><img src="docs/screenshots/Setup-Source.png" alt="Setup page with Build for this computer chosen, the llama.cpp folder and the tool list"></a></p>
<p>Get your first model.<br><a href="docs/screenshots/Setup-Model.png"><img src="docs/screenshots/Setup-Model.png" alt="Setup model step with no model chosen, the link Open the Models page and all nine tool rows"></a></p>
<p>Update llama.cpp or go back.<br><a href="docs/screenshots/Update.png"><img src="docs/screenshots/Update.png" alt="Update page with a sample release, its build number and the button Go back"></a></p>
</details>

## New in Forge

- **[Ask about a file.](https://bankielewicz.github.io/Forge/whats-new.html#desktop)** Use the separate C# beta to review a request, check a citation and save a case.
- **[Start from Home.](https://bankielewicz.github.io/Forge/whats-new.html#home)** Choose a model, find a task with **Ctrl+K** and see recent work in **Activity**.
- **[Preview a dataset.](https://bankielewicz.github.io/Forge/whats-new.html#datasets)** Read sample rows, pick question and answer columns and download a ready split. **Ready only** starts unchecked.
- **Find the fastest settings.** One button measures your model and marks a recommended set. The mark can favor lower GPU memory over the highest speed. No more guessing GPU layers.
- **Connect a coding tool.** A ready block for Claude Code, opencode or Continue.
- **See it work.** For a server that Forge started, the State card can show speed, RAM and slot use. GPU memory readings require an NVIDIA GPU and `nvidia-smi`.
- **Go back.** One button puts the previous build back.

[See it with pictures](https://bankielewicz.github.io/Forge/whats-new.html) &middot; [All changes](CHANGELOG.md)

## Quick start

```powershell
git clone https://github.com/bankielewicz/Forge.git
cd Forge
.\Start-Forge.cmd
```

Forge opens **Setup** on a new computer. If you have finished Setup or Forge finds your llama.cpp folder, it opens **Home**.

In **Setup**, follow the steps to **Model** and choose **Open the Models page** to get your first model.

On **Home**, choose **Find a model** if you have none. With a model selected and the server stopped, choose **Start server** in Normal or Developer to stay on Home. In Simple, **Start a chat** starts the server and opens **Chat and Code**. Both use your **Performance** settings.

## Choose a model

1. With the server stopped, choose **Change model** on Home. **Choose a model** lists your installed models. The keyboard focus starts on the model box at the top.
2. Click **Search installed models** or press **Tab** to search by name. From the model box at the top, press **F4** to focus the list and use **Up** or **Down** to mark a model.
3. If the model is already selected, **Use this model** is disabled. Choose **Cancel** to keep it. To switch, mark a different model and choose **Use this model**. This selects it for the next start. Nothing starts yet.

### Compare layouts before choosing

- **Cancel** or **Escape** leaves the previous model selected. Choosing a page from the menu also cancels the pending choice, even if you pick the current page.
- **Browse models** opens the **Models** page to find a model to download. It changes no model.
- **Workspace layout** compares the layouts. Choose **Done** to return. Your search, the marked model and your place in the list are still there. A new layout does not confirm the choice.
- In Developer, open **Details** from **Choose a model** to check **System resources**. Press **Escape** to return to your choice, even if the keyboard focus is on a layout button. The focused control stays in view. A light frame marks it.
- A rescan can clear the mark, for example when the file is gone or was replaced. Then mark a model again.

### Know which model runs

While the server runs, Home shows the model Forge started. When the server stops, Home shows the model selected for the next start.

If Forge cannot identify the running model, it shows **Unknown model**. This can happen if another program started the server or extra options selected a different model.

## Choose a layout

Choose **Simple**, **Normal** or **Developer** at the top right. Forge starts in Normal and remembers your choice. Switching layouts keeps your page, model, settings and running tasks.

- **Simple** puts the next step first. After **Start a chat**, you can write when the model is ready.
- **Normal** keeps your model, tasks, recent activity and memory summary together beside the page menu.
- **Developer** adds an inspector for tuning. It previews selected settings for the next start and leaves out the API key. The speed chart compares the two measured replies for the fastest setting when results are available. At similar speeds, Forge may recommend a slower setting that uses less GPU memory.

Choose **Workspace layout** beside the layout buttons to compare the three.

### Find a task

- Open **Quick actions** with **Ctrl+K**, the magnifier or **All actions** on Home. Type a few letters to find a task.
- In Normal or Developer, choose **View all** under Recent activity. **Activity** shows current work, the latest start and speed result from this session, and saved records. It is not a full history. Where a record has an **Open** button, it takes you to the related page without restarting work.
- Open **System resources** with **Inspect** in Normal or **Details** in Developer. Forge checks available RAM and Windows commit even with the server stopped. GPU memory readings require an NVIDIA GPU and the `nvidia-smi` tool. Forge checks again each minute while the view is visible. Home reuses a reading for up to three minutes. Open System resources again to refresh it.
- **Not read yet** and **Unavailable** both mean a reading is missing. A reading of zero is a measured value.
- In Simple, open **Quick actions** and choose **View recent activity** or **Review memory**.

## If a start fails

1. Open **Server**. If it is hidden in Simple, choose **More**, then **Server**. When Forge recognizes a load failure, the State card suggests a fix. If you see only an error message or an exit code, check the Server log.
2. If the server program could not start, the log on that page says why. If the API key check failed, Forge stops the server and says so.
3. If Forge refuses a start before it calls the server program, read the latest message in the Server log. No new record exists. **Copy the last start** may refer to an earlier start or test.
4. For a recorded attempt, choose **Copy the last start** on the Log card. Check the UTC time and whether it was a start, Setup test or speed test. Keys are masked. Review personal paths before sharing.

## Requirements

- Windows 10 or 11, PowerShell 7, WebView2 Runtime
- GGUF models in `C:\Models`, or pass `-ModelsDir`
- To download a model or dataset split, or continue a download, use NTFS or ReFS with reliable file IDs. Downloads do not work on exFAT. On the **Models** page, choose **Change folder**.
- To build llama.cpp yourself: Git, Visual Studio C++ tools, CMake, Ninja, and the CUDA toolkit (NVIDIA) or the Vulkan SDK (AMD, Intel). Setup can install them, or download ready programs instead.

## C# helpers for the PowerShell app

[Forge Desktop](desktop/Forge.Desktop/README.md#build-from-source) uses the .NET 10 SDK and the projects in `desktop/`.

The PowerShell app uses the helpers in `src/`. They ship as `lib/Forge.Native.dll`. After a change in `src/`, build it again with the .NET SDK 8 or newer: `pwsh tools\Build-Native.ps1 -BuildDir <a folder outside the repository>`. The self test fails when the DLL does not match the source.
