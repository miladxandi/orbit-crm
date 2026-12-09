using Microsoft.AspNetCore.Components;

namespace Orbit.Ui.Components;

/// <summary>
/// One column of a <see cref="DataGrid{T}"/>. The same definition drives the desktop table cell and
/// the mobile card row, so a screen declares a column once.
/// </summary>
public sealed class GridColumn<T>
{
    public required string Title { get; init; }

    /// <summary>Server-side sort parameter; null makes the header plain text.</summary>
    public string? SortKey { get; init; }

    /// <summary>Markup for the cell. When omitted, <see cref="Text"/> is rendered as plain text.</summary>
    public RenderFragment<T>? Cell { get; init; }

    /// <summary>Plain text form, used as the fallback and as the mobile card heading.</summary>
    public Func<T, string?>? Text { get; init; }

    /// <summary>First column: shown as the card title without a label on mobile.</summary>
    public bool Primary { get; init; }

    /// <summary>start | end | center.</summary>
    public string Align { get; init; } = "start";

    public string? Width { get; init; }

    /// <summary>Hide this column on phones (long notes, secondary timestamps).</summary>
    public bool HideOnMobile { get; init; }

    public static GridColumn<T> Plain(string title, string? sortKey, Func<T, string?> value, bool primary = false,
        string align = "start", bool hideOnMobile = false)
        => new()
        {
            Title = title, SortKey = sortKey, Text = value, Primary = primary, Align = align,
            HideOnMobile = hideOnMobile
        };

    public static GridColumn<T> Templated(string title, string? sortKey, RenderFragment<T> cell,
        Func<T, string?>? mobileText = null, bool primary = false, string align = "start", bool hideOnMobile = false)
        => new()
        {
            Title = title, SortKey = sortKey, Cell = cell, Text = mobileText, Primary = primary, Align = align,
            HideOnMobile = hideOnMobile
        };
}
