// Reversi (2D) on a phone or a desktop against the bot, played by tapping the screen: a dot where a disc may go - for N
// of my discs; then the game resigned if it is not over. node reversi.js [black|white] [phone|desk] [moves] [lang 0 en|1 ru|2 he]
const { BASE, start, user, shot, stop, sleep } = require('./ui-lib');
const color = process.argv[2] || 'black', tag = process.argv[3] || 'phone', moves = +(process.argv[4] || 20), lang = +(process.argv[5] || 0);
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
  const name = process.env.STAGE_USER || 'Rv_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'REVERSI' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  const mine = seats.find(s => s.attributes.type === color), bot = seats.find(s => s.attributes.type !== color);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: mine.id, user: me.user, type: 'HUMAN' }, me.token);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: bot.id, user: null, type: 'AI' }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, lang);
  await u.page.goto(BASE + '/game-2d/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(1500);
  const tapAt = async at => { if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); };
  const centre = (sel, how = 'random') => u.page.evaluate((s, how) => {
    const all = [...document.querySelectorAll(s)].filter(e => e.offsetParent !== null && !e.disabled);
    const e = how === 'first' ? all[0] : all[Math.floor(Math.random() * all.length)];
    if (!e) return null;
    const r = e.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  }, sel, how);
  const tap = async (sel, how) => { const at = await centre(sel, how); if (!at) return false; await tapAt(at); await sleep(500); return true; };
  const state = async () => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token));

  await shot(u, 'rv-' + tag + '-room');
  log('start tapped ' + await tap('button.ui-btn.primary', 'first'));
  await sleep(2000);
  await shot(u, 'rv-' + tag + '-start');
  const seen = new Set();
  const see = async k => { if (seen.has(k)) return; seen.add(k); await shot(u, 'rv-' + tag + '-' + k); };
  let made = 0, v;
  for (let i = 0; i < 600 && made < moves; i++) {
    v = await state();
    if (v.attributes.over) break;
    if (v.attributes.turn !== color) { await sleep(300); continue; }
    if (v.attributes.pass) await see('pass');
    if (!await tap('.rv-to')) { await sleep(300); continue; }
    made++;
    await sleep(400);
    if (made === 1) await see('placed');
  }
  v = await state();
  log(`my discs ${made}; over ${!!v.attributes.over} ${v.attributes.end || ''}; seen ${[...seen]}`);
  if (!v.attributes.over) {
    await tap('.rv-btns .ui-btn:last-child', 'first');           // Resign
    await see('resign-sheet');
    await tap('.rv-sheet.open .ui-btn.primary', 'first');
    await sleep(800);
  }
  v = await state();
  log(`end: ${v.attributes.end}, winner ${v.attributes.winnerColor || '-'}`);
  await shot(u, 'rv-' + tag + '-end');
  if (!process.env.KEEP) await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  else log('kept game ' + g.id);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
