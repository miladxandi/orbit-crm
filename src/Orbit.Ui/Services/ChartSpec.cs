using System.Text.Json;
using System.Text.Json.Serialization;
using Orbit.Application.Common;

namespace Orbit.Ui.Services;

/// <summary>
/// One painted series. The numbers stay numeric so the library can scale an axis, while every string a
/// page already formatted travels beside them — the browser never invents a currency or a percent.
/// </summary>
public sealed record ChartSeries(
    decimal[] Values,
    string[] Texts,
    string[]? Tips = null,
    string[]? Colors = null,
    string? Name = null);

/// <summary>Axis labels=false hides a scale whose raw numbers a money formatter would have contradicted.</summary>
public sealed record ChartAxis(bool? Labels = null, int? Ticks = null);

public sealed record ChartBars(bool? Distributed = null, int? Radius = null, string? Width = null);

public sealed record ChartLine(string? Curve = null, int? Width = null, bool? Area = null, bool? Markers = null);

public sealed record ChartDonut(string? Hole = null);

/// <summary>
/// The wire format orbit-charts.js paints from: a chart type, the categories, the series, and nothing
/// else. Presentation (grid, gradient, tooltip, animation) lives in the script, so a page cannot drift
/// into a bespoke looking chart.
/// </summary>
public sealed record ChartSpec(
    string Type,
    int Height,
    string[] Labels,
    ChartSeries[] Series,
    bool Reverse = false,
    bool? ShowValues = null,
    ChartAxis? Axis = null,
    ChartBars? Bars = null,
    ChartLine? Line = null,
    ChartDonut? Donut = null)
{
    private static readonly JsonSerializerOptions Write = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ToJson() => JsonSerializer.Serialize(this, Write);
}

/// <summary>
/// The three shapes the CRM needs. A page picks one and hands over its points, which keeps label
/// formatting, the colour ramp and the axis decision identical across every chart in the app.
/// </summary>
public static class ChartSpecs
{
    /// <summary>
    /// The colour order a point falls back to when the API sent none. The donut legend reads the same
    /// list, so a slice and its row can never drift apart.
    /// </summary>
    public static readonly string[] Ramp =
    [
        "var(--brand)", "var(--success)", "var(--warning)", "#7C6FF0", "#0E9AA7",
        "var(--danger)", "#B54708", "#475467"
    ];

    /// <summary>Category bars, each labelled by its own formatted string.</summary>
    public static ChartSpec Bars(
        IReadOnlyList<ChartPoint> points,
        Func<decimal, string> text,
        bool showValues,
        bool amounts,
        int height = 250)
        => new(
            "bar",
            height,
            Labels(points),
            [Of(points, text, counts: true)],
            Reverse: true,
            ShowValues: showValues,
            Axis: new ChartAxis(Labels: !amounts, Ticks: 4),
            Bars: new ChartBars(Distributed: points.Any(p => p.Color is not null), Radius: 7));

    /// <summary>A smoothed, filled trend over an ordered category such as a day or a month.</summary>
    public static ChartSpec Trend(
        IReadOnlyList<ChartPoint> points,
        Func<decimal, string> text,
        bool amounts,
        int height = 250)
        => new(
            "area",
            height,
            Labels(points),
            [Of(points, text, counts: false)],
            Reverse: true,
            Axis: new ChartAxis(Labels: !amounts, Ticks: 4),
            Line: new ChartLine(Curve: "smooth", Width: 3, Area: true, Markers: true));

    /// <summary>Share of a total. The centre figure and the legend stay .NET markup, so the ring only paints.</summary>
    public static ChartSpec Ring(IReadOnlyList<ChartPoint> points, Func<decimal, string> text, int height = 196)
        => new(
            "donut",
            height,
            Labels(points),
            [Of(points.Where(p => p.Value > 0).ToList(), text, counts: true)],
            Donut: new ChartDonut(Hole: "68%"));

    private static string[] Labels(IReadOnlyList<ChartPoint> points)
        => points.Select(p => OrbitFormat.Digits(p.Label)).ToArray();

    /// <summary>
    /// Tips carry the record count a plain value would hide, so a slice can read «۱۸ تماس · ۶ مورد» the way
    /// the old title attribute did. Colours are chosen here rather than in the browser for the same reason.
    /// </summary>
    private static ChartSeries Of(IReadOnlyList<ChartPoint> points, Func<decimal, string> text, bool counts)
    {
        var values = points.Select(p => p.Value).ToArray();
        var texts = values.Select(text).ToArray();
        var tips = counts && points.Any(p => p.Count is not null)
            ? points.Select(p => p.Count is { } n ? $"{text(p.Value)} · {OrbitFormat.Number(n)} مورد" : text(p.Value)).ToArray()
            : null;

        var colors = points.Select((p, i) => p.Color ?? Ramp[i % Ramp.Length]).ToArray();

        return new ChartSeries(values, texts, tips, colors);
    }
}
