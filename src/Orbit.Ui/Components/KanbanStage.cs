namespace Orbit.Ui.Components;

/// <summary>One Kanban column: a pipeline stage plus the figures the board shows for it.</summary>
public sealed class KanbanStage
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public string? Color { get; init; }
    public int SortOrder { get; init; }

    /// <summary>Terminal columns (won/lost) usually reject drops and only receive moves from actions.</summary>
    public bool AllowDrop { get; init; } = true;
}
