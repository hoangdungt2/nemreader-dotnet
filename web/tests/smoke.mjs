// Loads the published app in headless Chromium, parses a NEM12 file through the
// file picker and through drag and drop, and checks the summary and chart.
//
//   npm install playwright && npx playwright install chromium
//   node smoke.mjs [publishDir] [sampleFile]
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";
import { startServer } from "./serve.mjs";

const publishDir =
  process.argv[2] ??
  fileURLToPath(new URL("../../artifacts/web/wwwroot/", import.meta.url));

const sample =
  process.argv[3] ??
  fileURLToPath(
    new URL(
      "../../tests/NemReader.Tests/examples/unzipped/Example_NEM12_actual_interval.csv",
      import.meta.url
    )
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

const server = await startServer(publishDir);
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1100, height: 900 } });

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
  await page.goto(server.url, { waitUntil: "load" });
  await page.waitForSelector("#drop-zone", { timeout: 120000 });
  check(true, "the app boots and renders the drop zone");

  const requestsBeforeParse = requests.length;
  await page.setInputFiles("input[type=file]", sample);
  await page.waitForSelector("text=Summary", { timeout: 120000 });
  await page.waitForSelector("#chart canvas", { timeout: 120000 });

  const summary = await page.textContent(".panel");
  check(/NEM12/.test(summary), "the header version is shown");
  check(/96/.test(summary), "a reading count is shown");
  check(/2004-02-01/.test(summary), "the first reading is shown in market time");
  check(/2004-02-02/.test(summary), "the last reading is shown in market time");
  check(/30 min/.test(summary), "the interval length is shown");

  const channelRows = await page.locator("table.channels tbody tr").count();
  check(channelRows === 2, `the channel table lists 2 channels (got ${channelRows})`);

  const canvas = await page.locator("#chart canvas").first().boundingBox();
  check(canvas !== null && canvas.width > 100, "uPlot rendered a chart canvas");

  const requestsAfterParse = requests.slice(requestsBeforeParse);
  check(
    requestsAfterParse.length === 0,
    `the file is parsed without any network request (${requestsAfterParse.join(", ") || "none"})`
  );

  // Drag and drop goes through a different entry point (JS -> .NET bytes).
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

  await page.waitForSelector("text=dropped-sample.csv", { timeout: 120000 });
  check(true, "a dropped file is parsed");

  check(errors.length === 0, `no page errors (${errors.join(" | ") || "none"})`);

  await page.screenshot({ path: fileURLToPath(new URL("../../artifacts/web-smoke.png", import.meta.url)) });
} finally {
  await browser.close();
  await server.close();
}

if (failures.length > 0) {
  console.error(`\n${failures.length} check(s) failed`);
  process.exit(1);
}

console.log("\nall checks passed");
