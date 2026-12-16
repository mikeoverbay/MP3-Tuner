' Dark theme with burnt-orange accents, shared by every window.
'   Theme.Apply(form) styles a whole window; most controls simply inherit the form's colors,
'   the rest (buttons, text boxes, lists, toolbars, group boxes) are styled here.

Imports System.Runtime.InteropServices

Public Module Theme

    ' ---- palette
    Public ReadOnly Back As Color = Color.FromArgb(30, 31, 36)         ' window background
    Public ReadOnly Surface As Color = Color.FromArgb(37, 39, 45)      ' list, toolbar, status bar
    Public ReadOnly Raised As Color = Color.FromArgb(48, 50, 58)       ' buttons, inputs
    Public ReadOnly Hover As Color = Color.FromArgb(62, 64, 74)
    Public ReadOnly Border As Color = Color.FromArgb(70, 73, 84)
    Public ReadOnly TextColor As Color = Color.FromArgb(228, 229, 233)
    Public ReadOnly Muted As Color = Color.FromArgb(150, 153, 163)
    Public ReadOnly DisabledText As Color = Color.FromArgb(105, 108, 118)
    Public ReadOnly Accent As Color = Color.FromArgb(204, 85, 0)       ' burnt orange
    Public ReadOnly AccentLight As Color = Color.FromArgb(240, 128, 40)
    Public ReadOnly AccentDark As Color = Color.FromArgb(150, 62, 0)
    Public ReadOnly SelectionBack As Color = Color.FromArgb(84, 46, 20) ' selected song row
    Public ReadOnly Good As Color = Color.FromArgb(90, 205, 125)       ' done
    Public ReadOnly Bad As Color = Color.FromArgb(240, 95, 85)         ' failed

    Private appIconCache As Icon

    ''' <summary>The program's icon (embedded in the exe), for every window's title bar.</summary>
    Public Function AppIcon() As Icon
        If appIconCache Is Nothing Then
            Using s = GetType(Theme).Assembly.GetManifestResourceStream("app.ico")
                If s IsNot Nothing Then appIconCache = New Icon(s)
            End Using
        End If
        Return appIconCache
    End Function

    ''' <summary>Style a window and everything in it.</summary>
    Public Sub Apply(form As Form)
        form.BackColor = Back
        form.ForeColor = TextColor
        If form.IsHandleCreated Then DarkTitleBar(form) Else AddHandler form.HandleCreated, Sub() DarkTitleBar(form)
        ApplyTo(form)
    End Sub

    ''' <summary>Style one control and its children (call again for controls added later).</summary>
    Public Sub ApplyTo(root As Control)
        For Each c As Control In root.Controls
            StyleControl(c)
            ApplyTo(c)
        Next
    End Sub

    Private Sub StyleControl(c As Control)
        Select Case True
            Case TypeOf c Is WaveformView, TypeOf c Is SpectrumView
                ' already drawn dark
            Case TypeOf c Is ToolStrip
                Dim ts = DirectCast(c, ToolStrip)
                ts.Renderer = New DarkRenderer()
                ts.BackColor = Surface
                ts.ForeColor = TextColor
                For Each item As ToolStripItem In ts.Items
                    Dim host = TryCast(item, ToolStripComboBox)
                    If host IsNot Nothing Then StyleCombo(host.ComboBox)
                    Dim bar = TryCast(item, ToolStripProgressBar)
                    If bar IsNot Nothing Then StyleProgress(bar.ProgressBar)
                Next
            Case TypeOf c Is Button
                StyleButton(DirectCast(c, ButtonBase))
            Case TypeOf c Is CheckBox AndAlso DirectCast(c, CheckBox).Appearance = Appearance.Button
                Dim cb = DirectCast(c, CheckBox)
                StyleButton(cb)
                cb.FlatAppearance.CheckedBackColor = AccentDark
            Case TypeOf c Is TextBox
                Dim t = DirectCast(c, TextBox)
                t.BackColor = Raised : t.ForeColor = TextColor : t.BorderStyle = BorderStyle.FixedSingle
            Case TypeOf c Is NumericUpDown
                Dim n = DirectCast(c, NumericUpDown)
                n.BackColor = Raised : n.ForeColor = TextColor : n.BorderStyle = BorderStyle.FixedSingle
            Case TypeOf c Is ComboBox
                StyleCombo(DirectCast(c, ComboBox))
            Case TypeOf c Is TrackBar
                c.BackColor = If(c.Parent?.BackColor, Back)
            Case TypeOf c Is TreeView
                Dim tv = DirectCast(c, TreeView)
                tv.BackColor = Surface : tv.ForeColor = TextColor : tv.LineColor = Border
                DarkScrollbars(tv)
            Case TypeOf c Is SplitContainer
                Dim sc = DirectCast(c, SplitContainer)
                sc.BackColor = Border                 ' the splitter bar
                sc.Panel1.BackColor = Back
                sc.Panel2.BackColor = Back
            Case TypeOf c Is ScrollableControl AndAlso DirectCast(c, ScrollableControl).AutoScroll
                DarkScrollbars(c)
        End Select
    End Sub

    Public Sub StyleButton(b As ButtonBase)
        b.FlatStyle = FlatStyle.Flat
        b.UseVisualStyleBackColor = False
        b.BackColor = Raised
        b.ForeColor = TextColor
        b.FlatAppearance.BorderColor = Border
        b.FlatAppearance.MouseOverBackColor = Hover
        b.FlatAppearance.MouseDownBackColor = AccentDark
    End Sub

    ''' <summary>An orange "do it" button.</summary>
    Public Sub StyleAccentButton(b As ButtonBase)
        StyleButton(b)
        b.BackColor = Accent
        b.ForeColor = Color.White
        b.FlatAppearance.BorderColor = AccentLight
        b.FlatAppearance.MouseOverBackColor = AccentLight
    End Sub

    ''' <summary>Drop-down lists draw their own (dark) box and list.</summary>
    Private Sub StyleCombo(cb As ComboBox)
        cb.FlatStyle = FlatStyle.Flat
        cb.BackColor = Raised
        cb.ForeColor = TextColor
        If cb.DropDownStyle = ComboBoxStyle.DropDownList AndAlso cb.DrawMode = DrawMode.Normal Then
            cb.DrawMode = DrawMode.OwnerDrawFixed
            AddHandler cb.DrawItem, AddressOf DrawComboItem
        End If
        DarkScrollbars(cb, "DarkMode_CFD")          ' dark arrow button and list scrollbar
    End Sub

    Private Sub DrawComboItem(sender As Object, e As DrawItemEventArgs)
        Dim cb = DirectCast(sender, ComboBox)
        Dim highlighted = (e.State And DrawItemState.Selected) <> 0 AndAlso (e.State And DrawItemState.ComboBoxEdit) = 0
        Using bg As New SolidBrush(If(highlighted, AccentDark, Raised))
            e.Graphics.FillRectangle(bg, e.Bounds)
        End Using
        If e.Index >= 0 Then
            TextRenderer.DrawText(e.Graphics, cb.GetItemText(cb.Items(e.Index)), cb.Font, e.Bounds,
                                  If(cb.Enabled, TextColor, DisabledText),
                                  TextFormatFlags.VerticalCenter Or TextFormatFlags.Left Or TextFormatFlags.NoPrefix Or
                                  TextFormatFlags.EndEllipsis)
        End If
    End Sub

    ''' <summary>Burnt-orange progress bar instead of Windows green.</summary>
    Private Sub StyleProgress(pb As ProgressBar)
        Dim apply = Sub()
                        Try
                            SetWindowTheme(pb.Handle, "", "")      ' classic drawing, so the colors below apply
                        Catch ex As Exception When TypeOf ex Is DllNotFoundException OrElse TypeOf ex Is EntryPointNotFoundException
                        End Try
                        pb.ForeColor = Accent
                        pb.BackColor = Raised
                    End Sub
        If pb.IsHandleCreated Then apply() Else AddHandler pb.HandleCreated, Sub() apply()
    End Sub

    ' ---- dark title bar and scrollbars (Windows 10 1809+ / 11; ignored elsewhere)

    <DllImport("dwmapi.dll")>
    Private Function DwmSetWindowAttribute(hwnd As IntPtr, attribute As Integer, ByRef value As Integer, size As Integer) As Integer
    End Function

    <DllImport("uxtheme.dll", CharSet:=CharSet.Unicode)>
    Private Function SetWindowTheme(hwnd As IntPtr, appName As String, idList As String) As Integer
    End Function

    Private Sub DarkTitleBar(form As Form)
        Try
            Dim one = 1
            DwmSetWindowAttribute(form.Handle, 20, one, 4)                     ' DWMWA_USE_IMMERSIVE_DARK_MODE
            Dim caption As Integer = CInt(Surface.R) Or (CInt(Surface.G) << 8) Or (CInt(Surface.B) << 16)    ' COLORREF
            DwmSetWindowAttribute(form.Handle, 35, caption, 4)                 ' DWMWA_CAPTION_COLOR (Windows 11)
        Catch ex As Exception When TypeOf ex Is DllNotFoundException OrElse TypeOf ex Is EntryPointNotFoundException
        End Try
    End Sub

    Private Sub DarkScrollbars(c As Control, Optional themeName As String = "DarkMode_Explorer")
        Dim apply = Sub()
                        Try
                            SetWindowTheme(c.Handle, themeName, Nothing)
                        Catch ex As Exception When TypeOf ex Is DllNotFoundException OrElse TypeOf ex Is EntryPointNotFoundException
                        End Try
                    End Sub
        If c.IsHandleCreated Then apply() Else AddHandler c.HandleCreated, Sub() apply()
    End Sub

