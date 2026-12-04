using System.Diagnostics;
using System.Globalization;
using System.Text;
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

/// <summary>One row of the readings preview.</summary>
public sealed record PreviewRow(
    string Start,
    string End,
    string Value,
    string Uom,
    string Quality,
    string Event);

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

    /// <summary>NEM files carry market time, so it is shown as recorded, without an offset.</summary>
    internal static string Format(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero
            ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    internal static string FormatRange(FSharpOption<DateTime> start, FSharpOption<DateTime> finish) =>
        start is null || finish is null ? "no readings" : $"{Format(start)} to {Format(finish)}";
}

public partial class Home : ComponentBase, IAsyncDisposable
{
    private const long WarnFileBytes = 10L * 1024 * 1024;
    private const long MaxFileBytes = 50L * 1024 * 1024;
    private const int PreviewRows = 200;

    private enum View
    {
        Intervals,
        DailyTotals
    }

    [Inject]
    private IJSRuntime Js { get; set; } = default!;

    private IJSObjectReference? _charts;
    private IJSObjectReference? _downloads;
    private DotNetObjectReference<Home>? _self;
    private NemData? _data;
    private FileSummaryView? _summary;
    private ChannelOption[] _channels = [];
    private PreviewRow[] _preview = [];
    private string? _fileName;
    private long _fileSize;
    private string? _error;
    private string? _sizeWarning;
    private string? _chartNote;
    private string? _previewNote;
    private string _selected = string.Empty;
    private double _parseMilliseconds;
    private View _view = View.Intervals;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        _charts = await Js.InvokeAsync<IJSObjectReference>("import", "./js/nemreader-charts.js");
        _downloads = await Js.InvokeAsync<IJSObjectReference>("import", "./js/download.js");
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
            _fileName = file.Name;
            _fileSize = file.Size;
            _error = $"{file.Name} is {FormatSize(file.Size)}. This page reads files up to {FormatSize(MaxFileBytes)}.";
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
            _fileSize = bytes.LongLength;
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

    /// <summary>Builds a small NEM12 file in the browser so the page can be tried without a real file.</summary>
    private async Task LoadSample()
    {
        // One NMI, 30 minute intervals, 30 days, with one missing read.
        var rows = new List<string>
        {
            "100,NEM12,202403010900,SAMPLE,SAMPLE",
            "200,SAMPLE0001,E1,1,E1,N1,SAMPLE01,kWh,30,"
        };

        var start = new DateTime(2024, 3, 1, 0, 0, 0);

        for (var day = 0; day < 30; day++)
        {
            var date = start.AddDays(day);
            var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 1.08 : 1.0;
            var values = new string[48];

            for (var interval = 0; interval < 48; interval++)
            {
                var hour = interval / 2.0;

                var shape =
                    0.18
                    + 0.22 * Math.Exp(-Math.Pow(hour - 7.5, 2) / 6.0)
                    + 0.30 * Math.Exp(-Math.Pow(hour - 19.0, 2) / 5.0)
                    + 0.04 * Math.Sin(hour / 3.0);

                values[interval] = (shape * weekend).ToString("0.000", CultureInfo.InvariantCulture);
            }

            if (day == 9)
            {
                values[17] = string.Empty;
            }

            rows.Add($"300,{date:yyyyMMdd},{string.Join(",", values)},,,,");
        }

        rows.Add("900");

        await Parse("sample-NEM12.csv", Encoding.UTF8.GetBytes(string.Join("\n", rows) + "\n"));
    }

    private async Task Parse(string fileName, byte[] bytes)
    {
        Clear();
        _fileName = fileName;
        _fileSize = bytes.Length;

        if (bytes.Length > WarnFileBytes)
        {
            _sizeWarning =
                $"{fileName} is {FormatSize(bytes.Length)}. It is parsed in this tab, which can take a few seconds and a lot of memory. Files larger than {FormatSize(MaxFileBytes)} are not accepted.";
        }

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

        LoadPreview();
        StateHasChanged();

        if (_channels.Length > 0)
        {
            await RenderChart();
        }
    }

