// Pictures of 3D models (glb, or stl), for the HTML stage view (Client/src/app/bl/mg.stage.ts), which shows a
// model as a cardboard cut-out: a standing model as seen from the front and a little above, a flat
// one (a marker lying on the table) as seen from straight above.
//
//   node tools/model-pictures/make.mjs chess/king_w.glb chess/king_b.glb ...   (paths under GameContent/games;
//   a model under GameContent/heads is "../heads/animals/fox.glb")
//
// For every model it writes, next to the model, <name>.pic.webp (the model's own colours) and
// <name>.clay.webp (painted white: the view multiplies it by the item's "tint"), and records the
// picture's size and where the model's origin is in it in GameContent/games/model-pictures.json.
// It draws with three.js from Client/node_modules in a headless Chrome (CHROME = its path).
//
//   node tools/model-pictures/make.mjs --face ../heads/animals/fox.glb ...
// draws instead a square portrait of each model's head, three-quarters from the front and painted white,
// as <name>.face.webp (a bot's avatar: the client tints it the bot's colour). The manifest is not touched.
import http from 'http';
import fs from 'fs';
import path from 'path';
import { spawn } from 'child_process';
import { fileURLToPath } from 'url';

const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, '..', '..');
const content = path.join(repo, 'GameContent');
const games = path.join(content, 'games');
const three = path.join(repo, 'Client', 'node_modules', 'three');
const manifestFile = path.join(games, 'model-pictures.json');
const face = process.argv.includes('--face');
const models = process.argv.slice(2).filter(a => a !== '--face').map(m => m.replace(/\\/g, '/'));
if (!models.length) { console.log('usage: node tools/model-pictures/make.mjs <model.glb under GameContent/games> ...'); process.exit(1); }
const chrome = process.env.CHROME || ['C:/Program Files/Google/Chrome/Application/chrome.exe', '/usr/bin/google-chrome', '/usr/bin/chromium']
  .find(p => fs.existsSync(p));
if (!chrome) { console.log('set CHROME to the path of a Chrome or Chromium'); process.exit(1); }

const types = { '.html': 'text/html', '.js': 'text/javascript', '.json': 'application/json', '.glb': 'model/gltf-binary', '.stl': 'model/stl', '.webp': 'image/webp', '.wasm': 'application/wasm' };
const inside = (root, rel) => { const f = path.resolve(root, '.' + path.posix.normalize('/' + rel)); return f.startsWith(root) ? f : null; };
const body = req => new Promise(r => { const parts = []; req.on('data', d => parts.push(d)); req.on('end', () => r(Buffer.concat(parts))); });
let finish;
const done = new Promise(r => finish = r);

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://x');
  const send = (code, type, data) => { res.writeHead(code, { 'Content-Type': type }); res.end(data); };
  if (req.method === 'POST' && url.pathname === '/save') {   // one picture
    const file = inside(content, 'games/' + url.searchParams.get('path'));
    if (!file || !file.endsWith('.webp')) return send(400, 'text/plain', 'bad path');
    fs.writeFileSync(file, await body(req));
    return send(200, 'text/plain', 'ok');
  }
  if (req.method === 'POST' && url.pathname === '/done') {   // what was drawn: { model: { pic, clay, w, h, ax, ay, flat } }
    const drawn = JSON.parse((await body(req)).toString('utf8'));
    send(200, 'text/plain', 'ok');
    return finish(drawn);
  }
  if (url.pathname === '/list') return send(200, 'application/json', JSON.stringify(models));
  if (url.pathname === '/mode') return send(200, 'text/plain', face ? 'face' : '');
  const file = url.pathname === '/' ? path.join(here, 'page.html')
    : url.pathname.startsWith('/three/') ? inside(three, url.pathname.slice(7))
    : url.pathname.startsWith('/games/') ? inside(games, decodeURIComponent(url.pathname.slice(7)))
    : url.pathname.startsWith('/heads/') ? inside(path.join(content, 'heads'), decodeURIComponent(url.pathname.slice(7))) : null;
  if (!file || !fs.existsSync(file)) return send(404, 'text/plain', 'not found');
  send(200, types[path.extname(file)] || 'application/octet-stream', fs.readFileSync(file));
});
await new Promise(r => server.listen(0, '127.0.0.1', r));
const profile = fs.mkdtempSync(path.join(process.env.TEMP || '/tmp', 'model-pictures-'));
const browser = spawn(chrome, ['--headless=new', '--no-first-run', '--enable-unsafe-swiftshader', '--user-data-dir=' + profile,
  `http://127.0.0.1:${server.address().port}/`], { stdio: 'ignore' });
const timer = setTimeout(() => finish({ error: 'no answer from the page in 120 seconds' }), 120000);
const drawn = await done;
clearTimeout(timer);
browser.kill();
server.close();
if (drawn.error) { console.log('FAILED: ' + drawn.error); process.exit(1); }

if (face) { for (const m of Object.keys(drawn)) console.log(m + ': ' + drawn[m].face); process.exit(0); }
const manifest = fs.existsSync(manifestFile) ? JSON.parse(fs.readFileSync(manifestFile, 'utf8')) : {};
Object.assign(manifest, drawn);
const sorted = Object.fromEntries(Object.keys(manifest).sort().map(k => [k, manifest[k]]));
fs.writeFileSync(manifestFile, JSON.stringify(sorted, null, 1) + '\n');
for (const [m, p] of Object.entries(drawn)) console.log(`${m}: ${p.flat ? 'flat' : 'standing'} ${p.w} x ${p.h}`);
