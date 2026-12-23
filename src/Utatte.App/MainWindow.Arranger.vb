Imports SkiaSharp
Imports Utatte.Core.Arranger
Imports Utatte.Core.Models
Imports Utatte.Phonemizers.BuiltIn

Partial Class MainWindow
    Private _showArrangerLane As Boolean = True
    Private _bottomPaneCollapsed As Boolean = False
    Private _dragArrangerSection As ArrangerSection
    Private _dragArrangerResize As Boolean
    Private _dragArrangerOrigStart As Long
    Private _dragArrangerOrigDur As Long
    Private _dragArrangerStartX As Single
    Private _dragArrangerDropTick As Long = -1
    Private _dragArrangerDuplicate As Boolean
    Private _selectedArrangerSection As ArrangerSection

    Private Function GetArrangerLaneHeight(scale As Single) As Single
        ' Static pinned Arranger lane directly above tracks (always visible in Arranger View)
        Return 28.0F * scale
    End Function

    ' ═══ Settings Page (Menu Bar) ══════════════════════════════════
    Private Sub OnOpenSettings(sender As Object, e As RoutedEventArgs)
        Dim win As New SettingsWindow(
            _settings,
            _library.RootDirectory,
            _showArrangementView,
            AddressOf ApplySettingsLive,
            Sub() OnResetAudio(Me, Nothing)) With {
            .Owner = Me
        }
        win.ShowDialog()
        If win.ShowTracksView <> _showArrangementView Then
            SetArrangementViewVisible(win.ShowTracksView)
        End If
    End Sub

    Private Sub ApplySettingsLive()
        _showArrangerLane = _settings.ShowArrangerLane
        _showLyricLanes = _settings.ShowLyricLanes
        _showPitchOverlay = _settings.ShowPitchOverlay
        _showEnvelopeStrip = _settings.ShowEnvelopeStrip
        _showExpressionLane = _settings.ShowExpressionLane
        _showMixerConsole = _settings.ShowMixerConsole
        _project.UseBuiltInWavtool = _settings.UseBuiltInWavtool
        _project.UseWorldlineR = _settings.UseWorldlineR
        _worldlineEngine.CustomDllPath = _settings.WorldlineDllPath

        If TglArrangerIcon IsNot Nothing Then TglArrangerIcon.IsChecked = _showArrangerLane
        If TxtTimebaseVal IsNot Nothing Then TxtTimebaseVal.Text = _settings.TimebaseMode
        If TxtSnapModeVal IsNot Nothing Then TxtSnapModeVal.Text = _settings.SnapMode
        If ExprSelectorPanel IsNot Nothing Then ExprSelectorPanel.Visibility = Visibility.Collapsed
        If MenuUseBuiltInWavtool IsNot Nothing Then MenuUseBuiltInWavtool.IsChecked = _settings.UseBuiltInWavtool
        SyncNoteEditorToolbarButtons()

        UpdateActiveEngineSummary()
        RefreshBrowserList()
        SetBrowserVisible(_settings.ShowBrowserPanel)
        ApplyTheme(_settings.IsDarkTheme)
        UpdateBottomPaneLayout()
        If Not _showArrangementView AndAlso Not _showAudioEditor Then
            LyricInputBar.Visibility = If(_showLyricLanes, Visibility.Visible, Visibility.Collapsed)
        End If
        ArrangementCanvas.InvalidateVisual()
        PianoRollCanvas.InvalidateVisual()
    End Sub

    Private Sub OnToggleArrangerLaneButton(sender As Object, e As RoutedEventArgs)
        _showArrangerLane = Boolean.Equals(TglArrangerIcon.IsChecked, True)
        _settings.ShowArrangerLane = _showArrangerLane
        _settings.Save()
        ArrangementCanvas.InvalidateVisual()
    End Sub

    Private Sub OnSwitchBottomPaneMode(sender As Object, e As RoutedEventArgs)
        _showMixerConsole = Not _showMixerConsole
        _bottomPaneCollapsed = False
        UpdateBottomPaneLayout()
    End Sub

    Private Sub OnCollapseBottomPane(sender As Object, e As RoutedEventArgs)
        _bottomPaneCollapsed = Not _bottomPaneCollapsed
        UpdateBottomPaneLayout()
    End Sub

    Private Sub UpdateBottomPaneLayout()
        ' Bottom Mixer console was replaced by the full-page Mixer tab — keep row collapsed permanently
        If BottomPanelRow IsNot Nothing Then BottomPanelRow.Height = New GridLength(0)
        If DetailBorder IsNot Nothing Then DetailBorder.Visibility = Visibility.Collapsed
    End Sub

    ' ═══ Arranger Section Context Menu (Dynamic presets + explicit grouping + delete popup) ═══
    Private Sub ShowArrangerContextMenu(sec As ArrangerSection)
        Dim cm = CreateFlatLegacyMenu()

        If sec IsNot Nothing Then
            Dim nameMenu As New MenuItem With {.Header = "Set Section Name", .Foreground = Brushes.White}
            For Each preset In ArrangerService.SectionPresets
                Dim p = preset
                Dim nextName = ArrangerService.GetNextAvailablePresetName(_project, p.Name)
                Dim nItem As New MenuItem With {.Header = nextName, .Foreground = Brushes.White}
                AddHandler nItem.Click, Sub(s, ev)
                                            PushUndo()
                                            sec.Name = nextName
                                            sec.ColorHex = p.ColorHex
                                            ArrangementCanvas.InvalidateVisual()
                                        End Sub
                nameMenu.Items.Add(nItem)
            Next
            nameMenu.Items.Add(New Separator())
            Dim customItem As New MenuItem With {.Header = "Custom…", .Foreground = Brushes.White}
            AddHandler customItem.Click, Sub(s, ev)
                                             Dim input = ShowRenameSectionDialog(sec.Name)
                                             If Not String.IsNullOrWhiteSpace(input) Then
                                                 PushUndo()
                                                 sec.Name = input.Trim()
                                                 ArrangementCanvas.InvalidateVisual()
                                             End If
                                         End Sub
            nameMenu.Items.Add(customItem)
            cm.Items.Add(nameMenu)

            Dim editGroupItem As New MenuItem With {.Header = "Edit Grouped Parts…", .Foreground = Brushes.White}
            AddHandler editGroupItem.Click, Sub(s, ev)
                                                If ShowAddOrEditSectionDialog(sec, sec.Name) Then
                                                    UpdateHorizontalScrollRanges()
                                                    ArrangementCanvas.InvalidateVisual()
                                                End If
                                            End Sub
            cm.Items.Add(editGroupItem)

            Dim dupItem As New MenuItem With {.Header = "Duplicate Section (with grouped parts)", .Foreground = Brushes.White}
            AddHandler dupItem.Click, Sub(s, ev)
                                          PushUndo()
                                          ArrangerService.DuplicateSectionAndContents(_project, sec.Id, sec.StartTick + sec.DurationTicks)
                                          UpdateHorizontalScrollRanges()
                                          ArrangementCanvas.InvalidateVisual()
                                          TxtStatus.Text = $"Duplicated section '{sec.Name}' with grouped parts."
                                      End Sub
            cm.Items.Add(dupItem)
            cm.Items.Add(New Separator())
        End If

        Dim addItem As New MenuItem With {.Header = "Add New Section…", .Foreground = Brushes.White}
        AddHandler addItem.Click, Sub(s, ev)
                                      If ShowAddOrEditSectionDialog(Nothing, "Chorus") Then
                                          UpdateHorizontalScrollRanges()
                                          ArrangementCanvas.InvalidateVisual()
                                      End If
                                  End Sub
        cm.Items.Add(addItem)

        If sec IsNot Nothing Then
            cm.Items.Add(New Separator())
            Dim delItem As New MenuItem With {.Header = "Delete Section…", .Foreground = New SolidColorBrush(Color.FromRgb(&HF4, &H87, &H71))}
            AddHandler delItem.Click, Sub(s, ev)
                                          Dim msg = $"Delete Arranger section '{sec.Name}'?{Environment.NewLine}{Environment.NewLine}" &
                                                    $"Yes       — Delete section marker ONLY (ungroup parts & remove '({sec.Name})' suffix){Environment.NewLine}" &
                                                    $"No        — Delete section AND its grouped parts/clips (Ripple){Environment.NewLine}" &
                                                    $"Cancel  — Keep section"
                                          Dim ans = MessageBox.Show(msg, "Confirm Delete Section", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning)
                                          If ans = MessageBoxResult.Cancel Then Return
                                          PushUndo()
                                          If ans = MessageBoxResult.Yes Then
                                              ArrangerService.DeleteSection(_project, sec.Id, deleteContents:=False)
                                          Else
                                              ArrangerService.DeleteSection(_project, sec.Id, deleteContents:=True, ripple:=True)
                                          End If
                                          UpdateHorizontalScrollRanges()
                                          ArrangementCanvas.InvalidateVisual()
                                      End Sub
            cm.Items.Add(delItem)
        End If

        cm.IsOpen = True
    End Sub

    Private Function ShowRenameSectionDialog(currentName As String) As String
        Dim dlg As New Window With {
            .Title = "Rename Arranger Section",
            .Width = 340,
            .Height = 132,
            .WindowStartupLocation = WindowStartupLocation.CenterOwner,
            .Owner = Me,
            .ResizeMode = ResizeMode.NoResize,
            .Background = New SolidColorBrush(Color.FromRgb(&H25, &H25, &H26)),
            .Foreground = New SolidColorBrush(Color.FromRgb(&HD4, &HD4, &HD4))
        }
        Dim root As New StackPanel With {.Margin = New Thickness(14)}
        root.Children.Add(New TextBlock With {.Text = "Section name:", .FontSize = 11.5, .Margin = New Thickness(0, 0, 0, 6)})
        Dim box As New TextBox With {
            .Text = currentName,
            .Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H1E)),
            .Foreground = Brushes.White,
            .BorderBrush = New SolidColorBrush(Color.FromRgb(&H00, &H7A, &HCC)),
            .BorderThickness = New Thickness(1),
            .Padding = New Thickness(6, 4, 6, 4)
        }
        root.Children.Add(box)

        Dim btns As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Right, .Margin = New Thickness(0, 12, 0, 0)}
        Dim okBtn As New Button With {.Content = "OK", .Width = 70, .Margin = New Thickness(0, 0, 6, 0), .IsDefault = True, .Background = New SolidColorBrush(Color.FromRgb(&H00, &H7A, &HCC)), .Foreground = Brushes.White}
        Dim cancelBtn As New Button With {.Content = "Cancel", .Width = 70, .IsCancel = True}
        AddHandler okBtn.Click, Sub(s, ev) dlg.DialogResult = True
        btns.Children.Add(okBtn)
        btns.Children.Add(cancelBtn)
        root.Children.Add(btns)
        dlg.Content = root
        AddHandler dlg.Loaded, Sub(s, ev)
                                   box.Focus()
                                   box.SelectAll()
                               End Sub
        Return If(dlg.ShowDialog() = True, box.Text, Nothing)
    End Function

    Private Function CreateFlatLegacyMenu() As ContextMenu
        Return New ContextMenu With {
            .Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H1E)),
            .Foreground = New SolidColorBrush(Color.FromRgb(&HE0, &HE0, &HE0)),
            .BorderBrush = New SolidColorBrush(Color.FromRgb(&H55, &H55, &H55)),
            .BorderThickness = New Thickness(1)
        }
    End Function

    Private Sub ShowTrackSingerPickerMenu(tr As UtatteTrack)
        Dim cm = CreateFlatLegacyMenu()
        If _singers.Count = 0 Then
            cm.Items.Add(New MenuItem With {.Header = "No singers installed yet — use Library > Singers > Import", .IsEnabled = False})
        Else
            For Each sInfo In _singers
                Dim captured = sInfo
                Dim item As New MenuItem With {
                    .Header = $"{captured.Name} ({captured.DetectedStyle})",
                    .Foreground = New SolidColorBrush(Color.FromRgb(&HE0, &HE0, &HE0)),
                    .IsChecked = String.Equals(tr.VoicebankId, captured.Id, StringComparison.OrdinalIgnoreCase)
                }
                AddHandler item.Click, Sub(s, ev)
                                           tr.VoicebankId = captured.Id
                                           If tr Is _activeTrack Then ActivateSinger(captured)
                                           RebuildTrackListUi()
                                           ArrangementCanvas.InvalidateVisual()
                                       End Sub
                cm.Items.Add(item)
            Next
        End If
        cm.IsOpen = True
    End Sub

    Private Sub ShowTrackPhonemizerPickerMenu(tr As UtatteTrack)
        Dim cm = CreateFlatLegacyMenu()
        For Each ph In PhonemizerRegistry.All
            Dim captured = ph
            Dim item As New MenuItem With {
                .Header = captured.DisplayName,
                .Foreground = New SolidColorBrush(Color.FromRgb(&HE0, &HE0, &HE0)),
                .IsChecked = String.Equals(tr.PhonemizerId, captured.Id, StringComparison.OrdinalIgnoreCase)
            }
            AddHandler item.Click, Sub(s, ev)
                                       tr.PhonemizerId = captured.Id
                                       If tr Is _activeTrack Then
                                           _activePhonemizer = captured
                                           Dim pIdx = PhonemizerRegistry.All.ToList().FindIndex(Function(p) p.Id = captured.Id)
                                           If pIdx >= 0 Then CmbPhonemizer.SelectedIndex = pIdx
                                       End If
                                       ArrangementCanvas.InvalidateVisual()
                                       PianoRollCanvas.InvalidateVisual()
                                   End Sub
            cm.Items.Add(item)
        Next
        cm.IsOpen = True
    End Sub
End Class
