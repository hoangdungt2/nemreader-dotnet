// Loads the app in headless Chromium, exercises the main paths, and checks that
// parsing stays inside the browser.
//
//   node smoke.mjs                                  # serves ../../artifacts/web/wwwroot
//   node smoke.mjs <publishDir> [sampleFile]        # serves another build
//   node smoke.mjs --url https://example.com        # runs against a live site
//   node smoke.mjs https://example.com              # the same, with a bare URL
//
// Set SMOKE_BIG_FILE=1 to also check the large file warning. It builds a file
// just over 10 MB and parses it, which is slow on purpose.
//
// Cloudflare Web Analytics is the one third party the published page allows. Its
// beacon script and its /cdn-cgi/rum request are ignored wherever requests are
// counted, so a live run and a local run measure the same thing: parsing a file
// still has to make no requests of its own.
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";
import { startServer } from "./serve.mjs";

const arguments_ = process.argv.slice(2);
let url = null;
let publishDir = null;
let sample = null;

for (let index = 0; index < arguments_.length; index++) {
  const value = arguments_[index];

  if (value === "--url") {
    url = arguments_[++index];
  } else if (/^https?:\/\//i.test(value)) {
    url = value;
  } else if (!publishDir) {
    publishDir = value;
  } else if (!sample) {
    sample = value;
  }
}

publishDir ??= fileURLToPath(new URL("../../artifacts/web/wwwroot/", import.meta.url));
sample ??= fileURLToPath(
  new URL("../../tests/NemReader.Tests/examples/unzipped/Example_NEM12_actual_interval.csv", import.meta.url)
);

const themeKey = "nemreader-theme";
const privacyText =
  "Your meter file is never uploaded. We use cookie-free Cloudflare Web Analytics to count page visits; it never sees your file. The only thing saved in your browser is your theme choice.";

// The beacon script and the endpoint it posts to. Nothing else may appear from
// another origin, and nothing at all may be requested while a file is parsed.
const beaconHosts = new Set(["static.cloudflareinsights.com", "cloudflareinsights.com"]);

function isBeaconRequest(requestUrl) {
  try {
    const { hostname, pathname } = new URL(requestUrl);

    if (hostname === "static.cloudflareinsights.com") {
      return true;
    }

    return hostname === "cloudflareinsights.com" && pathname.startsWith("/cdn-cgi/rum");
  } catch {
    return false;
  }
}

function withoutBeacons(requestUrls) {
  return requestUrls.filter((requestUrl) => !isBeaconRequest(requestUrl));
}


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

// WCAG relative luminance, so the theme tokens can be held to 4.5:1 for text and
// 3:1 for graphical objects.
function toRgb(hex) {
  const value = (hex ?? "").trim().replace("#", "");
  if (!/^[0-9a-f]{6}$/i.test(value)) {
    return null;
  }

  return [0, 2, 4].map((offset) => parseInt(value.slice(offset, offset + 2), 16));
}

function luminance(rgb) {
  const [red, green, blue] = rgb.map((value) => {
    const channel = value / 255;
    return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
  });

  return 0.2126 * red + 0.7152 * green + 0.0722 * blue;
}

function contrast(first, second) {
  const a = toRgb(first);
  const b = toRgb(second);

  if (!a || !b) {
    return 0;
  }

  const [lighter, darker] = [luminance(a), luminance(b)].sort((left, right) => right - left);
  return (lighter + 0.05) / (darker + 0.05);
}

async function loadSample(page) {
  await page.click("button:has-text('Try a sample')");
  await page.waitForSelector("text=SAMPLE0001", { timeout: 180000 });
  await page.waitForSelector("#chart canvas", { timeout: 180000 });
}

async function waitForModules(page) {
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
}

const canvasSelector = "#chart canvas";

async function canvasImage(page) {
  return page.evaluate((selector) => {
    const canvas = document.querySelector(selector);
    return canvas ? canvas.toDataURL() : "";
  }, canvasSelector);
}

