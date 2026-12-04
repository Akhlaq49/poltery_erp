// Drives the original app (4534) and the rewrite UI (4173) in headless Chrome: logs in, visits pages,
// collects console errors and saves screenshots for side-by-side comparison.
// Usage: node ui.mjs <outDir> [paths...]
import puppeteer from "puppeteer-core";
import fs from "fs";
import path from "path";

const outDir = process.argv[2];
const paths = process.argv.slice(3);
fs.mkdirSync(outDir, { recursive: true });
const targets = { orig: "http://localhost:4534", next: "http://localhost:4173" };
const browser = await puppeteer.launch({
  executablePath: "C:/Program Files/Google/Chrome/Application/chrome.exe",
  headless: true,
  args: ["--no-sandbox", "--window-size=1440,900"]
});
for (const [name, base] of Object.entries(targets)) {
  const context = await browser.createBrowserContext();
  const page = await context.newPage();
  await page.setViewport({ width: 1440, height: 900 });
  const errors = [];
  page.on("console", m => { if (m.type() === "error") errors.push(m.text()); });
  page.on("pageerror", e => errors.push("PAGEERROR " + e.message));
  await page.goto(base + "/login", { waitUntil: "networkidle2" });
  await page.screenshot({ path: path.join(outDir, `${name}-login.png`) });
  await page.type("input[type=email], input[name=email], #email", "pakistanpoultrytraderslodhran@gmail.com");
  await page.type("input[type=password]", "Test@12345");
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle2" }).catch(() => null), page.keyboard.press("Enter")]);
  await new Promise(r => setTimeout(r, 1500));
  console.log(name, "after login:", page.url());
  for (const p of paths) {
    errors.length = 0;
    await page.goto(base + p, { waitUntil: "networkidle2" }).catch(e => errors.push("NAV " + e.message));
    await new Promise(r => setTimeout(r, 1200));
    const file = `${name}-${p.replace(/[^a-z0-9]+/gi, "_")}.png`;
    await page.screenshot({ path: path.join(outDir, file), fullPage: false });
    const text = await page.evaluate(() => document.body.innerText.slice(0, 120).replace(/\s+/g, " "));
    console.log(`${name} ${p} -> ${page.url().replace(base, "")} | ${document_title(await page.title())} | ${text}`);
    if (errors.length) console.log("   errors:", errors.slice(0, 5).map(e => e.slice(0, 200)).join("\n           "));
  }
  await context.close();
}
await browser.close();
function document_title(t) { return t; }
