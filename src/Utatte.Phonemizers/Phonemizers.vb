Imports Utatte.Core.Interfaces
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Models
Imports Utatte.Core.Voicebanks

Namespace BuiltIn
    Public NotInheritable Class RawClassicPhonemizer
        Implements IPhonemizer

        Public ReadOnly Property Id As String = "raw" Implements IPhonemizer.Id
        Public ReadOnly Property DisplayName As String = "Raw Classic (Direct)" Implements IPhonemizer.DisplayName
        Public ReadOnly Property LanguageTag As String = "any" Implements IPhonemizer.LanguageTag
        Public ReadOnly Property Priority As Integer = 0 Implements IPhonemizer.Priority

        Public Function CanHandle(voicebank As IVoicebank) As Boolean Implements IPhonemizer.CanHandle
            Return True
        End Function

        Public Function Process(notes As IReadOnlyList(Of UtatteNote), voicebank As IVoicebank) As IReadOnlyList(Of PhonemeEvent) Implements IPhonemizer.Process
            Dim vb = TryCast(voicebank, VoicebankInfo)
            Dim events As New List(Of PhonemeEvent)(notes.Count)
            For i = 0 To notes.Count - 1
                Dim n = notes(i)
                If n.IsRest Then Continue For
                Dim aliasName = If(Not String.IsNullOrEmpty(n.FrozenAlias), n.FrozenAlias, n.Lyric)
                Dim missing = vb IsNot Nothing AndAlso vb.ResolveOto(aliasName, n.NoteNum) Is Nothing
                events.Add(New PhonemeEvent With {
                    .NoteIndex = i,
                    .AliasName = aliasName,
                    .IsMissing = missing,
                    .Message = If(missing, $"Alias '{aliasName}' not found in voicebank.", String.Empty)
                })
            Next
            Return events
        End Function
    End Class

    Public NotInheritable Class JapaneseCvPhonemizer
        Implements IPhonemizer

        Public ReadOnly Property Id As String = "ja-cv" Implements IPhonemizer.Id
        Public ReadOnly Property DisplayName As String = "Japanese CV" Implements IPhonemizer.DisplayName
        Public ReadOnly Property LanguageTag As String = "ja" Implements IPhonemizer.LanguageTag
        Public ReadOnly Property Priority As Integer = 10 Implements IPhonemizer.Priority

        Public Function CanHandle(voicebank As IVoicebank) As Boolean Implements IPhonemizer.CanHandle
            Return voicebank IsNot Nothing AndAlso voicebank.DetectedStyle = "CV"
        End Function

        Public Function Process(notes As IReadOnlyList(Of UtatteNote), voicebank As IVoicebank) As IReadOnlyList(Of PhonemeEvent) Implements IPhonemizer.Process
            Dim vb = TryCast(voicebank, VoicebankInfo)
            Dim events As New List(Of PhonemeEvent)(notes.Count)
            For i = 0 To notes.Count - 1
                Dim n = notes(i)
                If n.IsRest Then Continue For
                Dim rawAlias = If(Not String.IsNullOrEmpty(n.FrozenAlias), n.FrozenAlias, n.Lyric.Trim())
                Dim aliasName = LyricLaneService.ToHiraganaSyllable(rawAlias)
                Dim missing = False
                If vb IsNot Nothing Then
                    If vb.ResolveOto(rawAlias, n.NoteNum) IsNot Nothing Then
                        aliasName = rawAlias
                    ElseIf vb.ResolveOto(aliasName, n.NoteNum) Is Nothing Then
                        missing = True
                    End If
                End If
                events.Add(New PhonemeEvent With {
                    .NoteIndex = i,
                    .AliasName = aliasName,
                    .IsMissing = missing,
                    .Message = If(missing, $"CV alias '{aliasName}' not found.", String.Empty)
                })
            Next
            Return events
        End Function
    End Class

    Public NotInheritable Class JapaneseVcvPhonemizer
        Implements IPhonemizer

        Friend Shared ReadOnly KanaToVowel As New Dictionary(Of String, String) From {
            {"あ", "a"}, {"か", "a"}, {"さ", "a"}, {"た", "a"}, {"な", "a"}, {"は", "a"}, {"ま", "a"}, {"や", "a"}, {"ら", "a"}, {"わ", "a"}, {"が", "a"}, {"ざ", "a"}, {"だ", "a"}, {"ば", "a"}, {"ぱ", "a"}, {"ぁ", "a"}, {"ゃ", "a"},
            {"い", "i"}, {"き", "i"}, {"し", "i"}, {"ち", "i"}, {"に", "i"}, {"ひ", "i"}, {"み", "i"}, {"り", "i"}, {"ぎ", "i"}, {"じ", "i"}, {"ぢ", "i"}, {"び", "i"}, {"ぴ", "i"}, {"ぃ", "i"},
            {"う", "u"}, {"く", "u"}, {"す", "u"}, {"つ", "u"}, {"ぬ", "u"}, {"ふ", "u"}, {"む", "u"}, {"ゆ", "u"}, {"る", "u"}, {"ぐ", "u"}, {"ず", "u"}, {"づ", "u"}, {"ぶ", "u"}, {"ぷ", "u"}, {"ぅ", "u"}, {"ゅ", "u"},
            {"え", "e"}, {"け", "e"}, {"せ", "e"}, {"て", "e"}, {"ね", "e"}, {"へ", "e"}, {"め", "e"}, {"れ", "e"}, {"げ", "e"}, {"ぜ", "e"}, {"で", "e"}, {"べ", "e"}, {"ぺ", "e"}, {"ぇ", "e"},
            {"お", "o"}, {"こ", "o"}, {"そ", "o"}, {"と", "o"}, {"の", "o"}, {"ほ", "o"}, {"も", "o"}, {"よ", "o"}, {"ろ", "o"}, {"を", "o"}, {"ご", "o"}, {"ぞ", "o"}, {"ど", "o"}, {"ぼ", "o"}, {"ぽ", "o"}, {"ぉ", "o"}, {"ょ", "o"},
            {"ん", "n"}
        }

        Public ReadOnly Property Id As String = "ja-vcv" Implements IPhonemizer.Id
        Public ReadOnly Property DisplayName As String = "Japanese VCV" Implements IPhonemizer.DisplayName
        Public ReadOnly Property LanguageTag As String = "ja" Implements IPhonemizer.LanguageTag
        Public ReadOnly Property Priority As Integer = 20 Implements IPhonemizer.Priority

        Public Function CanHandle(voicebank As IVoicebank) As Boolean Implements IPhonemizer.CanHandle
            Return voicebank IsNot Nothing AndAlso voicebank.DetectedStyle.Contains("VCV")
        End Function

        Public Function Process(notes As IReadOnlyList(Of UtatteNote), voicebank As IVoicebank) As IReadOnlyList(Of PhonemeEvent) Implements IPhonemizer.Process
            Dim vb = TryCast(voicebank, VoicebankInfo)
            Dim events As New List(Of PhonemeEvent)(notes.Count)
            Dim prevVowel = "-"
            Dim prevEndTick As Long = -1

            For i = 0 To notes.Count - 1
                Dim n = notes(i)
                If n.IsRest Then
                    prevVowel = "-"
                    prevEndTick = -1
                    Continue For
                End If
                If prevEndTick >= 0 AndAlso (n.Position - prevEndTick) > 10 Then
                    prevVowel = "-"
                End If

                Dim rawLyric = If(Not String.IsNullOrEmpty(n.FrozenAlias), n.FrozenAlias, n.Lyric.Trim())
                Dim lyric = LyricLaneService.ToHiraganaSyllable(rawLyric)
                Dim candidate = $"{prevVowel} {lyric}"
                Dim chosen = candidate
                Dim missing = False

                If vb IsNot Nothing Then
                    If vb.ResolveOto(candidate, n.NoteNum) IsNot Nothing Then
                        chosen = candidate
                    ElseIf vb.ResolveOto($"{prevVowel} {rawLyric}", n.NoteNum) IsNot Nothing Then
                        chosen = $"{prevVowel} {rawLyric}"
                    ElseIf vb.ResolveOto(lyric, n.NoteNum) IsNot Nothing Then
                        chosen = lyric
                    ElseIf vb.ResolveOto(rawLyric, n.NoteNum) IsNot Nothing Then
                        chosen = rawLyric
                    Else
                        Dim equiv = MapEquivalentKana(lyric)
                        If equiv IsNot Nothing AndAlso vb.ResolveOto($"{prevVowel} {equiv}", n.NoteNum) IsNot Nothing Then
                            chosen = $"{prevVowel} {equiv}"
                        ElseIf equiv IsNot Nothing AndAlso vb.ResolveOto(equiv, n.NoteNum) IsNot Nothing Then
                            chosen = equiv
                        Else
                            missing = True
                        End If
                    End If
                End If

                events.Add(New PhonemeEvent With {
                    .NoteIndex = i,
                    .AliasName = chosen,
                    .IsMissing = missing,
                    .Message = If(missing, $"VCV alias '{candidate}' (and CV fallback '{lyric}') not found.", String.Empty)
                })

                prevVowel = InferTrailingVowel(lyric)
                prevEndTick = n.Position + n.Duration
            Next
            Return events
        End Function

        Friend Shared Function MapEquivalentKana(lyric As String) As String
            Select Case lyric
                Case "を", "ヲ" : Return "お"
                Case "ぢ", "ヂ" : Return "じ"
                Case "づ", "ヅ" : Return "ず"
                Case "ゐ", "ヰ" : Return "い"
                Case "ゑ", "ヱ" : Return "え"
                Case Else : Return Nothing
            End Select
        End Function

        Friend Shared Function InferTrailingVowel(lyric As String) As String
            If String.IsNullOrEmpty(lyric) Then Return "-"
            Dim hira = LyricLaneService.KatakanaToHiragana(lyric)
            Dim lastChar = hira.Substring(hira.Length - 1)
            Dim vowel As String = Nothing
            If KanaToVowel.TryGetValue(lastChar, vowel) Then Return vowel
            Dim lower = lastChar.ToLowerInvariant()
            If lower = "a" OrElse lower = "i" OrElse lower = "u" OrElse lower = "e" OrElse lower = "o" OrElse lower = "n" Then Return lower
            Return "-"
        End Function
    End Class

    ''' <summary>
    ''' Japanese CVVC phonemizer: checks VCV first, then VC transition hints (e.g., "a k"),
    ''' and falls back gracefully to CV alias when transitions are absent.
    ''' </summary>
    Public NotInheritable Class JapaneseCvvcPhonemizer
        Implements IPhonemizer

        Private Shared ReadOnly KanaToConsonant As New Dictionary(Of String, String) From {
            {"か", "k"}, {"き", "ky"}, {"く", "k"}, {"け", "k"}, {"こ", "k"}, {"きゃ", "ky"}, {"きゅ", "ky"}, {"きょ", "ky"},
            {"が", "g"}, {"ぎ", "gy"}, {"ぐ", "g"}, {"げ", "g"}, {"ご", "g"},
            {"さ", "s"}, {"し", "sh"}, {"す", "s"}, {"せ", "s"}, {"そ", "s"}, {"しゃ", "sh"}, {"しゅ", "sh"}, {"しょ", "sh"},
            {"ざ", "z"}, {"じ", "j"}, {"ず", "z"}, {"ぜ", "z"}, {"ぞ", "z"},
            {"た", "t"}, {"ち", "ch"}, {"つ", "ts"}, {"て", "t"}, {"と", "t"}, {"ちゃ", "ch"}, {"ちゅ", "ch"}, {"ちょ", "ch"},
            {"だ", "d"}, {"で", "d"}, {"ど", "d"},
            {"な", "n"}, {"に", "ny"}, {"ぬ", "n"}, {"ね", "n"}, {"の", "n"},
            {"は", "h"}, {"ひ", "hy"}, {"ふ", "f"}, {"へ", "h"}, {"ほ", "h"},
            {"ば", "b"}, {"び", "by"}, {"ぶ", "b"}, {"べ", "b"}, {"ぼ", "b"},
            {"ぱ", "p"}, {"ぴ", "py"}, {"ぷ", "p"}, {"ぺ", "p"}, {"ぽ", "p"},
            {"ま", "m"}, {"み", "my"}, {"む", "m"}, {"め", "m"}, {"も", "m"},
            {"や", "y"}, {"ゆ", "y"}, {"よ", "y"},
            {"ら", "r"}, {"り", "ry"}, {"る", "r"}, {"れ", "r"}, {"ろ", "r"},
            {"わ", "w"}, {"ん", "n"}
        }

        Public ReadOnly Property Id As String = "ja-cvvc" Implements IPhonemizer.Id
        Public ReadOnly Property DisplayName As String = "Japanese CVVC" Implements IPhonemizer.DisplayName
        Public ReadOnly Property LanguageTag As String = "ja" Implements IPhonemizer.LanguageTag
        Public ReadOnly Property Priority As Integer = 15 Implements IPhonemizer.Priority

        Public Function CanHandle(voicebank As IVoicebank) As Boolean Implements IPhonemizer.CanHandle
            Return voicebank IsNot Nothing AndAlso voicebank.DetectedStyle.Contains("CVVC")
        End Function

        Public Function Process(notes As IReadOnlyList(Of UtatteNote), voicebank As IVoicebank) As IReadOnlyList(Of PhonemeEvent) Implements IPhonemizer.Process
            Dim vb = TryCast(voicebank, VoicebankInfo)
            Dim events As New List(Of PhonemeEvent)(notes.Count)
            Dim prevVowel = "-"
            Dim prevEndTick As Long = -1

            For i = 0 To notes.Count - 1
                Dim n = notes(i)
                If n.IsRest Then
                    prevVowel = "-"
                    prevEndTick = -1
                    Continue For
                End If
                If prevEndTick >= 0 AndAlso (n.Position - prevEndTick) > 10 Then
                    prevVowel = "-"
                End If

                Dim lyric = LyricLaneService.ToHiraganaSyllable(If(Not String.IsNullOrEmpty(n.FrozenAlias), n.FrozenAlias, n.Lyric.Trim()))
                Dim chosen = lyric
                Dim missing = False

                If vb IsNot Nothing Then
                    Dim vcvCand = $"{prevVowel} {lyric}"
                    Dim cons As String = Nothing
                    KanaToConsonant.TryGetValue(lyric, cons)
                    Dim vcCand = If(Not String.IsNullOrEmpty(cons) AndAlso prevVowel <> "-", $"{prevVowel} {cons}", String.Empty)

                    If vb.ResolveOto(lyric, n.NoteNum) IsNot Nothing Then
                        chosen = lyric
                    ElseIf vb.ResolveOto(vcvCand, n.NoteNum) IsNot Nothing Then
                        chosen = vcvCand
                    ElseIf Not String.IsNullOrEmpty(vcCand) AndAlso vb.ResolveOto(vcCand, n.NoteNum) IsNot Nothing Then
                        chosen = vcCand
                    Else
                        missing = True
                    End If
                End If

                events.Add(New PhonemeEvent With {
                    .NoteIndex = i,
                    .AliasName = chosen,
                    .IsMissing = missing,
                    .Message = If(missing, $"CVVC alias '{lyric}' not found.", String.Empty)
                })
                prevVowel = JapaneseVcvPhonemizer.InferTrailingVowel(lyric)
                prevEndTick = n.Position + n.Duration
            Next
            Return events
        End Function
    End Class

    ''' <summary>
    ''' English Arpasing phonemizer with built-in starter lyric word -> ARPAbet lookup.
    ''' </summary>
    Public NotInheritable Class EnglishArpasingPhonemizer
        Implements IPhonemizer

        Private Shared ReadOnly StarterDict As New Dictionary(Of String, String())(StringComparer.OrdinalIgnoreCase) From {
            {"i", {"ay"}}, {"you", {"y", "uw"}}, {"me", {"m", "iy"}}, {"we", {"w", "iy"}}, {"my", {"m", "ay"}},
            {"love", {"l", "ah", "v"}}, {"heart", {"hh", "aa", "r", "t"}}, {"sing", {"s", "ih", "ng"}},
            {"song", {"s", "ao", "ng"}}, {"hello", {"hh", "ah", "l", "ow"}}, {"world", {"w", "er", "l", "d"}},
            {"night", {"n", "ay", "t"}}, {"light", {"l", "ay", "t"}}, {"day", {"d", "ey"}}, {"sky", {"s", "k", "ay"}},
            {"star", {"s", "t", "aa", "r"}}, {"stars", {"s", "t", "aa", "r", "z"}}, {"dream", {"d", "r", "iy", "m"}},
            {"time", {"t", "ay", "m"}}, {"all", {"ao", "l"}}, {"away", {"ah", "w", "ey"}}, {"stay", {"s", "t", "ey"}},
            {"home", {"hh", "ow", "m"}}, {"fire", {"f", "ay", "er"}}, {"rain", {"r", "ey", "n"}}, {"sun", {"s", "ah", "n"}},
            {"moon", {"m", "uw", "n"}}, {"free", {"f", "r", "iy"}}, {"true", {"t", "r", "uw"}}, {"blue", {"b", "l", "uw"}},
            {"never", {"n", "eh", "v", "er"}}, {"ever", {"eh", "v", "er"}}, {"always", {"ao", "l", "w", "ey", "z"}},
            {"now", {"n", "aw"}}, {"here", {"hh", "iy", "r"}}, {"there", {"dh", "eh", "r"}}, {"go", {"g", "ow"}},
            {"know", {"n", "ow"}}, {"see", {"s", "iy"}}, {"feel", {"f", "iy", "l"}}, {"hold", {"hh", "ow", "l", "d"}},
            {"don't", {"d", "ow", "n", "t"}}, {"can't", {"k", "ae", "n", "t"}}, {"won't", {"w", "ow", "n", "t"}},
            {"ah", {"aa"}}, {"oh", {"ow"}}, {"oo", {"uw"}}, {"ee", {"iy"}}, {"la", {"l", "aa"}}, {"na", {"n", "aa"}}
        }

        Public ReadOnly Property Id As String = "en-arpasing" Implements IPhonemizer.Id
        Public ReadOnly Property DisplayName As String = "English Arpasing" Implements IPhonemizer.DisplayName
        Public ReadOnly Property LanguageTag As String = "en" Implements IPhonemizer.LanguageTag
        Public ReadOnly Property Priority As Integer = 18 Implements IPhonemizer.Priority

        Public Shared Function LookupWord(word As String) As String()
            If String.IsNullOrWhiteSpace(word) Then Return Array.Empty(Of String)()
            Dim phones As String() = Nothing
            If StarterDict.TryGetValue(word.Trim(), phones) Then Return phones
            Return Array.Empty(Of String)()
        End Function

        Public Function CanHandle(voicebank As IVoicebank) As Boolean Implements IPhonemizer.CanHandle
            Return voicebank IsNot Nothing AndAlso voicebank.DetectedStyle = "Arpasing"
        End Function

        Public Function Process(notes As IReadOnlyList(Of UtatteNote), voicebank As IVoicebank) As IReadOnlyList(Of PhonemeEvent) Implements IPhonemizer.Process
            Dim vb = TryCast(voicebank, VoicebankInfo)
            Dim events As New List(Of PhonemeEvent)(notes.Count)
            Dim prevPhone = "-"

            For i = 0 To notes.Count - 1
                Dim n = notes(i)
                If n.IsRest Then
                    prevPhone = "-"
                    Continue For
                End If

                Dim raw = If(Not String.IsNullOrEmpty(n.FrozenAlias), n.FrozenAlias, n.Lyric.Trim()).ToLowerInvariant()
                Dim dictPhones = LookupWord(raw)
                Dim targetPhone = If(dictPhones.Length > 0, dictPhones(0), raw)
                Dim diphone = $"{prevPhone} {targetPhone}"
                Dim chosen = raw
                Dim missing = False

                If vb IsNot Nothing Then
                    If vb.ResolveOto(raw, n.NoteNum) IsNot Nothing Then
                        chosen = raw
                    ElseIf vb.ResolveOto(diphone, n.NoteNum) IsNot Nothing Then
                        chosen = diphone
                    ElseIf vb.ResolveOto(targetPhone, n.NoteNum) IsNot Nothing Then
                        chosen = targetPhone
                    Else
                        chosen = If(dictPhones.Length > 0, diphone, raw)
                        missing = True
                    End If
                ElseIf dictPhones.Length > 0 Then
                    chosen = diphone
                End If

                events.Add(New PhonemeEvent With {
                    .NoteIndex = i,
                    .AliasName = chosen,
                    .IsMissing = missing,
                    .Message = If(missing, $"Arpasing alias '{chosen}' not found.", String.Empty)
                })
                prevPhone = If(dictPhones.Length > 0, dictPhones(dictPhones.Length - 1), targetPhone)
            Next
            Return events
        End Function
    End Class

    Public NotInheritable Class EnglishVccvPhonemizer
        Implements IPhonemizer

        Public ReadOnly Property Id As String = "en-vccv" Implements IPhonemizer.Id
        Public ReadOnly Property DisplayName As String = "English VCCV" Implements IPhonemizer.DisplayName
        Public ReadOnly Property LanguageTag As String = "en" Implements IPhonemizer.LanguageTag
        Public ReadOnly Property Priority As Integer = 16 Implements IPhonemizer.Priority

        Public Function CanHandle(voicebank As IVoicebank) As Boolean Implements IPhonemizer.CanHandle
            Return voicebank IsNot Nothing AndAlso voicebank.DetectedStyle = "VCCV"
        End Function

        Public Function Process(notes As IReadOnlyList(Of UtatteNote), voicebank As IVoicebank) As IReadOnlyList(Of PhonemeEvent) Implements IPhonemizer.Process
            Return New EnglishArpasingPhonemizer().Process(notes, voicebank)
        End Function
    End Class

    Public NotInheritable Class PhonemizerRegistry
        Public Shared ReadOnly Property All As IReadOnlyList(Of IPhonemizer) = New IPhonemizer() {
            New RawClassicPhonemizer(),
            New JapaneseCvPhonemizer(),
            New JapaneseVcvPhonemizer(),
            New JapaneseCvvcPhonemizer(),
            New EnglishArpasingPhonemizer(),
            New EnglishVccvPhonemizer()
        }

        Public Shared Function GetById(id As String) As IPhonemizer
            For Each p In All
                If String.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) Then Return p
            Next
            Return All(0)
        End Function

        Public Shared Function AutoDetect(voicebank As IVoicebank) As IPhonemizer
            If voicebank Is Nothing Then Return All(0)
            Dim best = All.Where(Function(p) p.CanHandle(voicebank)).OrderByDescending(Function(p) p.Priority).FirstOrDefault()
            Return If(best, All(0))
        End Function

        ''' <summary>
        ''' Locks every note's currently resolved alias into FrozenAlias so future
        ''' phonemizer updates can never silently change a finished vocal track.
        ''' </summary>
        Public Shared Sub FreezePhonemes(notes As IReadOnlyList(Of UtatteNote), voicebank As IVoicebank, phonemizer As IPhonemizer)
            If notes Is Nothing OrElse phonemizer Is Nothing Then Return
            Dim events = phonemizer.Process(notes, voicebank)
            For Each ev In events
                If ev.NoteIndex >= 0 AndAlso ev.NoteIndex < notes.Count Then
                    notes(ev.NoteIndex).FrozenAlias = ev.AliasName
                End If
            Next
        End Sub

        Public Shared Sub UnfreezePhonemes(notes As IReadOnlyList(Of UtatteNote))
            If notes Is Nothing Then Return
            For Each n In notes
                n.FrozenAlias = String.Empty
            Next
        End Sub
    End Class
End Namespace
