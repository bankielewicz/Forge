<h1 align="center">Forge</h1>

<p align="center">One window to run, tune and update llama.cpp on Windows.</p>

<p align="center"><a href="https://bankielewicz.github.io/Forge/">Website</a> &middot; <a href="https://bankielewicz.github.io/Forge/whats-new.html">New in Forge</a> &middot; <a href="CHANGELOG.md">Changelog</a></p>

<p align="center"><img src="docs/screenshots/Loading-Server.png" alt="Forge while a model loads, with its progress bar"></p>

## Why

- **Start from nothing.** Setup finds what is missing, installs it, gets llama.cpp and a first model, then tests it.
- **Find a model that fits.** Browse coding and chat models from Hugging Face, see which files fit your memory, download with a checksum.
- **Start, stop, pick a model.** A real progress bar while it loads. A load that fails says why, and what to do.
- **Tune without flags.** GPU layers, context, threads, sampling. Save them as profiles.
- **Stay current.** Update and build llama.cpp, stable or development. A failed build puts the old one back.
- **Chat and code inside.** The server's own chat page, in the same window.
- **Keys kept safe.** One click makes an API key. It stays out of logs and saved settings.

| Performance | Update |
| :---: | :---: |
| ![Performance settings page](docs/screenshots/Perf.png) | ![Update page](docs/screenshots/Update.png) |

## New in Forge

- **[Preview a dataset.](https://bankielewicz.github.io/Forge/whats-new.html#datasets)** In this draft build, read sample rows, pick question and answer columns and download a ready split. **Ready only** starts unchecked.
- **Find the fastest settings.** One button measures your model and marks the best set. No more guessing GPU layers.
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