End Module

''' <summary>Group box with a thin border and an orange title.</summary>
Public Class DarkGroupBox
    Inherits GroupBox

    Public Sub New()
        SetStyle(ControlStyles.UserPaint Or ControlStyles.AllPaintingInWmPaint Or ControlStyles.OptimizedDoubleBuffer Or
                 ControlStyles.ResizeRedraw, True)
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(BackColor)
        Dim titleFont As New Font(Font.FontFamily, Font.Size + 0.5F, FontStyle.Bold)
        Dim titleSize = TextRenderer.MeasureText(g, Text, titleFont)
        Dim top = titleSize.Height \ 2
        Using pen As New Pen(Theme.Border)
            g.DrawRectangle(pen, 0, top, Width - 1, Height - top - 1)
        End Using
        Using bg As New SolidBrush(BackColor)
            g.FillRectangle(bg, 8, 0, titleSize.Width + 2, titleSize.Height)
        End Using
        TextRenderer.DrawText(g, Text, titleFont, New Point(9, 0), Theme.AccentLight)
        titleFont.Dispose()
    End Sub
End Class

''' <summary>Dark toolbar / status bar / menu drawing.</summary>
Friend Class DarkRenderer
    Inherits ToolStripProfessionalRenderer

    Public Sub New()
        MyBase.New(New DarkColorTable())
        RoundedEdges = False
    End Sub

    Protected Overrides Sub OnRenderItemText(e As ToolStripItemTextRenderEventArgs)
        If Not e.Item.Enabled Then
            e.TextColor = Theme.DisabledText
        ElseIf TypeOf e.Item Is ToolStripButton AndAlso DirectCast(e.Item, ToolStripButton).Checked Then
            e.TextColor = Color.White
        End If
        MyBase.OnRenderItemText(e)
    End Sub

    Protected Overrides Sub OnRenderToolStripBorder(e As ToolStripRenderEventArgs)
        ' no light outline around toolbars
    End Sub
