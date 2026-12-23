Imports System.IO
Imports NAudio.Midi
Imports NAudio.Wave
Imports Utatte.Core.Models

Namespace Importers
    ''' <summary>
    ''' Imports Standard MIDI (.mid) files (tempo, multi-track note pairs, and
    ''' lyric meta-events) straight into Utatte's multi-track project model using NAudio.
    ''' </summary>
    Public NotInheritable Class MidiImportService
        Private Shared ReadOnly TrackPalette As String() = {
            "#E0528A", "#3794FF", "#4EC9B0", "#CE9178",
            "#C586C0", "#DCDCAA", "#F48771", "#89D185"
        }

        Public Shared Function ImportMidi(midiPath As String) As UtatteProject
            Dim midi As New MidiFile(midiPath, strictChecking:=False)
            Dim project As UtatteProject = UtatteProject.CreateDefault()
            project.Tracks.Clear()
            project.NoteGroups.Clear()
            project.Title = Path.GetFileNameWithoutExtension(midiPath)
            project.Resolution = 480

            Dim tickScale = 480.0 / Math.Max(1, midi.DeltaTicksPerQuarterNote)

            ' Extract initial tempo from any track
            For t = 0 To midi.Tracks - 1
                For Each ev In midi.Events(t)
                    Dim te = TryCast(ev, TempoEvent)
                    If te IsNot Nothing AndAlso te.Tempo >= 20 AndAlso te.Tempo <= 400 Then
                        project.Tempo = Math.Round(te.Tempo, 2)
                        Exit For
                    End If
                Next
            Next

            For t = 0 To midi.Tracks - 1
                Dim lyricsByTick As New Dictionary(Of Long, String)()
                Dim trackName As String = $"Track {t + 1}"
                Dim notes As New List(Of UtatteNote)()
                Dim activeOn As New Dictionary(Of Integer, List(Of NoteOnEvent))()

                For Each ev In midi.Events(t)
                    If TypeOf ev Is TextEvent Then
                        Dim textEv = DirectCast(ev, TextEvent)
                        If textEv.MetaEventType = MetaEventType.SequenceTrackName AndAlso Not String.IsNullOrWhiteSpace(textEv.Text) Then
                            trackName = textEv.Text.Trim()
                        ElseIf textEv.MetaEventType = MetaEventType.Lyric AndAlso Not String.IsNullOrWhiteSpace(textEv.Text) Then
                            lyricsByTick(CLng(Math.Round(textEv.AbsoluteTime * tickScale))) = textEv.Text.Trim()
                        End If
                    ElseIf TypeOf ev Is NoteOnEvent Then
                        Dim non = DirectCast(ev, NoteOnEvent)
                        If non.Velocity > 0 AndAlso non.OffEvent IsNot Nothing Then
                            Dim pos = CLng(Math.Round(non.AbsoluteTime * tickScale))
                            Dim dur = Math.Max(30L, CLng(Math.Round(non.NoteLength * tickScale)))
                            notes.Add(New UtatteNote With {
                                .Position = pos,
                                .Duration = dur,
                                .NoteNum = Math.Clamp(non.NoteNumber, 24, 108),
                                .Lyric = "a"
                            })
                        End If
                    End If
                Next

                ' Attach lyric meta-events after collecting all notes regardless of event order
                For Each n In notes
                    Dim matchedLyric As String = Nothing
                    If lyricsByTick.TryGetValue(n.Position, matchedLyric) Then
                        n.Lyric = matchedLyric
                    End If
                Next

                If notes.Count = 0 Then Continue For

                Dim trIdx = project.Tracks.Count
                Dim track As New UtatteTrack With {
                    .Name = trackName,
                    .ColorHex = TrackPalette(trIdx Mod TrackPalette.Length)
                }
                Dim grp As New NoteGroup With {
                    .Name = trackName,
                    .Notes = notes.OrderBy(Function(n) n.Position).ToList()
                }
                project.NoteGroups.Add(grp)
                track.GroupRefs.Add(New NoteGroupRef With {.GroupId = grp.Id, .Position = 0})
                project.Tracks.Add(track)
            Next

            If project.Tracks.Count = 0 Then
                Return UtatteProject.CreateDefault()
            End If
            Return project
        End Function

        Public Shared Function GetAudioDurationSeconds(audioPath As String) As Double
            If String.IsNullOrWhiteSpace(audioPath) OrElse Not File.Exists(audioPath) Then Return 0.0
            Try
                Using reader As New AudioFileReader(audioPath)
                    Return Math.Max(0.0, reader.TotalTime.TotalSeconds)
                End Using
            Catch
                Return 0.0
            End Try
        End Function
    End Class
End Namespace
