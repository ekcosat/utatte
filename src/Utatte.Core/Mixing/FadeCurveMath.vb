Imports Utatte.Core.Models

Namespace Mixing
    ''' <summary>
    ''' Shared audio envelope mathematics used identically by both the NAudio mixer DSP
    ''' and the SkiaSharp Audio Edit / Arranger canvases (guaranteed WYSIWYG parity).
    ''' </summary>
    Public NotInheritable Class FadeCurveMath
        ''' <summary>
        ''' Evaluates normalized fade gain in [0..1] for progress t in [0..1] (0 = silent, 1 = full).
        ''' For fade-out, pass (1.0 - t).
        ''' </summary>
        Public Shared Function EvaluateFadeGain(t As Double, curve As FadeCurveType, Optional tension As Double = 0.0) As Double
            Dim x = Math.Clamp(t, 0.0, 1.0)
            If x <= 0.0 Then Return 0.0
            If x >= 1.0 Then Return 1.0

            Dim baseGain As Double
            Select Case curve
                Case FadeCurveType.Logarithmic
                    baseGain = Math.Pow(x, 0.38)
                Case FadeCurveType.Exponential
                    baseGain = Math.Pow(x, 2.5)
                Case FadeCurveType.SCurve
                    baseGain = 0.5 - (0.5 * Math.Cos(Math.PI * x))
                Case FadeCurveType.EqualPower
                    baseGain = Math.Sin(x * (Math.PI * 0.5))
                Case Else ' Linear
                    baseGain = x
            End Select

            Dim ten = Math.Clamp(tension, -1.0, 1.0)
            If Math.Abs(ten) > 0.001 Then
                ' Positive tension bends convex (Log / faster rise); negative bends concave (Exp / slower rise)
                Dim warpExp = Math.Pow(3.2, -ten)
                baseGain = Math.Pow(Math.Clamp(baseGain, 0.0, 1.0), warpExp)
            End If

            Return Math.Clamp(baseGain, 0.0, 1.0)
        End Function

        Public Shared Function GetCurveDisplayName(curve As FadeCurveType) As String
            Select Case curve
                Case FadeCurveType.Linear : Return "Linear"
                Case FadeCurveType.Logarithmic : Return "Logarithmic"
                Case FadeCurveType.Exponential : Return "Exponential"
                Case FadeCurveType.SCurve : Return "S-Curve"
                Case FadeCurveType.EqualPower : Return "Equal Power"
                Case Else : Return "Linear"
            End Select
        End Function

        Public Shared Function EvaluatePiecewiseLinear(points As IReadOnlyList(Of CurvePoint),
                                                       localMs As Double,
                                                       defaultValue As Double,
                                                       minVal As Double,
                                                       maxVal As Double) As Double
            If points Is Nothing OrElse points.Count = 0 Then Return defaultValue
            If points.Count = 1 Then Return Math.Clamp(points(0).Value, minVal, maxVal)

            If localMs <= points(0).Tick Then Return Math.Clamp(points(0).Value, minVal, maxVal)
            Dim last = points(points.Count - 1)
            If localMs >= last.Tick Then Return Math.Clamp(last.Value, minVal, maxVal)

            ' Binary search for enclosing segment
            Dim lo = 0
            Dim hi = points.Count - 2
            While lo <= hi
                Dim mid = (lo + hi) \ 2
                Dim p0 = points(mid)
                Dim p1 = points(mid + 1)
                If localMs < p0.Tick Then
                    hi = mid - 1
                ElseIf localMs > p1.Tick Then
                    lo = mid + 1
                Else
                    Dim span = Math.Max(1.0, CDbl(p1.Tick - p0.Tick))
                    Dim alpha = Math.Clamp((localMs - p0.Tick) / span, 0.0, 1.0)
                    Return Math.Clamp(p0.Value + (p1.Value - p0.Value) * alpha, minVal, maxVal)
                End If
            End While
            Return defaultValue
        End Function

        ''' <summary>
        ''' Computes smooth negative gain reduction (in dB, clamped [DepthDb..0]) from a
        ''' hop-sampled RMS envelope (linear amplitude 0..1+). Supports lookahead, ratio,
        ''' max depth clamp, attack, hold, and release ballistics.
        ''' </summary>
        Public Shared Function ComputeSidechainEnvelopeDb(rmsLevels As IReadOnlyList(Of Single),
                                                          hopMs As Double,
                                                          settings As SidechainDuckSettings) As Single()
            If rmsLevels Is Nothing OrElse rmsLevels.Count = 0 Then Return Array.Empty(Of Single)()
            Dim n = rmsLevels.Count
            Dim result(n - 1) As Single
            If settings Is Nothing OrElse Not settings.Enabled Then Return result

            Dim safeHop = Math.Max(0.5, hopMs)
            Dim threshDb = Math.Clamp(settings.ThresholdDb, -60.0, 0.0)
            Dim maxDepthDb = Math.Clamp(settings.DepthDb, -24.0, 0.0)
            Dim ratio = Math.Clamp(settings.Ratio, 1.0, 20.0)
            If maxDepthDb >= -0.01 OrElse ratio <= 1.01 Then Return result

            Dim lookaheadHops = CInt(Math.Round(Math.Clamp(settings.LookaheadMs, 0.0, 50.0) / safeHop))
            Dim holdHops = CInt(Math.Round(Math.Clamp(settings.HoldMs, 0.0, 500.0) / safeHop))
            Dim attackCoeff = If(settings.AttackMs <= 0.5, 0.0, Math.Exp(-safeHop / Math.Max(0.5, settings.AttackMs)))
            Dim releaseCoeff = If(settings.ReleaseMs <= 0.5, 0.0, Math.Exp(-safeHop / Math.Max(0.5, settings.ReleaseMs)))

            Dim slope = 1.0 - (1.0 / ratio)
            Dim currentGrDb As Double = 0.0 ' negative or 0
            Dim holdCounter As Integer = 0

            For i = 0 To n - 1
                Dim srcIdx = Math.Min(n - 1, i + lookaheadHops)
                Dim rms = Math.Max(0.000001, CDbl(rmsLevels(srcIdx)))
                Dim levelDb = 20.0 * Math.Log10(rms)

                Dim targetGrDb As Double = 0.0
                If levelDb > threshDb Then
                    Dim overDb = levelDb - threshDb
                    targetGrDb = Math.Max(maxDepthDb, -(overDb * slope))
                    holdCounter = holdHops
                ElseIf holdCounter > 0 Then
                    targetGrDb = currentGrDb
                    holdCounter -= 1
                End If

                ' Attack (going more negative) vs Release (returning toward 0)
                If targetGrDb < currentGrDb Then
                    currentGrDb = targetGrDb + (currentGrDb - targetGrDb) * attackCoeff
                Else
                    currentGrDb = targetGrDb + (currentGrDb - targetGrDb) * releaseCoeff
                End If

                If Math.Abs(currentGrDb) < 0.01 Then currentGrDb = 0.0
                result(i) = CSng(Math.Clamp(currentGrDb, maxDepthDb, 0.0))
            Next

            Return result
        End Function
    End Class
End Namespace
