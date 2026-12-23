Imports System.IO
Imports System.Security.Cryptography
Imports System.Text
Imports Utatte.Core.Models

Namespace Mixing
    ''' <summary>
    ''' Two-tier dirty-checking render cache:
    '''   1. Per-track vocal synthesis fingerprint (notes, lyrics, pitch, vibrato, expressions,
    '''      singer, phonemizer, ENG overrides, part timing/transpose, tempo).
    '''   2. Separate mix-settings fingerprint (volumes, pans, mutes, solos, bus volumes,
    '''      audio clips/trims/fades/gains, FX slots &amp; parameters).
    ''' Unchanged projects replay immediately with zero re-rendering; tweaking mixer faders or FX
    ''' only re-mixes cached vocal stems without re-running resamplers.
    ''' </summary>
    Public NotInheritable Class RenderCacheState
        Private ReadOnly _partHashes As New Dictionary(Of String, String)(StringComparer.Ordinal)
        Private ReadOnly _partStemPaths As New Dictionary(Of String, String)(StringComparer.Ordinal)
        Private _lastMixHash As String = String.Empty
        Private _lastMasterWavPath As String = String.Empty

        Public ReadOnly Property LastMasterWavPath As String
            Get
                Return _lastMasterWavPath
            End Get
        End Property

        Public ReadOnly Property HasValidMaster As Boolean
            Get
                Return Not String.IsNullOrEmpty(_lastMasterWavPath) AndAlso File.Exists(_lastMasterWavPath)
            End Get
        End Property

        Public Sub Clear()
            _partHashes.Clear()
            _partStemPaths.Clear()
            _lastMixHash = String.Empty
            _lastMasterWavPath = String.Empty
        End Sub

        ''' <summary>
        ''' Checks whether a specific vocal part needs vocal re-synthesis.
        ''' Intentionally ignores gRef.Position so shifting parts left/right or reordering
        ''' Arranger sections NEVER re-renders vocals — only re-mixes cached part stems!
        ''' </summary>
        Public Function NeedsPartSynth(track As UtatteTrack, gRef As NoteGroupRef, grp As NoteGroup, project As UtatteProject) As Boolean
            If track Is Nothing OrElse gRef Is Nothing OrElse grp Is Nothing OrElse project Is Nothing Then Return False
            Dim key = $"{track.Id}|{gRef.Id}"
            Dim currentHash = ComputePartSynthHash(track, gRef, grp, project)
            Dim prevHash As String = Nothing
            Dim stemPath As String = Nothing
            If _partHashes.TryGetValue(key, prevHash) AndAlso
               _partStemPaths.TryGetValue(key, stemPath) AndAlso
               String.Equals(prevHash, currentHash, StringComparison.Ordinal) AndAlso
               Not String.IsNullOrEmpty(stemPath) AndAlso
               File.Exists(stemPath) Then
                Return False
            End If
            Return True
        End Function

        Public Function GetCachedPartStemPath(trackId As String, gRefId As String) As String
            Dim path As String = Nothing
            If _partStemPaths.TryGetValue($"{trackId}|{gRefId}", path) AndAlso File.Exists(path) Then
                Return path
            End If
            Return Nothing
        End Function

        Public Sub RecordPartRendered(track As UtatteTrack, gRef As NoteGroupRef, grp As NoteGroup, project As UtatteProject, stemWavPath As String)
            If track Is Nothing OrElse gRef Is Nothing OrElse grp Is Nothing OrElse project Is Nothing Then Return
            Dim key = $"{track.Id}|{gRef.Id}"
            _partHashes(key) = ComputePartSynthHash(track, gRef, grp, project)
            If String.IsNullOrEmpty(stemWavPath) Then
                _partStemPaths.Remove(key)
            Else
                _partStemPaths(key) = stemWavPath
            End If
        End Sub

        ' Convenience wrappers kept for track-level callers
        Public Function NeedsTrackSynth(track As UtatteTrack, project As UtatteProject) As Boolean
            If track Is Nothing OrElse project Is Nothing Then Return False
            For Each gr In track.GroupRefs
                Dim grp = project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                If grp IsNot Nothing AndAlso NeedsPartSynth(track, gr, grp, project) Then Return True
            Next
            Return False
        End Function

        Public Sub RecordTrackRendered(track As UtatteTrack, project As UtatteProject, stemWavPath As String)
            If track Is Nothing OrElse project Is Nothing Then Return
            For Each gr In track.GroupRefs
                Dim grp = project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                If grp IsNot Nothing Then RecordPartRendered(track, gr, grp, project, stemWavPath)
            Next
        End Sub

        Public Function NeedsMasterMix(project As UtatteProject) As Boolean
            If project Is Nothing Then Return True
            If Not HasValidMaster Then Return True
            Dim curMixHash = ComputeMixHash(project)
            Return Not String.Equals(_lastMixHash, curMixHash, StringComparison.Ordinal)
        End Function

        Public Sub RecordMasterMixed(project As UtatteProject, masterWavPath As String)
            If project Is Nothing Then Return
            _lastMixHash = ComputeMixHash(project)
            _lastMasterWavPath = If(masterWavPath, String.Empty)
        End Sub

        Public Sub PruneDeletedTracks(project As UtatteProject)
            If project Is Nothing Then
                Clear()
                Return
            End If
            Dim validKeys As New HashSet(Of String)(StringComparer.Ordinal)
            For Each tr In project.Tracks
                For Each gr In tr.GroupRefs
                    validKeys.Add($"{tr.Id}|{gr.Id}")
                Next
            Next
            For Each key In _partHashes.Keys.Where(Function(k) Not validKeys.Contains(k)).ToList()
                _partHashes.Remove(key)
                _partStemPaths.Remove(key)
            Next
        End Sub

        Public Shared Function ComputePartSynthHash(track As UtatteTrack, gRef As NoteGroupRef, grp As NoteGroup, project As UtatteProject) As String
            Dim sb As New StringBuilder(512)
            sb.Append("T|").Append(project.Tempo.ToString("R"))
            sb.Append("|R").Append(project.Resolution)
            sb.Append("|B").Append(If(project.UseBuiltInWavtool, 1, 0))
            sb.Append("|W").Append(If(project.UseWorldlineR, 1, 0))
            sb.Append("|DR").Append(project.DefaultResamplerPath)
            sb.Append("|EW").Append(project.ExternalWavtoolPath)
            sb.Append("|GF").Append(project.GlobalFlags)
            sb.Append("|VB").Append(track.VoicebankId)
            sb.Append("|PH").Append(track.PhonemizerId)
            sb.Append("|FZ").Append(If(track.FreezePhonemes, 1, 0))
            ' NOTE: gRef.Position is intentionally EXCLUDED so shifting parts left/right never triggers vocal re-synthesis!
            sb.Append("|TRN").Append(gRef.Transpose)
            sb.Append("|PM").Append(CInt(grp.PitchMode))
            sb.Append("|GVB").Append(grp.VoicebankOverrideId)
            sb.Append("|GPH").Append(grp.PhonemizerOverrideId)
            sb.Append("|GCL").Append(grp.VoiceColorOverride)
            For Each n In grp.Notes.OrderBy(Function(x) x.Position).ThenBy(Function(x) x.Id)
                sb.Append("|N:").Append(n.Position).Append(",").Append(n.Duration).Append(",").Append(n.NoteNum)
                sb.Append(",").Append(n.Lyric).Append(",").Append(n.Intensity).Append(",").Append(n.Modulation).Append(",").Append(n.Velocity)
                sb.Append(",").Append(If(n.PreUtterance.HasValue, n.PreUtterance.Value.ToString("R"), ""))
                sb.Append(",").Append(If(n.VoiceOverlap.HasValue, n.VoiceOverlap.Value.ToString("R"), ""))
                sb.Append(",").Append(n.StartPoint.ToString("R"))
                sb.Append(",").Append(n.Flags).Append(",").Append(n.Envelope)
                sb.Append(",").Append(n.PBS).Append(",").Append(n.PBW).Append(",").Append(n.PBY).Append(",").Append(n.PBM).Append(",").Append(n.VBR)
                sb.Append(",").Append(n.Pitches).Append(",").Append(n.PBType).Append(",").Append(n.PBStart.ToString("R"))
                sb.Append(",").Append(n.VoiceColor).Append(",").Append(n.ResamplerOverride).Append(",").Append(n.FrozenAlias)
                If n.Expressions.Count > 0 Then
                    For Each kv In n.Expressions.OrderBy(Function(p) p.Key, StringComparer.OrdinalIgnoreCase)
                        sb.Append(";").Append(kv.Key).Append("=").Append(kv.Value.ToString("R"))
                    Next
                End If
            Next
            For Each ckv In grp.Curves.OrderBy(Function(p) p.Key, StringComparer.OrdinalIgnoreCase)
                sb.Append("|C:").Append(ckv.Key)
                For Each pt In ckv.Value.Points
                    sb.Append(",").Append(pt.Tick).Append(":").Append(pt.Value.ToString("R"))
                Next
            Next
            Return Sha256Hex(sb.ToString())
        End Function

        Public Shared Function ComputeTrackSynthHash(track As UtatteTrack, project As UtatteProject) As String
            Dim sb As New StringBuilder(512)
            For Each gr In track.GroupRefs.OrderBy(Function(r) r.Id)
                Dim grp = project.NoteGroups.FirstOrDefault(Function(g) g.Id = gr.GroupId)
                If grp IsNot Nothing Then sb.Append(ComputePartSynthHash(track, gr, grp, project)).Append("|")
            Next
            Return Sha256Hex(sb.ToString())
        End Function

        Public Shared Function ComputeMixHash(project As UtatteProject) As String
            Dim sb As New StringBuilder(1024)
            sb.Append("M|").Append(project.Tempo.ToString("R"))
            sb.Append("|GV").Append(project.GlobalVolume.ToString("R"))
            sb.Append("|VV").Append(project.VocalVolume.ToString("R"))
            sb.Append("|AV").Append(project.AudioVolume.ToString("R"))

            For Each tr In project.Tracks
                sb.Append("|TR:").Append(tr.Id)
                sb.Append(",").Append(tr.VolumeDb.ToString("R"))
                sb.Append(",").Append(tr.Pan.ToString("R"))
                sb.Append(",").Append(If(tr.IsMuted, 1, 0))
                sb.Append(",").Append(If(tr.IsSolo, 1, 0))
                sb.Append(",").Append(tr.FxSlotIndex)
                ' Include synth hash so if a track's notes changed we always re-mix too
                sb.Append(",").Append(ComputeTrackSynthHash(tr, project))
                For Each gr In tr.GroupRefs.OrderBy(Function(r) r.Id)
                    sb.Append("|GP:").Append(gr.Id).Append("=").Append(gr.Position)
                Next
                For Each ac In tr.AudioClips.OrderBy(Function(c) c.PositionTicks).ThenBy(Function(c) c.Id)
                    sb.Append("|AC:").Append(ac.FilePath).Append(",").Append(ac.PositionTicks)
                    sb.Append(",").Append(ac.DurationSeconds.ToString("R")).Append(",").Append(ac.TrimStartMs.ToString("R"))
                    sb.Append(",").Append(ac.FadeInMs.ToString("R")).Append(",").Append(ac.FadeOutMs.ToString("R"))
                    sb.Append(",").Append(CInt(ac.FadeInCurve)).Append(",").Append(ac.FadeInTension.ToString("R"))
                    sb.Append(",").Append(CInt(ac.FadeOutCurve)).Append(",").Append(ac.FadeOutTension.ToString("R"))
                    sb.Append(",").Append(ac.GainDb.ToString("R")).Append(",").Append(ac.Pan.ToString("R"))
                    sb.Append(",").Append(If(ac.Reverse, 1, 0)).Append(",").Append(If(ac.InvertPhase, 1, 0))
                    If ac.Ducking IsNot Nothing AndAlso ac.Ducking.Enabled Then
                        sb.Append("|DK:1,").Append(CInt(ac.Ducking.SourceMode)).Append(",").Append(ac.Ducking.SourceTrackId)
                        sb.Append(",").Append(ac.Ducking.ThresholdDb.ToString("R")).Append(",").Append(ac.Ducking.DepthDb.ToString("R"))
                        sb.Append(",").Append(ac.Ducking.Ratio.ToString("R")).Append(",").Append(ac.Ducking.AttackMs.ToString("R"))
                        sb.Append(",").Append(ac.Ducking.HoldMs.ToString("R")).Append(",").Append(ac.Ducking.ReleaseMs.ToString("R"))
                        sb.Append(",").Append(ac.Ducking.LookaheadMs.ToString("R")).Append(",").Append(ac.Ducking.HighPassHz.ToString("R"))
                    End If
                    If ac.VolumeCurve IsNot Nothing AndAlso ac.VolumeCurve.Count > 0 Then
                        sb.Append("|VC:")
                        For Each vp In ac.VolumeCurve
                            sb.Append(vp.Tick).Append("=").Append(vp.Value.ToString("R")).Append(";")
                        Next
                    End If
                    If ac.PanCurve IsNot Nothing AndAlso ac.PanCurve.Count > 0 Then
                        sb.Append("|PC:")
                        For Each pp In ac.PanCurve
                            sb.Append(pp.Tick).Append("=").Append(pp.Value.ToString("R")).Append(";")
                        Next
                    End If
                Next
            Next

            For Each fx In project.FxSlots.OrderBy(Function(s) s.SlotIndex)
                sb.Append("|FX:").Append(fx.SlotIndex).Append(",").Append(fx.PluginTypeId)
                sb.Append(",").Append(If(fx.IsMaster, 1, 0)).Append(",").Append(If(fx.IsBypassed, 1, 0))
                sb.Append(",").Append(If(fx.DryMix, 1, 0)).Append(",").Append(fx.WetRatio.ToString("R"))
                sb.Append(",").Append(CInt(fx.MixMode)).Append(",").Append(fx.GainMultiplier.ToString("R"))
                sb.Append(",").Append(fx.OutputToSlotIndex).Append(",").Append(If(fx.AutoSuspend, 1, 0))
                For Each kv In fx.Parameters.OrderBy(Function(p) p.Key, StringComparer.OrdinalIgnoreCase)
                    sb.Append(";").Append(kv.Key).Append("=").Append(kv.Value.ToString("R"))
                Next
            Next

            Return Sha256Hex(sb.ToString())
        End Function

        Private Shared Function Sha256Hex(input As String) As String
            Dim bytes = Encoding.UTF8.GetBytes(input)
            Dim hash = SHA256.HashData(bytes)
            Return Convert.ToHexString(hash)
        End Function
    End Class
End Namespace