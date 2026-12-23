Imports System.IO
Imports System.Windows.Controls.Primitives
Imports System.Windows.Media.Imaging
Imports SkiaSharp
Imports Utatte.Core.Expressions
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Models
Imports Utatte.Core.Pitch
Imports Utatte.Core.Voicebanks
Imports Utatte.Phonemizers.BuiltIn

Partial Class MainWindow
    ' Exact OpenUtau EditTool model (OpenUtau.Core/Util/EditTool.cs)
    Private Enum OpenUtauTool
        Cursor = 0
        Pen = 10
        PenPlus = 11
        Eraser = 20
        Knife = 30
        PitchPoint = 40
        DrawPitch = 50
        PitchLine = 60
        PitchSCurve = 70
        PitchSine = 80
        PitchSmoothen = 90
    End Enum

    Private _ouTool As OpenUtauTool = OpenUtauTool.Cursor
    Private _penIsPlus As Boolean = False
    Private _overwritePitch As Boolean = False
    Private _showFinalPitch As Boolean = False
    Private _showTips As Boolean = False
    Private _playToneOnEdit As Boolean = True
    Private _projectKey As Integer = 0 ' 0=C .. 11=B
    Private _wordLaneCollapsed As Boolean = False
    Private _showNotePropsDrawer As Boolean = False
    Private _suppressSideEvents As Boolean = False
    Private _suppressNotePropsEvents As Boolean = False

    ' Two-phase OpenUtau PitchCurveState (Line / SCurve / Sine) + DrawPitch / Smoothen
    Private _pitchToolDragging As Boolean = False
    Private _pitchCurveStartPx As SKPoint
    Private _pitchCurveEndPx As SKPoint
    Private _pitchCurveLastPx As SKPoint
    Private _pitchCurveAdjusting As Boolean = False
    Private _pitchSCurveStrength As Double = 2.0
    Private _pitchSineSpacingTicks As Double = 120.0
    Private _pitchSineAmpCents As Double = 100.0
    Private _pitchToolPreviewPts As New List(Of (Tick As Long, Tone As Double))()

    Private Const PenNormalPathData As String = "M14.06,9L15,9.94L5.92,19H5V18.08L14.06,9M17.66,3C17.41,3 17.15,3.1 16.96,3.29L15.13,5.12L18.88,8.87L20.71,7.04C21.1,6.65 21.1,6 20.71,5.63L18.37,3.29C18.17,3.09 17.92,3 17.66,3M14.06,6.19L3,17.25V21H6.75L17.81,9.94L14.06,6.19Z"
    Private Const PenPlusPathData As String = "M14.1,9L15,9.9L5.9,19H5V18.1L14.1,9M17.7,3C17.5,3 17.2,3.1 17,3.3L15.2,5.1L18.9,8.9L20.7,7C21.1,6.6 21.1,6 20.7,5.6L18.4,3.3C18.2,3.1 17.9,3 17.7,3M14.1,6.2L3,17.2V21H6.8L17.8,9.9L14.1,6.2M7,2V5H10V7H7V10H5V7H2V5H5V2H7Z"

    Private Shared ReadOnly KeyNames As String() = {"C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"}

    ' ═══ Collapsible WORD lane height + flipped chevron orientation ═══
    ' Expanded: WORD header draws ▲ (click to fold upward)
    ' Collapsed: SYL header draws ▼ (click to expand downward)
    Private ReadOnly Property EffectiveWordLaneHeight As Single
        Get
            If Not _showLyricLanes OrElse _wordLaneCollapsed Then Return 0.0F
            Return WordLaneHeight
        End Get
    End Property

    Private ReadOnly Property EffectiveSylLaneHeight As Single
        Get
            If Not _showLyricLanes OrElse Not _settings.ShowSyllableLane Then Return 0.0F
            Return SyllableLaneHeight
        End Get
    End Property

    Private Function GetWordChevronRect() As SKRect
        Dim scale = GetDpiScale()
        Dim size = 16.0F * scale
        Dim right = KeyColumnWidth - 6.0F * scale
        Dim rowH = If(_wordLaneCollapsed, EffectiveSylLaneHeight, EffectiveWordLaneHeight)
        Dim top = (rowH - size) * 0.5F
        Return New SKRect(right - size, top, right, top + size)
    End Function

    Private Function HitTestWordChevron(px As SKPoint) As Boolean
        If Not _showLyricLanes OrElse Not _settings.ShowSyllableLane Then Return False
        Return GetWordChevronRect().Contains(px)
    End Function

    Private Sub DrawWordSylChevron(canvas As SKCanvas)
        If Not _showLyricLanes OrElse Not _settings.ShowSyllableLane Then Return
        Dim r = GetWordChevronRect()
        Dim cx = (r.Left + r.Right) * 0.5F
        Dim cy = (r.Top + r.Bottom) * 0.5F
        Dim dx = r.Width * 0.24F
        Dim dy = r.Height * 0.16F

        Using bg As New SKPaint With {.Color = New SKColor(&H32, &H32, &H37), .Style = SKPaintStyle.Fill},
              bd As New SKPaint With {.Color = New SKColor(&H55, &H55, &H5C), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.0F},
              arrow As New SKPaint With {.Color = New SKColor(&HD8, &HD8, &HE0), .Style = SKPaintStyle.Fill, .IsAntialias = True},
              path As New SKPath()
            canvas.DrawRect(r, bg)
            canvas.DrawRect(r, bd)
            If Not _wordLaneCollapsed Then
                ' Expanded -> ▲ (fold WORD upward)
                path.MoveTo(cx, cy - dy)
                path.LineTo(cx + dx, cy + dy)
                path.LineTo(cx - dx, cy + dy)
            Else
                ' Collapsed -> ▼ (expand WORD downward)
                path.MoveTo(cx - dx, cy - dy)
                path.LineTo(cx + dx, cy - dy)
                path.LineTo(cx, cy + dy)
            End If
            path.Close()
            canvas.DrawPath(path, arrow)
        End Using
    End Sub

    ' ═══ Left Edit Notes Sidebar (Track Header + Portrait + Real WPF ComboBoxes + Scrollable Lyrics) ═══
    Private Sub RefreshEditNotesSidebar()
        If TxtSideTrackName Is Nothing OrElse _activeTrack Is Nothing Then Return
        _suppressSideEvents = True
        Try
            Dim trIdx = Math.Max(0, _project.Tracks.IndexOf(_activeTrack))
            TxtSideTrackNum.Text = $"{trIdx + 1}"
            TxtSideTrackName.Text = _activeTrack.Name
            Try
                BdrSideTrackBadge.Background = New SolidColorBrush(CType(ColorConverter.ConvertFromString(_activeTrack.ColorHex), Color))
            Catch
            End Try
            TglSideMute.IsChecked = _activeTrack.IsMuted
            TglSideSolo.IsChecked = _activeTrack.IsSolo

            ' Portrait image
            Dim vb = _singers.FirstOrDefault(Function(s) String.Equals(s.Id, _activeTrack.VoicebankId, StringComparison.OrdinalIgnoreCase))
            If vb IsNot Nothing Then
                Dim avatarPath = ResolveSingerAvatarPath(vb)
                If Not String.IsNullOrEmpty(avatarPath) AndAlso File.Exists(avatarPath) Then
                    Try
                        Dim bi As New BitmapImage()
                        bi.BeginInit()
                        bi.CacheOption = BitmapCacheOption.OnLoad
                        bi.UriSource = New Uri(avatarPath, UriKind.Absolute)
                        bi.EndInit()
                        ImgSidePortrait.Source = bi
                    Catch
                        ImgSidePortrait.Source = Nothing
                    End Try
                Else
                    ImgSidePortrait.Source = Nothing
                End If
            Else
                ImgSidePortrait.Source = Nothing
            End If

            ' Real WPF ComboBox: Singer (exact same FlatLegacyComboBoxTemplate as top bar)
            CmbSideSinger.Items.Clear()
            Dim sSel = -1
            For i = 0 To _singers.Count - 1
                CmbSideSinger.Items.Add(_singers(i).Name)
                If String.Equals(_singers(i).Id, _activeTrack.VoicebankId, StringComparison.OrdinalIgnoreCase) Then sSel = i
            Next
            CmbSideSinger.SelectedIndex = sSel

            ' Real WPF ComboBox: Phonemizer
            CmbSidePhonemizer.Items.Clear()
            Dim phList = PhonemizerRegistry.All
            Dim pSel = 0
            For i = 0 To phList.Count - 1
                CmbSidePhonemizer.Items.Add(phList(i).DisplayName)
                If String.Equals(phList(i).Id, _activeTrack.PhonemizerId, StringComparison.OrdinalIgnoreCase) Then pSel = i
            Next
            CmbSidePhonemizer.SelectedIndex = pSel

            ' Auto-populate scrollable multi-line Lyrics pane
            If _activeGroup IsNot Nothing Then
                If String.IsNullOrWhiteSpace(_activeGroup.RawLyricsText) Then
                    _activeGroup.RawLyricsText = LyricLaneService.RebuildRawLyricsText(_activeGroup)
                End If
                TxtSideLyrics.Text = _activeGroup.RawLyricsText
            Else
                TxtSideLyrics.Text = String.Empty
            End If
        Finally
            _suppressSideEvents = False
        End Try
    End Sub

    Private Sub OnSideMuteToggle(sender As Object, e As RoutedEventArgs)
        If _activeTrack Is Nothing Then Return
        _activeTrack.IsMuted = Boolean.Equals(TglSideMute.IsChecked, True)
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub OnSideSoloToggle(sender As Object, e As RoutedEventArgs)
        If _activeTrack Is Nothing Then Return
        _activeTrack.IsSolo = Boolean.Equals(TglSideSolo.IsChecked, True)
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub OnSideSingerChanged(sender As Object, e As SelectionChangedEventArgs)
        If _suppressSideEvents OrElse _activeTrack Is Nothing OrElse CmbSideSinger.SelectedIndex < 0 OrElse CmbSideSinger.SelectedIndex >= _singers.Count Then Return
        Dim picked = _singers(CmbSideSinger.SelectedIndex)
        _activeTrack.VoicebankId = picked.Id
        ActivateSinger(picked)
        RefreshEditNotesSidebar()
        RefreshOpenUtauPhonemesAsync()
    End Sub

    Private Sub OnSidePhonemizerChanged(sender As Object, e As SelectionChangedEventArgs)
        If _suppressSideEvents OrElse _activeTrack Is Nothing OrElse CmbSidePhonemizer.SelectedIndex < 0 Then Return
        Dim phList = PhonemizerRegistry.All
        If CmbSidePhonemizer.SelectedIndex >= phList.Count Then Return
        Dim picked = phList(CmbSidePhonemizer.SelectedIndex)
        _activeTrack.PhonemizerId = picked.Id
        _activePhonemizer = picked
        CmbPhonemizer.SelectedIndex = CmbSidePhonemizer.SelectedIndex
        RefreshOpenUtauPhonemesAsync()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnSideLyricsMapClick(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing Then Return
        PushUndo()
        LyricLaneService.MapLyricsIncremental(_activeGroup, TxtSideLyrics.Text)
        PopulateInspector()
        RefreshNotePropsDrawer()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Updated lyrics ({_activeGroup.WordSpans.Count} word(s), existing timings preserved)."
    End Sub

    Private Sub OnSideLyricsResetClick(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing Then Return
        PushUndo()
        LyricLaneService.MapLyricsToNotes(_activeGroup, TxtSideLyrics.Text)
        PopulateInspector()
        RefreshNotePropsDrawer()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Reset & mapped {_activeGroup.WordSpans.Count} word(s) across {_activeGroup.SyllableSpans.Count} note(s)."
    End Sub

    ' ═══ OpenUtau Exact Tool Selection, Flyout & View Toggles ══════
    Private Sub SelectOpenUtauTool(tool As OpenUtauTool)
        _ouTool = tool
        _pitchCurveAdjusting = False
        _pitchToolPreviewPts.Clear()
        Select Case tool
            Case OpenUtauTool.Cursor : _activeNoteTool = NoteEditTool.Arrow : If ToolArrowBtn IsNot Nothing Then ToolArrowBtn.IsChecked = True
            Case OpenUtauTool.Pen, OpenUtauTool.PenPlus
                _activeNoteTool = NoteEditTool.Pen
                _penIsPlus = (tool = OpenUtauTool.PenPlus)
                If ToolPenBtn IsNot Nothing Then ToolPenBtn.IsChecked = True
                If ToolPenIconPath IsNot Nothing Then ToolPenIconPath.Data = Geometry.Parse(If(_penIsPlus, PenPlusPathData, PenNormalPathData))
            Case OpenUtauTool.Eraser : _activeNoteTool = NoteEditTool.Eraser : If ToolEraserBtn IsNot Nothing Then ToolEraserBtn.IsChecked = True
            Case OpenUtauTool.Knife : _activeNoteTool = NoteEditTool.Knife : If ToolKnifeBtn IsNot Nothing Then ToolKnifeBtn.IsChecked = True
            Case OpenUtauTool.PitchPoint : _activeNoteTool = NoteEditTool.Pitch : If ToolPitchBtn IsNot Nothing Then ToolPitchBtn.IsChecked = True
            Case OpenUtauTool.DrawPitch : _activeNoteTool = NoteEditTool.Pitch : If ToolDrawPitchBtn IsNot Nothing Then ToolDrawPitchBtn.IsChecked = True
            Case OpenUtauTool.PitchLine : _activeNoteTool = NoteEditTool.Pitch : If ToolPitchLineBtn IsNot Nothing Then ToolPitchLineBtn.IsChecked = True
            Case OpenUtauTool.PitchSCurve : _activeNoteTool = NoteEditTool.Pitch : If ToolPitchSCurveBtn IsNot Nothing Then ToolPitchSCurveBtn.IsChecked = True
            Case OpenUtauTool.PitchSine : _activeNoteTool = NoteEditTool.Pitch : If ToolPitchSineBtn IsNot Nothing Then ToolPitchSineBtn.IsChecked = True
            Case OpenUtauTool.PitchSmoothen : _activeNoteTool = NoteEditTool.Pitch : If ToolPitchSmoothBtn IsNot Nothing Then ToolPitchSmoothBtn.IsChecked = True
        End Select
        If TxtEditorToolHint IsNot Nothing Then
            Select Case tool
                Case OpenUtauTool.PenPlus : TxtEditorToolHint.Text = "Pen Plus (Ctrl+2): draw continuous notes"
                Case OpenUtauTool.DrawPitch : TxtEditorToolHint.Text = "Draw Pitch: drag to paint PITD · right-drag reset"
                Case OpenUtauTool.PitchLine : TxtEditorToolHint.Text = "Pitch Line: drag start→end"
                Case OpenUtauTool.PitchSCurve : TxtEditorToolHint.Text = "Pitch S-Curve: drag, then move vertically to bend"
                Case OpenUtauTool.PitchSine : TxtEditorToolHint.Text = "Pitch Sine: drag, then move X=λ Y=amp"
                Case OpenUtauTool.PitchSmoothen : TxtEditorToolHint.Text = "Pitch Smoothen: brush to average PITD"
                Case OpenUtauTool.PitchPoint : TxtEditorToolHint.Text = "Pitch Point: drag/add Mode2 control points"
                Case OpenUtauTool.Eraser : TxtEditorToolHint.Text = "Eraser: click/drag notes to delete"
                Case OpenUtauTool.Knife : TxtEditorToolHint.Text = "Knife: click note to split"
                Case OpenUtauTool.Pen : TxtEditorToolHint.Text = "Pen: drag empty row to add note"
                Case Else : TxtEditorToolHint.Text = "Click keys to preview pitch"
            End Select
        End If
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnPenToolRightClick(sender As Object, e As MouseButtonEventArgs)
        Dim cm = CreateFlatLegacyMenu()
        Dim miPen As New MenuItem With {.Header = "Pen Tool (2)", .Foreground = Brushes.White, .IsChecked = Not _penIsPlus}
        AddHandler miPen.Click, Sub() SelectOpenUtauTool(OpenUtauTool.Pen)
        Dim miPlus As New MenuItem With {.Header = "Pen Plus Tool (Ctrl+2)", .Foreground = Brushes.White, .IsChecked = _penIsPlus}
        AddHandler miPlus.Click, Sub() SelectOpenUtauTool(OpenUtauTool.PenPlus)
        cm.Items.Add(miPen)
        cm.Items.Add(miPlus)
        cm.PlacementTarget = TryCast(sender, UIElement)
        cm.IsOpen = True
        e.Handled = True
    End Sub

    Private Sub OnToggleOverwritePitch(sender As Object, e As RoutedEventArgs)
        _overwritePitch = Boolean.Equals(TglOverwritePitch.IsChecked, True)
        TxtStatus.Text = If(_overwritePitch, "Overwrite Pitch Mode ON (replaces existing PITD range).", "Overwrite Pitch Mode OFF (additive PITD).")
    End Sub

    Private Sub OnToolbarToggleTips(sender As Object, e As RoutedEventArgs)
        _showTips = Boolean.Equals(TglBarTips.IsChecked, True)
        _settings.ShowTips = _showTips
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToolbarToggleFinalPitch(sender As Object, e As RoutedEventArgs)
        _showFinalPitch = Boolean.Equals(TglBarFinalPitch.IsChecked, True)
        _settings.ShowFinalPitch = _showFinalPitch
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToolbarTogglePlayTone(sender As Object, e As RoutedEventArgs)
        _playToneOnEdit = Boolean.Equals(TglBarTone.IsChecked, True)
        _settings.PlayToneOnEdit = _playToneOnEdit
        _settings.Save()
    End Sub

    Private Sub OnSnapDivMenuClick(sender As Object, e As RoutedEventArgs)
        Dim cm = CreateFlatLegacyMenu()
        Dim items As (Label As String, Ticks As Integer)() = {
            ("Auto (1/16)", 120), ("1/4", 480), ("1/8", 240), ("1/16", 120),
            ("1/32", 60), ("1/64", 30), ("1/8T", 160), ("1/16T", 80), ("Off", 1)
        }
        For Each it In items
            Dim captured = it
            Dim mi As New MenuItem With {.Header = captured.Label, .Foreground = Brushes.White, .IsChecked = (_snapTicks = captured.Ticks)}
            AddHandler mi.Click, Sub()
                                     _snapTicks = captured.Ticks
                                     _settings.SnapTicks = _snapTicks
                                     _settings.Save()
                                     SyncNoteEditorToolbarButtons()
                                     PianoRollCanvas.InvalidateVisual()
                                 End Sub
            cm.Items.Add(mi)
        Next
        cm.PlacementTarget = TryCast(sender, UIElement)
        cm.IsOpen = True
    End Sub

    Private Sub OnKeyMenuClick(sender As Object, e As RoutedEventArgs)
        Dim cm = CreateFlatLegacyMenu()
        For k = 0 To KeyNames.Length - 1
            Dim captured = k
            Dim mi As New MenuItem With {.Header = $"1={KeyNames(captured)}", .Foreground = Brushes.White, .IsChecked = (_projectKey = captured)}
            AddHandler mi.Click, Sub()
                                     _projectKey = captured
                                     If BtnKeyMenu IsNot Nothing Then BtnKeyMenu.Content = $"1={KeyNames(_projectKey)}"
                                     PianoRollCanvas.InvalidateVisual()
                                 End Sub
            cm.Items.Add(mi)
        Next
        cm.PlacementTarget = TryCast(sender, UIElement)
        cm.IsOpen = True
    End Sub

    ' ═══ Toggleable OpenUtau NotePropertiesControl Drawer (\) ══════
    Private Sub OnToggleNotePropsDrawer(sender As Object, e As RoutedEventArgs)
        SetNotePropsDrawerVisible(Boolean.Equals(TglNotePropsDrawer.IsChecked, True))
    End Sub

    Private Sub SetNotePropsDrawerVisible(visible As Boolean)
        _showNotePropsDrawer = visible
        If TglNotePropsDrawer IsNot Nothing Then TglNotePropsDrawer.IsChecked = visible
        If NotePropertiesDrawer IsNot Nothing Then NotePropertiesDrawer.Visibility = If(visible, Visibility.Visible, Visibility.Collapsed)
        If NotePropsDrawerCol IsNot Nothing Then NotePropsDrawerCol.Width = If(visible, New GridLength(240), New GridLength(0))
        _settings.ShowNotePropertiesDrawer = visible
        _settings.Save()
        If visible Then RefreshNotePropsDrawer()
    End Sub

    Private Sub RefreshNotePropsDrawer()
        If NotePropertiesDrawer Is Nothing OrElse Not _showNotePropsDrawer Then Return
        _suppressNotePropsEvents = True
        Try
            Dim n = _primaryNote
            If n Is Nothing Then
                TxtNpLyric.Text = "" : TxtNpTone.Text = "" : TxtNpIntensity.Text = ""
                TxtNpVel.Text = "" : TxtNpMod.Text = "" : TxtNpEngOverride.Text = ""
                TxtNpPbs.Text = "" : TxtNpPbw.Text = "" : TxtNpPby.Text = "" : TxtNpPbm.Text = ""
                TxtNpVbr.Text = "" : TxtNpFlags.Text = "" : TxtNpEnv.Text = "" : TxtNpStp.Text = ""
                Return
            End If
            TxtNpLyric.Text = n.Lyric
            TxtNpTone.Text = n.NoteNum.ToString()
            TxtNpIntensity.Text = n.Intensity.ToString()
            TxtNpVel.Text = n.Velocity.ToString()
            TxtNpMod.Text = n.Modulation.ToString()
            TxtNpEngOverride.Text = n.ResamplerOverride
            TxtNpPbs.Text = n.PBS
            TxtNpPbw.Text = n.PBW
            TxtNpPby.Text = n.PBY
            TxtNpPbm.Text = n.PBM
            TxtNpVbr.Text = n.VBR
            TxtNpFlags.Text = n.Flags
            TxtNpEnv.Text = n.Envelope
            TxtNpStp.Text = n.StartPoint.ToString("0.#")
        Finally
            _suppressNotePropsEvents = False
        End Try
    End Sub

    Private Sub OnNotePropFieldChanged(sender As Object, e As RoutedEventArgs)
        If _suppressNotePropsEvents OrElse _primaryNote Is Nothing OrElse _activeGroup Is Nothing Then Return
        PushUndo()
        If TxtNpLyric.Text <> _primaryNote.Lyric Then
            LyricLaneService.UpdateNoteLyricAndSync(_activeGroup, _primaryNote, TxtNpLyric.Text)
            RefreshEditNotesSidebar()
        End If
        Dim tmpInt As Integer
        Dim tmpDbl As Double
        If Integer.TryParse(TxtNpTone.Text, tmpInt) Then _primaryNote.NoteNum = Math.Clamp(tmpInt, 12, 120)
        If Integer.TryParse(TxtNpIntensity.Text, tmpInt) Then _primaryNote.Intensity = Math.Clamp(tmpInt, 0, 200)
        If Integer.TryParse(TxtNpVel.Text, tmpInt) Then _primaryNote.Velocity = Math.Clamp(tmpInt, 0, 200)
        If Integer.TryParse(TxtNpMod.Text, tmpInt) Then _primaryNote.Modulation = Math.Clamp(tmpInt, 0, 200)
        _primaryNote.ResamplerOverride = TxtNpEngOverride.Text.Trim()
        _primaryNote.PBS = TxtNpPbs.Text.Trim()
        _primaryNote.PBW = TxtNpPbw.Text.Trim()
        _primaryNote.PBY = TxtNpPby.Text.Trim()
        _primaryNote.PBM = TxtNpPbm.Text.Trim()
        _primaryNote.VBR = TxtNpVbr.Text.Trim()
        _primaryNote.Flags = TxtNpFlags.Text.Trim()
        _primaryNote.Envelope = TxtNpEnv.Text.Trim()
        If Double.TryParse(TxtNpStp.Text, tmpDbl) Then _primaryNote.StartPoint = tmpDbl
        PianoRollCanvas.InvalidateVisual()
    End Sub

    ' ═══ OpenUtau PITD Curve Tool Algorithms (NoteEditStates.cs) ═══
    Private Function IsPitchCurveTool() As Boolean
        Return _ouTool = OpenUtauTool.DrawPitch OrElse
               _ouTool = OpenUtauTool.PitchLine OrElse
               _ouTool = OpenUtauTool.PitchSCurve OrElse
               _ouTool = OpenUtauTool.PitchSine OrElse
               _ouTool = OpenUtauTool.PitchSmoothen
    End Function

    Private Function PointToToneDouble(pxY As Single, rollTop As Single) As Double
        Return _topMidiNote - ((pxY - rollTop) / Math.Max(1.0F, _rowHeight)) + 0.5
    End Function

    Private Sub CommitPitdSegment(t0 As Long, val0 As Double, t1 As Long, val1 As Double)
        If _activeGroup Is Nothing Then Return
        ExpressionCurveService.SetSpan(_activeGroup, "pitd", t1, val1, t0)
    End Sub

    Private Sub ApplySmoothenPitchBrush(centerTick As Long)
        If _activeGroup Is Nothing Then Return
        Const brushRadius As Integer = 10
        Const kernelRadius As Integer = 3
        Dim baseTick = CLng(Math.Round(centerTick / 5.0) - brushRadius) * 5L
        Dim updates As New List(Of (Tick As Long, Val As Double))()
        For stepIdx = 0 To brushRadius * 2
            Dim tk = baseTick + stepIdx * 5L
            Dim sum = 0.0
            Dim cnt = 0
            For k = -kernelRadius To kernelRadius
                sum += ExpressionCurveService.Sample(_activeGroup, "pitd", tk + k * 5L)
                cnt += 1
            Next
            updates.Add((tk, Math.Round(sum / cnt)))
        Next
        For Each u In updates
            ExpressionCurveService.SetPoint(_activeGroup, "pitd", u.Tick, u.Val)
        Next
    End Sub

    Private Sub RecomputePitchCurvePreview(rollTop As Single)
        _pitchToolPreviewPts.Clear()
        Dim tA = CLng(Math.Max(0, XToTick(_pitchCurveStartPx.X)))
        Dim tB = CLng(Math.Max(0, XToTick(_pitchCurveEndPx.X)))
        Dim toneA = PointToToneDouble(_pitchCurveStartPx.Y, rollTop)
        Dim toneB = PointToToneDouble(_pitchCurveEndPx.Y, rollTop)
        If tA > tB Then
            Dim tmpT = tA : tA = tB : tB = tmpT
            Dim tmpN = toneA : toneA = toneB : toneB = tmpN
        End If
        Dim total = Math.Max(5.0, CDbl(tB - tA))
        Dim effSpacing = Math.Clamp(_pitchSineSpacingTicks, 5.0, total)
        Dim x = (tA \ 5L) * 5L
        While x <= tB
            Dim t = Math.Clamp((x - tA) / total, 0.0, 1.0)
            Dim tone As Double
            Select Case _ouTool
                Case OpenUtauTool.PitchSine
                    Dim center = toneA + (toneB - toneA) * t
                    Dim fadeTicks = Math.Max(5.0, Math.Min(total * 0.1, effSpacing))
                    Dim env = Math.Min(Math.Clamp((x - tA) / fadeTicks, 0.0, 1.0), Math.Clamp((tB - x) / fadeTicks, 0.0, 1.0))
                    Dim phase = 2.0 * Math.PI * (x - tA) / effSpacing
                    tone = center + Math.Sin(phase) * (_pitchSineAmpCents / 100.0) * env
                Case OpenUtauTool.PitchSCurve
                    Dim a = Math.Pow(t, _pitchSCurveStrength)
                    Dim b = Math.Pow(1.0 - t, _pitchSCurveStrength)
                    tone = toneA + (toneB - toneA) * (a / Math.Max(0.00001, a + b))
                Case Else
                    tone = toneA + (toneB - toneA) * t
            End Select
            _pitchToolPreviewPts.Add((x, tone))
            x += 5L
        End While
    End Sub

    Private Sub CommitPitchCurvePreview()
        If _activeGroup Is Nothing OrElse _pitchToolPreviewPts.Count = 0 Then Return
        PushUndo()
        If _overwritePitch Then
            Dim curve As ExpressionCurve = Nothing
            If _activeGroup.Curves.TryGetValue("pitd", curve) Then
                Dim minT = _pitchToolPreviewPts(0).Tick
                Dim maxT = _pitchToolPreviewPts(_pitchToolPreviewPts.Count - 1).Tick
                curve.Points.RemoveAll(Function(p) p.Tick >= minT AndAlso p.Tick <= maxT)
            End If
        End If
        ' Boundary anchors ±5 ticks (exact OpenUtau PitchCurveState.ComputeBoundaryAnchors behavior)
        Dim firstT = Math.Max(0L, _pitchToolPreviewPts(0).Tick - 5L)
        Dim lastT = _pitchToolPreviewPts(_pitchToolPreviewPts.Count - 1).Tick + 5L
        Dim firstAnchorVal = ExpressionCurveService.Sample(_activeGroup, "pitd", firstT)
        Dim lastAnchorVal = ExpressionCurveService.Sample(_activeGroup, "pitd", lastT)
        ExpressionCurveService.SetPoint(_activeGroup, "pitd", firstT, firstAnchorVal)
        For Each pt In _pitchToolPreviewPts
            Dim baseNote = _activeGroup.Notes.FirstOrDefault(Function(n) Not n.IsRest AndAlso pt.Tick >= n.Position AndAlso pt.Tick <= n.Position + n.Duration)
            If baseNote Is Nothing Then Continue For
            Dim deltaCents = Math.Round((pt.Tone - baseNote.NoteNum) * 100.0)
            ExpressionCurveService.SetPoint(_activeGroup, "pitd", pt.Tick, deltaCents)
        Next
        ExpressionCurveService.SetPoint(_activeGroup, "pitd", lastT, lastAnchorVal)
        _pitchToolPreviewPts.Clear()
    End Sub
End Class