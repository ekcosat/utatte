Imports System.IO
Imports System.IO.Compression
Imports System.Text
Imports Utatte.Core.TextIO
Imports Utatte.Core.Voicebanks
Imports Utatte.Core.Interfaces

Namespace Library
    Public NotInheritable Class ManagedToolEntry
        Public Property Name As String = String.Empty
        Public Property FilePath As String = String.Empty
        Public Property IsBuiltIn As Boolean
        Public Property Kind As String = String.Empty
    End Class

    Public NotInheritable Class SingerImportResult
        Public Property Succeeded As Boolean
        Public Property InstalledPath As String = String.Empty
        Public Property Singer As VoicebankInfo
        Public Property ErrorMessage As String = String.Empty
    End Class

    ''' <summary>
    ''' Manages Utatte's local library folders (Singers, Resamplers, Wavtools, Plugins).
    ''' Auto-scans on launch and installs imported folders or .zip archives cleanly
    ''' into the app's Singers directory (avoiding Shift-JIS zip garbling and double nesting).
    ''' </summary>
    Public NotInheritable Class UtatteLibraryManager
        Public ReadOnly Property RootDirectory As String
        Public ReadOnly Property SingersDirectory As String
        Public ReadOnly Property ResamplersDirectory As String
        Public ReadOnly Property WavtoolsDirectory As String
        Public ReadOnly Property PluginsDirectory As String

        Public Sub New(Optional customRootDirectory As String = Nothing)
            If String.IsNullOrWhiteSpace(customRootDirectory) Then
                RootDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Utatte", "Library")
            Else
                RootDirectory = Path.GetFullPath(customRootDirectory)
            End If

            SingersDirectory = Path.Combine(RootDirectory, "Singers")
            ResamplersDirectory = Path.Combine(RootDirectory, "Resamplers")
            WavtoolsDirectory = Path.Combine(RootDirectory, "Wavtools")
            PluginsDirectory = Path.Combine(RootDirectory, "Plugins")
            EnsureDirectories()
        End Sub

        Public Sub EnsureDirectories()
            Directory.CreateDirectory(SingersDirectory)
            Directory.CreateDirectory(ResamplersDirectory)
            Directory.CreateDirectory(WavtoolsDirectory)
            Directory.CreateDirectory(PluginsDirectory)
        End Sub

        ''' <summary>
        ''' Scans every direct (or single-nested) voicebank folder inside Library/Singers.
        ''' Classic UTAU, DiffSinger, and ENUNU banks are discovered together seamlessly.
        ''' </summary>
        Public Function ScanSingers(Optional metadataOnly As Boolean = False) As List(Of VoicebankInfo)
            EnsureDirectories()
            Dim results As New List(Of VoicebankInfo)()
            Dim seenRoots As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)

            For Each folder In Directory.EnumerateDirectories(SingersDirectory)
                Dim vbRoot = FindVoicebankRoot(folder, maxDepth:=2)
                If vbRoot Is Nothing OrElse seenRoots.Contains(vbRoot) Then Continue For
                Try
                    Dim info = If(metadataOnly, VoicebankLoader.LoadMetadataOnly(vbRoot), VoicebankLoader.LoadFromDirectory(vbRoot))
                    results.Add(info)
                    seenRoots.Add(vbRoot)
                Catch
                    ' Forgiving scan: skip unreadable folder without blocking launch
                End Try
            Next

            Return results.OrderBy(Function(v) v.Name, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Public Function ScanResamplers() As List(Of ManagedToolEntry)
            EnsureDirectories()
            Dim list As New List(Of ManagedToolEntry)()
            For Each exe In Directory.EnumerateFiles(ResamplersDirectory, "*.exe", SearchOption.AllDirectories)
                list.Add(New ManagedToolEntry With {
                    .Name = Path.GetFileNameWithoutExtension(exe),
                    .FilePath = exe,
                    .Kind = "Resampler"
                })
            Next
            Return list.OrderBy(Function(t) t.Name, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        Public Function ScanWavtools() As List(Of ManagedToolEntry)
            EnsureDirectories()
            Dim list As New List(Of ManagedToolEntry) From {
                New ManagedToolEntry With {
                    .Name = "Utatte Built-In Mixer",
                    .FilePath = String.Empty,
                    .IsBuiltIn = True,
                    .Kind = "Built-In"
                }
            }
            For Each exe In Directory.EnumerateFiles(WavtoolsDirectory, "*.exe", SearchOption.AllDirectories)
                list.Add(New ManagedToolEntry With {
                    .Name = Path.GetFileNameWithoutExtension(exe),
                    .FilePath = exe,
                    .Kind = "External"
                })
            Next
            Return list
        End Function

        ''' <summary>
        ''' Installs a singer from a folder or .zip archive into Library/Singers.
        ''' Flattens single wrapper folders so oto.ini/character.txt sit cleanly at the root.
        ''' </summary>
        Public Function ImportSinger(sourcePath As String) As SingerImportResult
            EnsureDirectories()
            If String.IsNullOrWhiteSpace(sourcePath) Then
                Return New SingerImportResult With {.ErrorMessage = "No singer path provided."}
            End If

            Try
                If File.Exists(sourcePath) AndAlso sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) Then
                    Return ImportSingerZip(sourcePath)
                ElseIf Directory.Exists(sourcePath) Then
                    Return ImportSingerFolder(sourcePath)
                Else
                    Return New SingerImportResult With {.ErrorMessage = $"Path not found: {sourcePath}"}
                End If
            Catch ex As Exception
                Return New SingerImportResult With {.ErrorMessage = ex.Message}
            End Try
        End Function

        Private Function ImportSingerFolder(sourceDir As String) As SingerImportResult
            Dim detectedRoot = If(FindVoicebankRoot(sourceDir, maxDepth:=2), sourceDir)
            Dim folderName = SanitizeFolderName(New DirectoryInfo(detectedRoot).Name)
            Dim destDir = GetUniqueDestinationPath(SingersDirectory, folderName)

            CopyDirectoryRecursive(detectedRoot, destDir)
            Dim loaded = VoicebankLoader.LoadFromDirectory(destDir)
            Return New SingerImportResult With {
                .Succeeded = True,
                .InstalledPath = destDir,
                .Singer = loaded
            }
        End Function

        Private Function ImportSingerZip(zipPath As String) As SingerImportResult
            TextEncodingHelper.EnsureRegistered()
            Dim tempExtract = Path.Combine(Path.GetTempPath(), "Utatte", $"import_{Guid.NewGuid():N}")
            Directory.CreateDirectory(tempExtract)
            Try
                ' Use Shift-JIS if archive contains Japanese non-UTF8 filenames
                Try
                    ZipFile.ExtractToDirectory(zipPath, tempExtract, TextEncodingHelper.Utf8Strict)
                Catch
                    If Directory.Exists(tempExtract) Then Directory.Delete(tempExtract, True)
                    Directory.CreateDirectory(tempExtract)
                    ZipFile.ExtractToDirectory(zipPath, tempExtract, TextEncodingHelper.ShiftJis)
                End Try

                Dim detectedRoot = If(FindVoicebankRoot(tempExtract, maxDepth:=3), tempExtract)
                Dim baseName = If(detectedRoot = tempExtract,
                                  Path.GetFileNameWithoutExtension(zipPath),
                                  New DirectoryInfo(detectedRoot).Name)
                Dim destDir = GetUniqueDestinationPath(SingersDirectory, SanitizeFolderName(baseName))
                CopyDirectoryRecursive(detectedRoot, destDir)

                Dim loaded = VoicebankLoader.LoadFromDirectory(destDir)
                Return New SingerImportResult With {
                    .Succeeded = True,
                    .InstalledPath = destDir,
                    .Singer = loaded
                }
            Finally
                If Directory.Exists(tempExtract) Then
                    Try
                        Directory.Delete(tempExtract, recursive:=True)
                    Catch
                    End Try
                End If
            End Try
        End Function

        ''' <summary>
        ''' Copies an external resampler executable into Library/Resamplers.
        ''' </summary>
        Public Function ImportResampler(exePath As String) As String
            EnsureDirectories()
            If String.IsNullOrWhiteSpace(exePath) OrElse Not File.Exists(exePath) Then
                Throw New FileNotFoundException($"Resampler not found: {exePath}")
            End If
            Dim fileName = Path.GetFileName(exePath)
            Dim dest = Path.Combine(ResamplersDirectory, fileName)
            File.Copy(exePath, dest, overwrite:=True)
            Return dest
        End Function

        ''' <summary>
        ''' Copies an external wavtool executable into Library/Wavtools.
        ''' </summary>
        Public Function ImportWavtool(exePath As String) As String
            EnsureDirectories()
            If String.IsNullOrWhiteSpace(exePath) OrElse Not File.Exists(exePath) Then
                Throw New FileNotFoundException($"Wavtool not found: {exePath}")
            End If
            Dim dest = Path.Combine(WavtoolsDirectory, Path.GetFileName(exePath))
            File.Copy(exePath, dest, overwrite:=True)
            Return dest
        End Function

        ''' <summary>
        ''' Copies a classic plugin folder (containing plugin.txt) into Library/Plugins.
        ''' </summary>
        Public Function ImportPluginFolder(pluginDir As String) As String
            EnsureDirectories()
            If String.IsNullOrWhiteSpace(pluginDir) OrElse Not Directory.Exists(pluginDir) Then
                Throw New DirectoryNotFoundException($"Plugin folder not found: {pluginDir}")
            End If
            Dim folderName = SanitizeFolderName(New DirectoryInfo(pluginDir).Name)
            Dim dest = GetUniqueDestinationPath(PluginsDirectory, folderName)
            CopyDirectoryRecursive(pluginDir, dest)
            Return dest
        End Function

        ''' <summary>
        ''' Finds the root directory containing oto.ini, character.txt, dsconfig.yaml, or enuconfig.yaml.
        ''' </summary>
        Public Shared Function FindVoicebankRoot(rootDir As String, Optional maxDepth As Integer = 2) As String
            If Not Directory.Exists(rootDir) Then Return Nothing
            If LooksLikeVoicebankRoot(rootDir) Then Return rootDir
            If maxDepth <= 0 Then Return Nothing

            For Each subDir In Directory.EnumerateDirectories(rootDir)
                Dim found = FindVoicebankRoot(subDir, maxDepth - 1)
                If found IsNot Nothing Then Return found
            Next
            Return Nothing
        End Function

        Private Shared Function LooksLikeVoicebankRoot(dir As String) As Boolean
            Return File.Exists(Path.Combine(dir, "oto.ini")) OrElse
                   File.Exists(Path.Combine(dir, "character.txt")) OrElse
                   File.Exists(Path.Combine(dir, "dsconfig.yaml")) OrElse
                   File.Exists(Path.Combine(dir, "dsconfig.yml")) OrElse
                   File.Exists(Path.Combine(dir, "enuconfig.yaml")) OrElse
                   File.Exists(Path.Combine(dir, "enuconfig.yml"))
        End Function

        Private Shared Function GetUniqueDestinationPath(parent As String, baseName As String) As String
            Dim candidate = Path.Combine(parent, baseName)
            If Not Directory.Exists(candidate) Then Return candidate
            Dim idx = 2
            While Directory.Exists(Path.Combine(parent, $"{baseName} ({idx})"))
                idx += 1
            End While
            Return Path.Combine(parent, $"{baseName} ({idx})")
        End Function

        Private Shared Function SanitizeFolderName(name As String) As String
            Dim cleaned = If(String.IsNullOrWhiteSpace(name), "Singer", name.Trim())
            For Each bad In Path.GetInvalidFileNameChars()
                cleaned = cleaned.Replace(bad, "_"c)
            Next
            Return cleaned
        End Function

        Private Shared Sub CopyDirectoryRecursive(src As String, dst As String)
            Directory.CreateDirectory(dst)
            For Each filePath In Directory.EnumerateFiles(src)
                Dim destFile = Path.Combine(dst, Path.GetFileName(filePath))
                File.Copy(filePath, destFile, overwrite:=True)
            Next
            For Each subDir In Directory.EnumerateDirectories(src)
                CopyDirectoryRecursive(subDir, Path.Combine(dst, Path.GetFileName(subDir)))
            Next
        End Sub
    End Class
End Namespace
