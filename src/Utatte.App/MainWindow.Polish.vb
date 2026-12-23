Imports System.IO
Imports System.Text.Json
Imports Microsoft.Win32
Imports SkiaSharp
Imports Utatte.Audio.Mixing
Imports Utatte.Core.Interfaces
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Models
Imports Utatte.Core.Pitch
Imports Utatte.Phonemizers.BuiltIn

Partial Class MainWindow
    Private _noteClipboardJson As String = String.Empty
    Private _showMixerConsole As Boolean = False
    Private _seekStartTicks As Long = 0

    ' ═══ Studio One–style Bottom Console Mixer ═════════════════════
    Private Sub OnToggleMixerView(sender As Object, e As RoutedEventArgs)
        _showMixerConsole = Boolean.Equals(TglMixer.IsChecked, True)
        MixerConsoleHost.Visibility = If(_showMixerConsole, Visibility.Visible, Visibility.Collapsed)
        DetailCardsHost.Visibility = If(_showMixerConsole, Visibility.Collapsed, Visibility.Visible)
        BottomPanelRow.Height = New GridLength(0)
        If _showMixerConsole Then RebuildMixerUi()
    End Sub

    Private Sub RebuildMixerUi()
        If MixerStripsPanel Is Nothing Then Return
        MixerStripsPanel.Children.Clear()

        For i = 0 To _project.Tracks.Count - 1
            Dim tr = _project.Tracks(i)
            Dim isActive = (tr Is _activeTrack)
            Dim accentColor As Color = Color.FromRgb(&HE0, &H52, &H8A)
            Try
                accentColor = CType(ColorConverter.ConvertFromString(tr.ColorHex), Color)
            Catch
            End Try

            Dim strip As New Border With {
                .Width = 96,
                .Margin = New Thickness(0, 0, 5, 0),
                .Background = New SolidColorBrush(If(isActive, Color.FromRgb(&H31, &H32, &H36), Color.FromRgb(&H2A, &H2B, &H2E))),
                .CornerRadius = New CornerRadius(2)
            }

            Dim stripDock As New DockPanel()

            ' Studio One–style color-coded track bottom bar
            Dim bottomBar As New Border With {
                .Background = New SolidColorBrush(accentColor),
                .Padding = New Thickness(5, 3, 5, 3)
            }
            DockPanel.SetDock(bottomBar, Dock.Bottom)
            bottomBar.Child = New TextBlock With {
                .Text = $"{i + 1} {tr.Name}",
                .FontSize = 10,
                .FontWeight = FontWeights.SemiBold,
                .Foreground = Brushes.White,
                .HorizontalAlignment = HorizontalAlignment.Center,
                .TextTrimming = TextTrimming.CharacterEllipsis
            }
            stripDock.Children.Add(bottomBar)

            ' Pan knob/slider + M / S controls at top
            Dim topStack As New StackPanel With {.Margin = New Thickness(6, 5, 6, 4)}
            DockPanel.SetDock(topStack, Dock.Top)

            Dim msRow As New Grid With {.Margin = New Thickness(0, 0, 0, 4)}
            msRow.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
            msRow.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(3)})
            msRow.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})

            Dim mBtn As New Primitives.ToggleButton With {
                .Content = "M",
                .IsChecked = tr.IsMuted,
                .Height = 19,
                .Padding = New Thickness(0),
                .FontSize = 9.5,
                .Style = CType(FindResource("FlatToggle"), Style)
            }
            AddHandler mBtn.Click, Sub(s, ev)
                                       tr.IsMuted = Boolean.Equals(mBtn.IsChecked, True)
                                       RebuildTrackListUi()
                                       ArrangementCanvas.InvalidateVisual()
                                   End Sub
            Grid.SetColumn(mBtn, 0)
            msRow.Children.Add(mBtn)

            Dim sBtn As New Primitives.ToggleButton With {
                .Content = "S",
                .IsChecked = tr.IsSolo,
                .Height = 19,
                .Padding = New Thickness(0),
                .FontSize = 9.5,
                .Style = CType(FindResource("FlatToggle"), Style)
            }
            AddHandler sBtn.Click, Sub(s, ev)
                                       tr.IsSolo = Boolean.Equals(sBtn.IsChecked, True)
                                       RebuildTrackListUi()
                                       ArrangementCanvas.InvalidateVisual()
                                   End Sub
            Grid.SetColumn(sBtn, 2)
            msRow.Children.Add(sBtn)
            topStack.Children.Add(msRow)

            Dim panLabel As New TextBlock With {
                .Text = FormatPan(tr.Pan),
                .FontSize = 9.5,
                .Foreground = New SolidColorBrush(Color.FromRgb(&H9E, &HA4, &HAE)),
                .HorizontalAlignment = HorizontalAlignment.Center
            }
            Dim panSlider As New Slider With {
                .Minimum = -1.0,
                .Maximum = 1.0,
                .Value = tr.Pan,
                .TickFrequency = 0.05,
                .SmallChange = 0.05,
                .ToolTip = "Pan (Left / Center / Right)"
            }
            AddHandler panSlider.ValueChanged, Sub(s, ev)
                                                   tr.Pan = Math.Round(panSlider.Value, 2)
                                                   panLabel.Text = FormatPan(tr.Pan)
                                               End Sub
            topStack.Children.Add(panSlider)
            topStack.Children.Add(panLabel)
            stripDock.Children.Add(topStack)

            ' Vertical Volume Fader + dB readout
            Dim faderStack As New StackPanel With {.Margin = New Thickness(0, 2, 0, 4), .HorizontalAlignment = HorizontalAlignment.Center}
            Dim dbLabel As New TextBlock With {
                .Text = $"{tr.VolumeDb:+0.0;-0.0;0.0} dB",
                .FontFamily = New FontFamily("Consolas"),
                .FontSize = 10,
                .Foreground = New SolidColorBrush(Color.FromRgb(&HD4, &HD8, &HDE)),
                .HorizontalAlignment = HorizontalAlignment.Center,
                .Margin = New Thickness(0, 0, 0, 2)
            }
            Dim fader As New Slider With {
                .Orientation = Orientation.Vertical,
                .Minimum = -36.0,
                .Maximum = 6.0,
                .Value = tr.VolumeDb,
                .Height = 68,
                .HorizontalAlignment = HorizontalAlignment.Center,
                .ToolTip = "Track Volume (dB)"
            }
            AddHandler fader.ValueChanged, Sub(s, ev)
                                               tr.VolumeDb = Math.Round(fader.Value, 1)
                                               dbLabel.Text = $"{tr.VolumeDb:+0.0;-0.0;0.0} dB"
                                           End Sub
            faderStack.Children.Add(dbLabel)
            faderStack.Children.Add(fader)
            stripDock.Children.Add(faderStack)

            strip.Child = stripDock
            AddHandler strip.MouseLeftButtonDown, Sub(s, ev)
                                                      SelectActiveTrack(tr)
                                                      RebuildMixerUi()
                                                  End Sub
            MixerStripsPanel.Children.Add(strip)
        Next
    End Sub

    Private Shared Function FormatPan(pan As Double) As String
        If Math.Abs(pan) < 0.03 Then Return "C"
        If pan < 0 Then Return $"L{CInt(Math.Round(Math.Abs(pan) * 100))}"
        Return $"R{CInt(Math.Round(pan * 100))}"
    End Function

    ' ═══ Clipboard: Copy / Cut / Paste / Duplicate ═════════════════
    Private Sub OnCopyNotes(sender As Object, e As RoutedEventArgs)
        If _selectedNotes.Count = 0 Then Return
        Dim sorted = _selectedNotes.OrderBy(Function(n) n.Position).ToList()
        _noteClipboardJson = JsonSerializer.Serialize(sorted)
        TxtStatus.Text = $"Copied {sorted.Count} note(s)."
    End Sub

    Private Sub OnCutNotes(sender As Object, e As RoutedEventArgs)
        If _selectedNotes.Count = 0 Then Return
        OnCopyNotes(sender, e)
        OnDeleteSelected(sender, e)
    End Sub

    Private Sub OnPasteNotes(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing OrElse String.IsNullOrWhiteSpace(_noteClipboardJson) Then Return
        Dim pasted = JsonSerializer.Deserialize(Of List(Of UtatteNote))(_noteClipboardJson)
        If pasted Is Nothing OrElse pasted.Count = 0 Then Return

        PushUndo()
        Dim minPos = pasted.Min(Function(n) n.Position)
        Dim targetTick = If(_seekStartTicks > 0, _seekStartTicks,
                            If(_selectedNotes.Count > 0, _selectedNotes.Max(Function(n) n.Position + n.Duration), 0L))
        _selectedNotes.Clear()
        For Each n In pasted
            n.Id = Guid.NewGuid().ToString("N")
            n.Position = Math.Max(0L, targetTick + (n.Position - minPos))
            _activeGroup.Notes.Add(n)
            _selectedNotes.Add(n)
        Next
        _primaryNote = pasted(0)
        LyricLaneService.SyncLanesFromExistingNotes(_activeGroup)
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Pasted {pasted.Count} note(s)."
    End Sub

    Private Sub OnDuplicateNotes(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing OrElse _selectedNotes.Count = 0 Then Return
        Dim orig = _selectedNotes.OrderBy(Function(n) n.Position).ToList()
        Dim json = JsonSerializer.Serialize(orig)
        Dim dupes = JsonSerializer.Deserialize(Of List(Of UtatteNote))(json)
        If dupes Is Nothing OrElse dupes.Count = 0 Then Return

        PushUndo()
        Dim spanStart = orig.Min(Function(n) n.Position)
        Dim spanEnd = orig.Max(Function(n) n.Position + n.Duration)
        Dim offset = Math.Max(120L, spanEnd - spanStart)

        _selectedNotes.Clear()
        For Each n In dupes
            n.Id = Guid.NewGuid().ToString("N")
            n.Position += offset
            _activeGroup.Notes.Add(n)
            _selectedNotes.Add(n)
        Next
        _primaryNote = dupes(0)
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Duplicated {dupes.Count} note(s)."
    End Sub

    ' ═══ Split & Merge Notes ═══════════════════════════════════════
    Private Sub OnSplitSelectedNote(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing OrElse _primaryNote Is Nothing Then Return
        Dim n = _primaryNote
        If n.Duration < 60 Then
            TxtStatus.Text = "Note is too short to split."
            Return
        End If

        PushUndo()
        Dim splitTick = If(_seekStartTicks > n.Position + 15 AndAlso _seekStartTicks < n.Position + n.Duration - 15,
                           _seekStartTicks,
                           n.Position + (n.Duration \ 2))
        Dim leftDur = splitTick - n.Position
        Dim rightDur = (n.Position + n.Duration) - splitTick
        n.Duration = leftDur

        Dim second As New UtatteNote With {
            .Position = splitTick,
            .Duration = rightDur,
            .NoteNum = n.NoteNum,
            .Lyric = "-",
            .Intensity = n.Intensity,
            .Velocity = n.Velocity,
            .Modulation = n.Modulation,
            .Flags = n.Flags,
            .Envelope = n.Envelope
        }
        _activeGroup.Notes.Add(second)
        SelectSingleNote(second)
        If _showLyricLanes Then LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = "Split note cleanly (second half marked as slur)."
    End Sub

    Private Sub OnMergeSelectedNotes(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing OrElse _selectedNotes.Count < 2 Then
            TxtStatus.Text = "Select 2 or more notes to merge."
            Return
        End If
        PushUndo()
        Dim sorted = _selectedNotes.OrderBy(Function(n) n.Position).ToList()
        Dim keeper = sorted(0)
        Dim maxEnd = sorted.Max(Function(n) n.Position + n.Duration)
        keeper.Duration = Math.Max(15L, maxEnd - keeper.Position)
        For i = 1 To sorted.Count - 1
            _activeGroup.Notes.Remove(sorted(i))
        Next
        SelectSingleNote(keeper)
        If _showLyricLanes Then LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Merged {sorted.Count} notes."
    End Sub

    Private Sub NudgeSelectedNotes(deltaTicks As Long, deltaSemitones As Integer)
        If _selectedNotes.Count = 0 Then Return
        PushUndo()
        For Each n In _selectedNotes
            n.Position = Math.Max(0L, n.Position + deltaTicks)
            n.NoteNum = Math.Clamp(n.NoteNum + deltaSemitones, MinMidiNote, MaxMidiNote)
        Next
        If _showLyricLanes Then LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    ' ═══ Vibrato Presets ═══════════════════════════════════════════
    Private Sub OnVibratoPresetChanged(sender As Object, e As SelectionChangedEventArgs)
        If _suppressInspectorEvents OrElse _selectedNotes.Count = 0 Then Return
        Dim item = TryCast(CmbVibratoPreset.SelectedItem, ComboBoxItem)
        If item Is Nothing Then Return
        Dim preset = item.Content?.ToString()
        Dim vbr = String.Empty
        Select Case preset
            Case "Subtle" : vbr = "55,190,22,30,25,0,0,0"
            Case "Pop" : vbr = "65,165,38,20,20,0,0,0"
            Case "Ballad" : vbr = "78,220,52,25,25,0,0,0"
        End Select

        PushUndo()
        For Each n In _selectedNotes
            n.VBR = vbr
        Next
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Applied '{preset}' vibrato."
    End Sub

    ' ═══ Mode2 Pitch Point Right-Click Menu ════════════════════════
    Private Sub OnPianoRollRightClick(sender As Object, e As MouseButtonEventArgs)
        If _activeGroup Is Nothing Then Return
        Dim px = ToCanvasPixels(e.GetPosition(PianoRollCanvas))
        Dim rollTop = GetLaneOffsetY()
        Dim canvasH = CSng(PianoRollCanvas.ActualHeight * GetDpiScale())
        Dim bl = GetBottomLayout(canvasH, rollTop)
        If _showExpressionLane AndAlso HandleExpressionMouseDown(px, bl.ExprTop, bl.ExprH, isRightClick:=True) Then Return
        If _showEnvelopeStrip AndAlso HandlePhonemeMouseDown(px, bl.WavePhTop, bl.WavePhH, isRightClick:=True) Then Return
        If Not _showPitchOverlay OrElse _activeGroup.PitchMode <> PitchMode.Mode2 Then Return
        Dim pitchNote As UtatteNote = Nothing
        Dim pitchIdx As Integer = -1

        If HitTestPitchPoint(px, pitchNote, pitchIdx) Then
            Dim menu As New ContextMenu()
            Dim cycleShape As New MenuItem With {.Header = "Cycle Curve Shape (S / R / J / L)"}
            AddHandler cycleShape.Click, Sub(s, ev)
                                             PushUndo()
                                             Dim pts = PitchCurveCompiler.ParseMode2Points(pitchNote)
                                             If pitchIdx >= 0 AndAlso pitchIdx < pts.Count Then
                                                 Dim cur = pts(pitchIdx).CurveType
                                                 Dim nxt = If(cur = "s" OrElse cur = "", "r", If(cur = "r", "j", If(cur = "j", "l", "s")))
                                                 pts(pitchIdx) = New PitchPoint(pts(pitchIdx).TimeMs, pts(pitchIdx).OffsetDeciSemitones, nxt)
                                                 PitchCurveCompiler.SaveMode2Points(pitchNote, pts)
                                                 PianoRollCanvas.InvalidateVisual()
                                                 TxtStatus.Text = $"Curve shape set to '{nxt.ToUpperInvariant()}'."
                                             End If
                                         End Sub
            menu.Items.Add(cycleShape)

            Dim delPt As New MenuItem With {.Header = "Delete Pitch Point"}
            AddHandler delPt.Click, Sub(s, ev)
                                        PushUndo()
                                        Dim pts = PitchCurveCompiler.ParseMode2Points(pitchNote)
                                        If pitchIdx >= 0 AndAlso pitchIdx < pts.Count Then
                                            pts.RemoveAt(pitchIdx)
                                            PitchCurveCompiler.SaveMode2Points(pitchNote, pts)
                                            PianoRollCanvas.InvalidateVisual()
                                        End If
                                    End Sub
            menu.Items.Add(delPt)
            menu.IsOpen = True
            e.Handled = True
            Return
        End If

        ' Otherwise, allow adding a Mode2 bend point on any hovered note
        Dim laneY = GetLaneOffsetY()
        Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0
        For Each n In _activeGroup.Notes
            Dim x = TickToX(n.Position)
            Dim w = Math.Max(8.0F, n.Duration * _pixelsPerTick)
            Dim y = laneY + (_topMidiNote - n.NoteNum) * _rowHeight
            If px.X >= x AndAlso px.X <= x + w AndAlso px.Y >= y - _rowHeight AndAlso px.Y <= y + _rowHeight * 2 Then
                Dim addMenu As New ContextMenu()
                Dim addPt As New MenuItem With {.Header = "Add Pitch Bend Point"}
                AddHandler addPt.Click, Sub(s, ev)
                                            PushUndo()
                                            Dim pts = PitchCurveCompiler.ParseMode2Points(n)
                                            Dim timeMs = (XToTick(px.X) - n.Position) / ticksPerMs
                                            Dim targetPitch = _topMidiNote - (((px.Y - laneY) - _rowHeight * 0.5F) / _rowHeight)
                                            Dim deci = Math.Clamp((targetPitch - n.NoteNum) * 10.0, -240.0, 240.0)
                                            pts.Add(New PitchPoint(timeMs, deci, "s"))
                                            pts = pts.OrderBy(Function(p) p.TimeMs).ToList()
                                            PitchCurveCompiler.SaveMode2Points(n, pts)
                                            PianoRollCanvas.InvalidateVisual()
                                        End Sub
                addMenu.Items.Add(addPt)
                addMenu.IsOpen = True
                e.Handled = True
                Return
            End If
        Next
    End Sub

    ' ═══ Arrangement Part Right-Click Context Menu ═════════════════
    Private Sub OnArrangementRightClick(sender As Object, e As MouseButtonEventArgs)
        Dim dpi = VisualTreeHelper.GetDpi(ArrangementCanvas)
        Dim scale = Math.Max(1.0F, CSng(dpi.DpiScaleY))
        Dim pxX = CSng(e.GetPosition(ArrangementCanvas).X * dpi.DpiScaleX)
        Dim pxY = CSng(e.GetPosition(ArrangementCanvas).Y * dpi.DpiScaleY)
        Dim headerW = ArrangeHeaderWidthDip * scale
        Dim arrangerH = GetArrangerLaneHeight(scale)
        Dim rulerH = ArrangeRulerHeightDip * scale
        Dim trackH = ArrangeTrackHeightDip * scale

        ' Right-click inside Arranger lane (existing section OR empty lane -> Add New Section...)
        If pxY < arrangerH AndAlso pxX >= headerW Then
            Dim clickTick = ArrangeXToTick(pxX, headerW)
            Dim hitSec = _project.ArrangerSections.FirstOrDefault(Function(sec) clickTick >= sec.StartTick AndAlso clickTick <= sec.StartTick + sec.DurationTicks)
            _selectedArrangerSection = hitSec
            ShowArrangerContextMenu(hitSec)
            e.Handled = True
            Return
        End If

        Dim tracksTop = arrangerH + rulerH
        If pxY < tracksTop Then Return

        Dim trackIdx = CInt(Math.Floor(((pxY - tracksTop) + _arrangeScrollY) / trackH))
        If trackIdx < 0 OrElse trackIdx >= _project.Tracks.Count Then Return
        Dim tr = _project.Tracks(trackIdx)

        ' Right-click on left Track Header -> Rename / Duplicate / Delete Track!
        If pxX < headerW Then
            SelectActiveTrack(tr)
            Dim tMenu As New ContextMenu()
            Dim miAddVocal As New MenuItem With {.Header = "+ Add Vocal Track"}
            AddHandler miAddVocal.Click, Sub() OnAddVocalTrack(sender, Nothing)
            Dim miAddUst As New MenuItem With {.Header = "+ Add UST Track..."}
            AddHandler miAddUst.Click, Sub() OnImportUstAsTrack(sender, Nothing)
            Dim miAddAudio As New MenuItem With {.Header = "+ Add Audio Track..."}
            AddHandler miAddAudio.Click, Sub() OnImportAudioTrack(sender, Nothing)
            Dim miDel As New MenuItem With {.Header = $"Delete Track '{tr.Name}'", .IsEnabled = (_project.Tracks.Count > 1)}
            AddHandler miDel.Click, Sub()
                                        SelectActiveTrack(tr)
                                        OnDeleteActiveTrack(sender, Nothing)
                                        ArrangementCanvas.InvalidateVisual()
                                    End Sub
            tMenu.Items.Add(miAddVocal)
            tMenu.Items.Add(miAddUst)
            tMenu.Items.Add(miAddAudio)
            tMenu.Items.Add(New Separator())
            tMenu.Items.Add(miDel)
            tMenu.IsOpen = True
            e.Handled = True
            Return
        End If

        For Each gRef In tr.GroupRefs
            Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gRef.GroupId)
            Dim x = ArrangeTickToX(gRef.Position, headerW)
            Dim w = Math.Max(28.0F * scale, GetPartDurationTicks(grp) * _arrangePixelsPerTick)
            If pxX >= x AndAlso pxX <= x + w Then
                Dim cm As New ContextMenu()
                Dim openItem As New MenuItem With {.Header = "Open in Piano Roll"}
                AddHandler openItem.Click, Sub(s, ev) OpenPartInPianoRoll(tr, gRef)
                cm.Items.Add(openItem)

                Dim dupItem As New MenuItem With {.Header = "Duplicate Part"}
                AddHandler dupItem.Click, Sub(s, ev)
                                              PushUndo()
                                              Dim cloneJson = JsonSerializer.Serialize(grp)
                                              Dim cloneGrp = JsonSerializer.Deserialize(Of NoteGroup)(cloneJson)
                                              cloneGrp.Id = Guid.NewGuid().ToString("N")
                                              cloneGrp.Name = $"{grp.Name} Copy"
                                              _project.NoteGroups.Add(cloneGrp)
                                              Dim dur = GetPartDurationTicks(grp)
                                              tr.GroupRefs.Add(New NoteGroupRef With {.GroupId = cloneGrp.Id, .Position = gRef.Position + dur})
                                              ArrangementCanvas.InvalidateVisual()
                                          End Sub
                cm.Items.Add(dupItem)

                Dim delItem As New MenuItem With {.Header = "Delete Part"}
                AddHandler delItem.Click, Sub(s, ev)
                                              PushUndo()
                                              tr.GroupRefs.Remove(gRef)
                                              ArrangementCanvas.InvalidateVisual()
                                          End Sub
                cm.Items.Add(delItem)
                cm.IsOpen = True
                e.Handled = True
                Return
            End If
        Next
    End Sub

    ' ═══ Individual Vocal Stem Export (for DAW Mixing) ═════════════
    Private Async Sub OnExportStems(sender As Object, e As RoutedEventArgs)
        Dim dlg As New OpenFolderDialog With {.Title = "Choose Folder to Export Individual Vocal Stems (.wav)"}
        If dlg.ShowDialog() <> True Then Return

        TxtStatus.Text = "Exporting vocal stems..."
        Dim exported = 0
        Dim tempStemDir = Path.Combine(Path.GetTempPath(), "Utatte", "stems")
        Directory.CreateDirectory(tempStemDir)
        Dim ticksPerSec = (_project.Tempo * 480.0) / 60.0

        For i = 0 To _project.Tracks.Count - 1
            Dim tr = _project.Tracks(i)
            If tr.IsMuted OrElse tr.GroupRefs.Count = 0 Then Continue For
            Dim vb = _singers.FirstOrDefault(Function(s) String.Equals(s.Id, tr.VoicebankId, StringComparison.OrdinalIgnoreCase))
            If vb Is Nothing Then vb = _activeVoicebank
            If vb Is Nothing OrElse vb.Kind <> VoicebankKind.ClassicUtau Then Continue For

            Dim trackStems As New List(Of MixStemInput)()
            For Each gRef In tr.GroupRefs
                Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gRef.GroupId)
                If grp Is Nothing OrElse grp.Notes.Count = 0 Then Continue For
                If _showLyricLanes Then
                    LyricLaneService.ProjectSyllablesToNotes(grp)
                    If grp.SyllableSpans.Count = 0 Then Continue For
                End If
                Dim rawStem = Path.Combine(tempStemDir, $"exp_{tr.Id}_{gRef.Id}_{Guid.NewGuid():N}.wav")
                Dim req As New RenderRequest With {
                    .ProjectTempo = _project.Tempo,
                    .Voicebank = vb,
                    .ResamplerPath = _project.DefaultResamplerPath,
                    .ExternalWavtoolPath = _project.ExternalWavtoolPath,
                    .UseBuiltInWavtool = _project.UseBuiltInWavtool,
                    .Phonemizer = PhonemizerRegistry.GetById(tr.PhonemizerId),
                    .PitchMode = grp.PitchMode,
                    .SourceGroup = grp,
                    .OutputPath = rawStem,
                    .Notes = grp.Notes
                }
                Dim res = Await GetActiveRenderEngine().RenderAsync(req, Threading.CancellationToken.None)
                If res.Succeeded Then
                    trackStems.Add(New MixStemInput With {
                        .FilePath = res.OutputWavPath,
                        .StartOffsetSeconds = Math.Max(0.0, gRef.Position / ticksPerSec),
                        .GainDb = tr.VolumeDb,
                        .Pan = tr.Pan
                    })
                End If
            Next

            If trackStems.Count > 0 Then
                Dim safeName = String.Concat(tr.Name.Select(Function(c) If(Path.GetInvalidFileNameChars().Contains(c), "_"c, c)))
                Dim outPath = Path.Combine(dlg.FolderName, $"{i + 1:00}_{safeName}.wav")
                If MultiTrackMixer.MixToStereoWav(trackStems, outPath) Then exported += 1
            End If
        Next

        TxtStatus.Text = $"Exported {exported} vocal stem(s) to {Path.GetFileName(dlg.FolderName)}."
    End Sub
End Class