// The colours actually painted on the chart canvas, most common first.
async function canvasColours(page) {
  return page.evaluate((selector) => {
    const canvas = document.querySelector(selector);

    if (!canvas) {
      return [];
    }

    const context = canvas.getContext("2d");
    const { data } = context.getImageData(0, 0, canvas.width, canvas.height);
    const counts = new Map();

    for (let index = 0; index < data.length; index += 4) {
      if (data[index + 3] === 0) {
        continue;
      }

      const hex = ((data[index] << 16) | (data[index + 1] << 8) | data[index + 2])
        .toString(16)
        .padStart(6, "0");
      counts.set(hex, (counts.get(hex) ?? 0) + 1);
    }

    return [...counts.entries()]
      .sort((left, right) => right[1] - left[1])
      .slice(0, 60)
      .map(([hex]) => `#${hex}`);
  }, canvasSelector);
}

// The cursor guide and the drag selection are DOM elements styled by CSS.
async function chartChrome(page) {
  return page.evaluate(() => {
    const cursor = document.querySelector("#chart .u-cursor-x");
    const select = document.querySelector("#chart .u-select");

    return {
      cursor: cursor ? getComputedStyle(cursor).borderRightColor : "",
      select: select ? getComputedStyle(select).backgroundColor : ""
    };
  });
}

async function themeTokens(page, label) {
  const tokens = await page.evaluate(() => {
    const style = getComputedStyle(document.documentElement);
    const names = [
      "--ink",
      "--muted",
      "--panel",
      "--page",
      "--accent",
      "--chart-line",
      "--chart-axis",
      "--chart-warn",
      "--chart-gap"
    ];

    return Object.fromEntries(names.map((name) => [name, style.getPropertyValue(name).trim()]));
  });

  const text = (name) => contrast(tokens[name], tokens[name === "--ink" ? "--panel" : "--page"]);

  check(text("--ink") >= 4.5, `${label}: body text is at least 4.5:1 (${text("--ink").toFixed(2)})`);
  check(text("--muted") >= 4.5, `${label}: muted text is at least 4.5:1 (${text("--muted").toFixed(2)})`);
  check(text("--accent") >= 4.5, `${label}: links are at least 4.5:1 (${text("--accent").toFixed(2)})`);
  check(
    contrast(tokens["--chart-axis"], tokens["--panel"]) >= 4.5,
    `${label}: chart axis labels are at least 4.5:1 (${contrast(tokens["--chart-axis"], tokens["--panel"]).toFixed(2)})`
  );
  check(
    contrast(tokens["--chart-line"], tokens["--panel"]) >= 3,
    `${label}: the chart line is clearly visible (${contrast(tokens["--chart-line"], tokens["--panel"]).toFixed(2)})`
  );
  check(
    contrast(tokens["--chart-warn"], tokens["--panel"]) >= 3,
    `${label}: the incomplete day colour is clearly visible (${contrast(tokens["--chart-warn"], tokens["--panel"]).toFixed(2)})`
  );
  check(
    contrast(tokens["--chart-gap"], tokens["--panel"]) >= 3,
    `${label}: the gap marker is clearly visible (${contrast(tokens["--chart-gap"], tokens["--panel"]).toFixed(2)})`
  );
}

