# NemReader web

A Blazor WebAssembly front end for the NemReader library. Drop a NEM12 or
NEM13 file on the page (or try the generated sample) and see what is in it:
a summary, the channels, an interval chart, daily totals, a CSV export and a
readings preview.

Everything runs in the browser: the file is read with `NemFile.readBytes` from
memory, and the page makes no network requests once it has loaded. Static
hosting is all it needs.

## Run it

The `web/global.json` pins the .NET 10 SDK, which is why the commands are run
from this folder. The library itself still builds with the .NET 8 SDK from the
repository root.

```
cd web/NemReader.Web
dotnet run
```

Then open the URL printed in the console and pick a file from
`tests/NemReader.Tests/examples/unzipped`, or press "Try a sample".

## Publish it

```
rm -rf ../../artifacts/web
cd web/NemReader.Web && dotnet publish -c Release -o ../../artifacts/web
```

Clean the output directory first: assemblies are fingerprinted, so a stale
publish leaves the previous copies of `NemReader.Web.*.wasm` behind.

The deployable output is `artifacts/web/wwwroot`. Serve that folder over HTTPS
with correct MIME types, and nothing else is required: no server, no API, no
runtime.

`InvariantGlobalization` is on, so no ICU data is downloaded and the browser
locale does not affect parsing. The library parses with
`CultureInfo.InvariantCulture` throughout, so this is safe.

## What the page does

- Reads a file through the picker or drag and drop, up to 50 MB, and warns
  above 10 MB because parsing happens on the UI thread.
- Shows the header version, NMI and channel counts, reading and missing counts,
  interval length and the first and last reading.
- Plots the selected channel as intervals, or as daily totals taken from
  `Summary.dailyTotalsForChannel`.
- Downsamples the interval chart to one min/max bucket per pixel column, so
  spikes are still visible when a year of readings is on screen.
- Exports the selected channel as CSV, either the interval readings or the
  daily totals, built and saved in the browser.
- Previews the first 200 readings of the selected channel.
- Generates a 30 day synthetic NEM12 file in the tab, so the page can be tried
  without a real file.
- Labels every time as NEM market time (AEST, no daylight saving), including
  the chart axis and the table headings.

The C# in `Home.razor.cs` is deliberately thin. Parsing, summaries, daily
totals and the plotted arrays all come from the library (`NemFile.readBytes`,
`Summary.ofFile`, `Summary.series`, `Summary.dailyTotalsForChannel`).

## Size

Measured on the publish above, brotli sizes are what a host would send when it
compresses on the fly (Cloudflare, for example):

| | |
| --- | --- |
| Published files | 57 |
| Uncompressed | 10.20 MB |
| Brotli | 3.11 MB |

The biggest contributors to the 3.11 MB:

| File | Brotli |
| --- | --- |
| `dotnet.native.wasm` (the runtime) | 954 KB |
| `FSharp.Core` | 749 KB |
| `System.Private.CoreLib` | 515 KB |
| `System.Text.Json` | 124 KB |
| `System.Linq.Expressions` | 112 KB |
| `NemReader` (trimmed) | 51 KB |
| `NemReader.Web` | 19 KB |
| uPlot | 20 KB |

`System.Text.Json` and the configuration assemblies come with
`WebAssemblyHostBuilder` and are not used by this page. `FSharp.Core` is worth
749 KB because the shipped package carries no trim annotations, so the linker
copies it whole; trimming the library itself does work (the CLI and CSV writers
are gone from `NemReader.wasm`).

Publishing with `-p:TrimMode=full` produced byte for byte the same output, so
there is nothing to gain there right now. AOT is deliberately off: it would add
tens of megabytes for a parser that spends its time on strings, not arithmetic.

## Tests

`web/tests/smoke.mjs` serves the published site (or a live one), loads it in
headless Chromium, and checks the sample, the picker, drag and drop, the
preview table, both CSV downloads, both chart views, the privacy wording, and
that no network request happens while a file is parsed.

```
cd web/tests
npm install
npx playwright install chromium
node smoke.mjs                                   # against ../../artifacts/web/wwwroot
node smoke.mjs --url https://example.com         # against a live site
SMOKE_BIG_FILE=1 node smoke.mjs                  # also checks the 10 MB warning
```

The large file check builds an 11 MB file and parses it, which takes around ten
seconds, so it is opt in.

## Layout

```
web/
  global.json             .NET 10 SDK for this folder
  NemReader.Web/          Blazor WebAssembly app
    Home.razor            the page
    Home.razor.cs         file reading, parse, view models, chart data, CSV
    wwwroot/js/           uPlot 1.6.32, chart wrapper, file drop, download
  tests/                  headless browser smoke test
```

## Notes

- NEM files are dated in market time (AEST, no daylight saving). Timestamps are
  passed to the chart as seconds since the epoch with the wall clock preserved,
  so the axis shows the time in the file rather than the time on the reader's
  machine.
- Missing readings are sent to the chart as nulls and drawn as gaps, never as
  zero.
- Parsing runs on the UI thread, so a large file blocks the page while it is
  read; the 10 MB warning and 50 MB cap keep that predictable.
- uPlot is vendored in `wwwroot/js` (MIT, license file included) so the page
  never talks to a CDN.

## Not here yet

A worker for large files, channel overlays, offline install, and the deploy
pipeline.
