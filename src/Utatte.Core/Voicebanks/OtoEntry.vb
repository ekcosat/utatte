Namespace Voicebanks
    ''' <summary>
    ''' Represents one line of a classic UTAU oto.ini file.
    ''' </summary>
    Public NotInheritable Class OtoEntry
        Public Property WavFile As String = String.Empty
        Public Property FullWavPath As String = String.Empty
        Public Property [Alias] As String = String.Empty
        Public Property OffsetMs As Double
        Public Property ConsonantMs As Double
        Public Property CutoffMs As Double
        Public Property PreutteranceMs As Double
        Public Property OverlapMs As Double
        Public Property Subbank As String = String.Empty
        Public Property SourceOtoPath As String = String.Empty
        Public Property LineNumber As Integer

        Public ReadOnly Property EffectiveKey As String
            Get
                If Not String.IsNullOrEmpty([Alias]) Then Return [Alias]
                Return System.IO.Path.GetFileNameWithoutExtension(WavFile)
            End Get
        End Property

        Public Overrides Function ToString() As String
            Return $"{WavFile}={[Alias]},{OffsetMs},{ConsonantMs},{CutoffMs},{PreutteranceMs},{OverlapMs}"
        End Function
    End Class

    Public NotInheritable Class PrefixMapEntry
        Public Property NoteName As String = String.Empty
        Public Property Prefix As String = String.Empty
        Public Property Suffix As String = String.Empty
    End Class
End Namespace
