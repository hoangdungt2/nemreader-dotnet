// Renders NemReader.Web/wwwroot/og-image.png, the 1200x630 share card.
//
//   cd web/tests && node og-image.mjs
//
// The card is drawn as HTML in headless Chromium so it uses the same font
// stack, page colour and blue accent as the site, and the same "N" tile as
// favicon.svg. It has to stay under about 300 KB, which flat colours on a
// 1200x630 canvas comfortably do.
import { statSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";

const output = fileURLToPath(new URL("../NemReader.Web/wwwroot/og-image.png", import.meta.url));

const html = `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<style>
  * { box-sizing: border-box; }

  html, body {
    margin: 0;
    padding: 0;
    width: 1200px;
    height: 630px;
  }

  body {
    display: flex;
    align-items: center;
    gap: 44px;
    padding: 0 72px;
    background: #f8fafc;
    color: #0f172a;
    font-family: system-ui, -apple-system, "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif;
    -webkit-font-smoothing: antialiased;
  }

  .left { width: 566px; }

  .tile {
    width: 88px;
    height: 88px;
    border-radius: 20px;
    background: #1d4ed8;
  }

  h1 {
    margin: 26px 0 0;
    font-size: 64px;
    line-height: 1;
    letter-spacing: -0.03em;
  }

  .tagline {
    margin: 16px 0 0;
    font-size: 29px;
    line-height: 1.3;
    color: #334155;
  }

  .promise {
    margin: 24px 0 0;
    padding: 10px 14px;
    border-left: 4px solid #1d4ed8;
    background: #eff6ff;
    font-size: 22px;
    line-height: 1.35;
  }

  .byline {
    margin: 26px 0 0;
    font-size: 20px;
    color: #55657a;
  }

  .byline strong { color: #0f172a; font-weight: 600; }

  .card {
    width: 446px;
    padding: 24px 24px 20px;
    border: 1px solid #d7dee8;
    border-radius: 16px;
    background: #ffffff;
  }

  .card-head {
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    margin-bottom: 10px;
    font-size: 16px;
    color: #55657a;
  }

  .card-head b { color: #0f172a; font-weight: 600; }

  svg text {
    font-family: inherit;
    font-size: 13px;
    fill: #64748b;
  }
</style>
</head>
<body>
  <div class="left">
    <svg class="tile" viewBox="0 0 64 64" width="88" height="88" aria-hidden="true">
      <rect width="64" height="64" rx="14" ry="14" fill="#1d4ed8" />
      <path d="M18 46V18l28 28V18" fill="none" stroke="#ffffff" stroke-width="8" stroke-linecap="square" stroke-linejoin="miter" />
    </svg>

    <h1>NemReader</h1>
    <p class="tagline">View NEM12 / NEM13 meter data<br />in your browser</p>
    <p class="promise">Your file never leaves your browser</p>
    <p class="byline">by <strong>Jose Vu</strong> &middot; nemreader.josevu.com</p>
  </div>

  <div class="card">
    <div class="card-head">
      <span><b>B1</b> solar export</span>
      <span>48 intervals</span>
    </div>
    <svg id="chart" viewBox="0 0 398 268" width="398" height="268" aria-hidden="true">
      <g id="grid" stroke="#e8eef6" stroke-width="1"></g>
      <g id="labels"></g>
      <path id="axis" fill="none" stroke="#cbd5e1" stroke-width="1" />
      <path id="area" fill="#dbeafe" fill-opacity="0.75" d="" />
      <path id="line" fill="none" stroke="#1d4ed8" stroke-width="3" stroke-linejoin="round" stroke-linecap="round" d="" />
      <circle id="last" r="6" fill="#1d4ed8" stroke="#ffffff" stroke-width="3" />
    </svg>
  </div>

<script>
  // Half-hourly export from a sunny day with a cloudy patch around midday. Not
  // real readings, just a shape that looks like one.
  const values = Array.from({ length: 48 }, (_, index) => {
    const hour = index / 2;
    if (hour < 6 || hour > 18) return 0;
    const bell = Math.sin(((hour - 6) / 12) * Math.PI);
    const cloud = hour > 11 && hour < 13.5 ? 0.45 : 1;
    return Math.max(0, bell * 2.6 * cloud);
  });

  // Not named top/left/right: those clash with globals when the browser reparses
  // a written document.
  const plotLeft = 34;
  const plotRight = 392;
  const plotTop = 12;
  const plotBottom = 236;
  const scaleMax = 3;

  const x = (index) => plotLeft + (index / (values.length - 1)) * (plotRight - plotLeft);
  const y = (value) => plotBottom - (value / scaleMax) * (plotBottom - plotTop);

  const points = values.map((value, index) => [x(index), y(value)]);
  const line = points.map(([px, py], index) => \`\${index === 0 ? "M" : "L"}\${px.toFixed(1)} \${py.toFixed(1)}\`).join(" ");
  const area = \`\${line} L\${plotRight} \${plotBottom} L\${plotLeft} \${plotBottom} Z\`;

  document.getElementById("line").setAttribute("d", line);
  document.getElementById("area").setAttribute("d", area);
  document.getElementById("axis").setAttribute("d", \`M\${plotLeft} \${plotBottom} H\${plotRight}\`);

  const [lastX, lastY] = points[points.length - 1];
  const dot = document.getElementById("last");
  dot.setAttribute("cx", lastX.toFixed(1));
  dot.setAttribute("cy", lastY.toFixed(1));

  const svgNamespace = "http://www.w3.org/2000/svg";
  const grid = document.getElementById("grid");
  const labels = document.getElementById("labels");

  for (let value = 0; value <= scaleMax; value += 1) {
    const gy = y(value);

    const rule = document.createElementNS(svgNamespace, "line");
    rule.setAttribute("x1", plotLeft);
    rule.setAttribute("x2", plotRight);
    rule.setAttribute("y1", gy.toFixed(1));
    rule.setAttribute("y2", gy.toFixed(1));
    grid.appendChild(rule);

    const tick = document.createElementNS(svgNamespace, "text");
    tick.setAttribute("x", plotLeft - 8);
    tick.setAttribute("y", (gy + 4).toFixed(1));
    tick.setAttribute("text-anchor", "end");
    tick.textContent = String(value);
    labels.appendChild(tick);
  }

  for (const [hour, text, anchor] of [
    [0, "0:00", "start"],
    [6, "6:00", "middle"],
    [12, "12:00", "middle"],
    [18, "18:00", "middle"],
    [24, "24:00", "end"]
  ]) {
    const tick = document.createElementNS(svgNamespace, "text");
    tick.setAttribute("x", (plotLeft + (hour / 24) * (plotRight - plotLeft)).toFixed(1));
    tick.setAttribute("y", plotBottom + 22);
    tick.setAttribute("text-anchor", anchor);
    tick.textContent = text;
    labels.appendChild(tick);
  }
</script>
</body>
</html>`;

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1200, height: 630 }, deviceScaleFactor: 1 });
await page.setContent(html, { waitUntil: "load" });
await page.screenshot({ path: output, type: "png" });
await browser.close();

console.log(`${output} (${(statSync(output).size / 1024).toFixed(1)} KB)`);
