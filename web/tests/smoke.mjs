// Loads the app in headless Chromium, exercises the main paths, and checks that
// parsing stays inside the browser.
//
//   node smoke.mjs                                  # serves ../../artifacts/web/wwwroot
//   node smoke.mjs <publishDir> [sampleFile]        # serves another build
//   node smoke.mjs --url https://example.com        # runs against a live site
//
// Set SMOKE_BIG_FILE=1 to also check the large file warning. It builds a file
// just over 10 MB and parses it, which is slow on purpose.
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";
import { startServer } from "./serve.mjs";

const arguments_ = process.argv.slice(2);
let url = null;
let publishDir = null;
let sample = null;

for (let index = 0; index < arguments_.length; index++) {
  if (arguments_[index] === "--url") {
    url = arguments_[++index];
  } else if (!publishDir) {
    publishDir = arguments_[index];
  } else if (!sample) {
    sample = arguments_[index];
  }
}

publishDir ??= fileURLToPath(new URL("../../artifacts/web/wwwroot/", import.meta.url));
sample ??= fileURLToPath(
  new URL("../../tests/NemReader.Tests/examples/unzipped/Example_NEM12_actual_interval.csv", import.meta.url)
);

const failures = [];

function check(condition, message) {
  if (condition) {
    console.log(`  ok   ${message}`);
  } else {
    failures.push(message);
    console.log(`  FAIL ${message}`);
  }
}

function buildLargeFile(bytes) {
  const lines = ["100,NEM12,202403010900,SAMPLE,SAMPLE", "200,SAMPLE0002,E1,1,E1,N1,SAMPLE02,kWh,30,"];
  const values = Array.from({ length: 48 }, (_, index) => (1 + index / 100).toFixed(2)).join(",");
  lines.push(`300,20240301,${values},,,,`);

  const filler = "\n".repeat(1024 * 1024);
  let text = lines.join("\n") + "\n";

  while (text.length < bytes) {
    text += filler;
  }

  return text;
}

async function loadSample(page) {
  await page.click("button:has-text('Try a sample')");
  await page.waitForSelector("text=SAMPLE0001", { timeout: 180000 });
  await page.waitForSelector("#chart canvas", { timeout: 180000 });
}

const server = url ? null : await startServer(publishDir);
const baseUrl = url ?? server.url;
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1100, height: 1000 } });

const errors = [];
const requests = [];

page.on("pageerror", (error) => errors.push(String(error)));
page.on("console", (message) => {
  if (message.type() === "error") {
    errors.push(message.text());
  }
});
page.on("request", (request) => requests.push(request.url()));

