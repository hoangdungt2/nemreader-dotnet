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

/// <summary>A series handed to the chart.</summary>
public sealed record ChartSeries(string Label, double?[] Values, bool Bars);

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
    string FirstIntervalStarts,
    string LastIntervalEnds,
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
            FormatTimestamp(summary.FirstStart),
            FormatTimestamp(summary.LastEnd),
            summary.Warnings.ToArray(),
            summary.Channels.Select(ChannelView.From).ToArray());

    /// <summary>NEM files carry market time, so it is shown as recorded, without an offset.</summary>
    internal static string FormatTimestamp(FSharpOption<DateTime> value) =>
        value is null ? "-" : FormatTimestamp(value.Value);

    internal static string FormatTimestamp(DateTime value) =>
        value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    internal static string FormatRange(FSharpOption<DateTime> start, FSharpOption<DateTime> finish) =>
        start is null || finish is null
            ? "no readings"
            : $"{FormatTimestamp(start)} to {FormatTimestamp(finish)}";
}

public partial class Home : ComponentBase, IAsyncDisposable
{
    private const long WarnFileBytes = 10L * 1024 * 1024;
    private const long MaxFileBytes = 50L * 1024 * 1024;
    private const int PreviewRows = 200;

    private static readonly string[] AllowedExtensions = [".csv", ".txt", ".zip", ""];

    private enum View
    {
        Intervals,
        DailyTotals
    }

    private enum ThemeChoice
    {
        System,
        Light,
        Dark
    }

    [Inject]
    private IJSRuntime Js { get; set; } = default!;

    private IJSObjectReference? _charts;
    private IJSObjectReference? _downloads;
    private IJSObjectReference? _theme;
    private DotNetObjectReference<Home>? _self;
    private NemData? _data;
    private FileSummaryView? _summary;
    private ChannelOption[] _channels = [];
    private PreviewRow[] _preview = [];
    private string? _fileName;
    private long _fileSize;
    private string? _errorTitle;
    private string? _errorDetail;
    private string? _errorNextStep;
    private string? _sizeWarning;
    private bool _emptyResult;
    private bool _busy;
    private string? _statusMessage;
    private string? _chartNote;
    private string? _chartSummary;
    private string? _previewNote;
    private string _unit = string.Empty;
    private string _selected = string.Empty;
    private double _parseMilliseconds;
    private View _view = View.Intervals;
    private ThemeChoice _themeChoice = ThemeChoice.System;

    private string StatusText => _busy ? "Reading your file..." : _statusMessage ?? string.Empty;

    private string ExportText =>
        _view == View.DailyTotals ? "Download CSV: daily totals" : "Download CSV: interval readings";

    private string ExportLabel =>
        _view == View.DailyTotals
            ? "Download the selected channel as daily totals CSV"
            : "Download the selected channel as interval readings CSV";

