Imports System.IO
Imports SkiaSharp
Imports Utatte.Bridges.OpenUtau
Imports Utatte.Core.Models
Imports Utatte.Audio.Importers

Partial Class MainWindow
    Private _openUtauPhonemes As New List(Of PhonemeSnapshot)()
    Private _renderedWaveformPeaks As Single() = Array.Empty(Of Single)()
    Private _renderedWaveformBinMs As Double = 5.0
    Private _renderedWaveformTotalMs As Double = 0.0
    Private ReadOnly _audioDurationCache As New Dictionary(Of String, Double)(StringComparer.OrdinalIgnoreCase)
    Private _openUtauAnalyzeBusy As Boolean = False
    Private _hoveredPhHandleIdx As Integer = -1
    Private _hoveredPhHandleKind As Integer = 0 ' 0=none, 1=preutter (bottom-left dot), 2=overlap (top-left dot)
    Private _dragPhNote As UtatteNote
    Private _dragPhKind As Integer = 0
    Private _dragPhOnsetTick As Long = 0
    Private _dragPhStartTick As Long = 0

    ''' <summary>
    ''' Asynchronously computes exact OpenUtau.Core phonemes (alias, preutter, overlap,
    ''' tailIntrude, tailOverlap, missing alias errors) for the active part without
    ''' blocking the WPF UI thread.
    ''' </summary>
    Private Async Sub RefreshOpenUtauPhonemesAsync()
        If _openUtauAnalyzeBusy OrElse _activeGroup Is Nothing OrElse _activeTrack Is Nothing OrElse _activeVoicebank Is Nothing Then Return
        Dim grp = _activeGroup
        Dim tempo = _project.Tempo
        Dim vbPath = _activeVoicebank.RootPath
        Dim phonoId = _activeTrack.PhonemizerId
        If String.IsNullOrWhiteSpace(vbPath) OrElse grp.Notes.Count = 0 Then
            _openUtauPhonemes.Clear()
            Return
        End If

        _openUtauAnalyzeBusy = True
        Try
            Dim snaps = Await Task.Run(Function() OpenUtauEngineBridge.AnalyzePhonemes(tempo, grp, vbPath, phonoId))
            If grp Is _activeGroup Then
                _openUtauPhonemes = snaps
                PianoRollCanvas.InvalidateVisual()
            End If
        Catch
        Finally
            _openUtauAnalyzeBusy = False
        End Try
    End Sub

    ''' <summary>
    ''' Extracts normalized mirrored waveform peaks from the rendered preview WAV so the
    ''' Piano Roll can show OpenUtau's live vocal waveform directly below the MIDI notes.
    ''' </summary>
    Private Sub UpdateRenderedWaveformFromWav(wavPath As String)
        If String.IsNullOrWhiteSpace(wavPath) OrElse Not File.Exists(wavPath) Then
            _renderedWaveformPeaks = Array.Empty(Of Single)()
            _renderedWaveformTotalMs = 0.0
            Return
        End If
        Try
            Using fs = File.OpenRead(wavPath), br As New BinaryReader(fs)
                If fs.Length < 44 Then Return
                Dim riff = New String(br.ReadChars(4))
                br.ReadInt32()
                Dim wave = New String(br.ReadChars(4))
                If riff <> "RIFF" OrElse wave <> "WAVE" Then Return

                Dim channels As Short = 1
                Dim sampleRate As Integer = 44100
                Dim bitsPerSample As Short = 16
                Dim dataPos As Long = 0
                Dim dataSize As Integer = 0

                While fs.Position + 8 <= fs.Length
                    Dim id = New String(br.ReadChars(4))
                    Dim sz = br.ReadInt32()
                    If sz < 0 OrElse fs.Position + sz > fs.Length Then Exit While
                    If id = "fmt " Then
                        br.ReadInt16()
                        channels = br.ReadInt16()
                        sampleRate = br.ReadInt32()
                        br.ReadInt32()
                        br.ReadInt16()
                        bitsPerSample = br.ReadInt16()
                        If sz > 16 Then fs.Seek(sz - 16, SeekOrigin.Current)
                    ElseIf id = "data" Then
                        dataPos = fs.Position
                        dataSize = sz
                        Exit While
                    Else
                        fs.Seek(sz, SeekOrigin.Current)
                    End If
                End While

                If dataSize <= 0 OrElse channels <= 0 OrElse sampleRate <= 0 Then Return
                Dim bytesPerFrame = Math.Max(1, (bitsPerSample \ 8) * channels)
                Dim totalFrames = dataSize \ bytesPerFrame
                If totalFrames <= 0 Then Return

                ' Bucket into ~5 ms peak bins (crisp waveform even when zoomed far in!)
                Dim framesPerBin = Math.Max(1, CInt(sampleRate * 0.005))
                Dim binCount = Math.Max(1, CInt(Math.Ceiling(totalFrames / CDbl(framesPerBin))))
                Dim peaks(binCount - 1) As Single
                fs.Position = dataPos

                For b = 0 To binCount - 1
                    Dim maxAbs = 0.0F
                    Dim framesToRead = Math.Min(framesPerBin, totalFrames - (b * framesPerBin))
                    For f = 0 To framesToRead - 1
                        If fs.Position + bytesPerFrame > fs.Length Then Exit For
                        Dim sampleVal = 0.0F
                        If bitsPerSample = 16 Then
                            sampleVal = Math.Abs(br.ReadInt16() / 32768.0F)
                            If channels > 1 Then fs.Seek((channels - 1) * 2, SeekOrigin.Current)
                        Else
                            fs.Seek(bytesPerFrame, SeekOrigin.Current)
                        End If
                        If sampleVal > maxAbs Then maxAbs = sampleVal
                    Next
                    peaks(b) = Math.Clamp(maxAbs, 0.0F, 1.0F)
                Next

                _renderedWaveformPeaks = peaks
                ' Exact ms-per-bin (zero cumulative drift even at bar 70+!)
                _renderedWaveformBinMs = (framesPerBin / CDbl(sampleRate)) * 1000.0
                _renderedWaveformTotalMs = (totalFrames / CDbl(sampleRate)) * 1000.0
            End Using
        Catch
            _renderedWaveformPeaks = Array.Empty(Of Single)()
            _renderedWaveformTotalMs = 0.0
        End Try
    End Sub

    ''' <summary>
    ''' Draws OpenUtau's centered gray live vocal waveform baked right into the bottom
    ''' background of the Piano Roll canvas (zero wasted vertical space!).
    ''' </summary>
    Private Function HasBackingAudioWaveform() As Boolean
        For Each tr In _project.Tracks
            For Each audioClip In tr.AudioClips
                Dim peaks As Single() = Nothing
                If _waveformCache.TryGetValue(audioClip.FilePath, peaks) AndAlso peaks IsNot Nothing AndAlso peaks.Length > 0 Then
                    Return True
                End If
            Next
        Next
        Return False
    End Function

    Private Function GetCachedAudioDurationSeconds(filePath As String) As Double
        If String.IsNullOrWhiteSpace(filePath) Then Return 0.1
        Dim cached As Double = 0.0
        If _audioDurationCache.TryGetValue(filePath, cached) AndAlso cached > 0.05 Then
            Return cached
        End If
        Dim dur = Math.Max(0.1, MidiImportService.GetAudioDurationSeconds(filePath))
        _audioDurationCache(filePath) = dur
        Return dur
    End Function

    Private Sub DrawBackingAudioWaveformOnPianoRoll(canvas As SKCanvas, width As Integer, rollTop As Single, rollHeight As Single)
        Dim scale = GetDpiScale()
        Dim phReserve = If(_showEnvelopeStrip, Math.Min(48.0F * scale, rollHeight * 0.25F), 0.0F)
        Dim audioWaveH = Math.Clamp(rollHeight * 0.075F, 20.0F * scale, 28.0F * scale)
        Dim audioMidY = rollTop + rollHeight - phReserve - (audioWaveH * 0.50F) - (4.0F * scale)
        Dim maxAmp = audioWaveH * 0.46F
        Dim ticksPerSec = GetTicksPerSecond()
        Dim partOffset = GetOpenPartOffsetTicks()
        Dim colStep = Math.Max(1.0F, 1.2F * scale)

        canvas.Save()
        canvas.ClipRect(New SKRect(KeyColumnWidth, rollTop, width, rollTop + rollHeight))
        Using audioPaint As New SKPaint With {
            .Color = New SKColor(&H5A, &H9E, &HE6, 135),
            .StrokeWidth = Math.Max(1.0F, 1.1F * scale),
            .IsAntialias = False
        }
            For Each tr In _project.Tracks
                For Each audioClip In tr.AudioClips
                    Dim peaks As Single() = Nothing
                    If Not _waveformCache.TryGetValue(audioClip.FilePath, peaks) OrElse peaks Is Nothing OrElse peaks.Length = 0 Then
                        Continue For
                    End If
                    Dim clipDurSec = Math.Max(0.05, audioClip.DurationSeconds)
                    Dim fileTotalSec = Math.Max(0.1, GetCachedAudioDurationSeconds(audioClip.FilePath))
                    Dim startFrac = Math.Clamp((audioClip.TrimStartMs / 1000.0) / fileTotalSec, 0.0, 1.0)
                    Dim endFrac = Math.Clamp(startFrac + (clipDurSec / fileTotalSec), startFrac, 1.0)
                    Dim localStartTick = audioClip.PositionTicks - partOffset
                    Dim clipSpanTicks = Math.Max(1.0, clipDurSec * ticksPerSec)
                    Dim localEndTick = localStartTick + clipSpanTicks

                    Dim visLeft = Math.Max(CSng(KeyColumnWidth), TickToX(localStartTick))
                    Dim visRight = Math.Min(CSng(width), TickToX(localEndTick))
                    If visRight <= visLeft Then Continue For

                    Dim gainScale = CSng(Math.Pow(10.0, Math.Clamp(audioClip.GainDb, -24.0, 12.0) / 20.0))
                    Dim wx = visLeft
                    While wx <= visRight
                        Dim t0 = XToTick(wx)
                        Dim t1 = XToTick(wx + colStep)
                        Dim frac0 = Math.Clamp((t0 - localStartTick) / clipSpanTicks, 0.0, 1.0)
                        Dim frac1 = Math.Clamp((t1 - localStartTick) / clipSpanTicks, frac0, 1.0)
                        Dim b0 = Math.Clamp(CInt(Math.Floor((startFrac + frac0 * (endFrac - startFrac)) * peaks.Length)), 0, peaks.Length - 1)
                        Dim b1 = Math.Clamp(CInt(Math.Ceiling((startFrac + frac1 * (endFrac - startFrac)) * peaks.Length)), b0, peaks.Length - 1)
                        Dim maxPeak = 0.0F
                        For bi = b0 To b1
                            If peaks(bi) > maxPeak Then maxPeak = peaks(bi)
                        Next
                        Dim amp = Math.Min(maxAmp, maxPeak * gainScale * maxAmp)
                        If amp > 0.5F Then
                            canvas.DrawLine(wx, audioMidY - amp, wx, audioMidY + amp, audioPaint)
                        End If
                        wx += colStep
                    End While
                Next
            Next
        End Using
        canvas.Restore()
    End Sub

    Private Sub DrawBackgroundWaveformOnPianoRoll(canvas As SKCanvas, width As Integer, rollTop As Single, rollHeight As Single)
        If _renderedWaveformPeaks.Length = 0 OrElse _renderedWaveformBinMs <= 0.01 Then Return
        Dim scale = GetDpiScale()
        Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0
        Dim binTicks = _renderedWaveformBinMs * ticksPerMs
        Dim phReserve = If(_showEnvelopeStrip, Math.Min(48.0F * scale, rollHeight * 0.25F), 0.0F)
        Dim hasAudio = HasBackingAudioWaveform()
        Dim waveH = If(hasAudio,
                       Math.Clamp(rollHeight * 0.105F, 22.0F * scale, 34.0F * scale),
                       Math.Clamp(rollHeight * 0.14F, 26.0F * scale, 46.0F * scale))
        Dim audioReserve = If(hasAudio,
                              Math.Clamp(rollHeight * 0.075F, 20.0F * scale, 28.0F * scale) + (7.0F * scale),
                              6.0F * scale)
        Dim waveMidY = rollTop + rollHeight - phReserve - audioReserve - (waveH * 0.50F)

        canvas.Save()
        canvas.ClipRect(New SKRect(KeyColumnWidth, rollTop, width, rollTop + rollHeight))
        Using wavePaint As New SKPaint With {.Color = New SKColor(&H8C, &H92, &H9C, 128), .StrokeWidth = Math.Max(1.0F, 1.15F * scale), .IsAntialias = False}
            Dim startBin = Math.Max(0, CInt(Math.Floor(_scrollTicks / Math.Max(0.1, binTicks))))
            Dim endTick = XToTick(width)
            Dim endBin = Math.Min(_renderedWaveformPeaks.Length - 1, CInt(Math.Ceiling(endTick / Math.Max(0.1, binTicks))))
            For b = startBin To endBin
                Dim x = TickToX(b * binTicks)
                If x < KeyColumnWidth - 2 OrElse x > width + 2 Then Continue For
                Dim amp = _renderedWaveformPeaks(b) * (waveH * 0.46F)
                If amp > 0.5F Then
                    canvas.DrawLine(x, waveMidY - amp, x, waveMidY + amp, wavePaint)
                End If
            Next
        End Using
        canvas.Restore()
    End Sub

    ''' <summary>
    ''' Renders OpenUtau's PhonemeCanvas-style crossfade strip overlaid transparently
    ''' on top of the lower Piano Roll canvas (zero stolen vertical space!).
    ''' </summary>
    Private Sub DrawOpenUtauPhonemeAndWaveformLane(canvas As SKCanvas, width As Integer, stripTop As Single, stripHeight As Single)
        Dim scale = GetDpiScale()
        Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0

        ' Subtle translucent backing tint along the bottom edge so blue trapezoids stay readable over notes
        Using bgPaint As New SKPaint With {.Color = If(_isDarkTheme, New SKColor(&H14, &H14, &H18, 115), New SKColor(&HEC, &HEE, &HF2, 130)), .Style = SKPaintStyle.Fill},
              borderPaint As New SKPaint With {.Color = New SKColor(&H34, &H34, &H3A, 140), .StrokeWidth = 1.0F}
            canvas.DrawRect(KeyColumnWidth, stripTop, width - KeyColumnWidth, stripHeight, bgPaint)
            canvas.DrawLine(KeyColumnWidth, stripTop, width, stripTop, borderPaint)
        End Using

        canvas.Save()
        canvas.ClipRect(New SKRect(KeyColumnWidth, stripTop, width, stripTop + stripHeight))

        ' Compact OpenUtau PhonemeCanvas X-crossfades + raised/lowered alias labels
        Dim phTop = stripTop + (2.0F * scale)
        Dim phBarH = Math.Clamp(stripHeight * 0.46F, 18.0F * scale, 24.0F * scale)
        Dim phBarBottom = stripTop + stripHeight - (2.0F * scale)
        Dim phBarTop = phBarBottom - phBarH

        If _openUtauPhonemes.Count > 0 Then
            Using fillPaint As New SKPaint With {.Color = New SKColor(&H3B, &HA6, &HD9, 88), .Style = SKPaintStyle.Fill, .IsAntialias = True},
                  errPaint As New SKPaint With {.Color = New SKColor(&HE0, &H50, &H50, 110), .Style = SKPaintStyle.Fill, .IsAntialias = True},
                  edgePaint As New SKPaint With {.Color = New SKColor(&H5B, &HC0, &HF0, 220), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.25F * scale, .IsAntialias = True},
                  errEdge As New SKPaint With {.Color = New SKColor(&HFF, &H4E, &H4E), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.4F * scale, .IsAntialias = True},
                  onsetPaint As New SKPaint With {.Color = New SKColor(&HE0, &H52, &H8A), .StrokeWidth = 1.5F * scale},
                  dotFill As New SKPaint With {.Color = New SKColor(&H18, &H18, &H1B), .Style = SKPaintStyle.Fill, .IsAntialias = True},
                  aliasTxt As New SKPaint With {.Color = New SKColor(&HE2, &HE6, &HEC), .TextSize = 10.0F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
                  aliasBg As New SKPaint With {.Color = New SKColor(&H23, &H23, &H27, 220), .Style = SKPaintStyle.Fill}

                Dim lastTextEndX As Single = Single.NegativeInfinity
                Dim raiseText As Boolean = False

                For Each ph In _openUtauPhonemes
                    Dim startTick = ph.PositionTicks - (ph.PreutterMs * ticksPerMs)
                    Dim endTick = ph.EndTicks - (ph.TailIntrudeMs * ticksPerMs) + (ph.TailOverlapMs * ticksPerMs)
                    Dim xStart = TickToX(startTick)
                    Dim xOnset = TickToX(ph.PositionTicks)
                    Dim xOvr = TickToX(startTick + (ph.OverlapMs * ticksPerMs))
                    Dim xEnd = TickToX(endTick)
                    Dim xTailIn = TickToX(ph.EndTicks - (ph.TailIntrudeMs * ticksPerMs))
                    If xEnd < KeyColumnWidth - 80 OrElse xStart > width + 80 Then Continue For

                    ' Clamp geometry so fast notes stay razor-sharp
                    Dim clampedOvr = Math.Clamp(xOvr, xStart, Math.Max(xStart, xEnd))
                    Dim clampedTail = Math.Clamp(xTailIn, clampedOvr, Math.Max(clampedOvr, xEnd))

                    ' Filled trapezoid body matching OpenUtau's blue phoneme strip
                    Using p As New SKPath()
                        p.MoveTo(xStart, phBarBottom)
                        p.LineTo(clampedOvr, phBarTop)
                        p.LineTo(clampedTail, phBarTop)
                        p.LineTo(xEnd, phBarBottom)
                        p.Close()
                        canvas.DrawPath(p, If(ph.HasError, errPaint, fillPaint))
                        canvas.DrawPath(p, If(ph.HasError, errEdge, edgePaint))
                    End Using

                    ' Vertical pink phoneme onset line (exact OpenUtau visual cue)
                    canvas.DrawLine(xOnset, phBarTop, xOnset, phBarBottom, onsetPaint)

                    ' Hollow blue crossfade anchor circles (OpenUtau PhonemeCanvas interactive handle dots!)
                    Dim phIdx = _openUtauPhonemes.IndexOf(ph)
                    Dim isPreActive = (_hoveredPhHandleIdx = phIdx AndAlso _hoveredPhHandleKind = 1) OrElse (_dragPhNote IsNot Nothing AndAlso _dragPhKind = 1 AndAlso String.Equals(_dragPhNote.Id, ph.NoteId, StringComparison.Ordinal))
                    Dim isOvrActive = (_hoveredPhHandleIdx = phIdx AndAlso _hoveredPhHandleKind = 2) OrElse (_dragPhNote IsNot Nothing AndAlso _dragPhKind = 2 AndAlso String.Equals(_dragPhNote.Id, ph.NoteId, StringComparison.Ordinal))
                    Dim dotR = 3.0F * scale
                    Using activeRing As New SKPaint With {.Color = SKColors.White, .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.8F * scale, .IsAntialias = True}
                        canvas.DrawCircle(xStart, phBarBottom, If(isPreActive, dotR + 1.2F * scale, dotR), dotFill)
                        canvas.DrawCircle(xStart, phBarBottom, If(isPreActive, dotR + 1.2F * scale, dotR), If(isPreActive, activeRing, If(ph.HasError, errEdge, edgePaint)))
                        canvas.DrawCircle(clampedOvr, phBarTop, If(isOvrActive, dotR + 1.2F * scale, dotR), dotFill)
                        canvas.DrawCircle(clampedOvr, phBarTop, If(isOvrActive, dotR + 1.2F * scale, dotR), If(isOvrActive, activeRing, If(ph.HasError, errEdge, edgePaint)))
                    End Using

                    ' Alternating raised/lowered alias label (exact PhonemeUIRender.AliasPosition logic!)
                    If Not String.IsNullOrEmpty(ph.AliasName) Then
                        Dim tw = aliasTxt.MeasureText(ph.AliasName) + (6.0F * scale)
                        If xOnset < lastTextEndX Then
                            raiseText = Not raiseText
                        Else
                            raiseText = False
                        End If
                        Dim textY = If(raiseText, phTop + (9.0F * scale), phBarTop - (3.5F * scale))
                        Dim bgRect As New SKRect(xOnset - 2.0F * scale, textY - (10.0F * scale), xOnset + tw - 2.0F * scale, textY + (2.5F * scale))
                        canvas.DrawRoundRect(New SKRoundRect(bgRect, 2.0F * scale, 2.0F * scale), aliasBg)
                        canvas.DrawText(ph.AliasName, xOnset + 1.0F * scale, textY, aliasTxt)
                        lastTextEndX = bgRect.Right + 2.0F * scale
                    End If
                Next
            End Using
        Else
            Using hintTxt As New SKPaint With {.Color = New SKColor(&H78, &H7A, &H82), .TextSize = 10.0F * scale, .IsAntialias = True, .Typeface = _cjkTypeface}
                canvas.DrawText("Select a singer and press Play (or change phonemizer) to populate OpenUtau phonemes & waveform.", KeyColumnWidth + 10.0F * scale, phBarBottom - (7.0F * scale), hintTxt)
            End Using
        End If

        canvas.Restore()
    End Sub

    Private Function HitTestPhonemeHandle(px As SKPoint, stripTop As Single, stripHeight As Single, ByRef hitIdx As Integer, ByRef hitKind As Integer) As PhonemeSnapshot
        hitIdx = -1
        hitKind = 0
        If Not _showEnvelopeStrip OrElse _openUtauPhonemes.Count = 0 Then Return Nothing
        If px.Y < stripTop - (4.0F * GetDpiScale()) OrElse px.Y > stripTop + stripHeight + (4.0F * GetDpiScale()) Then Return Nothing

        Dim scale = GetDpiScale()
        Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0
        Dim phBarH = Math.Clamp(stripHeight * 0.46F, 18.0F * scale, 24.0F * scale)
        Dim phBarBottom = stripTop + stripHeight - (2.0F * scale)
        Dim phBarTop = phBarBottom - phBarH
        Dim hitR = 9.0F * scale

        For i = 0 To _openUtauPhonemes.Count - 1
            Dim ph = _openUtauPhonemes(i)
            Dim startTick = ph.PositionTicks - (ph.PreutterMs * ticksPerMs)
            Dim endTick = ph.EndTicks - (ph.TailIntrudeMs * ticksPerMs) + (ph.TailOverlapMs * ticksPerMs)
            Dim xStart = TickToX(startTick)
            Dim xOvr = Math.Clamp(TickToX(startTick + (ph.OverlapMs * ticksPerMs)), xStart, Math.Max(xStart, TickToX(endTick)))

            If Math.Abs(px.X - xStart) <= hitR AndAlso Math.Abs(px.Y - phBarBottom) <= hitR Then
                hitIdx = i
                hitKind = 1 ' Preutterance
                Return ph
            ElseIf Math.Abs(px.X - xOvr) <= hitR AndAlso Math.Abs(px.Y - phBarTop) <= hitR Then
                hitIdx = i
                hitKind = 2 ' Voice Overlap
                Return ph
            End If
        Next
        Return Nothing
    End Function

    Private Function FindOwnerNoteForPhoneme(ph As PhonemeSnapshot) As UtatteNote
        If ph Is Nothing OrElse _activeGroup Is Nothing Then Return Nothing
        If Not String.IsNullOrEmpty(ph.NoteId) Then
            Dim exact = _activeGroup.Notes.FirstOrDefault(Function(n) String.Equals(n.Id, ph.NoteId, StringComparison.Ordinal))
            If exact IsNot Nothing Then Return exact
        End If
        Return _activeGroup.Notes.Where(Function(n) Not n.IsRest).OrderBy(Function(n) Math.Abs(n.Position - ph.PositionTicks)).FirstOrDefault()
    End Function

    Private Function HandlePhonemeMouseDown(px As SKPoint, stripTop As Single, stripHeight As Single, isRightClick As Boolean) As Boolean
        If Not _showEnvelopeStrip OrElse _openUtauPhonemes.Count = 0 Then Return False
        Dim idx As Integer = -1
        Dim kind As Integer = 0
        Dim hitPh = HitTestPhonemeHandle(px, stripTop, stripHeight, idx, kind)

        If isRightClick AndAlso px.Y >= stripTop AndAlso px.Y <= stripTop + stripHeight Then
            Dim targetPh = _openUtauPhonemes.FirstOrDefault(Function(p)
                                                                Dim tpm = (_project.Tempo * 480.0) / 60000.0
                                                                Dim xs = TickToX(p.PositionTicks - p.PreutterMs * tpm)
                                                                Dim xe = TickToX(p.EndTicks)
                                                                Return px.X >= xs AndAlso px.X <= xe
                                                            End Function)
            Dim owner = FindOwnerNoteForPhoneme(targetPh)
            If owner IsNot Nothing Then
                Dim menu As New ContextMenu()
                Dim miReset As New MenuItem With {.Header = $"Reset Preutter / Overlap ({targetPh.AliasName}) to oto.ini"}
                AddHandler miReset.Click, Sub()
                                              PushUndo()
                                              owner.PreUtterance = Nothing
                                              owner.VoiceOverlap = Nothing
                                              RefreshOpenUtauPhonemesAsync()
                                              PianoRollCanvas.InvalidateVisual()
                                          End Sub
                menu.Items.Add(miReset)
                menu.IsOpen = True
                Return True
            End If
        End If

        If hitPh Is Nothing OrElse kind = 0 Then Return False
        Dim ownerNote = FindOwnerNoteForPhoneme(hitPh)
        If ownerNote Is Nothing Then Return False

        PushUndo()
        _dragPhNote = ownerNote
        _dragPhKind = kind
        _dragPhOnsetTick = hitPh.PositionTicks
        _dragPhStartTick = CLng(Math.Round(hitPh.PositionTicks - (hitPh.PreutterMs * ((_project.Tempo * 480.0) / 60000.0))))
        _hoveredPhHandleIdx = idx
        _hoveredPhHandleKind = kind
        PianoRollCanvas.CaptureMouse()
        PianoRollCanvas.Cursor = Cursors.SizeWE
        Return True
    End Function

    Private Sub HandlePhonemeMouseMove(px As SKPoint, stripTop As Single, stripHeight As Single)
        Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0
        If _dragPhNote IsNot Nothing AndAlso _dragPhKind <> 0 Then
            Dim curTick = XToTick(px.X)
            If _dragPhKind = 1 Then
                Dim newPre = Math.Clamp((_dragPhOnsetTick - curTick) / ticksPerMs, 0.0, 500.0)
                _dragPhNote.PreUtterance = Math.Round(newPre, 1)
                TxtStatus.Text = $"Preutter: {newPre:F1} ms"
            ElseIf _dragPhKind = 2 Then
                Dim newOvr = Math.Clamp((curTick - _dragPhStartTick) / ticksPerMs, 0.0, 400.0)
                _dragPhNote.VoiceOverlap = Math.Round(newOvr, 1)
                TxtStatus.Text = $"Overlap: {newOvr:F1} ms"
            End If
            ' Mirror live on cached snapshot so handle tracks mouse smoothly before async refresh completes
            Dim snap = _openUtauPhonemes.FirstOrDefault(Function(p) String.Equals(p.NoteId, _dragPhNote.Id, StringComparison.Ordinal))
            If snap IsNot Nothing Then
                If _dragPhKind = 1 AndAlso _dragPhNote.PreUtterance.HasValue Then snap.PreutterMs = _dragPhNote.PreUtterance.Value
                If _dragPhKind = 2 AndAlso _dragPhNote.VoiceOverlap.HasValue Then snap.OverlapMs = _dragPhNote.VoiceOverlap.Value
            End If
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
            Return
        End If

        Dim hIdx As Integer = -1
        Dim hKind As Integer = 0
        HitTestPhonemeHandle(px, stripTop, stripHeight, hIdx, hKind)
        If hIdx <> _hoveredPhHandleIdx OrElse hKind <> _hoveredPhHandleKind Then
            _hoveredPhHandleIdx = hIdx
            _hoveredPhHandleKind = hKind
            PianoRollCanvas.Cursor = If(hKind <> 0, Cursors.SizeWE, Cursors.Arrow)
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub HandlePhonemeMouseUp()
        If _dragPhNote Is Nothing Then Return
        _dragPhNote = Nothing
        _dragPhKind = 0
        PianoRollCanvas.ReleaseMouseCapture()
        PianoRollCanvas.Cursor = Cursors.Arrow
        RefreshOpenUtauPhonemesAsync()
    End Sub
End Class
