<h1 align="center">Forge</h1>

<p align="center">One window to run, tune and update llama.cpp on Windows.</p>

<p align="center"><img src="docs/screenshots/Loading-Server.png" alt="Forge while a model loads, with its progress bar"></p>

## Why

- **Start, stop, pick a model.** A real progress bar while it loads.
- **Tune without flags.** GPU layers, context, threads, sampling. Save them as profiles.
- **Stay current.** Update and build llama.cpp, stable or development. A failed build puts the old one back.
- **Chat and code inside.** The server's own chat page, in the same window.
- **Keys kept safe.** One click makes an API key. It stays out of logs and saved settings.

| Performance | Update |
| :---: | :---: |
| ![Performance settings page](docs/screenshots/Perf.png) | ![Update page](docs/screenshots/Update.png) |

## Quick start

```powershell
git clone https://github.com/bankielewicz/Forge.git
cd Forge
.\Start-Forge.cmd
```

Pick a model, press **Start**. No llama.cpp yet? The Update page clones and builds it.

## Requirements

- Windows 10 or 11, PowerShell 7, WebView2 Runtime
- GGUF models in `C:\Models`, or pass `-ModelsDir`
- To build: Git, Visual Studio C++ tools, CMake, Ninja, and the CUDA toolkit for NVIDIA cards. Forge checks each one and shows the fix.
