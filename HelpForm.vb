' Help window (F1 or the Help button): shows assets\help.html, which is built into the exe.

Public Class HelpForm
    Inherits Form

    Private ReadOnly browser As New WebBrowser With {.Dock = DockStyle.Fill, .AllowWebBrowserDrop = False,
                                                     .IsWebBrowserContextMenuEnabled = False,
                                                     .WebBrowserShortcutsEnabled = True, .ScriptErrorsSuppressed = True}

    Public Sub New()
        Text = "mp3_tuner — Help"
        Icon = Theme.AppIcon()
        Size = New Size(720, 760)
        MinimumSize = New Size(480, 400)
        StartPosition = FormStartPosition.CenterParent
        ShowInTaskbar = False
        KeyPreview = True
        Controls.Add(browser)
        Theme.Apply(Me)

        Using s = GetType(HelpForm).Assembly.GetManifestResourceStream("help.html")
            Using r As New IO.StreamReader(s)
                browser.DocumentText = r.ReadToEnd()
            End Using
        End Using
        ' Links open in the normal web browser, not in this window.
        AddHandler browser.Navigating,
            Sub(sender, e)
                If e.Url.Scheme = Uri.UriSchemeHttp OrElse e.Url.Scheme = Uri.UriSchemeHttps Then
                    e.Cancel = True
                    Process.Start(New ProcessStartInfo(e.Url.AbsoluteUri) With {.UseShellExecute = True})
                End If
            End Sub
    End Sub

    Protected Overrides Function ProcessCmdKey(ByRef msg As Message, keyData As Keys) As Boolean
        If keyData = Keys.Escape OrElse keyData = Keys.F1 Then
            Hide()
            Return True
        End If
        Return MyBase.ProcessCmdKey(msg, keyData)
    End Function

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If e.CloseReason = CloseReason.UserClosing Then
            e.Cancel = True      ' keep it ready (and where the user put it) for next time
            Hide()
            Return
        End If
        MyBase.OnFormClosing(e)
    End Sub

End Class
