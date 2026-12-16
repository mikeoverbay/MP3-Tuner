' 16-band graphic equalizer: the settings and the audio effect (used for playback and, optionally, processing).

Imports NAudio.Dsp
Imports NAudio.Wave

Public Class EqualizerSettings

    ''' <summary>16 bands, 2/3 octave apart (ISO nominal centres).</summary>
    Public Shared ReadOnly Frequencies As Double() =
        {20, 31.5, 50, 80, 125, 200, 315, 500, 800, 1250, 2000, 3150, 5000, 8000, 12500, 20000}
    Public Const Q As Double = 2.15         ' bandwidth of 2/3 octave
    Public Const MaxGainDb As Double = 12

    Public Shared ReadOnly Presets As New Dictionary(Of String, Double()) From {
        {"Flat", {0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}},
        {"Bass boost", {6, 6, 5, 4, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}},
        {"Vocal presence", {-2, -2, -1, 0, 0, 0, 1, 2, 3, 4, 4, 3, 2, 0, 0, 0}},
        {"Reduce vocals", {0, 0, 0, 0, 0, -2, -5, -7, -8, -8, -7, -5, -2, 0, 0, 0}},
        {"Treble boost", {0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 6}}}

    Private ReadOnly _gains(15) As Double
    Private _enabled As Boolean = True
    Private _version As Integer

    ''' <summary>Raised on the UI thread whenever a setting changes.</summary>
    Public Event Changed As EventHandler

    ''' <summary>Bake the EQ into processed files as well as playback.</summary>
    Public Property ApplyWhenProcessing As Boolean

    Public ReadOnly Property Version As Integer
        Get
            Return Threading.Volatile.Read(_version)
        End Get
    End Property

    Public Property Enabled As Boolean
        Get
            Return _enabled
        End Get
        Set(value As Boolean)
            _enabled = value
            Bump()
        End Set
    End Property

    Public Function Gain(band As Integer) As Double
        Return _gains(band)
    End Function

    Public Sub SetGain(band As Integer, db As Double)
        _gains(band) = Math.Clamp(db, -MaxGainDb, MaxGainDb)
        Bump()
    End Sub

    Public Sub LoadPreset(values As Double())
        For i = 0 To 15
            _gains(i) = values(i)
        Next
        Bump()
    End Sub

    ''' <summary>A frozen copy, so a batch run isn't affected by EQ changes made while it runs.</summary>
    Public Function Snapshot() As EqualizerSettings
        Dim c As New EqualizerSettings With {.ApplyWhenProcessing = ApplyWhenProcessing}
        c._enabled = _enabled
        Array.Copy(_gains, c._gains, 16)
        Return c
    End Function

    Public Function IsActive() As Boolean
        Return _enabled AndAlso _gains.Any(Function(g) g <> 0)
    End Function

    ''' <summary>Pull the overall level down by the biggest boost so boosted bands don't clip.</summary>
    Public Function HeadroomDb() As Double
        Return Math.Max(0, _gains.Max())
    End Function

    Private Sub Bump()
        Threading.Interlocked.Increment(_version)
        RaiseEvent Changed(Me, EventArgs.Empty)
    End Sub

End Class

''' <summary>Live EQ for playback: one peaking filter per band per channel.</summary>
Public Class EqualizerSampleProvider
    Implements ISampleProvider

    Private ReadOnly source As ISampleProvider
    Private ReadOnly settings As EqualizerSettings
    Private ReadOnly filters As BiQuadFilter(,)
    Private ReadOnly activeBands As New List(Of Integer)
    Private builtVersion As Integer = -1
    Private enabled As Boolean
    Private level As Single = 1

    Public Sub New(source As ISampleProvider, settings As EqualizerSettings)
        Me.source = source
        Me.settings = settings
        Dim sr = source.WaveFormat.SampleRate
        ReDim filters(source.WaveFormat.Channels - 1, 15)
        For ch = 0 To source.WaveFormat.Channels - 1
            For b = 0 To 15
                filters(ch, b) = BiQuadFilter.PeakingEQ(sr, CSng(Math.Min(EqualizerSettings.Frequencies(b), sr * 0.45)),
                                                        CSng(EqualizerSettings.Q), 0)
            Next
        Next
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return source.WaveFormat
        End Get
    End Property

    Private Sub Refresh()
        builtVersion = settings.Version
        enabled = settings.IsActive()
        level = CSng(Math.Pow(10, -settings.HeadroomDb() / 20))
        activeBands.Clear()
        Dim sr = source.WaveFormat.SampleRate
        For b = 0 To 15
            Dim f = EqualizerSettings.Frequencies(b)
            If settings.Gain(b) <> 0 AndAlso f < sr * 0.45 Then activeBands.Add(b)
            For ch = 0 To source.WaveFormat.Channels - 1
                filters(ch, b).SetPeakingEq(sr, CSng(Math.Min(f, sr * 0.45)), CSng(EqualizerSettings.Q), CSng(settings.Gain(b)))
            Next
        Next
    End Sub

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        Dim n = source.Read(buffer, offset, count)
        If settings.Version <> builtVersion Then Refresh()
        If Not enabled Then Return n
        Dim channels = source.WaveFormat.Channels
        For i = 0 To n - 1
            Dim ch = i Mod channels
            Dim s = buffer(offset + i)
            For Each b In activeBands
                s = filters(ch, b).Transform(s)
            Next
            buffer(offset + i) = s * level
        Next
        Return n
    End Function

End Class
