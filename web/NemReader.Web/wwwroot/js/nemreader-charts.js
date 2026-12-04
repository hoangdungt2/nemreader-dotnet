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

const resize = () => {
  if (chart && element) {
    chart.setSize({ width: Math.max(element.clientWidth, 320), height });
  }
};

const seriesFor = (kind, label) =>
  kind === "bars"
    ? {
        label,
        stroke: "#1d4ed8",
        fill: "#93c5fd",
        width: 1,
        paths: uPlot.paths.bars({ size: [0.7, 40] })
      }
    : { label, stroke: "#2563eb", width: 1.5, points: { show: false } };

export function render(elementId, xs, ys, label, kind) {
  const target = document.getElementById(elementId);

  if (!target || typeof uPlot === "undefined") {
    return;
  }

  destroy();
  element = target;

  const scales =
    kind === "bars"
      ? // Daily totals read better from zero.
        { x: { time: true }, y: { range: (u, min, max) => [Math.min(0, min), max * 1.05] } }
      : { x: { time: true } };

  chart = new uPlot(
    {
      width: Math.max(target.clientWidth, 320),
      height,
      padding: [8, 12, 0, 0],
      tzDate: marketDate,
      scales,
      series: [{}, seriesFor(kind, label)],
      axes: [
        {
          label: "NEM time",
          labelSize: 24,
          labelFont: "12px system-ui, sans-serif",
          stroke: "#475569",
          grid: { stroke: "#e2e8f0" },
          ticks: { stroke: "#cbd5e1" }
        },
        {
          stroke: "#475569",
          grid: { stroke: "#e2e8f0" },
          ticks: { stroke: "#cbd5e1" },
          size: 70
        }
      ]
    },
    [xs, ys],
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
