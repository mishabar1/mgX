// Checkers (2D) on a phone or a desktop against the bot, played by tapping the screen: a piece (its steps show), a square
// it may go to (a jump first, when there is one), the next jump of a jump that goes on - for N of my moves; then a draw
// offered (the bot answers) and the game resigned. node checkers.js [black|red] [phone|desk] [moves] [lang 0 en|1 ru|2 he]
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
  const name = process.env.STAGE_USER || 'Ck_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'CHECKERS' }, me.token);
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

  await shot(u, 'ck-' + tag + '-room');
  log('start tapped ' + await tap('button.ui-btn.primary', 'first'));
  await sleep(2000);
  await shot(u, 'ck-' + tag + '-start');
  const seen = new Set();
  const see = async k => { if (seen.has(k)) return; seen.add(k); await shot(u, 'ck-' + tag + '-' + k); };
  let made = 0, jumps = 0, v;
  for (let i = 0; i < 600 && made < moves; i++) {
    v = await state();
    if (v.attributes.over) break;
    if (v.attributes.turn !== color) { await sleep(300); continue; }
    if (v.attributes.jump) {                                    // a jump that goes on: its next jumps are open already
      await see('jump-on');
      if (await tap('.ck-moves.on .ck-to')) jumps++;
      continue;
    }
    if (await centre('.ck-pick.must')) await see('must');
    await tap('.ck-pick');                                      // a piece of mine
    await see('picked');
    if (!await tap('.ck-moves.open .ck-to.take') && !await tap('.ck-moves.open .ck-to')) continue;
    made++;
    await sleep(400);
    if (made === 1) await see('moved');
    if (/\|1$/.test(v.attributes.evs || '')) await see('king');
  }
  v = await state();
  log(`my moves ${made}, jumps on ${jumps}; over ${!!v.attributes.over} ${v.attributes.end || ''}; seen ${[...seen]}`);
  if (!v.attributes.over) {
    await tap('.ck-btns .ui-btn:nth-last-child(2)', 'first');   // Offer a draw
    await sleep(800);
    await see('draw-offered');
    await tap('.ck-btns .ui-btn:last-child', 'first');           // Resign
    await see('resign-sheet');
    await tap('.ck-sheet.open .ui-btn.primary', 'first');
    await sleep(800);
  }
  v = await state();
  log(`end: ${v.attributes.end}, winner ${v.attributes.winnerColor || '-'}`);
  await shot(u, 'ck-' + tag + '-end');
  if (!process.env.KEEP) await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  else log('kept game ' + g.id);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
