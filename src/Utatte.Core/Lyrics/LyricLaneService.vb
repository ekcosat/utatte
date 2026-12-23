Imports Utatte.Core.Models
Imports Utatte.Core.Pitch

Namespace Lyrics
    Public NotInheritable Class ParsedWord
        Public Property DisplayWord As String = String.Empty
        Public Property Syllables As New List(Of String)()
    End Class

    ''' <summary>
    ''' Manages Utatte's two-lane lyric workflow:
    '''   Upper Word Lane (pure visual guidance, auto-aligned to its child syllables)
    '''   Lower Syllable Lane (mapped to MIDI notes, draggable across multiple notes for melisma)
    ''' Supports non-destructive incremental diff mapping (LCS) so editing or appending
    ''' lyrics preserves existing custom timing and stretch adjustments.
    ''' </summary>
    Public NotInheritable Class LyricLaneService
        Private Shared ReadOnly SmallKana As New HashSet(Of Char) From {
            "ぁ"c, "ぃ"c, "ぅ"c, "ぇ"c, "ぉ"c, "ゃ"c, "ゅ"c, "ょ"c, "ゎ"c, "っ"c,
            "ァ"c, "ィ"c, "ゥ"c, "ェ"c, "ォ"c, "ャ"c, "ュ"c, "ョ"c, "ヮ"c, "ッ"c
        }

        Private Enum CharScript
            Other = 0
            Hiragana = 1
            Katakana = 2
            Latin = 3
            Kanji = 4
        End Enum

        Private Shared Function GetScript(ch As Char) As CharScript
            Dim code = AscW(ch)
            If code >= &H3040 AndAlso code <= &H309F Then Return CharScript.Hiragana
            If code >= &H30A0 AndAlso code <= &H30FF Then Return CharScript.Katakana
            If code >= &H4E00 AndAlso code <= &H9FFF Then Return CharScript.Kanji
            If (code >= &H41 AndAlso code <= &H5A) OrElse (code >= &H61 AndAlso code <= &H7A) OrElse (code >= &H30 AndAlso code <= &H39) OrElse ch = "'"c Then
                Return CharScript.Latin
            End If
            Return CharScript.Other
        End Function

        ''' <summary>
        ''' Splits an unspaced token at script boundaries (e.g., Hiragana/Katakana/Latin)
        ''' so "なんてうなよザムザ" becomes ["なんてうなよ", "ザムザ"] in the Word lane.
        ''' </summary>
        Private Shared Function SplitByScript(token As String) As List(Of String)
            Dim chunks As New List(Of String)()
            If String.IsNullOrEmpty(token) Then Return chunks

            Dim startIdx = 0
            Dim prevScript = GetScript(token(0))
            For i = 1 To token.Length - 1
                Dim ch = token(i)
                Dim sc = GetScript(ch)
                ' Keep prolonged sound mark ー attached to the preceding Japanese script
                If ch = "ー"c AndAlso (prevScript = CharScript.Hiragana OrElse prevScript = CharScript.Katakana) Then
                    Continue For
                End If
                If sc <> CharScript.Other AndAlso prevScript <> CharScript.Other AndAlso sc <> prevScript Then
                    chunks.Add(token.Substring(startIdx, i - startIdx))
                    startIdx = i
                End If
                If sc <> CharScript.Other Then prevScript = sc
            Next
            chunks.Add(token.Substring(startIdx))
            Return chunks
        End Function

        ''' <summary>
        ''' Converts standard Katakana (ァ..ヶ) to Hiragana (ぁ..ゖ) so Hiragana-only
        ''' classic UTAU banks (e.g. Kasane Teto VCV) sing Katakana lyrics seamlessly.
        ''' </summary>
        Public Shared Function KatakanaToHiragana(text As String) As String
            If String.IsNullOrEmpty(text) Then Return String.Empty
            Dim chars = text.ToCharArray()
            For i = 0 To chars.Length - 1
                Dim code = AscW(chars(i))
                If code >= &H30A1 AndAlso code <= &H30F6 Then
                    chars(i) = ChrW(code - &H60)
                End If
            Next
            Return New String(chars)
        End Function

        Private Shared ReadOnly RomajiTable As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) From {
            {"a", "あ"}, {"i", "い"}, {"u", "う"}, {"e", "え"}, {"o", "お"},
            {"ka", "か"}, {"ki", "き"}, {"ku", "く"}, {"ke", "け"}, {"ko", "こ"},
            {"ga", "が"}, {"gi", "ぎ"}, {"gu", "ぐ"}, {"ge", "げ"}, {"go", "ご"},
            {"sa", "さ"}, {"shi", "し"}, {"si", "し"}, {"su", "す"}, {"se", "せ"}, {"so", "そ"},
            {"za", "ざ"}, {"ji", "じ"}, {"zi", "じ"}, {"zu", "ず"}, {"ze", "ぜ"}, {"zo", "ぞ"},
            {"ta", "た"}, {"chi", "ち"}, {"ti", "ち"}, {"tsu", "つ"}, {"tu", "つ"}, {"te", "て"}, {"to", "と"},
            {"da", "だ"}, {"di", "ぢ"}, {"du", "づ"}, {"de", "で"}, {"do", "ど"},
            {"na", "な"}, {"ni", "に"}, {"nu", "ぬ"}, {"ne", "ね"}, {"no", "の"},
            {"ha", "は"}, {"hi", "ひ"}, {"fu", "ふ"}, {"hu", "ふ"}, {"he", "へ"}, {"ho", "ほ"},
            {"ba", "ば"}, {"bi", "び"}, {"bu", "ぶ"}, {"be", "べ"}, {"bo", "ぼ"},
            {"pa", "ぱ"}, {"pi", "ぴ"}, {"pu", "ぷ"}, {"pe", "ぺ"}, {"po", "ぽ"},
            {"ma", "ま"}, {"mi", "み"}, {"mu", "む"}, {"me", "め"}, {"mo", "も"},
            {"ya", "や"}, {"yu", "ゆ"}, {"yo", "よ"},
            {"ra", "ら"}, {"ri", "り"}, {"ru", "る"}, {"re", "れ"}, {"ro", "ろ"},
            {"wa", "わ"}, {"wo", "を"}, {"n", "ん"}, {"nn", "ん"},
            {"kya", "きゃ"}, {"kyu", "きゅ"}, {"kyo", "きょ"},
            {"gya", "ぎゃ"}, {"gyu", "ぎゅ"}, {"gyo", "ぎょ"},
            {"sha", "しゃ"}, {"sya", "しゃ"}, {"shu", "しゅ"}, {"syu", "しゅ"}, {"sho", "しょ"}, {"syo", "しょ"},
            {"ja", "じゃ"}, {"jya", "じゃ"}, {"ju", "じゅ"}, {"jyu", "じゅ"}, {"jo", "じょ"}, {"jyo", "じょ"},
            {"cha", "ちゃ"}, {"tya", "ちゃ"}, {"chu", "ちゅ"}, {"tyu", "ちゅ"}, {"cho", "ちょ"}, {"tyo", "ちょ"},
            {"nya", "にゃ"}, {"nyu", "にゅ"}, {"nyo", "にょ"},
            {"hya", "ひゃ"}, {"hyu", "ひゅ"}, {"hyo", "ひょ"},
            {"bya", "びゃ"}, {"byu", "びゅ"}, {"byo", "びょ"},
            {"pya", "ぴゃ"}, {"pyu", "ぴゅ"}, {"pyo", "ぴょ"},
            {"mya", "みゃ"}, {"myu", "みゅ"}, {"myo", "みょ"},
            {"rya", "りゃ"}, {"ryu", "りゅ"}, {"ryo", "りょ"},
            {"fa", "ふぁ"}, {"fi", "ふぃ"}, {"fe", "ふぇ"}, {"fo", "ふぉ"}
        }

        ''' <summary>
        ''' Normalizes Katakana or Romaji single syllables ("a", "ka", "shi", "ザ")
        ''' to Hiragana ("あ", "か", "し", "ざ") for Japanese UTAU voicebanks.
        ''' </summary>
        Public Shared Function ToHiraganaSyllable(text As String) As String
            If String.IsNullOrWhiteSpace(text) Then Return String.Empty
            Dim trimmed = text.Trim()
            Dim hira = KatakanaToHiragana(trimmed)
            Dim mapped As String = Nothing
            If RomajiTable.TryGetValue(hira, mapped) Then Return mapped
            Return hira
        End Function

        Public Shared Function ParseLyricLine(rawText As String) As List(Of ParsedWord)
            Dim result As New List(Of ParsedWord)()
            If String.IsNullOrWhiteSpace(rawText) Then Return result

            ' Also treat common Japanese punctuation / full-width spaces as word separators
            Dim normalized = rawText.Replace(vbCrLf, " ").Replace(vbLf, " ").Replace("　", " ").Replace("、", " ").Replace("。", " ").Replace("/", " ")
            Dim tokens = normalized.Split(" "c, StringSplitOptions.RemoveEmptyEntries)
            For Each rawTok In tokens
                Dim tok = rawTok.Trim()
                If tok.Length = 0 Then Continue For

                If tok.Contains("-"c) AndAlso tok <> "-" Then
                    Dim parts = tok.Split("-"c, StringSplitOptions.RemoveEmptyEntries)
                    Dim pw As New ParsedWord With {.DisplayWord = String.Join(String.Empty, parts)}
                    pw.Syllables.AddRange(parts)
                    If pw.Syllables.Count > 0 Then result.Add(pw)
                Else
                    For Each chunk In SplitByScript(tok)
                        If String.IsNullOrWhiteSpace(chunk) Then Continue For
                        Dim pw As New ParsedWord()
                        If ContainsJapaneseKana(chunk) Then
                            pw.DisplayWord = chunk
                            pw.Syllables.AddRange(SplitJapaneseMora(chunk))
                        Else
                            pw.DisplayWord = chunk
                            pw.Syllables.Add(chunk)
                        End If
                        If pw.Syllables.Count > 0 Then result.Add(pw)
                    Next
                End If
            Next

            Return result
        End Function

        Private Shared Function ContainsJapaneseKana(text As String) As Boolean
            For Each ch In text
                Dim code = AscW(ch)
                If (code >= &H3040 AndAlso code <= &H309F) OrElse (code >= &H30A0 AndAlso code <= &H30FF) Then
                    Return True
                End If
            Next
            Return False
        End Function

        Private Shared Function SplitJapaneseMora(text As String) As List(Of String)
            Dim list As New List(Of String)()
            Dim i = 0
            While i < text.Length
                Dim ch = text(i)
                Dim code = AscW(ch)
                Dim isKana = (code >= &H3040 AndAlso code <= &H309F) OrElse (code >= &H30A0 AndAlso code <= &H30FF)
                If isKana AndAlso i + 1 < text.Length AndAlso SmallKana.Contains(text(i + 1)) AndAlso text(i + 1) <> "っ"c AndAlso text(i + 1) <> "ッ"c Then
                    list.Add(text.Substring(i, 2))
                    i += 2
                Else
                    list.Add(ch.ToString())
                    i += 1
                End If
            End While
            Return list
        End Function

        Private Shared Function IsExplicitRest(n As UtatteNote) As Boolean
            Dim t = If(n.Lyric, String.Empty).Trim()
            Return String.Equals(t, "R", StringComparison.OrdinalIgnoreCase)
        End Function

        Public Shared Function IsNoteCoveredBySyllable(group As NoteGroup, note As UtatteNote) As Boolean
            If group Is Nothing OrElse note Is Nothing OrElse group.SyllableSpans.Count = 0 Then Return False
            Dim nStart = note.Position
            Dim nEnd = note.Position + Math.Max(1L, note.Duration)
            For Each s In group.SyllableSpans
                Dim sStart = s.StartTick
                Dim sEnd = s.StartTick + Math.Max(1L, s.DurationTicks)
                If Math.Min(sEnd, nEnd) - Math.Max(sStart, nStart) > 0 Then
                    Return True
                End If
            Next
            Return False
        End Function

        ''' <summary>
        ''' Full reset mapping: clears existing lanes and silences uncovered notes,
        ''' then maps every syllable 1:1 onto non-rest MIDI notes from left to right.
        ''' </summary>
        Public Shared Sub MapLyricsToNotes(group As NoteGroup, rawText As String)
            If group Is Nothing Then Return
            group.RawLyricsText = If(rawText, String.Empty)
            group.WordSpans.Clear()
            group.SyllableSpans.Clear()

            ' Clear all non-rest notes so uncovered notes become silent
            For Each n In group.Notes
                If Not IsExplicitRest(n) Then n.Lyric = String.Empty
            Next

            Dim parsedWords = ParseLyricLine(rawText)
            Dim singableNotes = group.Notes.Where(Function(n) Not IsExplicitRest(n)).OrderBy(Function(n) n.Position).ToList()
            If parsedWords.Count = 0 OrElse singableNotes.Count = 0 Then Return

            Dim noteIdx = 0
            For Each pw In parsedWords
                If noteIdx >= singableNotes.Count Then Exit For
                Dim wordSpan As New LyricSpan With {.Text = pw.DisplayWord}
                Dim addedAny = False

                For Each syl In pw.Syllables
                    If noteIdx >= singableNotes.Count Then Exit For
                    Dim note = singableNotes(noteIdx)
                    group.SyllableSpans.Add(New LyricSpan With {
                        .Text = syl,
                        .StartTick = note.Position,
                        .DurationTicks = Math.Max(1L, note.Duration),
                        .WordSpanId = wordSpan.Id
                    })
                    note.Lyric = syl
                    addedAny = True
                    noteIdx += 1
                Next

                If addedAny Then
                    group.WordSpans.Add(wordSpan)
                End If
            Next

            SyncWordBounds(group)
        End Sub

        ''' <summary>
        ''' Non-destructive incremental diff mapping (LCS).
        ''' - Unchanged syllables keep their exact custom StartTick and DurationTicks.
        ''' - In-place edits inherit the replaced span's custom timing/stretch.
        ''' - Newly added/appended syllables map onto the next free MIDI notes.
        ''' - Removed syllables drop cleanly without shifting untouched spans.
        ''' </summary>
        Public Shared Sub MapLyricsIncremental(group As NoteGroup, rawText As String)
            If group Is Nothing Then Return
            If group.SyllableSpans.Count = 0 Then
                MapLyricsToNotes(group, rawText)
                Return
            End If

            group.RawLyricsText = If(rawText, String.Empty)
            Dim parsedWords = ParseLyricLine(rawText)
            Dim oldSpans = group.SyllableSpans.OrderBy(Function(s) s.StartTick).ToList()
            Dim singableNotes = group.Notes.Where(Function(n) Not IsExplicitRest(n)).OrderBy(Function(n) n.Position).ToList()

            Dim flatNew As New List(Of (WordIndex As Integer, Text As String))()
            For w = 0 To parsedWords.Count - 1
                For Each syl In parsedWords(w).Syllables
                    flatNew.Add((w, syl))
                Next
            Next

            If flatNew.Count = 0 Then
                group.WordSpans.Clear()
                group.SyllableSpans.Clear()
                For Each n In group.Notes
                    If Not IsExplicitRest(n) Then n.Lyric = String.Empty
                Next
                Return
            End If

            ' 1. Compute LCS anchors between oldSpans and flatNew
            Dim anchors = ComputeLcsAnchors(oldSpans, flatNew)

            ' If the user entered a mostly unrelated new lyric line (<25% overlap),
            ' perform a clean full map to the actual MIDI notes instead of inheriting
            ' stale stretched timings from the old sentence.
            Dim minBaseline = Math.Max(1, Math.Min(oldSpans.Count, flatNew.Count))
            If anchors.Count = 0 OrElse (anchors.Count / CDbl(minBaseline)) < 0.25 Then
                MapLyricsToNotes(group, rawText)
                Return
            End If

            ' 2. Build new SyllableSpan list while preserving anchors & aligning insertions to real MIDI notes
            Dim newWordSpans As New Dictionary(Of Integer, LyricSpan)()
            For w = 0 To parsedWords.Count - 1
                newWordSpans(w) = New LyricSpan With {.Text = parsedWords(w).DisplayWord}
            Next

            Dim newSyllables(flatNew.Count - 1) As LyricSpan
            Dim claimedNoteIds As New HashSet(Of String)(StringComparer.Ordinal)
            For Each anc In anchors
                Dim m = oldSpans(anc.OldIdx)
                Dim mEnd = m.StartTick + Math.Max(1L, m.DurationTicks)
                For Each n In singableNotes
                    If Math.Min(mEnd, n.Position + Math.Max(1L, n.Duration)) - Math.Max(m.StartTick, n.Position) > 0 Then
                        claimedNoteIds.Add(n.Id)
                    End If
                Next
            Next

            Dim oldCursor = 0
            Dim newCursor = 0
            Dim lastEndTick As Long = 0

            Dim anchorList = New List(Of (OldIdx As Integer, NewIdx As Integer))(anchors)
            anchorList.Add((oldSpans.Count, flatNew.Count))

            For Each anc In anchorList
                Dim oldGapCount = anc.OldIdx - oldCursor
                Dim newGapCount = anc.NewIdx - newCursor
                Dim replaceCount = Math.Min(oldGapCount, newGapCount)

                ' In-place substitutions inherit the replaced old span's custom timing
                For k = 0 To replaceCount - 1
                    Dim src = oldSpans(oldCursor + k)
                    Dim ni = newCursor + k
                    Dim span As New LyricSpan With {
                        .Text = flatNew(ni).Text,
                        .StartTick = src.StartTick,
                        .DurationTicks = src.DurationTicks,
                        .WordSpanId = newWordSpans(flatNew(ni).WordIndex).Id
                    }
                    newSyllables(ni) = span
                    Dim sEnd = span.StartTick + Math.Max(1L, span.DurationTicks)
                    For Each n In singableNotes
                        If Math.Min(sEnd, n.Position + Math.Max(1L, n.Duration)) - Math.Max(span.StartTick, n.Position) > 0 Then
                            claimedNoteIds.Add(n.Id)
                        End If
                    Next
                    lastEndTick = Math.Max(lastEndTick, sEnd)
                Next

                ' Pure insertions align strictly to the next unclaimed MIDI notes
                If newGapCount > replaceCount Then
                    Dim maxTick = If(anc.OldIdx < oldSpans.Count, oldSpans(anc.OldIdx).StartTick, Long.MaxValue)
                    Dim freeNotes = singableNotes.Where(Function(n) Not claimedNoteIds.Contains(n.Id) AndAlso n.Position < maxTick).ToList()
                    Dim freeIdx = 0
                    For k = replaceCount To newGapCount - 1
                        Dim ni = newCursor + k
                        Dim startTick As Long
                        Dim durTick As Long
                        If freeIdx < freeNotes.Count Then
                            Dim fn = freeNotes(freeIdx)
                            claimedNoteIds.Add(fn.Id)
                            startTick = fn.Position
                            durTick = Math.Max(1L, fn.Duration)
                            freeIdx += 1
                        Else
                            ' Only drop beyond available MIDI notes if there are more syllables than notes
                            Continue For
                        End If
                        Dim span As New LyricSpan With {
                            .Text = flatNew(ni).Text,
                            .StartTick = startTick,
                            .DurationTicks = durTick,
                            .WordSpanId = newWordSpans(flatNew(ni).WordIndex).Id
                        }
                        newSyllables(ni) = span
                        lastEndTick = Math.Max(lastEndTick, span.StartTick + span.DurationTicks)
                    Next
                End If

                ' Copy matched LCS anchor with its EXACT existing timing
                If anc.OldIdx < oldSpans.Count AndAlso anc.NewIdx < flatNew.Count Then
                    Dim matched = oldSpans(anc.OldIdx)
                    Dim ni = anc.NewIdx
                    Dim span As New LyricSpan With {
                        .Id = matched.Id,
                        .Text = flatNew(ni).Text,
                        .StartTick = matched.StartTick,
                        .DurationTicks = matched.DurationTicks,
                        .WordSpanId = newWordSpans(flatNew(ni).WordIndex).Id
                    }
                    newSyllables(ni) = span
                    lastEndTick = Math.Max(lastEndTick, span.StartTick + span.DurationTicks)
                End If

                oldCursor = anc.OldIdx + 1
                newCursor = anc.NewIdx + 1
            Next

            group.SyllableSpans = newSyllables.Where(Function(s) s IsNot Nothing).ToList()
            Dim usedWordIds = New HashSet(Of String)(group.SyllableSpans.Select(Function(s) s.WordSpanId), StringComparer.Ordinal)
            group.WordSpans = newWordSpans.OrderBy(Function(kv) kv.Key).Select(Function(kv) kv.Value).Where(Function(ws) usedWordIds.Contains(ws.Id)).ToList()

            SyncWordBounds(group)
            ProjectSyllablesToNotes(group)
        End Sub

        Private Shared Function ComputeLcsAnchors(oldSpans As List(Of LyricSpan),
                                                  flatNew As List(Of (WordIndex As Integer, Text As String))) As List(Of (OldIdx As Integer, NewIdx As Integer))
            Dim m = oldSpans.Count
            Dim n = flatNew.Count
            Dim dp(m, n) As Integer

            For i = m - 1 To 0 Step -1
                For j = n - 1 To 0 Step -1
                    If String.Equals(oldSpans(i).Text, flatNew(j).Text, StringComparison.Ordinal) Then
                        dp(i, j) = dp(i + 1, j + 1) + 1
                    Else
                        dp(i, j) = Math.Max(dp(i + 1, j), dp(i, j + 1))
                    End If
                Next
            Next

            Dim anchors As New List(Of (OldIdx As Integer, NewIdx As Integer))()
            Dim r = 0
            Dim c = 0
            While r < m AndAlso c < n
                If String.Equals(oldSpans(r).Text, flatNew(c).Text, StringComparison.Ordinal) Then
                    anchors.Add((r, c))
                    r += 1
                    c += 1
                ElseIf dp(r + 1, c) >= dp(r, c + 1) Then
                    r += 1
                Else
                    c += 1
                End If
            End While
            Return anchors
        End Function

        ''' <summary>
        ''' Automatically aligns every WordSpan to the outer bounds of its linked
        ''' child SyllableSpans so stretching or moving a syllable updates the word above it.
        ''' </summary>
        Public Shared Sub SyncWordBounds(group As NoteGroup)
            If group Is Nothing OrElse group.WordSpans.Count = 0 Then Return

            Dim byWord As New Dictionary(Of String, List(Of LyricSpan))(StringComparer.Ordinal)
            For Each s In group.SyllableSpans
                If String.IsNullOrEmpty(s.WordSpanId) Then Continue For
                Dim list As List(Of LyricSpan) = Nothing
                If Not byWord.TryGetValue(s.WordSpanId, list) Then
                    list = New List(Of LyricSpan)()
                    byWord(s.WordSpanId) = list
                End If
                list.Add(s)
            Next

            For Each ws In group.WordSpans
                Dim children As List(Of LyricSpan) = Nothing
                If byWord.TryGetValue(ws.Id, children) AndAlso children.Count > 0 Then
                    Dim minStart = children.Min(Function(c) c.StartTick)
                    Dim maxEnd = children.Max(Function(c) c.StartTick + Math.Max(1L, c.DurationTicks))
                    ws.StartTick = minStart
                    ws.DurationTicks = Math.Max(1L, maxEnd - minStart)
                End If
            Next
        End Sub

        ''' <summary>
        ''' Projects the lower Syllable Lane strictly onto MIDI notes by timeline overlap.
        ''' First silences all non-rest notes so uncovered notes never play stale audio;
        ''' then assigns span.Text to the first overlapping note and "-" to held notes.
        ''' </summary>
        Public Shared Sub ProjectSyllablesToNotes(group As NoteGroup)
            If group Is Nothing Then Return
            SyncWordBounds(group)

            Dim singableNotes = group.Notes.Where(Function(n) Not IsExplicitRest(n)).OrderBy(Function(n) n.Position).ToList()
            If singableNotes.Count = 0 Then Return

            ' Strict trigger rule: clear every non-rest note first
            For Each n In singableNotes
                n.Lyric = String.Empty
            Next

            If group.SyllableSpans.Count = 0 Then Return

            For Each span In group.SyllableSpans.OrderBy(Function(s) s.StartTick)
                Dim spanStart = span.StartTick
                Dim spanEnd = span.StartTick + Math.Max(1L, span.DurationTicks)
                Dim isFirst = True

                For Each n In singableNotes
                    Dim nStart = n.Position
                    Dim nEnd = n.Position + Math.Max(1L, n.Duration)
                    Dim overlap = Math.Min(spanEnd, nEnd) - Math.Max(spanStart, nStart)
                    If overlap > 0 Then
                        n.Lyric = If(isFirst, span.Text, "-")
                        isFirst = False
                    End If
                Next
            Next
        End Sub

        ''' <summary>
        ''' Builds initial linked Word/Syllable spans from an existing note sequence
        ''' (e.g., when opening a classic .ust file for the first time).
        ''' </summary>
        Public Shared Sub SyncLanesFromExistingNotes(group As NoteGroup)
            If group Is Nothing Then Return
            If group.SyllableSpans.Count > 0 Then
                SyncWordBounds(group)
                Return
            End If

            Dim singable = group.Notes.Where(Function(n) Not n.IsRest).OrderBy(Function(n) n.Position).ToList()
            If singable.Count = 0 Then Return

            Dim currentSpan As LyricSpan = Nothing
            For Each n In singable
                Dim isSlur = (n.Lyric.Trim() = "-" OrElse n.Lyric.Trim() = "ー")
                If isSlur AndAlso currentSpan IsNot Nothing Then
                    Dim newEnd = n.Position + Math.Max(1L, n.Duration)
                    currentSpan.DurationTicks = Math.Max(currentSpan.DurationTicks, newEnd - currentSpan.StartTick)
                Else
                    Dim wordSpan As New LyricSpan With {
                        .Text = n.Lyric,
                        .StartTick = n.Position,
                        .DurationTicks = Math.Max(1L, n.Duration)
                    }
                    currentSpan = New LyricSpan With {
                        .Text = n.Lyric,
                        .StartTick = n.Position,
                        .DurationTicks = Math.Max(1L, n.Duration),
                        .WordSpanId = wordSpan.Id
                    }
                    group.WordSpans.Add(wordSpan)
                    group.SyllableSpans.Add(currentSpan)
                End If
            Next
            SyncWordBounds(group)
        End Sub

        ''' <summary>
        ''' Reconstructs a clean multi-line/spaced lyrics string from existing Word/Syllable spans
        ''' (used to auto-populate the left Lyrics pane on .ust import and after inline note edits).
        ''' </summary>
        Public Shared Function RebuildRawLyricsText(group As NoteGroup) As String
            If group Is Nothing Then Return String.Empty
            SyncWordBounds(group)
            If group.WordSpans.Count > 0 Then
                Dim words = group.WordSpans.
                    OrderBy(Function(w) w.StartTick).
                    Select(Function(w) If(w.Text, String.Empty).Trim()).
                    Where(Function(t) t.Length > 0 AndAlso Not String.Equals(t, "R", StringComparison.OrdinalIgnoreCase))
                Return String.Join(" ", words)
            End If
            If group.SyllableSpans.Count > 0 Then
                Dim syls = group.SyllableSpans.
                    OrderBy(Function(s) s.StartTick).
                    Select(Function(s) If(s.Text, String.Empty).Trim()).
                    Where(Function(t) t.Length > 0 AndAlso Not String.Equals(t, "R", StringComparison.OrdinalIgnoreCase))
                Return String.Join(" ", syls)
            End If
            Return String.Join(" ", group.Notes.
                OrderBy(Function(n) n.Position).
                Select(Function(n) If(n.Lyric, String.Empty).Trim()).
                Where(Function(t) t.Length > 0 AndAlso Not String.Equals(t, "R", StringComparison.OrdinalIgnoreCase) AndAlso t <> "-"))
        End Function

        ''' <summary>
        ''' Ensures a linked WordSpan + SyllableSpan exists for a newly added piano roll note.
        ''' </summary>
        Public Shared Function EnsureSpanForNote(group As NoteGroup, note As UtatteNote) As LyricSpan
            If group Is Nothing OrElse note Is Nothing OrElse IsExplicitRest(note) Then Return Nothing
            Dim existing = FindSpanCoveringNote(group, note)
            If existing IsNot Nothing Then Return existing

            Dim txt = If(note.Lyric, String.Empty).Trim()
            Dim ws As New LyricSpan With {
                .Text = txt,
                .StartTick = note.Position,
                .DurationTicks = Math.Max(1L, note.Duration)
            }
            Dim syl As New LyricSpan With {
                .Text = txt,
                .StartTick = note.Position,
                .DurationTicks = Math.Max(1L, note.Duration),
                .WordSpanId = ws.Id
            }
            group.WordSpans.Add(ws)
            group.SyllableSpans.Add(syl)
            group.WordSpans = group.WordSpans.OrderBy(Function(w) w.StartTick).ToList()
            group.SyllableSpans = group.SyllableSpans.OrderBy(Function(s) s.StartTick).ToList()
            SyncWordBounds(group)
            Return syl
        End Function

        ''' <summary>
        ''' Mirrors a lyric typed on a piano roll note onto its linked Word/Syllable block
        ''' and updates group.RawLyricsText so the left Lyrics pane stays in sync.
        ''' </summary>
        Public Shared Sub UpdateNoteLyricAndSync(group As NoteGroup, note As UtatteNote, newLyric As String)
            If group Is Nothing OrElse note Is Nothing Then Return
            Dim cleaned = If(newLyric, String.Empty).Trim()
            note.Lyric = cleaned

            If IsExplicitRest(note) Then
                RemoveSpansForNote(group, note)
                group.RawLyricsText = RebuildRawLyricsText(group)
                Return
            End If

            Dim syl = EnsureSpanForNote(group, note)
            If syl IsNot Nothing Then
                syl.Text = cleaned
                syl.StartTick = note.Position
                syl.DurationTicks = Math.Max(1L, note.Duration)
                Dim ws = group.WordSpans.FirstOrDefault(Function(w) w.Id = syl.WordSpanId)
                If ws IsNot Nothing Then
                    Dim siblings = group.SyllableSpans.Where(Function(s) s.WordSpanId = ws.Id).OrderBy(Function(s) s.StartTick).ToList()
                    If siblings.Count <= 1 Then
                        ws.Text = cleaned
                    Else
                        ws.Text = String.Join(String.Empty, siblings.Select(Function(s) s.Text))
                    End If
                End If
            End If
            SyncWordBounds(group)
            group.RawLyricsText = RebuildRawLyricsText(group)
        End Sub

        ''' <summary>
        ''' Updates the linked Word/Syllable span bounds when a note is moved or resized.
        ''' </summary>
        Public Shared Sub SyncSpanBoundsFromNote(group As NoteGroup, oldStart As Long, oldDuration As Long, note As UtatteNote)
            If group Is Nothing OrElse note Is Nothing Then Return
            Dim target = group.SyllableSpans.FirstOrDefault(Function(s) Math.Abs(s.StartTick - oldStart) <= 2 AndAlso Math.Abs(s.DurationTicks - oldDuration) <= 2)
            If target Is Nothing Then
                target = group.SyllableSpans.FirstOrDefault(Function(s) s.StartTick >= oldStart AndAlso s.StartTick < oldStart + Math.Max(1L, oldDuration))
            End If
            If target IsNot Nothing Then
                target.StartTick = note.Position
                target.DurationTicks = Math.Max(1L, note.Duration)
                SyncWordBounds(group)
            End If
        End Sub

        ''' <summary>
        ''' Removes any Syllable/Word span exclusively covering a deleted note.
        ''' </summary>
        Public Shared Sub RemoveSpansForNote(group As NoteGroup, note As UtatteNote)
            If group Is Nothing OrElse note Is Nothing Then Return
            Dim nStart = note.Position
            Dim nEnd = note.Position + Math.Max(1L, note.Duration)
            Dim toRemove = group.SyllableSpans.Where(Function(s)
                                                         Dim sEnd = s.StartTick + Math.Max(1L, s.DurationTicks)
                                                         Return Math.Abs(s.StartTick - nStart) <= 2 AndAlso Math.Abs(sEnd - nEnd) <= 2
                                                     End Function).ToList()
            For Each s In toRemove
                group.SyllableSpans.Remove(s)
                If Not String.IsNullOrEmpty(s.WordSpanId) AndAlso Not group.SyllableSpans.Any(Function(other) other.WordSpanId = s.WordSpanId) Then
                    group.WordSpans.RemoveAll(Function(w) w.Id = s.WordSpanId)
                End If
            Next
            SyncWordBounds(group)
        End Sub

        Private Shared Function FindSpanCoveringNote(group As NoteGroup, note As UtatteNote) As LyricSpan
            Dim nStart = note.Position
            Dim nEnd = note.Position + Math.Max(1L, note.Duration)
            Return group.SyllableSpans.FirstOrDefault(Function(s)
                                                          Dim sEnd = s.StartTick + Math.Max(1L, s.DurationTicks)
                                                          Return Math.Min(sEnd, nEnd) - Math.Max(s.StartTick, nStart) > 0
                                                      End Function)
        End Function

        ''' <summary>
        ''' Compiles slurred notes ("-" or "ー") into continuous notes with Mode2 pitch
        ''' transitions for classic UTAU resamplers.
        ''' </summary>
        Public Shared Function ExpandSlursForClassicRender(notes As IReadOnlyList(Of UtatteNote),
                                                           tempo As Double) As List(Of UtatteNote)
            Dim result As New List(Of UtatteNote)()
            If notes Is Nothing OrElse notes.Count = 0 Then Return result

            Dim sorted = notes.OrderBy(Function(n) n.Position).ToList()
            Dim ticksPerMs = Math.Max(0.0001, (tempo * 480.0) / 60000.0)
            Dim activeSlurBase As UtatteNote = Nothing
            Dim activePoints As List(Of PitchPoint) = Nothing

            For Each orig In sorted
                Dim trimmed = If(orig.Lyric, String.Empty).Trim()
                Dim isSlur = (trimmed = "-" OrElse trimmed = "ー")

                If isSlur AndAlso activeSlurBase IsNot Nothing Then
                    Dim prevEndTick = activeSlurBase.Position + activeSlurBase.Duration
                    Dim stepStartMs = (orig.Position - activeSlurBase.Position) / ticksPerMs
                    Dim newEndTick = Math.Max(prevEndTick, orig.Position + orig.Duration)
                    activeSlurBase.Duration = Math.Max(1L, newEndTick - activeSlurBase.Position)

                    Dim deltaDeci = Math.Clamp((orig.NoteNum - activeSlurBase.NoteNum) * 10.0, -240.0, 240.0)
                    Dim lastPt = activePoints(activePoints.Count - 1)
                    Dim leadInMs = Math.Max(lastPt.TimeMs + 1.0, stepStartMs - 30.0)
                    Dim arriveMs = Math.Max(leadInMs + 5.0, stepStartMs + 30.0)

                    activePoints.Add(New PitchPoint(leadInMs, lastPt.OffsetDeciSemitones, "s"))
                    activePoints.Add(New PitchPoint(arriveMs, deltaDeci, "s"))
                    PitchCurveCompiler.SaveMode2Points(activeSlurBase, activePoints)
                Else
                    Dim clone = CloneNote(orig)
                    result.Add(clone)
                    If clone.IsRest Then
                        activeSlurBase = Nothing
                        activePoints = Nothing
                    Else
                        activeSlurBase = clone
                        activePoints = PitchCurveCompiler.ParseMode2Points(clone)
                        If activePoints.Count = 0 Then
                            Dim durMs = clone.Duration / ticksPerMs
                            activePoints.Add(New PitchPoint(0.0, 0.0, String.Empty))
                            activePoints.Add(New PitchPoint(Math.Max(10.0, Math.Min(40.0, durMs * 0.2)), 0.0, "s"))
                        End If
                    End If
                End If
            Next

            Return result
        End Function

        Private Shared Function CloneNote(n As UtatteNote) As UtatteNote
            Return New UtatteNote With {
                .Id = n.Id,
                .Position = n.Position,
                .Duration = n.Duration,
                .NoteNum = n.NoteNum,
                .Lyric = n.Lyric,
                .Intensity = n.Intensity,
                .Modulation = n.Modulation,
                .Velocity = n.Velocity,
                .PreUtterance = n.PreUtterance,
                .VoiceOverlap = n.VoiceOverlap,
                .StartPoint = n.StartPoint,
                .Flags = n.Flags,
                .Envelope = n.Envelope,
                .PBType = n.PBType,
                .PBStart = n.PBStart,
                .Pitches = n.Pitches,
                .PBS = n.PBS,
                .PBW = n.PBW,
                .PBY = n.PBY,
                .PBM = n.PBM,
                .VBR = n.VBR,
                .FrozenAlias = n.FrozenAlias
            }
        End Function
    End Class
End Namespace
