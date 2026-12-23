Imports SkiaSharp
Imports Utatte.Core.Models

Partial Class MainWindow
    Private Enum VibratoDragKind
        None = 0
        Start = 1
        FadeIn = 2
        FadeOut = 3
        Depth = 4
        Period = 5
        Shift = 6
    End Enum

    Private Structure VibratoParams
        Public Length As Double   ' 0..100 (% of note duration)
        Public Period As Double   ' 5..500 (ms)
        Public Depth As Double    ' 5..200 (cents)
        Public FadeIn As Double   ' 0..100 (% of vibrato length)
        Public FadeOut As Double  ' 0..100 (% of vibrato length)
        Public Shift As Double    ' 0..100 (% of period)
        Public Drift As Double    ' -100..100 (% of depth)
        Public ExtraTail As String ' preserves optional 8th+ UST fields if any

        Public ReadOnly Property NormalizedStart As Double
            Get
                Return 1.0 - (Length / 100.0)
            End Get
        End Property
    End Structure

    Private _vibDragKind As VibratoDragKind = VibratoDragKind.None
    Private _vibDragNote As UtatteNote
    Private _vibDragStartTick As Double
    Private _vibDragInitialShift As Double

    Private Const DefaultVbrString As String = "65,180,35,20,20,0,0"

    ' ═══ Parse / Format classic UTAU VBR (7 fields) ════════════════
    Private Shared Function ParseVbr(vbr As String) As VibratoParams
        Dim vp As New VibratoParams With {.Length = 0, .Period = 180, .Depth = 35, .FadeIn = 20, .FadeOut = 20, .Shift = 0, .Drift = 0}
        If String.IsNullOrWhiteSpace(vbr) Then Return vp
        Dim parts = vbr.Split(","c)
        Dim val As Double
        If parts.Length > 0 AndAlso Double.TryParse(parts(0), val) Then vp.Length = Math.Clamp(val, 0.0, 100.0)
        If parts.Length > 1 AndAlso Double.TryParse(parts(1), val) Then vp.Period = Math.Clamp(val, 5.0, 500.0)
        If parts.Length > 2 AndAlso Double.TryParse(parts(2), val) Then vp.Depth = Math.Clamp(val, 5.0, 200.0)
        If parts.Length > 3 AndAlso Double.TryParse(parts(3), val) Then vp.FadeIn = Math.Clamp(val, 0.0, 100.0)
        If parts.Length > 4 AndAlso Double.TryParse(parts(4), val) Then vp.FadeOut = Math.Clamp(val, 0.0, 100.0)
        If parts.Length > 5 AndAlso Double.TryParse(parts(5), val) Then vp.Shift = Math.Clamp(val, 0.0, 100.0)
        If parts.Length > 6 AndAlso Double.TryParse(parts(6), val) Then vp.Drift = Math.Clamp(val, -100.0, 100.0)
        If parts.Length > 7 Then
            vp.ExtraTail = "," & String.Join(",", parts.Skip(7))
        End If
        If vp.FadeIn + vp.FadeOut > 100.0 Then
            vp.FadeOut = Math.Max(0.0, 100.0 - vp.FadeIn)
        End If
        Return vp
    End Function

    Private Shared Function FormatVbr(vp As VibratoParams) As String
        If vp.Length <= 0.01 Then Return String.Empty
        Return $"{vp.Length:0.#},{vp.Period:0.#},{vp.Depth:0.#},{vp.FadeIn:0.#},{vp.FadeOut:0.#},{vp.Shift:0.#},{vp.Drift:0.#}{vp.ExtraTail}"
    End Function

    ' ═══ Exact OpenUtau UVibrato coordinate math (UNote.cs) ════════
    Private Function TickToneToCanvasPt(tick As Double, tone As Double, rollTop As Single) As SKPoint
        Return New SKPoint(TickToX(tick), CSng(rollTop + (_topMidiNote - tone) * _rowHeight))
    End Function

    Private Function GetVibratoTicksPerMs() As Double
        Return (Math.Max(20.0, _project.Tempo) * _project.Resolution) / 60000.0
    End Function

    Private Function GetVibratoControlPoints(n As UtatteNote, vp As VibratoParams, rollTop As Single) As (TogglePt As SKPoint, StartPt As SKPoint, InPt As SKPoint, OutPt As SKPoint, EndPt As SKPoint, PeriodStartPt As SKPoint, PeriodEndPt As SKPoint)
        Dim scale = GetDpiScale()
        Dim nStart = vp.NormalizedStart
        Dim dur = CDbl(Math.Max(1L, n.Duration))
        Dim pos = CDbl(n.Position)
        Dim baseTone = CDbl(n.NoteNum)

        ' Exact OpenUtau UVibrato offsets: toggle at tone-1.5 (x-10px), envelope base at tone-3,
        ' top at tone-3+depth/50, period bar at tone-3.5
        Dim togglePt = TickToneToCanvasPt(pos + dur, baseTone + 0.5, rollTop)
        togglePt.X -= 10.0F * scale
        togglePt.Y = CSng(rollTop + (_topMidiNote - n.NoteNum + 1.0) * _rowHeight + (6.0F * scale))

        Dim envBaseY = baseTone - 2.0 ' sits neatly below note bottom (note bottom = NoteNum - 1)
        Dim envTopY = envBaseY + (vp.Depth / 50.0) * 0.65

        Dim startTick = pos + dur * nStart
        Dim inTick = pos + dur * (nStart + (vp.Length / 100.0) * (vp.FadeIn / 100.0))
        Dim outTick = pos + dur * (1.0 - (vp.Length / 100.0) * (vp.FadeOut / 100.0))
        Dim endTick = pos + dur

        Dim periodTick = vp.Period * GetVibratoTicksPerMs()
        Dim shiftTick = periodTick * (vp.Shift / 100.0)
        Dim pStartTick = startTick + shiftTick
        Dim pEndTick = pStartTick + periodTick

        Dim startPt = TickToneToCanvasPt(startTick, envBaseY, rollTop)
        Dim inPt = TickToneToCanvasPt(inTick, envTopY, rollTop)
        Dim outPt = TickToneToCanvasPt(outTick, envTopY, rollTop)
        Dim endPt = TickToneToCanvasPt(endTick, envBaseY, rollTop)
        Dim periodStartPt = TickToneToCanvasPt(pStartTick, envBaseY - 0.5, rollTop)
        Dim periodEndPt = TickToneToCanvasPt(pEndTick, envBaseY - 0.5, rollTop)

        Return (togglePt, startPt, inPt, outPt, endPt, periodStartPt, periodEndPt)
    End Function

    ' ═══ Draw Vibrato Toggle (~) + Full OpenUtau Control Widget ════
    Private Sub DrawOpenUtauVibratoControls(canvas As SKCanvas, width As Single, rollTop As Single)
        If Not _showVibratoBadges OrElse _activeGroup Is Nothing Then Return
        Dim scale = GetDpiScale()
        Dim handleR = 3.2F * scale
        Dim barH = Math.Max(6.0F * scale, _rowHeight / 3.0F)

        For Each n In _activeGroup.Notes
            If n.IsRest Then Continue For
            Dim noteLeft = TickToX(n.Position)
            Dim noteRight = TickToX(n.Position + n.Duration)
            If noteRight < KeyColumnWidth - 80 OrElse noteLeft > width + 80 Then Continue For

            Dim vp = ParseVbr(n.VBR)
            Dim hasVib = (vp.Length > 0.01)
            Dim pts = GetVibratoControlPoints(n, vp, rollTop)

            ' 1. Toggle icon (~) — hollow muted when OFF, solid vibrant accent when ON
            Dim col = If(hasVib, New SKColor(&HE0, &H52, &H8A), New SKColor(&H80, &H84, &H90, 145))
            Using vibP As New SKPaint With {.Color = col, .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.4F * scale, .IsAntialias = True},
                  p As New SKPath()
                Dim bx = pts.TogglePt.X - (7.0F * scale)
                Dim by = pts.TogglePt.Y
                p.MoveTo(bx, by)
                p.LineTo(bx + 2.8F * scale, by - 2.6F * scale)
                p.LineTo(bx + 6.2F * scale, by + 2.6F * scale)
                p.LineTo(bx + 9.6F * scale, by - 2.6F * scale)
                p.LineTo(bx + 12.6F * scale, by + 1.5F * scale)
                p.LineTo(bx + 14.8F * scale, by)
                canvas.DrawPath(p, vibP)
            End Using

            If Not hasVib Then Continue For

            ' Match OpenUtau NotesCanvas.cs:439 — ALWAYS show vibrato envelope & period controls
            ' on every note that has vibrato (including imported .ust tracks!).
            ' Only show the text readout when selected or actively dragging to keep crowded choruses clean.
            Dim isSelected = _selectedNotes.Contains(n) OrElse (n Is _vibDragNote)

            ' 2. Envelope trapezoid (start -> fadeIn -> fadeOut -> end) + 3 draggable dots
            Dim lineCol = New SKColor(&HBA, &HC2, &HD0, 225)
            Dim activeCol = New SKColor(&H37, &H94, &HFF)
            Using envPaint As New SKPaint With {.Color = lineCol, .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.3F * scale, .IsAntialias = True},
                  depthPaint As New SKPaint With {.Color = If(_vibDragNote Is n AndAlso _vibDragKind = VibratoDragKind.Depth, activeCol, lineCol), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.8F * scale, .IsAntialias = True},
                  dotFill As New SKPaint With {.Color = New SKColor(&HE0, &H52, &H8A), .Style = SKPaintStyle.Fill, .IsAntialias = True},
                  dotRim As New SKPaint With {.Color = SKColors.White, .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.0F * scale, .IsAntialias = True},
                  boxPaint As New SKPaint With {.Color = New SKColor(&H22, &H22, &H26, 175), .Style = SKPaintStyle.Fill},
                  lblPaint As New SKPaint With {.Color = New SKColor(&HD4, &HD8, &HDE), .TextSize = 9.0F * scale, .IsAntialias = True, .Typeface = _cjkTypeface}

                canvas.DrawLine(pts.StartPt, pts.InPt, envPaint)
                canvas.DrawLine(pts.InPt, pts.OutPt, depthPaint)
                canvas.DrawLine(pts.OutPt, pts.EndPt, envPaint)

                ' Subtle fill inside trapezoid
                Using trapPath As New SKPath(),
                      trapFill As New SKPaint With {.Color = New SKColor(&HE0, &H52, &H8A, 34), .Style = SKPaintStyle.Fill}
                    trapPath.MoveTo(pts.StartPt)
                    trapPath.LineTo(pts.InPt)
                    trapPath.LineTo(pts.OutPt)
                    trapPath.LineTo(pts.EndPt)
                    trapPath.Close()
                    canvas.DrawPath(trapPath, trapFill)
                End Using

                ' Draggable Start / Fade-In / Fade-Out dots
                For Each dPt In {pts.StartPt, pts.InPt, pts.OutPt}
                    canvas.DrawCircle(dPt, handleR, dotFill)
                    canvas.DrawCircle(dPt, handleR, dotRim)
                Next

                ' 3. OpenUtau Period / Phase bar (drag body = Phase Shift, drag right edge = Period/Freq)
                Dim pLeft = pts.PeriodStartPt.X
                Dim pRight = Math.Max(pLeft + 8.0F * scale, pts.PeriodEndPt.X)
                Dim pTop = pts.PeriodStartPt.Y - (barH * 0.5F)
                Dim pRect As New SKRect(pLeft, pTop, pRight, pTop + barH)
                canvas.DrawRoundRect(New SKRoundRect(pRect, 1.5F * scale, 1.5F * scale), boxPaint)
                envPaint.Color = If(_vibDragNote Is n AndAlso (_vibDragKind = VibratoDragKind.Period OrElse _vibDragKind = VibratoDragKind.Shift), activeCol, lineCol)
                canvas.DrawRoundRect(New SKRoundRect(pRect, 1.5F * scale, 1.5F * scale), envPaint)
                ' Right edge grab handle line (Period / Frequency)
                canvas.DrawLine(pRight - 2.0F * scale, pTop + 1.0F, pRight - 2.0F * scale, pTop + barH - 1.0F, depthPaint)

                ' Compact live parameter readout next to the control box (only when selected or dragging)
                If isSelected Then
                    Dim hz = 1000.0 / Math.Max(5.0, vp.Period)
                    Dim readout = $"L:{vp.Length:0}% · D:{vp.Depth:0}¢ · {vp.Period:0}ms ({hz:0.0}Hz)"
                    canvas.DrawText(readout, pRight + (6.0F * scale), pTop + barH - (1.0F * scale), lblPaint)
                End If
            End Using
        Next
    End Sub

    ' ═══ OpenUtau HitTestVibrato (NotesViewModelHitTest.cs:424) ════
    Private Function HandleVibratoMouseDown(px As SKPoint, rollTop As Single) As Boolean
        If Not _showVibratoBadges OrElse _activeGroup Is Nothing Then Return False
        Dim scale = GetDpiScale()
        Dim dotTol = 7.0F * scale
        Dim barH = Math.Max(6.0F * scale, _rowHeight / 3.0F)

        For Each n In _activeGroup.Notes
            If n.IsRest Then Continue For
            Dim vp = ParseVbr(n.VBR)
            Dim hasVib = (vp.Length > 0.01)
            Dim pts = GetVibratoControlPoints(n, vp, rollTop)

            ' 1. Toggle badge (~) — click enables/disables AND selects note so controls appear immediately!
            Dim toggleDistX = Math.Abs(px.X - pts.TogglePt.X)
            Dim toggleDistY = Math.Abs(px.Y - pts.TogglePt.Y)
            If toggleDistX <= (11.0F * scale) AndAlso toggleDistY <= (7.0F * scale) Then
                PushUndo()
                If hasVib Then
                    n.VBR = String.Empty
                    TxtStatus.Text = "Vibrato OFF."
                Else
                    n.VBR = DefaultVbrString
                    SelectSingleNote(n)
                    TxtStatus.Text = "Vibrato ON — drag dots (Length / Fade-In / Fade-Out), top bar (Depth), or bottom bar (Shift / Period)."
                End If
                PopulateInspector()
                RefreshNotePropsDrawer()
                PianoRollCanvas.InvalidateVisual()
                Return True
            End If

            ' 2. Interactive handles (active on ANY note with vibrato, matching OpenUtau NotesViewModelHitTest.cs:424!)
            If Not hasVib Then Continue For

            Dim kind = VibratoDragKind.None
            If DistSq(px, pts.StartPt) <= dotTol * dotTol Then
                kind = VibratoDragKind.Start
            ElseIf DistSq(px, pts.InPt) <= dotTol * dotTol Then
                kind = VibratoDragKind.FadeIn
            ElseIf DistSq(px, pts.OutPt) <= dotTol * dotTol Then
                kind = VibratoDragKind.FadeOut
            ElseIf Math.Abs(px.Y - pts.InPt.Y) <= (6.0F * scale) AndAlso px.X >= pts.InPt.X AndAlso px.X <= pts.OutPt.X Then
                kind = VibratoDragKind.Depth
            ElseIf Math.Abs(px.Y - pts.PeriodEndPt.Y) <= Math.Max(6.0F * scale, barH * 0.65F) Then
                Dim pLeft = pts.PeriodStartPt.X
                Dim pRight = Math.Max(pLeft + 8.0F * scale, pts.PeriodEndPt.X)
                If Math.Abs(px.X - pRight) <= (6.0F * scale) Then
                    kind = VibratoDragKind.Period
                ElseIf px.X >= pLeft AndAlso px.X <= pRight Then
                    kind = VibratoDragKind.Shift
                End If
            End If

            If kind <> VibratoDragKind.None Then
                PushUndo()
                SelectSingleNote(n)
                _vibDragKind = kind
                _vibDragNote = n
                _vibDragStartTick = XToTick(px.X)
                _vibDragInitialShift = vp.Shift
                PianoRollCanvas.CaptureMouse()
                PianoRollCanvas.InvalidateVisual()
                Return True
            End If
        Next
        Return False
    End Function

    Private Function HandleVibratoMouseMove(px As SKPoint, rollTop As Single) As Boolean
        If _vibDragKind = VibratoDragKind.None OrElse _vibDragNote Is Nothing Then Return False
        Dim n = _vibDragNote
        Dim vp = ParseVbr(n.VBR)
        Dim dur = CDbl(Math.Max(1L, n.Duration))
        Dim tick = XToTick(px.X)
        Dim ticksPerMs = GetVibratoTicksPerMs()
        Dim vibTick = Math.Max(1.0, (vp.Length / 100.0) * dur)
        Dim startTick = n.Position + dur - vibTick

        Select Case _vibDragKind
            Case VibratoDragKind.Start
                vp.Length = Math.Clamp(100.0 - 100.0 * (tick - n.Position) / dur, 5.0, 100.0)
                TxtStatus.Text = $"Vibrato Length: {vp.Length:0}%"
            Case VibratoDragKind.FadeIn
                vp.FadeIn = Math.Clamp((tick - startTick) / vibTick * 100.0, 0.0, 100.0)
                If vp.FadeIn + vp.FadeOut > 100.0 Then vp.FadeOut = 100.0 - vp.FadeIn
                TxtStatus.Text = $"Vibrato Fade-In: {vp.FadeIn:0}%"
            Case VibratoDragKind.FadeOut
                vp.FadeOut = Math.Clamp((n.Position + dur - tick) / vibTick * 100.0, 0.0, 100.0)
                If vp.FadeIn + vp.FadeOut > 100.0 Then vp.FadeIn = 100.0 - vp.FadeOut
                TxtStatus.Text = $"Vibrato Fade-Out: {vp.FadeOut:0}%"
            Case VibratoDragKind.Depth
                Dim envBaseY = n.NoteNum - 2.0
                Dim cursorTone = _topMidiNote - ((px.Y - rollTop) / Math.Max(1.0F, _rowHeight))
                Dim newDepth = ((cursorTone - envBaseY) / 0.65) * 50.0
                vp.Depth = Math.Clamp(newDepth, 5.0, 200.0)
                TxtStatus.Text = $"Vibrato Depth (Amplitude): {vp.Depth:0.0} cents"
            Case VibratoDragKind.Period
                Dim pointerMs = (tick - startTick) / Math.Max(0.0001, ticksPerMs)
                Dim newPeriod = pointerMs / (1.0 + vp.Shift / 100.0)
                vp.Period = Math.Clamp(newPeriod, 5.0, 500.0)
                Dim hz = 1000.0 / vp.Period
                TxtStatus.Text = $"Vibrato Period: {vp.Period:0.0} ms ({hz:0.0} Hz)"
            Case VibratoDragKind.Shift
                Dim periodTick = Math.Max(1.0, vp.Period * ticksPerMs)
                Dim deltaShift = ((tick - _vibDragStartTick) / periodTick) * 100.0
                vp.Shift = Math.Clamp(_vibDragInitialShift + deltaShift, 0.0, 100.0)
                TxtStatus.Text = $"Vibrato Phase Shift: {vp.Shift:0}%"
        End Select

        n.VBR = FormatVbr(vp)
        PopulateInspector()
        RefreshNotePropsDrawer()
        PianoRollCanvas.InvalidateVisual()
        Return True
    End Function

    Private Sub HandleVibratoMouseUp()
        If _vibDragKind <> VibratoDragKind.None Then
            _vibDragKind = VibratoDragKind.None
            _vibDragNote = Nothing
            PianoRollCanvas.ReleaseMouseCapture()
            PianoRollCanvas.Cursor = Cursors.Arrow
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Function UpdateVibratoHoverCursor(px As SKPoint, rollTop As Single) As Boolean
        If Not _showVibratoBadges OrElse _activeGroup Is Nothing Then Return False
        Dim scale = GetDpiScale()
        Dim dotTol = 7.0F * scale
        Dim barH = Math.Max(6.0F * scale, _rowHeight / 3.0F)

        For Each n In _activeGroup.Notes
            If n.IsRest OrElse String.IsNullOrWhiteSpace(n.VBR) Then Continue For
            Dim vp = ParseVbr(n.VBR)
            Dim pts = GetVibratoControlPoints(n, vp, rollTop)
            If DistSq(px, pts.StartPt) <= dotTol * dotTol OrElse DistSq(px, pts.InPt) <= dotTol * dotTol OrElse DistSq(px, pts.OutPt) <= dotTol * dotTol Then
                PianoRollCanvas.Cursor = Cursors.SizeWE
                Return True
            End If
            If Math.Abs(px.Y - pts.InPt.Y) <= (6.0F * scale) AndAlso px.X >= pts.InPt.X AndAlso px.X <= pts.OutPt.X Then
                PianoRollCanvas.Cursor = Cursors.SizeNS
                Return True
            End If
            If Math.Abs(px.Y - pts.PeriodEndPt.Y) <= Math.Max(6.0F * scale, barH * 0.65F) Then
                Dim pLeft = pts.PeriodStartPt.X
                Dim pRight = Math.Max(pLeft + 8.0F * scale, pts.PeriodEndPt.X)
                If Math.Abs(px.X - pRight) <= (6.0F * scale) OrElse (px.X >= pLeft AndAlso px.X <= pRight) Then
                    PianoRollCanvas.Cursor = Cursors.SizeWE
                    Return True
                End If
            End If
        Next
        Return False
    End Function

    Private Shared Function DistSq(a As SKPoint, b As SKPoint) As Single
        Dim dx = a.X - b.X
        Dim dy = a.Y - b.Y
        Return dx * dx + dy * dy
    End Function
End Class