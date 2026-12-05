# nemreader-dotnet

[![NuGet](https://img.shields.io/nuget/v/NemReader.svg)](https://www.nuget.org/packages/NemReader)
[![CI](https://github.com/hoangdungt2/nemreader-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/hoangdungt2/nemreader-dotnet/actions/workflows/ci.yml)

An F# library for reading the Australian Energy Market Operator (AEMO) meter
data file formats:

- **NEM12** for interval data, such as smart meters
- **NEM13** for accumulated data, such as older manually read meters

This is a port of the Python [nem-reader](https://github.com/aguinane/nem-reader)
library. The parsing rules and the example test files come from that project.
The F# version keeps the same behaviour, and adds a functional API with
immutable data and results instead of exceptions.

The library has no dependencies beyond `FSharp.Core`.

**Try it in your browser:** <https://nemreader.josevu.com>. Drop a NEM12 or
NEM13 file on the page and it is parsed in the tab, never uploaded.

No file to hand, or not sure where to get one? [How to get your NEM12 meter data
file](https://nemreader.josevu.com/guide/nem12/) covers the distributor portals
and request forms for each state, and what to ask your retailer for.

![The NemReader web page with a sample NEM12 file open: the file drop zone, a summary of the file, an interval chart with one reading under the cursor, and the channel table](docs/screenshot.png)

## Supported frameworks

The library targets `netstandard2.0` and `net8.0`, so it works on .NET Framework
4.6.1 and later, and on .NET 6, 8, 10 and newer. The `net8.0` build carries the
trimming metadata that linker enabled apps, including Blazor WebAssembly, use
to drop the parts of the library they do not call. The command line project and
the tests target .NET 8 (LTS).

## Install

```
dotnet add package NemReader
```

## Reading a file

`NemFile.read` accepts a path to a CSV file or a zip archive. Zip archives are
detected from their contents, so file names do not matter, and the first CSV
entry inside an archive is the one that gets read.

```fsharp
open System
open NemReader

// Plain CSV files and single entry zip archives both work.
let path = "NEM12.zip"

match NemFile.read path with
| Ok data ->
  printfn $"{data.Header.VersionHeader} file created {data.Header.CreationDate}"

  for nmi in NemData.nmis data do
    let channels = String.concat ", " (NemData.channels nmi data)
    printfn $"{nmi} has channels {channels}"

  for reading in data.Readings["VABD000163"]["E1"] |> List.truncate 3 do
    printfn $"{reading.TStart} to {reading.TEnd}: {reading.ReadValue} {reading.Uom}"
| Error error ->
  printfn $"Could not read {path}: {NemError.describe error}"
```

`NemData` holds the header, the readings (nested by NMI and channel) and the
B2B transactions. Anything the parser could not use, such as a skipped record
or a missing end of data row, is collected in `Warnings` rather than logged.

Missing header rows and other quirks of real world files are tolerated by
default. Use `NemFile.readWith { Strict = true }` to require a header row, and
`NemFile.readStream` to read from an open stream.

Files are decoded as UTF-8. When the bytes are not valid UTF-8 they are decoded
as Latin-1, which is what most single byte exports turn out to be, instead of
producing replacement characters and a page of parser warnings.

## Using NemReader from C#

Most .NET code is written in C#, and the library is just an assembly, so you can
call it from a C# project without any wrappers. The package works the same way
from either language:

```
dotnet add package NemReader
```

F# modules become static classes, so `NemFile.read` is called as written, while
the companion modules come through with a `Module` suffix: `NemData.nmis` is
`NemDataModule.nmis` and `NemError.describe` is `NemErrorModule.describe`.

```csharp
using System;
using System.Linq;
using Microsoft.FSharp.Core;
using NemReader;

var path = "Example_NEM12_actual_interval.csv";
var result = NemFile.read(path);

if (result.IsOk)
{
    var data = result.ResultValue;
    Console.WriteLine($"{data.Header.VersionHeader}, created {OptionModule.ToNullable(data.Header.CreationDate):yyyy-MM-dd HH:mm}");

    foreach (var nmi in NemDataModule.nmis(data))
    {
        var channels = NemDataModule.channels(nmi, data);
        Console.WriteLine($"{nmi} has channels {string.Join(", ", channels)}");

        foreach (var channel in channels)
        {
            if (!data.Readings.TryGetValue(nmi, out var byChannel)) continue;
            if (!byChannel.TryGetValue(channel, out var readings)) continue;

            foreach (var reading in readings.Take(3))
            {
                double? value = OptionModule.ToNullable(reading.ReadValue);
                Console.WriteLine($"  {channel} {reading.TStart:yyyy-MM-dd HH:mm} {value:F3} {reading.Uom}");
            }
        }
    }
}
else
{
    Console.WriteLine($"Could not read {path}: {NemErrorModule.describe(result.ErrorValue)}");
}
```

Against `tests/NemReader.Tests/examples/unzipped/Example_NEM12_actual_interval.csv`
this prints:

```
NEM12, created 2004-05-01 11:35
VABD000163 has channels E1, Q1
  E1 2004-02-01 00:00 1.111 kWh
  E1 2004-02-01 00:30 1.111 kWh
  E1 2004-02-01 01:00 1.111 kWh
  Q1 2004-02-01 00:00 2.222 kVArh
  Q1 2004-02-01 00:30 2.222 kVArh
  Q1 2004-02-01 01:00 2.222 kVArh
```

A few notes on the types you will meet:

- `NemFile.read` returns `FSharpResult<NemData, NemError>`. Check `IsOk` or
  `IsError`, then read `ResultValue` or `ErrorValue`. A bad file is a value, not
  an exception, so there is nothing to catch.
- `Readings` is an F# map from NMI to a map of channel to readings. It
  implements `IReadOnlyDictionary`, so `TryGetValue`, `Keys`, `Values` and the
  indexer all work; `data.Readings["VABD000163"]["E1"]` is fine as well.
- F# lists are `IEnumerable<T>`, so the readings for a channel, `Warnings` and
  the results of `NemDataModule.nmis` and `NemDataModule.channels` all work with
  LINQ.
- Optional values are `FSharpOption<T>`. `OptionModule.ToNullable` turns
  `Reading.ReadValue` into a `double?` and dates such as
  `Header.CreationDate` into a `DateTime?`; when you want the value itself,
  `OptionModule.IsSome` and `FSharpOption<T>.Value` are the pair to use.
- The package brings `FSharp.Core` with it, so `Microsoft.FSharp.Core` and
  `Microsoft.FSharp.Collections` are available without adding anything else.

## Tables

`Outputs.longFrame` returns one row per reading with `nmi`, `suffix`, `serno`,
`t_start`, `t_end`, `value`, `quality`, `evt_code` and `evt_desc` columns.
`Outputs.wideFrame` returns one row per interval with one column per channel,
which is the shape you want for charting.

```fsharp
let options = { DataOptions.defaults with SetInterval = Some 30 }

match Outputs.wideFrame options data with
| Some frame ->
  let columns = String.concat ", " frame.Columns
  printfn $"Columns: {columns}"
  printfn $"Rows: {Frame.count frame}"

  let total =
    frame
    |> Frame.filter (fun row -> Frame.cellText "nmi" row = Some "VABD000163")
    |> Frame.sumColumn "E1"

  printfn $"Total E1: {total}"
| None ->
  printfn "No readings in this file"
```

`SplitDays` splits readings that cover more than one day, and `SetInterval`
resamples to a fixed number of minutes. Longer intervals are split evenly and
shorter intervals are aggregated, with kWh values summed and everything else
averaged.

`Frame` is a small immutable table of named columns and rows of `Cell` values,
with helpers to read columns, filter rows, rename or drop columns, and write
CSV.

## Summaries

`Summary.ofFile` describes a parsed file, which is the part a user interface
needs before it plots anything:

```fsharp
let summary = Summary.ofFile data

printfn $"{summary.VersionHeader}: {summary.NmiCount} NMI(s), {summary.ChannelCount} channel(s)"
printfn $"{summary.ReadingCount} readings, {summary.MissingCount} missing"

for channel in summary.Channels do
  printfn $"{channel.Nmi}[{channel.Channel}] {channel.IntervalLength} min, {channel.ReadingCount} readings"
```

`Summary.channelSummaries` returns just the channels, and `Summary.series`
returns one channel's readings as parallel `Starts` and `Values` arrays, with
`nan` where a reading is missing:

```fsharp
match Summary.series "VABD000163" "E1" data with
| Some series ->
  printfn $"{series.Starts.Length} points of {series.IntervalLength} minutes in {series.Uom}"
| None ->
  printfn "No readings for that channel"
```

`Summary.dailyTotals` returns one `DailyTotal` per channel per day with the
total, unit, reading count and quality method (`"V"` when a day mixes several),
and `Summary.dailyTotalsForChannel` narrows it to one channel. These are the
numbers behind the daily totals CSV, without the CSV in the way.

## CSV output

```fsharp
Outputs.outputAsCsv "input.zip" "out" None
|> Result.iter (List.iter (fun path -> printfn $"Created {path}"))

Outputs.outputAsDailyCsv "input.zip" "out"
|> Result.iter (fun path -> printfn $"Created {path}")
```

`outputAsCsv` writes one transposed CSV per NMI, and `outputAsDailyCsv` writes
a daily totals file. Both take the input file and an output directory.

## Command line

The `src/NemReader.Cli` project is a small console front end.

```
nemreader list-nmis <file>
nemreader output-csv <file> [--set-interval <minutes>] [--outdir <directory>]
nemreader output-csv-daily <file> [--outdir <directory>]
nemreader --version
```

Add `--verbose` to print parser warnings. From a clone:

```
dotnet run --project src/NemReader.Cli -- list-nmis "tests/NemReader.Tests/examples/unzipped/Example_NEM12_actual_interval.csv"
```

```
The following NMI[suffix] exist in this file:
VABD000163[E1,Q1]
```

## In the browser

`web/NemReader.Web` is a Blazor WebAssembly page that reads files with
`NemFile.readBytes` in the tab, shows a summary and plots a channel. Nothing is
uploaded, so it needs static hosting and nothing else. It is published at
<https://nemreader.josevu.com>, and the page explaining how to get a file is at
<https://nemreader.josevu.com/guide/nem12/>. Build, test and size notes are in
[web/README.md](web/README.md).

## Differences from the Python original

The file format handling and the test expectations are the same. The API is
not, because F# leans on immutable records and results.

- The `NEMFile` object is replaced by functions that return `NemData`.
- Errors are returned as `Result<NemData, NemError>` instead of raised.
- Parser messages are returned in `NemData.Warnings` instead of being logged;
  `--verbose` prints them.
- The polars data frames are replaced by the built in `Frame` type, so there is
  no DataFrame dependency. The CSV outputs are written with a small built in
  writer.
- `Reading.ReadValue` is a `float option`, since a missing value is not the
  same as zero. Quality methods are strings, empty when the file has none.
- `read_nem_file(path, ignore_missing_header)` in the original passes its flag
  into the parser's `strict` option, which does the opposite of its name. Here
  the option is called `ReadOptions.Strict` and means what it says.
- The original's daily CSV path for NEM13 channels passes the whole readings
  map to the multi day splitter, which raises a `TypeError`. This version
  splits each NEM13 channel's readings, and always flattens NEM13 readings even
  when the end of data row is missing.
- Aggregated readings take their unit from the group being averaged rather than
  from the last reading in the file.
- The `include_serno` option of the wide data frame is gone. The original
  dropped the column during the pivot anyway, so it had no effect.

## Development

```
dotnet build
dotnet test
```

The repository includes a `global.json` that selects the .NET 8 SDK, so the
build matches CI. The test project uses xunit and the example files from the
original repository, under `tests/NemReader.Tests/examples`.

## Support

If this is useful, a star on GitHub helps other people find it.

## Credits

This library is a port of [nem-reader](https://github.com/aguinane/nem-reader)
by Alex Guinman. The example files in `tests/NemReader.Tests/examples` come
from that project.

## License

MIT. See [LICENSE](LICENSE). The original copyright notice is kept in full.
