// Minimal uPlot wrapper. One chart at a time is enough for this page.
let chart = null;
let element = null;
let last = null;

// NEM timestamps are market time with no daylight saving, so they are sent as
// seconds since the epoch and drawn at their face value in any timezone.
const marketDate = (seconds) => {
  const offset = new Date(seconds * 1000).getTimezoneOffset() * 60;
  return new Date((seconds + offset) * 1000);
};

const height = 340;

// The palette lives in app.css, so the page and the canvas cannot drift apart.
// These fallbacks only matter if the stylesheet fails to load.
const paletteVariables = {
  line: "--chart-line",
  bar: "--chart-bar",
  barFill: "--chart-bar-fill",
  warn: "--chart-warn",
  warnFill: "--chart-warn-fill",
  axis: "--chart-axis",
  grid: "--chart-grid",
  ticks: "--chart-ticks",
  cursor: "--chart-cursor",
  gap: "--chart-gap"
};

const fallback = {
  line: "#1d4ed8",
  bar: "#1d4ed8",
  barFill: "#60a5fa",
  warn: "#b45309",
  warnFill: "#f59e0b",
  axis: "#334155",
  grid: "#d5deea",
  ticks: "#94a3b8",
  cursor: "#475569",
  gap: "#b45309"
};

const palette = () => {
  const styles = getComputedStyle(document.documentElement);
  const colours = {};

  for (const [key, variable] of Object.entries(paletteVariables)) {
    colours[key] = styles.getPropertyValue(variable).trim() || fallback[key];
  }

  return colours;
};

// Missing readings arrive as nulls. Mark them with a dashed vertical line so a
// gap is obvious even where the line is flat.
const gapMarkers = (xs, ys, colour) => ({
  hooks: {
    draw: (u) => {
      const ratio = uPlot.pxRatio || window.devicePixelRatio || 1;
      const { ctx, bbox } = u;
      const top = bbox.top;
      const bottom = bbox.top + bbox.height;

      ctx.save();
      ctx.strokeStyle = colour;
      ctx.lineWidth = 2 * ratio;
      ctx.setLineDash([5 * ratio, 4 * ratio]);

      for (let index = 0; index < xs.length; index++) {
        if (ys[index] !== null) {
          continue;
        }

        const x = Math.round(u.valToPos(xs[index], "x", true));

        ctx.beginPath();
        ctx.moveTo(x, top);
        ctx.lineTo(x, bottom);
        ctx.stroke();
      }

      ctx.restore();
    }
  }
});

const resize = () => {
  if (chart && element) {
    chart.setSize({ width: Math.max(element.clientWidth, 240), height });
  }
};

const seriesFor = (kind, label, index, colours) =>
  kind === "bars"
    ? {
        label,
        stroke: index === 0 ? colours.bar : colours.warn,
        fill: index === 0 ? colours.barFill : colours.warnFill,
        width: 1,
        paths: uPlot.paths.bars({ size: [0.7, 40] })
      }
    : { label, stroke: colours.line, width: 2, points: { show: false } };

export function render(elementId, xs, labels, values, kinds, unit) {
  const target = document.getElementById(elementId);

  if (!target || typeof uPlot === "undefined") {
    return;
  }

  destroy();
  element = target;

  const colours = palette();
  const axes = (extra) => ({
    label: extra,
    labelSize: extra ? 24 : 0,
    labelFont: "12px system-ui, sans-serif",
    font: "12px system-ui, sans-serif",
    stroke: colours.axis,
    grid: { stroke: colours.grid },
    ticks: { stroke: colours.ticks }
  });

  // Bars read better from zero; line charts keep their own range.
  const scales = kinds.includes("bars")
    ? { x: { time: true }, y: { range: (u, min, max) => [Math.min(0, min), max * 1.05] } }
    : { x: { time: true } };

  chart = new uPlot(
    {
      // Match the container so the canvas never pushes the page sideways.
      width: Math.max(target.clientWidth, 240),
      height,
      padding: [8, 12, 0, 0],
      tzDate: marketDate,
      scales,
      series: [{}, ...labels.map((label, index) => seriesFor(kinds[index], label, index, colours))],
      axes: [axes("NEM time"), { ...axes(unit || ""), size: 74 }],
      cursor: {
        points: { size: 7, width: 2, stroke: colours.cursor, fill: colours.line }
      },
      plugins: kinds.includes("bars") ? [] : [gapMarkers(xs, values[0] ?? [], colours.gap)]
    },
    [xs, ...values],
    target
  );

  last = [elementId, xs, labels, values, kinds, unit];
  window.addEventListener("resize", resize);
}

export function width(elementId) {
  const target = document.getElementById(elementId);
  return target ? target.clientWidth : 0;
}

export function destroy() {
  window.removeEventListener("resize", resize);
  last = null;

  if (chart) {
    chart.destroy();
    chart = null;
  }

  element = null;
}

// Redraw with the colours of the new theme. Rebuilding is the simplest way to
// restyle canvas axes and the legend together.
if (typeof window !== "undefined") {
  window.addEventListener("nemreader:theme", () => {
    if (last) {
      render(...last);
    }
  });
}
