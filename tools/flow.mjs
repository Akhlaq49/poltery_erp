// UI flow test on both apps: sidebar client navigation, Add Customer dialog, save, list refresh, search, archive.
import { mkdirSync } from "fs"; mkdirSync("shots", { recursive: true });
import puppeteer from "puppeteer-core";
const targets = { orig: "http://localhost:4534", next: "http://localhost:4173" };
const browser = await puppeteer.launch({ executablePath: "C:/Program Files/Google/Chrome/Application/chrome.exe", headless: true, args: ["--window-size=1440,900"] });
const clickText = async (page, sel, text) => {
  const ok = await page.evaluate((sel, text) => {
    const el = [...document.querySelectorAll(sel)].find(e => e.textContent.trim() === text && e.offsetParent !== null);
    if (el) el.click(); return !!el;
  }, sel, text);
  if (!ok) throw new Error(`no ${sel} "${text}"`);
};
const sleep = ms => new Promise(r => setTimeout(r, ms));
for (const [name, base] of Object.entries(targets)) {
  const ctx = await browser.createBrowserContext();
  const page = await ctx.newPage();
  await page.setViewport({ width: 1440, height: 900 });
  const errors = [], navs = [];
  page.on("pageerror", e => errors.push(e.message));
  page.on("console", m => { if (m.type() === "error") errors.push(m.text().slice(0, 200)); });
  page.on("framenavigated", f => { if (f === page.mainFrame()) navs.push(f.url().replace(base, "")); });
  page.on("request", r => { if (r.method() !== "GET") console.log(`  ${name} ${r.method()} ${r.url().replace(base, "")}`); });
  await page.goto(base + "/login", { waitUntil: "networkidle2" });
  await page.type("input[type=email]", "pakistanpoultrytraderslodhran@gmail.com");
  await page.type("input[type=password]", "Test@12345");
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle2" }).catch(() => null), page.keyboard.press("Enter")]);
  await sleep(1500);
  navs.length = 0;
  await clickText(page, "a", "Customers");
  await sleep(2500);
  console.log(name, "after sidebar click:", page.url().replace(base, ""), "| full reloads:", navs.length, "| h1:", await page.$eval("h1", e => e.textContent).catch(() => "-"));
  await clickText(page, "button", "Add Customer");
  await sleep(800);
  const dialog = await page.evaluate(() => document.querySelector("[role=dialog]")?.innerText.replace(/\s+/g, " ").slice(0, 300));
  console.log(name, "dialog:", dialog);
  const stamp = `UiFlow ${name} ${Date.now()}`;
  await page.type("[role=dialog] input", stamp);
  await clickText(page, "[role=dialog] button", "Create Customer").catch(async () => {
    const labels = await page.evaluate(() => [...document.querySelectorAll("[role=dialog] button")].map(b => b.textContent.trim()));
    console.log(name, "dialog buttons:", labels); throw new Error("no submit");
  });
  await sleep(2500);
  const toast = await page.evaluate(() => [...document.querySelectorAll("[data-sonner-toast]")].map(t => t.innerText.replace(/\s+/g, " ")).join(" | "));
  const listed = await page.evaluate(s => document.body.innerText.includes(s), stamp);
  const total = await page.evaluate(() => (document.body.innerText.match(/\((\d+) total\)/) || [])[1]);
  console.log(name, "toast:", toast, "| new row visible:", listed, "| total:", total, "| dialog open:", !!(await page.$("[role=dialog]")));
  await page.type("input[placeholder^='Search customers']", stamp);
  await sleep(1200);
  const rows = await page.evaluate(() => document.querySelectorAll("tbody tr").length);
  console.log(name, "rows after search:", rows, "| url:", page.url().replace(base, ""));
  console.log(name, "errors:", errors.length ? errors.slice(0, 5) : "none");
  await page.screenshot({ path: `shots/flow-${name}.png` });
  await ctx.close();
}
await browser.close();
