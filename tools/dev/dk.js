// Durak (2D) on a phone and a desktop: me and bots, played by tapping the screen until the end or N moves.
// node dk.js [players] [throw|transfer] [phone|desk] [moves]
const { BASE, start, user, shot, stop, sleep } = require('./ui-lib');
const players = +(process.argv[2] || 4), mode = process.argv[3] || 'transfer', tag = process.argv[4] || 'phone', moves = +(process.argv[5] || 40);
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
  const name = process.env.STAGE_USER || 'Dk_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'DURAK' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  log('seats ' + seats.length);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  for (let i = 1; i < players; i++) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[i].id, user: null, type: 'AI' }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, 0);
  await u.page.goto(BASE + '/game-2d/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(1500);
  // the waiting room: the kind of game, by tapping it
  const tapText = async re => {
    const at = await u.page.evaluate(s => { const b = [...document.querySelectorAll('button')].find(x => new RegExp(s, 'i').test(x.textContent.trim()) && !x.disabled); if (!b) return null; b.scrollIntoView({ block: 'center' }); const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }, re);
    if (!at) return false;
    if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y);
    await sleep(900);
    return true;
  };
  log('mode tapped ' + await tapText(mode === 'transfer' ? '^Transfer$' : '^Throw-in$'));
  await shot(u, 'dk-' + tag + '-room');
  log('start tapped ' + await tapText('^Deal the cards$'));
  await sleep(2500);
  let v = await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
  log(`mode ${v.attributes['opt:mode']}, deck left ${v.attributes.stock}, trump ${v.attributes.trumpCard}, status ${v.gameStatus}`);
  await shot(u, 'dk-' + tag + '-start');
  let shots = 0;
  const seen = new Set();
  for (let m = 0; m < moves; m++) {
    v = await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
    if (v.attributes.over) { log('over: ' + v.attributes.durak); break; }
    const mine = v.attributes['act:' + seats[0].id] === '1';
    if (!mine) { await sleep(700); continue; }
    // my move: a card that may be played (if the choice sheet opens, beat), else Take / Pass
    const at = await u.page.evaluate(() => {
      const c = [...document.querySelectorAll('.dk-hand .dk-card.play')];
      const b = c[Math.floor(Math.random() * c.length)];
      const btn = [...document.querySelectorAll('.dk-btns button')];
      const pick = Math.random() < 0.25 && btn.length ? btn[0] : b || btn[0];
      if (!pick) return null;
      const r = pick.getBoundingClientRect();
      return { x: r.left + r.width / 2, y: r.top + Math.min(r.height / 2, 30), what: pick.textContent.trim() || 'card' };
    });
    if (!at) { await sleep(500); continue; }
    if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y);
    await sleep(500);
    if (await u.page.evaluate(() => !!document.querySelector('.dk-pick.open'))) { seen.add('choice'); await tapText('^(Beat|Pass it on)$'); }
    await sleep(700);
    const ev = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).attributes.ev || '';
    const kind = ev.split('|')[1];
    if (kind && !seen.has(kind)) { seen.add(kind); await sleep(250); await shot(u, 'dk-' + tag + '-' + kind); }
    if (shots++ === 3) await shot(u, 'dk-' + tag + '-play');
  }
  v = await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
  log(`events seen: ${[...seen]}; over ${!!v.attributes.over}; result "${await u.page.evaluate(() => document.querySelector('.dk-result')?.textContent.trim() || '')}"`);
  await shot(u, 'dk-' + tag + '-end');
  await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
