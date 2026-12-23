Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Text.RegularExpressions
Imports Utatte.Core.Expressions
Imports Utatte.Core.Interfaces
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Models
Imports Utatte.Core.Pitch
Imports Utatte.Core.Voicebanks

Namespace Engines
    ''' <summary>
    ''' Built-in WORLDLINE-R continuous singing synthesis engine (OpenUtau-compatible
    ''' worldline.dll C API via dynamic NativeLibrary P/Invoke — zero extra dependencies,
    ''' no subprocess spawning, smooth spectral-domain VCV/CVVC crossfading).
    ''' </summary>
    Public NotInheritable Class WorldlineEngine
        Implements IRenderEngine

        Public Const BuiltInId As String = "utatte.engine.worldline-r"
        Public Const BuiltInDisplayName As String = "WORLDLINE-R (Built-In)"
        Private Const TargetSampleRate As Integer = 44100
        Private Const HopSize As Integer = 441 ' 10 ms frame period
        Private Const FftSize As Integer = 2048
        Private Const ResamplerVoicedF0 As Double = 40.0

        Private Shared ReadOnly NativeLock As New Object()
        Private Shared _loadedPath As String = String.Empty
        Private Shared _libHandle As IntPtr = IntPtr.Zero
        Private Shared _initConfig As InitAnalysisConfigDelegate
        Private Shared _f0FrameCount As F0FrameCountDelegate
        Private Shared _f0 As F0Delegate
        Private Shared _worldAnalysisF0In As WorldAnalysisF0InDelegate
        Private Shared _worldSynthSampleCount As WorldSynthesisSampleCountDelegate
        Private Shared _worldSynthesis As WorldSynthesisDelegate

        Public Property CustomDllPath As String = String.Empty

        Public ReadOnly Property Id As String = BuiltInId Implements IRenderEngine.Id
        Public ReadOnly Property DisplayName As String = BuiltInDisplayName Implements IRenderEngine.DisplayName
        Public ReadOnly Property SupportedKind As VoicebankKind = VoicebankKind.ClassicUtau Implements IRenderEngine.SupportedKind

        Public ReadOnly Property Capabilities As EngineCapabilities Implements IRenderEngine.Capabilities
            Get
                Return New EngineCapabilities With {
                    .SupportsClassicFlags = True,
                    .SupportsExternalWavtool = False,
                    .SupportsPitchCurve = True,
                    .SupportsVarianceCurves = True,
                    .SupportsSpeakerMix = False,
                    .SupportsWordTiming = False,
                    .RequiresExternalVocoder = False
                }
            End Get
        End Property

        <StructLayout(LayoutKind.Sequential)>
        Public Structure AnalysisConfig
            Public fs As Integer
            Public hop_size As Integer
            Public fft_size As Integer
            Public f0_floor As Single
            Public frame_ms As Double
        End Structure

        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Sub InitAnalysisConfigDelegate(ByRef config As AnalysisConfig, fs As Integer, hopSize As Integer, fftSize As Integer)

        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Function F0FrameCountDelegate(length As Integer, fs As Integer, framePeriod As Double, method As Integer) As Integer

        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Function F0Delegate(samples As Single(), length As Integer, fs As Integer, framePeriod As Double, method As Integer, f0Out As Double()) As Integer

        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Sub WorldAnalysisF0InDelegate(ByRef config As AnalysisConfig, samples As Single(), numSamples As Integer, f0In As Double(), numFrames As Integer, spEnvOut As Double(), apOut As Double())

        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Function WorldSynthesisSampleCountDelegate(f0Length As Integer, framePeriod As Double, fs As Integer) As Integer

        <UnmanagedFunctionPointer(CallingConvention.Cdecl)>
        Private Delegate Function WorldSynthesisDelegate(f0 As Double(),
                                                         f0Length As Integer,
                                                         mgcOrSp As Double(),
                                                         <MarshalAs(UnmanagedType.I1)> isMgc As Boolean,
                                                         mgcSize As Integer,
                                                         bapOrAp As Double(),
                                                         <MarshalAs(UnmanagedType.I1)> isBap As Boolean,
                                                         fftSize As Integer,
                                                         framePeriod As Double,
                                                         fs As Integer,
                                                         yOut As Double(),
                                                         gender As Double(),
                                                         tension As Double(),
                                                         breathiness As Double(),
                                                         voicing As Double()) As Integer

        ''' <summary>
        ''' Searches standard locations for worldline.dll (app folder, managed Utatte library,
        ''' explicit user path, or an existing OpenUtau installation).
        ''' </summary>
        Public Shared Function FindWorldlineDll(Optional explicitPath As String = Nothing,
                                                Optional libraryResamplersDir As String = Nothing) As String
            Dim candidates As New List(Of String)()
            If Not String.IsNullOrWhiteSpace(explicitPath) Then candidates.Add(explicitPath)
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "worldline.dll"))
            If Not String.IsNullOrWhiteSpace(libraryResamplersDir) Then
                candidates.Add(Path.Combine(libraryResamplersDir, "worldline.dll"))
            End If
            Dim localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            candidates.Add(Path.Combine(localApp, "Utatte", "Library", "Resamplers", "worldline.dll"))
            candidates.Add(Path.Combine(localApp, "Programs", "OpenUtau", "worldline.dll"))
            candidates.Add("C:\sapps\OpenUtau\worldline.dll")
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenUtau", "worldline.dll"))

            For Each pathCandidate In candidates
                If Not String.IsNullOrWhiteSpace(pathCandidate) AndAlso File.Exists(pathCandidate) Then
                    Return Path.GetFullPath(pathCandidate)
                End If
            Next
            Return String.Empty
        End Function

        Public Shared Function IsAvailable(Optional explicitPath As String = Nothing,
                                           Optional libraryResamplersDir As String = Nothing) As Boolean
            Return Not String.IsNullOrEmpty(FindWorldlineDll(explicitPath, libraryResamplersDir))
        End Function

        Private Shared Function EnsureLoaded(dllPath As String, ByRef errMessage As String) As Boolean
            SyncLock NativeLock
                If _libHandle <> IntPtr.Zero AndAlso String.Equals(_loadedPath, dllPath, StringComparison.OrdinalIgnoreCase) Then
                    Return True
                End If
                Try
                    Dim handle = NativeLibrary.Load(dllPath)
                    _initConfig = Marshal.GetDelegateForFunctionPointer(Of InitAnalysisConfigDelegate)(NativeLibrary.GetExport(handle, "InitAnalysisConfig"))
                    _f0FrameCount = Marshal.GetDelegateForFunctionPointer(Of F0FrameCountDelegate)(NativeLibrary.GetExport(handle, "F0FrameCount"))
                    _f0 = Marshal.GetDelegateForFunctionPointer(Of F0Delegate)(NativeLibrary.GetExport(handle, "F0"))
                    _worldAnalysisF0In = Marshal.GetDelegateForFunctionPointer(Of WorldAnalysisF0InDelegate)(NativeLibrary.GetExport(handle, "WorldAnalysisF0In"))
                    _worldSynthSampleCount = Marshal.GetDelegateForFunctionPointer(Of WorldSynthesisSampleCountDelegate)(NativeLibrary.GetExport(handle, "WorldSynthesisSampleCount"))
                    _worldSynthesis = Marshal.GetDelegateForFunctionPointer(Of WorldSynthesisDelegate)(NativeLibrary.GetExport(handle, "WorldSynthesis"))
                    _libHandle = handle
                    _loadedPath = dllPath
                    Return True
                Catch ex As Exception
                    errMessage = $"Could not load worldline.dll ({ex.Message}). Make sure the x64 Visual C++ Redistributable is installed."
                    Return False
                End Try
            End SyncLock
        End Function

        Public Function RenderAsync(request As RenderRequest,
                                    cancellationToken As Threading.CancellationToken,
                                    Optional progress As IProgress(Of Double) = Nothing) As Task(Of RenderResult) Implements IRenderEngine.RenderAsync
            Return Task.Run(Function() RenderInternal(request, cancellationToken, progress), cancellationToken)
        End Function

        Private Function RenderInternal(request As RenderRequest,
                                        ct As Threading.CancellationToken,
                                        progress As IProgress(Of Double)) As RenderResult
            Dim sw = Stopwatch.StartNew()
            Dim result As New RenderResult()
            Dim vb = TryCast(request.Voicebank, VoicebankInfo)
            If vb Is Nothing Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Error, .Message = "WORLDLINE-R requires a loaded Classic UTAU voicebank."})
                Return result
            End If

            Dim explicitPath = If(Not String.IsNullOrWhiteSpace(CustomDllPath),
                                  CustomDllPath,
                                  If(request.ResamplerPath IsNot Nothing AndAlso request.ResamplerPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase), request.ResamplerPath, Nothing))
            Dim dllPath = FindWorldlineDll(explicitPath)
            If String.IsNullOrEmpty(dllPath) Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {
                    .Severity = DiagnosticSeverity.Error,
                    .Message = "worldline.dll not found. Place worldline.dll next to Utatte.App.exe, in Library\Resamplers, or install OpenUtau."
                })
                Return result
            End If

            Dim loadErr As String = String.Empty
            If Not EnsureLoaded(dllPath, loadErr) Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Error, .Message = loadErr})
                Return result
            End If

            Dim sortedNotes = LyricLaneService.ExpandSlursForClassicRender(request.Notes, request.ProjectTempo)
            Dim ticksPerMs = (request.ProjectTempo * 480.0) / 60000.0
            Dim resolvedAliases As New Dictionary(Of Integer, String)()
            If request.Phonemizer IsNot Nothing Then
                For Each ev In request.Phonemizer.Process(sortedNotes, vb)
                    resolvedAliases(ev.NoteIndex) = ev.AliasName
                Next
            End If

            ' ── Pass 1: Resolve oto & effective timing ──
            Dim resolved As New List(Of (Note As UtatteNote, AliasKey As String, Oto As OtoEntry, StartMs As Double, DurMs As Double, Vel As Integer, PreMs As Double, OvrMs As Double, StpMs As Double))()
            For i = 0 To sortedNotes.Count - 1
                ct.ThrowIfCancellationRequested()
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
                    result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Warning, .Message = $"Missing alias '{aliasKey}' at note {i + 1}."})
                    Continue For
                End If

                Dim effectiveVel = note.Velocity
                If request.SourceGroup IsNot Nothing AndAlso request.SourceGroup.Curves.ContainsKey("vel") Then
                    effectiveVel = Math.Clamp(CInt(Math.Round(ExpressionCurveService.Sample(request.SourceGroup, "vel", note.Position))), 0, 200)
                End If

                Dim velFactor = Math.Pow(2.0, (100.0 - effectiveVel) / 100.0)
                Dim startMs = note.Position / ticksPerMs
                Dim durMs = Math.Max(20.0, note.Duration / ticksPerMs)
                Dim preMs = Math.Max(0.0, If(note.PreUtterance.HasValue, note.PreUtterance.Value, oto.PreutteranceMs) * velFactor)
                Dim ovrMs = Math.Max(0.0, If(note.VoiceOverlap.HasValue, note.VoiceOverlap.Value, oto.OverlapMs) * velFactor)
                Dim stpMs = Math.Max(0.0, note.StartPoint)
                resolved.Add((note, aliasKey, oto, startMs, durMs, effectiveVel, preMs, ovrMs, stpMs))
            Next

            If resolved.Count = 0 Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Warning, .Message = "No playable notes found for WORLDLINE-R."})
                Return result
            End If

            ' ── Pass 2: Classic VCV/CVVC overlap & shortening rules ──
            Dim timing(resolved.Count - 1) As (Pre As Double, Ovr As Double, Stp As Double, SliceStartMs As Double, SliceDurMs As Double, FadeInMs As Double, FadeOutMs As Double)
            For i = 0 To resolved.Count - 1
                Dim cur = resolved(i)
                Dim pre = cur.PreMs
                Dim ovr = cur.OvrMs
                Dim stp = cur.StpMs

                Dim origPre = pre
                If i > 0 Then
                    Dim prev = resolved(i - 1)
                    Dim gapMs = cur.StartMs - (prev.StartMs + prev.DurMs)
                    If gapMs <= 5.0 Then
                        Dim maxReach = Math.Max(10.0, prev.DurMs * 0.5)
                        If pre - ovr > maxReach Then
                            Dim ratio = maxReach / Math.Max(1.0, pre - ovr)
                            pre *= ratio
                            ovr *= ratio
                        End If
                        ' Match OpenUtau ResamplerItem.cs: advance STP by trimmed preutterance
                        ' so consonant & vowel onset remain locked to cur.StartMs!
                        If origPre > pre Then
                            stp += (origPre - pre)
                        End If
                    End If
                End If

                Dim rawStart = cur.StartMs - pre
                If rawStart < 0.0 Then
                    stp += -rawStart
                    rawStart = 0.0
                End If

                timing(i) = (pre, ovr, stp, rawStart, cur.DurMs + pre, 5.0, 25.0)
            Next

            For i = 0 To resolved.Count - 1
                Dim cur = resolved(i)
                Dim t = timing(i)
                If i > 0 Then
                    Dim prev = resolved(i - 1)
                    Dim gapMs = cur.StartMs - (prev.StartMs + prev.DurMs)
                    If gapMs <= 5.0 AndAlso t.Ovr > 1.0 Then t.FadeInMs = t.Ovr
                End If
                If i + 1 < resolved.Count Then
                    Dim nxt = resolved(i + 1)
                    Dim nt = timing(i + 1)
                    Dim gapMs = nxt.StartMs - (cur.StartMs + cur.DurMs)
                    If gapMs <= 5.0 Then
                        Dim desiredEndMs = nxt.StartMs - nt.Pre + nt.Ovr
                        t.SliceDurMs = Math.Max(20.0, desiredEndMs - t.SliceStartMs)
                        t.FadeOutMs = Math.Max(5.0, nt.Ovr)
                    End If
                End If
                timing(i) = t
            Next

            ' Initialize WORLD config (44.1 kHz, 10 ms frame period, 2048 FFT)
            Dim cfg As AnalysisConfig
            SyncLock NativeLock
                _initConfig(cfg, TargetSampleRate, HopSize, FftSize)
            End SyncLock
            Dim spSize = (cfg.fft_size \ 2) + 1
            Dim frameMs = cfg.frame_ms

            Dim phraseEndMs = 0.0
            For i = 0 To resolved.Count - 1
                Dim endMs = timing(i).SliceStartMs + timing(i).SliceDurMs
                If endMs > phraseEndMs Then phraseEndMs = endMs
            Next
            Dim totalFrames = Math.Max(4, CInt(Math.Ceiling((phraseEndMs + 40.0) / frameMs)) + 2)

            ' Continuous phrase spectral & expression buffers
            Dim phraseF0(totalFrames - 1) As Double
            Dim phraseSp(totalFrames * spSize - 1) As Double
            Dim phraseAp(totalFrames * spSize - 1) As Double
            Dim phraseDirty(totalFrames - 1) As Boolean
            Dim genderCurve(totalFrames - 1) As Double
            Dim tensionCurve(totalFrames - 1) As Double
            Dim breathCurve(totalFrames - 1) As Double
            Dim voicingCurve(totalFrames - 1) As Double
            Dim weightSum(totalFrames - 1) As Double
            For j = 0 To totalFrames - 1
                genderCurve(j) = 0.5
                tensionCurve(j) = 0.5
                breathCurve(j) = 0.5
                voicingCurve(j) = 1.0
            Next

            Dim wavCache As New Dictionary(Of String, (Samples As Single(), F0 As Double(), WavMax As Single))(StringComparer.OrdinalIgnoreCase)

            ' ── Pass 3: Analyze segments & crossfade continuously in WORLD feature domain ──
            For i = 0 To resolved.Count - 1
                ct.ThrowIfCancellationRequested()
                progress?.Report((i / CDbl(Math.Max(1, resolved.Count))) * 0.78)

                Dim item = resolved(i)
                Dim t = timing(i)
                Dim note = item.Note
                Dim oto = item.Oto

                Dim wavData As (Samples As Single(), F0 As Double(), WavMax As Single) = (Nothing, Nothing, 0.0F)
                If Not wavCache.TryGetValue(oto.FullWavPath, wavData) Then
                    Dim loadedSamples = LoadWavMono44100(oto.FullWavPath)
                    If loadedSamples Is Nothing OrElse loadedSamples.Length = 0 Then
                        result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Warning, .SourceFile = oto.FullWavPath, .Message = $"Could not read WAV '{Path.GetFileName(oto.FullWavPath)}'."})
                        Continue For
                    End If
                    Dim wMax = 0.0F
                    For k = 0 To loadedSamples.Length - 1
                        Dim a = Math.Abs(loadedSamples(k))
                        If a > wMax Then wMax = a
                    Next
                    Dim srcF0 = ComputeSourceF0(oto.FullWavPath, loadedSamples, cfg)
                    wavData = (loadedSamples, srcF0, wMax)
                    wavCache(oto.FullWavPath) = wavData
                End If

                Dim samples = wavData.Samples
                Dim f0SrcAll = wavData.F0
                Dim wavMs = samples.Length / CDbl(TargetSampleRate) * 1000.0
                Dim srcStartFrame = Math.Max(0, CInt(Math.Floor(Math.Max(0.0, oto.OffsetMs) / frameMs)))
                Dim offsetFracMs = Math.Max(0.0, Math.Max(0.0, oto.OffsetMs) - srcStartFrame * frameMs)
                Dim srcEndMs = If(oto.CutoffMs < 0, -oto.CutoffMs + oto.OffsetMs, wavMs - oto.CutoffMs)
                Dim srcEndFrame = Math.Min(f0SrcAll.Length, CInt(Math.Ceiling(Math.Min(wavMs, srcEndMs) / frameMs)))
                If srcEndFrame <= srcStartFrame Then Continue For

                Dim trimStartFrame = Math.Max(0, srcStartFrame - 2)
                Dim trimEndFrame = Math.Min(f0SrcAll.Length, srcEndFrame + 2)
                Dim relStart = srcStartFrame - trimStartFrame
                Dim relEnd = srcEndFrame - trimStartFrame
                Dim f0SegLen = Math.Max(1, trimEndFrame - trimStartFrame)
                Dim f0Seg(f0SegLen - 1) As Double
                Array.Copy(f0SrcAll, trimStartFrame, f0Seg, 0, Math.Min(f0SegLen, f0SrcAll.Length - trimStartFrame))

                Dim trimStartSample = trimStartFrame * cfg.hop_size
                Dim trimEndSample = Math.Min(samples.Length, trimEndFrame * cfg.hop_size)
                Dim segSamples(Math.Max(0, f0SegLen * cfg.hop_size - 1)) As Single
                Dim copyLen = Math.Max(0, Math.Min(segSamples.Length, trimEndSample - trimStartSample))
                If copyLen > 0 Then Array.Copy(samples, trimStartSample, segSamples, 0, copyLen)

                ' Apply input gain (note volume + DYN/VOL curves + P-flag auto-gain)
                Dim effVol = note.Intensity
                If request.SourceGroup IsNot Nothing Then
                    If request.SourceGroup.Curves.ContainsKey("dyn") Then
                        effVol = Math.Clamp(CInt(Math.Round(effVol + ExpressionCurveService.Sample(request.SourceGroup, "dyn", note.Position))), 0, 200)
                    End If
                    If request.SourceGroup.Curves.ContainsKey("vol") Then
                        effVol = Math.Clamp(CInt(Math.Round(ExpressionCurveService.Sample(request.SourceGroup, "vol", note.Position))), 0, 200)
                    End If
                End If
                Dim peakComp = GetFlagValue(note.Flags, "P", 86)
                Dim segMax = 0.0F
                For k = 0 To segSamples.Length - 1
                    Dim a = Math.Abs(segSamples(k))
                    If a > segMax Then segMax = a
                Next
                Dim voicedCount = 0
                For k = 0 To f0Seg.Length - 1
                    If f0Seg(k) > cfg.f0_floor Then voicedCount += 1
                Next
                Dim voicedRatio = voicedCount / CDbl(Math.Max(1, f0Seg.Length))
                Dim gainWeight = 1.0 / (1.0 + Math.Exp(5.0 - 10.0 * voicedRatio))
                Dim refMax = segMax * gainWeight + wavData.WavMax * (1.0 - gainWeight)
                Dim autoGain = If(refMax < 0.001, 1.0, Math.Pow(0.5 / refMax, peakComp * 0.01))
                Dim totalGain = CSng((effVol * 0.01) * autoGain)
                For k = 0 To segSamples.Length - 1
                    segSamples(k) *= totalGain
                Next

                ' Native WORLD analysis
                Dim spSrc(f0SegLen * spSize - 1) As Double
                Dim apSrc(f0SegLen * spSize - 1) As Double
                SyncLock NativeLock
                    _worldAnalysisF0In(cfg, segSamples, segSamples.Length, f0Seg, f0SegLen, spSrc, apSrc)
                End SyncLock

                ' Time-warp consonant vs vowel stretch into output frames
                Dim reqDurMs = t.SliceDurMs + t.Stp + 20.0
                Dim dstLen = Math.Max(2, CInt(Math.Ceiling(reqDurMs / frameMs)))
                Dim srcLenMs = Math.Max(10.0, (relEnd - relStart) * frameMs - offsetFracMs)
                Dim consonantSpeed = Math.Pow(0.5, 1.0 - (item.Vel / 100.0))
                Dim srcConsMs = Math.Clamp(oto.ConsonantMs, 0.0, srcLenMs * 0.9)
                Dim srcVowelMs = Math.Max(1.0, srcLenMs - srcConsMs)
                Dim dstConsMs = srcConsMs / Math.Max(0.1, consonantSpeed)
                Dim dstVowelMs = reqDurMs - dstConsMs
                Dim vowelSpeed = If(dstVowelMs > 0.0, Math.Clamp(srcVowelMs / dstVowelMs, 0.01, 1.0), 1.0)

                ' Compile pitch bend cents aligned to note onset (t=0 at note.Position, honoring UST snapFirst)
                Dim prevNoteObj = If(i > 0, resolved(i - 1).Note, Nothing)
                Dim sliceOffsetMs = t.SliceStartMs - item.StartMs
                Dim pitchCents = PitchCurveCompiler.SampleNoteCents(note, reqDurMs, request.PitchMode, 5.0, sliceOffsetMs, item.DurMs, prevNoteObj)
                Dim flagG = GetFlagValue(note.Flags, "g", 0)
                Dim flagMt = GetFlagValue(note.Flags, "Mt", 0)
                Dim flagMb = GetFlagValue(note.Flags, "Mb", 0)
                Dim flagMv = GetFlagValue(note.Flags, "Mv", 100)

                Dim skipFrames = CInt(Math.Round(t.Stp / frameMs))
                Dim p0 = Math.Max(0, CInt(Math.Round(t.SliceStartMs / frameMs)))
                Dim p4 = Math.Min(totalFrames, p0 + Math.Max(2, CInt(Math.Round(t.SliceDurMs / frameMs))))
                Dim halfSpan = Math.Max(1, (p4 - p0) \ 2)
                ' Clamp p1 & p3 so fade-in and fade-out never cross on fast BPM 195 notes
                Dim p1 = Math.Min(p0 + halfSpan, Math.Max(p0 + 1, CInt(Math.Round((t.SliceStartMs + t.FadeInMs) / frameMs))))
                Dim p3 = Math.Max(p0 + halfSpan, Math.Min(p4 - 1, CInt(Math.Round((t.SliceStartMs + t.SliceDurMs - t.FadeOutMs) / frameMs))))

                For j = p0 To p4 - 1
                    Dim segIdx = skipFrames + (j - p0)
                    If segIdx < 0 OrElse segIdx >= dstLen Then Continue For

                    Dim dstMs = segIdx * frameMs
                    Dim pos As Double
                    If dstMs < dstConsMs Then
                        pos = ((dstMs * consonantSpeed) + offsetFracMs) / frameMs + relStart
                    Else
                        pos = (srcConsMs + ((dstMs - dstConsMs) * vowelSpeed) + offsetFracMs) / frameMs + relStart
                    End If
                    pos = Math.Clamp(pos, 0.0, f0SegLen - 1.0)
                    Dim idx0 = CInt(Math.Floor(pos))
                    Dim idx1 = Math.Min(f0SegLen - 1, idx0 + 1)
                    Dim frac = pos - idx0

                    Dim srcF0Val = f0Seg(idx0) * (1.0 - frac) + f0Seg(idx1) * frac
                    Dim targetF0 = srcF0Val
                    If srcF0Val > cfg.f0_floor Then
                        Dim cents = 0.0
                        If pitchCents.Length > 0 Then
                            Dim frameRelMs = (j - p0) * frameMs
                            Dim pp = Math.Clamp(frameRelMs / 5.0, 0.0, pitchCents.Length - 1)
                            Dim pi0 = CInt(Math.Floor(pp))
                            Dim pi1 = Math.Min(pitchCents.Length - 1, pi0 + 1)
                            cents = pitchCents(pi0) * (1.0 - (pp - pi0)) + pitchCents(pi1) * (pp - pi0)
                        End If
                        If request.SourceGroup IsNot Nothing AndAlso request.SourceGroup.Curves.ContainsKey("pit") Then
                            Dim tickAtFrame = (j * frameMs) * ticksPerMs
                            cents += ExpressionCurveService.Sample(request.SourceGroup, "pit", CLng(Math.Round(tickAtFrame)))
                        End If
                        targetF0 = 440.0 * Math.Pow(2.0, ((note.NoteNum + cents * 0.01) - 69.0) / 12.0)
                    End If

                    ' Triangular crossfade weight across [p0..p1] and [p3..p4]
                    Dim weight = 1.0
                    If j < p1 AndAlso p1 > p0 Then
                        weight = (j - p0) / CDbl(p1 - p0)
                    ElseIf j >= p3 AndAlso p4 > p3 Then
                        weight = (p4 - j) / CDbl(p4 - p3)
                    End If
                    weight = Math.Clamp(weight, 0.0, 1.0)

                    Dim wa = If(phraseDirty(j), 1.0 - weight, 0.0)
                    Dim wb = If(phraseDirty(j), weight, 1.0)
                    If Not phraseDirty(j) OrElse weight >= 0.5 Then
                        phraseF0(j) = targetF0
                    End If

                    Dim outBase = j * spSize
                    Dim s0Base = idx0 * spSize
                    Dim s1Base = idx1 * spSize
                    For k = 0 To spSize - 1
                        Dim spVal = spSrc(s0Base + k) * (1.0 - frac) + spSrc(s1Base + k) * frac
                        Dim apVal = apSrc(s0Base + k) * (1.0 - frac) + apSrc(s1Base + k) * frac
                        phraseSp(outBase + k) = phraseSp(outBase + k) * wa + spVal * wb
                        phraseAp(outBase + k) = phraseAp(outBase + k) * wa + apVal * wb
                    Next

                    ' Expression parameters (classic flags + quiet curves)
                    Dim tickNow = CLng(Math.Round((j * frameMs) * ticksPerMs))
                    Dim gCurve = If(request.SourceGroup IsNot Nothing AndAlso request.SourceGroup.Curves.ContainsKey("gen"), ExpressionCurveService.Sample(request.SourceGroup, "gen", tickNow), 0.0)
                    Dim tCurve = If(request.SourceGroup IsNot Nothing AndAlso request.SourceGroup.Curves.ContainsKey("ten"), ExpressionCurveService.Sample(request.SourceGroup, "ten", tickNow), 0.0)
                    Dim bCurve = If(request.SourceGroup IsNot Nothing AndAlso request.SourceGroup.Curves.ContainsKey("bre"), ExpressionCurveService.Sample(request.SourceGroup, "bre", tickNow), 0.0)
                    Dim gVal = 0.5 + 0.005 * Math.Clamp(flagG + gCurve, -100.0, 100.0)
                    Dim tVal = 0.5 + 0.005 * Math.Clamp(flagMt + tCurve, -100.0, 100.0)
                    Dim bVal = 0.5 + 0.005 * Math.Clamp(flagMb + bCurve, -100.0, 100.0)
                    Dim vVal = 0.01 * Math.Clamp(flagMv, 0, 100)

                    genderCurve(j) = genderCurve(j) * wa + gVal * wb
                    tensionCurve(j) = tensionCurve(j) * wa + tVal * wb
                    breathCurve(j) = breathCurve(j) * wa + bVal * wb
                    voicingCurve(j) = voicingCurve(j) * wa + vVal * wb
                    weightSum(j) = Math.Min(1.0, weightSum(j) + weight)
                    phraseDirty(j) = True
                Next
            Next

            ' Fill untouched frames with silent baseline spectral floor so WORLD never sees NaNs/zeros
            For j = 0 To totalFrames - 1
                If Not phraseDirty(j) Then
                    phraseF0(j) = 0.0
                    Dim outBase = j * spSize
                    For k = 0 To spSize - 1
                        phraseSp(outBase + k) = 1.0E-12
                        phraseAp(outBase + k) = 1.0
                    Next
                End If
            Next

            progress?.Report(0.84)
            ct.ThrowIfCancellationRequested()

            ' ── Pass 4: Single continuous WORLD synthesis pass across the whole phrase ──
            Dim synthSamples As Double()
            SyncLock NativeLock
                Dim outCount = Math.Max(1, _worldSynthSampleCount(totalFrames, frameMs, TargetSampleRate))
                synthSamples = New Double(outCount - 1) {}
                _worldSynthesis(phraseF0, totalFrames, phraseSp, False, spSize, phraseAp, False, cfg.fft_size, frameMs, TargetSampleRate, synthSamples, genderCurve, tensionCurve, breathCurve, voicingCurve)
            End SyncLock

            ' Write 16-bit mono 44.1 kHz WAV
            Dim outDir = Path.GetDirectoryName(request.OutputPath)
            If Not String.IsNullOrEmpty(outDir) AndAlso Not Directory.Exists(outDir) Then Directory.CreateDirectory(outDir)
            WriteMono16Wav(request.OutputPath, synthSamples, TargetSampleRate)

            sw.Stop()
            result.Succeeded = File.Exists(request.OutputPath)
            result.OutputWavPath = request.OutputPath
            result.ElapsedMs = sw.ElapsedMilliseconds
            progress?.Report(1.0)
            Return result
        End Function

        ''' <summary>
        ''' Lightweight reusable segment specification driven by OpenUtau.Core's exact
        ''' RenderPhrase/RenderPhone math (zero double-guessing preutter/overlap/STP).
        ''' </summary>
        Public NotInheritable Class ExternalPhoneSpec
            Public Property WavPath As String = String.Empty
            Public Property OffsetMs As Double
            Public Property ConsonantMs As Double
            Public Property CutoffMs As Double
            Public Property Velocity As Double = 100.0
            Public Property Volume As Double = 100.0
            Public Property PositionMs As Double
            Public Property EndMs As Double
            Public Property PreutterMs As Double
            Public Property OtoPreutterMs As Double = -1.0
            Public Property OverlapMs As Double
            Public Property DurCorrectionMs As Double
            Public Property TailIntrudeMs As Double
            Public Property TailOverlapMs As Double
            Public Property Tone As Integer = 60
            ''' <summary>Relative envelope points (timeMs, gain0to100) from OpenUtau's RenderPhone.envelope.</summary>
            Public Property EnvelopePoints As New List(Of (TimeMs As Double, Gain As Double))()
        End Class

        ''' <summary>
        ''' Synthesizes a complete OpenUtau RenderPhrase directly from its resolved phones
        ''' and continuous phrase pitch curve (in absolute MIDI cents, e.g. 6000 = C4)
        ''' using the native worldline.dll C API.
        ''' </summary>
        Public Function RenderPhraseFromOpenUtau(phones As IReadOnlyList(Of ExternalPhoneSpec),
                                                 phraseStartMs As Double,
                                                 phraseEndMs As Double,
                                                 phrasePitchesCents As Single(),
                                                 pitchStartMs As Double,
                                                 pitchIntervalMs As Double,
                                                 outputWavPath As String,
                                                 Optional explicitDllPath As String = Nothing,
                                                 Optional genderCurveIn As Single() = Nothing,
                                                 Optional tensionCurveIn As Single() = Nothing,
                                                 Optional breathCurveIn As Single() = Nothing,
                                                 Optional voicingCurveIn As Single() = Nothing) As RenderResult
            Dim sw = Stopwatch.StartNew()
            Dim result As New RenderResult()
            If phones Is Nothing OrElse phones.Count = 0 Then
                result.Succeeded = False
                Return result
            End If

            Dim dllPath = FindWorldlineDll(If(Not String.IsNullOrWhiteSpace(explicitDllPath), explicitDllPath, CustomDllPath))
            If String.IsNullOrEmpty(dllPath) Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Error, .Message = "worldline.dll not found."})
                Return result
            End If
            Dim loadErr = String.Empty
            If Not EnsureLoaded(dllPath, loadErr) Then
                result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Error, .Message = loadErr})
                Return result
            End If

            Dim cfg As AnalysisConfig
            SyncLock NativeLock
                _initConfig(cfg, TargetSampleRate, HopSize, FftSize)
            End SyncLock
            Dim spSize = (cfg.fft_size \ 2) + 1
            Dim frameMs = cfg.frame_ms
            Dim phraseDurMs = Math.Max(40.0, phraseEndMs - phraseStartMs)
            Dim totalFrames = Math.Max(4, CInt(Math.Ceiling(phraseDurMs / frameMs)) + 4)

            Dim phraseF0(totalFrames - 1) As Double
            Dim phraseSp(totalFrames * spSize - 1) As Double
            Dim phraseAp(totalFrames * spSize - 1) As Double
            Dim phraseDirty(totalFrames - 1) As Boolean
            Dim genderCurve(totalFrames - 1) As Double
            Dim tensionCurve(totalFrames - 1) As Double
            Dim breathCurve(totalFrames - 1) As Double
            Dim voicingCurve(totalFrames - 1) As Double
            For j = 0 To totalFrames - 1
                genderCurve(j) = 0.5
                tensionCurve(j) = 0.5
                breathCurve(j) = 0.5
                voicingCurve(j) = 1.0
            Next

            Dim wavCache As New Dictionary(Of String, (Samples As Single(), F0 As Double(), WavMax As Single))(StringComparer.OrdinalIgnoreCase)

            For Each ph In phones
                If String.IsNullOrWhiteSpace(ph.WavPath) OrElse Not File.Exists(ph.WavPath) Then
                    result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Warning, .Message = $"Missing WAV: {Path.GetFileName(ph.WavPath)}"})
                    Continue For
                End If

                Dim wavData As (Samples As Single(), F0 As Double(), WavMax As Single) = (Nothing, Nothing, 0.0F)
                If Not wavCache.TryGetValue(ph.WavPath, wavData) Then
                    Dim loaded = LoadWavMono44100(ph.WavPath)
                    If loaded Is Nothing OrElse loaded.Length = 0 Then Continue For
                    Dim wMax = 0.0F
                    For k = 0 To loaded.Length - 1
                        Dim a = Math.Abs(loaded(k))
                        If a > wMax Then wMax = a
                    Next
                    wavData = (loaded, ComputeSourceF0(ph.WavPath, loaded, cfg), wMax)
                    wavCache(ph.WavPath) = wavData
                End If

                ' Exact OpenUtau ResamplerItem.cs math!
                ' When note's leading preutter is shortened below oto.Preutter, skipOver MUST
                ' advance into the source audio so consonant & vowel stay locked onto PositionMs!
                Dim stretchRatio = Math.Pow(2.0, 1.0 - ph.Velocity * 0.01)
                Dim otoPre = If(ph.OtoPreutterMs >= 0.0, ph.OtoPreutterMs, ph.PreutterMs)
                Dim pulledMs = Math.Round((ph.PreutterMs / Math.Max(0.05, stretchRatio)) - otoPre, 3)
                Dim safeOffset = Math.Max(0.0, ph.OffsetMs)
                pulledMs = Math.Clamp(pulledMs, 0.0, safeOffset)
                Dim effOffset = safeOffset - pulledMs
                Dim pitchLeadingMs = (otoPre + pulledMs) * stretchRatio
                Dim skipOverMs = Math.Max(0.0, pitchLeadingMs - ph.PreutterMs)
                Dim effConsonant = Math.Max(0.0, ph.ConsonantMs + pulledMs)
                Dim effCutoff = If(ph.CutoffMs < 0, ph.CutoffMs - pulledMs, ph.CutoffMs)

                Dim wavMs = wavData.Samples.Length / CDbl(TargetSampleRate) * 1000.0
                Dim srcStartFrame = Math.Max(0, CInt(Math.Floor(effOffset / frameMs)))
                Dim offsetFracMs = Math.Max(0.0, effOffset - srcStartFrame * frameMs)
                Dim srcEndMs = If(effCutoff < 0, -effCutoff + effOffset, wavMs - effCutoff)
                Dim srcEndFrame = Math.Min(wavData.F0.Length, CInt(Math.Ceiling(Math.Min(wavMs, srcEndMs) / frameMs)))
                If srcEndFrame <= srcStartFrame Then Continue For

                Dim trimStartFrame = Math.Max(0, srcStartFrame - 2)
                Dim trimEndFrame = Math.Min(wavData.F0.Length, srcEndFrame + 2)
                Dim relStart = srcStartFrame - trimStartFrame
                Dim f0SegLen = Math.Max(1, trimEndFrame - trimStartFrame)
                Dim f0Seg(f0SegLen - 1) As Double
                Array.Copy(wavData.F0, trimStartFrame, f0Seg, 0, Math.Min(f0SegLen, wavData.F0.Length - trimStartFrame))

                Dim trimStartSample = trimStartFrame * cfg.hop_size
                Dim trimEndSample = Math.Min(wavData.Samples.Length, trimEndFrame * cfg.hop_size)
                Dim segSamples(Math.Max(0, f0SegLen * cfg.hop_size - 1)) As Single
                Dim copyLen = Math.Max(0, Math.Min(segSamples.Length, trimEndSample - trimStartSample))
                If copyLen > 0 Then Array.Copy(wavData.Samples, trimStartSample, segSamples, 0, copyLen)

                ' Auto-gain matching OpenUtau's SynthSegment (P=86)
                Dim segMax = 0.0F
                For k = 0 To segSamples.Length - 1
                    Dim a = Math.Abs(segSamples(k))
                    If a > segMax Then segMax = a
                Next
                Dim voicedCount = 0
                For k = 0 To f0Seg.Length - 1
                    If f0Seg(k) > cfg.f0_floor Then voicedCount += 1
                Next
                Dim voicedRatio = voicedCount / CDbl(Math.Max(1, f0Seg.Length))
                Dim weightG = 1.0 / (1.0 + Math.Exp(5.0 - 10.0 * voicedRatio))
                Dim refMax = segMax * weightG + wavData.WavMax * (1.0 - weightG)
                Dim autoGain = If(refMax < 0.001, 1.0, Math.Pow(0.5 / refMax, 0.86))
                Dim totalGain = CSng((ph.Volume * 0.01) * autoGain)
                For k = 0 To segSamples.Length - 1
                    segSamples(k) *= totalGain
                Next

                Dim spSrc(f0SegLen * spSize - 1) As Double
                Dim apSrc(f0SegLen * spSize - 1) As Double
                SyncLock NativeLock
                    _worldAnalysisF0In(cfg, segSamples, segSamples.Length, f0Seg, f0SegLen, spSrc, apSrc)
                End SyncLock

                ' Exact OpenUtau WorldlineRenderer.cs:89-93 segment bounds using envelope[0..4]
                Dim segAbsStartMs = ph.PositionMs - ph.PreutterMs
                Dim segDurMs As Double
                Dim fadeInMs As Double
                Dim fadeOutMs As Double
                If ph.EnvelopePoints.Count >= 5 Then
                    segDurMs = Math.Max(20.0, ph.EnvelopePoints(4).TimeMs - ph.EnvelopePoints(0).TimeMs)
                    fadeInMs = Math.Max(2.0, ph.EnvelopePoints(1).TimeMs - ph.EnvelopePoints(0).TimeMs)
                    fadeOutMs = Math.Max(2.0, ph.EnvelopePoints(4).TimeMs - ph.EnvelopePoints(3).TimeMs)
                Else
                    Dim segAbsEndMs = ph.EndMs - ph.TailIntrudeMs + ph.TailOverlapMs
                    segDurMs = Math.Max(20.0, segAbsEndMs - segAbsStartMs)
                    fadeInMs = Math.Max(2.0, ph.OverlapMs)
                    fadeOutMs = Math.Max(2.0, If(ph.TailOverlapMs > 0.5, ph.TailOverlapMs, 15.0))
                End If
                Dim segAbsEndMsFinal = segAbsStartMs + segDurMs

                Dim p0 = Math.Max(0, CInt(Math.Round((segAbsStartMs - phraseStartMs) / frameMs)))
                Dim p4 = Math.Min(totalFrames, Math.Max(p0 + 2, CInt(Math.Round((segAbsEndMsFinal - phraseStartMs) / frameMs))))
                Dim halfSpan = Math.Max(1, (p4 - p0) \ 2)
                Dim p1 = Math.Min(p0 + halfSpan, Math.Max(p0 + 1, p0 + CInt(Math.Round(fadeInMs / frameMs))))
                Dim p3 = Math.Max(p0 + halfSpan, Math.Min(p4 - 1, p4 - CInt(Math.Round(fadeOutMs / frameMs))))

                Dim srcLenMs = Math.Max(10.0, (srcEndFrame - srcStartFrame) * frameMs - offsetFracMs)
                Dim srcConsMs = Math.Clamp(effConsonant, 0.0, srcLenMs * 0.9)
                Dim srcVowelMs = Math.Max(1.0, srcLenMs - srcConsMs)
                Dim dstConsMs = srcConsMs * stretchRatio
                Dim totalSegDurMs = segDurMs + skipOverMs
                Dim dstVowelMs = Math.Max(1.0, totalSegDurMs - dstConsMs)
                Dim vowelSpeed = Math.Clamp(srcVowelMs / dstVowelMs, 0.01, 1.0)
                Dim consSpeed = 1.0 / Math.Max(0.05, stretchRatio)

                For j = p0 To p4 - 1
                    Dim dstMs = skipOverMs + ((j - p0) * frameMs)
                    Dim pos As Double
                    If dstMs < dstConsMs Then
                        pos = (dstMs * consSpeed + offsetFracMs) / frameMs + relStart
                    Else
                        pos = (srcConsMs + (dstMs - dstConsMs) * vowelSpeed + offsetFracMs) / frameMs + relStart
                    End If
                    pos = Math.Clamp(pos, 0.0, f0SegLen - 1.0)
                    Dim i0 = CInt(Math.Floor(pos))
                    Dim i1 = Math.Min(f0SegLen - 1, i0 + 1)
                    Dim f = pos - i0

                    Dim srcF0Val = f0Seg(i0) * (1.0 - f) + f0Seg(i1) * f
                    Dim targetF0 = srcF0Val
                    If srcF0Val > cfg.f0_floor Then
                        Dim absMs = phraseStartMs + j * frameMs
                        Dim midiCents As Double = ph.Tone * 100.0
                        If phrasePitchesCents IsNot Nothing AndAlso phrasePitchesCents.Length > 0 AndAlso pitchIntervalMs > 0 Then
                            Dim pp = Math.Clamp((absMs - pitchStartMs) / pitchIntervalMs, 0.0, phrasePitchesCents.Length - 1)
                            Dim pi0 = CInt(Math.Floor(pp))
                            Dim pi1 = Math.Min(phrasePitchesCents.Length - 1, pi0 + 1)
                            midiCents = phrasePitchesCents(pi0) * (1.0 - (pp - pi0)) + phrasePitchesCents(pi1) * (pp - pi0)
                        End If
                        targetF0 = 440.0 * Math.Pow(2.0, ((midiCents * 0.01) - 69.0) / 12.0)
                    End If

                    Dim weight = 1.0
                    If j < p1 AndAlso p1 > p0 Then
                        weight = (j - p0) / CDbl(p1 - p0)
                    ElseIf j >= p3 AndAlso p4 > p3 Then
                        weight = (p4 - j) / CDbl(p4 - p3)
                    End If
                    weight = Math.Clamp(weight, 0.0, 1.0)

                    ' Exact OpenUtau Worldline.cs:681-684 blending:
                    ' Spectral energy ALWAYS scales by weight (NEVER forced to 1.0 on phrase edges!),
                    ' while aperiodicity uses 0/1 only when initializing an untouched frame.
                    Dim wa = If(phraseDirty(j), 1.0 - weight, 0.0)
                    Dim wb = If(phraseDirty(j), weight, 1.0)
                    Dim spWeight = If(phraseDirty(j), weight, weight * weight)
                    If Not phraseDirty(j) OrElse weight >= 0.5 Then phraseF0(j) = targetF0

                    Dim outBase = j * spSize
                    Dim s0Base = i0 * spSize
                    Dim s1Base = i1 * spSize
                    For k = 0 To spSize - 1
                        Dim spVal = spSrc(s0Base + k) * (1.0 - f) + spSrc(s1Base + k) * f
                        Dim apVal = apSrc(s0Base + k) * (1.0 - f) + apSrc(s1Base + k) * f
                        phraseSp(outBase + k) = Math.Max(1.0E-12, phraseSp(outBase + k) + spVal * spWeight)
                        phraseAp(outBase + k) = phraseAp(outBase + k) * wa + apVal * wb
                    Next
                    phraseDirty(j) = True
                Next
            Next

            For j = 0 To totalFrames - 1
                If Not phraseDirty(j) Then
                    phraseF0(j) = 0.0
                    Dim outBase = j * spSize
                    For k = 0 To spSize - 1
                        phraseSp(outBase + k) = 1.0E-12
                        phraseAp(outBase + k) = 1.0
                    Next
                End If
                If genderCurveIn IsNot Nothing AndAlso j < genderCurveIn.Length Then genderCurve(j) = Math.Clamp(0.5 + 0.005 * genderCurveIn(j), 0.0, 1.0)
                If tensionCurveIn IsNot Nothing AndAlso j < tensionCurveIn.Length Then tensionCurve(j) = Math.Clamp(0.5 + 0.005 * tensionCurveIn(j), 0.0, 1.0)
                If breathCurveIn IsNot Nothing AndAlso j < breathCurveIn.Length Then breathCurve(j) = Math.Clamp(0.5 + 0.005 * breathCurveIn(j), 0.0, 1.0)
                If voicingCurveIn IsNot Nothing AndAlso j < voicingCurveIn.Length Then voicingCurve(j) = Math.Clamp(0.01 * voicingCurveIn(j), 0.0, 1.0)
            Next

            Dim synthSamples As Double()
            SyncLock NativeLock
                Dim outCount = Math.Max(1, _worldSynthSampleCount(totalFrames, frameMs, TargetSampleRate))
                synthSamples = New Double(outCount - 1) {}
                _worldSynthesis(phraseF0, totalFrames, phraseSp, False, spSize, phraseAp, False, cfg.fft_size, frameMs, TargetSampleRate, synthSamples, genderCurve, tensionCurve, breathCurve, voicingCurve)
            End SyncLock

            ' Apply clean linear PCM fade-in / fade-out at phrase outer edges so pre-note scoops
            ' start strictly at 0.0 and ramp smoothly matching OpenUtau's blue envelope ramp.
            Dim firstPh = phones(0)
            Dim lastPh = phones(phones.Count - 1)
            Dim phInMs = If(firstPh.EnvelopePoints.Count >= 5, Math.Max(2.0, firstPh.EnvelopePoints(1).TimeMs - firstPh.EnvelopePoints(0).TimeMs), Math.Max(2.0, firstPh.OverlapMs))
            Dim phOutMs = If(lastPh.EnvelopePoints.Count >= 5, Math.Max(2.0, lastPh.EnvelopePoints(4).TimeMs - lastPh.EnvelopePoints(3).TimeMs), Math.Max(2.0, If(lastPh.TailOverlapMs > 0.5, lastPh.TailOverlapMs, 15.0)))
            Dim firstStartMs = Math.Max(0.0, (firstPh.PositionMs - firstPh.PreutterMs) - phraseStartMs)
            Dim lastEndMs = If(lastPh.EnvelopePoints.Count >= 5,
                               ((lastPh.PositionMs - lastPh.PreutterMs) + (lastPh.EnvelopePoints(4).TimeMs - lastPh.EnvelopePoints(0).TimeMs)) - phraseStartMs,
                               (lastPh.EndMs - lastPh.TailIntrudeMs + lastPh.TailOverlapMs) - phraseStartMs)
            Dim fiStart = Math.Clamp(CInt(Math.Round((firstStartMs / 1000.0) * TargetSampleRate)), 0, synthSamples.Length)
            Dim fiLen = Math.Max(1, CInt(Math.Round((phInMs / 1000.0) * TargetSampleRate)))
            For s = 0 To synthSamples.Length - 1
                If s < fiStart Then
                    synthSamples(s) = 0.0
                ElseIf s < fiStart + fiLen Then
                    synthSamples(s) *= (s - fiStart) / CDbl(fiLen)
                End If
            Next
            Dim foEnd = Math.Clamp(CInt(Math.Round((lastEndMs / 1000.0) * TargetSampleRate)), 0, synthSamples.Length)
            Dim foLen = Math.Max(1, CInt(Math.Round((phOutMs / 1000.0) * TargetSampleRate)))
            Dim foStart = Math.Max(0, foEnd - foLen)
            For s = foStart To synthSamples.Length - 1
                If s >= foEnd Then
                    synthSamples(s) = 0.0
                Else
                    synthSamples(s) *= (foEnd - s) / CDbl(foLen)
                End If
            Next

            Dim outDir = Path.GetDirectoryName(outputWavPath)
            If Not String.IsNullOrEmpty(outDir) AndAlso Not Directory.Exists(outDir) Then Directory.CreateDirectory(outDir)
            WriteMono16Wav(outputWavPath, synthSamples, TargetSampleRate)

            sw.Stop()
            result.Succeeded = File.Exists(outputWavPath)
            result.OutputWavPath = outputWavPath
            result.ElapsedMs = sw.ElapsedMilliseconds
            Return result
        End Function

        Private Shared Function ComputeSourceF0(wavPath As String, samples As Single(), cfg As AnalysisConfig) As Double()
            Dim frqPath = Path.Combine(Path.GetDirectoryName(wavPath), $"{Path.GetFileNameWithoutExtension(wavPath)}_wav.frq")
            Dim frq = TryLoadFrq(frqPath)
            Dim bufLen As Integer
            SyncLock NativeLock
                bufLen = Math.Max(1, _f0FrameCount(samples.Length, cfg.fs, cfg.frame_ms, If(frq.HasData, -1, 2)))
            End SyncLock
            Dim f0Out(bufLen - 1) As Double
            SyncLock NativeLock
                Dim actual = _f0(samples, samples.Length, cfg.fs, cfg.frame_ms, If(frq.HasData, -1, 2), f0Out)
                If actual > 0 AndAlso actual < f0Out.Length Then Array.Resize(f0Out, actual)
            End SyncLock

            If frq.HasData AndAlso frq.F0.Length > 0 Then
                Dim ratio = cfg.hop_size / CDbl(Math.Max(1, frq.HopSize))
                For i = 0 To f0Out.Length - 1
                    Dim idx0 = Math.Min(frq.F0.Length - 1, Math.Max(0, CInt(Math.Floor(i * ratio))))
                    Dim idx1 = Math.Min(frq.F0.Length - 1, Math.Max(idx0, CInt(Math.Ceiling((i + 1) * ratio))))
                    Dim sum = 0.0
                    Dim cnt = 0
                    For j = idx0 To idx1
                        If frq.F0(j) > cfg.f0_floor Then
                            sum += frq.F0(j)
                            cnt += 1
                        End If
                    Next
                    f0Out(i) = If(cnt > 0, sum / cnt, 0.0)
                Next
            End If
            Return f0Out
        End Function

        Private Shared Function TryLoadFrq(frqPath As String) As (HasData As Boolean, HopSize As Integer, F0 As Double())
            If Not File.Exists(frqPath) Then Return (False, 256, Array.Empty(Of Double)())
            Try
                Using fs = File.OpenRead(frqPath), br As New BinaryReader(fs)
                    If fs.Length < 40 Then Return (False, 256, Array.Empty(Of Double)())
                    Dim magic = Encoding.ASCII.GetString(br.ReadBytes(8))
                    If magic <> "FREQ0003" Then Return (False, 256, Array.Empty(Of Double)())
                    Dim hop = br.ReadInt32()
                    Dim avgF0 = br.ReadDouble()
                    br.ReadBytes(16) ' reserved
                    Dim count = br.ReadInt32()
                    If count <= 0 OrElse count > 500000 Then Return (False, 256, Array.Empty(Of Double)())
                    Dim f0Arr(count - 1) As Double
                    For i = 0 To count - 1
                        If fs.Position + 16 > fs.Length Then Exit For
                        f0Arr(i) = br.ReadDouble()
                        br.ReadDouble() ' amp
                    Next
                    Return (True, If(hop > 0, hop, 256), f0Arr)
                End Using
            Catch
                Return (False, 256, Array.Empty(Of Double)())
            End Try
        End Function

        Private Shared Function GetFlagValue(flags As String, name As String, defaultValue As Integer) As Integer
            If String.IsNullOrWhiteSpace(flags) Then Return defaultValue
            Dim m = Regex.Match(flags, Regex.Escape(name) & "(-?\d+)")
            Dim val As Integer
            If m.Success AndAlso Integer.TryParse(m.Groups(1).Value, NumberStyles.Integer, CultureInfo.InvariantCulture, val) Then
                Return val
            End If
            Return defaultValue
        End Function

        ''' <summary>
        ''' Self-contained WAV reader supporting PCM 8/16/24/32-bit and IEEE float 32-bit.
        ''' Mixes to mono and linearly resamples to 44,100 Hz if needed.
        ''' </summary>
        Private Shared Function LoadWavMono44100(path As String) As Single()
            Try
                Using fs = File.OpenRead(path), br As New BinaryReader(fs)
                    If fs.Length < 44 Then Return Array.Empty(Of Single)()
                    Dim riff = Encoding.ASCII.GetString(br.ReadBytes(4))
                    br.ReadInt32() ' size
                    Dim wave = Encoding.ASCII.GetString(br.ReadBytes(4))
                    If riff <> "RIFF" OrElse wave <> "WAVE" Then Return Array.Empty(Of Single)()

                    Dim audioFormat As Short = 1
                    Dim channels As Short = 1
                    Dim sampleRate As Integer = TargetSampleRate
                    Dim bitsPerSample As Short = 16
                    Dim dataBytes As Byte() = Nothing

                    While fs.Position + 8 <= fs.Length
                        Dim chunkId = Encoding.ASCII.GetString(br.ReadBytes(4))
                        Dim chunkSize = br.ReadInt32()
                        If chunkSize < 0 OrElse fs.Position + chunkSize > fs.Length Then Exit While
                        If chunkId = "fmt " Then
                            audioFormat = br.ReadInt16()
                            channels = br.ReadInt16()
                            sampleRate = br.ReadInt32()
                            br.ReadInt32() ' byteRate
                            br.ReadInt16() ' blockAlign
                            bitsPerSample = br.ReadInt16()
                            If chunkSize > 16 Then br.ReadBytes(chunkSize - 16)
                        ElseIf chunkId = "data" Then
                            dataBytes = br.ReadBytes(chunkSize)
                        Else
                            br.ReadBytes(chunkSize)
                        End If
                        If (chunkSize And 1) = 1 AndAlso fs.Position < fs.Length Then br.ReadByte()
                    End While

                    If dataBytes Is Nothing OrElse channels <= 0 OrElse bitsPerSample <= 0 Then Return Array.Empty(Of Single)()
                    Dim bytesPerSample = bitsPerSample \ 8
                    Dim frameSize = bytesPerSample * channels
                    Dim frameCount = dataBytes.Length \ Math.Max(1, frameSize)
                    Dim mono(Math.Max(0, frameCount - 1)) As Single

                    For i = 0 To frameCount - 1
                        Dim sum = 0.0F
                        For ch = 0 To channels - 1
                            Dim off = i * frameSize + ch * bytesPerSample
                            Dim s = 0.0F
                            If audioFormat = 3 AndAlso bitsPerSample = 32 Then
                                s = BitConverter.ToSingle(dataBytes, off)
                            ElseIf bitsPerSample = 16 Then
                                s = BitConverter.ToInt16(dataBytes, off) / 32768.0F
                            ElseIf bitsPerSample = 24 Then
                                Dim v = CInt(dataBytes(off)) Or (CInt(dataBytes(off + 1)) << 8) Or (CInt(CSByte(dataBytes(off + 2))) << 16)
                                s = v / 8388608.0F
                            ElseIf bitsPerSample = 32 Then
                                s = BitConverter.ToInt32(dataBytes, off) / 2147483648.0F
                            ElseIf bitsPerSample = 8 Then
                                s = (dataBytes(off) - 128) / 128.0F
                            End If
                            sum += s
                        Next
                        mono(i) = sum / channels
                    Next

                    If sampleRate = TargetSampleRate OrElse sampleRate <= 0 Then Return mono
                    Dim outLen = Math.Max(1, CInt(Math.Round(mono.Length * (TargetSampleRate / CDbl(sampleRate)))))
                    Dim resampled(outLen - 1) As Single
                    Dim stepRatio = (mono.Length - 1) / CDbl(Math.Max(1, outLen - 1))
                    For i = 0 To outLen - 1
                        Dim p = i * stepRatio
                        Dim i0 = CInt(Math.Floor(p))
                        Dim i1 = Math.Min(mono.Length - 1, i0 + 1)
                        Dim f = CSng(p - i0)
                        resampled(i) = mono(i0) * (1.0F - f) + mono(i1) * f
                    Next
                    Return resampled
                End Using
            Catch
                Return Array.Empty(Of Single)()
            End Try
        End Function

        Private Shared Sub WriteMono16Wav(path As String, samples As Double(), sampleRate As Integer)
            Using fs = File.Create(path), bw As New BinaryWriter(fs)
                Dim dataSize = samples.Length * 2
                bw.Write(Encoding.ASCII.GetBytes("RIFF"))
                bw.Write(36 + dataSize)
                bw.Write(Encoding.ASCII.GetBytes("WAVE"))
                bw.Write(Encoding.ASCII.GetBytes("fmt "))
                bw.Write(16)
                bw.Write(CShort(1))
                bw.Write(CShort(1))
                bw.Write(sampleRate)
                bw.Write(sampleRate * 2)
                bw.Write(CShort(2))
                bw.Write(CShort(16))
                bw.Write(Encoding.ASCII.GetBytes("data"))
                bw.Write(dataSize)
                For i = 0 To samples.Length - 1
                    Dim v = Math.Clamp(samples(i), -1.0, 1.0)
                    bw.Write(CShort(Math.Round(v * 32767.0)))
                Next
            End Using
        End Sub
    End Class
End Namespace
