Namespace Models
    Public Enum PitchMode
        Mode2 = 0
        Mode1 = 1
    End Enum

    Public Enum ExpressionType
        Numerical = 0
        Options = 1
        Curve = 2
    End Enum

    Public NotInheritable Class UtatteProject
        Public Property SchemaVersion As Integer = 1
        Public Property Title As String = "Untitled Project"
        Public Property Artist As String = String.Empty
        Public Property Tempo As Double = 120.0
        Public Property Resolution As Integer = 480
        Public Property TimeSigNumerator As Integer = 4
        Public Property TimeSigDenominator As Integer = 4
        Public Property LoopStartBar As Integer = 1
        Public Property LoopSong As Boolean = False
        Public Property GlobalVolume As Double = 1.0
        Public Property VocalVolume As Double = 1.0
        Public Property AudioVolume As Double = 1.0
        Public Property GlobalFlags As String = String.Empty
        Public Property DefaultResamplerPath As String = String.Empty
        Public Property ExternalWavtoolPath As String = String.Empty
        Public Property UseBuiltInWavtool As Boolean = True
        Public Property UseWorldlineR As Boolean = False
        Public Property Expressions As New Dictionary(Of String, ExpressionDefinition)(StringComparer.OrdinalIgnoreCase)
        Public Property Tracks As New List(Of UtatteTrack)()
        Public Property NoteGroups As New List(Of NoteGroup)()
        Public Property ArrangerSections As New List(Of ArrangerSection)()
        Public Property FxSlots As New List(Of FxPluginSlot)()

        Public Const MaxFxSlots As Integer = 8

        Public Sub EnsureFxSlots()
            If FxSlots Is Nothing Then FxSlots = New List(Of FxPluginSlot)()
            While FxSlots.Count < MaxFxSlots
                FxSlots.Add(New FxPluginSlot With {.SlotIndex = FxSlots.Count})
            End While
            For i = 0 To FxSlots.Count - 1
                FxSlots(i).SlotIndex = i
            Next
        End Sub

        Public Shared Function CreateDefault() As UtatteProject
            Dim project As New UtatteProject()
            project.Expressions("vel") = New ExpressionDefinition With {.Abbr = "vel", .Name = "Velocity", .Type = ExpressionType.Numerical, .Min = 0, .Max = 200, .DefaultValue = 100}
            project.Expressions("vol") = New ExpressionDefinition With {.Abbr = "vol", .Name = "Volume", .Type = ExpressionType.Numerical, .Min = 0, .Max = 200, .DefaultValue = 100}
            project.Expressions("gen") = New ExpressionDefinition With {.Abbr = "gen", .Name = "Gender", .Type = ExpressionType.Numerical, .Min = -100, .Max = 100, .DefaultValue = 0, .IsClassicFlag = True, .Flag = "g"}
            project.Expressions("bre") = New ExpressionDefinition With {.Abbr = "bre", .Name = "Breath", .Type = ExpressionType.Numerical, .Min = 0, .Max = 100, .DefaultValue = 0, .IsClassicFlag = True, .Flag = "B"}
            project.Expressions("lpf") = New ExpressionDefinition With {.Abbr = "lpf", .Name = "Tone / LPF", .Type = ExpressionType.Numerical, .Min = 0, .Max = 100, .DefaultValue = 0, .IsClassicFlag = True, .Flag = "H"}
            project.Expressions("dyn") = New ExpressionDefinition With {.Abbr = "dyn", .Name = "Dynamics", .Type = ExpressionType.Curve, .Min = -240, .Max = 120, .DefaultValue = 0}
            project.Expressions("pit") = New ExpressionDefinition With {.Abbr = "pit", .Name = "Pitch Deviation", .Type = ExpressionType.Curve, .Min = -1200, .Max = 1200, .DefaultValue = 0}
            project.Expressions("ten") = New ExpressionDefinition With {.Abbr = "ten", .Name = "Tension", .Type = ExpressionType.Curve, .Min = -100, .Max = 100, .DefaultValue = 0}
            project.Expressions("drv") = New ExpressionDefinition With {.Abbr = "drv", .Name = "Voice Drive", .Type = ExpressionType.Curve, .Min = 0, .Max = 100, .DefaultValue = 0}

            Dim track As New UtatteTrack With {.Name = "Vocal 1"}
            Dim group As New NoteGroup With {.Name = "Main"}
            group.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60, .Lyric = "あ"})
            group.Notes.Add(New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 62, .Lyric = "い"})
            group.Notes.Add(New UtatteNote With {.Position = 960, .Duration = 480, .NoteNum = 64, .Lyric = "う"})
            group.Notes.Add(New UtatteNote With {.Position = 1440, .Duration = 480, .NoteNum = 67, .Lyric = "え"})
            project.NoteGroups.Add(group)
            Dim ref As New NoteGroupRef With {.GroupId = group.Id, .Position = 0}
            track.GroupRefs.Add(ref)
            project.Tracks.Add(track)
            project.EnsureFxSlots()
            Dim defaultSec As New ArrangerSection With {.Name = "Verse", .StartTick = 0, .DurationTicks = 7680, .ColorHex = "#5C7FA8"}
            defaultSec.GroupedGroupRefIds.Add(ref.Id)
            project.ArrangerSections.Add(defaultSec)
            Return project
        End Function
    End Class

    Public NotInheritable Class ExpressionDefinition
        Public Property Abbr As String = String.Empty
        Public Property Name As String = String.Empty
        Public Property Type As ExpressionType
        Public Property Min As Double
        Public Property Max As Double = 100
        Public Property DefaultValue As Double
        Public Property IsClassicFlag As Boolean
        Public Property Flag As String = String.Empty
    End Class

    Public NotInheritable Class UtatteTrack
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = "Track"
        Public Property VoicebankId As String = String.Empty
        Public Property PhonemizerId As String = "raw"
        Public Property FreezePhonemes As Boolean
        Public Property VolumeDb As Double = 0.0
        Public Property Pan As Double = 0.0
        Public Property IsMuted As Boolean
        Public Property IsSolo As Boolean
        Public Property FxSlotIndex As Integer = -1
        Public Property ColorHex As String = "#E0528A"
        Public Property GroupRefs As New List(Of NoteGroupRef)()
        Public Property AudioClips As New List(Of AudioClip)()
    End Class

    Public Enum FadeCurveType
        Linear = 0
        Logarithmic = 1
        Exponential = 2
        SCurve = 3
        EqualPower = 4
    End Enum

    Public Enum DuckSourceMode
        AllVocals = 0
        AllOtherTracks = 1
        SpecificTrack = 2
    End Enum

    Public NotInheritable Class SidechainDuckSettings
        Public Property Enabled As Boolean = False
        Public Property SourceMode As DuckSourceMode = DuckSourceMode.AllVocals
        Public Property SourceTrackId As String = String.Empty
        Public Property ThresholdDb As Double = -24.0
        Public Property DepthDb As Double = -3.5
        Public Property Ratio As Double = 2.5
        Public Property AttackMs As Double = 20.0
        Public Property HoldMs As Double = 60.0
        Public Property ReleaseMs As Double = 220.0
        Public Property LookaheadMs As Double = 4.0
        Public Property HighPassHz As Double = 150.0

        Public Function Clone() As SidechainDuckSettings
            Return New SidechainDuckSettings With {
                .Enabled = Enabled,
                .SourceMode = SourceMode,
                .SourceTrackId = SourceTrackId,
                .ThresholdDb = ThresholdDb,
                .DepthDb = DepthDb,
                .Ratio = Ratio,
                .AttackMs = AttackMs,
                .HoldMs = HoldMs,
                .ReleaseMs = ReleaseMs,
                .LookaheadMs = LookaheadMs,
                .HighPassHz = HighPassHz
            }
        End Function
    End Class

    Public NotInheritable Class AudioClip
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = String.Empty
        Public Property FilePath As String = String.Empty
        Public Property PositionTicks As Long
        Public Property DurationSeconds As Double
        Public Property TrimStartMs As Double
        Public Property FadeInMs As Double
        Public Property FadeOutMs As Double
        Public Property FadeInCurve As FadeCurveType = FadeCurveType.SCurve
        Public Property FadeInTension As Double = 0.0
        Public Property FadeOutCurve As FadeCurveType = FadeCurveType.Logarithmic
        Public Property FadeOutTension As Double = 0.0
        Public Property GainDb As Double
        Public Property Pan As Double = 0.0
        Public Property Reverse As Boolean = False
        Public Property InvertPhase As Boolean = False
        Public Property Ducking As New SidechainDuckSettings()
        ''' <summary>Clip-local ms (Tick) -> gain offset in dB (Value, clamped -24..+12).</summary>
        Public Property VolumeCurve As New List(Of CurvePoint)()
        ''' <summary>Clip-local ms (Tick) -> stereo pan offset (Value, clamped -1..+1).</summary>
        Public Property PanCurve As New List(Of CurvePoint)()
    End Class

    ''' <summary>
    ''' Reusable note container (Synth V-style). Linked references share edits,
    ''' and optional Voicebank/Color/Phonemizer overrides apply cleanly per group.
    ''' </summary>
    Public NotInheritable Class NoteGroup
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = "Group"
        Public Property VoicebankOverrideId As String = String.Empty
        Public Property PhonemizerOverrideId As String = String.Empty
        Public Property VoiceColorOverride As String = String.Empty
        Public Property PitchMode As PitchMode = PitchMode.Mode2
        Public Property Notes As New List(Of UtatteNote)()
        Public Property WordSpans As New List(Of LyricSpan)()
        Public Property SyllableSpans As New List(Of LyricSpan)()
        Public Property RawLyricsText As String = String.Empty
        Public Property Curves As New Dictionary(Of String, ExpressionCurve)(StringComparer.OrdinalIgnoreCase)
    End Class

    ''' <summary>
    ''' Represents a word (upper visual guidance lane) or syllable (lower mapped
    ''' synthesis lane) positioned on the timeline in ticks.
    ''' </summary>
    Public NotInheritable Class LyricSpan
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Text As String = String.Empty
        Public Property StartTick As Long
        Public Property DurationTicks As Long = 480
        ''' <summary>For syllables: links back to the owning WordSpan for auto-alignment.</summary>
        Public Property WordSpanId As String = String.Empty
    End Class

    Public Enum FxMixMode
        [Default] = 0
        WetSubtract = 1
        DrySubtract = 2
        MiddleSubtract = 3
        LrBalance = 4
    End Enum

    Public NotInheritable Class FxPluginSlot
        Public Property SlotIndex As Integer
        Public Property PluginTypeId As String = String.Empty ' "", "gain", "eq3", "reverb"
        Public Property DisplayName As String = String.Empty
        Public Property IsMaster As Boolean
        Public Property IsBypassed As Boolean
        Public Property DryMix As Boolean
        Public Property WetRatio As Double = 1.0 ' 1.0 = 100% wet, 0.0 = 100% dry
        Public Property MixMode As FxMixMode = FxMixMode.Default
        Public Property GainMultiplier As Double = 1.0
        Public Property OutputToSlotIndex As Integer = -1 ' -1 = Master / Default
        Public Property AutoSuspend As Boolean = True
        Public Property Parameters As New Dictionary(Of String, Double)(StringComparer.OrdinalIgnoreCase)

        Public ReadOnly Property HasPlugin As Boolean
            Get
                Return Not String.IsNullOrWhiteSpace(PluginTypeId)
            End Get
        End Property

        Public ReadOnly Property EffectiveName As String
            Get
                If Not String.IsNullOrWhiteSpace(DisplayName) Then Return DisplayName
                Select Case If(PluginTypeId, String.Empty).ToLowerInvariant()
                    Case "gain" : Return "Gain / Utility"
                    Case "eq3" : Return "EQ (3-Band)"
                    Case "reverb" : Return "Reverb"
                    Case Else : Return "(Empty)"
                End Select
            End Get
        End Property
    End Class

    ''' <summary>
    ''' Studio One Pro 7–style Arranger section block with explicit multi-track grouping.
    ''' Moving/duplicating a section shifts or clones only its explicitly grouped vocal parts and audio clips.
    ''' </summary>
    Public NotInheritable Class ArrangerSection
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Name As String = "Section"
        Public Property StartTick As Long
        Public Property DurationTicks As Long = 7680 ' 4 bars default (480*4*4)
        Public Property ColorHex As String = "#3BA6D9"
        Public Property GroupedGroupRefIds As New List(Of String)()
        Public Property GroupedAudioClipIds As New List(Of String)()
    End Class

    Public NotInheritable Class NoteGroupRef
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property GroupId As String = String.Empty
        Public Property Position As Long
        Public Property Transpose As Integer
        ''' <summary>0 = auto-fit from notes; > 0 = user-resized part display length in ticks.</summary>
        Public Property LengthTicks As Long = 0
    End Class

    Public NotInheritable Class ExpressionCurve
        Public Property Abbr As String = String.Empty
        Public Property Points As New List(Of CurvePoint)()
    End Class

    Public Structure CurvePoint
        Public Property Tick As Long
        Public Property Value As Double
        Public Sub New(tick As Long, value As Double)
            Me.Tick = tick
            Me.Value = value
        End Sub
    End Structure

    ''' <summary>
    ''' Lightweight UI snapshot of a resolved phoneme (preutter/overlap/crossfade geometry)
    ''' produced by OpenUtau.Core so the Piano Roll renders exact OpenUtau phoneme lanes
    ''' without coupling Utatte.Core directly to OpenUtau.
    ''' </summary>
    Public NotInheritable Class PhonemeSnapshot
        Public Property AliasName As String = String.Empty
        Public Property RawAlias As String = String.Empty
        Public Property NoteId As String = String.Empty
        Public Property Tone As Integer = 60
        Public Property PositionTicks As Long
        Public Property EndTicks As Long
        Public Property PositionMs As Double
        Public Property DurationMs As Double
        Public Property PreutterMs As Double
        Public Property OverlapMs As Double
        Public Property TailIntrudeMs As Double
        Public Property TailOverlapMs As Double
        Public Property VoiceColor As String = String.Empty
        Public Property ResamplerOverride As String = String.Empty
        Public Property HasError As Boolean
    End Class

    ''' <summary>
    ''' Dual-fidelity note carrying both raw classic UTAU parameters and modern
    ''' expression overrides. Classic fields remain directly editable at all times.
    ''' </summary>
    Public NotInheritable Class UtatteNote
        Public Property Id As String = Guid.NewGuid().ToString("N")
        Public Property Position As Long
        Public Property Duration As Long = 480
        Public Property NoteNum As Integer = 60
        Public Property Lyric As String = "a"

        ' Classic UTAU raw parameters
        Public Property Intensity As Integer = 100
        Public Property Modulation As Integer = 0
        Public Property Velocity As Integer = 100
        Public Property PreUtterance As Double?
        Public Property VoiceOverlap As Double?
        Public Property StartPoint As Double = 0.0 ' STP (ms)
        Public Property Flags As String = String.Empty
        Public Property Envelope As String = "0,5,35,0,100,100,0,%,0"

        ' Classic Pitch Mode 1
        Public Property PBType As Integer = 5
        Public Property PBStart As Double = 0.0
        Public Property Pitches As String = String.Empty

        ' Classic Pitch Mode 2
        Public Property PBS As String = String.Empty
        Public Property PBW As String = String.Empty
        Public Property PBY As String = String.Empty
        Public Property PBM As String = String.Empty
        Public Property VBR As String = String.Empty

        ' Optional extra UST key/value pairs preserved for lossless round-trip
        Public Property ExtraUstFields As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

        ' Quiet modern expression overrides (mapped to flags or neural variance curves)
        Public Property Expressions As New Dictionary(Of String, Double)(StringComparer.OrdinalIgnoreCase)

        ' OpenUtau per-note voice color (CLR) & resampler engine (ENG) overrides
        Public Property VoiceColor As String = String.Empty
        Public Property ResamplerOverride As String = String.Empty

        ' Cached/frozen phoneme override (prevents updates from breaking old projects)
        Public Property FrozenAlias As String = String.Empty

        Public ReadOnly Property IsRest As Boolean
            Get
                Dim trimmed = If(Lyric, String.Empty).Trim()
                Return trimmed = "R" OrElse trimmed = "r" OrElse trimmed.Length = 0
            End Get
        End Property
    End Class
End Namespace