    private async Task OnChannelChanged()
    {
        LoadPreview();
        await RenderChart();
    }

    private async Task SetView(View view)
    {
        if (_view == view)
        {
            return;
        }

        _view = view;
        StateHasChanged();
        await RenderChart();
    }

    private void LoadPreview()
    {
        var (nmi, channel) = SelectedParts();
        var readings = ReadingsFor(nmi, channel);
        var total = readings.Count;

        _preview =
            readings.Take(PreviewRows)
                .Select(reading =>
                {
                    var value = OptionModule.ToNullable(reading.ReadValue);

                    return new PreviewRow(
                        FileSummaryView.Format(reading.TStart),
                        FileSummaryView.Format(reading.TEnd),
                        value is null ? string.Empty : value.Value.ToString("0.###", CultureInfo.InvariantCulture),
                        reading.Uom,
                        reading.QualityMethod,
                        reading.EventDesc);
                })
                .ToArray();

        _previewNote = total <= PreviewRows
            ? $"{total:N0} readings"
            : $"Showing the first {PreviewRows} of {total:N0} readings";
    }

    private async Task RenderChart()
    {
        var charts = _charts;

        if (_data is null || charts is null || _selected.Length == 0)
        {
            return;
        }

        var (nmi, channel) = SelectedParts();

        if (nmi.Length == 0)
        {
            return;
        }

        if (_view == View.DailyTotals)
        {
            await RenderDailyTotals(charts, nmi, channel);
            return;
        }

        var series = Summary.series(nmi, channel, _data);

        if (series is null)
        {
            _chartNote = "No readings for this channel.";
            StateHasChanged();
            return;
        }

        var starts = series.Value.Starts;
        var values = series.Value.Values;

        // One bucket per pixel column, keeping the minimum and maximum in each.
        var width = await charts.InvokeAsync<int>("width", "chart");
        var buckets = Math.Clamp(width > 0 ? width : 800, 240, 2000);
        var (xs, ys, downsampled) = Downsample(starts, values, buckets);

        _chartNote =
            $"{starts.Length:N0} readings of {series.Value.IntervalLength} minutes"
            + (downsampled ? $", drawn as min and max over {buckets} columns." : ".");

        StateHasChanged();
        await charts.InvokeVoidAsync("render", "chart", xs, ys, $"{nmi} {channel} ({series.Value.Uom})", "line");
    }

    private async Task RenderDailyTotals(IJSObjectReference charts, string nmi, string channel)
    {
        var totals = Summary.dailyTotalsForChannel(nmi, channel, _data);

        if (totals.Length == 0)
        {
            _chartNote = "No daily totals for this channel.";
            StateHasChanged();
            return;
        }

        var xs = totals.Select(total => MarketSeconds(total.Day)).ToArray();
        var ys = totals.Select(total => (double?)total.Total).ToArray();
        var uom = totals[0].Uom;

        _chartNote = $"{totals.Length:N0} days, {totals.Sum(total => total.Total):N3} {uom} in total.";

        StateHasChanged();
        await charts.InvokeVoidAsync("render", "chart", xs, ys, $"{nmi} {channel} daily total ({uom})", "bars");
    }

