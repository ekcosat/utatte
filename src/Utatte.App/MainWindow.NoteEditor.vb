Imports System.IO
Imports System.Windows.Controls.Primitives
Imports SkiaSharp
Imports Utatte.Bridges.OpenUtau
Imports Utatte.Core.Expressions
Imports Utatte.Core.Models
Imports Utatte.Core.Voicebanks

Partial Class MainWindow
    Private Enum NoteEditTool
        Arrow = 0
        Pen = 1
        Eraser = 2
        Knife = 3
        Pitch = 4
    End Enum

    Private _activeNoteTool As NoteEditTool = NoteEditTool.Arrow
    Private _showVibratoBadges As Boolean = True
    Private _primaryExprAbbr As String = "clr"
    Private _secondaryExprAbbr As String = "mod"
    Private _exprSidebarExpanded As Boolean = False
    Private _exprSidebarScrollOffset As Integer = 0
    Private _exprPaneHeightDip As Single = 118.0F
    Private _pinnedExprs As New List(Of String) From {"dyn", "pitd", "mod", "clr", "eng", "vel"}
    Private _cachedVoiceColors As New List(Of String) From {String.Empty}
    Private _cachedVoiceColorsPath As String = String.Empty

    ' Interactive piano keyboard state
    Private _hoveredPianoMidi As Integer = -1
    Private _pressedPianoMidi As Integer = -1
    Private _draggingPianoKey As Boolean = False
    Private _previewingNotePitch As Integer = -1

    ' Expression pane drag state
    Private _exprDragMode As Integer = 0 ' 0=none, 1=paint curve, 2=erase curve, 3=paint numerical, 4=resize splitter
    Private _exprLastTick As Long = -1
    Private _exprResizeStartY As Single = 0.0F
    Private _exprResizeStartH As Single = 148.0F
    Private _exprActiveHitAbbr As String = String.Empty

    Private ReadOnly Property ExprSidebarWidth As Single
        Get
            ' Lock exactly to KeyColumnWidth so there is zero vertical seam jog
            Return KeyColumnWidth
        End Get
    End Property

    Private Function GetBottomLayout(totalHeight As Single, rollTop As Single) As (RollH As Single, WavePhTop As Single, WavePhH As Single, ExprTop As Single, ExprH As Single)
        Dim scale = GetDpiScale()
        ' OpenUtau layout: WAVE and PHONEMES overlay inside the bottom of the Piano Roll canvas
        ' so the piano roll claims the full height above EXPRESSION!
        Dim maxExpr = Math.Max(80.0F * scale, (totalHeight - rollTop) * 0.50F)
        Dim exprH = If(_showExpressionLane, Math.Clamp(_exprPaneHeightDip * scale, 72.0F * scale, maxExpr), 0.0F)
        Dim rollH = Math.Max(100.0F * scale, totalHeight - rollTop - exprH)
        Dim phOverlayH = If(_showEnvelopeStrip, Math.Min(48.0F * scale, rollH * 0.25F), 0.0F)
        Dim wavePhTop = rollTop + rollH - phOverlayH
        Dim exprTop = rollTop + rollH
        Return (rollH, wavePhTop, phOverlayH, exprTop, exprH)
    End Function

    Private Sub InitNoteEditorFromSettings()
        _showVibratoBadges = _settings.ShowVibratoBadges
        If _settings.ExpressionPaneHeight >= 72.0 Then
            _exprPaneHeightDip = CSng(_settings.ExpressionPaneHeight)
        End If
        If Not String.IsNullOrWhiteSpace(_settings.PrimaryExpressionAbbr) Then
            _primaryExprAbbr = _settings.PrimaryExpressionAbbr.ToLowerInvariant()
        End If
        If _settings.SecondaryExpressionAbbr IsNot Nothing Then
            _secondaryExprAbbr = _settings.SecondaryExpressionAbbr.ToLowerInvariant()
        End If
        If _settings.PinnedExpressions IsNot Nothing AndAlso _settings.PinnedExpressions.Count > 0 Then
            _pinnedExprs = _settings.PinnedExpressions.Select(Function(x) x.ToLowerInvariant()).Distinct().ToList()
        End If
        SyncNoteEditorToolbarButtons()
    End Sub

    Private Sub SyncNoteEditorToolbarButtons()
        If TglBarPitch IsNot Nothing Then TglBarPitch.IsChecked = _showPitchOverlay
        If TglBarVib IsNot Nothing Then TglBarVib.IsChecked = _showVibratoBadges
        If TglBarWave IsNot Nothing Then TglBarWave.IsChecked = _showEnvelopeStrip
        If TglBarExpr IsNot Nothing Then TglBarExpr.IsChecked = _showExpressionLane
        If BtnSnapCycle IsNot Nothing Then
            Dim label = If(_snapTicks <= 1, "Off", $"1/{Math.Max(1, 1920 \ _snapTicks)}")
            BtnSnapCycle.Content = $"({label})"
        End If
    End Sub

    Private Function GetActiveVoiceColors() As List(Of String)
        Dim vbPath = If(_activeVoicebank?.RootPath, String.Empty)
        If Not String.Equals(_cachedVoiceColorsPath, vbPath, StringComparison.OrdinalIgnoreCase) Then
            _cachedVoiceColorsPath = vbPath
            Try
                _cachedVoiceColors = OpenUtauEngineBridge.GetVoiceColors(vbPath)
            Catch
                _cachedVoiceColors = New List(Of String) From {String.Empty}
            End Try
            If _cachedVoiceColors.Count = 0 Then _cachedVoiceColors.Add(String.Empty)
        End If
        Return _cachedVoiceColors
    End Function

    Private Function BuildResamplerMap() As Dictionary(Of String, String)
        Dim map As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        For Each r In _resamplers
            If r IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(r.FilePath) AndAlso File.Exists(r.FilePath) Then
                Dim name = Path.GetFileName(r.FilePath)
                If Not map.ContainsKey(name) Then map(name) = r.FilePath
            End If
        Next
        If Not String.IsNullOrWhiteSpace(_settings.ResamplerPath) AndAlso File.Exists(_settings.ResamplerPath) Then
            Dim defName = Path.GetFileName(_settings.ResamplerPath)
            If Not map.ContainsKey(defName) Then map(defName) = _settings.ResamplerPath
        End If
        Return map
    End Function

    Private Function GetExpressionOptions(abbr As String) As List(Of String)
        Select Case If(abbr, String.Empty).Trim().ToLowerInvariant()
            Case "clr"
                ' Exact OpenUtau order: named voice colors first, empty default "" at BOTTOM row
                Dim colors = GetActiveVoiceColors().Where(Function(c) Not String.IsNullOrEmpty(c)).ToList()
                colors.Add(String.Empty)
                Return colors
            Case "eng"
                ' Exact OpenUtau order: named engines first, empty default "" at BOTTOM row
                Dim list As New List(Of String)() From {"worldline"}
                Dim map = BuildResamplerMap()
                For Each k In map.Keys.OrderBy(Function(s) s, StringComparer.OrdinalIgnoreCase)
                    If Not list.Contains(k, StringComparer.OrdinalIgnoreCase) Then list.Add(k)
                Next
                list.Add(String.Empty)
                Return list
            Case "dir"
                Return New List(Of String)() From {"on", "off"}
            Case Else
                Return New List(Of String)()
        End Select
    End Function

    Private Function GetSidebarExpressionList() As List(Of String)
        If _exprSidebarExpanded Then
            Return ExpressionCurveService.SupportedAbbreviations.ToList()
        End If
        Dim list = _pinnedExprs.Where(Function(a) ExpressionCurveService.SupportedAbbreviations.Contains(a)).ToList()
        If list.Count = 0 Then list.AddRange(ExpressionCurveService.DefaultPinnedAbbreviations)
        If Not String.IsNullOrEmpty(_primaryExprAbbr) AndAlso Not list.Contains(_primaryExprAbbr) Then list.Insert(0, _primaryExprAbbr)
        If Not String.IsNullOrEmpty(_secondaryExprAbbr) AndAlso Not list.Contains(_secondaryExprAbbr) Then list.Add(_secondaryExprAbbr)
        Return list
    End Function

    ' ═══ Toolbar Event Handlers ════════════════════════════════════
    Private Sub OnNoteToolChanged(sender As Object, e As RoutedEventArgs)
        Dim rb = TryCast(sender, RadioButton)
        If rb Is Nothing Then Return
        Select Case If(rb.Tag?.ToString(), "Cursor")
            Case "Pen" : SelectOpenUtauTool(If(_penIsPlus, OpenUtauTool.PenPlus, OpenUtauTool.Pen))
            Case "Eraser" : SelectOpenUtauTool(OpenUtauTool.Eraser)
            Case "Knife" : SelectOpenUtauTool(OpenUtauTool.Knife)
            Case "Pitch", "PitchPoint" : SelectOpenUtauTool(OpenUtauTool.PitchPoint)
            Case "DrawPitch" : SelectOpenUtauTool(OpenUtauTool.DrawPitch)
            Case "PitchLine" : SelectOpenUtauTool(OpenUtauTool.PitchLine)
            Case "PitchSCurve" : SelectOpenUtauTool(OpenUtauTool.PitchSCurve)
            Case "PitchSine" : SelectOpenUtauTool(OpenUtauTool.PitchSine)
            Case "PitchSmoothen" : SelectOpenUtauTool(OpenUtauTool.PitchSmoothen)
            Case Else : SelectOpenUtauTool(OpenUtauTool.Cursor)
        End Select
    End Sub

    Private Sub OnToolbarTogglePitch(sender As Object, e As RoutedEventArgs)
        _showPitchOverlay = Boolean.Equals(TglBarPitch.IsChecked, True)
        TglPitch.IsChecked = _showPitchOverlay
        MenuShowPitch.IsChecked = _showPitchOverlay
        _settings.ShowPitchOverlay = _showPitchOverlay
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToolbarToggleVib(sender As Object, e As RoutedEventArgs)
        _showVibratoBadges = Boolean.Equals(TglBarVib.IsChecked, True)
        _settings.ShowVibratoBadges = _showVibratoBadges
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToolbarToggleWavePh(sender As Object, e As RoutedEventArgs)
        _showEnvelopeStrip = Boolean.Equals(TglBarWave.IsChecked, True)
        TglEnv.IsChecked = _showEnvelopeStrip
        MenuShowEnv.IsChecked = _showEnvelopeStrip
        _settings.ShowEnvelopeStrip = _showEnvelopeStrip
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToolbarToggleExpr(sender As Object, e As RoutedEventArgs)
        _showExpressionLane = Boolean.Equals(TglBarExpr.IsChecked, True)
        If TglExpr IsNot Nothing Then TglExpr.IsChecked = _showExpressionLane
        _settings.ShowExpressionLane = _showExpressionLane
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnCycleSnapClick(sender As Object, e As RoutedEventArgs)
        Dim snaps As Integer() = {480, 240, 120, 60, 1}
        Dim idx = Array.IndexOf(snaps, _snapTicks)
        _snapTicks = snaps((idx + 1) Mod snaps.Length)
        _settings.SnapTicks = _snapTicks
        _settings.Save()
        SyncNoteEditorToolbarButtons()
        For ci = 0 To CmbSnap.Items.Count - 1
            Dim item = TryCast(CmbSnap.Items(ci), ComboBoxItem)
            Dim tagVal As Integer
            If item IsNot Nothing AndAlso Integer.TryParse(item.Tag?.ToString(), tagVal) AndAlso tagVal = _snapTicks Then
                CmbSnap.SelectedIndex = ci
                Exit For
            End If
        Next
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnPartMenuButtonClick(sender As Object, e As RoutedEventArgs)
        Dim menu As New ContextMenu()
        Dim miSwitchTracks As New MenuItem With {.Header = "Back to Tracks Overview (Tab)"}
        AddHandler miSwitchTracks.Click, Sub()
                                             SetArrangementViewVisible(True)
                                         End Sub
        Dim miFreeze As New MenuItem With {.Header = If(_activeTrack IsNot Nothing AndAlso _activeTrack.FreezePhonemes, "Unfreeze Phonemes", "Freeze Phonemes")}
        AddHandler miFreeze.Click, Sub()
                                       If ChkFreezePhonemes IsNot Nothing Then
                                           ChkFreezePhonemes.IsChecked = Not Boolean.Equals(ChkFreezePhonemes.IsChecked, True)
                                           OnToggleFreezePhonemes(Nothing, Nothing)
                                       End If
                                   End Sub
        Dim miReanalyze As New MenuItem With {.Header = "Refresh OpenUtau Phonemes"}
        AddHandler miReanalyze.Click, Sub() RefreshOpenUtauPhonemesAsync()
        menu.Items.Add(miSwitchTracks)
        menu.Items.Add(New Separator())
        menu.Items.Add(miFreeze)
        menu.Items.Add(miReanalyze)
        menu.PlacementTarget = TryCast(sender, UIElement)
        menu.IsOpen = True
    End Sub

    Private Sub OnNoteMenuButtonClick(sender As Object, e As RoutedEventArgs)
        Dim menu As New ContextMenu()
        Dim miSelAll As New MenuItem With {.Header = "Select All Notes (Ctrl+A)"}
        AddHandler miSelAll.Click, Sub()
                                       If _activeGroup Is Nothing Then Return
                                       _selectedNotes.Clear()
                                       For Each n In _activeGroup.Notes
                                           If Not n.IsRest Then _selectedNotes.Add(n)
                                       Next
                                       _primaryNote = _selectedNotes.FirstOrDefault()
                                       PopulateInspector()
                                       PianoRollCanvas.InvalidateVisual()
                                   End Sub
        Dim miResetClr As New MenuItem With {.Header = "Reset Voice Color (CLR) on Selection"}
        AddHandler miResetClr.Click, Sub()
                                         If _selectedNotes.Count = 0 Then Return
                                         PushUndo()
                                         For Each n In _selectedNotes
                                             n.VoiceColor = String.Empty
                                         Next
                                         RefreshOpenUtauPhonemesAsync()
                                         PianoRollCanvas.InvalidateVisual()
                                     End Sub
        Dim miResetEng As New MenuItem With {.Header = "Reset Engine (ENG) on Selection"}
        AddHandler miResetEng.Click, Sub()
                                         If _selectedNotes.Count = 0 Then Return
                                         PushUndo()
                                         For Each n In _selectedNotes
                                             n.ResamplerOverride = String.Empty
                                         Next
                                         RefreshOpenUtauPhonemesAsync()
                                         PianoRollCanvas.InvalidateVisual()
                                     End Sub
        Dim miResetVib As New MenuItem With {.Header = "Toggle Vibrato on Selection"}
        AddHandler miResetVib.Click, Sub()
                                         If _selectedNotes.Count = 0 Then Return
                                         PushUndo()
                                         For Each n In _selectedNotes
                                             n.VBR = If(String.IsNullOrWhiteSpace(n.VBR), "65,180,35,20,20,0,0", String.Empty)
                                         Next
                                         PianoRollCanvas.InvalidateVisual()
                                     End Sub
        Dim miClearExpr As New MenuItem With {.Header = $"Clear Active Expression ({ExpressionCurveService.GetShortLabel(_primaryExprAbbr)})"}
        AddHandler miClearExpr.Click, Sub() ClearActiveExpressionLane()
        menu.Items.Add(miSelAll)
        menu.Items.Add(New Separator())
        menu.Items.Add(miResetVib)
        menu.Items.Add(miResetClr)
        menu.Items.Add(miResetEng)
        menu.Items.Add(New Separator())
        menu.Items.Add(miClearExpr)
        menu.PlacementTarget = TryCast(sender, UIElement)
        menu.IsOpen = True
    End Sub

    Private Sub OnFocusQuickLyricsClick(sender As Object, e As RoutedEventArgs)
        If Not _showLyricLanes Then SetLyricLanesVisible(True)
        TxtQuickLyrics.Focus()
        TxtQuickLyrics.SelectAll()
    End Sub

    Private Sub OnEditSelectedNoteLyricClick(sender As Object, e As RoutedEventArgs)
        If _primaryNote IsNot Nothing Then
            BeginInlineLyricEdit(_primaryNote)
        ElseIf _activeGroup IsNot Nothing AndAlso _activeGroup.Notes.Count > 0 Then
            Dim first = _activeGroup.Notes.FirstOrDefault(Function(n) Not n.IsRest)
            If first IsNot Nothing Then
                SelectSingleNote(first)
                BeginInlineLyricEdit(first)
            End If
        End If
    End Sub

    Private Sub OnNoteDefaultsClick(sender As Object, e As RoutedEventArgs)
        OpenExpressionConfigDialog()
    End Sub

    ' ═══ VS Code Dark Interactive Piano Keys Sidebar ═══════════════
    Private Sub DrawVsCodePianoKeyRow(canvas As SKCanvas, midi As Integer, y As Single, rowH As Single, keyW As Single, scale As Single, keyText As SKPaint, blackKeyText As SKPaint)
        Dim pc = ((midi Mod 12) + 12) Mod 12
        Dim isBlack = (pc = 1 OrElse pc = 3 OrElse pc = 6 OrElse pc = 8 OrElse pc = 10)
        Dim isC = (pc = 0)
        Dim isPressed = (midi = _pressedPianoMidi)
        Dim isHovered = (midi = _hoveredPianoMidi)

        Dim fillColor As SKColor
        If isPressed Then
            fillColor = New SKColor(&HE0, &H52, &H8A)
        ElseIf isHovered Then
            fillColor = If(isBlack, New SKColor(&H2C, &H2C, &H34), New SKColor(&H3C, &H3C, &H44))
        ElseIf isC Then
            fillColor = New SKColor(&H38, &H38, &H40)
        ElseIf isBlack Then
            fillColor = New SKColor(&H18, &H18, &H1B)
        Else
            fillColor = New SKColor(&H2D, &H2D, &H30)
        End If

        Using fillP As New SKPaint With {.Color = fillColor, .Style = SKPaintStyle.Fill},
              borderP As New SKPaint With {.Color = New SKColor(&H14, &H14, &H16), .StrokeWidth = 1.0F},
              accentStrip As New SKPaint With {.Color = If(isPressed, New SKColor(&HFF, &H9E, &HC4), New SKColor(&HE0, &H52, &H8A, 150)), .Style = SKPaintStyle.Fill}
            canvas.DrawRect(0, y, keyW, rowH, fillP)
            canvas.DrawLine(0, y + rowH, keyW, y + rowH, borderP)
            ' Restore clean dark inset black-key silhouette (now rendered opaquely ON TOP of notes!)
            If isBlack AndAlso Not isPressed Then
                Using insetP As New SKPaint With {.Color = New SKColor(&H11, &H11, &H13), .Style = SKPaintStyle.Fill}
                    canvas.DrawRect(0, y + 1, keyW * 0.62F, Math.Max(1.0F, rowH - 2), insetP)
                End Using
            End If
            If isC OrElse isPressed Then
                canvas.DrawRect(0, y, 3.0F * scale, rowH, accentStrip)
            End If
            canvas.DrawLine(keyW - 1, y, keyW - 1, y + rowH, borderP)
        End Using

        ' Label EVERY visible row cleanly matching OpenUtau (F5, E5, D#5...)
        If rowH >= 9.0F Then
            Dim label = VoicebankInfo.NoteNumToName(midi)
            Dim txtSize = Math.Clamp(rowH * 0.56F, 7.5F * scale, 10.2F * scale)
            Dim txtPaint = If(isPressed, blackKeyText, keyText)
            If isC AndAlso Not isPressed Then
                Using cPaint As New SKPaint With {.Color = New SKColor(&HF0, &HF0, &HF5), .TextSize = txtSize, .IsAntialias = True, .Typeface = _cjkTypeface, .TextAlign = SKTextAlign.Right}
                    canvas.DrawText(label, keyW - (5.0F * scale), y + rowH * 0.72F, cPaint)
                End Using
            Else
                Dim oldSize = txtPaint.TextSize
                txtPaint.TextSize = txtSize
                txtPaint.TextAlign = SKTextAlign.Right
                canvas.DrawText(label, keyW - (5.0F * scale), y + rowH * 0.71F, txtPaint)
                txtPaint.TextAlign = SKTextAlign.Left
                txtPaint.TextSize = oldSize
            End If
        End If
    End Sub

    Private Function HandlePianoKeyMouseDown(px As SKPoint, rollTop As Single, rollHeight As Single) As Boolean
        If px.X >= KeyColumnWidth OrElse px.Y < rollTop OrElse px.Y > rollTop + rollHeight Then Return False
        Dim midi = Math.Clamp(CInt(Math.Floor(_topMidiNote - ((px.Y - rollTop) / _rowHeight))), MinMidiNote, MaxMidiNote)
        _draggingPianoKey = True
        _pressedPianoMidi = midi
        _audio.PlayNotePreview(midi)
        PianoRollCanvas.CaptureMouse()
        PianoRollCanvas.InvalidateVisual()
        Return True
    End Function

    Private Sub HandlePianoKeyMouseMove(px As SKPoint, rollTop As Single, rollHeight As Single)
        If _draggingPianoKey Then
            Dim midi = Math.Clamp(CInt(Math.Floor(_topMidiNote - ((px.Y - rollTop) / _rowHeight))), MinMidiNote, MaxMidiNote)
            If midi <> _pressedPianoMidi Then
                _pressedPianoMidi = midi
                _audio.PlayNotePreview(midi)
                PianoRollCanvas.InvalidateVisual()
            End If
            Return
        End If

        Dim newHover = If(px.X < KeyColumnWidth AndAlso px.Y >= rollTop AndAlso px.Y <= rollTop + rollHeight,
                          Math.Clamp(CInt(Math.Floor(_topMidiNote - ((px.Y - rollTop) / _rowHeight))), MinMidiNote, MaxMidiNote),
                          -1)
        If newHover <> _hoveredPianoMidi Then
            _hoveredPianoMidi = newHover
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub HandlePianoKeyMouseUp()
        If _draggingPianoKey Then
            _draggingPianoKey = False
            _pressedPianoMidi = -1
            _audio.StopNotePreview()
            PianoRollCanvas.ReleaseMouseCapture()
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnPianoRollMouseLeave(sender As Object, e As MouseEventArgs)
        If _hoveredPianoMidi <> -1 Then
            _hoveredPianoMidi = -1
            PianoRollCanvas.InvalidateVisual()
        End If
        If _draggingPianoKey Then
            HandlePianoKeyMouseUp()
        End If
    End Sub

    ' ═══ Vibrato Badges & Phrase Lead-In Lines ═════════════════════
    Private Sub DrawNoteVibratoBadge(canvas As SKCanvas, n As UtatteNote, noteRightX As Single, noteBottomY As Single, scale As Single)
        If Not _showVibratoBadges Then Return
        Dim hasVib = Not String.IsNullOrWhiteSpace(n.VBR)
        Dim badgeW = 16.0F * scale
        Dim bx = noteRightX - badgeW - (1.0F * scale)
        Dim by = noteBottomY + (4.5F * scale)
        Dim col = If(hasVib, New SKColor(&HE0, &H52, &H8A), New SKColor(&H78, &H7A, &H82, 130))
        Using vibP As New SKPaint With {.Color = col, .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.35F * scale, .IsAntialias = True},
              p As New SKPath()
            p.MoveTo(bx, by)
            p.LineTo(bx + 3.0F * scale, by - 2.6F * scale)
            p.LineTo(bx + 6.5F * scale, by + 2.6F * scale)
            p.LineTo(bx + 10.0F * scale, by - 2.6F * scale)
            p.LineTo(bx + 13.0F * scale, by + 1.5F * scale)
            p.LineTo(bx + 15.5F * scale, by)
            canvas.DrawPath(p, vibP)
        End Using
    End Sub

    Private Function HitTestVibratoBadge(px As SKPoint, rollTop As Single) As UtatteNote
        If Not _showVibratoBadges OrElse _activeGroup Is Nothing Then Return Nothing
        Dim scale = GetDpiScale()
        For Each n In _activeGroup.Notes
            If n.IsRest Then Continue For
            Dim noteRight = TickToX(n.Position + n.Duration)
            Dim noteBottom = rollTop + (_topMidiNote - n.NoteNum + 1) * _rowHeight
            If px.X >= noteRight - (20.0F * scale) AndAlso px.X <= noteRight + (2.0F * scale) AndAlso
               px.Y >= noteBottom - (1.0F * scale) AndAlso px.Y <= noteBottom + (11.0F * scale) Then
                Return n
            End If
        Next
        Return Nothing
    End Function

    Private Shared Sub DrawVectorChevron(canvas As SKCanvas, cx As Single, cy As Single, halfW As Single, pointUp As Boolean, color As SKColor, strokeW As Single)
        Using p As New SKPath(),
              paint As New SKPaint With {.Color = color, .Style = SKPaintStyle.Stroke, .StrokeWidth = strokeW, .StrokeCap = SKStrokeCap.Round, .StrokeJoin = SKStrokeJoin.Round, .IsAntialias = True}
            Dim dy = If(pointUp, -halfW * 0.55F, halfW * 0.55F)
            p.MoveTo(cx - halfW, cy - dy)
            p.LineTo(cx, cy + dy)
            p.LineTo(cx + halfW, cy - dy)
            canvas.DrawPath(p, paint)
        End Using
    End Sub

    Private Shared Sub DrawVectorGear(canvas As SKCanvas, cx As Single, cy As Single, r As Single, color As SKColor, strokeW As Single)
        Using ringP As New SKPaint With {.Color = color, .Style = SKPaintStyle.Stroke, .StrokeWidth = strokeW, .IsAntialias = True},
              toothP As New SKPaint With {.Color = color, .Style = SKPaintStyle.Stroke, .StrokeWidth = strokeW * 1.4F, .StrokeCap = SKStrokeCap.Butt, .IsAntialias = True}
            canvas.DrawCircle(cx, cy, r * 0.58F, ringP)
            For k = 0 To 7
                Dim ang = k * (Math.PI / 4.0)
                Dim cosA = CSng(Math.Cos(ang))
                Dim sinA = CSng(Math.Sin(ang))
                canvas.DrawLine(cx + cosA * r * 0.62F, cy + sinA * r * 0.62F, cx + cosA * r, cy + sinA * r, toothP)
            Next
        End Using
    End Sub

    ' ═══ OpenUtau-Style Expression Panel (Stacked Below Phonemes) ══
    Private Sub DrawOpenUtauExpressionPanel(canvas As SKCanvas, width As Integer, exprTop As Single, exprHeight As Single)
        Dim scale = GetDpiScale()
        Dim sideW = ExprSidebarWidth
        Dim gridLeft = sideW
        Dim bg = If(_isDarkTheme, New SKColor(&H1E, &H1E, &H21), New SKColor(&HF2, &HF3, &HF5))
        Dim sideBg = If(_isDarkTheme, New SKColor(&H23, &H23, &H27), New SKColor(&HE4, &HE6, &HEA))
        Dim splitterCol = New SKColor(&H3A, &H3A, &H42)
        Dim gridLine = If(_isDarkTheme, New SKColor(&H2C, &H2C, &H32), New SKColor(&HDD, &HE0, &HE6))
        Dim barLine = If(_isDarkTheme, New SKColor(&H42, &H42, &H4B), New SKColor(&HB8, &HBE, &HC8))

        Using fillP As New SKPaint With {.Style = SKPaintStyle.Fill},
              lineP As New SKPaint With {.Color = splitterCol, .StrokeWidth = 1.0F},
              gridP As New SKPaint With {.Color = gridLine, .StrokeWidth = 1.0F},
              barP As New SKPaint With {.Color = barLine, .StrokeWidth = 1.1F},
              txtP As New SKPaint With {.Color = New SKColor(&HCE, &HD2, &HDA), .TextSize = 10.0F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
              dimTxt As New SKPaint With {.Color = New SKColor(&H8A, &H8E, &H96), .TextSize = 9.0F * scale, .IsAntialias = True, .Typeface = _cjkTypeface}

            ' Background & resize splitter bar
            fillP.Color = bg
            canvas.DrawRect(0, exprTop, width, exprHeight, fillP)
            fillP.Color = sideBg
            canvas.DrawRect(0, exprTop, sideW, exprHeight, fillP)
            canvas.DrawLine(0, exprTop, width, exprTop, lineP)
            canvas.DrawLine(sideW, exprTop, sideW, exprTop + exprHeight, lineP)

            ' Left stacked expression selector sidebar (exact OpenUtau layout — vector icons, zero tofu boxes!)
            Dim list = GetSidebarExpressionList()
            Dim gearH = 22.0F * scale
            Dim availH = Math.Max(40.0F * scale, exprHeight - gearH - (4.0F * scale))
            Dim itemH = Math.Clamp(availH / Math.Max(1, Math.Min(list.Count, 6)), 16.0F * scale, 22.0F * scale)
            Dim visibleCount = Math.Max(1, CInt(Math.Floor(availH / itemH)))
            Dim maxScroll = Math.Max(0, list.Count - visibleCount)
            _exprSidebarScrollOffset = Math.Clamp(_exprSidebarScrollOffset, 0, maxScroll)

            For vi = 0 To Math.Min(visibleCount, list.Count - _exprSidebarScrollOffset) - 1
                Dim idx = vi + _exprSidebarScrollOffset
                Dim abbr = list(idx)
                Dim iy = exprTop + (2.0F * scale) + vi * itemH
                If iy + itemH > exprTop + exprHeight - gearH + 1 Then Exit For

                Dim isPrimary = String.Equals(abbr, _primaryExprAbbr, StringComparison.OrdinalIgnoreCase)
                Dim isSecondary = (Not isPrimary) AndAlso String.Equals(abbr, _secondaryExprAbbr, StringComparison.OrdinalIgnoreCase)

                If isPrimary Then
                    fillP.Color = New SKColor(&HC8, &H43, &H6A) ' OpenUtau primary active pink
                    canvas.DrawRect(1, iy, sideW - 2, itemH - 1, fillP)
                    txtP.Color = SKColors.White
                ElseIf isSecondary Then
                    fillP.Color = New SKColor(&H7F, &H34, &H4D) ' OpenUtau secondary overlay soft pink
                    canvas.DrawRect(1, iy, sideW - 2, itemH - 1, fillP)
                    txtP.Color = New SKColor(&HF2, &HD8, &HE0)
                Else
                    txtP.Color = New SKColor(&HC4, &HC7, &HCE)
                End If

                ' Single clean vector chevron on active primary row (click toggles expanded list!)
                If isPrimary OrElse (vi = 0 AndAlso _exprSidebarExpanded) Then
                    DrawVectorChevron(canvas, 9.0F * scale, iy + itemH * 0.50F, 3.2F * scale, _exprSidebarExpanded, If(isPrimary, SKColors.White, New SKColor(&H9E, &HA2, &HAA)), 1.3F * scale)
                End If
                Dim label = ExpressionCurveService.GetShortLabel(abbr)
                canvas.DrawText(label, 18.0F * scale, iy + itemH * 0.72F, txtP)
            Next

            ' Bottom bar: crisp vector gear icon (left) + expand/collapse vector chevron (right)
            Dim gearY = exprTop + exprHeight - gearH
            canvas.DrawLine(0, gearY, sideW, gearY, gridP)
            DrawVectorGear(canvas, sideW * 0.32F, gearY + gearH * 0.50F, 5.2F * scale, New SKColor(&H9E, &HA2, &HAA), 1.15F * scale)
            DrawVectorChevron(canvas, sideW * 0.72F, gearY + gearH * 0.50F, 3.4F * scale, _exprSidebarExpanded, New SKColor(&H9E, &HA2, &HAA), 1.25F * scale)

            ' Right chart area: shared beat/bar gridlines & bar numbers!
            canvas.Save()
            canvas.ClipRect(New SKRect(gridLeft, exprTop, width, exprTop + exprHeight))

            Dim firstBeat = Math.Max(0, CInt(Math.Floor(_scrollTicks / 480.0)))
            Dim lastTick = XToTick(width)
            Dim beat = firstBeat
            While beat * 480 <= lastTick
                Dim x = TickToX(beat * 480)
                Dim isBar = (beat Mod 4 = 0)
                If x >= gridLeft Then
                    canvas.DrawLine(x, exprTop, x, exprTop + exprHeight, If(isBar, barP, gridP))
                    If isBar Then
                        canvas.DrawText($"{(beat \ 4) + 1}", x + 4.0F * scale, exprTop + 12.0F * scale, dimTxt)
                    End If
                End If
                beat += 1
            End While

            ' Draw secondary overlay first (if different from primary), then primary on top!
            If Not String.IsNullOrEmpty(_secondaryExprAbbr) AndAlso Not String.Equals(_secondaryExprAbbr, _primaryExprAbbr, StringComparison.OrdinalIgnoreCase) Then
                DrawSingleExpressionLayer(canvas, _secondaryExprAbbr, width, gridLeft, exprTop, exprHeight, isOverlay:=True, scale:=scale)
            End If
            DrawSingleExpressionLayer(canvas, _primaryExprAbbr, width, gridLeft, exprTop, exprHeight, isOverlay:=False, scale:=scale)

            canvas.Restore()
        End Using
    End Sub

    Private Sub DrawSingleExpressionLayer(canvas As SKCanvas, abbr As String, width As Integer, gridLeft As Single, exprTop As Single, exprHeight As Single, isOverlay As Boolean, scale As Single)
        If _activeGroup Is Nothing OrElse String.IsNullOrWhiteSpace(abbr) Then Return
        Dim kind = ExpressionCurveService.GetExpressionKind(abbr)
        Dim alpha As Byte = If(isOverlay, CByte(150), CByte(255))

        Select Case kind
            Case ExpressionType.Options
                ' Exact OpenUtau CLR / ENG / DIR horizontal option rows + clickable radio dots!
                Dim opts = GetExpressionOptions(abbr)
                If opts.Count = 0 Then Return
                Dim topPad = 10.0F * scale
                Dim botPad = 14.0F * scale
                Dim rowH = Math.Max(14.0F * scale, (exprHeight - topPad - botPad) / opts.Count)
                Dim targets = GetPhonemeOrNoteTargets()

                Using rowLine As New SKPaint With {.Color = New SKColor(&H34, &H34, &H3B, 170), .StrokeWidth = 1.0F},
                      labelBg As New SKPaint With {.Color = New SKColor(&H1E, &H1E, &H21, 215), .Style = SKPaintStyle.Fill},
                      labelTxt As New SKPaint With {.Color = New SKColor(&HC8, &HCD, &HD6, alpha), .TextSize = 9.5F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
                      dotRing As New SKPaint With {.Color = New SKColor(&H6E, &H7A, &H8A, CByte(If(isOverlay, 110, 200))), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.25F * scale, .IsAntialias = True},
                      dotFill As New SKPaint With {.Color = New SKColor(&H3B, &HA6, &HD9, alpha), .Style = SKPaintStyle.Fill, .IsAntialias = True},
                      dotRim As New SKPaint With {.Color = New SKColor(&H70, &HC8, &HF5, alpha), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.4F * scale, .IsAntialias = True}

                    For oi = 0 To opts.Count - 1
                        Dim optVal = opts(oi)
                        Dim ry = exprTop + topPad + (oi * rowH)
                        Dim midY = ry + rowH * 0.5F
                        canvas.DrawLine(gridLeft, ry + rowH, width, ry + rowH, rowLine)

                        ' Draw option radio dots aligned directly beneath every phoneme/note onset!
                        For Each t In targets
                            Dim x = TickToX(t.PositionTick)
                            If x < gridLeft + 4 OrElse x > width - 2 Then Continue For
                            Dim curVal = GetNoteOptionValue(t.Note, abbr)
                            Dim selected = String.Equals(curVal, optVal, StringComparison.OrdinalIgnoreCase)
                            Dim r = 3.6F * scale
                            If selected Then
                                canvas.DrawCircle(x, midY, r + 0.8F * scale, dotRim)
                                canvas.DrawCircle(x, midY, r * 0.62F, dotFill)
                            Else
                                canvas.DrawCircle(x, midY, r, dotRing)
                            End If
                        Next

                        ' Row label badge on left (matches OpenUtau's "Solid", "Soft", "macres_win64.exe", '""')
                        If Not isOverlay Then
                            Dim display = If(String.IsNullOrEmpty(optVal), """""", optVal)
                            Dim tw = labelTxt.MeasureText(display) + (8.0F * scale)
                            canvas.DrawRect(gridLeft + 3.0F * scale, midY - (6.5F * scale), tw, 13.0F * scale, labelBg)
                            canvas.DrawText(display, gridLeft + 7.0F * scale, midY + (3.2F * scale), labelTxt)
                        End If
                    Next
                End Using

            Case ExpressionType.Numerical
                ' Exact OpenUtau vertical stem + top horizontal bar cap/pin per phoneme (like MOD in screenshot #1!)
                Dim range = ExpressionCurveService.GetRange(abbr)
                Dim padY = 12.0F * scale
                Dim usableH = Math.Max(20.0F * scale, exprHeight - padY * 2)
                Dim defFrac = CSng((range.DefaultVal - range.Min) / Math.Max(0.001, range.Max - range.Min))
                Dim baseY = exprTop + padY + usableH * (1.0F - defFrac)
                Dim targets = GetPhonemeOrNoteTargets()
                Dim stemColor = If(isOverlay, New SKColor(&H49, &HB6, &HE8, 175), New SKColor(&H49, &HB6, &HE8))

                Using baseLine As New SKPaint With {.Color = New SKColor(&H4C, &H50, &H5A, CByte(If(isOverlay, 70, alpha))), .StrokeWidth = 1.0F, .PathEffect = SKPathEffect.CreateDash(New Single() {4, 4}, 0)},
                      stemP As New SKPaint With {.Color = stemColor, .StrokeWidth = 2.0F * scale, .IsAntialias = True},
                      pinP As New SKPaint With {.Color = stemColor, .Style = SKPaintStyle.Fill, .IsAntialias = True},
                      lblP As New SKPaint With {.Color = New SKColor(&H8C, &H92, &H9C, alpha), .TextSize = 8.5F * scale, .IsAntialias = True, .Typeface = _cjkTypeface}
                    If Not isOverlay Then
                        canvas.DrawLine(gridLeft, baseY, width, baseY, baseLine)
                        canvas.DrawText($"{range.Max:0}", gridLeft + 5.0F * scale, exprTop + 11.0F * scale, lblP)
                        canvas.DrawText($"{range.Min:0}", gridLeft + 5.0F * scale, exprTop + exprHeight - 4.0F * scale, lblP)
                    End If

                    For ti = 0 To targets.Count - 1
                        Dim t = targets(ti)
                        Dim x = TickToX(t.PositionTick)
                        Dim nextX = If(ti + 1 < targets.Count, TickToX(targets(ti + 1).PositionTick), TickToX(t.EndTick))
                        If nextX < gridLeft OrElse x > width Then Continue For
                        Dim v = ExpressionCurveService.GetNoteNumericalValue(t.Note, abbr)
                        ' When overlaid on an Options matrix (e.g. MOD over CLR/ENG), skip default=0 pins so they don't underline the bottom option label!
                        If isOverlay AndAlso Math.Abs(v - range.DefaultVal) < 0.001 Then Continue For
                        Dim frac = CSng((v - range.Min) / Math.Max(0.001, range.Max - range.Min))
                        Dim valY = exprTop + padY + usableH * (1.0F - Math.Clamp(frac, 0.0F, 1.0F))
                        canvas.DrawLine(x, baseY, x, valY, stemP)
                        canvas.DrawLine(x, valY, Math.Max(x + 6.0F * scale, nextX - 2.0F * scale), valY, stemP)
                        canvas.DrawCircle(x, valY, 2.8F * scale, pinP)
                    Next
                End Using

            Case ExpressionType.Curve
                ' Clean simplified curve with dashed zero baseline & min/default/max scale
                Dim range = ExpressionCurveService.GetRange(abbr)
                Dim padY = 10.0F * scale
                Dim usableH = Math.Max(20.0F * scale, exprHeight - padY * 2)
                Dim defFrac = CSng((range.DefaultVal - range.Min) / Math.Max(0.001, range.Max - range.Min))
                Dim baseY = exprTop + padY + usableH * (1.0F - defFrac)
                Dim strokeCol = If(isOverlay, New SKColor(&H4E, &HC9, &HB0, 145), New SKColor(&H5B, &HC0, &HF0))
                Dim fillCol = New SKColor(strokeCol.Red, strokeCol.Green, strokeCol.Blue, CByte(If(isOverlay, 24, 48)))

                Using baseLine As New SKPaint With {.Color = New SKColor(&H4C, &H50, &H5A, alpha), .StrokeWidth = 1.0F, .PathEffect = SKPathEffect.CreateDash(New Single() {4, 4}, 0)},
                      curveStroke As New SKPaint With {.Color = strokeCol, .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.9F * scale, .IsAntialias = True},
                      curveFill As New SKPaint With {.Color = fillCol, .Style = SKPaintStyle.Fill},
                      lblP As New SKPaint With {.Color = New SKColor(&H8C, &H92, &H9C, alpha), .TextSize = 8.5F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
                      strokePath As New SKPath(),
                      fillPath As New SKPath()

                    canvas.DrawLine(gridLeft, baseY, width, baseY, baseLine)
                    If Not isOverlay Then
                        canvas.DrawText($"{range.Max:0}", gridLeft + 5.0F * scale, exprTop + 11.0F * scale, lblP)
                        canvas.DrawText($"{range.DefaultVal:0}", gridLeft + 5.0F * scale, Math.Clamp(baseY - 2.0F * scale, exprTop + 20.0F * scale, exprTop + exprHeight - 14.0F * scale), lblP)
                        canvas.DrawText($"{range.Min:0}", gridLeft + 5.0F * scale, exprTop + exprHeight - 4.0F * scale, lblP)
                    End If

                    Dim stepTicks = Math.Max(15L, CLng(Math.Round(3.0 / Math.Max(0.05F, _pixelsPerTick))))
                    Dim t = Math.Max(0L, CLng(Math.Floor(_scrollTicks / stepTicks)) * stepTicks)
                    Dim endTick = CLng(Math.Ceiling(XToTick(width)))
                    Dim started = False
                    Dim firstPx As Single = gridLeft
                    Dim lastPx As Single = gridLeft
                    While t <= endTick
                        Dim v = ExpressionCurveService.Sample(_activeGroup, abbr, t)
                        Dim frac = CSng((v - range.Min) / Math.Max(0.001, range.Max - range.Min))
                        Dim px = TickToX(t)
                        Dim py = exprTop + padY + usableH * (1.0F - Math.Clamp(frac, 0.0F, 1.0F))
                        If px >= gridLeft Then
                            If Not started Then
                                strokePath.MoveTo(px, py)
                                fillPath.MoveTo(px, baseY)
                                fillPath.LineTo(px, py)
                                firstPx = px
                                started = True
                            Else
                                strokePath.LineTo(px, py)
                                fillPath.LineTo(px, py)
                            End If
                            lastPx = px
                        End If
                        t += stepTicks
                    End While
                    If started Then
                        fillPath.LineTo(lastPx, baseY)
                        fillPath.Close()
                        canvas.DrawPath(fillPath, curveFill)
                        canvas.DrawPath(strokePath, curveStroke)
                    End If
                End Using
        End Select
    End Sub

    Private Function GetPhonemeOrNoteTargets() As List(Of (Note As UtatteNote, PositionTick As Long, EndTick As Long))
        Dim list As New List(Of (Note As UtatteNote, PositionTick As Long, EndTick As Long))()
        If _activeGroup Is Nothing Then Return list
        Dim noteById As New Dictionary(Of String, UtatteNote)(StringComparer.Ordinal)
        For Each n In _activeGroup.Notes
            If Not n.IsRest Then noteById(n.Id) = n
        Next
        If _openUtauPhonemes.Count > 0 Then
            For Each ph In _openUtauPhonemes
                Dim note As UtatteNote = Nothing
                If Not String.IsNullOrEmpty(ph.NoteId) Then noteById.TryGetValue(ph.NoteId, note)
                If note Is Nothing Then
                    note = _activeGroup.Notes.Where(Function(n) Not n.IsRest).OrderBy(Function(n) Math.Abs(n.Position - ph.PositionTicks)).FirstOrDefault()
                    If note Is Nothing OrElse Math.Abs(note.Position - ph.PositionTicks) > 240L Then Continue For
                End If
                list.Add((note, ph.PositionTicks, ph.EndTicks))
            Next
        End If
        If list.Count = 0 Then
            For Each n In _activeGroup.Notes.Where(Function(x) Not x.IsRest).OrderBy(Function(x) x.Position)
                list.Add((n, n.Position, n.Position + n.Duration))
            Next
        End If
        Return list
    End Function

    Private Shared Function GetNoteOptionValue(note As UtatteNote, abbr As String) As String
        If note Is Nothing Then Return String.Empty
        Select Case abbr.ToLowerInvariant()
            Case "clr" : Return If(note.VoiceColor, String.Empty)
            Case "eng" : Return If(note.ResamplerOverride, String.Empty)
            Case "dir"
                Dim v As Double
                If note.Expressions IsNot Nothing AndAlso note.Expressions.TryGetValue("dir", v) AndAlso v >= 0.5 Then Return "on"
                Return "off"
            Case Else : Return String.Empty
        End Select
    End Function

    Private Sub SetNoteOptionValue(note As UtatteNote, abbr As String, optionVal As String)
        If note Is Nothing Then Return
        Select Case abbr.ToLowerInvariant()
            Case "clr"
                note.VoiceColor = If(optionVal, String.Empty)
                RefreshOpenUtauPhonemesAsync()
            Case "eng"
                note.ResamplerOverride = If(optionVal, String.Empty)
                RefreshOpenUtauPhonemesAsync()
            Case "dir"
                ExpressionCurveService.SetNoteNumericalValue(note, "dir", If(optionVal = "on", 1.0, 0.0))
        End Select
    End Sub

    Private Function HandleExpressionMouseDown(px As SKPoint, exprTop As Single, exprHeight As Single, isRightClick As Boolean) As Boolean
        If Not _showExpressionLane OrElse px.Y < exprTop - (4.0F * GetDpiScale()) Then Return False
        Dim scale = GetDpiScale()

        ' 1. Drag top border to resize expression pane
        If Math.Abs(px.Y - exprTop) <= (5.0F * scale) Then
            _exprDragMode = 4
            _exprResizeStartY = px.Y
            _exprResizeStartH = _exprPaneHeightDip
            PianoRollCanvas.CaptureMouse()
            Return True
        End If

        Dim sideW = ExprSidebarWidth
        ' 2. Left stacked selector sidebar + gear / expand controls
        If px.X < sideW Then
            Dim gearH = 22.0F * scale
            If px.Y >= exprTop + exprHeight - gearH Then
                If px.X < sideW * 0.52F Then
                    OpenExpressionConfigDialog()
                Else
                    _exprSidebarExpanded = Not _exprSidebarExpanded
                    _exprSidebarScrollOffset = 0
                    PianoRollCanvas.InvalidateVisual()
                End If
                Return True
            End If
            Dim list = GetSidebarExpressionList()
            Dim availH = Math.Max(40.0F * scale, exprHeight - gearH - (4.0F * scale))
            Dim itemH = Math.Clamp(availH / Math.Max(1, Math.Min(list.Count, 6)), 16.0F * scale, 22.0F * scale)
            Dim visibleIdx = CInt(Math.Floor((px.Y - exprTop - 2.0F * scale) / itemH))
            Dim idx = visibleIdx + _exprSidebarScrollOffset
            If visibleIdx >= 0 AndAlso idx >= 0 AndAlso idx < list.Count Then
                Dim clicked = list(idx)
                If px.X < 17.0F * scale AndAlso String.Equals(clicked, _primaryExprAbbr, StringComparison.OrdinalIgnoreCase) Then
                    _exprSidebarExpanded = Not _exprSidebarExpanded
                    _exprSidebarScrollOffset = 0
                ElseIf isRightClick OrElse (Keyboard.Modifiers And ModifierKeys.Shift) = ModifierKeys.Shift Then
                    _secondaryExprAbbr = If(String.Equals(_secondaryExprAbbr, clicked, StringComparison.OrdinalIgnoreCase), String.Empty, clicked)
                    _settings.SecondaryExpressionAbbr = _secondaryExprAbbr
                Else
                    _primaryExprAbbr = clicked
                    _activeExpressionAbbr = clicked
                    _settings.PrimaryExpressionAbbr = _primaryExprAbbr
                End If
                _settings.Save()
                PianoRollCanvas.InvalidateVisual()
            End If
            Return True
        End If

        ' 3. Right chart area: paint Curve / Numerical stems / click Options radio dots
        Dim kind = ExpressionCurveService.GetExpressionKind(_primaryExprAbbr)
        _exprActiveHitAbbr = _primaryExprAbbr
        If kind = ExpressionType.Options Then
            Dim opts = GetExpressionOptions(_primaryExprAbbr)
            If opts.Count = 0 Then Return True
            Dim topPad = 10.0F * scale
            Dim botPad = 14.0F * scale
            Dim rowH = Math.Max(14.0F * scale, (exprHeight - topPad - botPad) / opts.Count)
            Dim rowIdx = Math.Clamp(CInt(Math.Floor((px.Y - exprTop - topPad) / rowH)), 0, opts.Count - 1)
            Dim target = GetPhonemeOrNoteTargets().OrderBy(Function(t) Math.Abs(TickToX(t.PositionTick) - px.X)).FirstOrDefault()
            If target.Note IsNot Nothing AndAlso Math.Abs(TickToX(target.PositionTick) - px.X) <= 36.0F * scale Then
                PushUndo()
                SetNoteOptionValue(target.Note, _primaryExprAbbr, If(isRightClick, String.Empty, opts(rowIdx)))
                PianoRollCanvas.InvalidateVisual()
            End If
            Return True
        ElseIf kind = ExpressionType.Numerical Then
            PushUndo()
            _exprDragMode = 3
            _exprLastTick = -1
            ApplyNumericalExpressionAt(px, exprTop, exprHeight, isRightClick)
            PianoRollCanvas.CaptureMouse()
            Return True
        Else
            PushUndo()
            _exprDragMode = If(isRightClick, 2, 1)
            _exprLastTick = Math.Max(0L, CLng(Math.Round(XToTick(px.X))))
            ApplyCurveExpressionAt(px, exprTop, exprHeight, isRightClick)
            PianoRollCanvas.CaptureMouse()
            Return True
        End If
    End Function

    Private Sub HandleExpressionMouseMove(px As SKPoint, exprTop As Single, exprHeight As Single)
        Select Case _exprDragMode
            Case 1
                ApplyCurveExpressionAt(px, exprTop, exprHeight, False)
            Case 2
                ApplyCurveExpressionAt(px, exprTop, exprHeight, True)
            Case 3
                ApplyNumericalExpressionAt(px, exprTop, exprHeight, False)
            Case 4
                Dim deltaDip = (_exprResizeStartY - px.Y) / GetDpiScale()
                _exprPaneHeightDip = Math.Clamp(_exprResizeStartH + deltaDip, 72.0F, 340.0F)
                _settings.ExpressionPaneHeight = _exprPaneHeightDip
                PianoRollCanvas.InvalidateVisual()
        End Select
    End Sub

    Private Sub HandleExpressionMouseUp()
        If _exprDragMode = 0 Then Return
        If _exprDragMode = 1 Then
            ExpressionCurveService.SimplifyCurve(_activeGroup, _exprActiveHitAbbr)
        ElseIf _exprDragMode = 4 Then
            _settings.Save()
        End If
        _exprDragMode = 0
        _exprLastTick = -1
        PianoRollCanvas.ReleaseMouseCapture()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub ApplyCurveExpressionAt(px As SKPoint, exprTop As Single, exprHeight As Single, eraseToDefault As Boolean)
        If _activeGroup Is Nothing Then Return
        Dim scale = GetDpiScale()
        Dim padY = 10.0F * scale
        Dim usableH = Math.Max(20.0F * scale, exprHeight - padY * 2)
        Dim tick = Math.Max(0L, CLng(Math.Round(XToTick(px.X))))
        Dim range = ExpressionCurveService.GetRange(_exprActiveHitAbbr)
        If eraseToDefault Then
            ExpressionCurveService.ClearRange(_activeGroup, _exprActiveHitAbbr, Math.Min(tick, _exprLastTick) - 10, Math.Max(tick, _exprLastTick) + 10)
        Else
            Dim frac = Math.Clamp(1.0 - ((px.Y - exprTop - padY) / usableH), 0.0, 1.0)
            Dim val = range.Min + (range.Max - range.Min) * frac
            ExpressionCurveService.SetSpan(_activeGroup, _exprActiveHitAbbr, tick, val, If(_exprLastTick >= 0, _exprLastTick, tick))
        End If
        _exprLastTick = tick
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub ApplyNumericalExpressionAt(px As SKPoint, exprTop As Single, exprHeight As Single, resetToDefault As Boolean)
        If _activeGroup Is Nothing Then Return
        Dim scale = GetDpiScale()
        Dim padY = 12.0F * scale
        Dim usableH = Math.Max(20.0F * scale, exprHeight - padY * 2)
        Dim range = ExpressionCurveService.GetRange(_exprActiveHitAbbr)
        Dim frac = Math.Clamp(1.0 - ((px.Y - exprTop - padY) / usableH), 0.0, 1.0)
        Dim val = If(resetToDefault, range.DefaultVal, range.Min + (range.Max - range.Min) * frac)
        Dim tick = XToTick(px.X)
        Dim targets = GetPhonemeOrNoteTargets()
        For i = 0 To targets.Count - 1
            Dim t = targets(i)
            Dim tEnd = If(i + 1 < targets.Count, targets(i + 1).PositionTick, t.EndTick)
            If tick >= t.PositionTick - 40 AndAlso tick <= tEnd Then
                ExpressionCurveService.SetNoteNumericalValue(t.Note, _exprActiveHitAbbr, val)
                Exit For
            End If
        Next
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub ClearActiveExpressionLane()
        If _activeGroup Is Nothing Then Return
        PushUndo()
        Select Case ExpressionCurveService.GetExpressionKind(_primaryExprAbbr)
            Case ExpressionType.Curve
                _activeGroup.Curves.Remove(_primaryExprAbbr.ToLowerInvariant())
            Case ExpressionType.Numerical
                Dim defVal = ExpressionCurveService.GetRange(_primaryExprAbbr).DefaultVal
                For Each n In _activeGroup.Notes
                    ExpressionCurveService.SetNoteNumericalValue(n, _primaryExprAbbr, defVal)
                Next
            Case ExpressionType.Options
                For Each n In _activeGroup.Notes
                    SetNoteOptionValue(n, _primaryExprAbbr, String.Empty)
                Next
        End Select
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Cleared {ExpressionCurveService.GetShortLabel(_primaryExprAbbr)} lane."
    End Sub

    Private Sub OpenExpressionConfigDialog()
        Dim win As New Window With {
            .Title = "Expressions — Pin Sidebar Lanes",
            .Width = 340,
            .Height = 460,
            .Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H1E)),
            .Foreground = New SolidColorBrush(Color.FromRgb(&HE0, &HE0, &HE0)),
            .WindowStartupLocation = WindowStartupLocation.CenterOwner,
            .Owner = Me,
            .ResizeMode = ResizeMode.NoResize
        }
        Dim dialogDock As New DockPanel()
        Dim bottom As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Right, .Margin = New Thickness(10)}
        Dim btnClear As New Button With {.Content = $"Clear {ExpressionCurveService.GetShortLabel(_primaryExprAbbr)}", .Margin = New Thickness(0, 0, 8, 0), .Padding = New Thickness(10, 4, 10, 4)}
        AddHandler btnClear.Click, Sub()
                                       ClearActiveExpressionLane()
                                       win.Close()
                                   End Sub
        Dim btnOk As New Button With {.Content = "Done", .Background = New SolidColorBrush(Color.FromRgb(&H00, &H7A, &HCC)), .Foreground = Brushes.White, .Padding = New Thickness(16, 4, 16, 4)}
        bottom.Children.Add(btnClear)
        bottom.Children.Add(btnOk)
        DockPanel.SetDock(bottom, Dock.Bottom)
        dialogDock.Children.Add(bottom)

        Dim listPanel As New StackPanel With {.Margin = New Thickness(14, 10, 14, 6)}
        Dim checks As New List(Of (Abbr As String, Chk As CheckBox))()
        For Each abbr In ExpressionCurveService.SupportedAbbreviations
            Dim chk As New CheckBox With {
                .Content = ExpressionCurveService.GetDisplayName(abbr),
                .IsChecked = _pinnedExprs.Contains(abbr),
                .Foreground = New SolidColorBrush(Color.FromRgb(&HD8, &HD8, &HDE)),
                .Margin = New Thickness(0, 3, 0, 3)
            }
            checks.Add((abbr, chk))
            listPanel.Children.Add(chk)
        Next
        AddHandler btnOk.Click, Sub()
                                    _pinnedExprs = checks.Where(Function(c) Boolean.Equals(c.Chk.IsChecked, True)).Select(Function(c) c.Abbr).ToList()
                                    If _pinnedExprs.Count = 0 Then _pinnedExprs.AddRange(ExpressionCurveService.DefaultPinnedAbbreviations)
                                    _settings.PinnedExpressions = _pinnedExprs.ToList()
                                    _settings.Save()
                                    PianoRollCanvas.InvalidateVisual()
                                    win.Close()
                                End Sub
        dialogDock.Children.Add(New ScrollViewer With {.Content = listPanel, .VerticalScrollBarVisibility = ScrollBarVisibility.Auto})
        win.Content = dialogDock
        win.ShowDialog()
    End Sub

    ' ═══ Dynamic Top-Bar Library Menu (replaces removed left browser panel) ═══
    Private Sub OnLibraryMenuOpened(sender As Object, e As RoutedEventArgs)
        MenuLibrary.Items.Clear()

        ' 1. Singers submenu
        Dim miSingers As New MenuItem With {.Header = $"Singers ({_singers.Count})"}
        For Each vb In _singers
            Dim captured = vb
            Dim item As New MenuItem With {
                .Header = $"{vb.Name} [{vb.DetectedStyle}]",
                .IsCheckable = True,
                .IsChecked = (_activeVoicebank IsNot Nothing AndAlso String.Equals(_activeVoicebank.Id, vb.Id, StringComparison.OrdinalIgnoreCase))
            }
            AddHandler item.Click, Sub()
                                       ActivateSinger(captured, saveSetting:=True)
                                       If _activeTrack IsNot Nothing Then _activeTrack.VoicebankId = captured.Id
                                       RefreshOpenUtauPhonemesAsync()
                                       ArrangementCanvas.InvalidateVisual()
                                   End Sub
            miSingers.Items.Add(item)
        Next
        If _singers.Count > 0 Then miSingers.Items.Add(New Separator())
        Dim miImportSinger As New MenuItem With {.Header = "Import Singer (Folder or .zip)..."}
        AddHandler miImportSinger.Click, AddressOf OnImportSingerDialog
        Dim miOpenSingers As New MenuItem With {.Header = "Open Singers Folder"}
        AddHandler miOpenSingers.Click, AddressOf OnOpenSingersFolder
        miSingers.Items.Add(miImportSinger)
        miSingers.Items.Add(miOpenSingers)
        MenuLibrary.Items.Add(miSingers)

        ' 2. Resamplers submenu
        Dim miResamplers As New MenuItem With {.Header = "Resamplers"}
        Dim miWorldline As New MenuItem With {
            .Header = "WORLDLINE-R (Built-In)",
            .IsCheckable = True,
            .IsChecked = _project.UseWorldlineR
        }
        AddHandler miWorldline.Click, Sub()
                                          _project.UseWorldlineR = True
                                          _settings.UseWorldlineR = True
                                          _settings.Save()
                                          UpdateActiveEngineSummary()
                                      End Sub
        miResamplers.Items.Add(miWorldline)
        For Each res In _resamplers
            Dim capturedRes = res
            Dim item As New MenuItem With {
                .Header = Path.GetFileName(capturedRes.FilePath),
                .IsCheckable = True,
                .IsChecked = (Not _project.UseWorldlineR AndAlso String.Equals(_project.DefaultResamplerPath, res.FilePath, StringComparison.OrdinalIgnoreCase))
            }
            AddHandler item.Click, Sub()
                                       _project.UseWorldlineR = False
                                       _settings.UseWorldlineR = False
                                       _project.DefaultResamplerPath = capturedRes.FilePath
                                       _settings.ResamplerPath = capturedRes.FilePath
                                       _settings.Save()
                                       UpdateActiveEngineSummary()
                                   End Sub
            miResamplers.Items.Add(item)
        Next
        miResamplers.Items.Add(New Separator())
        Dim miImportRes As New MenuItem With {.Header = "Import Resampler (.exe / worldline.dll)..."}
        AddHandler miImportRes.Click, Sub() ImportResamplerDialog()
        Dim miOpenRes As New MenuItem With {.Header = "Open Resamplers Folder"}
        AddHandler miOpenRes.Click, Sub() OpenFolderInExplorer(_library.ResamplersDirectory)
        miResamplers.Items.Add(miImportRes)
        miResamplers.Items.Add(miOpenRes)
        MenuLibrary.Items.Add(miResamplers)

        ' 3. Wavtools submenu
        Dim miWavtools As New MenuItem With {.Header = "Wavtools"}
        Dim miBuiltInWt As New MenuItem With {
            .Header = "Built-In Wavtool (VB.NET)",
            .IsCheckable = True,
            .IsChecked = _project.UseBuiltInWavtool
        }
        AddHandler miBuiltInWt.Click, Sub()
                                          _project.UseBuiltInWavtool = True
                                          _settings.UseBuiltInWavtool = True
                                          MenuUseBuiltInWavtool.IsChecked = True
                                          _settings.Save()
                                      End Sub
        miWavtools.Items.Add(miBuiltInWt)
        For Each wt In _wavtools
            Dim capturedWt = wt
            Dim item As New MenuItem With {
                .Header = Path.GetFileName(capturedWt.FilePath),
                .IsCheckable = True,
                .IsChecked = (Not _project.UseBuiltInWavtool AndAlso String.Equals(_project.ExternalWavtoolPath, wt.FilePath, StringComparison.OrdinalIgnoreCase))
            }
            AddHandler item.Click, Sub()
                                       _project.UseBuiltInWavtool = False
                                       _settings.UseBuiltInWavtool = False
                                       _project.ExternalWavtoolPath = capturedWt.FilePath
                                       _settings.ExternalWavtoolPath = capturedWt.FilePath
                                       MenuUseBuiltInWavtool.IsChecked = False
                                       _settings.Save()
                                   End Sub
            miWavtools.Items.Add(item)
        Next
        miWavtools.Items.Add(New Separator())
        Dim miImportWt As New MenuItem With {.Header = "Import External Wavtool (.exe)..."}
        AddHandler miImportWt.Click, Sub() ImportWavtoolDialog()
        Dim miOpenWt As New MenuItem With {.Header = "Open Wavtools Folder"}
        AddHandler miOpenWt.Click, Sub() OpenFolderInExplorer(_library.WavtoolsDirectory)
        miWavtools.Items.Add(miImportWt)
        miWavtools.Items.Add(miOpenWt)
        MenuLibrary.Items.Add(miWavtools)

        ' 4. Plugins submenu
        Dim miPlugins As New MenuItem With {.Header = $"Plugins ({_discoveredPlugins.Count})"}
        For Each pl In _discoveredPlugins
            Dim capturedPl = pl
            Dim item As New MenuItem With {.Header = pl.Name}
            AddHandler item.Click, Sub() TxtStatus.Text = $"Plugin '{capturedPl.Name}' ready (use Tools / classic plugin runner)."
            miPlugins.Items.Add(item)
        Next
        If _discoveredPlugins.Count > 0 Then miPlugins.Items.Add(New Separator())
        Dim miImportPl As New MenuItem With {.Header = "Import Plugin Folder..."}
        AddHandler miImportPl.Click, Sub() ImportPluginDialog()
        Dim miOpenPl As New MenuItem With {.Header = "Open Plugins Folder"}
        AddHandler miOpenPl.Click, Sub() OpenFolderInExplorer(_library.PluginsDirectory)
        miPlugins.Items.Add(miImportPl)
        miPlugins.Items.Add(miOpenPl)
        MenuLibrary.Items.Add(miPlugins)

        MenuLibrary.Items.Add(New Separator())
        Dim miRescan As New MenuItem With {.Header = "Rescan Library Folders"}
        AddHandler miRescan.Click, AddressOf OnRescanLibrary
        MenuLibrary.Items.Add(miRescan)
    End Sub

    ' ═══ Voicebank Character Avatar Cache & Renderer (OpenUtau Track Header) ═══
    Private ReadOnly _avatarCache As New Dictionary(Of String, SKBitmap)(StringComparer.OrdinalIgnoreCase)

    Private Function GetSingerAvatarBitmap(vb As VoicebankInfo) As SKBitmap
        If vb Is Nothing OrElse String.IsNullOrWhiteSpace(vb.RootPath) Then Return Nothing
        Dim cached As SKBitmap = Nothing
        If _avatarCache.TryGetValue(vb.Id, cached) Then Return cached

        Dim imgPath = ResolveSingerAvatarPath(vb)
        Dim bmp As SKBitmap = Nothing
        If Not String.IsNullOrEmpty(imgPath) AndAlso File.Exists(imgPath) Then
            Try
                bmp = SKBitmap.Decode(imgPath)
            Catch
            End Try
            If bmp Is Nothing Then
                Try
                    Using fs = File.OpenRead(imgPath)
                        Dim dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                        If dec.Frames.Count > 0 Then
                            Dim enc As New PngBitmapEncoder()
                            enc.Frames.Add(dec.Frames(0))
                            Using ms As New MemoryStream()
                                enc.Save(ms)
                                ms.Position = 0
                                bmp = SKBitmap.Decode(ms)
                            End Using
                        End If
                    End Using
                Catch
                End Try
            End If
        End If
        _avatarCache(vb.Id) = bmp
        Return bmp
    End Function

    Private Shared Function ResolveSingerAvatarPath(vb As VoicebankInfo) As String
        If Not String.IsNullOrWhiteSpace(vb.ImagePath) AndAlso File.Exists(vb.ImagePath) Then
            Return vb.ImagePath
        End If
        Dim yamlPath = Path.Combine(vb.RootPath, "character.yaml")
        If File.Exists(yamlPath) Then
            Try
                For Each raw In File.ReadAllLines(yamlPath)
                    Dim t = raw.Trim()
                    If t.StartsWith("image:", StringComparison.OrdinalIgnoreCase) Then
                        Dim val = t.Substring(6).Trim().Trim(""""c, "'"c)
                        If val.Length > 0 Then
                            Dim candidate = Path.Combine(vb.RootPath, val)
                            If File.Exists(candidate) Then Return candidate
                        End If
                    End If
                Next
            Catch
            End Try
        End If
        Try
            Dim firstBmp = Directory.EnumerateFiles(vb.RootPath, "*.bmp").FirstOrDefault()
            If firstBmp IsNot Nothing Then Return firstBmp
        Catch
        End Try
        Return String.Empty
    End Function

    Private Sub DrawSingerAvatar(canvas As SKCanvas, vb As VoicebankInfo, targetRect As SKRect, accentColor As SKColor)
        Using bgP As New SKPaint With {.Color = New SKColor(&H1B, &H1B, &H1E), .Style = SKPaintStyle.Fill}
            canvas.DrawRect(targetRect, bgP)
        End Using
        Dim bmp = GetSingerAvatarBitmap(vb)
        If bmp Is Nothing OrElse bmp.Width <= 0 OrElse bmp.Height <= 0 Then
            Using barP As New SKPaint With {.Color = accentColor, .Style = SKPaintStyle.Fill}
                canvas.DrawRect(targetRect.Left, targetRect.Top, 3.0F * GetDpiScale(), targetRect.Height, barP)
            End Using
            Return
        End If

        Dim srcRatio = bmp.Width / CSng(bmp.Height)
        Dim dstRatio = targetRect.Width / Math.Max(1.0F, targetRect.Height)
        Dim srcRect As SKRect
        If srcRatio > dstRatio Then
            Dim cropW = bmp.Height * dstRatio
            Dim left = (bmp.Width - cropW) * 0.5F
            srcRect = New SKRect(left, 0, left + cropW, bmp.Height)
        Else
            Dim cropH = bmp.Width / Math.Max(0.01F, dstRatio)
            Dim top = (bmp.Height - cropH) * 0.5F
            srcRect = New SKRect(0, top, bmp.Width, top + cropH)
        End If

        canvas.Save()
        canvas.ClipRect(targetRect)
        Using imgPaint As New SKPaint With {.FilterQuality = SKFilterQuality.Medium, .IsAntialias = True}
            canvas.DrawBitmap(bmp, srcRect, targetRect, imgPaint)
        End Using
        canvas.Restore()
    End Sub

    Private Shared Sub DrawFlatLegacyDropdownBox(canvas As SKCanvas, rect As SKRect, text As String, textColor As SKColor, scale As Single, txtPaint As SKPaint)
        Dim capW = 18.0F * scale
        Dim capLeft = rect.Right - capW
        Using bgP As New SKPaint With {.Color = New SKColor(&H25, &H25, &H26), .Style = SKPaintStyle.Fill},
              capP As New SKPaint With {.Color = New SKColor(&H30, &H30, &H34), .Style = SKPaintStyle.Fill},
              bdrP As New SKPaint With {.Color = New SKColor(&H55, &H55, &H55), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.0F},
              triP As New SKPaint With {.Color = New SKColor(&HCC, &HCC, &HCC), .Style = SKPaintStyle.Fill, .IsAntialias = True},
              triPath As New SKPath()
            canvas.DrawRect(rect, bgP)
            canvas.DrawRect(capLeft, rect.Top, capW, rect.Height, capP)
            canvas.DrawRect(rect, bdrP)
            canvas.DrawLine(capLeft, rect.Top, capLeft, rect.Bottom, bdrP)

            Dim cx = capLeft + (capW * 0.5F)
            Dim cy = (rect.Top + rect.Bottom) * 0.5F
            Dim hw = 3.2F * scale
            Dim hh = 2.4F * scale
            triPath.MoveTo(cx - hw, cy - hh * 0.55F)
            triPath.LineTo(cx + hw, cy - hh * 0.55F)
            triPath.LineTo(cx, cy + hh * 0.9F)
            triPath.Close()
            canvas.DrawPath(triPath, triP)
        End Using

        txtPaint.Color = textColor
        DrawTextEllipsis(canvas, text, rect.Left + 6.0F * scale, rect.Bottom - 6.0F * scale, rect.Width - capW - 10.0F * scale, txtPaint)
    End Sub
End Class
