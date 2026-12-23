Imports System.Diagnostics
Imports System.IO
Imports Utatte.Core.Codecs
Imports Utatte.Core.Models
Imports Utatte.Core.TextIO

Namespace Plugins
    Public NotInheritable Class LegacyPluginDescriptor
        Public Property Name As String = String.Empty
        Public Property ExecutePath As String = String.Empty
        Public Property PluginDirectory As String = String.Empty
    End Class

    ''' <summary>
    ''' Supports classic UTAU plugin.txt macros (Iroiro, AutoCVVC, etc.) by
    ''' writing Shift-JIS temp UST files, executing the plugin, and re-importing.
    ''' </summary>
    Public NotInheritable Class LegacyPluginBridge
        Public Shared Function DiscoverPlugins(pluginsRoot As String) As List(Of LegacyPluginDescriptor)
            Dim found As New List(Of LegacyPluginDescriptor)()
            If String.IsNullOrWhiteSpace(pluginsRoot) OrElse Not Directory.Exists(pluginsRoot) Then Return found

            For Each txtPath In Directory.EnumerateFiles(pluginsRoot, "plugin.txt", SearchOption.AllDirectories)
                Dim dir = Path.GetDirectoryName(txtPath)
                Dim desc As New LegacyPluginDescriptor With {.PluginDirectory = dir}
                For Each line In TextEncodingHelper.ReadAllLinesAuto(txtPath)
                    Dim eq = line.IndexOf("="c)
                    If eq <= 0 Then Continue For
                    Dim key = line.Substring(0, eq).Trim().ToLowerInvariant()
                    Dim val = line.Substring(eq + 1).Trim()
                    If key = "name" Then desc.Name = val
                    If key = "execute" Then desc.ExecutePath = Path.Combine(dir, val)
                Next
                If Not String.IsNullOrEmpty(desc.Name) AndAlso File.Exists(desc.ExecutePath) Then
                    found.Add(desc)
                End If
            Next

            Return found.OrderBy(Function(p) p.Name, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Public Shared Async Function RunPluginAsync(plugin As LegacyPluginDescriptor,
                                                    project As UtatteProject,
                                                    group As NoteGroup,
                                                    cancellationToken As Threading.CancellationToken) As Task(Of UtatteProject)
            Dim tempDir = Path.Combine(Path.GetTempPath(), "Utatte", "plugins")
            Directory.CreateDirectory(tempDir)
            Dim tempUst = Path.Combine(tempDir, $"tmp_{Guid.NewGuid():N}.tmp")

            Try
                Dim ustText = UstCodec.Serialize(project, group)
                File.WriteAllText(tempUst, ustText, TextEncodingHelper.ShiftJis)

                Dim psi As New ProcessStartInfo(plugin.ExecutePath, $"""{tempUst}""") With {
                    .WorkingDirectory = plugin.PluginDirectory,
                    .UseShellExecute = False
                }
                Using proc = Process.Start(psi)
                    If proc Is Nothing Then Return project
                    Await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(False)
                End Using

                Return UstCodec.Load(tempUst)
            Finally
                If File.Exists(tempUst) Then
                    Try
                        File.Delete(tempUst)
                    Catch
                    End Try
                End If
            End Try
        End Function
    End Class
End Namespace
