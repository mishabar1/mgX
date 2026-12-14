// Splendor (2D) on a phone or a desktop: me and bots, played by tapping the screen - a card I can pay for (its sheet,
// Buy), else gems (three, Take), now and then a reserve (a card's sheet, or a pile), giving back over ten, choosing a
// noble - until the end or N of my turns. node splendor.js [players] [phone|desk] [turns] [lang 0 en|1 ru|2 he]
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
  const name = process.env.STAGE_USER || 'Sp_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'SPLENDOR' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  log('seats ' + seats.length);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  for (let i = 1; i < players; i++) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[i].id, user: null, type: 'AI' }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, lang);
  await u.page.goto(BASE + '/game-2d/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(1500);
  const tapAt = async at => { if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); };
  const centre = (sel, pickFn = 'random') => u.page.evaluate((s, how) => {
    const vis = e => e.offsetParent !== null && !e.disabled;
    const all = [...document.querySelectorAll(s)].filter(vis);
    const e = how === 'first' ? all[0] : all[Math.floor(Math.random() * all.length)];
    if (!e) return null;
    const r = e.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  }, sel, pickFn);
  const tap = async (sel, how) => { const at = await centre(sel, how); if (!at) return false; await tapAt(at); await sleep(600); return true; };
  const state = async () => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token));
  const openSheet = () => '.ui-pop.open .ui-sheet';

  await shot(u, 'sp-' + tag + '-room');
  log('start tapped ' + await tap('button.ui-btn.primary', 'first'));
  await sleep(2500);
  let v = await state();
  log(`status ${v.gameStatus}, piles hidden from me: ${v.attributes.deck1 === undefined && v.attributes.deck3 === undefined}`);
  await shot(u, 'sp-' + tag + '-start');

  const seen = new Set();
  let mine = 0, lastEv = '';
  for (let i = 0; i < 900 && mine < turns; i++) {
    v = await state();
    if (v.attributes.over) break;
    if (v.attributes.ev && v.attributes.ev !== lastEv) {
      lastEv = v.attributes.ev;
      const kinds = (v.attributes.evs || '').split(';').map(e => e.split('|')[1]).filter(Boolean);
      if (kinds.some(k => !seen.has(k))) { kinds.forEach(k => seen.add(k)); await sleep(250); await shot(u, 'sp-' + tag + '-ev-' + kinds.join('-')); }
    }
    if (v.currentTurnId !== seats[0].id) { await sleep(400); continue; }
    const phase = v.attributes.phase;
    if (phase === 'discard') { if (!seen.has('give')) { seen.add('give'); await shot(u, 'sp-' + tag + '-give'); } await tap('.sp-force button.sp-gem'); continue; }
    if (phase === 'noble') { seen.add('choose'); await shot(u, 'sp-' + tag + '-noble'); await tap('.sp-force .sp-noblebtn', 'first'); continue; }
    mine++;
    if (await centre('.sp-board .sp-card.can, .sp-resv .sp-card.can')) {
      await tap('.sp-board .sp-card.can, .sp-resv .sp-card.can');
      if (!seen.has('sheet')) { seen.add('sheet'); await shot(u, 'sp-' + tag + '-buy-sheet'); }
      await tap(openSheet() + ' .ui-btn.primary', 'first');
    } else if (Math.random() < 0.15 && (await state()).attributes['resv:' + seats[0].id].split(',').filter(Boolean).length < 3) {
      if (Math.random() < 0.5 && await tap('button.sp-pile')) { seen.add('pile'); await tap(openSheet() + ' .ui-btn.primary', 'first'); }
      else { await tap('.sp-board button.sp-card'); await tap(openSheet() + ' .ui-btn:not(.primary)', 'first'); }
    } else {
      // three different colours: tap gems until Take is open (or nothing more can be picked)
      for (let k = 0; k < 6; k++) {
        const ready = await u.page.evaluate(() => { const b = [...document.querySelectorAll('.sp-btns .ui-btn.primary')][0]; return b ? !b.disabled : false; });
        if (ready) break;
        await tap('.sp-bank button.sp-gem:not(.picked)');
      }
      if (!seen.has('picked')) { seen.add('picked'); await shot(u, 'sp-' + tag + '-picked'); }
      await tap('.sp-btns .ui-btn.primary', 'first');
    }
    await sleep(300);
  }
  v = await state();
  log(`my turns ${mine}; seen: ${[...seen]}; over ${!!v.attributes.over}; points ${seats.slice(0, players).map(s => v.attributes['pts:' + s.id]).join(',')}`);
  await shot(u, 'sp-' + tag + '-end');
  if (!process.env.KEEP) await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  else log('kept game ' + g.id);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
