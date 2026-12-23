Imports System.Diagnostics
Imports System.IO
Imports System.Windows.Controls.Primitives
Imports Microsoft.Win32
Imports SkiaSharp
Imports Utatte.Audio.Mixing
Imports Utatte.Bridges.OpenUtau
Imports Utatte.Core.Arranger
Imports Utatte.Core.Codecs
Imports Utatte.Core.Interfaces
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Mixing
Imports Utatte.Core.Models
Imports Utatte.Core.Voicebanks
Imports Utatte.Phonemizers.BuiltIn

Partial Class MainWindow
    Private ReadOnly _renderCache As New RenderCacheState()
    Private _showMixerView As Boolean = False
    Private _suppressArrangeOverlayRebuild As Boolean = False
    Private _pausedPlayheadTicks As Double = -1.0

    ' ═══ Top Bar Real WPF ComboBox Handlers ════════════════════════
    Private Sub OnQuantizeComboChanged(sender As Object, e As SelectionChangedEventArgs)
        If Not IsLoaded OrElse CmbQuantize Is Nothing Then Return
        Dim item = TryCast(CmbQuantize.SelectedItem, ComboBoxItem)
        If item Is Nothing Then Return
        Dim label = If(item.Content?.ToString(), "1/16")
        _settings.QuantizeLabel = label
        _settings.Save()
        If TxtQuantizeVal IsNot Nothing Then TxtQuantizeVal.Text = label
    End Sub

    Private Sub OnTimebaseComboChanged(sender As Object, e As SelectionChangedEventArgs)
        If Not IsLoaded OrElse CmbTimebase Is Nothing Then Return
        Dim item = TryCast(CmbTimebase.SelectedItem, ComboBoxItem)
        If item Is Nothing Then Return
        Dim label = If(item.Content?.ToString(), "Bars")
        _settings.TimebaseMode = label
        _settings.Save()
        If TxtTimebaseVal IsNot Nothing Then TxtTimebaseVal.Text = label
        If ArrangementCanvas IsNot Nothing Then ArrangementCanvas.InvalidateVisual()
        If PianoRollCanvas IsNot Nothing Then PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnSnapModeComboChanged(sender As Object, e As SelectionChangedEventArgs)
        If Not IsLoaded OrElse CmbSnapMode Is Nothing Then Return
        Dim item = TryCast(CmbSnapMode.SelectedItem, ComboBoxItem)
        If item Is Nothing Then Return
        Dim label = If(item.Content?.ToString(), "Adaptive")
        _settings.SnapMode = label
        _settings.Save()
        If TxtSnapModeVal IsNot Nothing Then TxtSnapModeVal.Text = label
        If ArrangementCanvas IsNot Nothing Then ArrangementCanvas.InvalidateVisual()
        If PianoRollCanvas IsNot Nothing Then PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnTimeSigComboChanged(sender As Object, e As SelectionChangedEventArgs)
        If Not IsLoaded OrElse CmbTimeSig Is Nothing OrElse _project Is Nothing Then Return
        Dim item = TryCast(CmbTimeSig.SelectedItem, ComboBoxItem)
        If item Is Nothing Then Return
        Dim raw = If(item.Content?.ToString(), "4/4")
        Dim parts = raw.Split("/"c)
        Dim num As Integer = 4
        Dim den As Integer = 4
        If parts.Length = 2 AndAlso Integer.TryParse(parts(0), num) AndAlso Integer.TryParse(parts(1), den) Then
            _project.TimeSigNumerator = Math.Clamp(num, 1, 16)
            _project.TimeSigDenominator = Math.Clamp(den, 1, 16)
            If ArrangementCanvas IsNot Nothing Then ArrangementCanvas.InvalidateVisual()
            If PianoRollCanvas IsNot Nothing Then PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnToggleLoopSong(sender As Object, e As RoutedEventArgs)
        Dim enabled = Boolean.Equals(TglLoopSong.IsChecked, True)
        _project.LoopSong = enabled
        _audio.LoopEnabled = enabled
        UpdateLoopStartSeconds()
        SyncMixerGeneralControls()
    End Sub

    Private Sub OnToggleMetronome(sender As Object, e As RoutedEventArgs)
        _settings.MetronomeEnabled = Boolean.Equals(TglMetronome.IsChecked, True)
        _settings.Save()
        TxtStatus.Text = If(_settings.MetronomeEnabled, "Metronome enabled.", "Metronome disabled.")
    End Sub

    Private Sub UpdateLoopStartSeconds()
        Dim beatsPerBar = Math.Max(1, _project.TimeSigNumerator)
        Dim startTicks = Math.Max(0, _project.LoopStartBar - 1) * CLng(_project.Resolution) * beatsPerBar
        Dim ticksPerSec = (Math.Max(20.0, _project.Tempo) * _project.Resolution) / 60.0
        _audio.LoopStartSeconds = startTicks / ticksPerSec
    End Sub

    ' ═══ Arranger | Mixer Mode Tabs ════════════════════════════════
    Private Sub OnSelectArrangerTab(sender As Object, e As RoutedEventArgs)
        SetMixerViewVisible(False)
        SetArrangementViewVisible(True)
    End Sub

    Private Sub OnSelectMixerTab(sender As Object, e As RoutedEventArgs)
        SetMixerViewVisible(True)
    End Sub

    Private Sub SetMixerViewVisible(showMixer As Boolean)
        _showMixerView = showMixer
        If TabArrangerBtn IsNot Nothing Then TabArrangerBtn.IsChecked = Not showMixer
        If TabMixerBtn IsNot Nothing Then TabMixerBtn.IsChecked = showMixer
        If MixerViewHost IsNot Nothing Then
            MixerViewHost.Visibility = If(showMixer, Visibility.Visible, Visibility.Collapsed)
        End If
        If showMixer Then
            _showAudioEditor = False
            AudioEditorHost.Visibility = Visibility.Collapsed
            ArrangementHost.Visibility = Visibility.Collapsed
            CanvasHost.Visibility = Visibility.Collapsed
            BuildOrRefreshMixerGeneralView()
            TxtStatus.Text = "Mixer / General — adjust levels, bus balance, default engine (per-note ENG preserved), and essential FX."
        End If
    End Sub

    ' ═══ Single Flat Export Dropdown (incl. .utatte!) ══════════════
    Private Sub OnExportDropdownClick(sender As Object, e As RoutedEventArgs)
        Dim cm = CreateFlatLegacyMenu()
        Dim miUtatte As New MenuItem With {.Header = "Export .utatte (Project)...", .Foreground = Brushes.White}
        AddHandler miUtatte.Click, Sub() OnSaveProject(sender, e)
        Dim miWav As New MenuItem With {.Header = "Export .wav (Master Audio)...", .Foreground = Brushes.White}
        AddHandler miWav.Click, Sub() OnExportWav(sender, e)
        Dim miStems As New MenuItem With {.Header = "Export Stems (Folder)...", .Foreground = Brushes.White}
        AddHandler miStems.Click, Sub() OnExportStems(sender, e)
        Dim miUst As New MenuItem With {.Header = "Export .ust (Classic UTAU)...", .Foreground = Brushes.White}
        AddHandler miUst.Click, Sub() OnExportUst(sender, e)
        Dim miUstx As New MenuItem With {.Header = "Export .ustx (OpenUtau)...", .Foreground = Brushes.White}
        AddHandler miUstx.Click, Sub() OnExportUstx(sender, e)

        cm.Items.Add(miUtatte)
        cm.Items.Add(New Separator())
        cm.Items.Add(miWav)
        cm.Items.Add(miStems)
        cm.Items.Add(New Separator())
        cm.Items.Add(miUst)
        cm.Items.Add(miUstx)
        cm.PlacementTarget = TryCast(sender, UIElement)
        cm.Placement = PlacementMode.Bottom
        cm.IsOpen = True
    End Sub

    ' ═══ Unified Play / Render / Pause with Two-Tier Dirty Cache ═══
    Private Sub SetPlayButtonVisual(state As String)
        If PlayBtnIcon Is Nothing OrElse BtnPlay Is Nothing Then Return
        Select Case state
            Case "playing"
                ' Pause bars icon (‖)
                PlayBtnIcon.Data = Geometry.Parse("M3,2 L5.5,2 L5.5,12 L3,12 Z M8.5,2 L11,2 L11,12 L8.5,12 Z")
                PlayBtnIcon.Fill = New SolidColorBrush(Color.FromRgb(&H9C, &HDC, &HFE))
                PlayBtnIcon.Stroke = New SolidColorBrush(Color.FromRgb(&H9C, &HDC, &HFE))
                BtnPlay.ToolTip = "Pause (Space)"
            Case "rendering"
                PlayBtnIcon.Data = Geometry.Parse("M2,7 A5,5 0 1,1 12,7 A5,5 0 1,1 2,7 Z")
                PlayBtnIcon.Fill = Brushes.Transparent
                PlayBtnIcon.Stroke = New SolidColorBrush(Color.FromRgb(&H37, &H94, &HFF))
                BtnPlay.ToolTip = "Rendering changes…"
            Case Else
                ' Play triangle icon (▷)
                PlayBtnIcon.Data = Geometry.Parse("M3,1.5 L12,7 L3,12.5 Z")
                PlayBtnIcon.Fill = Brushes.Transparent
                PlayBtnIcon.Stroke = New SolidColorBrush(Color.FromRgb(&HE6, &HE6, &HE6))
                BtnPlay.ToolTip = "Play / Render / Pause (Space)"
        End Select
    End Sub

    Private Async Function RenderWithCacheAsync(outputWav As String, forceAll As Boolean) As Task(Of RenderResult)
        Dim sw = Stopwatch.StartNew()
        _project.EnsureFxSlots()
        _renderCache.PruneDeletedTracks(_project)

        Dim anySolo = _project.Tracks.Any(Function(t) t.IsSolo)
        Dim stems As New List(Of MixStemInput)()
        Dim combinedResult As New RenderResult()
        Dim tempStemDir = Path.Combine(Path.GetTempPath(), "Utatte", "stems")
        Directory.CreateDirectory(tempStemDir)

        Dim ticksPerSec = (Math.Max(20.0, _project.Tempo) * _project.Resolution) / 60.0
        Dim synthCount = 0
        Dim pendingAudio As New List(Of (Track As UtatteTrack, Clip As AudioClip, Stem As MixStemInput))()
        Dim triggerStems As New List(Of SidechainDuckingService.TriggerSourceStem)()

        ' Pass 1: Synthesize/collect all vocal stems (and register audio stems for optional sidechain triggering)
        For Each tr In _project.Tracks
            If anySolo Then
                If Not tr.IsSolo Then Continue For
            ElseIf tr.IsMuted Then
                Continue For
            End If

            ' Queue instrumental audio clips (ducking computed in Pass 2 after vocal stems are ready)
            For Each audioClip In tr.AudioClips
                If File.Exists(audioClip.FilePath) Then
                    Dim aStem As New MixStemInput With {
                        .FilePath = audioClip.FilePath,
                        .StartOffsetSeconds = Math.Max(0.0, audioClip.PositionTicks / ticksPerSec),
                        .TrimStartSeconds = Math.Max(0.0, audioClip.TrimStartMs / 1000.0),
                        .TakeDurationSeconds = Math.Max(0.0, audioClip.DurationSeconds),
                        .FadeInMs = audioClip.FadeInMs,
                        .FadeInCurve = audioClip.FadeInCurve,
                        .FadeInTension = audioClip.FadeInTension,
                        .FadeOutMs = audioClip.FadeOutMs,
                        .FadeOutCurve = audioClip.FadeOutCurve,
                        .FadeOutTension = audioClip.FadeOutTension,
                        .GainDb = tr.VolumeDb + audioClip.GainDb,
                        .Pan = Math.Clamp(tr.Pan + audioClip.Pan, -1.0, 1.0),
                        .Reverse = audioClip.Reverse,
                        .InvertPhase = audioClip.InvertPhase,
                        .VolumeCurve = audioClip.VolumeCurve,
                        .PanCurve = audioClip.PanCurve,
                        .IsVocalBus = False,
                        .FxSlotIndex = tr.FxSlotIndex
                    }
                    pendingAudio.Add((tr, audioClip, aStem))
                    triggerStems.Add(New SidechainDuckingService.TriggerSourceStem With {
                        .TrackId = tr.Id,
                        .IsVocalBus = False,
                        .FilePath = audioClip.FilePath,
                        .StartOffsetSeconds = aStem.StartOffsetSeconds,
                        .TrimStartSeconds = aStem.TrimStartSeconds,
                        .TakeDurationSeconds = aStem.TakeDurationSeconds,
                        .GainDb = aStem.GainDb
                    })
                End If
            Next

            If tr.GroupRefs.Count = 0 Then Continue For

            Dim vb = _singers.FirstOrDefault(Function(s) String.Equals(s.Id, tr.VoicebankId, StringComparison.OrdinalIgnoreCase))
            If vb Is Nothing Then vb = _activeVoicebank
            If vb Is Nothing Then Continue For
            VoicebankLoader.EnsureOtoLoaded(vb)
            If vb.Kind <> VoicebankKind.ClassicUtau Then
                combinedResult.Diagnostics.Add(New VoicebankDiagnostic With {
                    .Severity = DiagnosticSeverity.Info,
                    .Message = $"{vb.Name} is a {vb.Kind} bank — neural adapter arrives in Phase 4."
                })
                Continue For
            End If
            If Not _project.UseWorldlineR AndAlso (String.IsNullOrWhiteSpace(_project.DefaultResamplerPath) OrElse Not File.Exists(_project.DefaultResamplerPath)) Then
                TxtStatus.Text = "Import/select a resampler or switch to WORLDLINE-R via Library > Resamplers."
                Return Nothing
            End If

            ' Cache & synthesize PER PART (NoteGroupRef) ignoring gRef.Position:
            ' shifting parts left/right or reordering Arranger sections re-mixes cached part stems
            ' instantly with ZERO vocal re-synthesis!
            For Each gRef In tr.GroupRefs
                Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gRef.GroupId)
                If grp Is Nothing OrElse grp.Notes.Count = 0 Then Continue For
                If _showLyricLanes Then
                    LyricLaneService.ProjectSyllablesToNotes(grp)
                    If grp.SyllableSpans.Count = 0 Then Continue For
                End If

                Dim cachedPartWav = _renderCache.GetCachedPartStemPath(tr.Id, gRef.Id)
                Dim needsPartSynth = forceAll OrElse _renderCache.NeedsPartSynth(tr, gRef, grp, _project)
                If Not needsPartSynth AndAlso Not String.IsNullOrEmpty(cachedPartWav) Then
                    Dim startSec = Math.Max(0.0, gRef.Position / ticksPerSec)
                    stems.Add(New MixStemInput With {
                        .FilePath = cachedPartWav,
                        .StartOffsetSeconds = startSec,
                        .GainDb = tr.VolumeDb,
                        .Pan = tr.Pan,
                        .IsVocalBus = True,
                        .FxSlotIndex = tr.FxSlotIndex
                    })
                    triggerStems.Add(New SidechainDuckingService.TriggerSourceStem With {
                        .TrackId = tr.Id,
                        .IsVocalBus = True,
                        .FilePath = cachedPartWav,
                        .StartOffsetSeconds = startSec,
                        .GainDb = tr.VolumeDb
                    })
                    Continue For
                End If

                synthCount += 1
                Dim partPath = Path.Combine(tempStemDir, $"part_{tr.Id}_{gRef.Id}_{Guid.NewGuid():N}.wav")
                Dim req As New RenderRequest With {
                    .ProjectTempo = _project.Tempo,
                    .Voicebank = vb,
                    .ResamplerPath = _project.DefaultResamplerPath,
                    .ExternalWavtoolPath = _project.ExternalWavtoolPath,
                    .UseBuiltInWavtool = _project.UseBuiltInWavtool,
                    .Phonemizer = PhonemizerRegistry.GetById(tr.PhonemizerId),
                    .PitchMode = grp.PitchMode,
                    .SourceGroup = grp,
                    .OutputPath = partPath,
                    .Notes = grp.Notes
                }
                Dim trRes As RenderResult
                If _project.UseWorldlineR Then
                    Dim ouOut = Await OpenUtauEngineBridge.RenderGroupAsync(
                        req, vb.RootPath, tr.PhonemizerId, _worldlineEngine, _classicEngine,
                        useWorldline:=True, Threading.CancellationToken.None, _settings.WorldlineDllPath, BuildResamplerMap())
                    trRes = ouOut.Result
                    If tr Is _activeTrack AndAlso grp Is _activeGroup Then
                        _openUtauPhonemes = ouOut.Phonemes
                    End If
                Else
                    trRes = Await _classicEngine.RenderAsync(req, Threading.CancellationToken.None)
                End If
                combinedResult.Diagnostics.AddRange(trRes.Diagnostics)
                If trRes.Succeeded AndAlso File.Exists(trRes.OutputWavPath) Then
                    _renderCache.RecordPartRendered(tr, gRef, grp, _project, trRes.OutputWavPath)
                    Dim startSec = Math.Max(0.0, gRef.Position / ticksPerSec)
                    stems.Add(New MixStemInput With {
                        .FilePath = trRes.OutputWavPath,
                        .StartOffsetSeconds = startSec,
                        .GainDb = tr.VolumeDb,
                        .Pan = tr.Pan,
                        .IsVocalBus = True,
                        .FxSlotIndex = tr.FxSlotIndex
                    })
                    triggerStems.Add(New SidechainDuckingService.TriggerSourceStem With {
                        .TrackId = tr.Id,
                        .IsVocalBus = True,
                        .FilePath = trRes.OutputWavPath,
                        .StartOffsetSeconds = startSec,
                        .GainDb = tr.VolumeDb
                    })
                End If
            Next
        Next

        ' Pass 2: Compute pre-mix offline lookahead sidechain ducking envelopes for audio clips
        For Each item In pendingAudio
            If item.Clip.Ducking IsNot Nothing AndAlso item.Clip.Ducking.Enabled Then
                Dim analysis = SidechainDuckingService.AnalyzeClipDucking(item.Clip, item.Track.Id, triggerStems, ticksPerSec)
                _duckAnalysisCache(item.Clip.Id) = analysis
                item.Stem.DuckEnvelopeDb = analysis.GainReductionDb
                item.Stem.DuckHopMs = analysis.HopMs
            Else
                _duckAnalysisCache.Remove(item.Clip.Id)
            End If
            stems.Add(item.Stem)
        Next
        If _showAudioEditor AndAlso AudioWaveformCanvas IsNot Nothing Then
            AudioWaveformCanvas.InvalidateVisual()
            UpdateAudioDuckPeakReadout()
        End If

        If stems.Count = 0 Then
            TxtStatus.Text = If(_showLyricLanes, "No lyrics or audio clips ready to play.", "Select a singer and add notes first.")
            Return Nothing
        End If

        Dim mixed = MultiTrackMixer.MixToStereoWav(
            stems, outputWav,
            _project.GlobalVolume,
            _project.VocalVolume,
            _project.AudioVolume,
            _project.FxSlots)
        sw.Stop()
        combinedResult.Succeeded = mixed
        combinedResult.OutputWavPath = outputWav
        combinedResult.ElapsedMs = sw.ElapsedMilliseconds
        If mixed Then
            _renderCache.RecordMasterMixed(_project, outputWav)
            combinedResult.Diagnostics.Insert(0, New VoicebankDiagnostic With {
                .Severity = DiagnosticSeverity.Info,
                .Message = If(synthCount > 0, $"Re-rendered {synthCount} changed part(s) in {sw.ElapsedMilliseconds} ms.", $"Re-mixed cached stems in {sw.ElapsedMilliseconds} ms (no vocal re-render).")
            })
        End If
        Return combinedResult
    End Function

    ' ═══ Real WPF ComboBox Overlay on Arranger Track Headers ═══════
    Private Sub RefreshArrangerHeaderComboOverlay()
        If ArrangeHeadersOverlay Is Nothing Then Return
        ArrangeHeadersOverlay.Children.Clear()
        If Not _showArrangementView OrElse _project Is Nothing Then Return

        Dim dpi = VisualTreeHelper.GetDpi(ArrangementCanvas)
        Dim scaleX = Math.Max(1.0, dpi.DpiScaleX)
        Dim scaleY = Math.Max(1.0, dpi.DpiScaleY)
        Dim headerWDip = CDbl(ArrangeHeaderWidthDip)
        Dim arrangerHDip = If(_showArrangerLane, 28.0, 0.0)
        Dim rulerHDip = CDbl(ArrangeRulerHeightDip)
        Dim tracksTopDip = arrangerHDip + rulerHDip
        Dim trackHDip = CDbl(ArrangeTrackHeightDip)
        Dim scrollYDip = _arrangeScrollY / scaleY
        Dim maxH = Math.Max(0.0, ArrangementCanvas.ActualHeight)
        Dim flatStyle = TryCast(FindResource("FlatLegacyComboBoxTemplate"), ControlTemplate)

        _suppressArrangeOverlayRebuild = True
        Try
            For i = 0 To _project.Tracks.Count - 1
                Dim tr = _project.Tracks(i)
                Dim isAudioTrack = (tr.AudioClips.Count > 0)
                If isAudioTrack Then Continue For

                Dim topYDip = tracksTopDip + (i * trackHDip) - scrollYDip
                If topYDip + trackHDip < tracksTopDip OrElse (maxH > 1.0 AndAlso topYDip > maxH) Then Continue For

                Dim leftDip = trackHDip + 8.0
                Dim widthDip = Math.Max(80.0, headerWDip - leftDip - 10.0)

                ' Real WPF ComboBox: Singer (exact same control & template as top-bar GRID!)
                Dim cmbSinger As New ComboBox With {
                    .Width = widthDip,
                    .Height = 21,
                    .FontSize = 10.5,
                    .Template = flatStyle
                }
                If _singers.Count = 0 Then
                    cmbSinger.Items.Add("Select Singer")
                    cmbSinger.SelectedIndex = 0
                    cmbSinger.IsEnabled = False
                Else
                    Dim selIdx = -1
                    For si = 0 To _singers.Count - 1
                        Dim sInfo = _singers(si)
                        cmbSinger.Items.Add(sInfo.Name)
                        If String.Equals(sInfo.Id, tr.VoicebankId, StringComparison.OrdinalIgnoreCase) Then selIdx = si
                    Next
                    cmbSinger.SelectedIndex = selIdx
                End If
                Dim capturedTrack = tr
                AddHandler cmbSinger.SelectionChanged, Sub(s, ev)
                                                           If _suppressArrangeOverlayRebuild OrElse cmbSinger.SelectedIndex < 0 OrElse cmbSinger.SelectedIndex >= _singers.Count Then Return
                                                           Dim picked = _singers(cmbSinger.SelectedIndex)
                                                           capturedTrack.VoicebankId = picked.Id
                                                           If capturedTrack Is _activeTrack Then ActivateSinger(picked)
                                                           ArrangementCanvas.InvalidateVisual()
                                                           RefreshOpenUtauPhonemesAsync()
                                                       End Sub
                Canvas.SetLeft(cmbSinger, leftDip)
                Canvas.SetTop(cmbSinger, topYDip + 34.0)
                ArrangeHeadersOverlay.Children.Add(cmbSinger)

                ' Real WPF ComboBox: Phonemizer
                Dim cmbPhono As New ComboBox With {
                    .Width = widthDip,
                    .Height = 21,
                    .FontSize = 10.5,
                    .Template = flatStyle
                }
                Dim phList = PhonemizerRegistry.All
                Dim pSelIdx = 0
                For pi = 0 To phList.Count - 1
                    cmbPhono.Items.Add(phList(pi).DisplayName)
                    If String.Equals(phList(pi).Id, tr.PhonemizerId, StringComparison.OrdinalIgnoreCase) Then pSelIdx = pi
                Next
                cmbPhono.SelectedIndex = pSelIdx
                AddHandler cmbPhono.SelectionChanged, Sub(s, ev)
                                                          If _suppressArrangeOverlayRebuild OrElse cmbPhono.SelectedIndex < 0 OrElse cmbPhono.SelectedIndex >= phList.Count Then Return
                                                          Dim pickedPh = phList(cmbPhono.SelectedIndex)
                                                          capturedTrack.PhonemizerId = pickedPh.Id
                                                          If capturedTrack Is _activeTrack Then
                                                              _activePhonemizer = pickedPh
                                                              CmbPhonemizer.SelectedIndex = cmbPhono.SelectedIndex
                                                          End If
                                                          RefreshOpenUtauPhonemesAsync()
                                                          PianoRollCanvas.InvalidateVisual()
                                                      End Sub
                Canvas.SetLeft(cmbPhono, leftDip)
                Canvas.SetTop(cmbPhono, topYDip + 59.0)
                ArrangeHeadersOverlay.Children.Add(cmbPhono)
            Next
        Finally
            _suppressArrangeOverlayRebuild = False
        End Try
    End Sub

    ' ═══ Multi-Track Add / Edit Arranger Section Dialog ════════════
    Private Function ShowAddOrEditSectionDialog(existing As ArrangerSection, defaultBaseName As String) As Boolean
        Dim isEdit = (existing IsNot Nothing)
        Dim dlg As New Window With {
            .Title = If(isEdit, $"Edit Arranger Section — {existing.Name}", "Add Arranger Section"),
            .Width = 420,
            .Height = 420,
            .WindowStartupLocation = WindowStartupLocation.CenterOwner,
            .Owner = Me,
            .ResizeMode = ResizeMode.NoResize,
            .Background = New SolidColorBrush(Color.FromRgb(&H25, &H25, &H26)),
            .Foreground = New SolidColorBrush(Color.FromRgb(&HD4, &HD4, &HD4))
        }

        Dim root As New DockPanel With {.Margin = New Thickness(14)}

        ' Bottom OK / Cancel row
        Dim btnRow As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Right, .Margin = New Thickness(0, 12, 0, 0)}
        DockPanel.SetDock(btnRow, Dock.Bottom)
        Dim okBtn As New Button With {.Content = If(isEdit, "Save Section", "Add Section"), .Width = 96, .Margin = New Thickness(0, 0, 6, 0), .IsDefault = True, .Background = New SolidColorBrush(Color.FromRgb(&H00, &H7A, &HCC)), .Foreground = Brushes.White}
        Dim cancelBtn As New Button With {.Content = "Cancel", .Width = 74, .IsCancel = True}
        btnRow.Children.Add(okBtn)
        btnRow.Children.Add(cancelBtn)
        root.Children.Add(btnRow)

        Dim topStack As New StackPanel()
        DockPanel.SetDock(topStack, Dock.Top)

        topStack.Children.Add(New TextBlock With {.Text = "Section preset or custom name:", .FontSize = 11, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .Margin = New Thickness(0, 0, 0, 4)})
        Dim presetRow As New Grid With {.Margin = New Thickness(0, 0, 0, 8)}
        presetRow.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(160)})
        presetRow.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(8)})
        presetRow.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})

        Dim cmbPreset As New ComboBox With {.Height = 24, .Template = CType(FindResource("FlatLegacyComboBoxTemplate"), ControlTemplate)}
        Dim presetMap As New List(Of (Label As String, ColorHex As String))()
        For Each p In ArrangerService.SectionPresets
            Dim dynName = ArrangerService.GetNextAvailablePresetName(_project, p.Name)
            presetMap.Add((dynName, p.ColorHex))
            cmbPreset.Items.Add(dynName)
        Next
        cmbPreset.Items.Add("Custom...")

        Dim txtName As New TextBox With {
            .Height = 24,
            .Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H1E)),
            .Foreground = Brushes.White,
            .BorderBrush = New SolidColorBrush(Color.FromRgb(&H55, &H55, &H55)),
            .BorderThickness = New Thickness(1),
            .Padding = New Thickness(6, 2, 6, 2)
        }
        Dim chosenColor As String = If(isEdit, existing.ColorHex, "#3BA6D9")

        If isEdit Then
            txtName.Text = existing.Name
            cmbPreset.SelectedIndex = presetMap.Count ' Custom...
        Else
            Dim idx = Math.Max(0, presetMap.FindIndex(Function(p) p.Label.StartsWith(defaultBaseName, StringComparison.OrdinalIgnoreCase)))
            cmbPreset.SelectedIndex = idx
            txtName.Text = presetMap(idx).Label
            chosenColor = presetMap(idx).ColorHex
        End If

        AddHandler cmbPreset.SelectionChanged, Sub()
                                                   If cmbPreset.SelectedIndex >= 0 AndAlso cmbPreset.SelectedIndex < presetMap.Count Then
                                                       txtName.Text = presetMap(cmbPreset.SelectedIndex).Label
                                                       chosenColor = presetMap(cmbPreset.SelectedIndex).ColorHex
                                                   End If
                                               End Sub

        Grid.SetColumn(cmbPreset, 0)
        Grid.SetColumn(txtName, 2)
        presetRow.Children.Add(cmbPreset)
        presetRow.Children.Add(txtName)
        topStack.Children.Add(presetRow)

        topStack.Children.Add(New TextBlock With {
            .Text = "Select part(s) / clip(s) across tracks to group into this section (required):",
            .FontSize = 11,
            .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)),
            .Margin = New Thickness(0, 4, 0, 4)
        })
        root.Children.Add(topStack)

        Dim warningText As New TextBlock With {
            .FontSize = 10,
            .Foreground = New SolidColorBrush(Color.FromRgb(&HE5, &HC0, &H7B)),
            .TextWrapping = TextWrapping.Wrap,
            .Margin = New Thickness(0, 6, 0, 0)
        }
        DockPanel.SetDock(warningText, Dock.Bottom)
        root.Children.Add(warningText)

        ' Checklist of ALL vocal parts & audio clips across ALL tracks
        Dim listScroll As New ScrollViewer With {
            .VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            .Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H1E)),
            .BorderBrush = New SolidColorBrush(Color.FromRgb(&H45, &H45, &H4A)),
            .BorderThickness = New Thickness(1),
            .Padding = New Thickness(8)
        }
        Dim listPanel As New StackPanel()
        Dim refChecks As New List(Of (Id As String, Box As CheckBox))()
        Dim clipChecks As New List(Of (Id As String, Box As CheckBox))()

        Dim existingRefs As New HashSet(Of String)(If(isEdit, existing.GroupedGroupRefIds, Enumerable.Empty(Of String)()), StringComparer.Ordinal)
        Dim existingClips As New HashSet(Of String)(If(isEdit, existing.GroupedAudioClipIds, Enumerable.Empty(Of String)()), StringComparer.Ordinal)

        Dim updateOkState As Action = Nothing

        For Each tr In _project.Tracks
            If tr.GroupRefs.Count = 0 AndAlso tr.AudioClips.Count = 0 Then Continue For
            listPanel.Children.Add(New TextBlock With {
                .Text = tr.Name,
                .FontWeight = FontWeights.SemiBold,
                .FontSize = 11,
                .Foreground = New SolidColorBrush(Color.FromRgb(&H9C, &HDC, &HFE)),
                .Margin = New Thickness(0, 4, 0, 2)
            })
            For Each gr In tr.GroupRefs
                Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                Dim startBar = (gr.Position \ Math.Max(480L, CLng(_project.Resolution) * _project.TimeSigNumerator)) + 1
                Dim cb As New CheckBox With {
                    .Content = $"{If(grp?.Name, "Part")}  (Bar {startBar})",
                    .IsChecked = existingRefs.Contains(gr.Id),
                    .Foreground = New SolidColorBrush(Color.FromRgb(&HD8, &HD8, &HDE)),
                    .Margin = New Thickness(10, 2, 0, 2)
                }
                AddHandler cb.Checked, Sub() If updateOkState IsNot Nothing Then updateOkState()
                AddHandler cb.Unchecked, Sub() If updateOkState IsNot Nothing Then updateOkState()
                refChecks.Add((gr.Id, cb))
                listPanel.Children.Add(cb)
            Next
            For Each ac In tr.AudioClips
                Dim startBar = (ac.PositionTicks \ Math.Max(480L, CLng(_project.Resolution) * _project.TimeSigNumerator)) + 1
                Dim cb As New CheckBox With {
                    .Content = $"[Audio] {ac.Name}  (Bar {startBar})",
                    .IsChecked = existingClips.Contains(ac.Id),
                    .Foreground = New SolidColorBrush(Color.FromRgb(&HD8, &HD8, &HDE)),
                    .Margin = New Thickness(10, 2, 0, 2)
                }
                AddHandler cb.Checked, Sub() If updateOkState IsNot Nothing Then updateOkState()
                AddHandler cb.Unchecked, Sub() If updateOkState IsNot Nothing Then updateOkState()
                clipChecks.Add((ac.Id, cb))
                listPanel.Children.Add(cb)
            Next
        Next

        If refChecks.Count = 0 AndAlso clipChecks.Count = 0 Then
            listPanel.Children.Add(New TextBlock With {
                .Text = "No vocal parts or audio clips exist yet. Add a part first before creating an Arranger section.",
                .Foreground = New SolidColorBrush(Color.FromRgb(&HF4, &H87, &H71)),
                .TextWrapping = TextWrapping.Wrap,
                .Margin = New Thickness(4, 12, 4, 4)
            })
        End If
        listScroll.Content = listPanel
        root.Children.Add(listScroll)

        updateOkState = Sub()
                            Dim selRefs = refChecks.Where(Function(x) Boolean.Equals(x.Box.IsChecked, True)).Select(Function(x) x.Id).ToList()
                            Dim selClips = clipChecks.Where(Function(x) Boolean.Equals(x.Box.IsChecked, True)).Select(Function(x) x.Id).ToList()
                            Dim valid = Not String.IsNullOrWhiteSpace(txtName.Text) AndAlso (selRefs.Count + selClips.Count > 0)
                            okBtn.IsEnabled = valid
                            If selRefs.Count + selClips.Count = 0 Then
                                warningText.Text = "Check at least 1 part or clip above to enable Add/Save Section."
                            Else
                                Dim probe As New ArrangerSection With {.GroupedGroupRefIds = selRefs, .GroupedAudioClipIds = selClips}
                                ArrangerService.FitSectionBoundsToGroupedItems(_project, probe)
                                Dim ungrouped = ArrangerService.FindOverlappingUngroupedAudioClips(_project, probe.StartTick, probe.DurationTicks, selClips)
                                If ungrouped.Count > 0 Then
                                    warningText.Text = $"Note: ungrouped audio clip(s) ({String.Join(", ", ungrouped.Select(Function(u) u.Clip.Name).Distinct())}) will stay locked in place when moving this section."
                                Else
                                    warningText.Text = String.Empty
                                End If
                            End If
                        End Sub

        AddHandler txtName.TextChanged, Sub() updateOkState()
        updateOkState()

        AddHandler okBtn.Click, Sub()
                                    Dim selRefs = refChecks.Where(Function(x) Boolean.Equals(x.Box.IsChecked, True)).Select(Function(x) x.Id).ToList()
                                    Dim selClips = clipChecks.Where(Function(x) Boolean.Equals(x.Box.IsChecked, True)).Select(Function(x) x.Id).ToList()
                                    If selRefs.Count + selClips.Count = 0 Then Return
                                    PushUndo()
                                    If isEdit Then
                                        existing.Name = txtName.Text.Trim()
                                        existing.ColorHex = chosenColor
                                        existing.GroupedGroupRefIds = selRefs
                                        existing.GroupedAudioClipIds = selClips
                                        ArrangerService.EnsureUniqueGrouping(_project, existing)
                                        ArrangerService.FitSectionBoundsToGroupedItems(_project, existing)
                                    Else
                                        Dim created = ArrangerService.CreateSection(_project, txtName.Text.Trim(), 0L, 1920L, chosenColor, selRefs, selClips)
                                        ArrangerService.FitSectionBoundsToGroupedItems(_project, created)
                                        _selectedArrangerSection = created
                                    End If
                                    dlg.DialogResult = True
                                End Sub

        dlg.Content = root
        Return Boolean.Equals(dlg.ShowDialog(), True)
    End Function

    ' Implemented in MainWindow.MixerView.vb
End Class