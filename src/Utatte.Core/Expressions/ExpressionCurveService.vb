Imports System.Text
Imports Utatte.Core.Models

Namespace Expressions
    ''' <summary>
    ''' Evaluates OpenUtau-compatible expressions across all three OpenUtau types:
    ''' Curve (DYN/PITD/GENC/BREC/TENC/VOIC), Numerical per-phoneme stems
    ''' (VEL/VOL/MOD/ATK/DEC/GEN/BRE/LPF/ALT/SHFT), and Options matrices (CLR/ENG/DIR).
    ''' Includes OpenUtau UCurve interval=5 snapping and RDP simplification.
    ''' </summary>
    Public NotInheritable Class ExpressionCurveService
        Public Const CurveIntervalTicks As Long = 5L

        Public Shared ReadOnly Property DefaultPinnedAbbreviations As String() = {"dyn", "pitd", "mod", "clr", "eng", "vel"}

        Public Shared ReadOnly Property SupportedAbbreviations As String() = {
            "dyn", "pitd", "mod", "clr", "eng", "vel",
            "vol", "atk", "dec", "gen", "bre", "lpf", "alt", "dir", "shft",
            "genc", "brec", "tenc", "voic"
        }

        Public Shared Function GetExpressionKind(abbr As String) As ExpressionType
            Select Case If(abbr, String.Empty).Trim().ToLowerInvariant()
                Case "dyn", "pitd", "pit", "genc", "brec", "tenc", "voic"
                    Return ExpressionType.Curve
                Case "clr", "eng", "dir"
                    Return ExpressionType.Options
                Case Else
                    Return ExpressionType.Numerical
            End Select
        End Function

        Public Shared Function GetShortLabel(abbr As String) As String
            Select Case If(abbr, String.Empty).Trim().ToLowerInvariant()
                Case "pitd", "pit" : Return "PITD"
                Case "genc" : Return "GENC"
                Case "brec" : Return "BREC"
                Case "tenc" : Return "TENC"
                Case "voic" : Return "VOIC"
                Case Else : Return If(abbr, String.Empty).Trim().ToUpperInvariant()
            End Select
        End Function

        Public Shared Function GetDisplayName(abbr As String) As String
            Select Case If(abbr, String.Empty).ToLowerInvariant()
                Case "dyn" : Return "DYN (Dynamics curve)"
                Case "pitd", "pit" : Return "PITD (Pitch deviation)"
                Case "mod" : Return "MOD (Modulation)"
                Case "clr" : Return "CLR (Voice Color)"
                Case "eng" : Return "ENG (Resampler Engine)"
                Case "vel" : Return "VEL (Velocity)"
                Case "vol" : Return "VOL (Volume)"
                Case "atk" : Return "ATK (Attack)"
                Case "dec" : Return "DEC (Decay)"
                Case "gen" : Return "GEN (Gender / g)"
                Case "bre" : Return "BRE (Breath / B)"
                Case "lpf" : Return "LPF (Tone / H)"
                Case "alt" : Return "ALT (Alternate)"
                Case "dir" : Return "DIR (Direct)"
                Case "shft" : Return "SHFT (Tone shift)"
                Case "genc" : Return "GENC (Gender curve)"
                Case "brec" : Return "BREC (Breath curve)"
                Case "tenc" : Return "TENC (Tension curve)"
                Case "voic" : Return "VOIC (Voicing curve)"
                Case Else : Return abbr.ToUpperInvariant()
            End Select
        End Function

        Public Shared Function GetRange(abbr As String) As (Min As Double, Max As Double, DefaultVal As Double)
            Select Case If(abbr, String.Empty).ToLowerInvariant()
                Case "dyn" : Return (-240.0, 120.0, 0.0)
                Case "pitd", "pit" : Return (-1200.0, 1200.0, 0.0)
                Case "mod" : Return (0.0, 100.0, 0.0)
                Case "vel" : Return (0.0, 200.0, 100.0)
                Case "vol" : Return (0.0, 200.0, 100.0)
                Case "atk" : Return (0.0, 200.0, 100.0)
                Case "dec" : Return (0.0, 100.0, 0.0)
                Case "gen", "genc" : Return (-100.0, 100.0, 0.0)
                Case "bre" : Return (0.0, 100.0, 0.0)
                Case "brec" : Return (-100.0, 100.0, 0.0)
                Case "lpf" : Return (0.0, 100.0, 0.0)
                Case "alt" : Return (0.0, 16.0, 0.0)
                Case "dir" : Return (0.0, 1.0, 0.0)
                Case "shft" : Return (-36.0, 36.0, 0.0)
                Case "tenc" : Return (-100.0, 100.0, 0.0)
                Case "voic" : Return (0.0, 100.0, 100.0)
                Case Else : Return (0.0, 100.0, 0.0)
            End Select
        End Function

        Public Shared Function GetNoteNumericalValue(note As UtatteNote, abbr As String) As Double
            If note Is Nothing Then Return GetRange(abbr).DefaultVal
            Dim key = If(abbr, String.Empty).Trim().ToLowerInvariant()
            Select Case key
                Case "vel" : Return note.Velocity
                Case "vol" : Return note.Intensity
                Case "mod" : Return note.Modulation
                Case Else
                    Dim val As Double
                    If note.Expressions IsNot Nothing AndAlso note.Expressions.TryGetValue(key, val) Then
                        Return val
                    End If
                    Return GetRange(key).DefaultVal
            End Select
        End Function

        Public Shared Sub SetNoteNumericalValue(note As UtatteNote, abbr As String, value As Double)
            If note Is Nothing OrElse String.IsNullOrWhiteSpace(abbr) Then Return
            Dim key = abbr.Trim().ToLowerInvariant()
            Dim r = GetRange(key)
            Dim clamped = Math.Clamp(value, r.Min, r.Max)
            Select Case key
                Case "vel" : note.Velocity = CInt(Math.Round(clamped))
                Case "vol" : note.Intensity = CInt(Math.Round(clamped))
                Case "mod" : note.Modulation = CInt(Math.Round(clamped))
                Case Else
                    If note.Expressions Is Nothing Then note.Expressions = New Dictionary(Of String, Double)(StringComparer.OrdinalIgnoreCase)
                    If Math.Abs(clamped - r.DefaultVal) < 0.001 Then
                        note.Expressions.Remove(key)
                    Else
                        note.Expressions(key) = clamped
                    End If
            End Select
        End Sub

        Public Shared Sub SetPoint(group As NoteGroup, abbr As String, tick As Long, value As Double)
            If group Is Nothing OrElse String.IsNullOrWhiteSpace(abbr) Then Return
            Dim key = abbr.ToLowerInvariant()
            Dim curve As ExpressionCurve = Nothing
            If Not group.Curves.TryGetValue(key, curve) Then
                curve = New ExpressionCurve With {.Abbr = key}
                group.Curves(key) = curve
            End If

            Dim range = GetRange(key)
            Dim snappedTick = Math.Max(0L, CLng(Math.Round(tick / CDbl(CurveIntervalTicks))) * CurveIntervalTicks)
            Dim clamped = Math.Clamp(value, range.Min, range.Max)
            Dim existingIdx = curve.Points.FindIndex(Function(p) p.Tick = snappedTick)
            If existingIdx >= 0 Then
                curve.Points(existingIdx) = New CurvePoint(snappedTick, clamped)
            Else
                curve.Points.Add(New CurvePoint(snappedTick, clamped))
                curve.Points = curve.Points.OrderBy(Function(p) p.Tick).ToList()
            End If
        End Sub

        ''' <summary>
        ''' OpenUtau UCurve.Set equivalent: smoothly replaces vertices between lastTick and tick
        ''' snapped to 5-tick intervals so freehand drags never leave jagged zigzag spikes.
        ''' </summary>
        Public Shared Sub SetSpan(group As NoteGroup, abbr As String, tick As Long, value As Double, lastTick As Long)
            If group Is Nothing OrElse String.IsNullOrWhiteSpace(abbr) Then Return
            Dim key = abbr.ToLowerInvariant()
            Dim curve As ExpressionCurve = Nothing
            If Not group.Curves.TryGetValue(key, curve) Then
                curve = New ExpressionCurve With {.Abbr = key}
                group.Curves(key) = curve
            End If

            Dim range = GetRange(key)
            Dim x = Math.Max(0L, CLng(Math.Round(tick / CDbl(CurveIntervalTicks))) * CurveIntervalTicks)
            Dim lx = Math.Max(0L, CLng(Math.Round(lastTick / CDbl(CurveIntervalTicks))) * CurveIntervalTicks)
            Dim y = Math.Clamp(value, range.Min, range.Max)

            If x = lx Then
                SetPoint(group, key, x, y)
                Return
            End If

            Dim lo = Math.Min(x, lx)
            Dim hi = Math.Max(x, lx)
            Dim leftY = Sample(group, key, Math.Max(0L, lo - CurveIntervalTicks))
            Dim rightY = Sample(group, key, hi + CurveIntervalTicks)
            curve.Points.RemoveAll(Function(p) p.Tick > lo AndAlso p.Tick < hi)
            If lo >= CurveIntervalTicks AndAlso Not curve.Points.Any(Function(p) p.Tick = lo - CurveIntervalTicks) Then
                curve.Points.Add(New CurvePoint(lo - CurveIntervalTicks, leftY))
            End If
            If Not curve.Points.Any(Function(p) p.Tick = hi + CurveIntervalTicks) Then
                curve.Points.Add(New CurvePoint(hi + CurveIntervalTicks, rightY))
            End If
            SetPoint(group, key, x, y)
        End Sub

        Public Shared Sub ClearRange(group As NoteGroup, abbr As String, startTick As Long, endTick As Long)
            If group Is Nothing OrElse String.IsNullOrWhiteSpace(abbr) Then Return
            Dim key = abbr.ToLowerInvariant()
            Dim curve As ExpressionCurve = Nothing
            If Not group.Curves.TryGetValue(key, curve) Then Return
            Dim lo = Math.Min(startTick, endTick)
            Dim hi = Math.Max(startTick, endTick)
            curve.Points.RemoveAll(Function(p) p.Tick >= lo AndAlso p.Tick <= hi)
        End Sub

        ''' <summary>
        ''' OpenUtau UCurve.Simplify equivalent (Ramer–Douglas–Peucker decimation).
        ''' </summary>
        Public Shared Sub SimplifyCurve(group As NoteGroup, abbr As String)
            If group Is Nothing OrElse String.IsNullOrWhiteSpace(abbr) Then Return
            Dim key = abbr.ToLowerInvariant()
            Dim curve As ExpressionCurve = Nothing
            If Not group.Curves.TryGetValue(key, curve) OrElse curve.Points.Count < 3 Then Return

            Dim range = GetRange(key)
            Dim tolerance = Math.Min(5.0, (range.Max - range.Min) * 0.005)
            Dim pts = curve.Points.OrderBy(Function(p) p.Tick).ToList()
            Dim keep As New List(Of Integer) From {0, pts.Count - 1}
            SimplifyRecursive(pts, 0, pts.Count - 1, tolerance, keep)
            keep.Sort()

            Dim simplified As New List(Of CurvePoint)(keep.Count)
            For Each idx In keep
                simplified.Add(pts(idx))
            Next
            curve.Points = simplified
        End Sub

        Private Shared Sub SimplifyRecursive(pts As List(Of CurvePoint), first As Integer, last As Integer, tolerance As Double, keep As List(Of Integer))
            If last <= first + 1 Then Return
            Dim maxDist = 0.0
            Dim maxIdx = -1
            Dim a = pts(first)
            Dim b = pts(last)
            Dim dx = CDbl(b.Tick - a.Tick)
            Dim dy = b.Value - a.Value
            Dim denom = Math.Sqrt(dx * dx + dy * dy)
            If denom < 0.0001 Then Return

            For i = first + 1 To last - 1
                Dim p = pts(i)
                Dim area2 = Math.Abs(dx * (a.Value - p.Value) - (a.Tick - p.Tick) * dy)
                Dim dist = area2 / denom
                If dist > maxDist Then
                    maxDist = dist
                    maxIdx = i
                End If
            Next

            If maxDist > tolerance AndAlso maxIdx > first AndAlso maxIdx < last Then
                keep.Add(maxIdx)
                SimplifyRecursive(pts, first, maxIdx, tolerance, keep)
                SimplifyRecursive(pts, maxIdx, last, tolerance, keep)
            End If
        End Sub

        Public Shared Function Sample(group As NoteGroup, abbr As String, tick As Long) As Double
            Dim range = GetRange(abbr)
            If group Is Nothing Then Return range.DefaultVal
            Dim curve As ExpressionCurve = Nothing
            If Not group.Curves.TryGetValue(abbr.ToLowerInvariant(), curve) OrElse curve.Points.Count = 0 Then
                Return range.DefaultVal
            End If

            Dim pts = curve.Points
            If tick <= pts(0).Tick Then Return pts(0).Value
            If tick >= pts(pts.Count - 1).Tick Then Return pts(pts.Count - 1).Value

            For i = 1 To pts.Count - 1
                Dim a = pts(i - 1)
                Dim b = pts(i)
                If tick <= b.Tick Then
                    Dim span = b.Tick - a.Tick
                    If span <= 0 Then Return b.Value
                    Dim u = (tick - a.Tick) / CDbl(span)
                    Return a.Value + (b.Value - a.Value) * u
                End If
            Next
            Return range.DefaultVal
        End Function

        ''' <summary>
        ''' Merges curve-sampled classic flags (g, B, H) onto an existing flag string
        ''' without overwriting unrelated user flags.
        ''' </summary>
        Public Shared Function ApplyCurvesToFlags(baseFlags As String, group As NoteGroup, sampleTick As Long) As String
            Dim sb As New StringBuilder(If(baseFlags, String.Empty))
            If group Is Nothing Then Return sb.ToString()

            If group.Curves.ContainsKey("gen") Then
                Dim g = CInt(Math.Round(Sample(group, "gen", sampleTick)))
                If g <> 0 AndAlso Not sb.ToString().Contains("g") Then
                    sb.Append($"g{g}")
                End If
            End If
            If group.Curves.ContainsKey("bre") Then
                Dim b = CInt(Math.Round(Sample(group, "bre", sampleTick)))
                If b > 0 AndAlso Not sb.ToString().Contains("B") Then
                    sb.Append($"B{b}")
                End If
            End If
            If group.Curves.ContainsKey("lpf") Then
                Dim h = CInt(Math.Round(Sample(group, "lpf", sampleTick)))
                If h > 0 AndAlso Not sb.ToString().Contains("H") Then
                    sb.Append($"H{h}")
                End If
            End If
            Return sb.ToString()
        End Function
    End Class
End Namespace
