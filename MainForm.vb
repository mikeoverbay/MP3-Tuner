' mp3_tuner main window.
'   Top-left:  song list (tree), sorted Z→A, coloured as songs are processed
'   Top-right: shift settings, method, A/B listening test, where to save
'   Bottom:    visualizers (waveform + live spectrum)

Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading

Public Class MainForm
    Inherits Form

    ' ------------------------------------------------------------ song list model

    Private Enum SongStatus
        Untouched
        Processing
        Done
        Failed
    End Enum

    Private Class Song
        Public Property Path As String
        Public Property Status As SongStatus
        Public Property OutputPath As String
        Public Property Message As String
        Public Property Info As AudioInfo
        Public Property Node As TreeNode
        Public Property ShownPercent As Integer = -1
    End Class

    Private Shared ReadOnly BurntOrange As Color = Theme.AccentLight      ' processing (bright enough to read on dark)
    Private Shared ReadOnly DoneGreen As Color = Theme.Good
    Private Shared ReadOnly FailedRed As Color = Theme.Bad
    Private Shared ReadOnly OriginalBlue As Color = Color.FromArgb(90, 170, 255)
    Private Shared ReadOnly ShiftedGreen As Color = Color.FromArgb(80, 210, 120)

    <DllImport("shlwapi.dll", CharSet:=CharSet.Unicode)>
    Private Shared Function StrCmpLogicalW(a As String, b As String) As Integer
    End Function

    ' ------------------------------------------------------------ state

    Private ReadOnly eq As New EqualizerSettings()
    Private ReadOnly player As Player
    Private eqWindow As EqualizerForm
    Private ReadOnly songs As New List(Of Song)
    Private ReadOnly peaksCache As New Dictionary(Of String, (Peaks As Single(), Duration As Double))(StringComparer.OrdinalIgnoreCase)
    Private cts As CancellationTokenSource
    Private processing As Boolean
    Private closeWhenProcessingStops As Boolean
    Private abFiles As (Original As String, Shifted As String, ClipStart As Double, LaneFile As String)
    Private waveVersion As Integer
    Private suppressAutoplay As Boolean
    Private ReadOnly saved As UserSettings

    ' ------------------------------------------------------------ controls

    Private ReadOnly toolbar As New ToolStrip With {.GripStyle = ToolStripGripStyle.Hidden, .Padding = New Padding(4, 2, 4, 2),
                                                    .ImageScalingSize = New Size(16, 16)}
    Private ReadOnly playButton As New ToolStripButton("▶  Play")
    Private ReadOnly stopButton As New ToolStripButton("■  Stop")
    Private ReadOnly autoplayButton As New ToolStripButton("Autoplay") With {.CheckOnClick = True}
    Private ReadOnly processSelectedButton As New ToolStripButton("Process selected")
    Private ReadOnly processAllButton As New ToolStripButton("Process all")
    Private ReadOnly cancelProcessButton As New ToolStripButton("Cancel") With {.Enabled = False}
    Private ReadOnly outputBox As New ToolStripComboBox With {.DropDownStyle = ComboBoxStyle.DropDownList, .AutoSize = False,
                                                              .Width = 240, .ToolTipText = "Which speakers / headphones to play through"}
    Private ReadOnly outputIds As New List(Of String)     ' parallel to outputBox items; "" = Windows default
    Private fillingOutputs As Boolean

    Private ReadOnly mainSplit As New SplitContainer With {.Dock = DockStyle.Fill, .Orientation = Orientation.Horizontal,
                                                           .FixedPanel = FixedPanel.Panel2}
    Private ReadOnly topSplit As New SplitContainer With {.Dock = DockStyle.Fill, .FixedPanel = FixedPanel.Panel2}
    Private ReadOnly tree As New TreeView With {.Dock = DockStyle.Fill, .HideSelection = False, .ShowNodeToolTips = True,
                                               .Font = New Font("Segoe UI", 10), .ItemHeight = 26, .ShowLines = False,
                                               .FullRowSelect = True, .BorderStyle = BorderStyle.None,
                                               .DrawMode = TreeViewDrawMode.OwnerDrawText, .AllowDrop = True}
    Private ReadOnly listHeader As New Label With {.Dock = DockStyle.Top, .Height = 28, .TextAlign = ContentAlignment.MiddleLeft,
                                                   .Padding = New Padding(8, 0, 0, 0), .BackColor = Theme.Raised,
                                                   .ForeColor = Theme.Muted,
                                                   .Text = "No songs loaded — use Open song / Open folder, or drop files here"}
    Private ReadOnly songMenu As New ContextMenuStrip()
    Private ReadOnly wave As New WaveformView With {.Dock = DockStyle.Fill}
    Private ReadOnly spectrum As New SpectrumView With {.Dock = DockStyle.Fill}
    Private ReadOnly timeLabel As New Label With {.Dock = DockStyle.Top, .Height = 22, .TextAlign = ContentAlignment.MiddleLeft,
                                                  .Padding = New Padding(6, 0, 0, 0), .ForeColor = Color.Gainsboro,
                                                  .BackColor = Color.FromArgb(32, 34, 40),
                                                  .Text = "Click the waveform to jump there and play."}
    Private ReadOnly statusText As New ToolStripStatusLabel With {.Spring = True, .TextAlign = ContentAlignment.MiddleLeft}
    Private ReadOnly statusProgress As New ToolStripProgressBar With {.Maximum = 1000, .Width = 220, .Visible = False}
    Private ReadOnly playTimer As New System.Windows.Forms.Timer With {.Interval = 40}

    ' shift settings
    Private ReadOnly semisBox As New NumericUpDown With {.Minimum = -24, .Maximum = 24, .Width = 70, .TextAlign = HorizontalAlignment.Center,
                                                        .Font = New Font("Segoe UI", 14, FontStyle.Bold), .Anchor = AnchorStyles.Left}
    Private ReadOnly intervalLabel As Label = Lbl("", bold:=True, size:=11)
    Private ReadOnly keyBox As New ComboBox With {.DropDownStyle = ComboBoxStyle.DropDownList, .Width = 100, .Anchor = AnchorStyles.Left}
    Private ReadOnly keyLabel As Label = Lbl("")
    Private ReadOnly fineToggle As New CheckBox With {.Appearance = Appearance.Button, .AutoSize = True, .Text = "Fine tune…",
                                                      .Anchor = AnchorStyles.Left}
    Private ReadOnly finePanel As New FlowLayoutPanel With {.FlowDirection = FlowDirection.TopDown, .AutoSize = True,
                                                            .WrapContents = False, .Visible = False}
    Private ReadOnly fineBar As New TrackBar With {.Minimum = -5000, .Maximum = 5000, .TickFrequency = 1000, .SmallChange = 100,
                                                   .LargeChange = 1000, .Width = 280, .Anchor = AnchorStyles.Left}
    Private ReadOnly fineLabel As Label = Lbl("0.00 ¢")
    Private ReadOnly readout As Label = Lbl("", Theme.Muted)
    Private ReadOnly pitchOnlyRadio As New RadioButton With {.Text = "Keep speed, change pitch only (FFT / Rubber Band)",
                                                             .AutoSize = True, .Checked = True}
    Private ReadOnly tapeRadio As New RadioButton With {.Text = "Tape style: speed and pitch change together", .AutoSize = True}
    Private ReadOnly formantsCheck As New CheckBox With {.Text = "Preserve formants (keeps voices natural on big shifts)",
                                                         .AutoSize = True, .Margin = New Padding(22, 0, 3, 3)}
    ' A/B test
    Private ReadOnly clipBox As New NumericUpDown With {.Minimum = 5, .Maximum = 60, .Value = 20, .Width = 50, .Anchor = AnchorStyles.Left}
    Private ReadOnly abButton As New Button With {.Text = "▶ A/B test selected song", .AutoSize = True, .Anchor = AnchorStyles.Left}
    Private ReadOnly toneButton As New Button With {.Text = "♪ Tone test (A4)", .AutoSize = True, .Anchor = AnchorStyles.Left}
    Private ReadOnly aButton As New CheckBox With {.Appearance = Appearance.Button, .Text = "A  Original", .Width = 110, .Height = 30,
                                                   .TextAlign = ContentAlignment.MiddleCenter, .Enabled = False}
    Private ReadOnly bButton As New CheckBox With {.Appearance = Appearance.Button, .Text = "B  Shifted", .Width = 110, .Height = 30,
                                                   .TextAlign = ContentAlignment.MiddleCenter, .Enabled = False}
    Private ReadOnly loopCheck As New CheckBox With {.Text = "Loop", .AutoSize = True, .Checked = True, .Anchor = AnchorStyles.Left}
    ' output
    Private ReadOnly tunedFolderRadio As New RadioButton With {
        .Text = $"In a ""{Tuner.TunedFolderName}"" folder beside each song  (Tuned\song (+2 st).mp3)", .AutoSize = True, .Checked = True}
    Private ReadOnly folderRadio As New RadioButton With {.Text = "Into folder:", .AutoSize = True, .Anchor = AnchorStyles.Left}
    Private ReadOnly folderBox As New TextBox With {.Width = 250, .Anchor = AnchorStyles.Left}

    ' ------------------------------------------------------------ construction

    Public Sub New()
        saved = UserSettings.Load()
        player = New Player(eq)

        Text = "mp3_tuner"
        Icon = Theme.AppIcon()
        Font = New Font("Segoe UI", 9)
        AllowDrop = True
        AutoScaleMode = AutoScaleMode.Dpi
        MinimumSize = New Size(1000, 680)
        KeyPreview = True
        Size = New Size(saved.WindowWidth, saved.WindowHeight)
        If saved.WindowX >= 0 AndAlso Screen.AllScreens.Any(Function(s) s.WorkingArea.IntersectsWith(
                New Rectangle(saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight))) Then
            StartPosition = FormStartPosition.Manual
            Location = New Point(saved.WindowX, saved.WindowY)
        Else
            StartPosition = FormStartPosition.CenterScreen
        End If
        If saved.Maximized Then WindowState = FormWindowState.Maximized

        BuildToolbar()
        BuildSongList()
        BuildSettingsPanel()
        BuildVisualizers()

        Dim status As New StatusStrip()
        status.Items.Add(statusText)
        status.Items.Add(statusProgress)
        status.Items.Add(Legend("●  untouched", Theme.TextColor))
        status.Items.Add(Legend("●  processing", BurntOrange))
        status.Items.Add(Legend("●  done", DoneGreen))
        status.Items.Add(Legend("●  failed", FailedRed))

        Controls.Add(mainSplit)      ' Fill first, then the bars around it
        Controls.Add(toolbar)
        Controls.Add(status)

        AddHandler player.Finished, AddressOf OnPlaybackFinished
        AddHandler playTimer.Tick, AddressOf OnPlayTimer
        AddHandler eq.Changed, Sub() eqButtonRef.Text = If(eq.IsActive(), "Equalizer (on)…", "Equalizer…")
        AddHandler DragEnter, AddressOf OnDragEnterFiles
        AddHandler DragDrop, AddressOf OnDropFiles
        AddHandler tree.DragEnter, AddressOf OnDragEnterFiles
        AddHandler tree.DragDrop, AddressOf OnDropFiles

        Theme.Apply(Me)
        Theme.StyleAccentButton(abButton)
        ApplySavedSettings()
        UpdateReadout()
        UpdateButtons()
        playTimer.Start()
    End Sub

    Private eqButtonRef As ToolStripButton

    Private Sub BuildToolbar()
        Dim openSong As New ToolStripButton("Open song…")
        Dim openFolder As New ToolStripButton("Open folder…")
        eqButtonRef = New ToolStripButton("Equalizer…")
        Dim saveSettings As New ToolStripButton("Save settings") With {.Alignment = ToolStripItemAlignment.Right}
        Dim helpButton As New ToolStripButton("?  Help") With {.Alignment = ToolStripItemAlignment.Right,
                                                               .ToolTipText = "How to use mp3_tuner (F1)"}
        AddHandler helpButton.Click, Sub() ShowHelp()
        autoplayButton.ToolTipText = "When on, clicking a song in the list loads it and plays it."
        processSelectedButton.ToolTipText = "Process the selected song (or every song in the selected folder)."
        processAllButton.ToolTipText = "Process every song in the list that isn't done yet."
        saveSettings.ToolTipText = "Remember the current settings for next time."

        AddHandler openSong.Click, Sub() OpenSongClicked()
        AddHandler openFolder.Click, Sub() OpenFolderClicked()
        AddHandler playButton.Click, Sub() PlaySelected()
        AddHandler stopButton.Click, Sub() StopAll()
        AddHandler autoplayButton.CheckedChanged, Sub() autoplayButton.Text = If(autoplayButton.Checked, "Autoplay: ON", "Autoplay: off")
        AddHandler eqButtonRef.Click, Sub() ShowEqualizer()
        AddHandler processSelectedButton.Click, Sub() ProcessSongs(SelectedSongs(), onlyUnfinished:=False)
        AddHandler processAllButton.Click, Sub() ProcessSongs(DisplayOrder(), onlyUnfinished:=True)
        AddHandler cancelProcessButton.Click, Sub() cts?.Cancel()
        AddHandler saveSettings.Click, Sub() SaveSettingsClicked()
        AddHandler outputBox.DropDown, Sub() FillOutputDevices(If(player.DeviceId, ""))   ' pick up newly plugged-in devices
        AddHandler outputBox.SelectedIndexChanged, Sub() OutputDeviceChanged()

        toolbar.Items.AddRange({openSong, openFolder, New ToolStripSeparator(),
                                playButton, stopButton, autoplayButton, New ToolStripSeparator(),
                                eqButtonRef, New ToolStripSeparator(),
                                processSelectedButton, processAllButton, cancelProcessButton, New ToolStripSeparator(),
                                New ToolStripLabel("Output:"), outputBox, helpButton, saveSettings})
    End Sub

    Private helpWindow As HelpForm

    Private Sub ShowHelp()
        If helpWindow Is Nothing OrElse helpWindow.IsDisposed Then helpWindow = New HelpForm()
        If Not helpWindow.Visible Then helpWindow.Show(Me)
        helpWindow.Activate()
    End Sub

    ''' <summary>List "Windows default" plus every active playback device, keeping the given one selected.</summary>
    Private Sub FillOutputDevices(selectId As String)
        fillingOutputs = True
        outputBox.Items.Clear()
        outputIds.Clear()
        outputBox.Items.Add("Windows default")
        outputIds.Add("")
        For Each d In Player.ListOutputDevices()
            outputBox.Items.Add(d.Name)
            outputIds.Add(d.Id)
        Next
        Dim i = outputIds.IndexOf(If(selectId, ""))
        outputBox.SelectedIndex = Math.Max(0, i)
        fillingOutputs = False
        If i < 0 AndAlso Not String.IsNullOrEmpty(selectId) Then
            statusText.Text = "The saved output device isn't connected — using the Windows default."
        End If
        player.DeviceId = If(outputIds(outputBox.SelectedIndex) = "", Nothing, outputIds(outputBox.SelectedIndex))
    End Sub

    ''' <summary>Switch output device; whatever is playing carries on through the new one.</summary>
    Private Sub OutputDeviceChanged()
        If fillingOutputs OrElse outputBox.SelectedIndex < 0 Then Return
        Dim id = outputIds(outputBox.SelectedIndex)
        Dim newId = If(id = "", Nothing, id)
        If newId = player.DeviceId Then Return
        Dim wasPlaying = player.IsPlaying, isAB = player.IsAB, useB = player.UseB
        Dim pos = player.Position, file = player.LaneFile, wasLooping = abLooping
        player.DeviceId = newId
        If Not wasPlaying Then Return
        If isAB Then
            player.PlayAB(abFiles.Original, abFiles.Shifted, abFiles.ClipStart, abFiles.LaneFile, useB)
            abLooping = wasLooping
        ElseIf file IsNot Nothing Then
            PlayFile(file, pos)
        End If
        statusText.Text = "Playing through: " & CStr(outputBox.SelectedItem)
    End Sub

    Private Sub BuildSongList()
        topSplit.Panel1.Controls.Add(tree)
        topSplit.Panel1.Controls.Add(listHeader)
        mainSplit.Panel1.Controls.Add(topSplit)
        AddHandler tree.AfterSelect, AddressOf OnSongSelected
        AddHandler tree.NodeMouseClick, AddressOf OnSongClicked
        AddHandler tree.NodeMouseDoubleClick, Sub(s, e)
                                                  If TypeOf e.Node.Tag Is Song Then PlaySelected()
                                              End Sub
        AddHandler tree.DrawNode, AddressOf OnDrawNode
        BuildSongMenu()
    End Sub

    ''' <summary>Right-click menu on a song.</summary>
    Private Sub BuildSongMenu()
        Dim play = songMenu.Items.Add("▶  Play", Nothing, Sub() PlaySelected())
        Dim ab = songMenu.Items.Add("A/B test this song", Nothing, Sub() ABTestClicked())
        Dim process = songMenu.Items.Add("Process this song", Nothing, Sub() ProcessSongs(SelectedSongs(), onlyUnfinished:=False))
        songMenu.Items.Add(New ToolStripSeparator())
        Dim showOriginal = songMenu.Items.Add("Show original in Explorer", Nothing, Sub() ShowInExplorer(SelectedSong()?.Path))
        Dim showOutput = songMenu.Items.Add("Show processed file in Explorer", Nothing, Sub() ShowInExplorer(SelectedSong()?.OutputPath))
        AddHandler songMenu.Opening,
            Sub(s, e)
                Dim song = SelectedSong()
                If song Is Nothing AndAlso SelectedSongs().Count = 0 Then e.Cancel = True : Return
                play.Enabled = song IsNot Nothing
                ab.Enabled = song IsNot Nothing
                process.Enabled = Not processing
                process.Text = If(song Is Nothing, "Process the songs in this folder", "Process this song")
                showOriginal.Enabled = song IsNot Nothing
                showOutput.Enabled = song?.OutputPath IsNot Nothing AndAlso File.Exists(song.OutputPath)
            End Sub
        songMenu.Renderer = New DarkRenderer()
        songMenu.ForeColor = Theme.TextColor
        tree.ContextMenuStrip = songMenu
        ' Right-click selects the song under the mouse first.
        AddHandler tree.NodeMouseClick, Sub(s, e)
                                            If e.Button = MouseButtons.Right Then tree.SelectedNode = e.Node
                                        End Sub
    End Sub

    Private Sub ShowInExplorer(path As String)
        If String.IsNullOrEmpty(path) OrElse Not File.Exists(path) Then Return
        Process.Start("explorer.exe", $"/select,""{path}""")
    End Sub

    ''' <summary>Draw a song row: its status color stays visible even when selected.</summary>
    Private Sub OnDrawNode(sender As Object, e As DrawTreeNodeEventArgs)
        If e.Bounds.IsEmpty Then Return
        Dim selected = (e.State And TreeNodeStates.Selected) <> 0
        ' Songs: paint the whole row (covers Windows' own highlight in the margin).
        ' Folders: start at the name, so the expand arrow stays visible.
        Dim left = If(e.Node.Nodes.Count = 0, 0, e.Bounds.X)
        Using bg As New SolidBrush(If(selected, Theme.SelectionBack, tree.BackColor))
            e.Graphics.FillRectangle(bg, New Rectangle(left, e.Bounds.Y, tree.ClientSize.Width - left, e.Bounds.Height))
        End Using
        If selected Then
            Using bar As New SolidBrush(Theme.Accent)
                e.Graphics.FillRectangle(bar, left, e.Bounds.Y, 4, e.Bounds.Height)
            End Using
        End If
        Dim row As New Rectangle(e.Bounds.X, e.Bounds.Y, tree.ClientSize.Width - e.Bounds.X, e.Bounds.Height)
        Dim color = If(e.Node.ForeColor.IsEmpty, tree.ForeColor, e.Node.ForeColor)
        TextRenderer.DrawText(e.Graphics, e.Node.Text, If(e.Node.NodeFont, tree.Font), row, color,
                              TextFormatFlags.VerticalCenter Or TextFormatFlags.Left Or TextFormatFlags.NoPrefix Or
                              TextFormatFlags.EndEllipsis)
    End Sub

    ' ------------------------------------------------------------ drag and drop

    Private Sub OnDragEnterFiles(sender As Object, e As DragEventArgs)
        e.Effect = If(e.Data IsNot Nothing AndAlso e.Data.GetDataPresent(DataFormats.FileDrop) AndAlso Not processing,
                      DragDropEffects.Copy, DragDropEffects.None)
    End Sub

    ''' <summary>Drop songs and/or folders anywhere on the window to load them.</summary>
    Private Async Sub OnDropFiles(sender As Object, e As DragEventArgs)
        Dim dropped = TryCast(e.Data?.GetData(DataFormats.FileDrop), String())
        If dropped Is Nothing OrElse dropped.Length = 0 Then Return
        statusText.Text = "Looking for songs…"
        Dim files = Await Task.Run(Function() ExpandPaths(dropped))
        If files.Count = 0 Then
            statusText.Text = "No MP3 or WAV files in what was dropped."
            Return
        End If
        saved.LastFolder = If(Directory.Exists(dropped(0)), dropped(0), Path.GetDirectoryName(dropped(0)))
        LoadSongs(files, playFirst:=files.Count = 1)
    End Sub

    ''' <summary>Files as they are; folders searched with all their subfolders.</summary>
    ''' <remarks>
    ''' "Tuned" subfolders (where processed songs are saved) are skipped while searching, so finished
    ''' songs don't show up again as new ones. Opening a Tuned folder itself still lists its songs.
    ''' </remarks>
    Private Shared Function ExpandPaths(paths As IEnumerable(Of String)) As List(Of String)
        Dim opts As New EnumerationOptions With {.IgnoreInaccessible = True, .MatchCasing = MatchCasing.CaseInsensitive}
        Dim result As New List(Of String)
        Dim pending As New Stack(Of String)
        For Each p In paths
            If Directory.Exists(p) Then
                pending.Push(p)
                While pending.Count > 0
                    Dim folder = pending.Pop()
                    result.AddRange(Directory.EnumerateFiles(folder, "*.*", opts).Where(AddressOf Tuner.IsSupported))
                    For Each subfolder In Directory.EnumerateDirectories(folder, "*", opts)
                        If Not Tuner.IsTunedFolder(subfolder) Then pending.Push(subfolder)
                    Next
                End While
            ElseIf File.Exists(p) AndAlso Tuner.IsSupported(p) Then
                result.Add(p)
            End If
        Next
        Return result
    End Function

    Private Sub BuildSettingsPanel()
        keyBox.Items.Add("(not set)")
        keyBox.Items.AddRange(Tuner.KeyNames)
        keyBox.SelectedIndex = 0
        readout.MaximumSize = New Size(440, 0)

        finePanel.Controls.AddRange({
            Row(fineBar, fineLabel),
            Row(Btn("Fine tune = 0", Sub() SetFine(0)),
                Btn("A440 → A432", Sub() SetFine(Tuner.HzToCents(432))),
                Btn("A440 → A444", Sub() SetFine(Tuner.HzToCents(444)))),
            Row(Btn("−1 ¢", Sub() SetFine(Fine() - 1), 50), Btn("+1 ¢", Sub() SetFine(Fine() + 1), 50),
                Lbl("Resets to 0 whenever songs are loaded.", Theme.Muted))})

        Dim browse = Btn("Browse…", Sub() BrowseOutputFolder())
        AddHandler aButton.Click, Sub() SetAB(False)
        AddHandler bButton.Click, Sub() SetAB(True)
        AddHandler abButton.Click, Sub() ABTestClicked()
        AddHandler toneButton.Click, Sub() ToneTestClicked()

        Dim panel As New FlowLayoutPanel With {.Dock = DockStyle.Fill, .FlowDirection = FlowDirection.TopDown,
                                               .WrapContents = False, .AutoScroll = True, .Padding = New Padding(6)}
        panel.Controls.AddRange({
            Group("Pitch shift",
                  Row(Lbl("Shift by", size:=11), Btn("−", Sub() StepSemis(-1), 32), semisBox,
                      Btn("+", Sub() StepSemis(1), 32), Lbl("semitones", size:=11)),
                  intervalLabel,
                  Row(Lbl("Song key:"), keyBox, keyLabel),
                  Row(fineToggle),
                  finePanel,
                  readout),
            Group("Method", pitchOnlyRadio, tapeRadio, formantsCheck),
            Group("Listening test (A/B)",
                  Row(Lbl("Clip:"), clipBox, Lbl("seconds from the cursor"), abButton),
                  Row(aButton, bButton, loopCheck),
                  Row(toneButton),
                  Lbl("While a test plays: A / B switch instantly. Space or Esc stops (or click the test's button again).", Theme.Muted)),
            Group("Save processed songs  (originals are never changed)", tunedFolderRadio, Row(folderRadio, folderBox, browse))})
        topSplit.Panel2.Controls.Add(panel)

        AddHandler semisBox.ValueChanged, Sub() UpdateReadout()
        AddHandler fineBar.ValueChanged, Sub() UpdateReadout()
        AddHandler keyBox.SelectedIndexChanged, Sub() UpdateReadout()
        AddHandler pitchOnlyRadio.CheckedChanged, Sub() UpdateReadout()
        AddHandler fineToggle.CheckedChanged, Sub() finePanel.Visible = fineToggle.Checked
        AddHandler folderBox.TextChanged, Sub() If folderBox.Focused Then folderRadio.Checked = True
    End Sub

    Private Sub BuildVisualizers()
        Dim grid As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1,
                                               .BackColor = Color.FromArgb(22, 24, 30)}
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 62))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 38))
        wave.Margin = New Padding(0, 0, 2, 0)
        spectrum.Margin = New Padding(2, 0, 0, 0)
        grid.Controls.Add(wave, 0, 0)
        grid.Controls.Add(spectrum, 1, 0)
        mainSplit.Panel2.Controls.Add(grid)
        mainSplit.Panel2.Controls.Add(timeLabel)
        AddHandler wave.SeekRequested, AddressOf OnWaveClicked
    End Sub

    Protected Overrides Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        ' Splitter sizes can only be set once the window has its real size.
        Try
            topSplit.SplitterDistance = Math.Clamp(saved.ListWidth, 250, topSplit.Width - 380)
            mainSplit.SplitterDistance = Math.Clamp(mainSplit.Height - saved.VisualizerHeight, 200, mainSplit.Height - 150)
        Catch ex As Exception When TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is ArgumentException
            ' window too small for the saved sizes - keep the defaults
        End Try
    End Sub

    ' ------------------------------------------------------------ small layout helpers

    Private Shared Function Lbl(text As String, Optional color As Color = Nothing, Optional bold As Boolean = False,
                                Optional size As Single = 9) As Label
        Dim l As New Label With {.Text = text, .AutoSize = True, .Anchor = AnchorStyles.Left,
                                 .Font = New Font("Segoe UI", size, If(bold, FontStyle.Bold, FontStyle.Regular))}
        If Not color.IsEmpty Then l.ForeColor = color
        Return l
    End Function

    Private Shared Function Btn(text As String, handler As Action, Optional width As Integer = 0) As Button
        Dim b As New Button With {.Text = text, .AutoSize = width = 0, .Anchor = AnchorStyles.Left}
        If width > 0 Then b.Width = width
        AddHandler b.Click, Sub() handler()
        Return b
    End Function

    Private Shared Function Row(ParamArray items As Control()) As FlowLayoutPanel
        Dim r As New FlowLayoutPanel With {.WrapContents = False, .AutoSize = True, .Margin = New Padding(0, 2, 0, 2)}
        r.Controls.AddRange(items)
        Return r
    End Function

    Private Shared Function Group(title As String, ParamArray rows As Control()) As GroupBox
        Dim inner As New FlowLayoutPanel With {.FlowDirection = FlowDirection.TopDown, .WrapContents = False,
                                               .AutoSize = True, .Dock = DockStyle.Fill}
        inner.Controls.AddRange(rows)
        Dim g As New DarkGroupBox With {.Text = title, .AutoSize = True, .AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                    .MinimumSize = New Size(460, 0), .Padding = New Padding(8, 4, 8, 6)}
        g.Controls.Add(inner)
        Return g
    End Function

    Private Shared Function Legend(text As String, color As Color) As ToolStripStatusLabel
        Return New ToolStripStatusLabel(text) With {.ForeColor = color, .Margin = New Padding(8, 3, 0, 2)}
    End Function

    ' ------------------------------------------------------------ shift settings

    Private Function Semitones() As Integer
        Return CInt(semisBox.Value)
    End Function

    Private Function Fine() As Double
        Return fineBar.Value / 100.0
    End Function

    Private Function TotalCents() As Double
        Return Semitones() * 100 + Fine()
    End Function

    Private Function CurrentShift() As ShiftSettings
        Return New ShiftSettings With {.Cents = TotalCents(),
                                       .Mode = If(tapeRadio.Checked, ShiftMode.Tape, ShiftMode.PitchOnly),
                                       .PreserveFormants = formantsCheck.Checked}
    End Function

    Private Sub StepSemis(delta As Integer)
        semisBox.Value = Math.Clamp(semisBox.Value + delta, semisBox.Minimum, semisBox.Maximum)
    End Sub

    Private Sub SetFine(cents As Double)
        fineBar.Value = CInt(Math.Round(Math.Clamp(cents, -50, 50) * 100))
    End Sub

    Private Sub UpdateReadout()
        Dim semis = Semitones()
        intervalLabel.Text = Tuner.IntervalName(semis)
        fineLabel.Text = Fine().ToString("+0.00;-0.00;0.00") & " ¢"
        Dim newKey = Tuner.NewKey(CStr(keyBox.SelectedItem), semis)
        keyLabel.Text = If(newKey Is Nothing, "(pick the song's key to see the new key)", "→  new key: " & newKey)

        If Fine() = 0 Then
            fineToggle.Text = "Fine tune…"
            fineToggle.ForeColor = Theme.TextColor
        Else
            fineToggle.Text = $"Fine tune: {Fine():+0.00;-0.00} ¢"
            fineToggle.ForeColor = BurntOrange
        End If

        Dim ratio = Tuner.CentsToRatio(TotalCents())
        Dim text = $"{Tuner.DescribeShift(TotalCents())}  ·  frequency ×{ratio:F6}  ·  A4 440 Hz → {440 * ratio:F2} Hz"
        If Fine() <> 0 Then text &= "  ·  ⚠ fine tune is on: notes land between semitones"
        readout.Text = text
        readout.ForeColor = If(Fine() <> 0, BurntOrange, Theme.Muted)
        formantsCheck.Enabled = pitchOnlyRadio.Checked
    End Sub

    ' ------------------------------------------------------------ loading songs

    Private Sub OpenSongClicked()
        Using dlg As New OpenFileDialog With {.Title = "Open song", .Multiselect = True,
                                              .Filter = "Songs (MP3, WAV)|*.mp3;*.wav|MP3|*.mp3|WAV|*.wav",
                                              .InitialDirectory = saved.LastFolder}
            If dlg.ShowDialog(Me) <> DialogResult.OK Then Return
            saved.LastFolder = Path.GetDirectoryName(dlg.FileNames(0))
            LoadSongs(dlg.FileNames, playFirst:=dlg.FileNames.Length = 1)
        End Using
    End Sub

    Private Async Sub OpenFolderClicked()
        Dim folder As String
        Using dlg As New FolderBrowserDialog With {.Description = "Pick a folder of songs (subfolders included)",
                                                   .UseDescriptionForTitle = True, .InitialDirectory = saved.LastFolder}
            If dlg.ShowDialog(Me) <> DialogResult.OK Then Return
            folder = dlg.SelectedPath
        End Using
        saved.LastFolder = folder
        statusText.Text = "Looking for songs…"
        Dim files = Await Task.Run(Function() ExpandPaths({folder}))
        LoadSongs(files, playFirst:=False)
    End Sub

    ''' <summary>Replace the list with these songs, sorted Z→A (grouped by folder when there are several).</summary>
    Private Sub LoadSongs(paths As IEnumerable(Of String), playFirst As Boolean)
        If processing Then
            MessageBox.Show(Me, "Wait for processing to finish (or cancel it) before loading new songs.", Text)
            Return
        End If
        StopAll()
        SetFine(0)                      ' fine tune resets whenever songs are loaded
        songs.Clear()
        tree.Nodes.Clear()
        ClearVisualizers("Select a song to see its waveform")

        Dim descending As Comparison(Of String) = Function(a, b) StrCmpLogicalW(b, a)   ' natural order, Z→A
        Dim list = paths.Where(AddressOf Tuner.IsSupported).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        Dim folders = list.GroupBy(Function(p) Path.GetDirectoryName(p), StringComparer.OrdinalIgnoreCase).
                           OrderBy(Function(g) g.Key, Comparer(Of String).Create(descending)).ToList()

        tree.BeginUpdate()
        For Each grp In folders
            Dim parent = tree.Nodes
            If folders.Count > 1 Then
                Dim folderNode As New TreeNode("📁 " & grp.Key) With {.ToolTipText = grp.Key, .ForeColor = Theme.Muted}
                tree.Nodes.Add(folderNode)
                parent = folderNode.Nodes
            End If
            For Each p In grp.OrderBy(Function(x) Path.GetFileName(x), Comparer(Of String).Create(descending))
                Dim s As New Song With {.Path = p}
                s.Node = New TreeNode(Path.GetFileName(p)) With {.Tag = s, .ToolTipText = p}
                parent.Add(s.Node)
                songs.Add(s)
            Next
        Next
        tree.ExpandAll()
        tree.EndUpdate()

        listHeader.Text = If(songs.Count = 0, "No MP3 or WAV files found",
                             $"{songs.Count} song{If(songs.Count = 1, "", "s")}" &
                             If(folders.Count = 1, $" in {folders(0).Key}", $" in {folders.Count} folders") & "   (Z → A)")
        statusText.Text = If(songs.Count = 0, "No songs found.", "Click a song to load it into the visualizers.")
        If songs.Count > 0 Then
            ' Selecting the first song loads it into the visualizers. A single song also starts
            ' playing when Autoplay is on; a whole folder never starts by itself.
            suppressAutoplay = Not playFirst
            tree.SelectedNode = songs(0).Node        ' first song in display order
            suppressAutoplay = False
        End If
        UpdateButtons()
    End Sub

    Private Function SelectedSong() As Song
        Return TryCast(tree.SelectedNode?.Tag, Song)
    End Function

    ''' <summary>The selected song, or every song under the selected folder.</summary>
    Private Function SelectedSongs() As List(Of Song)
        Dim n = tree.SelectedNode
        If n Is Nothing Then Return New List(Of Song)
        If TypeOf n.Tag Is Song Then Return New List(Of Song) From {DirectCast(n.Tag, Song)}
        Return n.Nodes.Cast(Of TreeNode)().Select(Function(c) TryCast(c.Tag, Song)).Where(Function(s) s IsNot Nothing).ToList()
    End Function

    Private Function DisplayOrder() As List(Of Song)
        Return songs.ToList()      ' songs are added in the order they are shown
    End Function

    ' ------------------------------------------------------------ selecting / playing

    Private Sub OnSongSelected(sender As Object, e As TreeViewEventArgs)
        Dim s = TryCast(e.Node.Tag, Song)
        UpdateButtons()
        If s Is Nothing Then Return
        Dim autoplay = autoplayButton.Checked AndAlso Not suppressAutoplay
        ShowSong(s, autoplay)
    End Sub

    Private Sub OnSongClicked(sender As Object, e As TreeNodeMouseClickEventArgs)
        ' Clicking the song that's already selected: AfterSelect doesn't fire, so start it here.
        If e.Button = MouseButtons.Left AndAlso e.Node Is tree.SelectedNode AndAlso
           autoplayButton.Checked AndAlso TypeOf e.Node.Tag Is Song AndAlso Not player.IsPlaying Then
            PlaySelected()
        End If
    End Sub

    ''' <summary>Load the song's waveform(s) into the visualizer, and play it if asked.</summary>
    Private Async Sub ShowSong(s As Song, play As Boolean)
        Dim version = Interlocked.Increment(waveVersion)
        StopAll()
        ClearVisualizers("Loading waveform…")
        wave.CursorTime = 0
        If play Then PlayFile(s.Path, 0)
        Try
            Dim original = Await GetPeaks(s.Path)
            Dim shifted As (Peaks As Single(), Duration As Double)? = Nothing
            If s.OutputPath IsNot Nothing AndAlso File.Exists(s.OutputPath) Then shifted = Await GetPeaks(s.OutputPath)
            If version <> waveVersion Then Return       ' user has moved on to another song
            wave.Lanes.Clear()
            wave.Lanes.Add(New WaveformView.Lane With {.Title = "Original — " & Path.GetFileName(s.Path), .FilePath = s.Path,
                                                       .Peaks = original.Peaks, .Duration = original.Duration, .Color = OriginalBlue})
            If shifted.HasValue Then
                wave.Lanes.Add(New WaveformView.Lane With {.Title = "Shifted — " & Path.GetFileName(s.OutputPath),
                                                           .FilePath = s.OutputPath, .Peaks = shifted.Value.Peaks,
                                                           .Duration = shifted.Value.Duration, .Color = ShiftedGreen})
            End If
            wave.Message = Nothing
        Catch ex As Exception
            If version <> waveVersion Then Return
            wave.Message = "Could not read this file: " & ex.Message
        End Try
        wave.Invalidate()
    End Sub

    Private Async Function GetPeaks(path As String) As Task(Of (Peaks As Single(), Duration As Double))
        Dim cached As (Peaks As Single(), Duration As Double) = Nothing
        If peaksCache.TryGetValue(path, cached) Then Return cached
        Dim result = Await Task.Run(Function() Tuner.ReadPeaks(path, 4000))
        peaksCache(path) = result
        Return result
    End Function

    Private Sub ClearVisualizers(message As String)
        wave.Lanes.Clear()
        wave.Message = message
        wave.HighlightStart = -1
        wave.PlayLane = -1
        wave.Invalidate()
        spectrum.Clear()
    End Sub

    Private Sub PlaySelected()
        Dim s = SelectedSong()
        If s Is Nothing Then
            statusText.Text = "Select a song in the list first."
            Return
        End If
        PlayFile(If(wave.Lanes.FirstOrDefault()?.FilePath, s.Path), wave.CursorTime)
    End Sub

    Private Sub PlayFile(path As String, startSec As Double)
        abLooping = False
        Try
            player.PlayFile(path, startSec)
            statusText.Text = "Playing " & IO.Path.GetFileName(path)
        Catch ex As Exception
            statusText.Text = "Can't play this file: " & ex.Message
        End Try
        UpdateButtons()
    End Sub

    Private Sub StopAll()
        abLooping = False
        player.StopPlayback()
        wave.PlayLane = -1
        wave.HighlightStart = -1
        wave.Invalidate()
        UpdateButtons()
    End Sub

    Private Sub OnWaveClicked(lane As Integer, seconds As Double)
        wave.CursorTime = seconds
        PlayFile(wave.Lanes(lane).FilePath, seconds)     ' click = jump there and play that lane
    End Sub

    Private Sub OnPlaybackFinished(sender As Object, e As EventArgs)
        If player.LastError IsNot Nothing Then
            statusText.Text = "Playback stopped: " & player.LastError.Message
            player.LastError = Nothing
            abLooping = False
        End If
        If abFiles.Original IsNot Nothing AndAlso loopCheck.Checked AndAlso abLooping Then
            Dim useB = bButton.Checked
            Try
                player.PlayAB(abFiles.Original, abFiles.Shifted, abFiles.ClipStart, abFiles.LaneFile, useB)
            Catch ex As Exception
                statusText.Text = "Playback stopped: " & ex.Message
            End Try
        End If
        wave.PlayLane = -1
        wave.Invalidate()
        UpdateButtons()
    End Sub

    Private Sub OnPlayTimer(sender As Object, e As EventArgs)
        If player.IsPlaying <> shownPlaying Then UpdateButtons()     ' keep Stop buttons in step with the sound
        If player.IsPlaying Then
            Dim pos = player.Position
            Dim lane = wave.Lanes.FindIndex(Function(l) String.Equals(l.FilePath, player.LaneFile, StringComparison.OrdinalIgnoreCase))
            wave.PlayLane = lane
            wave.PlayTime = pos
            Dim total = If(lane >= 0, wave.Lanes(lane).Duration, 0)
            timeLabel.Text = If(player.IsAB, If(player.UseB, "B  Shifted", "A  Original") & "   ", "") &
                             $"{FormatTime(pos)} / {FormatTime(total)}" &
                             If(lane >= 0, "   ·   " & wave.Lanes(lane).Title, "")
            spectrum.Feed(player.RecentSamples(4096), player.SampleRate)
            wave.Invalidate()
        Else
            spectrum.Feed(Nothing, 44100)
        End If
    End Sub

    ' ------------------------------------------------------------ A/B listening test

    Private abLooping As Boolean

    ''' <summary>Which listening test is playing, so its button can turn into "Stop".</summary>
    Private Enum TestKind
        None
        Song
        Tone
    End Enum
    Private activeTest As TestKind

    Private Async Sub ABTestClicked()
        If player.IsAB AndAlso activeTest = TestKind.Song Then    ' button says "Stop A/B test"
            StopAll()
            Return
        End If
        Dim s = SelectedSong()
        If s Is Nothing Then
            statusText.Text = "Select a song in the list first."
            Return
        End If
        Dim settings = CurrentShift()
        Dim length = CDbl(clipBox.Value)
        abButton.Enabled = False
        toneButton.Enabled = False
        statusText.Text = "Making the A/B clip…"
        Try
            If s.Info Is Nothing Then s.Info = Await Task.Run(Function() Tuner.Probe(s.Path))
            Dim start = Math.Max(0, Math.Min(wave.CursorTime, s.Info.Duration - length))
            length = Math.Min(length, s.Info.Duration - start)
            Dim files = Await Task.Run(Function() Tuner.RenderABClip(s.Path, s.Info, start, length, settings))
            activeTest = TestKind.Song
            StartAB(files.Original, files.Shifted, start, s.Path)
            wave.HighlightStart = start
            wave.HighlightLength = length
            statusText.Text = $"A/B test: {settings}.  Press A (original) or B (shifted) to switch."
        Catch ex As Exception
            statusText.Text = "A/B test failed: " & ex.Message
        Finally
            abButton.Enabled = True
            toneButton.Enabled = True
            abButton.Focus()             ' keep focus off the number boxes so Space / A / B keep working
            UpdateButtons()
        End Try
    End Sub

    Private Async Sub ToneTestClicked()
        If player.IsAB AndAlso activeTest = TestKind.Tone Then    ' button says "Stop tone test"
            StopAll()
            Return
        End If
        Dim settings = CurrentShift()
        abButton.Enabled = False
        toneButton.Enabled = False
        statusText.Text = "Making the tone test…"
        Try
            Dim files = Await Task.Run(Function() Tuner.RenderToneTest(settings))
            activeTest = TestKind.Tone
            StartAB(files.Original, files.Shifted, 0, Nothing)
            statusText.Text = $"Tone test: A = A4 440 Hz, B = {440 * Tuner.CentsToRatio(settings.Cents):F2} Hz ({settings}).  Press A or B."
        Catch ex As Exception
            statusText.Text = "Tone test failed: " & ex.Message
        Finally
            abButton.Enabled = True
            toneButton.Enabled = True
            toneButton.Focus()           ' keep focus off the number boxes so Space / A / B keep working
            UpdateButtons()
        End Try
    End Sub

    Private Sub StartAB(original As String, shifted As String, clipStart As Double, laneFile As String)
        abFiles = (original, shifted, clipStart, laneFile)
        player.PlayAB(original, shifted, clipStart, laneFile, useB:=False)
        abLooping = True
        SetAB(False)
        UpdateButtons()
    End Sub

    Private Sub SetAB(useB As Boolean)
        player.UseB = useB
        aButton.Checked = Not useB
        bButton.Checked = useB
        ' The one you're hearing lights up in its waveform color (blue = original, green = shifted).
        aButton.FlatAppearance.CheckedBackColor = Color.FromArgb(40, 85, 140)
        bButton.FlatAppearance.CheckedBackColor = Color.FromArgb(30, 115, 65)
    End Sub

    Protected Overrides Function ProcessCmdKey(ByRef msg As Message, keyData As Keys) As Boolean
        If keyData = Keys.F1 Then
            ShowHelp()
            Return True
        End If
        If keyData = Keys.Escape AndAlso player.IsPlaying Then      ' Esc always stops the sound
            StopAll()
            Return True
        End If
        ' Only the folder box takes typed text; in the number boxes and lists Space / A / B
        ' still control playback (they used to be swallowed there, so a test couldn't be stopped).
        Dim typing = folderBox.ContainsFocus
        If Not typing Then
            If player.IsAB AndAlso (keyData = Keys.A OrElse keyData = Keys.B) Then
                SetAB(keyData = Keys.B)
                Return True
            End If
            If keyData = Keys.Space Then
                If player.IsPlaying Then
                    abLooping = False
                    StopAll()
                Else
                    PlaySelected()
                End If
                Return True
            End If
        End If
        Return MyBase.ProcessCmdKey(msg, keyData)
    End Function

    ' ------------------------------------------------------------ processing

    Private Async Sub ProcessSongs(targets As List(Of Song), onlyUnfinished As Boolean)
        If processing Then Return
        If onlyUnfinished Then targets = targets.Where(Function(s) s.Status <> SongStatus.Done).ToList()
        If targets.Count = 0 Then
            statusText.Text = If(songs.Count = 0, "Load some songs first.", "Nothing left to process.")
            Return
        End If
        Dim settings = CurrentShift()            ' fine tune applies to every song in the batch
        Dim eqSnap = eq.Snapshot()
        Dim useEq = eqSnap.ApplyWhenProcessing AndAlso eqSnap.IsActive()
        If settings.Cents = 0 AndAlso Not useEq Then
            If MessageBox.Show(Me, "No pitch shift is set (0 semitones). Process anyway? The files would just be re-saved.",
                               Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
        End If
        Dim outFolder As String = Nothing
        If folderRadio.Checked Then
            outFolder = folderBox.Text.Trim()
            If outFolder = "" OrElse Not Directory.Exists(outFolder) Then
                MessageBox.Show(Me, $"Pick an existing folder to save into (or choose the ""{Tuner.TunedFolderName}"" folder option).", Text,
                                MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return
            End If
        End If

        ' Work out every output name first (unique, never the original).
        Dim plan As New List(Of (Song As Song, Dst As String))
        Dim used As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        For Each s In targets
            Dim dst = Tuner.DefaultOutputPath(s.Path, settings.Cents, settings.Mode, outFolder)
            Dim n = 2
            While Not used.Add(dst)
                dst = Path.Combine(Path.GetDirectoryName(dst), $"{Path.GetFileNameWithoutExtension(dst)} ({n}){Path.GetExtension(dst)}")
                n += 1
            End While
            plan.Add((s, dst))
        Next
        Dim existing = plan.Where(Function(p) File.Exists(p.Dst)).ToList()
        If existing.Count > 0 Then
            Dim answer = MessageBox.Show(Me,
                $"{existing.Count} of the output files already exist." & vbCrLf & vbCrLf &
                "Yes = overwrite them" & vbCrLf & "No = skip those songs" & vbCrLf & "Cancel = don't start",
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question)
            If answer = DialogResult.Cancel Then Return
            If answer = DialogResult.No Then
                For Each p In existing
                    p.Song.OutputPath = p.Dst
                    p.Song.Message = "Output already existed (skipped)."
                    SetStatus(p.Song, SongStatus.Done)
                Next
                plan = plan.Except(existing).ToList()
            End If
        End If

        processing = True
        cts = New CancellationTokenSource()
        Dim token = cts.Token
        UpdateButtons()
        statusProgress.Visible = True
        Dim finished = 0, failed = 0
        For i = 0 To plan.Count - 1
            If token.IsCancellationRequested Then Exit For
            Dim s = plan(i).Song, dst = plan(i).Dst, index = i
            SetStatus(s, SongStatus.Processing, 0)
            s.Node.EnsureVisible()                         ' keep the current song in view
            statusText.Text = $"Processing {index + 1} of {plan.Count}: {Path.GetFileName(s.Path)}   ({settings})"
            Try
                If s.Info Is Nothing Then s.Info = Await Task.Run(Function() Tuner.Probe(s.Path))
                Dim info = s.Info
                Dim songEq = If(useEq, eqSnap, Nothing)
                Dim prog As IProgress(Of Double) = New Progress(Of Double)(
                    Sub(f)
                        If s.Status <> SongStatus.Processing Then Return
                        SetStatus(s, SongStatus.Processing, f)
                        statusProgress.Value = CInt((index + f) / plan.Count * 1000)
                    End Sub)
                Await Task.Run(Sub() Tuner.Export(s.Path, dst, settings.Cents, settings.Mode, info, settings.PreserveFormants,
                                                  AddressOf prog.Report, token, songEq))
                s.OutputPath = dst
                s.Message = $"Saved: {dst}"
                peaksCache.Remove(dst)
                SetStatus(s, SongStatus.Done)
                finished += 1
                If SelectedSong() Is s AndAlso Not player.IsPlaying Then ShowSong(s, play:=False)
            Catch ex As OperationCanceledException
                SetStatus(s, SongStatus.Untouched)
            Catch ex As Exception
                s.Message = ex.Message
                SetStatus(s, SongStatus.Failed)
                failed += 1
            End Try
            statusProgress.Value = CInt((index + 1) / plan.Count * 1000)
        Next

        Dim wasCancelled = token.IsCancellationRequested
        processing = False
        cts.Dispose()
        cts = Nothing
        statusProgress.Visible = False
        statusText.Text = $"{finished} done" & If(failed > 0, $", {failed} failed (hover a red song to see why)", "") &
                          If(wasCancelled, " — cancelled.", ".")
        UpdateButtons()
        If closeWhenProcessingStops Then Close()
    End Sub

    Private Sub SetStatus(s As Song, status As SongStatus, Optional fraction As Double = 0)
        Dim name = Path.GetFileName(s.Path)
        Dim percent = CInt(fraction * 100)
        If s.Status = status AndAlso status = SongStatus.Processing AndAlso percent = s.ShownPercent Then Return
        s.Status = status
        s.ShownPercent = percent
        Select Case status
            Case SongStatus.Untouched
                s.Node.ForeColor = Color.Empty
                s.Node.Text = name
                s.Node.ToolTipText = s.Path
            Case SongStatus.Processing
                s.Node.ForeColor = BurntOrange
                s.Node.Text = $"{name}   — processing {percent}%"
            Case SongStatus.Done
                s.Node.ForeColor = DoneGreen
                s.Node.Text = name & "   ✓"
                s.Node.ToolTipText = s.Path & vbCrLf & s.Message
            Case SongStatus.Failed
                s.Node.ForeColor = FailedRed
                s.Node.Text = name & "   ✗ failed"
                s.Node.ToolTipText = s.Path & vbCrLf & s.Message
        End Select
    End Sub

    ' ------------------------------------------------------------ misc UI

    Private Sub UpdateButtons()
        Dim hasSong = SelectedSong() IsNot Nothing
        playButton.Enabled = hasSong
        stopButton.Enabled = player.IsPlaying
        processSelectedButton.Enabled = Not processing AndAlso SelectedSongs().Count > 0
        processAllButton.Enabled = Not processing AndAlso songs.Count > 0
        cancelProcessButton.Enabled = processing
        aButton.Enabled = player.IsAB
        bButton.Enabled = player.IsAB
        ' While a listening test plays, its own button becomes its Stop button.
        Dim testing = player.IsAB
        abButton.Text = If(testing AndAlso activeTest = TestKind.Song, "■  Stop A/B test", "▶ A/B test selected song")
        toneButton.Text = If(testing AndAlso activeTest = TestKind.Tone, "■  Stop tone test", "♪ Tone test (A4)")
        shownPlaying = player.IsPlaying
    End Sub

    Private shownPlaying As Boolean      ' play state the buttons were last drawn for

    Private Sub ShowEqualizer()
        If eqWindow Is Nothing OrElse eqWindow.IsDisposed Then eqWindow = New EqualizerForm(eq)
        If Not eqWindow.Visible Then eqWindow.Show(Me)
        eqWindow.Activate()
    End Sub

    Private Sub BrowseOutputFolder()
        Using dlg As New FolderBrowserDialog With {.Description = "Save processed songs into…", .UseDescriptionForTitle = True,
                                                   .InitialDirectory = folderBox.Text}
            If dlg.ShowDialog(Me) = DialogResult.OK Then
                folderBox.Text = dlg.SelectedPath
                folderRadio.Checked = True
            End If
        End Using
    End Sub

    ' ------------------------------------------------------------ user settings

    Private Sub ApplySavedSettings()
        semisBox.Value = Math.Clamp(saved.Semitones, -24, 24)
        tapeRadio.Checked = saved.Mode = "Tape"
        pitchOnlyRadio.Checked = Not tapeRadio.Checked
        formantsCheck.Checked = saved.PreserveFormants
        Dim keyIndex = keyBox.Items.IndexOf(saved.SongKey)
        keyBox.SelectedIndex = Math.Max(0, keyIndex)
        autoplayButton.Checked = saved.Autoplay
        FillOutputDevices(saved.OutputDeviceId)
        autoplayButton.Text = If(autoplayButton.Checked, "Autoplay: ON", "Autoplay: off")
        eq.LoadPreset(saved.EqGains)
        eq.Enabled = saved.EqEnabled
        eq.ApplyWhenProcessing = saved.EqApplyWhenProcessing
        clipBox.Value = Math.Clamp(saved.ClipSeconds, CInt(clipBox.Minimum), CInt(clipBox.Maximum))
        loopCheck.Checked = saved.LoopAB
        folderBox.Text = saved.OutputFolder
        tunedFolderRadio.Checked = saved.UseTunedFolder
        folderRadio.Checked = Not saved.UseTunedFolder
        SetFine(0)
    End Sub

    Private Sub SaveSettingsClicked()
        saved.Semitones = Semitones()
        saved.Mode = If(tapeRadio.Checked, "Tape", "PitchOnly")
        saved.PreserveFormants = formantsCheck.Checked
        saved.SongKey = If(keyBox.SelectedIndex > 0, CStr(keyBox.SelectedItem), "")
        saved.Autoplay = autoplayButton.Checked
        saved.OutputDeviceId = If(player.DeviceId, "")
        saved.EqGains = Enumerable.Range(0, 16).Select(Function(i) eq.Gain(i)).ToArray()
        saved.EqEnabled = eq.Enabled
        saved.EqApplyWhenProcessing = eq.ApplyWhenProcessing
        saved.ClipSeconds = CInt(clipBox.Value)
        saved.LoopAB = loopCheck.Checked
        saved.UseTunedFolder = tunedFolderRadio.Checked
        saved.OutputFolder = folderBox.Text.Trim()
        saved.Maximized = WindowState = FormWindowState.Maximized
        Dim b = If(WindowState = FormWindowState.Normal, Bounds, RestoreBounds)
        saved.WindowX = b.X : saved.WindowY = b.Y : saved.WindowWidth = b.Width : saved.WindowHeight = b.Height
        saved.ListWidth = topSplit.SplitterDistance
        saved.VisualizerHeight = mainSplit.Height - mainSplit.SplitterDistance
        Try
            saved.Save()
            statusText.Text = "Settings saved. They'll be loaded next time mp3_tuner starts. (Fine tune always starts at 0.)"
        Catch ex As Exception
            MessageBox.Show(Me, "Couldn't save settings: " & ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    ' ------------------------------------------------------------ closing

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If processing Then
            If MessageBox.Show(Me, "Songs are still being processed. Stop and close?", Text,
                               MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then
                e.Cancel = True
                Return
            End If
            closeWhenProcessingStops = True     ' close once the current file has been cleaned up
            cts?.Cancel()
            e.Cancel = True
            Return
        End If
        playTimer.Stop()
        player.Dispose()
        Tuner.CleanTempFolder()
        MyBase.OnFormClosing(e)
    End Sub

    ''' <summary>Used by "--snapshot" to load songs without dialogs.</summary>
    Friend Sub SnapshotLoad(paths As String(), processAll As Boolean)
        autoplayButton.Checked = False            ' never make sound during a snapshot
        If paths.Length > 0 Then LoadSongs(ExpandPaths(paths), playFirst:=False)   ' folders allowed, like drag and drop
        If processAll Then
            semisBox.Value = 2
            ProcessSongs(DisplayOrder(), onlyUnfinished:=True)
        End If
    End Sub

    ' ---- hooks for the self-test (it plays silent clips through the real window)

    Friend Sub TestStartTone(original As String, shifted As String)
        loopCheck.Checked = True
        activeTest = TestKind.Tone
        StartAB(original, shifted, 0, Nothing)
    End Sub

    Friend Sub TestClickToneButton()
        toneButton.PerformClick()
    End Sub

    ''' <summary>Press a key as if typed in the window; optionally with the semitone box focused first.</summary>
    Friend Sub TestPressKey(key As Keys, focusSemitoneBox As Boolean)
        If focusSemitoneBox Then ActiveControl = semisBox
        Dim m As New Message()
        ProcessCmdKey(m, key)
    End Sub

    Friend ReadOnly Property TestIsPlaying As Boolean
        Get
            Return player.IsPlaying
        End Get
    End Property

    Friend ReadOnly Property TestToneButtonText As String
        Get
            Return toneButton.Text
        End Get
    End Property

    Friend ReadOnly Property IsProcessing As Boolean
        Get
            Return processing
        End Get
    End Property

    Public Shared Function FormatTime(seconds As Double) As String
        Dim s = Math.Max(0, CInt(Math.Floor(seconds)))
        Return $"{s \ 60}:{s Mod 60:00}"
    End Function

End Class
