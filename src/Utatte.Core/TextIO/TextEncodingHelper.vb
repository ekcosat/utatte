Imports System.IO
Imports System.Text

Namespace TextIO
    ''' <summary>
    ''' Handles UTF-8 / Shift-JIS (CodePage 932) auto-detection so Utatte never
    ''' requires changing the Windows non-Unicode system locale.
    ''' </summary>
    Public NotInheritable Class TextEncodingHelper
        Private Shared _registered As Boolean
        Private Shared ReadOnly _lockObj As New Object()

        Private Sub New()
        End Sub

        Public Shared Sub EnsureRegistered()
            If _registered Then Return
            SyncLock _lockObj
                If Not _registered Then
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)
                    _registered = True
                End If
            End SyncLock
        End Sub

        Public Shared ReadOnly Property ShiftJis As Encoding
            Get
                EnsureRegistered()
                Return Encoding.GetEncoding(932)
            End Get
        End Property

        Public Shared ReadOnly Property Utf8Strict As Encoding
            Get
                Return New UTF8Encoding(encoderShouldEmitUTF8Identifier:=False, throwOnInvalidBytes:=True)
            End Get
        End Property

        Public Shared ReadOnly Property Utf8NoBom As Encoding
            Get
                Return New UTF8Encoding(encoderShouldEmitUTF8Identifier:=False, throwOnInvalidBytes:=False)
            End Get
        End Property

        ''' <summary>
        ''' Detects encoding from raw bytes: UTF-8 BOM -> strict UTF-8 -> Shift-JIS (932).
        ''' </summary>
        Public Shared Function DetectEncoding(bytes As Byte()) As Encoding
            EnsureRegistered()
            If bytes Is Nothing OrElse bytes.Length = 0 Then
                Return Utf8NoBom
            End If

            ' UTF-8 BOM
            If bytes.Length >= 3 AndAlso bytes(0) = &HEF AndAlso bytes(1) = &HBB AndAlso bytes(2) = &HBF Then
                Return New UTF8Encoding(True)
            End If

            ' UTF-16 LE / BE BOM
            If bytes.Length >= 2 AndAlso bytes(0) = &HFF AndAlso bytes(1) = &HFE Then
                Return Encoding.Unicode
            End If
            If bytes.Length >= 2 AndAlso bytes(0) = &HFE AndAlso bytes(1) = &HFF Then
                Return Encoding.BigEndianUnicode
            End If

            ' Try strict UTF-8 first
            Try
                Dim unused = Utf8Strict.GetString(bytes)
                Return Utf8NoBom
            Catch ex As DecoderFallbackException
                ' Fall back to Shift-JIS (classic Japanese UTAU standard)
                Return ShiftJis
            End Try
        End Function

        Public Shared Function ReadAllTextAuto(path As String) As (Text As String, DetectedEncoding As Encoding)
            Dim bytes = File.ReadAllBytes(path)
            Dim enc = DetectEncoding(bytes)
            Dim text = enc.GetString(bytes)
            If text.Length > 0 AndAlso text(0) = ChrW(&HFEFF) Then
                text = text.Substring(1)
            End If
            Return (text, enc)
        End Function

        Public Shared Function ReadAllLinesAuto(path As String) As String()
            Dim result = ReadAllTextAuto(path)
            Return result.Text.Replace(vbCrLf, vbLf).Replace(vbCr, vbLf).Split(ControlChars.Lf)
        End Function
    End Class
End Namespace
