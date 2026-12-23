Imports System.Text

Namespace Protocol
    ''' <summary>
    ''' Encodes and decodes UTAU's 13th resampler argument: signed 12-bit pitch
    ''' offsets (in cents) serialized as Base64 pairs with #N# run-length encoding.
    ''' </summary>
    Public NotInheritable Class PitchBendRleEncoder
        Private Const Base64Alphabet As String = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"

        Public Shared Function Encode(cents As IReadOnlyList(Of Integer)) As String
            If cents Is Nothing OrElse cents.Count = 0 Then Return String.Empty

            Dim pairs As New List(Of String)(cents.Count)
            For i = 0 To cents.Count - 1
                Dim clamped = Math.Clamp(cents(i), -2048, 2047)
                Dim unsigned12 = If(clamped < 0, clamped + 4096, clamped)
                Dim high = (unsigned12 >> 6) And &H3F
                Dim low = unsigned12 And &H3F
                pairs.Add($"{Base64Alphabet(high)}{Base64Alphabet(low)}")
            Next

            Dim sb As New StringBuilder()
            Dim idx = 0
            While idx < pairs.Count
                Dim current = pairs(idx)
                Dim runLength = 1
                While idx + runLength < pairs.Count AndAlso pairs(idx + runLength) = current
                    runLength += 1
                End While

                sb.Append(current)
                If runLength >= 2 Then
                    sb.Append("#"c).Append(runLength - 1).Append("#"c)
                End If
                idx += runLength
            End While

            Return sb.ToString()
        End Function

        Public Shared Function Decode(encoded As String) As Integer()
            If String.IsNullOrEmpty(encoded) Then Return Array.Empty(Of Integer)()

            Dim result As New List(Of Integer)()
            Dim i = 0
            Dim lastValue = 0

            While i < encoded.Length
                If encoded(i) = "#"c Then
                    Dim closeIdx = encoded.IndexOf("#"c, i + 1)
                    If closeIdx > i + 1 Then
                        Dim countStr = encoded.Substring(i + 1, closeIdx - i - 1)
                        Dim repeatCount As Integer
                        If Integer.TryParse(countStr, repeatCount) Then
                            For r = 0 To repeatCount - 1
                                result.Add(lastValue)
                            Next
                        End If
                        i = closeIdx + 1
                        Continue While
                    End If
                End If

                If i + 1 >= encoded.Length Then Exit While
                Dim high = Base64Alphabet.IndexOf(encoded(i))
                Dim low = Base64Alphabet.IndexOf(encoded(i + 1))
                If high >= 0 AndAlso low >= 0 Then
                    Dim raw = (high << 6) Or low
                    lastValue = If(raw >= 2048, raw - 4096, raw)
                    result.Add(lastValue)
                End If
                i += 2
            End While

            Return result.ToArray()
        End Function

        Public Shared Function NoteNumToName(noteNum As Integer) As String
            Static names As String() = {"C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"}
            Dim clamped = Math.Clamp(noteNum, 0, 127)
            Dim octave = (clamped \ 12) - 1
            Dim name = names(clamped Mod 12)
            Return $"{name}{octave}"
        End Function
    End Class
End Namespace
