Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.Security.Cryptography
Imports System.Text
Imports Utatte.Core.Expressions
Imports Utatte.Core.Interfaces
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Mixing
Imports Utatte.Core.Models
Imports Utatte.Core.Pitch
Imports Utatte.Core.Voicebanks
Imports Utatte.Engines.Classic.Protocol

Namespace Engines
    ''' <summary>
    ''' Classic UTAU rendering engine: runs external resampler.exe (exact 13-arg CLI)
    ''' in a sandboxed, cancellable worker with content-addressed caching, and mixes
    ''' via Utatte's built-in VB.NET wavtool by default (or an external wavtool.exe).
    ''' </summary>
    Public NotInheritable Class ClassicResamplerEngine
        Implements IRenderEngine

        Private ReadOnly _builtInWavtool As IWavtoolMixer

        Public Sub New(Optional builtInWavtool As IWavtoolMixer = Nothing)
            _builtInWavtool = If(builtInWavtool, New BuiltInWavtoolMixer())
        End Sub

        Public ReadOnly Property Id As String = "utatte.engine.classic" Implements IRenderEngine.Id
        Public ReadOnly Property DisplayName As String = "Classic UTAU (Resampler)" Implements IRenderEngine.DisplayName
        Public ReadOnly Property SupportedKind As VoicebankKind = VoicebankKind.ClassicUtau Implements IRenderEngine.SupportedKind

        Public ReadOnly Property Capabilities As EngineCapabilities Implements IRenderEngine.Capabilities
            Get
                Return New EngineCapabilities With {
                    .SupportsClassicFlags = True,
                    .SupportsExternalWavtool = True,
                    .SupportsPitchCurve = True,
                    .SupportsVarianceCurves = False,
                    .SupportsSpeakerMix = False,
                    .SupportsWordTiming = False,
                    .RequiresExternalVocoder = False
                }
            End Get
        End Property

        Public Shared Function BuildResamplerArguments(inFile As String,
                                                       outFile As String,
                                                       noteNum As Integer,
                                                       velocity As Integer,
                                                       flags As String,
                                                       offsetMs As Double,
                                                       lengthMs As Double,
                                                       consonantMs As Double,
                                                       cutoffMs As Double,
                                                       volume As Integer,
                                                       modulation As Integer,
                                                       tempo As Double,
                                                       pitchRle As String) As String
            Dim noteName = PitchBendRleEncoder.NoteNumToName(noteNum)
            Dim safeFlags = If(flags, String.Empty)
            Dim safePitch = If(pitchRle, String.Empty)
            Dim tempoArg = $"!{tempo.ToString("0.##", CultureInfo.InvariantCulture)}"

            Return String.Join(" ", {
                QuoteArg(inFile),
                QuoteArg(outFile),
                noteName,
                velocity.ToString(CultureInfo.InvariantCulture),
                QuoteArg(safeFlags),
                offsetMs.ToString("0.###", CultureInfo.InvariantCulture),
                lengthMs.ToString("0.###", CultureInfo.InvariantCulture),
                consonantMs.ToString("0.###", CultureInfo.InvariantCulture),
                cutoffMs.ToString("0.###", CultureInfo.InvariantCulture),
                volume.ToString(CultureInfo.InvariantCulture),
                modulation.ToString(CultureInfo.InvariantCulture),
                tempoArg,
                QuoteArg(safePitch)
            })
        End Function

        Public Shared Function BuildExternalWavtoolArguments(outFile As String,
                                                             inFile As String,
                                                             offsetMs As Double,
                                                             lengthMs As Double,
                                                             envelope As UtauEnvelope,
                                                             overlapMs As Double) As String
            Return String.Join(" ", {
                QuoteArg(outFile),
                QuoteArg(inFile),
                offsetMs.ToString("0.###", CultureInfo.InvariantCulture),
                lengthMs.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.P1.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.P2.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.P3.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.V1.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.V2.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.V3.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.V4.ToString("0.###", CultureInfo.InvariantCulture),
                overlapMs.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.P4.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.P5.ToString("0.###", CultureInfo.InvariantCulture),
                envelope.V5.ToString("0.###", CultureInfo.InvariantCulture)
            })
        End Function

        Public Async Function RenderAsync(request As RenderRequest,
                                          cancellationToken As Threading.CancellationToken,
                                          Optional progress As IProgress(Of Double) = Nothing) As Task(Of RenderResult) Implements IRenderEngine.RenderAsync
            Dim sw = Stopwatch.StartNew()
            Dim result As New RenderResult()
            Dim vb = TryCast(request.Voicebank, VoicebankInfo)
            If vb Is Nothing Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {
                    .Severity = DiagnosticSeverity.Error,
                    .Message = "Classic engine requires a loaded Classic UTAU voicebank."
                })
                Return result
            End If

            If String.IsNullOrWhiteSpace(request.ResamplerPath) OrElse Not File.Exists(request.ResamplerPath) Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {
                    .Severity = DiagnosticSeverity.Error,
                    .Message = "No resampler executable configured. Select a resampler (e.g., moresampler.exe or resampler.exe) in Settings."
                })
                Return result
            End If

            Dim cacheDir = If(String.IsNullOrWhiteSpace(request.CacheDirectory),
                              Path.Combine(Path.GetTempPath(), "Utatte", "cache"),
                              request.CacheDirectory)
            Directory.CreateDirectory(cacheDir)

            Dim slices As New List(Of WavSliceSpec)()
            ' Smart slur compilation: merges "-" / "ー" continuation notes into smooth Mode2 pitch glides
            Dim sortedNotes = LyricLaneService.ExpandSlursForClassicRender(request.Notes, request.ProjectTempo)
            Dim ticksPerMs = (request.ProjectTempo * 480.0) / 60000.0

            ' Resolve phonemized aliases (respecting FrozenAlias inside each phonemizer)
            Dim resolvedAliases As New Dictionary(Of Integer, String)()
            If request.Phonemizer IsNot Nothing Then
                Dim events = request.Phonemizer.Process(sortedNotes, vb)
                For Each ev In events
                    resolvedAliases(ev.NoteIndex) = ev.AliasName
                Next
            End If

            ' ── Pass 1: Pre-resolve oto, effective preutterance, overlap, and velocity scaling ──
            ' Classic UTAU / OpenUtau requires knowing Note N+1's preutterance & overlap
            ' so Note N terminates cleanly inside the crossfade window instead of bleeding
            ' 150-220ms past the next note's onset (the #1 cause of jagged VCV audio).
            Dim resolvedList As New List(Of (Note As UtatteNote, AliasKey As String, Oto As OtoEntry, StartMs As Double, DurMs As Double, Vel As Integer, PreutterMs As Double, OverlapMs As Double, StpMs As Double))()

            For i = 0 To sortedNotes.Count - 1
                cancellationToken.ThrowIfCancellationRequested()
                Dim note = sortedNotes(i)
                If note.IsRest Then Continue For

                Dim aliasKey As String = Nothing
                If Not String.IsNullOrEmpty(note.FrozenAlias) Then
                    aliasKey = note.FrozenAlias
                ElseIf Not resolvedAliases.TryGetValue(i, aliasKey) OrElse String.IsNullOrEmpty(aliasKey) Then
                    aliasKey = note.Lyric
                End If

                Dim oto = vb.ResolveOto(aliasKey, note.NoteNum)
                If oto Is Nothing OrElse Not File.Exists(oto.FullWavPath) Then
                    result.Diagnostics.Add(New VoicebankDiagnostic With {
                        .Severity = DiagnosticSeverity.Warning,
                        .Message = $"Missing alias '{aliasKey}' at note {i + 1}."
                    })
                    Continue For
                End If

                Dim effectiveVel = note.Velocity
                If request.SourceGroup IsNot Nothing AndAlso request.SourceGroup.Curves.ContainsKey("vel") Then
                    effectiveVel = Math.Clamp(CInt(Math.Round(ExpressionCurveService.Sample(request.SourceGroup, "vel", note.Position))), 0, 200)
                End If

                Dim velFactor = Math.Pow(2.0, (100.0 - effectiveVel) / 100.0)
                Dim startMs = note.Position / ticksPerMs
                Dim durMs = Math.Max(20.0, note.Duration / ticksPerMs)
                Dim preutterMs = Math.Max(0.0, If(note.PreUtterance.HasValue, note.PreUtterance.Value, oto.PreutteranceMs) * velFactor)
                Dim overlapMs = Math.Max(0.0, If(note.VoiceOverlap.HasValue, note.VoiceOverlap.Value, oto.OverlapMs) * velFactor)
                Dim stpMs = Math.Max(0.0, note.StartPoint)

                resolvedList.Add((note, aliasKey, oto, startMs, durMs, effectiveVel, preutterMs, overlapMs, stpMs))
            Next

            ' ── Pass 2: Apply classic UTAU overlap/preutter shortening & lead-in STP clamp ──
            Dim timing(Math.Max(0, resolvedList.Count - 1)) As (Pre As Double, Ovr As Double, Stp As Double, SliceStartMs As Double, SliceDurMs As Double, Env As String)
            For i = 0 To resolvedList.Count - 1
                Dim cur = resolvedList(i)
                Dim pre = cur.PreutterMs
                Dim ovr = cur.OverlapMs
                Dim stp = cur.StpMs

                ' Check gap from previous note (shortening rule prevents eating into prev note).
                ' CRITICAL (per OpenUtau ResamplerItem.cs): when preutterance is shortened from origPre -> pre,
                ' STP MUST advance by (origPre - pre) so the consonant & vowel onset stay locked to cur.StartMs
                ' instead of sliding late into the next note and mushing words together!
                Dim origPre = pre
                If i > 0 Then
                    Dim prev = resolvedList(i - 1)
                    Dim prevEndMs = prev.StartMs + prev.DurMs
                    Dim gapMs = cur.StartMs - prevEndMs
                    Dim isTouching = (gapMs <= 5.0)
                    If isTouching Then
                        Dim maxReach = Math.Max(10.0, prev.DurMs * 0.5)
                        If pre - ovr > maxReach Then
                            Dim ratio = maxReach / Math.Max(1.0, pre - ovr)
                            pre *= ratio
                            ovr *= ratio
                        End If
                        If origPre > pre Then
                            stp += (origPre - pre)
                        End If
                    End If
                End If

                ' Trim lead-in with STP instead of pushing note 1's vowel off beat 1
                Dim rawStart = cur.StartMs - pre
                If rawStart < 0.0 Then
                    stp += -rawStart
                    rawStart = 0.0
                End If

                timing(i) = (pre, ovr, stp, rawStart, cur.DurMs + pre, cur.Note.Envelope)
            Next

            ' Pass 2b: Trim Note N's tail right at Note N+1's crossfade end & apply smooth VCV envelope
            For i = 0 To resolvedList.Count - 1
                Dim cur = resolvedList(i)
                Dim t = timing(i)
                Dim fadeInMs = 5.0
                Dim fadeOutMs = 35.0

                ' Fade-in matches our own overlap when touching the previous note
                If i > 0 Then
                    Dim prev = resolvedList(i - 1)
                    Dim gapMs = cur.StartMs - (prev.StartMs + prev.DurMs)
                    If gapMs <= 5.0 AndAlso t.Ovr > 1.0 Then
                        fadeInMs = t.Ovr
                    End If
                End If

                ' Slice end stops cleanly at next note's (start - nextPre + nextOvr)
                If i + 1 < resolvedList.Count Then
                    Dim nxt = resolvedList(i + 1)
                    Dim nt = timing(i + 1)
                    Dim gapMs = nxt.StartMs - (cur.StartMs + cur.DurMs)
                    If gapMs <= 5.0 Then
                        Dim desiredEndMs = nxt.StartMs - nt.Pre + nt.Ovr
                        Dim newSliceDur = Math.Max(20.0, desiredEndMs - t.SliceStartMs)
                        t.SliceDurMs = newSliceDur
                        fadeOutMs = Math.Max(5.0, nt.Ovr)
                    End If
                End If

                ' Keep classic user envelope if explicitly customized; otherwise apply smooth VCV/CVVC crossfade
                Dim rawEnv = If(cur.Note.Envelope, String.Empty).Trim()
                Dim envTokens = rawEnv.Split(","c)
                Dim isExtendedAllHundredEnv = (envTokens.Length >= 11 AndAlso rawEnv.Contains(",100.0,100.0,100.0,100.0,"))
                Dim isDefaultEnv = String.IsNullOrWhiteSpace(rawEnv) OrElse rawEnv = "0,5,35,0,100,100,0,%,0" OrElse isExtendedAllHundredEnv
                If isDefaultEnv Then
                    Dim safeIn = Math.Clamp(fadeInMs, 2.0, t.SliceDurMs * 0.45)
                    Dim safeOut = Math.Clamp(fadeOutMs, 2.0, t.SliceDurMs * 0.45)
                    t.Env = $"0,{safeIn.ToString("0.#", CultureInfo.InvariantCulture)},{safeOut.ToString("0.#", CultureInfo.InvariantCulture)},0,100,100,0,%,0"
                End If

                timing(i) = t
            Next

            ' ── Pass 3: Resample & queue slices ──
            Dim totalRender = Math.Max(1, resolvedList.Count)
            For i = 0 To resolvedList.Count - 1
                cancellationToken.ThrowIfCancellationRequested()
                progress?.Report(i / CDbl(totalRender))
                Dim item = resolvedList(i)
                Dim t = timing(i)
                Dim note = item.Note
                Dim oto = item.Oto

                ' Classic UTAU pads resampler render length up to a 50ms multiple for clean tails
                Dim renderLenMs = Math.Max(50.0, Math.Ceiling((t.SliceDurMs + t.Stp + 25.0) / 50.0) * 50.0)

                ' Apply continuous expression curves (DYN, GEN->g, BRE->B, LPF->H, VOL)
                Dim effectiveFlags = ExpressionCurveService.ApplyCurvesToFlags(note.Flags, request.SourceGroup, note.Position)
                Dim effectiveVol = note.Intensity
                If request.SourceGroup IsNot Nothing Then
                    If request.SourceGroup.Curves.ContainsKey("dyn") Then
                        Dim dynOffset = ExpressionCurveService.Sample(request.SourceGroup, "dyn", note.Position)
                        effectiveVol = Math.Clamp(CInt(Math.Round(effectiveVol + dynOffset)), 0, 200)
                    End If
                    If request.SourceGroup.Curves.ContainsKey("vol") Then
                        effectiveVol = Math.Clamp(CInt(Math.Round(ExpressionCurveService.Sample(request.SourceGroup, "vol", note.Position))), 0, 200)
                    End If
                End If

                ' Compile Mode1/Mode2/VBR pitch curve aligned to note onset (t=0 at note.Position, honoring UST snapFirst)
                Dim prevNoteObj = If(i > 0, resolvedList(i - 1).Note, Nothing)
                Dim sliceStartOffsetMs = t.SliceStartMs - item.StartMs
                Dim pitchCents = PitchCurveCompiler.SampleNoteCents(note, renderLenMs, request.PitchMode, 5.0, sliceStartOffsetMs, item.DurMs, prevNoteObj)
                Dim pitchRle = PitchBendRleEncoder.Encode(pitchCents)

                Dim args = BuildResamplerArguments(
                    oto.FullWavPath,
                    "__OUT__",
                    note.NoteNum,
                    item.Vel,
                    effectiveFlags,
                    oto.OffsetMs,
                    renderLenMs,
                    oto.ConsonantMs,
                    oto.CutoffMs,
                    effectiveVol,
                    note.Modulation,
                    request.ProjectTempo,
                    pitchRle)

                Dim cacheKey = ComputeHash($"{request.ResamplerPath}|{args}")
                Dim cachedWav = Path.Combine(cacheDir, $"{cacheKey}.wav")

                If Not File.Exists(cachedWav) Then
                    Dim finalArgs = args.Replace("__OUT__", cachedWav)
                    Dim ok = Await RunExternalProcessAsync(request.ResamplerPath, finalArgs, cancellationToken).ConfigureAwait(False)
                    If Not ok OrElse Not File.Exists(cachedWav) Then
                        result.Diagnostics.Add(New VoicebankDiagnostic With {
                            .Severity = DiagnosticSeverity.Warning,
                            .SourceFile = oto.FullWavPath,
                            .Message = $"Resampler failed on note {i + 1} ('{item.AliasKey}'); skipped safely."
                        })
                        Continue For
                    End If
                End If

                slices.Add(New WavSliceSpec With {
                    .SourceWavPath = cachedWav,
                    .StartTimeMs = t.SliceStartMs,
                    .DurationMs = t.SliceDurMs,
                    .OffsetMs = 0.0,
                    .StpMs = t.Stp,
                    .PreutteranceMs = t.Pre,
                    .OverlapMs = t.Ovr,
                    .Intensity = 100.0, ' resampler already applies volume argument #10
                    .Envelope = t.Env
                })
            Next

            Dim mixResult As RenderResult
            If Not request.UseBuiltInWavtool AndAlso
               Not String.IsNullOrWhiteSpace(request.ExternalWavtoolPath) AndAlso
               File.Exists(request.ExternalWavtoolPath) Then
                mixResult = Await RunExternalWavtoolAsync(request.ExternalWavtoolPath, slices, request.OutputPath, cancellationToken).ConfigureAwait(False)
            Else
                mixResult = _builtInWavtool.MixSlices(slices, 44100, request.OutputPath)
            End If

            result.Diagnostics.AddRange(mixResult.Diagnostics)
            result.Succeeded = mixResult.Succeeded
            result.OutputWavPath = mixResult.OutputWavPath
            sw.Stop()
            result.ElapsedMs = sw.ElapsedMilliseconds
            progress?.Report(1.0)
            Return result
        End Function

        Private Shared Async Function RunExternalWavtoolAsync(wavtoolPath As String,
                                                              slices As IReadOnlyList(Of WavSliceSpec),
                                                              outputWavPath As String,
                                                              ct As Threading.CancellationToken) As Task(Of RenderResult)
            Dim result As New RenderResult()
            If File.Exists(outputWavPath) Then File.Delete(outputWavPath)
            Dim dir = Path.GetDirectoryName(outputWavPath)
            If Not String.IsNullOrEmpty(dir) AndAlso Not Directory.Exists(dir) Then Directory.CreateDirectory(dir)

            For i = 0 To slices.Count - 1
                ct.ThrowIfCancellationRequested()
                Dim s = slices(i)
                Dim env = UtauEnvelope.Parse(s.Envelope)
                Dim args = BuildExternalWavtoolArguments(outputWavPath, s.SourceWavPath, s.OffsetMs + s.StpMs, s.DurationMs, env, s.OverlapMs)
                Dim ok = Await RunExternalProcessAsync(wavtoolPath, args, ct).ConfigureAwait(False)
                If Not ok Then
                    result.Diagnostics.Add(New VoicebankDiagnostic With {
                        .Severity = DiagnosticSeverity.Warning,
                        .SourceFile = s.SourceWavPath,
                        .Message = $"External wavtool failed on slice {i + 1}."
                    })
                End If
            Next

            result.Succeeded = File.Exists(outputWavPath)
            result.OutputWavPath = outputWavPath
            Return result
        End Function

        Private Shared Async Function RunExternalProcessAsync(exePath As String,
                                                              arguments As String,
                                                              ct As Threading.CancellationToken) As Task(Of Boolean)
            Try
                Dim psi As New ProcessStartInfo(exePath, arguments) With {
                    .UseShellExecute = False,
                    .CreateNoWindow = True,
                    .RedirectStandardError = True,
                    .RedirectStandardOutput = True
                }
                Using proc = Process.Start(psi)
                    If proc Is Nothing Then Return False
                    Await proc.WaitForExitAsync(ct).ConfigureAwait(False)
                    Return proc.ExitCode = 0
                End Using
            Catch ex As OperationCanceledException
                Throw
            Catch
                Return False
            End Try
        End Function

        Private Shared Function ComputeHash(input As String) As String
            Dim bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input))
            Return Convert.ToHexString(bytes).Substring(0, 20).ToLowerInvariant()
        End Function

        Private Shared Function QuoteArg(value As String) As String
            If value Is Nothing Then Return """"""
            Return $"""{value.Replace("""", "\""" )}"""
        End Function
    End Class
End Namespace
