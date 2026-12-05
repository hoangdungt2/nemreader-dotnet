// Captures docs/screenshot.png: the app in the light theme with the built in
// sample file loaded.
//
//   cd web/tests && node screenshot.mjs                      # from ../../artifacts/web/wwwroot
//   cd web/tests && node screenshot.mjs <publishDir> [out.png]
//
// Publish first (see web/README.md). The image has to stay under about 300 KB.
import { mkdirSync, statSync } from "node:fs";
import { dirname } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";
import { startServer } from "./serve.mjs";

const arguments_ = process.argv.slice(2);
const publishDir = arguments_[0] ?? fileURLToPath(new URL("../../artifacts/web/wwwroot/", import.meta.url));
const output = arguments_[1] ?? fileURLToPath(new URL("../../docs/screenshot.png", import.meta.url));

const server = await startServer(publishDir);
const browser = await chromium.launch();

try {
  const page = await browser.newPage({ viewport: { width: 1200, height: 1000 }, colorScheme: "light" });

  await page.goto(server.url, { waitUntil: "load" });
  await page.waitForSelector("#drop-zone", { timeout: 180000 });
  await page.click("button:has-text('Try a sample')");
  await page.waitForSelector("#chart canvas", { timeout: 180000 });
  await page.waitForTimeout(800);

  // Hover the chart so the legend and cursor show a time and a value instead of
  // dashes. The uPlot overlay is the element that listens for the pointer.
  await page.hover("#chart .u-over", { position: { x: 420, y: 160 } });
  await page.waitForTimeout(400);

  mkdirSync(dirname(output), { recursive: true });
  await page.screenshot({ path: output, fullPage: true });
} finally {
  await browser.close();
  await server.close();
}

console.log(`${output} (${(statSync(output).size / 1024).toFixed(1)} KB)`);
