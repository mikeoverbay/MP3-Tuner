' Pop-up 16-band graphic equalizer window. Changes are heard live.

Public Class EqualizerForm
    Inherits Form

    Private ReadOnly eq As EqualizerSettings
    Private ReadOnly bars(15) As TrackBar
    Private ReadOnly valueLabels(15) As Label
    Private ReadOnly enabledCheck As New CheckBox With {.Text = "EQ on", .AutoSize = True, .Anchor = AnchorStyles.Left}
    Private ReadOnly exportCheck As New CheckBox With {
        .Text = "Also apply when processing files", .AutoSize = True, .Anchor = AnchorStyles.Left}
    Private ReadOnly presetBox As New ComboBox With {.DropDownStyle = ComboBoxStyle.DropDownList, .Width = 140, .Anchor = AnchorStyles.Left}
    Private ReadOnly headroomLabel As New Label With {.AutoSize = True, .ForeColor = Theme.Muted, .Anchor = AnchorStyles.Left}
    Private syncing As Boolean

    Public Sub New(eq As EqualizerSettings)
        Me.eq = eq
        Text = "Equalizer — 16 band"
        Font = New Font("Segoe UI", 9)
        AutoScaleMode = AutoScaleMode.Dpi
        FormBorderStyle = FormBorderStyle.FixedToolWindow
        ShowInTaskbar = False
        AutoSize = True
        AutoSizeMode = AutoSizeMode.GrowAndShrink
        StartPosition = FormStartPosition.CenterParent
        KeyPreview = True

        presetBox.Items.Add("Presets…")
        presetBox.Items.AddRange(EqualizerSettings.Presets.Keys.ToArray())
        presetBox.SelectedIndex = 0
        AddHandler presetBox.SelectedIndexChanged, Sub()
                                                       If presetBox.SelectedIndex <= 0 Then Return
                                                       eq.LoadPreset(EqualizerSettings.Presets(CStr(presetBox.SelectedItem)))
                                                       presetBox.SelectedIndex = 0
                                                   End Sub
        Dim resetButton As New Button With {.Text = "Reset to flat", .AutoSize = True}
        AddHandler resetButton.Click, Sub() eq.LoadPreset(EqualizerSettings.Presets("Flat"))
        AddHandler enabledCheck.CheckedChanged, Sub()
                                                    If Not syncing Then eq.Enabled = enabledCheck.Checked
                                                End Sub
        AddHandler exportCheck.CheckedChanged, Sub()
                                                   If Not syncing Then eq.ApplyWhenProcessing = exportCheck.Checked
                                               End Sub

        Dim top As New FlowLayoutPanel With {.AutoSize = True, .WrapContents = False, .Margin = New Padding(6)}
        top.Controls.AddRange({enabledCheck, presetBox, resetButton, exportCheck})

        Dim grid As New TableLayoutPanel With {.AutoSize = True, .ColumnCount = 16, .RowCount = 3, .Margin = New Padding(6)}
        For i = 0 To 15
            Dim band = i
            valueLabels(i) = New Label With {.AutoSize = False, .Width = 46, .TextAlign = ContentAlignment.MiddleCenter}
            bars(i) = New TrackBar With {
                .Orientation = Orientation.Vertical, .Minimum = -120, .Maximum = 120, .TickFrequency = 30,
                .SmallChange = 5, .LargeChange = 30, .Height = 200, .TickStyle = TickStyle.Both,
                .Anchor = AnchorStyles.None}
            AddHandler bars(i).ValueChanged, Sub()
                                                 If Not syncing Then eq.SetGain(band, bars(band).Value / 10.0)
                                             End Sub
            ' double-click a slider to put it back to 0 dB
            AddHandler bars(i).MouseDoubleClick, Sub() eq.SetGain(band, 0)
            Dim f = EqualizerSettings.Frequencies(i)
            Dim freqLabel As New Label With {
                .Text = If(f >= 1000, $"{f / 1000:0.##}k", $"{f:0.#}"), .AutoSize = False, .Width = 46,
                .TextAlign = ContentAlignment.MiddleCenter, .Font = New Font("Segoe UI", 8.5F, FontStyle.Bold)}
            grid.Controls.Add(valueLabels(i), i, 0)
            grid.Controls.Add(bars(i), i, 1)
            grid.Controls.Add(freqLabel, i, 2)
        Next

        Dim note As New Label With {
            .Text = "Hz.  Drag a slider up to boost, down to cut (±12 dB). Double-click a slider to reset it.",
            .AutoSize = True, .ForeColor = Theme.Muted, .Margin = New Padding(6, 0, 6, 0)}

        Dim root As New FlowLayoutPanel With {.FlowDirection = FlowDirection.TopDown, .AutoSize = True, .WrapContents = False}
        root.Controls.AddRange({top, grid, note, headroomLabel})
        headroomLabel.Margin = New Padding(6, 2, 6, 8)
        Controls.Add(root)

        AddHandler eq.Changed, AddressOf OnEqChanged
        Icon = Theme.AppIcon()
        Theme.Apply(Me)
        SyncFromSettings()
    End Sub

    Private Sub OnEqChanged(sender As Object, e As EventArgs)
        If IsDisposed Then Return
        SyncFromSettings()
    End Sub

    Private Sub SyncFromSettings()
        syncing = True
        For i = 0 To 15
            bars(i).Value = CInt(Math.Round(eq.Gain(i) * 10))
            valueLabels(i).Text = eq.Gain(i).ToString("+0.0;-0.0;0")
            valueLabels(i).ForeColor = If(eq.Gain(i) = 0, Theme.Muted, If(eq.Gain(i) > 0, Theme.Good, Theme.AccentLight))
        Next
        enabledCheck.Checked = eq.Enabled
        exportCheck.Checked = eq.ApplyWhenProcessing
        headroomLabel.Text = If(eq.HeadroomDb() > 0 AndAlso eq.Enabled,
                                $"Overall level lowered {eq.HeadroomDb():0.0} dB so boosted bands don't clip.", "")
        syncing = False
    End Sub

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If e.CloseReason = CloseReason.UserClosing Then
            e.Cancel = True      ' keep the window (and its position) for next time
            Hide()
            Return
        End If
        RemoveHandler eq.Changed, AddressOf OnEqChanged
        MyBase.OnFormClosing(e)
    End Sub

End Class
