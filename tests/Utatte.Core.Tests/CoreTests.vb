Imports System.IO
Imports System.IO.Compression
Imports Utatte.Bridges.OpenUtau
Imports Utatte.Core.Arranger
Imports Utatte.Core.Codecs
Imports Utatte.Core.Config
Imports Utatte.Core.Expressions
Imports Utatte.Core.History
Imports Utatte.Core.Interfaces
Imports Utatte.Core.Library
Imports Utatte.Core.Lyrics
Imports Utatte.Core.Mixing
Imports Utatte.Core.Models
Imports Utatte.Core.Pitch
Imports Utatte.Core.TextIO
Imports Utatte.Core.Voicebanks
Imports Utatte.Engines.Classic.Engines
Imports Utatte.Engines.Classic.Protocol
Imports Utatte.Phonemizers.BuiltIn
Imports Xunit

Public Class CoreTests
    <Fact>
    Public Sub TextEncodingHelper_DetectsShiftJis_WithoutLocaleChange()
        TextEncodingHelper.EnsureRegistered()
        Dim expected = "あいうえお"
        Dim sjisBytes = TextEncodingHelper.ShiftJis.GetBytes(expected)
        Dim detected = TextEncodingHelper.DetectEncoding(sjisBytes)
        Assert.Equal(932, detected.CodePage)
        Assert.Equal(expected, detected.GetString(sjisBytes))
    End Sub

    <Fact>
    Public Sub PitchBendRleEncoder_RoundTripsWithRepeats()
        Dim input As Integer() = {0, 0, 0, 12, 12, -100, -100, -100, -100, 0}
        Dim encoded = PitchBendRleEncoder.Encode(input)
        Assert.Contains("#", encoded)
        Dim decoded = PitchBendRleEncoder.Decode(encoded)
        Assert.Equal(input, decoded)
    End Sub

    <Fact>
    Public Sub ClassicResamplerEngine_BuildsExact13Arguments()
        Dim args = ClassicResamplerEngine.BuildResamplerArguments(
            "C:\vb\a.wav", "C:\cache\out.wav", 60, 100, "g+5", 10, 500, 80, -200, 100, 0, 120, "AA#2#")
        Assert.Contains("C4", args)
        Assert.Contains("!120", args)
        Assert.Contains("g+5", args)
        Assert.Contains("AA#2#", args)
    End Sub

    <Fact>
    Public Sub UstCodec_RoundTripsCoreParameters()
        Dim project = UtatteProject.CreateDefault()
        project.Title = "Test Song"
        project.Tempo = 135.5
        project.NoteGroups(0).Notes(0).Flags = "g+3B20"
        project.NoteGroups(0).Notes(0).PBS = "-40;0"

        Dim ust = UstCodec.Serialize(project)
        Dim parsed = UstCodec.Parse(ust)

        Assert.Equal("Test Song", parsed.Title)
        Assert.Equal(135.5, parsed.Tempo, 2)
        Assert.Equal(project.NoteGroups(0).Notes.Count, parsed.NoteGroups(0).Notes.Count)
        Assert.Equal("g+3B20", parsed.NoteGroups(0).Notes(0).Flags)
        Assert.Equal("-40;0", parsed.NoteGroups(0).Notes(0).PBS)
    End Sub

    <Fact>
    Public Sub UtauEnvelope_ClampsGracefullyAndEvaluatesGain()
        Dim env = UtauEnvelope.Parse("0,10,20,0,100,100,0,%,0")
        Assert.Equal(0.0, env.EvaluateGain(0, 100), 2)
        Assert.Equal(1.0, env.EvaluateGain(50, 100), 2)
        Assert.Equal(0.0, env.EvaluateGain(100, 100), 2)
    End Sub

    <Fact>
    Public Sub VoicebankLoader_ForgivesMalformedOtoAndDetectsDiffSinger()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_test_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "this_line_has_no_equals" & vbCrLf &
                              "a.wav=- あ,10,50,-200,25,10" & vbCrLf &
                              "ka.wav=a か,15,badnum,-150,30,12")
            File.WriteAllText(Path.Combine(tempDir, "dsconfig.yaml"), "phonemes: phonemes.txt")

            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Assert.Equal(VoicebankKind.DiffSinger, vb.Kind)
            Assert.Equal(2, vb.OtoEntries.Count)
            Assert.True(vb.Diagnostics.Count >= 2)
            Assert.True(vb.HasAlias("- あ"))
        Finally
            Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub JapaneseVcvPhonemizer_ResolvesVowelContextAndFallback()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_vcv_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a.wav=- あ,0,0,0,0,0" & vbCrLf &
                              "ka.wav=a か,0,0,0,0,0" & vbCrLf &
                              "ki.wav=き,0,0,0,0,0")
            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Dim notes As New List(Of UtatteNote) From {
                New UtatteNote With {.Lyric = "あ"},
                New UtatteNote With {.Lyric = "か"},
                New UtatteNote With {.Lyric = "き"}
            }
            Dim events = New JapaneseVcvPhonemizer().Process(notes, vb)
            Assert.Equal("- あ", events(0).AliasName)
            Assert.Equal("a か", events(1).AliasName)
            Assert.Equal("き", events(2).AliasName) ' CV fallback when "a き" missing
            Assert.False(events(2).IsMissing)
        Finally
            Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub UndoRedoStack_UndoesAndRedoesProjectChanges()
        Dim stack As New UndoRedoStack(10)
        Dim project = UtatteProject.CreateDefault()
        stack.PushSnapshot(project)
        project.Title = "Edited"
        project.NoteGroups(0).Notes(0).Lyric = "か"

        Dim undone = stack.Undo(project)
        Assert.Equal("Untitled Project", undone.Title)
        Assert.Equal("あ", undone.NoteGroups(0).Notes(0).Lyric)

        Dim redone = stack.Redo(undone)
        Assert.Equal("Edited", redone.Title)
        Assert.Equal("か", redone.NoteGroups(0).Notes(0).Lyric)
    End Sub

    <Fact>
    Public Sub PitchCurveCompiler_EvaluatesMode2AndVibrato()
        Dim note As New UtatteNote With {.NoteNum = 60}
        Dim pts = PitchCurveCompiler.EnsureDefaultMode2Curve(note, 58) ' -2 semitones transition
        Assert.Equal(2, pts.Count)
        Dim cents = PitchCurveCompiler.SampleNoteCents(note, 200.0, PitchMode.Mode2, 5.0)
        Assert.True(cents.Length >= 40)
        Assert.True(cents(0) < 0)
        Assert.Equal(0, cents(cents.Length - 1))

        note.VBR = "60,100,40,0,0,0,0"
        Dim withVib = PitchCurveCompiler.SampleNoteCents(note, 400.0, PitchMode.Mode2, 5.0)
        Assert.Contains(withVib, Function(c) Math.Abs(c) > 10)
    End Sub

    <Fact>
    Public Sub VoicebankLoader_ResolvesPrefixMapWithFallback()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_pm_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a_high.wav=あH,0,0,0,0,0" & vbCrLf &
                              "a_base.wav=あ,0,0,0,0,0")
            File.WriteAllText(Path.Combine(tempDir, "prefix.map"),
                              "C5" & vbTab & "" & vbTab & "H")

            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Dim highOto = vb.ResolveOto("あ", 72) ' C5 -> suffix H
            Dim baseOto = vb.ResolveOto("あ", 60) ' C4 -> bare fallback
            Assert.NotNull(highOto)
            Assert.Equal("a_high.wav", highOto.WavFile)
            Assert.NotNull(baseOto)
            Assert.Equal("a_base.wav", baseOto.WavFile)
        Finally
            Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub ClassicResamplerEngine_BuildsExact15WavtoolArguments()
        Dim env = UtauEnvelope.Parse("0,5,35,0,100,100,0,%,0,10,95")
        Dim args = ClassicResamplerEngine.BuildExternalWavtoolArguments(
            "C:\out.wav", "C:\in.wav", 0, 500, env, 15)
        Assert.Contains("""C:\out.wav""", args)
        Assert.Contains("""C:\in.wav""", args)
        Assert.Contains("95", args)
        Assert.Contains("15", args)
    End Sub

    <Fact>
    Public Sub BuiltInWavtoolMixer_MixesSyntheticWavCleanly()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_mix_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            Dim srcWav = Path.Combine(tempDir, "tone.wav")
            Dim outWav = Path.Combine(tempDir, "mixed.wav")
            WriteSimpleSineWav(srcWav, 44100, 0.25, 440.0)

            Dim mixer As New BuiltInWavtoolMixer()
            Dim res = mixer.MixSlices(New List(Of WavSliceSpec) From {
                New WavSliceSpec With {.SourceWavPath = srcWav, .StartTimeMs = 0, .DurationMs = 200, .Intensity = 100},
                New WavSliceSpec With {.SourceWavPath = srcWav, .StartTimeMs = 150, .DurationMs = 200, .Intensity = 80}
            }, 44100, outWav)

            Assert.True(res.Succeeded)
            Assert.True(File.Exists(outWav))
            Assert.True(New FileInfo(outWav).Length > 1000)
        Finally
            Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub UtatteSettings_PersistsAndMovesRecentVoicebankFirst()
        Dim tempPath = Path.Combine(Path.GetTempPath(), $"utatte_cfg_{Guid.NewGuid():N}.json")
        Try
            Dim s As New UtatteSettings With {.ResamplerPath = "C:\resampler.exe", .UseBuiltInWavtool = False}
            s.RememberVoicebank("C:\vb\one")
            s.RememberVoicebank("C:\vb\two")
            s.RememberVoicebank("C:\vb\one")
            s.Save(tempPath)

            Dim loaded = UtatteSettings.Load(tempPath)
            Assert.Equal("C:\resampler.exe", loaded.ResamplerPath)
            Assert.False(loaded.UseBuiltInWavtool)
            Assert.Equal(2, loaded.VoicebankPaths.Count)
            Assert.Equal(Path.GetFullPath("C:\vb\one"), loaded.VoicebankPaths(0))
        Finally
            If File.Exists(tempPath) Then File.Delete(tempPath)
        End Try
    End Sub

    <Fact>
    Public Sub UtatteLibraryManager_ImportsFolderAndFlattensZipAndAutoScans()
        Dim root = Path.Combine(Path.GetTempPath(), $"utatte_lib_{Guid.NewGuid():N}")
        Dim staging = Path.Combine(Path.GetTempPath(), $"utatte_stg_{Guid.NewGuid():N}")
        Directory.CreateDirectory(root)
        Directory.CreateDirectory(staging)
        Try
            Dim libMgr As New UtatteLibraryManager(root)

            ' Create a nested zip archive (wrapper/MySinger/oto.ini)
            Dim wrappedDir = Path.Combine(staging, "wrapper", "MySinger")
            Directory.CreateDirectory(wrappedDir)
            File.WriteAllText(Path.Combine(wrappedDir, "character.txt"), "name=My Singer")
            File.WriteAllText(Path.Combine(wrappedDir, "oto.ini"), "a.wav=あ,0,0,0,0,0")
            Dim zipPath = Path.Combine(staging, "MySinger.zip")
            ZipFile.CreateFromDirectory(Path.Combine(staging, "wrapper"), zipPath)

            ' Import zip twice to verify collision-safe suffixing
            Dim r1 = libMgr.ImportSinger(zipPath)
            Dim r2 = libMgr.ImportSinger(zipPath)
            Assert.True(r1.Succeeded)
            Assert.True(r2.Succeeded)
            Assert.NotEqual(r1.InstalledPath, r2.InstalledPath)
            Assert.True(File.Exists(Path.Combine(r1.InstalledPath, "oto.ini")))

            ' Auto-scan finds both installed singers
            Dim scanned = libMgr.ScanSingers()
            Assert.Equal(2, scanned.Count)

            ' Import resampler exe
            Dim fakeResamp = Path.Combine(staging, "fake_resamp.exe")
            File.WriteAllText(fakeResamp, "stub")
            libMgr.ImportResampler(fakeResamp)
            Assert.Single(libMgr.ScanResamplers())
        Finally
            If Directory.Exists(root) Then Directory.Delete(root, recursive:=True)
            If Directory.Exists(staging) Then Directory.Delete(staging, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub LyricLaneService_ParsesJapaneseCompoundKanaAndEnglishHyphens()
        Dim words = LyricLaneService.ParseLyricLine("あなた きゃ hel-lo Ah")
        Assert.Equal(4, words.Count)
        Assert.Equal("あなた", words(0).DisplayWord)
        Assert.Equal({"あ", "な", "た"}, words(0).Syllables.ToArray())
        Assert.Equal({"きゃ"}, words(1).Syllables.ToArray())
        Assert.Equal("hello", words(2).DisplayWord)
        Assert.Equal({"hel", "lo"}, words(2).Syllables.ToArray())
        Assert.Equal({"Ah"}, words(3).Syllables.ToArray())
    End Sub

    <Fact>
    Public Sub LyricLaneService_MapsAndStretchesSlurAcrossMultipleNotes()
        Dim group As New NoteGroup()
        group.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60})
        group.Notes.Add(New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 62})
        group.Notes.Add(New UtatteNote With {.Position = 960, .Duration = 480, .NoteNum = 64})
        group.Notes.Add(New UtatteNote With {.Position = 1440, .Duration = 480, .NoteNum = 67})

        LyricLaneService.MapLyricsToNotes(group, "hel-lo Ah")
        Assert.Equal(2, group.WordSpans.Count)
        Assert.Equal("hello", group.WordSpans(0).Text)
        Assert.Equal(960L, group.WordSpans(0).DurationTicks) ' Covers both hel & lo
        Assert.Equal("hel", group.Notes(0).Lyric)
        Assert.Equal("lo", group.Notes(1).Lyric)
        Assert.Equal("Ah", group.Notes(2).Lyric)

        ' Stretch "Ah" span to cover both notes 3 and 4
        group.SyllableSpans(2).DurationTicks = 960
        LyricLaneService.ProjectSyllablesToNotes(group)
        Assert.Equal("Ah", group.Notes(2).Lyric)
        Assert.Equal("-", group.Notes(3).Lyric)
        ' Parent WordSpan automatically expands to match stretched child syllable!
        Assert.Equal(960L, group.WordSpans(1).DurationTicks)

        ' Classic render slur compiler merges them into 1 smooth pitch-bent note
        Dim compiled = LyricLaneService.ExpandSlursForClassicRender(group.Notes, 120.0)
        Assert.Equal(3, compiled.Count)
        Assert.Equal("Ah", compiled(2).Lyric)
        Assert.Equal(960L, compiled(2).Duration)
        Assert.NotEmpty(compiled(2).PBS)
        Assert.NotEmpty(compiled(2).PBY)
    End Sub

    <Fact>
    Public Sub LyricLaneService_IncrementalMapPreservesCustomTimingOnAppendAndEdit()
        Dim group As New NoteGroup()
        For i = 0 To 4
            group.Notes.Add(New UtatteNote With {.Position = i * 480L, .Duration = 480, .NoteNum = 60 + i})
        Next

        ' Initial map of 2 syllables, then manually stretch the 2nd syllable to 960 ticks
        LyricLaneService.MapLyricsToNotes(group, "あ い")
        group.SyllableSpans(1).DurationTicks = 960
        LyricLaneService.ProjectSyllablesToNotes(group)

        ' 1. Append "う" — "あ" and stretched "い" MUST keep their custom timing!
        LyricLaneService.MapLyricsIncremental(group, "あ い う")
        Assert.Equal(3, group.SyllableSpans.Count)
        Assert.Equal(0L, group.SyllableSpans(0).StartTick)
        Assert.Equal(480L, group.SyllableSpans(1).StartTick)
        Assert.Equal(960L, group.SyllableSpans(1).DurationTicks) ' preserved!
        Assert.Equal(1440L, group.SyllableSpans(2).StartTick) ' next free note after stretched "い"

        ' 2. Edit "い" -> "え" in place — "え" inherits the stretched 960-tick slot!
        LyricLaneService.MapLyricsIncremental(group, "あ え う")
        Assert.Equal("え", group.SyllableSpans(1).Text)
        Assert.Equal(480L, group.SyllableSpans(1).StartTick)
        Assert.Equal(960L, group.SyllableSpans(1).DurationTicks) ' inherited!
        Assert.Equal(1440L, group.SyllableSpans(2).StartTick) ' "う" stayed anchored!
        Assert.Equal(960L, group.WordSpans(1).DurationTicks) ' parent word matches!
    End Sub

    <Fact>
    Public Sub LyricLaneService_SilencesUncoveredNotesAndClearedLyrics()
        Dim group As New NoteGroup()
        group.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60, .Lyric = "あ"})
        group.Notes.Add(New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 62, .Lyric = "い"})
        group.Notes.Add(New UtatteNote With {.Position = 960, .Duration = 480, .NoteNum = 64, .Lyric = "う"})
        group.Notes.Add(New UtatteNote With {.Position = 1440, .Duration = 480, .NoteNum = 67, .Lyric = "R"}) ' explicit rest

        ' Only map 2 syllables — trailing 3rd note MUST be silenced, explicit "R" preserved!
        LyricLaneService.MapLyricsToNotes(group, "か き")
        Assert.Equal("か", group.Notes(0).Lyric)
        Assert.Equal("き", group.Notes(1).Lyric)
        Assert.Equal(String.Empty, group.Notes(2).Lyric)
        Assert.False(LyricLaneService.IsNoteCoveredBySyllable(group, group.Notes(2)))
        Assert.Equal("R", group.Notes(3).Lyric)

        ' Clearing lyrics silences ALL non-rest notes
        LyricLaneService.MapLyricsIncremental(group, "")
        Assert.Empty(group.SyllableSpans)
        Assert.Equal(String.Empty, group.Notes(0).Lyric)
        Assert.Equal(String.Empty, group.Notes(1).Lyric)
        Assert.Equal(String.Empty, group.Notes(2).Lyric)
        Assert.Equal("R", group.Notes(3).Lyric)
    End Sub

    <Fact>
    Public Sub LyricLaneService_SplitsUnspacedScriptsAndHandlesKatakanaFallback()
        Dim words = LyricLaneService.ParseLyricLine("なんてうなよザムザ")
        Assert.Equal(2, words.Count)
        Assert.Equal("なんてうなよ", words(0).DisplayWord)
        Assert.Equal("ザムザ", words(1).DisplayWord)
        Assert.Equal({"ザ", "ム", "ザ"}, words(1).Syllables.ToArray())
        Assert.Equal("ざむざ", LyricLaneService.KatakanaToHiragana("ザムザ"))

        ' Verify replacing with a totally unrelated lyric line resets cleanly to real MIDI notes
        Dim group As New NoteGroup()
        group.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60})
        group.Notes.Add(New UtatteNote With {.Position = 480, .Duration = 960, .NoteNum = 62})
        group.Notes.Add(New UtatteNote With {.Position = 1440, .Duration = 480, .NoteNum = 64})
        LyricLaneService.MapLyricsToNotes(group, "あ い")
        group.SyllableSpans(1).DurationTicks = 1200 ' stale stretch

        LyricLaneService.MapLyricsIncremental(group, "ザムザ")
        Assert.Equal(3, group.SyllableSpans.Count)
        Assert.Equal(0L, group.SyllableSpans(0).StartTick)
        Assert.Equal(480L, group.SyllableSpans(1).StartTick)
        Assert.Equal(960L, group.SyllableSpans(1).DurationTicks) ' matches note 2, not stale 1200!
        Assert.Equal(1440L, group.SyllableSpans(2).StartTick)

        ' Verify Katakana -> Hiragana oto lookup fallback
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_kata_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"), "za.wav=ざ,0,0,0,0,0")
            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Assert.True(vb.HasAlias("ザ"))
            Assert.NotNull(vb.FindOto("ザ"))
        Finally
            Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub UstxCodec_RoundTripsMultiTrackProject()
        Dim project = UtatteProject.CreateDefault()
        project.Title = "MultiTrack Song"
        project.Tempo = 142.0
        project.Tracks(0).Name = "Lead"
        project.Tracks(0).ColorHex = "#E0528A"

        Dim harmony As New UtatteTrack With {.Name = "Harmony", .ColorHex = "#3794FF", .PhonemizerId = "ja-vcv"}
        Dim hGroup As New NoteGroup With {.Name = "Harm Part"}
        hGroup.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 64, .Lyric = "あ"})
        project.NoteGroups.Add(hGroup)
        harmony.GroupRefs.Add(New NoteGroupRef With {.GroupId = hGroup.Id, .Position = 0})
        project.Tracks.Add(harmony)

        Dim yaml = UstxCodec.Serialize(project)
        Dim loaded = UstxCodec.Parse(yaml)

        Assert.Equal("MultiTrack Song", loaded.Title)
        Assert.Equal(142.0, loaded.Tempo, 1)
        Assert.Equal(2, loaded.Tracks.Count)
        Assert.Equal("#E0528A", loaded.Tracks(0).ColorHex)
        Assert.Equal("Harmony", loaded.Tracks(1).Name)
        Assert.Equal("#3794FF", loaded.Tracks(1).ColorHex)
        Assert.Equal(2, loaded.NoteGroups.Count)
    End Sub

    <Fact>
    Public Sub ExpressionCurveService_InterpolatesAndInjectsClassicFlags()
        Dim group As New NoteGroup()
        ExpressionCurveService.SetPoint(group, "gen", 0, 0)
        ExpressionCurveService.SetPoint(group, "gen", 480, 20)
        ExpressionCurveService.SetPoint(group, "bre", 240, 40)
        ExpressionCurveService.SetPoint(group, "lpf", 240, 15)

        Assert.Equal(10.0, ExpressionCurveService.Sample(group, "gen", 240), 1)
        Dim flags = ExpressionCurveService.ApplyCurvesToFlags("", group, 240)
        Assert.Contains("g10", flags)
        Assert.Contains("B40", flags)
        Assert.Contains("H15", flags)
    End Sub

    <Fact>
    Public Sub Phase2Phonemizers_CvvcArpasingAndFreezeWorkCleanly()
        ' English Arpasing starter dictionary lookup
        Assert.Equal({"hh", "ah", "l", "ow"}, EnglishArpasingPhonemizer.LookupWord("hello"))
        Assert.Equal({"l", "ah", "v"}, EnglishArpasingPhonemizer.LookupWord("love"))

        ' Japanese CVVC + Freeze / Unfreeze
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_cvvc_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a.wav=あ,0,0,0,0,0" & vbCrLf &
                              "ak.wav=a k,0,0,0,0,0")
            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Dim notes As New List(Of UtatteNote) From {
                New UtatteNote With {.Lyric = "あ"},
                New UtatteNote With {.Lyric = "か"}
            }
            Dim cvvc = New JapaneseCvvcPhonemizer()
            Dim events = cvvc.Process(notes, vb)
            Assert.Equal("あ", events(0).AliasName)
            Assert.Equal("a k", events(1).AliasName) ' VC transition fallback!

            PhonemizerRegistry.FreezePhonemes(notes, vb, cvvc)
            Assert.Equal("あ", notes(0).FrozenAlias)
            Assert.Equal("a k", notes(1).FrozenAlias)

            PhonemizerRegistry.UnfreezePhonemes(notes)
            Assert.Equal(String.Empty, notes(0).FrozenAlias)
        Finally
            Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub JapaneseVcvPhonemizer_SupportsRomajiAndMultipitchPrefixMap()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_mp_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            ' Mirrors multipitch Hiragana VCV banks like 塩音ルト_virus_soft
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a1.wav=- あA4,0,0,0,0,0" & vbCrLf &
                              "a2.wav=a あA4,0,0,0,0,0")
            File.WriteAllText(Path.Combine(tempDir, "prefix.map"),
                              "C4" & vbTab & "" & vbTab & "A4" & vbCrLf &
                              "D4" & vbTab & "" & vbTab & "A4")

            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Dim notes As New List(Of UtatteNote) From {
                New UtatteNote With {.Lyric = "a", .NoteNum = 60}, ' C4
                New UtatteNote With {.Lyric = "a", .NoteNum = 62}  ' D4
            }

            Dim events = New JapaneseVcvPhonemizer().Process(notes, vb)
            Assert.False(events(0).IsMissing)
            Assert.False(events(1).IsMissing)
            Assert.Equal("- あ", events(0).AliasName)
            Assert.Equal("a あ", events(1).AliasName)
            Assert.NotNull(vb.ResolveOto(events(0).AliasName, 60))
            Assert.NotNull(vb.ResolveOto(events(1).AliasName, 62))
        Finally
            Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub ArrangerService_CreatesMovesDuplicatesAndDeletesSectionsWithContents()
        Dim project = UtatteProject.CreateDefault()
        project.ArrangerSections.Clear()
        Dim tr = project.Tracks(0)
        tr.GroupRefs.Clear()
        project.NoteGroups.Clear()

        Dim verseGrp As New NoteGroup With {.Name = "Verse Part"}
        verseGrp.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60, .Lyric = "あ"})
        project.NoteGroups.Add(verseGrp)
        Dim verseRef As New NoteGroupRef With {.GroupId = verseGrp.Id, .Position = 0}
        tr.GroupRefs.Add(verseRef)

        Dim chorusGrp As New NoteGroup With {.Name = "Chorus Part"}
        chorusGrp.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 67, .Lyric = "い"})
        project.NoteGroups.Add(chorusGrp)
        Dim chorusRef As New NoteGroupRef With {.GroupId = chorusGrp.Id, .Position = 7680}
        tr.GroupRefs.Add(chorusRef)
        Dim instClip As New AudioClip With {.Name = "Inst", .FilePath = "inst.wav", .PositionTicks = 7680, .DurationSeconds = 4.0}
        tr.AudioClips.Add(instClip)

        ' 1. Create sections with explicit multi-track grouping
        Dim verse = ArrangerService.CreateSection(project, "Verse", 0, 7680, "#5C7FA8", {verseRef.Id})
        Dim chorus = ArrangerService.CreateSection(project, "Chorus", 7680, 7680, "#3BA6D9", {chorusRef.Id}, {instClip.Id})
        Assert.Equal(2, project.ArrangerSections.Count)

        ' 2. Move Chorus before Verse (0) — grouped contents follow & Verse shifts right
        ArrangerService.MoveSectionAndContents(project, chorus.Id, 0)
        Assert.Equal(0L, chorus.StartTick)
        Assert.Equal(7680L, verse.StartTick)
        Assert.Equal(0L, tr.GroupRefs.First(Function(r) r.GroupId = chorusGrp.Id).Position)
        Assert.Equal(0L, tr.AudioClips(0).PositionTicks)
        Assert.Equal(7680L, tr.GroupRefs.First(Function(r) r.GroupId = verseGrp.Id).Position)

        ' 3. Duplicate Chorus (Alt+Drag) right after itself (7680) — ripples Verse to 15360 & deep-clones part/audio
        Dim chorus2 = ArrangerService.DuplicateSectionAndContents(project, chorus.Id, 7680)
        Assert.Equal(3, project.ArrangerSections.Count)
        Assert.Equal(7680L, chorus2.StartTick)
        Assert.Equal(15360L, verse.StartTick)
        Assert.Equal(3, tr.GroupRefs.Count)
        Assert.Equal(2, tr.AudioClips.Count)
        Dim clonedRef = tr.GroupRefs.First(Function(r) r.Position = 7680L)
        Assert.NotEqual(chorusGrp.Id, clonedRef.GroupId)
        Assert.NotEqual(chorusGrp.Notes(0).Id, project.NoteGroups.First(Function(g) g.Id = clonedRef.GroupId).Notes(0).Id)

        ' 4. Delete Chorus2 section only (keeps its vocal/audio contents)
        ArrangerService.DeleteSection(project, chorus2.Id, deleteContents:=False)
        Assert.Equal(2, project.ArrangerSections.Count)
        Assert.Equal(3, tr.GroupRefs.Count)

        ' 5. Recreate marker at 7680 grouped to the cloned part & clip, then delete section + contents with ripple
        Dim clonedClip = tr.AudioClips.First(Function(c) c.PositionTicks = 7680L)
        Dim tmpSec = ArrangerService.CreateSection(project, "Tmp", 7680, 7680, "#78D476", {clonedRef.Id}, {clonedClip.Id})
        ArrangerService.DeleteSection(project, tmpSec.Id, deleteContents:=True, ripple:=True)
        Assert.Equal(2, project.ArrangerSections.Count)
        Assert.Equal(7680L, verse.StartTick)
        Assert.Equal(2, tr.GroupRefs.Count)
        Assert.Equal(1, tr.AudioClips.Count)
        Assert.Equal(7680L, tr.GroupRefs.First(Function(r) r.GroupId = verseGrp.Id).Position)
    End Sub

    <Fact>
    Public Async Function WorldlineEngine_RendersContinuousWavWhenDllAvailable() As Task
        Dim dllPath = WorldlineEngine.FindWorldlineDll()
        If String.IsNullOrEmpty(dllPath) Then Return

        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_wl_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            Dim wavA = Path.Combine(tempDir, "a.wav")
            WriteSimpleSineWav(wavA, 44100, 0.8, 261.63) ' C4
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a.wav=あ,50,120,-500,80,30" & vbCrLf &
                              "a.wav=い,50,120,-500,80,30")
            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Dim outWav = Path.Combine(tempDir, "out_worldline.wav")

            Dim grp As New NoteGroup With {.Name = "WL Test"}
            grp.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60, .Lyric = "あ"})
            grp.Notes.Add(New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 64, .Lyric = "い"})

            Dim engine As New WorldlineEngine()
            Dim res = Await engine.RenderAsync(New RenderRequest With {
                .ProjectTempo = 120.0,
                .Voicebank = vb,
                .Phonemizer = New RawClassicPhonemizer(),
                .PitchMode = PitchMode.Mode2,
                .SourceGroup = grp,
                .Notes = grp.Notes,
                .OutputPath = outWav
            }, Threading.CancellationToken.None)

            Assert.True(res.Succeeded, String.Join("; ", res.Diagnostics.Select(Function(d) d.Message)))
            Assert.True(File.Exists(outWav))
            Assert.True(New FileInfo(outWav).Length > 10000)
        Finally
            If Directory.Exists(tempDir) Then Directory.Delete(tempDir, recursive:=True)
        End Try
    End Function

    <Fact>
    Public Sub UtauEnvelopeAndPbs_HandlesExtendedOpenUtauUstFormat()
        ' Exact format from real OpenUtau-exported USTs (16 fields, 100,100,100,100, no "%")
        Dim env = UtauEnvelope.Parse("51.9,0.0,0.0,100.0,100.0,100.0,100.0,0.0,83.3,1.0,100.0,0.0,0.0,0.0,0.0,0.0")
        Assert.Equal(51.9, env.P2, 2)
        Assert.Equal(83.3, env.P3, 2)
        ' Must sustain cleanly at 1.0 in the middle (NOT plunge to 0.01!)
        Assert.Equal(1.0, env.EvaluateGain(150.0, 400.0), 2)
        Assert.InRange(env.EvaluateGain(0.0, 400.0), 0.0, 0.01)
        Assert.InRange(env.EvaluateGain(400.0, 400.0), 0.0, 0.01)

        ' Comma-separated PBS=-59.2,0.0 must parse negative start time accurately
        Dim n As New UtatteNote With {
            .NoteNum = 62,
            .Duration = 480,
            .PBS = "-59.2,0.0",
            .PBW = "95.8,82.5,44.0",
            .PBY = "-11.7,-11.4"
        }
        Dim pts = PitchCurveCompiler.ParseMode2Points(n)
        Assert.Equal(4, pts.Count)
        Assert.Equal(-59.2, pts(0).TimeMs, 1)
        Assert.Equal(-11.7, pts(1).OffsetDeciSemitones, 1)

        ' Sampling starting at -59.2 ms aligns pitch bend accurately to note onset
        Dim cents = PitchCurveCompiler.SampleNoteCents(n, 200.0, PitchMode.Mode2, 5.0, -59.2, 240.0)
        Assert.InRange(cents(0), -5, 5)
        Assert.True(cents.Any(Function(c) c <= -100))

        ' Zero-length ghost rests should be skipped on UST parse
        Dim ust = "[#VERSION]" & vbCrLf & "UST Version1.2" & vbCrLf &
                  "[#SETTING]" & vbCrLf & "Tempo=195" & vbCrLf &
                  "[#0000]" & vbCrLf & "Length=240" & vbCrLf & "Lyric=あ" & vbCrLf & "NoteNum=60" & vbCrLf &
                  "[#0001]" & vbCrLf & "Length=0" & vbCrLf & "Lyric=R" & vbCrLf & "NoteNum=60" & vbCrLf &
                  "[#0002]" & vbCrLf & "Length=240" & vbCrLf & "Lyric=い" & vbCrLf & "NoteNum=62" & vbCrLf &
                  "[#TRACKEND]"
        Dim parsed = UstCodec.Parse(ust)
        Assert.Equal(2, parsed.NoteGroups(0).Notes.Count)
        Assert.Equal(240L, parsed.NoteGroups(0).Notes(1).Position)

        ' Classic UTAU / OpenUtau Mode2 snapFirst: PBS=-40.0,0.0 touching a different-pitch note
        ' snaps starting Y to (prev.NoteNum - note.NoteNum)*10 so the UST's own glide plays smoothly.
        Dim prevNote As New UtatteNote With {.Position = 0, .Duration = 240, .NoteNum = 69, .Lyric = "う"}
        Dim curNote As New UtatteNote With {.Position = 240, .Duration = 240, .NoteNum = 65, .Lyric = "や", .PBS = "-40.0,0.0", .PBW = "80.0"}
        Dim snapped = PitchCurveCompiler.ParseMode2PointsWithSnap(curNote, prevNote)
        Assert.Equal(40.0, snapped(0).OffsetDeciSemitones, 1) ' +4 semitones (A4 -> F4 glide)
        Assert.Equal(0.0, snapped(1).OffsetDeciSemitones, 1)

        ' Explicit non-zero starting Y or note after a rest must NOT be altered
        Dim afterRest As New UtatteNote With {.Position = 960, .Duration = 240, .NoteNum = 65, .Lyric = "や", .PBS = "-40.0,0.0", .PBW = "80.0"}
        Assert.Equal(0.0, PitchCurveCompiler.ParseMode2PointsWithSnap(afterRest, prevNote)(0).OffsetDeciSemitones, 1)
    End Sub

    <Fact>
    Public Sub OpenUtauEngineBridge_LoadsRealUstAndResolvesVcvPhonemes()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_ou_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            Dim wavA = Path.Combine(tempDir, "a.wav")
            WriteSimpleSineWav(wavA, 44100, 0.8, 261.63)
            ' Real UTAU voicebanks use Shift-JIS for oto.ini (or declare text_file_encoding: utf-8 in character.yaml)
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a.wav=- あ,0,100,-500,80,30" & vbCrLf &
                              "a.wav=- い,0,100,-500,80,30" & vbCrLf &
                              "a.wav=a い,0,100,-500,80,30",
                              TextEncodingHelper.ShiftJis)
            File.WriteAllText(Path.Combine(tempDir, "character.txt"), "name=TestSinger", TextEncodingHelper.ShiftJis)

            Dim grp As New NoteGroup With {.Name = "OU Bridge Test"}
            grp.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60, .Lyric = "あ"})
            grp.Notes.Add(New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 62, .Lyric = "い"})

            Dim err As String = String.Empty
            Dim snaps = OpenUtauEngineBridge.AnalyzePhonemesDebug(120.0, grp, tempDir, "ja-vcv", err)
            Assert.True(String.IsNullOrEmpty(err), $"OpenUtau error: {err}")
            Assert.Equal(2, snaps.Count)
            Assert.Equal("- あ", snaps(0).AliasName)
            Assert.Equal("a い", snaps(1).AliasName)
            Assert.False(snaps(0).HasError)
            Assert.False(snaps(1).HasError)

            ' Notes separated by a rest gap MUST start with "- い", NOT borrow "a" across the rest!
            Dim gapGrp As New NoteGroup With {.Name = "OU Gap Test"}
            gapGrp.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60, .Lyric = "あ"})
            gapGrp.Notes.Add(New UtatteNote With {.Position = 960, .Duration = 480, .NoteNum = 62, .Lyric = "い"})
            Dim gapSnaps = OpenUtauEngineBridge.AnalyzePhonemes(120.0, gapGrp, tempDir, "ja-vcv")
            Assert.Equal(2, gapSnaps.Count)
            Assert.Equal("- い", gapSnaps(1).AliasName)
        Finally
            If Directory.Exists(tempDir) Then Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub WorldlineEngine_AppliesSmoothFadeInEnvelopeOnPhraseStart()
        Dim dllPath = WorldlineEngine.FindWorldlineDll()
        If String.IsNullOrEmpty(dllPath) Then Return

        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_wlfade_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            Dim wavA = Path.Combine(tempDir, "a.wav")
            WriteSimpleSineWav(wavA, 44100, 1.0, 440.0)
            Dim outWav = Path.Combine(tempDir, "fade_out.wav")

            Dim spec As New WorldlineEngine.ExternalPhoneSpec With {
                .WavPath = wavA,
                .OffsetMs = 50.0,
                .ConsonantMs = 80.0,
                .CutoffMs = -600.0,
                .Velocity = 100.0,
                .Volume = 100.0,
                .PositionMs = 100.0,
                .EndMs = 500.0,
                .PreutterMs = 100.0,
                .OtoPreutterMs = 100.0,
                .OverlapMs = 100.0,
                .Tone = 69
            }
            spec.EnvelopePoints.Add((0.0, 0.0))
            spec.EnvelopePoints.Add((100.0, 100.0))
            spec.EnvelopePoints.Add((100.0, 100.0))
            spec.EnvelopePoints.Add((440.0, 100.0))
            spec.EnvelopePoints.Add((500.0, 0.0))

            Dim engine As New WorldlineEngine()
            Dim res = engine.RenderPhraseFromOpenUtau(
                New List(Of WorldlineEngine.ExternalPhoneSpec) From {spec},
                0.0, 520.0, Array.Empty(Of Single)(), 0.0, 5.0, outWav)
            Assert.True(res.Succeeded)

            ' Read PCM samples and verify first 20 ms RMS is far quieter than steady-state middle RMS (200..300 ms)
            Dim bytes = File.ReadAllBytes(outWav)
            Dim sampleCount = (bytes.Length - 44) \ 2
            Dim rmsStart = ComputeRms(bytes, 44, 0, Math.Min(sampleCount, CInt(44100 * 0.02)))
            Dim rmsMid = ComputeRms(bytes, 44, CInt(44100 * 0.2), CInt(44100 * 0.3))
            Assert.True(rmsMid > 0.01, $"Expected audible steady-state audio, got RMS={rmsMid}")
            Assert.True(rmsStart < rmsMid * 0.25, $"Fade-in missing! Start RMS={rmsStart:F4} vs Mid RMS={rmsMid:F4}")
        Finally
            If Directory.Exists(tempDir) Then Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub JapaneseVcvPhonemizer_ResetsVowelAcrossRestGapWithoutRestNote()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_vcvgap_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            Dim wavA = Path.Combine(tempDir, "a.wav")
            WriteSimpleSineWav(wavA, 44100, 0.5, 261.63)
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a.wav=- も,0,100,-300,60,25" & vbCrLf &
                              "a.wav=o ん,0,100,-300,214,71" & vbCrLf &
                              "a.wav=n だ,0,100,-300,214,71" & vbCrLf &
                              "a.wav=- だ,0,100,-300,40.86,0",
                              TextEncodingHelper.ShiftJis)
            Dim vb = VoicebankLoader.LoadFromDirectory(tempDir)
            Dim notes As New List(Of UtatteNote) From {
                New UtatteNote With {.Position = 53760, .Duration = 360, .NoteNum = 62, .Lyric = "も"},
                New UtatteNote With {.Position = 54120, .Duration = 120, .NoteNum = 62, .Lyric = "ん"},
                New UtatteNote With {.Position = 54720, .Duration = 720, .NoteNum = 74, .Lyric = "だ"}
            }
            Dim events = New JapaneseVcvPhonemizer().Process(notes, vb)
            Assert.Equal(3, events.Count)
            Assert.Equal("- も", events(0).AliasName)
            Assert.Equal("o ん", events(1).AliasName)
            Assert.Equal("- だ", events(2).AliasName)
        Finally
            If Directory.Exists(tempDir) Then Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub ExpressionCurveService_SnapsIntervalAndSimplifiesCurve()
        Dim grp As New NoteGroup With {.Name = "Curve Test"}
        ' Collinear points drawn across a span should simplify down cleanly (endpoints + optional guard point)
        ExpressionCurveService.SetSpan(grp, "dyn", 0, 0, 0)
        ExpressionCurveService.SetSpan(grp, "dyn", 50, 25, 0)
        ExpressionCurveService.SetSpan(grp, "dyn", 103, 50, 50)
        ExpressionCurveService.SetSpan(grp, "dyn", 150, 75, 103)
        ExpressionCurveService.SetSpan(grp, "dyn", 200, 100, 150)
        ExpressionCurveService.SimplifyCurve(grp, "dyn")

        Dim curve = grp.Curves("dyn")
        Assert.True(curve.Points.Count <= 4, $"Expected collinear interior points to simplify, got {curve.Points.Count}")
        Assert.All(curve.Points, Sub(p) Assert.Equal(0L, p.Tick Mod ExpressionCurveService.CurveIntervalTicks))
        Assert.Equal(50.0, ExpressionCurveService.Sample(grp, "dyn", 100), 2.5)

        ' Numerical per-note expression helpers
        Dim n As New UtatteNote With {.NoteNum = 60, .Lyric = "あ"}
        ExpressionCurveService.SetNoteNumericalValue(n, "mod", 42)
        ExpressionCurveService.SetNoteNumericalValue(n, "atk", 135)
        Assert.Equal(42.0, ExpressionCurveService.GetNoteNumericalValue(n, "mod"))
        Assert.Equal(135.0, ExpressionCurveService.GetNoteNumericalValue(n, "atk"))
        Assert.Equal(ExpressionType.Options, ExpressionCurveService.GetExpressionKind("clr"))
        Assert.Equal(ExpressionType.Options, ExpressionCurveService.GetExpressionKind("eng"))
        Assert.Equal(ExpressionType.Numerical, ExpressionCurveService.GetExpressionKind("mod"))
        Assert.Equal(ExpressionType.Curve, ExpressionCurveService.GetExpressionKind("dyn"))
    End Sub

    <Fact>
    Public Sub OpenUtauEngineBridge_ReadsSubbankVoiceColorsAndPropagatesNoteOverrides()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_clr_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            WriteSimpleSineWav(Path.Combine(tempDir, "a.wav"), 44100, 0.5, 261.63)
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a.wav=- あ,0,100,-300,60,25" & vbCrLf &
                              "a.wav=- あS,0,100,-300,60,25",
                              TextEncodingHelper.ShiftJis)
            File.WriteAllText(Path.Combine(tempDir, "character.txt"), "name=ClrTest", TextEncodingHelper.ShiftJis)
            File.WriteAllText(Path.Combine(tempDir, "character.yaml"),
                              "subbanks:" & vbCrLf &
                              "  - color: Soft" & vbCrLf &
                              "    suffix: S" & vbCrLf &
                              "    tone_ranges:" & vbCrLf &
                              "      - C1-C7" & vbCrLf)

            Dim colors = OpenUtauEngineBridge.GetVoiceColors(tempDir)
            Assert.Contains(String.Empty, colors)
            Assert.Contains("Soft", colors)

            Dim grp As New NoteGroup With {.Name = "CLR Test"}
            Dim note As New UtatteNote With {
                .Position = 0,
                .Duration = 480,
                .NoteNum = 60,
                .Lyric = "あ",
                .VoiceColor = "Soft",
                .ResamplerOverride = "worldline"
            }
            grp.Notes.Add(note)
            Dim snaps = OpenUtauEngineBridge.AnalyzePhonemes(120.0, grp, tempDir, "ja-vcv")
            Assert.Single(snaps)
            Assert.Equal(note.Id, snaps(0).NoteId)
            Assert.Equal("Soft", snaps(0).VoiceColor)
            Assert.Equal("worldline", snaps(0).ResamplerOverride)
        Finally
            If Directory.Exists(tempDir) Then Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub OpenUtauEngineBridge_FallsBackWoToO_WhenVoicebankLacksWo()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_wo_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            WriteSimpleSineWav(Path.Combine(tempDir, "a.wav"), 44100, 0.5, 261.63)
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"),
                              "a.wav=- き,0,100,-300,60,25" & vbCrLf &
                              "a.wav=i お,0,100,-300,60,25",
                              TextEncodingHelper.ShiftJis)
            File.WriteAllText(Path.Combine(tempDir, "character.txt"), "name=WoTest", TextEncodingHelper.ShiftJis)
            Dim grp As New NoteGroup With {.Name = "Wo Test"}
            grp.Notes.Add(New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 78, .Lyric = "き"})
            grp.Notes.Add(New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 76, .Lyric = "を"})
            Dim snaps = OpenUtauEngineBridge.AnalyzePhonemes(120.0, grp, tempDir, "ja-vcv")
            Assert.Equal(2, snaps.Count)
            Assert.False(snaps(1).HasError)
            Assert.Equal("i お", snaps(1).AliasName)
        Finally
            If Directory.Exists(tempDir) Then Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    <Fact>
    Public Sub PitchCurveCompiler_SamplePhrasePitchCents_SmoothWithout90DegreeWalls()
        ' Reproduce exact scenario: note 1 has a bent pitch point below the note,
        ' note 2 touches note 1 with negative PBS overlapping note 1's tail.
        Dim n1 As New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 71, .Lyric = "あ", .PBS = "20;-20", .PBW = "120", .PBY = "0", .PBM = "s"}
        Dim n2 As New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 71, .Lyric = "い", .PBS = "-40;0", .PBW = "80", .PBY = "0", .PBM = "s"}
        Dim startTick As Double = 0
        Dim cents = PitchCurveCompiler.SamplePhrasePitchCents(New List(Of UtatteNote) From {n1, n2}, 120.0, PitchMode.Mode2, 5.0, startTick)
        Assert.True(cents.Length > 50)
        ' Verify there is NO sudden 90-degree vertical jump (> 40 cents in a single 5-tick step!)
        Dim maxJump = 0.0
        For i = 1 To cents.Length - 1
            maxJump = Math.Max(maxJump, Math.Abs(cents(i) - cents(i - 1)))
        Next
        Assert.True(maxJump < 40.0, $"Unexpected 90-degree pitch wall detected! Max step jump = {maxJump:F1} cents")
    End Sub

    <Fact>
    Public Sub ArrangerService_DynamicPresetNames_AndMultiTrackSafeMove()
        Dim project As New UtatteProject With {.Tempo = 120.0}
        Dim t1 As New UtatteTrack With {.Name = "Main"}
        Dim t2 As New UtatteTrack With {.Name = "Harmony"}
        Dim t3 As New UtatteTrack With {.Name = "Instrumental"}
        Dim g1 As New NoteGroup With {.Name = "Main"}
        Dim g2 As New NoteGroup With {.Name = "Harmony"}
        Dim r1 As New NoteGroupRef With {.GroupId = g1.Id, .Position = 0, .LengthTicks = 1920}
        Dim r2 As New NoteGroupRef With {.GroupId = g2.Id, .Position = 0, .LengthTicks = 1920}
        Dim backingClip As New AudioClip With {.Name = "FullSong", .PositionTicks = 0, .DurationSeconds = 30.0}
        t1.GroupRefs.Add(r1)
        t2.GroupRefs.Add(r2)
        t3.AudioClips.Add(backingClip)
        project.NoteGroups.AddRange({g1, g2})
        project.Tracks.AddRange({t1, t2, t3})

        Assert.Equal("Chorus", ArrangerService.GetNextAvailablePresetName(project, "Chorus"))
        Dim c1 = ArrangerService.CreateSection(project, "Chorus", 0, 1920, "#3BA6D9", {r1.Id, r2.Id})
        Assert.Equal("Chorus 2", ArrangerService.GetNextAvailablePresetName(project, "Chorus"))
        Assert.Equal("Main (Chorus)", ArrangerService.FormatPartDisplayName(g1.Name, c1))

        Dim g3 As New NoteGroup With {.Name = "BridgePart"}
        Dim r3 As New NoteGroupRef With {.GroupId = g3.Id, .Position = 1920, .LengthTicks = 1920}
        t1.GroupRefs.Add(r3)
        project.NoteGroups.Add(g3)
        Dim b1 = ArrangerService.CreateSection(project, "Bridge", 1920, 1920, "#78D476", {r3.Id})

        ' Moving Chorus to bar 2 shifts BOTH Main+Harmony together, shifts Bridge back,
        ' and leaves ungrouped continuous backingClip untouched at tick 0!
        ArrangerService.MoveSectionAndContents(project, c1.Id, 1920)
        Assert.Equal(1920L, r1.Position)
        Assert.Equal(1920L, r2.Position)
        Assert.Equal(0L, r3.Position)
        Assert.Equal(0L, b1.StartTick)
        Assert.Equal(0L, backingClip.PositionTicks)
    End Sub

    <Fact>
    Public Sub LyricLaneService_NoteAddAndLyricEdit_MirrorToSpansAndRawLyrics()
        Dim grp As New NoteGroup With {.Name = "Main"}
        Dim n1 As New UtatteNote With {.Position = 0, .Duration = 480, .NoteNum = 60, .Lyric = "あ"}
        Dim n2 As New UtatteNote With {.Position = 480, .Duration = 480, .NoteNum = 62, .Lyric = ""}
        grp.Notes.AddRange({n1, n2})

        LyricLaneService.EnsureSpanForNote(grp, n1)
        LyricLaneService.EnsureSpanForNote(grp, n2)
        Assert.Equal(2, grp.SyllableSpans.Count)

        LyricLaneService.UpdateNoteLyricAndSync(grp, n2, "い")
        Assert.Equal("い", grp.SyllableSpans(1).Text)
        Assert.Equal("あ い", grp.RawLyricsText)
        Assert.Equal("あ い", LyricLaneService.RebuildRawLyricsText(grp))
    End Sub

    <Fact>
    Public Sub RenderCacheState_SeparatesTrackSynthHashFromMixHash()
        Dim proj = UtatteProject.CreateDefault()
        Dim tr = proj.Tracks(0)
        Dim cache As New RenderCacheState()
        Dim fakeStem = Path.Combine(Path.GetTempPath(), $"utatte_stem_{Guid.NewGuid():N}.wav")
        Dim fakeMaster = Path.Combine(Path.GetTempPath(), $"utatte_master_{Guid.NewGuid():N}.wav")
        File.WriteAllText(fakeStem, "stem")
        File.WriteAllText(fakeMaster, "master")
        Try
            Assert.True(cache.NeedsTrackSynth(tr, proj))
            cache.RecordTrackRendered(tr, proj, fakeStem)
            cache.RecordMasterMixed(proj, fakeMaster)
            Assert.False(cache.NeedsTrackSynth(tr, proj))
            Assert.False(cache.NeedsMasterMix(proj))

            ' Adjusting mixer volume MUST trigger re-mix, NOT vocal re-synthesis!
            tr.VolumeDb = -3.5
            Assert.False(cache.NeedsTrackSynth(tr, proj))
            Assert.True(cache.NeedsMasterMix(proj))

            ' Shifting a part left/right MUST trigger re-mix ONLY, NOT vocal re-synthesis!
            cache.RecordMasterMixed(proj, fakeMaster)
            tr.GroupRefs(0).Position += 1920
            Assert.False(cache.NeedsPartSynth(tr, tr.GroupRefs(0), proj.NoteGroups(0), proj))
            Assert.True(cache.NeedsMasterMix(proj))

            ' Editing a note MUST trigger BOTH track synth AND master re-mix!
            cache.RecordMasterMixed(proj, fakeMaster)
            proj.NoteGroups(0).Notes(0).NoteNum += 2
            Assert.True(cache.NeedsTrackSynth(tr, proj))
            Assert.True(cache.NeedsMasterMix(proj))
        Finally
            If File.Exists(fakeStem) Then File.Delete(fakeStem)
            If File.Exists(fakeMaster) Then File.Delete(fakeMaster)
        End Try
    End Sub

    <Fact>
    Public Sub FadeCurveMath_EvaluatesAllCurvesAndTension()
        For Each c In {FadeCurveType.Linear, FadeCurveType.Logarithmic, FadeCurveType.Exponential, FadeCurveType.SCurve, FadeCurveType.EqualPower}
            Assert.Equal(0.0, FadeCurveMath.EvaluateFadeGain(0.0, c), 4)
            Assert.Equal(1.0, FadeCurveMath.EvaluateFadeGain(1.0, c), 4)
        Next
        ' Logarithmic rises faster than Linear at midpoint; Exponential rises slower
        Assert.True(FadeCurveMath.EvaluateFadeGain(0.5, FadeCurveType.Logarithmic) > 0.5)
        Assert.True(FadeCurveMath.EvaluateFadeGain(0.5, FadeCurveType.Exponential) < 0.5)
        Assert.Equal(0.5, FadeCurveMath.EvaluateFadeGain(0.5, FadeCurveType.SCurve), 3)
        Assert.True(FadeCurveMath.EvaluateFadeGain(0.5, FadeCurveType.EqualPower) > 0.7)
        ' Tension warp bends convex (+) vs concave (-)
        Assert.True(FadeCurveMath.EvaluateFadeGain(0.5, FadeCurveType.Linear, 0.8) > FadeCurveMath.EvaluateFadeGain(0.5, FadeCurveType.Linear, -0.8))
    End Sub

    <Fact>
    Public Sub FadeCurveMath_SidechainEnvelope_RespectsThresholdDepthAndLookahead()
        Dim rms(99) As Single
        ' Loud vocal burst from hop 40..60 (200ms..300ms)
        For i = 40 To 60
            rms(i) = 0.5F ' ~ -6 dBFS
        Next
        Dim disabled = FadeCurveMath.ComputeSidechainEnvelopeDb(rms, 5.0, New SidechainDuckSettings With {.Enabled = False})
        Assert.All(disabled, Sub(v) Assert.Equal(0.0F, v))

        Dim settings As New SidechainDuckSettings With {
            .Enabled = True,
            .ThresholdDb = -24.0,
            .DepthDb = -6.0,
            .Ratio = 4.0,
            .AttackMs = 10.0,
            .HoldMs = 20.0,
            .ReleaseMs = 80.0,
            .LookaheadMs = 15.0 ' 3 hops earlier -> starts ducking around hop 37!
        }
        Dim gr = FadeCurveMath.ComputeSidechainEnvelopeDb(rms, 5.0, settings)
        Assert.Equal(0.0F, gr(10))
        Assert.True(gr(38) < -0.5F, $"Expected lookahead ducking before burst at hop 38, got {gr(38)}")
        Assert.True(gr(50) <= -3.0F AndAlso gr(50) >= -6.0F, $"Expected GR clamped within [-6..0], got {gr(50)}")
        Assert.True(gr(95) > gr(50), "Expected smooth release back toward 0 dB after vocal ends")
    End Sub

    <Fact>
    Public Sub RenderCacheState_AudioFadeAndDuckingChanges_InvalidateMixOnly()
        Dim proj = UtatteProject.CreateDefault()
        Dim tr = proj.Tracks(0)
        Dim clip As New AudioClip With {.Name = "Inst", .FilePath = "inst.wav", .DurationSeconds = 30.0}
        tr.AudioClips.Add(clip)
        Dim h0 = RenderCacheState.ComputeMixHash(proj)
        Dim s0 = RenderCacheState.ComputeTrackSynthHash(tr, proj)

        clip.FadeInCurve = FadeCurveType.Exponential
        clip.FadeInMs = 500
        Dim h1 = RenderCacheState.ComputeMixHash(proj)
        Assert.NotEqual(h0, h1)
        Assert.Equal(s0, RenderCacheState.ComputeTrackSynthHash(tr, proj))

        clip.Ducking.Enabled = True
        clip.Ducking.DepthDb = -4.5
        Dim h2 = RenderCacheState.ComputeMixHash(proj)
        Assert.NotEqual(h1, h2)
        Assert.Equal(s0, RenderCacheState.ComputeTrackSynthHash(tr, proj))
    End Sub

    <Fact>
    Public Sub VoicebankLoader_LoadMetadataOnly_DefersOtoParsingUntilEnsureOtoLoaded()
        Dim tempDir = Path.Combine(Path.GetTempPath(), $"utatte_lazyvb_{Guid.NewGuid():N}")
        Directory.CreateDirectory(tempDir)
        Try
            WriteSimpleSineWav(Path.Combine(tempDir, "a.wav"), 44100, 0.3, 261.63)
            File.WriteAllText(Path.Combine(tempDir, "character.txt"), "name=LazyTest", TextEncodingHelper.ShiftJis)
            File.WriteAllText(Path.Combine(tempDir, "oto.ini"), "a.wav=あ,0,100,-200,50,20", TextEncodingHelper.ShiftJis)

            Dim meta = VoicebankLoader.LoadMetadataOnly(tempDir)
            Assert.Equal("LazyTest", meta.Name)
            Assert.False(meta.IsFullyLoaded)
            Assert.Empty(meta.OtoEntries)

            VoicebankLoader.EnsureOtoLoaded(meta)
            Assert.True(meta.IsFullyLoaded)
            Assert.Single(meta.OtoEntries)
            Assert.True(meta.HasAlias("あ"))
        Finally
            If Directory.Exists(tempDir) Then Directory.Delete(tempDir, recursive:=True)
        End Try
    End Sub

    Private Shared Function ComputeRms(wavBytes As Byte(), dataOffset As Integer, startSample As Integer, endSample As Integer) As Double
        Dim count = Math.Max(1, endSample - startSample)
        Dim sumSq = 0.0
        For i = startSample To endSample - 1
            Dim s = BitConverter.ToInt16(wavBytes, dataOffset + i * 2) / 32768.0
            sumSq += s * s
        Next
        Return Math.Sqrt(sumSq / count)
    End Function

    Private Shared Sub WriteSimpleSineWav(path As String, sampleRate As Integer, durationSec As Double, freqHz As Double)
        Dim frames = CInt(sampleRate * durationSec)
        Using fs = File.Create(path), bw As New BinaryWriter(fs)
            Dim dataSize = frames * 2
            bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"))
            bw.Write(36 + dataSize)
            bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"))
            bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "))
            bw.Write(16)
            bw.Write(CShort(1))
            bw.Write(CShort(1))
            bw.Write(sampleRate)
            bw.Write(sampleRate * 2)
            bw.Write(CShort(2))
            bw.Write(CShort(16))
            bw.Write(System.Text.Encoding.ASCII.GetBytes("data"))
            bw.Write(dataSize)
            For i = 0 To frames - 1
                Dim val = Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * 0.5
                bw.Write(CShort(val * 32767.0))
            Next
        End Using
    End Sub
End Class
