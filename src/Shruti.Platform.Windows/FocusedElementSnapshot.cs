namespace Shruti.Platform.Windows;

public sealed record FocusedElementSnapshot(
    string? AutomationElementId,
    bool? IsEditable,
    bool? HasSelectedText)
{
    public int[]? RuntimeId { get; init; }
}