    protected override async Task OnInitializedAsync()
    {
        _theme = await Js.InvokeAsync<IJSObjectReference>("import", "./js/theme.js");
        _themeChoice = ParseTheme(await _theme.InvokeAsync<string>("initialize"));
    }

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
        await drop.InvokeVoidAsync("enable", "drop-zone", _self, MaxFileBytes);
    }

    private async Task OnFileSelected(InputFileChangeEventArgs args)
    {
        var file = args.File;

        if (!HasSupportedExtension(file.Name))
        {
            ShowUnsupportedFile(file.Name);
            return;
        }

        if (file.Size > MaxFileBytes)
        {
            ShowTooLarge(file.Name, file.Size);
            return;
        }

        try
        {
            _busy = true;
            _statusMessage = null;
            StateHasChanged();
            await Task.Yield();

            await using var stream = file.OpenReadStream(MaxFileBytes);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            await Parse(file.Name, buffer.ToArray());
        }
        catch (Exception error)
        {
            _busy = false;
            Clear();
            _fileName = file.Name;
            _errorTitle = "The file could not be read.";
            _errorNextStep = "Try choosing the file again, or pick a different export.";
            _errorDetail = error.Message;
        }
    }

    /// <summary>Called from file-drop.js when a file is dropped on the page.</summary>
    [JSInvokable]
    public async Task OnFileDropped(string fileName, byte[] bytes)
    {
        if (!HasSupportedExtension(fileName))
        {
            ShowUnsupportedFile(fileName);
            return;
        }

        if (bytes.LongLength > MaxFileBytes)
        {
            ShowTooLarge(fileName, bytes.LongLength);
            return;
        }

        try
        {
            await Parse(fileName, bytes);
        }
        catch (Exception error)
        {
            _busy = false;
            Clear();
            _fileName = fileName;
            _errorTitle = "The file could not be read.";
            _errorNextStep = "Try dropping the file again, or pick a different export.";
            _errorDetail = error.Message;
        }
    }

    /// <summary>Called from file-drop.js for a file that is too large to read.</summary>
    [JSInvokable]
    public void OnFileTooLarge(string fileName, long size)
    {
        ShowTooLarge(fileName, size);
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
        _busy = true;
        _statusMessage = "Reading your file...";

        if (bytes.Length > WarnFileBytes)
        {
            _sizeWarning =
                $"{fileName} is {FormatSize(bytes.Length)}. It is parsed in this tab, which can take a few seconds and a lot of memory. Files larger than {FormatSize(MaxFileBytes)} are not accepted.";
        }

        StateHasChanged();

        // Let the busy state paint before the parser takes the thread.
        await Task.Yield();
        await Task.Delay(1);

        var stopwatch = Stopwatch.StartNew();
        var result = NemFile.readBytes(ReadOptionsModule.defaults, fileName, bytes);
        stopwatch.Stop();

        _busy = false;
        _parseMilliseconds = stopwatch.Elapsed.TotalMilliseconds;

        if (!result.IsOk)
        {
            ShowParseError(result.ErrorValue);
            StateHasChanged();
            return;
        }

        _data = result.ResultValue;
        _summary = FileSummaryView.From(Summary.ofFile(_data));

        if (_summary.ChannelCount == 0 || _summary.ReadingCount == 0)
        {
            _emptyResult = true;
            _statusMessage = "No meter readings found in this file.";
            StateHasChanged();
            return;
        }

        _channels =
            _summary.Channels
                .Select(channel => new ChannelOption($"{channel.Nmi}|{channel.Channel}", channel.Nmi, channel.Channel, channel.Uom))
                .ToArray();
        _selected = _channels[0].Key;

        _statusMessage =
            $"Parsed {_summary.ReadingCount:N0} readings across {_summary.ChannelCount} channel(s) in {_parseMilliseconds:0} ms.";

        LoadPreview();
        StateHasChanged();

        await RenderChart();
    }

    private void ShowUnsupportedFile(string fileName)
    {
        Clear();
        _fileName = fileName;
        _errorTitle = "That file type is not supported.";
        _errorNextStep = "Choose the .csv, .txt or .zip file from the NEM12 or NEM13 export.";
        _errorDetail = $"File name: {fileName}";
        _statusMessage = "That file type is not supported.";
    }

    private void ShowTooLarge(string fileName, long size)
    {
        Clear();
        _fileName = fileName;
        _fileSize = size;
        _errorTitle = "That file is too large.";
        _errorNextStep = $"This page reads files up to {FormatSize(MaxFileBytes)}. Split the export into smaller files, or use the command line tool.";
        _errorDetail = $"{fileName} is {FormatSize(size)}.";
        _statusMessage = "That file is too large.";
    }

    private void ShowParseError(NemError error)
    {
        _errorDetail = NemErrorModule.describe(error);

        var (title, nextStep) = error switch
        {
            NemError.InvalidZip _ when _errorDetail.Contains("200 MB", StringComparison.Ordinal) =>
                ("The file inside the zip is too large.", "Try the unzipped NEM12 or NEM13 CSV instead."),
            NemError.InvalidZip _ =>
                ("That zip does not contain a meter data file.", "Unzip it and choose the .csv file inside, or re-export as a single CSV."),
            NemError.MissingHeader _ =>
                ("That file has no header (100) row.", "Choose the original export, or the NEM12 or NEM13 CSV that came with it."),
            NemError.InvalidVersion _ =>
                ("Only NEM12 and NEM13 files are supported.", "Check the version in the header (100) row of the file."),
            NemError.InvalidRow _ =>
                ("That does not look like a NEM12 or NEM13 file.", "Check the file has a header (100) row and NMI data rows: 200 and 300 for interval data, 250 for accumulated data."),
            _ =>
                ("That file could not be read.", "Try another export, or the CSV instead of the zip.")
        };

        _errorTitle = title;
        _errorNextStep = nextStep;
        _statusMessage = title;
    }

    private static bool HasSupportedExtension(string fileName) =>
        AllowedExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    private async Task OnChannelChanged()
    {
        LoadPreview();
        StateHasChanged();
        await RenderChart();
    }

    private async Task SetTheme(ThemeChoice choice)
    {
        var theme = _theme;

        if (theme is null)
        {
            return;
        }

        _themeChoice = ParseTheme(await theme.InvokeAsync<string>("set", ThemeName(choice)));
        StateHasChanged();
    }

    private static string ThemeName(ThemeChoice choice) =>
        choice switch
        {
            ThemeChoice.Light => "light",
            ThemeChoice.Dark => "dark",
            _ => "system"
        };

    private static ThemeChoice ParseTheme(string preference) =>
        preference switch
        {
            "light" => ThemeChoice.Light,
            "dark" => ThemeChoice.Dark,
            _ => ThemeChoice.System
        };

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
                        FileSummaryView.FormatTimestamp(reading.TStart),
                        FileSummaryView.FormatTimestamp(reading.TEnd),
                        value is null ? string.Empty : value.Value.ToString("0.###", CultureInfo.InvariantCulture),
                        reading.Uom,
                        reading.QualityMethod,
                        reading.EventDesc);
                })
                .ToArray();

        _previewNote = total <= PreviewRows
            ? $"{total:N0} interval readings"
            : $"Showing the first {PreviewRows} of {total:N0} interval readings";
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
            _chartSummary = null;
            StateHasChanged();
            return;
        }

        var starts = series.Value.Starts;
        var values = series.Value.Values;
        _unit = series.Value.Uom;

        // One bucket per pixel column, keeping the minimum, the maximum and any gap.
        var width = await charts.InvokeAsync<int>("width", "chart");
        var buckets = Math.Clamp(width > 0 ? width : 800, 240, 2000);
        var (xs, ys, downsampled) = Downsample(starts, values, buckets);

        var numbers = values.Where(value => !double.IsNaN(value)).ToArray();
        var missing = values.Length - numbers.Length;
        var minimum = numbers.Length > 0 ? numbers.Min() : double.NaN;
        var maximum = numbers.Length > 0 ? numbers.Max() : double.NaN;

        var gaps = missing > 0
            ? $", {missing:N0} missing {(missing == 1 ? "reading" : "readings")} drawn as {(missing == 1 ? "a gap" : "gaps")}"
            : string.Empty;

        _chartSummary =
            $"Showing {starts.Length:N0} interval readings from {FileSummaryView.FormatTimestamp(starts[0])} to {FileSummaryView.FormatTimestamp(starts[^1])}, {series.Value.Uom}, minimum {minimum:0.###}, maximum {maximum:0.###}{gaps}.";

        _chartNote =
            $"Points are interval starts in NEM market time. {starts.Length:N0} readings of {series.Value.IntervalLength} minutes"
            + (downsampled ? $", drawn as minimum, maximum and gaps over {buckets} columns." : ".")
            + (missing > 0 ? " Missing readings are marked with a dashed line." : string.Empty)
            + " The preview below has the same readings as a table.";

        StateHasChanged();
        await charts.InvokeVoidAsync(
            "render",
            "chart",
            xs,
            new[] { $"{nmi} {channel} ({series.Value.Uom})" },
            new[] { ys },
            new[] { "line" },
            series.Value.Uom);
    }

    private async Task RenderDailyTotals(IJSObjectReference charts, string nmi, string channel)
    {
        var totals = Summary.dailyTotalsForChannel(nmi, channel, _data);

        if (totals.Length == 0)
        {
            _chartNote = "No daily totals for this channel.";
            _chartSummary = null;
            StateHasChanged();
            return;
        }

        var xs = totals.Select(total => MarketSeconds(total.Day)).ToArray();
        var complete = totals.Select(total => total.MissingReadings == 0 ? (double?)total.Total : null).ToArray();
        var incomplete = totals.Select(total => total.MissingReadings > 0 ? (double?)total.Total : null).ToArray();
        var incompleteDays = totals.Count(total => total.MissingReadings > 0);
        var uom = totals[0].Uom;
        _unit = uom;

        var series = incompleteDays > 0
            ? new[]
            {
                new ChartSeries("Complete days", complete, true),
                new ChartSeries("Days with missing readings", incomplete, true)
            }
            : new[] { new ChartSeries("Daily total", complete, true) };

        var numbers = totals.Select(total => total.Total).ToArray();

        _chartSummary =
            $"Showing {totals.Length:N0} daily totals from {totals[0].Day:yyyy-MM-dd} to {totals[totals.Length - 1].Day:yyyy-MM-dd}, {uom}, minimum {numbers.Min():0.###}, maximum {numbers.Max():0.###}"
            + (incompleteDays > 0 ? $". {incompleteDays} day(s) have missing readings." : ".");

        _chartNote =
            $"{totals.Length:N0} days, {numbers.Sum():N3} {uom} in total"
            + (incompleteDays > 0
                ? $". {incompleteDays} day(s) have missing readings and are shown separately; the CSV has the missing count for each day."
                : ".")
            + " Times are NEM market time.";

        StateHasChanged();
        await charts.InvokeVoidAsync(
            "render",
            "chart",
            xs,
            series.Select(item => item.Label).ToArray(),
            series.Select(item => item.Values).ToArray(),
            series.Select(item => item.Bars ? "bars" : "line").ToArray(),
            uom);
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
                new[] { "nmi,channel,day,total,uom,quality,readings,valid_readings,missing_readings" }
                .Concat(Summary.dailyTotalsForChannel(nmi, channel, _data)
                    .Select(total =>
                        string.Join(",",
                            CsvField(total.Nmi),
                            CsvField(total.Channel),
                            total.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            total.Total.ToString(CultureInfo.InvariantCulture),
                            CsvField(total.Uom),
                            CsvField(total.Quality),
                            total.ReadingCount.ToString(CultureInfo.InvariantCulture),
                            total.ValidReadings.ToString(CultureInfo.InvariantCulture),
                            total.MissingReadings.ToString(CultureInfo.InvariantCulture))))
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

    /// <summary>Minimum, maximum and gap markers per bucket, so spikes and holes survive.</summary>
    private static (double[] Xs, double?[] Ys, bool Downsampled) Downsample(
        DateTime[] starts,
        double[] values,
        int buckets)
    {
        if (starts.Length <= buckets * 2)
        {
            return (starts.Select(MarketSeconds).ToArray(), Gaps(values), false);
        }

        var xs = new List<double>(buckets * 3);
        var ys = new List<double?>(buckets * 3);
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
            var gap = -1;

            for (var index = from; index < to; index++)
            {
                if (double.IsNaN(values[index]))
                {
                    if (gap < 0)
                    {
                        gap = index;
                    }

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

            var points = new List<int> { minimum, maximum };

            if (gap >= 0)
            {
                points.Add(gap);
            }

            foreach (var index in points.Distinct().Order())
            {
                xs.Add(MarketSeconds(starts[index]));
                ys.Add(index == gap ? null : values[index]);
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
        _chartSummary = null;
        _previewNote = null;
        _sizeWarning = null;
        _errorTitle = null;
        _errorDetail = null;
        _errorNextStep = null;
        _emptyResult = false;
        _busy = false;
        _statusMessage = null;
        _unit = string.Empty;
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

        if (_theme is not null)
        {
            try
            {
                await _theme.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }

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
