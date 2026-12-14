// Carcassonne (2D) on a phone or a desktop: me and bots, played by tapping the screen - a green square, turn the tile,
// lay it, a follower dot or "No follower" - until the end or N of my turns. Also drags and zooms the map, and refits it.
// node carc.js [players] [phone|desk] [turns] [lang 0 en|1 ru|2 he]      KEEP=1 keeps the game afterwards
const { BASE, start, user, shot, stop, sleep } = require('./ui-lib');
const players = +(process.argv[2] || 3), tag = process.argv[3] || 'phone', turns = +(process.argv[4] || 8), lang = +(process.argv[5] || 0);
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
  const name = process.env.STAGE_USER || 'Ca_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'CARCASSONNE' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  log('seats ' + seats.length);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  for (let i = 1; i < players; i++) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[i].id, user: null, type: 'AI' }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, lang);
  await u.page.goto(BASE + '/game-2d/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(1500);
  const tapAt = async at => { if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); };
  const centre = sel => u.page.evaluate(s => {
    const all = [...document.querySelectorAll(s)].filter(e => !e.disabled);
    const e = all[Math.floor(Math.random() * all.length)];
    if (!e) return null;
    e.scrollIntoView({ block: 'nearest' });
    const r = e.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  }, sel);
  const tap = async sel => { const at = await centre(sel); if (!at) return false; await tapAt(at); await sleep(700); return true; };
  const state = async () => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token));

  await shot(u, 'ca-' + tag + '-room');
  log('start tapped ' + await tap('button.ui-btn.primary'));
  await sleep(2500);
  let v = await state();
  log(`status ${v.gameStatus}, tile ${v.attributes.cur}, bag hidden from me: ${v.attributes.bag === undefined}`);
  await shot(u, 'ca-' + tag + '-start');

  const seen = new Set();
  let mine = 0, lastEv = '';
  for (let i = 0; i < 600 && mine < turns; i++) {
    v = await state();
    if (v.attributes.over) break;
    if (v.attributes.ev && v.attributes.ev !== lastEv) {
      lastEv = v.attributes.ev;
      const kinds = (v.attributes.evs || '').split(';').map(e => e.split(',')[2]).filter(Boolean);
      if (kinds.some(k => !seen.has(k))) { kinds.forEach(k => seen.add(k)); await sleep(300); await shot(u, 'ca-' + tag + '-score-' + kinds.join('-')); }
    }
    if (v.attributes['act:' + seats[0].id] !== '1') { await sleep(500); continue; }
    if (v.attributes.phase === 'place') {
      mine++;
      if (!await tap('.ca-spot')) { log('no spot to tap'); break; }
      if (mine === 1) await shot(u, 'ca-' + tag + '-ghost');
      if (Math.random() < 0.5) await tap('.ca-ghost');          // turn it (only to a way that fits)
      if (mine === 2 && !mob) {                                   // the map moves: drag, wheel; a drag does not tap
        const m = await centre('.ca-map');
        await u.page.mouse.move(m.x, m.y); await u.page.mouse.down(); await u.page.mouse.move(m.x + 60, m.y + 40, { steps: 6 }); await u.page.mouse.up();
        await u.page.mouse.wheel({ deltaY: -300 }); await sleep(400);
        await shot(u, 'ca-' + tag + '-moved');
        await tap('.ca-fit');
      }
      await tap('.ca-btns .ui-btn.primary');                      // lay it
      v = await state();
      if (v.attributes.phase === 'meeple' && v.currentTurnId === seats[0].id) {
        if (!seen.has('dots')) { seen.add('dots'); await sleep(500); await shot(u, 'ca-' + tag + '-dots'); }
        if (Math.random() < 0.65 && await tap('.ca-dot')) seen.add('follower');
        else await tap('.ca-btns .ui-btn');
      }
    }
    await sleep(300);
  }
  v = await state();
  log(`my turns ${mine}; seen: ${[...seen]}; over ${!!v.attributes.over}; scores ${Object.keys(v.attributes).filter(k => k.startsWith('pts:')).map(k => v.attributes[k]).join(',')}`);
  await shot(u, 'ca-' + tag + '-end');
  if (!process.env.KEEP) await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  else log('kept game ' + g.id);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
