Imports System.Diagnostics
Imports System.IO
Imports Utatte.Core.Config
Imports Utatte.Engines.Classic.Engines

Partial Public Class SettingsWindow
    Private ReadOnly _settings As UtatteSettings
    Private ReadOnly _libraryRoot As String
    Private ReadOnly _onChanged As Action
    Private ReadOnly _onResetAudio As Action
    Private _showTracksView As Boolean
    Private _suppressEvents As Boolean

    Public Property ShowTracksView As Boolean
        Get
            Return _showTracksView
        End Get
        Set(value As Boolean)
            _showTracksView = value
        End Set
    End Property

    Public Sub New(settings As UtatteSettings,
                   libraryRoot As String,
                   isTracksViewActive As Boolean,
                   onChanged As Action,
                   onResetAudio As Action)
        InitializeComponent()
        _settings = settings
        _libraryRoot = libraryRoot
        _showTracksView = isTracksViewActive
        _onChanged = onChanged
        _onResetAudio = onResetAudio

        _suppressEvents = True
        Try
            ChkStartTracks.IsChecked = _settings.StartInTracksView
            ChkShowTracks.IsChecked = isTracksViewActive
            ChkShowArranger.IsChecked = _settings.ShowArrangerLane
            ChkShowBrowser.IsChecked = _settings.ShowBrowserPanel
            ChkShowMixer.IsChecked = _settings.ShowMixerConsole
            ChkShowLyrics.IsChecked = _settings.ShowLyricLanes
            ChkShowPitch.IsChecked = _settings.ShowPitchOverlay
            ChkShowEnvelope.IsChecked = _settings.ShowEnvelopeStrip
            ChkShowExpressions.IsChecked = _settings.ShowExpressionLane
            ChkUseBuiltInWavtool.IsChecked = _settings.UseBuiltInWavtool
            CmbRenderEngine.SelectedIndex = If(_settings.UseWorldlineR, 1, 0)
            Dim wlPath = WorldlineEngine.FindWorldlineDll(_settings.WorldlineDllPath)
            TxtWorldlineStatus.Text = If(String.IsNullOrEmpty(wlPath),
                                         "WORLDLINE-R: worldline.dll not detected (place in App folder, Library\Resamplers, or install OpenUtau).",
                                         $"WORLDLINE-R ready: {wlPath}")

            CmbTheme.SelectedIndex = If(_settings.IsDarkTheme, 0, 1)
            CmbTimebase.SelectedIndex = If(_settings.TimebaseMode = "Seconds", 1, 0)
            CmbSnapMode.SelectedIndex = If(_settings.SnapMode = "Fixed", 1, If(_settings.SnapMode = "Off", 2, 0))
        Finally
            _suppressEvents = False
        End Try
    End Sub

    Private Sub OnAnyChanged(sender As Object, e As RoutedEventArgs)
        If _suppressEvents Then Return
        _settings.StartInTracksView = Boolean.Equals(ChkStartTracks.IsChecked, True)
        _showTracksView = Boolean.Equals(ChkShowTracks.IsChecked, True)
        _settings.ShowArrangerLane = Boolean.Equals(ChkShowArranger.IsChecked, True)
        _settings.ShowBrowserPanel = Boolean.Equals(ChkShowBrowser.IsChecked, True)
        _settings.ShowMixerConsole = Boolean.Equals(ChkShowMixer.IsChecked, True)
        _settings.ShowLyricLanes = Boolean.Equals(ChkShowLyrics.IsChecked, True)
        _settings.ShowPitchOverlay = Boolean.Equals(ChkShowPitch.IsChecked, True)
        _settings.ShowEnvelopeStrip = Boolean.Equals(ChkShowEnvelope.IsChecked, True)
        _settings.ShowExpressionLane = Boolean.Equals(ChkShowExpressions.IsChecked, True)
        _settings.UseBuiltInWavtool = Boolean.Equals(ChkUseBuiltInWavtool.IsChecked, True)
        _settings.UseWorldlineR = (CmbRenderEngine.SelectedIndex = 1)
        _settings.IsDarkTheme = (CmbTheme.SelectedIndex = 0)
        _settings.TimebaseMode = If(CmbTimebase.SelectedIndex = 1, "Seconds", "Bars")
        _settings.SnapMode = If(CmbSnapMode.SelectedIndex = 1, "Fixed", If(CmbSnapMode.SelectedIndex = 2, "Off", "Adaptive"))
        _settings.Save()
        _onChanged?.Invoke()
    End Sub

    Private Sub OnOpenLibraryClick(sender As Object, e As RoutedEventArgs)
        Try
            Directory.CreateDirectory(_libraryRoot)
            Process.Start(New ProcessStartInfo("explorer.exe", $"""{_libraryRoot}""") With {.UseShellExecute = True})
        Catch
        End Try
    End Sub

    Private Sub OnResetAudioClick(sender As Object, e As RoutedEventArgs)
        _onResetAudio?.Invoke()
    End Sub

    Private Sub OnCloseClick(sender As Object, e As RoutedEventArgs)
        Close()
    End Sub
End Class
