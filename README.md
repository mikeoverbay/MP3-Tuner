# mp3_tuner

### Download

| Windows | Installer |
|---|---|
| **64-bit** (almost every PC from the last 10+ years) | [**mp3_tuner-setup-64bit.msi**](https://github.com/mikeoverbay/MP3-Tuner/releases/latest/download/mp3_tuner-setup-64bit.msi) |
| **32-bit** (older PCs; also runs on 64-bit Windows) | [**mp3_tuner-setup-32bit.msi**](https://github.com/mikeoverbay/MP3-Tuner/releases/latest/download/mp3_tuner-setup-32bit.msi) |

Not sure which one? Open **Settings → System → About** and look at *System type*.
Nothing else needs installing: everything mp3_tuner needs is inside the installer.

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
- **Pick your speakers or headphones**, or just use the Windows default.
- Dark interface with burnt-orange accents; press **F1** in the app for help.

## How to use it

1. **Open song…** / **Open folder…**, or drag songs onto the window.
2. Set **Shift by** to the number of semitones (+ higher, − lower).
3. Optional: **A/B test** to check it by ear (press **A** / **B** to switch).
4. **Process selected** or **Process all**.

## Accuracy

Pitch shifting uses the [Rubber Band Library](https://breakfastquay.com/rubberband/), an FFT
phase-vocoder engine. The built-in self-test checks every shift from −12 to +12 semitones on MP3 and WAV
(including formant mode, fine tuning, tape mode and the EQ) and checks that the beat doesn't drift
over a 60-second click track. Current results: worst pitch error **0.014 cents** (a trained ear
notices about 5 cents). Run it yourself:

```
"C:\Program Files\mp3_tuner\mp3_tuner.exe" --selftest
```

## Requirements

Windows 10 or 11, 32- or 64-bit. MP3 encoding and decoding use the codecs built into Windows (on
Windows "N" editions, install the free Media Feature Pack).

## Building from source

Needs the .NET 10 SDK, Visual Studio 2022+ with C++ (to build the Rubber Band DLLs) and the WiX tool.

```
native\build_rubberband.bat        builds native\bin\x86|x64\rubberband.dll
dotnet build -c Release            builds the app (bin\Release\net10.0-windows)
installer\build_installer.bat      publishes both versions and builds both installers (installer\out)
```

## License

mp3_tuner is free software under the **GNU General Public License v2 or later** (see [COPYING](COPYING)),
because it includes the GPL-licensed Rubber Band Library. It also uses [NAudio](https://github.com/naudio/NAudio)
(MIT). See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
