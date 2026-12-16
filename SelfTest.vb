' Accuracy self-test.  Run:  mp3_tuner.exe --selftest   (or "Run self-test.bat")
'
' Makes test songs, shifts them, and measures the result with an FFT:
'   - every semitone -12..+12 must land within 0.5 cents of the exact note
'     (a trained ear notices roughly 5 cents)
'   - the processed song must be as long as the original
'   - the beat must not drift (click track, 60 s)
' Covers MP3 and WAV input, formant mode, tape mode, fine tuning, EQ on export, the A/B clip,
' and playback (with SILENT files, so nothing is heard).

Imports System.IO
Imports NAudio.Wave

Public Module SelfTest

    Private Const SR = 44100
    Private Const ToleranceCents = 0.5

    Private log As TextWriter
    Private failures As Integer

    Public Function Run(output As TextWriter) As Integer
        log = output
        failures = 0
        Dim tmp = Path.Combine(Path.GetTempPath(), "mp3_tuner_selftest_" & Guid.NewGuid().ToString("N").Substring(0, 8))
        Directory.CreateDirectory(tmp)
        Try
            RunAll(tmp)
        Catch ex As Exception
            Check("test run finished without crashing", False, ex.ToString())
        Finally
            Try
                Directory.Delete(tmp, True)
            Catch ex As IOException
            End Try
        End Try
        log.WriteLine()
        log.WriteLine(If(failures = 0, "ALL TESTS PASSED.", $"{failures} TEST(S) FAILED."))
        log.Flush()
        Return If(failures = 0, 0, 1)
    End Function

    Private Sub RunAll(tmp As String)
        log.WriteLine($"mp3_tuner self-test — running as a {If(Environment.Is64BitProcess, "64", "32")}-bit process")
        log.WriteLine()

        ' --- engine
        Using rb As New RubberBandStretcher(SR, 2, ProcessOffline Or TransientsMixed, 1.0, 1024)
            Check("Rubber Band engine loads", rb.EngineVersion = 2, $"engine version {rb.EngineVersion}")
        End Using

        ' --- maths
        Check("12 semitones = exactly 2x frequency", Tuner.CentsToRatio(1200) = 2.0)
        Check("A440 -> A432 = -31.77 cents", Math.Round(Tuner.HzToCents(432), 2) = -31.77)
        Check("interval names", Tuner.IntervalName(7) = "Up a perfect 5th" AndAlso
                                Tuner.IntervalName(-2) = "Down a whole step (major 2nd)" AndAlso
                                Tuner.IntervalName(15) = "Up an octave + a minor 3rd")
        Dim split = Tuner.SplitCents(-231.77)
        Check("split -231.77c -> (-2 st, -31.77c)", split.Semis = -2 AndAlso split.Fine = -31.77)
        Check("song key C +2 st -> D, A -3 st -> F-sharp", Tuner.NewKey("C", 2) = "D" AndAlso Tuner.NewKey("A", -3) = "F♯/G♭")
        Check("note name of 440 Hz", Tuner.NoteName(440).StartsWith("A4"))
        Check("output goes to the Tuned folder, same format: song.wav -> Tuned\song (+2 st).wav",
              Tuner.DefaultOutputPath("C:\x\song.wav", 200, ShiftMode.PitchOnly) = "C:\x\Tuned\song (+2 st).wav")
        Check("chosen output folder is used as-is",
              Tuner.DefaultOutputPath("C:\x\song.mp3", -300, ShiftMode.PitchOnly, "D:\out") = "D:\out\song (-3 st).mp3")

        ' --- a sung-note-like stereo test signal: 440 Hz + harmonics, plus clicks (drum-like transients)
        Dim voice As Func(Of Double, Double) =
            Function(t) 0.45 * Math.Sin(2 * Math.PI * 440 * t) + 0.2 * Math.Sin(2 * Math.PI * 880 * t) +
                        0.12 * Math.Sin(2 * Math.PI * 1320 * t) + 0.06 * Math.Sin(2 * Math.PI * 1760 * t) +
                        If(t Mod 0.5 < 0.003, 0.5, 0)
        ' The same voice without drum hits, for formant mode: formant mode makes the fundamental
        ' quieter, and with drum hits on top its reading gets noisy.
        Dim cleanVoice As Func(Of Double, Double) =
            Function(t) 0.45 * Math.Sin(2 * Math.PI * 440 * t) + 0.2 * Math.Sin(2 * Math.PI * 880 * t) +
                        0.12 * Math.Sin(2 * Math.PI * 1320 * t) + 0.06 * Math.Sin(2 * Math.PI * 1760 * t)
        Dim mp3 = Path.Combine(tmp, "voice440.mp3")
        Dim wav = Path.Combine(tmp, "voice440.wav")
        Dim cleanMp3 = Path.Combine(tmp, "clean440.mp3")
        MakeSignal(mp3, voice, 5, "mp3")
        MakeSignal(wav, voice, 5, "wav24")
        MakeSignal(cleanMp3, cleanVoice, 5, "mp3")
        Dim mp3Info = Tuner.Probe(mp3), wavInfo = Tuner.Probe(wav), cleanInfo = Tuner.Probe(cleanMp3)
        log.WriteLine()
        log.WriteLine($"test songs: MP3 {mp3Info.Duration:F3} s @ {mp3Info.BitRate \ 1000} kbps, WAV {wavInfo.Duration:F3} s {wavInfo.BitsPerSample}-bit")
        log.WriteLine()

        Dim worst = 0.0
        For semis = -12 To 12
            worst = Math.Max(worst, ShiftCase($"MP3 {semis:+0;-0;0} st", mp3, mp3Info, semis * 100, ShiftMode.PitchOnly, False, tmp))
            If semis Mod 4 = 0 Then
                ShiftCase($"MP3 {semis:+0;-0;0} st, formants", cleanMp3, cleanInfo, semis * 100, ShiftMode.PitchOnly, True, tmp)
            End If
        Next
        For Each semis In {-7, -1, 3, 12}
            worst = Math.Max(worst, ShiftCase($"WAV {semis:+0;-0;0} st", wav, wavInfo, semis * 100, ShiftMode.PitchOnly, False, tmp))
        Next
        ShiftCase("MP3 fine tune A440 -> A432", mp3, mp3Info, Tuner.HzToCents(432), ShiftMode.PitchOnly, False, tmp)
        ShiftCase("MP3 +2 st -31.77c (fine + semis)", mp3, mp3Info, 200 + Tuner.HzToCents(432), ShiftMode.PitchOnly, False, tmp)
        ShiftCase("MP3 +12 st tape mode", mp3, mp3Info, 1200, ShiftMode.Tape, False, tmp)
        ShiftCase("WAV -7 st tape mode", wav, wavInfo, -700, ShiftMode.Tape, False, tmp)

        ' WAV keeps its sample format
        Dim wavOut = Path.Combine(tmp, "fmt.wav")
        Tuner.Export(wav, wavOut, 200, ShiftMode.PitchOnly, wavInfo)
        Dim outInfo = Tuner.Probe(wavOut)
        Check("WAV output keeps 24-bit format", outInfo.BitsPerSample = 24 AndAlso Not outInfo.IsFloat, $"{outInfo.BitsPerSample}-bit")

        ' Default save: a new file in the "Tuned" folder; the original is left byte-for-byte unchanged.
        Dim before = Security.Cryptography.SHA256.HashData(File.ReadAllBytes(mp3))
        Dim tunedOut = Tuner.DefaultOutputPath(mp3, 200, ShiftMode.PitchOnly)
        Tuner.Export(mp3, tunedOut, 200, ShiftMode.PitchOnly, mp3Info)
        Dim after = Security.Cryptography.SHA256.HashData(File.ReadAllBytes(mp3))
        Check("saves into the Tuned folder and leaves the original untouched",
              File.Exists(Path.Combine(tmp, "Tuned", "voice440 (+2 st).mp3")) AndAlso before.SequenceEqual(after),
              Path.GetRelativePath(tmp, tunedOut))

        ' MP3 keeps its tags
        Dim tagged = Path.Combine(tmp, "tagged.mp3")
        AddId3Title(mp3, tagged, "Test Song Title")
        Dim taggedOut = Path.Combine(tmp, "tagged_out.mp3")
        Tuner.Export(tagged, taggedOut, 200, ShiftMode.PitchOnly, Tuner.Probe(tagged))
        Dim outBytes = File.ReadAllBytes(taggedOut)
        Check("MP3 output keeps the ID3 tag (title, cover art)",
              Text.Encoding.ASCII.GetString(outBytes, 0, 3) = "ID3" AndAlso
              Text.Encoding.ASCII.GetString(outBytes, 0, 200).Contains("Test Song Title"))

        ' EQ baked into the export: must not change the pitch
        Dim eq As New EqualizerSettings()
        eq.SetGain(9, 6)          ' +6 dB at 1.25 kHz
        eq.SetGain(2, -4)
        Dim eqOut = Path.Combine(tmp, "eq.mp3")
        Tuner.Export(mp3, eqOut, 300, ShiftMode.PitchOnly, mp3Info, eq:=eq)
        Dim eqErr = WorstPitchError(eqOut, 440 * Tuner.CentsToRatio(300))
        Check("EQ on export keeps the pitch exact", eqErr < ToleranceCents, $"worst error {eqErr:F3} c")

        ' A/B clip: both halves the same length and the shifted half on pitch
        Dim ab = Tuner.RenderABClip(mp3, mp3Info, 1, 3, New ShiftSettings With {.Cents = 500})
        Dim la = Tuner.Probe(ab.Original).Duration, lb = Tuner.Probe(ab.Shifted).Duration
        Check("A/B clip: original and shifted same length", Math.Abs(la - lb) < 0.001 AndAlso Math.Abs(la - 3) < 0.01,
              $"A {la:F3} s, B {lb:F3} s")
        Dim abErr = WorstPitchError(ab.Shifted, 440 * Tuner.CentsToRatio(500), segments:=2)
        Check("A/B clip: shifted half is on pitch", abErr < ToleranceCents, $"worst error {abErr:F3} c")
        Dim tone = Tuner.RenderToneTest(New ShiftSettings With {.Cents = -300}, 3)
        Dim toneErr = WorstPitchError(tone.Shifted, 440 * Tuner.CentsToRatio(-300), segments:=2)
        Check("tone test: shifted tone is on pitch", toneErr < ToleranceCents, $"worst error {toneErr:F3} c")

        ' Overwrite guard
        Try
            Tuner.Export(mp3, mp3, 100, ShiftMode.PitchOnly, mp3Info)
            Check("refuses to overwrite the original", False)
        Catch ex As ArgumentException
            Check("refuses to overwrite the original", True)
        End Try

        ' Playback engine, using SILENT files so nothing is heard.
        PlaybackChecks(tmp)
        StopChecks(tmp)

        ' Timing: a 60 s click track must not drift, in MP3 and WAV
        log.WriteLine()
        For Each kind In {"wav24", "mp3"}
            Dim clicks = Path.Combine(tmp, "clicks." & If(kind = "mp3", "mp3", "wav"))
            MakeSignal(clicks, Function(t) 0.3 * Math.Sin(2 * Math.PI * 440 * t) + If(t Mod 1 < 0.003, 0.8, 0), 60, kind)
            Dim clickInfo = Tuner.Probe(clicks)
            Dim original = Tuner.DecodeMono(clicks).Samples
            Dim beats = Enumerable.Range(5, 51).Select(Function(t) CDbl(t)).ToArray()   ' 5 s .. 55 s
            Dim baseline = beats.Select(Function(t) ClickTime(original, t)).ToArray()
            For Each semis In {12, -12}
                Dim outPath = Path.Combine(tmp, $"clicks{semis}" & Path.GetExtension(clicks))
                Tuner.Export(clicks, outPath, semis * 100, ShiftMode.PitchOnly, clickInfo)
                Dim x = Tuner.DecodeMono(outPath).Samples
                Dim offsets = beats.Select(Function(t, i) ClickTime(x, t) - baseline(i)).ToArray()
                ' Drift = the trend line through all 51 beats, over the 50 s between first and last.
                ' (A phase vocoder blurs each hit over its ~46 ms window, so single hits wobble a little;
                ' drift would show as a steady slope instead.)
                Dim mt = beats.Average(), mo = offsets.Average()
                Dim slope = beats.Select(Function(t, i) (t - mt) * (offsets(i) - mo)).Sum() /
                            beats.Select(Function(t) (t - mt) * (t - mt)).Sum()
                Dim drift = slope * 50
                Dim lenDiff = Tuner.Probe(outPath).Duration - clickInfo.Duration
                ' Limit 10 ms over 50 s (a 0.02% speed error). MP3 encoding smears each click a bit, which
                ' moves the trend line by a few ms; a real speed error would be far bigger.
                Check($"60 s {If(kind = "mp3", "MP3", "WAV")} click track {semis:+0;-0} st: beat in place, no drift",
                      Math.Abs(drift) < 0.01 AndAlso Math.Abs(mo) < 0.03 AndAlso Math.Abs(lenDiff) < LengthTolerance(clicks),
                      $"avg offset {mo * 1000:+0.0;-0.0} ms, drift {drift * 1000:+0.00;-0.00} ms/50 s, length {lenDiff * 1000:+0;-0;0} ms")
            Next
        Next

        log.WriteLine()
        log.WriteLine($"Worst pitch error across all semitone shifts: {worst:F3} cents")
    End Sub

    ''' <summary>WAV must match to the sample; MP3 re-encoding may add one frame of encoder padding.</summary>
    Private Function LengthTolerance(path As String) As Double
        Return If(path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase), 0.06, 0.0001)
    End Function

    Private Function ShiftCase(name As String, src As String, info As AudioInfo, cents As Double, mode As ShiftMode,
                               formants As Boolean, tmp As String) As Double
        Dim dst = Path.Combine(tmp, "out_" & Guid.NewGuid().ToString("N").Substring(0, 6) & Path.GetExtension(src))
        Tuner.Export(src, dst, cents, mode, info, formants)
        Dim want = 440 * Tuner.CentsToRatio(cents)
        Dim err = WorstPitchError(dst, want)
        Dim len = Tuner.Probe(dst).Duration
        Dim wantLen = Tuner.OutputDuration(info.Duration, cents, mode)
        Check(name, err < ToleranceCents AndAlso Math.Abs(len - wantLen) < LengthTolerance(dst),
              $"target {want,8:F2} Hz   worst error {err:F3} c   length {len:F3} s (want {wantLen:F3})")
        File.Delete(dst)
        Return err
    End Function

    ''' <summary>
    ''' Measure the note (its fundamental) in several time slices; return the worst error in cents.
    ''' (Upper harmonics of a re-encoded MP3 read up to ~2 c off around drum hits because of the
    ''' MP3 encoder's pre-echo, while the fundamental and every WAV harmonic read exact, so the
    ''' fundamental is what's measured.)
    ''' </summary>
    Private Function WorstPitchError(path As String, wantHz As Double, Optional segments As Integer = 4) As Double
        Dim d = Tuner.DecodeMono(path)
        Dim x = d.Samples, rate = d.SampleRate
        Dim usable = x.Length - rate                     ' skip 0.5 s at each end
        Dim segLen = usable \ segments
        Dim worst = 0.0
        For i = 0 To segments - 1
            Dim f = Dsp.PeakFrequency(x, rate \ 2 + i * segLen, segLen, rate, wantHz * 0.97, wantHz * 1.03)
            worst = Math.Max(worst, Math.Abs(1200 * Math.Log2(f / wantHz)))
        Next
        Return worst
    End Function

    ''' <summary>Time of the sharpest click within ±0.2 s of t.</summary>
    Private Function ClickTime(x As Single(), t As Double) As Double
        Dim a = CInt((t - 0.2) * SR), b = CInt((t + 0.2) * SR)
        Dim best = a, bestV = 0.0F
        For i = a + 1 To Math.Min(b, x.Length - 1)
            Dim v = Math.Abs(x(i) - x(i - 1))
            If v > bestV Then bestV = v : best = i
        Next
        Return best / CDbl(SR)
    End Function

    ''' <summary>Write a stereo test signal as MP3 ("mp3"), 24-bit WAV ("wav24") or float WAV ("float").</summary>
    Private Sub MakeSignal(path As String, gen As Func(Of Double, Double), seconds As Integer, kind As String)
        Dim frames = seconds * SR
        Dim samples(frames * 2 - 1) As Single
        For i = 0 To frames - 1
            Dim v = CSng(gen(i / CDbl(SR)))
            samples(2 * i) = v
            samples(2 * i + 1) = v
        Next
        Dim provider As New ArraySampleProvider(samples, WaveFormat.CreateIeeeFloatWaveFormat(SR, 2))
        Select Case kind
            Case "mp3" : Tuner.WriteMp3(path, provider, 192000)
            Case "wav24" : Tuner.WriteWav(path, provider, New AudioInfo With {.BitsPerSample = 24})
            Case Else : Tuner.WriteWav(path, provider, New AudioInfo With {.IsFloat = True})
        End Select
    End Sub

    ''' <summary>Copy an MP3 with a minimal ID3v2.3 tag (title) in front.</summary>
    Private Sub AddId3Title(src As String, dst As String, title As String)
        Dim titleBytes = Text.Encoding.ASCII.GetBytes(title)
        Dim frame As New List(Of Byte)(Text.Encoding.ASCII.GetBytes("TIT2"))
        Dim frameSize = titleBytes.Length + 1
        frame.AddRange({CByte(frameSize >> 24), CByte((frameSize >> 16) And 255), CByte((frameSize >> 8) And 255), CByte(frameSize And 255), 0, 0, 0})
        frame.AddRange(titleBytes)
        Dim size = frame.Count
        Dim header As New List(Of Byte)(Text.Encoding.ASCII.GetBytes("ID3"))
        header.AddRange({3, 0, 0, CByte((size >> 21) And 127), CByte((size >> 14) And 127), CByte((size >> 7) And 127), CByte(size And 127)})
        Using f = File.Create(dst)
            f.Write(header.ToArray())
            f.Write(frame.ToArray())
            f.Write(File.ReadAllBytes(src))
        End Using
    End Sub

    Private Sub PlaybackChecks(tmp As String)
        log.WriteLine()
        Dim silentA = Path.Combine(tmp, "silentA.wav"), silentB = Path.Combine(tmp, "silentB.wav")
        MakeSignal(silentA, Function(t) 0, 3, "float")
        MakeSignal(silentB, Function(t) 0, 3, "float")
        Dim devices = Player.ListOutputDevices()
        Check("output devices found", devices.Count > 0, String.Join(" | ", devices.Select(Function(d) d.Name)))
        If devices.Count = 0 Then Return

        Dim eq As New EqualizerSettings()
        eq.SetGain(5, 6)                                        ' EQ active during the check
        Using p As New Player(eq)
            p.PlayFile(silentA, 1.0)
            Threading.Thread.Sleep(700)
            Dim pos = p.Position
            Check("play (Windows default): position moves from the start point",
                  p.IsPlaying AndAlso pos > 1.2 AndAlso pos < 2.0, $"position {pos:F2} s after 0.7 s, starting at 1.0 s")
            Check("spectrum tap receives samples", p.RecentSamples(4096) IsNot Nothing)
            p.StopPlayback()
            Check("stop", Not p.IsPlaying)

            p.DeviceId = devices(0).Id                         ' a specific device (WASAPI)
            p.PlayFile(silentA, 0)
            Threading.Thread.Sleep(500)
            Check($"play on a chosen device ({devices(0).Name})", p.IsPlaying AndAlso p.Position > 0.2,
                  $"position {p.Position:F2} s")
            p.StopPlayback()
            p.DeviceId = Nothing

            p.PlayAB(silentA, silentB, 10, "song", useB:=False)
            Threading.Thread.Sleep(400)
            p.UseB = True
            Threading.Thread.Sleep(300)
            Check("A/B: switches to B while playing, position follows the song",
                  p.IsAB AndAlso p.UseB AndAlso p.Position > 10.3 AndAlso p.Position < 11.2,
                  $"position {p.Position:F2} s" & If(p.LastError Is Nothing, "", "  error: " & p.LastError.Message))
            p.StopPlayback()
        End Using
    End Sub

    ''' <summary>
    ''' The listening tests loop until stopped, so every way of stopping one must work - including
    ''' with the semitone box focused, and after the loop has already restarted. Silent clips.
    ''' </summary>
    Private Sub StopChecks(tmp As String)
        If Player.ListOutputDevices().Count = 0 Then Return
        log.WriteLine()
        Dim a = Path.Combine(tmp, "toneA.wav"), b = Path.Combine(tmp, "toneB.wav")
        MakeSignal(a, Function(t) 0, 2, "float")              ' 2 s clips, so a loop restart shows quickly
        MakeSignal(b, Function(t) 0, 2, "float")
        Dim main As New MainForm With {.StartPosition = FormStartPosition.Manual, .Location = New Drawing.Point(-6000, -6000),
                                       .ShowInTaskbar = False}
        main.Show()
        Try
            Program.Pump(0.5)
            main.TestStartTone(a, b)
            Program.Pump(0.4)
            Check("tone test plays; its button turns into Stop", main.TestIsPlaying AndAlso main.TestToneButtonText.Contains("Stop"),
                  main.TestToneButtonText)
            main.TestClickToneButton()
            Program.Pump(3)                                    ' longer than the clip: a loop restart would show
            Check("clicking the Stop tone test button stops it for good", Not main.TestIsPlaying AndAlso
                  main.TestToneButtonText.Contains("Tone test"), main.TestToneButtonText)

            main.TestStartTone(a, b)
            Program.Pump(0.4)
            main.TestPressKey(Keys.Space, focusSemitoneBox:=True)
            Program.Pump(3)
            Check("Space stops it, even with the semitone box focused", Not main.TestIsPlaying)

            main.TestStartTone(a, b)
            Program.Pump(0.4)
            main.TestPressKey(Keys.Escape, focusSemitoneBox:=True)
            Program.Pump(3)
            Check("Esc stops it", Not main.TestIsPlaying)

            main.TestStartTone(a, b)
            Program.Pump(2.8)                                  ' the 2 s clip has looped once by now
            Dim loopedOk = main.TestIsPlaying
            main.TestClickToneButton()
            Program.Pump(3)
            Check("after looping, it still stops", loopedOk AndAlso Not main.TestIsPlaying)
        Finally
            main.Close()
            main.Dispose()
        End Try
    End Sub

    Private Sub Check(name As String, ok As Boolean, Optional detail As String = "")
        log.WriteLine($"{If(ok, "PASS", "FAIL")}  {name,-50} {detail}")
        log.Flush()
        If Not ok Then failures += 1
    End Sub

End Module
