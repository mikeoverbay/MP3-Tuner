' User settings saved with the "Save settings" button and loaded at start-up.
' Stored as JSON in %APPDATA%\mp3_tuner\settings.json.
' Fine tune is deliberately NOT saved: it resets to 0 whenever songs are loaded.

Imports System.IO
Imports System.Text.Json

Public Class UserSettings
    Public Property Semitones As Integer
    Public Property Mode As String = "PitchOnly"
    Public Property PreserveFormants As Boolean
    Public Property SongKey As String = ""
    Public Property Autoplay As Boolean = True
    Public Property OutputDeviceId As String = ""      ' "" = Windows default
    Public Property EqEnabled As Boolean = True
    Public Property EqApplyWhenProcessing As Boolean
    Public Property EqGains As Double() = New Double(15) {}
    Public Property ClipSeconds As Integer = 20
    Public Property LoopAB As Boolean = True
    Public Property UseTunedFolder As Boolean = True     ' True = "Tuned" subfolder beside each song; False = OutputFolder
    Public Property OutputFolder As String = ""
    Public Property LastFolder As String = ""
    Public Property WindowX As Integer = -1
    Public Property WindowY As Integer = -1
    Public Property WindowWidth As Integer = 1250
    Public Property WindowHeight As Integer = 860
    Public Property Maximized As Boolean
    Public Property ListWidth As Integer = 640
    Public Property VisualizerHeight As Integer = 300

    Public Shared ReadOnly Property FilePath As String =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mp3_tuner", "settings.json")

    Public Shared Function Load() As UserSettings
        Try
            If File.Exists(FilePath) Then
                Dim s = JsonSerializer.Deserialize(Of UserSettings)(File.ReadAllText(FilePath))
                If s IsNot Nothing Then
                    If s.EqGains Is Nothing OrElse s.EqGains.Length <> 16 Then s.EqGains = New Double(15) {}
                    Return s
                End If
            End If
        Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is JsonException OrElse TypeOf ex Is UnauthorizedAccessException
            ' unreadable settings file: fall back to defaults
        End Try
        Return New UserSettings()
    End Function

    Public Sub Save()
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath))
        File.WriteAllText(FilePath, JsonSerializer.Serialize(Me, New JsonSerializerOptions With {.WriteIndented = True}))
    End Sub
End Class
