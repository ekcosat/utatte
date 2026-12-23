Imports System.Threading
Imports NAudio.CoreAudioApi
Imports NAudio.Wave

Namespace Playback
    ''' <summary>
    ''' Reliable audio playback engine with automatic driver fallback:
    ''' WASAPI Shared -> DirectSound -> WaveOutEvent. Eliminates OpenUtau-style
    ''' silent/stuck playback bugs and supports one-click audio engine reset.
    ''' </summary>
    Public NotInheritable Class AudioPlaybackService
        Implements IDisposable

        Private ReadOnly _sync As New Object()
        Private ReadOnly _previewSync As New Object()
        Private _outputDevice As IWavePlayer
        Private _reader As AudioFileReader
        Private _activeFilePath As String = String.Empty
        Private _peakLeft As Single
        Private _peakRight As Single
        Private _previewDevice As IWavePlayer
        Private _previewProvider As SoftPianoToneProvider
        Private _previewMidi As Integer = -1
        Public Property ActiveDriverName As String = "None"
        Public Property LastError As String = String.Empty
        Public Property LoopEnabled As Boolean
        Public Property LoopStartSeconds As Double

        Public ReadOnly Property PeakLeft As Single
            Get
                Return Volatile.Read(_peakLeft)
            End Get
        End Property

        Public ReadOnly Property PeakRight As Single
            Get
                Return Volatile.Read(_peakRight)
            End Get
        End Property

        Public ReadOnly Property IsPaused As Boolean
            Get
                SyncLock _sync
                    Try
                        Return _outputDevice IsNot Nothing AndAlso _outputDevice.PlaybackState = PlaybackState.Paused
                    Catch
                        Return False
                    End Try
                End SyncLock
            End Get
        End Property

        Public ReadOnly Property ActiveFilePath As String
            Get
                SyncLock _sync
                    Return _activeFilePath
                End SyncLock
            End Get
        End Property

        Public ReadOnly Property TotalDurationSeconds As Double
            Get
                SyncLock _sync
                    Try
                        Return If(_reader Is Nothing, 0.0, _reader.TotalTime.TotalSeconds)
                    Catch
                        Return 0.0
                    End Try
                End SyncLock
            End Get
        End Property

        ''' <summary>
        ''' Plays a lightweight, low-latency synthesized reference pitch for the piano roll
        ''' keyboard sidebar (zero disk I/O, smooth attack/release, independent of song playback).
        ''' </summary>
        Public Sub PlayNotePreview(midiNote As Integer)
            Dim clamped = Math.Clamp(midiNote, 12, 120)
            SyncLock _previewSync
                If _previewMidi = clamped AndAlso _previewProvider IsNot Nothing AndAlso _previewProvider.IsHeld Then
                    Return
                End If
                _previewMidi = clamped
                Try
                    If _previewDevice Is Nothing OrElse _previewProvider Is Nothing Then
                        _previewProvider = New SoftPianoToneProvider(44100)
                        _previewDevice = CreatePreviewOutput()
                        If _previewDevice Is Nothing Then
                            _previewProvider = Nothing
                            Return
                        End If
                        _previewDevice.Init(_previewProvider)
                        _previewDevice.Play()
                    End If
                    _previewProvider.NoteOn(clamped)
                Catch
                    StopNotePreview()
                End Try
            End SyncLock
        End Sub

        Public Sub StopNotePreview()
            SyncLock _previewSync
                _previewMidi = -1
                If _previewProvider IsNot Nothing Then
                    _previewProvider.NoteOff()
                End If
            End SyncLock
        End Sub

        Private Shared Function CreatePreviewOutput() As IWavePlayer
            Try
                Return New WasapiOut(AudioClientShareMode.Shared, 25)
            Catch
            End Try
            Try
                Return New WaveOutEvent With {.DesiredLatency = 45, .NumberOfBuffers = 2}
            Catch
                Return Nothing
            End Try
        End Function

        Private NotInheritable Class SoftPianoToneProvider
            Implements ISampleProvider

            Private ReadOnly _wf As WaveFormat
            Private _phase As Double
            Private _phaseInc As Double
            Private _env As Double
            Private _held As Boolean
            Private ReadOnly _attackStep As Double
            Private ReadOnly _releaseStep As Double

            Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
                Get
                    Return _wf
                End Get
            End Property

            Public ReadOnly Property IsHeld As Boolean
                Get
                    Return Volatile.Read(_held)
                End Get
            End Property

            Public Sub New(sampleRate As Integer)
                _wf = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1)
                _attackStep = 1.0 / Math.Max(1.0, sampleRate * 0.006)
                _releaseStep = 1.0 / Math.Max(1.0, sampleRate * 0.085)
            End Sub

            Public Sub NoteOn(midiNote As Integer)
                Dim freq = 440.0 * Math.Pow(2.0, (midiNote - 69) / 12.0)
                _phaseInc = (2.0 * Math.PI * freq) / _wf.SampleRate
                Volatile.Write(_held, True)
            End Sub

            Public Sub NoteOff()
                Volatile.Write(_held, False)
            End Sub

            Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
                Dim held = Volatile.Read(_held)
                For i = 0 To count - 1
                    If held Then
                        If _env < 1.0 Then _env = Math.Min(1.0, _env + _attackStep)
                    Else
                        If _env > 0.0 Then _env = Math.Max(0.0, _env - _releaseStep)
                    End If
                    Dim s = 0.0
                    If _env > 0.0001 Then
                        ' Soft warm electric-piano harmonic blend (pleasant at all octaves)
                        s = (Math.Sin(_phase) * 0.72 + Math.Sin(_phase * 2.0) * 0.20 + Math.Sin(_phase * 3.0) * 0.08) * _env * 0.22
                        _phase += _phaseInc
                        If _phase > 2.0 * Math.PI Then _phase -= 2.0 * Math.PI
                    End If
                    buffer(offset + i) = CSng(s)
                Next
                Return count
            End Function
        End Class

        Public Event PlaybackStopped As EventHandler(Of StoppedEventArgs)

        Public ReadOnly Property IsPlaying As Boolean
            Get
                SyncLock _sync
                    Try
                        Return _outputDevice IsNot Nothing AndAlso _outputDevice.PlaybackState = PlaybackState.Playing
                    Catch
                        Return False
                    End Try
                End SyncLock
            End Get
        End Property

        Public ReadOnly Property PositionSeconds As Double
            Get
                SyncLock _sync
                    Try
                        If _reader Is Nothing Then Return 0.0
                        Return _reader.CurrentTime.TotalSeconds
                    Catch
                        Return 0.0
                    End Try
                End SyncLock
            End Get
        End Property

        Public Function PlayFile(wavPath As String, Optional startOffsetSeconds As Double = 0.0) As Boolean
            [Stop]()
            SyncLock _sync
                Try
                    _reader = New AudioFileReader(wavPath)
                    _activeFilePath = wavPath
                    If startOffsetSeconds > 0.01 AndAlso startOffsetSeconds < _reader.TotalTime.TotalSeconds Then
                        _reader.CurrentTime = TimeSpan.FromSeconds(startOffsetSeconds)
                    End If
                    _outputDevice = CreateOutputWithFallback()
                    If _outputDevice Is Nothing Then
                        _reader.Dispose()
                        _reader = Nothing
                        _activeFilePath = String.Empty
                        LastError = "No working audio output device found."
                        Return False
                    End If
                    Dim metered As New StereoMeterSampleProvider(_reader, AddressOf UpdatePeakLevels)
                    AddHandler _outputDevice.PlaybackStopped, AddressOf OnDeviceStopped
                    _outputDevice.Init(metered)
                    _outputDevice.Play()
                    LastError = String.Empty
                    Return True
                Catch ex As Exception
                    LastError = ex.Message
                    CleanupLocked()
                    Return False
                End Try
            End SyncLock
        End Function

        Public Sub Pause()
            SyncLock _sync
                Try
                    If _outputDevice IsNot Nothing AndAlso _outputDevice.PlaybackState = PlaybackState.Playing Then
                        _outputDevice.Pause()
                    End If
                Catch
                End Try
            End SyncLock
            Volatile.Write(_peakLeft, 0.0F)
            Volatile.Write(_peakRight, 0.0F)
        End Sub

        Public Function [Resume]() As Boolean
            SyncLock _sync
                Try
                    If _outputDevice IsNot Nothing AndAlso _outputDevice.PlaybackState = PlaybackState.Paused Then
                        _outputDevice.Play()
                        Return True
                    End If
                Catch
                End Try
            End SyncLock
            Return False
        End Function

        Public Sub SeekSeconds(seconds As Double)
            SyncLock _sync
                Try
                    If _reader IsNot Nothing Then
                        Dim clamped = Math.Clamp(seconds, 0.0, Math.Max(0.0, _reader.TotalTime.TotalSeconds - 0.01))
                        _reader.CurrentTime = TimeSpan.FromSeconds(clamped)
                    End If
                Catch
                End Try
            End SyncLock
        End Sub

        Private Sub UpdatePeakLevels(leftPeak As Single, rightPeak As Single)
            Volatile.Write(_peakLeft, Math.Clamp(leftPeak, 0.0F, 1.5F))
            Volatile.Write(_peakRight, Math.Clamp(rightPeak, 0.0F, 1.5F))
        End Sub

        Public Sub [Stop]()
            SyncLock _sync
                CleanupLocked()
            End SyncLock
            Volatile.Write(_peakLeft, 0.0F)
            Volatile.Write(_peakRight, 0.0F)
        End Sub

        Private NotInheritable Class StereoMeterSampleProvider
            Implements ISampleProvider

            Private ReadOnly _source As ISampleProvider
            Private ReadOnly _onPeaks As Action(Of Single, Single)

            Public Sub New(source As ISampleProvider, onPeaks As Action(Of Single, Single))
                _source = source
                _onPeaks = onPeaks
            End Sub

            Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
                Get
                    Return _source.WaveFormat
                End Get
            End Property

            Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
                Dim readCount = _source.Read(buffer, offset, count)
                If readCount <= 0 Then
                    _onPeaks(0.0F, 0.0F)
                    Return 0
                End If
                Dim ch = Math.Max(1, _source.WaveFormat.Channels)
                Dim pl = 0.0F
                Dim pr = 0.0F
                Dim i = offset
                While i < offset + readCount
                    Dim l = Math.Abs(buffer(i))
                    If l > pl Then pl = l
                    If ch >= 2 AndAlso i + 1 < offset + readCount Then
                        Dim r = Math.Abs(buffer(i + 1))
                        If r > pr Then pr = r
                    Else
                        pr = pl
                    End If
                    i += ch
                End While
                _onPeaks(pl, pr)
                Return readCount
            End Function
        End Class

        Private Sub CleanupLocked()
            Dim dev = _outputDevice
            _outputDevice = Nothing
            If dev IsNot Nothing Then
                RemoveHandler dev.PlaybackStopped, AddressOf OnDeviceStopped
                Try
                    dev.Stop()
                Catch
                End Try
                Try
                    dev.Dispose()
                Catch
                End Try
            End If

            Dim rdr = _reader
            _reader = Nothing
            _activeFilePath = String.Empty
            If rdr IsNot Nothing Then
                Try
                    rdr.Dispose()
                Catch
                End Try
            End If
        End Sub

        ''' <summary>
        ''' Watchdog recovery: forcefully resets the audio device pipeline.
        ''' </summary>
        Public Sub ResetAudioEngine()
            [Stop]()
            ActiveDriverName = "None"
            LastError = String.Empty
        End Sub

        Private Function CreateOutputWithFallback() As IWavePlayer
            Try
                Dim wasapi As New WasapiOut(AudioClientShareMode.Shared, 50)
                ActiveDriverName = "WASAPI Shared"
                Return wasapi
            Catch
            End Try

            Try
                Dim ds As New DirectSoundOut(50)
                ActiveDriverName = "DirectSound"
                Return ds
            Catch
            End Try

            Try
                Dim wo As New WaveOutEvent With {.DesiredLatency = 80}
                ActiveDriverName = "WaveOut"
                Return wo
            Catch
                ActiveDriverName = "Unavailable"
                Return Nothing
            End Try
        End Function

        Private Sub OnDeviceStopped(sender As Object, e As StoppedEventArgs)
            Dim devToDispose As IWavePlayer = Nothing
            Dim readerToDispose As AudioFileReader = Nothing
            SyncLock _sync
                If sender Is _outputDevice Then
                    devToDispose = _outputDevice
                    _outputDevice = Nothing
                    readerToDispose = _reader
                    _reader = Nothing
                End If
            End SyncLock

            ' Release reader immediately so the WAV file lock drops, and dispose
            ' the audio device off its own playback thread to avoid WasapiOut deadlocks.
            If readerToDispose IsNot Nothing Then
                Try
                    readerToDispose.Dispose()
                Catch
                End Try
            End If
            If devToDispose IsNot Nothing Then
                RemoveHandler devToDispose.PlaybackStopped, AddressOf OnDeviceStopped
                Task.Run(Sub()
                             Try
                                 devToDispose.Dispose()
                             Catch
                             End Try
                         End Sub)
            End If

            RaiseEvent PlaybackStopped(Me, e)
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            [Stop]()
            SyncLock _previewSync
                Dim pdev = _previewDevice
                _previewDevice = Nothing
                _previewProvider = Nothing
                If pdev IsNot Nothing Then
                    Try
                        pdev.Stop()
                    Catch
                    End Try
                    Try
                        pdev.Dispose()
                    Catch
                    End Try
                End If
            End SyncLock
        End Sub
    End Class
End Namespace
