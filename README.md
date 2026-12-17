# mp3_tuner

### Download

| Windows | Installer |
|---|---|
| **64-bit** (almost every PC from the last 10+ years) | [**mp3_tuner-setup-64bit.msi**](https://github.com/mikeoverbay/MP3-Tuner/releases/latest/download/mp3_tuner-setup-64bit.msi) |
| **32-bit** (older PCs; also runs on 64-bit Windows) | [**mp3_tuner-setup-32bit.msi**](https://github.com/mikeoverbay/MP3-Tuner/releases/latest/download/mp3_tuner-setup-32bit.msi) |

Not sure which one? Open **Settings → System → About** and look at *System type*.
Nothing else needs installing: everything mp3_tuner needs is inside the installer.

| Mac (macOS 14 or newer, including Tahoe 26) | Download |
|---|---|
| **Apple Silicon** (M1, M2, M3, M4… — most Macs from 2021 on) | [**mp3_tuner-macOS-arm64.zip**](https://github.com/mikeoverbay/MP3-Tuner/releases/latest/download/mp3_tuner-macOS-arm64.zip) |
| **Intel** (older Macs) | [**mp3_tuner-macOS-x64.zip**](https://github.com/mikeoverbay/MP3-Tuner/releases/latest/download/mp3_tuner-macOS-x64.zip) |

Not sure which one? Apple menu → **About This Mac**: *Chip: Apple M…* means Apple Silicon; *Processor: Intel* means Intel.
See [Installing on a Mac](#installing-on-a-mac) below — the first launch needs one extra click.

![mp3_tuner playing a song: song list, pitch shift settings, waveform and live spectrum](docs/screenshot.png)

---

## What it does

mp3_tuner shifts the pitch of songs **up or down by exact semitones while keeping the tempo the same**,
so a singer can practise a song in a key that suits their voice. It's built for vocal training, so
accuracy comes first: shifted notes land within a few hundredths of a cent of the true pitch, and the
song keeps its exact length and beat.

- **MP3 and WAV**: MP3 in gives MP3 out (tags and cover art kept); WAV in gives WAV out (same bit depth).
- **One song or a whole folder**: batch-process everything; the list shows each song turning
  orange (processing) and then green ✓ (done).
- **Your originals are never touched**: results are saved as new files in a `Tuned` folder beside
  each song, e.g. `Music\Tuned\Song (+2 st).mp3` (or in any folder you pick).
- **Hear it before you save it**: an A/B listening test flips instantly between the original and
  the shifted version, and a tone test plays a reference A4 next to the shifted note.
- **Fine tuning in cents**, e.g. A440 → A432.
- **Keep speed** (normal) or **tape style** (speed and pitch change together), with an optional
  *preserve formants* setting that keeps voices natural on big shifts.
- **Waveform and live spectrum**: click the waveform to jump anywhere; the spectrum shows the
  loudest note, e.g. `A4 +2¢`.
- **16-band equalizer**, heard live and optionally applied to the saved files. Raising a slider
  brings that band forward by turning the rest down, so it never clips: handy for picking out a voice.
- **Pick your speakers or headphones**, or just use the system default.
- Dark interface with burnt-orange accents; press **F1** in the app for help.

## How to use it

1. **Open song…** / **Open folder…**, or drag songs onto the window.
2. Set **Shift by** to the number of semitones (+ higher, − lower).
3. Optional: **A/B test** to check it by ear (press **A** / **B** to switch).
4. **Process selected** or **Process all**.

## Installing on a Mac

1. Download the zip for your Mac (table at the top) and double-click it. You get **mp3_tuner.app**.
2. Drag **mp3_tuner.app** into your **Applications** folder.
3. Double-click it. The first time, macOS says it can't check the app for malicious software
   (mp3_tuner is free and isn't registered with Apple). Click **Done**.
4. Open **System Settings → Privacy & Security**, scroll down to *"mp3_tuner" was blocked…*,
   click **Open Anyway**, enter your password, then click **Open**.

That's only needed once; after that it opens like any other app. If **Open Anyway** doesn't show up,
this Terminal command does the same thing:

```
xattr -dr com.apple.quarantine /Applications/mp3_tuner.app
```

## Accuracy

Pitch shifting uses the [Rubber Band Library](https://breakfastquay.com/rubberband/), an FFT
phase-vocoder engine. The built-in self-test checks every shift from −12 to +12 semitones on MP3 and WAV
(including formant mode, fine tuning, tape mode and the EQ) and checks that the beat doesn't drift
over a 60-second click track. Current results: worst pitch error **0.014 cents** (a trained ear
notices about 5 cents). Run it yourself:

```
"C:\Program Files\mp3_tuner\mp3_tuner.exe" --selftest                  (Windows)
/Applications/mp3_tuner.app/Contents/MacOS/mp3_tuner --selftest         (Mac, in Terminal)
```

## Requirements

- **Windows** 10 or 11, 32- or 64-bit. MP3 encoding and decoding use the codecs built into Windows (on
  Windows "N" editions, install the free Media Feature Pack).
- **Mac**: macOS 14 Sonoma or newer (tested on macOS Tahoe 26), Apple Silicon or Intel. Nothing else to install.

## Building from source

Needs the .NET 10 SDK, Visual Studio 2022+ with C++ (to build the Rubber Band DLLs) and the WiX tool.

```
native\build_rubberband.bat        builds native\bin\x86|x64\rubberband.dll
dotnet build -c Release            builds the app (bin\Release\net10.0-windows)
installer\build_installer.bat      publishes both versions and builds both installers (installer\out)
```

The Mac version is a separate cross-platform build (C# + Avalonia) in the [CrossPlatform](CrossPlatform) folder.
GitHub builds and tests it on real Macs ([workflow](.github/workflows/macos.yml)); to build it on a Mac yourself
(needs the .NET 10 SDK and Xcode's command-line tools):

```
sh CrossPlatform/native/build_macos.sh           builds the audio/pitch library (universal)
sh CrossPlatform/macos/make_app.sh osx-arm64     makes mp3_tuner.app and its zip (or osx-x64)
```

## License

mp3_tuner is free software under the **GNU General Public License v2 or later** (see [COPYING](COPYING)),
because it includes the GPL-licensed Rubber Band Library. It also uses [NAudio](https://github.com/naudio/NAudio)
(MIT). See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). The Mac version also uses LAME (LGPL), miniaudio and
Avalonia (MIT); see [CrossPlatform/THIRD-PARTY-NOTICES.txt](CrossPlatform/THIRD-PARTY-NOTICES.txt).
