<p align="center">
  <img src="logo.png" alt="Salad XRay Logo" width="100%" />
</p>

<h1 align="center">🕵️‍♂️ 💻</h1>

<p align="center">
  <strong>Simple X-Ray glasses for your Salad node. Just to see what's happening under the hood!</strong>
</p>

<p align="center">
  <a href="https://github.com/joseluisfreire/saladxray/releases">
    <img src="https://img.shields.io/github/downloads/joseluisfreire/saladxray/total" alt="Downloads" />
  </a>
  <a href="https://github.com/joseluisfreire/saladxray/releases/latest">
    <img src="https://img.shields.io/github/v/release/joseluisfreire/saladxray" alt="Latest Release" />
  </a>
</p>

## 🛠️ Build from Source

Requirements: Windows x64 and the [.NET 8.0 SDK](https://dotnet.microsoft.com/en-us/download) (or newer).

```powershell
git clone https://github.com/joseluisfreire/SaladXRay.git
cd SaladXRay
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

NuGet packages are restored automatically. If the restore fails, add `--source https://api.nuget.org/v3/index.json`.

Your executable will be in `bin\Release\net8.0\win-x64\publish\`.

## 🚀 Running

**Run `SaladXRay.exe` as Administrator** (right-click → *Run as administrator*) so hardware sensors and fan control can work.

### Optional components

On first launch, SaladXRay may offer to install these through `winget`. Nothing is installed without your confirmation.

| Component | Why | Without it |
|---|---|---|
| [Windows Terminal](https://github.com/microsoft/terminal) (`wt`) | Better colors and symbols; SaladXRay relaunches inside it | Runs in the classic console |
| [PawnIO](https://pawnio.eu) ([source](https://github.com/namazso/PawnIO)) | Reads CPU power (Watts) | CPU Watts are disabled |

At each prompt: **Y** installs, **N** skips for now, **D** never asks again.

To remove PawnIO: `winget uninstall -e --id namazso.PawnIO`

### Settings

Power settings (kWh price, PSU efficiency, other components' wattage) and prompt choices are saved to `saladxray.json` next to the `.exe`. If that folder is not writable, it falls back to `%LOCALAPPDATA%\SaladXRay\`.

### Command-line options

| Option | Effect |
|---|---|
| `--reset-prompts` | Shows the installation prompts again |
| `--debug` | Shows startup timings before opening the panel |

