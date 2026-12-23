Imports System.Globalization
Imports System.IO
Imports System.Text
Imports Utatte.Core.Models
Imports Utatte.Core.TextIO

Namespace Codecs
    ''' <summary>
    ''' Reads and writes classic UTAU .ust files (v1.2 and v2.0).
    ''' Auto-detects Shift-JIS and UTF-8; preserves unknown keys for lossless round-trip.
    ''' </summary>
    Public NotInheritable Class UstCodec
        Public Shared Function Load(path As String) As UtatteProject
            Dim text = TextEncodingHelper.ReadAllTextAuto(path).Text
            Return Parse(text)
        End Function

        Public Shared Function Parse(content As String) As UtatteProject
            Dim project As New UtatteProject With {
                .Tracks = New List(Of UtatteTrack)(),
                .NoteGroups = New List(Of NoteGroup)()
            }
            Dim track As New UtatteTrack With {.Name = "UST Track"}
            Dim group As New NoteGroup With {.Name = "Main"}

            Dim lines = content.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(ControlChars.Lf)
            Dim section As String = String.Empty
            Dim currentNote As UtatteNote = Nothing
            Dim currentTick As Long = 0

            Dim flushNote = Sub()
                                If currentNote IsNot Nothing Then
                                    ' Skip zero-length ghost rest markers exported by some tools
                                    If currentNote.Duration <= 0 AndAlso currentNote.IsRest Then
                                        currentNote = Nothing
                                        Return
                                    End If
                                    currentNote.Duration = Math.Max(1L, currentNote.Duration)
                                    currentNote.Position = currentTick
                                    currentTick += currentNote.Duration
                                    group.Notes.Add(currentNote)
                                    currentNote = Nothing
                                End If
                            End Sub

            For Each rawLine In lines
                Dim line = rawLine.Trim()
                If line.Length = 0 Then Continue For

                If line.StartsWith("[") AndAlso line.EndsWith("]") Then
                    flushNote()
                    section = line.Substring(1, line.Length - 2).Trim()
                    If section.StartsWith("#") AndAlso Not section.Equals("#VERSION", StringComparison.OrdinalIgnoreCase) _
                       AndAlso Not section.Equals("#SETTING", StringComparison.OrdinalIgnoreCase) _
                       AndAlso Not section.Equals("#TRACKEND", StringComparison.OrdinalIgnoreCase) Then
                        currentNote = New UtatteNote()
                    End If
                    Continue For
                End If

                Dim eq = line.IndexOf("="c)
                If eq <= 0 Then Continue For
                Dim key = line.Substring(0, eq).Trim()
                Dim val = line.Substring(eq + 1)

                If section.Equals("#SETTING", StringComparison.OrdinalIgnoreCase) Then
                    Select Case key.ToLowerInvariant()
                        Case "projectname"
                            project.Title = val
                        Case "tempo"
                            project.Tempo = ParseDouble(val, 120.0)
                        Case "flags"
                            project.GlobalFlags = val
                        Case "tool1"
                            project.ExternalWavtoolPath = val
                        Case "tool2"
                            project.DefaultResamplerPath = val
                        Case "mode2"
                            Dim isMode2 As Boolean
                            If Boolean.TryParse(val, isMode2) Then
                                group.PitchMode = If(isMode2, PitchMode.Mode2, PitchMode.Mode1)
                            End If
                    End Select
                ElseIf currentNote IsNot Nothing Then
                    ApplyNoteField(currentNote, key, val)
                End If
            Next

            flushNote()
            project.NoteGroups.Add(group)
            track.GroupRefs.Add(New NoteGroupRef With {.GroupId = group.Id, .Position = 0})
            project.Tracks.Add(track)
            Return project
        End Function

        Private Shared Sub ApplyNoteField(note As UtatteNote, key As String, val As String)
            Select Case key.ToLowerInvariant()
                Case "length"
                    note.Duration = Math.Max(0L, CLng(ParseDouble(val, 480)))
                Case "lyric"
                    note.Lyric = val
                Case "notenum"
                    note.NoteNum = CInt(ParseDouble(val, 60))
                Case "intensity"
                    note.Intensity = CInt(ParseDouble(val, 100))
                Case "modulation", "moduration"
                    note.Modulation = CInt(ParseDouble(val, 0))
                Case "velocity"
                    note.Velocity = CInt(ParseDouble(val, 100))
                Case "preutterance"
                    If val.Length > 0 Then note.PreUtterance = ParseDouble(val, 0)
                Case "voiceoverlap"
                    If val.Length > 0 Then note.VoiceOverlap = ParseDouble(val, 0)
                Case "startpoint"
                    note.StartPoint = ParseDouble(val, 0)
                Case "flags"
                    note.Flags = val
                Case "envelope"
                    note.Envelope = val
                Case "pbtype"
                    note.PBType = CInt(ParseDouble(val, 5))
                Case "pbstart"
                    note.PBStart = ParseDouble(val, 0)
                Case "pitches"
                    note.Pitches = val
                Case "pbs"
                    note.PBS = val
                Case "pbw"
                    note.PBW = val
                Case "pby"
                    note.PBY = val
                Case "pbm"
                    note.PBM = val
                Case "vbr"
                    note.VBR = val
                Case Else
                    note.ExtraUstFields(key) = val
            End Select
        End Sub

        ''' <summary>
        ''' Serializes a project (first track/group) to classic UST 1.2 format.
        ''' Defaults to Shift-JIS for maximum legacy plugin.txt compatibility.
        ''' </summary>
        Public Shared Function Serialize(project As UtatteProject, Optional group As NoteGroup = Nothing) As String
            If group Is Nothing Then
                group = If(project.NoteGroups.Count > 0, project.NoteGroups(0), New NoteGroup())
            End If

            Dim sb As New StringBuilder()
            sb.AppendLine("[#VERSION]")
            sb.AppendLine("UST Version1.2")
            sb.AppendLine("[#SETTING]")
            sb.AppendLine($"Tempo={project.Tempo.ToString("0.00", CultureInfo.InvariantCulture)}")
            sb.AppendLine($"ProjectName={project.Title}")
            sb.AppendLine($"Mode2={If(group.PitchMode = PitchMode.Mode2, "True", "False")}")
            If Not String.IsNullOrEmpty(project.GlobalFlags) Then
                sb.AppendLine($"Flags={project.GlobalFlags}")
            End If
            If Not String.IsNullOrEmpty(project.ExternalWavtoolPath) Then
                sb.AppendLine($"Tool1={project.ExternalWavtoolPath}")
            End If
            If Not String.IsNullOrEmpty(project.DefaultResamplerPath) Then
                sb.AppendLine($"Tool2={project.DefaultResamplerPath}")
            End If

            Dim sortedNotes = group.Notes.OrderBy(Function(n) n.Position).ToList()
            For i = 0 To sortedNotes.Count - 1
                Dim n = sortedNotes(i)
                sb.AppendLine($"[#{i:0000}]")
                sb.AppendLine($"Length={n.Duration}")
                sb.AppendLine($"Lyric={n.Lyric}")
                sb.AppendLine($"NoteNum={n.NoteNum}")
                sb.AppendLine($"PreUtterance={If(n.PreUtterance.HasValue, n.PreUtterance.Value.ToString(CultureInfo.InvariantCulture), String.Empty)}")
                If n.VoiceOverlap.HasValue Then
                    sb.AppendLine($"VoiceOverlap={n.VoiceOverlap.Value.ToString(CultureInfo.InvariantCulture)}")
                End If
                If n.StartPoint <> 0.0 Then
                    sb.AppendLine($"StartPoint={n.StartPoint.ToString(CultureInfo.InvariantCulture)}")
                End If
                sb.AppendLine($"Intensity={n.Intensity}")
                sb.AppendLine($"Modulation={n.Modulation}")
                sb.AppendLine($"Velocity={n.Velocity}")
                If Not String.IsNullOrEmpty(n.Flags) Then sb.AppendLine($"Flags={n.Flags}")
                If Not String.IsNullOrEmpty(n.Envelope) Then sb.AppendLine($"Envelope={n.Envelope}")
                If Not String.IsNullOrEmpty(n.Pitches) Then
                    sb.AppendLine($"PBType={n.PBType}")
                    sb.AppendLine($"PBStart={n.PBStart.ToString(CultureInfo.InvariantCulture)}")
                    sb.AppendLine($"Pitches={n.Pitches}")
                End If
                If Not String.IsNullOrEmpty(n.PBS) Then sb.AppendLine($"PBS={n.PBS}")
                If Not String.IsNullOrEmpty(n.PBW) Then sb.AppendLine($"PBW={n.PBW}")
                If Not String.IsNullOrEmpty(n.PBY) Then sb.AppendLine($"PBY={n.PBY}")
                If Not String.IsNullOrEmpty(n.PBM) Then sb.AppendLine($"PBM={n.PBM}")
                If Not String.IsNullOrEmpty(n.VBR) Then sb.AppendLine($"VBR={n.VBR}")
                For Each kv In n.ExtraUstFields
                    sb.AppendLine($"{kv.Key}={kv.Value}")
                Next
            Next

            sb.AppendLine("[#TRACKEND]")
            Return sb.ToString()
        End Function

        Public Shared Sub Save(path As String, project As UtatteProject, Optional useShiftJis As Boolean = True)
            Dim text = Serialize(project)
            Dim enc = If(useShiftJis, TextEncodingHelper.ShiftJis, TextEncodingHelper.Utf8NoBom)
            File.WriteAllText(path, text, enc)
        End Sub

        Private Shared Function ParseDouble(text As String, fallback As Double) As Double
            Dim v As Double
            If Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, v) Then
                Return v
            End If
            Return fallback
        End Function
    End Class
End Namespace
