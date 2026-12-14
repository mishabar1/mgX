// Catan (2D) on a phone or a desktop: me and bots, played by tapping the screen - the setup's green spots, Roll, a
// building mode and its spot, a development card now and then, a trade a turn (the bank; once a game an offer to the players), the
// robber, the sheets a moment forces (giving back on a 7, whom to rob, Year of Plenty, Monopoly, an offer) - until the
// end or N of my turns. node catan.js [players] [phone|desk] [turns] [lang 0 en|1 ru|2 he]
const { BASE, start, user, shot, stop, sleep } = require('./ui-lib');
const players = +(process.argv[2] || 3), tag = process.argv[3] || 'phone', turns = +(process.argv[4] || 10), lang = +(process.argv[5] || 0);
const log = m => console.log(m);
async function api(p, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const t = await r.text();
  try { return t ? JSON.parse(t) : null; } catch { return t; }
}
(async () => {
  await start();
  const name = process.env.STAGE_USER || 'Ct_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'CATAN' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  log('seats ' + seats.length);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  for (let i = 1; i < players; i++) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[i].id, user: null, type: 'AI' }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, lang);
  await u.page.goto(BASE + '/game-2d/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(1500);
  const tapAt = async at => { if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); };
  const centre = (sel, how = 'random') => u.page.evaluate((s, how) => {
    const vis = e => e.offsetParent !== null && !e.disabled;
    const all = [...document.querySelectorAll(s)].filter(vis);
    const e = how === 'first' ? all[0] : all[Math.floor(Math.random() * all.length)];
    if (!e) return null;
    const r = e.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  }, sel, how);
  const tap = async (sel, how) => { const at = await centre(sel, how); if (!at) return false; await tapAt(at); await sleep(600); return true; };
  const state = async () => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token));
  const mineNow = () => u.page.evaluate(() => !!document.querySelector('.ct-now.mine'));
  const forced = '.ct-force .ui-sheet';

  await shot(u, 'ct-' + tag + '-room');
  log('start tapped ' + await tap('button.ui-btn.primary', 'first'));
  await sleep(2500);
  let v = await state();
  log(`status ${v.gameStatus}, the others' cards hidden from me: ${seats.slice(1, players).every(s => v.attributes['res:' + s.id] === undefined)}, deck hidden: ${v.attributes.deck === undefined}`);
  await shot(u, 'ct-' + tag + '-start');

  const seen = new Set();
  let mine = 0, wasMine = false, built = 0, traded = 0, offered = false, lastEv = '';
  const see = async (k, wait = 0) => { if (seen.has(k)) return; seen.add(k); if (wait) await sleep(wait); await shot(u, 'ct-' + tag + '-' + k); };
  for (let i = 0; i < 3000 && mine <= turns; i++) {
    v = await state();
    if (v.attributes.over) break;
    if (v.attributes.ev !== lastEv) {
      lastEv = v.attributes.ev;
      const kinds = (v.attributes.evs || '').split(';').map(e => e.split('|')[0]).filter(Boolean);
      for (const k of kinds) if (['steal', 'larmy', 'lroad', 'mono', 'offer', 'trade', 'short'].includes(k)) await see('ev-' + k, 300);
    }
    if (!await mineNow()) { wasMine = false; await sleep(350); continue; }
    const phase = v.attributes.phase;
    if (!wasMine && phase === 'roll') { mine++; built = 0; traded = 0; }
    wasMine = true;
    if (await centre(forced)) {
      const title = await u.page.evaluate(() => document.querySelector('.ct-force .ui-h1')?.textContent || '');
      await see('force-' + phase + (v.attributes.offer ? '-offer' : ''), 300);
      if (phase === 'discard') { if (!await tap('.ct-force .ui-btn.primary:not([disabled])', 'first')) await tap('.ct-force .ct-pm:not([disabled])'); }
      else if (v.attributes.offer === seats[0].id) { await sleep(800); if (!await tap('.ct-force .ct-ans .ui-btn.primary')) await tap('.ct-force .ui-btn', 'first'); }
      else if (v.attributes.offer) await tap('.ct-force .ct-btns .ui-btn');
      else await tap('.ct-force button:not([disabled])');
      log('  ' + phase + ': ' + title);
      continue;
    }
    if (phase === 'setup') { await see('setup'); await tap('.ct-spot'); }
    else if (phase === 'roll') { await see('roll'); await tap('.ct-roll', 'first'); }
    else if (phase === 'robber') { await see('robber'); await tap('.ct-spot.hexspot'); }
    else if (phase === 'freeroad') { await see('freeroad'); await tap('.ct-spot.side'); }
    else if (phase === 'main') {
      await see('main');
      if (built < 4 && await centre('.ct-build:not([disabled])')) {
        await tap('.ct-build:not([disabled])'); built++;
        await sleep(300);
        if (await centre('.ct-spot')) { await see('mode', 200); await tap('.ct-spot'); }
        continue;
      }
      if (traded < 1) {
        traded++;
        await tap('.ct-btns .ui-btn:not(.primary)', 'first');   // Trade
        await see('trade', 300);
        // give the most I hold, ask for what I hold least of
        const res = (v.attributes['res:' + seats[0].id] || '0,0,0,0,0').split(',').map(Number);
        const most = res.indexOf(Math.max(...res)), least = res.indexOf(Math.min(...res));
        if (res[most] >= 4 || res[most] > 0 && most !== least && !offered) {
          // the "+" of a resource in the give row (0) or the get row (1)
          const plus = (row, r) => u.page.evaluate((row, r) => {
            const b = document.querySelectorAll('.ct-sheet.open .ct-steps')[row]?.children[r]?.querySelectorAll('.ct-pm')[1];
            if (!b || b.disabled) return null;
            const q = b.getBoundingClientRect(); return { x: q.left + q.width / 2, y: q.top + q.height / 2 };
          }, row, r);
          for (let k = 0; k < 4; k++) { const at = await plus(0, most); if (at) { await tapAt(at); await sleep(500); } }
          { const at = await plus(1, least); if (at) { await tapAt(at); await sleep(500); } }
          await see('trade-filled', 200);
          if (!await tap('.ct-sheet.open .ct-btns .ui-btn.primary:not(.ui-stay):not([disabled])', 'first')) {
            if (!offered) { offered = true; await tap('.ct-sheet.open .ct-btns .ui-btn.primary.ui-stay:not([disabled])', 'first'); }
            else await tap('.ct-sheet.open .ui-close', 'first');
          }
        } else await tap('.ct-sheet.open .ui-close', 'first');
        continue;
      }
      if (await tap('.ct-devbtn', 'first')) {
        await see('devs', 200);
        if (!await tap('.ct-sheet.open .ct-play:not([disabled])', 'first')) await tap('.ct-sheet.open .ui-close', 'first');
        else { await sleep(300); continue; }
      }
      await tap('.ct-btns .ui-btn.primary', 'first');   // End turn
    } else await sleep(400);
    await sleep(250);
  }
  v = await state();
  log(`my turns ${mine}; seen: ${[...seen]}; over ${!!v.attributes.over}; my cards ${v.attributes['res:' + seats[0].id]}`);
  await sleep(800);
  await shot(u, 'ct-' + tag + '-end');
  if (!process.env.KEEP) await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  else log('kept game ' + g.id);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
