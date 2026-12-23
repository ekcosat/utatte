Imports System.IO
Imports System.Windows.Threading
Imports Utatte.Audio.Mixing
Imports Utatte.Core.Models

Partial Class MainWindow
    Private _mixerPageIndex As Integer = 0
    Private _selectedFxSlotIndex As Integer = 0
    Private _selectedFxParamIndex As Integer = 0
    Private _tapTimesMs As New List(Of Double)()
    Private _tapWatch As New Diagnostics.Stopwatch()
    Private _vuTimer As DispatcherTimer
    Private _vuMeterLeftFill As Border
    Private _vuMeterRightFill As Border
    Private _vuPeakDisplayL As Double
    Private _vuPeakDisplayR As Double
    Private _mixerChkLoop As CheckBox
    Private _mixerTxtTempo As TextBox
    Private _mixerSldTempo As Slider

    Private Const ChannelsPerMixerPage As Integer = 4

    Private Sub EnsureVuMeterTimer()
        If _vuTimer IsNot Nothing Then Return
        _vuTimer = New DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(45)}
        AddHandler _vuTimer.Tick, Sub()
                                      If Not _showMixerView OrElse _vuMeterLeftFill Is Nothing OrElse _vuMeterRightFill Is Nothing Then Return
                                      Dim rawL = CDbl(_audio.PeakLeft)
                                      Dim rawR = CDbl(_audio.PeakRight)
                                      _vuPeakDisplayL = If(rawL >= _vuPeakDisplayL, rawL, _vuPeakDisplayL * 0.84)
                                      _vuPeakDisplayR = If(rawR >= _vuPeakDisplayR, rawR, _vuPeakDisplayR * 0.84)
                                      Dim maxH = 112.0
                                      _vuMeterLeftFill.Height = Math.Clamp(_vuPeakDisplayL, 0.0, 1.0) * maxH
                                      _vuMeterRightFill.Height = Math.Clamp(_vuPeakDisplayR, 0.0, 1.0) * maxH
                                  End Sub
        _vuTimer.Start()
    End Sub

    Private Sub SyncMixerGeneralControls()
        If _mixerChkLoop IsNot Nothing Then _mixerChkLoop.IsChecked = _project.LoopSong
        If _mixerTxtTempo IsNot Nothing Then _mixerTxtTempo.Text = _project.Tempo.ToString("0.00")
        If _mixerSldTempo IsNot Nothing Then _mixerSldTempo.Value = Math.Clamp(_project.Tempo, 40.0, 260.0)
    End Sub

    Private Function MakeDarkCard(padding As Thickness) As Border
        Return New Border With {
            .Background = New SolidColorBrush(Color.FromRgb(&H25, &H25, &H26)),
            .BorderBrush = New SolidColorBrush(Color.FromRgb(&H38, &H38, &H3D)),
            .BorderThickness = New Thickness(1),
            .Padding = padding
        }
    End Function

    Private Function MakeDarkInputBox(text As String, width As Double) As TextBox
        Return New TextBox With {
            .Text = text,
            .Width = width,
            .Height = 22,
            .Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H1E)),
            .Foreground = New SolidColorBrush(Color.FromRgb(&HE6, &HE6, &HEC)),
            .BorderBrush = New SolidColorBrush(Color.FromRgb(&H50, &H50, &H56)),
            .BorderThickness = New Thickness(1),
            .Padding = New Thickness(5, 1, 5, 1),
            .VerticalContentAlignment = VerticalAlignment.Center
        }
    End Function

    Private Function MakeFlatCombo(width As Double) As ComboBox
        Return New ComboBox With {
            .Width = width,
            .Height = 22,
            .FontSize = 10.5,
            .Template = CType(FindResource("FlatLegacyComboBoxTemplate"), ControlTemplate)
        }
    End Function

    ''' <summary>
    ''' OpenMPT-inspired full-page Mixer / General view (Ctrl_gen.cpp + View_gen.cpp),
    ''' styled in VS Code dark with real flat legacy WPF ComboBoxes, Solo instead of Surround,
    ''' safe default-engine selector preserving per-note ENG overrides, Export dropdown incl. .utatte,
    ''' and only the 3 essential built-in vocal FX (Gain, EQ 3-Band, Reverb).
    ''' </summary>
    Private Sub BuildOrRefreshMixerGeneralView()
        If MixerViewHost Is Nothing OrElse _project Is Nothing Then Return
        _project.EnsureFxSlots()
        EnsureVuMeterTimer()
        MixerViewHost.Children.Clear()

        Dim scroll As New ScrollViewer With {
            .VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            .HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            .Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H1E))
        }
        Dim root As New StackPanel With {.Margin = New Thickness(12, 10, 12, 14)}

        ' ═══ 1. TOP PANEL: General & Master (OpenMPT Ctrl_gen.cpp) ═══
        Dim topCard = MakeDarkCard(New Thickness(12, 10, 12, 10))
        topCard.Margin = New Thickness(0, 0, 0, 10)
        Dim topGrid As New Grid()
        topGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1.5, GridUnitType.Star)})
        topGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(12)})
        topGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(0.95, GridUnitType.Star)})
        topGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(12)})
        topGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1.25, GridUnitType.Star)})
        topGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(12)})
        topGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(46)})

        ' Column 0: Project Name / Artist / Track Count / Default Resampler (ENG-safe!) / Export Dropdown
        Dim metaStack As New StackPanel()
        Dim nameRow As New DockPanel With {.Margin = New Thickness(0, 0, 0, 6)}
        nameRow.Children.Add(New TextBlock With {.Text = "Name:", .Width = 52, .FontSize = 11, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim txtTitle = MakeDarkInputBox(_project.Title, Double.NaN)
        AddHandler txtTitle.LostFocus, Sub() _project.Title = txtTitle.Text.Trim()
        nameRow.Children.Add(txtTitle)
        metaStack.Children.Add(nameRow)

        Dim artistRow As New DockPanel With {.Margin = New Thickness(0, 0, 0, 6)}
        artistRow.Children.Add(New TextBlock With {.Text = "Artist:", .Width = 52, .FontSize = 11, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim txtArtist = MakeDarkInputBox(_project.Artist, Double.NaN)
        AddHandler txtArtist.LostFocus, Sub() _project.Artist = txtArtist.Text.Trim()
        artistRow.Children.Add(txtArtist)
        metaStack.Children.Add(artistRow)

        Dim vocalCount = _project.Tracks.Where(Function(t) t.AudioClips.Count = 0).Count()
        Dim audioCount = _project.Tracks.Count - vocalCount
        Dim summaryRow As New DockPanel With {.Margin = New Thickness(0, 0, 0, 6)}
        summaryRow.Children.Add(New TextBlock With {.Text = "Format:", .Width = 52, .FontSize = 11, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim btnSummary As New Button With {
            .Content = $"UTATTE · {_project.Tracks.Count} track(s) ({vocalCount} vocal, {audioCount} audio)",
            .HorizontalContentAlignment = HorizontalAlignment.Left,
            .Height = 22
        }
        summaryRow.Children.Add(btnSummary)
        metaStack.Children.Add(summaryRow)

        Dim resRow As New DockPanel With {.Margin = New Thickness(0, 0, 0, 2)}
        resRow.Children.Add(New TextBlock With {.Text = "Default:", .Width = 52, .FontSize = 11, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim cmbDefaultRes = MakeFlatCombo(Double.NaN)
        cmbDefaultRes.Items.Add("WORLDLINE-R (Built-in)")
        Dim resEntries = _resamplers.Where(Function(r) File.Exists(r.FilePath)).ToList()
        Dim selResIdx = If(_project.UseWorldlineR, 0, -1)
        For ri = 0 To resEntries.Count - 1
            cmbDefaultRes.Items.Add(Path.GetFileName(resEntries(ri).FilePath))
            If Not _project.UseWorldlineR AndAlso String.Equals(resEntries(ri).FilePath, _project.DefaultResamplerPath, StringComparison.OrdinalIgnoreCase) Then
                selResIdx = ri + 1
            End If
        Next
        If selResIdx < 0 Then selResIdx = 0
        cmbDefaultRes.SelectedIndex = selResIdx
        AddHandler cmbDefaultRes.SelectionChanged, Sub()
                                                       If cmbDefaultRes.SelectedIndex = 0 Then
                                                           _project.UseWorldlineR = True
                                                           _settings.UseWorldlineR = True
                                                       Else
                                                           Dim idx = cmbDefaultRes.SelectedIndex - 1
                                                           If idx >= 0 AndAlso idx < resEntries.Count Then
                                                               _project.UseWorldlineR = False
                                                               _settings.UseWorldlineR = False
                                                               _project.DefaultResamplerPath = resEntries(idx).FilePath
                                                               _settings.ResamplerPath = resEntries(idx).FilePath
                                                           End If
                                                       End If
                                                       _settings.Save()
                                                       UpdateActiveEngineSummary()
                                                   End Sub
        resRow.Children.Add(cmbDefaultRes)
        metaStack.Children.Add(resRow)

        ' Explicit safety reassurance for multi-resampler vocal tuning!
        metaStack.Children.Add(New TextBlock With {
            .Text = "Default fallback only · per-note ENG overrides are preserved",
            .FontSize = 9.5,
            .Foreground = New SolidColorBrush(Color.FromRgb(&H7A, &HB8, &HE8)),
            .Margin = New Thickness(52, 0, 0, 8)
        })

        Dim expBtn As New Button With {
            .Content = "Export  ▾",
            .Width = 120,
            .HorizontalAlignment = HorizontalAlignment.Left,
            .Background = New SolidColorBrush(Color.FromRgb(&H00, &H7A, &HCC)),
            .Foreground = Brushes.White
        }
        AddHandler expBtn.Click, AddressOf OnExportDropdownClick
        metaStack.Children.Add(expBtn)

        Grid.SetColumn(metaStack, 0)
        topGrid.Children.Add(metaStack)

        ' Column 2: Tempo + OpenMPT least-squares Tap Tempo + Loop Start / Loop Song
        Dim tempoCard = New Border With {.Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H20)), .BorderBrush = New SolidColorBrush(Color.FromRgb(&H34, &H34, &H38)), .BorderThickness = New Thickness(1), .Padding = New Thickness(9, 7, 9, 7)}
        Dim tGrid As New Grid()
        tGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        tGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(8)})
        tGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})

        Dim leftT As New StackPanel()
        leftT.Children.Add(New TextBlock With {.Text = "Initial Tempo", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .Margin = New Thickness(0, 0, 0, 4)})
        _mixerSldTempo = New Slider With {.Orientation = Orientation.Vertical, .Minimum = 40, .Maximum = 260, .Value = Math.Clamp(_project.Tempo, 40.0, 260.0), .Height = 64, .HorizontalAlignment = HorizontalAlignment.Left}
        _mixerTxtTempo = MakeDarkInputBox(_project.Tempo.ToString("0.00"), 64)
        _mixerTxtTempo.HorizontalAlignment = HorizontalAlignment.Left
        _mixerTxtTempo.Margin = New Thickness(0, 4, 0, 0)
        Dim btnTap As New Button With {.Content = "Tap", .Width = 54, .Height = 22, .Margin = New Thickness(0, 4, 0, 0), .HorizontalAlignment = HorizontalAlignment.Left}
        AddHandler btnTap.Click, AddressOf OnTapTempoClick
        AddHandler _mixerSldTempo.ValueChanged, Sub()
                                                    Dim v = Math.Round(_mixerSldTempo.Value, 1)
                                                    If Math.Abs(v - _project.Tempo) < 0.05 Then Return
                                                    _project.Tempo = v
                                                    _mixerTxtTempo.Text = v.ToString("0.00")
                                                    TxtTempo.Text = v.ToString("0.00")
                                                End Sub
        AddHandler _mixerTxtTempo.LostFocus, Sub()
                                                 Dim parsed As Double
                                                 If Double.TryParse(_mixerTxtTempo.Text, parsed) Then
                                                     parsed = Math.Clamp(parsed, 20.0, 320.0)
                                                     _project.Tempo = parsed
                                                     _mixerSldTempo.Value = Math.Clamp(parsed, 40.0, 260.0)
                                                     TxtTempo.Text = parsed.ToString("0.00")
                                                 End If
                                             End Sub
        leftT.Children.Add(_mixerSldTempo)
        leftT.Children.Add(_mixerTxtTempo)
        leftT.Children.Add(btnTap)
        Grid.SetColumn(leftT, 0)
        tGrid.Children.Add(leftT)

        Dim rightT As New StackPanel()
        rightT.Children.Add(New TextBlock With {.Text = "Loop Start (Bar)", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .Margin = New Thickness(0, 0, 0, 4)})
        Dim txtLoopBar = MakeDarkInputBox(_project.LoopStartBar.ToString(), 52)
        txtLoopBar.HorizontalAlignment = HorizontalAlignment.Left
        AddHandler txtLoopBar.LostFocus, Sub()
                                             Dim b As Integer
                                             If Integer.TryParse(txtLoopBar.Text, b) Then
                                                 _project.LoopStartBar = Math.Max(1, b)
                                                 UpdateLoopStartSeconds()
                                             End If
                                         End Sub
        rightT.Children.Add(txtLoopBar)
        _mixerChkLoop = New CheckBox With {.Content = "Loop Song", .IsChecked = _project.LoopSong, .Foreground = New SolidColorBrush(Color.FromRgb(&HD8, &HD8, &HDE)), .Margin = New Thickness(0, 12, 0, 6)}
        AddHandler _mixerChkLoop.Click, Sub()
                                            _project.LoopSong = Boolean.Equals(_mixerChkLoop.IsChecked, True)
                                            _audio.LoopEnabled = _project.LoopSong
                                            If TglLoopSong IsNot Nothing Then TglLoopSong.IsChecked = _project.LoopSong
                                            UpdateLoopStartSeconds()
                                        End Sub
        rightT.Children.Add(_mixerChkLoop)
        rightT.Children.Add(New TextBlock With {.Text = $"PPQ: {_project.Resolution}", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&H80, &H80, &H88)), .Margin = New Thickness(0, 8, 0, 0)})
        rightT.Children.Add(New TextBlock With {.Text = $"Meter: {_project.TimeSigNumerator}/{_project.TimeSigDenominator}", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&H80, &H80, &H88)), .Margin = New Thickness(0, 2, 0, 0)})
        Grid.SetColumn(rightT, 2)
        tGrid.Children.Add(rightT)
        tempoCard.Child = tGrid
        Grid.SetColumn(tempoCard, 2)
        topGrid.Children.Add(tempoCard)

        ' Column 4: Global / Vocal / Audio Bus Volume Faders
        Dim busCard = New Border With {.Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H20)), .BorderBrush = New SolidColorBrush(Color.FromRgb(&H34, &H34, &H38)), .BorderThickness = New Thickness(1), .Padding = New Thickness(9, 7, 9, 7)}
        Dim busGrid As New Grid()
        busGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        busGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        busGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})

        busGrid.Children.Add(MakeBusFader("Master Vol", _project.GlobalVolume, Sub(v) _project.GlobalVolume = v, 0))
        busGrid.Children.Add(MakeBusFader("Vocal Vol", _project.VocalVolume, Sub(v) _project.VocalVolume = v, 1))
        busGrid.Children.Add(MakeBusFader("Audio Vol", _project.AudioVolume, Sub(v) _project.AudioVolume = v, 2))
        busCard.Child = busGrid
        Grid.SetColumn(busCard, 4)
        topGrid.Children.Add(busCard)

        ' Column 6: Live Stereo L/R Peak Meters
        Dim vuStack As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Center, .VerticalAlignment = VerticalAlignment.Center}
        Dim grad As New LinearGradientBrush With {.StartPoint = New Point(0, 1), .EndPoint = New Point(0, 0)}
        grad.GradientStops.Add(New GradientStop(Color.FromRgb(&H28, &HC0, &H60), 0.0))
        grad.GradientStops.Add(New GradientStop(Color.FromRgb(&HE5, &HC0, &H38), 0.72))
        grad.GradientStops.Add(New GradientStop(Color.FromRgb(&HE8, &H48, &H48), 1.0))

        Dim lTrack As New Border With {.Width = 16, .Height = 114, .Background = New SolidColorBrush(Color.FromRgb(&H12, &H12, &H14)), .BorderBrush = New SolidColorBrush(Color.FromRgb(&H3C, &H3C, &H42)), .BorderThickness = New Thickness(1), .Margin = New Thickness(0, 0, 4, 0)}
        _vuMeterLeftFill = New Border With {.Background = grad, .Height = 0, .VerticalAlignment = VerticalAlignment.Bottom}
        lTrack.Child = _vuMeterLeftFill
        Dim rTrack As New Border With {.Width = 16, .Height = 114, .Background = New SolidColorBrush(Color.FromRgb(&H12, &H12, &H14)), .BorderBrush = New SolidColorBrush(Color.FromRgb(&H3C, &H3C, &H42)), .BorderThickness = New Thickness(1)}
        _vuMeterRightFill = New Border With {.Background = grad, .Height = 0, .VerticalAlignment = VerticalAlignment.Bottom}
        rTrack.Child = _vuMeterRightFill
        vuStack.Children.Add(lTrack)
        vuStack.Children.Add(rTrack)
        Grid.SetColumn(vuStack, 6)
        topGrid.Children.Add(vuStack)

        topCard.Child = topGrid
        root.Children.Add(topCard)

        ' ═══ 2. MIDDLE PANEL: Paginated 4-Channel Strips (OpenMPT View_gen.cpp) ═══
        Dim totalPages = Math.Max(1, CInt(Math.Ceiling(_project.Tracks.Count / CDbl(ChannelsPerMixerPage))))
        If _mixerPageIndex >= totalPages Then _mixerPageIndex = totalPages - 1
        If _mixerPageIndex < 0 Then _mixerPageIndex = 0

        Dim tabBar As New StackPanel With {.Orientation = Orientation.Horizontal, .Margin = New Thickness(0, 0, 0, 4)}
        For pg = 0 To totalPages - 1
            Dim capturedPg = pg
            Dim sNum = pg * ChannelsPerMixerPage + 1
            Dim endNum = Math.Min(_project.Tracks.Count, sNum + ChannelsPerMixerPage - 1)
            Dim tBtn As New Button With {
                .Content = $"{sNum} - {Math.Max(sNum, endNum)}",
                .Height = 22,
                .Padding = New Thickness(10, 0, 10, 0),
                .Margin = New Thickness(0, 0, 3, 0),
                .Background = New SolidColorBrush(If(pg = _mixerPageIndex, Color.FromRgb(&H09, &H47, &H71), Color.FromRgb(&H2A, &H2A, &H2E))),
                .Foreground = New SolidColorBrush(If(pg = _mixerPageIndex, Colors.White, Color.FromRgb(&HCC, &HCC, &HCC)))
            }
            AddHandler tBtn.Click, Sub()
                                       _mixerPageIndex = capturedPg
                                       BuildOrRefreshMixerGeneralView()
                                   End Sub
            tabBar.Children.Add(tBtn)
        Next
        root.Children.Add(tabBar)

        Dim stripsGrid As New Grid With {.Margin = New Thickness(0, 0, 0, 10)}
        For c = 0 To ChannelsPerMixerPage - 1
            If c > 0 Then stripsGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(8)})
            stripsGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        Next

        For slotIdx = 0 To ChannelsPerMixerPage - 1
            Dim trIdx = _mixerPageIndex * ChannelsPerMixerPage + slotIdx
            If trIdx >= _project.Tracks.Count Then Exit For
            Dim tr = _project.Tracks(trIdx)
            Dim strip = BuildMixerChannelStrip(tr, trIdx + 1)
            Grid.SetColumn(strip, slotIdx * 2)
            stripsGrid.Children.Add(strip)
        Next
        root.Children.Add(stripsGrid)

        ' ═══ 3. BOTTOM PANEL: Essential FX Plugins Rack (Gain / EQ / Reverb) ═══
        root.Children.Add(BuildEssentialPluginsRack())

        scroll.Content = root
        MixerViewHost.Children.Add(scroll)
    End Sub

    Private Function MakeBusFader(title As String, currentVal As Double, onChange As Action(Of Double), colIndex As Integer) As FrameworkElement
        Dim stack As New StackPanel With {.HorizontalAlignment = HorizontalAlignment.Center}
        stack.Children.Add(New TextBlock With {.Text = title, .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .HorizontalAlignment = HorizontalAlignment.Center, .Margin = New Thickness(0, 0, 0, 4)})
        Dim sld As New Slider With {.Orientation = Orientation.Vertical, .Minimum = 0.0, .Maximum = 200.0, .Value = Math.Clamp(currentVal * 100.0, 0.0, 200.0), .Height = 68, .HorizontalAlignment = HorizontalAlignment.Center}
        Dim txt = MakeDarkInputBox($"{CInt(Math.Round(currentVal * 100.0))}%", 50)
        txt.HorizontalAlignment = HorizontalAlignment.Center
        txt.HorizontalContentAlignment = HorizontalAlignment.Center
        txt.Margin = New Thickness(0, 4, 0, 0)
        AddHandler sld.ValueChanged, Sub()
                                         Dim pct = Math.Round(sld.Value)
                                         onChange(pct / 100.0)
                                         txt.Text = $"{CInt(pct)}%"
                                     End Sub
        AddHandler txt.LostFocus, Sub()
                                      Dim raw = txt.Text.Replace("%", "").Trim()
                                      Dim p As Double
                                      If Double.TryParse(raw, p) Then
                                          p = Math.Clamp(p, 0.0, 200.0)
                                          onChange(p / 100.0)
                                          sld.Value = p
                                      End If
                                  End Sub
        stack.Children.Add(sld)
        stack.Children.Add(txt)
        Grid.SetColumn(stack, colIndex)
        Return stack
    End Function

    ''' <summary>
    ''' OpenMPT Ctrl_gen.cpp:200-250 least-squares linear regression Tap Tempo!
    ''' </summary>
    Private Sub OnTapTempoClick(sender As Object, e As RoutedEventArgs)
        If Not _tapWatch.IsRunning Then _tapWatch.Start()
        Dim nowMs = _tapWatch.Elapsed.TotalMilliseconds
        If _tapTimesMs.Count > 0 AndAlso (nowMs - _tapTimesMs(_tapTimesMs.Count - 1)) >= 2000.0 Then
            _tapTimesMs.Clear()
        End If
        If _tapTimesMs.Count >= 32 Then _tapTimesMs.RemoveAt(0)
        _tapTimesMs.Add(nowMs)
        If _tapTimesMs.Count <= 1 Then Return

        Dim n = _tapTimesMs.Count
        Dim sum = 0.0
        Dim weightedSum = 0.0
        For i = 0 To n - 1
            sum += _tapTimesMs(i)
            weightedSum += i * _tapTimesMs(i)
        Next
        Dim lenSum = n * (n - 1) / 2.0
        Dim lenSumSum = lenSum * (2 * n - 1) / 3.0
        Dim msPerBeat = (n * weightedSum - lenSum * sum) / (lenSumSum * n - lenSum * lenSum)
        If msPerBeat <= 50.0 Then Return
        Dim bpm = Math.Clamp(Math.Round(60000.0 / msPerBeat, 2), 40.0, 260.0)
        _project.Tempo = bpm
        If _mixerTxtTempo IsNot Nothing Then _mixerTxtTempo.Text = bpm.ToString("0.00")
        If _mixerSldTempo IsNot Nothing Then _mixerSldTempo.Value = bpm
        TxtTempo.Text = bpm.ToString("0.00")
    End Sub

    Private Function BuildMixerChannelStrip(tr As UtatteTrack, trackNum As Integer) As Border
        Dim card = MakeDarkCard(New Thickness(9, 8, 9, 8))
        Dim stack As New StackPanel()

        Dim hdr As New DockPanel With {.Margin = New Thickness(0, 0, 0, 5)}
        Dim colorBrush As SolidColorBrush = New SolidColorBrush(Color.FromRgb(&HE0, &H52, &H8A))
        Try
            colorBrush = New SolidColorBrush(CType(ColorConverter.ConvertFromString(tr.ColorHex), Color))
        Catch
        End Try
        Dim swatch As New Border With {.Width = 34, .Height = 12, .Background = colorBrush, .BorderBrush = New SolidColorBrush(Color.FromRgb(&H50, &H50, &H55)), .BorderThickness = New Thickness(1), .Cursor = Cursors.Hand, .ToolTip = "Click to cycle track color"}
        AddHandler swatch.MouseLeftButtonDown, Sub()
                                                   Dim idx = Array.IndexOf(TrackPalette, tr.ColorHex)
                                                   tr.ColorHex = TrackPalette((idx + 1) Mod TrackPalette.Length)
                                                   BuildOrRefreshMixerGeneralView()
                                                   ArrangementCanvas.InvalidateVisual()
                                               End Sub
        DockPanel.SetDock(swatch, Dock.Right)
        hdr.Children.Add(swatch)
        hdr.Children.Add(New TextBlock With {.Text = $"Channel {trackNum}", .FontSize = 10.5, .Foreground = New SolidColorBrush(Color.FromRgb(&HBB, &HBB, &HC2)), .VerticalAlignment = VerticalAlignment.Center})
        stack.Children.Add(hdr)

        Dim txtName = MakeDarkInputBox(tr.Name, Double.NaN)
        txtName.Margin = New Thickness(0, 0, 0, 8)
        AddHandler txtName.LostFocus, Sub()
                                          If Not String.IsNullOrWhiteSpace(txtName.Text) Then
                                              tr.Name = txtName.Text.Trim()
                                              ArrangementCanvas.InvalidateVisual()
                                          End If
                                      End Sub
        stack.Children.Add(txtName)

        ' Volume slider + dB readout
        Dim volRow As New DockPanel With {.Margin = New Thickness(0, 0, 0, 2)}
        Dim lblVol As New TextBlock With {.Text = $"{tr.VolumeDb:+0.0;-0.0;0.0} dB", .FontFamily = New FontFamily("Consolas"), .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HD8, &HD8, &HDE))}
        DockPanel.SetDock(lblVol, Dock.Right)
        volRow.Children.Add(lblVol)
        volRow.Children.Add(New TextBlock With {.Text = "Volume:", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0))})
        stack.Children.Add(volRow)
        Dim sldVol As New Slider With {.Minimum = -36.0, .Maximum = 6.0, .Value = Math.Clamp(tr.VolumeDb, -36.0, 6.0), .Margin = New Thickness(0, 0, 0, 8)}
        AddHandler sldVol.ValueChanged, Sub()
                                            tr.VolumeDb = Math.Round(sldVol.Value, 1)
                                            lblVol.Text = $"{tr.VolumeDb:+0.0;-0.0;0.0} dB"
                                        End Sub
        stack.Children.Add(sldVol)

        ' Pan slider + L/C/R readout
        Dim panRow As New DockPanel With {.Margin = New Thickness(0, 0, 0, 2)}
        Dim lblPan As New TextBlock With {.Text = FormatPan(tr.Pan), .FontFamily = New FontFamily("Consolas"), .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HD8, &HD8, &HDE))}
        DockPanel.SetDock(lblPan, Dock.Right)
        panRow.Children.Add(lblPan)
        panRow.Children.Add(New TextBlock With {.Text = "Pan:", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0))})
        stack.Children.Add(panRow)
        Dim sldPan As New Slider With {.Minimum = -1.0, .Maximum = 1.0, .Value = Math.Clamp(tr.Pan, -1.0, 1.0), .Margin = New Thickness(0, 0, 0, 8)}
        AddHandler sldPan.ValueChanged, Sub()
                                            tr.Pan = Math.Round(sldPan.Value, 2)
                                            lblPan.Text = FormatPan(tr.Pan)
                                        End Sub
        stack.Children.Add(sldPan)

        ' Mute + Solo (replaces OpenMPT Surround!)
        Dim msGrid As New Grid With {.Margin = New Thickness(0, 0, 0, 8)}
        msGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        msGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(6)})
        msGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        Dim btnMute As New Primitives.ToggleButton With {.Content = "Mute", .IsChecked = tr.IsMuted, .Height = 22, .Style = CType(FindResource("FlatToggle"), Style)}
        AddHandler btnMute.Click, Sub()
                                      tr.IsMuted = Boolean.Equals(btnMute.IsChecked, True)
                                      ArrangementCanvas.InvalidateVisual()
                                  End Sub
        Dim btnSolo As New Primitives.ToggleButton With {.Content = "Solo", .IsChecked = tr.IsSolo, .Height = 22, .Style = CType(FindResource("FlatToggle"), Style)}
        AddHandler btnSolo.Click, Sub()
                                      tr.IsSolo = Boolean.Equals(btnSolo.IsChecked, True)
                                      ArrangementCanvas.InvalidateVisual()
                                  End Sub
        Grid.SetColumn(btnMute, 0) : Grid.SetColumn(btnSolo, 2)
        msGrid.Children.Add(btnMute) : msGrid.Children.Add(btnSolo)
        stack.Children.Add(msGrid)

        ' Effect slot assignment dropdown
        stack.Children.Add(New TextBlock With {.Text = "Effect:", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .Margin = New Thickness(0, 0, 0, 2)})
        Dim cmbFx = MakeFlatCombo(Double.NaN)
        cmbFx.Items.Add("No Plugin")
        For si = 0 To _project.FxSlots.Count - 1
            Dim sl = _project.FxSlots(si)
            cmbFx.Items.Add($"FX{si + 1}: {sl.EffectiveName}")
        Next
        cmbFx.SelectedIndex = If(tr.FxSlotIndex >= 0 AndAlso tr.FxSlotIndex < _project.FxSlots.Count, tr.FxSlotIndex + 1, 0)
        AddHandler cmbFx.SelectionChanged, Sub()
                                               tr.FxSlotIndex = cmbFx.SelectedIndex - 1
                                           End Sub
        stack.Children.Add(cmbFx)

        card.Child = stack
        Return card
    End Function

    Private Function BuildEssentialPluginsRack() As Border
        Dim card = MakeDarkCard(New Thickness(12, 10, 12, 10))
        Dim slot = _project.FxSlots(Math.Clamp(_selectedFxSlotIndex, 0, _project.FxSlots.Count - 1))
        Dim pluginObj = BuiltInFxCatalog.Create(slot.PluginTypeId)

        Dim stack As New StackPanel()
        stack.Children.Add(New TextBlock With {.Text = "Plugins  (Essential built-in: Gain / EQ / Reverb — ready for external addons)", .FontSize = 11, .FontWeight = FontWeights.SemiBold, .Foreground = New SolidColorBrush(Color.FromRgb(&HD8, &HD8, &HDE)), .Margin = New Thickness(0, 0, 0, 8)})

        ' Slot selector row: <<  >>  [FX1: ...]  Select...  Editor  Display Name  [name]
        Dim row1 As New DockPanel With {.Margin = New Thickness(0, 0, 0, 6)}
        Dim leftNav As New StackPanel With {.Orientation = Orientation.Horizontal}
        Dim btnPrev As New Button With {.Content = "<<", .Width = 26, .Margin = New Thickness(0, 0, 3, 0)}
        Dim btnNext As New Button With {.Content = ">>", .Width = 26, .Margin = New Thickness(0, 0, 6, 0)}
        AddHandler btnPrev.Click, Sub()
                                      _selectedFxSlotIndex = Math.Max(0, _selectedFxSlotIndex - 1)
                                      _selectedFxParamIndex = 0
                                      BuildOrRefreshMixerGeneralView()
                                  End Sub
        AddHandler btnNext.Click, Sub()
                                      _selectedFxSlotIndex = Math.Min(_project.FxSlots.Count - 1, _selectedFxSlotIndex + 1)
                                      _selectedFxParamIndex = 0
                                      BuildOrRefreshMixerGeneralView()
                                  End Sub
        Dim cmbSlot = MakeFlatCombo(200)
        For si = 0 To _project.FxSlots.Count - 1
            cmbSlot.Items.Add($"FX{si + 1}: {_project.FxSlots(si).EffectiveName}")
        Next
        cmbSlot.SelectedIndex = slot.SlotIndex
        AddHandler cmbSlot.SelectionChanged, Sub()
                                                 If cmbSlot.SelectedIndex >= 0 Then
                                                     _selectedFxSlotIndex = cmbSlot.SelectedIndex
                                                     _selectedFxParamIndex = 0
                                                     BuildOrRefreshMixerGeneralView()
                                                 End If
                                             End Sub
        Dim btnSelect As New Button With {.Content = "Select...", .Margin = New Thickness(6, 0, 4, 0)}
        AddHandler btnSelect.Click, Sub() ShowSelectFxDialog(slot)
        Dim btnRemove As New Button With {.Content = "Remove", .Margin = New Thickness(0, 0, 12, 0)}
        AddHandler btnRemove.Click, Sub()
                                        slot.PluginTypeId = String.Empty
                                        slot.DisplayName = String.Empty
                                        slot.Parameters.Clear()
                                        BuildOrRefreshMixerGeneralView()
                                    End Sub
        leftNav.Children.Add(btnPrev) : leftNav.Children.Add(btnNext) : leftNav.Children.Add(cmbSlot)
        leftNav.Children.Add(btnSelect) : leftNav.Children.Add(btnRemove)
        row1.Children.Add(leftNav)

        Dim namePanel As New StackPanel With {.Orientation = Orientation.Horizontal, .HorizontalAlignment = HorizontalAlignment.Right}
        namePanel.Children.Add(New TextBlock With {.Text = "Display Name:", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center, .Margin = New Thickness(0, 0, 6, 0)})
        Dim txtDispName = MakeDarkInputBox(slot.DisplayName, 140)
        AddHandler txtDispName.LostFocus, Sub() slot.DisplayName = txtDispName.Text.Trim()
        namePanel.Children.Add(txtDispName)
        namePanel.Children.Add(New TextBlock With {.Text = If(pluginObj IsNot Nothing, $"   I/O: {pluginObj.IoDescription}", "   I/O: —"), .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&H88, &H88, &H90)), .VerticalAlignment = VerticalAlignment.Center})
        row1.Children.Add(namePanel)
        stack.Children.Add(row1)

        ' Lower 2-column split: Preset + Parameter | OpenMPT Mix Settings
        Dim lower As New Grid()
        lower.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})
        lower.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(10)})
        lower.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1.15, GridUnitType.Star)})

        ' Left: Preset + Parameter Slider
        Dim paramCard = New Border With {.Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H20)), .BorderBrush = New SolidColorBrush(Color.FromRgb(&H34, &H34, &H38)), .BorderThickness = New Thickness(1), .Padding = New Thickness(10, 8, 10, 8)}
        Dim pStack As New StackPanel()
        Dim presetRow As New StackPanel With {.Orientation = Orientation.Horizontal, .Margin = New Thickness(0, 0, 0, 8)}
        presetRow.Children.Add(New TextBlock With {.Text = "Preset:", .Width = 64, .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim cmbPreset = MakeFlatCombo(150)
        If slot.HasPlugin Then
            For Each pn In BuiltInFxCatalog.ListPresets(slot.PluginTypeId)
                cmbPreset.Items.Add(pn)
            Next
        End If
        Dim btnLoadPreset As New Button With {.Content = "Load", .Margin = New Thickness(6, 0, 4, 0), .IsEnabled = slot.HasPlugin}
        AddHandler btnLoadPreset.Click, Sub()
                                            If cmbPreset.SelectedItem Is Nothing Then Return
                                            Dim loaded = BuiltInFxCatalog.LoadPreset(slot.PluginTypeId, cmbPreset.SelectedItem.ToString())
                                            If loaded IsNot Nothing Then
                                                slot.Parameters = loaded
                                                BuildOrRefreshMixerGeneralView()
                                            End If
                                        End Sub
        Dim btnSavePreset As New Button With {.Content = "Save", .IsEnabled = slot.HasPlugin}
        AddHandler btnSavePreset.Click, Sub()
                                            Dim presetName = ShowRenameSectionDialog($"{slot.EffectiveName} Preset")
                                            If Not String.IsNullOrWhiteSpace(presetName) Then
                                                BuiltInFxCatalog.SavePreset(slot, presetName)
                                                BuildOrRefreshMixerGeneralView()
                                            End If
                                        End Sub
        presetRow.Children.Add(cmbPreset) : presetRow.Children.Add(btnLoadPreset) : presetRow.Children.Add(btnSavePreset)
        pStack.Children.Add(presetRow)

        Dim pSelRow As New StackPanel With {.Orientation = Orientation.Horizontal, .Margin = New Thickness(0, 0, 0, 6)}
        pSelRow.Children.Add(New TextBlock With {.Text = "Parameter:", .Width = 64, .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim cmbParam = MakeFlatCombo(210)
        Dim paramDefs = If(pluginObj IsNot Nothing, pluginObj.Parameters, New List(Of FxParameterInfo)())
        For Each pd In paramDefs
            cmbParam.Items.Add(pd.DisplayName)
        Next
        If paramDefs.Count > 0 Then
            If _selectedFxParamIndex >= paramDefs.Count Then _selectedFxParamIndex = 0
            cmbParam.SelectedIndex = _selectedFxParamIndex
        End If
        AddHandler cmbParam.SelectionChanged, Sub()
                                                  If cmbParam.SelectedIndex >= 0 Then
                                                      _selectedFxParamIndex = cmbParam.SelectedIndex
                                                      BuildOrRefreshMixerGeneralView()
                                                  End If
                                              End Sub
        pSelRow.Children.Add(cmbParam)
        pStack.Children.Add(pSelRow)

        If paramDefs.Count > 0 Then
            Dim activeParam = paramDefs(_selectedFxParamIndex)
            Dim curVal As Double
            If Not slot.Parameters.TryGetValue(activeParam.Key, curVal) Then curVal = activeParam.DefaultValue
            Dim sldRow As New DockPanel()
            Dim txtVal = MakeDarkInputBox($"{curVal:0.##} {activeParam.Unit}".Trim(), 76)
            DockPanel.SetDock(txtVal, Dock.Right)
            sldRow.Children.Add(txtVal)
            Dim sldParam As New Slider With {.Minimum = activeParam.Min, .Maximum = activeParam.Max, .Value = Math.Clamp(curVal, activeParam.Min, activeParam.Max), .Margin = New Thickness(0, 0, 8, 0), .VerticalAlignment = VerticalAlignment.Center}
            AddHandler sldParam.ValueChanged, Sub()
                                                  Dim v = Math.Round(sldParam.Value, 2)
                                                  slot.Parameters(activeParam.Key) = v
                                                  txtVal.Text = $"{v:0.##} {activeParam.Unit}".Trim()
                                              End Sub
            sldRow.Children.Add(sldParam)
            pStack.Children.Add(sldRow)
        Else
            pStack.Children.Add(New TextBlock With {.Text = "Click 'Select...' to insert Gain, EQ (3-Band), or Reverb.", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&H80, &H80, &H88))})
        End If
        paramCard.Child = pStack
        Grid.SetColumn(paramCard, 0)
        lower.Children.Add(paramCard)

        ' Right: OpenMPT Mix Settings
        Dim mixCard = New Border With {.Background = New SolidColorBrush(Color.FromRgb(&H1E, &H1E, &H20)), .BorderBrush = New SolidColorBrush(Color.FromRgb(&H34, &H34, &H38)), .BorderThickness = New Thickness(1), .Padding = New Thickness(10, 8, 10, 8)}
        Dim mGrid As New Grid()
        mGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(110)})
        mGrid.ColumnDefinitions.Add(New ColumnDefinition With {.Width = New GridLength(1, GridUnitType.Star)})

        Dim chkStack As New StackPanel()
        Dim chkMaster As New CheckBox With {.Content = "Master", .IsChecked = slot.IsMaster, .Foreground = Brushes.White, .Margin = New Thickness(0, 0, 0, 4)}
        AddHandler chkMaster.Click, Sub() slot.IsMaster = Boolean.Equals(chkMaster.IsChecked, True)
        Dim chkBypass As New CheckBox With {.Content = "Bypass", .IsChecked = slot.IsBypassed, .Foreground = Brushes.White, .Margin = New Thickness(0, 0, 0, 4)}
        AddHandler chkBypass.Click, Sub() slot.IsBypassed = Boolean.Equals(chkBypass.IsChecked, True)
        Dim chkDryMix As New CheckBox With {.Content = "Dry Mix", .IsChecked = slot.DryMix, .Foreground = Brushes.White, .Margin = New Thickness(0, 0, 0, 4)}
        AddHandler chkDryMix.Click, Sub() slot.DryMix = Boolean.Equals(chkDryMix.IsChecked, True)
        Dim chkAutoSusp As New CheckBox With {.Content = "Auto-Suspend", .IsChecked = slot.AutoSuspend, .Foreground = Brushes.White}
        AddHandler chkAutoSusp.Click, Sub() slot.AutoSuspend = Boolean.Equals(chkAutoSusp.IsChecked, True)
        chkStack.Children.Add(chkMaster) : chkStack.Children.Add(chkBypass) : chkStack.Children.Add(chkDryMix) : chkStack.Children.Add(chkAutoSusp)
        Grid.SetColumn(chkStack, 0)
        mGrid.Children.Add(chkStack)

        Dim msRight As New StackPanel()
        Dim modeRow As New StackPanel With {.Orientation = Orientation.Horizontal, .Margin = New Thickness(0, 0, 0, 6)}
        modeRow.Children.Add(New TextBlock With {.Text = "Mix Mode:", .Width = 64, .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim cmbMode = MakeFlatCombo(126)
        For Each mName In {"Default", "Wet Subtract", "Dry Subtract", "Middle Subtract", "LR Balance"}
            cmbMode.Items.Add(mName)
        Next
        cmbMode.SelectedIndex = CInt(slot.MixMode)
        AddHandler cmbMode.SelectionChanged, Sub() slot.MixMode = CType(Math.Max(0, cmbMode.SelectedIndex), FxMixMode)
        modeRow.Children.Add(cmbMode)
        Dim txtGain = MakeDarkInputBox($"x{slot.GainMultiplier:0.0}", 52)
        txtGain.Margin = New Thickness(6, 0, 0, 0)
        AddHandler txtGain.LostFocus, Sub()
                                          Dim g As Double
                                          If Double.TryParse(txtGain.Text.Replace("x", "").Trim(), g) Then
                                              slot.GainMultiplier = Math.Clamp(g, 0.0, 8.0)
                                              txtGain.Text = $"x{slot.GainMultiplier:0.0}"
                                          End If
                                      End Sub
        modeRow.Children.Add(txtGain)
        msRight.Children.Add(modeRow)

        Dim outRow As New StackPanel With {.Orientation = Orientation.Horizontal, .Margin = New Thickness(0, 0, 0, 6)}
        outRow.Children.Add(New TextBlock With {.Text = "Output to:", .Width = 64, .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HAA, &HAA, &HB0)), .VerticalAlignment = VerticalAlignment.Center})
        Dim cmbOut = MakeFlatCombo(184)
        cmbOut.Items.Add("Default (Master)")
        Dim outMap As New List(Of Integer) From {-1}
        For oi = slot.SlotIndex + 1 To _project.FxSlots.Count - 1
            If _project.FxSlots(oi).HasPlugin Then
                cmbOut.Items.Add($"FX{oi + 1}: {_project.FxSlots(oi).EffectiveName}")
                outMap.Add(oi)
            End If
        Next
        Dim outIdx = outMap.IndexOf(slot.OutputToSlotIndex)
        cmbOut.SelectedIndex = If(outIdx >= 0, outIdx, 0)
        AddHandler cmbOut.SelectionChanged, Sub()
                                                If cmbOut.SelectedIndex >= 0 AndAlso cmbOut.SelectedIndex < outMap.Count Then
                                                    slot.OutputToSlotIndex = outMap(cmbOut.SelectedIndex)
                                                End If
                                            End Sub
        outRow.Children.Add(cmbOut)
        msRight.Children.Add(outRow)

        Dim lblWet As New TextBlock With {.Text = $"{CInt(Math.Round(slot.WetRatio * 100))}% wet, {CInt(Math.Round((1.0 - slot.WetRatio) * 100))}% dry", .FontSize = 10, .Foreground = New SolidColorBrush(Color.FromRgb(&HCC, &HCC, &HD4)), .Margin = New Thickness(0, 0, 0, 2)}
        Dim sldWet As New Slider With {.Minimum = 0.0, .Maximum = 1.0, .Value = Math.Clamp(slot.WetRatio, 0.0, 1.0)}
        AddHandler sldWet.ValueChanged, Sub()
                                            slot.WetRatio = Math.Round(sldWet.Value, 2)
                                            lblWet.Text = $"{CInt(Math.Round(slot.WetRatio * 100))}% wet, {CInt(Math.Round((1.0 - slot.WetRatio) * 100))}% dry"
                                        End Sub
        msRight.Children.Add(lblWet)
        msRight.Children.Add(sldWet)

        Grid.SetColumn(msRight, 1)
        mGrid.Children.Add(msRight)
        mixCard.Child = mGrid
        Grid.SetColumn(mixCard, 2)
        lower.Children.Add(mixCard)

        stack.Children.Add(lower)
        card.Child = stack
        Return card
    End Function

    Private Sub ShowSelectFxDialog(slot As FxPluginSlot)
        Dim cm = CreateFlatLegacyMenu()
        For Each fx In BuiltInFxCatalog.AvailableTypes
            Dim captured = fx
            Dim mi As New MenuItem With {.Header = captured.Name, .Foreground = Brushes.White}
            AddHandler mi.Click, Sub()
                                     slot.PluginTypeId = captured.TypeId
                                     slot.DisplayName = captured.Name
                                     slot.Parameters.Clear()
                                     Dim inst = BuiltInFxCatalog.Create(captured.TypeId)
                                     If inst IsNot Nothing Then
                                         For Each p In inst.Parameters
                                             slot.Parameters(p.Key) = p.DefaultValue
                                         Next
                                     End If
                                     _selectedFxParamIndex = 0
                                     BuildOrRefreshMixerGeneralView()
                                 End Sub
            cm.Items.Add(mi)
        Next
        cm.IsOpen = True
    End Sub
End Class