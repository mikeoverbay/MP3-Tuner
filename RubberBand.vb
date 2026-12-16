' Bridge to the Rubber Band Library (native\bin\x86|x64\rubberband.dll, built by native\build_rubberband.bat).
' Rubber Band is an FFT phase-vocoder pitch shifter / time stretcher by Particular Programs Ltd (GPL).
' The right DLL for 32- or 64-bit is picked at run time.

Imports System.Runtime.InteropServices

Friend Module RubberBandNative

    Public Const ProcessOffline = &H0
    Public Const TransientsMixed = &H100
    Public Const FormantPreserved = &H1000000
    Public Const ChannelsTogether = &H10000000
    Public Const EngineFiner = &H20000000

    Private registered As Boolean

    ''' <summary>Load native\x86\rubberband.dll or native\x64\rubberband.dll to match this process.</summary>
    Public Sub RegisterResolver()
        If registered Then Return
        registered = True
        NativeLibrary.SetDllImportResolver(GetType(RubberBandNative).Assembly,
            Function(name, asm, searchPath)
                If name <> "rubberband" Then Return IntPtr.Zero
                Dim arch = If(Environment.Is64BitProcess, "x64", "x86")
                Return NativeLibrary.Load(IO.Path.Combine(AppContext.BaseDirectory, "native", arch, "rubberband.dll"))
            End Function)
    End Sub

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Function rubberband_new(sampleRate As UInteger, channels As UInteger, options As Integer,
                                   timeRatio As Double, pitchScale As Double) As IntPtr
    End Function

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Sub rubberband_delete(state As IntPtr)
    End Sub

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Function rubberband_get_engine_version(state As IntPtr) As Integer
    End Function

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Sub rubberband_set_expected_input_duration(state As IntPtr, samples As UInteger)
    End Sub

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Sub rubberband_set_max_process_size(state As IntPtr, samples As UInteger)
    End Sub

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Sub rubberband_study(state As IntPtr, input As IntPtr(), samples As UInteger, final As Integer)
    End Sub

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Sub rubberband_process(state As IntPtr, input As IntPtr(), samples As UInteger, final As Integer)
    End Sub

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Function rubberband_available(state As IntPtr) As Integer
    End Function

    <DllImport("rubberband", CallingConvention:=CallingConvention.Cdecl)>
    Public Function rubberband_retrieve(state As IntPtr, output As IntPtr(), samples As UInteger) As UInteger
    End Function

End Module

''' <summary>One Rubber Band stretcher with its own unmanaged per-channel buffers.</summary>
Friend Class RubberBandStretcher
    Implements IDisposable

    Public ReadOnly Channels As Integer
    Public ReadOnly MaxFrames As Integer
    Private state As IntPtr
    Private ReadOnly inPtrs As IntPtr()
    Private ReadOnly outPtrs As IntPtr()

    Public Sub New(sampleRate As Integer, channels As Integer, options As Integer, pitchScale As Double,
                   maxFrames As Integer)
        Me.Channels = channels
        Me.MaxFrames = maxFrames
        state = rubberband_new(CUInt(sampleRate), CUInt(channels), options, 1.0, pitchScale)
        If state = IntPtr.Zero Then Throw New InvalidOperationException("Rubber Band could not be started.")
        ' Offline mode: the study pass measures the exact length, so no expected duration is set.
        rubberband_set_max_process_size(state, CUInt(maxFrames))
        ReDim inPtrs(channels - 1)
        ReDim outPtrs(channels - 1)
        For c = 0 To channels - 1
            inPtrs(c) = Marshal.AllocHGlobal(maxFrames * 4)
            outPtrs(c) = Marshal.AllocHGlobal(maxFrames * 4)
        Next
    End Sub

    Public ReadOnly Property EngineVersion As Integer
        Get
            Return rubberband_get_engine_version(state)
        End Get
    End Property

    Public Sub Study(planes As Single()(), frames As Integer, final As Boolean)
        CopyIn(planes, frames)
        rubberband_study(state, inPtrs, CUInt(frames), If(final, 1, 0))
    End Sub

    Public Sub Process(planes As Single()(), frames As Integer, final As Boolean)
        CopyIn(planes, frames)
        rubberband_process(state, inPtrs, CUInt(frames), If(final, 1, 0))
    End Sub

    ''' <summary>Frames ready to retrieve; -1 when everything has been delivered.</summary>
    Public Function Available() As Integer
        Return rubberband_available(state)
    End Function

    Public Function Retrieve(planes As Single()(), frames As Integer) As Integer
        Dim n = CInt(rubberband_retrieve(state, outPtrs, CUInt(Math.Min(frames, MaxFrames))))
        For c = 0 To Channels - 1
            Marshal.Copy(outPtrs(c), planes(c), 0, n)
        Next
        Return n
    End Function

    Private Sub CopyIn(planes As Single()(), frames As Integer)
        If frames > MaxFrames Then Throw New ArgumentOutOfRangeException(NameOf(frames))
        For c = 0 To Channels - 1
            If frames > 0 Then Marshal.Copy(planes(c), 0, inPtrs(c), frames)
        Next
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        If state <> IntPtr.Zero Then
            rubberband_delete(state)
            state = IntPtr.Zero
        End If
        For c = 0 To Channels - 1
            If inPtrs(c) <> IntPtr.Zero Then Marshal.FreeHGlobal(inPtrs(c)) : inPtrs(c) = IntPtr.Zero
            If outPtrs(c) <> IntPtr.Zero Then Marshal.FreeHGlobal(outPtrs(c)) : outPtrs(c) = IntPtr.Zero
        Next
        GC.SuppressFinalize(Me)
    End Sub

    Protected Overrides Sub Finalize()
        Dispose()
    End Sub

End Class
