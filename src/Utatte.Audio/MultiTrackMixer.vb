Imports System.IO
Imports NAudio.Wave
Imports NAudio.Wave.SampleProviders
Imports Utatte.Core.Mixing
Imports Utatte.Core.Models

Namespace Mixing
    Public NotInheritable Class MixStemInput
        Public Property FilePath As String = String.Empty
        Public Property StartOffsetSeconds As Double
        Public Property TrimStartSeconds As Double
        Public Property TakeDurationSeconds As Double ' <= 0 means play to end of file
        Public Property FadeInMs As Double
        Public Property FadeOutMs As Double
        Public Property FadeInCurve As FadeCurveType = FadeCurveType.SCurve
        Public Property FadeInTension As Double = 0.0
        Public Property FadeOutCurve As FadeCurveType = FadeCurveType.Logarithmic
        Public Property FadeOutTension As Double = 0.0
        Public Property GainDb As Double
        Public Property Pan As Double ' -1.0 Left .. 0.0 Center .. +1.0 Right
        Public Property Reverse As Boolean = False
        Public Property InvertPhase As Boolean = False
        Public Property IsVocalBus As Boolean = True
        Public Property FxSlotIndex As Integer = -1
        Public Property DuckEnvelopeDb As Single()
        Public Property DuckHopMs As Double = SidechainDuckingService.DefaultHopMs
        Public Property VolumeCurve As IReadOnlyList(Of CurvePoint)
        Public Property PanCurve As IReadOnlyList(Of CurvePoint)
    End Class

    ''' <summary>
    ''' Stereo multi-track master mixer built on NAudio. Combines rendered vocal tracks
    ''' and non-destructively cut/trimmed instrumental audio clips with per-track gain, pan,
    ''' bus volumes (Master / Vocal / Audio), fades, and essential FX slot routing.
    ''' </summary>
    Public NotInheritable Class MultiTrackMixer
        Private Const TargetSampleRate As Integer = 44100

        Public Shared Function MixToStereoWav(stems As IReadOnlyList(Of MixStemInput),
                                              outputWavPath As String,
                                              Optional globalVolume As Double = 1.0,
                                              Optional vocalVolume As Double = 1.0,
                                              Optional audioVolume As Double = 1.0,
                                              Optional fxSlots As IReadOnlyList(Of FxPluginSlot) = Nothing) As Boolean
            Dim validStems = stems.Where(Function(s) Not String.IsNullOrWhiteSpace(s.FilePath) AndAlso File.Exists(s.FilePath)).ToList()
            If validStems.Count = 0 Then Return False

            Dim disposables As New List(Of IDisposable)()
            Try
                Dim providers As New List(Of ISampleProvider)()
                For Each stem In validStems
                    Dim reader As New AudioFileReader(stem.FilePath)
                    disposables.Add(reader)

                    Dim provider As ISampleProvider = reader
                    If reader.WaveFormat.SampleRate <> TargetSampleRate Then
                        provider = New WdlResamplingSampleProvider(provider, TargetSampleRate)
                    End If

                    ' Ensure stereo with accurate panning
                    If provider.WaveFormat.Channels = 1 Then
                        provider = New PanningSampleProvider(provider) With {
                            .Pan = CSng(Math.Clamp(stem.Pan, -1.0, 1.0))
                        }
                    ElseIf Math.Abs(stem.Pan) > 0.001 Then
                        provider = New StereoPanBalanceProvider(provider, stem.Pan)
                    End If

                    ' Non-destructive trim / cut (SkipOver + Take)
                    Dim skipSec = Math.Max(0.0, stem.TrimStartSeconds)
                    Dim takeSec = stem.TakeDurationSeconds
                    If skipSec > 0.001 OrElse takeSec > 0.001 Then
                        Dim trimmed As New OffsetSampleProvider(provider)
                        If skipSec > 0.001 Then trimmed.SkipOver = TimeSpan.FromSeconds(skipSec)
                        If takeSec > 0.001 Then trimmed.Take = TimeSpan.FromSeconds(takeSec)
                        provider = trimmed
                    End If

                    ' Optional reverse for trimmed clip (safe memory guard up to ~90s stereo)
                    If stem.Reverse Then
                        provider = ReverseClipSampleProvider.Create(provider)
                    End If

                    ' Curved fade-in/fade-out, sidechain ducking envelope, clip VOL/PAN curves, & phase invert
                    Dim hasDuck = (stem.DuckEnvelopeDb IsNot Nothing AndAlso stem.DuckEnvelopeDb.Length > 0)
                    Dim hasVolCurve = (stem.VolumeCurve IsNot Nothing AndAlso stem.VolumeCurve.Count > 0)
                    Dim hasPanCurve = (stem.PanCurve IsNot Nothing AndAlso stem.PanCurve.Count > 0)
                    If stem.FadeInMs > 0.5 OrElse (stem.FadeOutMs > 0.5 AndAlso takeSec > 0.01) OrElse hasDuck OrElse hasVolCurve OrElse hasPanCurve OrElse stem.InvertPhase Then
                        provider = New CurvedFadeAndAutomationSampleProvider(
                            provider,
                            stem.FadeInMs, stem.FadeInCurve, stem.FadeInTension,
                            stem.FadeOutMs, stem.FadeOutCurve, stem.FadeOutTension,
                            takeSec,
                            stem.DuckEnvelopeDb, stem.DuckHopMs,
                            stem.VolumeCurve, stem.PanCurve,
                            stem.InvertPhase)
                    End If

                    ' Channel gain * bus volume (Vocal or Audio)
                    Dim busScale = If(stem.IsVocalBus, vocalVolume, audioVolume)
                    Dim gainLinear = CSng(Math.Pow(10.0, Math.Clamp(stem.GainDb, -60.0, 12.0) / 20.0) * Math.Clamp(busScale, 0.0, 2.0))
                    provider = New VolumeSampleProvider(provider) With {.Volume = gainLinear}

                    ' Per-channel FX insert chain (follows OutputToSlotIndex with cycle protection)
                    If fxSlots IsNot Nothing AndAlso stem.FxSlotIndex >= 0 Then
                        provider = ApplyFxChain(provider, fxSlots, stem.FxSlotIndex, onlyMaster:=False)
                    End If

                    If stem.StartOffsetSeconds > 0.001 Then
                        provider = New OffsetSampleProvider(provider) With {
                            .DelayBy = TimeSpan.FromSeconds(stem.StartOffsetSeconds)
                        }
                    End If

                    providers.Add(provider)
                Next

                Dim dir = Path.GetDirectoryName(outputWavPath)
                If Not String.IsNullOrEmpty(dir) AndAlso Not Directory.Exists(dir) Then
                    Directory.CreateDirectory(dir)
                End If

                Dim mixed As ISampleProvider = New MixingSampleProvider(providers) With {.ReadFully = False}

                ' Master FX slots (in slot order)
                If fxSlots IsNot Nothing Then
                    Dim visited As New HashSet(Of Integer)()
                    For Each slot In fxSlots.OrderBy(Function(s) s.SlotIndex)
                        If slot.IsMaster AndAlso slot.HasPlugin AndAlso Not visited.Contains(slot.SlotIndex) Then
                            mixed = ApplyFxChain(mixed, fxSlots, slot.SlotIndex, onlyMaster:=True, visited:=visited)
                        End If
                    Next
                End If

                ' Master global volume
                Dim masterLinear = CSng(Math.Clamp(globalVolume, 0.0, 2.0))
                If Math.Abs(masterLinear - 1.0F) > 0.0005F Then
                    mixed = New VolumeSampleProvider(mixed) With {.Volume = masterLinear}
                End If

                WaveFileWriter.CreateWaveFile16(outputWavPath, mixed)
                Return File.Exists(outputWavPath)
            Finally
                For Each d In disposables
                    Try
                        d.Dispose()
                    Catch
                    End Try
                Next
            End Try
        End Function

        Private Shared Function ApplyFxChain(provider As ISampleProvider,
                                             fxSlots As IReadOnlyList(Of FxPluginSlot),
                                             startSlotIndex As Integer,
                                             onlyMaster As Boolean,
                                             Optional visited As HashSet(Of Integer) = Nothing) As ISampleProvider
            If visited Is Nothing Then visited = New HashSet(Of Integer)()
            Dim idx = startSlotIndex
            While idx >= 0 AndAlso idx < fxSlots.Count AndAlso Not visited.Contains(idx)
                visited.Add(idx)
                Dim slot = fxSlots(idx)
                If slot.HasPlugin AndAlso (Not onlyMaster OrElse slot.IsMaster) Then
                    provider = New FxSlotSampleProvider(provider, slot)
                End If
                ' Prevent backward loops (matches OpenMPT View_gen.cpp)
                If slot.OutputToSlotIndex > idx Then
                    idx = slot.OutputToSlotIndex
                Else
                    Exit While
                End If
            End While
            Return provider
        End Function

        Public Shared Function ComputeWaveformPeaks(audioPath As String, bucketCount As Integer) As Single()
            If String.IsNullOrWhiteSpace(audioPath) OrElse Not File.Exists(audioPath) OrElse bucketCount <= 0 Then
                Return Array.Empty(Of Single)()
            End If
            Try
                Using reader As New AudioFileReader(audioPath)
                    Dim bytesPerSample = Math.Max(1, reader.WaveFormat.BitsPerSample \ 8)
                    Dim channels = Math.Max(1, reader.WaveFormat.Channels)
                    Dim totalFrames = Math.Max(1L, (reader.Length \ bytesPerSample) \ channels)
                    Dim framesPerBucket = Math.Max(1L, totalFrames \ bucketCount)
                    Dim peaks(bucketCount - 1) As Single
                    Dim buf(CInt(Math.Max(8192L, Math.Min(16384L, framesPerBucket * channels))) - 1) As Single
                    Dim frameIdx As Long = 0

                    While True
                        Dim read = reader.Read(buf, 0, buf.Length)
                        If read <= 0 Then Exit While
                        Dim i = 0
                        While i < read
                            Dim bucket = CInt(Math.Min(bucketCount - 1, frameIdx \ framesPerBucket))
                            Dim amp = Math.Abs(buf(i))
                            If amp > peaks(bucket) Then peaks(bucket) = Math.Min(1.0F, amp)
                            frameIdx += 1
                            i += channels
                        End While
                    End While
                    Return peaks
                End Using
            Catch
                Return Array.Empty(Of Single)()
            End Try
        End Function

        Private NotInheritable Class StereoPanBalanceProvider
            Implements ISampleProvider

            Private ReadOnly _source As ISampleProvider
            Private ReadOnly _gainL As Single
            Private ReadOnly _gainR As Single

            Public Sub New(source As ISampleProvider, pan As Double)
                _source = source
                Dim p = Math.Clamp(pan, -1.0, 1.0)
                _gainL = CSng(If(p > 0.0, 1.0 - p, 1.0))
                _gainR = CSng(If(p < 0.0, 1.0 + p, 1.0))
            End Sub

            Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
                Get
                    Return _source.WaveFormat
                End Get
            End Property

            Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
                Dim readCount = _source.Read(buffer, offset, count)
                Dim frames = readCount \ 2
                For f = 0 To frames - 1
                    Dim idx = offset + f * 2
                    buffer(idx) *= _gainL
                    buffer(idx + 1) *= _gainR
                Next
                Return readCount
            End Function
        End Class

        Private NotInheritable Class ReverseClipSampleProvider
            Implements ISampleProvider

            Private ReadOnly _samples As Single()
            Private ReadOnly _format As WaveFormat
            Private _cursor As Integer

            Private Sub New(samples As Single(), format As WaveFormat)
                _samples = samples
                _format = format
                _cursor = 0
            End Sub

            Public Shared Function Create(source As ISampleProvider) As ISampleProvider
                Const MaxFloats As Integer = 44100 * 2 * 90 ' ~90s stereo guard
                Dim list As New List(Of Single)(44100 * 2)
                Dim buf(16383) As Single
                While list.Count < MaxFloats
                    Dim read = source.Read(buf, 0, Math.Min(buf.Length, MaxFloats - list.Count))
                    If read <= 0 Then Exit While
                    For i = 0 To read - 1
                        list.Add(buf(i))
                    Next
                End While
                Dim ch = Math.Max(1, source.WaveFormat.Channels)
                Dim frames = list.Count \ ch
                Dim reversed(frames * ch - 1) As Single
                For f = 0 To frames - 1
                    Dim srcFrame = (frames - 1 - f) * ch
                    Dim dstFrame = f * ch
                    For c = 0 To ch - 1
                        reversed(dstFrame + c) = list(srcFrame + c)
                    Next
                Next
                Return New ReverseClipSampleProvider(reversed, source.WaveFormat)
            End Function

            Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
                Get
                    Return _format
                End Get
            End Property

            Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
                Dim avail = Math.Min(count, _samples.Length - _cursor)
                If avail <= 0 Then Return 0
                Array.Copy(_samples, _cursor, buffer, offset, avail)
                _cursor += avail
                Return avail
            End Function
        End Class

        Private NotInheritable Class CurvedFadeAndAutomationSampleProvider
            Implements ISampleProvider

            Private ReadOnly _source As ISampleProvider
            Private ReadOnly _fadeInFrames As Long
            Private ReadOnly _fadeOutFrames As Long
            Private ReadOnly _fadeInCurve As FadeCurveType
            Private ReadOnly _fadeInTension As Double
            Private ReadOnly _fadeOutCurve As FadeCurveType
            Private ReadOnly _fadeOutTension As Double
            Private ReadOnly _totalFrames As Long
            Private ReadOnly _duckDb As Single()
            Private ReadOnly _duckHopMs As Double
            Private ReadOnly _volCurve As IReadOnlyList(Of CurvePoint)
            Private ReadOnly _panCurve As IReadOnlyList(Of CurvePoint)
            Private ReadOnly _phaseSign As Single
            Private _framePos As Long

            Public Sub New(source As ISampleProvider,
                           fadeInMs As Double, fadeInCurve As FadeCurveType, fadeInTension As Double,
                           fadeOutMs As Double, fadeOutCurve As FadeCurveType, fadeOutTension As Double,
                           totalDurationSec As Double,
                           duckEnvDb As Single(), duckHopMs As Double,
                           volCurve As IReadOnlyList(Of CurvePoint),
                           panCurve As IReadOnlyList(Of CurvePoint),
                           invertPhase As Boolean)
                _source = source
                Dim sr = source.WaveFormat.SampleRate
                _fadeInFrames = CLng(Math.Max(0.0, (fadeInMs / 1000.0) * sr))
                _fadeOutFrames = CLng(Math.Max(0.0, (fadeOutMs / 1000.0) * sr))
                _fadeInCurve = fadeInCurve
                _fadeInTension = fadeInTension
                _fadeOutCurve = fadeOutCurve
                _fadeOutTension = fadeOutTension
                _totalFrames = CLng(Math.Max(0.0, totalDurationSec * sr))
                _duckDb = duckEnvDb
                _duckHopMs = Math.Max(0.5, duckHopMs)
                _volCurve = volCurve
                _panCurve = panCurve
                _phaseSign = If(invertPhase, -1.0F, 1.0F)
            End Sub

            Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
                Get
                    Return _source.WaveFormat
                End Get
            End Property

            Public Function Read(buffer() As Single, offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
                Dim samplesRead = _source.Read(buffer, offset, count)
                Dim sr = Math.Max(1, _source.WaveFormat.SampleRate)
                Dim ch = Math.Max(1, _source.WaveFormat.Channels)
                Dim framesRead = samplesRead \ ch
                Dim hasDuck = (_duckDb IsNot Nothing AndAlso _duckDb.Length > 0)
                Dim hasVol = (_volCurve IsNot Nothing AndAlso _volCurve.Count > 0)
                Dim hasPan = (ch >= 2 AndAlso _panCurve IsNot Nothing AndAlso _panCurve.Count > 0)

                For f = 0 To framesRead - 1
                    Dim gain As Double = 1.0
                    Dim curFrame = _framePos + f
                    Dim localMs = (curFrame * 1000.0) / sr

                    If _fadeInFrames > 0 AndAlso curFrame < _fadeInFrames Then
                        gain *= FadeCurveMath.EvaluateFadeGain(curFrame / CDbl(_fadeInFrames), _fadeInCurve, _fadeInTension)
                    End If
                    If _fadeOutFrames > 0 AndAlso _totalFrames > 0 Then
                        Dim remaining = _totalFrames - curFrame
                        If remaining < _fadeOutFrames Then
                            gain *= FadeCurveMath.EvaluateFadeGain(Math.Max(0.0, remaining / CDbl(_fadeOutFrames)), _fadeOutCurve, _fadeOutTension)
                        End If
                    End If

                    If hasDuck Then
                        Dim pos = localMs / _duckHopMs
                        Dim idx0 = Math.Clamp(CInt(Math.Floor(pos)), 0, _duckDb.Length - 1)
                        Dim idx1 = Math.Min(_duckDb.Length - 1, idx0 + 1)
                        Dim frac = Math.Clamp(pos - idx0, 0.0, 1.0)
                        Dim grDb = _duckDb(idx0) + (_duckDb(idx1) - _duckDb(idx0)) * frac
                        If grDb < -0.005 Then gain *= Math.Pow(10.0, grDb / 20.0)
                    End If

                    If hasVol Then
                        Dim volDb = FadeCurveMath.EvaluatePiecewiseLinear(_volCurve, localMs, 0.0, -24.0, 12.0)
                        If Math.Abs(volDb) > 0.005 Then gain *= Math.Pow(10.0, volDb / 20.0)
                    End If

                    Dim gF = CSng(gain) * _phaseSign
                    Dim baseIdx = offset + f * ch
                    If hasPan Then
                        Dim p = Math.Clamp(FadeCurveMath.EvaluatePiecewiseLinear(_panCurve, localMs, 0.0, -1.0, 1.0), -1.0, 1.0)
                        Dim gL = gF * CSng(If(p > 0.0, 1.0 - p, 1.0))
                        Dim gR = gF * CSng(If(p < 0.0, 1.0 + p, 1.0))
                        buffer(baseIdx) *= gL
                        buffer(baseIdx + 1) *= gR
                        For c = 2 To ch - 1
                            buffer(baseIdx + c) *= gF
                        Next
                    ElseIf Math.Abs(gF - 1.0F) > 0.0001F Then
                        For c = 0 To ch - 1
                            buffer(baseIdx + c) *= gF
                        Next
                    End If
                Next

                _framePos += framesRead
                Return samplesRead
            End Function
        End Class
    End Class
End Namespace