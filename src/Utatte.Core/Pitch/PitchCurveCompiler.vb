Imports System.Globalization
Imports Utatte.Core.Models

Namespace Pitch
    Public Structure PitchPoint
        Public Property TimeMs As Double
        ''' <summary>Offset in semitones*10 (UTAU PBY unit: 10 = 1 semitone, 1 = 10 cents).</summary>
        Public Property OffsetDeciSemitones As Double
        ''' <summary>Curve type: "" / "s" (sine), "r" (ease-out), "j" (ease-in), "l" (linear).</summary>
        Public Property CurveType As String

        Public Sub New(timeMs As Double, offsetDeciSemitones As Double, curveType As String)
            Me.TimeMs = timeMs
            Me.OffsetDeciSemitones = offsetDeciSemitones
            Me.CurveType = If(curveType, String.Empty)
        End Sub
    End Structure

    ''' <summary>
    ''' Parses and evaluates classic UTAU Mode2 (PBS/PBW/PBY/PBM/VBR) and Mode1
    ''' (Pitches/PBStart) pitch data into cents arrays for resamplers and visual drawing.
    ''' </summary>
    Public NotInheritable Class PitchCurveCompiler
        Public Shared Function ParseMode2Points(note As UtatteNote) As List(Of PitchPoint)
            Dim result As New List(Of PitchPoint)()
            If note Is Nothing OrElse String.IsNullOrWhiteSpace(note.PBS) Then Return result

            Dim pbsParts = note.PBS.Split({";"c, ","c}, StringSplitOptions.RemoveEmptyEntries)
            If pbsParts.Length = 0 Then Return result
            Dim startMs = ParseD(pbsParts(0), 0.0)
            Dim startY = If(pbsParts.Length >= 2, ParseD(pbsParts(1), 0.0), 0.0)
            result.Add(New PitchPoint(startMs, startY, String.Empty))

            If String.IsNullOrWhiteSpace(note.PBW) Then Return result
            Dim pbw = note.PBW.Split(","c)
            Dim pby = If(String.IsNullOrEmpty(note.PBY), Array.Empty(Of String)(), note.PBY.Split(","c))
            Dim pbm = If(String.IsNullOrEmpty(note.PBM), Array.Empty(Of String)(), note.PBM.Split(","c))

            Dim t = startMs
            For i = 0 To pbw.Length - 1
                Dim widthMs = Math.Max(0.0, ParseD(pbw(i), 0.0))
                t += widthMs
                Dim y = If(i < pby.Length, ParseD(pby(i), 0.0), 0.0)
                Dim curve = If(i < pbm.Length, pbm(i).Trim().ToLowerInvariant(), String.Empty)
                result.Add(New PitchPoint(t, y, curve))
            Next

            Return result
        End Function

        Public Shared Sub SaveMode2Points(note As UtatteNote, points As IReadOnlyList(Of PitchPoint))
            If note Is Nothing Then Return
            If points Is Nothing OrElse points.Count = 0 Then
                note.PBS = String.Empty
                note.PBW = String.Empty
                note.PBY = String.Empty
                note.PBM = String.Empty
                Return
            End If

            ' Keep points strictly ordered by TimeMs (matching OpenUtau UPitch.SortData)
            Dim ordered = points.OrderBy(Function(p) p.TimeMs).ToList()
            note.PBS = $"{ordered(0).TimeMs.ToString("0.#", CultureInfo.InvariantCulture)};{ordered(0).OffsetDeciSemitones.ToString("0.#", CultureInfo.InvariantCulture)}"
            If ordered.Count = 1 Then
                note.PBW = String.Empty
                note.PBY = String.Empty
                note.PBM = String.Empty
                Return
            End If

            Dim widths As New List(Of String)(ordered.Count - 1)
            Dim ys As New List(Of String)(ordered.Count - 1)
            Dim curves As New List(Of String)(ordered.Count - 1)
            For i = 1 To ordered.Count - 1
                Dim w = Math.Max(0.0, ordered(i).TimeMs - ordered(i - 1).TimeMs)
                widths.Add(w.ToString("0.#", CultureInfo.InvariantCulture))
                ys.Add(ordered(i).OffsetDeciSemitones.ToString("0.#", CultureInfo.InvariantCulture))
                curves.Add(If(ordered(i).CurveType, String.Empty))
            Next

            note.PBW = String.Join(",", widths)
            note.PBY = String.Join(",", ys)
            note.PBM = String.Join(",", curves)
        End Sub

        ''' <summary>
        ''' Classic UTAU / OpenUtau Mode2 snapFirst rule: when a note touches the previous
        ''' note and its first pitch point sits at 0.0 (unmodified), it snaps to the
        ''' previous note's pitch so the UST's own PBS/PBW portamento glides smoothly
        ''' instead of stepping like a staircase. Never alters notes after rests or notes
        ''' with explicit non-zero starting Y offsets.
        ''' </summary>
        Public Shared Function ParseMode2PointsWithSnap(note As UtatteNote,
                                                        Optional prevNote As UtatteNote = Nothing) As List(Of PitchPoint)
            Dim pts = ParseMode2Points(note)
            If pts.Count >= 2 AndAlso prevNote IsNot Nothing AndAlso Not prevNote.IsRest Then
                Dim gapTicks = Math.Abs(note.Position - (prevNote.Position + prevNote.Duration))
                If gapTicks <= 40L AndAlso prevNote.NoteNum <> note.NoteNum AndAlso Math.Abs(pts(0).OffsetDeciSemitones) < 0.001 Then
                    pts(0) = New PitchPoint(pts(0).TimeMs, (prevNote.NoteNum - note.NoteNum) * 10.0, pts(0).CurveType)
                End If
            End If
            Return pts
        End Function

        ''' <summary>
        ''' Samples a note's pitch bend (in cents) at classic UTAU spacing (5ms / 96 ticks).
        ''' Supports Mode1 (raw Pitches CSV), Mode2 (PBS/PBW/PBY/PBM), and VBR vibrato.
        ''' startOffsetMs lets audio engines align negative PBS / preutterance accurately
        ''' relative to the note's bar onset (t = 0 ms).
        ''' </summary>
        Public Shared Function SampleNoteCents(note As UtatteNote,
                                               durationMs As Double,
                                               pitchMode As PitchMode,
                                               Optional stepMs As Double = 5.0,
                                               Optional startOffsetMs As Double = 0.0,
                                               Optional noteDurationMs As Double = -1.0,
                                               Optional prevNote As UtatteNote = Nothing) As Integer()
            If note Is Nothing OrElse durationMs <= 0 OrElse stepMs <= 0 Then Return Array.Empty(Of Integer)()
            Dim count = Math.Max(1, CInt(Math.Ceiling(durationMs / stepMs)))
            Dim cents(count - 1) As Integer
            Dim effNoteDur = If(noteDurationMs > 0, noteDurationMs, durationMs)

            If pitchMode = PitchMode.Mode1 AndAlso Not String.IsNullOrWhiteSpace(note.Pitches) Then
                Dim raw = note.Pitches.Split(","c)
                For i = 0 To Math.Min(count - 1, raw.Length - 1)
                    cents(i) = CInt(Math.Round(ParseD(raw(i), 0.0)))
                Next
                Return cents
            End If

            Dim pts = ParseMode2PointsWithSnap(note, prevNote)
            If pts.Count >= 2 Then
                For i = 0 To count - 1
                    Dim t = startOffsetMs + (i * stepMs)
                    cents(i) = CInt(Math.Round(EvaluateMode2(pts, t) * 10.0)) ' deci-semitone -> cents
                Next
            End If

            ' Apply classic VBR vibrato if configured: len%,periodMs,depthCents,in%,out%,phase%,height%
            If Not String.IsNullOrWhiteSpace(note.VBR) Then
                ApplyVibrato(cents, effNoteDur, stepMs, note.VBR, startOffsetMs)
            End If

            Return cents
        End Function

        ''' <summary>
        ''' Direct translation of OpenUtau.Core/Util/MusicMath.cs InterpolateShape.
        ''' Maps UTAU PBM strings ("", "io" = SinEasingInOut, "r"/"o" = SinEasingOut,
        ''' "j"/"i" = SinEasingIn, "l" = Linear, "s" = SinEasingInOut for smooth classic parity).
        ''' </summary>
        Public Shared Function InterpolateShape(x0 As Double, x1 As Double, y0 As Double, y1 As Double, x As Double, shape As String) As Double
            Const ep As Double = 0.001
            If x1 - x0 < ep Then Return y1
            Dim u = Math.Clamp((x - x0) / (x1 - x0), 0.0, 1.0)
            Select Case If(shape, String.Empty).Trim().ToLowerInvariant()
                Case "r", "o"
                    Return y0 + (y1 - y0) * Math.Sin(u * Math.PI * 0.5)
                Case "j", "i"
                    Return y0 + (y1 - y0) * (1.0 - Math.Cos(u * Math.PI * 0.5))
                Case "l"
                    Return y0 + (y1 - y0) * u
                Case Else ' "", "s", "io", "sp"
                    Return y0 + (y1 - y0) * (1.0 - Math.Cos(u * Math.PI)) * 0.5
            End Select
        End Function

        ''' <summary>
        ''' Direct translation of OpenUtau.Core/Render/RenderPhrase.cs:250-326.
        ''' Computes continuous absolute MIDI pitch (in cents, e.g. 6000 = C4) for a connected
        ''' phrase of touching notes by starting from base note tones + vibrato and ADDING
        ''' each note's Mode2 pitch delta (pitch - basePitch). Eliminates 90-degree truncation
        ''' walls when one note's PBS overlaps the previous note's tail!
        ''' </summary>
        Public Shared Function SamplePhrasePitchCents(phraseNotes As IReadOnlyList(Of UtatteNote),
                                                      tempo As Double,
                                                      pitchMode As PitchMode,
                                                      stepTicks As Double,
                                                      ByRef outStartTick As Double) As Double()
            If phraseNotes Is Nothing OrElse phraseNotes.Count = 0 OrElse stepTicks <= 0 Then
                outStartTick = 0
                Return Array.Empty(Of Double)()
            End If
            Dim ticksPerMs = (Math.Max(20.0, tempo) * 480.0) / 60000.0
            Dim firstStart = CDbl(phraseNotes(0).Position)
            Dim lastEnd = CDbl(phraseNotes(phraseNotes.Count - 1).Position + phraseNotes(phraseNotes.Count - 1).Duration)
            Dim leadTick = firstStart
            If pitchMode = PitchMode.Mode2 Then
                Dim firstPts = ParseMode2Points(phraseNotes(0))
                If firstPts.Count > 0 AndAlso firstPts(0).TimeMs < 0.0 Then
                    leadTick = Math.Min(leadTick, firstStart + firstPts(0).TimeMs * ticksPerMs)
                End If
            End If
            outStartTick = leadTick
            Dim count = Math.Max(2, CInt(Math.Ceiling((lastEnd - leadTick) / stepTicks)) + 1)
            Dim pitches(count - 1) As Double

            ' 1. Base note tones (exact RenderPhrase.cs:248-259)
            Dim idx = 0
            For Each note In phraseNotes
                Dim noteEnd = note.Position + note.Duration
                While outStartTick + idx * stepTicks < noteEnd AndAlso idx < count
                    pitches(idx) = note.NoteNum * 100.0
                    idx += 1
                End While
            Next
            idx = Math.Max(1, idx)
            While idx < count
                pitches(idx) = pitches(idx - 1)
                idx += 1
            End While

            ' 2. Vibrato overlay (exact RenderPhrase.cs:261-274)
            For Each note In phraseNotes
                If String.IsNullOrWhiteSpace(note.VBR) Then Continue For
                Dim durMs = Math.Max(20.0, note.Duration / ticksPerMs)
                Dim startIdx = Math.Max(0, CInt(Math.Ceiling((note.Position - outStartTick) / stepTicks)))
                Dim endIdx = Math.Min(count, CInt(Math.Floor((note.Position + note.Duration - outStartTick) / stepTicks)))
                If endIdx <= startIdx Then Continue For
                Dim vibDelta(endIdx - startIdx - 1) As Integer
                ApplyVibrato(vibDelta, durMs, stepTicks / ticksPerMs, note.VBR, ((outStartTick + startIdx * stepTicks) - note.Position) / ticksPerMs)
                For i = 0 To vibDelta.Length - 1
                    pitches(startIdx + i) += vibDelta(i)
                Next
            Next

            ' 3. Additive Mode2 pitch point deltas (exact RenderPhrase.cs:276-332)
            If pitchMode = PitchMode.Mode2 Then
                For ni = 0 To phraseNotes.Count - 1
                    Dim note = phraseNotes(ni)
                    Dim prevNote = If(ni > 0, phraseNotes(ni - 1), Nothing)
                    Dim rawPts = ParseMode2PointsWithSnap(note, prevNote)
                    If rawPts.Count < 2 Then Continue For

                    ' Convert ms-relative points to tick-absolute points in cents
                    Dim absPts As New List(Of (X As Double, Y As Double, Shape As String))(rawPts.Count + 2)
                    For Each rp In rawPts
                        absPts.Add((note.Position + rp.TimeMs * ticksPerMs, note.NoteNum * 100.0 + rp.OffsetDeciSemitones * 10.0, rp.CurveType))
                    Next
                    ' Auto-extend head/tail flat anchors (exact RenderPhrase.cs:290-297)
                    If ni = 0 AndAlso absPts(0).X > outStartTick Then
                        absPts.Insert(0, (outStartTick, absPts(0).Y, ""))
                    ElseIf absPts(0).X > note.Position Then
                        absPts.Insert(0, (note.Position, absPts(0).Y, ""))
                    End If
                    Dim noteEnd = CDbl(note.Position + note.Duration)
                    If absPts(absPts.Count - 1).X < noteEnd Then
                        absPts.Add((noteEnd, absPts(absPts.Count - 1).Y, ""))
                    End If

                    Dim pIdx = Math.Max(0, CInt(Math.Floor((absPts(0).X - outStartTick) / stepTicks)))
                    For i = 0 To absPts.Count - 2
                        Dim p0 = absPts(i)
                        Dim p1 = absPts(i + 1)
                        ' Use p1's shape if classic UTAU PBM is stored per-target-point, else p0's shape
                        Dim segShape = If(Not String.IsNullOrEmpty(p1.Shape), p1.Shape, p0.Shape)
                        Dim x = outStartTick + pIdx * stepTicks
                        While x < p1.X AndAlso pIdx < count
                            If x >= p0.X Then
                                Dim pitchVal = InterpolateShape(p0.X, p1.X, p0.Y, p1.Y, x, segShape)
                                Dim basePitch = If(prevNote IsNot Nothing AndAlso x < prevNote.Position + prevNote.Duration,
                                                   prevNote.NoteNum * 100.0,
                                                   note.NoteNum * 100.0)
                                pitches(pIdx) += pitchVal - basePitch
                            End If
                            pIdx += 1
                            x = outStartTick + pIdx * stepTicks
                        End While
                    Next
                Next
            End If
            Return pitches
        End Function

        Private Shared Function EvaluateMode2(pts As List(Of PitchPoint), timeMs As Double) As Double
            If timeMs <= pts(0).TimeMs Then Return pts(0).OffsetDeciSemitones
            If timeMs >= pts(pts.Count - 1).TimeMs Then Return pts(pts.Count - 1).OffsetDeciSemitones

            For i = 1 To pts.Count - 1
                Dim a = pts(i - 1)
                Dim b = pts(i)
                If timeMs <= b.TimeMs Then
                    Dim shape = If(Not String.IsNullOrEmpty(b.CurveType), b.CurveType, a.CurveType)
                    Return InterpolateShape(a.TimeMs, b.TimeMs, a.OffsetDeciSemitones, b.OffsetDeciSemitones, timeMs, shape)
                End If
            Next
            Return 0.0
        End Function

        Private Shared Sub ApplyVibrato(cents As Integer(), durationMs As Double, stepMs As Double, vbr As String, Optional startOffsetMs As Double = 0.0)
            Dim p = vbr.Split(","c)
            If p.Length < 3 Then Return
            Dim lenPct = Math.Clamp(ParseD(p(0), 65.0), 0.0, 100.0)
            Dim periodMs = Math.Max(10.0, ParseD(p(1), 180.0))
            Dim depthCents = ParseD(p(2), 35.0)
            Dim inPct = If(p.Length >= 4, Math.Clamp(ParseD(p(3), 20.0), 0.0, 100.0), 20.0)
            Dim outPct = If(p.Length >= 5, Math.Clamp(ParseD(p(4), 20.0), 0.0, 100.0), 20.0)
            Dim phasePct = If(p.Length >= 6, ParseD(p(5), 0.0), 0.0)
            Dim heightPct = If(p.Length >= 7, ParseD(p(6), 0.0), 0.0)

            Dim vibLenMs = durationMs * (lenPct / 100.0)
            If vibLenMs <= 1.0 Then Return
            Dim vibStartMs = durationMs - vibLenMs
            Dim fadeInMs = vibLenMs * (inPct / 100.0)
            Dim fadeOutMs = vibLenMs * (outPct / 100.0)

            For i = 0 To cents.Length - 1
                Dim t = startOffsetMs + (i * stepMs)
                If t < vibStartMs OrElse t > durationMs Then Continue For
                Dim localT = t - vibStartMs
                Dim env = 1.0
                If fadeInMs > 0 AndAlso localT < fadeInMs Then
                    env = localT / fadeInMs
                End If
                If fadeOutMs > 0 AndAlso (vibLenMs - localT) < fadeOutMs Then
                    env = Math.Min(env, Math.Max(0.0, (vibLenMs - localT) / fadeOutMs))
                End If

                Dim phase = (localT / periodMs + phasePct / 100.0) * 2.0 * Math.PI
                Dim offset = depthCents * (heightPct / 100.0)
                cents(i) += CInt(Math.Round((Math.Sin(phase) * depthCents + offset) * env))
            Next
        End Sub

        Public Shared Function EnsureDefaultMode2Curve(note As UtatteNote, prevNoteNum As Integer) As List(Of PitchPoint)
            Dim pts = ParseMode2Points(note)
            If pts.Count >= 2 Then Return pts
            Dim deltaDeci = Math.Clamp((prevNoteNum - note.NoteNum) * 10.0, -240.0, 240.0)
            pts = New List(Of PitchPoint) From {
                New PitchPoint(-40.0, deltaDeci, String.Empty),
                New PitchPoint(40.0, 0.0, "s")
            }
            SaveMode2Points(note, pts)
            Return pts
        End Function

        Private Shared Function ParseD(s As String, fallback As Double) As Double
            Dim v As Double
            If Double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, v) Then Return v
            Return fallback
        End Function
    End Class
End Namespace
