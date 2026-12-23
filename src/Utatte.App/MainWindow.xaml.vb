Imports System.Diagnostics
Imports System.IO
Imports System.Windows.Controls.Primitives
Imports System.Windows.Threading
Imports Microsoft.Win32
Imports SkiaSharp
Imports SkiaSharp.Views.Desktop
Imports Utatte.Audio.Importers
Imports Utatte.Audio.Mixing
Imports Utatte.Audio.Playback
Imports Utatte.Bridges.OpenUtau
Imports Utatte.Core.Arranger
Imports Utatte.Core.Codecs
Imports Utatte.Core.Config
Imports Utatte.Core.Expressions
Imports Utatte.Core.History
Imports Utatte.Core.Interfaces
Imports Utatte.Core.Library
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Mixing
Imports Utatte.Core.Models
Imports Utatte.Core.Pitch
Imports Utatte.Core.Voicebanks
Imports Utatte.Engines.Classic.Engines
Imports Utatte.Engines.Classic.Plugins
Imports Utatte.Phonemizers.BuiltIn

Class MainWindow
    Private Enum DragMode
        None
        MoveNote
        ResizeRight
        MovePitchPoint
        MoveSyllableSpan
        ResizeSyllableRight
        DrawExpression
        MarqueeSelect
    End Enum

    Private Enum BrowserCategory
        Singers
        Resamplers
        Wavtools
        Plugins
        Files
    End Enum

    Public NotInheritable Class BrowserItemVm
        Public Property Title As String = String.Empty
        Public Property Subtitle As String = String.Empty
        Public Property Badge As String = String.Empty
        Public Property IsActive As Boolean
        Public ReadOnly Property ActiveDotVisibility As Visibility
            Get
                Return If(IsActive, Visibility.Visible, Visibility.Collapsed)
            End Get
        End Property
        Public Property Payload As Object
    End Class

    Private _project As UtatteProject = UtatteProject.CreateDefault()
    Private _activeTrack As UtatteTrack
    Private _activeGroup As NoteGroup
    Private ReadOnly _selectedNotes As New HashSet(Of UtatteNote)()
    Private _primaryNote As UtatteNote
    Private ReadOnly _undoRedo As New UndoRedoStack(80)
    Private _inspectorSnapshotPushed As Boolean
    Private ReadOnly _waveformCache As New Dictionary(Of String, Single())(StringComparer.OrdinalIgnoreCase)

    Private Shared ReadOnly TrackPalette As String() = {
        "#E0528A", "#3794FF", "#4EC9B0", "#CE9178",
        "#C586C0", "#DCDCAA", "#F48771", "#89D185"
    }

    Private ReadOnly _settings As UtatteSettings = UtatteSettings.Load()
    Private ReadOnly _library As UtatteLibraryManager
    Private _singers As New List(Of VoicebankInfo)()
    Private _resamplers As New List(Of ManagedToolEntry)()
    Private _wavtools As New List(Of ManagedToolEntry)()
    Private _discoveredPlugins As New List(Of LegacyPluginDescriptor)()

    Private _activeVoicebank As VoicebankInfo
    Private _activePhonemizer As IPhonemizer = PhonemizerRegistry.GetById("raw")
    Private ReadOnly _audio As New AudioPlaybackService()
    Private ReadOnly _classicEngine As New ClassicResamplerEngine()
    Private ReadOnly _worldlineEngine As New WorldlineEngine()

    Private Function GetActiveRenderEngine() As IRenderEngine
        Return If(_project.UseWorldlineR, DirectCast(_worldlineEngine, IRenderEngine), _classicEngine)
    End Function

    Private _browserCategory As BrowserCategory = BrowserCategory.Singers
    Private _browserFilter As String = "All"
    Private _browserVisible As Boolean = True
    Private _isDarkTheme As Boolean = True
    Private _showLyricLanes As Boolean = True
    Private _showPitchOverlay As Boolean = True
    Private _showEnvelopeStrip As Boolean = False
    Private _showExpressionLane As Boolean = False
    Private _showArrangementView As Boolean = False
    Private _activeExpressionAbbr As String = "dyn"
    Private _snapTicks As Integer = 120

    ' Arrangement overview state
    Private Const ArrangeHeaderWidthDip As Single = 278.0F
    Private Const ArrangeRulerHeightDip As Single = 24.0F
    Private Const ArrangeTrackHeightDip As Single = 86.0F
    Private _arrangePixelsPerTick As Single = 0.095F
    Private _arrangeScrollTicks As Single = 0.0F
    Private _arrangeScrollY As Single = 0.0F
    Private _selectedPartRef As NoteGroupRef
    Private _dragPartRef As NoteGroupRef
    Private _dragAudioClip As AudioClip
    Private _dragPartOrigPos As Long
    Private _dragPartOrigDur As Long
    Private _dragAudioOrigDurSec As Double
    Private _dragPartResize As Boolean = False
    Private _dragPartStartX As Single
    Private _marqueeStartPx As SKPoint
    Private _marqueeEndPx As SKPoint
    Private _suppressInspectorEvents As Boolean

    ' Piano roll viewport (logical DIPs, scaled dynamically by Windows DPI)
    Private Const KeyColumnWidthDip As Single = 68.0F
    Private Const WordLaneHeightDip As Single = 32.0F
    Private Const SyllableLaneHeightDip As Single = 32.0F
    Private Const EnvelopeStripHeightDip As Single = 54.0F
    Private _rowHeight As Single = 32.0F
    Private _pixelsPerTick As Single = 0.22F
    Private _scrollTicks As Single = 0.0F
    Private _topMidiNote As Double = 78.0
    Private Const MinMidiNote As Integer = 24
    Private Const MaxMidiNote As Integer = 108
    Private _cjkTypefaceCache As SKTypeface
    Private ReadOnly Property _cjkTypeface As SKTypeface
        Get
            If _cjkTypefaceCache Is Nothing Then _cjkTypefaceCache = ResolveCjkTypeface()
            Return _cjkTypefaceCache
        End Get
    End Property

    Private Shared Function ResolveCjkTypeface() As SKTypeface
        Dim candidates As String() = {"Yu Gothic UI", "Meiryo UI", "Meiryo", "MS Gothic", "Noto Sans CJK JP", "Segoe UI"}
        For Each family In candidates
            Dim tf = SKTypeface.FromFamilyName(family)
            If tf IsNot Nothing AndAlso tf.ContainsGlyph(AscW("あ"c)) Then
                Return tf
            End If
        Next
        Dim matched = SKFontManager.Default.MatchCharacter("あ"c)
        Return If(matched, SKTypeface.Default)
    End Function

    Private Function GetDpiScale() As Single
        Try
            Dim dpi = VisualTreeHelper.GetDpi(PianoRollCanvas)
            Return Math.Max(1.0F, CSng(dpi.DpiScaleY))
        Catch
            Return 1.0F
        End Try
    End Function

    Private ReadOnly Property KeyColumnWidth As Single
        Get
            Return KeyColumnWidthDip * GetDpiScale()
        End Get
    End Property

    Private ReadOnly Property WordLaneHeight As Single
        Get
            Return WordLaneHeightDip * GetDpiScale()
        End Get
    End Property

    Private ReadOnly Property SyllableLaneHeight As Single
        Get
            Return SyllableLaneHeightDip * GetDpiScale()
        End Get
    End Property

    Private ReadOnly Property EnvelopeStripHeight As Single
        Get
            Return EnvelopeStripHeightDip * GetDpiScale()
        End Get
    End Property

    ' Drag state
    Private _dragMode As DragMode = DragMode.None
    Private _dragStartPx As SKPoint
    Private _dragNote As UtatteNote
    Private _dragSpan As LyricSpan
    Private _dragSpanOrigStart As Long
    Private _dragSpanOrigDur As Long
    Private _dragSpanLinkedNotes As New List(Of (Note As UtatteNote, OrigPos As Long, OrigDur As Long))()
    Private _dragNoteLinkedSpans As New List(Of (Span As LyricSpan, OrigStart As Long, OrigDur As Long, SingleNote As Boolean))()
    Private _dragOrigPositions As New Dictionary(Of UtatteNote, (Pos As Long, Pitch As Integer))()
    Private _dragOrigDuration As Long
    Private _dragPitchPointIdx As Integer = -1
    Private _dragPitchPoints As List(Of PitchPoint)
    Private _editingNote As UtatteNote
    Private _editingSpan As LyricSpan

    ' Playhead & replay safety
    Private ReadOnly _playheadTimer As New DispatcherTimer() With {.Interval = TimeSpan.FromMilliseconds(50)}
    Private _playheadTicks As Double = -1
    Private _isRendering As Boolean
    Private _lastPreviewWav As String = String.Empty

    Public Sub New()
        InitializeComponent()

        _library = New UtatteLibraryManager(_settings.SingersLibraryDirectory)
        _isDarkTheme = _settings.IsDarkTheme
        _snapTicks = Math.Max(1, _settings.SnapTicks)
        _showLyricLanes = _settings.ShowLyricLanes
        _showPitchOverlay = _settings.ShowPitchOverlay
        _showEnvelopeStrip = _settings.ShowEnvelopeStrip
        _showExpressionLane = _settings.ShowExpressionLane
        _showArrangerLane = _settings.ShowArrangerLane
        _showMixerConsole = _settings.ShowMixerConsole
        _browserVisible = False
        If BrowserColumn IsNot Nothing Then BrowserColumn.Width = New GridLength(0)
        If BrowserPanel IsNot Nothing Then BrowserPanel.Visibility = Visibility.Collapsed
        _project.DefaultResamplerPath = _settings.ResamplerPath
        _project.ExternalWavtoolPath = _settings.ExternalWavtoolPath
        _project.UseBuiltInWavtool = _settings.UseBuiltInWavtool
        _project.UseWorldlineR = _settings.UseWorldlineR
        _worldlineEngine.CustomDllPath = _settings.WorldlineDllPath
        InitNoteEditorFromSettings()

        TglLyrics.IsChecked = _showLyricLanes
        MenuShowLyrics.IsChecked = _showLyricLanes
        LyricInputBar.Visibility = If(_showLyricLanes, Visibility.Visible, Visibility.Collapsed)
        TglPitch.IsChecked = _showPitchOverlay
        MenuShowPitch.IsChecked = _showPitchOverlay
        TglEnv.IsChecked = _showEnvelopeStrip
        MenuShowEnv.IsChecked = _showEnvelopeStrip
        MenuUseBuiltInWavtool.IsChecked = _settings.UseBuiltInWavtool
        If TglArrangerIcon IsNot Nothing Then TglArrangerIcon.IsChecked = _showArrangerLane
        If TxtTimebaseVal IsNot Nothing Then TxtTimebaseVal.Text = _settings.TimebaseMode
        If TxtSnapModeVal IsNot Nothing Then TxtSnapModeVal.Text = _settings.SnapMode
        If ExprSelectorPanel IsNot Nothing Then ExprSelectorPanel.Visibility = If(_showExpressionLane, Visibility.Visible, Visibility.Collapsed)
        For ci = 0 To CmbSnap.Items.Count - 1
            Dim item = TryCast(CmbSnap.Items(ci), ComboBoxItem)
            Dim tagVal As Integer
            If item IsNot Nothing AndAlso Integer.TryParse(item.Tag?.ToString(), tagVal) AndAlso tagVal = _snapTicks Then
                CmbSnap.SelectedIndex = ci
                If TxtQuantizeVal IsNot Nothing Then TxtQuantizeVal.Text = If(item.Content?.ToString(), "1/16")
                Exit For
            End If
        Next

        For Each p In PhonemizerRegistry.All
            CmbPhonemizer.Items.Add(p.DisplayName)
        Next
        CmbPhonemizer.SelectedIndex = 0

        For Each abbr In ExpressionCurveService.SupportedAbbreviations
            CmbExpression.Items.Add(ExpressionCurveService.GetDisplayName(abbr))
        Next
        CmbExpression.SelectedIndex = 0

        BuildTrackColorSwatches()
        SelectActiveTrack(_project.Tracks.FirstOrDefault())

        TxtTempo.Text = _project.Tempo.ToString("0.00")
        CmbPitchMode.SelectedIndex = If(_activeGroup?.PitchMode = PitchMode.Mode1, 1, 0)
        ApplyTheme(_isDarkTheme)

        RebuildFilterChips()
        SetBrowserVisible(_browserVisible)
        SetArrangementViewVisible(_settings.StartInTracksView)
        UpdateBottomPaneLayout()
        UpdateHorizontalScrollRanges()
        TxtLibrarySummary.Text = "Loading library…"

        ' Defer recursive folder scans, OTO parsing, and OpenUtau.Core reflection until after first paint!
        Dim startupSw = Stopwatch.StartNew()
        AddHandler ContentRendered, Sub(s, ev)
                                        Dim firstPaintMs = startupSw.ElapsedMilliseconds
                                        Debug.WriteLine($"[Startup] First paint: {firstPaintMs} ms")
                                        StartAsyncLibraryScanOnLaunch(startupSw)
                                    End Sub

        AddHandler _playheadTimer.Tick, AddressOf OnPlayheadTick
        AddHandler _audio.PlaybackStopped, Sub(s, e)
                                               Dispatcher.BeginInvoke(Sub()
                                                                          _playheadTimer.Stop()
                                                                          _playheadTicks = -1
                                                                          TxtPositionReadout.Text = "1 | 1 | 000"
                                                                          TxtTimeReadout.Text = "0:00.000"
                                                                          TxtAudioStatus.Text = "44.1 kHz"
                                                                          PianoRollCanvas.InvalidateVisual()
                                                                      End Sub)
                                           End Sub
    End Sub

    ' ═══ Managed Library Auto-Scan & Import ════════════════════════
    Private _startupScanDone As Boolean = False

    Private Async Sub StartAsyncLibraryScanOnLaunch(startupSw As Stopwatch)
        If _startupScanDone Then Return
        _startupScanDone = True

        Dim libRef = _library
        Dim extraPluginsDir = _settings.PluginsDirectory
        Dim scanned = Await Task.Run(Function()
                                         Dim singers = libRef.ScanSingers(metadataOnly:=True)
                                         Dim resamplers = libRef.ScanResamplers()
                                         Dim wavtools = libRef.ScanWavtools()
                                         Dim pluginList As New List(Of LegacyPluginDescriptor)()
                                         pluginList.AddRange(LegacyPluginBridge.DiscoverPlugins(libRef.PluginsDirectory))
                                         If Not String.IsNullOrWhiteSpace(extraPluginsDir) AndAlso
                                            Not String.Equals(Path.GetFullPath(extraPluginsDir), Path.GetFullPath(libRef.PluginsDirectory), StringComparison.OrdinalIgnoreCase) Then
                                             pluginList.AddRange(LegacyPluginBridge.DiscoverPlugins(extraPluginsDir))
                                         End If
                                         Dim plugins = pluginList.OrderBy(Function(p) p.Name, StringComparer.OrdinalIgnoreCase).ToList()
                                         Return (Singers:=singers, Resamplers:=resamplers, Wavtools:=wavtools, Plugins:=plugins)
                                     End Function)

        _singers = scanned.Singers
        _resamplers = scanned.Resamplers
        _wavtools = scanned.Wavtools
        _discoveredPlugins = scanned.Plugins

        If String.IsNullOrWhiteSpace(_project.DefaultResamplerPath) AndAlso _resamplers.Count > 0 Then
            _project.DefaultResamplerPath = _resamplers(0).FilePath
            _settings.ResamplerPath = _resamplers(0).FilePath
            _settings.Save()
        End If

        TxtLibrarySummary.Text = $"Library: {_singers.Count} singer(s) · {_resamplers.Count} resampler(s) · {_discoveredPlugins.Count} plugin(s)"
        If _singers.Count > 0 Then
            Dim last = _singers.FirstOrDefault(Function(s) String.Equals(s.RootPath, _settings.LastSelectedVoicebankPath, StringComparison.OrdinalIgnoreCase))
            Dim target = If(last, _singers(0))
            _activeVoicebank = target
            If _activeTrack IsNot Nothing Then _activeTrack.VoicebankId = target.Id
            RebuildTrackListUi()
            UpdateActiveEngineSummary()
            RefreshBrowserList()
            If _showArrangementView Then RefreshArrangerHeaderComboOverlay()

            ' Load OTO entries ONLY for the active singer in the background (matching OpenUtau!)
            Await Task.Run(Sub() VoicebankLoader.EnsureOtoLoaded(target))
            ActivateSinger(target, saveSetting:=False)
            Debug.WriteLine($"[Startup] Ready (with active singer OTO loaded): {startupSw.ElapsedMilliseconds} ms")
        Else
            UpdateActiveEngineSummary()
            RefreshBrowserList()
            Debug.WriteLine($"[Startup] Ready (no singers): {startupSw.ElapsedMilliseconds} ms")
        End If
    End Sub

    Private Sub RescanAllLibraries(Optional selectLastUsed As Boolean = False)
        _singers = _library.ScanSingers(metadataOnly:=True)
        _resamplers = _library.ScanResamplers()
        _wavtools = _library.ScanWavtools()

        ' Merge plugins from both managed Library/Plugins and optional external folder
        Dim pluginList As New List(Of LegacyPluginDescriptor)()
        pluginList.AddRange(LegacyPluginBridge.DiscoverPlugins(_library.PluginsDirectory))
        If Not String.IsNullOrWhiteSpace(_settings.PluginsDirectory) AndAlso
           Not String.Equals(Path.GetFullPath(_settings.PluginsDirectory), Path.GetFullPath(_library.PluginsDirectory), StringComparison.OrdinalIgnoreCase) Then
            pluginList.AddRange(LegacyPluginBridge.DiscoverPlugins(_settings.PluginsDirectory))
        End If
        _discoveredPlugins = pluginList.OrderBy(Function(p) p.Name, StringComparer.OrdinalIgnoreCase).ToList()

        ' Auto-select last used singer (or first available) on launch
        If selectLastUsed AndAlso _singers.Count > 0 Then
            Dim last = _singers.FirstOrDefault(Function(s) String.Equals(s.RootPath, _settings.LastSelectedVoicebankPath, StringComparison.OrdinalIgnoreCase))
            ActivateSinger(If(last, _singers(0)), saveSetting:=False)
        ElseIf _activeVoicebank IsNot Nothing Then
            Dim refreshed = _singers.FirstOrDefault(Function(s) String.Equals(s.RootPath, _activeVoicebank.RootPath, StringComparison.OrdinalIgnoreCase))
            If refreshed IsNot Nothing Then
                VoicebankLoader.EnsureOtoLoaded(refreshed)
                _activeVoicebank = refreshed
            End If
        End If

        ' Auto-pick first resampler inside Library/Resamplers if none set
        If String.IsNullOrWhiteSpace(_project.DefaultResamplerPath) AndAlso _resamplers.Count > 0 Then
            _project.DefaultResamplerPath = _resamplers(0).FilePath
            _settings.ResamplerPath = _resamplers(0).FilePath
            _settings.Save()
        End If

        TxtLibrarySummary.Text = $"Library: {_singers.Count} singer(s) · {_resamplers.Count} resampler(s) · {_discoveredPlugins.Count} plugin(s)"
        UpdateActiveEngineSummary()
        RefreshBrowserList()
    End Sub

    ' ═══ Multi-Track Management & Per-Track Color Picker ═══════════
    Private Sub SelectActiveTrack(track As UtatteTrack)
        _activeTrack = track
        _activeGroup = Nothing
        _selectedNotes.Clear()
        _primaryNote = Nothing

        If track IsNot Nothing Then
            Dim groupRef = track.GroupRefs.FirstOrDefault()
            If groupRef IsNot Nothing Then
                _activeGroup = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = groupRef.GroupId)
            End If

            ' Never auto-create an empty part when selecting a track or clicking its header!
            If _activeGroup IsNot Nothing Then
                LyricLaneService.SyncLanesFromExistingNotes(_activeGroup)
                TxtQuickLyrics.Text = _activeGroup.RawLyricsText
                If _activeGroup.Notes.Count > 0 Then SelectSingleNote(_activeGroup.Notes(0))
                CmbPitchMode.SelectedIndex = If(_activeGroup.PitchMode = PitchMode.Mode1, 1, 0)
            Else
                TxtQuickLyrics.Text = String.Empty
            End If

            Dim pIdx = PhonemizerRegistry.All.ToList().FindIndex(Function(p) String.Equals(p.Id, track.PhonemizerId, StringComparison.OrdinalIgnoreCase))
            If pIdx >= 0 Then
                CmbPhonemizer.SelectedIndex = pIdx
                _activePhonemizer = PhonemizerRegistry.All(pIdx)
            End If
            ChkFreezePhonemes.IsChecked = track.FreezePhonemes

            ' Switch active voicebank display if the track points to one
            If Not String.IsNullOrEmpty(track.VoicebankId) Then
                Dim matchVb = _singers.FirstOrDefault(Function(s) String.Equals(s.Id, track.VoicebankId, StringComparison.OrdinalIgnoreCase))
                If matchVb IsNot Nothing Then _activeVoicebank = matchVb
            End If
        End If

        RebuildTrackListUi()
        UpdateActiveEngineSummary()
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub BuildTrackColorSwatches()
        TrackColorSwatches.Children.Clear()
        For Each colorHex In TrackPalette
            Dim capturedHex = colorHex
            Dim brush = New SolidColorBrush(CType(ColorConverter.ConvertFromString(colorHex), Color))
            Dim swatch As New Button With {
                .Width = 18,
                .Height = 16,
                .Margin = New Thickness(0, 0, 3, 3),
                .Padding = New Thickness(0),
                .Background = brush,
                .ToolTip = $"Set track note color ({colorHex})"
            }
            AddHandler swatch.Click, Sub(s, ev)
                                         If _activeTrack Is Nothing Then Return
                                         _activeTrack.ColorHex = capturedHex
                                         RebuildTrackListUi()
                                         PianoRollCanvas.InvalidateVisual()
                                     End Sub
            TrackColorSwatches.Children.Add(swatch)
        Next
    End Sub

    Private Sub RebuildTrackListUi()
        TrackListPanel.Children.Clear()
        For i = 0 To _project.Tracks.Count - 1
            Dim tr = _project.Tracks(i)
            Dim isSelected = (tr Is _activeTrack)
            Dim isAudio = (tr.AudioClips.Count > 0 AndAlso _project.NoteGroups.FirstOrDefault(Function(g) tr.GroupRefs.Any(Function(r) r.GroupId = g.Id))?.Notes.Count = 0)
            Dim accentColor As Color = Color.FromRgb(&HE0, &H52, &H8A)
            Try
                accentColor = CType(ColorConverter.ConvertFromString(tr.ColorHex), Color)
            Catch
            End Try

            Dim card As New Border With {
                .Background = New SolidColorBrush(If(isSelected, Color.FromRgb(&H37, &H37, &H3D), Color.FromRgb(&H2B, &H2B, &H2F))),
                .CornerRadius = New CornerRadius(2),
                .Margin = New Thickness(0, 0, 0, 5),
                .Cursor = Cursors.Hand
            }
            Dim trackDock As New DockPanel()
            Dim stripe As New Border With {.Width = 4, .Background = New SolidColorBrush(accentColor)}
            DockPanel.SetDock(stripe, Dock.Left)
            trackDock.Children.Add(stripe)

            Dim content As New StackPanel With {.Margin = New Thickness(7, 5, 6, 5)}
            Dim header As New DockPanel()

            ' Compact M / S buttons
            Dim btnPanel As New StackPanel With {.Orientation = Orientation.Horizontal}
            DockPanel.SetDock(btnPanel, Dock.Right)

            Dim muteBtn As New ToggleButton With {
                .Content = "M",
                .IsChecked = tr.IsMuted,
                .Width = 20,
                .Height = 18,
                .Padding = New Thickness(0),
                .FontSize = 9.5,
                .Margin = New Thickness(0, 0, 2, 0),
                .ToolTip = "Mute track",
                .Style = CType(FindResource("FlatToggle"), Style)
            }
            AddHandler muteBtn.Click, Sub(s, ev)
                                          tr.IsMuted = Boolean.Equals(muteBtn.IsChecked, True)
                                          ev.Handled = True
                                      End Sub

            Dim soloBtn As New ToggleButton With {
                .Content = "S",
                .IsChecked = tr.IsSolo,
                .Width = 20,
                .Height = 18,
                .Padding = New Thickness(0),
                .FontSize = 9.5,
                .ToolTip = "Solo track",
                .Style = CType(FindResource("FlatToggle"), Style)
            }
            AddHandler soloBtn.Click, Sub(s, ev)
                                          tr.IsSolo = Boolean.Equals(soloBtn.IsChecked, True)
                                          ev.Handled = True
                                      End Sub
            btnPanel.Children.Add(muteBtn)
            btnPanel.Children.Add(soloBtn)
            header.Children.Add(btnPanel)

            Dim title As New TextBlock With {
                .Text = $"{i + 1} {tr.Name}",
                .FontSize = 11.5,
                .FontWeight = If(isSelected, FontWeights.SemiBold, FontWeights.Normal),
                .Foreground = New SolidColorBrush(If(isSelected, Colors.White, Color.FromRgb(&HCC, &HCC, &HCC))),
                .TextTrimming = TextTrimming.CharacterEllipsis
            }
            header.Children.Add(title)
            content.Children.Add(header)

            Dim subtitleText As String
            If isAudio Then
                subtitleText = $"Audio · {Path.GetFileName(tr.AudioClips(0).FilePath)}"
            Else
                Dim vbMatch = _singers.FirstOrDefault(Function(s) String.Equals(s.Id, tr.VoicebankId, StringComparison.OrdinalIgnoreCase))
                subtitleText = If(vbMatch IsNot Nothing, vbMatch.Name, "No singer") & If(tr.FreezePhonemes, " [Frozen]", String.Empty)
            End If
            content.Children.Add(New TextBlock With {
                .Text = subtitleText,
                .FontSize = 9.5,
                .Foreground = New SolidColorBrush(Color.FromRgb(&H8E, &H8E, &H93)),
                .TextTrimming = TextTrimming.CharacterEllipsis,
                .Margin = New Thickness(0, 2, 0, 0)
            })

            trackDock.Children.Add(content)
            card.Child = trackDock
            AddHandler card.MouseLeftButtonDown, Sub(s, ev)
                                                     SelectActiveTrack(tr)
                                                 End Sub
            TrackListPanel.Children.Add(card)
        Next
        If _showArrangementView AndAlso Not _suppressArrangeOverlayRebuild Then
            RefreshArrangerHeaderComboOverlay()
        End If
    End Sub

    Private Sub OnAddVocalTrack(sender As Object, e As RoutedEventArgs)
        PushUndo()
        Dim color = TrackPalette(_project.Tracks.Count Mod TrackPalette.Length)
        Dim tr As New UtatteTrack With {
            .Name = $"Vocal {_project.Tracks.Count + 1}",
            .ColorHex = color,
            .VoicebankId = If(_activeVoicebank?.Id, String.Empty),
            .PhonemizerId = If(_activePhonemizer?.Id, "raw")
        }
        ' Start cleanly with an empty track — user double-clicks the lane to add a part when ready
        _project.Tracks.Add(tr)
        SelectActiveTrack(tr)
        RefreshArrangerHeaderComboOverlay()
        TxtStatus.Text = $"Added empty vocal track '{tr.Name}' — double-click the lane to add a part."
    End Sub

    Private Sub OnImportAudioTrack(sender As Object, e As RoutedEventArgs)
        Dim fd As New OpenFileDialog With {
            .Title = "Import Instrumental Audio Track",
            .Filter = "Audio Files (*.wav;*.mp3;*.aiff;*.m4a)|*.wav;*.mp3;*.aiff;*.m4a|All Files (*.*)|*.*"
        }
        If fd.ShowDialog() <> True Then Return
        AddAudioTrackFromFile(fd.FileName)
    End Sub

    Private Sub AddAudioTrackFromFile(audioPath As String)
        If Not File.Exists(audioPath) Then Return
        PushUndo()
        Dim tr As New UtatteTrack With {
            .Name = Path.GetFileNameWithoutExtension(audioPath),
            .ColorHex = "#3794FF"
        }
        ' Do NOT create an empty vocal NoteGroup/NoteGroupRef on audio tracks!
        tr.AudioClips.Add(New AudioClip With {
            .Name = tr.Name,
            .FilePath = audioPath,
            .PositionTicks = 0,
            .DurationSeconds = MidiImportService.GetAudioDurationSeconds(audioPath)
        })
        _project.Tracks.Add(tr)
        _waveformCache(audioPath) = MultiTrackMixer.ComputeWaveformPeaks(audioPath, 16384)
        RebuildTrackListUi()
        If _showMixerConsole Then RebuildMixerUi()
        If _showMixerView Then BuildOrRefreshMixerGeneralView()
        RefreshArrangerHeaderComboOverlay()
        PianoRollCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
        TxtStatus.Text = $"Imported instrumental track '{tr.Name}'."
    End Sub

    Private Sub OnDeleteActiveTrack(sender As Object, e As RoutedEventArgs)
        If _activeTrack Is Nothing OrElse _project.Tracks.Count <= 1 Then
            TxtStatus.Text = "At least one track must remain in the project."
            Return
        End If
        PushUndo()
        _project.Tracks.Remove(_activeTrack)
        SelectActiveTrack(_project.Tracks(0))
        If _showMixerConsole Then RebuildMixerUi()
        If _showMixerView Then BuildOrRefreshMixerGeneralView()
        UpdateHorizontalScrollRanges()
        RefreshArrangerHeaderComboOverlay()
        ArrangementCanvas.InvalidateVisual()
        TxtStatus.Text = "Deleted track."
    End Sub

    Private Sub OnToggleFreezePhonemes(sender As Object, e As RoutedEventArgs)
        If _activeTrack Is Nothing OrElse _activeGroup Is Nothing Then Return
        Dim shouldFreeze = Boolean.Equals(ChkFreezePhonemes.IsChecked, True)
        PushUndo()
        _activeTrack.FreezePhonemes = shouldFreeze
        If shouldFreeze Then
            PhonemizerRegistry.FreezePhonemes(_activeGroup.Notes, _activeVoicebank, _activePhonemizer)
            TxtStatus.Text = $"Froze phonemes on '{_activeTrack.Name}'."
        Else
            PhonemizerRegistry.UnfreezePhonemes(_activeGroup.Notes)
            TxtStatus.Text = $"Unfroze phonemes on '{_activeTrack.Name}'."
        End If
        RebuildTrackListUi()
    End Sub

    Private Sub OnToggleExprButton(sender As Object, e As RoutedEventArgs)
        _showExpressionLane = Boolean.Equals(TglExpr.IsChecked, True)
        If TglBarExpr IsNot Nothing Then TglBarExpr.IsChecked = _showExpressionLane
        _settings.ShowExpressionLane = _showExpressionLane
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnExpressionChanged(sender As Object, e As SelectionChangedEventArgs)
        Dim idx = CmbExpression.SelectedIndex
        If idx >= 0 AndAlso idx < ExpressionCurveService.SupportedAbbreviations.Length Then
            _activeExpressionAbbr = ExpressionCurveService.SupportedAbbreviations(idx)
            _primaryExprAbbr = _activeExpressionAbbr
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnExportUstx(sender As Object, e As RoutedEventArgs)
        Dim dlg As New SaveFileDialog With {
            .Title = "Export OpenUtau .ustx Project",
            .Filter = "OpenUtau Project (*.ustx)|*.ustx",
            .FileName = $"{_project.Title}.ustx"
        }
        If dlg.ShowDialog() <> True Then Return
        Try
            UstxCodec.Save(dlg.FileName, _project)
            TxtStatus.Text = $"Exported multi-track USTX: {Path.GetFileName(dlg.FileName)}"
        Catch ex As Exception
            MessageBox.Show($"Could not export USTX:{Environment.NewLine}{ex.Message}", "Export Error", MessageBoxButton.OK, MessageBoxImage.Warning)
        End Try
    End Sub

    Private Sub ActivateSinger(info As VoicebankInfo, Optional saveSetting As Boolean = True)
        If info Is Nothing Then Return
        VoicebankLoader.EnsureOtoLoaded(info)
        _activeVoicebank = info
        If _activeTrack IsNot Nothing Then _activeTrack.VoicebankId = info.Id
        If saveSetting Then
            _settings.LastSelectedVoicebankPath = info.RootPath
            _settings.Save()
        End If

        Dim detected = PhonemizerRegistry.AutoDetect(info)
        _activePhonemizer = detected
        If _activeTrack IsNot Nothing Then _activeTrack.PhonemizerId = detected.Id
        Dim pIdx = PhonemizerRegistry.All.ToList().FindIndex(Function(p) p.Id = detected.Id)
        If pIdx >= 0 Then CmbPhonemizer.SelectedIndex = pIdx

        RebuildTrackListUi()
        UpdateActiveEngineSummary()
        RefreshBrowserList()
        If Not _showArrangementView Then RefreshOpenUtauPhonemesAsync()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = $"Active singer: {info.Name} ({info.DetectedStyle}, {info.OtoEntries.Count} OTO entries)."
    End Sub

    Private Sub UpdateActiveEngineSummary()
        If _activeVoicebank Is Nothing Then
            TxtActiveSingerName.Text = "No singer selected"
            TxtTrackSinger.Text = "No singer loaded"
            TxtVoicebankKind.Text = "None"
        Else
            TxtActiveSingerName.Text = _activeVoicebank.Name
            TxtTrackSinger.Text = $"{_activeVoicebank.Name} ({_activeVoicebank.DetectedStyle})"
            Select Case _activeVoicebank.Kind
                Case VoicebankKind.DiffSinger : TxtVoicebankKind.Text = "DiffSinger"
                Case VoicebankKind.Enunu : TxtVoicebankKind.Text = "ENUNU"
                Case VoicebankKind.Neutrino : TxtVoicebankKind.Text = "NEUTRINO"
                Case Else : TxtVoicebankKind.Text = "Classic"
            End Select
        End If

        If _project.UseWorldlineR Then
            TxtActiveEngineLine.Text = "Engine: WORLDLINE-R"
            TxtActiveWavtoolLine.Text = "Mixer: Spectral (Continuous)"
        Else
            Dim resName = If(String.IsNullOrWhiteSpace(_project.DefaultResamplerPath), "Not set", Path.GetFileNameWithoutExtension(_project.DefaultResamplerPath))
            TxtActiveEngineLine.Text = $"Resampler: {resName}"
            Dim wtName = If(_project.UseBuiltInWavtool OrElse String.IsNullOrWhiteSpace(_project.ExternalWavtoolPath),
                            "Built-In",
                            Path.GetFileNameWithoutExtension(_project.ExternalWavtoolPath))
            TxtActiveWavtoolLine.Text = $"Mixer: {wtName}"
        End If
    End Sub

    ' ═══ Left Browser UI Logic ═════════════════════════════════════
    Private Sub OnCategoryClick(sender As Object, e As RoutedEventArgs)
        Dim btn = TryCast(sender, ToggleButton)
        If btn Is Nothing Then Return
        Dim tag = If(btn.Tag?.ToString(), "Singers")

        CatSingers.IsChecked = (tag = "Singers")
        CatResamplers.IsChecked = (tag = "Resamplers")
        CatWavtools.IsChecked = (tag = "Wavtools")
        CatPlugins.IsChecked = (tag = "Plugins")
        CatFiles.IsChecked = (tag = "Files")

        Select Case tag
            Case "Singers" : _browserCategory = BrowserCategory.Singers
            Case "Resamplers" : _browserCategory = BrowserCategory.Resamplers
            Case "Wavtools" : _browserCategory = BrowserCategory.Wavtools
            Case "Plugins" : _browserCategory = BrowserCategory.Plugins
            Case "Files" : _browserCategory = BrowserCategory.Files
        End Select

        _browserFilter = "All"
        BtnBrowserImport.Content = If(_browserCategory = BrowserCategory.Singers, "+ Import Singer...",
                                      If(_browserCategory = BrowserCategory.Resamplers, "+ Import Resampler...",
                                         If(_browserCategory = BrowserCategory.Wavtools, "+ Import Wavtool...",
                                            If(_browserCategory = BrowserCategory.Plugins, "+ Import Plugin...",
                                               "Open File..."))))
        RebuildFilterChips()
        RefreshBrowserList()
    End Sub

    Private Sub RebuildFilterChips()
        CmbBrowserFilter.Items.Clear()
        Dim options As String()
        Select Case _browserCategory
            Case BrowserCategory.Singers
                options = {"All", "Classic", "VCV", "CV", "English", "DiffSinger", "ENUNU"}
            Case BrowserCategory.Wavtools
                options = {"All", "Built-In", "External"}
            Case Else
                options = {"All"}
        End Select

        For Each opt In options
            CmbBrowserFilter.Items.Add(opt)
        Next
        Dim idx = Array.IndexOf(options, _browserFilter)
        CmbBrowserFilter.SelectedIndex = If(idx >= 0, idx, 0)
    End Sub

    Private Sub OnBrowserFilterChanged(sender As Object, e As SelectionChangedEventArgs)
        If CmbBrowserFilter.SelectedItem Is Nothing Then Return
        _browserFilter = CmbBrowserFilter.SelectedItem.ToString()
        RefreshBrowserList()
    End Sub

    Private Sub RefreshBrowserList()
        Dim query = If(TxtBrowserSearch?.Text, String.Empty).Trim().ToLowerInvariant()
        Dim items As New List(Of BrowserItemVm)()

        Select Case _browserCategory
            Case BrowserCategory.Singers
                For Each s In _singers
                    If Not MatchesSingerFilter(s, _browserFilter) Then Continue For
                    If query.Length > 0 AndAlso Not s.Name.ToLowerInvariant().Contains(query) AndAlso Not s.DetectedStyle.ToLowerInvariant().Contains(query) Then Continue For
                    Dim badge = If(s.Kind = VoicebankKind.ClassicUtau, s.DetectedStyle, s.Kind.ToString())
                    items.Add(New BrowserItemVm With {
                        .Title = s.Name,
                        .Subtitle = $"{s.OtoEntries.Count} aliases · {If(String.IsNullOrEmpty(s.Author), "Local Library", s.Author)}",
                        .Badge = badge,
                        .IsActive = (_activeVoicebank IsNot Nothing AndAlso String.Equals(_activeVoicebank.RootPath, s.RootPath, StringComparison.OrdinalIgnoreCase)),
                        .Payload = s
                    })
                Next

            Case BrowserCategory.Resamplers
                Dim wlPath = WorldlineEngine.FindWorldlineDll(_settings.WorldlineDllPath, _library.ResamplersDirectory)
                Dim wlAvailable = Not String.IsNullOrEmpty(wlPath)
                If query.Length = 0 OrElse "worldline".Contains(query) OrElse "worldline-r".Contains(query) Then
                    items.Add(New BrowserItemVm With {
                        .Title = WorldlineEngine.BuiltInDisplayName,
                        .Subtitle = If(wlAvailable, "Continuous WORLD vocoder · ready", "Place worldline.dll in Library\Resamplers"),
                        .Badge = If(wlAvailable, "DLL", "N/A"),
                        .IsActive = _project.UseWorldlineR,
                        .Payload = New ManagedToolEntry With {
                            .Name = WorldlineEngine.BuiltInDisplayName,
                            .FilePath = wlPath,
                            .Kind = "WorldlineR",
                            .IsBuiltIn = True
                        }
                    })
                End If
                For Each r In _resamplers
                    If query.Length > 0 AndAlso Not r.Name.ToLowerInvariant().Contains(query) Then Continue For
                    items.Add(New BrowserItemVm With {
                        .Title = r.Name,
                        .Subtitle = Path.GetFileName(r.FilePath),
                        .Badge = "EXE",
                        .IsActive = (Not _project.UseWorldlineR AndAlso String.Equals(_project.DefaultResamplerPath, r.FilePath, StringComparison.OrdinalIgnoreCase)),
                        .Payload = r
                    })
                Next
                If Not String.IsNullOrWhiteSpace(_project.DefaultResamplerPath) AndAlso
                   File.Exists(_project.DefaultResamplerPath) AndAlso
                   Not _resamplers.Any(Function(r) String.Equals(r.FilePath, _project.DefaultResamplerPath, StringComparison.OrdinalIgnoreCase)) Then
                    items.Add(New BrowserItemVm With {
                        .Title = Path.GetFileNameWithoutExtension(_project.DefaultResamplerPath),
                        .Subtitle = "External path",
                        .Badge = "EXE",
                        .IsActive = Not _project.UseWorldlineR,
                        .Payload = New ManagedToolEntry With {.Name = Path.GetFileNameWithoutExtension(_project.DefaultResamplerPath), .FilePath = _project.DefaultResamplerPath, .Kind = "Resampler"}
                    })
                End If

            Case BrowserCategory.Wavtools
                For Each w In _wavtools
                    If _browserFilter <> "All" AndAlso w.Kind <> _browserFilter Then Continue For
                    If query.Length > 0 AndAlso Not w.Name.ToLowerInvariant().Contains(query) Then Continue For
                    Dim active = If(w.IsBuiltIn, _project.UseBuiltInWavtool, (Not _project.UseBuiltInWavtool AndAlso String.Equals(_project.ExternalWavtoolPath, w.FilePath, StringComparison.OrdinalIgnoreCase)))
                    items.Add(New BrowserItemVm With {
                        .Title = w.Name,
                        .Subtitle = If(w.IsBuiltIn, "Recommended zero-setup mixer", Path.GetFileName(w.FilePath)),
                        .Badge = w.Kind,
                        .IsActive = active,
                        .Payload = w
                    })
                Next

            Case BrowserCategory.Plugins
                For Each p In _discoveredPlugins
                    If query.Length > 0 AndAlso Not p.Name.ToLowerInvariant().Contains(query) Then Continue For
                    items.Add(New BrowserItemVm With {
                        .Title = p.Name,
                        .Subtitle = Path.GetFileName(p.ExecutePath),
                        .Badge = "Plugin",
                        .Payload = p
                    })
                Next

            Case BrowserCategory.Files
                items.Add(New BrowserItemVm With {.Title = "Open Project (.utatte / .ust)", .Subtitle = "Browse for a song file", .Badge = "Open", .Payload = "CMD:OPEN"})
                items.Add(New BrowserItemVm With {.Title = "New Blank Project", .Subtitle = "Start fresh with default notes", .Badge = "New", .Payload = "CMD:NEW"})
                items.Add(New BrowserItemVm With {.Title = "Export Classic .ust", .Subtitle = "Shift-JIS compatible with UTAU", .Badge = "UST", .Payload = "CMD:EXPORT_UST"})
                items.Add(New BrowserItemVm With {.Title = "Export Audio (.wav)", .Subtitle = "Render active vocal track", .Badge = "WAV", .Payload = "CMD:EXPORT_WAV"})
        End Select

        LstBrowserItems.ItemsSource = items
    End Sub

    Private Shared Function MatchesSingerFilter(s As VoicebankInfo, filter As String) As Boolean
        Select Case filter
            Case "All" : Return True
            Case "Classic" : Return s.Kind = VoicebankKind.ClassicUtau
            Case "VCV" : Return s.DetectedStyle.Contains("VCV", StringComparison.OrdinalIgnoreCase)
            Case "CV" : Return s.DetectedStyle.Equals("CV", StringComparison.OrdinalIgnoreCase)
            Case "English" : Return s.DetectedStyle.Contains("Arpasing", StringComparison.OrdinalIgnoreCase) OrElse s.DetectedStyle.Contains("VCCV", StringComparison.OrdinalIgnoreCase)
            Case "DiffSinger" : Return s.Kind = VoicebankKind.DiffSinger
            Case "ENUNU" : Return s.Kind = VoicebankKind.Enunu
            Case Else : Return True
        End Select
    End Function

    Private Sub OnBrowserSearchChanged(sender As Object, e As TextChangedEventArgs)
        TxtSearchPlaceholder.Visibility = If(String.IsNullOrEmpty(TxtBrowserSearch.Text), Visibility.Visible, Visibility.Collapsed)
        RefreshBrowserList()
    End Sub

    Private Async Sub OnBrowserItemDoubleClick(sender As Object, e As MouseButtonEventArgs)
        Dim vm = TryCast(LstBrowserItems.SelectedItem, BrowserItemVm)
        If vm Is Nothing OrElse vm.Payload Is Nothing Then Return

        If TypeOf vm.Payload Is VoicebankInfo Then
            ActivateSinger(DirectCast(vm.Payload, VoicebankInfo))
        ElseIf TypeOf vm.Payload Is ManagedToolEntry Then
            Dim tool = DirectCast(vm.Payload, ManagedToolEntry)
            If tool.Kind = "WorldlineR" Then
                _project.UseWorldlineR = True
                _settings.UseWorldlineR = True
                _settings.Save()
                UpdateActiveEngineSummary()
                RefreshBrowserList()
                TxtStatus.Text = If(WorldlineEngine.IsAvailable(_settings.WorldlineDllPath, _library.ResamplersDirectory),
                                    "Active engine: WORLDLINE-R (Continuous WORLD vocoder)",
                                    "WORLDLINE-R selected — worldline.dll not found yet (import it or install OpenUtau).")
            ElseIf tool.Kind = "Resampler" Then
                _project.UseWorldlineR = False
                _settings.UseWorldlineR = False
                _project.DefaultResamplerPath = tool.FilePath
                _settings.ResamplerPath = tool.FilePath
                _settings.Save()
                UpdateActiveEngineSummary()
                RefreshBrowserList()
                TxtStatus.Text = $"Active resampler: {tool.Name}"
            Else
                _project.UseBuiltInWavtool = tool.IsBuiltIn
                _settings.UseBuiltInWavtool = tool.IsBuiltIn
                If Not tool.IsBuiltIn Then
                    _project.ExternalWavtoolPath = tool.FilePath
                    _settings.ExternalWavtoolPath = tool.FilePath
                End If
                MenuUseBuiltInWavtool.IsChecked = tool.IsBuiltIn
                _settings.Save()
                UpdateActiveEngineSummary()
                RefreshBrowserList()
                TxtStatus.Text = $"Active mixer: {tool.Name}"
            End If
        ElseIf TypeOf vm.Payload Is LegacyPluginDescriptor Then
            Await RunClassicPluginAsync(DirectCast(vm.Payload, LegacyPluginDescriptor))
        ElseIf TypeOf vm.Payload Is String Then
            Select Case CStr(vm.Payload)
                Case "CMD:OPEN" : OnOpenProject(sender, Nothing)
                Case "CMD:NEW" : OnNewProject(sender, Nothing)
                Case "CMD:EXPORT_UST" : OnExportUst(sender, Nothing)
                Case "CMD:EXPORT_WAV" : OnExportWav(sender, Nothing)
            End Select
        End If
    End Sub

    Private Sub OnBrowserImportClick(sender As Object, e As RoutedEventArgs)
        Select Case _browserCategory
            Case BrowserCategory.Singers : OnImportSingerDialog(sender, e)
            Case BrowserCategory.Resamplers : ImportResamplerDialog()
            Case BrowserCategory.Wavtools : ImportWavtoolDialog()
            Case BrowserCategory.Plugins : ImportPluginDialog()
            Case BrowserCategory.Files : OnOpenProject(sender, e)
        End Select
    End Sub

    Private Sub OnImportSingerDialog(sender As Object, e As RoutedEventArgs)
        Dim choice = MessageBox.Show(
            "Install a singer from a .ZIP archive? (Click No to choose a folder instead.)",
            "Import Singer into Utatte Library",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
        If choice = MessageBoxResult.Cancel Then Return

        Dim sourcePath As String = Nothing
        If choice = MessageBoxResult.Yes Then
            Dim fd As New OpenFileDialog With {
                .Title = "Select Singer Archive (.zip)",
                .Filter = "ZIP Archives (*.zip)|*.zip|All Files (*.*)|*.*"
            }
            If fd.ShowDialog() = True Then sourcePath = fd.FileName
        Else
            Dim dd As New OpenFolderDialog With {.Title = "Select Singer Voicebank Folder"}
            If dd.ShowDialog() = True Then sourcePath = dd.FolderName
        End If

        If Not String.IsNullOrEmpty(sourcePath) Then InstallSingerPath(sourcePath)
    End Sub

    Private Sub InstallSingerPath(sourcePath As String)
        TxtStatus.Text = "Installing singer into Utatte Library..."
        Dim result = _library.ImportSinger(sourcePath)
        If result.Succeeded Then
            RescanAllLibraries(selectLastUsed:=False)
            ActivateSinger(result.Singer, saveSetting:=True)
            TxtStatus.Text = $"Installed '{result.Singer.Name}' to Library\Singers."
        Else
            MessageBox.Show($"Could not install singer:{Environment.NewLine}{result.ErrorMessage}", "Import Error", MessageBoxButton.OK, MessageBoxImage.Warning)
            TxtStatus.Text = "Singer import failed."
        End If
    End Sub

    Private Sub ImportResamplerDialog()
        Dim fd As New OpenFileDialog With {
            .Title = "Import Resampler (.exe) or worldline.dll",
            .Filter = "Resamplers (*.exe;*.dll)|*.exe;*.dll|Executables (*.exe)|*.exe|Libraries (*.dll)|*.dll|All Files (*.*)|*.*"
        }
        If fd.ShowDialog() <> True Then Return
        Dim installed = _library.ImportResampler(fd.FileName)
        If installed.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) Then
            _settings.WorldlineDllPath = installed
            _worldlineEngine.CustomDllPath = installed
            _project.UseWorldlineR = True
            _settings.UseWorldlineR = True
            _settings.Save()
            RescanAllLibraries()
            TxtStatus.Text = $"Installed '{Path.GetFileName(installed)}' and activated WORLDLINE-R."
        Else
            _project.UseWorldlineR = False
            _settings.UseWorldlineR = False
            _project.DefaultResamplerPath = installed
            _settings.ResamplerPath = installed
            _settings.Save()
            RescanAllLibraries()
            TxtStatus.Text = $"Installed resampler '{Path.GetFileName(installed)}'."
        End If
    End Sub

    Private Sub ImportWavtoolDialog()
        Dim fd As New OpenFileDialog With {
            .Title = "Import External Wavtool Executable",
            .Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*"
        }
        If fd.ShowDialog() <> True Then Return
        Dim installed = _library.ImportWavtool(fd.FileName)
        _project.ExternalWavtoolPath = installed
        _settings.ExternalWavtoolPath = installed
        _project.UseBuiltInWavtool = False
        _settings.UseBuiltInWavtool = False
        MenuUseBuiltInWavtool.IsChecked = False
        _settings.Save()
        RescanAllLibraries()
        TxtStatus.Text = $"Installed wavtool '{Path.GetFileName(installed)}'."
    End Sub

    Private Sub ImportPluginDialog()
        Dim dd As New OpenFolderDialog With {.Title = "Import Classic UTAU Plugin Folder (contains plugin.txt)"}
        If dd.ShowDialog() <> True Then Return
        _library.ImportPluginFolder(dd.FolderName)
        RescanAllLibraries()
        TxtStatus.Text = "Installed plugin into Library\Plugins."
    End Sub

    Private Sub OnRescanLibrary(sender As Object, e As RoutedEventArgs)
        RescanAllLibraries(selectLastUsed:=False)
        TxtStatus.Text = $"Rescanned library: {_singers.Count} singer(s), {_resamplers.Count} resampler(s), {_discoveredPlugins.Count} plugin(s)."
    End Sub

    Private Sub OnOpenSingersFolder(sender As Object, e As RoutedEventArgs)
        OpenFolderInExplorer(_library.SingersDirectory)
    End Sub

    Private Sub OnOpenActiveLibraryFolder(sender As Object, e As RoutedEventArgs)
        Select Case _browserCategory
            Case BrowserCategory.Singers : OpenFolderInExplorer(_library.SingersDirectory)
            Case BrowserCategory.Resamplers : OpenFolderInExplorer(_library.ResamplersDirectory)
            Case BrowserCategory.Wavtools : OpenFolderInExplorer(_library.WavtoolsDirectory)
            Case BrowserCategory.Plugins : OpenFolderInExplorer(_library.PluginsDirectory)
            Case Else : OpenFolderInExplorer(_library.RootDirectory)
        End Select
    End Sub

    Private Shared Sub OpenFolderInExplorer(dirPath As String)
        Try
            Directory.CreateDirectory(dirPath)
            Process.Start(New ProcessStartInfo("explorer.exe", $"""{dirPath}""") With {.UseShellExecute = True})
        Catch
        End Try
    End Sub

    ' ═══ Drag-and-Drop Auto-Installer ══════════════════════════════
    Private Sub OnWindowDragOver(sender As Object, e As DragEventArgs)
        If e.Data.GetDataPresent(DataFormats.FileDrop) Then
            e.Effects = DragDropEffects.Copy
        Else
            e.Effects = DragDropEffects.None
        End If
        e.Handled = True
    End Sub

    Private Sub OnWindowDrop(sender As Object, e As DragEventArgs)
        If Not e.Data.GetDataPresent(DataFormats.FileDrop) Then Return
        Dim dropped = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
        If dropped Is Nothing OrElse dropped.Length = 0 Then Return

        For Each path In dropped
            If path.EndsWith(".ust", StringComparison.OrdinalIgnoreCase) OrElse
               path.EndsWith(".ustx", StringComparison.OrdinalIgnoreCase) OrElse
               path.EndsWith(".mid", StringComparison.OrdinalIgnoreCase) OrElse
               path.EndsWith(".midi", StringComparison.OrdinalIgnoreCase) OrElse
               path.EndsWith(".utatte", StringComparison.OrdinalIgnoreCase) Then
                OpenProjectFile(path)
            ElseIf path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) OrElse
                   path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) OrElse
                   path.EndsWith(".aiff", StringComparison.OrdinalIgnoreCase) Then
                AddAudioTrackFromFile(path)
            ElseIf path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) Then
                InstallSingerPath(path)
            ElseIf path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) Then
                Dim installed = _library.ImportResampler(path)
                _project.DefaultResamplerPath = installed
                _settings.ResamplerPath = installed
                _settings.Save()
                RescanAllLibraries()
                TxtStatus.Text = $"Installed resampler '{System.IO.Path.GetFileName(installed)}'."
            ElseIf Directory.Exists(path) Then
                If File.Exists(System.IO.Path.Combine(path, "plugin.txt")) Then
                    _library.ImportPluginFolder(path)
                    RescanAllLibraries()
                    TxtStatus.Text = "Installed classic plugin into Library\Plugins."
                Else
                    InstallSingerPath(path)
                End If
            End If
        Next
    End Sub

    ' ═══ History & Project Commands ════════════════════════════════
    Private Sub PushUndo()
        _undoRedo.PushSnapshot(_project)
        UpdateUndoMenuState()
    End Sub

    Private Sub UpdateUndoMenuState()
        MenuUndo.IsEnabled = _undoRedo.CanUndo
        MenuRedo.IsEnabled = _undoRedo.CanRedo
    End Sub

    Private Sub SyncActiveGroupAfterHistory()
        Dim prevAudioTrackId = _editingAudioTrack?.Id
        Dim prevAudioClipId = _editingAudioClip?.Id

        SelectActiveTrack(_project.Tracks.FirstOrDefault())
        TxtTempo.Text = _project.Tempo.ToString("0.00")
        If _showMixerConsole Then RebuildMixerUi()
        If _showMixerView Then BuildOrRefreshMixerGeneralView()
        UpdateHorizontalScrollRanges()

        ' Keep Audio Waveform Editor synced immediately on Undo/Redo (Ctrl+Z / Ctrl+Y)
        If _showAudioEditor AndAlso Not String.IsNullOrEmpty(prevAudioClipId) Then
            Dim restoredTrack As UtatteTrack = Nothing
            Dim restoredClip As AudioClip = Nothing
            If Not String.IsNullOrEmpty(prevAudioTrackId) Then
                restoredTrack = _project.Tracks.FirstOrDefault(Function(t) t.Id = prevAudioTrackId)
                If restoredTrack IsNot Nothing Then
                    restoredClip = restoredTrack.AudioClips.FirstOrDefault(Function(c) c.Id = prevAudioClipId)
                End If
            End If
            If restoredClip Is Nothing Then
                For Each tr In _project.Tracks
                    Dim found = tr.AudioClips.FirstOrDefault(Function(c) c.Id = prevAudioClipId)
                    If found IsNot Nothing Then
                        restoredTrack = tr
                        restoredClip = found
                        Exit For
                    End If
                Next
            End If

            If restoredClip IsNot Nothing Then
                _editingAudioTrack = restoredTrack
                _editingAudioClip = restoredClip
                If _editingAudioClip.Ducking Is Nothing Then _editingAudioClip.Ducking = New SidechainDuckSettings()
                If _editingAudioClip.VolumeCurve Is Nothing Then _editingAudioClip.VolumeCurve = New List(Of CurvePoint)()
                If _editingAudioClip.PanCurve Is Nothing Then _editingAudioClip.PanCurve = New List(Of CurvePoint)()

                Dim ticksPerSec = GetTicksPerSecond()
                If _playheadTicks >= 0 AndAlso _editingAudioClip.DurationSeconds > 0.05 Then
                    Dim ratio = ((_playheadTicks / ticksPerSec) - (_editingAudioClip.PositionTicks / ticksPerSec)) / _editingAudioClip.DurationSeconds
                    _audioCursorRatio = Math.Clamp(ratio, 0.0, 1.0)
                Else
                    _audioCursorRatio = Math.Clamp(_audioCursorRatio, 0.0, 1.0)
                End If
                _audioClipPeakDb = SidechainDuckingService.AnalyzePeakDb(_editingAudioClip.FilePath, _editingAudioClip.TrimStartMs, _editingAudioClip.DurationSeconds)
                RefreshAudioSidebarControls()
                PopulateDuckSourceDropdown()
                If _editingAudioClip.Ducking.Enabled OrElse _duckAnalysisCache.ContainsKey(_editingAudioClip.Id) Then
                    RecomputeActiveClipDuckEnvelope(showStatus:=False)
                End If
                UpdateAudioDuckPeakReadout()
                If AudioWaveformCanvas IsNot Nothing Then AudioWaveformCanvas.InvalidateVisual()
                If AudioLaneCanvas IsNot Nothing Then AudioLaneCanvas.InvalidateVisual()
            Else
                _editingAudioClip = Nothing
                OnBackFromAudioEditor(Nothing, Nothing)
            End If
        End If

        ArrangementCanvas.InvalidateVisual()
        UpdateUndoMenuState()
    End Sub

    Private Sub SelectSingleNote(note As UtatteNote)
        _selectedNotes.Clear()
        If note IsNot Nothing Then _selectedNotes.Add(note)
        _primaryNote = note
    End Sub

    Private Sub OnNewProject(sender As Object, e As RoutedEventArgs)
        _project = UtatteProject.CreateDefault()
        _project.DefaultResamplerPath = _settings.ResamplerPath
        _project.ExternalWavtoolPath = _settings.ExternalWavtoolPath
        _project.UseBuiltInWavtool = _settings.UseBuiltInWavtool
        _project.UseWorldlineR = _settings.UseWorldlineR
        _worldlineEngine.CustomDllPath = _settings.WorldlineDllPath
        InitNoteEditorFromSettings()
        _undoRedo.Clear()
        SyncActiveGroupAfterHistory()
        TxtStatus.Text = "Created new project."
    End Sub

    Private Sub OnOpenProject(sender As Object, e As RoutedEventArgs)
        Dim dlg As New OpenFileDialog With {
            .Title = "Open Project",
            .Filter = "Utatte, UTAU & MIDI (*.utatte;*.ust;*.ustx;*.mid;*.midi)|*.utatte;*.ust;*.ustx;*.mid;*.midi|All Files (*.*)|*.*"
        }
        If dlg.ShowDialog() = True Then OpenProjectFile(dlg.FileName)
    End Sub

    Private Sub OpenProjectFile(filePath As String)
        Try
            If filePath.EndsWith(".ust", StringComparison.OrdinalIgnoreCase) Then
                Try
                    ' Use OpenUtau.Core's battle-tested UST parser first (exact PBS/PBW/VBR/Encoding fidelity!)
                    _project = OpenUtauEngineBridge.LoadUstAsUtatteProject(filePath)
                Catch
                    _project = UstCodec.Load(filePath)
                End Try
                ArrangerService.EnsureDefaultSectionOnUstImport(_project)
            ElseIf filePath.EndsWith(".ustx", StringComparison.OrdinalIgnoreCase) Then
                _project = UstxCodec.Load(filePath)
            ElseIf filePath.EndsWith(".mid", StringComparison.OrdinalIgnoreCase) OrElse filePath.EndsWith(".midi", StringComparison.OrdinalIgnoreCase) Then
                _project = MidiImportService.ImportMidi(filePath)
            Else
                _project = UtatteProjectCodec.Load(filePath)
            End If
            If String.IsNullOrWhiteSpace(_project.DefaultResamplerPath) Then
                _project.DefaultResamplerPath = _settings.ResamplerPath
            End If
            _project.UseWorldlineR = _settings.UseWorldlineR
            _worldlineEngine.CustomDllPath = _settings.WorldlineDllPath
            ' Auto-assign active singer & best matching phonemizer so opened .ust files render immediately
            ' instead of landing on "No singer" + "Raw Classic (Direct)"
            For Each tr In _project.Tracks
                If String.IsNullOrEmpty(tr.VoicebankId) AndAlso _activeVoicebank IsNot Nothing Then
                    tr.VoicebankId = _activeVoicebank.Id
                End If
                If (String.IsNullOrWhiteSpace(tr.PhonemizerId) OrElse String.Equals(tr.PhonemizerId, "raw", StringComparison.OrdinalIgnoreCase)) AndAlso _activeVoicebank IsNot Nothing Then
                    Dim style = If(_activeVoicebank.DetectedStyle, String.Empty)
                    Dim autoPhId = If(style.Contains("VCV"), "ja-vcv",
                                      If(style.Contains("CVVC"), "ja-cvvc",
                                         If(style.Contains("Arpasing"), "en-arpasing",
                                            If(style.Contains("VCCV"), "en-vccv",
                                               If(style.Contains("CV"), "ja-cv", "raw")))))
                    If autoPhId <> "raw" Then tr.PhonemizerId = autoPhId
                End If
            Next
            InitNoteEditorFromSettings()
            _project.EnsureFxSlots()
            _renderCache.Clear()
            _undoRedo.Clear()
            SyncActiveGroupAfterHistory()
            UpdateActiveEngineSummary()
            RefreshArrangerHeaderComboOverlay()
            RefreshOpenUtauPhonemesAsync()
            TxtStatus.Text = $"Opened {Path.GetFileName(filePath)} ({If(_activeGroup?.Notes.Count, 0)} notes)."
        Catch ex As Exception
            MessageBox.Show($"Could not open project:{Environment.NewLine}{ex.Message}", "Open Error", MessageBoxButton.OK, MessageBoxImage.Warning)
        End Try
    End Sub

    Private Sub OnSaveProject(sender As Object, e As RoutedEventArgs)
        Dim dlg As New SaveFileDialog With {
            .Title = "Save Utatte Project",
            .Filter = "Utatte Project (*.utatte)|*.utatte",
            .FileName = $"{_project.Title}.utatte"
        }
        If dlg.ShowDialog() <> True Then Return
        Try
            UtatteProjectCodec.Save(dlg.FileName, _project)
            TxtStatus.Text = $"Saved {Path.GetFileName(dlg.FileName)} (with backup rotation)."
        Catch ex As Exception
            MessageBox.Show($"Could not save project:{Environment.NewLine}{ex.Message}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Warning)
        End Try
    End Sub

    Private Sub OnExportUst(sender As Object, e As RoutedEventArgs)
        Dim dlg As New SaveFileDialog With {
            .Title = "Export Classic UTAU .ust",
            .Filter = "UTAU Sequence Text (*.ust)|*.ust",
            .FileName = $"{_project.Title}.ust"
        }
        If dlg.ShowDialog() <> True Then Return
        Try
            UstCodec.Save(dlg.FileName, _project, useShiftJis:=True)
            TxtStatus.Text = $"Exported classic Shift-JIS UST: {Path.GetFileName(dlg.FileName)}"
        Catch ex As Exception
            MessageBox.Show($"Could not export UST:{Environment.NewLine}{ex.Message}", "Export Error", MessageBoxButton.OK, MessageBoxImage.Warning)
        End Try
    End Sub

    Private Async Sub OnExportWav(sender As Object, e As RoutedEventArgs)
        Dim dlg As New SaveFileDialog With {
            .Title = "Export Rendered Audio (.wav)",
            .Filter = "WAV Audio (*.wav)|*.wav",
            .FileName = $"{_project.Title}.wav"
        }
        If dlg.ShowDialog() <> True Then Return
        Dim res = Await RenderCurrentGroupAsync(dlg.FileName)
        If res IsNot Nothing AndAlso res.Succeeded Then
            TxtStatus.Text = $"Exported WAV in {res.ElapsedMs} ms → {Path.GetFileName(dlg.FileName)}"
        End If
    End Sub

    Private Sub OnUndo(sender As Object, e As RoutedEventArgs)
        If Not _undoRedo.CanUndo Then Return
        _project = _undoRedo.Undo(_project)
        SyncActiveGroupAfterHistory()
        RefreshOpenUtauPhonemesAsync()
        TxtStatus.Text = "Undid last change."
    End Sub

    Private Sub OnRedo(sender As Object, e As RoutedEventArgs)
        If Not _undoRedo.CanRedo Then Return
        _project = _undoRedo.Redo(_project)
        SyncActiveGroupAfterHistory()
        RefreshOpenUtauPhonemesAsync()
        TxtStatus.Text = "Redid change."
    End Sub

    Private Sub OnSelectAll(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing Then Return
        _selectedNotes.Clear()
        For Each n In _activeGroup.Notes
            _selectedNotes.Add(n)
        Next
        _primaryNote = _activeGroup.Notes.FirstOrDefault()
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnDeleteSelected(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing OrElse _selectedNotes.Count = 0 Then Return
        _audio.StopNotePreview()
        _previewingNotePitch = -1
        PushUndo()
        For Each delNote In _selectedNotes.ToList()
            LyricLaneService.RemoveSpansForNote(_activeGroup, delNote)
        Next
        _activeGroup.Notes.RemoveAll(Function(n) _selectedNotes.Contains(n))
        _selectedNotes.Clear()
        _primaryNote = _activeGroup.Notes.FirstOrDefault()
        If _primaryNote IsNot Nothing Then _selectedNotes.Add(_primaryNote)
        If TxtSideLyrics IsNot Nothing Then TxtSideLyrics.Text = LyricLaneService.RebuildRawLyricsText(_activeGroup)
        PopulateInspector()
        RefreshNotePropsDrawer()
        If Not _showArrangementView Then RefreshOpenUtauPhonemesAsync()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = "Deleted selected note(s)."
    End Sub

    Private Sub OnAutoConnectPitch(sender As Object, e As RoutedEventArgs)
        If _activeGroup Is Nothing OrElse _activeGroup.Notes.Count = 0 Then Return
        PushUndo()
        Dim sorted = _activeGroup.Notes.OrderBy(Function(n) n.Position).ToList()
        For i = 1 To sorted.Count - 1
            If sorted(i).IsRest OrElse sorted(i - 1).IsRest Then Continue For
            PitchCurveCompiler.EnsureDefaultMode2Curve(sorted(i), sorted(i - 1).NoteNum)
        Next
        _activeGroup.PitchMode = PitchMode.Mode2
        CmbPitchMode.SelectedIndex = 0
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = "Generated smooth Mode2 pitch transitions."
    End Sub

    Private Sub OnToggleVibrato(sender As Object, e As RoutedEventArgs)
        If _selectedNotes.Count = 0 Then Return
        PushUndo()
        For Each n In _selectedNotes
            n.VBR = If(String.IsNullOrWhiteSpace(n.VBR), "65,180,35,20,20,0,0,0", String.Empty)
        Next
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
        TxtStatus.Text = "Toggled default vibrato on selected note(s)."
    End Sub

    Private Sub OnPhonemizerSelectionChanged(sender As Object, e As SelectionChangedEventArgs)
        Dim idx = CmbPhonemizer.SelectedIndex
        If idx >= 0 AndAlso idx < PhonemizerRegistry.All.Count Then
            _activePhonemizer = PhonemizerRegistry.All(idx)
            If _activeTrack IsNot Nothing Then _activeTrack.PhonemizerId = _activePhonemizer.Id
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnPitchModeChanged(sender As Object, e As SelectionChangedEventArgs)
        If _activeGroup Is Nothing OrElse _suppressInspectorEvents Then Return
        _activeGroup.PitchMode = If(CmbPitchMode.SelectedIndex = 1, PitchMode.Mode1, PitchMode.Mode2)
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToggleBuiltInWavtool(sender As Object, e As RoutedEventArgs)
        Dim useBuiltIn = MenuUseBuiltInWavtool.IsChecked
        _settings.UseBuiltInWavtool = useBuiltIn
        _project.UseBuiltInWavtool = useBuiltIn
        _settings.Save()
        UpdateActiveEngineSummary()
        RefreshBrowserList()
    End Sub

    Private Async Function RunClassicPluginAsync(plugin As LegacyPluginDescriptor) As Task
        If _activeGroup Is Nothing Then Return
        TxtStatus.Text = $"Running plugin '{plugin.Name}'..."
        Try
            PushUndo()
            Dim updated = Await LegacyPluginBridge.RunPluginAsync(plugin, _project, _activeGroup, Threading.CancellationToken.None)
            If updated.NoteGroups.Count > 0 Then
                _activeGroup.Notes = updated.NoteGroups(0).Notes
                SyncActiveGroupAfterHistory()
            End If
            TxtStatus.Text = $"Plugin '{plugin.Name}' completed."
        Catch ex As Exception
            MessageBox.Show($"Plugin error:{Environment.NewLine}{ex.Message}", "Classic Plugin", MessageBoxButton.OK, MessageBoxImage.Warning)
        End Try
    End Function

    ' ═══ Multi-Track Rendering & Safe Playback ═════════════════════
    Private Async Function RenderCurrentGroupAsync(outputWav As String) As Task(Of RenderResult)
        Dim sw = Stopwatch.StartNew()
        Dim anySolo = _project.Tracks.Any(Function(t) t.IsSolo)
        Dim stems As New List(Of MixStemInput)()
        Dim combinedResult As New RenderResult()
        Dim tempStemDir = Path.Combine(Path.GetTempPath(), "Utatte", "stems")
        Directory.CreateDirectory(tempStemDir)

        For Each tr In _project.Tracks
            If anySolo Then
                If Not tr.IsSolo Then Continue For
            ElseIf tr.IsMuted Then
                Continue For
            End If

            ' 1. Include instrumental audio clips on this track
            For Each audioClip In tr.AudioClips
                If File.Exists(audioClip.FilePath) Then
                    Dim ticksPerSec = (_project.Tempo * 480.0) / 60.0
                    stems.Add(New MixStemInput With {
                        .FilePath = audioClip.FilePath,
                        .StartOffsetSeconds = Math.Max(0.0, audioClip.PositionTicks / ticksPerSec),
                        .TrimStartSeconds = Math.Max(0.0, audioClip.TrimStartMs / 1000.0),
                        .TakeDurationSeconds = Math.Max(0.0, audioClip.DurationSeconds),
                        .FadeInMs = audioClip.FadeInMs,
                        .FadeOutMs = audioClip.FadeOutMs,
                        .GainDb = tr.VolumeDb + audioClip.GainDb,
                        .Pan = tr.Pan
                    })
                End If
            Next

            ' 2. Render all vocal parts (GroupRefs) positioned on this track
            Dim vb = _singers.FirstOrDefault(Function(s) String.Equals(s.Id, tr.VoicebankId, StringComparison.OrdinalIgnoreCase))
            If vb Is Nothing Then vb = _activeVoicebank
            If vb Is Nothing Then Continue For
            If vb.Kind <> VoicebankKind.ClassicUtau Then
                combinedResult.Diagnostics.Add(New VoicebankDiagnostic With {
                    .Severity = DiagnosticSeverity.Info,
                    .Message = $"{vb.Name} is a {vb.Kind} bank — neural adapter arrives in Phase 4."
                })
                Continue For
            End If
            If Not _project.UseWorldlineR AndAlso (String.IsNullOrWhiteSpace(_project.DefaultResamplerPath) OrElse Not File.Exists(_project.DefaultResamplerPath)) Then
                TxtStatus.Text = "Import/select a resampler or switch to WORLDLINE-R in the left browser (Resamplers)."
                Return Nothing
            End If

            Dim ticksPerSec2 = (_project.Tempo * 480.0) / 60.0
            For Each gRef In tr.GroupRefs
                Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gRef.GroupId)
                If grp Is Nothing OrElse grp.Notes.Count = 0 Then Continue For

                If _showLyricLanes Then
                    LyricLaneService.ProjectSyllablesToNotes(grp)
                    If grp.SyllableSpans.Count = 0 Then Continue For
                End If

                Dim stemPath = Path.Combine(tempStemDir, $"stem_{tr.Id}_{gRef.Id}_{Guid.NewGuid():N}.wav")
                Dim req As New RenderRequest With {
                    .ProjectTempo = _project.Tempo,
                    .Voicebank = vb,
                    .ResamplerPath = _project.DefaultResamplerPath,
                    .ExternalWavtoolPath = _project.ExternalWavtoolPath,
                    .UseBuiltInWavtool = _project.UseBuiltInWavtool,
                    .Phonemizer = PhonemizerRegistry.GetById(tr.PhonemizerId),
                    .PitchMode = grp.PitchMode,
                    .SourceGroup = grp,
                    .OutputPath = stemPath,
                    .Notes = grp.Notes
                }
                Dim trRes As RenderResult
                If _project.UseWorldlineR Then
                    ' Option B: route through real OpenUtau.Core RenderPhrase + Builtin Phonemizers + native worldline.dll (+ per-phoneme ENG exe overrides!)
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
                    stems.Add(New MixStemInput With {
                        .FilePath = trRes.OutputWavPath,
                        .StartOffsetSeconds = Math.Max(0.0, gRef.Position / ticksPerSec2),
                        .GainDb = tr.VolumeDb,
                        .Pan = tr.Pan
                    })
                End If
            Next
        Next

        If stems.Count = 0 Then
            TxtStatus.Text = If(_showLyricLanes, "No lyrics or audio clips ready to play.", "Select a singer and add notes first.")
            Return Nothing
        End If

        Dim mixed = MultiTrackMixer.MixToStereoWav(stems, outputWav)
        sw.Stop()
        combinedResult.Succeeded = mixed
        combinedResult.OutputWavPath = outputWav
        combinedResult.ElapsedMs = sw.ElapsedMilliseconds
        Return combinedResult
    End Function

    Private Function GetTicksPerSecond() As Double
        Return (Math.Max(20.0, _project.Tempo) * _project.Resolution) / 60.0
    End Function

    Private Function GetOpenPartOffsetTicks() As Long
        If _selectedPartRef IsNot Nothing AndAlso _activeGroup IsNot Nothing AndAlso _selectedPartRef.GroupId = _activeGroup.Id Then
            Return Math.Max(0L, _selectedPartRef.Position)
        End If
        Return 0L
    End Function

    Private Sub UpdateTransportReadout(absTicks As Double, secs As Double)
        Dim safeTicks = Math.Max(0.0, absTicks)
        Dim beatsPerBar = Math.Max(1, _project.TimeSigNumerator)
        Dim totalBeats = Math.Floor(safeTicks / _project.Resolution)
        Dim bar = CInt(totalBeats \ beatsPerBar) + 1
        Dim beat = CInt(totalBeats Mod beatsPerBar) + 1
        Dim subTick = CInt(safeTicks Mod _project.Resolution)
        TxtPositionReadout.Text = $"{bar} | {beat} | {subTick:000}"
        Dim ts = TimeSpan.FromSeconds(Math.Max(0.0, secs))
        TxtTimeReadout.Text = $"{CInt(Math.Floor(ts.TotalMinutes))}:{ts.Seconds:00}.{ts.Milliseconds:000}"
    End Sub

    Private Sub SeekPlayheadToAbsoluteTick(absTick As Long)
        Dim clamped = Math.Max(0L, absTick)
        _seekStartTicks = clamped
        _playheadTicks = clamped
        _pausedPlayheadTicks = -1.0
        Dim secs = clamped / GetTicksPerSecond()
        If _audio.IsPlaying OrElse _audio.IsPaused Then
            _audio.SeekSeconds(secs)
        End If
        UpdateTransportReadout(_playheadTicks, secs)
        ArrangementCanvas.InvalidateVisual()
        PianoRollCanvas.InvalidateVisual()
        If AudioWaveformCanvas IsNot Nothing Then AudioWaveformCanvas.InvalidateVisual()
    End Sub

    Private Async Sub OnPlayClick(sender As Object, e As RoutedEventArgs)
        If _isRendering Then Return

        ' 1. If currently playing -> Pause in place (keep playhead position!)
        If _audio.IsPlaying Then
            _pausedPlayheadTicks = Math.Max(0.0, _playheadTicks)
            _audio.Pause()
            _playheadTimer.Stop()
            SetPlayButtonVisual("idle")
            TxtAudioStatus.Text = "Paused"
            Return
        End If

        ' 2. Check if project/mix is unchanged since last render -> instant resume/replay (0 ms wait!)
        Dim cacheValid = _renderCache.HasValidMaster AndAlso Not _renderCache.NeedsMasterMix(_project)
        If cacheValid Then
            Dim ticksPerSecFast = GetTicksPerSecond()
            If _audio.IsPaused Then
                Dim resumeTick = If(_pausedPlayheadTicks >= 0, _pausedPlayheadTicks, CDbl(_seekStartTicks))
                Dim resumeSec = Math.Max(0.0, resumeTick / ticksPerSecFast)
                If _pausedPlayheadTicks < 0 Then
                    _audio.SeekSeconds(resumeSec)
                End If
                If _audio.Resume() Then
                    _playheadTicks = resumeTick
                    _pausedPlayheadTicks = -1.0
                    UpdateTransportReadout(_playheadTicks, resumeSec)
                    _playheadTimer.Start()
                    SetPlayButtonVisual("playing")
                    TxtAudioStatus.Text = "Playing"
                    TxtStatus.Text = If(resumeTick > 0, "Resumed playback (cached).", "Playing cached audio.")
                    Return
                End If
            End If
            Dim playStartTick = If(_pausedPlayheadTicks >= 0, _pausedPlayheadTicks, CDbl(_seekStartTicks))
            Dim resumeSecPlay = Math.Max(0.0, playStartTick / ticksPerSecFast)
            If _audio.PlayFile(_renderCache.LastMasterWavPath, resumeSecPlay) Then
                _playheadTicks = playStartTick
                _pausedPlayheadTicks = -1.0
                UpdateTransportReadout(_playheadTicks, resumeSecPlay)
                _playheadTimer.Start()
                SetPlayButtonVisual("playing")
                TxtAudioStatus.Text = "Playing"
                TxtStatus.Text = "Playing cached audio (no re-render needed)."
                Return
            End If
        End If

        ' 3. Dirty (or first play): re-render ONLY changed track(s), or re-mix cached stems if only mixer/FX changed!
        _isRendering = True
        BtnPlay.IsEnabled = False
        SetPlayButtonVisual("rendering")
        TxtStatus.Text = "Rendering changes…"
        Try
            _playheadTimer.Stop()
            _audio.[Stop]()

            Dim previewDir = Path.Combine(Path.GetTempPath(), "Utatte", "preview")
            Directory.CreateDirectory(previewDir)
            Dim outWav = Path.Combine(previewDir, $"preview_{Guid.NewGuid():N}.wav")

            Dim prevWav = _lastPreviewWav
            If Not String.IsNullOrEmpty(prevWav) AndAlso File.Exists(prevWav) Then
                Try
                    File.Delete(prevWav)
                Catch
                End Try
            End If

            Dim res = Await RenderWithCacheAsync(outWav, forceAll:=False)
            If res IsNot Nothing AndAlso res.Succeeded Then
                _lastPreviewWav = res.OutputWavPath
                UpdateRenderedWaveformFromWav(res.OutputWavPath)
                Dim ticksPerSec = GetTicksPerSecond()
                Dim startTick = If(_pausedPlayheadTicks >= 0, _pausedPlayheadTicks, CDbl(_seekStartTicks))
                Dim startOffset = Math.Max(0.0, startTick / ticksPerSec)
                Dim started = _audio.PlayFile(res.OutputWavPath, startOffset)
                If started Then
                    _playheadTicks = startTick
                    _pausedPlayheadTicks = -1.0
                    UpdateTransportReadout(_playheadTicks, startOffset)
                    _playheadTimer.Start()
                    SetPlayButtonVisual("playing")
                Else
                    SetPlayButtonVisual("idle")
                End If
                TxtAudioStatus.Text = If(started, "Playing", "Audio Err")
                TxtStatus.Text = If(res.Diagnostics.Count > 0, res.Diagnostics(0).Message, $"Rendered in {res.ElapsedMs} ms.")
            Else
                SetPlayButtonVisual("idle")
                If res IsNot Nothing Then
                    TxtStatus.Text = If(res.Diagnostics.Count > 0, res.Diagnostics(0).Message, "Render failed.")
                End If
            End If
        Catch ex As Exception
            SetPlayButtonVisual("idle")
            TxtAudioStatus.Text = "Audio Error"
            TxtStatus.Text = $"Playback error: {ex.Message}"
        Finally
            _isRendering = False
            BtnPlay.IsEnabled = True
        End Try
    End Sub

    Private Sub OnPlayheadTick(sender As Object, e As EventArgs)
        If Not _audio.IsPlaying Then
            If Not _audio.IsPaused Then
                ' End of track reached -> handle Loop Song or reset icon to Play
                If _project.LoopSong AndAlso _renderCache.HasValidMaster Then
                    UpdateLoopStartSeconds()
                    If _audio.PlayFile(_renderCache.LastMasterWavPath, _audio.LoopStartSeconds) Then
                        SetPlayButtonVisual("playing")
                        Return
                    End If
                End If
                _playheadTimer.Stop()
                SetPlayButtonVisual("idle")
                TxtAudioStatus.Text = "44.1 kHz"
            End If
            Return
        End If
        Dim secs = _audio.PositionSeconds
        _playheadTicks = secs * GetTicksPerSecond()
        UpdateTransportReadout(_playheadTicks, secs)
        If _showAudioEditor Then
            AudioWaveformCanvas.InvalidateVisual()
        ElseIf _showArrangementView Then
            ArrangementCanvas.InvalidateVisual()
        ElseIf Not _showMixerView Then
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnStopClick(sender As Object, e As RoutedEventArgs)
        _playheadTimer.Stop()
        _playheadTicks = -1
        _pausedPlayheadTicks = -1.0
        _seekStartTicks = 0L
        _audio.[Stop]()
        SetPlayButtonVisual("idle")
        UpdateTransportReadout(0.0, 0.0)
        TxtAudioStatus.Text = "44.1 kHz"
        PianoRollCanvas.InvalidateVisual()
        ArrangementCanvas.InvalidateVisual()
        If AudioWaveformCanvas IsNot Nothing Then AudioWaveformCanvas.InvalidateVisual()
    End Sub

    Private Sub OnResetAudio(sender As Object, e As RoutedEventArgs)
        _playheadTimer.Stop()
        _playheadTicks = -1
        _audio.ResetAudioEngine()
        TxtAudioStatus.Text = "Reset OK"
        TxtStatus.Text = "Audio engine reset."
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnShowDiagnostics(sender As Object, e As RoutedEventArgs)
        If _activeVoicebank Is Nothing Then
            MessageBox.Show("No singer selected.", "Voicebank Health", MessageBoxButton.OK, MessageBoxImage.Information)
            Return
        End If
        If _activeVoicebank.Diagnostics.Count = 0 Then
            MessageBox.Show($"'{_activeVoicebank.Name}' loaded cleanly with 0 issues ({_activeVoicebank.OtoEntries.Count} OTO entries).",
                            "Voicebank Health", MessageBoxButton.OK, MessageBoxImage.Information)
            Return
        End If
        Dim lines = _activeVoicebank.Diagnostics.Take(25).Select(Function(d) $"[{d.Severity}] Line {d.LineNumber}: {d.Message}")
        MessageBox.Show(String.Join(Environment.NewLine, lines),
                        $"Voicebank Health ({_activeVoicebank.Diagnostics.Count} notices)",
                        MessageBoxButton.OK, MessageBoxImage.Information)
    End Sub

    ' ═══ Keyboard & View Toggles ═══════════════════════════════════
    Private Sub OnWindowPreviewKeyDown(sender As Object, e As KeyEventArgs)
        If InlineLyricBox.Visibility = Visibility.Visible Then Return
        If (Keyboard.Modifiers And ModifierKeys.Control) = ModifierKeys.Control Then
            If e.Key = Key.F Then
                If Not _browserVisible Then SetBrowserVisible(True)
                TxtBrowserSearch.Focus()
                TxtBrowserSearch.SelectAll()
                e.Handled = True
                Return
            ElseIf e.Key = Key.B Then
                SetBrowserVisible(Not _browserVisible)
                e.Handled = True
                Return
            End If
        End If

        If TypeOf Keyboard.FocusedElement Is TextBox Then Return

        If (Keyboard.Modifiers And ModifierKeys.Control) = ModifierKeys.Control Then
            If e.Key = Key.Z Then OnUndo(sender, Nothing) : e.Handled = True
            If e.Key = Key.Y Then OnRedo(sender, Nothing) : e.Handled = True
            If e.Key = Key.C Then OnCopyNotes(sender, Nothing) : e.Handled = True
            If e.Key = Key.X Then OnCutNotes(sender, Nothing) : e.Handled = True
            If e.Key = Key.V Then OnPasteNotes(sender, Nothing) : e.Handled = True
            If e.Key = Key.D Then OnDuplicateNotes(sender, Nothing) : e.Handled = True
            If e.Key = Key.E Then
                If _showAudioEditor Then
                    OnAudioCutAtCursor(sender, Nothing)
                Else
                    OnSplitSelectedNote(sender, Nothing)
                End If
                e.Handled = True
            End If
            If e.Key = Key.J Then OnMergeSelectedNotes(sender, Nothing) : e.Handled = True
            If e.Key = Key.A Then OnSelectAll(sender, Nothing) : e.Handled = True
            If e.Key = Key.S Then OnSaveProject(sender, Nothing) : e.Handled = True
        ElseIf e.Key = Key.Up Then
            NudgeSelectedNotes(0, If((Keyboard.Modifiers And ModifierKeys.Shift) = ModifierKeys.Shift, 12, 1)) : e.Handled = True
        ElseIf e.Key = Key.Down Then
            NudgeSelectedNotes(0, If((Keyboard.Modifiers And ModifierKeys.Shift) = ModifierKeys.Shift, -12, -1)) : e.Handled = True
        ElseIf e.Key = Key.Left Then
            NudgeSelectedNotes(-Math.Max(30L, CLng(_snapTicks)), 0) : e.Handled = True
        ElseIf e.Key = Key.Right Then
            NudgeSelectedNotes(Math.Max(30L, CLng(_snapTicks)), 0) : e.Handled = True
        ElseIf e.Key = Key.Delete OrElse e.Key = Key.Back Then
            OnDeleteSelected(sender, Nothing) : e.Handled = True
        ElseIf e.Key = Key.Tab Then
            If _showAudioEditor Then
                OnBackFromAudioEditor(sender, Nothing)
            Else
                SetArrangementViewVisible(Not _showArrangementView)
            End If
            e.Handled = True
        ElseIf e.Key = Key.Space Then
            ' Unified Play / Render / Pause
            OnPlayClick(sender, Nothing)
            e.Handled = True
        ElseIf e.Key = Key.OemPipe Then
            SetNotePropsDrawerVisible(Not _showNotePropsDrawer)
            e.Handled = True
        ElseIf Not _showArrangementView AndAlso Not _showMixerView AndAlso Not _showAudioEditor Then
            Dim isShift = (Keyboard.Modifiers And ModifierKeys.Shift) = ModifierKeys.Shift
            Dim isCtrl = (Keyboard.Modifiers And ModifierKeys.Control) = ModifierKeys.Control
            If isCtrl AndAlso e.Key = Key.D2 Then
                SelectOpenUtauTool(OpenUtauTool.PenPlus) : e.Handled = True
            ElseIf isShift Then
                Select Case e.Key
                    Case Key.D1 : SelectOpenUtauTool(OpenUtauTool.DrawPitch) : e.Handled = True
                    Case Key.D2 : SelectOpenUtauTool(OpenUtauTool.PitchLine) : e.Handled = True
                    Case Key.D3 : SelectOpenUtauTool(OpenUtauTool.PitchSCurve) : e.Handled = True
                    Case Key.D4 : SelectOpenUtauTool(OpenUtauTool.PitchSine) : e.Handled = True
                    Case Key.D5 : SelectOpenUtauTool(OpenUtauTool.PitchSmoothen) : e.Handled = True
                End Select
            Else
                Select Case e.Key
                    Case Key.D1 : SelectOpenUtauTool(OpenUtauTool.Cursor) : e.Handled = True
                    Case Key.D2 : SelectOpenUtauTool(If(_penIsPlus, OpenUtauTool.PenPlus, OpenUtauTool.Pen)) : e.Handled = True
                    Case Key.D3 : SelectOpenUtauTool(OpenUtauTool.Eraser) : e.Handled = True
                    Case Key.D4 : SelectOpenUtauTool(OpenUtauTool.Knife) : e.Handled = True
                    Case Key.D5 : SelectOpenUtauTool(OpenUtauTool.PitchPoint) : e.Handled = True
                    Case Key.T : If TglBarTips IsNot Nothing Then TglBarTips.IsChecked = Not _showTips : OnToolbarToggleTips(sender, Nothing) : e.Handled = True
                    Case Key.U : If TglBarVib IsNot Nothing Then TglBarVib.IsChecked = Not _showVibratoBadges : OnToolbarToggleVib(sender, Nothing) : e.Handled = True
                    Case Key.I : If TglBarPitch IsNot Nothing Then TglBarPitch.IsChecked = Not _showPitchOverlay : OnToolbarTogglePitch(sender, Nothing) : e.Handled = True
                    Case Key.R : If TglBarFinalPitch IsNot Nothing Then TglBarFinalPitch.IsChecked = Not _showFinalPitch : OnToolbarToggleFinalPitch(sender, Nothing) : e.Handled = True
                    Case Key.W, Key.O : If TglBarWave IsNot Nothing Then TglBarWave.IsChecked = Not _showEnvelopeStrip : OnToolbarToggleWavePh(sender, Nothing) : e.Handled = True
                    Case Key.L : If TglBarExpr IsNot Nothing Then TglBarExpr.IsChecked = Not _showExpressionLane : OnToolbarToggleExpr(sender, Nothing) : e.Handled = True
                    Case Key.Y : If TglBarTone IsNot Nothing Then TglBarTone.IsChecked = Not _playToneOnEdit : OnToolbarTogglePlayTone(sender, Nothing) : e.Handled = True
                    Case Key.P : OnCycleSnapClick(sender, Nothing) : e.Handled = True
                End Select
            End If
        End If
    End Sub

    Private Sub SetBrowserVisible(visible As Boolean)
        _browserVisible = visible
        BrowserColumn.Width = If(visible, New GridLength(285), New GridLength(0))
        BrowserPanel.Visibility = If(visible, Visibility.Visible, Visibility.Collapsed)
        TglBrowser.IsChecked = visible
        MenuShowBrowser.IsChecked = visible
    End Sub

    Private Sub OnToggleBrowser(sender As Object, e As RoutedEventArgs)
        SetBrowserVisible(MenuShowBrowser.IsChecked)
    End Sub

    Private Sub OnToggleBrowserButton(sender As Object, e As RoutedEventArgs)
        SetBrowserVisible(Boolean.Equals(TglBrowser.IsChecked, True))
    End Sub

    Private Sub ApplyTheme(dark As Boolean)
        _isDarkTheme = dark
        _settings.IsDarkTheme = dark
        _settings.Save()
        Background = New SolidColorBrush(If(dark, Color.FromRgb(&H1E, &H1E, &H1E), Color.FromRgb(&HF0, &HF0, &HF2)))
        ControlBarBorder.Background = New SolidColorBrush(If(dark, Color.FromRgb(&H25, &H25, &H26), Color.FromRgb(&HE5, &HE7, &HEC)))
        DetailBorder.Background = New SolidColorBrush(If(dark, Color.FromRgb(&H25, &H25, &H26), Color.FromRgb(&HE8, &HEA, &HEF)))
        TrackStripBorder.Background = New SolidColorBrush(If(dark, Color.FromRgb(&H25, &H25, &H26), Color.FromRgb(&HE8, &HEA, &HEF)))
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub SetArrangementViewVisible(showArrange As Boolean)
        _showAudioEditor = False
        _showMixerView = False
        AudioEditorHost.Visibility = Visibility.Collapsed
        If MixerViewHost IsNot Nothing Then MixerViewHost.Visibility = Visibility.Collapsed
        If TabArrangerBtn IsNot Nothing Then TabArrangerBtn.IsChecked = True
        If TabMixerBtn IsNot Nothing Then TabMixerBtn.IsChecked = False
        _showArrangementView = showArrange
        TglArrange.IsChecked = showArrange
        MenuArrangeView.IsChecked = showArrange
        ArrangementHost.Visibility = If(showArrange, Visibility.Visible, Visibility.Collapsed)
        CanvasHost.Visibility = If(showArrange, Visibility.Collapsed, Visibility.Visible)
        LyricInputBar.Visibility = Visibility.Collapsed
        ' Always collapse legacy right track sidebar (full-width Arranger & Edit Notes!)
        If RightSidebarColumn IsNot Nothing Then
            RightSidebarColumn.Width = New GridLength(0)
            TrackStripBorder.Visibility = Visibility.Collapsed
        End If
        UpdateHorizontalScrollRanges()
        If showArrange Then
            _showArrangerLane = True ' Static Arranger lane stays pinned visible in Arranger View
            RefreshArrangerHeaderComboOverlay()
            ArrangementCanvas.InvalidateVisual()
            TxtStatus.Text = "Arranger — right-click Arranger lane to add/rename/group sections, Drag to reorder grouped parts."
        Else
            RefreshArrangerHeaderComboOverlay()
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnToggleArrangeView(sender As Object, e As RoutedEventArgs)
        SetArrangementViewVisible(Boolean.Equals(TglArrange.IsChecked, True))
    End Sub

    Private Sub OnToggleArrangeMenu(sender As Object, e As RoutedEventArgs)
        SetArrangementViewVisible(MenuArrangeView.IsChecked)
    End Sub

    Private Sub OpenPartInPianoRoll(track As UtatteTrack, partRef As NoteGroupRef)
        _activeTrack = track
        _selectedPartRef = partRef
        _activeGroup = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = partRef.GroupId)
        If _activeGroup Is Nothing Then Return
        _selectedNotes.Clear()
        _primaryNote = Nothing
        LyricLaneService.SyncLanesFromExistingNotes(_activeGroup)
        If String.IsNullOrWhiteSpace(_activeGroup.RawLyricsText) Then
            _activeGroup.RawLyricsText = LyricLaneService.RebuildRawLyricsText(_activeGroup)
        End If
        TxtQuickLyrics.Text = _activeGroup.RawLyricsText
        RefreshEditNotesSidebar()
        If _activeGroup.Notes.Count > 0 Then SelectSingleNote(_activeGroup.Notes(0))

        Dim pIdx = PhonemizerRegistry.All.ToList().FindIndex(Function(p) String.Equals(p.Id, track.PhonemizerId, StringComparison.OrdinalIgnoreCase))
        If pIdx >= 0 Then
            CmbPhonemizer.SelectedIndex = pIdx
            _activePhonemizer = PhonemizerRegistry.All(pIdx)
        End If
        ChkFreezePhonemes.IsChecked = track.FreezePhonemes
        CmbPitchMode.SelectedIndex = If(_activeGroup.PitchMode = PitchMode.Mode1, 1, 0)
        RebuildTrackListUi()
        UpdateActiveEngineSummary()
        PopulateInspector()
        RefreshOpenUtauPhonemesAsync()
        SetArrangementViewVisible(False)
        TxtStatus.Text = $"Editing '{track.Name} › {_activeGroup.Name}' (press Tab or click Tracks to return)."
    End Sub

    ' ═══ DAW Multi-Track Arrangement Canvas ════════════════════════
    Private Function ArrangeTickToX(tick As Double, headerW As Single) As Single
        Return headerW + CSng((tick - _arrangeScrollTicks) * _arrangePixelsPerTick)
    End Function

    Private Function ArrangeXToTick(x As Single, headerW As Single) As Double
        Return _arrangeScrollTicks + ((x - headerW) / _arrangePixelsPerTick)
    End Function

    Private Function GetPartDurationTicks(grp As NoteGroup, Optional gRef As NoteGroupRef = Nothing) As Long
        If gRef IsNot Nothing AndAlso gRef.LengthTicks > 0 Then Return gRef.LengthTicks
        If grp Is Nothing OrElse grp.Notes.Count = 0 Then Return 1920L ' 1 bar default
        Dim maxEnd = grp.Notes.Max(Function(n) n.Position + Math.Max(120L, n.Duration))
        Return Math.Max(960L, CLng(Math.Ceiling(maxEnd / 480.0)) * 480L)
    End Function

    Private Sub OnArrangementMouseDown(sender As Object, e As MouseButtonEventArgs)
        Dim dpi = VisualTreeHelper.GetDpi(ArrangementCanvas)
        Dim scale = Math.Max(1.0F, CSng(dpi.DpiScaleY))
        Dim pxX = CSng(e.GetPosition(ArrangementCanvas).X * dpi.DpiScaleX)
        Dim pxY = CSng(e.GetPosition(ArrangementCanvas).Y * dpi.DpiScaleY)
        Dim headerW = ArrangeHeaderWidthDip * scale
        Dim arrangerH = GetArrangerLaneHeight(scale)
        Dim rulerH = ArrangeRulerHeightDip * scale
        Dim tracksTop = arrangerH + rulerH
        Dim trackH = ArrangeTrackHeightDip * scale

        ' ── Top Studio One–style Arranger Lane ──
        If pxY < arrangerH Then
            If pxX < headerW Then Return
            Dim clickTick = Math.Max(0.0, ArrangeXToTick(pxX, headerW))
            Dim hitSec = _project.ArrangerSections.FirstOrDefault(Function(s) clickTick >= s.StartTick AndAlso clickTick <= s.StartTick + s.DurationTicks)
            If hitSec IsNot Nothing Then
                _selectedArrangerSection = hitSec
                Dim rightEdgeX = ArrangeTickToX(hitSec.StartTick + hitSec.DurationTicks, headerW)
                _dragArrangerSection = hitSec
                _dragArrangerResize = (Math.Abs(pxX - rightEdgeX) <= 9.0F * scale)
                _dragArrangerOrigStart = hitSec.StartTick
                _dragArrangerOrigDur = hitSec.DurationTicks
                _dragArrangerStartX = pxX
                _dragArrangerDropTick = -1
                _dragArrangerDuplicate = (Keyboard.Modifiers And ModifierKeys.Alt) = ModifierKeys.Alt
                SeekPlayheadToAbsoluteTick(hitSec.StartTick)
                ArrangementCanvas.CaptureMouse()
                Return
            ElseIf e.ClickCount = 2 Then
                Dim baseName = "Chorus"
                If ShowAddOrEditSectionDialog(Nothing, baseName) Then
                    UpdateHorizontalScrollRanges()
                    ArrangementCanvas.InvalidateVisual()
                End If
                Return
            End If
            Return
        End If

        ' ── Bar Ruler: seek playhead ──
        If pxY < tracksTop Then
            If pxX >= headerW Then
                SeekPlayheadToAbsoluteTick(SnapArrangerTick(CLng(Math.Max(0, ArrangeXToTick(pxX, headerW)))))
            End If
            Return
        End If

        Dim relY = (pxY - tracksTop) + _arrangeScrollY
        Dim trackIdx = CInt(Math.Floor(relY / trackH))

        ' Clicking "+ Add Vocal Track", "+ Add Audio Track", or "+ Add UST Track" rows below tracks
        If trackIdx >= _project.Tracks.Count AndAlso pxX <= headerW Then
            Dim addBaseY = _project.Tracks.Count * trackH
            Dim addRowH = 34.0F * scale
            If relY >= addBaseY AndAlso relY < addBaseY + addRowH Then
                OnAddVocalTrack(sender, Nothing)
                ArrangementCanvas.InvalidateVisual()
                Return
            ElseIf relY >= addBaseY + addRowH AndAlso relY < addBaseY + (addRowH * 2.0F) Then
                OnImportAudioTrack(sender, Nothing)
                ArrangementCanvas.InvalidateVisual()
                Return
            ElseIf relY >= addBaseY + (addRowH * 2.0F) AndAlso relY < addBaseY + (addRowH * 3.0F) Then
                OnImportUstAsTrack(sender, Nothing)
                ArrangementCanvas.InvalidateVisual()
                Return
            End If
        End If
        If trackIdx < 0 OrElse trackIdx >= _project.Tracks.Count Then Return

        Dim tr = _project.Tracks(trackIdx)
        Dim laneTop = tracksTop + (trackIdx * trackH) - _arrangeScrollY

        ' Click inside left track header (select / M / S / inline Singer & Phonemizer dropdowns)
        If pxX < headerW Then
            Dim btnSize = 21.0F * scale
            Dim muteRect As New SKRect(headerW - (52.0F * scale), laneTop + (7.0F * scale), headerW - (52.0F * scale) + btnSize, laneTop + (7.0F * scale) + btnSize)
            Dim soloRect As New SKRect(headerW - (27.0F * scale), laneTop + (7.0F * scale), headerW - (27.0F * scale) + btnSize, laneTop + (7.0F * scale) + btnSize)
            If muteRect.Contains(pxX, pxY) Then
                tr.IsMuted = Not tr.IsMuted
                RebuildTrackListUi()
                If _showMixerConsole Then RebuildMixerUi()
                ArrangementCanvas.InvalidateVisual()
                Return
            ElseIf soloRect.Contains(pxX, pxY) Then
                tr.IsSolo = Not tr.IsSolo
                RebuildTrackListUi()
                If _showMixerConsole Then RebuildMixerUi()
                ArrangementCanvas.InvalidateVisual()
                Return
            End If

            ' Inline Singer & Phonemizer dropdown hit tests (vocal tracks, shifted right of square character avatar)
            If tr.AudioClips.Count = 0 Then
                Dim avatarW = trackH
                Dim dropLeft = avatarW + (8.0F * scale)
                Dim dropRight = headerW - (10.0F * scale)
                Dim singerRect As New SKRect(dropLeft, laneTop + (34.0F * scale), dropRight, laneTop + (55.0F * scale))
                Dim phonoRect As New SKRect(dropLeft, laneTop + (59.0F * scale), dropRight, laneTop + (80.0F * scale))
                If singerRect.Contains(pxX, pxY) Then
                    SelectActiveTrack(tr)
                    ShowTrackSingerPickerMenu(tr)
                    Return
                ElseIf phonoRect.Contains(pxX, pxY) Then
                    SelectActiveTrack(tr)
                    ShowTrackPhonemizerPickerMenu(tr)
                    Return
                End If
            End If

            SelectActiveTrack(tr)
            ArrangementCanvas.InvalidateVisual()
            Return
        End If

        ' Hit-test instrumental audio clips for horizontal dragging or right-edge resizing
        For Each audioClip In tr.AudioClips
            Dim ticksPerSecClip = (_project.Tempo * 480.0) / 60.0
            Dim durSec = If(audioClip.DurationSeconds > 0.1, audioClip.DurationSeconds, MidiImportService.GetAudioDurationSeconds(audioClip.FilePath))
            If durSec > 0.1 Then audioClip.DurationSeconds = durSec
            Dim clipTicks = If(durSec > 0.1, CLng(Math.Round(durSec * ticksPerSecClip)), 16L * 480L)
            Dim ax = ArrangeTickToX(audioClip.PositionTicks, headerW)
            Dim aw = Math.Max(40.0F * scale, clipTicks * _arrangePixelsPerTick)
            If pxX >= ax AndAlso pxX <= ax + aw Then
                If e.ClickCount = 2 Then
                    OpenAudioClipEditor(tr, audioClip)
                    Return
                End If
                PushUndo()
                _dragAudioClip = audioClip
                _dragPartRef = Nothing
                _dragPartOrigPos = audioClip.PositionTicks
                _dragAudioOrigDurSec = Math.Max(0.1, durSec)
                _dragPartResize = (pxX >= ax + aw - (10.0F * scale))
                _dragPartStartX = pxX
                ArrangementCanvas.CaptureMouse()
                Return
            End If
        Next

        ' Hit-test vocal parts on this track (move or right-edge resize!)
        For Each gRef In tr.GroupRefs
            Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gRef.GroupId)
            Dim curDur = GetPartDurationTicks(grp, gRef)
            Dim x = ArrangeTickToX(gRef.Position, headerW)
            Dim w = Math.Max(28.0F * scale, curDur * _arrangePixelsPerTick)
            If pxX >= x AndAlso pxX <= x + w Then
                _selectedPartRef = gRef
                If e.ClickCount = 2 Then
                    OpenPartInPianoRoll(tr, gRef)
                    Return
                End If
                PushUndo()
                _dragPartRef = gRef
                _dragAudioClip = Nothing
                _dragPartOrigPos = gRef.Position
                _dragPartOrigDur = curDur
                _dragPartResize = (pxX >= x + w - (10.0F * scale))
                _dragPartStartX = pxX
                _activeTrack = tr
                If grp IsNot Nothing Then _activeGroup = grp
                RebuildTrackListUi()
                ArrangementCanvas.CaptureMouse()
                ArrangementCanvas.InvalidateVisual()
                Return
            End If
        Next

        ' Double-click empty lane space on a vocal track creates a brand-new vocal Part (never on audio tracks!)
        If e.ClickCount = 2 AndAlso tr.AudioClips.Count = 0 Then
            PushUndo()
            Dim startTick = SnapArrangerTick(CLng(Math.Floor(ArrangeXToTick(pxX, headerW))))
            Dim newGroup As New NoteGroup With {.Name = $"Part {tr.GroupRefs.Count + 1}"}
            _project.NoteGroups.Add(newGroup)
            Dim newRef As New NoteGroupRef With {.GroupId = newGroup.Id, .Position = startTick}
            tr.GroupRefs.Add(newRef)
            _selectedPartRef = newRef
            OpenPartInPianoRoll(tr, newRef)
        Else
            SelectActiveTrack(tr)
            _selectedPartRef = Nothing
            ArrangementCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnArrangementMouseMove(sender As Object, e As MouseEventArgs)
        Dim dpi = VisualTreeHelper.GetDpi(ArrangementCanvas)
        Dim pxX = CSng(e.GetPosition(ArrangementCanvas).X * dpi.DpiScaleX)
        Dim scale = Math.Max(1.0F, CSng(dpi.DpiScaleY))
        Dim headerW = ArrangeHeaderWidthDip * scale

        If _dragArrangerSection IsNot Nothing Then
            _dragArrangerDuplicate = (Keyboard.Modifiers And ModifierKeys.Alt) = ModifierKeys.Alt
            If _dragArrangerResize Then
                Dim dTicks = CLng(Math.Round((pxX - _dragArrangerStartX) / _arrangePixelsPerTick))
                Dim rawDur = _dragArrangerOrigDur + dTicks
                _dragArrangerSection.DurationTicks = Math.Max(1920L, CLng(Math.Round(rawDur / 1920.0)) * 1920L)
            Else
                Dim dropTick = Math.Max(0.0, ArrangeXToTick(pxX, headerW))
                _dragArrangerDropTick = CLng(Math.Round(dropTick / 1920.0)) * 1920L
            End If
            ArrangementCanvas.InvalidateVisual()
            Return
        End If

        ' Shared Adaptive / Grid snap setting matching Edit Notes
        Dim snap = GetEffectiveSnapTicks(_arrangePixelsPerTick)
        If _dragAudioClip IsNot Nothing Then
            Dim dTicks = CLng(Math.Round((pxX - _dragPartStartX) / _arrangePixelsPerTick))
            If _dragPartResize Then
                Dim tps = (_project.Tempo * 480.0) / 60.0
                Dim dSec = dTicks / Math.Max(1.0, tps)
                _dragAudioClip.DurationSeconds = Math.Max(0.25, _dragAudioOrigDurSec + dSec)
                TxtStatus.Text = $"Audio clip length: {_dragAudioClip.DurationSeconds:F2}s"
            Else
                _dragAudioClip.PositionTicks = SnapArrangerTick(_dragPartOrigPos + dTicks)
            End If
            ArrangementCanvas.InvalidateVisual()
            Return
        End If
        If _dragPartRef IsNot Nothing Then
            Dim dTicks2 = CLng(Math.Round((pxX - _dragPartStartX) / _arrangePixelsPerTick))
            If _dragPartResize Then
                Dim rawLen = _dragPartOrigDur + dTicks2
                Dim newLen = Math.Max(Math.Max(120L, snap), If(snap <= 1L, rawLen, CLng(Math.Round(rawLen / CDbl(snap))) * snap))
                _dragPartRef.LengthTicks = newLen
                TxtStatus.Text = $"Part length: {newLen / Math.Max(480.0, CDbl(_project.Resolution * _project.TimeSigNumerator)):F2} bar(s)"
            Else
                _dragPartRef.Position = SnapArrangerTick(_dragPartOrigPos + dTicks2)
            End If
            ArrangementCanvas.InvalidateVisual()
            Return
        End If

        ' Hover cursor feedback on right edges of parts & audio clips
        Dim pxY = CSng(e.GetPosition(ArrangementCanvas).Y * dpi.DpiScaleY)
        Dim tracksTop = GetArrangerLaneHeight(scale) + (ArrangeRulerHeightDip * scale)
        Dim trackH = ArrangeTrackHeightDip * scale
        Dim onResizeEdge = False
        If pxX >= headerW AndAlso pxY >= tracksTop Then
            Dim tIdx = CInt(Math.Floor(((pxY - tracksTop) + _arrangeScrollY) / trackH))
            If tIdx >= 0 AndAlso tIdx < _project.Tracks.Count Then
                Dim trHover = _project.Tracks(tIdx)
                For Each gRef In trHover.GroupRefs
                    Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gRef.GroupId)
                    Dim rightX = ArrangeTickToX(gRef.Position + GetPartDurationTicks(grp, gRef), headerW)
                    If Math.Abs(pxX - rightX) <= 10.0F * scale Then
                        onResizeEdge = True
                        Exit For
                    End If
                Next
                If Not onResizeEdge Then
                    Dim tps = (_project.Tempo * 480.0) / 60.0
                    For Each ac In trHover.AudioClips
                        Dim rightX = ArrangeTickToX(ac.PositionTicks + (ac.DurationSeconds * tps), headerW)
                        If Math.Abs(pxX - rightX) <= 10.0F * scale Then
                            onResizeEdge = True
                            Exit For
                        End If
                    Next
                End If
            End If
        End If
        ArrangementCanvas.Cursor = If(onResizeEdge, Cursors.SizeWE, Cursors.Arrow)
    End Sub

    Private Sub OnArrangementMouseUp(sender As Object, e As MouseButtonEventArgs)
        If _dragArrangerSection IsNot Nothing Then
            Dim sec = _dragArrangerSection
            Dim dropTick = _dragArrangerDropTick
            Dim wasResize = _dragArrangerResize
            Dim wasDup = _dragArrangerDuplicate OrElse ((Keyboard.Modifiers And ModifierKeys.Alt) = ModifierKeys.Alt)
            _dragArrangerSection = Nothing
            _dragArrangerDropTick = -1
            _dragArrangerResize = False
            _dragArrangerDuplicate = False
            ArrangementCanvas.ReleaseMouseCapture()

            If wasResize Then
                PushUndo()
                UpdateHorizontalScrollRanges()
                TxtStatus.Text = $"Resized '{sec.Name}' to {sec.DurationTicks \ 1920L} bar(s)."
            ElseIf dropTick >= 0 AndAlso (wasDup OrElse dropTick <> sec.StartTick) Then
                PushUndo()
                If wasDup Then
                    Dim cloned = ArrangerService.DuplicateSectionAndContents(_project, sec.Id, dropTick)
                    _selectedArrangerSection = cloned
                    TxtStatus.Text = $"Duplicated '{sec.Name}' (with parts & audio) at bar {(dropTick \ 1920L) + 1}."
                Else
                    ArrangerService.MoveSectionAndContents(_project, sec.Id, dropTick)
                    TxtStatus.Text = $"Moved '{sec.Name}' (with parts & audio) to bar {(dropTick \ 1920L) + 1}."
                End If
                UpdateHorizontalScrollRanges()
            End If
            ArrangementCanvas.InvalidateVisual()
            Return
        End If

        If _dragPartRef IsNot Nothing OrElse _dragAudioClip IsNot Nothing Then
            _dragPartRef = Nothing
            _dragAudioClip = Nothing
            _dragPartResize = False
            ArrangementCanvas.ReleaseMouseCapture()
            ArrangementCanvas.Cursor = Cursors.Arrow
            UpdateHorizontalScrollRanges()
        End If
    End Sub

    Private Sub OnArrangementMouseWheel(sender As Object, e As MouseWheelEventArgs)
        Dim mods = Keyboard.Modifiers
        If (mods And ModifierKeys.Control) = ModifierKeys.Control Then
            Dim zoomFactor = CSng(Math.Pow(1.0012, e.Delta))
            _arrangePixelsPerTick = Math.Clamp(_arrangePixelsPerTick * zoomFactor, 0.025F, 0.45F)
            ArrangementCanvas.InvalidateVisual()
        ElseIf (mods And ModifierKeys.Shift) = ModifierKeys.Shift Then
            ScrollArrangementHorizontal(-e.Delta)
        Else
            ScrollArrangementVertical(e.Delta)
        End If
        e.Handled = True
    End Sub

    Private Shared Sub DrawTextEllipsis(canvas As SKCanvas, text As String, x As Single, y As Single, maxWidth As Single, paint As SKPaint)
        If String.IsNullOrEmpty(text) OrElse maxWidth <= 4 Then Return
        If paint.MeasureText(text) <= maxWidth Then
            canvas.DrawText(text, x, y, paint)
            Return
        End If
        Const ellipsis As String = "…"
        Dim avail = maxWidth - paint.MeasureText(ellipsis)
        If avail <= 0 Then Return
        Dim len = text.Length
        While len > 1 AndAlso paint.MeasureText(text.Substring(0, len)) > avail
            len -= 1
        End While
        canvas.DrawText(text.Substring(0, len) & ellipsis, x, y, paint)
    End Sub

    Private Sub OnPaintArrangement(sender As Object, e As SKPaintSurfaceEventArgs)
        Dim canvas = e.Surface.Canvas
        Dim width = e.Info.Width
        Dim height = e.Info.Height
        Dim scale = GetDpiScale()
        Dim headerW = ArrangeHeaderWidthDip * scale
        Dim arrangerH = GetArrangerLaneHeight(scale)
        Dim rulerH = ArrangeRulerHeightDip * scale
        Dim tracksTop = arrangerH + rulerH
        Dim trackH = ArrangeTrackHeightDip * scale

        canvas.Clear(New SKColor(&H1E, &H1E, &H1E))

        Using fill As New SKPaint With {.Style = SKPaintStyle.Fill, .IsAntialias = True},
              stroke As New SKPaint With {.Style = SKPaintStyle.Stroke, .StrokeWidth = 1.0F * scale, .IsAntialias = True},
              txt As New SKPaint With {.Color = New SKColor(&HE0, &HE0, &HE0), .TextSize = 11.2F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
              subTxt As New SKPaint With {.Color = New SKColor(&H92, &H92, &H98), .TextSize = 9.8F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
              barPaint As New SKPaint With {.Color = New SKColor(&H38, &H38, &H3D), .StrokeWidth = 1.0F},
              beatPaint As New SKPaint With {.Color = New SKColor(&H26, &H26, &H29), .StrokeWidth = 1.0F}

            ' ── Studio One–style Top Arranger Lane ──
            If arrangerH > 0.5F Then
                fill.Color = New SKColor(&H20, &H20, &H23)
                canvas.DrawRect(0, 0, width, arrangerH, fill)
                fill.Color = New SKColor(&H27, &H27, &H2A)
                canvas.DrawRect(0, 0, headerW, arrangerH, fill)
                txt.Color = New SKColor(&HD4, &HD4, &HD8)
                canvas.DrawText("Arranger", 12.0F * scale, arrangerH * 0.66F, txt)

                canvas.Save()
                canvas.ClipRect(New SKRect(headerW, 0, width, arrangerH))
                If _project.ArrangerSections.Count = 0 Then
                    subTxt.Color = New SKColor(&H6E, &H6E, &H76)
                    canvas.DrawText("Double-click to add song section (Intro / Verse / Chorus / Bridge / Outro)", headerW + 10.0F * scale, arrangerH * 0.65F, subTxt)
                End If
                For Each sec In _project.ArrangerSections
                    Dim sx = ArrangeTickToX(sec.StartTick, headerW)
                    Dim sw = Math.Max(24.0F * scale, CSng(sec.DurationTicks * _arrangePixelsPerTick))
                    Dim sRect As New SKRect(sx + 1.0F, 2.0F * scale, sx + sw - 1.0F, arrangerH - 2.0F * scale)
                    Dim secColor As New SKColor(&H3B, &HA6, &HD9)
                    SKColor.TryParse(sec.ColorHex, secColor)
                    fill.Color = secColor
                    canvas.DrawRoundRect(New SKRoundRect(sRect, 2.0F * scale, 2.0F * scale), fill)

                    If sec Is _selectedArrangerSection Then
                        stroke.Color = SKColors.White
                        stroke.StrokeWidth = 1.4F * scale
                        canvas.DrawRoundRect(New SKRoundRect(sRect, 2.0F * scale, 2.0F * scale), stroke)
                    End If

                    txt.Color = New SKColor(&H12, &H12, &H14)
                    DrawTextEllipsis(canvas, sec.Name, sRect.Left + 8.0F * scale, sRect.Bottom - 7.5F * scale, sRect.Width - 16.0F * scale, txt)
                Next
                canvas.Restore()
                canvas.DrawLine(0, arrangerH, width, arrangerH, barPaint)
                subTxt.Color = New SKColor(&H92, &H92, &H98)
            End If

            ' ── Bar Ruler ──
            Dim ticksPerBeat = Math.Max(120L, CLng(_project.Resolution))
            Dim beatsPerBar = Math.Max(1, _project.TimeSigNumerator)
            Dim ticksPerBar = ticksPerBeat * beatsPerBar
            Dim effGridTicks = GetEffectiveSnapTicks(_arrangePixelsPerTick)

            fill.Color = New SKColor(&H25, &H25, &H26)
            canvas.DrawRect(0, arrangerH, width, rulerH, fill)
            canvas.DrawText($"{_project.Tempo:0.##} BPM · {_project.TimeSigNumerator}/{_project.TimeSigDenominator}", 10.0F * scale, arrangerH + 16.0F * scale, subTxt)

            Dim firstTickVis = Math.Max(0L, CLng(Math.Floor(_arrangeScrollTicks / CDbl(ticksPerBar))) * ticksPerBar)
            Dim lastTick = ArrangeXToTick(width, headerW)
            Dim gt = firstTickVis
            While gt <= lastTick
                Dim x = ArrangeTickToX(gt, headerW)
                Dim isBar = (gt Mod ticksPerBar = 0)
                If isBar AndAlso x >= headerW Then
                    canvas.DrawLine(x, arrangerH, x, tracksTop, barPaint)
                    canvas.DrawText($"{(gt \ ticksPerBar) + 1}", x + 5.0F * scale, arrangerH + 16.0F * scale, subTxt)
                End If
                gt += ticksPerBar
            End While
            canvas.DrawLine(0, tracksTop, width, tracksTop, barPaint)

            ' ── Track Lanes & Headers (with real WPF ComboBox overlay on vocal tracks) ──
            For i = 0 To _project.Tracks.Count - 1
                Dim tr = _project.Tracks(i)
                Dim topY = tracksTop + (i * trackH) - _arrangeScrollY
                If topY + trackH < tracksTop OrElse topY > height Then Continue For
                Dim isSelected = (tr Is _activeTrack)
                Dim trackColor As New SKColor(&HE0, &H52, &H8A)
                SKColor.TryParse(tr.ColorHex, trackColor)

                ' Timeline lane background
                fill.Color = If(i Mod 2 = 0, New SKColor(&H1E, &H1E, &H1E), New SKColor(&H22, &H22, &H25))
                canvas.DrawRect(headerW, topY, width - headerW, trackH, fill)

                ' Draw Arranger grid ON TOP of lane background (behind clips/parts!) matching Adaptive/Grid setting
                Using subGridPaint As New SKPaint With {.Color = New SKColor(&H2A, &H2A, &H2E), .StrokeWidth = 1.0F}
                    canvas.Save()
                    canvas.ClipRect(New SKRect(headerW, topY, width, topY + trackH))
                    Dim gridStep = If(effGridTicks <= 1L, ticksPerBeat, Math.Max(60L, effGridTicks))
                    Dim startG = Math.Max(0L, CLng(Math.Floor(_arrangeScrollTicks / CDbl(gridStep))) * gridStep)
                    Dim curG = startG
                    While curG <= lastTick
                        Dim gx = ArrangeTickToX(curG, headerW)
                        If gx >= headerW Then
                            If curG Mod ticksPerBar = 0 Then
                                canvas.DrawLine(gx, topY, gx, topY + trackH, barPaint)
                            ElseIf curG Mod ticksPerBeat = 0 Then
                                canvas.DrawLine(gx, topY, gx, topY + trackH, beatPaint)
                            Else
                                canvas.DrawLine(gx, topY, gx, topY + trackH, subGridPaint)
                            End If
                        End If
                        curG += gridStep
                    End While
                    canvas.Restore()
                End Using

                canvas.DrawLine(0, topY + trackH, width, topY + trackH, barPaint)

                ' Left track header card (OpenUtau layout: square character avatar on left + flat square dropdowns on right)
                Dim isAudioTrack = (tr.AudioClips.Count > 0)
                Dim avatarW = If(isAudioTrack, 0.0F, trackH)
                Dim contentLeft = If(isAudioTrack, 12.0F * scale, avatarW + (8.0F * scale))

                fill.Color = If(isSelected, New SKColor(&H30, &H30, &H36), New SKColor(&H25, &H25, &H28))
                canvas.DrawRect(0, topY, headerW, trackH, fill)

                If Not isAudioTrack Then
                    Dim vbForAvatar = _singers.FirstOrDefault(Function(s) String.Equals(s.Id, tr.VoicebankId, StringComparison.OrdinalIgnoreCase))
                    Dim avatarRect As New SKRect(0, topY, avatarW, topY + trackH - 1.0F)
                    DrawSingerAvatar(canvas, vbForAvatar, avatarRect, trackColor)
                    stroke.Color = New SKColor(&H14, &H14, &H16)
                    stroke.StrokeWidth = 1.0F
                    canvas.DrawLine(avatarW, topY, avatarW, topY + trackH, stroke)
                Else
                    fill.Color = trackColor
                    canvas.DrawRect(0, topY, 4.0F * scale, trackH, fill)
                End If

                ' Track number badge overlaid in top-left corner (exact OpenUtau style)
                fill.Color = trackColor
                Dim badgeX = If(isAudioTrack, 12.0F * scale, 2.0F * scale)
                Dim badgeY = If(isAudioTrack, topY + 8.0F * scale, topY + 2.0F * scale)
                canvas.DrawRoundRect(New SKRoundRect(New SKRect(badgeX, badgeY, badgeX + 19.0F * scale, badgeY + 18.0F * scale), 2 * scale, 2 * scale), fill)
                txt.Color = SKColors.White
                canvas.DrawText($"{i + 1}", badgeX + 6.0F * scale, badgeY + 13.0F * scale, txt)

                ' Track name & standard flat legacy square dropdowns
                canvas.Save()
                canvas.ClipRect(New SKRect(contentLeft - 2.0F, topY, headerW - 4.0F * scale, topY + trackH))
                txt.Color = New SKColor(&HE8, &HE8, &HEC)
                Dim nameX = If(isAudioTrack, 37.0F * scale, contentLeft)
                DrawTextEllipsis(canvas, tr.Name, nameX, topY + 21.0F * scale, headerW - nameX - (58.0F * scale), txt)

                If isAudioTrack Then
                    subTxt.Color = New SKColor(&H8C, &HC0, &HE8)
                    DrawTextEllipsis(canvas, "Audio Track · double-click clip to edit", 12.0F * scale, topY + 52.0F * scale, headerW - (22.0F * scale), subTxt)
                Else
                    ' Real WPF ComboBox controls are hosted in ArrangeHeadersOverlay (exact same control as top-bar GRID!)
                    ' Skip SkiaSharp fake boxes here so there is zero double-render.
                End If
                canvas.Restore()
                subTxt.Color = New SKColor(&H92, &H92, &H98)

                ' M / S buttons inside header
                Dim btnSize = 21.0F * scale
                Dim muteRect As New SKRect(headerW - (52.0F * scale), topY + (7.0F * scale), headerW - (52.0F * scale) + btnSize, topY + (7.0F * scale) + btnSize)
                Dim soloRect As New SKRect(headerW - (27.0F * scale), topY + (7.0F * scale), headerW - (27.0F * scale) + btnSize, topY + (7.0F * scale) + btnSize)
                fill.Color = If(tr.IsMuted, New SKColor(&HD1, &H86, &H16), New SKColor(&H34, &H34, &H3A))
                canvas.DrawRoundRect(New SKRoundRect(muteRect, 2 * scale, 2 * scale), fill)
                fill.Color = If(tr.IsSolo, New SKColor(&H00, &H7A, &HCC), New SKColor(&H34, &H34, &H3A))
                canvas.DrawRoundRect(New SKRoundRect(soloRect, 2 * scale, 2 * scale), fill)
                txt.Color = SKColors.White
                canvas.DrawText("M", muteRect.Left + 5.5F * scale, muteRect.Bottom - 6.0F * scale, txt)
                canvas.DrawText("S", soloRect.Left + 6.5F * scale, soloRect.Bottom - 6.0F * scale, txt)

                ' Draw instrumental audio clips
                canvas.Save()
                canvas.ClipRect(New SKRect(headerW, topY, width, topY + trackH))
                For Each audioClip In tr.AudioClips
                    Dim ticksPerSecClip = (_project.Tempo * 480.0) / 60.0
                    Dim durSec = If(audioClip.DurationSeconds > 0.1, audioClip.DurationSeconds, MidiImportService.GetAudioDurationSeconds(audioClip.FilePath))
                    If durSec > 0.1 Then audioClip.DurationSeconds = durSec
                    Dim clipTicks = If(durSec > 0.1, durSec * ticksPerSecClip, 16.0 * 480.0)
                    Dim x = ArrangeTickToX(audioClip.PositionTicks, headerW)
                    Dim w = Math.Max(40.0F * scale, CSng(clipTicks * _arrangePixelsPerTick))
                    Dim clipRect As New SKRect(x, topY + 6 * scale, x + w, topY + trackH - 6 * scale)
                    fill.Color = New SKColor(&H23, &H4E, &H6E)
                    canvas.DrawRoundRect(New SKRoundRect(clipRect, 3 * scale, 3 * scale), fill)
                    Dim peaks As Single() = Nothing
                    If _waveformCache.TryGetValue(audioClip.FilePath, peaks) AndAlso peaks.Length > 0 Then
                        Dim fileTotalSec = Math.Max(0.1, MidiImportService.GetAudioDurationSeconds(audioClip.FilePath))
                        Dim startFrac = Math.Clamp((audioClip.TrimStartMs / 1000.0) / fileTotalSec, 0.0, 1.0)
                        Dim endFrac = Math.Clamp(startFrac + (durSec / fileTotalSec), startFrac, 1.0)
                        Dim midY = (clipRect.Top + clipRect.Bottom) * 0.5F
                        Dim maxH = clipRect.Height * 0.42F
                        Dim visLeft = Math.Max(clipRect.Left, headerW)
                        Dim visRight = Math.Min(clipRect.Right, CSng(width))
                        Dim colStep = Math.Max(1.0F, 1.25F * scale)
                        Dim clipW = Math.Max(1.0F, clipRect.Width)

                        stroke.Color = New SKColor(&H80, &HC4, &HF8, 210)
                        stroke.StrokeWidth = Math.Max(1.0F, 1.1F * scale)
                        Dim wx = visLeft
                        While wx <= visRight
                            Dim frac0 = Math.Clamp((wx - clipRect.Left) / clipW, 0.0F, 1.0F)
                            Dim frac1 = Math.Clamp(((wx + colStep) - clipRect.Left) / clipW, frac0, 1.0F)
                            Dim b0 = Math.Clamp(CInt(Math.Floor((startFrac + frac0 * (endFrac - startFrac)) * peaks.Length)), 0, peaks.Length - 1)
                            Dim b1 = Math.Clamp(CInt(Math.Ceiling((startFrac + frac1 * (endFrac - startFrac)) * peaks.Length)), b0, peaks.Length - 1)
                            Dim maxAmp = 0.0F
                            For bi = b0 To b1
                                If peaks(bi) > maxAmp Then maxAmp = peaks(bi)
                            Next
                            Dim amp = maxAmp * maxH
                            If amp >= 0.5F Then
                                canvas.DrawLine(wx, midY - amp, wx, midY + amp, stroke)
                            Else
                                canvas.DrawLine(wx, midY - 0.5F, wx, midY + 0.5F, stroke)
                            End If
                            wx += colStep
                        End While
                    End If
                    ' Mirror curved Fade In/Out darkened masks onto Arranger audio clip
                    Dim clipDurMs = Math.Max(10.0, durSec * 1000.0)
                    If audioClip.FadeInMs > 5.0 OrElse audioClip.FadeOutMs > 5.0 Then
                        Using fadeMask As New SKPaint With {.Color = New SKColor(&H10, &H12, &H16, 155), .Style = SKPaintStyle.Fill},
                              fadeLine As New SKPaint With {.Color = New SKColor(&H80, &HC4, &HF8, 220), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.2F * scale, .IsAntialias = True}
                            If audioClip.FadeInMs > 5.0 Then
                                Dim fiW = CSng(Math.Clamp(audioClip.FadeInMs / clipDurMs, 0.0, 1.0) * clipRect.Width)
                                If fiW >= 3.0F Then
                                    Using mp As New SKPath(), lp As New SKPath()
                                        mp.MoveTo(clipRect.Left, clipRect.Top)
                                        For s = 0 To 16
                                            Dim t = s / 16.0
                                            Dim g = FadeCurveMath.EvaluateFadeGain(t, audioClip.FadeInCurve, audioClip.FadeInTension)
                                            Dim sx = clipRect.Left + CSng(t * fiW)
                                            Dim sy = clipRect.Top + CSng((1.0 - g) * clipRect.Height)
                                            mp.LineTo(sx, sy)
                                            If s = 0 Then lp.MoveTo(sx, sy) Else lp.LineTo(sx, sy)
                                        Next
                                        mp.LineTo(clipRect.Left + fiW, clipRect.Top)
                                        mp.Close()
                                        canvas.DrawPath(mp, fadeMask)
                                        canvas.DrawPath(lp, fadeLine)
                                    End Using
                                End If
                            End If
                            If audioClip.FadeOutMs > 5.0 Then
                                Dim foW = CSng(Math.Clamp(audioClip.FadeOutMs / clipDurMs, 0.0, 1.0) * clipRect.Width)
                                If foW >= 3.0F Then
                                    Dim startX = clipRect.Right - foW
                                    Using mp As New SKPath(), lp As New SKPath()
                                        mp.MoveTo(startX, clipRect.Top)
                                        For s = 0 To 16
                                            Dim t = s / 16.0
                                            Dim g = FadeCurveMath.EvaluateFadeGain(1.0 - t, audioClip.FadeOutCurve, audioClip.FadeOutTension)
                                            Dim sx = startX + CSng(t * foW)
                                            Dim sy = clipRect.Top + CSng((1.0 - g) * clipRect.Height)
                                            mp.LineTo(sx, sy)
                                            If s = 0 Then lp.MoveTo(sx, sy) Else lp.LineTo(sx, sy)
                                        Next
                                        mp.LineTo(clipRect.Right, clipRect.Top)
                                        mp.Close()
                                        canvas.DrawPath(mp, fadeMask)
                                        canvas.DrawPath(lp, fadeLine)
                                    End Using
                                End If
                            End If
                        End Using
                    End If

                    txt.Color = SKColors.White
                    Dim ownerClipSec = ArrangerService.FindOwnerSectionForClip(_project, audioClip.Id)
                    Dim duckActive = (audioClip.Ducking IsNot Nothing AndAlso audioClip.Ducking.Enabled)
                    Dim badgeReserve = If(duckActive, 40.0F * scale, 0.0F)
                    DrawTextEllipsis(canvas, ArrangerService.FormatPartDisplayName(audioClip.Name, ownerClipSec), clipRect.Left + 6 * scale, clipRect.Top + 16 * scale, clipRect.Width - 12 * scale - badgeReserve, txt)
                    If duckActive AndAlso clipRect.Width > 54.0F * scale Then
                        fill.Color = New SKColor(&HD9, &H82, &H2B, 210)
                        Dim bRect As New SKRect(clipRect.Right - 36 * scale, clipRect.Top + 4 * scale, clipRect.Right - 4 * scale, clipRect.Top + 18 * scale)
                        canvas.DrawRoundRect(New SKRoundRect(bRect, 2 * scale, 2 * scale), fill)
                        subTxt.Color = New SKColor(&H14, &H14, &H16)
                        canvas.DrawText("DUCK", bRect.Left + 4 * scale, bRect.Top + 10.5F * scale, subTxt)
                    End If
                Next

                ' Draw vocal parts (NoteGroupRef) with mini-melody preview
                For Each gRef In tr.GroupRefs
                    Dim grp = _project.NoteGroups.FirstOrDefault(Function(g) g.Id = gRef.GroupId)
                    Dim durTicks = GetPartDurationTicks(grp, gRef)
                    Dim noteSpanTicks = Math.Max(1L, GetPartDurationTicks(grp))
                    Dim x = ArrangeTickToX(gRef.Position, headerW)
                    Dim w = Math.Max(32.0F * scale, durTicks * _arrangePixelsPerTick)
                    Dim pRect As New SKRect(x, topY + 6 * scale, x + w, topY + trackH - 6 * scale)
                    Dim isPartSel = (gRef Is _selectedPartRef)

                    fill.Color = New SKColor(trackColor.Red, trackColor.Green, trackColor.Blue, CByte(If(isPartSel, 235, 195)))
                    canvas.DrawRoundRect(New SKRoundRect(pRect, 3 * scale, 3 * scale), fill)

                    ' Mini note melody silhouette clipped neatly inside the resized part bounds
                    If grp IsNot Nothing AndAlso grp.Notes.Count > 0 Then
                        canvas.Save()
                        canvas.ClipRect(pRect)
                        Dim minPitch = grp.Notes.Min(Function(n) n.NoteNum)
                        Dim maxPitch = grp.Notes.Max(Function(n) n.NoteNum)
                        Dim pitchSpan = Math.Max(12, maxPitch - minPitch + 4)
                        fill.Color = New SKColor(255, 255, 255, 185)
                        For Each n In grp.Notes
                            Dim nx = pRect.Left + (n.Position * _arrangePixelsPerTick)
                            Dim nw = Math.Max(3.0F * scale, n.Duration * _arrangePixelsPerTick)
                            Dim pFrac = (n.NoteNum - minPitch + 2) / CSng(pitchSpan)
                            Dim ny = pRect.Bottom - 8 * scale - (pFrac * (pRect.Height - 28 * scale))
                            canvas.DrawRect(nx, ny, nw, 3.0F * scale, fill)
                        Next
                        canvas.Restore()
                    End If

                    txt.Color = SKColors.White
                    Dim ownerPartSec = ArrangerService.FindOwnerSectionForPart(_project, gRef.Id)
                    DrawTextEllipsis(canvas, ArrangerService.FormatPartDisplayName(If(grp?.Name, "Part"), ownerPartSec), pRect.Left + 6 * scale, pRect.Top + 16 * scale, pRect.Width - 12 * scale, txt)
                    If isPartSel Then
                        stroke.Color = SKColors.White
                        stroke.StrokeWidth = 1.6F * scale
                        canvas.DrawRoundRect(New SKRoundRect(pRect, 3 * scale, 3 * scale), stroke)
                    End If
                Next
                canvas.Restore()
            Next

            ' "+ Add Vocal Track", "+ Add Audio Track", & "+ Add UST Track" flush rows underneath tracks
            Dim addY = tracksTop + (_project.Tracks.Count * trackH) - _arrangeScrollY
            Dim addRowH = 34.0F * scale
            If addY < height Then
                fill.Color = New SKColor(&H23, &H23, &H26)
                canvas.DrawRect(0, addY, headerW, addRowH, fill)
                canvas.DrawLine(0, addY + addRowH, headerW, addY + addRowH, barPaint)
                subTxt.Color = New SKColor(&HAA, &HAA, &HB2)
                canvas.DrawText("+  Add Vocal Track", 44.0F * scale, addY + 21.0F * scale, subTxt)

                fill.Color = New SKColor(&H20, &H20, &H23)
                canvas.DrawRect(0, addY + addRowH, headerW, addRowH, fill)
                canvas.DrawLine(0, addY + (addRowH * 2), headerW, addY + (addRowH * 2), barPaint)
                canvas.DrawText("+  Add Audio Track", 44.0F * scale, addY + addRowH + 21.0F * scale, subTxt)

                fill.Color = New SKColor(&H23, &H23, &H26)
                canvas.DrawRect(0, addY + (addRowH * 2), headerW, addRowH, fill)
                canvas.DrawLine(0, addY + (addRowH * 3), headerW, addY + (addRowH * 3), barPaint)
                canvas.DrawText("+  Add UST Track", 44.0F * scale, addY + (addRowH * 2) + 21.0F * scale, subTxt)
            End If

            ' Crisp vertical insertion line while dragging / Alt+Dragging an Arranger section
            If _dragArrangerSection IsNot Nothing AndAlso Not _dragArrangerResize AndAlso _dragArrangerDropTick >= 0 Then
                Dim dropX = ArrangeTickToX(_dragArrangerDropTick, headerW)
                If dropX >= headerW AndAlso dropX <= width Then
                    stroke.Color = If(_dragArrangerDuplicate, New SKColor(&H78, &HD4, &H76), New SKColor(&H3B, &HA6, &HD9))
                    stroke.StrokeWidth = 2.6F * scale
                    canvas.DrawLine(dropX, 0, dropX, height, stroke)
                    fill.Color = stroke.Color
                    Dim badge = If(_dragArrangerDuplicate, $"Copy '{_dragArrangerSection.Name}'", $"Move '{_dragArrangerSection.Name}'")
                    txt.Color = New SKColor(&H12, &H12, &H14)
                    Dim bw = txt.MeasureText(badge) + 12.0F * scale
                    canvas.DrawRoundRect(New SKRoundRect(New SKRect(dropX + 4, 2, dropX + 4 + bw, 20 * scale), 2 * scale, 2 * scale), fill)
                    canvas.DrawText(badge, dropX + 10.0F * scale, 14.5F * scale, txt)
                End If
            End If

            ' Divider & Playhead
            canvas.DrawLine(headerW, 0, headerW, height, barPaint)
            If _playheadTicks >= 0 Then
                Dim phX = ArrangeTickToX(_playheadTicks, headerW)
                If phX >= headerW AndAlso phX <= width Then
                    stroke.Color = New SKColor(&HE0, &HE0, &HE0)
                    stroke.StrokeWidth = 1.5F * scale
                    canvas.DrawLine(phX, arrangerH, phX, height, stroke)
                End If
            End If
        End Using
    End Sub

    Private Sub OnThemeDark(sender As Object, e As RoutedEventArgs)
        ApplyTheme(True)
    End Sub

    Private Sub OnThemeLight(sender As Object, e As RoutedEventArgs)
        ApplyTheme(False)
    End Sub

    Private Sub OnTogglePitchOverlay(sender As Object, e As RoutedEventArgs)
        _showPitchOverlay = MenuShowPitch.IsChecked
        TglPitch.IsChecked = _showPitchOverlay
        _settings.ShowPitchOverlay = _showPitchOverlay
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnTogglePitchButton(sender As Object, e As RoutedEventArgs)
        _showPitchOverlay = Boolean.Equals(TglPitch.IsChecked, True)
        MenuShowPitch.IsChecked = _showPitchOverlay
        _settings.ShowPitchOverlay = _showPitchOverlay
        _settings.Save()
        SyncNoteEditorToolbarButtons()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToggleEnvelopeStrip(sender As Object, e As RoutedEventArgs)
        _showEnvelopeStrip = MenuShowEnv.IsChecked
        TglEnv.IsChecked = _showEnvelopeStrip
        _settings.ShowEnvelopeStrip = _showEnvelopeStrip
        _settings.Save()
        SyncNoteEditorToolbarButtons()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToggleEnvButton(sender As Object, e As RoutedEventArgs)
        _showEnvelopeStrip = Boolean.Equals(TglEnv.IsChecked, True)
        MenuShowEnv.IsChecked = _showEnvelopeStrip
        _settings.ShowEnvelopeStrip = _showEnvelopeStrip
        _settings.Save()
        SyncNoteEditorToolbarButtons()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnTempoChanged(sender As Object, e As RoutedEventArgs)
        Dim bpm As Double
        If Double.TryParse(TxtTempo.Text, bpm) AndAlso bpm >= 20 AndAlso bpm <= 400 Then
            _project.Tempo = bpm
        End If
        TxtTempo.Text = _project.Tempo.ToString("0.00")
    End Sub

    Private Sub OnSnapChanged(sender As Object, e As SelectionChangedEventArgs)
        Dim item = TryCast(CmbSnap.SelectedItem, ComboBoxItem)
        Dim snap As Integer
        If item IsNot Nothing AndAlso Integer.TryParse(item.Tag?.ToString(), snap) Then
            _snapTicks = Math.Max(1, snap)
            Dim label = If(item.Content?.ToString(), "1/16")
            If TxtSnapMini IsNot Nothing Then TxtSnapMini.Text = label
            If TxtQuantizeVal IsNot Nothing Then TxtQuantizeVal.Text = label
            _settings.SnapTicks = _snapTicks
            _settings.Save()
            SyncNoteEditorToolbarButtons()
        End If
    End Sub

    ' ═══ Detail Note Inspector ═════════════════════════════════════
    Private Sub OnInspectorGotFocus(sender As Object, e As RoutedEventArgs)
        _inspectorSnapshotPushed = False
    End Sub

    Private Sub PopulateInspector()
        If _showNotePropsDrawer Then RefreshNotePropsDrawer()
        _suppressInspectorEvents = True
        Try
            TxtSelectionCount.Text = If(_selectedNotes.Count = 0, "none",
                                        If(_selectedNotes.Count = 1, "1 note", $"{_selectedNotes.Count} notes"))
            If _primaryNote Is Nothing Then
                TxtNoteLyric.Text = String.Empty
                TxtNotePitch.Text = String.Empty
                TxtNoteLength.Text = String.Empty
                TxtNoteIntensity.Text = String.Empty
                TxtNoteFlags.Text = String.Empty
                TxtNoteEnvelope.Text = String.Empty
                TxtNoteVelocity.Text = String.Empty
                TxtNoteModulation.Text = String.Empty
                TxtNoteStp.Text = String.Empty
                TxtNoteVbr.Text = String.Empty
                TxtNotePbs.Text = String.Empty
                TxtNotePbw.Text = String.Empty
                TxtNotePby.Text = String.Empty
            Else
                TxtNoteLyric.Text = _primaryNote.Lyric
                TxtNotePitch.Text = _primaryNote.NoteNum.ToString()
                TxtNoteLength.Text = _primaryNote.Duration.ToString()
                TxtNoteIntensity.Text = _primaryNote.Intensity.ToString()
                TxtNoteFlags.Text = _primaryNote.Flags
                TxtNoteEnvelope.Text = _primaryNote.Envelope
                TxtNoteVelocity.Text = _primaryNote.Velocity.ToString()
                TxtNoteModulation.Text = _primaryNote.Modulation.ToString()
                TxtNoteStp.Text = _primaryNote.StartPoint.ToString("0.##")
                TxtNoteVbr.Text = _primaryNote.VBR
                TxtNotePbs.Text = _primaryNote.PBS
                TxtNotePbw.Text = _primaryNote.PBW
                TxtNotePby.Text = _primaryNote.PBY
            End If
        Finally
            _suppressInspectorEvents = False
        End Try
    End Sub

    Private Sub OnInspectorTextChanged(sender As Object, e As TextChangedEventArgs)
        If _suppressInspectorEvents OrElse _primaryNote Is Nothing Then Return
        If Not _inspectorSnapshotPushed Then
            PushUndo()
            _inspectorSnapshotPushed = True
        End If
        _primaryNote.Lyric = TxtNoteLyric.Text
        Dim iVal As Integer
        Dim lVal As Long
        Dim dVal As Double
        If Integer.TryParse(TxtNotePitch.Text, iVal) Then _primaryNote.NoteNum = Math.Clamp(iVal, MinMidiNote, MaxMidiNote)
        If Long.TryParse(TxtNoteLength.Text, lVal) Then _primaryNote.Duration = Math.Max(15L, lVal)
        If Integer.TryParse(TxtNoteIntensity.Text, iVal) Then _primaryNote.Intensity = Math.Clamp(iVal, 0, 200)
        _primaryNote.Flags = TxtNoteFlags.Text
        _primaryNote.Envelope = TxtNoteEnvelope.Text
        If Integer.TryParse(TxtNoteVelocity.Text, iVal) Then _primaryNote.Velocity = Math.Clamp(iVal, 0, 200)
        If Integer.TryParse(TxtNoteModulation.Text, iVal) Then _primaryNote.Modulation = Math.Clamp(iVal, 0, 200)
        If Double.TryParse(TxtNoteStp.Text, dVal) Then _primaryNote.StartPoint = dVal
        _primaryNote.VBR = TxtNoteVbr.Text
        _primaryNote.PBS = TxtNotePbs.Text
        _primaryNote.PBW = TxtNotePbw.Text
        _primaryNote.PBY = TxtNotePby.Text
        If _showLyricLanes Then
            Dim linkedSpan = FindSpanForNote(_primaryNote)
            If linkedSpan IsNot Nothing Then
                Dim nStart = _primaryNote.Position
                Dim nEnd = nStart + _primaryNote.Duration
                Dim overlapping = GetOverlappingNotes(linkedSpan)
                If overlapping.Count <= 1 Then
                    If Not String.IsNullOrEmpty(TxtNoteLyric.Text) AndAlso TxtNoteLyric.Text.Trim() <> "-" Then
                        linkedSpan.Text = TxtNoteLyric.Text
                    End If
                    linkedSpan.StartTick = nStart
                    linkedSpan.DurationTicks = Math.Max(1L, nEnd - nStart)
                End If
                LyricLaneService.SyncWordBounds(_activeGroup)
            End If
        End If
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Function FindSpanForNote(note As UtatteNote) As LyricSpan
        If _activeGroup Is Nothing OrElse note Is Nothing Then Return Nothing
        Dim nStart = note.Position
        Dim nEnd = nStart + Math.Max(1L, note.Duration)
        For Each s In _activeGroup.SyllableSpans
            Dim sStart = s.StartTick
            Dim sEnd = s.StartTick + Math.Max(1L, s.DurationTicks)
            If Math.Min(sEnd, nEnd) - Math.Max(sStart, nStart) > 0 Then Return s
        Next
        Return Nothing
    End Function

    Private Function GetOverlappingNotes(span As LyricSpan) As List(Of UtatteNote)
        Dim list As New List(Of UtatteNote)()
        If _activeGroup Is Nothing OrElse span Is Nothing Then Return list
        Dim sStart = span.StartTick
        Dim sEnd = sStart + Math.Max(1L, span.DurationTicks)
        For Each n In _activeGroup.Notes
            If String.Equals(If(n.Lyric, String.Empty).Trim(), "R", StringComparison.OrdinalIgnoreCase) Then Continue For
            Dim nStart = n.Position
            Dim nEnd = nStart + Math.Max(1L, n.Duration)
            If Math.Min(sEnd, nEnd) - Math.Max(sStart, nStart) > 0 Then list.Add(n)
        Next
        Return list.OrderBy(Function(n) n.Position).ToList()
    End Function

    ' ═══ Lyric Lanes (Collapsible Word Guide + Syllable Map) ══════
    Private Function GetLaneOffsetY() As Single
        Return EffectiveWordLaneHeight + EffectiveSylLaneHeight
    End Function

    Private Sub OnToggleLyricLanes(sender As Object, e As RoutedEventArgs)
        SetLyricLanesVisible(MenuShowLyrics.IsChecked)
    End Sub

    Private Sub OnToggleLyricsButton(sender As Object, e As RoutedEventArgs)
        SetLyricLanesVisible(Boolean.Equals(TglLyrics.IsChecked, True))
    End Sub

    Private Sub SetLyricLanesVisible(visible As Boolean)
        _showLyricLanes = visible
        TglLyrics.IsChecked = visible
        MenuShowLyrics.IsChecked = visible
        LyricInputBar.Visibility = If(visible, Visibility.Visible, Visibility.Collapsed)
        _settings.ShowLyricLanes = visible
        _settings.Save()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnQuickLyricsTextChanged(sender As Object, e As TextChangedEventArgs)
        TxtQuickLyricsPlaceholder.Visibility = If(String.IsNullOrEmpty(TxtQuickLyrics.Text), Visibility.Visible, Visibility.Collapsed)
    End Sub

    Private Sub OnQuickLyricsKeyDown(sender As Object, e As KeyEventArgs)
        If e.Key = Key.Enter Then
            ApplyQuickLyricsMapping()
            e.Handled = True
        End If
    End Sub

    Private Sub OnMapLyricsClick(sender As Object, e As RoutedEventArgs)
        ApplyQuickLyricsMapping(resetAll:=False)
    End Sub

    Private Sub OnResetLyricsClick(sender As Object, e As RoutedEventArgs)
        ApplyQuickLyricsMapping(resetAll:=True)
    End Sub

    Private Sub ApplyQuickLyricsMapping(Optional resetAll As Boolean = False)
        If _activeGroup Is Nothing Then Return
        PushUndo()
        If resetAll Then
            LyricLaneService.MapLyricsToNotes(_activeGroup, TxtQuickLyrics.Text)
            TxtStatus.Text = $"Reset & mapped {_activeGroup.WordSpans.Count} word(s) across {_activeGroup.SyllableSpans.Count} note(s)."
        Else
            LyricLaneService.MapLyricsIncremental(_activeGroup, TxtQuickLyrics.Text)
            TxtStatus.Text = $"Smart-updated lyrics ({_activeGroup.WordSpans.Count} word(s), existing timings kept)."
        End If
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    ' ═══ Inline Lyric Edit (Notes & Syllable Lane) ═════════════════
    Private Sub BeginInlineLyricEdit(note As UtatteNote)
        If note Is Nothing Then Return
        _editingNote = note
        _editingSpan = Nothing
        Dim dpi = VisualTreeHelper.GetDpi(PianoRollCanvas)
        Dim pxX = KeyColumnWidth + (note.Position - _scrollTicks) * _pixelsPerTick
        Dim pxY = GetLaneOffsetY() + (_topMidiNote - note.NoteNum) * _rowHeight
        Dim pxW = Math.Max(46.0F, note.Duration * _pixelsPerTick)

        Canvas.SetLeft(InlineLyricBox, pxX / dpi.DpiScaleX)
        Canvas.SetTop(InlineLyricBox, pxY / dpi.DpiScaleY)
        InlineLyricBox.Width = Math.Max(42, pxW / dpi.DpiScaleX)
        InlineLyricBox.Height = Math.Max(20, _rowHeight / dpi.DpiScaleY)
        InlineLyricBox.Text = note.Lyric
        InlineLyricBox.Visibility = Visibility.Visible
        InlineLyricBox.Focus()
        InlineLyricBox.SelectAll()
    End Sub

    Private Sub BeginInlineSpanEdit(span As LyricSpan)
        If span Is Nothing Then Return
        _editingSpan = span
        _editingNote = Nothing
        Dim dpi = VisualTreeHelper.GetDpi(PianoRollCanvas)
        Dim pxX = TickToX(span.StartTick)
        Dim pxY = EffectiveWordLaneHeight + 1
        Dim pxW = Math.Max(44.0F, span.DurationTicks * _pixelsPerTick)

        Canvas.SetLeft(InlineLyricBox, pxX / dpi.DpiScaleX)
        Canvas.SetTop(InlineLyricBox, pxY / dpi.DpiScaleY)
        InlineLyricBox.Width = Math.Max(42, pxW / dpi.DpiScaleX)
        InlineLyricBox.Height = Math.Max(20, (EffectiveSylLaneHeight - 2) / dpi.DpiScaleY)
        InlineLyricBox.Text = span.Text
        InlineLyricBox.Visibility = Visibility.Visible
        InlineLyricBox.Focus()
        InlineLyricBox.SelectAll()
    End Sub

    Private Sub CommitInlineLyricEdit(advanceToNext As Boolean)
        If _editingSpan IsNot Nothing Then
            Dim editedSpan = _editingSpan
            If editedSpan.Text <> InlineLyricBox.Text Then
                PushUndo()
                editedSpan.Text = InlineLyricBox.Text
                LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
            End If
            _editingSpan = Nothing
            InlineLyricBox.Visibility = Visibility.Collapsed
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
            Return
        End If

        If _editingNote Is Nothing Then Return
        Dim edited = _editingNote
        If edited.Lyric <> InlineLyricBox.Text Then
            PushUndo()
            LyricLaneService.UpdateNoteLyricAndSync(_activeGroup, edited, InlineLyricBox.Text)
            If TxtSideLyrics IsNot Nothing Then TxtSideLyrics.Text = _activeGroup.RawLyricsText
            RefreshNotePropsDrawer()
            RefreshOpenUtauPhonemesAsync()
        End If
        _editingNote = Nothing
        InlineLyricBox.Visibility = Visibility.Collapsed
        PopulateInspector()
        PianoRollCanvas.InvalidateVisual()

        If advanceToNext AndAlso _activeGroup IsNot Nothing Then
            Dim sorted = _activeGroup.Notes.OrderBy(Function(n) n.Position).ToList()
            Dim idx = sorted.IndexOf(edited)
            If idx >= 0 AndAlso idx + 1 < sorted.Count Then
                SelectSingleNote(sorted(idx + 1))
                PopulateInspector()
                BeginInlineLyricEdit(sorted(idx + 1))
            End If
        End If
    End Sub

    Private Sub OnInlineLyricKeyDown(sender As Object, e As KeyEventArgs)
        If e.Key = Key.Enter OrElse e.Key = Key.Tab Then
            CommitInlineLyricEdit(advanceToNext:=True)
            e.Handled = True
        ElseIf e.Key = Key.Escape Then
            _editingNote = Nothing
            _editingSpan = Nothing
            InlineLyricBox.Visibility = Visibility.Collapsed
            e.Handled = True
        End If
    End Sub

    Private Sub OnInlineLyricLostFocus(sender As Object, e As RoutedEventArgs)
        If _editingNote IsNot Nothing OrElse _editingSpan IsNot Nothing Then CommitInlineLyricEdit(advanceToNext:=False)
    End Sub

    ' ═══ Piano Roll Interaction & Rendering ════════════════════════
    Private Function ToCanvasPixels(pt As Point) As SKPoint
        Dim dpi = VisualTreeHelper.GetDpi(PianoRollCanvas)
        Return New SKPoint(CSng(pt.X * dpi.DpiScaleX), CSng(pt.Y * dpi.DpiScaleY))
    End Function

    ''' <summary>
    ''' Shared Adaptive / Grid snap helper used by BOTH Arranger and Edit Notes views.
    ''' </summary>
    Private Function GetEffectiveSnapTicks(pixelsPerTick As Single) As Long
        Dim mode = If(_settings.SnapMode, "Adaptive")
        If String.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase) Then Return 1L
        If String.Equals(mode, "Adaptive", StringComparison.OrdinalIgnoreCase) Then
            Dim minSpacingPx = 24.0F * GetDpiScale()
            Dim candidates As Long() = {60L, 120L, 240L, 480L, 960L, 1920L}
            For Each cand In candidates
                If cand * pixelsPerTick >= minSpacingPx Then Return cand
            Next
            Return 1920L
        End If
        Return Math.Max(1L, CLng(_snapTicks))
    End Function

    Private Function SnapTick(rawTick As Long) As Long
        Dim stepTicks = GetEffectiveSnapTicks(_pixelsPerTick)
        If stepTicks <= 1L Then Return Math.Max(0L, rawTick)
        Return Math.Max(0L, CLng(Math.Round(rawTick / CDbl(stepTicks))) * stepTicks)
    End Function

    Private Function SnapArrangerTick(rawTick As Long) As Long
        Dim stepTicks = GetEffectiveSnapTicks(_arrangePixelsPerTick)
        If stepTicks <= 1L Then Return Math.Max(0L, rawTick)
        Return Math.Max(0L, CLng(Math.Round(rawTick / CDbl(stepTicks))) * stepTicks)
    End Function

    Private Function TickToX(tick As Double) As Single
        Return KeyColumnWidth + CSng((tick - _scrollTicks) * _pixelsPerTick)
    End Function

    Private Function XToTick(x As Single) As Double
        Return _scrollTicks + ((x - KeyColumnWidth) / _pixelsPerTick)
    End Function

    Private Function HitTestPitchPoint(px As SKPoint, ByRef hitNote As UtatteNote, ByRef hitIdx As Integer) As Boolean
        If Not _showPitchOverlay OrElse _activeGroup Is Nothing OrElse _activeGroup.PitchMode <> PitchMode.Mode2 Then Return False
        Dim laneY = GetLaneOffsetY()
        Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0
        Dim sungNotes = _activeGroup.Notes.Where(Function(nt) Not nt.IsRest).OrderBy(Function(nt) nt.Position).ToList()
        For ni = 0 To sungNotes.Count - 1
            Dim n = sungNotes(ni)
            Dim prevN = If(ni > 0, sungNotes(ni - 1), Nothing)
            Dim pts = PitchCurveCompiler.ParseMode2PointsWithSnap(n, prevN)
            For i = 0 To pts.Count - 1
                Dim ptX = TickToX(n.Position + pts(i).TimeMs * ticksPerMs)
                Dim ptY = CSng(laneY + (_topMidiNote - (n.NoteNum + pts(i).OffsetDeciSemitones / 10.0)) * _rowHeight + (_rowHeight * 0.5F))
                Dim dx = px.X - ptX
                Dim dy = px.Y - ptY
                If (dx * dx + dy * dy) <= 81.0F Then
                    hitNote = n
                    hitIdx = i
                    Return True
                End If
            Next
        Next
        Return False
    End Function

    Private Function HitTestSyllableSpan(px As SKPoint, ByRef hitSpan As LyricSpan, ByRef hitResize As Boolean) As Boolean
        If Not _showLyricLanes OrElse _activeGroup Is Nothing OrElse EffectiveSylLaneHeight <= 0.5F Then Return False
        Dim sylTop = EffectiveWordLaneHeight
        If px.Y < sylTop OrElse px.Y > sylTop + EffectiveSylLaneHeight Then Return False
        For Each s In _activeGroup.SyllableSpans
            Dim x = TickToX(s.StartTick)
            Dim w = Math.Max(12.0F, s.DurationTicks * _pixelsPerTick)
            If px.X >= x AndAlso px.X <= x + w Then
                hitSpan = s
                hitResize = (px.X >= x + w - 10.0F)
                Return True
            End If
        Next
        Return False
    End Function

    Private Sub OnPianoRollMouseDown(sender As Object, e As MouseButtonEventArgs)
        If _activeGroup Is Nothing Then Return
        If InlineLyricBox.Visibility = Visibility.Visible Then CommitInlineLyricEdit(False)
        Dim px = ToCanvasPixels(e.GetPosition(PianoRollCanvas))
        Dim rollTop = GetLaneOffsetY()
        Dim canvasH = CSng(PianoRollCanvas.ActualHeight * GetDpiScale())
        Dim bl = GetBottomLayout(canvasH, rollTop)

        ' 0. Collapsible WORD/SYL chevron toggle
        If HitTestWordChevron(px) Then
            _wordLaneCollapsed = Not _wordLaneCollapsed
            PianoRollCanvas.InvalidateVisual()
            Return
        End If

        ' 0a. OpenUtau pitch curve tools (DrawPitch / Line / SCurve / Sine / Smoothen)
        If IsPitchCurveTool() AndAlso px.X >= KeyColumnWidth AndAlso px.Y >= rollTop AndAlso px.Y < bl.ExprTop Then
            If _pitchCurveAdjusting Then
                CommitPitchCurvePreview()
                _pitchCurveAdjusting = False
                PianoRollCanvas.InvalidateVisual()
                Return
            End If
            PushUndo()
            _pitchToolDragging = True
            _pitchCurveStartPx = px
            _pitchCurveEndPx = px
            _pitchCurveLastPx = px
            _pitchSCurveStrength = 2.0
            _pitchSineSpacingTicks = 120.0
            _pitchSineAmpCents = 100.0
            If _ouTool = OpenUtauTool.DrawPitch Then
                Dim tk = CLng(Math.Max(0, XToTick(px.X)))
                Dim baseN = _activeGroup.Notes.FirstOrDefault(Function(n) Not n.IsRest AndAlso tk >= n.Position AndAlso tk <= n.Position + n.Duration)
                If baseN IsNot Nothing Then
                    Dim d = Math.Round((PointToToneDouble(px.Y, rollTop) - baseN.NoteNum) * 100.0)
                    CommitPitdSegment(tk, d, tk, d)
                End If
            ElseIf _ouTool = OpenUtauTool.PitchSmoothen Then
                ApplySmoothenPitchBrush(CLng(Math.Max(0, XToTick(px.X))))
            Else
                RecomputePitchCurvePreview(rollTop)
            End If
            PianoRollCanvas.CaptureMouse()
            PianoRollCanvas.InvalidateVisual()
            Return
        End If

        ' 0b. Interactive VS Code piano keyboard sidebar (plays reference pitch immediately!)
        If HandlePianoKeyMouseDown(px, rollTop, bl.RollH) Then Return

        ' 0b. OpenUtau-style Expression panel (sidebar, gear, splitter, Curve / Stems / CLR & ENG radio dots)
        If _showExpressionLane AndAlso HandleExpressionMouseDown(px, bl.ExprTop, bl.ExprH, isRightClick:=False) Then Return

        ' 0b2. Interactive PHONEMES envelope handles (Preutter / Voice Overlap dots)
        If _showEnvelopeStrip AndAlso HandlePhonemeMouseDown(px, bl.WavePhTop, bl.WavePhH, isRightClick:=False) Then Return

        ' Ignore clicks in the left column outside the keys
        If px.X < KeyColumnWidth Then Return

        Dim laneY = rollTop

        ' 0c. OpenUtau-style interactive vibrato toggle badge (~) + 6 drag handles (Start / FadeIn / FadeOut / Depth / Period / Shift)
        If HandleVibratoMouseDown(px, rollTop) Then Return

        ' 1. Lower Syllable Lane interaction (drag right edge to stretch across MIDI notes)
        Dim hitSpan As LyricSpan = Nothing
        Dim hitSpanResize As Boolean = False
        If HitTestSyllableSpan(px, hitSpan, hitSpanResize) Then
            If e.ClickCount = 2 Then
                BeginInlineSpanEdit(hitSpan)
                Return
            End If
            PushUndo()
            _dragSpan = hitSpan
            _dragSpanOrigStart = hitSpan.StartTick
            _dragSpanOrigDur = hitSpan.DurationTicks
            _dragSpanLinkedNotes = GetOverlappingNotes(hitSpan).Select(Function(n) (n, n.Position, n.Duration)).ToList()
            _dragStartPx = px
            _dragMode = If(hitSpanResize, DragMode.ResizeSyllableRight, DragMode.MoveSyllableSpan)
            PianoRollCanvas.CaptureMouse()
            Return
        End If
        If _showLyricLanes AndAlso px.Y < laneY Then Return

        Dim pitchNote As UtatteNote = Nothing
        Dim pitchIdx As Integer = -1
        If HitTestPitchPoint(px, pitchNote, pitchIdx) Then
            PushUndo()
            _dragMode = DragMode.MovePitchPoint
            _dragNote = pitchNote
            _dragPitchPointIdx = pitchIdx
            Dim sung = _activeGroup.Notes.Where(Function(nt) Not nt.IsRest).OrderBy(Function(nt) nt.Position).ToList()
            Dim ni = sung.IndexOf(pitchNote)
            Dim prevN = If(ni > 0, sung(ni - 1), Nothing)
            _dragPitchPoints = PitchCurveCompiler.ParseMode2PointsWithSnap(pitchNote, prevN)
            SelectSingleNote(pitchNote)
            PianoRollCanvas.CaptureMouse()
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
            Return
        End If

        Dim hitNote As UtatteNote = Nothing
        Dim hitResize As Boolean = False
        For Each n In _activeGroup.Notes
            Dim x = TickToX(n.Position)
            Dim w = Math.Max(8.0F, n.Duration * _pixelsPerTick)
            Dim y = laneY + (_topMidiNote - n.NoteNum) * _rowHeight
            If px.X >= x AndAlso px.X <= x + w AndAlso px.Y >= y AndAlso px.Y <= y + _rowHeight Then
                hitNote = n
                hitResize = (px.X >= x + w - 9.0F)
                Exit For
            End If
        Next

        If hitNote IsNot Nothing Then
            If _activeNoteTool = NoteEditTool.Eraser Then
                _audio.StopNotePreview()
                _previewingNotePitch = -1
                PushUndo()
                LyricLaneService.RemoveSpansForNote(_activeGroup, hitNote)
                _activeGroup.Notes.Remove(hitNote)
                _selectedNotes.Remove(hitNote)
                If _primaryNote Is hitNote Then _primaryNote = Nothing
                If TxtSideLyrics IsNot Nothing Then TxtSideLyrics.Text = LyricLaneService.RebuildRawLyricsText(_activeGroup)
                PopulateInspector()
                RefreshNotePropsDrawer()
                RefreshOpenUtauPhonemesAsync()
                PianoRollCanvas.InvalidateVisual()
                Return
            ElseIf _activeNoteTool = NoteEditTool.Knife Then
                Dim splitTick = SnapTick(CLng(Math.Round(XToTick(px.X))))
                If splitTick > hitNote.Position + 30 AndAlso splitTick < hitNote.Position + hitNote.Duration - 30 Then
                    PushUndo()
                    Dim rightDur = (hitNote.Position + hitNote.Duration) - splitTick
                    hitNote.Duration = splitTick - hitNote.Position
                    Dim rightNote As New UtatteNote With {
                        .Position = splitTick,
                        .Duration = rightDur,
                        .NoteNum = hitNote.NoteNum,
                        .Lyric = "-"
                    }
                    _activeGroup.Notes.Add(rightNote)
                    SelectSingleNote(rightNote)
                    PopulateInspector()
                    RefreshOpenUtauPhonemesAsync()
                    PianoRollCanvas.InvalidateVisual()
                End If
                Return
            End If

            If e.ClickCount = 2 Then
                SelectSingleNote(hitNote)
                PopulateInspector()
                BeginInlineLyricEdit(hitNote)
                Return
            End If

            If (Keyboard.Modifiers And ModifierKeys.Shift) = ModifierKeys.Shift Then
                If _selectedNotes.Contains(hitNote) Then
                    _selectedNotes.Remove(hitNote)
                Else
                    _selectedNotes.Add(hitNote)
                    _primaryNote = hitNote
                End If
                PopulateInspector()
                PianoRollCanvas.InvalidateVisual()
                Return
            End If

            If Not _selectedNotes.Contains(hitNote) Then SelectSingleNote(hitNote) Else _primaryNote = hitNote

            PushUndo()
            _dragStartPx = px
            _dragNote = hitNote
            _dragNoteLinkedSpans.Clear()
            If hitResize Then
                _dragMode = DragMode.ResizeRight
                _dragOrigDuration = hitNote.Duration
                Dim linked = FindSpanForNote(hitNote)
                If linked IsNot Nothing Then
                    Dim covered = GetOverlappingNotes(linked)
                    _dragNoteLinkedSpans.Add((linked, linked.StartTick, linked.DurationTicks, covered.Count <= 1))
                End If
            Else
                _dragMode = DragMode.MoveNote
                _dragOrigPositions.Clear()
                If _playToneOnEdit AndAlso Not hitNote.IsRest Then
                    _previewingNotePitch = hitNote.NoteNum
                    _audio.PlayNotePreview(hitNote.NoteNum)
                End If
                Dim seenSpans As New HashSet(Of String)(StringComparer.Ordinal)
                For Each sn In _selectedNotes
                    _dragOrigPositions(sn) = (sn.Position, sn.NoteNum)
                    Dim linked = FindSpanForNote(sn)
                    If linked IsNot Nothing AndAlso seenSpans.Add(linked.Id) Then
                        Dim covered = GetOverlappingNotes(linked)
                        _dragNoteLinkedSpans.Add((linked, linked.StartTick, linked.DurationTicks, covered.Count <= 1))
                    End If
                Next
            End If
            PianoRollCanvas.CaptureMouse()
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
            Return
        End If

        If e.ClickCount = 2 OrElse _activeNoteTool = NoteEditTool.Pen Then
            Dim newTick = SnapTick(CLng(Math.Floor(XToTick(px.X))))
            Dim newPitch = Math.Clamp(_topMidiNote - CInt(Math.Floor((px.Y - laneY) / _rowHeight)), MinMidiNote, MaxMidiNote)
            PushUndo()
            Dim created As New UtatteNote With {
                .Position = newTick,
                .Duration = Math.Max(120L, If(_snapTicks > 1, _snapTicks * 2L, 480L)),
                .NoteNum = newPitch,
                .Lyric = "あ"
            }
            _activeGroup.Notes.Add(created)
            LyricLaneService.EnsureSpanForNote(_activeGroup, created)
            If TxtSideLyrics IsNot Nothing Then TxtSideLyrics.Text = LyricLaneService.RebuildRawLyricsText(_activeGroup)
            SelectSingleNote(created)
            ' Start holding the new note immediately so dragging changes pitch live & MouseUp stops preview sound!
            _dragMode = DragMode.MoveNote
            _dragNote = created
            _dragStartPx = px
            _dragOrigPositions.Clear()
            _dragOrigPositions(created) = (created.Position, created.NoteNum)
            _dragNoteLinkedSpans.Clear()
            If _playToneOnEdit Then
                _previewingNotePitch = newPitch
                _audio.PlayNotePreview(newPitch)
            End If
            PianoRollCanvas.CaptureMouse()
            PopulateInspector()
            RefreshNotePropsDrawer()
            RefreshOpenUtauPhonemesAsync()
            PianoRollCanvas.InvalidateVisual()
            TxtStatus.Text = $"Added note at {VoicebankInfo.NoteNumToName(newPitch)}."
            Return
        End If
        If px.Y >= laneY AndAlso px.Y <= laneY + (18.0F * GetDpiScale()) Then
            ' Click near top bar numbers seeks the unified project playhead directly
            Dim localTick = SnapTick(CLng(Math.Max(0, XToTick(px.X))))
            SeekPlayheadToAbsoluteTick(localTick + GetOpenPartOffsetTicks())
        Else
            ' Start box/marquee multi-selection on empty piano roll drag
            _selectedNotes.Clear()
            _primaryNote = Nothing
            _dragMode = DragMode.MarqueeSelect
            _marqueeStartPx = px
            _marqueeEndPx = px
            PianoRollCanvas.CaptureMouse()
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnPianoRollMouseMove(sender As Object, e As MouseEventArgs)
        Dim px = ToCanvasPixels(e.GetPosition(PianoRollCanvas))
        Dim laneY = GetLaneOffsetY()
        Dim canvasH = CSng(PianoRollCanvas.ActualHeight * GetDpiScale())
        Dim bl = GetBottomLayout(canvasH, laneY)
        If HandleVibratoMouseMove(px, laneY) Then Return
        If _pitchToolDragging OrElse _pitchCurveAdjusting Then
            If _ouTool = OpenUtauTool.DrawPitch AndAlso _pitchToolDragging Then
                Dim t0 = CLng(Math.Max(0, XToTick(_pitchCurveLastPx.X)))
                Dim t1 = CLng(Math.Max(0, XToTick(px.X)))
                Dim baseN = _activeGroup.Notes.FirstOrDefault(Function(n) Not n.IsRest AndAlso t1 >= n.Position AndAlso t1 <= n.Position + n.Duration)
                If baseN IsNot Nothing Then
                    Dim d0 = Math.Round((PointToToneDouble(_pitchCurveLastPx.Y, laneY) - baseN.NoteNum) * 100.0)
                    Dim d1 = Math.Round((PointToToneDouble(px.Y, laneY) - baseN.NoteNum) * 100.0)
                    CommitPitdSegment(t0, d0, t1, d1)
                End If
                _pitchCurveLastPx = px
                PianoRollCanvas.InvalidateVisual()
            ElseIf _ouTool = OpenUtauTool.PitchSmoothen AndAlso _pitchToolDragging Then
                ApplySmoothenPitchBrush(CLng(Math.Max(0, XToTick(px.X))))
                PianoRollCanvas.InvalidateVisual()
            ElseIf _pitchCurveAdjusting Then
                Dim dx = px.X - _pitchCurveLastPx.X
                Dim dy = px.Y - _pitchCurveLastPx.Y
                If _ouTool = OpenUtauTool.PitchSine Then
                    _pitchSineSpacingTicks = Math.Clamp(_pitchSineSpacingTicks + dx, 5.0, 1920.0)
                    _pitchSineAmpCents = Math.Clamp(_pitchSineAmpCents - dy * 2.0, 0.0, 1200.0)
                    TxtStatus.Text = $"Sine λ:{_pitchSineSpacingTicks:0} ticks · amp:{_pitchSineAmpCents / 100.0:0.00} st (click to apply)"
                ElseIf _ouTool = OpenUtauTool.PitchSCurve Then
                    _pitchSCurveStrength = Math.Clamp(_pitchSCurveStrength - dy * 0.05, 1.0, 8.0)
                    TxtStatus.Text = $"S-Curve strength:{_pitchSCurveStrength:0.00} (click to apply)"
                End If
                _pitchCurveLastPx = px
                RecomputePitchCurvePreview(laneY)
                PianoRollCanvas.InvalidateVisual()
            Else
                _pitchCurveEndPx = px
                RecomputePitchCurvePreview(laneY)
                PianoRollCanvas.InvalidateVisual()
            End If
            Return
        End If
        If _exprDragMode <> 0 Then
            HandleExpressionMouseMove(px, bl.ExprTop, bl.ExprH)
            Return
        End If
        If _dragPhNote IsNot Nothing Then
            HandlePhonemeMouseMove(px, bl.WavePhTop, bl.WavePhH)
            Return
        End If
        HandlePianoKeyMouseMove(px, laneY, bl.RollH)
        If _draggingPianoKey Then Return
        If _dragMode = DragMode.None Then
            If UpdateVibratoHoverCursor(px, laneY) Then Return
            If _showEnvelopeStrip AndAlso px.X >= KeyColumnWidth Then
                HandlePhonemeMouseMove(px, bl.WavePhTop, bl.WavePhH)
                If _hoveredPhHandleKind <> 0 Then Return
            End If
            If _showExpressionLane AndAlso Math.Abs(px.Y - bl.ExprTop) <= (5.0F * GetDpiScale()) Then
                PianoRollCanvas.Cursor = Cursors.SizeNS
                Return
            End If
            Dim hs As LyricSpan = Nothing
            Dim hsResize As Boolean = False
            If HitTestSyllableSpan(px, hs, hsResize) Then
                PianoRollCanvas.Cursor = If(hsResize, Cursors.SizeWE, Cursors.SizeAll)
                Return
            End If
            Dim pn As UtatteNote = Nothing
            Dim pi As Integer = -1
            If HitTestPitchPoint(px, pn, pi) Then
                PianoRollCanvas.Cursor = Cursors.SizeAll
                Return
            End If
            If _activeGroup IsNot Nothing Then
                For Each n In _activeGroup.Notes
                    Dim x = TickToX(n.Position)
                    Dim w = Math.Max(8.0F, n.Duration * _pixelsPerTick)
                    Dim y = laneY + (_topMidiNote - n.NoteNum) * _rowHeight
                    If px.X >= x + w - 9.0F AndAlso px.X <= x + w AndAlso px.Y >= y AndAlso px.Y <= y + _rowHeight Then
                        PianoRollCanvas.Cursor = Cursors.SizeWE
                        Return
                    End If
                Next
            End If
            PianoRollCanvas.Cursor = Cursors.Arrow
            Return
        End If

        If _dragMode = DragMode.MarqueeSelect Then
            _marqueeEndPx = px
            Dim left = Math.Min(_marqueeStartPx.X, _marqueeEndPx.X)
            Dim right = Math.Max(_marqueeStartPx.X, _marqueeEndPx.X)
            Dim top = Math.Min(_marqueeStartPx.Y, _marqueeEndPx.Y)
            Dim bottom = Math.Max(_marqueeStartPx.Y, _marqueeEndPx.Y)
            Dim selRect As New SKRect(left, top, right, bottom)
            _selectedNotes.Clear()
            _primaryNote = Nothing
            If _activeGroup IsNot Nothing Then
                For Each n In _activeGroup.Notes
                    Dim nx = TickToX(n.Position)
                    Dim nw = Math.Max(8.0F, n.Duration * _pixelsPerTick)
                    Dim ny = laneY + (_topMidiNote - n.NoteNum) * _rowHeight
                    Dim nRect As New SKRect(nx, ny, nx + nw, ny + _rowHeight)
                    If selRect.IntersectsWith(nRect) Then
                        _selectedNotes.Add(n)
                        If _primaryNote Is Nothing Then _primaryNote = n
                    End If
                Next
            End If
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
            Return
        End If

        If _dragMode = DragMode.DrawExpression Then
            PaintExpressionAt(px, bl.ExprTop, bl.ExprH)
            Return
        End If

        If _dragMode = DragMode.ResizeSyllableRight AndAlso _dragSpan IsNot Nothing Then
            Dim dTicks = CLng(Math.Round((px.X - _dragStartPx.X) / _pixelsPerTick))
            Dim snappedEnd = SnapTick(_dragSpanOrigStart + _dragSpanOrigDur + dTicks)
            _dragSpan.DurationTicks = Math.Max(Math.Max(60L, CLng(_snapTicks)), snappedEnd - _dragSpan.StartTick)

            ' Mirror back to MIDI note when the syllable controls a single note;
            ' when it spans 2+ notes (melisma), keep individual note lengths and slur them!
            Dim nowCovered = GetOverlappingNotes(_dragSpan)
            If _dragSpanLinkedNotes.Count = 1 AndAlso nowCovered.Count <= 1 Then
                Dim singleNote = _dragSpanLinkedNotes(0).Note
                singleNote.Duration = Math.Max(Math.Max(30L, CLng(_snapTicks)), (_dragSpan.StartTick + _dragSpan.DurationTicks) - singleNote.Position)
            End If

            LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
        ElseIf _dragMode = DragMode.MoveSyllableSpan AndAlso _dragSpan IsNot Nothing Then
            Dim dTicks = SnapTick(_dragSpanOrigStart + CLng(Math.Round((px.X - _dragStartPx.X) / _pixelsPerTick))) - _dragSpanOrigStart
            _dragSpan.StartTick = Math.Max(0L, _dragSpanOrigStart + dTicks)
            ' Mirror horizontal move to linked MIDI note(s)
            For Each entry In _dragSpanLinkedNotes
                entry.Note.Position = Math.Max(0L, entry.OrigPos + dTicks)
            Next
            LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
        ElseIf _dragMode = DragMode.MoveNote Then
            Dim dTicks = CLng(Math.Round((px.X - _dragStartPx.X) / _pixelsPerTick))
            Dim dPitch = -CInt(Math.Round((px.Y - _dragStartPx.Y) / _rowHeight))
            Dim snappedDelta As Long = 0
            Dim first = True
            Dim leadPitchChanged As Integer = -1
            For Each kv In _dragOrigPositions
                Dim newPos = SnapTick(kv.Value.Pos + dTicks)
                If first Then
                    snappedDelta = newPos - kv.Value.Pos
                    leadPitchChanged = Math.Clamp(kv.Value.Pitch + dPitch, MinMidiNote, MaxMidiNote)
                    first = False
                End If
                kv.Key.Position = newPos
                kv.Key.NoteNum = Math.Clamp(kv.Value.Pitch + dPitch, MinMidiNote, MaxMidiNote)
            Next
            ' Track pitch preview sound live while dragging across keys
            If _playToneOnEdit AndAlso leadPitchChanged >= 0 AndAlso leadPitchChanged <> _previewingNotePitch Then
                _previewingNotePitch = leadPitchChanged
                _audio.PlayNotePreview(leadPitchChanged)
            End If
            ' Mirror horizontal move to linked Syllable/Word spans
            If _showLyricLanes Then
                For Each ls In _dragNoteLinkedSpans
                    If ls.SingleNote Then
                        ls.Span.StartTick = Math.Max(0L, ls.OrigStart + snappedDelta)
                    Else
                        Dim notes = GetOverlappingNotes(ls.Span)
                        If notes.Count > 0 Then
                            Dim minStart = notes.Min(Function(n) n.Position)
                            Dim maxEnd = notes.Max(Function(n) n.Position + Math.Max(1L, n.Duration))
                            ls.Span.StartTick = minStart
                            ls.Span.DurationTicks = Math.Max(1L, maxEnd - minStart)
                        End If
                    End If
                Next
                LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
            End If
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
        ElseIf _dragMode = DragMode.ResizeRight AndAlso _dragNote IsNot Nothing Then
            Dim dTicks = CLng(Math.Round((px.X - _dragStartPx.X) / _pixelsPerTick))
            Dim snappedEnd = SnapTick(_dragNote.Position + _dragOrigDuration + dTicks)
            _dragNote.Duration = Math.Max(Math.Max(30L, CLng(_snapTicks)), snappedEnd - _dragNote.Position)
            ' Mirror duration resize to linked Syllable/Word span
            If _showLyricLanes Then
                For Each ls In _dragNoteLinkedSpans
                    If ls.SingleNote Then
                        ls.Span.StartTick = _dragNote.Position
                        ls.Span.DurationTicks = _dragNote.Duration
                    Else
                        Dim newEnd = Math.Max(ls.OrigStart + ls.OrigDur, _dragNote.Position + _dragNote.Duration)
                        ls.Span.DurationTicks = Math.Max(1L, newEnd - ls.Span.StartTick)
                    End If
                Next
                LyricLaneService.ProjectSyllablesToNotes(_activeGroup)
            End If
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
        ElseIf _dragMode = DragMode.MovePitchPoint AndAlso _dragNote IsNot Nothing AndAlso _dragPitchPoints IsNot Nothing Then
            Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0
            Dim newTimeMs = (XToTick(px.X) - _dragNote.Position) / ticksPerMs
            Dim newPitch = _topMidiNote - (((px.Y - laneY) - _rowHeight * 0.5F) / _rowHeight)
            Dim newDeci = Math.Clamp((newPitch - _dragNote.NoteNum) * 10.0, -240.0, 240.0)

            Dim pt = _dragPitchPoints(_dragPitchPointIdx)
            If _dragPitchPointIdx > 0 Then newTimeMs = Math.Max(_dragPitchPoints(_dragPitchPointIdx - 1).TimeMs + 1.0, newTimeMs)
            If _dragPitchPointIdx + 1 < _dragPitchPoints.Count Then newTimeMs = Math.Min(_dragPitchPoints(_dragPitchPointIdx + 1).TimeMs - 1.0, newTimeMs)
            _dragPitchPoints(_dragPitchPointIdx) = New PitchPoint(newTimeMs, newDeci, pt.CurveType)
            PitchCurveCompiler.SaveMode2Points(_dragNote, _dragPitchPoints)
            PopulateInspector()
            PianoRollCanvas.InvalidateVisual()
        End If
    End Sub

    Private Sub OnPianoRollMouseUp(sender As Object, e As MouseButtonEventArgs)
        If _pitchToolDragging Then
            _pitchToolDragging = False
            PianoRollCanvas.ReleaseMouseCapture()
            If _ouTool = OpenUtauTool.PitchLine Then
                CommitPitchCurvePreview()
                PianoRollCanvas.InvalidateVisual()
            ElseIf _ouTool = OpenUtauTool.PitchSCurve OrElse _ouTool = OpenUtauTool.PitchSine Then
                Dim dx = _pitchCurveEndPx.X - _pitchCurveStartPx.X
                Dim dy = _pitchCurveEndPx.Y - _pitchCurveStartPx.Y
                If dx * dx + dy * dy > 25.0F Then
                    _pitchCurveAdjusting = True
                    _pitchCurveLastPx = ToCanvasPixels(e.GetPosition(PianoRollCanvas))
                    TxtStatus.Text = If(_ouTool = OpenUtauTool.PitchSine, "Move X=wavelength, Y=amp · click to apply", "Move vertically to bend S-Curve · click to apply")
                Else
                    _pitchToolPreviewPts.Clear()
                End If
                PianoRollCanvas.InvalidateVisual()
            End If
            Return
        End If
        HandleVibratoMouseUp()
        HandlePianoKeyMouseUp()
        HandleExpressionMouseUp()
        HandlePhonemeMouseUp()
        _audio.StopNotePreview()
        _previewingNotePitch = -1
        If _dragMode <> DragMode.None Then
            Dim needPhonemeRefresh = (_dragMode = DragMode.MoveNote OrElse _dragMode = DragMode.ResizeRight OrElse _dragMode = DragMode.MoveSyllableSpan OrElse _dragMode = DragMode.ResizeSyllableRight)
            _dragMode = DragMode.None
            _dragNote = Nothing
            _dragSpan = Nothing
            _dragSpanLinkedNotes.Clear()
            _dragNoteLinkedSpans.Clear()
            _dragPitchPoints = Nothing
            _dragPitchPointIdx = -1
            PianoRollCanvas.ReleaseMouseCapture()
            PianoRollCanvas.Cursor = Cursors.Arrow
            If needPhonemeRefresh Then RefreshOpenUtauPhonemesAsync()
        End If
    End Sub

    Private Sub OnPianoRollMouseWheel(sender As Object, e As MouseWheelEventArgs)
        ' Scroll expression sidebar smoothly when hovering over it
        Dim px = ToCanvasPixels(e.GetPosition(PianoRollCanvas))
        Dim canvasH = CSng(PianoRollCanvas.ActualHeight * GetDpiScale())
        Dim bl = GetBottomLayout(canvasH, GetLaneOffsetY())
        If _showExpressionLane AndAlso px.X < ExprSidebarWidth AndAlso px.Y >= bl.ExprTop Then
            _exprSidebarScrollOffset = Math.Max(0, _exprSidebarScrollOffset + If(e.Delta < 0, 1, -1))
            PianoRollCanvas.InvalidateVisual()
            e.Handled = True
            Return
        End If
        Dim mods = Keyboard.Modifiers
        If (mods And ModifierKeys.Control) = ModifierKeys.Control Then
            Dim zoomFactor = CSng(Math.Pow(1.0012, e.Delta))
            _pixelsPerTick = Math.Clamp(_pixelsPerTick * zoomFactor, 0.06F, 1.0F)
            PianoRollCanvas.InvalidateVisual()
        ElseIf (mods And ModifierKeys.Alt) = ModifierKeys.Alt Then
            _rowHeight = Math.Clamp(_rowHeight + CSng(e.Delta / 45.0), 16.0F, 56.0F)
            PianoRollCanvas.InvalidateVisual()
        ElseIf (mods And ModifierKeys.Shift) = ModifierKeys.Shift Then
            ScrollPianoRollHorizontal(-e.Delta)
        Else
            ScrollPianoRollVertical(e.Delta)
        End If
        e.Handled = True
    End Sub

    Private Sub PaintExpressionAt(px As SKPoint, stripTop As Single, stripHeight As Single)
        If _activeGroup Is Nothing Then Return
        Dim range = ExpressionCurveService.GetRange(_activeExpressionAbbr)
        Dim frac = Math.Clamp(1.0 - ((px.Y - stripTop) / Math.Max(1.0F, stripHeight)), 0.0, 1.0)
        Dim val = range.Min + (range.Max - range.Min) * frac
        Dim tick = Math.Max(0L, CLng(Math.Round(XToTick(px.X))))
        ExpressionCurveService.SetPoint(_activeGroup, _activeExpressionAbbr, tick, val)
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnPaintPianoRoll(sender As Object, e As SKPaintSurfaceEventArgs)
        Dim canvas = e.Surface.Canvas
        Dim width = e.Info.Width
        Dim height = e.Info.Height
        Dim rollTop = GetLaneOffsetY()
        Dim bl = GetBottomLayout(height, rollTop)
        Dim rollHeight = bl.RollH

        ' VS Code Dark Modern canvas palette — vibrant pink reserved for MIDI vocal notes
        Dim bg = If(_isDarkTheme, New SKColor(&H1E, &H1E, &H1E), New SKColor(&HF8, &HF8, &HF9))
        Dim blackRow = If(_isDarkTheme, New SKColor(&H1A, &H1A, &H1A), New SKColor(&HEC, &HED, &HF0))
        Dim gridLine = If(_isDarkTheme, New SKColor(&H29, &H29, &H2B), New SKColor(&HDD, &HE0, &HE5))
        Dim barLine = If(_isDarkTheme, New SKColor(&H3C, &H3C, &H3E), New SKColor(&HB8, &HBE, &HC8))
        Dim keyWhite = If(_isDarkTheme, New SKColor(&H2A, &H2A, &H2D), New SKColor(&HFF, &HFF, &HFF))
        Dim keyBlack = If(_isDarkTheme, New SKColor(&H18, &H18, &H19), New SKColor(&H2A, &H2D, &H34))
        Dim textColor = If(_isDarkTheme, New SKColor(&HA8, &HA8, &HA8), New SKColor(&H24, &H24, &H24))

        ' Active track color (supports per-track custom color picker!)
        Dim trackColor As New SKColor(&HE0, &H52, &H8A)
        If _activeTrack IsNot Nothing AndAlso Not String.IsNullOrEmpty(_activeTrack.ColorHex) Then
            SKColor.TryParse(_activeTrack.ColorHex, trackColor)
        End If
        Dim noteSelected = New SKColor(
            CByte(Math.Min(255, CInt(trackColor.Red) + 28)),
            CByte(Math.Min(255, CInt(trackColor.Green) + 28)),
            CByte(Math.Min(255, CInt(trackColor.Blue) + 28)))
        Dim noteSlur = New SKColor(
            CByte(Math.Max(0, CInt(trackColor.Red) * 0.72)),
            CByte(Math.Max(0, CInt(trackColor.Green) * 0.72)),
            CByte(Math.Max(0, CInt(trackColor.Blue) * 0.72)))
        Dim noteSlurSelected = New SKColor(
            CByte(Math.Max(0, CInt(trackColor.Red) * 0.86)),
            CByte(Math.Max(0, CInt(trackColor.Green) * 0.86)),
            CByte(Math.Max(0, CInt(trackColor.Blue) * 0.86)))

        canvas.Clear(bg)

        Using rowPaint As New SKPaint With {.Style = SKPaintStyle.Fill},
              linePaint As New SKPaint With {.Color = gridLine, .StrokeWidth = 1},
              beatPaint As New SKPaint With {.Color = barLine, .StrokeWidth = 1.0F},
              keyText As New SKPaint With {.Color = textColor, .TextSize = 11.0F * GetDpiScale(), .IsAntialias = True, .Typeface = _cjkTypeface},
              barText As New SKPaint With {.Color = New SKColor(&H85, &H85, &H85), .TextSize = 10.0F * GetDpiScale(), .IsAntialias = True, .Typeface = _cjkTypeface},
              notePaint As New SKPaint With {.Style = SKPaintStyle.Fill, .IsAntialias = True},
              noteBorder As New SKPaint With {.Style = SKPaintStyle.Stroke, .StrokeWidth = 1.1F, .IsAntialias = True},
              lyricPaint As New SKPaint With {.Color = New SKColor(&HFF, &HFF, &HFF), .TextSize = 11.5F * GetDpiScale(), .IsAntialias = True, .Typeface = _cjkTypeface},
              pitchPaint As New SKPaint With {.Color = New SKColor(&HF4, &HF6, &HF9), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.8F * GetDpiScale(), .IsAntialias = True},
              dotPaint As New SKPaint With {.Color = New SKColor(&HFF, &HFF, &HFF), .Style = SKPaintStyle.Fill, .IsAntialias = True},
              playheadPaint As New SKPaint With {.Color = New SKColor(&HC8, &HC8, &HC8), .StrokeWidth = 1.5F * GetDpiScale()}

            ' ── Neutral VS Code Two-Lane Lyric Header (Collapsible WORD ▲/▼ + SYL) ──
            If _showLyricLanes Then
                Dim scale = GetDpiScale()
                Dim wordH = EffectiveWordLaneHeight
                Dim sylH = EffectiveSylLaneHeight
                Dim wordBg = If(_isDarkTheme, New SKColor(&H21, &H21, &H23), New SKColor(&HEC, &HEE, &HF2))
                Dim sylBg = If(_isDarkTheme, New SKColor(&H25, &H25, &H26), New SKColor(&HE4, &HE7, &HEC))
                Dim wordBlock = If(_isDarkTheme, New SKColor(&H2E, &H2E, &H32), New SKColor(&HDD, &HE1, &HE8))
                Dim sylBlock = If(_isDarkTheme, New SKColor(&H37, &H37, &H3D), New SKColor(&HCE, &HD4, &HDC))
                Dim padY = 4.0F * scale
                Dim padX = 8.0F * scale
                Dim radius = 2.0F * scale

                If wordH > 0.5F Then
                    rowPaint.Color = wordBg
                    canvas.DrawRect(0, 0, width, wordH, rowPaint)
                    canvas.DrawText("WORD", padX, wordH * 0.5F + (4.5F * scale), barText)
                End If
                If sylH > 0.5F Then
                    rowPaint.Color = sylBg
                    canvas.DrawRect(0, wordH, width, sylH, rowPaint)
                    canvas.DrawText("SYL", padX, wordH + sylH * 0.5F + (4.5F * scale), barText)
                End If

                ' Flipped chevron orientation: ▲ on WORD when expanded, ▼ on SYL when collapsed
                DrawWordSylChevron(canvas)

                If _activeGroup IsNot Nothing Then
                    Using wordText As New SKPaint With {.Color = New SKColor(&HCC, &HCC, &HCC), .TextSize = 12.5F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
                          sylText As New SKPaint With {.Color = New SKColor(&HF0, &HF0, &HF0), .TextSize = 12.5F * scale, .IsAntialias = True, .Typeface = _cjkTypeface},
                          holdPaint As New SKPaint With {.Color = New SKColor(&H37, &H94, &HFF), .StrokeWidth = 1.6F * scale, .IsAntialias = True}
                        canvas.Save()
                        canvas.ClipRect(New SKRect(KeyColumnWidth, 0, width, rollTop))

                        ' Upper Word Lane (visual guidance — auto-aligned to linked child syllables)
                        If wordH > 0.5F Then
                            Dim wordBaseline = wordH * 0.5F + (4.5F * scale)
                            For Each ws In _activeGroup.WordSpans
                                Dim x = TickToX(ws.StartTick)
                                Dim w = Math.Max(22.0F * scale, ws.DurationTicks * _pixelsPerTick - 3.0F * scale)
                                If x + w < KeyColumnWidth OrElse x > width Then Continue For
                                rowPaint.Color = wordBlock
                                canvas.DrawRoundRect(New SKRoundRect(New SKRect(x, padY, x + w, wordH - padY), radius, radius), rowPaint)
                                canvas.DrawText(ws.Text, x + padX, wordBaseline, wordText)
                            Next
                        End If

                        ' Lower Syllable Lane (draggable & stretchable across MIDI notes)
                        If sylH > 0.5F Then
                            Dim sylBaseline = wordH + sylH * 0.5F + (4.5F * scale)
                            For Each ss In _activeGroup.SyllableSpans
                                Dim x = TickToX(ss.StartTick)
                                Dim w = Math.Max(22.0F * scale, ss.DurationTicks * _pixelsPerTick - 3.0F * scale)
                                If x + w < KeyColumnWidth OrElse x > width Then Continue For
                                rowPaint.Color = sylBlock
                                canvas.DrawRoundRect(New SKRoundRect(New SKRect(x, wordH + padY, x + w, wordH + sylH - padY), radius, radius), rowPaint)
                                canvas.DrawText(ss.Text, x + padX, sylBaseline, sylText)
                                ' Draw subtle continuation line ONLY when syllable actually spans 2+ MIDI notes (melisma)
                                If GetOverlappingNotes(ss).Count >= 2 Then
                                    Dim textW = sylText.MeasureText(ss.Text)
                                    Dim lineStart = x + textW + (12.0F * scale)
                                    Dim lineEnd = x + w - (10.0F * scale)
                                    If lineEnd > lineStart + (8.0F * scale) Then
                                        Dim midY = wordH + (sylH * 0.5F)
                                        canvas.DrawLine(lineStart, midY, lineEnd, midY, holdPaint)
                                    End If
                                End If
                            Next
                        End If

                        canvas.Restore()
                    End Using
                End If
            End If

            ' Strict clip to grid area [KeyColumnWidth .. width] so notes, pitch curves, and badges NEVER bleed onto piano keys!
            canvas.Save()
            canvas.ClipRect(New SKRect(KeyColumnWidth, rollTop, width, rollTop + rollHeight))
            Dim topInt = Math.Min(MaxMidiNote, CInt(Math.Ceiling(_topMidiNote)))
            Dim bottomVisible = Math.Max(MinMidiNote, CInt(Math.Floor(_topMidiNote - (rollHeight / _rowHeight))) - 1)
            For midi = topInt To bottomVisible Step -1
                Dim y = CSng(rollTop + (_topMidiNote - midi) * _rowHeight)
                Dim pc = ((midi Mod 12) + 12) Mod 12
                Dim isBlack = (pc = 1 OrElse pc = 3 OrElse pc = 6 OrElse pc = 8 OrElse pc = 10)
                Dim isC = (pc = 0)

                rowPaint.Color = If(isC, New SKColor(&H26, &H26, &H2B), If(isBlack, blackRow, bg))
                canvas.DrawRect(KeyColumnWidth, y, width - KeyColumnWidth, _rowHeight, rowPaint)
                canvas.DrawLine(KeyColumnWidth, y + _rowHeight, width, y + _rowHeight, linePaint)
            Next

            Dim firstBeat = Math.Max(0, CInt(Math.Floor(_scrollTicks / 480.0)))
            Dim lastTick = XToTick(width)
            Dim beat = firstBeat
            While beat * 480 <= lastTick
                Dim x = TickToX(beat * 480)
                Dim isBar = (beat Mod 4 = 0)
                beatPaint.Color = If(isBar, barLine, gridLine)
                canvas.DrawLine(x, rollTop, x, rollTop + rollHeight, beatPaint)
                If isBar Then
                    canvas.DrawText($"{(beat \ 4) + 1}", x + (5.0F * GetDpiScale()), rollTop + (15.0F * GetDpiScale()), barText)
                End If
                beat += 1
            End While

            ' Compact high-res backing-track waveform stacked directly below the vocal waveform
            DrawBackingAudioWaveformOnPianoRoll(canvas, width, rollTop, rollHeight)

            ' OpenUtau-style live vocal waveform baked into the lower Piano Roll background
            If _showEnvelopeStrip Then
                DrawBackgroundWaveformOnPianoRoll(canvas, width, rollTop, rollHeight)
            End If

            If _activeGroup IsNot Nothing Then
                Dim missingSet As New HashSet(Of Integer)()
                If _activeVoicebank IsNot Nothing AndAlso _activeVoicebank.Kind = VoicebankKind.ClassicUtau Then
                    Dim events = _activePhonemizer.Process(_activeGroup.Notes, _activeVoicebank)
                    For Each ev In events
                        If ev.IsMissing Then missingSet.Add(ev.NoteIndex)
                    Next
                End If

                Dim ticksPerMs = (_project.Tempo * 480.0) / 60000.0
                For i = 0 To _activeGroup.Notes.Count - 1
                    Dim n = _activeGroup.Notes(i)
                    Dim isExplicitR = String.Equals(If(n.Lyric, String.Empty).Trim(), "R", StringComparison.OrdinalIgnoreCase)
                    If isExplicitR Then Continue For
                    If Not _showLyricLanes AndAlso n.IsRest Then Continue For

                    Dim x = TickToX(n.Position)
                    Dim w = Math.Max(8.0F, n.Duration * _pixelsPerTick)
                    If x + w < KeyColumnWidth OrElse x > width Then Continue For
                    Dim y = rollTop + (_topMidiNote - n.NoteNum) * _rowHeight + 1
                    Dim h = _rowHeight - 2
                    Dim isSelected = _selectedNotes.Contains(n)
                    Dim isSlur = (n.Lyric.Trim() = "-" OrElse n.Lyric.Trim() = "ー")
                    Dim isCovered = (Not _showLyricLanes) OrElse LyricLaneService.IsNoteCoveredBySyllable(_activeGroup, n)
                    Dim isMissing = isCovered AndAlso (Not isSlur) AndAlso missingSet.Contains(i)

                    If Not isCovered Then
                        notePaint.Color = If(isSelected, New SKColor(&H4A, &H4A, &H50), New SKColor(&H34, &H34, &H38))
                    ElseIf isMissing Then
                        notePaint.Color = New SKColor(&HD1, &H86, &H16)
                    ElseIf isSlur Then
                        notePaint.Color = If(isSelected, noteSlurSelected, noteSlur)
                    Else
                        notePaint.Color = If(isSelected, noteSelected, trackColor)
                    End If

                    noteBorder.Color = If(isSelected, SKColors.White, SKColors.Transparent)

                    Dim rect As New SKRoundRect(New SKRect(x, y, x + w, y + h), 2, 2)
                    canvas.DrawRoundRect(rect, notePaint)
                    canvas.DrawRoundRect(rect, noteBorder)

                    ' Keep MIDI note bars clean when Word + Syllable lanes are visible above
                    If Not _showLyricLanes Then
                        canvas.DrawText(n.Lyric, x + 5, y + h - 5, lyricPaint)
                    End If
                Next

                If _showPitchOverlay Then
                    Dim scale = GetDpiScale()
                    Dim sungNotes = _activeGroup.Notes.Where(Function(nt) Not nt.IsRest).OrderBy(Function(nt) nt.Position).ToList()
                    Dim hasPitCurve = _activeGroup.Curves.ContainsKey("pit")

                    ' Build continuous pitch path bridging adjacent touching notes seamlessly (clean white line, NO pink halo!)
                    Using continuousPath As New SKPath(),
                          curvePaint As New SKPaint With {
                              .Color = If(_isDarkTheme, SKColors.White, New SKColor(&H20, &H20, &H24)),
                              .Style = SKPaintStyle.Stroke,
                              .StrokeWidth = 1.75F * scale,
                              .StrokeJoin = SKStrokeJoin.Round,
                              .StrokeCap = SKStrokeCap.Round,
                              .IsAntialias = True
                          },
                          nodeFill As New SKPaint With {
                              .Color = New SKColor(&H1E, &H1E, &H22),
                              .Style = SKPaintStyle.Fill,
                              .IsAntialias = True
                          },
                          nodeRim As New SKPaint With {
                              .Color = If(_isDarkTheme, SKColors.White, New SKColor(&H20, &H20, &H24)),
                              .Style = SKPaintStyle.Stroke,
                              .StrokeWidth = 1.4F * scale,
                              .IsAntialias = True
                          }

                        ' Exact OpenUtau RenderPhrase.cs:250-326 additive phrase pitch curves (zero 90-degree truncation walls!)
                        Dim phrases As New List(Of List(Of UtatteNote))()
                        For Each nt In sungNotes
                            If phrases.Count = 0 Then
                                phrases.Add(New List(Of UtatteNote) From {nt})
                            Else
                                Dim prevPhrase = phrases(phrases.Count - 1)
                                Dim lastN = prevPhrase(prevPhrase.Count - 1)
                                If Math.Abs(nt.Position - (lastN.Position + lastN.Duration)) <= 40L Then
                                    prevPhrase.Add(nt)
                                Else
                                    phrases.Add(New List(Of UtatteNote) From {nt})
                                End If
                            End If
                        Next

                        Dim stepTicks = Math.Max(4.0, 2.0 / Math.Max(0.05F, _pixelsPerTick))
                        For Each phraseNotes In phrases
                            Dim phraseStartTick = CDbl(phraseNotes(0).Position)
                            Dim phraseEndTick = CDbl(phraseNotes(phraseNotes.Count - 1).Position + phraseNotes(phraseNotes.Count - 1).Duration)
                            If TickToX(phraseEndTick) < KeyColumnWidth - 200 OrElse TickToX(phraseStartTick) > width + 200 Then Continue For

                            Dim outStartTick As Double = 0.0
                            Dim phraseCents = PitchCurveCompiler.SamplePhrasePitchCents(phraseNotes, _project.Tempo, _activeGroup.PitchMode, stepTicks, outStartTick)
                            If phraseCents.Length = 0 Then Continue For

                            Dim leadX = TickToX(outStartTick)
                            Dim leadY = CSng(rollTop + (_topMidiNote - (phraseCents(0) / 100.0)) * _rowHeight + (_rowHeight * 0.5F))
                            If outStartTick < phraseNotes(0).Position Then
                                Dim onsetX = TickToX(phraseNotes(0).Position)
                                Using leadP As New SKPaint With {.Color = New SKColor(&H98, &H9E, &HA8, 175), .StrokeWidth = 1.4F * scale, .IsAntialias = True}
                                    canvas.DrawLine(Math.Min(leadX, onsetX - (18.0F * scale)), leadY, leadX, leadY, leadP)
                                End Using
                            End If

                            For s = 0 To phraseCents.Length - 1
                                Dim tick = outStartTick + (s * stepTicks)
                                Dim pitExtra = If(hasPitCurve, ExpressionCurveService.Sample(_activeGroup, "pit", CLng(Math.Round(tick))), 0.0)
                                Dim px = TickToX(tick)
                                Dim py = CSng(rollTop + (_topMidiNote - ((phraseCents(s) + pitExtra) / 100.0)) * _rowHeight + (_rowHeight * 0.5F))
                                If s = 0 Then
                                    continuousPath.MoveTo(px, py)
                                Else
                                    continuousPath.LineTo(px, py)
                                End If
                            Next
                        Next

                        canvas.DrawPath(continuousPath, curvePaint)

                        ' Crisp hollow Mode2 control dots (OpenUtau style, matching snapped start point)
                        If _activeGroup.PitchMode = PitchMode.Mode2 Then
                            For ni = 0 To sungNotes.Count - 1
                                Dim n = sungNotes(ni)
                                Dim prevN = If(ni > 0, sungNotes(ni - 1), Nothing)
                                Dim x = TickToX(n.Position)
                                If x + (n.Duration * _pixelsPerTick) < KeyColumnWidth - 200 OrElse x > width + 200 Then Continue For
                                For Each pt In PitchCurveCompiler.ParseMode2PointsWithSnap(n, prevN)
                                    Dim ptX = TickToX(n.Position + pt.TimeMs * ticksPerMs)
                                    Dim ptY = rollTop + (_topMidiNote - (n.NoteNum + CSng(pt.OffsetDeciSemitones / 10.0))) * _rowHeight + (_rowHeight * 0.5F)
                                    canvas.DrawCircle(ptX, ptY, 3.0F * scale, nodeFill)
                                    canvas.DrawCircle(ptX, ptY, 3.0F * scale, nodeRim)
                                Next
                            Next
                        End If
                    End Using
                End If

                ' Draw OpenUtau vibrato toggle badges (~) + interactive envelope/period handles ON TOP of pitch curves!
                DrawOpenUtauVibratoControls(canvas, width, rollTop)
            End If

            If _dragMode = DragMode.MarqueeSelect Then
                Dim mRect As New SKRect(
                    Math.Min(_marqueeStartPx.X, _marqueeEndPx.X),
                    Math.Min(_marqueeStartPx.Y, _marqueeEndPx.Y),
                    Math.Max(_marqueeStartPx.X, _marqueeEndPx.X),
                    Math.Max(_marqueeStartPx.Y, _marqueeEndPx.Y))
                Using mFill As New SKPaint With {.Color = New SKColor(&H00, &H7A, &HCC, 46), .Style = SKPaintStyle.Fill},
                      mStroke As New SKPaint With {.Color = New SKColor(&H37, &H94, &HFF), .Style = SKPaintStyle.Stroke, .StrokeWidth = 1.2F}
                    canvas.DrawRect(mRect, mFill)
                    canvas.DrawRect(mRect, mStroke)
                End Using
            End If

            If _playheadTicks >= 0 Then
                Dim phX = TickToX(_playheadTicks - GetOpenPartOffsetTicks())
                If phX >= KeyColumnWidth AndAlso phX <= width Then
                    canvas.DrawLine(phX, 0, phX, rollTop + rollHeight, playheadPaint)
                End If
            End If

            ' OpenUtau-style dashed preview line for PitchLine / PitchSCurve / PitchSine tools
            If _pitchToolPreviewPts.Count > 1 Then
                Using prevPath As New SKPath(),
                      prevPaint As New SKPaint With {
                          .Color = New SKColor(&H37, &H94, &HFF),
                          .Style = SKPaintStyle.Stroke,
                          .StrokeWidth = 2.0F * GetDpiScale(),
                          .IsAntialias = True,
                          .PathEffect = SKPathEffect.CreateDash(New Single() {6.0F, 4.0F}, 0.0F)
                      }
                    For pi = 0 To _pitchToolPreviewPts.Count - 1
                        Dim pt = _pitchToolPreviewPts(pi)
                        Dim px = TickToX(pt.Tick)
                        Dim py = CSng(rollTop + (_topMidiNote - pt.Tone + 0.5) * _rowHeight)
                        If pi = 0 Then prevPath.MoveTo(px, py) Else prevPath.LineTo(px, py)
                    Next
                    canvas.DrawPath(prevPath, prevPaint)
                End Using
            End If

            ' OpenUtau-style PHONEMES lane overlaid directly on top of the lower Piano Roll!
            If _showEnvelopeStrip AndAlso _activeGroup IsNot Nothing Then
                DrawOpenUtauPhonemeAndWaveformLane(canvas, width, bl.WavePhTop, bl.WavePhH)
            End If
            canvas.Restore()

            ' Draw OPAQUE vertical piano keys ON TOP of the notes/grid/pitch layer so nothing ever bleeds across!
            canvas.Save()
            canvas.ClipRect(New SKRect(0, rollTop, KeyColumnWidth, rollTop + rollHeight))
            Using blackKeyText As New SKPaint With {.Color = SKColors.White, .TextSize = 10.0F * GetDpiScale(), .IsAntialias = True, .Typeface = _cjkTypeface}
                For midi = topInt To bottomVisible Step -1
                    Dim y = CSng(rollTop + (_topMidiNote - midi) * _rowHeight)
                    DrawVsCodePianoKeyRow(canvas, midi, y, _rowHeight, KeyColumnWidth, GetDpiScale(), keyText, blackKeyText)
                Next
            End Using
            canvas.Restore()

            If _showExpressionLane AndAlso _activeGroup IsNot Nothing Then
                DrawOpenUtauExpressionPanel(canvas, width, bl.ExprTop, bl.ExprH)
            End If
        End Using
    End Sub

    Protected Overrides Sub OnClosed(e As EventArgs)
        DetachTrackpadHook()
        _playheadTimer.Stop()
        If _vuTimer IsNot Nothing Then _vuTimer.Stop()
        _audio.Dispose()
        MyBase.OnClosed(e)
    End Sub
End Class
