Imports System.Globalization
Imports System.IO
Imports Utatte.Core.Interfaces

Namespace Mixing
    ''' <summary>
    ''' Parsed classic UTAU envelope: p1,p2,p3,v1,v2,v3,v4,%,p4,p5,v5.
    ''' </summary>
    Public NotInheritable Class UtauEnvelope
        Public Property P1 As Double = 0.0
        Public Property P2 As Double = 5.0
        Public Property P3 As Double = 35.0
        Public Property P4 As Double = 0.0
        Public Property P5 As Double = 0.0
        Public Property V1 As Double = 0.0
        Public Property V2 As Double = 100.0
        Public Property V3 As Double = 100.0
        Public Property V4 As Double = 0.0
        Public Property V5 As Double = 100.0

        Public Shared Function Parse(text As String) As UtauEnvelope
            Dim env As New UtauEnvelope()
            If String.IsNullOrWhiteSpace(text) Then Return env
            Dim tokens = text.Split(","c)
            If tokens.Length >= 1 Then env.P1 = ParseD(tokens(0), 0.0)
            If tokens.Length >= 2 Then env.P2 = ParseD(tokens(1), 5.0)
            If tokens.Length >= 3 Then env.P3 = ParseD(tokens(2), 35.0)
            If tokens.Length >= 4 Then env.V1 = ParseD(tokens(3), 0.0)
            If tokens.Length >= 5 Then env.V2 = ParseD(tokens(4), 100.0)
            If tokens.Length >= 6 Then env.V3 = ParseD(tokens(5), 100.0)
            If tokens.Length >= 7 Then env.V4 = ParseD(tokens(6), 0.0)

            ' Classic UTAU format: p1,p2,p3,v1,v2,v3,v4,%,p4,p5,v5
            ' Some OpenUtau/extended exports replace "%" at index 7 with "0.0" and emit 12-16 fields:
            ' e.g. 51.9,0.0,0.0,100.0,100.0,100.0,100.0,0.0,83.3,1.0,100.0,0.0,...
            Dim hasPercentToken = (tokens.Length >= 8 AndAlso tokens(7).Trim() = "%")
            Dim isExtendedAllHundred = (tokens.Length >= 11 AndAlso
                                        env.V1 >= 99.0 AndAlso env.V2 >= 99.0 AndAlso
                                        env.V3 >= 99.0 AndAlso env.V4 >= 99.0 AndAlso
                                        Not hasPercentToken)

            If isExtendedAllHundred Then
                ' Map extended crossfade format safely into a smooth 0 -> 100 -> 100 -> 0 trapezoid
                Dim fadeInMs = Math.Max(2.0, env.P1)
                Dim fadeOutMs = Math.Max(2.0, ParseD(tokens(8), 35.0))
                env.P1 = 0.0
                env.P2 = fadeInMs
                env.P3 = fadeOutMs
                env.P4 = 0.0
                env.P5 = 0.0
                env.V1 = 0.0
                env.V2 = 100.0
                env.V3 = 100.0
                env.V4 = 0.0
                env.V5 = 100.0
                Return env
            End If

            Dim offsetIdx = If(hasPercentToken OrElse tokens.Length >= 11, 8, 7)
            If tokens.Length > offsetIdx Then env.P4 = ParseD(tokens(offsetIdx), 0.0)
            If tokens.Length > offsetIdx + 1 Then env.P5 = ParseD(tokens(offsetIdx + 1), 0.0)
            If tokens.Length > offsetIdx + 2 Then env.V5 = ParseD(tokens(offsetIdx + 2), 100.0)
            Return env
        End Function

        ''' <summary>
        ''' Evaluates normalized gain [0..~2] at timeMs within a slice of totalDurationMs.
        ''' Safely clamps overlapping envelope points instead of failing.
        ''' </summary>
        Public Function EvaluateGain(timeMs As Double, totalDurationMs As Double) As Double
            If totalDurationMs <= 0 Then Return 0.0
            Dim t = Math.Clamp(timeMs, 0.0, totalDurationMs)

            Dim x0 = Math.Clamp(P1, 0.0, totalDurationMs)
            Dim x1 = Math.Clamp(x0 + P2, x0, totalDurationMs)
            Dim x4 = Math.Clamp(totalDurationMs - P4, x1, totalDurationMs)
            Dim x3 = Math.Clamp(x4 - P3, x1, x4)

            If t <= x0 Then
                Return V1 / 100.0
            ElseIf t <= x1 Then
                Return Lerp(x0, V1, x1, V2, t) / 100.0
            ElseIf P5 > 0.0 AndAlso x1 + P5 < x3 Then
                Dim x2 = x1 + P5
                If t <= x2 Then
                    Return Lerp(x1, V2, x2, V5, t) / 100.0
                Else
                    Return Lerp(x2, V5, x3, V3, t) / 100.0
                End If
            ElseIf t <= x3 Then
                Return Lerp(x1, V2, x3, V3, t) / 100.0
            ElseIf t <= x4 Then
                Return Lerp(x3, V3, x4, V4, t) / 100.0
            Else
                Return V4 / 100.0
            End If
        End Function

        Private Shared Function Lerp(x0 As Double, y0 As Double, x1 As Double, y1 As Double, x As Double) As Double
            Dim span = x1 - x0
            If span <= 0.00001 Then Return y1
            Dim frac = (x - x0) / span
            Return y0 + (y1 - y0) * frac
        End Function

        Private Shared Function ParseD(s As String, fallback As Double) As Double
            Dim v As Double
            If Double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, v) Then Return v
            Return fallback
        End Function
    End Class

    ''' <summary>
    ''' Built-in pure VB.NET wavtool/mixer. Handles overlapping note slices with
    ''' safe clamping and 32-bit float accumulation (no external wavtool.exe required,
    ''' while allowing users to swap in external wavtools whenever desired).
    ''' </summary>
    Public NotInheritable Class BuiltInWavtoolMixer
        Implements IWavtoolMixer

        Public ReadOnly Property Id As String = "utatte.builtin.wavtool" Implements IWavtoolMixer.Id
        Public ReadOnly Property DisplayName As String = "Utatte Built-in Mixer" Implements IWavtoolMixer.DisplayName

        Public Function MixSlices(slices As IReadOnlyList(Of WavSliceSpec),
                                  outputSampleRate As Integer,
                                  outputWavPath As String) As RenderResult Implements IWavtoolMixer.MixSlices
            Dim sw = Stopwatch.StartNew()
            Dim result As New RenderResult()
            If outputSampleRate <= 0 Then outputSampleRate = 44100

            Dim endTimeMs As Double = 0.0
            For Each s In slices
                Dim sliceEnd = Math.Max(0.0, s.StartTimeMs) + Math.Max(0.0, s.DurationMs)
                If sliceEnd > endTimeMs Then endTimeMs = sliceEnd
            Next

            Dim totalSamples = Math.Max(1, CInt(Math.Ceiling((endTimeMs / 1000.0) * outputSampleRate)))
            Dim mixBuffer(totalSamples - 1) As Single

            For Each slice In slices
                If String.IsNullOrWhiteSpace(slice.SourceWavPath) OrElse Not File.Exists(slice.SourceWavPath) Then
                    result.Diagnostics.Add(New VoicebankDiagnostic With {
                        .Severity = DiagnosticSeverity.Warning,
                        .SourceFile = slice.SourceWavPath,
                        .Message = "Skipped missing WAV slice during mix."
                    })
                    Continue For
                End If

                Dim pcm = ReadWavMonoFloat(slice.SourceWavPath)
                If pcm.Samples.Length = 0 Then Continue For

                Dim env = UtauEnvelope.Parse(slice.Envelope)
                Dim startSample = Math.Max(0, CInt(Math.Round((slice.StartTimeMs / 1000.0) * outputSampleRate)))
                Dim sourceOffsetSamples = Math.Max(0, CInt(Math.Round(((slice.OffsetMs + slice.StpMs) / 1000.0) * pcm.SampleRate)))
                Dim durationSamples = Math.Max(0, CInt(Math.Round((slice.DurationMs / 1000.0) * outputSampleRate)))
                Dim gainScale = CSng(Math.Clamp(slice.Intensity / 100.0, 0.0, 4.0))
                Dim rateRatio = pcm.SampleRate / CDbl(outputSampleRate)

                For i = 0 To durationSamples - 1
                    Dim dstIdx = startSample + i
                    If dstIdx >= mixBuffer.Length Then Exit For

                    Dim srcPos = sourceOffsetSamples + (i * rateRatio)
                    Dim srcIdx = CInt(Math.Floor(srcPos))
                    If srcIdx < 0 OrElse srcIdx >= pcm.Samples.Length Then Exit For

                    ' Linear interpolation for clean sample-rate conversion
                    Dim sampleVal As Double = pcm.Samples(srcIdx)
                    If srcIdx + 1 < pcm.Samples.Length Then
                        Dim frac = srcPos - srcIdx
                        sampleVal = pcm.Samples(srcIdx) * (1.0 - frac) + pcm.Samples(srcIdx + 1) * frac
                    End If

                    Dim tMs = (i / CDbl(outputSampleRate)) * 1000.0
                    Dim envGain = env.EvaluateGain(tMs, slice.DurationMs)
                    mixBuffer(dstIdx) += CSng(sampleVal * envGain * gainScale)
                Next
            Next

            ' Soft clamp to prevent harsh digital clipping
            For i = 0 To mixBuffer.Length - 1
                mixBuffer(i) = Math.Clamp(mixBuffer(i), -1.0F, 1.0F)
            Next

            WriteWavMono16(outputWavPath, mixBuffer, outputSampleRate)
            sw.Stop()
            result.Succeeded = True
            result.OutputWavPath = outputWavPath
            result.ElapsedMs = sw.ElapsedMilliseconds
            Return result
        End Function

        Private Shared Function ReadWavMonoFloat(path As String) As (Samples As Single(), SampleRate As Integer)
            Using fs = File.OpenRead(path), br As New BinaryReader(fs)
                If fs.Length < 44 Then Return (Array.Empty(Of Single)(), 44100)
                Dim riff = New String(br.ReadChars(4))
                If riff <> "RIFF" Then Return (Array.Empty(Of Single)(), 44100)
                br.ReadInt32() ' file size
                Dim wave = New String(br.ReadChars(4))
                If wave <> "WAVE" Then Return (Array.Empty(Of Single)(), 44100)

                Dim audioFormat As Short = 1
                Dim channels As Short = 1
                Dim sampleRate As Integer = 44100
                Dim bitsPerSample As Short = 16
                Dim dataBytes As Byte() = Array.Empty(Of Byte)()

                While fs.Position + 8 <= fs.Length
                    Dim chunkId = New String(br.ReadChars(4))
                    Dim chunkSize = br.ReadInt32()
                    If chunkSize < 0 OrElse fs.Position + chunkSize > fs.Length Then Exit While

                    If chunkId = "fmt " Then
                        audioFormat = br.ReadInt16()
                        channels = br.ReadInt16()
                        sampleRate = br.ReadInt32()
                        br.ReadInt32() ' byte rate
                        br.ReadInt16() ' block align
                        bitsPerSample = br.ReadInt16()
                        Dim remaining = chunkSize - 16
                        If remaining > 0 Then fs.Seek(remaining, SeekOrigin.Current)
                    ElseIf chunkId = "data" Then
                        dataBytes = br.ReadBytes(chunkSize)
                    Else
                        fs.Seek(chunkSize, SeekOrigin.Current)
                    End If
                    If chunkSize Mod 2 = 1 AndAlso fs.Position < fs.Length Then fs.Seek(1, SeekOrigin.Current)
                End While

                If dataBytes.Length = 0 OrElse channels <= 0 Then Return (Array.Empty(Of Single)(), sampleRate)

                Dim bytesPerSample = Math.Max(1, bitsPerSample \ 8)
                Dim frameSize = bytesPerSample * channels
                Dim frames = dataBytes.Length \ frameSize
                Dim samples(frames - 1) As Single

                For f = 0 To frames - 1
                    Dim sum As Single = 0.0F
                    For ch = 0 To channels - 1
                        Dim idx = f * frameSize + ch * bytesPerSample
                        If audioFormat = 3 AndAlso bitsPerSample = 32 Then
                            sum += BitConverter.ToSingle(dataBytes, idx)
                        ElseIf bitsPerSample = 16 Then
                            sum += BitConverter.ToInt16(dataBytes, idx) / 32768.0F
                        ElseIf bitsPerSample = 24 Then
                            Dim b0 = CInt(dataBytes(idx))
                            Dim b1 = CInt(dataBytes(idx + 1)) << 8
                            Dim b2 = CInt(dataBytes(idx + 2)) << 16
                            Dim raw = b0 Or b1 Or b2
                            If (raw And &H800000) <> 0 Then raw = raw Or &HFF000000
                            sum += raw / 8388608.0F
                        ElseIf bitsPerSample = 8 Then
                            sum += (dataBytes(idx) - 128) / 128.0F
                        End If
                    Next
                    samples(f) = sum / channels
                Next

                Return (samples, sampleRate)
            End Using
        End Function

        Private Shared Sub WriteWavMono16(path As String, samples As Single(), sampleRate As Integer)
            Dim dir = System.IO.Path.GetDirectoryName(path)
            If Not String.IsNullOrEmpty(dir) AndAlso Not Directory.Exists(dir) Then
                Directory.CreateDirectory(dir)
            End If

            Using fs = File.Create(path), bw As New BinaryWriter(fs)
                Dim dataSize = samples.Length * 2
                bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"))
                bw.Write(36 + dataSize)
                bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"))
                bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "))
                bw.Write(16) ' PCM fmt size
                bw.Write(CShort(1)) ' PCM
                bw.Write(CShort(1)) ' Mono
                bw.Write(sampleRate)
                bw.Write(sampleRate * 2) ' Byte rate
                bw.Write(CShort(2)) ' Block align
                bw.Write(CShort(16)) ' Bits per sample
                bw.Write(System.Text.Encoding.ASCII.GetBytes("data"))
                bw.Write(dataSize)
                For i = 0 To samples.Length - 1
                    Dim pcm = CShort(Math.Clamp(CInt(Math.Round(samples(i) * 32767.0F)), Short.MinValue, Short.MaxValue))
                    bw.Write(pcm)
                Next
            End Using
        End Sub
    End Class
End Namespace
