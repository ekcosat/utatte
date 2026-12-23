Imports System.IO
Imports NAudio.Wave
Imports Utatte.Core.Mixing
Imports Utatte.Core.Models

Namespace Mixing
    ''' <summary>
    ''' Offline pre-mix sidechain analyzer over cached vocal/track stems.
    ''' Computes exact zero-latency lookahead RMS envelopes (at 5 ms hop resolution) so
    ''' both MultiTrackMixer DSP and the Audio Edit waveform overlay share 1:1 truth.
    ''' </summary>
    Public NotInheritable Class SidechainDuckingService
        Public Const DefaultHopMs As Double = 5.0

        Public NotInheritable Class TriggerSourceStem
            Public Property TrackId As String = String.Empty
            Public Property IsVocalBus As Boolean = True
            Public Property FilePath As String = String.Empty
            Public Property StartOffsetSeconds As Double
            Public Property TrimStartSeconds As Double
            Public Property TakeDurationSeconds As Double
            Public Property GainDb As Double
        End Class

        Public NotInheritable Class ClipDuckAnalysis
            ''' <summary>Normalized trigger RMS envelope (0..1+) aligned to clip start, hop = HopMs.</summary>
            Public Property TriggerRms As Single() = Array.Empty(Of Single)()
            ''' <summary>Gain reduction envelope in dB (negative or 0) aligned to clip start, hop = HopMs.</summary>
            Public Property GainReductionDb As Single() = Array.Empty(Of Single)()
            Public Property HopMs As Double = DefaultHopMs
            Public Property MaxReductionDb As Double = 0.0
        End Class

        ''' <summary>
        ''' Computes clip-aligned trigger RMS and gain-reduction dB curves from all matching trigger stems.
        ''' </summary>
        Public Shared Function AnalyzeClipDucking(clip As AudioClip,
                                                  clipOwnerTrackId As String,
                                                  triggerStems As IReadOnlyList(Of TriggerSourceStem),
                                                  ticksPerSecond As Double,
                                                  Optional hopMs As Double = DefaultHopMs) As ClipDuckAnalysis
            Dim res As New ClipDuckAnalysis With {.HopMs = Math.Max(1.0, hopMs)}
            If clip Is Nothing OrElse clip.DurationSeconds <= 0.01 OrElse triggerStems Is Nothing OrElse triggerStems.Count = 0 Then
                Return res
            End If

            Dim safeTps = Math.Max(1.0, ticksPerSecond)
            Dim clipStartSec = Math.Max(0.0, clip.PositionTicks / safeTps)
            Dim clipDurSec = Math.Max(0.05, clip.DurationSeconds)
            Dim hopSec = res.HopMs / 1000.0
            Dim hopCount = Math.Max(1, CInt(Math.Ceiling(clipDurSec / hopSec)))
            Dim settings = If(clip.Ducking, New SidechainDuckSettings())

            Dim matching = triggerStems.Where(Function(s)
                                                  If s Is Nothing OrElse String.IsNullOrWhiteSpace(s.FilePath) OrElse Not File.Exists(s.FilePath) Then Return False
                                                  Select Case settings.SourceMode
                                                      Case DuckSourceMode.AllVocals
                                                          Return s.IsVocalBus
                                                      Case DuckSourceMode.AllOtherTracks
                                                          Return Not String.Equals(s.TrackId, clipOwnerTrackId, StringComparison.OrdinalIgnoreCase)
                                                      Case DuckSourceMode.SpecificTrack
                                                          Return String.Equals(s.TrackId, settings.SourceTrackId, StringComparison.OrdinalIgnoreCase)
                                                      Case Else
                                                          Return s.IsVocalBus
                                                  End Select
                                              End Function).ToList()

            If matching.Count = 0 Then
                res.TriggerRms = New Single(hopCount - 1) {}
                res.GainReductionDb = New Single(hopCount - 1) {}
                Return res
            End If

            Dim sumSq(hopCount - 1) As Double
            Dim hpfHz = Math.Clamp(settings.HighPassHz, 0.0, 600.0)

            For Each stem In matching
                AccumulateStemRms(stem, clipStartSec, clipDurSec, res.HopMs, hpfHz, sumSq)
            Next

            Dim rms(hopCount - 1) As Single
            For i = 0 To hopCount - 1
                rms(i) = CSng(Math.Sqrt(Math.Max(0.0, sumSq(i))))
            Next

            res.TriggerRms = rms
            res.GainReductionDb = FadeCurveMath.ComputeSidechainEnvelopeDb(rms, res.HopMs, settings)
            Dim minGr As Double = 0.0
            For i = 0 To res.GainReductionDb.Length - 1
                If res.GainReductionDb(i) < minGr Then minGr = res.GainReductionDb(i)
            Next
            res.MaxReductionDb = minGr
            Return res
        End Function

        Private Shared Sub AccumulateStemRms(stem As TriggerSourceStem,
                                             clipStartSec As Double,
                                             clipDurSec As Double,
                                             hopMs As Double,
                                             hpfHz As Double,
                                             sumSq As Double())
            Try
                Using reader As New AudioFileReader(stem.FilePath)
                    Dim sr = reader.WaveFormat.SampleRate
                    Dim ch = Math.Max(1, reader.WaveFormat.Channels)
                    Dim fileDurSec = reader.TotalTime.TotalSeconds
                    Dim trimSec = Math.Max(0.0, stem.TrimStartSeconds)
                    Dim availSec = Math.Max(0.0, fileDurSec - trimSec)
                    Dim takeSec = If(stem.TakeDurationSeconds > 0.001, Math.Min(availSec, stem.TakeDurationSeconds), availSec)
                    If takeSec <= 0.005 Then Return

                    Dim stemAbsStart = Math.Max(0.0, stem.StartOffsetSeconds)
                    Dim stemAbsEnd = stemAbsStart + takeSec
                    Dim clipEndSec = clipStartSec + clipDurSec
                    Dim ovStart = Math.Max(clipStartSec, stemAbsStart)
                    Dim ovEnd = Math.Min(clipEndSec, stemAbsEnd)
                    If ovEnd <= ovStart Then Return

                    Dim fileReadStartSec = trimSec + (ovStart - stemAbsStart)
                    Dim readDurSec = ovEnd - ovStart
                    reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(fileReadStartSec, 0.0, Math.Max(0.0, fileDurSec - 0.001)))

                    Dim gainLin = CSng(Math.Pow(10.0, Math.Clamp(stem.GainDb, -60.0, 12.0) / 20.0))
                    Dim hopFrames = Math.Max(1, CInt(Math.Round((hopMs / 1000.0) * sr)))
                    Dim totalFramesToRead = CLng(Math.Ceiling(readDurSec * sr))
                    Dim framesProcessed As Long = 0
                    Dim buf(Math.Max(4096, hopFrames * ch * 4) - 1) As Single

                    ' Optional gentle 1-pole high-pass filter so low-end rumble doesn't falsely duck
                    Dim useHpf = (hpfHz >= 20.0)
                    Dim rc = If(useHpf, 1.0 / (2.0 * Math.PI * hpfHz), 0.0)
                    Dim dt = 1.0 / sr
                    Dim hpfAlpha = If(useHpf, CSng(rc / (rc + dt)), 0.0F)
                    Dim prevX As Single = 0.0F
                    Dim prevY As Single = 0.0F

                    Dim hopEnergy As Double = 0.0
                    Dim hopCount As Integer = 0
                    Dim baseHopIdx = CInt(Math.Floor(((ovStart - clipStartSec) * 1000.0) / hopMs))
                    Dim hopOffset = 0

                    While framesProcessed < totalFramesToRead
                        Dim read = reader.Read(buf, 0, buf.Length)
                        If read <= 0 Then Exit While
                        Dim frames = read \ ch
                        For f = 0 To frames - 1
                            If framesProcessed >= totalFramesToRead Then Exit For
                            Dim baseIdx = f * ch
                            Dim mono As Single = 0.0F
                            For c = 0 To ch - 1
                                mono += buf(baseIdx + c)
                            Next
                            mono = (mono / ch) * gainLin

                            If useHpf Then
                                Dim y = hpfAlpha * (prevY + mono - prevX)
                                prevX = mono
                                prevY = y
                                mono = y
                            End If

                            hopEnergy += CDbl(mono) * CDbl(mono)
                            hopCount += 1
                            framesProcessed += 1

                            If hopCount >= hopFrames Then
                                Dim targetIdx = baseHopIdx + hopOffset
                                If targetIdx >= 0 AndAlso targetIdx < sumSq.Length Then
                                    sumSq(targetIdx) += (hopEnergy / hopCount)
                                End If
                                hopEnergy = 0.0
                                hopCount = 0
                                hopOffset += 1
                            End If
                        Next
                    End While

                    If hopCount > 0 Then
                        Dim targetIdx = baseHopIdx + hopOffset
                        If targetIdx >= 0 AndAlso targetIdx < sumSq.Length Then
                            sumSq(targetIdx) += (hopEnergy / hopCount)
                        End If
                    End If
                End Using
            Catch
                ' Forgiving: unreadable stem contributes silence
            End Try
        End Sub

        ''' <summary>
        ''' Measures the true sample peak (in dBFS) within the active clip slice for one-click Normalize.
        ''' </summary>
        Public Shared Function AnalyzePeakDb(filePath As String, trimStartMs As Double, durationSec As Double) As Double
            If String.IsNullOrWhiteSpace(filePath) OrElse Not File.Exists(filePath) Then Return 0.0
            Try
                Using reader As New AudioFileReader(filePath)
                    Dim fileDur = reader.TotalTime.TotalSeconds
                    Dim trimSec = Math.Clamp(trimStartMs / 1000.0, 0.0, Math.Max(0.0, fileDur - 0.01))
                    Dim takeSec = If(durationSec > 0.01, Math.Min(fileDur - trimSec, durationSec), fileDur - trimSec)
                    reader.CurrentTime = TimeSpan.FromSeconds(trimSec)

                    Dim ch = Math.Max(1, reader.WaveFormat.Channels)
                    Dim totalSamples = CLng(Math.Ceiling(takeSec * reader.WaveFormat.SampleRate * ch))
                    Dim buf(16383) As Single
                    Dim samplesReadTotal As Long = 0
                    Dim maxPeak As Single = 0.0F

                    While samplesReadTotal < totalSamples
                        Dim toRead = CInt(Math.Min(buf.Length, totalSamples - samplesReadTotal))
                        Dim read = reader.Read(buf, 0, toRead)
                        If read <= 0 Then Exit While
                        For i = 0 To read - 1
                            Dim a = Math.Abs(buf(i))
                            If a > maxPeak Then maxPeak = a
                        Next
                        samplesReadTotal += read
                    End While

                    If maxPeak <= 0.00001F Then Return -60.0
                    Return 20.0 * Math.Log10(maxPeak)
                End Using
            Catch
                Return 0.0
            End Try
        End Function
    End Class
End Namespace
