Imports System.Globalization
Imports System.IO
Imports Utatte.Core.Interfaces
Imports Utatte.Core.TextIO

Namespace Voicebanks
    Public NotInheritable Class VoicebankInfo
        Implements IVoicebank

        Public Property Id As String = String.Empty Implements IVoicebank.Id
        Public Property Name As String = String.Empty Implements IVoicebank.Name
        Public Property RootPath As String = String.Empty Implements IVoicebank.RootPath
        Public Property Kind As VoicebankKind = VoicebankKind.ClassicUtau Implements IVoicebank.Kind
        Public Property DetectedStyle As String = "Unknown" Implements IVoicebank.DetectedStyle
        Public Property Author As String = String.Empty Implements IVoicebank.Author
        Public Property ImagePath As String = String.Empty Implements IVoicebank.ImagePath
        Public Property IsFullyLoaded As Boolean = True

        Private ReadOnly _diagnostics As New List(Of VoicebankDiagnostic)()
        Public ReadOnly Property Diagnostics As IReadOnlyList(Of VoicebankDiagnostic) Implements IVoicebank.Diagnostics
            Get
                Return _diagnostics
            End Get
        End Property

        Public Property OtoEntries As New List(Of OtoEntry)()
        Public Property AliasLookup As New Dictionary(Of String, List(Of OtoEntry))(StringComparer.Ordinal)
        Public Property PrefixMap As New Dictionary(Of String, PrefixMapEntry)(StringComparer.OrdinalIgnoreCase)

        Friend Sub AddDiagnostic(severity As DiagnosticSeverity, sourceFile As String, lineNumber As Integer, message As String)
            _diagnostics.Add(New VoicebankDiagnostic With {
                .Severity = severity,
                .SourceFile = sourceFile,
                .LineNumber = lineNumber,
                .Message = message
            })
        End Sub

        Public Function FindOto(aliasName As String) As OtoEntry
            If String.IsNullOrEmpty(aliasName) Then Return Nothing
            Dim matches As List(Of OtoEntry) = Nothing
            If AliasLookup.TryGetValue(aliasName, matches) AndAlso matches.Count > 0 Then
                Return matches(0)
            End If
            ' Forgiving Katakana -> Hiragana fallback (e.g. "ザ" -> "ざ")
            Dim hira = Lyrics.LyricLaneService.KatakanaToHiragana(aliasName)
            If hira <> aliasName AndAlso AliasLookup.TryGetValue(hira, matches) AndAlso matches.Count > 0 Then
                Return matches(0)
            End If
            Return Nothing
        End Function

        Public Function HasAlias(aliasName As String) As Boolean
            If String.IsNullOrEmpty(aliasName) Then Return False
            If AliasLookup.ContainsKey(aliasName) Then Return True
            Dim hira = Lyrics.LyricLaneService.KatakanaToHiragana(aliasName)
            Return hira <> aliasName AndAlso AliasLookup.ContainsKey(hira)
        End Function

        ''' <summary>
        ''' Resolves an alias using classic UTAU prefix.map (prefix + alias + suffix)
        ''' for the given MIDI pitch, falling back gracefully to the bare alias.
        ''' </summary>
        Public Function ResolveOto(aliasName As String, noteNum As Integer) As OtoEntry
            If String.IsNullOrEmpty(aliasName) Then Return Nothing
            Dim noteName = NoteNumToName(noteNum)
            Dim pm As PrefixMapEntry = Nothing
            If PrefixMap.TryGetValue(noteName, pm) Then
                Dim mapped = $"{pm.Prefix}{aliasName}{pm.Suffix}"
                Dim mappedEntry = FindOto(mapped)
                If mappedEntry IsNot Nothing Then Return mappedEntry
            End If
            Return FindOto(aliasName)
        End Function

        Public Shared Function NoteNumToName(noteNum As Integer) As String
            Static names As String() = {"C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"}
            Dim clamped = Math.Clamp(noteNum, 0, 127)
            Return $"{names(clamped Mod 12)}{(clamped \ 12) - 1}"
        End Function
    End Class

    ''' <summary>
    ''' Forgiving voicebank loader. Handles Shift-JIS and UTF-8 seamlessly without
    ''' locale changes, logs malformed oto.ini lines instead of crashing, and
    ''' quietly detects DiffSinger / ENUNU / NEUTRINO voicebanks alongside classic UTAU.
    ''' </summary>
    Public NotInheritable Class VoicebankLoader
        ''' <summary>
        ''' Fast metadata-only voicebank read for instant startup (character.txt + neural config check).
        ''' Defers recursive oto.ini scanning and parsing until EnsureOtoLoaded() is called.
        ''' </summary>
        Public Shared Function LoadMetadataOnly(directoryPath As String) As VoicebankInfo
            If String.IsNullOrWhiteSpace(directoryPath) OrElse Not Directory.Exists(directoryPath) Then
                Throw New DirectoryNotFoundException($"Voicebank directory not found: {directoryPath}")
            End If

            Dim fullRoot = Path.GetFullPath(directoryPath)
            Dim info As New VoicebankInfo With {
                .Id = fullRoot.ToLowerInvariant(),
                .RootPath = fullRoot,
                .Name = New DirectoryInfo(fullRoot).Name,
                .IsFullyLoaded = False
            }

            Dim charTxt = Path.Combine(fullRoot, "character.txt")
            If File.Exists(charTxt) Then
                ParseCharacterTxt(charTxt, info)
            End If

            If File.Exists(Path.Combine(fullRoot, "dsconfig.yaml")) OrElse File.Exists(Path.Combine(fullRoot, "dsconfig.yml")) Then
                info.Kind = VoicebankKind.DiffSinger
                info.DetectedStyle = "DiffSinger"
            ElseIf File.Exists(Path.Combine(fullRoot, "enuconfig.yaml")) OrElse File.Exists(Path.Combine(fullRoot, "enuconfig.yml")) Then
                info.Kind = VoicebankKind.Enunu
                info.DetectedStyle = "ENUNU"
            Else
                info.DetectedStyle = "Classic"
            End If

            Return info
        End Function

        Private Shared ReadOnly LoadSync As New Object()

        ''' <summary>
        ''' Idempotently loads prefix.map and all oto.ini files for a bank loaded via LoadMetadataOnly.
        ''' </summary>
        Public Shared Sub EnsureOtoLoaded(info As VoicebankInfo)
            If info Is Nothing OrElse info.IsFullyLoaded Then Return
            SyncLock LoadSync
                If info.IsFullyLoaded Then Return
                If String.IsNullOrWhiteSpace(info.RootPath) OrElse Not Directory.Exists(info.RootPath) Then Return

                info.PrefixMap.Clear()
                info.OtoEntries.Clear()
                info.AliasLookup.Clear()

                Dim prefixMapPath = Path.Combine(info.RootPath, "prefix.map")
                If File.Exists(prefixMapPath) Then
                    ParsePrefixMap(prefixMapPath, info)
                End If

                Dim otoFiles = Directory.EnumerateFiles(info.RootPath, "oto.ini", SearchOption.AllDirectories)
                For Each otoFile In otoFiles
                    ParseOtoFile(otoFile, info)
                Next

                If info.Kind = VoicebankKind.ClassicUtau Then
                    info.DetectedStyle = DetectClassicStyle(info)
                End If
                info.IsFullyLoaded = True
            End SyncLock
        End Sub

        Public Shared Function LoadFromDirectory(directoryPath As String) As VoicebankInfo
            Dim info = LoadMetadataOnly(directoryPath)
            EnsureOtoLoaded(info)
            Return info
        End Function

        Private Shared Sub ParseCharacterTxt(path As String, info As VoicebankInfo)
            For Each rawLine In TextEncodingHelper.ReadAllLinesAuto(path)
                Dim line = rawLine.Trim()
                If line.Length = 0 OrElse line.StartsWith("#") OrElse line.StartsWith(";") Then Continue For
                Dim eq = line.IndexOf("="c)
                If eq <= 0 Then Continue For
                Dim key = line.Substring(0, eq).Trim().ToLowerInvariant()
                Dim val = line.Substring(eq + 1).Trim()
                Select Case key
                    Case "name"
                        If val.Length > 0 Then info.Name = val
                    Case "author"
                        info.Author = val
                    Case "image"
                        Dim imgPath = System.IO.Path.Combine(info.RootPath, val)
                        If File.Exists(imgPath) Then info.ImagePath = imgPath
                End Select
            Next
        End Sub

        Private Shared Sub ParsePrefixMap(path As String, info As VoicebankInfo)
            Dim lines = TextEncodingHelper.ReadAllLinesAuto(path)
            For i = 0 To lines.Length - 1
                Dim line = lines(i)
                If String.IsNullOrWhiteSpace(line) Then Continue For
                Dim parts = line.Split(ControlChars.Tab)
                If parts.Length < 1 Then Continue For
                Dim noteName = parts(0).Trim()
                If noteName.Length = 0 Then Continue For
                info.PrefixMap(noteName) = New PrefixMapEntry With {
                    .NoteName = noteName,
                    .Prefix = If(parts.Length >= 2, parts(1), String.Empty),
                    .Suffix = If(parts.Length >= 3, parts(2), String.Empty)
                }
            Next
        End Sub

        Private Shared Sub ParseOtoFile(otoPath As String, info As VoicebankInfo)
            Dim otoDir = Path.GetDirectoryName(otoPath)
            Dim subbank = Path.GetRelativePath(info.RootPath, otoDir)
            If subbank = "." Then subbank = String.Empty

            Dim lines = TextEncodingHelper.ReadAllLinesAuto(otoPath)
            For i = 0 To lines.Length - 1
                Dim raw = lines(i).Trim()
                If raw.Length = 0 Then Continue For

                Dim eq = raw.IndexOf("="c)
                If eq <= 0 Then
                    info.AddDiagnostic(DiagnosticSeverity.Warning, otoPath, i + 1, $"Skipped malformed oto.ini line (missing '='): {raw}")
                    Continue For
                End If

                Dim wavFile = raw.Substring(0, eq).Trim()
                Dim rest = raw.Substring(eq + 1)
                Dim fields = rest.Split(","c)

                Dim entry As New OtoEntry With {
                    .WavFile = wavFile,
                    .FullWavPath = Path.Combine(otoDir, wavFile),
                    .Alias = If(fields.Length >= 1, fields(0).Trim(), String.Empty),
                    .OffsetMs = ParseDoubleForgiving(fields, 1, otoPath, i + 1, "offset", info),
                    .ConsonantMs = ParseDoubleForgiving(fields, 2, otoPath, i + 1, "consonant", info),
                    .CutoffMs = ParseDoubleForgiving(fields, 3, otoPath, i + 1, "cutoff", info),
                    .PreutteranceMs = ParseDoubleForgiving(fields, 4, otoPath, i + 1, "preutterance", info),
                    .OverlapMs = ParseDoubleForgiving(fields, 5, otoPath, i + 1, "overlap", info),
                    .Subbank = subbank,
                    .SourceOtoPath = otoPath,
                    .LineNumber = i + 1
                }

                info.OtoEntries.Add(entry)
                Dim key = entry.EffectiveKey
                Dim list As List(Of OtoEntry) = Nothing
                If Not info.AliasLookup.TryGetValue(key, list) Then
                    list = New List(Of OtoEntry)()
                    info.AliasLookup(key) = list
                End If
                list.Add(entry)
            Next
        End Sub

        Private Shared Function ParseDoubleForgiving(fields As String(),
                                                     index As Integer,
                                                     otoPath As String,
                                                     lineNumber As Integer,
                                                     fieldName As String,
                                                     info As VoicebankInfo) As Double
            If index >= fields.Length Then Return 0.0
            Dim text = fields(index).Trim()
            If text.Length = 0 Then Return 0.0
            Dim value As Double
            If Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, value) Then
                Return value
            End If
            info.AddDiagnostic(DiagnosticSeverity.Warning, otoPath, lineNumber, $"Invalid {fieldName} '{text}'; defaulted to 0.")
            Return 0.0
        End Function

        Private Shared Function DetectClassicStyle(info As VoicebankInfo) As String
            If info.OtoEntries.Count = 0 Then Return "Empty"

            Dim hasVcv As Boolean = False
            Dim hasArpasing As Boolean = False
            Dim hasVccv As Boolean = False
            Dim hasCvvc As Boolean = False
            Dim japaneseVowels = New HashSet(Of String) From {"a", "i", "u", "e", "o", "n", "-"}

            Dim sampleCount = Math.Min(info.OtoEntries.Count, 500)
            For i = 0 To sampleCount - 1
                Dim a = info.OtoEntries(i).EffectiveKey
                If a.Contains(" ") Then
                    Dim parts = a.Split(" "c, StringSplitOptions.RemoveEmptyEntries)
                    If parts.Length = 2 Then
                        If japaneseVowels.Contains(parts(0).ToLowerInvariant()) Then
                            hasVcv = True
                        ElseIf parts(0) = parts(0).ToLowerInvariant() AndAlso parts(1) = parts(1).ToLowerInvariant() AndAlso parts(0).Length <= 2 AndAlso parts(1).Length <= 2 Then
                            hasArpasing = True
                        End If
                    End If
                ElseIf a.EndsWith(" ") = False AndAlso a.StartsWith("-") = False AndAlso a.Length >= 2 AndAlso a.Contains("_") Then
                    hasVccv = True
                ElseIf a.StartsWith("a ") OrElse a.StartsWith("i ") OrElse a.StartsWith("u ") OrElse a.StartsWith("e ") OrElse a.StartsWith("o ") Then
                    hasCvvc = True
                End If
            Next

            If hasVcv AndAlso hasCvvc Then Return "VCV/CVVC"
            If hasVcv Then Return "VCV"
            If hasArpasing Then Return "Arpasing"
            If hasVccv Then Return "VCCV"
            If hasCvvc Then Return "CVVC"
            Return "CV"
        End Function
    End Class
End Namespace
