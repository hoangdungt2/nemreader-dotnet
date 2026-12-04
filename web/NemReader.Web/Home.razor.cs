using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.FSharp.Core;
using Microsoft.JSInterop;
using NemReader;

namespace NemReader.Web;

/// <summary>A channel that can be plotted, flattened for the UI.</summary>
public sealed record ChannelOption(string Key, string Nmi, string ChannelSuffix, string Uom)
{
    public override string ToString() => $"{Nmi} {ChannelSuffix}";
}

/// <summary>One row of the channel table.</summary>
public sealed record ChannelView(
    string Nmi,
    string Channel,
    string Uom,
    int IntervalMinutes,
    int ReadingCount,
    int MissingCount,
    string Range)
{
    internal static ChannelView From(ChannelSummary channel) =>
        new(channel.Nmi,
            channel.Channel,
            channel.Uom,
            channel.IntervalLength,
            channel.ReadingCount,
            channel.MissingCount,
            FileSummaryView.FormatRange(channel.FirstStart, channel.LastEnd));
}

/// <summary>The parsed file description, flattened for the UI.</summary>
public sealed record FileSummaryView(
    string Version,
    bool HeaderAssumed,
    string NmiList,
    int NmiCount,
    int ChannelCount,
    int ReadingCount,
    int MissingCount,
    string IntervalLengths,
    string FirstReading,
    string LastReading,
    string[] Warnings,
    ChannelView[] Channels)
{
    public static FileSummaryView From(FileSummary summary) =>
        new(summary.VersionHeader,
            summary.HeaderAssumed,
            string.Join(", ", summary.Nmis),
            summary.NmiCount,
            summary.ChannelCount,
            summary.ReadingCount,
            summary.MissingCount,
            summary.IntervalLengths.Length == 0
                ? "unknown"
                : string.Join(", ", summary.IntervalLengths.Select(minutes => $"{minutes} min")),
            Format(summary.FirstStart),
            Format(summary.LastEnd),
            summary.Warnings.ToArray(),
            summary.Channels.Select(ChannelView.From).ToArray());

    internal static string Format(FSharpOption<DateTime> value) =>
        value is null ? "-" : Format(value.Value);

    internal static string Format(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero
            ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    internal static string FormatRange(FSharpOption<DateTime> start, FSharpOption<DateTime> finish) =>
        start is null || finish is null ? "no readings" : $"{Format(start)} to {Format(finish)}";
}

public partial class Home : ComponentBase, IAsyncDisposable
{
    private const long MaxFileBytes = 50L * 1024 * 1024;
    private const int MaxChartPoints = 4000;

    [Inject]
    private IJSRuntime Js { get; set; } = default!;

    private IJSObjectReference? _charts;
    private DotNetObjectReference<Home>? _self;
    private NemData? _data;
    private FileSummaryView? _summary;
    private ChannelOption[] _channels = [];
    private string? _fileName;
    private long _fileSize;
    private string? _error;
    private string? _chartNote;
    private string _selected = string.Empty;
    private double _parseMilliseconds;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        _charts = await Js.InvokeAsync<IJSObjectReference>("import", "./js/nemreader-charts.js");
        _self = DotNetObjectReference.Create(this);

        var drop = await Js.InvokeAsync<IJSObjectReference>("import", "./js/file-drop.js");
        await drop.InvokeVoidAsync("enable", "drop-zone", _self);
    }

    private async Task OnFileSelected(InputFileChangeEventArgs args)
    {
        var file = args.File;

        if (file.Size > MaxFileBytes)
        {
            Clear();
            _error = $"{file.Name} is {FormatSize(file.Size)}. This page reads files up to {FormatSize(MaxFileBytes)}.";
            _fileName = file.Name;
            _fileSize = file.Size;
            return;
        }

        try
        {
            await using var stream = file.OpenReadStream(MaxFileBytes);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            await Parse(file.Name, buffer.ToArray());
        }
        catch (Exception error)
        {
            Clear();
            _fileName = file.Name;
            _error = error.Message;
        }
    }

    /// <summary>Called from file-drop.js when a file is dropped on the page.</summary>
    [JSInvokable]
    public async Task OnFileDropped(string fileName, byte[] bytes)
    {
        if (bytes.LongLength > MaxFileBytes)
        {
            Clear();
            _fileName = fileName;
            _error = $"{fileName} is {FormatSize(bytes.LongLength)}. This page reads files up to {FormatSize(MaxFileBytes)}.";
            return;
        }

        try
        {
            await Parse(fileName, bytes);
        }
        catch (Exception error)
        {
            Clear();
            _fileName = fileName;
            _error = error.Message;
        }
    }

    private async Task Parse(string fileName, byte[] bytes)
    {
        Clear();
        _fileName = fileName;
        _fileSize = bytes.Length;
        StateHasChanged();

        var stopwatch = Stopwatch.StartNew();
        var result = NemFile.readBytes(ReadOptionsModule.defaults, fileName, bytes);
        stopwatch.Stop();
        _parseMilliseconds = stopwatch.Elapsed.TotalMilliseconds;

        if (!result.IsOk)
        {
            _error = NemErrorModule.describe(result.ErrorValue);
            StateHasChanged();
            return;
        }

        _data = result.ResultValue;
        _summary = FileSummaryView.From(Summary.ofFile(_data));
        _channels =
            _summary.Channels
                .Select(channel => new ChannelOption($"{channel.Nmi}|{channel.Channel}", channel.Nmi, channel.Channel, channel.Uom))
                .ToArray();
        _selected = _channels.Length > 0 ? _channels[0].Key : string.Empty;

        StateHasChanged();

        if (_channels.Length > 0)
        {
            await RenderChart();
        }
    }

    private async Task OnChannelChanged()
    {
        await RenderChart();
    }

    private async Task RenderChart()
    {
        if (_data is null || _charts is null || _selected.Length == 0)
        {
            return;
        }

        var parts = _selected.Split('|');
        var series = Summary.series(parts[0], parts[1], _data);

        if (series is null)
        {
            _chartNote = "No readings for this channel.";
            StateHasChanged();
            return;
        }

        var value = series.Value;
        var stride = Math.Max(1, (int)Math.Ceiling(value.Starts.Length / (double)MaxChartPoints));
        var count = (int)Math.Ceiling(value.Starts.Length / (double)stride);
        var xs = new double[count];
        var ys = new double[count];

        for (var index = 0; index < count; index++)
        {
            xs[index] = MarketSeconds(value.Starts[index * stride]);
            ys[index] = value.Values[index * stride];
        }

        _chartNote = stride == 1
            ? $"{value.Starts.Length:N0} intervals of {value.IntervalLength} minutes."
            : $"{value.Starts.Length:N0} intervals of {value.IntervalLength} minutes, plotted every {stride}th point.";

        StateHasChanged();
        await _charts.InvokeVoidAsync("render", "chart", xs, ys, $"{value.Nmi} {value.Channel} ({value.Uom})");
    }

    /// <summary>NEM times are market time, so they are pinned to UTC rather than the viewer's zone.</summary>
    private static double MarketSeconds(DateTime value) =>
        new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeSpan.Zero)
            .ToUnixTimeSeconds();

    private void Clear()
    {
        _data = null;
        _summary = null;
        _channels = [];
        _selected = string.Empty;
        _chartNote = null;
        _error = null;
        _parseMilliseconds = 0;
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / (1024.0 * 1024.0):0.#} MB"
            : $"{bytes / 1024.0:0.#} KB";

    public async ValueTask DisposeAsync()
    {
        _self?.Dispose();

        if (_charts is not null)
        {
            try
            {
                await _charts.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }
    }
}
