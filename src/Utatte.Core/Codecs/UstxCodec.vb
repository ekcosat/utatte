Imports System.IO
Imports Utatte.Core.Models
Imports YamlDotNet.Serialization
Imports YamlDotNet.Serialization.NamingConventions

Namespace Codecs
    ''' <summary>
    ''' Imports and exports OpenUtau .ustx (YAML) multi-track projects cleanly.
    ''' Preserves tracks, tempo, note positions/durations/pitches/lyrics, and
    ''' projects cleanly into Utatte's NoteGroup + Word/Syllable lane model.
    ''' </summary>
    Public NotInheritable Class UstxCodec
        Private Class UstxRoot
            Public Property ustx_version As String = "0.6"
            Public Property name As String = "Untitled"
            Public Property bpm As Double = 120.0
            Public Property resolution As Integer = 480
            Public Property tracks As New List(Of UstxTrack)()
            Public Property voice_parts As New List(Of UstxVoicePart)()
        End Class

        Private Class UstxTrack
            Public Property singer As String = String.Empty
            Public Property phonemizer As String = String.Empty
            Public Property mute As Boolean
            Public Property solo As Boolean
            Public Property volume As Double
            Public Property pan As Double
            Public Property track_name As String = "Track"
            Public Property track_color As String = String.Empty
        End Class

        Private Class UstxVoicePart
            Public Property name As String = "Part"
            Public Property track_no As Integer
            Public Property position As Long
            Public Property notes As New List(Of UstxNote)()
        End Class

        Private Class UstxNote
            Public Property position As Long
            Public Property duration As Long = 480
            Public Property tone As Integer = 60
            Public Property lyric As String = "a"
        End Class

        Public Shared Function Load(path As String) As UtatteProject
            Dim yaml = File.ReadAllText(path)
            Return Parse(yaml)
        End Function

        Public Shared Function Parse(yamlContent As String) As UtatteProject
            Dim deserializer = New DeserializerBuilder().
                IgnoreUnmatchedProperties().
                Build()
            Dim root = deserializer.Deserialize(Of UstxRoot)(yamlContent)
            If root Is Nothing Then
                Throw New InvalidDataException("Could not parse .ustx YAML content.")
            End If

            Dim project As UtatteProject = UtatteProject.CreateDefault()
            project.Tracks.Clear()
            project.NoteGroups.Clear()
            project.Title = If(String.IsNullOrWhiteSpace(root.name), "Imported USTX", root.name)
            project.Tempo = If(root.bpm >= 20 AndAlso root.bpm <= 400, root.bpm, 120.0)
            project.Resolution = If(root.resolution > 0, root.resolution, 480)

            Dim palette As String() = {"#E0528A", "#3794FF", "#4EC9B0", "#CE9178", "#C586C0", "#DCDCAA"}
            For i = 0 To Math.Max(0, root.tracks.Count - 1)
                Dim ut = root.tracks(i)
                Dim color = If(Not String.IsNullOrWhiteSpace(ut.track_color) AndAlso ut.track_color.StartsWith("#"),
                               ut.track_color,
                               palette(i Mod palette.Length))
                project.Tracks.Add(New UtatteTrack With {
                    .Name = If(String.IsNullOrWhiteSpace(ut.track_name), $"Track {i + 1}", ut.track_name),
                    .VolumeDb = ut.volume,
                    .Pan = ut.pan / 100.0,
                    .IsMuted = ut.mute,
                    .IsSolo = ut.solo,
                    .ColorHex = color,
                    .PhonemizerId = MapUstxPhonemizer(ut.phonemizer)
                })
            Next

            If project.Tracks.Count = 0 Then
                project.Tracks.Add(New UtatteTrack With {.Name = "Vocal 1", .ColorHex = "#E0528A"})
            End If

            For Each vp In root.voice_parts
                Dim trackIdx = Math.Clamp(vp.track_no, 0, project.Tracks.Count - 1)
                Dim group As New NoteGroup With {
                    .Name = If(String.IsNullOrWhiteSpace(vp.name), "Part", vp.name)
                }
                For Each un In vp.notes
                    group.Notes.Add(New UtatteNote With {
                        .Position = Math.Max(0L, un.position),
                        .Duration = Math.Max(15L, un.duration),
                        .NoteNum = Math.Clamp(un.tone, 24, 108),
                        .Lyric = If(un.lyric, String.Empty)
                    })
                Next
                project.NoteGroups.Add(group)
                project.Tracks(trackIdx).GroupRefs.Add(New NoteGroupRef With {
                    .GroupId = group.Id,
                    .Position = Math.Max(0L, vp.position)
                })
            Next

            ' Guarantee every track has at least one note group
            For Each t In project.Tracks
                If t.GroupRefs.Count = 0 Then
                    Dim g As New NoteGroup With {.Name = "Main"}
                    project.NoteGroups.Add(g)
                    t.GroupRefs.Add(New NoteGroupRef With {.GroupId = g.Id, .Position = 0})
                End If
            Next

            Return project
        End Function

        Public Shared Function Serialize(project As UtatteProject) As String
            Dim root As New UstxRoot With {
                .ustx_version = "0.6",
                .name = project.Title,
                .bpm = project.Tempo,
                .resolution = project.Resolution
            }

            Dim groupLookup = project.NoteGroups.ToDictionary(Function(g) g.Id, StringComparer.Ordinal)
            For tIdx = 0 To project.Tracks.Count - 1
                Dim tr = project.Tracks(tIdx)
                root.tracks.Add(New UstxTrack With {
                    .track_name = tr.Name,
                    .track_color = tr.ColorHex,
                    .mute = tr.IsMuted,
                    .solo = tr.IsSolo,
                    .volume = tr.VolumeDb,
                    .pan = Math.Round(tr.Pan * 100.0, 1),
                    .phonemizer = tr.PhonemizerId
                })

                For Each gr In tr.GroupRefs
                    Dim grp As NoteGroup = Nothing
                    If Not groupLookup.TryGetValue(gr.GroupId, grp) Then Continue For
                    Dim part As New UstxVoicePart With {
                        .name = grp.Name,
                        .track_no = tIdx,
                        .position = gr.Position
                    }
                    For Each n In grp.Notes.OrderBy(Function(x) x.Position)
                        If n.IsRest Then Continue For
                        part.notes.Add(New UstxNote With {
                            .position = n.Position,
                            .duration = n.Duration,
                            .tone = n.NoteNum,
                            .lyric = n.Lyric
                        })
                    Next
                    root.voice_parts.Add(part)
                Next
            Next

            Dim serializer = New SerializerBuilder().
                Build()
            Return serializer.Serialize(root)
        End Function

        Public Shared Sub Save(path As String, project As UtatteProject)
            File.WriteAllText(path, Serialize(project))
        End Sub

        Private Shared Function MapUstxPhonemizer(name As String) As String
            If String.IsNullOrWhiteSpace(name) Then Return "raw"
            Dim lower = name.ToLowerInvariant()
            If lower.Contains("vcv") AndAlso Not lower.Contains("vccv") Then Return "ja-vcv"
            If lower.Contains("cvvc") Then Return "ja-cvvc"
            If lower.Contains("arpasing") OrElse lower.Contains("en-") Then Return "en-arpasing"
            If lower.Contains("vccv") Then Return "en-vccv"
            If lower.Contains("ja") Then Return "ja-cv"
            Return "raw"
        End Function
    End Class
End Namespace
