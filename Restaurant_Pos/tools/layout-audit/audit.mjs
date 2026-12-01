// Phase 6 layout audit for the shared Android UI (HotelPOS.Client.Shared).
// Input: *.html markup exported by `HOTELPOS_MARKUP_EXPORT=<dir> dotnet test tests/HotelPOS.Client.Tests --filter LayoutExport`.
// It loads every snapshot with the REAL stylesheets in headless Chromium at each viewport (portrait + landscape) and theme and reports
//   overflow-x      the page scrolls sideways
//   offscreen       a visible element sticks out of the viewport (not inside a scroller that can scroll that way)
//   clipped-text    text cut off by overflow:hidden without an ellipsis
//   small-target    interactive element under 44x44 CSS px (info, not a failure)
// Usage: node audit.mjs <markupDir> <wwwrootDir> <outJson>      (needs the `playwright` package, e.g. NODE_PATH=.../node_modules)
// It audits the page content only (no MainLayout chrome) and says nothing about a physical device.
import { chromium } from 'playwright';
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

const [markupDir, wwwroot, outFile] = process.argv.slice(2);
if (!markupDir || !wwwroot || !outFile) { console.error('usage: node audit.mjs <markupDir> <wwwrootDir> <outJson>'); process.exit(2); }

const portrait = [[360, 640], [393, 852], [412, 915], [600, 960], [800, 1280]];
const viewports = [...portrait.map(([w, h]) => ({ w, h, name: `${w}x${h}` })), { w: 1280, h: 800, name: '1280x800' },
  ...portrait.map(([w, h]) => ({ w: h, h: w, name: `${h}x${w}(landscape)` }))];
const themes = ['light', 'dark'];
const css = ['tokens', 'app', 'waiter', 'kitchen'].map(n => pathToFileURL(path.join(wwwroot, 'css', n + '.css')).href);

const probe = () => {
  const out = { overflowX: document.documentElement.scrollWidth > window.innerWidth + 1, offscreen: [], clipped: [], small: 0, smallSamples: [] };
  const desc = el => `${el.tagName.toLowerCase()}${el.className && typeof el.className === 'string' ? '.' + el.className.trim().split(/\s+/).slice(0, 2).join('.') : ''}"${(el.textContent || '').trim().slice(0, 24)}"`;
  const scrollsX = el => { for (let p = el.parentElement; p; p = p.parentElement) { const o = getComputedStyle(p).overflowX; if ((o === 'auto' || o === 'scroll') && p.scrollWidth > p.clientWidth) return true; } return false; };
  const visible = el => { const s = getComputedStyle(el); const r = el.getBoundingClientRect(); return s.display !== 'none' && s.visibility !== 'hidden' && s.opacity !== '0' && r.width > 0 && r.height > 0; };
  for (const el of document.body.querySelectorAll('*')) {
    if (!visible(el)) continue;
    const r = el.getBoundingClientRect();
    if ((r.right > window.innerWidth + 1 || r.left < -1) && !scrollsX(el) && getComputedStyle(el).position !== 'fixed' && out.offscreen.length < 6) out.offscreen.push(`${desc(el)} ${Math.round(r.left)}..${Math.round(r.right)}`);
    const s = getComputedStyle(el);
    if (el.children.length === 0 && (el.textContent || '').trim() && el.scrollWidth > el.clientWidth + 1 && (s.overflowX === 'hidden' || s.overflowX === 'clip') && s.textOverflow !== 'ellipsis' && out.clipped.length < 6) out.clipped.push(desc(el));
    if (el.matches('button, a[href], input:not([type=hidden]), select, textarea, [role=button], [role=tab]') && !el.disabled && !el.closest('p, li > a:only-child') && (r.width < 44 || r.height < 44)) { out.small++; if (out.smallSamples.length < 4) out.smallSamples.push(`${desc(el)} ${Math.round(r.width)}x${Math.round(r.height)}`); }
  }
  return out;
};

const files = fs.readdirSync(markupDir).filter(f => f.endsWith('.html')).sort();
if (files.length === 0) { console.error('no markup files'); process.exit(2); }
const browser = await chromium.launch();
const results = [];
for (const f of files) {
  const markup = fs.readFileSync(path.join(markupDir, f), 'utf8');
  for (const v of viewports) for (const theme of themes) {
    const page = await browser.newPage({ viewport: { width: v.w, height: v.h }, deviceScaleFactor: 1 });
    const html = `<!doctype html><html lang="en" data-theme="${theme}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">${css.map(h => `<link rel="stylesheet" href="${h}">`).join('')}</head><body><div id="app">${markup}</div></body></html>`;
    const tmp = path.join(markupDir, `.audit-${process.pid}.html`);
    fs.writeFileSync(tmp, html);
    await page.goto(pathToFileURL(tmp).href, { waitUntil: 'load' });
    await page.evaluate(() => document.fonts.ready);
    const r = await page.evaluate(probe);
    results.push({ file: f, viewport: v.name, theme, ...r });
    await page.close();
    fs.rmSync(tmp, { force: true });
  }
}
await browser.close();
fs.writeFileSync(outFile, JSON.stringify(results, null, 2));
const hard = results.filter(r => r.overflowX || r.offscreen.length || r.clipped.length);
console.log(`snapshots=${files.length} viewports=${viewports.length} themes=${themes.length} runs=${results.length}`);
console.log(`hard findings (overflow-x / offscreen / clipped-text): ${hard.length} runs`);
for (const r of hard.slice(0, 40)) console.log(` - ${r.file} @${r.viewport} ${r.theme}: ${r.overflowX ? 'OVERFLOW-X ' : ''}${r.offscreen.join('; ')}${r.clipped.length ? ' CLIPPED ' + r.clipped.join('; ') : ''}`);
const small = results.filter(r => r.theme === 'light' && r.small > 0);
console.log(`small touch targets (<44px, info): ${small.length} runs; e.g. ${[...new Set(small.flatMap(r => r.smallSamples))].slice(0, 8).join(' | ')}`);
process.exit(hard.length ? 1 : 0);
