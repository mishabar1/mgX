// Headless Chrome on this machine: each user() is a separate browser context (its own login).
// MGX_BASE: the site (default the local test server run.ps1 starts; https://mg.mishabar.com for prod).
// MGX_SHOTS: where screenshots go (default <temp>/mgx-work/shots). CHROME: the Chrome to drive.
const puppeteer = require('puppeteer-core');
const fs = require('fs');
const path = require('path');
const os = require('os');
const BASE = process.env.MGX_BASE || 'http://127.0.0.1:5199';
const SHOTS = (process.env.MGX_SHOTS || path.join(os.tmpdir(), 'mgx-work', 'shots')) + path.sep;
const sleep = ms => new Promise(r => setTimeout(r, ms));
let browser, n = 0;
const users = [];

async function start() {
  fs.mkdirSync(SHOTS, { recursive: true });
  browser = await puppeteer.launch({
    executablePath: process.env.CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: 'new',
    args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream', '--no-first-run'],
  });
}
// lang: 0 en, 1 ru, 2 he (the order of the picker on the games list)
async function user(name, w, h, mobile, lang = 0) {
  const ctx = await browser.createBrowserContext();
  const page = await ctx.newPage();
  await page.setViewport({ width: w, height: h, isMobile: !!mobile, hasTouch: !!mobile, deviceScaleFactor: 1 });
  const u = { name, page, errors: [] };
  page.on('console', m => { if (m.type() === 'error') u.errors.push(m.text().slice(0, 200)); });
  page.on('pageerror', e => u.errors.push(String(e).slice(0, 200)));
  await page.goto(BASE + '/home', { waitUntil: 'networkidle2' });
  await page.waitForSelector('.username-input');
  await page.type('.username-input', name);
  await page.keyboard.press('Enter');
  await page.waitForSelector('.ui-shelf .create-tile');   // the games list (the login page has a language picker too)
  await page.evaluate(i => document.querySelectorAll('.lang-pick button')[i].click(), lang);
  await sleep(400);
  users.push(u);
  return u;
}
const has = (u, sel) => u.page.evaluate(s => !!document.querySelector(s), sel);
// click the first element of a selector that is there and not disabled; false when there is none
const click = (u, sel, index = 0) => u.page.evaluate((s, i) => {
  const el = [...document.querySelectorAll(s)].filter(e => !e.disabled)[i];
  if (!el) return false;
  el.click();
  return true;
}, sel, index);
const text = (u, sel = 'body') => u.page.evaluate(s => [...document.querySelectorAll(s)].map(e => e.innerText).join(' | '), sel);
// a new game: its cover opens the sheet, the sheet's button makes the table
async function create(u, title) {
  if (!await click(u, `.create-tile[title="${title}"]`)) return false;
  await u.page.waitForSelector('.create-go');
  await u.page.click('.create-go');
  await sleep(1500);
  return true;
}
async function shot(u, label) {
  const file = SHOTS + String(++n).padStart(2, '0') + '-' + label + '.png';
  await u.page.screenshot({ path: file });
  return file;
}
async function stop() {
  for (const u of users) if (u.errors.length) console.log('console errors, ' + u.name + ': ' + [...new Set(u.errors)].join(' || '));
  if (!users.some(u => u.errors.length)) console.log('console: clean');
  await browser.close();
}
module.exports = { BASE, start, user, has, click, text, shot, stop, sleep, create };
