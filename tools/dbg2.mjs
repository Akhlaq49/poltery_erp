// Like dbg.mjs but logs in first. Usage: node dbg2.mjs <base> <path>
import { mkdirSync } from "fs"; mkdirSync("shots", { recursive: true });
import puppeteer from "puppeteer-core";
const [base, target] = process.argv.slice(2);
const browser = await puppeteer.launch({ executablePath: "C:/Program Files/Google/Chrome/Application/chrome.exe", headless: true, args: ["--no-sandbox", "--window-size=1440,900"] });
const page = await browser.newPage();
await page.setViewport({ width: 1440, height: 900 });
page.on("console", m => { if (m.type() === "error" || m.type() === "warn") console.log("console." + m.type(), m.text().slice(0, 600)); });
page.on("pageerror", e => console.log("PAGEERROR", (e.stack || e.message).slice(0, 1500)));
page.on("response", r => { if (r.status() >= 400) console.log("HTTP", r.status(), r.url()); });
await page.goto(base + "/login", { waitUntil: "networkidle2" });
await page.type("input[type=email], #email", "pakistanpoultrytraderslodhran@gmail.com");
await page.type("input[type=password]", "Test@12345");
await Promise.all([page.waitForNavigation({ waitUntil: "networkidle2" }).catch(() => null), page.keyboard.press("Enter")]);
await new Promise(r => setTimeout(r, 1500));
if (target) { await page.goto(base + target, { waitUntil: "networkidle2" }); await new Promise(r => setTimeout(r, 1500)); }
console.log("URL", page.url());
console.log("TEXT", (await page.evaluate(() => document.body.innerText)).slice(0, 400).replace(/\s+/g, " "));
await page.screenshot({ path: "shots/dbg2.png" });
await browser.close();
