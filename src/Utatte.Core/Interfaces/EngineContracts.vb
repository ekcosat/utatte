Namespace Interfaces
    ''' <summary>
    ''' Supported voicebank architectures. Classic UTAU is first-class, while
    ''' neural engines (DiffSinger, ENUNU, NEUTRINO) are natively represented
    ''' so they integrate seamlessly without cluttering the UI.
    ''' </summary>
    Public Enum VoicebankKind
        ClassicUtau = 0
        DiffSinger = 1
        Enunu = 2
        Neutrino = 3
        Custom = 99
    End Enum

    ''' <summary>
    ''' Declares what a render engine supports so the editor only displays
    ''' relevant controls when a matching voicebank/engine is active.
    ''' </summary>
    Public NotInheritable Class EngineCapabilities
        Public Property SupportsClassicFlags As Boolean
        Public Property SupportsExternalWavtool As Boolean
        Public Property SupportsPitchCurve As Boolean
        Public Property SupportsVarianceCurves As Boolean
        Public Property SupportsSpeakerMix As Boolean
        Public Property SupportsWordTiming As Boolean
        Public Property RequiresExternalVocoder As Boolean
    End Class

    Public Enum DiagnosticSeverity
        Info = 0
        Warning = 1
        [Error] = 2
    End Enum

    Public NotInheritable Class VoicebankDiagnostic
        Public Property Severity As DiagnosticSeverity
        Public Property SourceFile As String = String.Empty
        Public Property LineNumber As Integer
        Public Property Message As String = String.Empty
    End Class

    Public Interface IVoicebank
        ReadOnly Property Id As String
        ReadOnly Property Name As String
        ReadOnly Property RootPath As String
        ReadOnly Property Kind As VoicebankKind
        ReadOnly Property DetectedStyle As String
        ReadOnly Property Author As String
        ReadOnly Property ImagePath As String
        ReadOnly Property Diagnostics As IReadOnlyList(Of VoicebankDiagnostic)
    End Interface

    Public NotInheritable Class RenderRequest
        Public Property ProjectTempo As Double = 120.0
        Public Property Voicebank As IVoicebank
        Public Property ResamplerPath As String = String.Empty
        Public Property ExternalWavtoolPath As String = String.Empty
        Public Property UseBuiltInWavtool As Boolean = True
        Public Property CacheDirectory As String = String.Empty
        Public Property OutputPath As String = String.Empty
        Public Property Phonemizer As IPhonemizer
        Public Property PitchMode As Models.PitchMode = Models.PitchMode.Mode2
        Public Property SourceGroup As Models.NoteGroup
        Public Property TargetPitchCurve As Single() = Array.Empty(Of Single)()
        Public Property Expressions As New Dictionary(Of String, Single())(StringComparer.OrdinalIgnoreCase)
        Public Property Notes As New List(Of Models.UtatteNote)()
    End Class

    Public NotInheritable Class RenderResult
        Public Property Succeeded As Boolean
        Public Property OutputWavPath As String = String.Empty
        Public Property Diagnostics As New List(Of VoicebankDiagnostic)()
        Public Property ElapsedMs As Long
    End Class

    ''' <summary>
    ''' Unified contract for classic resampler pipelines and future neural engines
    ''' (DiffSinger ONNX, ENUNU/NNSVS, NEUTRINO).
    ''' </summary>
    Public Interface IRenderEngine
        ReadOnly Property Id As String
        ReadOnly Property DisplayName As String
        ReadOnly Property SupportedKind As VoicebankKind
        ReadOnly Property Capabilities As EngineCapabilities
        Function RenderAsync(request As RenderRequest,
                             cancellationToken As Threading.CancellationToken,
                             Optional progress As IProgress(Of Double) = Nothing) As Task(Of RenderResult)
    End Interface

    Public NotInheritable Class PhonemeEvent
        Public Property NoteIndex As Integer
        Public Property AliasName As String = String.Empty
        Public Property StartMs As Double
        Public Property DurationMs As Double
        Public Property PreutteranceMs As Double
        Public Property OverlapMs As Double
        Public Property IsMissing As Boolean
        Public Property Message As String = String.Empty
    End Class

    ''' <summary>
    ''' Converts raw lyrics on a note sequence into concrete voicebank aliases.
    ''' Raw Classic Bypass implements this interface as a direct 1:1 passthrough.
    ''' </summary>
    Public Interface IPhonemizer
        ReadOnly Property Id As String
        ReadOnly Property DisplayName As String
        ReadOnly Property LanguageTag As String
        ReadOnly Property Priority As Integer
        Function CanHandle(voicebank As IVoicebank) As Boolean
        Function Process(notes As IReadOnlyList(Of Models.UtatteNote), voicebank As IVoicebank) As IReadOnlyList(Of PhonemeEvent)
    End Interface

    Public NotInheritable Class WavSliceSpec
        Public Property SourceWavPath As String = String.Empty
        Public Property StartTimeMs As Double
        Public Property DurationMs As Double
        Public Property OffsetMs As Double
        Public Property StpMs As Double
        Public Property OverlapMs As Double
        Public Property PreutteranceMs As Double
        Public Property Intensity As Double = 100.0
        Public Property Envelope As String = "0,5,35,0,100,100,0,%,0"
    End Class

    ''' <summary>
    ''' Built-in VB.NET wavtool/mixer contract (also swappable for external wavtool.exe).
    ''' </summary>
    Public Interface IWavtoolMixer
        ReadOnly Property Id As String
        ReadOnly Property DisplayName As String
        Function MixSlices(slices As IReadOnlyList(Of WavSliceSpec),
                           outputSampleRate As Integer,
                           outputWavPath As String) As RenderResult
    End Interface
End Namespace
