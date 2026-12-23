Imports System.IO
Imports Microsoft.Win32
Imports SkiaSharp
Imports SkiaSharp.Views.Desktop
Imports Utatte.Audio.Importers
Imports Utatte.Audio.Mixing
Imports Utatte.Bridges.OpenUtau
Imports Utatte.Core.Codecs
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Mixing
Imports Utatte.Core.Models

Partial Class MainWindow
    Private Enum AudioEditorTool
        [Select] = 0
        Cut = 1
        Fade = 2
        Env = 3
    End Enum

    Private Enum AudioFadeDragKind
        None = 0
        FadeInLen = 1
        FadeInTension = 2
        FadeOutLen = 3
        FadeOutTension = 4
    End Enum

    Private _showAudioEditor As Boolean = False
    Private _editingAudioTrack As UtatteTrack
    Private _editingAudioClip As AudioClip
    Private _audioCursorRatio As Double = 0.25 ' 0..1 within clip
    Private _audioZoom As Double = 1.0
    Private _audioScrollFrac As Double = 0.0
    Private _suppressScrollEvents As Boolean
    Private _suppressAudioEvents As Boolean
    Private _audioTool As AudioEditorTool = AudioEditorTool.Select
    Private _audioActiveLane As String = "vol" ' "vol", "duck", "pan"
    Private _audioShowFades As Boolean = True
    Private _audioShowDuck As Boolean = True
    Private _audioShowVocal As Boolean = True
    Private _audioFadeDrag As AudioFadeDragKind = AudioFadeDragKind.None
    Private _audioHoverRatio As Double = -1.0
    Private _audioDragStartY As Single
    Private _audioDragOrigTension As Double
    Private _audioLaneDragging As Boolean = False
    Private _audioLaneHoverFrac As Double = -1.0
    Private _audioClipPeakDb As Double = 0.0
    Private _audioComboInitDone As Boolean = False
    Private _fadeInHatchShader As SKShader
    Private _fadeOutHatchShader As SKShader
    Private _hatchTileScale As Single = -1.0F
    Private ReadOnly _duckAnalysisCache As New Dictionary(Of String, SidechainDuckingService.ClipDuckAnalysis)(StringComparer.OrdinalIgnoreCase)

    Private Sub EnsureHatchShaders(scale As Single)
        If _fadeInHatchShader IsNot Nothing AndAlso _fadeOutHatchShader IsNot Nothing AndAlso Math.Abs(_hatchTileScale - scale) < 0.05F Then Return
        _fadeInHatchShader?.Dispose()
        _fadeOutHatchShader?.Dispose()
        _hatchTileScale = scale
        Dim tileSz = Math.Max(8, CInt(Math.Round(12.0F * scale)))
        Dim hatchCol = New SKColor(&H48, &H4E, &H5B, 85)

        ' Up-right diagonal tile (Fade In)
        Using bmpIn As New SKBitmap(tileSz, tileSz, SKColorType.Rgba8888, SKAlphaType.Premul),
              cIn As New SKCanvas(bmpIn),
              p As New SKPaint With {.Color = hatchCol, .StrokeWidth = Math.Max(1.0F, 1.0F * scale), .IsAntialias = True}
            cIn.Clear(SKColors.Transparent)
            cIn.DrawLine(0, tileSz, tileSz, 0, p)
            cIn.DrawLine(-tileSz, tileSz, 0, 0, p)
            cIn.DrawLine(tileSz, tileSz, tileSz * 2, 0, p)
            _fadeInHatchShader = SKShader.CreateBitmap(bmpIn, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat)
        End Using

        ' Down-right diagonal tile (Fade Out)
        Using bmpOut As New SKBitmap(tileSz, tileSz, SKColorType.Rgba8888, SKAlphaType.Premul),
              cOut As New SKCanvas(bmpOut),
              p As New SKPaint With {.Color = hatchCol, .StrokeWidth = Math.Max(1.0F, 1.0F * scale), .IsAntialias = True}
            cOut.Clear(SKColors.Transparent)
            cOut.DrawLine(0, 0, tileSz, tileSz, p)
            cOut.DrawLine(-tileSz, 0, 0, tileSz, p)
            cOut.DrawLine(tileSz, 0, tileSz * 2, tileSz, p)
            _fadeOutHatchShader = SKShader.CreateBitmap(bmpOut, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat)
        End Using
    End Sub

    ' ═══ Multi-UST & MIDI Track Importers ══════════════════════════
    Private Sub OnImportUstAsTrack(sender As Object, e As RoutedEventArgs)
        Dim dlg As New OpenFileDialog With {
            .Title = "Import .ust File(s) as New Track(s)",
            .Filter = "UTAU Sequence Text (*.ust)|*.ust|All Files (*.*)|*.*",
            .Multiselect = True
        }
        If dlg.ShowDialog() <> True Then Return

        PushUndo()
        Dim importedCount = 0
        Dim lastTrack As UtatteTrack = Nothing
        Dim askedTempoChoice As Boolean = False
        For Each filePath In dlg.FileNames
            Try
                Dim ustProj As UtatteProject
                Try
                    ustProj = OpenUtauEngineBridge.LoadUstAsUtatteProject(filePath)
                Catch
                    ustProj = UstCodec.Load(filePath)
                End Try
                Dim srcGroup = ustProj.NoteGroups.FirstOrDefault()
                If srcGroup Is Nothing Then Continue For
                srcGroup.Id = Guid.NewGuid().ToString("N")
                srcGroup.Name = Path.GetFileNameWithoutExtension(filePath)
                LyricLaneService.SyncLanesFromExistingNotes(srcGroup)
                srcGroup.RawLyricsText = LyricLaneService.RebuildRawLyricsText(srcGroup)

                ' Remind user whenever an imported UST has a different BPM from the current project
                If Not askedTempoChoice AndAlso ustProj.Tempo > 0.0 AndAlso Math.Abs(ustProj.Tempo - _project.Tempo) >= 0.05 Then
                    askedTempoChoice = True
                    Dim answer = MessageBox.Show(
                        $"'{srcGroup.Name}' is {ustProj.Tempo:0.##} BPM, while the current project is {_project.Tempo:0.##} BPM." & Environment.NewLine & Environment.NewLine &
                        $"Yes  — Switch project to {ustProj.Tempo:0.##} BPM" & Environment.NewLine &
                        $"No   — Keep project at {_project.Tempo:0.##} BPM",
                        "Tempo Mismatch",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question)
                    If answer = MessageBoxResult.Yes Then
                        _project.Tempo = ustProj.Tempo
                        TxtTempo.Text = _project.Tempo.ToString("0.00")
                    End If
                End If

                Dim color = TrackPalette(_project.Tracks.Count Mod TrackPalette.Length)
                Dim tr As New UtatteTrack With {
                    .Name = srcGroup.Name,
                    .ColorHex = color,
                    .VoicebankId = If(_activeVoicebank?.Id, String.Empty),
                    .PhonemizerId = If(_activePhonemizer?.Id, "raw")
                }
                _project.NoteGroups.Add(srcGroup)
                tr.GroupRefs.Add(New NoteGroupRef With {.GroupId = srcGroup.Id, .Position = 0})
                _project.Tracks.Add(tr)
                lastTrack = tr
                importedCount += 1
            Catch ex As Exception
                MessageBox.Show($"Could not import {Path.GetFileName(filePath)}:{Environment.NewLine}{ex.Message}", "Import UST", MessageBoxButton.OK, MessageBoxImage.Warning)
            End Try
        Next

        If lastTrack IsNot Nothing Then
            SelectActiveTrack(lastTrack)
            UpdateHorizontalScrollRanges()
            If _showMixerConsole Then RebuildMixerUi()
            If _showMixerView Then BuildOrRefreshMixerGeneralView()
            RefreshArrangerHeaderComboOverlay()
            ArrangementCanvas.InvalidateVisual()
            TxtStatus.Text = $"Imported {importedCount} .ust file(s) onto separate track(s)."
        End If
    End Sub

    Private Sub OnImportMidiAsTrack(sender As Object, e As RoutedEventArgs)
        Dim dlg As New OpenFileDialog With {
            .Title = "Import .mid File as New Track(s)",
            .Filter = "MIDI Files (*.mid;*.midi)|*.mid;*.midi|All Files (*.*)|*.*"
        }
        If dlg.ShowDialog() <> True Then Return

        Try
            PushUndo()
            Dim midiProj = MidiImportService.ImportMidi(dlg.FileName)
            Dim added = 0
            Dim lastTrack As UtatteTrack = Nothing
            For Each mt In midiProj.Tracks
                mt.ColorHex = TrackPalette(_project.Tracks.Count Mod TrackPalette.Length)
                mt.VoicebankId = If(_activeVoicebank?.Id, String.Empty)
                mt.PhonemizerId = If(_activePhonemizer?.Id, "raw")
                For Each gr In mt.GroupRefs
                    Dim grp = midiProj.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                    If grp IsNot Nothing Then
                        LyricLaneService.SyncLanesFromExistingNotes(grp)
                        _project.NoteGroups.Add(grp)
                    End If
                Next
                _project.Tracks.Add(mt)
                lastTrack = mt
                added += 1
            Next
            If lastTrack IsNot Nothing Then
                SelectActiveTrack(lastTrack)
                UpdateHorizontalScrollRanges()
                If _showMixerConsole Then RebuildMixerUi()
                If _showMixerView Then BuildOrRefreshMixerGeneralView()
                RefreshArrangerHeaderComboOverlay()
                ArrangementCanvas.InvalidateVisual()
                TxtStatus.Text = $"Imported {added} MIDI track(s)."
            End If
        Catch ex As Exception
            MessageBox.Show($"Could not import MIDI:{Environment.NewLine}{ex.Message}", "Import MIDI", MessageBoxButton.OK, MessageBoxImage.Warning)
        End Try
    End Sub

    ' ═══ Horizontal Scrollbar Sync (Piano Roll + Tracks Overview) ══
    Private Sub UpdateHorizontalScrollRanges()
        If HScrollPianoRoll Is Nothing OrElse HScrollArrange Is Nothing Then Return
        _suppressScrollEvents = True
        Try
            Dim maxNoteTick As Long = 19200 ' Minimum 10 bars
            If _activeGroup IsNot Nothing AndAlso _activeGroup.Notes.Count > 0 Then
                Dim noteMax = _activeGroup.Notes.Max(Function(n) n.Position + n.Duration) + 3840L
                If noteMax > maxNoteTick Then maxNoteTick = noteMax
            End If
            HScrollPianoRoll.Maximum = Math.Max(4800, maxNoteTick)
            HScrollPianoRoll.Value = Math.Clamp(CDbl(_scrollTicks), 0, HScrollPianoRoll.Maximum)

            Dim ticksPerSec = (_project.Tempo * 480.0) / 60.0
            Dim maxArrangeTick As Long = 38400 ' Minimum 20 bars
            For Each tr In _project.Tracks
                For Each gr In tr.GroupRefs
                    Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                    Dim endTick = gr.Position + GetPartDurationTicks(grp) + 3840L
                    If endTick > maxArrangeTick Then maxArrangeTick = endTick
                Next
                For Each ac In tr.AudioClips
                    Dim durSec = If(ac.DurationSeconds > 0.1, ac.DurationSeconds, 30.0)
                    Dim endTick = ac.PositionTicks + CLng(durSec * ticksPerSec) + 3840L
                    If endTick > maxArrangeTick Then maxArrangeTick = endTick
                Next
            Next
            HScrollArrange.Maximum = Math.Max(9600, maxArrangeTick)
            HScrollArrange.Value = Math.Clamp(CDbl(_arrangeScrollTicks), 0, HScrollArrange.Maximum)
        Finally
            _suppressScrollEvents = False
        End Try
    End Sub

    Private Sub OnHScrollPianoRollChanged(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))
        If _suppressScrollEvents Then Return
        _scrollTicks = CSng(Math.Max(0.0, e.NewValue))
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnHScrollArrangeChanged(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))
        If _suppressScrollEvents Then Return
        _arrangeScrollTicks = CSng(Math.Max(0.0, e.NewValue))
        ArrangementCanvas.InvalidateVisual()
    End Sub

    ' ═══ Dedicated Audio Waveform Editor (Redesigned to Match Note Edit Page) ═══
    Private Sub EnsureAudioEditorCombos()
        If _audioComboInitDone OrElse CmbAudioFadeInCurve Is Nothing Then Return
        _audioComboInitDone = True
        Dim curveNames = {
            FadeCurveMath.GetCurveDisplayName(FadeCurveType.Linear),
            FadeCurveMath.GetCurveDisplayName(FadeCurveType.Logarithmic),
            FadeCurveMath.GetCurveDisplayName(FadeCurveType.Exponential),
            FadeCurveMath.GetCurveDisplayName(FadeCurveType.SCurve),
            FadeCurveMath.GetCurveDisplayName(FadeCurveType.EqualPower)
        }
        CmbAudioFadeInCurve.Items.Clear()
        CmbAudioFadeOutCurve.Items.Clear()
        For Each cname In curveNames
            CmbAudioFadeInCurve.Items.Add(cname)
            CmbAudioFadeOutCurve.Items.Add(cname)
        Next
    End Sub

    Private Sub PopulateDuckSourceDropdown()
        If CmbAudioDuckSource Is Nothing OrElse _editingAudioClip Is Nothing Then Return
        If _editingAudioClip.Ducking Is Nothing Then _editingAudioClip.Ducking = New SidechainDuckSettings()
        Dim prevSuppress = _suppressAudioEvents
        _suppressAudioEvents = True
        Try
            CmbAudioDuckSource.Items.Clear()
            CmbAudioDuckSource.Items.Add(New ComboBoxItem With {.Content = "All Vocal Tracks", .Tag = "ALL_VOCALS"})
            CmbAudioDuckSource.Items.Add(New ComboBoxItem With {.Content = "All Other Tracks", .Tag = "ALL_OTHER"})
            For Each tr In _project.Tracks
                If _editingAudioTrack IsNot Nothing AndAlso tr.Id = _editingAudioTrack.Id Then Continue For
                Dim kindLabel = If(tr.GroupRefs.Count > 0, "Vocal", "Audio")
                CmbAudioDuckSource.Items.Add(New ComboBoxItem With {.Content = $"{tr.Name} ({kindLabel})", .Tag = tr.Id})
            Next

            Dim targetTag As String
            Select Case _editingAudioClip.Ducking.SourceMode
                Case DuckSourceMode.AllOtherTracks : targetTag = "ALL_OTHER"
                Case DuckSourceMode.SpecificTrack : targetTag = _editingAudioClip.Ducking.SourceTrackId
                Case Else : targetTag = "ALL_VOCALS"
            End Select

            Dim matchIdx = 0
            For i = 0 To CmbAudioDuckSource.Items.Count - 1
                Dim it = TryCast(CmbAudioDuckSource.Items(i), ComboBoxItem)
                If it IsNot Nothing AndAlso String.Equals(CStr(it.Tag), targetTag, StringComparison.OrdinalIgnoreCase) Then
                    matchIdx = i
                    Exit For
                End If
            Next
            CmbAudioDuckSource.SelectedIndex = matchIdx
        Finally
            _suppressAudioEvents = prevSuppress
        End Try
    End Sub

    Private Sub OpenAudioClipEditor(track As UtatteTrack, audioClip As AudioClip)
        EnsureAudioEditorCombos()
        _editingAudioTrack = track
        _editingAudioClip = audioClip
        If _editingAudioClip.Ducking Is Nothing Then _editingAudioClip.Ducking = New SidechainDuckSettings()
        If _editingAudioClip.VolumeCurve Is Nothing Then _editingAudioClip.VolumeCurve = New List(Of CurvePoint)()
        If _editingAudioClip.PanCurve Is Nothing Then _editingAudioClip.PanCurve = New List(Of CurvePoint)()
        _showAudioEditor = True
        _showArrangementView = False
        _showMixerView = False
        If MixerViewHost IsNot Nothing Then MixerViewHost.Visibility = Visibility.Collapsed
        _audioZoom = 1.0
        _audioScrollFrac = 0.0
        _audioFadeDrag = AudioFadeDragKind.None

        If audioClip.DurationSeconds <= 0.05 Then
            audioClip.DurationSeconds = MidiImportService.GetAudioDurationSeconds(audioClip.FilePath)
        End If
        If _playheadTicks >= 0 AndAlso audioClip.DurationSeconds > 0.05 Then
            Dim ticksPerSec = GetTicksPerSecond()
            Dim clipRatio = ((_playheadTicks / ticksPerSec) - (audioClip.PositionTicks / ticksPerSec)) / audioClip.DurationSeconds
            If clipRatio >= -0.02 AndAlso clipRatio <= 1.02 Then
                _audioCursorRatio = Math.Clamp(clipRatio, 0.0, 1.0)
            Else
                _audioCursorRatio = 0.0
            End If
        Else
            _audioCursorRatio = 0.0
        End If
        If Not _waveformCache.ContainsKey(audioClip.FilePath) Then
            _waveformCache(audioClip.FilePath) = MultiTrackMixer.ComputeWaveformPeaks(audioClip.FilePath, 16384)
        End If
        _audioClipPeakDb = SidechainDuckingService.AnalyzePeakDb(audioClip.FilePath, audioClip.TrimStartMs, audioClip.DurationSeconds)

        RefreshAudioSidebarControls()
        PopulateDuckSourceDropdown()
        If _editingAudioClip.Ducking.Enabled OrElse Not _duckAnalysisCache.ContainsKey(_editingAudioClip.Id) Then
            RecomputeActiveClipDuckEnvelope(showStatus:=False)
        End If
        UpdateAudioDuckPeakReadout()

        ArrangementHost.Visibility = Visibility.Collapsed
        CanvasHost.Visibility = Visibility.Collapsed
        LyricInputBar.Visibility = Visibility.Collapsed
        AudioEditorHost.Visibility = Visibility.Visible
        AudioWaveformCanvas.InvalidateVisual()
        AudioLaneCanvas.InvalidateVisual()
        TxtStatus.Text = $"Editing audio clip '{audioClip.Name}' — drag fade handles directly, or enable Sidechain Ducking on the left."
    End Sub

    Private Sub RefreshAudioSidebarControls()
        If _editingAudioClip Is Nothing Then Return
        Dim trIdx = Math.Max(0, _project.Tracks.IndexOf(_editingAudioTrack)) + 1
        _suppressAudioEvents = True
        Try
            TxtAudioSideTrackNum.Text = trIdx.ToString()
            TxtAudioClipTitle.Text = _editingAudioClip.Name
            If _editingAudioTrack IsNot Nothing Then
                TglAudioSideMute.IsChecked = _editingAudioTrack.IsMuted
                TglAudioSideSolo.IsChecked = _editingAudioTrack.IsSolo
                Dim col As Color = CType(ColorConverter.ConvertFromString("#3794FF"), Color)
                Try
                    If Not String.IsNullOrWhiteSpace(_editingAudioTrack.ColorHex) Then
                        col = CType(ColorConverter.ConvertFromString(_editingAudioTrack.ColorHex), Color)
                    End If
                Catch
                End Try
                BdrAudioSideBadge.Background = New SolidColorBrush(col)
            End If

            Dim ts = TimeSpan.FromSeconds(Math.Max(0.0, _editingAudioClip.DurationSeconds))
            TxtAudioClipMeta.Text = $"{CInt(Math.Floor(ts.TotalMinutes))}:{ts.Seconds:00}.{ts.Milliseconds:000} · Peak {_audioClipPeakDb:+0.0;-0.0;0.0} dB"

            SldAudioGain.Value = Math.Clamp(_editingAudioClip.GainDb, -24.0, 12.0)
            TxtAudioGain.Text = $"{_editingAudioClip.GainDb:+0.0;-0.0;0.0} dB"
            SldAudioPan.Value = Math.Clamp(_editingAudioClip.Pan * 100.0, -100.0, 100.0)
            TxtAudioPan.Text = FormatPanLabel(_editingAudioClip.Pan)
            TglAudioInvertPhase.IsChecked = _editingAudioClip.InvertPhase
            TglAudioReverse.IsChecked = _editingAudioClip.Reverse

            TxtAudioFadeIn.Text = _editingAudioClip.FadeInMs.ToString("0")
            TxtAudioFadeOut.Text = _editingAudioClip.FadeOutMs.ToString("0")
            CmbAudioFadeInCurve.SelectedIndex = Math.Clamp(CInt(_editingAudioClip.FadeInCurve), 0, 4)
            CmbAudioFadeOutCurve.SelectedIndex = Math.Clamp(CInt(_editingAudioClip.FadeOutCurve), 0, 4)

            Dim dk = If(_editingAudioClip.Ducking, New SidechainDuckSettings())
            ChkAudioDuckEnabled.IsChecked = dk.Enabled
            SldDuckThresh.Value = Math.Clamp(dk.ThresholdDb, -60.0, 0.0)
            SldDuckDepth.Value = Math.Clamp(dk.DepthDb, -24.0, 0.0)
            SldDuckRatio.Value = Math.Clamp(dk.Ratio, 1.0, 10.0)
            SldDuckAttack.Value = Math.Clamp(dk.AttackMs, 1.0, 150.0)
            SldDuckHold.Value = Math.Clamp(dk.HoldMs, 0.0, 300.0)
            SldDuckRelease.Value = Math.Clamp(dk.ReleaseMs, 30.0, 1000.0)
            SldDuckLookahead.Value = Math.Clamp(dk.LookaheadMs, 0.0, 25.0)
            SldDuckHpf.Value = Math.Clamp(dk.HighPassHz, 0.0, 400.0)
            UpdateDuckLabelTexts(dk)
            UpdateAudioCursorReadout()
        Finally
            _suppressAudioEvents = False
        End Try
    End Sub

    Private Shared Function FormatPanLabel(pan As Double) As String
        If Math.Abs(pan) < 0.02 Then Return "C"
        If pan < 0 Then Return $"L{Math.Abs(pan) * 100:0}"
        Return $"R{pan * 100:0}"
    End Function

    Private Sub UpdateDuckLabelTexts(dk As SidechainDuckSettings)
        If TxtDuckThresh Is Nothing OrElse dk Is Nothing Then Return
        TxtDuckThresh.Text = $"{dk.ThresholdDb:0} dB"
        TxtDuckDepth.Text = $"{dk.DepthDb:0.0} dB"
        TxtDuckRatio.Text = $"{dk.Ratio:0.0}:1"
        TxtDuckAttack.Text = $"{dk.AttackMs:0} ms"
        TxtDuckHold.Text = $"{dk.HoldMs:0} ms"
        TxtDuckRelease.Text = $"{dk.ReleaseMs:0} ms"
        TxtDuckLookahead.Text = $"{dk.LookaheadMs:0} ms"
        TxtDuckHpf.Text = If(dk.HighPassHz < 20.0, "Off", $"{dk.HighPassHz:0} Hz")
    End Sub

    Private Sub UpdateAudioDuckPeakReadout()
        If TxtAudioDuckPeak Is Nothing OrElse _editingAudioClip Is Nothing Then Return
        Dim analysis As SidechainDuckingService.ClipDuckAnalysis = Nothing
        If _editingAudioClip.Ducking IsNot Nothing AndAlso _editingAudioClip.Ducking.Enabled AndAlso
           _duckAnalysisCache.TryGetValue(_editingAudioClip.Id, analysis) AndAlso analysis IsNot Nothing Then
            TxtAudioDuckPeak.Text = $"Duck GR: {analysis.MaxReductionDb:0.0} dB peak"
        ElseIf _editingAudioClip.Ducking IsNot Nothing AndAlso _editingAudioClip.Ducking.Enabled Then
            TxtAudioDuckPeak.Text = "Duck: ready (render vocals)"
        Else
            TxtAudioDuckPeak.Text = "Duck: Off"
        End If
    End Sub

    ''' <summary>
    ''' Recomputes the clip's sidechain trigger RMS and gain-reduction envelope from
    ''' currently cached vocal part stems + audio clips (instant, zero vocal re-synth!).
    ''' </summary>
    Private Sub RecomputeActiveClipDuckEnvelope(Optional showStatus As Boolean = False)
        If _editingAudioClip Is Nothing OrElse _editingAudioTrack Is Nothing Then Return
        Dim ticksPerSec = GetTicksPerSecond()
        Dim triggerStems As New List(Of SidechainDuckingService.TriggerSourceStem)()
        For Each tr In _project.Tracks
            For Each ac In tr.AudioClips
                If File.Exists(ac.FilePath) Then
                    triggerStems.Add(New SidechainDuckingService.TriggerSourceStem With {
                        .TrackId = tr.Id,
                        .IsVocalBus = False,
                        .FilePath = ac.FilePath,
                        .StartOffsetSeconds = Math.Max(0.0, ac.PositionTicks / ticksPerSec),
                        .TrimStartSeconds = Math.Max(0.0, ac.TrimStartMs / 1000.0),
                        .TakeDurationSeconds = Math.Max(0.0, ac.DurationSeconds),
                        .GainDb = tr.VolumeDb + ac.GainDb
                    })
                End If
            Next
            For Each gRef In tr.GroupRefs
                Dim cachedWav = _renderCache.GetCachedPartStemPath(tr.Id, gRef.Id)
                If Not String.IsNullOrEmpty(cachedWav) AndAlso File.Exists(cachedWav) Then
                    triggerStems.Add(New SidechainDuckingService.TriggerSourceStem With {
                        .TrackId = tr.Id,
                        .IsVocalBus = True,
                        .FilePath = cachedWav,
                        .StartOffsetSeconds = Math.Max(0.0, gRef.Position / ticksPerSec),
                        .GainDb = tr.VolumeDb
                    })
                End If
            Next
        Next

        Dim analysis = SidechainDuckingService.AnalyzeClipDucking(_editingAudioClip, _editingAudioTrack.Id, triggerStems, ticksPerSec)
        _duckAnalysisCache(_editingAudioClip.Id) = analysis
        UpdateAudioDuckPeakReadout()
        If AudioWaveformCanvas IsNot Nothing Then AudioWaveformCanvas.InvalidateVisual()
        If AudioLaneCanvas IsNot Nothing Then AudioLaneCanvas.InvalidateVisual()
        If ArrangementCanvas IsNot Nothing Then ArrangementCanvas.InvalidateVisual()
        If showStatus Then
            Dim vocalCount = triggerStems.Where(Function(s) s.IsVocalBus).Count()
            If vocalCount = 0 AndAlso _editingAudioClip.Ducking.SourceMode = DuckSourceMode.AllVocals Then
                TxtStatus.Text = "No cached vocal stems yet — press Play once to render vocals, then Analyze Duck Curve."
            Else
                TxtStatus.Text = $"Analyzed sidechain ducking (peak GR: {analysis.MaxReductionDb:0.0} dB across {triggerStems.Count} stem(s))."
            End If
        End If
    End Sub

    Private Sub OnBackFromAudioEditor(sender As Object, e As RoutedEventArgs)
        _showAudioEditor = False
        AudioEditorHost.Visibility = Visibility.Collapsed
        SetArrangementViewVisible(True)
    End Sub

    Private Sub OnAudioSideMuteToggle(sender As Object, e As RoutedEventArgs)
        If _editingAudioTrack Is Nothing Then Return
        _editingAudioTrack.IsMuted = Boolean.Equals(TglAudioSideMute.IsChecked, True)
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioSideSoloToggle(sender As Object, e As RoutedEventArgs)
        If _editingAudioTrack Is Nothing Then Return
        _editingAudioTrack.IsSolo = Boolean.Equals(TglAudioSideSolo.IsChecked, True)
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioResetClipFx(sender As Object, e As RoutedEventArgs)
        If _editingAudioClip Is Nothing Then Return
        PushUndo()
        _editingAudioClip.GainDb = 0.0
        _editingAudioClip.Pan = 0.0
        _editingAudioClip.InvertPhase = False
        _editingAudioClip.Reverse = False
        _editingAudioClip.FadeInMs = 0.0
        _editingAudioClip.FadeOutMs = 0.0
        _editingAudioClip.FadeInTension = 0.0
        _editingAudioClip.FadeOutTension = 0.0
        _editingAudioClip.Ducking = New SidechainDuckSettings()
        _editingAudioClip.VolumeCurve.Clear()
        _editingAudioClip.PanCurve.Clear()
        _duckAnalysisCache.Remove(_editingAudioClip.Id)
        RefreshAudioSidebarControls()
        PopulateDuckSourceDropdown()
        AudioWaveformCanvas.InvalidateVisual()
        AudioLaneCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
        TxtStatus.Text = "Reset audio clip fades, level, polarity, automation, and ducking."
    End Sub

    Private Sub OnAudioNormalize(sender As Object, e As RoutedEventArgs)
        If _editingAudioClip Is Nothing Then Return
        PushUndo()
        _audioClipPeakDb = SidechainDuckingService.AnalyzePeakDb(_editingAudioClip.FilePath, _editingAudioClip.TrimStartMs, _editingAudioClip.DurationSeconds)
        Dim targetGain = Math.Clamp(-1.0 - _audioClipPeakDb, -24.0, 12.0)
        _editingAudioClip.GainDb = Math.Round(targetGain, 1)
        RefreshAudioSidebarControls()
        AudioWaveformCanvas.InvalidateVisual()
        TxtStatus.Text = $"Normalized clip peak ({_audioClipPeakDb:0.0} dBFS) to -1.0 dBFS (Gain {_editingAudioClip.GainDb:+0.0;-0.0;0.0} dB)."
    End Sub

    Private Sub OnAudioPhaseToggle(sender As Object, e As RoutedEventArgs)
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        PushUndo()
        _editingAudioClip.InvertPhase = Boolean.Equals(TglAudioInvertPhase.IsChecked, True)
        AudioWaveformCanvas.InvalidateVisual()
        TxtStatus.Text = If(_editingAudioClip.InvertPhase, "Phase inverted (Ø).", "Phase normal.")
    End Sub

    Private Sub OnAudioReverseToggle(sender As Object, e As RoutedEventArgs)
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        PushUndo()
        _editingAudioClip.Reverse = Boolean.Equals(TglAudioReverse.IsChecked, True)
        AudioWaveformCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
        TxtStatus.Text = If(_editingAudioClip.Reverse, "Clip set to play reversed (max ~90s).", "Clip restored to forward playback.")
    End Sub

    Private Sub OnAudioClipPanChanged(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        _editingAudioClip.Pan = Math.Clamp(e.NewValue / 100.0, -1.0, 1.0)
        If TxtAudioPan IsNot Nothing Then TxtAudioPan.Text = FormatPanLabel(_editingAudioClip.Pan)
        AudioLaneCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioNumericKeyDown(sender As Object, e As KeyEventArgs)
        If e.Key = Key.Enter Then
            OnAudioFadeChanged(sender, e)
            Keyboard.ClearFocus()
        End If
    End Sub

    Private Sub OnAudioFadeCurveChanged(sender As Object, e As SelectionChangedEventArgs)
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        If CmbAudioFadeInCurve.SelectedIndex >= 0 Then
            _editingAudioClip.FadeInCurve = CType(CmbAudioFadeInCurve.SelectedIndex, FadeCurveType)
            _editingAudioClip.FadeInTension = 0.0
        End If
        If CmbAudioFadeOutCurve.SelectedIndex >= 0 Then
            _editingAudioClip.FadeOutCurve = CType(CmbAudioFadeOutCurve.SelectedIndex, FadeCurveType)
            _editingAudioClip.FadeOutTension = 0.0
        End If
        AudioWaveformCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioDuckSettingChanged(sender As Object, e As RoutedEventArgs)
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        If _editingAudioClip.Ducking Is Nothing Then _editingAudioClip.Ducking = New SidechainDuckSettings()
        _editingAudioClip.Ducking.Enabled = Boolean.Equals(ChkAudioDuckEnabled.IsChecked, True)
        RecomputeActiveClipDuckEnvelope(showStatus:=_editingAudioClip.Ducking.Enabled)
    End Sub

    Private Sub OnAudioDuckSourceChanged(sender As Object, e As SelectionChangedEventArgs)
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        If _editingAudioClip.Ducking Is Nothing Then _editingAudioClip.Ducking = New SidechainDuckSettings()
        Dim item = TryCast(CmbAudioDuckSource.SelectedItem, ComboBoxItem)
        Dim tag = If(item?.Tag?.ToString(), "ALL_VOCALS")
        Select Case tag
            Case "ALL_VOCALS"
                _editingAudioClip.Ducking.SourceMode = DuckSourceMode.AllVocals
                _editingAudioClip.Ducking.SourceTrackId = String.Empty
            Case "ALL_OTHER"
                _editingAudioClip.Ducking.SourceMode = DuckSourceMode.AllOtherTracks
                _editingAudioClip.Ducking.SourceTrackId = String.Empty
            Case Else
                _editingAudioClip.Ducking.SourceMode = DuckSourceMode.SpecificTrack
                _editingAudioClip.Ducking.SourceTrackId = tag
        End Select
        If _editingAudioClip.Ducking.Enabled Then RecomputeActiveClipDuckEnvelope(showStatus:=False)
    End Sub

    Private Sub OnAudioDuckSliderChanged(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        If _editingAudioClip.Ducking Is Nothing Then _editingAudioClip.Ducking = New SidechainDuckSettings()
        Dim dk = _editingAudioClip.Ducking
        dk.ThresholdDb = Math.Round(SldDuckThresh.Value, 1)
        dk.DepthDb = Math.Round(SldDuckDepth.Value, 1)
        dk.Ratio = Math.Round(SldDuckRatio.Value, 1)
        dk.AttackMs = Math.Round(SldDuckAttack.Value, 0)
        dk.HoldMs = Math.Round(SldDuckHold.Value, 0)
        dk.ReleaseMs = Math.Round(SldDuckRelease.Value, 0)
        dk.LookaheadMs = Math.Round(SldDuckLookahead.Value, 0)
        dk.HighPassHz = Math.Round(SldDuckHpf.Value, 0)
        UpdateDuckLabelTexts(dk)

        ' Fast curve recompute directly from cached RMS (no disk re-read while dragging sliders!)
        Dim existing As SidechainDuckingService.ClipDuckAnalysis = Nothing
        If _duckAnalysisCache.TryGetValue(_editingAudioClip.Id, existing) AndAlso existing IsNot Nothing AndAlso existing.TriggerRms.Length > 0 Then
            existing.GainReductionDb = FadeCurveMath.ComputeSidechainEnvelopeDb(existing.TriggerRms, existing.HopMs, dk)
            Dim minGr As Double = 0.0
            For i = 0 To existing.GainReductionDb.Length - 1
                If existing.GainReductionDb(i) < minGr Then minGr = existing.GainReductionDb(i)
            Next
            existing.MaxReductionDb = minGr
            UpdateAudioDuckPeakReadout()
            AudioWaveformCanvas.InvalidateVisual()
            AudioLaneCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnAudioAnalyzeDuckClick(sender As Object, e As RoutedEventArgs)
        RecomputeActiveClipDuckEnvelope(showStatus:=True)
    End Sub

    Private Sub OnAudioToolChanged(sender As Object, e As RoutedEventArgs)
        Dim rb = TryCast(sender, RadioButton)
        Select Case If(rb?.Tag?.ToString(), "Select")
            Case "Cut" : _audioTool = AudioEditorTool.Cut
            Case "Fade" : _audioTool = AudioEditorTool.Fade
            Case "Env" : _audioTool = AudioEditorTool.Env
            Case Else : _audioTool = AudioEditorTool.Select
        End Select
        If AudioWaveformCanvas IsNot Nothing Then AudioWaveformCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioOverlayToggle(sender As Object, e As RoutedEventArgs)
        _audioShowFades = Boolean.Equals(TglAudioShowFades?.IsChecked, True)
        _audioShowDuck = Boolean.Equals(TglAudioShowDuck?.IsChecked, True)
        _audioShowVocal = Boolean.Equals(TglAudioShowVocal?.IsChecked, True)
        If AudioWaveformCanvas IsNot Nothing Then AudioWaveformCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioLaneChanged(sender As Object, e As RoutedEventArgs)
        Dim rb = TryCast(sender, RadioButton)
        _audioActiveLane = If(rb?.Tag?.ToString(), "vol").ToLowerInvariant()
        If AudioLaneCanvas IsNot Nothing Then AudioLaneCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioClearAutomationLane(sender As Object, e As RoutedEventArgs)
        If _editingAudioClip Is Nothing Then Return
        If _audioActiveLane = "vol" Then
            PushUndo()
            _editingAudioClip.VolumeCurve.Clear()
            AudioWaveformCanvas.InvalidateVisual()
            AudioLaneCanvas.InvalidateVisual()
            TxtStatus.Text = "Cleared clip VOL automation curve."
        ElseIf _audioActiveLane = "pan" Then
            PushUndo()
            _editingAudioClip.PanCurve.Clear()
            AudioLaneCanvas.InvalidateVisual()
            TxtStatus.Text = "Cleared clip PAN automation curve."
        Else
            TxtStatus.Text = "DUCK lane is driven by Sidechain Ducking — toggle or tweak parameters on the left."
        End If
    End Sub

    Private Sub UpdateAudioCursorReadout()
        If _editingAudioClip Is Nothing Then Return
        Dim sec = _audioCursorRatio * Math.Max(0.0, _editingAudioClip.DurationSeconds)
        Dim ts = TimeSpan.FromSeconds(sec)
        TxtAudioCursorTime.Text = $"Cursor: {CInt(Math.Floor(ts.TotalMinutes))}:{ts.Seconds:00}.{ts.Milliseconds:000}"
    End Sub

    Private Function GetAudioVisibleRange() As (VisStart As Double, VisEnd As Double, VisibleFrac As Double)
        Dim visibleFrac = 1.0 / Math.Max(1.0, _audioZoom)
        Dim visStart = Math.Clamp(_audioScrollFrac, 0.0, Math.Max(0.0, 1.0 - visibleFrac))
        Return (visStart, Math.Min(1.0, visStart + visibleFrac), visibleFrac)
    End Function

    Private Function GetFadeHandlePositions(w As Single, h As Single, rulerH As Single, visStart As Double, visibleFrac As Double) As (InEndX As Single, InMidX As Single, InMidY As Single, OutStartX As Single, OutMidX As Single, OutMidY As Single)
        Dim clipDurMs = Math.Max(10.0, _editingAudioClip.DurationSeconds * 1000.0)
        Dim bodyTop = rulerH
        Dim bodyH = Math.Max(20.0F, h - rulerH)

        Dim fiFrac = Math.Clamp(_editingAudioClip.FadeInMs / clipDurMs, 0.0, 1.0)
        Dim foFrac = Math.Clamp(_editingAudioClip.FadeOutMs / clipDurMs, 0.0, 1.0)

        Dim inEndX = CSng(((fiFrac - visStart) / visibleFrac) * w)
        Dim inMidX = CSng((((fiFrac * 0.5) - visStart) / visibleFrac) * w)
        Dim inMidGain = FadeCurveMath.EvaluateFadeGain(0.5, _editingAudioClip.FadeInCurve, _editingAudioClip.FadeInTension)
        Dim inMidY = bodyTop + CSng((1.0 - inMidGain) * bodyH)

        Dim outStartX = CSng((((1.0 - foFrac) - visStart) / visibleFrac) * w)
        Dim outMidX = CSng((((1.0 - foFrac * 0.5) - visStart) / visibleFrac) * w)
        Dim outMidGain = FadeCurveMath.EvaluateFadeGain(0.5, _editingAudioClip.FadeOutCurve, _editingAudioClip.FadeOutTension)
        Dim outMidY = bodyTop + CSng((1.0 - outMidGain) * bodyH)

        Return (inEndX, inMidX, inMidY, outStartX, outMidX, outMidY)
    End Function

    Private Sub OnAudioWaveformMouseDown(sender As Object, e As MouseButtonEventArgs)
        If _editingAudioClip Is Nothing Then Return
        Dim scale = GetDpiScale()
        Dim pt = e.GetPosition(AudioWaveformCanvas)
        Dim pxX = CSng(pt.X * scale)
        Dim pxY = CSng(pt.Y * scale)
        Dim w = Math.Max(1.0F, CSng(AudioWaveformCanvas.ActualWidth * scale))
        Dim h = Math.Max(1.0F, CSng(AudioWaveformCanvas.ActualHeight * scale))
        Dim rulerH = 22.0F * scale
        Dim vr = GetAudioVisibleRange()
        Dim clickedRatio = Math.Clamp(vr.VisStart + (pxX / w) * vr.VisibleFrac, 0.0, 1.0)

        ' Hit-test Fade In/Out handles & curvature dots when visible (Select or Fade tool)
        If _audioShowFades AndAlso (_audioTool = AudioEditorTool.Select OrElse _audioTool = AudioEditorTool.Fade) Then
            Dim hp = GetFadeHandlePositions(w, h, rulerH, vr.VisStart, vr.VisibleFrac)
            Dim hitR = 11.0F * scale
            If Math.Abs(pxX - hp.InEndX) <= hitR AndAlso Math.Abs(pxY - rulerH) <= hitR * 1.4F Then
                PushUndo()
                _audioFadeDrag = AudioFadeDragKind.FadeInLen
                AudioWaveformCanvas.CaptureMouse()
                Return
            ElseIf _editingAudioClip.FadeInMs >= 15.0 AndAlso Math.Sqrt((pxX - hp.InMidX) ^ 2 + (pxY - hp.InMidY) ^ 2) <= hitR Then
                PushUndo()
                _audioFadeDrag = AudioFadeDragKind.FadeInTension
                _audioDragStartY = pxY
                _audioDragOrigTension = _editingAudioClip.FadeInTension
                AudioWaveformCanvas.CaptureMouse()
                Return
            ElseIf Math.Abs(pxX - hp.OutStartX) <= hitR AndAlso Math.Abs(pxY - rulerH) <= hitR * 1.4F Then
                PushUndo()
                _audioFadeDrag = AudioFadeDragKind.FadeOutLen
                AudioWaveformCanvas.CaptureMouse()
                Return
            ElseIf _editingAudioClip.FadeOutMs >= 15.0 AndAlso Math.Sqrt((pxX - hp.OutMidX) ^ 2 + (pxY - hp.OutMidY) ^ 2) <= hitR Then
                PushUndo()
                _audioFadeDrag = AudioFadeDragKind.FadeOutTension
                _audioDragStartY = pxY
                _audioDragOrigTension = _editingAudioClip.FadeOutTension
                AudioWaveformCanvas.CaptureMouse()
                Return
            End If
        End If

        ' Razor tool splits immediately on click
        If _audioTool = AudioEditorTool.Cut AndAlso pxY > rulerH Then
            _audioCursorRatio = clickedRatio
            UpdateAudioCursorReadout()
            OnAudioCutAtCursor(sender, Nothing)
            Return
        End If

        _audioCursorRatio = clickedRatio
        UpdateAudioCursorReadout()
        Dim localSec = _audioCursorRatio * Math.Max(0.0, _editingAudioClip.DurationSeconds)
        Dim absTick = _editingAudioClip.PositionTicks + CLng(Math.Round(localSec * GetTicksPerSecond()))
        SeekPlayheadToAbsoluteTick(absTick)
    End Sub

    Private Sub OnAudioWaveformMouseMove(sender As Object, e As MouseEventArgs)
        If _editingAudioClip Is Nothing Then Return
        Dim scale = GetDpiScale()
        Dim pt = e.GetPosition(AudioWaveformCanvas)
        Dim pxX = CSng(pt.X * scale)
        Dim pxY = CSng(pt.Y * scale)
        Dim w = Math.Max(1.0F, CSng(AudioWaveformCanvas.ActualWidth * scale))
        Dim h = Math.Max(1.0F, CSng(AudioWaveformCanvas.ActualHeight * scale))
        Dim rulerH = 22.0F * scale
        Dim vr = GetAudioVisibleRange()
        Dim ratio = Math.Clamp(vr.VisStart + (pxX / w) * vr.VisibleFrac, 0.0, 1.0)
        _audioHoverRatio = ratio

        If _audioFadeDrag <> AudioFadeDragKind.None Then
            Dim clipDurMs = Math.Max(10.0, _editingAudioClip.DurationSeconds * 1000.0)
            Select Case _audioFadeDrag
                Case AudioFadeDragKind.FadeInLen
                    _editingAudioClip.FadeInMs = Math.Round(Math.Clamp(ratio * clipDurMs, 0.0, clipDurMs * 0.95), 0)
                    _suppressAudioEvents = True
                    TxtAudioFadeIn.Text = _editingAudioClip.FadeInMs.ToString("0")
                    _suppressAudioEvents = False
                    TxtStatus.Text = $"Fade In: {_editingAudioClip.FadeInMs:0} ms · {FadeCurveMath.GetCurveDisplayName(_editingAudioClip.FadeInCurve)}"
                Case AudioFadeDragKind.FadeOutLen
                    _editingAudioClip.FadeOutMs = Math.Round(Math.Clamp((1.0 - ratio) * clipDurMs, 0.0, clipDurMs * 0.95), 0)
                    _suppressAudioEvents = True
                    TxtAudioFadeOut.Text = _editingAudioClip.FadeOutMs.ToString("0")
                    _suppressAudioEvents = False
                    TxtStatus.Text = $"Fade Out: {_editingAudioClip.FadeOutMs:0} ms · {FadeCurveMath.GetCurveDisplayName(_editingAudioClip.FadeOutCurve)}"
                Case AudioFadeDragKind.FadeInTension
                    Dim delta = (_audioDragStartY - pxY) / Math.Max(40.0F, h * 0.35F)
                    _editingAudioClip.FadeInTension = Math.Clamp(_audioDragOrigTension + delta, -1.0, 1.0)
                    TxtStatus.Text = $"Fade In Curvature: {_editingAudioClip.FadeInTension:+0.00;-0.00;0.00}"
                Case AudioFadeDragKind.FadeOutTension
                    Dim delta = (_audioDragStartY - pxY) / Math.Max(40.0F, h * 0.35F)
                    _editingAudioClip.FadeOutTension = Math.Clamp(_audioDragOrigTension + delta, -1.0, 1.0)
                    TxtStatus.Text = $"Fade Out Curvature: {_editingAudioClip.FadeOutTension:+0.00;-0.00;0.00}"
            End Select
            AudioWaveformCanvas.InvalidateVisual()
            Return
        End If

        If _audioTool = AudioEditorTool.Cut Then
            AudioWaveformCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnAudioWaveformMouseUp(sender As Object, e As MouseButtonEventArgs)
        If _audioFadeDrag <> AudioFadeDragKind.None Then
            _audioFadeDrag = AudioFadeDragKind.None
            AudioWaveformCanvas.ReleaseMouseCapture()
            AudioWaveformCanvas.InvalidateVisual()
            ArrangementCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnAudioWaveformMouseWheel(sender As Object, e As MouseWheelEventArgs)
        If (Keyboard.Modifiers And ModifierKeys.Control) = ModifierKeys.Control Then
            _audioZoom = Math.Clamp(_audioZoom * If(e.Delta > 0, 1.25, 0.8), 1.0, 24.0)
            HScrollAudio.Maximum = Math.Max(0.0, (1.0 - (1.0 / _audioZoom)) * 100.0)
        Else
            Dim stepFrac = 0.08 / _audioZoom
            _audioScrollFrac = Math.Clamp(_audioScrollFrac - Math.Sign(e.Delta) * stepFrac, 0.0, Math.Max(0.0, 1.0 - (1.0 / _audioZoom)))
            HScrollAudio.Value = _audioScrollFrac * 100.0
        End If
        AudioWaveformCanvas.InvalidateVisual()
        AudioLaneCanvas.InvalidateVisual()
        e.Handled = True
    End Sub

    Private Sub OnHScrollAudioChanged(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))
        _audioScrollFrac = Math.Clamp(e.NewValue / 100.0, 0.0, Math.Max(0.0, 1.0 - (1.0 / _audioZoom)))
        AudioWaveformCanvas.InvalidateVisual()
        If AudioLaneCanvas IsNot Nothing Then AudioLaneCanvas.InvalidateVisual()
    End Sub

    ' ═══ Bottom Automation Lane Interaction (VOL / DUCK / PAN) ═════
    Private Sub OnAudioLaneMouseDown(sender As Object, e As MouseButtonEventArgs)
        If _editingAudioClip Is Nothing OrElse _audioActiveLane = "duck" Then Return
        PushUndo()
        _audioLaneDragging = True
        AudioLaneCanvas.CaptureMouse()
        PaintAudioLanePoint(e.GetPosition(AudioLaneCanvas))
    End Sub

    Private Sub OnAudioLaneMouseMove(sender As Object, e As MouseEventArgs)
        If _editingAudioClip Is Nothing Then Return
        Dim w = Math.Max(1.0, AudioLaneCanvas.ActualWidth)
        Dim vr = GetAudioVisibleRange()
        _audioLaneHoverFrac = Math.Clamp(vr.VisStart + (e.GetPosition(AudioLaneCanvas).X / w) * vr.VisibleFrac, 0.0, 1.0)
        If _audioLaneDragging AndAlso _audioActiveLane <> "duck" Then
            PaintAudioLanePoint(e.GetPosition(AudioLaneCanvas))
        ElseIf _audioActiveLane = "duck" Then
            AudioLaneCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnAudioLaneMouseUp(sender As Object, e As MouseButtonEventArgs)
        If _audioLaneDragging Then
            _audioLaneDragging = False
            AudioLaneCanvas.ReleaseMouseCapture()
        End If
    End Sub

    Private Sub OnAudioLaneRightClick(sender As Object, e As MouseButtonEventArgs)
        If _editingAudioClip Is Nothing OrElse _audioActiveLane = "duck" Then Return
        Dim w = Math.Max(1.0, AudioLaneCanvas.ActualWidth)
        Dim vr = GetAudioVisibleRange()
        Dim frac = Math.Clamp(vr.VisStart + (e.GetPosition(AudioLaneCanvas).X / w) * vr.VisibleFrac, 0.0, 1.0)
        Dim ms = frac * Math.Max(10.0, _editingAudioClip.DurationSeconds * 1000.0)
        Dim list = If(_audioActiveLane = "pan", _editingAudioClip.PanCurve, _editingAudioClip.VolumeCurve)
        If list.Count = 0 Then Return
        Dim nearest = list.OrderBy(Function(p) Math.Abs(p.Tick - ms)).First()
        If Math.Abs(nearest.Tick - ms) < (_editingAudioClip.DurationSeconds * 1000.0 * vr.VisibleFrac * 0.06) Then
            PushUndo()
            list.Remove(nearest)
            AudioLaneCanvas.InvalidateVisual()
            AudioWaveformCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub PaintAudioLanePoint(pt As Point)
        Dim w = Math.Max(1.0, AudioLaneCanvas.ActualWidth)
        Dim h = Math.Max(1.0, AudioLaneCanvas.ActualHeight)
        Dim vr = GetAudioVisibleRange()
        Dim frac = Math.Clamp(vr.VisStart + (pt.X / w) * vr.VisibleFrac, 0.0, 1.0)
        Dim normY = Math.Clamp(1.0 - (pt.Y / h), 0.0, 1.0)
        Dim ms = CLng(Math.Round(frac * Math.Max(10.0, _editingAudioClip.DurationSeconds * 1000.0)))

        Dim list As List(Of CurvePoint)
        Dim value As Double
        If _audioActiveLane = "pan" Then
            list = _editingAudioClip.PanCurve
            value = Math.Round((normY * 2.0) - 1.0, 2)
        Else
            list = _editingAudioClip.VolumeCurve
            value = Math.Round(-24.0 + (normY * 36.0), 1)
        End If

        Dim mergeTol = CLng(Math.Max(20.0, _editingAudioClip.DurationSeconds * 1000.0 * vr.VisibleFrac * 0.015))
        list.RemoveAll(Function(p) Math.Abs(p.Tick - ms) <= mergeTol)
        list.Add(New CurvePoint(ms, value))
        list.Sort(Function(a, b) a.Tick.CompareTo(b.Tick))
        AudioLaneCanvas.InvalidateVisual()
        AudioWaveformCanvas.InvalidateVisual()
    End Sub

    ''' <summary>
    ''' Splits the active audio clip non-destructively into two independent clips
    ''' right at the waveform cursor position.
    ''' </summary>
    Private Sub OnAudioCutAtCursor(sender As Object, e As RoutedEventArgs)
        If _editingAudioTrack Is Nothing OrElse _editingAudioClip Is Nothing Then Return
        Dim durSec = _editingAudioClip.DurationSeconds
        Dim effRatio = GetEffectiveAudioCursorRatio()
        If durSec < 0.2 OrElse effRatio <= 0.02 OrElse effRatio >= 0.98 Then
            TxtStatus.Text = "Place the cursor away from the edges to cut the clip."
            Return
        End If

        PushUndo()
        Dim splitOffsetSec = durSec * effRatio
        Dim ticksPerSec = GetTicksPerSecond()
        Dim rightClip As New AudioClip With {
            .Name = $"{_editingAudioClip.Name} (cut)",
            .FilePath = _editingAudioClip.FilePath,
            .PositionTicks = _editingAudioClip.PositionTicks + CLng(Math.Round(splitOffsetSec * ticksPerSec)),
            .TrimStartMs = _editingAudioClip.TrimStartMs + (splitOffsetSec * 1000.0),
            .DurationSeconds = Math.Max(0.05, durSec - splitOffsetSec),
            .GainDb = _editingAudioClip.GainDb,
            .Pan = _editingAudioClip.Pan,
            .InvertPhase = _editingAudioClip.InvertPhase,
            .Reverse = _editingAudioClip.Reverse,
            .FadeInMs = 5.0,
            .FadeInCurve = _editingAudioClip.FadeInCurve,
            .FadeOutMs = _editingAudioClip.FadeOutMs,
            .FadeOutCurve = _editingAudioClip.FadeOutCurve,
            .FadeOutTension = _editingAudioClip.FadeOutTension,
            .Ducking = If(_editingAudioClip.Ducking?.Clone(), New SidechainDuckSettings())
        }

        _editingAudioClip.DurationSeconds = Math.Max(0.05, splitOffsetSec)
        _editingAudioClip.FadeOutMs = 5.0
        _editingAudioTrack.AudioClips.Add(rightClip)
        _audioCursorRatio = 0.5
        UpdateAudioCursorReadout()
        UpdateHorizontalScrollRanges()
        If _editingAudioClip.Ducking.Enabled Then RecomputeActiveClipDuckEnvelope(showStatus:=False)
        AudioWaveformCanvas.InvalidateVisual()
        AudioLaneCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
        TxtStatus.Text = $"Cut clip cleanly at {splitOffsetSec:0.00}s — both halves are now independent on the timeline."
    End Sub

    Private Function GetEffectiveAudioCursorRatio() As Double
        If _editingAudioClip Is Nothing OrElse _editingAudioClip.DurationSeconds <= 0.05 Then
            Return Math.Clamp(_audioCursorRatio, 0.0, 1.0)
        End If
        If _playheadTicks >= 0 Then
            Dim tps = GetTicksPerSecond()
            Dim playRatio = ((_playheadTicks / tps) - (_editingAudioClip.PositionTicks / tps)) / _editingAudioClip.DurationSeconds
            If playRatio >= -0.001 AndAlso playRatio <= 1.001 Then
                Return Math.Clamp(playRatio, 0.0, 1.0)
            End If
        End If
        Return Math.Clamp(_audioCursorRatio, 0.0, 1.0)
    End Function

    Private Sub OnAudioTrimStart(sender As Object, e As RoutedEventArgs)
        If _editingAudioClip Is Nothing OrElse _editingAudioClip.DurationSeconds < 0.2 Then Return
        Dim ratio = GetEffectiveAudioCursorRatio()
        Dim cutSec = _editingAudioClip.DurationSeconds * ratio
        If cutSec <= 0.02 Then
            TxtStatus.Text = "Place the cursor inside the clip (away from the start edge) to trim the start."
            Return
        End If
        If _editingAudioClip.DurationSeconds - cutSec < 0.05 Then
            TxtStatus.Text = "Cannot trim past the end of the clip."
            Return
        End If
        PushUndo()
        Dim cutMs = cutSec * 1000.0
        _editingAudioClip.TrimStartMs += cutMs
        _editingAudioClip.PositionTicks += CLng(Math.Round(cutSec * GetTicksPerSecond()))
        _editingAudioClip.DurationSeconds = Math.Max(0.05, _editingAudioClip.DurationSeconds - cutSec)

        ' Keep clip automation aligned with the trimmed start
        If _editingAudioClip.VolumeCurve IsNot Nothing AndAlso _editingAudioClip.VolumeCurve.Count > 0 Then
            _editingAudioClip.VolumeCurve = _editingAudioClip.VolumeCurve.
                Where(Function(p) p.Tick >= cutMs).
                Select(Function(p) New CurvePoint(CLng(Math.Round(p.Tick - cutMs)), p.Value)).ToList()
        End If
        If _editingAudioClip.PanCurve IsNot Nothing AndAlso _editingAudioClip.PanCurve.Count > 0 Then
            _editingAudioClip.PanCurve = _editingAudioClip.PanCurve.
                Where(Function(p) p.Tick >= cutMs).
                Select(Function(p) New CurvePoint(CLng(Math.Round(p.Tick - cutMs)), p.Value)).ToList()
        End If

        _audioCursorRatio = 0.0
        _audioScrollFrac = 0.0
        HScrollAudio.Value = 0.0
        SeekPlayheadToAbsoluteTick(_editingAudioClip.PositionTicks)
        RefreshAudioSidebarControls()
        UpdateHorizontalScrollRanges()
        If _editingAudioClip.Ducking.Enabled OrElse _duckAnalysisCache.ContainsKey(_editingAudioClip.Id) Then
            RecomputeActiveClipDuckEnvelope(showStatus:=False)
        End If
        AudioWaveformCanvas.InvalidateVisual()
        AudioLaneCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
        TxtStatus.Text = $"Trimmed start by {cutSec:0.00}s (new length: {_editingAudioClip.DurationSeconds:0.00}s)."
    End Sub

    Private Sub OnAudioTrimEnd(sender As Object, e As RoutedEventArgs)
        If _editingAudioClip Is Nothing OrElse _editingAudioClip.DurationSeconds < 0.2 Then Return
        Dim ratio = GetEffectiveAudioCursorRatio()
        Dim keepSec = _editingAudioClip.DurationSeconds * ratio
        Dim removedSec = _editingAudioClip.DurationSeconds - keepSec
        If keepSec <= 0.05 OrElse removedSec <= 0.02 Then
            TxtStatus.Text = "Place the cursor inside the clip (away from the edges) to trim the end."
            Return
        End If
        PushUndo()
        Dim keepMs = keepSec * 1000.0
        _editingAudioClip.DurationSeconds = keepSec

        ' Drop clip automation past the new trimmed end
        If _editingAudioClip.VolumeCurve IsNot Nothing AndAlso _editingAudioClip.VolumeCurve.Count > 0 Then
            _editingAudioClip.VolumeCurve.RemoveAll(Function(p) p.Tick > keepMs)
        End If
        If _editingAudioClip.PanCurve IsNot Nothing AndAlso _editingAudioClip.PanCurve.Count > 0 Then
            _editingAudioClip.PanCurve.RemoveAll(Function(p) p.Tick > keepMs)
        End If

        _audioCursorRatio = 1.0
        ' Show the newly trimmed end edge right inside the viewport
        _audioScrollFrac = Math.Max(0.0, 1.0 - (1.0 / Math.Max(1.0, _audioZoom)))
        HScrollAudio.Value = _audioScrollFrac * 100.0
        Dim newEndTick = _editingAudioClip.PositionTicks + CLng(Math.Round(keepSec * GetTicksPerSecond()))
        SeekPlayheadToAbsoluteTick(newEndTick)
        RefreshAudioSidebarControls()
        UpdateHorizontalScrollRanges()
        If _editingAudioClip.Ducking.Enabled OrElse _duckAnalysisCache.ContainsKey(_editingAudioClip.Id) Then
            RecomputeActiveClipDuckEnvelope(showStatus:=False)
        End If
        AudioWaveformCanvas.InvalidateVisual()
        AudioLaneCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
        TxtStatus.Text = $"Trimmed end by {removedSec:0.00}s (new length: {keepSec:0.00}s)."
    End Sub

    Private Sub OnAudioClipGainChanged(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        _editingAudioClip.GainDb = Math.Round(e.NewValue, 1)
        If TxtAudioGain IsNot Nothing Then TxtAudioGain.Text = $"{_editingAudioClip.GainDb:+0.0;-0.0;0.0} dB"
        AudioWaveformCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioFadeChanged(sender As Object, e As RoutedEventArgs)
        If _suppressAudioEvents OrElse _editingAudioClip Is Nothing Then Return
        Dim v As Double
        If Double.TryParse(TxtAudioFadeIn.Text, v) Then _editingAudioClip.FadeInMs = Math.Max(0.0, v)
        If Double.TryParse(TxtAudioFadeOut.Text, v) Then _editingAudioClip.FadeOutMs = Math.Max(0.0, v)
        AudioWaveformCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub OnAudioDeleteClip(sender As Object, e As RoutedEventArgs)
        If _editingAudioTrack Is Nothing OrElse _editingAudioClip Is Nothing Then Return
        PushUndo()
        _duckAnalysisCache.Remove(_editingAudioClip.Id)
        _editingAudioTrack.AudioClips.Remove(_editingAudioClip)
        _editingAudioClip = Nothing
        OnBackFromAudioEditor(sender, e)
        TxtStatus.Text = "Deleted audio clip."
    End Sub

    ' ═══ Main High-Res Waveform Canvas w/ Blanked-Out Fades & Ducking Curve ═══
    Private Sub OnPaintAudioWaveform(sender As Object, e As SKPaintSurfaceEventArgs)
        Dim canvas = e.Surface.Canvas
        Dim w = CSng(e.Info.Width)
        Dim h = CSng(e.Info.Height)
        Dim scale = GetDpiScale()
        canvas.Clear(New SKColor(&H1E, &H1E, &H1E))
        If _editingAudioClip Is Nothing Then Return

        Dim rulerH = 22.0F * scale
        Dim bodyTop = rulerH
        Dim bodyH = Math.Max(20.0F, h - rulerH)
        Dim midY = bodyTop + (bodyH * 0.5F)
        Dim maxAmp = bodyH * 0.44F

        Dim peaks As Single() = Nothing
        _waveformCache.TryGetValue(_editingAudioClip.FilePath, peaks)
        Dim fileTotalSec = Math.Max(0.1, GetCachedAudioDurationSeconds(_editingAudioClip.FilePath))
        Dim clipDur = Math.Max(0.05, _editingAudioClip.DurationSeconds)
        Dim clipDurMs = clipDur * 1000.0
        Dim clipStartFrac = Math.Clamp((_editingAudioClip.TrimStartMs / 1000.0) / fileTotalSec, 0.0, 1.0)
        Dim clipEndFrac = Math.Clamp(clipStartFrac + (clipDur / fileTotalSec), clipStartFrac, 1.0)
        Dim vr = GetAudioVisibleRange()

        Dim duckAnalysis As SidechainDuckingService.ClipDuckAnalysis = Nothing
        _duckAnalysisCache.TryGetValue(_editingAudioClip.Id, duckAnalysis)
        Dim hasDuckEnv = (_editingAudioClip.Ducking IsNot Nothing AndAlso _editingAudioClip.Ducking.Enabled AndAlso duckAnalysis IsNot Nothing AndAlso duckAnalysis.GainReductionDb.Length > 0)
        Dim hasVocalRms = (_audioShowVocal AndAlso duckAnalysis IsNot Nothing AndAlso duckAnalysis.TriggerRms.Length > 0)

        ' 1. Ruler background & bar/time markers
        Using rulerBg As New SKPaint With {.Color = New SKColor(&H23, &H23, &H26), .Style = SKPaintStyle.Fill},
              gridPaint As New SKPaint With {.Color = New SKColor(&H2A, &H2A, &H2E), .StrokeWidth = 1.0F},
              midPaint As New SKPaint With {.Color = New SKColor(&H3A, &H3A, &H40), .StrokeWidth = 1.0F},
              txt As New SKPaint With {.Color = New SKColor(&H98, &H9C, &HA6), .TextSize = 10.0F * scale, .IsAntialias = True, .Typeface = _cjkTypeface}

            canvas.DrawRect(0, 0, w, rulerH, rulerBg)
            canvas.DrawLine(0, rulerH, w, rulerH, midPaint)
            canvas.DrawLine(0, midY, w, midY, midPaint)

            Dim useBars = String.Equals(_settings.TimebaseMode, "Bars", StringComparison.OrdinalIgnoreCase)
            Dim ticksPerSec = GetTicksPerSecond()
            If useBars Then
                Dim beatsPerBar = Math.Max(1, _project.TimeSigNumerator)
                Dim barTicks = CLng(_project.Resolution) * beatsPerBar
                Dim startAbsTick = _editingAudioClip.PositionTicks + (vr.VisStart * clipDur * ticksPerSec)
                Dim endAbsTick = _editingAudioClip.PositionTicks + (vr.VisEnd * clipDur * ticksPerSec)
                Dim firstBar = Math.Max(0L, CLng(Math.Floor(startAbsTick / barTicks)))
                Dim barIdx = firstBar
                Dim stepBars = 1L
                While ((endAbsTick - startAbsTick) / Math.Max(1L, barTicks * stepBars)) > 20
                    stepBars *= 2L
                End While
                While barIdx * barTicks <= endAbsTick
                    Dim absT = barIdx * barTicks
                    Dim clipFrac = ((absT - _editingAudioClip.PositionTicks) / ticksPerSec) / clipDur
                    Dim tx = CSng(((clipFrac - vr.VisStart) / vr.VisibleFrac) * w)
                    If tx >= 0 AndAlso tx <= w Then
                        canvas.DrawLine(tx, rulerH, tx, h, gridPaint)
                        canvas.DrawText($"{barIdx + 1}", tx + 4 * scale, 15 * scale, txt)
                    End If
                    barIdx += stepBars
                End While
            Else
                For i = 0 To 8
                    Dim frac = vr.VisStart + (i / 8.0) * vr.VisibleFrac
                    Dim tx = CSng((i / 8.0) * w)
                    Dim ts = TimeSpan.FromSeconds(frac * clipDur)
                    canvas.DrawLine(tx, rulerH, tx, h, gridPaint)
                    canvas.DrawText($"{CInt(Math.Floor(ts.TotalMinutes))}:{ts.Seconds:00}.{ts.Milliseconds \ 100}", tx + 4 * scale, 15 * scale, txt)
                Next
            End If
        End Using

        ' 2. Optional ghost trigger vocal silhouette (so user sees where vocals sing!)
        If hasVocalRms Then
            Using vocalFill As New SKPaint With {.Color = New SKColor(&HE0, &H52, &H8A, 34), .Style = SKPaintStyle.Fill},
                  vocalStroke As New SKPaint With {.Color = New SKColor(&HE0, &H52, &H8A, 95), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.0F * scale, .IsAntialias = True}
                Using vPath As New SKPath()
                    vPath.MoveTo(0, h)
                    Dim stepPx = Math.Max(2.0F, 3.0F * scale)
                    Dim x = 0.0F
                    While x <= w + stepPx
                        Dim f = Math.Clamp(vr.VisStart + (Math.Min(x, w) / w) * vr.VisibleFrac, 0.0, 1.0)
                        Dim idx = Math.Clamp(CInt(f * (duckAnalysis.TriggerRms.Length - 1)), 0, duckAnalysis.TriggerRms.Length - 1)
                        Dim db = 20.0 * Math.Log10(Math.Max(0.0001, CDbl(duckAnalysis.TriggerRms(idx))))
                        Dim norm = Math.Clamp((db + 54.0) / 54.0, 0.0, 1.0)
                        Dim vy = h - CSng(norm * bodyH * 0.42F)
                        vPath.LineTo(Math.Min(x, w), vy)
                        x += stepPx
                    End While
                    vPath.LineTo(w, h)
                    vPath.Close()
                    canvas.DrawPath(vPath, vocalFill)
                    canvas.DrawPath(vPath, vocalStroke)
                End Using
            End Using
        End If

        ' 3. Dual-layer high-res waveform batched into 2 SKPaths (ghost original + crisp effective waveform)
        If peaks IsNot Nothing AndAlso peaks.Length > 0 Then
            Dim baseGainLin = Math.Pow(10.0, Math.Clamp(_editingAudioClip.GainDb, -24.0, 12.0) / 20.0)
            Dim fiMs = Math.Max(0.0, _editingAudioClip.FadeInMs)
            Dim foMs = Math.Max(0.0, _editingAudioClip.FadeOutMs)
            Dim hasVolCurve = (_editingAudioClip.VolumeCurve.Count > 0)
            Dim colStep = If(_audioFadeDrag <> AudioFadeDragKind.None, Math.Max(1.8F, 2.0F * scale), Math.Max(1.0F, 1.25F * scale))
            Dim invW = 1.0 / Math.Max(1.0F, w)
            Dim peakSpan = clipEndFrac - clipStartFrac
            Dim peaksLen = peaks.Length

            Using ghostPath As New SKPath(),
                  effPath As New SKPath(),
                  ghostPaint As New SKPaint With {.Color = New SKColor(&H64, &H6E, &H7A, 95), .Style = SKPaintStyle.Stroke, .StrokeWidth = Math.Max(1.0F, 1.05F * scale), .IsAntialias = False},
                  effPaint As New SKPaint With {.Color = New SKColor(&H4F, &H9E, &HE8, 225), .Style = SKPaintStyle.Stroke, .StrokeWidth = Math.Max(1.0F, 1.15F * scale), .IsAntialias = False}
                Dim wx = 0.0F
                While wx <= w
                    Dim f0 = Math.Clamp(vr.VisStart + (wx * invW) * vr.VisibleFrac, 0.0, 1.0)
                    Dim f1 = Math.Clamp(vr.VisStart + ((wx + colStep) * invW) * vr.VisibleFrac, f0, 1.0)
                    Dim curFrac = f0
                    If _editingAudioClip.Reverse Then
                        Dim rf0 = 1.0 - f1
                        f1 = 1.0 - f0
                        f0 = rf0
                    End If
                    Dim b0 = Math.Clamp(CInt(Math.Floor((clipStartFrac + f0 * peakSpan) * peaksLen)), 0, peaksLen - 1)
                    Dim b1 = Math.Clamp(CInt(Math.Ceiling((clipStartFrac + f1 * peakSpan) * peaksLen)), b0, peaksLen - 1)
                    Dim maxPeak = 0.0F
                    For bi = b0 To b1
                        If peaks(bi) > maxPeak Then maxPeak = peaks(bi)
                    Next

                    Dim origAmp = Math.Min(maxAmp, CSng(maxPeak * baseGainLin) * maxAmp)
                    Dim localMs = curFrac * clipDurMs
                    Dim atten As Double = 1.0
                    If fiMs > 0.5 AndAlso localMs < fiMs Then
                        atten *= FadeCurveMath.EvaluateFadeGain(localMs / fiMs, _editingAudioClip.FadeInCurve, _editingAudioClip.FadeInTension)
                    End If
                    If foMs > 0.5 AndAlso (clipDurMs - localMs) < foMs Then
                        atten *= FadeCurveMath.EvaluateFadeGain(Math.Max(0.0, (clipDurMs - localMs) / foMs), _editingAudioClip.FadeOutCurve, _editingAudioClip.FadeOutTension)
                    End If
                    If hasDuckEnv Then
                        Dim dIdx = Math.Clamp(CInt(localMs / duckAnalysis.HopMs), 0, duckAnalysis.GainReductionDb.Length - 1)
                        Dim grDb = duckAnalysis.GainReductionDb(dIdx)
                        If grDb < -0.01F Then atten *= Math.Pow(10.0, grDb / 20.0)
                    End If
                    If hasVolCurve Then
                        atten *= Math.Pow(10.0, FadeCurveMath.EvaluatePiecewiseLinear(_editingAudioClip.VolumeCurve, localMs, 0.0, -24.0, 12.0) / 20.0)
                    End If

                    Dim effAmp = Math.Min(maxAmp, CSng(origAmp * atten))
                    If atten < 0.985 AndAlso origAmp > effAmp + 0.5F Then
                        ghostPath.MoveTo(wx, midY - origAmp)
                        ghostPath.LineTo(wx, midY + origAmp)
                    End If
                    If effAmp > 0.5F Then
                        effPath.MoveTo(wx, midY - effAmp)
                        effPath.LineTo(wx, midY + effAmp)
                    End If
                    wx += colStep
                End While
                If Not ghostPath.IsEmpty Then canvas.DrawPath(ghostPath, ghostPaint)
                If Not effPath.IsEmpty Then canvas.DrawPath(effPath, effPaint)
            End Using
        End If

        ' 4. Blanked-out dark mask + subtle hatch + crisp curve line for Fade In / Fade Out
        If _audioShowFades Then
            DrawFadeCurveOverlay(canvas, w, h, rulerH, bodyH, clipDurMs, vr.VisStart, vr.VisibleFrac, scale)
        End If

        ' 5. Top-down soft amber/coral Sidechain Ducking Gain Reduction Curve overlay
        If _audioShowDuck AndAlso hasDuckEnv Then
            Using duckFill As New SKPaint With {.Color = New SKColor(&HE0, &H8A, &H3C, 78), .Style = SKPaintStyle.Fill},
                  duckStroke As New SKPaint With {.Color = New SKColor(&HF2, &HA6, &H5A), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.6F * scale, .IsAntialias = True}
                Using dPath As New SKPath()
                    dPath.MoveTo(0, bodyTop)
                    Dim stepPx = Math.Max(2.0F, 2.5F * scale)
                    Dim x = 0.0F
                    While x <= w + stepPx
                        Dim f = Math.Clamp(vr.VisStart + (Math.Min(x, w) / w) * vr.VisibleFrac, 0.0, 1.0)
                        Dim ms = f * clipDurMs
                        Dim idx = Math.Clamp(CInt(ms / duckAnalysis.HopMs), 0, duckAnalysis.GainReductionDb.Length - 1)
                        Dim grDb = duckAnalysis.GainReductionDb(idx) ' negative dB
                        Dim depthNorm = Math.Clamp(-grDb / 24.0, 0.0, 1.0)
                        Dim dy = bodyTop + CSng(depthNorm * bodyH * 0.72F)
                        dPath.LineTo(Math.Min(x, w), dy)
                        x += stepPx
                    End While
                    dPath.LineTo(w, bodyTop)
                    dPath.Close()
                    canvas.DrawPath(dPath, duckFill)
                    canvas.DrawPath(dPath, duckStroke)
                End Using
            End Using
        End If

        ' 6. Razor hover preview line
        If _audioTool = AudioEditorTool.Cut AndAlso _audioHoverRatio >= vr.VisStart AndAlso _audioHoverRatio <= vr.VisEnd Then
            Dim hx = CSng(((_audioHoverRatio - vr.VisStart) / vr.VisibleFrac) * w)
            Using cutPaint As New SKPaint With {.Color = New SKColor(&HF4, &H87, &H71, 210), .StrokeWidth = 1.4F * scale, .PathEffect = SKPathEffect.CreateDash(New Single() {5.0F * scale, 3.0F * scale}, 0.0F)}
                canvas.DrawLine(hx, rulerH, hx, h, cutPaint)
            End Using
        End If

        ' 7. Subtle blue dashed Cut/Trim edit marker if separated from unified live playhead
        Dim tps = GetTicksPerSecond()
        Dim clipStartSec = _editingAudioClip.PositionTicks / tps
        Dim playRatio = ((_playheadTicks / tps) - clipStartSec) / clipDur
        Dim hasLivePlayhead = (_playheadTicks >= 0)

        If Not hasLivePlayhead OrElse Math.Abs(_audioCursorRatio - playRatio) > 0.002 Then
            If _audioCursorRatio >= vr.VisStart AndAlso _audioCursorRatio <= vr.VisEnd Then
                Dim cx = CSng(((_audioCursorRatio - vr.VisStart) / vr.VisibleFrac) * w)
                Using editPaint As New SKPaint With {
                    .Color = New SKColor(&H4F, &H9E, &HE8, 175),
                    .StrokeWidth = 1.2F * scale,
                    .PathEffect = SKPathEffect.CreateDash(New Single() {4.0F * scale, 4.0F * scale}, 0.0F)
                }
                    canvas.DrawLine(cx, 0, cx, h, editPaint)
                End Using
            End If
        End If

        ' 8. Unified live project playhead synced with Arranger & Piano Roll
        If hasLivePlayhead AndAlso playRatio >= vr.VisStart AndAlso playRatio <= vr.VisEnd Then
            Dim px = CSng(((playRatio - vr.VisStart) / vr.VisibleFrac) * w)
            Using cursorPaint As New SKPaint With {.Color = SKColors.White, .StrokeWidth = 1.8F * scale}
                canvas.DrawLine(px, 0, px, h, cursorPaint)
            End Using
        End If
    End Sub

    Private Sub DrawFadeCurveOverlay(canvas As SKCanvas, w As Single, h As Single, rulerH As Single, bodyH As Single, clipDurMs As Double, visStart As Double, visibleFrac As Double, scale As Single)
        EnsureHatchShaders(scale)
        Dim hp = GetFadeHandlePositions(w, h, rulerH, visStart, visibleFrac)
        Using maskPaint As New SKPaint With {.Color = New SKColor(&H0F, &H0F, &H12, 168), .Style = SKPaintStyle.Fill},
              hatchInPaint As New SKPaint With {.Shader = _fadeInHatchShader, .Style = SKPaintStyle.Fill},
              hatchOutPaint As New SKPaint With {.Shader = _fadeOutHatchShader, .Style = SKPaintStyle.Fill},
              curvePaint As New SKPaint With {.Color = New SKColor(&H80, &HC4, &HF8, 235), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.8F * scale, .IsAntialias = True},
              handleFill As New SKPaint With {.Color = New SKColor(&H1E, &H1E, &H22), .Style = SKPaintStyle.Fill, .IsAntialias = True},
              handleStroke As New SKPaint With {.Color = New SKColor(&H80, &HC4, &HF8), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.6F * scale, .IsAntialias = True}

            ' Fade In shaded/blanked region above curve (O(1) tiled hatch shader — zero ClipPath loop!)
            If _editingAudioClip.FadeInMs > 1.0 Then
                Dim fiFrac = Math.Clamp(_editingAudioClip.FadeInMs / clipDurMs, 0.0, 1.0)
                Dim startX = CSng(((0.0 - visStart) / visibleFrac) * w)
                Dim endX = CSng(((fiFrac - visStart) / visibleFrac) * w)
                If endX > 0 AndAlso startX < w Then
                    Using maskPath As New SKPath(), linePath As New SKPath()
                        maskPath.MoveTo(startX, rulerH)
                        Dim segs = 36
                        For s = 0 To segs
                            Dim t = s / CDbl(segs)
                            Dim g = FadeCurveMath.EvaluateFadeGain(t, _editingAudioClip.FadeInCurve, _editingAudioClip.FadeInTension)
                            Dim sx = startX + CSng(t * (endX - startX))
                            Dim sy = rulerH + CSng((1.0 - g) * bodyH)
                            maskPath.LineTo(sx, sy)
                            If s = 0 Then linePath.MoveTo(sx, sy) Else linePath.LineTo(sx, sy)
                        Next
                        maskPath.LineTo(endX, rulerH)
                        maskPath.Close()
                        canvas.DrawPath(maskPath, maskPaint)
                        canvas.DrawPath(maskPath, hatchInPaint)
                        canvas.DrawPath(linePath, curvePaint)
                    End Using

                    If _editingAudioClip.FadeInMs >= 15.0 Then
                        canvas.DrawCircle(hp.InMidX, hp.InMidY, 4.5F * scale, handleFill)
                        canvas.DrawCircle(hp.InMidX, hp.InMidY, 4.5F * scale, handleStroke)
                    End If
                End If
            End If

            ' Fade Out shaded/blanked region above curve (O(1) tiled hatch shader — zero ClipPath loop!)
            If _editingAudioClip.FadeOutMs > 1.0 Then
                Dim foFrac = Math.Clamp(_editingAudioClip.FadeOutMs / clipDurMs, 0.0, 1.0)
                Dim startX = CSng((((1.0 - foFrac) - visStart) / visibleFrac) * w)
                Dim endX = CSng(((1.0 - visStart) / visibleFrac) * w)
                If endX > 0 AndAlso startX < w Then
                    Using maskPath As New SKPath(), linePath As New SKPath()
                        maskPath.MoveTo(startX, rulerH)
                        Dim segs = 36
                        For s = 0 To segs
                            Dim t = s / CDbl(segs)
                            Dim g = FadeCurveMath.EvaluateFadeGain(1.0 - t, _editingAudioClip.FadeOutCurve, _editingAudioClip.FadeOutTension)
                            Dim sx = startX + CSng(t * (endX - startX))
                            Dim sy = rulerH + CSng((1.0 - g) * bodyH)
                            maskPath.LineTo(sx, sy)
                            If s = 0 Then linePath.MoveTo(sx, sy) Else linePath.LineTo(sx, sy)
                        Next
                        maskPath.LineTo(endX, rulerH)
                        maskPath.Close()
                        canvas.DrawPath(maskPath, maskPaint)
                        canvas.DrawPath(maskPath, hatchOutPaint)
                        canvas.DrawPath(linePath, curvePaint)
                    End Using

                    If _editingAudioClip.FadeOutMs >= 15.0 Then
                        canvas.DrawCircle(hp.OutMidX, hp.OutMidY, 4.5F * scale, handleFill)
                        canvas.DrawCircle(hp.OutMidX, hp.OutMidY, 4.5F * scale, handleStroke)
                    End If
                End If
            End If

            ' Corner drag handles (always grabbable near top corners, especially when Fade tool is active!)
            Dim r = If(_audioTool = AudioEditorTool.Fade, 6.0F * scale, 4.8F * scale)
            Dim inCornerX = Math.Clamp(hp.InEndX, 6.0F * scale, w - 6.0F * scale)
            Dim outCornerX = Math.Clamp(hp.OutStartX, 6.0F * scale, w - 6.0F * scale)
            If hp.InEndX >= -10 AndAlso hp.InEndX <= w + 10 Then
                canvas.DrawCircle(inCornerX, rulerH + 2 * scale, r, handleFill)
                canvas.DrawCircle(inCornerX, rulerH + 2 * scale, r, handleStroke)
            End If
            If hp.OutStartX >= -10 AndAlso hp.OutStartX <= w + 10 Then
                canvas.DrawCircle(outCornerX, rulerH + 2 * scale, r, handleFill)
                canvas.DrawCircle(outCornerX, rulerH + 2 * scale, r, handleStroke)
            End If
        End Using
    End Sub

    ' ═══ Bottom VOL / DUCK / PAN Automation Lane Canvas ════════════
    Private Sub OnPaintAudioLane(sender As Object, e As SKPaintSurfaceEventArgs)
        Dim canvas = e.Surface.Canvas
        Dim w = CSng(e.Info.Width)
        Dim h = CSng(e.Info.Height)
        Dim scale = GetDpiScale()
        canvas.Clear(New SKColor(&H1B, &H1B, &H1D))
        If _editingAudioClip Is Nothing Then Return

        Dim clipDurMs = Math.Max(10.0, _editingAudioClip.DurationSeconds * 1000.0)
        Dim vr = GetAudioVisibleRange()

        Using gridPaint As New SKPaint With {.Color = New SKColor(&H2C, &H2C, &H30), .StrokeWidth = 1.0F},
              txt As New SKPaint With {.Color = New SKColor(&H80, &H85, &H90), .TextSize = 9.5F * scale, .IsAntialias = True, .Typeface = _cjkTypeface}

            Select Case _audioActiveLane
                Case "duck"
                    ' 0 dB (top) .. -24 dB (bottom)
                    canvas.DrawLine(0, h * 0.5F, w, h * 0.5F, gridPaint)
                    canvas.DrawText("0 dB", 4 * scale, 12 * scale, txt)
                    canvas.DrawText("-12 dB", 4 * scale, h * 0.5F - 2 * scale, txt)
                    canvas.DrawText("-24 dB", 4 * scale, h - 4 * scale, txt)

                    Dim dk = If(_editingAudioClip.Ducking, New SidechainDuckSettings())
                    Dim depthY = CSng(Math.Clamp(-dk.DepthDb / 24.0, 0.0, 1.0)) * h
                    Using depthPaint As New SKPaint With {.Color = New SKColor(&HD9, &H9B, &H52, 110), .StrokeWidth = 1.0F, .PathEffect = SKPathEffect.CreateDash(New Single() {4 * scale, 4 * scale}, 0)}
                        canvas.DrawLine(0, depthY, w, depthY, depthPaint)
                    End Using

                    Dim analysis As SidechainDuckingService.ClipDuckAnalysis = Nothing
                    If _duckAnalysisCache.TryGetValue(_editingAudioClip.Id, analysis) AndAlso analysis IsNot Nothing AndAlso analysis.GainReductionDb.Length > 0 Then
                        Using fillP As New SKPaint With {.Color = New SKColor(&HE0, &H8A, &H3C, 72), .Style = SKPaintStyle.Fill},
                              strokeP As New SKPaint With {.Color = New SKColor(&HF2, &HA6, &H5A), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.8F * scale, .IsAntialias = True}
                            Using p As New SKPath()
                                p.MoveTo(0, 0)
                                Dim stepPx = Math.Max(2.0F, 2.5F * scale)
                                Dim x = 0.0F
                                While x <= w + stepPx
                                    Dim f = Math.Clamp(vr.VisStart + (Math.Min(x, w) / w) * vr.VisibleFrac, 0.0, 1.0)
                                    Dim idx = Math.Clamp(CInt((f * clipDurMs) / analysis.HopMs), 0, analysis.GainReductionDb.Length - 1)
                                    Dim dy = CSng(Math.Clamp(-analysis.GainReductionDb(idx) / 24.0, 0.0, 1.0)) * h
                                    p.LineTo(Math.Min(x, w), dy)
                                    x += stepPx
                                End While
                                p.LineTo(w, 0)
                                p.Close()
                                canvas.DrawPath(p, fillP)
                                canvas.DrawPath(p, strokeP)
                            End Using
                        End Using

                        If _audioLaneHoverFrac >= 0 Then
                            Dim hIdx = Math.Clamp(CInt((_audioLaneHoverFrac * clipDurMs) / analysis.HopMs), 0, analysis.GainReductionDb.Length - 1)
                            txt.Color = New SKColor(&HF2, &HA6, &H5A)
                            canvas.DrawText($"GR: {analysis.GainReductionDb(hIdx):0.0} dB", w - 82 * scale, 13 * scale, txt)
                        End If
                    Else
                        canvas.DrawText("Enable Ducking & render vocals to view gain reduction curve", w * 0.25F, h * 0.55F, txt)
                    End If

                Case "pan"
                    Dim midY = h * 0.5F
                    canvas.DrawLine(0, midY, w, midY, gridPaint)
                    canvas.DrawText("L", 4 * scale, 12 * scale, txt)
                    canvas.DrawText("C", 4 * scale, midY - 2 * scale, txt)
                    canvas.DrawText("R", 4 * scale, h - 4 * scale, txt)
                    DrawClipAutomationCurve(canvas, _editingAudioClip.PanCurve, -1.0, 1.0, _editingAudioClip.Pan, New SKColor(&H4E, &HC9, &HB0), w, h, clipDurMs, vr.VisStart, vr.VisibleFrac, scale)

                Case Else ' "vol"
                    Dim zeroY = CSng((1.0 - (24.0 / 36.0)) * h)
                    canvas.DrawLine(0, zeroY, w, zeroY, gridPaint)
                    canvas.DrawText("+12 dB", 4 * scale, 12 * scale, txt)
                    canvas.DrawText("0 dB", 4 * scale, zeroY - 2 * scale, txt)
                    canvas.DrawText("-24 dB", 4 * scale, h - 4 * scale, txt)
                    DrawClipAutomationCurve(canvas, _editingAudioClip.VolumeCurve, -24.0, 12.0, 0.0, New SKColor(&H4F, &H9E, &HE8), w, h, clipDurMs, vr.VisStart, vr.VisibleFrac, scale)
            End Select
        End Using
    End Sub

    Private Sub DrawClipAutomationCurve(canvas As SKCanvas, points As List(Of CurvePoint), minV As Double, maxV As Double, defV As Double, color As SKColor, w As Single, h As Single, clipDurMs As Double, visStart As Double, visibleFrac As Double, scale As Single)
        Using strokeP As New SKPaint With {.Color = color, .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.8F * scale, .IsAntialias = True},
              dotFill As New SKPaint With {.Color = New SKColor(&H1B, &H1B, &H1D), .Style = SKPaintStyle.Fill, .IsAntialias = True}
            Using p As New SKPath()
                Dim steps = 80
                For s = 0 To steps
                    Dim f = vrToFrac(s / CDbl(steps), visStart, visibleFrac)
                    Dim v = FadeCurveMath.EvaluatePiecewiseLinear(points, f * clipDurMs, defV, minV, maxV)
                    Dim x = CSng((s / CDbl(steps)) * w)
                    Dim y = CSng((1.0 - ((v - minV) / (maxV - minV))) * h)
                    If s = 0 Then p.MoveTo(x, y) Else p.LineTo(x, y)
                Next
                canvas.DrawPath(p, strokeP)
            End Using

            If points IsNot Nothing Then
                For Each pt In points
                    Dim frac = pt.Tick / clipDurMs
                    If frac < visStart - 0.01 OrElse frac > visStart + visibleFrac + 0.01 Then Continue For
                    Dim x = CSng(((frac - visStart) / visibleFrac) * w)
                    Dim y = CSng((1.0 - ((Math.Clamp(pt.Value, minV, maxV) - minV) / (maxV - minV))) * h)
                    canvas.DrawCircle(x, y, 4.0F * scale, dotFill)
                    canvas.DrawCircle(x, y, 4.0F * scale, strokeP)
                Next
            End If
        End Using
    End Sub

    Private Shared Function vrToFrac(norm As Double, visStart As Double, visibleFrac As Double) As Double
        Return Math.Clamp(visStart + norm * visibleFrac, 0.0, 1.0)
    End Function
End Class
