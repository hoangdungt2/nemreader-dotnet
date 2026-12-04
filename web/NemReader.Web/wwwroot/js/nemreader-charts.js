// Minimal uPlot wrapper. One chart at a time is enough for this page.
let chart = null;
let element = null;

// NEM timestamps are market time with no daylight saving, so they are sent as
// seconds since the epoch and drawn at their face value in any timezone.
const marketDate = (seconds) => {
  const offset = new Date(seconds * 1000).getTimezoneOffset() * 60;
  return new Date((seconds + offset) * 1000);
};

const height = 340;

const palettes = {
  light: {
    line: "#1d4ed8",
    bar: "#1d4ed8",
    barFill: "#93c5fd",
    warn: "#b45309",
    warnFill: "#fcd34d",
    axis: "#334155",
    grid: "#e2e8f0",
    ticks: "#cbd5e1"
  },
  dark: {
    line: "#7dd3fc",
    bar: "#60a5fa",
    barFill: "#1e3a8a",
    warn: "#fbbf24",
    warnFill: "#78350f",
    axis: "#e2e8f0",
    grid: "#334155",
    ticks: "#475569"
  }
};

const isDark = () =>
  Boolean(window.matchMedia) && window.matchMedia("(prefers-color-scheme: dark)").matches;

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
    : { label, stroke: colours.line, width: 1.5, points: { show: false } };

export function render(elementId, xs, labels, values, kinds, unit) {
  const target = document.getElementById(elementId);

  if (!target || typeof uPlot === "undefined") {
    return;
  }

  destroy();
  element = target;

  const colours = isDark() ? palettes.dark : palettes.light;
  const axes = (extra) => ({
    label: extra,
    labelSize: extra ? 24 : 0,
    labelFont: "12px system-ui, sans-serif",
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
      axes: [axes("NEM time"), { ...axes(unit || ""), size: 74 }]
    },
    [xs, ...values],
    target
  );

  window.addEventListener("resize", resize);
}

export function width(elementId) {
  const target = document.getElementById(elementId);
  return target ? target.clientWidth : 0;
}

export function destroy() {
  window.removeEventListener("resize", resize);

  if (chart) {
    chart.destroy();
    chart = null;
  }

  element = null;
}
