# Changelog

What changed in Forge, newest first. The short version, with pictures: [New in Forge](https://bankielewicz.github.io/Forge/whats-new.html).

## Datasets on this computer

- **Preview a local file.** Choose **Add JSON Lines file** in **Datasets**. Review plain text, chat messages or question and answer pairs. The `.jsonl` file stays in place. Forge does not upload it.
- **Save a choice.** Selecting columns creates a draft. Use **Save mapping** or **Cancel**. For local files, Forge remembers the path, file details, fields and checks for up to 20,000 objects. It saves no example text. For public data, it saves a preference for the dataset and configuration.
- **Review saved data offline.** **Datasets** > **On this computer** lists local files at their original paths and installed splits from the current models folder. Use **Recheck** when offered. Clear **Ready only** to see unchecked or unavailable entries.
- **Confirm custom columns.** A public download or file check can ask to use the columns for that split and Parquet revision. Forge then checks that both columns are text in every file. If a file does not fit, Forge does not install the split or use the pair, and it keeps your choice and files. The choice applies only after verification. A different revision needs fresh confirmation.
- **Count matching columns.** The public list says how many datasets have matching columns. It does not say that a training run can start.
- **Keep older downloads.** Intact older splits still open offline with an unknown upstream revision. Recognized pairs still work. A split that needs custom columns may show **needs mapping**. Matching checksums cannot identify the revision. Confirming those columns may require a separate download and extra space. Forge keeps the original files.

## Home ([#10](https://github.com/bankielewicz/Forge/pull/10))

- **Start from Home.** On Home, pick a model, start it or find your next task. Choose **Simple**, **Normal** or **Developer** at the top right. Forge starts in Normal and remembers your choice.
- **Choose a model.** With the server stopped, **Change model** lists your installed models. **Use this model** selects a different model for the next start. **Cancel** or **Escape** leaves the previous model selected. Your search and the marked model stay while you compare the layouts.
- **Know which model runs.** While the server runs, Home shows the model Forge started. If Forge cannot identify the running model, it shows **Unknown model**. This can happen if another program started the server or extra options selected a different model.
- **Quick actions.** Press **Ctrl+K** to find a task. Unavailable actions explain why.
- **Activity.** It shows current work, the latest start and speed result from this session, and saved records. A start is recorded even if the server program could not start or the API key check failed. A start that Forge refuses before it calls the server program leaves the last record unchanged. A split model and a single file with a similar name have separate records and sizes.
- **System resources.** Forge checks available RAM and Windows commit even with the server stopped. GPU memory readings require an NVIDIA GPU and the `nvidia-smi` tool. If the GPU reading fails, Forge can still show valid RAM and Windows commit readings.
- **Developer details.** The preview marks invalid entries and shows **default** when **Parallel requests** is blank. The speed card distinguishes a test in progress from a test with no usable result.
- **Tests check their own server.** The Setup test and the speed test count a load only when the answer comes from the server that they started.
- **Keyboard return.** In Developer, open **Details** from **Choose a model**, **Activity** or **Quick actions** to check **System resources**. Press **Escape** to return, even if the keyboard focus is on a layout button. The focused control stays in view.
- **More pictures.** Simple and Developer bring the README and **New in Forge** to 17 pictures each.

[Take the Home walkthrough](https://bankielewicz.github.io/Forge/whats-new.html#home). The **Train** page cannot start a run yet.

## Setup and screenshots ([#8](https://github.com/bankielewicz/Forge/pull/8))

- **Read the whole tool list.** The **Setup** page wraps long tool details and shows the full Visual Studio command. All nine statuses fit on the Model step at the size shown in the guide. Smaller windows can scroll.
- **See more screens.** The guides gained a **Datasets** example and full-size links for all 15 pictures in that update.

## Trainer packages

- **Separate lists for NVIDIA and CPU.** The NVIDIA list of the trainer uses PyTorch with CUDA 13.0 and needs a compatible driver. The CPU list is for checks. Both are for CPython 3.12 on Windows x64. The converter keeps its own packages. The **Train** page cannot start a run yet.

## Performance and Copy ([#6](https://github.com/bankielewicz/Forge/pull/6))

- **Read every speed result.** The results use the full width of the card. Long reasons wrap, and the page scrolls to every row with the mouse wheel or the keyboard.
- **Copy the results.** **Copy** gives all rows as plain text. **Plain text** shows them as one text that you can select.
- **Try Copy again.** If a copy fails on **Server**, **Performance**, **Setup** or **Update**, a note says so and you can press **Copy** again.

## Datasets preview ([#5](https://github.com/bankielewicz/Forge/pull/5))

> These steps describe the original preview. To keep a column choice now, use [Save mapping](#datasets-on-this-computer).

- **Browse public datasets.** Open **Datasets** under **Models and data**. Search Hugging Face or try **Chat**, **Questions**, **Code** or **Most downloaded**. Forge cannot open gated datasets yet.
- **Read a sample.** **Ready only** starts unchecked. When checked, it shows only datasets marked **ready**. Select one to see up to three rows when a preview is available.
- **Pick two columns.** If **Ready only** is checked, clear it. Select a dataset marked **needs mapping**. Choose the question and answer columns. Forge remembers them. The preview shows the first pair.
- **Keep a favorite.** Press **Favorite** to save the dataset name in **Favorites** without downloading the data.

[See an example](https://bankielewicz.github.io/Forge/whats-new.html#datasets). The **Train** page cannot start a run yet.

### Downloads

- **Save a split.** Choose **Download** for a **ready** split. Forge saves it under `<models>\_train\datasets`. Here, `<models>` is your models folder. After a stop, choose **Continue** if offered.
- **Quit during a download.** Choose **Quit** from the tray menu and confirm the stop. If the transfer has not stopped after 30 seconds, choose **Keep waiting** or **Quit anyway**. If Forge cannot confirm the stop, the file may have to start again.

### Models folder

- **Recover a damaged model list.** If `models.json` is empty or damaged, choose **Recover list** on **Models**. After you confirm, Forge keeps a dated backup. You lose favorites and the saved folder. Model files stay on disk. Use **Check it** to verify them again.
- **Compatibility change from `main`.** Model and split downloads now require reliable file IDs. They no longer work on exFAT. Forge also refuses a network share if it cannot report its file system or supply reliable file IDs. Choose a models folder on NTFS or ReFS. Where offered, **Check it** can still verify an existing model file without file IDs or a download.
- **Leave the download files alone.** In the model folder, `.part` holds downloaded data. `.forge-part` records the source and progress. `.forge-lock` prevents two downloads from writing the same file. `.forge-old` backs up the previous file during replacement. Forge needs these files to resume a download or restore a backup.
- **Review leftover downloads.** Open **Models** > **On this computer** to see file sizes. Leave `.forge-work` files in place because a download may still be writing them. For a `.forge-kept` file, Forge offers **Remove this file** with confirmation only when it can verify the move. It cannot verify moves from an earlier session.

## Launch checks and placement ([#3](https://github.com/bankielewicz/Forge/pull/3))

### Added

- **The GPU layers, found for you.** Find the fastest settings lets llama.cpp fit the model to your card, and tries how much GPU memory to keep free.
- **GPU memory to keep free.** A new box on the Performance page (`--fit-target`). It counts when Layers on the GPU is `auto`.
- **The cause of a failed load.** The State card names the cause and a remedy: GPU memory, Windows commit memory, a missing file, a missing DLL, an old llama.cpp.
- **Checks before a start.** A model file or a picture file that is gone stops the start, with the reason. Nothing loads first.
- **A warning about memory.** Forge asks before a load when Windows has too little commit memory left for it.
- **Copy the last start.** One button copies what happened at the last start, with no key. Use it for a bug report.
- **GPU memory at Ready.** The State card shows how much GPU memory the server took. It shows with one NVIDIA card only.

### Changed

- **The model box follows the models folder.** A model that you add or remove shows when you come back to Forge.
- **A clearer end of the speed test.** When no set gives a speed, the summary says why.
- **A second start finds the right window.** It no longer brings a test run of Forge to the front.
- **The speed table marks the best set at the start of its row.** You see the mark without a scroll.

### Fixed

- The API key card said that the speed does not show with a key. That was out of date.
- A models folder with `[` or `]` in its name showed no models. A split model with `[` in its name showed a wrong part count and size. With `[` or `]` in the path of the llama.cpp folder, Start ran the program of another folder, or did not start.

### For developers

- A plain self test passes on a computer that cannot load `lib/Forge.Native.dll`, and lists the checks that it skipped. On GitHub those checks must pass.
- `tools\Build-Native.ps1` checks a new DLL before it changes `lib\`. A folder with an apostrophe in its name no longer breaks it.
- The self test checks each local link and picture of the README, this file and the website.

## 2026-12-11: Enhancements ([#2](https://github.com/bankielewicz/Forge/pull/2))

### Added

- **Find the fastest settings.** One button on the Performance page loads your model with several sets of values, measures each one and marks the best.
- **Connect a coding tool.** The Server page gives a ready block for Claude Code, opencode, Continue or any tool of the OpenAI API. The block never holds your key.
- **Live numbers.** While the server runs, the State card shows the speed, the GPU memory, the RAM and the slots.
- **A filter for the log.** Show lines with: only the lines that hold each word you type.
- **Each model keeps its settings.** Select a model again, and Use them puts back the settings that it ran with.
- **Go back and Go forward.** The Update page puts the programs of the previous build back, and undoes that.
- **Tray.** An icon with the state and the speed, and a menu: Open Forge, Stop the server, Copy the address, Start with Windows, Quit.

### Changed

- **Close hides the window.** The server and each job keep running. Quit in the tray menu ends Forge.
- **A second start shows the Forge that runs.** It does not start a second one.
- **The server ends with Forge.** Also when Forge is ended by force.
- **Forge's C# ships compiled.** `lib/Forge.Native.dll` loads at start, so Forge compiles nothing. A virus scanner can refuse code that is compiled in memory.

### Fixed

- The speed shows also when the server has an API key.

### For developers

- The self test runs on GitHub for each pull request.
- Unit tests for `src/`, with a gate at 95 percent line coverage.

## 2026-12-09: Setup and Models pages ([#1](https://github.com/bankielewicz/Forge/pull/1))

### Added

- **Setup page.** For a computer with nothing installed: the tools (found, missing or old, installed with winget), llama.cpp, a first model, and a test.
- **llama.cpp, your way.** Build it for your GPU (CUDA, Vulkan or CPU), or download ready programs with a size and SHA-256 check.
- **Models page.** Coding, trending and favorite models from Hugging Face, a search, the fit of each file for this computer, and downloads that continue after a stop.

### Fixed

- The launcher printed an error line at each start.
- Helper files (imatrix, mtp) were listed as models.
- Model files in subfolders were not read.

## 2026-12-08: First version

- **Start, stop, pick a model.** A real progress bar while it loads.
- **Tune without flags.** GPU layers, context, threads, sampling, saved as profiles.
- **Stay current.** Update and build llama.cpp, stable or development. A failed build puts the old one back.
- **Chat and code inside.** The server's own chat page, in the same window.
- **Keys kept safe.** One click makes an API key. It stays out of logs and saved settings.