    /// <summary>Download the selected channel as CSV, built in the browser.</summary>
    private async Task DownloadCsv()
    {
        var downloads = _downloads;

        if (_data is null || downloads is null || _selected.Length == 0)
        {
            return;
        }

        var (nmi, channel) = SelectedParts();
        var daily = _view == View.DailyTotals;
        var name = $"{nmi}_{channel}_{(daily ? "daily_totals" : "intervals")}.csv";

        string[] lines;

        if (daily)
        {
            lines =
                new[] { "nmi,channel,day,total,uom,quality,readings" }
                .Concat(Summary.dailyTotalsForChannel(nmi, channel, _data)
                    .Select(total =>
                        string.Join(",",
                            CsvField(total.Nmi),
                            CsvField(total.Channel),
                            total.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            total.Total.ToString(CultureInfo.InvariantCulture),
                            CsvField(total.Uom),
                            CsvField(total.Quality),
                            total.ReadingCount.ToString(CultureInfo.InvariantCulture))))
                .ToArray();
        }
        else
        {
            lines =
                new[] { "nmi,channel,start_nem_time,end_nem_time,value,uom,quality,event_code,event_description" }
                .Concat(ReadingsFor(nmi, channel).Select(reading =>
                {
                    var value = OptionModule.ToNullable(reading.ReadValue);

                    return string.Join(",",
                        CsvField(nmi),
                        CsvField(channel),
                        reading.TStart.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        reading.TEnd.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        value is null ? string.Empty : value.Value.ToString(CultureInfo.InvariantCulture),
                        CsvField(reading.Uom),
                        CsvField(reading.QualityMethod),
                        CsvField(reading.EventCode),
                        CsvField(reading.EventDesc));
                }))
                .ToArray();
        }

        await downloads.InvokeVoidAsync("downloadText", name, string.Join("\n", lines) + "\n");
    }

    private static string CsvField(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;

    private IReadOnlyList<Reading> ReadingsFor(string nmi, string channel)
    {
        if (_data is null || !_data.Readings.ContainsKey(nmi))
        {
            return [];
        }

        var channels = _data.Readings[nmi];

        return channels.ContainsKey(channel) ? channels[channel].ToArray() : [];
    }

    /// <summary>Min and max per bucket, so spikes survive the reduction.</summary>
    private static (double[] Xs, double?[] Ys, bool Downsampled) Downsample(
        DateTime[] starts,
        double[] values,
        int buckets)
    {
        if (starts.Length <= buckets * 2)
        {
            return (starts.Select(MarketSeconds).ToArray(), Gaps(values), false);
        }

        var xs = new List<double>(buckets * 2);
        var ys = new List<double?>(buckets * 2);
        var perBucket = starts.Length / (double)buckets;

        for (var bucket = 0; bucket < buckets; bucket++)
        {
            var from = (int)Math.Floor(bucket * perBucket);
            var to = Math.Min(starts.Length, (int)Math.Floor((bucket + 1) * perBucket));

            if (to <= from)
            {
                continue;
            }

            var minimum = -1;
            var maximum = -1;

            for (var index = from; index < to; index++)
            {
                if (double.IsNaN(values[index]))
                {
                    continue;
                }

                if (minimum < 0 || values[index] < values[minimum])
                {
                    minimum = index;
                }

                if (maximum < 0 || values[index] > values[maximum])
                {
                    maximum = index;
                }
            }

            if (minimum < 0)
            {
                xs.Add(MarketSeconds(starts[from]));
                ys.Add(null);
                continue;
            }

            var first = Math.Min(minimum, maximum);
            var second = Math.Max(minimum, maximum);

            xs.Add(MarketSeconds(starts[first]));
            ys.Add(values[first]);

            if (second != first)
            {
                xs.Add(MarketSeconds(starts[second]));
                ys.Add(values[second]);
            }
        }

        return (xs.ToArray(), ys.ToArray(), true);
    }

    /// <summary>Missing readings become nulls, which the chart draws as gaps.</summary>
    private static double?[] Gaps(double[] values) =>
        values.Select(value => double.IsNaN(value) ? (double?)null : value).ToArray();

    private (string Nmi, string Channel) SelectedParts()
    {
        var parts = _selected.Split('|');
        return parts.Length == 2 ? (parts[0], parts[1]) : (string.Empty, string.Empty);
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
        _preview = [];
        _selected = string.Empty;
        _chartNote = null;
        _previewNote = null;
        _sizeWarning = null;
        _error = null;
        _parseMilliseconds = 0;
        _view = View.Intervals;
    }

    /// <summary>Blazor writes bool attributes as True/False, ARIA wants lower case.</summary>
    private static string Aria(bool value) => value ? "true" : "false";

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
