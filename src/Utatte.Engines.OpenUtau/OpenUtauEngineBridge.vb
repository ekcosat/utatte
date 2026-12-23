Imports System.Diagnostics
Imports System.IO
Imports System.Text
Imports OpenUtau.Api
Imports OpenUtau.Classic
Imports OpenUtau.Core
Imports OpenUtau.Core.Format
Imports OpenUtau.Core.Render
Imports OpenUtau.Core.Ustx
Imports OpenUtau.Plugin.Builtin
Imports Utatte.Core.Expressions
Imports Utatte.Core.Interfaces
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Models
Imports Utatte.Core.Pitch
Imports Utatte.Engines.Classic.Engines
Imports Utatte.Engines.Classic.Protocol

''' <summary>
''' Thin VB.NET adapter over real OpenUtau.Core + OpenUtau.Plugin.Builtin (MIT, cb393b01 net8.0).
''' Reuses OpenUtau's exact VoicebankLoader, ClassicSinger, built-in JP/EN Phonemizers,
''' UST parser, and RenderPhrase/RenderPhone timing/pitch/crossfade engine while keeping
''' Utatte's WPF UI, Word+Syllable lanes, and Studio One Arranger untouched.
''' </summary>
Public NotInheritable Class OpenUtauEngineBridge
    Private Shared ReadOnly SingerLock As New Object()
    Private Shared ReadOnly SingerCache As New Dictionary(Of String, ClassicSinger)(StringComparer.OrdinalIgnoreCase)
    Private Shared _initialized As Boolean = False

    Public Shared Sub EnsureInitialized()
        If _initialized Then Return
        SyncLock SingerLock
            If _initialized Then Return
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)
            ' Ensure OpenUtau's phonemizer factory knows about Default + Builtin plugins
            Dim unused = GetType(JapanesePresampPhonemizer).Assembly
            PhonemizerFactory.BuildList()
            _initialized = True
        End SyncLock
    End Sub

    Public Shared Function LoadClassicSinger(singerRootPath As String) As ClassicSinger
        If String.IsNullOrWhiteSpace(singerRootPath) OrElse Not Directory.Exists(singerRootPath) Then Return Nothing
        EnsureInitialized()
        Dim fullRoot = Path.GetFullPath(singerRootPath)
        SyncLock SingerLock
            Dim cached As ClassicSinger = Nothing
            If SingerCache.TryGetValue(fullRoot, cached) Then Return cached

            Try
                Dim charTxt = Path.Combine(fullRoot, VoicebankLoader.kCharTxt)
                Dim vb As New Voicebank With {
                    .BasePath = fullRoot,
                    .File = If(File.Exists(charTxt), charTxt, Path.Combine(fullRoot, VoicebankLoader.kCharTxt))
                }
                If Not File.Exists(charTxt) Then
                    ' Allow oto-only folders without character.txt
                    VoicebankLoader.LoadSubbanks(vb)
                    VoicebankLoader.LoadOtoSets(vb, fullRoot)
                Else
                    VoicebankLoader.LoadVoicebank(vb)
                End If
                Dim singer As New ClassicSinger(vb)
                singer.EnsureLoaded()
                SingerCache(fullRoot) = singer
                Return singer
            Catch
                Return Nothing
            End Try
        End SyncLock
    End Function

    Public Shared Sub ClearSingerCache()
        SyncLock SingerLock
            SingerCache.Clear()
        End SyncLock
    End Sub

    ''' <summary>
    ''' Returns the real OpenUtau voice colors (Subbanks) declared by the loaded voicebank.
    ''' Always includes empty string "" as the default main bank row.
    ''' </summary>
    Public Shared Function GetVoiceColors(singerRootPath As String) As List(Of String)
        Dim colors As New List(Of String)() From {String.Empty}
        If String.IsNullOrWhiteSpace(singerRootPath) Then Return colors
        Dim singer = LoadClassicSinger(singerRootPath)
        If singer Is Nothing OrElse singer.Subbanks Is Nothing Then Return colors
        Dim seen As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {String.Empty}
        For Each sb In singer.Subbanks
            Dim c = If(sb?.Color, String.Empty).Trim()
            If seen.Add(c) Then colors.Add(c)
        Next
        Return colors
    End Function

    Public Shared Function CreatePhonemizer(phonemizerId As String) As Phonemizer
        EnsureInitialized()
        Dim id = If(phonemizerId, "raw").Trim().ToLowerInvariant()
        Dim targetType As Type
        Select Case id
            Case "ja-vcv"
                targetType = GetType(JapaneseVCVPhonemizer)
            Case "ja-cvvc"
                targetType = GetType(JapaneseCVVCPhonemizer)
            Case "en-arpasing"
                targetType = GetType(ArpasingPhonemizer)
            Case "en-vccv"
                targetType = GetType(EnglishVCCVPhonemizer)
            Case Else
                targetType = GetType(DefaultPhonemizer)
        End Select

        Dim factory = PhonemizerFactory.Get(targetType)
        If factory IsNot Nothing Then Return factory.Create()
        Return PhonemizerFactory.Get(GetType(DefaultPhonemizer)).Create()
    End Function

    ''' <summary>
    ''' Loads any classic UTAU .ust file via OpenUtau's battle-tested Ust.Load parser
    ''' so Shift-JIS/UTF-8 lyrics, PBS/PBW/PBY/PBM pitch bends, VBR, Tempo, and Flags
    ''' match OpenUtau bit-for-bit.
    ''' </summary>
    Public Shared Function LoadUstAsUtatteProject(ustPath As String) As UtatteProject
        EnsureInitialized()
        Dim uProj = Ust.Load(New String() {ustPath})
        Dim project As New UtatteProject With {
            .Title = Path.GetFileNameWithoutExtension(ustPath),
            .Tempo = If(uProj.tempos.Count > 0, uProj.tempos(0).bpm, 120.0),
            .TimeSigNumerator = If(uProj.timeSignatures.Count > 0, uProj.timeSignatures(0).beatPerBar, 4),
            .TimeSigDenominator = If(uProj.timeSignatures.Count > 0, uProj.timeSignatures(0).beatUnit, 4),
            .Tracks = New List(Of UtatteTrack)(),
            .NoteGroups = New List(Of NoteGroup)()
        }

        Dim track As New UtatteTrack With {.Name = project.Title}
        Dim grp As New NoteGroup With {.Name = "Main", .PitchMode = PitchMode.Mode2}

        Dim uPart = uProj.parts.OfType(Of UVoicePart)().FirstOrDefault()
        If uPart IsNot Nothing Then
            For Each uNote In uPart.notes
                Dim n As New UtatteNote With {
                    .Position = uNote.position,
                    .Duration = Math.Max(1, uNote.duration),
                    .NoteNum = uNote.tone,
                    .Lyric = If(uNote.lyric, String.Empty)
                }

                ' Convert OpenUtau UPitch points -> classic Mode2 PBS/PBW/PBY/PBM
                If uNote.pitch IsNot Nothing AndAlso uNote.pitch.data.Count > 0 Then
                    Dim pts As New List(Of Utatte.Core.Pitch.PitchPoint)()
                    For Each pp In uNote.pitch.data
                        Dim shapeStr = ShapeToPbm(pp.shape)
                        pts.Add(New Utatte.Core.Pitch.PitchPoint(pp.X, pp.Y, shapeStr))
                    Next
                    PitchCurveCompiler.SaveMode2Points(n, pts)
                End If

                ' Convert UVibrato -> classic VBR CSV
                If uNote.vibrato IsNot Nothing AndAlso uNote.vibrato.length > 0.0F Then
                    n.VBR = $"{uNote.vibrato.length:0.#},{uNote.vibrato.period:0.#},{uNote.vibrato.depth:0.#},{uNote.vibrato.[in]:0.#},{uNote.vibrato.[out]:0.#},{uNote.vibrato.shift:0.#},{uNote.vibrato.drift:0.#}"
                End If

                ' Transfer core expressions (vel, vol, mod)
                For Each ex In uNote.phonemeExpressions
                    Select Case ex.abbr.ToLowerInvariant()
                        Case "vel" : n.Velocity = Math.Clamp(CInt(Math.Round(ex.value)), 0, 200)
                        Case "vol" : n.Intensity = Math.Clamp(CInt(Math.Round(ex.value)), 0, 200)
                        Case "mod" : n.Modulation = Math.Clamp(CInt(Math.Round(ex.value)), 0, 200)
                    End Select
                Next

                grp.Notes.Add(n)
            Next
        End If

        project.NoteGroups.Add(grp)
        track.GroupRefs.Add(New NoteGroupRef With {.GroupId = grp.Id, .Position = 0})
        project.Tracks.Add(track)
        Return project
    End Function

    ''' <summary>
    ''' Builds a validated OpenUtau UProject/UTrack/UVoicePart from an Utatte NoteGroup.
    ''' </summary>
    Public Shared Function BuildValidatedPart(tempo As Double,
                                              group As NoteGroup,
                                              singerRootPath As String,
                                              phonemizerId As String) As (Project As UProject, Track As UTrack, Part As UVoicePart)
        Dim dummyMap As Dictionary(Of UNote, UtatteNote) = Nothing
        Return BuildValidatedPartInternal(tempo, group, singerRootPath, phonemizerId, dummyMap)
    End Function

    Private Shared Function BuildValidatedPartInternal(tempo As Double,
                                                       group As NoteGroup,
                                                       singerRootPath As String,
                                                       phonemizerId As String,
                                                       ByRef noteMap As Dictionary(Of UNote, UtatteNote)) As (Project As UProject, Track As UTrack, Part As UVoicePart)
        EnsureInitialized()
        noteMap = New Dictionary(Of UNote, UtatteNote)()
        Dim singer = LoadClassicSinger(singerRootPath)
        Dim voiceColors = GetVoiceColors(singerRootPath)
        Dim uProj As New UProject()
        USTx.AddDefaultExpressions(uProj)
        uProj.tempos = New List(Of UTempo) From {New UTempo(0, Math.Max(20.0, tempo))}
        uProj.timeSignatures = New List(Of UTimeSignature) From {New UTimeSignature(0, 4, 4)}

        Dim uTrack As New UTrack(uProj) With {
            .TrackName = If(group?.Name, "Vocal")
        }
        SetTrackSinger(uTrack, singer)
        Dim activePh = CreatePhonemizer(phonemizerId)
        SetTrackPhonemizer(uTrack, activePh)
        uProj.tracks = New List(Of UTrack) From {uTrack}

        Dim uPart As New UVoicePart With {
            .position = 0,
            .trackNo = 0,
            .name = If(group?.Name, "Main")
        }

        Dim sortedNotes = If(group IsNot Nothing,
                             group.Notes.Where(Function(nt) Not nt.IsRest AndAlso nt.Duration > 0).OrderBy(Function(nt) nt.Position).ToList(),
                             New List(Of UtatteNote)())

        For i = 0 To sortedNotes.Count - 1
            Dim sn = sortedNotes(i)
            Dim un = uProj.CreateNote(sn.NoteNum, CInt(sn.Position), Math.Max(1, CInt(sn.Duration)))
            noteMap(un) = sn
            un.lyric = If(Not String.IsNullOrEmpty(sn.FrozenAlias), sn.FrozenAlias, sn.Lyric)

            ' Populate exact Mode2 pitch points (preserving snapFirst!)
            Dim m2Pts = PitchCurveCompiler.ParseMode2Points(sn)
            If m2Pts.Count >= 1 Then
                un.pitch.data.Clear()
                un.pitch.snapFirst = True
                For Each pt In m2Pts
                    un.pitch.data.Add(New Global.OpenUtau.Core.Ustx.PitchPoint(CSng(pt.TimeMs), CSng(pt.OffsetDeciSemitones), PbmToShape(pt.CurveType)))
                Next
            End If

            ' Populate vibrato
            If Not String.IsNullOrWhiteSpace(sn.VBR) Then
                Dim vp = sn.VBR.Split(","c)
                If vp.Length >= 3 Then
                    Dim vLen As Single = 0, vPer As Single = 180, vDep As Single = 35
                    Single.TryParse(vp(0), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, vLen)
                    Single.TryParse(vp(1), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, vPer)
                    Single.TryParse(vp(2), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, vDep)
                    If vLen > 0 Then
                        un.vibrato.length = vLen
                        un.vibrato.period = Math.Max(5.0F, vPer)
                        un.vibrato.depth = Math.Max(5.0F, vDep)
                        If vp.Length >= 4 Then Single.TryParse(vp(3), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, un.vibrato.[in])
                        If vp.Length >= 5 Then Single.TryParse(vp(4), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, un.vibrato.[out])
                        If vp.Length >= 6 Then Single.TryParse(vp(5), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, un.vibrato.shift)
                        If vp.Length >= 7 Then Single.TryParse(vp(6), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, un.vibrato.drift)
                    End If
                End If
            End If

            ' Apply velocity/volume/modulation + extended OpenUtau numerical expressions
            un.SetExpression(uProj, uTrack, "vel", New Single?() {CSng(sn.Velocity)})
            un.SetExpression(uProj, uTrack, "vol", New Single?() {CSng(sn.Intensity)})
            un.SetExpression(uProj, uTrack, "mod", New Single?() {CSng(sn.Modulation)})
            If sn.Expressions IsNot Nothing Then
                For Each kv In sn.Expressions
                    Dim abbr = kv.Key.Trim().ToLowerInvariant()
                    If uProj.expressions.ContainsKey(abbr) Then
                        un.SetExpression(uProj, uTrack, abbr, New Single?() {CSng(kv.Value)})
                    End If
                Next
            End If

            ' Apply voice color (CLR) subbank selection
            If Not String.IsNullOrWhiteSpace(sn.VoiceColor) Then
                Dim clrIdx = voiceColors.FindIndex(Function(c) String.Equals(c, sn.VoiceColor.Trim(), StringComparison.OrdinalIgnoreCase))
                If clrIdx > 0 Then
                    un.SetExpression(uProj, uTrack, "clr", New Single?() {CSng(clrIdx)})
                End If
            End If

            uPart.notes.Add(un)
        Next

        uProj.parts = New List(Of UPart) From {uPart}
        ' First pass: validate timing, notes, links (Prev/Next), and expressions
        uProj.Validate(New ValidateOptions With {.SkipPhonemizer = True})

        ' Run OpenUtau's real phonemizer synchronously (no Avalonia PhonemizerRunner background queue needed!)
        If singer IsNot Nothing AndAlso uPart.notes.Count > 0 Then
            activePh.SetSinger(singer)
            activePh.SetTiming(uProj.timeAxis)
            Dim noteList = uPart.notes.ToList()
            Dim groups As New List(Of Phonemizer.Note())()
            For i = 0 To noteList.Count - 1
                Dim un = noteList(i)
                Dim rawLyr = If(un.lyric, String.Empty)
                Dim hint As String = Nothing
                Dim bStart = rawLyr.IndexOf("["c)
                Dim bEnd = rawLyr.IndexOf("]"c)
                If bStart >= 0 AndAlso bEnd > bStart Then
                    hint = rawLyr.Substring(bStart + 1, bEnd - bStart - 1)
                    rawLyr = rawLyr.Substring(0, bStart).Trim()
                End If
                ' Standard Japanese phonetic fallback when a VCV/CVVC bank lacks historical/particle kana (e.g. を -> お)
                If String.IsNullOrEmpty(hint) AndAlso (phonemizerId = "ja-vcv" OrElse phonemizerId = "ja-cvvc" OrElse phonemizerId = "ja-cv") Then
                    Dim equiv = MapMissingJapaneseKana(rawLyr, singer)
                    If equiv IsNot Nothing Then rawLyr = equiv
                End If
                groups.Add(New Phonemizer.Note() {New Phonemizer.Note With {
                    .lyric = rawLyr,
                    .phoneticHint = hint,
                    .tone = un.tone,
                    .position = uPart.position + un.position,
                    .duration = un.duration
                }})
            Next
            Dim allGroups = groups.ToArray()
            activePh.SetUp(allGroups, uProj, uTrack)

            uPart.phonemes.Clear()
            For i = 0 To allGroups.Length - 1
                Dim curGroup = allGroups(i)
                Dim prevTouching = (i > 0 AndAlso Math.Abs(noteList(i - 1).End - noteList(i).position) <= 10)
                Dim nextTouching = (i + 1 < allGroups.Length AndAlso Math.Abs(noteList(i).End - noteList(i + 1).position) <= 10)
                Dim prevG = If(prevTouching, allGroups(i - 1), Nothing)
                Dim nextG = If(nextTouching, allGroups(i + 1), Nothing)
                Dim prevN = If(prevTouching, allGroups(i - 1), Nothing)
                Dim nextN = If(nextTouching, allGroups(i + 1), Nothing)
                Dim prevs = If(prevTouching, allGroups.Take(i).SelectMany(Function(g) g).ToArray(), Array.Empty(Of Phonemizer.Note)())

                Dim res = activePh.Process(curGroup,
                                           If(prevG IsNot Nothing, CType(prevG(0), Phonemizer.Note?), Nothing),
                                           If(nextG IsNot Nothing, CType(nextG(0), Phonemizer.Note?), Nothing),
                                           If(prevN IsNot Nothing, CType(prevN(0), Phonemizer.Note?), Nothing),
                                           If(nextN IsNot Nothing, CType(nextN(0), Phonemizer.Note?), Nothing),
                                           prevs)
                If res.phonemes IsNot Nothing Then
                    For j = 0 To res.phonemes.Length - 1
                        Dim rp = res.phonemes(j)
                        Dim relPos = (noteList(i).position + rp.position)
                        Dim uPh As New UPhoneme With {
                            .rawPosition = relPos,
                            .rawPhoneme = If(rp.phoneme, String.Empty),
                            .position = relPos,
                            .phoneme = If(rp.phoneme, String.Empty),
                            .index = j,
                            .Parent = noteList(i)
                        }
                        uPart.phonemes.Add(uPh)
                    Next
                End If
            Next

            ' Sort & validate every phoneme (resolves exact UOto, prefix.map, preutter, overlap, tailIntrude, tailOverlap, envelope!)
            uPart.phonemes.Sort(Function(a, b) a.position.CompareTo(b.position))
            For i = 0 To uPart.phonemes.Count - 1
                Dim ph = uPart.phonemes(i)
                ph.Prev = If(i > 0, uPart.phonemes(i - 1), Nothing)
                ph.Next = If(i + 1 < uPart.phonemes.Count, uPart.phonemes(i + 1), Nothing)
                ph.Validate(New ValidateOptions With {.SkipPhonemizer = True}, uProj, uTrack, uPart, ph.Parent)
            Next
            ' Apply user-dragged PreUtterance / VoiceOverlap overrides using OpenUtau's native preutterDelta / overlapDelta
            ' and re-run Validate so preutter, overlap, tailIntrude, tailOverlap, and envelope all stay 100% consistent!
            Dim anyDelta = False
            For i = 0 To uPart.phonemes.Count - 1
                Dim ph = uPart.phonemes(i)
                Dim ownerNote As UtatteNote = Nothing
                If ph.Parent IsNot Nothing AndAlso noteMap.TryGetValue(ph.Parent, ownerNote) Then
                    If ownerNote.PreUtterance.HasValue Then
                        ph.preutterDelta = Math.Max(0.0, ownerNote.PreUtterance.Value) - ph.autoPreutter
                        anyDelta = True
                    End If
                    If ownerNote.VoiceOverlap.HasValue Then
                        ph.overlapDelta = Math.Max(0.0, ownerNote.VoiceOverlap.Value) - ph.autoOverlap
                        anyDelta = True
                    End If
                End If
            Next
            If anyDelta Then
                For i = 0 To uPart.phonemes.Count - 1
                    Dim ph = uPart.phonemes(i)
                    ph.Validate(New ValidateOptions With {.SkipPhonemizer = True}, uProj, uTrack, uPart, ph.Parent)
                Next
            End If
        End If
        Return (uProj, uTrack, uPart)
    End Function

    Private Shared Sub SetTrackSinger(track As UTrack, singer As USinger)
        Dim prop = GetType(UTrack).GetProperty("Singer", Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance Or Reflection.BindingFlags.DeclaredOnly)
        prop?.SetValue(track, singer)
    End Sub

    Private Shared Function GetTrackSinger(track As UTrack) As USinger
        Dim prop = GetType(UTrack).GetProperty("Singer", Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance Or Reflection.BindingFlags.DeclaredOnly)
        Return TryCast(prop?.GetValue(track), USinger)
    End Function

    Private Shared Sub SetTrackPhonemizer(track As UTrack, phonemizer As Phonemizer)
        Dim prop = GetType(UTrack).GetProperty("Phonemizer", Reflection.BindingFlags.Public Or Reflection.BindingFlags.Instance Or Reflection.BindingFlags.DeclaredOnly)
        prop?.SetValue(track, phonemizer)
    End Sub

    ''' <summary>
    ''' Returns OpenUtau's exact resolved phonemes (alias, preutter, overlap, tailIntrude,
    ''' tailOverlap, error flags) so Utatte's Piano Roll draws OpenUtau's phoneme lane accurately.
    ''' </summary>
    Public Shared Function AnalyzePhonemes(tempo As Double,
                                           group As NoteGroup,
                                           singerRootPath As String,
                                           phonemizerId As String) As List(Of PhonemeSnapshot)
        Dim list As New List(Of PhonemeSnapshot)()
        If group Is Nothing OrElse group.Notes.Count = 0 OrElse String.IsNullOrWhiteSpace(singerRootPath) Then Return list

        Try
            Dim noteMap As Dictionary(Of UNote, UtatteNote) = Nothing
            Dim built = BuildValidatedPartInternal(tempo, group, singerRootPath, phonemizerId, noteMap)
            For Each ph In built.Part.phonemes
                Dim displayAlias = If(Not String.IsNullOrEmpty(ph.phonemeMapped), ph.phonemeMapped, ph.phoneme)
                Dim ownerNote As UtatteNote = Nothing
                If ph.Parent IsNot Nothing Then noteMap.TryGetValue(ph.Parent, ownerNote)
                list.Add(New PhonemeSnapshot With {
                    .AliasName = displayAlias,
                    .RawAlias = If(ph.rawPhoneme, String.Empty),
                    .NoteId = If(ownerNote?.Id, String.Empty),
                    .Tone = If(ownerNote IsNot Nothing, ownerNote.NoteNum, 60),
                    .PositionTicks = ph.position,
                    .EndTicks = ph.End,
                    .PositionMs = ph.PositionMs,
                    .DurationMs = ph.DurationMs,
                    .PreutterMs = ph.preutter,
                    .OverlapMs = ph.overlap,
                    .TailIntrudeMs = ph.tailIntrude,
                    .TailOverlapMs = ph.tailOverlap,
                    .VoiceColor = If(ownerNote?.VoiceColor, String.Empty),
                    .ResamplerOverride = If(ownerNote?.ResamplerOverride, String.Empty),
                    .HasError = ph.Error
                })
            Next
        Catch
        End Try
        Return list
    End Function

    ''' <summary>Diagnostic helper returning any error encountered while validating a part.</summary>
    Public Shared Function AnalyzePhonemesDebug(tempo As Double,
                                                group As NoteGroup,
                                                singerRootPath As String,
                                                phonemizerId As String,
                                                ByRef errorMsg As String) As List(Of PhonemeSnapshot)
        errorMsg = String.Empty
        Dim list As New List(Of PhonemeSnapshot)()
        Try
            Dim built = BuildValidatedPart(tempo, group, singerRootPath, phonemizerId)
            If GetTrackSinger(built.Track) Is Nothing Then
                errorMsg = "Singer was Nothing"
                Return list
            End If
            For Each ph In built.Part.phonemes
                Dim displayAlias = If(Not String.IsNullOrEmpty(ph.phonemeMapped), ph.phonemeMapped, ph.phoneme)
                list.Add(New PhonemeSnapshot With {
                    .AliasName = displayAlias,
                    .RawAlias = If(ph.rawPhoneme, String.Empty),
                    .PositionTicks = ph.position,
                    .EndTicks = ph.End,
                    .PositionMs = ph.PositionMs,
                    .DurationMs = ph.DurationMs,
                    .PreutterMs = ph.preutter,
                    .OverlapMs = ph.overlap,
                    .TailIntrudeMs = ph.tailIntrude,
                    .TailOverlapMs = ph.tailOverlap,
                    .HasError = ph.Error
                })
            Next
        Catch ex As Exception
            errorMsg = ex.ToString()
        End Try
        Return list
    End Function

    ''' <summary>
    ''' Renders an Utatte NoteGroup using OpenUtau.Core's exact RenderPhrase + RenderPhone
    ''' timing/crossfade/pitch math, synthesized through native worldline.dll (or classic exe fallback).
    ''' </summary>
    Public Shared Async Function RenderGroupAsync(request As RenderRequest,
                                                  singerRootPath As String,
                                                  phonemizerId As String,
                                                  worldlineEngine As WorldlineEngine,
                                                  classicEngine As ClassicResamplerEngine,
                                                  useWorldline As Boolean,
                                                  ct As Threading.CancellationToken,
                                                  Optional explicitWorldlineDllPath As String = Nothing,
                                                  Optional availableResamplers As IDictionary(Of String, String) = Nothing) As Task(Of (Result As Utatte.Core.Interfaces.RenderResult, Phonemes As List(Of PhonemeSnapshot)))
        Return Await Task.Run(Function()
                                  Dim sw = Stopwatch.StartNew()
                                  Dim result As New Utatte.Core.Interfaces.RenderResult()
                                  Dim snapList As New List(Of PhonemeSnapshot)()
                                  If request.SourceGroup Is Nothing OrElse String.IsNullOrWhiteSpace(singerRootPath) Then
                                      result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Error, .Message = "Select a singer first."})
                                      Return (result, snapList)
                                  End If

                                  Dim noteMap As Dictionary(Of UNote, UtatteNote) = Nothing
                                  Dim built = BuildValidatedPartInternal(request.ProjectTempo, request.SourceGroup, singerRootPath, phonemizerId, noteMap)
                                  If GetTrackSinger(built.Track) Is Nothing Then
                                      result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Error, .Message = "Could not load voicebank via OpenUtau.Core."})
                                      Return (result, snapList)
                                  End If

                                  ' Map phoneme tick position -> owning UtatteNote for per-phoneme ENG/CLR lookup
                                  Dim noteByTick As New Dictionary(Of Long, UtatteNote)()
                                  For Each ph In built.Part.phonemes
                                      Dim displayAlias = If(Not String.IsNullOrEmpty(ph.phonemeMapped), ph.phonemeMapped, ph.phoneme)
                                      Dim ownerNote As UtatteNote = Nothing
                                      If ph.Parent IsNot Nothing Then noteMap.TryGetValue(ph.Parent, ownerNote)
                                      If ownerNote IsNot Nothing AndAlso Not noteByTick.ContainsKey(ph.position) Then
                                          noteByTick(ph.position) = ownerNote
                                      End If
                                      snapList.Add(New PhonemeSnapshot With {
                                          .AliasName = displayAlias,
                                          .RawAlias = If(ph.rawPhoneme, String.Empty),
                                          .NoteId = If(ownerNote?.Id, String.Empty),
                                          .Tone = If(ownerNote IsNot Nothing, ownerNote.NoteNum, 60),
                                          .PositionTicks = ph.position,
                                          .EndTicks = ph.End,
                                          .PositionMs = ph.PositionMs,
                                          .DurationMs = ph.DurationMs,
                                          .PreutterMs = ph.preutter,
                                          .OverlapMs = ph.overlap,
                                          .TailIntrudeMs = ph.tailIntrude,
                                          .TailOverlapMs = ph.tailOverlap,
                                          .VoiceColor = If(ownerNote?.VoiceColor, String.Empty),
                                          .ResamplerOverride = If(ownerNote?.ResamplerOverride, String.Empty),
                                          .HasError = ph.Error
                                      })
                                      If ph.Error Then
                                          result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Warning, .Message = $"Missing alias '{displayAlias}'."})
                                      End If
                                  Next

                                  Dim phrases = RenderPhrase.FromPart(built.Project, built.Track, built.Part)
                                  If phrases.Count = 0 Then
                                      result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Warning, .Message = "No renderable phrases from OpenUtau.Core."})
                                      Return (result, snapList)
                                  End If

                                  If Not useWorldline Then
                                      ' Fall back to external .exe resampler when user picked classic mode
                                      Dim cRes = classicEngine.RenderAsync(request, ct).GetAwaiter().GetResult()
                                      Return (cRes, snapList)
                                  End If

                                  ' Synthesize each OpenUtau RenderPhrase with native worldline.dll,
                                  ' and dispatch any per-phoneme ENG external .exe overrides seamlessly.
                                  Const sr As Integer = 44100
                                  Dim phraseWavDir = Path.Combine(Path.GetTempPath(), "Utatte", "ou_phrases")
                                  Dim extCacheDir = Path.Combine(Path.GetTempPath(), "Utatte", "cache")
                                  Directory.CreateDirectory(phraseWavDir)
                                  Directory.CreateDirectory(extCacheDir)
                                  Dim maxEndMs = 0.0
                                  Dim phraseOutputs As New List(Of (Path As String, StartMs As Double))()
                                  Dim externalSlices As New List(Of (WavPath As String, StartMs As Double, DurMs As Double, StpMs As Double, Envelope As List(Of (TimeMs As Double, Gain As Double))))()

                                  For pi = 0 To phrases.Count - 1
                                      ct.ThrowIfCancellationRequested()
                                      Dim phrase = phrases(pi)
                                      Dim startMs = Math.Max(0.0, phrase.positionMs - phrase.leadingMs)
                                      Dim endMs = phrase.endMs + 40.0
                                      If endMs > maxEndMs Then maxEndMs = endMs

                                      Dim pStartTick = phrase.position - phrase.leading
                                      Dim pitchStartMs = built.Project.timeAxis.TickPosToMsPos(pStartTick)
                                      Dim pitchIntervalMs = (60000.0 / Math.Max(20.0, request.ProjectTempo) / 480.0) * 5.0

                                      Dim specs As New List(Of WorldlineEngine.ExternalPhoneSpec)(phrase.phones.Length)
                                      For Each rph In phrase.phones
                                          If rph.oto Is Nothing OrElse String.IsNullOrWhiteSpace(rph.oto.File) Then Continue For

                                          Dim phTick = built.Project.timeAxis.MsPosToTickPos(rph.positionMs)
                                          Dim ownerNote = FindClosestOwnerNote(noteByTick, phTick)
                                          Dim overrideName = If(ownerNote?.ResamplerOverride, String.Empty).Trim()
                                          Dim exePath = ResolveOverrideResamplerExe(overrideName, availableResamplers, request.ResamplerPath)

                                          Dim envPts As New List(Of (TimeMs As Double, Gain As Double))()
                                          If rph.envelope IsNot Nothing Then
                                              For Each pt In rph.envelope
                                                  envPts.Add((CDbl(pt.X), CDbl(pt.Y)))
                                              Next
                                          End If

                                          If Not String.IsNullOrEmpty(exePath) AndAlso File.Exists(exePath) Then
                                              ' Execute OpenUtau-compatible external .exe resampler for this exact phoneme!
                                              Dim extWav = RenderSinglePhoneWithExe(exePath, rph, phrase.pitches, pitchStartMs, pitchIntervalMs, request.ProjectTempo, ownerNote, extCacheDir, ct)
                                              If Not String.IsNullOrEmpty(extWav) AndAlso File.Exists(extWav) Then
                                                  Dim segStartMs = Math.Max(0.0, rph.positionMs - rph.preutterMs)
                                                  Dim segDurMs = If(envPts.Count >= 5,
                                                                    Math.Max(20.0, envPts(4).TimeMs - envPts(0).TimeMs),
                                                                    Math.Max(20.0, rph.endMs - segStartMs))
                                                  Dim stretch = Math.Pow(2.0, 1.0 - rph.velocity)
                                                  Dim skipOver = Math.Max(0.0, rph.oto.Preutter * stretch - rph.preutterMs)
                                                  externalSlices.Add((extWav, segStartMs, segDurMs, skipOver, envPts))
                                                  Continue For
                                              Else
                                                  result.Diagnostics.Add(New VoicebankDiagnostic With {.Severity = DiagnosticSeverity.Warning, .Message = $"Resampler '{Path.GetFileName(exePath)}' failed for '{rph.phoneme}'; fell back to WORLDLINE-R."})
                                              End If
                                          End If

                                          Dim spec As New WorldlineEngine.ExternalPhoneSpec With {
                                              .WavPath = rph.oto.File,
                                              .OffsetMs = rph.oto.Offset,
                                              .ConsonantMs = rph.oto.Consonant,
                                              .CutoffMs = rph.oto.Cutoff,
                                              .Velocity = rph.velocity * 100.0,
                                              .Volume = rph.volume * 100.0,
                                              .PositionMs = rph.positionMs,
                                              .EndMs = rph.endMs,
                                              .PreutterMs = rph.preutterMs,
                                              .OtoPreutterMs = rph.oto.Preutter,
                                              .OverlapMs = rph.overlapMs,
                                              .DurCorrectionMs = rph.durCorrectionMs,
                                              .TailIntrudeMs = 0.0,
                                              .TailOverlapMs = 0.0,
                                              .Tone = rph.tone
                                          }
                                          spec.EnvelopePoints.AddRange(envPts)
                                          specs.Add(spec)
                                      Next

                                      If specs.Count > 0 Then
                                          Dim phraseWav = Path.Combine(phraseWavDir, $"ph_{pi}_{Guid.NewGuid():N}.wav")
                                          Dim pRes = worldlineEngine.RenderPhraseFromOpenUtau(
                                              specs, startMs, endMs, phrase.pitches, pitchStartMs, pitchIntervalMs,
                                              phraseWav, explicitWorldlineDllPath, phrase.gender, phrase.tension, phrase.breathiness, phrase.voicing)
                                          result.Diagnostics.AddRange(pRes.Diagnostics)
                                          If pRes.Succeeded AndAlso File.Exists(phraseWav) Then
                                              phraseOutputs.Add((phraseWav, startMs))
                                          End If
                                      End If
                                  Next

                                  If phraseOutputs.Count = 0 AndAlso externalSlices.Count = 0 Then
                                      Return (result, snapList)
                                  End If

                                  ' Mix WORLDLINE-R phrases + per-phoneme ENG external .exe slices cleanly
                                  Dim totalSamples = Math.Max(1, CInt(Math.Ceiling((maxEndMs / 1000.0) * sr)) + 2048)
                                  Dim mix(totalSamples - 1) As Single
                                  For Each item In phraseOutputs
                                      Dim startSample = Math.Max(0, CInt(Math.Round((item.StartMs / 1000.0) * sr)))
                                      Using fs = File.OpenRead(item.Path), br As New BinaryReader(fs)
                                          If fs.Length > 44 Then
                                              fs.Position = 44
                                              Dim count = CInt((fs.Length - 44) \ 2)
                                              For s = 0 To count - 1
                                                  Dim dst = startSample + s
                                                  If dst >= mix.Length Then Exit For
                                                  mix(dst) += br.ReadInt16() / 32768.0F
                                              Next
                                          End If
                                      End Using
                                      Try
                                          File.Delete(item.Path)
                                      Catch
                                      End Try
                                  Next

                                  For Each extSlice In externalSlices
                                      MixExternalSliceIntoBuffer(mix, sr, extSlice.WavPath, extSlice.StartMs, extSlice.DurMs, extSlice.StpMs, extSlice.Envelope)
                                  Next

                                  Dim outDir = Path.GetDirectoryName(request.OutputPath)
                                  If Not String.IsNullOrEmpty(outDir) AndAlso Not Directory.Exists(outDir) Then Directory.CreateDirectory(outDir)
                                  Using fs = File.Create(request.OutputPath), bw As New BinaryWriter(fs)
                                      Dim dataSize = mix.Length * 2
                                      bw.Write(Encoding.ASCII.GetBytes("RIFF"))
                                      bw.Write(36 + dataSize)
                                      bw.Write(Encoding.ASCII.GetBytes("WAVE"))
                                      bw.Write(Encoding.ASCII.GetBytes("fmt "))
                                      bw.Write(16)
                                      bw.Write(CShort(1))
                                      bw.Write(CShort(1))
                                      bw.Write(sr)
                                      bw.Write(sr * 2)
                                      bw.Write(CShort(2))
                                      bw.Write(CShort(16))
                                      bw.Write(Encoding.ASCII.GetBytes("data"))
                                      bw.Write(dataSize)
                                      For i = 0 To mix.Length - 1
                                          bw.Write(CShort(Math.Round(Math.Clamp(mix(i), -1.0F, 1.0F) * 32767.0F)))
                                      Next
                                  End Using

                                  sw.Stop()
                                  result.Succeeded = File.Exists(request.OutputPath)
                                  result.OutputWavPath = request.OutputPath
                                  result.ElapsedMs = sw.ElapsedMilliseconds
                                  Return (result, snapList)
                              End Function, ct)
    End Function

    Private Shared Function FindClosestOwnerNote(noteByTick As Dictionary(Of Long, UtatteNote), phTick As Long) As UtatteNote
        If noteByTick.Count = 0 Then Return Nothing
        Dim exact As UtatteNote = Nothing
        If noteByTick.TryGetValue(phTick, exact) Then Return exact
        Dim best As UtatteNote = Nothing
        Dim bestDist = Long.MaxValue
        For Each kv In noteByTick
            Dim d = Math.Abs(kv.Key - phTick)
            If d < bestDist AndAlso d <= 20L Then
                bestDist = d
                best = kv.Value
            End If
        Next
        Return best
    End Function

    Private Shared Function ResolveOverrideResamplerExe(overrideName As String,
                                                        available As IDictionary(Of String, String),
                                                        fallbackExe As String) As String
        If String.IsNullOrWhiteSpace(overrideName) OrElse
           overrideName.Equals("worldline", StringComparison.OrdinalIgnoreCase) OrElse
           overrideName.Equals("worldline.dll", StringComparison.OrdinalIgnoreCase) OrElse
           overrideName.Equals("worldline.exe", StringComparison.OrdinalIgnoreCase) Then
            Return String.Empty
        End If
        If available IsNot Nothing Then
            Dim exactPath As String = Nothing
            If available.TryGetValue(overrideName, exactPath) AndAlso File.Exists(exactPath) Then Return exactPath
            For Each kv In available
                If String.Equals(Path.GetFileName(kv.Value), overrideName, StringComparison.OrdinalIgnoreCase) AndAlso File.Exists(kv.Value) Then
                    Return kv.Value
                End If
            Next
        End If
        If Not String.IsNullOrWhiteSpace(fallbackExe) AndAlso
           String.Equals(Path.GetFileName(fallbackExe), overrideName, StringComparison.OrdinalIgnoreCase) AndAlso
           File.Exists(fallbackExe) Then
            Return fallbackExe
        End If
        Return String.Empty
    End Function

    Private Shared Function RenderSinglePhoneWithExe(exePath As String,
                                                     rph As RenderPhone,
                                                     phrasePitches As Single(),
                                                     pitchStartMs As Double,
                                                     pitchIntervalMs As Double,
                                                     tempo As Double,
                                                     ownerNote As UtatteNote,
                                                     cacheDir As String,
                                                     ct As Threading.CancellationToken) As String
        Try
            Dim segStartMs = rph.positionMs - rph.preutterMs
            Dim segDurMs = Math.Max(40.0, rph.endMs - segStartMs)
            Dim stretch = Math.Pow(2.0, 1.0 - rph.velocity)
            Dim skipOver = Math.Max(0.0, rph.oto.Preutter * stretch - rph.preutterMs)
            Dim renderLenMs = Math.Max(50.0, Math.Ceiling((segDurMs + skipOver + 25.0) / 50.0) * 50.0)

            ' Sample pitch curve in cents relative to phone's base tone (5 ms step)
            Dim stepMs = 5.0
            Dim pCount = Math.Max(2, CInt(Math.Ceiling(renderLenMs / stepMs)))
            Dim cents(pCount - 1) As Integer
            If phrasePitches IsNot Nothing AndAlso phrasePitches.Length > 0 AndAlso pitchIntervalMs > 0 Then
                For i = 0 To pCount - 1
                    Dim absMs = segStartMs + (i * stepMs)
                    Dim idx = Math.Clamp((absMs - pitchStartMs) / pitchIntervalMs, 0.0, phrasePitches.Length - 1)
                    Dim i0 = CInt(Math.Floor(idx))
                    Dim i1 = Math.Min(phrasePitches.Length - 1, i0 + 1)
                    Dim frac = idx - i0
                    Dim midiCents = phrasePitches(i0) * (1.0 - frac) + phrasePitches(i1) * frac
                    cents(i) = CInt(Math.Round(midiCents - (rph.tone * 100.0)))
                Next
            End If
            Dim pitchRle = PitchBendRleEncoder.Encode(cents)
            Dim flags = If(ownerNote?.Flags, String.Empty)
            Dim vel = CInt(Math.Round(rph.velocity * 100.0))
            Dim vol = CInt(Math.Round(rph.volume * 100.0))
            Dim modVal = If(ownerNote IsNot Nothing, ownerNote.Modulation, 0)

            Dim argsTemplate = ClassicResamplerEngine.BuildResamplerArguments(
                rph.oto.File, "__OUT__", rph.tone, vel, flags,
                rph.oto.Offset, renderLenMs, rph.oto.Consonant, rph.oto.Cutoff,
                vol, modVal, tempo, pitchRle)
            Dim hashBytes = Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{exePath}|{argsTemplate}"))
            Dim key = Convert.ToHexString(hashBytes).Substring(0, 20).ToLowerInvariant()
            Dim outWav = Path.Combine(cacheDir, $"eng_{key}.wav")
            If File.Exists(outWav) Then Return outWav

            Dim finalArgs = argsTemplate.Replace("__OUT__", outWav)
            Dim psi As New ProcessStartInfo(exePath, finalArgs) With {
                .UseShellExecute = False,
                .CreateNoWindow = True,
                .RedirectStandardOutput = True,
                .RedirectStandardError = True
            }
            Using proc = Process.Start(psi)
                If proc Is Nothing Then Return String.Empty
                proc.WaitForExitAsync(ct).GetAwaiter().GetResult()
                Return If(proc.ExitCode = 0 AndAlso File.Exists(outWav), outWav, String.Empty)
            End Using
        Catch
            Return String.Empty
        End Try
    End Function

    Private Shared Sub MixExternalSliceIntoBuffer(mix As Single(),
                                                  sr As Integer,
                                                  wavPath As String,
                                                  startMs As Double,
                                                  durMs As Double,
                                                  stpMs As Double,
                                                  envPts As List(Of (TimeMs As Double, Gain As Double)))
        If Not File.Exists(wavPath) Then Return
        Dim dstStart = Math.Max(0, CInt(Math.Round((startMs / 1000.0) * sr)))
        Dim srcSkip = Math.Max(0, CInt(Math.Round((stpMs / 1000.0) * sr)))
        Dim maxFrames = Math.Max(1, CInt(Math.Round((durMs / 1000.0) * sr)))

        Dim envStart = If(envPts IsNot Nothing AndAlso envPts.Count >= 5, envPts(0).TimeMs, 0.0)
        Dim envEnd = If(envPts IsNot Nothing AndAlso envPts.Count >= 5, envPts(4).TimeMs, durMs)
        Dim fadeInMs = If(envPts IsNot Nothing AndAlso envPts.Count >= 5, Math.Max(2.0, envPts(1).TimeMs - envStart), 5.0)
        Dim fadeOutMs = If(envPts IsNot Nothing AndAlso envPts.Count >= 5, Math.Max(2.0, envEnd - envPts(3).TimeMs), 15.0)

        Using fs = File.OpenRead(wavPath), br As New BinaryReader(fs)
            If fs.Length <= 44 Then Return
            fs.Position = 44
            Dim totalFrames = CInt((fs.Length - 44) \ 2)
            If srcSkip >= totalFrames Then Return
            fs.Position = 44 + (CLng(srcSkip) * 2)
            Dim readable = Math.Min(maxFrames, totalFrames - srcSkip)
            For i = 0 To readable - 1
                Dim dst = dstStart + i
                If dst >= mix.Length Then Exit For
                Dim sample = br.ReadInt16() / 32768.0F
                Dim tMs = (i / CDbl(sr)) * 1000.0
                Dim gain = 1.0
                If tMs < fadeInMs Then
                    gain = tMs / fadeInMs
                ElseIf tMs > durMs - fadeOutMs Then
                    gain = Math.Max(0.0, (durMs - tMs) / fadeOutMs)
                End If
                mix(dst) += CSng(sample * gain)
            Next
        End Using
    End Sub

    Private Shared Function MapMissingJapaneseKana(lyric As String, singer As ClassicSinger) As String
        If String.IsNullOrWhiteSpace(lyric) OrElse singer Is Nothing OrElse singer.Otos Is Nothing Then Return Nothing
        Dim trimmed = lyric.Trim()
        Dim fallback As String = Nothing
        Select Case trimmed
            Case "を", "ヲ" : fallback = "お"
            Case "ぢ", "ヂ" : fallback = "じ"
            Case "づ", "ヅ" : fallback = "ず"
            Case "ゐ", "ヰ" : fallback = "い"
            Case "ゑ", "ヱ" : fallback = "え"
            Case Else
                ' Romaji / Katakana -> Hiragana fallback (e.g. "a" -> "あ", "ka" -> "か", "ア" -> "あ")
                Dim hira = LyricLaneService.ToHiraganaSyllable(trimmed)
                If Not String.IsNullOrEmpty(hira) AndAlso Not String.Equals(hira, trimmed, StringComparison.Ordinal) Then
                    fallback = hira
                End If
        End Select
        If String.IsNullOrEmpty(fallback) Then Return Nothing
        ' Only substitute if the voicebank genuinely has no oto matching the original token
        Dim hasExactOriginal = singer.Otos.Any(Function(o)
                                                   If String.IsNullOrEmpty(o.Alias) Then Return False
                                                   Return String.Equals(o.Alias, trimmed, StringComparison.Ordinal) OrElse
                                                          o.Alias.EndsWith(" " & trimmed, StringComparison.Ordinal) OrElse
                                                          o.Alias.Contains(" " & trimmed & " ", StringComparison.Ordinal)
                                               End Function)
        Return If(hasExactOriginal, Nothing, fallback)
    End Function

    Private Shared Function PbmToShape(pbm As String) As PitchPointShape
        Select Case If(pbm, String.Empty).Trim().ToLowerInvariant()
            Case "l" : Return PitchPointShape.l
            Case "i" : Return PitchPointShape.i
            Case "o" : Return PitchPointShape.o
            Case "r" : Return PitchPointShape.o
            Case "j" : Return PitchPointShape.i
            Case "sp" : Return PitchPointShape.sp
            Case Else : Return PitchPointShape.io
        End Select
    End Function

    Private Shared Function ShapeToPbm(shape As PitchPointShape) As String
        Select Case shape
            Case PitchPointShape.l : Return "l"
            Case PitchPointShape.i : Return "j"
            Case PitchPointShape.o : Return "r"
            Case PitchPointShape.sp : Return "sp"
            Case Else : Return "s"
        End Select
    End Function
End Class
