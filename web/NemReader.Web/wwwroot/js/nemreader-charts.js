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

export function render(elementId, xs, ys, label) {
  const target = document.getElementById(elementId);
  if (!target || typeof uPlot === "undefined") {
    return;
  }

  destroy();
  element = target;

  chart = new uPlot(
    {
      width: Math.max(target.clientWidth, 320),
      height,
      padding: [8, 12, 0, 0],
      tzDate: marketDate,
      scales: { x: { time: true } },
      series: [
        {},
        { label, stroke: "#2563eb", width: 1.5, points: { show: false } }
      ],
      axes: [
        { stroke: "#475569", grid: { stroke: "#e2e8f0" }, ticks: { stroke: "#cbd5e1" } },
        { stroke: "#475569", grid: { stroke: "#e2e8f0" }, ticks: { stroke: "#cbd5e1" }, size: 70 }
      ]
    },
    [xs, ys],
    target
  );

  window.addEventListener("resize", resize);
}

export function destroy() {
  window.removeEventListener("resize", resize);

  if (chart) {
    chart.destroy();
    chart = null;
  }

  element = null;
}
