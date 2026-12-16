' Entry point.
'   mp3_tuner.exe                   -> opens the app
'   mp3_tuner.exe --selftest        -> runs the FFT accuracy test, prints results, exit code 0 = pass
'   mp3_tuner.exe --snapshot <dir>  -> saves pictures of the windows (for checking the layout)

Public Module Program

    <STAThread>
    Public Function Main(args As String()) As Integer
        RubberBandNative.RegisterResolver()      ' picks the 32- or 64-bit Rubber Band DLL
        If args.Length > 0 AndAlso args(0).Equals("--selftest", StringComparison.OrdinalIgnoreCase) Then
            Return SelfTest.Run(Console.Out)
        End If

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)
        Application.EnableVisualStyles()
        Application.SetCompatibleTextRenderingDefault(False)

        If args.Length > 1 AndAlso args(0).Equals("--snapshot", StringComparison.OrdinalIgnoreCase) Then
            Return Snapshot(args(1), args.Skip(2).ToArray())
        End If

        Application.Run(New MainForm())
        Return 0
    End Function

    ''' <summary>Render the windows to PNGs without showing them on screen (layout check).</summary>
    Private Function Snapshot(folder As String, args As String()) As Integer
        IO.Directory.CreateDirectory(folder)
        Dim process = args.Length > 0 AndAlso args(0) = "--process"
        Dim songs = If(process, args.Skip(1).ToArray(), args)
        Dim main As New MainForm With {.StartPosition = FormStartPosition.Manual, .Location = New Point(-6000, -6000)}
        main.Show()
        main.SnapshotLoad(songs, process)
        Pump(If(process, 2.5, 4))
        Save(main, IO.Path.Combine(folder, "MainForm.png"))
        If process Then
            Dim limit = DateTime.Now.AddMinutes(3)
            While main.IsProcessing AndAlso DateTime.Now < limit
                Pump(0.2)
            End While
            Pump(3)                                   ' let the shifted waveform load
            Save(main, IO.Path.Combine(folder, "MainForm_done.png"))
        End If
        Dim eqForm As New EqualizerForm(New EqualizerSettings()) With {.StartPosition = FormStartPosition.Manual,
                                                                       .Location = New Point(-6000, -6000)}
        eqForm.Show()
        Application.DoEvents()
        Save(eqForm, IO.Path.Combine(folder, "EqualizerForm.png"))
        eqForm.Dispose()
        Dim helpForm As New HelpForm With {.StartPosition = FormStartPosition.Manual, .Location = New Point(-6000, -6000)}
        helpForm.Show()                           ' (the page itself can't be captured off-screen; this checks it opens)
        Pump(1)
        helpForm.Dispose()
        main.Close()
        Return 0
    End Function

    ''' <summary>Keep the windows responsive for a while (used by --snapshot and the self-test).</summary>
    Friend Sub Pump(seconds As Double)
        Dim until = DateTime.Now.AddSeconds(seconds)
        While DateTime.Now < until
            Application.DoEvents()
            Threading.Thread.Sleep(20)
        End While
    End Sub

    Private Sub Save(f As Form, path As String)
        Using bmp As New Bitmap(f.Width, f.Height)
            f.DrawToBitmap(bmp, New Rectangle(Point.Empty, f.Size))
            bmp.Save(path)
        End Using
    End Sub

End Module