try {
  console.log(`Testing ${baseUrl}`);
  await page.goto(baseUrl, { waitUntil: "load" });
  await page.waitForSelector("#drop-zone", { timeout: 180000 });
  await page.waitForLoadState("networkidle");

  // The page imports its JavaScript modules after the first render. Wait for
  // those one-off requests before measuring anything about parsing.
  await page.waitForFunction(
    () => {
      const names = performance.getEntriesByType("resource").map((entry) => entry.name);
      return names.some((name) => name.includes("/js/file-drop.js")) && names.some((name) => name.includes("/js/nemreader-charts.js"));
    },
    { timeout: 60000 }
  );
  await page.waitForTimeout(300);

  check(true, "the app boots and renders the drop zone");

  const privacy = (await page.textContent(".privacy")).replace(/\s+/g, " ").trim();
  check(
    privacy === "Your file is processed in this browser and is not uploaded. Downloads you choose to save stay on your device.",
    `the privacy note uses the agreed wording (${privacy})`
  );
  check(!/secure|nothing is saved/i.test(privacy), "the privacy note makes no extra claims");

  const fileLabel = await page.textContent("label[for='file-input']");
  check(/meter data file/i.test(fileLabel), "the file input has a visible label");
  check((await page.getAttribute("input[type=file]", "aria-describedby")) === "file-hint", "the file input is described by its instructions");

  // Sample data, generated in the browser.
  let requestsBeforeParse = requests.length;
  await loadSample(page);

  const summary = await page.textContent(".facts");
  check(/NEM12/.test(await page.textContent(".panel")), "the sample parses as NEM12");
  check(/1,440/.test(summary), "the sample reports 1,440 readings");
  check(/2024-03-01 00:00/.test(summary), "the first interval start is shown with its time");
  check(/2024-03-31 00:00/.test(summary), "the last interval end is shown with its time");
  check(/Last interval ends/i.test(summary), "the last reading is labelled as an interval end");
  check(/30 min/.test(summary), "the interval length is shown");

  const requestsAfterParse = requests.slice(requestsBeforeParse);
  check(requestsAfterParse.length === 0, `the sample is parsed without network requests (${requestsAfterParse.join(", ") || "none"})`);

  const chartAria = await page.getAttribute("#chart", "aria-label");
  check(/Showing 1,440 interval readings/.test(chartAria), "the chart carries a text summary for assistive technology");
  check(/minimum/i.test(chartAria) && /maximum/i.test(chartAria), "the chart summary includes the value range");
  check(/interval starts/i.test(await page.textContent(".chart-note")), "the chart explains that points are interval starts");

  const preview = page.locator("details.preview");
  check(!(await preview.evaluate((node) => node.open)), "the preview starts collapsed");
  await preview.locator("summary").click();
  check((await page.locator("table.readings tbody tr").count()) === 200, "the preview shows the first 200 rows once expanded");
  check(/first 200 of 1,440/i.test(await preview.textContent()), "the preview says it is truncated");
  check(/always shows interval readings/i.test(await preview.textContent()), "the preview explains its scope");

  // Intervals CSV.
  check((await page.textContent("button:has-text('Download CSV')")).includes("interval readings"), "the export is labelled with its scope");
  const [intervalsDownload] = await Promise.all([
    page.waitForEvent("download"),
    page.click("button:has-text('Download CSV')")
  ]);
  const intervalsCsv = readFileSync(await intervalsDownload.path(), "utf8");
  check(intervalsDownload.suggestedFilename() === "SAMPLE0001_E1_intervals.csv", `the intervals CSV is named for the channel (${intervalsDownload.suggestedFilename()})`);
  check(intervalsCsv.startsWith("nmi,channel,start_nem_time,end_nem_time,value,uom,quality"), "the intervals CSV has a header row");
  check(intervalsCsv.trimEnd().split("\n").length === 1441, "the intervals CSV has 1,440 rows");

  // Daily totals, including the day with a missing reading.
  await page.click("button:has-text('Daily totals')");
  await page.waitForTimeout(600);
  check((await page.getAttribute("button:has-text('Daily totals')", "aria-pressed")) === "true", "the daily totals toggle is pressed");
  const dailyNote = await page.textContent(".chart-note");
  check(/30 days/.test(dailyNote), "the daily view reports 30 days");
  check(/1 day\(s\) have missing readings/.test(dailyNote), "the daily view marks the incomplete day");
  check(/Days with missing readings/.test(await page.textContent(".chart")), "the incomplete day has its own legend entry");

  const [dailyDownload] = await Promise.all([
    page.waitForEvent("download"),
    page.click("button:has-text('Download CSV')")
  ]);
  const dailyCsv = readFileSync(await dailyDownload.path(), "utf8");
  const dailyRows = dailyCsv.trimEnd().split("\n");
  check(dailyDownload.suggestedFilename() === "SAMPLE0001_E1_daily_totals.csv", "the daily CSV is named for the view");
  check(dailyRows[0] === "nmi,channel,day,total,uom,quality,readings,valid_readings,missing_readings", "the daily CSV has a missing readings column");
  check(dailyRows.length === 31, "the daily CSV has 30 rows");
  check(dailyRows.some((row) => row.startsWith("SAMPLE0001,E1,2024-03-10") && row.endsWith(",48,47,1")), "the incomplete day exports its missing count");

  await page.click("button:has-text('Intervals')");
  await page.waitForTimeout(500);
  check((await page.getAttribute("button:has-text('Intervals')", "aria-pressed")) === "true", "the intervals toggle is pressed again");

  // A real file through the picker.
  requestsBeforeParse = requests.length;
  await page.setInputFiles("input[type=file]", sample);
  await page.waitForSelector("text=VABD000163", { timeout: 180000 });
  const pickedSummary = await page.textContent(".facts");
  check(/96/.test(pickedSummary), "the picked file reports 96 readings");
  check(/2004-02-01 00:00/.test(pickedSummary), "the picked file shows its first interval start");

  const pickedRequests = requests.slice(requestsBeforeParse);
  check(pickedRequests.length === 0, `the picked file is parsed without network requests (${pickedRequests.join(", ") || "none"})`);

  const channelRows = await page.locator("table.channels tbody tr").count();
  check(channelRows === 2, `the channel table lists 2 channels (got ${channelRows})`);

  // Drag and drop goes through the other entry point (JS -> .NET bytes).
  const base64 = readFileSync(sample).toString("base64");
  await page.evaluate(async (payload) => {
    const bytes = Uint8Array.from(atob(payload), (character) => character.charCodeAt(0));
    const file = new File([bytes], "dropped-sample.csv", { type: "text/csv" });
    const transfer = new DataTransfer();
    transfer.items.add(file);
    document
      .getElementById("drop-zone")
      .dispatchEvent(new DragEvent("drop", { bubbles: true, cancelable: true, dataTransfer: transfer }));
  }, base64);

  await page.waitForSelector("text=dropped-sample.csv", { timeout: 180000 });
  check(true, "a dropped file is parsed");

  // Empty file and a file that is not meter data.
  await page.setInputFiles("input[type=file]", { name: "empty.csv", mimeType: "text/csv", buffer: Buffer.alloc(0) });
  await page.waitForSelector("text=No meter readings found", { timeout: 180000 });
  check(/NMI data rows/i.test(await page.textContent(".panel.empty")), "an empty file explains what to check next");

  await page.setInputFiles("input[type=file]", {
    name: "notes.txt",
    mimeType: "text/plain",
    buffer: Buffer.from("this is not meter data\njust some text\n")
  });
  await page.waitForSelector(".panel.error", { timeout: 180000 });
  const errorText = await page.textContent(".panel.error");
  check(/does not look like a NEM12 or NEM13 file/i.test(errorText), "a non-NEM file gets a friendly error");
  check(/Technical details/i.test(errorText), "the technical detail is available but collapsed");
  check(/Record indicator/i.test(errorText), "the technical detail is the parser message");

  // Mobile: no sideways scrolling.
  await page.setViewportSize({ width: 390, height: 844 });
  await loadSample(page);
  await page.locator("details.preview summary").click();
  await page.waitForTimeout(300);
  const overflow = await page.evaluate(() => ({
    scroll: document.documentElement.scrollWidth,
    inner: window.innerWidth
  }));
  check(overflow.scroll <= overflow.inner + 1, `the page does not scroll sideways at 390px (${overflow.scroll} <= ${overflow.inner})`);

  if (process.env.SMOKE_BIG_FILE === "1") {
    await page.setViewportSize({ width: 1100, height: 1000 });
    console.log("Checking the large file warning (this one is slow)");
    const started = Date.now();
    await page.setInputFiles("input[type=file]", {
      name: "large.csv",
      mimeType: "text/csv",
      buffer: Buffer.from(buildLargeFile(10 * 1024 * 1024 + 400 * 1024))
    });
    await page.waitForSelector(".panel.warning", { timeout: 300000 });
    const warning = await page.textContent(".panel.warning");
    check(/\d+(\.\d)? MB/.test(warning), `the large file warning shows the size (${warning.trim().replace(/\s+/g, " ")})`);
    check(/50 MB/.test(warning), "the large file warning mentions the hard limit");
    console.log(`  (large file check took ${((Date.now() - started) / 1000).toFixed(1)}s)`);
  }

  check(errors.length === 0, `no page errors (${errors.join(" | ") || "none"})`);

  await page.screenshot({ path: fileURLToPath(new URL("../../artifacts/web-smoke.png", import.meta.url)) });
} finally {
  await browser.close();

  if (server) {
    await server.close();
  }
}

if (failures.length > 0) {
  console.error(`\n${failures.length} check(s) failed`);
  process.exit(1);
}

console.log("\nall checks passed");
