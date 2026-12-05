# NemReader web

A Blazor WebAssembly front end for the NemReader library. Drop a NEM12 or
NEM13 file on the page (or try the generated sample) and see what is in it:
a summary, the channels, an interval chart, daily totals, a CSV export and a
readings preview. The header links to josevu.com, and the footer links to the
library on GitHub and NuGet.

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
  above 10 MB because parsing happens on the UI thread. The size and the file
  extension are checked before anything is read, a drop is checked before the
  bytes are pulled into the tab, and a zip entry may not expand past 200 MB.
- Shows the header version, NMI and channel counts, reading and missing counts,
  interval length and the first and last reading.
- Plots the selected channel as intervals, or as daily totals taken from
  `Summary.dailyTotalsForChannel`. Days with missing readings get their own
  colour and legend entry, and the CSV carries valid and missing counts.
- Downsamples the interval chart to one min/max bucket per pixel column, so
  spikes are still visible when a year of readings is on screen.
- Exports the selected channel as CSV, either the interval readings or the
  daily totals, built and saved in the browser.
- Previews the first 200 readings of the selected channel.
- Generates a 30 day synthetic NEM12 file in the tab, so the page can be tried
  without a real file.
- Labels every time as NEM market time (AEST, no daylight saving), including
  the chart axis and the table headings, and says that plotted points are
  interval starts.
- Keeps the layout usable on a phone: tables scroll inside their own region,
  the chart is sized to its container, and the summary folds into two columns.
- Offers System, Light and Dark in the header. The choice is applied by an
  inline script before the first paint, follows `prefers-color-scheme` while
  System is selected, and redraws the chart axes, grid, series, bars, legend,
  gap markers and cursor when it changes.
- Stores the theme name and nothing else in `localStorage`. The file itself is
  never written to storage, and the privacy note says so.
- Describes the chart in text for assistive technology, holds text to at least
  4.5:1 and chart lines to at least 3:1 in both themes, and keeps controls at
  least 44px tall.
- Explains failures: unsupported files, zips without a CSV, and files that are
  not NEM12 or NEM13 get a next step, with the parser message in a details
  line. Empty files and files without channels say "No meter readings found"
  instead of showing an empty summary.

The C# in `Home.razor.cs` is deliberately thin. Parsing, summaries, daily
totals and the plotted arrays all come from the library (`NemFile.readBytes`,
`Summary.ofFile`, `Summary.series`, `Summary.dailyTotalsForChannel`).

## Size

Measured on the publish above, brotli sizes are what a host would send when it
compresses on the fly (Cloudflare, for example):

| | |
| --- | --- |
| Published files | 59 |
| Uncompressed | 10.24 MB |
| Brotli | 3.12 MB |

The biggest contributors to the 3.11 MB:

| File | Brotli |
| --- | --- |
| `dotnet.native.wasm` (the runtime) | 954 KB |
| `FSharp.Core` | 749 KB |
| `System.Private.CoreLib` | 515 KB |
| `System.Text.Json` | 124 KB |
| `System.Linq.Expressions` | 112 KB |
| `NemReader` (trimmed) | 52 KB |
| `NemReader.Web` | 20 KB |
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
headless Chromium, and runs 127 checks: the sample, the picker, drag and drop,
the collapsed preview, both CSV downloads and both chart views, the incomplete
day marker, the empty file and non-NEM states, no sideways scrolling at 390px,
and that no network request happens while a file is parsed. It also covers the
theme switch (System follows an emulated `prefers-color-scheme`, the choice
survives a reload, the inline script applies it before the app boots), the
chart colours and cursor in both themes, the contrast of the theme tokens, the
footer and metadata links, and that the only stored key is the theme.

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

## Deploy

The site is static, so any host that serves files works. It is deployed to
Cloudflare Pages as the `nemreader` project, direct upload, with
`nemreader.josevu.com` attached.

`wwwroot/_headers` sets long lived caching for the fingerprinted `_framework`
files and no caching for `index.html`; `wwwroot/_redirects` sends unknown paths
to the app shell so deep links work. Both land in the publish output.

`.github/workflows/web.yml` builds, smoke tests and deploys on pushes to `main`
that touch the web app or the library, and on manual runs. It needs two
repository secrets:

| Secret | What it is |
| --- | --- |
| `CLOUDFLARE_API_TOKEN` | API token with the Cloudflare Pages edit permission |
| `CLOUDFLARE_ACCOUNT_ID` | The Cloudflare account id |

Deploys from any other branch are skipped on purpose: the workflow builds and
tests them but does not publish. To deploy by hand:

```
rm -rf artifacts/web
cd web/NemReader.Web && dotnet publish -c Release -o ../../artifacts/web
cd ../../web/NemReader.Web && npx wrangler pages deploy ../../artifacts/web/wwwroot --project-name nemreader --branch main
```

## Layout

```
web/
  global.json             .NET 10 SDK for this folder
  NemReader.Web/          Blazor WebAssembly app
    Home.razor            the page
    Home.razor.cs         file reading, parse, view models, chart data, CSV
    wwwroot/js/           uPlot 1.6.32, chart wrapper, theme, drop, download
  tests/                  headless browser smoke test
```

## Notes

- The theme choice lives in `localStorage` under `nemreader-theme`; it is the
  only key the page writes. `index.html` reads it before the first paint, and
  `js/theme.js` keeps the system preference in sync while System is selected.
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

## Static files around the app

Cloudflare Pages serves a real file before it applies `_redirects`, so these sit
next to `index.html` and are never swallowed by the `/*` app shell rule:

- `wwwroot/robots.txt` and `wwwroot/sitemap.xml`, with the content types set in
  `_headers` as well as by their extensions.
- `wwwroot/guide/nem12/index.html`, "How to get your NEM12 meter data file": a
  plain HTML page with its own title, canonical link, Article structured data
  and share tags, a contents list, and one section per state. It follows the
  system colour scheme, needs no JavaScript, and `_redirects` sends
  `/guide/nem12` to the version with the slash. The app links to it from the
  footer, from the drop zone and from the empty state.
- `wwwroot/og-image.png`, the 1200x630 share card. Regenerate it with
  `cd tests && node og-image.mjs`; it is drawn in headless Chromium from the
  markup in that script, in the same blue tile style as `favicon.svg`.
- `docs/screenshot.png`, the screenshot in the top level README. Regenerate it
  with `cd tests && node screenshot.mjs` after a publish; it loads the built in
  sample and hovers the chart so the legend shows a reading.
- `wwwroot/index.html` carries a static summary inside `#app` so the page says
  what it is before the WebAssembly bundle loads, and a `<noscript>` note.
  Blazor replaces the summary when it renders.

`node smoke.mjs` checks that each of these is served as itself with the right
content type, and that the share image stays under 300 KB.

## Not here yet

A worker for large files, channel overlays, offline install, and the deploy
pipeline.
