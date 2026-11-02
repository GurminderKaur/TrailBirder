# TrailBirder 🐦

[![CI](https://github.com/GurminderKaur/TrailBirder/actions/workflows/ci.yml/badge.svg)](https://github.com/GurminderKaur/TrailBirder/actions/workflows/ci.yml)

> ⚠️ **Models are for non-commercial use only.** The BirdNET models in `models/` are licensed CC BY-NC-SA 4.0 (see [models/LICENSE.md](models/LICENSE.md)). The TrailBirder source code is MIT licensed.

**Offline bird-sound ID and field journal for Alberta trails, built in C# / .NET 10.**

Leave your phone in your pocket, record or listen on the trail, and get a species list plus a short field-journal entry. Everything runs on your own device. No signal, account, or cloud is needed.

```
▸ Listening · Inglewood Bird Sanctuary · Oct 10 — press Ctrl+C to stop
  11:18:17  Black-capped Chickadee       0.81 likely    ★ new today
  11:18:26  House Finch                  0.64 probable  ★ new today
  11:18:58  Dark-eyed Junco              0.74 likely    ★ new today
```

## How it works

| Step | Open piece | Runs on |
|---|---|---|
| Hear | Your mic (NAudio on Windows, `arecord` on Linux/Pi, ffmpeg on macOS) or recordings from your phone | Device |
| Identify | **BirdNET v2.4** (open-weight model from the Cornell Lab of Ornithology and TU Chemnitz), converted to ONNX and run with **ONNX Runtime** | Device CPU |
| Filter | BirdNET's **range model** turns latitude, longitude and week into the species plausible here now | Device CPU |
| Write up | A small **open-weight LLM** (Gemma, Llama, Qwen…) through **Ollama** writes the journal entry | Device, optional |

The range filter matters. On the test recording, the raw model also suggested *Chestnut-winged Cuckoo* (a bird of Asia) and *Hawfinch* (a bird of Europe). The range model gives both a score of 0 for Calgary in October, so they are dropped.

## Quick start

### 1. Install
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- **ffmpeg** (recommended; needed for phone formats like `.m4a` and for the mic on macOS)
  - Windows: `winget install -e --id Gyan.FFmpeg` · macOS: `brew install ffmpeg` · Pi/Linux: `sudo apt install ffmpeg alsa-utils`
- **Ollama** (optional, for the journal): install from <https://ollama.com>, then `ollama pull gemma3:4b`

### 2. Get the code (models included)
```bash
git clone https://github.com/GurminderKaur/TrailBirder.git
```
The BirdNET models are in `models/`, split into pieces under 25 MB:
```
models/birdnet.onnx.part1  part2  part3   (BirdNET audio classifier, 62 MB total)
models/meta.onnx.part1     part2          (BirdNET location/season filter, 29 MB total)
```
Building copies `models/` next to the executable. On first run the app joins the pieces into `birdnet.onnx` and `meta.onnx` there and checks them against `SHA256SUMS`. Your clone stays untouched.
To build the models yourself instead, see [Rebuilding the models](#rebuilding-the-models).

### 3. Run
```bash
cd TrailBirder/src/TrailBirder
dotnet run -c Release -- species --where fish-creek          # what could I hear there this week?
dotnet run -c Release -- listen  --where inglewood            # live, Ctrl+C to stop
dotnet run -c Release -- analyze ~/Recordings --where kananaskis --notes "-2°C, calm, overcast"
```
### 4. Test it now, with no recording of your own
BirdNET publishes a 2-minute example soundscape you can use as a test:
```bash
curl -L -o soundscape.wav https://raw.githubusercontent.com/birdnet-team/BirdNET-Analyzer/v1.5.1/birdnet_analyzer/example/soundscape.wav
dotnet run -c Release -- analyze soundscape.wav --where fish-creek --date 2026-10-10
```
You should get 5 species: Black-capped Chickadee (0.81), Dark-eyed Junco (0.74), House Finch (0.64), American Goldfinch (0.48) and Blue Jay (0.44). After the list, the journal streams in from Ollama.

For recordings of individual species, [xeno-canto.org](https://xeno-canto.org) has free bird recordings (`.mp3`, which needs ffmpeg). Credit the recordists if you share them.

### Windows, step by step
Run these in **PowerShell**. After the installs, close and reopen PowerShell so the new commands are found.
```powershell
winget install -e --id Git.Git
winget install -e --id Microsoft.DotNet.SDK.8
winget install -e --id Gyan.FFmpeg
winget install -e --id Ollama.Ollama
# --- close and reopen PowerShell ---
ollama pull gemma3:4b                       # ~3.3 GB; on 8 GB RAM or less use gemma3:1b and add --model gemma3:1b
mkdir $HOME\source\repos -Force; cd $HOME\source\repos
git clone https://github.com/GurminderKaur/TrailBirder.git
cd TrailBirder\src\TrailBirder
dotnet run -c Release -- species --where inglewood
```
- **Clone location:** avoid a OneDrive-synced folder such as Documents. Build output and model files are large, and OneDrive can lock them mid-build.
- **Microphone:** for `listen`, open **Settings → Privacy & security → Microphone** and turn on both *Microphone access* and *Let desktop apps access your microphone*.
- **Your recordings:** keep phone voice memos in their own folder, for example `mkdir $HOME\memos`, then run `dotnet run -c Release -- analyze $HOME\memos --where inglewood`.
- **Where results go:** `C:\Users\<you>\TrailBirder\sessions\`. Open it with `explorer $HOME\TrailBirder\sessions`.
- **No IDE needed:** the .NET SDK and PowerShell are enough. VS Code is optional and handy for previewing `journal.md` (Ctrl+Shift+V).

| Problem | Fix |
|---|---|
| `'dotnet' is not recognized` | Close and reopen PowerShell. If that doesn't fix it, restart the laptop. |
| `Journal skipped: Ollama isn't running` | Start **Ollama** from the Start menu, then run the command again. |
| `…model 'gemma3:4b' isn't installed` | Run `ollama pull gemma3:4b`, or add `--model gemma3:1b`. |
| No birds detected | Get closer to the birds or out of the wind, or try `--min-conf 0.25`. |

### Single executable
Or publish a single executable once and carry it around:
```bash
dotnet publish src/TrailBirder -c Release -r win-x64      -o out   # Windows
dotnet publish src/TrailBirder -c Release -r osx-arm64    -o out   # Apple Silicon Mac
dotnet publish src/TrailBirder -c Release -r linux-arm64  -o out   # Raspberry Pi (64-bit OS)
./out/trailbirder listen --where elk-island
```

## Commands

| Command | What it does |
|---|---|
| `species` | Lists birds the range model expects at a place this week. No audio needed; useful before you go. |
| `listen` | Uses the live mic. Detections print as they happen, with ★ marking the first time a species is heard today. |
| `analyze <file/folder>` | Identifies birds in recordings (`.wav .m4a .mp3 .flac .ogg …`). |
| `journal [session]` | Writes or rewrites the journal for the latest session, for example at home if Ollama wasn't available on the trail. |
| `places` | Lists the built-in Alberta locations. |

**Alberta presets** (`--where`): `calgary`, `fish-creek`, `inglewood`, `glenmore`, `frank-lake`, `kananaskis`, `banff`, `waterton`, `lethbridge`, `red-deer`, `edmonton`, `elk-island`, `jasper`. You can also use `--lat 51.08 --lon -115.35 --place "Grassi Lakes"`.

Useful options: `--min-conf` (default `0.35`; `0.25` finds more birds and more mistakes, `0.7` is strict), `--date yyyy-mm-dd`, `--model llama3.2:3b`, `--no-journal`, `--minutes 30`, `--threads 4`.

## What you get after each outing
Each outing is saved to `~/TrailBirder/sessions/<date>_<place>/`:
- `journal.md`: a species table plus a locally written journal ("Field notes / Worth checking / Listen for next time")
- `clips/`: **the best 3-second clip per species**, so you can confirm an ID by ear before trusting it
- `detections.csv`: every detection with time and confidence, also appended to `~/TrailBirder/all-detections.csv` for your season list

The journal model only sees the detection table and the expected-species list. It is told not to invent species, to flag "possible" IDs as uncertain, and to remember that a clip count is not a bird count.

## Three ways to use it outside

1. **Phone recorder → laptop (easiest).** On the trail, record 5–10 minute voice memos while you stand still. At home or at the trailhead, run `analyze` on the folder.
   - Turn off any "enhance" or noise-reduction setting in the recorder app, because it can erase high bird notes.
2. **Laptop at a viewpoint or blind.** Run `listen` at a spot like Frank Lake or Inglewood, close the lid partway, and watch the birds instead of the screen.
3. **Raspberry Pi field box.** A Pi 4 or 5 with a USB mic and a power bank, running `listen --minutes 60 --no-journal`. Write the journal at home with `journal`. BirdNET-Pi runs this same model on a Pi 4, so the hardware can keep up.

### Alberta field notes (October)
- **Wind is the biggest problem**, more than distance. Shelter the mic behind your body or a tree, or use a foam windscreen.
- **Cold drains batteries fast.** Keep the phone or power bank in an inside pocket.
- **Mid-October is quieter for song.** Expect chickadees, nuthatches, jays, magpies, ravens, juncos, and waterfowl and late migrants on open water. Mornings are best.
- **In bear country (Kananaskis, Banff, Waterton) keep your ears free**: no earbuds, and carry bear spray. Watch the trail, not the terminal.
- **Don't play calls back to birds** to "test" the app. It stresses them, and national parks discourage it.

## Why open matters here
- **It works with no signal.** Much of Kananaskis and the mountain parks has no cell coverage, so a cloud bird-ID API would fail exactly where the birds are.
- **Your location stays private.** Detections, GPS and recordings stay on your device. That matters for sensitive-species locations too.
- **It costs nothing to run.** You can analyze hours of audio without API fees, and 2 minutes of audio took about 2 seconds on a laptop CPU.
- **You can change any part.** You can swap the LLM (`--model`), tune thresholds, replace the location model, or retrain. Because the BirdNET weights were open, it was possible to convert them to ONNX and run them natively in .NET, which a closed API wouldn't allow.

## Rebuilding the models
`tools/convert_birdnet.py` converts the official BirdNET v2.4 TFLite files from [BirdNET-Analyzer](https://github.com/birdnet-team/BirdNET-Analyzer) (`birdnet_analyzer/checkpoints/V2.4/`) to ONNX:
```bash
pip install tensorflow-cpu tf2onnx onnx numpy
python tools/convert_birdnet.py BirdNET_GLOBAL_6K_V2.4_Model_FP32.tflite models/birdnet.onnx
python -m tf2onnx.convert --tflite BirdNET_GLOBAL_6K_V2.4_MData_Model_V2_FP16.tflite --output models/meta.onnx --opset 17
cp BirdNET_GLOBAL_6K_V2.4_Labels.txt models/labels.txt
```
BirdNET's spectrogram layer takes an FFT and keeps only its real part, which `tf2onnx` can't convert. The script replaces that step with an equivalent cosine-table matrix multiply. On the BirdNET example soundscape, the ONNX output matches the original TFLite model to within 0.00005 in probability, and the range model matches to within 0.0000006.

## Tested
[CI](.github/workflows/ci.yml) builds the app from the real NuGet packages on Windows, macOS and Linux and runs the BirdNET models on each. It then runs an end-to-end test on Ubuntu with ffmpeg and a real Ollama model (`gemma3:1b`) on BirdNET's example soundscape. The resulting journal appears in the run summary and as a downloadable artifact.

## Licence and credits
- **TrailBirder source code:** [MIT](LICENSE).
- **BirdNET v2.4 models** (`models/`): © K. Lisa Yang Center for Conservation Bioacoustics (Cornell Lab of Ornithology) and Chemnitz University of Technology, licensed **[CC BY-NC-SA 4.0](models/LICENSE.md)**. The converted ONNX files are derivatives under the same licence.
  - **They are for non-commercial use only.** You may not sell this app with the models or use them in a paid product.
  - Keep the attribution.
- Kahl, S., Wood, C. M., Eibl, M., & Klinck, H. (2021). *BirdNET: A deep learning solution for avian diversity monitoring.* Ecological Informatics, 61, 101236.