End Class

Friend Class DarkColorTable
    Inherits ProfessionalColorTable

    Public Overrides ReadOnly Property ToolStripGradientBegin As Color = Theme.Surface
    Public Overrides ReadOnly Property ToolStripGradientMiddle As Color = Theme.Surface
    Public Overrides ReadOnly Property ToolStripGradientEnd As Color = Theme.Surface
    Public Overrides ReadOnly Property ToolStripBorder As Color = Theme.Surface
    Public Overrides ReadOnly Property ToolStripDropDownBackground As Color = Theme.Surface
    Public Overrides ReadOnly Property StatusStripGradientBegin As Color = Theme.Surface
    Public Overrides ReadOnly Property StatusStripGradientEnd As Color = Theme.Surface
    Public Overrides ReadOnly Property SeparatorDark As Color = Theme.Border
    Public Overrides ReadOnly Property SeparatorLight As Color = Theme.Surface
    Public Overrides ReadOnly Property ButtonSelectedHighlight As Color = Theme.Hover
    Public Overrides ReadOnly Property ButtonSelectedGradientBegin As Color = Theme.Hover
    Public Overrides ReadOnly Property ButtonSelectedGradientMiddle As Color = Theme.Hover
    Public Overrides ReadOnly Property ButtonSelectedGradientEnd As Color = Theme.Hover
    Public Overrides ReadOnly Property ButtonSelectedBorder As Color = Theme.Accent
    Public Overrides ReadOnly Property ButtonPressedGradientBegin As Color = Theme.AccentDark
    Public Overrides ReadOnly Property ButtonPressedGradientMiddle As Color = Theme.AccentDark
    Public Overrides ReadOnly Property ButtonPressedGradientEnd As Color = Theme.AccentDark
    Public Overrides ReadOnly Property ButtonPressedBorder As Color = Theme.Accent
    Public Overrides ReadOnly Property ButtonCheckedGradientBegin As Color = Theme.Accent
    Public Overrides ReadOnly Property ButtonCheckedGradientMiddle As Color = Theme.Accent
    Public Overrides ReadOnly Property ButtonCheckedGradientEnd As Color = Theme.Accent
    Public Overrides ReadOnly Property ButtonCheckedHighlight As Color = Theme.Accent
    Public Overrides ReadOnly Property ButtonCheckedHighlightBorder As Color = Theme.AccentLight
    Public Overrides ReadOnly Property CheckBackground As Color = Theme.Accent
    Public Overrides ReadOnly Property CheckSelectedBackground As Color = Theme.AccentLight
    Public Overrides ReadOnly Property CheckPressedBackground As Color = Theme.AccentDark
    Public Overrides ReadOnly Property MenuBorder As Color = Theme.Border
    Public Overrides ReadOnly Property MenuItemBorder As Color = Theme.Accent
    Public Overrides ReadOnly Property MenuItemSelected As Color = Theme.Hover
    Public Overrides ReadOnly Property MenuItemSelectedGradientBegin As Color = Theme.Hover
    Public Overrides ReadOnly Property MenuItemSelectedGradientEnd As Color = Theme.Hover
    Public Overrides ReadOnly Property MenuItemPressedGradientBegin As Color = Theme.AccentDark
    Public Overrides ReadOnly Property MenuItemPressedGradientMiddle As Color = Theme.AccentDark
    Public Overrides ReadOnly Property MenuItemPressedGradientEnd As Color = Theme.AccentDark
    Public Overrides ReadOnly Property ImageMarginGradientBegin As Color = Theme.Surface
    Public Overrides ReadOnly Property ImageMarginGradientMiddle As Color = Theme.Surface
    Public Overrides ReadOnly Property ImageMarginGradientEnd As Color = Theme.Surface
    Public Overrides ReadOnly Property GripDark As Color = Theme.Border
    Public Overrides ReadOnly Property GripLight As Color = Theme.Surface
End Class
