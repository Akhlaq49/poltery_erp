// Opens the create dialogs on sales/purchases/expenses, switches business mode, logs out — on both apps.
import puppeteer from "puppeteer-core";
const targets = { orig: "http://localhost:4534", next: "http://localhost:4173" };
const browser = await puppeteer.launch({ executablePath: "C:/Program Files/Google/Chrome/Application/chrome.exe", headless: true });
const sleep = ms => new Promise(r => setTimeout(r, ms));
// Radix triggers open on pointerdown, so dispatch a real mouse click at the element centre.
async function clickRe(page, re, sel = "button") {
  const handle = await page.evaluateHandle((src, sel) => {
    const r = new RegExp(src);
    return [...document.querySelectorAll(sel)].find(e => e.offsetParent && r.test(e.textContent.trim())) ?? null;
  }, re.source, sel);
  const el = handle.asElement();
  if (!el) return null;
  const label = await el.evaluate(e => e.textContent.trim());
  await el.click();
  return label;
}
const out = {};
for (const [name, base] of Object.entries(targets)) {
  const ctx = await browser.createBrowserContext();
  const page = await ctx.newPage();
  await page.setViewport({ width: 1440, height: 900 });
  const errors = [];
  page.on("pageerror", e => errors.push(e.message));
  page.on("console", m => { if (m.type() === "error") errors.push(m.text().slice(0, 160)); });
  await page.goto(base + "/login", { waitUntil: "networkidle2" });
  await page.type("input[type=email]", "pakistanpoultrytraderslodhran@gmail.com");
  await page.type("input[type=password]", "Test@12345");
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle2" }).catch(() => null), page.keyboard.press("Enter")]);
  await sleep(1200);
  const log = out[name] = [];
  for (const p of ["/sales?mode=B2B", "/sales?mode=B2C", "/purchases?mode=B2B", "/purchases?mode=OFFAL", "/expenses?mode=B2B", "/vendors", "/ledger", "/settings"]) {
    await page.goto(base + p, { waitUntil: "networkidle2" });
    await sleep(800);
    const clicked = await clickRe(page, /^(New|Add|Record|Create)\b/);
    await sleep(1000);
    const d = await page.evaluate(() => document.querySelector("[role=dialog]")?.innerText.replace(/\s+/g, " ").slice(0, 600) ?? "(no dialog)");
    log.push(`${p} [${clicked}] ${d}`);
    await page.keyboard.press("Escape");
    await sleep(400);
  }
  await page.goto(base + "/dashboard?mode=B2B", { waitUntil: "networkidle2" });
  await sleep(800);
  await clickRe(page, /Brokerage \(B2B\)/);
  await sleep(700);
  const opts = await page.evaluate(() => [...document.querySelectorAll("[role=menuitem],[role=option],[role=menuitemradio]")].map(e => e.textContent.trim()));
  log.push("mode options: " + opts.join(" / "));
  await clickRe(page, /Urban/, "[role=menuitem],[role=option],[role=menuitemradio]");
  await sleep(2500);
  log.push("after mode switch: " + page.url().replace(base, "") + " | " + (await page.evaluate(() => document.body.innerText.match(/\(B2C Mode\)/)?.[0] ?? "-")));
  await clickRe(page, /^MA$/);
  await sleep(700);
  const menu = await page.evaluate(() => [...document.querySelectorAll("[role=menuitem]")].map(e => e.textContent.trim()));
  log.push("user menu: " + menu.join(" / "));
  await clickRe(page, /Log ?out|Sign ?out/i, "[role=menuitem]");
  await sleep(3000);
  log.push("after logout: " + page.url().replace(base, ""));
  await page.goto(base + "/dashboard", { waitUntil: "networkidle2" });
  log.push("dashboard after logout: " + page.url().replace(base, ""));
  log.push("errors: " + (errors.length ? errors.slice(0, 5).join(" || ") : "none"));
  await ctx.close();
}
await browser.close();
for (let i = 0; i < out.orig.length; i++) {
  const same = out.orig[i] === out.next[i];
  console.log(same ? "SAME " : "DIFF ", out.orig[i].slice(0, 260));
  if (!same) console.log("     next:", (out.next[i] ?? "").slice(0, 260));
}
