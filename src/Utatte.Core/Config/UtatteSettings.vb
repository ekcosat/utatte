Imports System.IO
Imports System.Text.Json

Namespace Config
    ''' <summary>
    ''' Lightweight user preferences persisted to %LocalAppData%\Utatte\settings.json
    ''' so beginners never have to re-select their resampler, plugins, or voicebanks.
    ''' </summary>
    Public NotInheritable Class UtatteSettings
        Public Property ResamplerPath As String = String.Empty
        Public Property ExternalWavtoolPath As String = String.Empty
        Public Property UseBuiltInWavtool As Boolean = True
        Public Property UseWorldlineR As Boolean = False
        Public Property WorldlineDllPath As String = String.Empty
        Public Property PluginsDirectory As String = String.Empty
        Public Property SingersLibraryDirectory As String = String.Empty
        Public Property LastSelectedVoicebankPath As String = String.Empty
        Public Property VoicebankPaths As New List(Of String)()
        Public Property IsDarkTheme As Boolean = True
        Public Property SnapTicks As Integer = 120 ' 1/16 note (480 ticks = quarter note)
        Public Property ShowPitchOverlay As Boolean = True
        Public Property ShowEnvelopeStrip As Boolean = False
        Public Property ShowExpressionLane As Boolean = False
        Public Property ShowLyricLanes As Boolean = True
        Public Property ShowArrangerLane As Boolean = True
        Public Property ShowMixerConsole As Boolean = True
        Public Property ShowBrowserPanel As Boolean = True
        Public Property StartInTracksView As Boolean = True
        Public Property TimebaseMode As String = "Bars"
        Public Property SnapMode As String = "Adaptive"
        Public Property QuantizeLabel As String = "1/16"
        Public Property ShowSyllableLane As Boolean = True
        Public Property ShowNotePropertiesDrawer As Boolean = False
        Public Property MetronomeEnabled As Boolean = False
        Public Property ShowPhonemizerTags As Boolean = False
        Public Property ShowFinalPitch As Boolean = False
        Public Property ShowTips As Boolean = False
        Public Property PlayToneOnEdit As Boolean = True
        Public Property ShowVibratoBadges As Boolean = True
        Public Property ExpressionPaneHeight As Double = 118.0
        Public Property PrimaryExpressionAbbr As String = "clr"
        Public Property SecondaryExpressionAbbr As String = "mod"
        Public Property PinnedExpressions As New List(Of String) From {"dyn", "pitd", "mod", "clr", "eng", "vel"}

        Private Shared ReadOnly _options As New JsonSerializerOptions With {
            .WriteIndented = True
        }

        Public Shared ReadOnly Property DefaultPath As String
            Get
                Dim baseDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Utatte")
                Return Path.Combine(baseDir, "settings.json")
            End Get
        End Property

        Public Shared Function Load(Optional path As String = Nothing) As UtatteSettings
            Dim target = If(String.IsNullOrWhiteSpace(path), DefaultPath, path)
            If Not File.Exists(target) Then Return New UtatteSettings()
            Try
                Dim json = File.ReadAllText(target)
                Return If(JsonSerializer.Deserialize(Of UtatteSettings)(json, _options), New UtatteSettings())
            Catch
                Return New UtatteSettings()
            End Try
        End Function

        Public Sub Save(Optional path As String = Nothing)
            Dim target = If(String.IsNullOrWhiteSpace(path), DefaultPath, path)
            Try
                Dim dir = System.IO.Path.GetDirectoryName(target)
                If Not String.IsNullOrEmpty(dir) AndAlso Not Directory.Exists(dir) Then
                    Directory.CreateDirectory(dir)
                End If
                File.WriteAllText(target, JsonSerializer.Serialize(Me, _options))
            Catch
            End Try
        End Sub

        Public Sub RememberVoicebank(folderPath As String)
            If String.IsNullOrWhiteSpace(folderPath) Then Return
            Dim normalized = Path.GetFullPath(folderPath)
            VoicebankPaths.RemoveAll(Function(p) String.Equals(p, normalized, StringComparison.OrdinalIgnoreCase))
            VoicebankPaths.Insert(0, normalized)
            If VoicebankPaths.Count > 20 Then
                VoicebankPaths.RemoveRange(20, VoicebankPaths.Count - 20)
            End If
        End Sub
    End Class
End Namespace
