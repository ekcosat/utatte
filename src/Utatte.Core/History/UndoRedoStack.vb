Imports System.Text.Json
Imports Utatte.Core.Models

Namespace History
    ''' <summary>
    ''' Snapshot-based undo/redo history for Utatte projects. Fast, deterministic,
    ''' and immune to half-reverted state across notes, groups, and plugins.
    ''' </summary>
    Public NotInheritable Class UndoRedoStack
        Private ReadOnly _undoStack As New Stack(Of String)()
        Private ReadOnly _redoStack As New Stack(Of String)()
        Private ReadOnly _maxDepth As Integer

        Private Shared ReadOnly _jsonOptions As New JsonSerializerOptions With {
            .PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }

        Public Sub New(Optional maxDepth As Integer = 80)
            _maxDepth = Math.Max(5, maxDepth)
        End Sub

        Public ReadOnly Property CanUndo As Boolean
            Get
                Return _undoStack.Count > 0
            End Get
        End Property

        Public ReadOnly Property CanRedo As Boolean
            Get
                Return _redoStack.Count > 0
            End Get
        End Property

        Public Sub PushSnapshot(project As UtatteProject)
            If project Is Nothing Then Return
            Dim json = JsonSerializer.Serialize(project, _jsonOptions)
            _undoStack.Push(json)
            _redoStack.Clear()

            If _undoStack.Count > _maxDepth Then
                Dim trimmed = _undoStack.Take(_maxDepth).Reverse().ToList()
                _undoStack.Clear()
                For Each item In trimmed
                    _undoStack.Push(item)
                Next
            End If
        End Sub

        Public Function Undo(current As UtatteProject) As UtatteProject
            If _undoStack.Count = 0 Then Return current
            _redoStack.Push(JsonSerializer.Serialize(current, _jsonOptions))
            Dim prevJson = _undoStack.Pop()
            Return JsonSerializer.Deserialize(Of UtatteProject)(prevJson, _jsonOptions)
        End Function

        Public Function Redo(current As UtatteProject) As UtatteProject
            If _redoStack.Count = 0 Then Return current
            _undoStack.Push(JsonSerializer.Serialize(current, _jsonOptions))
            Dim nextJson = _redoStack.Pop()
            Return JsonSerializer.Deserialize(Of UtatteProject)(nextJson, _jsonOptions)
        End Function

        Public Sub Clear()
            _undoStack.Clear()
            _redoStack.Clear()
        End Sub
    End Class
End Namespace