const server = url ? null : await startServer(publishDir);
const baseUrl = url ? new URL(url).toString() : server.url;
const browser = await chromium.launch();
const context = await browser.newContext({ viewport: { width: 1100, height: 1000 }, colorScheme: "light" });
const page = await context.newPage();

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
  await waitForModules(page);

  check(true, "the app boots and renders the drop zone");

  // The only third party the page may talk to is Cloudflare Web Analytics, and
  // only from the beacon host. Everything else has to come from the page itself.
  const pageOrigin = new URL(baseUrl).origin;
  const thirdPartyRequests = requests.filter((requestUrl) => {
    try {
      return new URL(requestUrl).origin !== pageOrigin;
    } catch {
      return false;
    }
  });
  const otherThirdParty = withoutBeacons(thirdPartyRequests);
  check(
    otherThirdParty.length === 0,
    `loading the page fetches nothing from other places apart from the analytics beacon (${otherThirdParty.join(", ") || "none"})`
  );
  console.log(`  (analytics beacon requests so far: ${thirdPartyRequests.length - otherThirdParty.length})`);

  const privacy = (await page.textContent(".privacy")).replace(/\s+/g, " ").trim();
  check(privacy === privacyText, `the privacy note is honest about the theme choice (${privacy})`);
  check(!/nothing is saved|no data is stored|secure/i.test(privacy), "the privacy note makes no extra claims");

  // Branding and metadata.
  check((await page.title()).includes("Jose Vu"), `the title credits Jose Vu (${await page.title()})`);
  check(/NEM12/.test(await page.getAttribute('meta[name="description"]', "content")), "the description mentions NEM12");
  check((await page.getAttribute('meta[name="author"]', "content")) === "Jose Vu", "the author meta names Jose Vu");
  check(/NemReader/.test(await page.getAttribute('meta[property="og:title"]', "content")), "og:title names NemReader");
  check((await page.getAttribute('meta[property="og:description"]', "content")).length > 40, "og:description is set");
  check((await page.getAttribute('meta[property="og:url"]', "content")) === "https://nemreader.josevu.com/", "og:url is the canonical site");
  check((await page.getAttribute('meta[property="og:type"]', "content")) === "website", "og:type is website");
  check(/NemReader/.test(await page.getAttribute('meta[property="og:site_name"]', "content")), "og:site_name is set");
  check((await page.getAttribute('meta[name="twitter:card"]', "content")) === "summary_large_image", "twitter:card is a large image card");
  check(
    (await page.getAttribute('meta[property="og:image"]', "content")) === "https://nemreader.josevu.com/og-image.png",
    "og:image is an absolute URL on the canonical host"
  );
  check((await page.getAttribute('meta[property="og:image:width"]', "content")) === "1200", "og:image:width is 1200");
  check((await page.getAttribute('meta[property="og:image:height"]', "content")) === "630", "og:image:height is 630");
  check((await page.getAttribute('meta[property="og:image:alt"]', "content"))?.length > 20, "og:image has alt text");
  check(
    (await page.getAttribute('meta[name="twitter:image"]', "content")) === "https://nemreader.josevu.com/og-image.png",
    "twitter:image is set"
  );
  check(
    (await page.getAttribute('link[rel="canonical"]', "href")) === "https://nemreader.josevu.com/",
    "the canonical link points at the site root"
  );

  const structured = await page.evaluate(() => {
    const node = document.querySelector('script[type="application/ld+json"]');
    return node ? JSON.parse(node.textContent) : null;
  });
  check(structured?.["@type"] === "WebApplication", "the structured data describes a web application");
  check(structured?.author?.name === "Jose Vu", "the structured data names Jose Vu as the author");
  check(structured?.url === "https://nemreader.josevu.com/", "the structured data carries the site URL");
  check(structured?.offers?.price === "0", "the structured data says the app is free");

  // Static files that must not fall through to the app shell.
  const robots = await page.request.get(new URL("robots.txt", baseUrl).toString());
  check(robots.status() === 200, `robots.txt is served (${robots.status()})`);
  check((robots.headers()["content-type"] ?? "").startsWith("text/plain"), `robots.txt has a text content type (${robots.headers()["content-type"]})`);
  const robotsBody = await robots.text();
  check(/^User-agent: \*$/m.test(robotsBody), "robots.txt allows every agent");
  check(robotsBody.includes("Sitemap: https://nemreader.josevu.com/sitemap.xml"), "robots.txt points at the sitemap");

  const sitemap = await page.request.get(new URL("sitemap.xml", baseUrl).toString());
  check(sitemap.status() === 200, `sitemap.xml is served (${sitemap.status()})`);
  check(
    /xml/.test(sitemap.headers()["content-type"] ?? ""),
    `sitemap.xml has an XML content type (${sitemap.headers()["content-type"]})`
  );
  const sitemapBody = await sitemap.text();
  check(sitemapBody.includes("<loc>https://nemreader.josevu.com/</loc>"), "the sitemap lists the app");
  check(sitemapBody.includes("<loc>https://nemreader.josevu.com/guide/nem12/</loc>"), "the sitemap lists the guide");

  const ogImage = await page.request.get(new URL("og-image.png", baseUrl).toString());
  check(ogImage.status() === 200, `og-image.png is served (${ogImage.status()})`);
  check(
    (await ogImage.body()).length < 300 * 1024,
    `og-image.png is under 300 KB (${Math.round((await ogImage.body()).length / 1024)} KB)`
  );

  const guide = await page.request.get(new URL("guide/nem12/", baseUrl).toString());
  check(guide.status() === 200, `the guide page is served (${guide.status()})`);
  check((guide.headers()["content-type"] ?? "").startsWith("text/html"), "the guide page is HTML");
  const guideBody = await guide.text();
  check(!/Loading NemReader/.test(guideBody), "the guide page is not the app shell");
  check(/<h1[^>]*>How to get your NEM12 meter data file</.test(guideBody), "the guide has its own h1 in raw HTML");
  check(/Last checked 6 December 2026/.test(guideBody), "the guide shows when it was last checked");
  check(/general information, not advice/i.test(guideBody), "the guide carries its disclaimer");

  // The wording checks read the text with its line breaks folded away.
  const guideText = guideBody.replace(/\s+/g, " ");

  check(/It is on your bill and has 10 or 11 characters/.test(guideText), "the guide describes the NMI as 10 or 11 characters");
  check(
    /must use reasonable endeavours, which is not a guaranteed date/.test(guideText),
    "the guide says the delivery time is not a guaranteed date"
  );
  check(
    /single NMI within 10 business days/.test(guideText) && !/10 to 20 business days/.test(guideText),
    "Ausgrid's timing matches Ausgrid's page"
  );
  check(
    /ask only when you need to/.test(guideText) && !/Ausgrid and Energex/.test(guideText),
    "the charge warning is Ausgrid's, with no promise that requests are free"
  );
  check(
    /Some older meters only record running totals/.test(guideText),
    "the guide explains meters that only record running totals"
  );
  check(
    /you may need to adjust for daylight saving if your tariff is time-of-use/.test(guideText),
    "the guide notes the AEST daylight saving adjustment"
  );
  check(
    /Solar export is not the same as total solar generation/.test(guideText),
    "the guide says solar export is not total generation"
  );
  check(
    /Use the file as it arrived/.test(guideText) && /does not upload it/.test(guideText),
    "the guide says to use the file as it arrived and that it is not uploaded"
  );
  check(!/Upload the file/.test(guideText), "the guide never tells readers to upload their file");
  check(
    /including electricity taken from the grid and solar electricity sent to the grid/.test(guideText),
    "the sample request asks for grid and solar channels"
  );
  check(
    /usually quick/.test(guideText) && !/about a minute/.test(guideText),
    "the SA Power Networks step does not promise a download time"
  );

  const guideSections = [
    ["your-rights", "Your rights (general)"],
    ["victoria", "Victoria"],
    ["nsw-act", "New South Wales and ACT"],
    ["queensland", "Queensland"],
    ["south-australia", "South Australia"],
    ["tasmania", "Tasmania"],
    ["wa-nt", "Western Australia and Northern Territory"],
    ["retailers", "Retailers and other routes"],
    ["after-the-file", "After you have the file"]
  ];

  for (const [anchor, heading] of guideSections) {
    check(new RegExp(`<section class="panel" id="${anchor}"`, "i").test(guideBody), `the guide has the #${anchor} section in raw HTML`);
    check(guideBody.includes(`>${heading}<`), `the guide has the "${heading}" heading in raw HTML`);
    check(guideBody.includes(`href="#${anchor}"`), `the contents links to #${anchor}`);
  }

  const guideLinks = [
    "https://energy-rules.aemc.gov.au/ner/588/461115",
    "https://www.essentialenergy.com.au/partners/meter-data-requests",
    "https://www.ausgrid.com.au/your-energy-use/your-meter-and-supply/access-your-meter-data/meter-data-request-form",
    "https://www.myhomeenergy.com.au/",
    "https://meterdata.ausnetservices.com.au/webui/",
    "https://myenergy.powercor.com.au",
    "https://myenergy.ue.com.au",
    "https://www.jemena.com.au/myportal",
    "https://www.endeavourenergy.com.au/for-your-home/energy-use-and-bills/meter-form",
    "https://www.essentialenergy.com.au/web-forms/retail-customer-single-nmi-request",
    "https://www.evoenergy.com.au/Your-Energy/Electricity-Meters/Request-meter-data",
    "https://www.energex.com.au/contact-us/forms/metering-data-request-form",
    "https://www.ergon.com.au/network/contact-us/forms/metering-data-request-form",
    "https://customer.portal.sapowernetworks.com.au/meterdata/",
    "https://tasrenew.org.au/meterfaq/",
    "https://www.westernpower.com.au/resources-education/faqs/all-metering/meter-reading/",
    "https://github.com/hoangdungt2/nemreader-dotnet/issues",
    "https://nemreader.josevu.com"
  ];

  for (const href of guideLinks) {
    check(guideBody.includes(`href="${href}"`), `the guide links to ${href} in raw HTML`);
  }

  const guideExternalLinks = [...guideBody.matchAll(/<a [^>]*href="https?:[^"]*"[^>]*>/gi)].map((match) => match[0]);
  check(
    guideExternalLinks.length > 10 && guideExternalLinks.every((tag) => /rel="noopener"/.test(tag)),
    `every external link in the guide has rel="noopener" (${guideExternalLinks.length} checked)`
  );
  check(!/target="_blank"/.test(guideBody), "the guide opens links normally, without target=_blank");

  const guideArticle = JSON.parse(
    /<script type="application\/ld\+json">([\s\S]*?)<\/script>/.exec(guideBody)?.[1] ?? "null"
  );
  check(guideArticle?.["@type"] === "Article", "the guide has Article structured data");
  check(guideArticle?.author?.name === "Jose Vu", "the guide structured data names Jose Vu as the author");
  check(
    guideArticle?.datePublished === "2026-12-06" && guideArticle?.dateModified === "2026-12-06",
    "the guide structured data carries its dates"
  );

  const byline = (await page.textContent(".byline")).replace(/\s+/g, " ").trim();
  check(byline === "by Jose Vu", `the header credits Jose Vu (${byline})`);

  const links = await page.evaluate(() =>
    [...document.querySelectorAll("a[href]")].map((anchor) => ({
      href: anchor.href,
      target: anchor.getAttribute("target"),
      rel: anchor.getAttribute("rel")
    }))
  );
  const external = links.filter((link) => link.href.startsWith("http"));
  const expectedLinks = [
    "https://josevu.com/",
    "https://josevu.com/posts/nemreader_dotnet/",
    "https://github.com/hoangdungt2/nemreader-dotnet",
    "https://www.nuget.org/packages/NemReader"
  ];

  for (const href of expectedLinks) {
    check(external.some((link) => link.href === href), `the page links to ${href}`);
  }

  check(external.every((link) => !link.href.includes("?")), "the external links carry no query parameters");
  check(
    external.filter((link) => link.target === "_blank").every((link) => /\bnoopener\b/.test(link.rel ?? "")),
    "links that open a new tab use rel=noopener"
  );

  const footer = (await page.textContent(".footer")).replace(/\s+/g, " ").trim();
  check(/Built with the open-source NemReader \.NET library\./.test(footer), `the footer credits the library (${footer})`);
  check(!/linkedin/i.test(await page.content()), "there is no LinkedIn link anywhere");

  check((await page.getAttribute('link[rel="icon"][type="image/svg+xml"]', "href")) === "favicon.svg", "the SVG favicon is linked");
  check((await page.getAttribute('link[rel="icon"][sizes="32x32"]', "href")) === "favicon-32.png", "the PNG favicon fallback is linked");
  const svgIcon = await page.request.get(new URL("favicon.svg", baseUrl).toString());
  check(svgIcon.status() === 200, `the SVG favicon is served (${svgIcon.status()})`);
  const pngIcon = await page.request.get(new URL("favicon-32.png", baseUrl).toString());
  check(pngIcon.status() === 200, `the PNG favicon is served (${pngIcon.status()})`);

  // Theme switch: System is the default and follows the emulated OS setting.
  check((await page.getAttribute("html", "data-theme")) === "light", "a light OS setting starts in the light theme");
  check((await page.getAttribute("html", "data-theme-preference")) === "system", "System is the default preference");
  check((await page.getAttribute(".theme-switch", "role")) === "group", "the theme switch is a group");
  check((await page.getAttribute(".theme-switch", "aria-label")) === "Colour theme", "the theme group has an accessible name");
  check(
    (await page.getAttribute(".theme-switch", "aria-describedby")) === "theme-note",
    "the theme group is described by its note"
  );
  check(
    (await page.textContent("#theme-note")).trim() === "System follows your device colour setting.",
    "the System note is available to assistive technology"
  );

  const themeButtons = await page.evaluate(() =>
    [...document.querySelectorAll(".theme-switch button")].map((button) => {
      const box = button.getBoundingClientRect();
      return {
        id: button.id,
        label: button.textContent.trim(),
        pressed: button.getAttribute("aria-pressed"),
        width: box.width,
        height: box.height
      };
    })
  );

  check(
    themeButtons.map((button) => button.label).join("|") === "System|Light|Dark",
    "the theme switch offers System, Light and Dark"
  );
  check(
    themeButtons.every((button) => button.height >= 44 && button.width >= 44),
    `every theme button is at least 44px (${themeButtons.map((button) => `${button.height.toFixed(0)}x${button.width.toFixed(0)}`).join(", ")})`
  );
  check(
    themeButtons.filter((button) => button.pressed === "true").length === 1 && themeButtons[0].pressed === "true",
    "only System is pressed by default"
  );

  await page.evaluate(() => document.activeElement?.blur());
  let focused = "";

  for (let index = 0; index < 8 && focused !== "theme-system"; index++) {
    await page.keyboard.press("Tab");
    focused = await page.evaluate(() => document.activeElement?.id ?? "");
  }

  const outline = await page.evaluate(() => {
    const style = getComputedStyle(document.activeElement);
    return { width: parseFloat(style.outlineWidth), style: style.outlineStyle, offset: style.outlineOffset };
  });

  check(focused === "theme-system", "the theme switch is reachable with the keyboard");
  check(
    outline.style !== "none" && outline.width >= 2,
    `the focused theme button has a visible outline (${outline.style} ${outline.width}px, offset ${outline.offset})`
  );

  await page.click("#theme-dark");
  await page.waitForFunction(() => document.documentElement.dataset.theme === "dark");
  check((await page.getAttribute("html", "data-theme")) === "dark", "choosing Dark changes data-theme");
  check((await page.getAttribute("#theme-dark", "aria-pressed")) === "true", "Dark is pressed after choosing it");
  check((await page.getAttribute("#theme-system", "aria-pressed")) === "false", "System is released after choosing Dark");
  check((await page.getAttribute("meta#theme-color", "content")) === "#020617", "the browser chrome colour follows the theme");

  let storage = await page.evaluate(() => Object.fromEntries(Object.entries(localStorage)));
  check(storage[themeKey] === "dark", `the theme choice is saved (${themeKey}=${storage[themeKey]})`);
  check(Object.keys(storage).join("|") === themeKey, `only the theme key is stored (${Object.keys(storage).join(", ")})`);

  await page.reload({ waitUntil: "load" });
  await page.waitForSelector("#drop-zone", { timeout: 180000 });
  await waitForModules(page);
  await page.waitForFunction(() => document.documentElement.dataset.theme === "dark");
  check(true, "the saved theme survives a reload");
  check((await page.getAttribute("#theme-dark", "aria-pressed")) === "true", "the saved choice is still pressed after a reload");

  // The inline script in index.html runs before the app bundle, so there is no
  // flash of the wrong theme.
  const early = await context.newPage({ colorScheme: "light" });
  await early.route("**/_framework/**", (route) => route.abort());
  await early.goto(baseUrl, { waitUntil: "domcontentloaded" });
  const earlyState = await early.evaluate(() => ({
    theme: document.documentElement.dataset.theme,
    preference: document.documentElement.dataset.themePreference,
    blazor: typeof window.Blazor
  }));
  check(
    earlyState.theme === "dark" && earlyState.preference === "dark",
    `the inline head script applies the saved theme before the app boots (${earlyState.theme}/${earlyState.preference})`
  );
  check(earlyState.blazor === "undefined", "the theme does not wait for the Blazor bundle");

  const earlyDocument = await early.evaluate(() => {
    const intro = document.querySelector("#app .static-intro");
    return {
      text: intro ? intro.textContent.replace(/\s+/g, " ").trim() : "",
      height: intro ? Math.round(intro.getBoundingClientRect().height) : 0,
      loading: Boolean(document.querySelector("#app .loading"))
    };
  });
  check(earlyDocument.height > 200, `the static summary is readable before the app boots (${earlyDocument.height}px tall)`);
  check(earlyDocument.loading, "the loading line sits with the static summary");
  check(/NEM12/.test(earlyDocument.text) && /B1/.test(earlyDocument.text), "the static summary explains NEM12 and the B1 channel");
  check(/never uploaded/i.test(earlyDocument.text), "the static summary repeats the privacy promise");
  await early.close();

  // System follows the operating system, in both directions.
  await page.click("#theme-system");
  await page.waitForFunction(() => document.documentElement.dataset.theme === "light");
  check(true, "System keeps a light OS setting light");
  await page.emulateMedia({ colorScheme: "dark" });
  await page.waitForFunction(() => document.documentElement.dataset.theme === "dark");
  check(true, "System follows an OS switch to dark");
  await page.emulateMedia({ colorScheme: "light" });
  await page.waitForFunction(() => document.documentElement.dataset.theme === "light");
  check(true, "System follows an OS switch back to light");
  storage = await page.evaluate(() => Object.fromEntries(Object.entries(localStorage)));
  check(storage[themeKey] === "system", "choosing System is saved as a preference");

  await page.click("#theme-light");
  await page.waitForFunction(() => document.documentElement.dataset.theme === "light");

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
  check(
    withoutBeacons(requestsAfterParse).length === 0,
    `the sample is parsed without network requests (${withoutBeacons(requestsAfterParse).join(", ") || "none"}; ${requestsAfterParse.length - withoutBeacons(requestsAfterParse).length} analytics beacon request(s) ignored)`
  );

  storage = await page.evaluate(() => Object.fromEntries(Object.entries(localStorage)));
  check(Object.keys(storage).join("|") === themeKey, `parsing stores nothing but the theme (${Object.keys(storage).join(", ") || "nothing"})`);
  check(["system", "light", "dark"].includes(storage[themeKey]), "the stored value is a theme name");
  check(!JSON.stringify(storage).includes("SAMPLE"), "no file data is stored");

  const chartAria = await page.getAttribute("#chart", "aria-label");
  check(/Showing 1,440 interval readings/.test(chartAria), "the chart carries a text summary for assistive technology");
  check(/minimum/i.test(chartAria) && /maximum/i.test(chartAria), "the chart summary includes the value range");
  check(/interval starts/i.test(await page.textContent(".chart-note")), "the chart explains that points are interval starts");

  // The chart redraws with the colours of the active theme, including a system
  // scheme change while System is selected.
  await themeTokens(page, "light");
  const lightImage = await canvasImage(page);
  let colours = await canvasColours(page);
  check(colours.includes("#1d4ed8"), `the light chart draws the series line in the light colour (${colours.slice(0, 5).join(", ")})`);
  check(colours.includes("#334155"), "the light chart draws the axes and labels in the light axis colour");
  check(colours.includes("#d5deea"), "the light chart draws the grid in the light grid colour");
  check(colours.includes("#b45309"), "the light chart marks the missing reading with the gap colour");
  check(/marked with a dashed line/i.test(await page.textContent(".chart-note")), "the chart note explains the gap marker");
  const lightLegend = await page.evaluate(() => getComputedStyle(document.querySelector("#chart .u-legend")).color);
  check(lightLegend === "rgb(15, 23, 42)", `the light legend uses the body text colour (${lightLegend})`);
  let chrome = await chartChrome(page);
  check(chrome.cursor === "rgb(71, 85, 105)", `the light cursor follows the theme (${chrome.cursor})`);
  check(chrome.select === "rgba(29, 78, 216, 0.12)", `the light selection follows the theme (${chrome.select})`);

  await page.click("#theme-dark");
  await page.waitForFunction(() => document.documentElement.dataset.theme === "dark");
  await page.waitForTimeout(200);
  await themeTokens(page, "dark");
  const darkImage = await canvasImage(page);
  colours = await canvasColours(page);
  check(colours.includes("#7dd3fc"), "the chart redraws the series line in the dark colour");
  check(colours.includes("#e2e8f0"), "the dark chart draws the axes and labels in the dark axis colour");
  check(colours.includes("#334155"), "the dark chart draws the grid in the dark grid colour");
  check(!colours.includes("#1d4ed8"), "no light palette colour is left on the dark canvas");
  check(lightImage !== darkImage, "the chart canvas is repainted when the theme changes");
  const darkLegend = await page.evaluate(() => getComputedStyle(document.querySelector("#chart .u-legend")).color);
  check(darkLegend === "rgb(226, 232, 240)", `the dark legend uses the body text colour (${darkLegend})`);
  chrome = await chartChrome(page);
  check(chrome.cursor === "rgb(148, 163, 184)", `the dark cursor follows the theme (${chrome.cursor})`);
  check(chrome.select === "rgba(125, 211, 252, 0.18)", `the dark selection follows the theme (${chrome.select})`);

  await page.click("#theme-system");
  await page.emulateMedia({ colorScheme: "dark" });
  await page.waitForFunction(() => document.documentElement.dataset.theme === "dark");
  await page.waitForTimeout(200);
  check((await canvasColours(page)).includes("#7dd3fc"), "the chart follows an OS switch to dark while System is selected");
  await page.emulateMedia({ colorScheme: "light" });
  await page.waitForFunction(() => document.documentElement.dataset.theme === "light");
  await page.waitForTimeout(200);
  check((await canvasColours(page)).includes("#1d4ed8"), "the chart follows an OS switch to light while System is selected");
  await page.click("#theme-light");
  await page.waitForFunction(() => document.documentElement.dataset.theme === "light");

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

  colours = await canvasColours(page);
  check(
    colours.includes("#1d4ed8") && colours.includes("#b45309"),
    `the light daily bars use the light palette (${colours.slice(0, 5).join(", ")})`
  );
  await page.click("#theme-dark");
  await page.waitForFunction(() => document.documentElement.dataset.theme === "dark");
  await page.waitForTimeout(200);
  colours = await canvasColours(page);
  check(
    colours.includes("#60a5fa") && colours.includes("#fbbf24"),
    "the dark daily bars use the dark palette, including the incomplete day"
  );
  await page.click("#theme-light");
  await page.waitForFunction(() => document.documentElement.dataset.theme === "light");
  await page.waitForTimeout(200);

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
  check(
    withoutBeacons(pickedRequests).length === 0,
    `the picked file is parsed without network requests (${withoutBeacons(pickedRequests).join(", ") || "none"}; ${pickedRequests.length - withoutBeacons(pickedRequests).length} analytics beacon request(s) ignored)`
  );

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
