Imports System.IO
Imports System.Text.Json
Imports NAudio.Wave
Imports Utatte.Core.Models

Namespace Mixing
    ''' <summary>
    ''' Parameter metadata for built-in and future external (VST3/CLAP) audio effect plugins.
    ''' </summary>
    Public NotInheritable Class FxParameterInfo
        Public Property Key As String = String.Empty
        Public Property DisplayName As String = String.Empty
        Public Property Unit As String = String.Empty
        Public Property Min As Double
        Public Property Max As Double = 1.0
        Public Property DefaultValue As Double
    End Class

    ''' <summary>
    ''' Clean plugin interface so future external VST3/CLAP addons can plug into the
    ''' exact same FX rack, Mix Settings, presets, and routing pipeline as built-in FX.
    ''' </summary>
    Public Interface IAudioEffectPlugin
        ReadOnly Property TypeId As String
        ReadOnly Property Name As String
        ReadOnly Property IoDescription As String
        ReadOnly Property Parameters As IReadOnlyList(Of FxParameterInfo)
        Sub Configure(sampleRate As Integer, values As IDictionary(Of String, Double))
        Sub Reset()
        Sub ProcessStereo(buffer As Single(), offset As Integer, frames As Integer)
    End Interface

    ''' <summary>
    ''' Essential built-in vocal FX only: Gain/Utility, EQ (3-Band), and Reverb.
    ''' Everything else stays out of core and can be imported as addon/external plugins later.
    ''' </summary>
    Public NotInheritable Class BuiltInFxCatalog
        Public Shared ReadOnly Property AvailableTypes As (TypeId As String, Name As String)() = {
            ("gain", "Gain / Utility"),
            ("eq3", "EQ (3-Band)"),
            ("reverb", "Reverb")
        }

        Public Shared Function Create(typeId As String) As IAudioEffectPlugin
            Select Case If(typeId, String.Empty).Trim().ToLowerInvariant()
                Case "gain" : Return New GainFxPlugin()
                Case "eq3" : Return New Eq3FxPlugin()
                Case "reverb" : Return New ReverbFxPlugin()
                Case Else : Return Nothing
            End Select
        End Function

        Public Shared Function PresetsDirectory() As String
            Dim dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Utatte", "Library", "Presets")
            If Not Directory.Exists(dir) Then Directory.CreateDirectory(dir)
            Return dir
        End Function

        Public Shared Sub SavePreset(slot As FxPluginSlot, presetName As String)
            If slot Is Nothing OrElse Not slot.HasPlugin Then Return
            Dim safe = String.Concat(If(presetName, "Preset").Split(IO.Path.GetInvalidFileNameChars())).Trim()
            If safe.Length = 0 Then safe = "Preset"
            Dim filePath = IO.Path.Combine(PresetsDirectory(), $"{slot.PluginTypeId}_{safe}.json")
            Dim json = JsonSerializer.Serialize(slot.Parameters, New JsonSerializerOptions With {.WriteIndented = True})
            File.WriteAllText(filePath, json)
        End Sub

        Public Shared Function ListPresets(pluginTypeId As String) As List(Of String)
            Dim dir = PresetsDirectory()
            Dim prefix = $"{pluginTypeId}_"
            Return Directory.GetFiles(dir, $"{prefix}*.json").
                Select(Function(f) Path.GetFileNameWithoutExtension(f).Substring(prefix.Length)).
                OrderBy(Function(n) n, StringComparer.OrdinalIgnoreCase).
                ToList()
        End Function

        Public Shared Function LoadPreset(pluginTypeId As String, presetName As String) As Dictionary(Of String, Double)
            Dim filePath = IO.Path.Combine(PresetsDirectory(), $"{pluginTypeId}_{presetName}.json")
            If Not File.Exists(filePath) Then Return Nothing
            Try
                Return JsonSerializer.Deserialize(Of Dictionary(Of String, Double))(File.ReadAllText(filePath))
            Catch
                Return Nothing
            End Try
        End Function
    End Class

    ''' <summary>
    ''' Wraps an IAudioEffectPlugin with OpenMPT Mix Settings (Bypass, Dry Mix, Dry/Wet Ratio,
    ''' Mix Mode, Gain Multiplier, Auto-Suspend).
    ''' </summary>
    Public NotInheritable Class FxSlotSampleProvider
        Implements ISampleProvider

        Private ReadOnly _source As ISampleProvider
        Private ReadOnly _slot As FxPluginSlot
        Private ReadOnly _plugin As IAudioEffectPlugin
        Private _dryBuf As Single() = Array.Empty(Of Single)()
        Private _silentSamples As Integer

        Public Sub New(source As ISampleProvider, slot As FxPluginSlot)
            _source = source
            _slot = slot
            _plugin = BuiltInFxCatalog.Create(slot.PluginTypeId)
            If _plugin IsNot Nothing Then
                _plugin.Configure(source.WaveFormat.SampleRate, slot.Parameters)
            End If
        End Sub

        Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
            Get
                Return _source.WaveFormat
            End Get
        End Property

        Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
            Dim readCount = _source.Read(buffer, offset, count)
            If readCount <= 0 OrElse _plugin Is Nothing OrElse _slot.IsBypassed Then Return readCount
            If _source.WaveFormat.Channels <> 2 Then Return readCount

            Dim frames = readCount \ 2

            ' Auto-suspend during silence (skips DSP CPU work)
            If _slot.AutoSuspend Then
                Dim peak = 0.0F
                For i = offset To offset + readCount - 1
                    Dim a = Math.Abs(buffer(i))
                    If a > peak Then peak = a
                Next
                If peak < 0.00001F Then
                    _silentSamples += frames
                    If _silentSamples > _source.WaveFormat.SampleRate * 2 Then Return readCount
                Else
                    _silentSamples = 0
                End If
            End If

            If _dryBuf.Length < readCount Then ReDim _dryBuf(readCount - 1)
            Array.Copy(buffer, offset, _dryBuf, 0, readCount)

            _plugin.ProcessStereo(buffer, offset, frames)

            Dim wet = CSng(Math.Clamp(_slot.WetRatio, 0.0, 1.0))
            Dim dry = If(_slot.DryMix, 1.0F, 1.0F - wet)
            Dim gain = CSng(Math.Clamp(_slot.GainMultiplier, 0.0, 8.0))
            Dim mode = _slot.MixMode

            For f = 0 To frames - 1
                Dim idx = offset + f * 2
                Dim dl = _dryBuf(f * 2)
                Dim dr = _dryBuf(f * 2 + 1)
                Dim wl = buffer(idx) * gain
                Dim wr = buffer(idx + 1) * gain

                Dim ol As Single
                Dim orr As Single
                Select Case mode
                    Case FxMixMode.WetSubtract
                        ol = dl * dry - wl * wet
                        orr = dr * dry - wr * wet
                    Case FxMixMode.DrySubtract
                        ol = wl * wet - dl * dry
                        orr = wr * wet - dr * dry
                    Case FxMixMode.MiddleSubtract
                        Dim mid = (wl + wr) * 0.5F
                        ol = dl * dry + (wl - mid) * wet
                        orr = dr * dry + (wr - mid) * wet
                    Case FxMixMode.LrBalance
                        ol = dl * (1.0F - wet) + wl * wet
                        orr = dr * wet + wr * (1.0F - wet)
                    Case Else
                        ol = dl * dry + wl * wet
                        orr = dr * dry + wr * wet
                End Select

                buffer(idx) = ol
                buffer(idx + 1) = orr
            Next

            Return readCount
        End Function
    End Class

    ' ═══ 1. Gain / Utility ══════════════════════════════════════════════
    Public NotInheritable Class GainFxPlugin
        Implements IAudioEffectPlugin

        Private Shared ReadOnly _params As IReadOnlyList(Of FxParameterInfo) = New List(Of FxParameterInfo) From {
            New FxParameterInfo With {.Key = "gainDb", .DisplayName = "Gain", .Unit = "dB", .Min = -24.0, .Max = 12.0, .DefaultValue = 0.0},
            New FxParameterInfo With {.Key = "invertPhase", .DisplayName = "Phase Invert", .Unit = "", .Min = 0.0, .Max = 1.0, .DefaultValue = 0.0}
        }

        Private _linear As Single = 1.0F

        Public ReadOnly Property TypeId As String Implements IAudioEffectPlugin.TypeId
            Get
                Return "gain"
            End Get
        End Property
        Public ReadOnly Property Name As String Implements IAudioEffectPlugin.Name
            Get
                Return "Gain / Utility"
            End Get
        End Property
        Public ReadOnly Property IoDescription As String Implements IAudioEffectPlugin.IoDescription
            Get
                Return "Stereo-In, Stereo-Out"
            End Get
        End Property
        Public ReadOnly Property Parameters As IReadOnlyList(Of FxParameterInfo) Implements IAudioEffectPlugin.Parameters
            Get
                Return _params
            End Get
        End Property

        Public Sub Configure(sampleRate As Integer, values As IDictionary(Of String, Double)) Implements IAudioEffectPlugin.Configure
            Dim db = GetParam(values, "gainDb", 0.0)
            Dim inv = GetParam(values, "invertPhase", 0.0) >= 0.5
            _linear = CSng(Math.Pow(10.0, Math.Clamp(db, -24.0, 12.0) / 20.0)) * If(inv, -1.0F, 1.0F)
        End Sub

        Public Sub Reset() Implements IAudioEffectPlugin.Reset
        End Sub

        Public Sub ProcessStereo(buffer As Single(), offset As Integer, frames As Integer) Implements IAudioEffectPlugin.ProcessStereo
            Dim g = _linear
            For i = offset To offset + frames * 2 - 1
                buffer(i) *= g
            Next
        End Sub

        Friend Shared Function GetParam(values As IDictionary(Of String, Double), key As String, fallback As Double) As Double
            If values Is Nothing Then Return fallback
            Dim v As Double
            Return If(values.TryGetValue(key, v), v, fallback)
        End Function
    End Class

    ' ═══ 2. EQ (3-Band) using simple Audio EQ Cookbook biquads ══════════
    Public NotInheritable Class Eq3FxPlugin
        Implements IAudioEffectPlugin

        Private Shared ReadOnly _params As IReadOnlyList(Of FxParameterInfo) = New List(Of FxParameterInfo) From {
            New FxParameterInfo With {.Key = "lowDb", .DisplayName = "Low Shelf (120 Hz)", .Unit = "dB", .Min = -12.0, .Max = 12.0, .DefaultValue = 0.0},
            New FxParameterInfo With {.Key = "midDb", .DisplayName = "Mid Peak", .Unit = "dB", .Min = -12.0, .Max = 12.0, .DefaultValue = 0.0},
            New FxParameterInfo With {.Key = "midHz", .DisplayName = "Mid Freq", .Unit = "Hz", .Min = 250.0, .Max = 4000.0, .DefaultValue = 1200.0},
            New FxParameterInfo With {.Key = "highDb", .DisplayName = "High Shelf (6 kHz)", .Unit = "dB", .Min = -12.0, .Max = 12.0, .DefaultValue = 0.0}
        }

        Private Structure Biquad
            Public B0, B1, B2, A1, A2 As Single
            Public Z1L, Z2L, Z1R, Z2R As Single

            Public Function ProcessL(x As Single) As Single
                Dim y = B0 * x + Z1L
                Z1L = B1 * x - A1 * y + Z2L
                Z2L = B2 * x - A2 * y
                Return y
            End Function

            Public Function ProcessR(x As Single) As Single
                Dim y = B0 * x + Z1R
                Z1R = B1 * x - A1 * y + Z2R
                Z2R = B2 * x - A2 * y
                Return y
            End Function
        End Structure

        Private _low, _mid, _high As Biquad

        Public ReadOnly Property TypeId As String Implements IAudioEffectPlugin.TypeId
            Get
                Return "eq3"
            End Get
        End Property
        Public ReadOnly Property Name As String Implements IAudioEffectPlugin.Name
            Get
                Return "EQ (3-Band)"
            End Get
        End Property
        Public ReadOnly Property IoDescription As String Implements IAudioEffectPlugin.IoDescription
            Get
                Return "Stereo-In, Stereo-Out"
            End Get
        End Property
        Public ReadOnly Property Parameters As IReadOnlyList(Of FxParameterInfo) Implements IAudioEffectPlugin.Parameters
            Get
                Return _params
            End Get
        End Property

        Public Sub Configure(sampleRate As Integer, values As IDictionary(Of String, Double)) Implements IAudioEffectPlugin.Configure
            Dim sr = Math.Max(8000, sampleRate)
            _low = MakeLowShelf(sr, 120.0, Math.Clamp(GainFxPlugin.GetParam(values, "lowDb", 0.0), -12.0, 12.0))
            _mid = MakePeaking(sr, Math.Clamp(GainFxPlugin.GetParam(values, "midHz", 1200.0), 250.0, 4000.0), 1.0, Math.Clamp(GainFxPlugin.GetParam(values, "midDb", 0.0), -12.0, 12.0))
            _high = MakeHighShelf(sr, 6000.0, Math.Clamp(GainFxPlugin.GetParam(values, "highDb", 0.0), -12.0, 12.0))
        End Sub

        Public Sub Reset() Implements IAudioEffectPlugin.Reset
            _low.Z1L = 0 : _low.Z2L = 0 : _low.Z1R = 0 : _low.Z2R = 0
            _mid.Z1L = 0 : _mid.Z2L = 0 : _mid.Z1R = 0 : _mid.Z2R = 0
            _high.Z1L = 0 : _high.Z2L = 0 : _high.Z1R = 0 : _high.Z2R = 0
        End Sub

        Public Sub ProcessStereo(buffer As Single(), offset As Integer, frames As Integer) Implements IAudioEffectPlugin.ProcessStereo
            For f = 0 To frames - 1
                Dim idx = offset + f * 2
                Dim l = buffer(idx)
                Dim r = buffer(idx + 1)
                l = _high.ProcessL(_mid.ProcessL(_low.ProcessL(l)))
                r = _high.ProcessR(_mid.ProcessR(_low.ProcessR(r)))
                buffer(idx) = l
                buffer(idx + 1) = r
            Next
        End Sub

        Private Shared Function MakeLowShelf(sr As Double, freq As Double, gainDb As Double) As Biquad
            Dim a = Math.Pow(10.0, gainDb / 40.0)
            Dim w0 = 2.0 * Math.PI * freq / sr
            Dim cosw = Math.Cos(w0)
            Dim alpha = Math.Sin(w0) * 0.5 * Math.Sqrt(2.0)
            Dim sq = 2.0 * Math.Sqrt(a) * alpha
            Dim b0 = a * ((a + 1.0) - (a - 1.0) * cosw + sq)
            Dim b1 = 2.0 * a * ((a - 1.0) - (a + 1.0) * cosw)
            Dim b2 = a * ((a + 1.0) - (a - 1.0) * cosw - sq)
            Dim a0 = (a + 1.0) + (a - 1.0) * cosw + sq
            Dim a1 = -2.0 * ((a - 1.0) + (a + 1.0) * cosw)
            Dim a2 = (a + 1.0) + (a - 1.0) * cosw - sq
            Return New Biquad With {.B0 = CSng(b0 / a0), .B1 = CSng(b1 / a0), .B2 = CSng(b2 / a0), .A1 = CSng(a1 / a0), .A2 = CSng(a2 / a0)}
        End Function

        Private Shared Function MakeHighShelf(sr As Double, freq As Double, gainDb As Double) As Biquad
            Dim a = Math.Pow(10.0, gainDb / 40.0)
            Dim w0 = 2.0 * Math.PI * freq / sr
            Dim cosw = Math.Cos(w0)
            Dim alpha = Math.Sin(w0) * 0.5 * Math.Sqrt(2.0)
            Dim sq = 2.0 * Math.Sqrt(a) * alpha
            Dim b0 = a * ((a + 1.0) + (a - 1.0) * cosw + sq)
            Dim b1 = -2.0 * a * ((a - 1.0) + (a + 1.0) * cosw)
            Dim b2 = a * ((a + 1.0) + (a - 1.0) * cosw - sq)
            Dim a0 = (a + 1.0) - (a - 1.0) * cosw + sq
            Dim a1 = 2.0 * ((a - 1.0) - (a + 1.0) * cosw)
            Dim a2 = (a + 1.0) - (a - 1.0) * cosw - sq
            Return New Biquad With {.B0 = CSng(b0 / a0), .B1 = CSng(b1 / a0), .B2 = CSng(b2 / a0), .A1 = CSng(a1 / a0), .A2 = CSng(a2 / a0)}
        End Function

        Private Shared Function MakePeaking(sr As Double, freq As Double, q As Double, gainDb As Double) As Biquad
            Dim a = Math.Pow(10.0, gainDb / 40.0)
            Dim w0 = 2.0 * Math.PI * freq / sr
            Dim cosw = Math.Cos(w0)
            Dim alpha = Math.Sin(w0) / (2.0 * q)
            Dim b0 = 1.0 + alpha * a
            Dim b1 = -2.0 * cosw
            Dim b2 = 1.0 - alpha * a
            Dim a0 = 1.0 + alpha / a
            Dim a1 = -2.0 * cosw
            Dim a2 = 1.0 - alpha / a
            Return New Biquad With {.B0 = CSng(b0 / a0), .B1 = CSng(b1 / a0), .B2 = CSng(b2 / a0), .A1 = CSng(a1 / a0), .A2 = CSng(a2 / a0)}
        End Function
    End Class

    ' ═══ 3. Reverb (Lightweight Schroeder stereo reverb) ════════════════
    Public NotInheritable Class ReverbFxPlugin
        Implements IAudioEffectPlugin

        Private Shared ReadOnly _params As IReadOnlyList(Of FxParameterInfo) = New List(Of FxParameterInfo) From {
            New FxParameterInfo With {.Key = "size", .DisplayName = "Room Size", .Unit = "%", .Min = 0.0, .Max = 100.0, .DefaultValue = 45.0},
            New FxParameterInfo With {.Key = "damp", .DisplayName = "Damping", .Unit = "%", .Min = 0.0, .Max = 100.0, .DefaultValue = 35.0},
            New FxParameterInfo With {.Key = "width", .DisplayName = "Stereo Width", .Unit = "%", .Min = 0.0, .Max = 100.0, .DefaultValue = 80.0}
        }

        Private NotInheritable Class CombFilter
            Private ReadOnly _buf As Single()
            Private _idx As Integer
            Private _filterStore As Single
            Public Feedback As Single
            Public Damp As Single

            Public Sub New(size As Integer)
                _buf = New Single(Math.Max(1, size) - 1) {}
            End Sub

            Public Sub Reset()
                Array.Clear(_buf, 0, _buf.Length)
                _idx = 0
                _filterStore = 0.0F
            End Sub

            Public Function Process(input As Single) As Single
                Dim output = _buf(_idx)
                _filterStore = output * (1.0F - Damp) + _filterStore * Damp
                _buf(_idx) = input + _filterStore * Feedback
                _idx += 1
                If _idx >= _buf.Length Then _idx = 0
                Return output
            End Function
        End Class

        Private NotInheritable Class AllPassFilter
            Private ReadOnly _buf As Single()
            Private _idx As Integer
            Private Const Feedback As Single = 0.5F

            Public Sub New(size As Integer)
                _buf = New Single(Math.Max(1, size) - 1) {}
            End Sub

            Public Sub Reset()
                Array.Clear(_buf, 0, _buf.Length)
                _idx = 0
            End Sub

            Public Function Process(input As Single) As Single
                Dim bufOut = _buf(_idx)
                Dim output = -input + bufOut
                _buf(_idx) = input + bufOut * Feedback
                _idx += 1
                If _idx >= _buf.Length Then _idx = 0
                Return output
            End Function
        End Class

        Private _combsL As CombFilter() = Array.Empty(Of CombFilter)()
        Private _combsR As CombFilter() = Array.Empty(Of CombFilter)()
        Private _apsL As AllPassFilter() = Array.Empty(Of AllPassFilter)()
        Private _apsR As AllPassFilter() = Array.Empty(Of AllPassFilter)()
        Private _width As Single = 0.8F
        Private _srBuilt As Integer

        Public ReadOnly Property TypeId As String Implements IAudioEffectPlugin.TypeId
            Get
                Return "reverb"
            End Get
        End Property
        Public ReadOnly Property Name As String Implements IAudioEffectPlugin.Name
            Get
                Return "Reverb"
            End Get
        End Property
        Public ReadOnly Property IoDescription As String Implements IAudioEffectPlugin.IoDescription
            Get
                Return "Stereo-In, Stereo-Out"
            End Get
        End Property
        Public ReadOnly Property Parameters As IReadOnlyList(Of FxParameterInfo) Implements IAudioEffectPlugin.Parameters
            Get
                Return _params
            End Get
        End Property

        Public Sub Configure(sampleRate As Integer, values As IDictionary(Of String, Double)) Implements IAudioEffectPlugin.Configure
            Dim sr = Math.Max(8000, sampleRate)
            If _srBuilt <> sr Then
                Dim scale = sr / 44100.0
                Dim combLens = {1116, 1188, 1277, 1356}
                Dim apLens = {556, 441}
                _combsL = combLens.Select(Function(n) New CombFilter(CInt(n * scale))).ToArray()
                _combsR = combLens.Select(Function(n) New CombFilter(CInt((n + 23) * scale))).ToArray()
                _apsL = apLens.Select(Function(n) New AllPassFilter(CInt(n * scale))).ToArray()
                _apsR = apLens.Select(Function(n) New AllPassFilter(CInt((n + 23) * scale))).ToArray()
                _srBuilt = sr
            End If

            Dim size = Math.Clamp(GainFxPlugin.GetParam(values, "size", 45.0) / 100.0, 0.0, 1.0)
            Dim damp = Math.Clamp(GainFxPlugin.GetParam(values, "damp", 35.0) / 100.0, 0.0, 1.0)
            _width = CSng(Math.Clamp(GainFxPlugin.GetParam(values, "width", 80.0) / 100.0, 0.0, 1.0))
            Dim fb = CSng(0.55 + size * 0.40)
            Dim dp = CSng(damp * 0.65)
            For Each c In _combsL
                c.Feedback = fb : c.Damp = dp
            Next
            For Each c In _combsR
                c.Feedback = fb : c.Damp = dp
            Next
        End Sub

        Public Sub Reset() Implements IAudioEffectPlugin.Reset
            For Each c In _combsL : c.Reset() : Next
            For Each c In _combsR : c.Reset() : Next
            For Each a In _apsL : a.Reset() : Next
            For Each a In _apsR : a.Reset() : Next
        End Sub

        Public Sub ProcessStereo(buffer As Single(), offset As Integer, frames As Integer) Implements IAudioEffectPlugin.ProcessStereo
            Dim w1 = 0.5F * (1.0F + _width)
            Dim w2 = 0.5F * (1.0F - _width)
            For f = 0 To frames - 1
                Dim idx = offset + f * 2
                Dim mono = (buffer(idx) + buffer(idx + 1)) * 0.08F
                Dim outL = 0.0F
                Dim outR = 0.0F
                For i = 0 To _combsL.Length - 1
                    outL += _combsL(i).Process(mono)
                    outR += _combsR(i).Process(mono)
                Next
                For i = 0 To _apsL.Length - 1
                    outL = _apsL(i).Process(outL)
                    outR = _apsR(i).Process(outR)
                Next
                buffer(idx) = outL * w1 + outR * w2
                buffer(idx + 1) = outR * w1 + outL * w2
            Next
        End Sub
    End Class
End Namespace