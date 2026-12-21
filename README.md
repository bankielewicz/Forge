<h1 align="center">Forge</h1>

<p align="center">One window to run, tune and update llama.cpp on Windows.</p>

<p align="center"><a href="https://bankielewicz.github.io/Forge/">Website</a> &middot; <a href="https://bankielewicz.github.io/Forge/whats-new.html">New in Forge</a> &middot; <a href="CHANGELOG.md">Changelog</a></p>

<p align="center"><a href="docs/screenshots/Loading-Server.png"><img src="docs/screenshots/Loading-Server.png" alt="Server page while a sample model loads, with the progress bar and the message both at 84 percent"></a></p>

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
<summary>Run the server and chat</summary>
<p>Stopped, with the start command.<br><a href="docs/screenshots/Server.png"><img src="docs/screenshots/Server.png" alt="Server page when stopped, with the sample model, the local address 127.0.0.1:8080 and the full start command"></a></p>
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

- **[Preview a dataset.](https://bankielewicz.github.io/Forge/whats-new.html#datasets)** Read sample rows, pick question and answer columns and download a ready split. **Ready only** starts unchecked.
- **Find the fastest settings.** One button measures your model and marks a recommended set. The mark can favor lower GPU memory over the highest speed. No more guessing GPU layers.
- **Connect a coding tool.** A ready block for Claude Code, opencode or Continue.
- **See it work.** Live speed, GPU memory, RAM and slots.
- **Go back.** One button puts the previous build back.

[See it with pictures](https://bankielewicz.github.io/Forge/whats-new.html) &middot; [All changes](CHANGELOG.md)

## Quick start

```powershell
git clone https://github.com/bankielewicz/Forge.git
cd Forge
.\Start-Forge.cmd
```

New computer? Forge opens **Setup** and takes you through the steps. Else pick a model and press **Start**.

## Requirements

- Windows 10 or 11, PowerShell 7, WebView2 Runtime
- GGUF models in `C:\Models`, or pass `-ModelsDir`
- To download a model or dataset split, or continue a download, use NTFS or ReFS with reliable file IDs. Downloads do not work on exFAT. On the **Models** page, choose **Change folder**.
- To build llama.cpp yourself: Git, Visual Studio C++ tools, CMake, Ninja, and the CUDA toolkit (NVIDIA) or the Vulkan SDK (AMD, Intel). Setup can install them, or download ready programs instead.

## Forge's C# part

Forge's own C# is in `src/` and ships compiled as `lib/Forge.Native.dll`, so Forge compiles nothing when it starts. After a change in `src/`, build it again with the .NET SDK 8 or newer: `pwsh tools\Build-Native.ps1 -BuildDir <a folder outside the repository>`. The self test fails when the DLL does not match the source.
