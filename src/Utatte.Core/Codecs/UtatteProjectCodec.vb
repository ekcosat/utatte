Imports System.IO
Imports System.Text.Json
Imports System.Text.Json.Serialization
Imports Utatte.Core.Models

Namespace Codecs
    ''' <summary>
    ''' Reads and writes versioned native .utatte JSON projects with rotating backups
    ''' (.bak1..bak5) so future updates never corrupt work-in-progress covers.
    ''' </summary>
    Public NotInheritable Class UtatteProjectCodec
        Private Shared ReadOnly _options As JsonSerializerOptions

        Shared Sub New()
            _options = New JsonSerializerOptions With {
                .WriteIndented = True,
                .PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                .DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            }
            _options.Converters.Add(New JsonStringEnumConverter())
        End Sub

        Public Shared Function Load(path As String) As UtatteProject
            Dim json = File.ReadAllText(path)
            Dim project = JsonSerializer.Deserialize(Of UtatteProject)(json, _options)
            If project Is Nothing Then
                Throw New InvalidDataException($"Could not deserialize project file: {path}")
            End If
            Return project
        End Function

        Public Shared Sub Save(path As String, project As UtatteProject, Optional maxBackups As Integer = 5)
            If maxBackups > 0 AndAlso File.Exists(path) Then
                RotateBackups(path, maxBackups)
            End If

            Dim json = JsonSerializer.Serialize(project, _options)
            Dim tmpPath = path & ".tmp"
            File.WriteAllText(tmpPath, json)
            File.Move(tmpPath, path, overwrite:=True)
        End Sub

        Private Shared Sub RotateBackups(path As String, maxBackups As Integer)
            For i = maxBackups To 2 Step -1
                Dim src = $"{path}.bak{i - 1}"
                Dim dst = $"{path}.bak{i}"
                If File.Exists(src) Then
                    File.Move(src, dst, overwrite:=True)
                End If
            Next
            File.Copy(path, $"{path}.bak1", overwrite:=True)
        End Sub
    End Class
End Namespace
