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
  check(true, "the app boots and renders the drop zone");

  const privacy = await page.textContent(".privacy");
  check(/never upload/i.test(privacy), "the page says the data is never uploaded");
  check(!/secure/i.test(privacy), "the privacy note does not claim the data is secure");

  // Sample data, generated in the browser.
  let requestsBeforeParse = requests.length;
  await page.click("button:has-text('Try a sample')");
  await page.waitForSelector("text=SAMPLE0001", { timeout: 180000 });
  await page.waitForSelector("#chart canvas", { timeout: 180000 });

  const summary = await page.textContent(".panel");
  check(/NEM12/.test(summary), "the sample parses as NEM12");
  check(/1,440/.test(summary), "the sample reports 1,440 readings");
  check(/2024-03-01/.test(summary), "the first reading is shown in market time");
  check(/30 min/.test(summary), "the interval length is shown");

  let requestsAfterParse = requests.slice(requestsBeforeParse);
  check(requestsAfterParse.length === 0, `the sample is parsed without network requests (${requestsAfterParse.join(", ") || "none"})`);

  const previewRows = await page.locator("table.readings tbody tr").count();
  check(previewRows === 200, `the preview table shows the first 200 rows (got ${previewRows})`);
  const previewHead = await page
    .locator("section.panel", { hasText: "Readings preview" })
    .locator(".panel-head")
    .textContent();
  check(/first 200 of 1,440/i.test(previewHead), "the preview says it is truncated");

  const headers = await page.locator("table.readings thead th").allTextContents();
  check(headers[0].includes("NEM time"), "the preview labels times as NEM time");

  const chartNote = await page.textContent(".chart-note");
  check(/NEM market time/.test(chartNote), "the chart notes that times are NEM market time");

  // Intervals CSV.
  const [intervalsDownload] = await Promise.all([
    page.waitForEvent("download"),
    page.click("button:has-text('Download CSV')")
  ]);
  const intervalsCsv = readFileSync(await intervalsDownload.path(), "utf8");
  check(intervalsDownload.suggestedFilename() === "SAMPLE0001_E1_intervals.csv", `the intervals CSV is named for the channel (${intervalsDownload.suggestedFilename()})`);
  check(intervalsCsv.startsWith("nmi,channel,start_nem_time,end_nem_time,value,uom,quality"), "the intervals CSV has a header row");
  check(intervalsCsv.trimEnd().split("\n").length === 1441, `the intervals CSV has 1,440 rows (got ${intervalsCsv.trimEnd().split("\n").length - 1})`);

  // Daily totals.
  await page.click("button:has-text('Daily totals')");
  await page.waitForTimeout(500);
  check((await page.getAttribute("button:has-text('Daily totals')", "aria-pressed")) === "true", "the daily totals toggle is pressed");
  const dailyNote = await page.textContent(".chart-note");
  check(/30 days/.test(dailyNote), `the daily view reports 30 days (${dailyNote.trim()})`);

  const [dailyDownload] = await Promise.all([
    page.waitForEvent("download"),
    page.click("button:has-text('Download CSV')")
  ]);
  const dailyCsv = readFileSync(await dailyDownload.path(), "utf8");
  check(dailyDownload.suggestedFilename() === "SAMPLE0001_E1_daily_totals.csv", "the daily CSV is named for the view");
  check(dailyCsv.startsWith("nmi,channel,day,total,uom,quality,readings"), "the daily CSV has a header row");
  check(dailyCsv.trimEnd().split("\n").length === 31, "the daily CSV has 30 rows");

  await page.click("button:has-text('Intervals')");
  await page.waitForTimeout(500);
  check((await page.getAttribute("button:has-text('Intervals')", "aria-pressed")) === "true", "the intervals toggle is pressed again");

  // A real file through the picker.
  requestsBeforeParse = requests.length;
  await page.setInputFiles("input[type=file]", sample);
  await page.waitForSelector("text=VABD000163", { timeout: 180000 });
  const pickedSummary = await page.textContent(".panel");
  check(/96/.test(pickedSummary), "the picked file reports 96 readings");
  check(/2004-02-01/.test(pickedSummary), "the picked file shows its first reading");

  requestsAfterParse = requests.slice(requestsBeforeParse);
  check(requestsAfterParse.length === 0, `the picked file is parsed without network requests (${requestsAfterParse.join(", ") || "none"})`);

  const channelRows = await page.locator("table.channels tbody tr").count();
  check(channelRows === 2, `the channel table lists 2 channels (got ${channelRows})`);

  const canvas = await page.locator("#chart canvas").first().boundingBox();
  check(canvas !== null && canvas.width > 100, "uPlot rendered a chart canvas");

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

  if (process.env.SMOKE_BIG_FILE === "1") {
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
