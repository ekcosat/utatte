Imports System.Windows.Interop

Partial Class MainWindow
    Private Const WmMouseHWheel As Integer = &H20E
    Private _hwndSource As HwndSource
    Private _pianoWheelYAccum As Double = 0.0
    Private _arrangeWheelYAccum As Double = 0.0

    Protected Overrides Sub OnSourceInitialized(e As EventArgs)
        MyBase.OnSourceInitialized(e)
        Dim helper As New WindowInteropHelper(Me)
        _hwndSource = HwndSource.FromHwnd(helper.Handle)
        If _hwndSource IsNot Nothing Then
            _hwndSource.AddHook(AddressOf TrackpadWndProc)
        End If
    End Sub

    Private Sub DetachTrackpadHook()
        If _hwndSource IsNot Nothing Then
            _hwndSource.RemoveHook(AddressOf TrackpadWndProc)
            _hwndSource = Nothing
        End If
    End Sub

    ''' <summary>
    ''' Intercepts Windows WM_MOUSEHWHEEL (0x020E) so two-finger left/right trackpad
    ''' swipes pan the Piano Roll, Tracks Overview, and Audio Waveform Editor natively.
    ''' WPF does not raise MouseWheel for horizontal trackpad gestures by default.
    ''' </summary>
    Private Function TrackpadWndProc(hwnd As IntPtr, msg As Integer, wParam As IntPtr, lParam As IntPtr, ByRef handled As Boolean) As IntPtr
        If msg = WmMouseHWheel Then
            Dim hiWord As Integer = CInt((wParam.ToInt64() >> 16) And &HFFFFL)
            Dim rawDelta As Integer = If(hiWord >= 32768, hiWord - 65536, hiWord)
            If rawDelta <> 0 Then
                If IsCursorInsideElement(PianoRollCanvas) AndAlso CanvasHost.Visibility = Visibility.Visible Then
                    ScrollPianoRollHorizontal(rawDelta)
                    handled = True
                ElseIf IsCursorInsideElement(ArrangementCanvas) AndAlso ArrangementHost.Visibility = Visibility.Visible Then
                    ScrollArrangementHorizontal(rawDelta)
                    handled = True
                ElseIf IsCursorInsideElement(AudioWaveformCanvas) AndAlso AudioEditorHost.Visibility = Visibility.Visible Then
                    ScrollAudioHorizontal(rawDelta)
                    handled = True
                End If
            End If
        End If
        Return IntPtr.Zero
    End Function

    Private Function IsCursorInsideElement(el As FrameworkElement) As Boolean
        If el Is Nothing OrElse Not el.IsVisible Then Return False
        Try
            Dim screenPt = GetCursorScreenPos()
            Dim localPt = el.PointFromScreen(screenPt)
            Return localPt.X >= 0 AndAlso localPt.Y >= 0 AndAlso localPt.X <= el.ActualWidth AndAlso localPt.Y <= el.ActualHeight
        Catch
            Return False
        End Try
    End Function

    <Runtime.InteropServices.StructLayout(Runtime.InteropServices.LayoutKind.Sequential)>
    Private Structure NativePoint
        Public X As Integer
        Public Y As Integer
    End Structure

    <Runtime.InteropServices.DllImport("user32.dll")>
    Private Shared Function GetCursorPos(ByRef lpPoint As NativePoint) As Boolean
    End Function

    Private Shared Function GetCursorScreenPos() As Point
        Dim pt As NativePoint
        GetCursorPos(pt)
        Return New Point(pt.X, pt.Y)
    End Function

    ''' <summary>
    ''' Smooth trackpad-friendly horizontal pan (positive delta = swipe/scroll right).
    ''' </summary>
    Private Sub ScrollPianoRollHorizontal(delta As Double)
        Dim scale = Math.Max(0.15F, _pixelsPerTick)
        Dim tickStep = (delta / 120.0) * (110.0 / scale)
        _scrollTicks = Math.Max(0.0F, CSng(_scrollTicks + tickStep))
        UpdateHorizontalScrollRanges()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    ''' <summary>
    ''' Smooth continuous sub-pixel vertical pan (zero snapping to integer note rows!).
    ''' Works identically on both mouse wheels and Windows Precision Trackpads.
    ''' </summary>
    Private Sub ScrollPianoRollVertical(delta As Double)
        Dim noteDelta = (delta / 120.0) * 1.6
        _topMidiNote = Math.Clamp(_topMidiNote + noteDelta, MinMidiNote + 8.0, CDbl(MaxMidiNote))
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub ScrollArrangementHorizontal(delta As Double)
        Dim scale = Math.Max(0.025F, _arrangePixelsPerTick)
        Dim tickStep = (delta / 120.0) * (160.0 / scale)
        _arrangeScrollTicks = Math.Max(0.0F, CSng(_arrangeScrollTicks + tickStep))
        UpdateHorizontalScrollRanges()
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub ScrollArrangementVertical(delta As Double)
        _arrangeWheelYAccum += delta
        Dim pxStep = (_arrangeWheelYAccum / 120.0) * 64.0
        _arrangeWheelYAccum = 0.0
        _arrangeScrollY = Math.Max(0.0F, CSng(_arrangeScrollY - pxStep))
        RefreshArrangerHeaderComboOverlay()
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub ScrollAudioHorizontal(delta As Double)
        Dim stepFrac = (delta / 120.0) * (0.06 / Math.Max(1.0, _audioZoom))
        _audioScrollFrac = Math.Clamp(_audioScrollFrac + stepFrac, 0.0, Math.Max(0.0, 1.0 - (1.0 / Math.Max(1.0, _audioZoom))))
        HScrollAudio.Value = _audioScrollFrac * 100.0
        AudioWaveformCanvas.InvalidateVisual()
    End Sub
End Class
