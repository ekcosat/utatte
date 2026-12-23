Imports System.Text.Json
Imports Utatte.Core.Models

Namespace Arranger
    ''' <summary>
    ''' Studio One Pro 7–style Arranger Track service with explicit multi-track grouping.
    ''' Moving/duplicating a section shifts or clones only its explicitly grouped parts/clips
    ''' so continuous ungrouped backing tracks are never accidentally split or shifted.
    ''' </summary>
    Public NotInheritable Class ArrangerService
        Public Shared ReadOnly Property SectionPresets As (Name As String, ColorHex As String)() = {
            ("Intro", "#8A72D6"),
            ("Verse", "#5C7FA8"),
            ("Chorus", "#3BA6D9"),
            ("Bridge", "#78D476"),
            ("Outro", "#007ACC")
        }

        ''' <summary>
        ''' Returns baseName if unused in the project, otherwise "baseName 2", "baseName 3", etc.
        ''' </summary>
        Public Shared Function GetNextAvailablePresetName(project As UtatteProject, baseName As String) As String
            Dim trimmed = If(baseName, String.Empty).Trim()
            If String.IsNullOrEmpty(trimmed) Then trimmed = "Section"
            If project Is Nothing OrElse project.ArrangerSections.Count = 0 Then Return trimmed

            Dim used As New HashSet(Of String)(
                project.ArrangerSections.Select(Function(s) If(s.Name, String.Empty).Trim()),
                StringComparer.OrdinalIgnoreCase)

            If Not used.Contains(trimmed) Then Return trimmed
            Dim n = 2
            While used.Contains($"{trimmed} {n}")
                n += 1
            End While
            Return $"{trimmed} {n}"
        End Function

        Public Shared Function CreateSection(project As UtatteProject,
                                             name As String,
                                             startTick As Long,
                                             durationTicks As Long,
                                             colorHex As String,
                                             Optional groupedGroupRefIds As IEnumerable(Of String) = Nothing,
                                             Optional groupedAudioClipIds As IEnumerable(Of String) = Nothing) As ArrangerSection
            Dim sec As New ArrangerSection With {
                .Name = If(String.IsNullOrWhiteSpace(name), "Section", name.Trim()),
                .StartTick = Math.Max(0L, startTick),
                .DurationTicks = Math.Max(480L, durationTicks),
                .ColorHex = If(String.IsNullOrWhiteSpace(colorHex), "#3BA6D9", colorHex)
            }
            If groupedGroupRefIds IsNot Nothing Then
                sec.GroupedGroupRefIds.AddRange(groupedGroupRefIds.Where(Function(id) Not String.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
            End If
            If groupedAudioClipIds IsNot Nothing Then
                sec.GroupedAudioClipIds.AddRange(groupedAudioClipIds.Where(Function(id) Not String.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
            End If
            EnsureUniqueGrouping(project, sec)
            project.ArrangerSections.Add(sec)
            SortSections(project)
            Return sec
        End Function

        ''' <summary>
        ''' Ensures each part/clip belongs to at most one Arranger section.
        ''' </summary>
        Public Shared Sub EnsureUniqueGrouping(project As UtatteProject, owner As ArrangerSection)
            If project Is Nothing OrElse owner Is Nothing Then Return
            Dim refSet As New HashSet(Of String)(owner.GroupedGroupRefIds, StringComparer.Ordinal)
            Dim clipSet As New HashSet(Of String)(owner.GroupedAudioClipIds, StringComparer.Ordinal)
            For Each other In project.ArrangerSections
                If other Is owner OrElse other.Id = owner.Id Then Continue For
                other.GroupedGroupRefIds.RemoveAll(Function(id) refSet.Contains(id))
                other.GroupedAudioClipIds.RemoveAll(Function(id) clipSet.Contains(id))
            Next
        End Sub

        ''' <summary>
        ''' Creates one full-width default spanning Arranger bar (used when importing .ust files).
        ''' </summary>
        Public Shared Sub EnsureDefaultSectionOnUstImport(project As UtatteProject)
            If project Is Nothing OrElse project.ArrangerSections.Count > 0 Then Return
            Dim ticksPerBar = Math.Max(480L, CLng(project.Resolution) * Math.Max(1, project.TimeSigNumerator))
            Dim maxEnd As Long = ticksPerBar * 4L
            Dim refIds As New List(Of String)()
            Dim clipIds As New List(Of String)()
            For Each tr In project.Tracks
                For Each gr In tr.GroupRefs
                    refIds.Add(gr.Id)
                    Dim grp = project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                    Dim len = If(gr.LengthTicks > 0, gr.LengthTicks, If(grp IsNot Nothing AndAlso grp.Notes.Count > 0, grp.Notes.Max(Function(n) n.Position + n.Duration), ticksPerBar))
                    maxEnd = Math.Max(maxEnd, gr.Position + len)
                Next
                For Each ac In tr.AudioClips
                    clipIds.Add(ac.Id)
                Next
            Next
            Dim bars = CLng(Math.Ceiling(maxEnd / CDbl(ticksPerBar)))
            CreateSection(project, "Main", 0L, Math.Max(4L, bars) * ticksPerBar, "#5C7FA8", refIds, clipIds)
        End Sub

        ''' <summary>
        ''' Returns the Arranger section explicitly owning a vocal part ref (or Nothing).
        ''' </summary>
        Public Shared Function FindOwnerSectionForPart(project As UtatteProject, groupRefId As String) As ArrangerSection
            If project Is Nothing OrElse String.IsNullOrWhiteSpace(groupRefId) Then Return Nothing
            Return project.ArrangerSections.FirstOrDefault(Function(s) s.GroupedGroupRefIds.Contains(groupRefId, StringComparer.Ordinal))
        End Function

        ''' <summary>
        ''' Returns the Arranger section explicitly owning an audio clip (or Nothing).
        ''' </summary>
        Public Shared Function FindOwnerSectionForClip(project As UtatteProject, clipId As String) As ArrangerSection
            If project Is Nothing OrElse String.IsNullOrWhiteSpace(clipId) Then Return Nothing
            Return project.ArrangerSections.FirstOrDefault(Function(s) s.GroupedAudioClipIds.Contains(clipId, StringComparer.Ordinal))
        End Function

        ''' <summary>
        ''' Formats a part or clip display label with its owning section in brackets, e.g. "Main (Chorus)".
        ''' Never mutates the underlying NoteGroup.Name or AudioClip.Name.
        ''' </summary>
        Public Shared Function FormatPartDisplayName(baseName As String, owner As ArrangerSection) As String
            Dim safe = If(String.IsNullOrWhiteSpace(baseName), "Part", baseName)
            If owner Is Nothing OrElse String.IsNullOrWhiteSpace(owner.Name) Then Return safe
            Return $"{safe} ({owner.Name})"
        End Function

        Public Shared Sub SortSections(project As UtatteProject)
            If project Is Nothing Then Return
            project.ArrangerSections = project.ArrangerSections.OrderBy(Function(s) s.StartTick).ToList()
        End Sub

        ''' <summary>
        ''' Recomputes a section's span to tightly wrap its explicitly grouped parts/clips (min 1 bar).
        ''' </summary>
        Public Shared Sub FitSectionBoundsToGroupedItems(project As UtatteProject, sec As ArrangerSection)
            If project Is Nothing OrElse sec Is Nothing Then Return
            Dim ticksPerBar = Math.Max(480L, CLng(project.Resolution) * Math.Max(1, project.TimeSigNumerator))
            Dim hasAny = False
            Dim minTick As Long = Long.MaxValue
            Dim maxTick As Long = 0

            Dim refSet As New HashSet(Of String)(sec.GroupedGroupRefIds, StringComparer.Ordinal)
            Dim clipSet As New HashSet(Of String)(sec.GroupedAudioClipIds, StringComparer.Ordinal)
            Dim ticksPerSec = (Math.Max(20.0, project.Tempo) * project.Resolution) / 60.0

            For Each tr In project.Tracks
                For Each gr In tr.GroupRefs
                    If Not refSet.Contains(gr.Id) Then Continue For
                    Dim grp = project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                    Dim len = If(gr.LengthTicks > 0, gr.LengthTicks, If(grp IsNot Nothing AndAlso grp.Notes.Count > 0, grp.Notes.Max(Function(n) n.Position + n.Duration), ticksPerBar))
                    minTick = Math.Min(minTick, gr.Position)
                    maxTick = Math.Max(maxTick, gr.Position + len)
                    hasAny = True
                Next
                For Each ac In tr.AudioClips
                    If Not clipSet.Contains(ac.Id) Then Continue For
                    Dim len = Math.Max(ticksPerBar, CLng(Math.Round(Math.Max(0.1, ac.DurationSeconds) * ticksPerSec)))
                    minTick = Math.Min(minTick, ac.PositionTicks)
                    maxTick = Math.Max(maxTick, ac.PositionTicks + len)
                    hasAny = True
                Next
            Next

            If hasAny Then
                sec.StartTick = Math.Max(0L, minTick)
                sec.DurationTicks = Math.Max(ticksPerBar, maxTick - minTick)
            End If
        End Sub

        ''' <summary>
        ''' Multi-track safe section move: shifts ONLY this section's explicitly grouped parts/clips
        ''' and any displaced sections' explicitly grouped parts/clips. Ungrouped continuous backing
        ''' tracks are left untouched so nothing is silently broken or shifted.
        ''' </summary>
        Public Shared Sub MoveSectionAndContents(project As UtatteProject, sectionId As String, targetStartTick As Long)
            If project Is Nothing Then Return
            Dim sec = project.ArrangerSections.FirstOrDefault(Function(s) s.Id = sectionId)
            If sec Is Nothing Then Return

            Dim oldStart = sec.StartTick
            Dim oldEnd = oldStart + sec.DurationTicks
            Dim newStart = Math.Max(0L, targetStartTick)
            Dim delta = newStart - oldStart
            If delta = 0 Then Return

            ' Shift displaced sections and their explicitly grouped items cleanly out of the way
            Dim displaced As New List(Of (Sec As ArrangerSection, Shift As Long))()
            For Each other In project.ArrangerSections
                If other.Id = sec.Id Then Continue For
                If delta < 0 AndAlso other.StartTick >= newStart AndAlso other.StartTick < oldStart Then
                    displaced.Add((other, sec.DurationTicks))
                ElseIf delta > 0 AndAlso other.StartTick >= oldEnd AndAlso other.StartTick < newStart + sec.DurationTicks Then
                    displaced.Add((other, -sec.DurationTicks))
                End If
            Next

            For Each item In displaced
                ShiftSectionGroupedItems(project, item.Sec, item.Shift)
            Next

            ShiftSectionGroupedItems(project, sec, delta)
            SortSections(project)
        End Sub

        Private Shared Sub ShiftSectionGroupedItems(project As UtatteProject, sec As ArrangerSection, delta As Long)
            If delta = 0 Then Return
            sec.StartTick = Math.Max(0L, sec.StartTick + delta)
            Dim refSet As New HashSet(Of String)(sec.GroupedGroupRefIds, StringComparer.Ordinal)
            Dim clipSet As New HashSet(Of String)(sec.GroupedAudioClipIds, StringComparer.Ordinal)

            For Each tr In project.Tracks
                For Each gr In tr.GroupRefs
                    If refSet.Contains(gr.Id) Then
                        gr.Position = Math.Max(0L, gr.Position + delta)
                    End If
                Next
                For Each ac In tr.AudioClips
                    If clipSet.Contains(ac.Id) Then
                        ac.PositionTicks = Math.Max(0L, ac.PositionTicks + delta)
                    End If
                Next
            Next
        End Sub

        ''' <summary>
        ''' Duplicates an Arranger section plus deep clones of its explicitly grouped vocal parts and audio clips.
        ''' </summary>
        Public Shared Function DuplicateSectionAndContents(project As UtatteProject,
                                                           sectionId As String,
                                                           targetStartTick As Long) As ArrangerSection
            If project Is Nothing Then Return Nothing
            Dim src = project.ArrangerSections.FirstOrDefault(Function(s) s.Id = sectionId)
            If src Is Nothing Then Return Nothing

            Dim oldStart = src.StartTick
            Dim insertAt = Math.Max(0L, targetStartTick)
            Dim delta = insertAt - oldStart

            ' Ripple later sections and their grouped items forward if inserting into occupied territory
            Dim occupiesExisting = project.ArrangerSections.Any(Function(s) s.StartTick >= insertAt AndAlso s.StartTick < insertAt + src.DurationTicks)
            If occupiesExisting Then
                For Each s In project.ArrangerSections
                    If s.StartTick >= insertAt Then
                        ShiftSectionGroupedItems(project, s, src.DurationTicks)
                    End If
                Next
            End If

            Dim refSet As New HashSet(Of String)(src.GroupedGroupRefIds, StringComparer.Ordinal)
            Dim clipSet As New HashSet(Of String)(src.GroupedAudioClipIds, StringComparer.Ordinal)
            Dim newRefIds As New List(Of String)()
            Dim newClipIds As New List(Of String)()

            For Each tr In project.Tracks
                For Each gr In tr.GroupRefs.ToList()
                    If Not refSet.Contains(gr.Id) Then Continue For
                    Dim srcGrp = project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                    If srcGrp Is Nothing Then Continue For
                    Dim cloneJson = JsonSerializer.Serialize(srcGrp)
                    Dim cloneGrp = JsonSerializer.Deserialize(Of NoteGroup)(cloneJson)
                    cloneGrp.Id = Guid.NewGuid().ToString("N")
                    For Each n In cloneGrp.Notes
                        n.Id = Guid.NewGuid().ToString("N")
                    Next
                    project.NoteGroups.Add(cloneGrp)
                    Dim newRef As New NoteGroupRef With {
                        .GroupId = cloneGrp.Id,
                        .Position = Math.Max(0L, gr.Position + delta),
                        .Transpose = gr.Transpose,
                        .LengthTicks = gr.LengthTicks
                    }
                    tr.GroupRefs.Add(newRef)
                    newRefIds.Add(newRef.Id)
                Next

                For Each ac In tr.AudioClips.ToList()
                    If Not clipSet.Contains(ac.Id) Then Continue For
                    Dim newClip As New AudioClip With {
                        .Name = ac.Name,
                        .FilePath = ac.FilePath,
                        .PositionTicks = Math.Max(0L, ac.PositionTicks + delta),
                        .DurationSeconds = ac.DurationSeconds,
                        .TrimStartMs = ac.TrimStartMs,
                        .FadeInMs = ac.FadeInMs,
                        .FadeOutMs = ac.FadeOutMs,
                        .GainDb = ac.GainDb
                    }
                    tr.AudioClips.Add(newClip)
                    newClipIds.Add(newClip.Id)
                Next
            Next

            Dim baseName = System.Text.RegularExpressions.Regex.Replace(src.Name, "\s+\d+$", "").Trim()
            Dim nextName = GetNextAvailablePresetName(project, baseName)
            Return CreateSection(project, nextName, insertAt, src.DurationTicks, src.ColorHex, newRefIds, newClipIds)
        End Function

        ''' <summary>
        ''' Deletes an Arranger section. Optionally removes its explicitly grouped parts/clips
        ''' and ripples later sections &amp; their grouped items left.
        ''' </summary>
        Public Shared Sub DeleteSection(project As UtatteProject,
                                        sectionId As String,
                                        deleteContents As Boolean,
                                        Optional ripple As Boolean = False)
            If project Is Nothing Then Return
            Dim sec = project.ArrangerSections.FirstOrDefault(Function(s) s.Id = sectionId)
            If sec Is Nothing Then Return

            Dim endTick = sec.StartTick + sec.DurationTicks
            Dim dur = sec.DurationTicks

            If deleteContents Then
                Dim refSet As New HashSet(Of String)(sec.GroupedGroupRefIds, StringComparer.Ordinal)
                Dim clipSet As New HashSet(Of String)(sec.GroupedAudioClipIds, StringComparer.Ordinal)
                For Each tr In project.Tracks
                    tr.GroupRefs.RemoveAll(Function(gr) refSet.Contains(gr.Id))
                    tr.AudioClips.RemoveAll(Function(ac) clipSet.Contains(ac.Id))
                Next
            End If

            project.ArrangerSections.Remove(sec)

            If ripple Then
                For Each s In project.ArrangerSections
                    If s.StartTick >= endTick Then
                        If deleteContents Then
                            ShiftSectionGroupedItems(project, s, -dur)
                        Else
                            s.StartTick = Math.Max(0L, s.StartTick - dur)
                        End If
                    End If
                Next
            End If

            SortSections(project)
        End Sub

        ''' <summary>
        ''' Returns ungrouped audio clips overlapping [startTick, startTick+durationTicks)
        ''' so the Add/Edit Section dialog can warn the user clearly.
        ''' </summary>
        Public Shared Function FindOverlappingUngroupedAudioClips(project As UtatteProject,
                                                                  startTick As Long,
                                                                  durationTicks As Long,
                                                                  includedClipIds As IEnumerable(Of String)) As List(Of (TrackName As String, Clip As AudioClip))
            Dim result As New List(Of (TrackName As String, Clip As AudioClip))()
            If project Is Nothing Then Return result
            Dim included As New HashSet(Of String)(If(includedClipIds, Enumerable.Empty(Of String)()), StringComparer.Ordinal)
            Dim ticksPerSec = (Math.Max(20.0, project.Tempo) * project.Resolution) / 60.0
            Dim secEnd = startTick + durationTicks

            For Each tr In project.Tracks
                For Each ac In tr.AudioClips
                    If included.Contains(ac.Id) Then Continue For
                    Dim clipEnd = ac.PositionTicks + CLng(Math.Round(Math.Max(0.1, ac.DurationSeconds) * ticksPerSec))
                    If ac.PositionTicks < secEnd AndAlso clipEnd > startTick Then
                        result.Add((tr.Name, ac))
                    End If
                Next
            Next
            Return result
        End Function
    End Class
End Namespace