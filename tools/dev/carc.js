// Carcassonne in the stage view: Rotate the tile, place it on a green square, put a follower (or Skip), the bot plays.
const { BASE, start, user, has, shot, stop, sleep } = require('./ui-lib');
const screens = (process.argv[2] || 'desk,phone').split(',');
const log = m => console.log(m);
async function api(p, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const t = await r.text();
  try { return t ? JSON.parse(t) : null; } catch { return t; }
}
const flat = t => { const out = [], w = l => { for (const it of l || []) { out.push(it); w(it.items); } }; w(t?.items); return out; };
(async () => {
  await start();
  for (const tag of screens) {
    const name = process.env.STAGE_USER || 'Carc_' + tag;
    const me = await api('/api/User/Login', 'POST', { name });
    const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'CARCASSONNE' }, me.token);
    const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
    await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[1].id, user: null, type: 'AI' }, me.token);
    await api('/api/Game/StartGame', 'POST', { gameId: g.id }, me.token);
    const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
    const u = await user(name, w, h, mob, 0);
    await u.page.evaluate(() => localStorage.setItem('mgx.confirmMoves', '0'));
    await u.page.goto(BASE + '/game-play/' + g.id, { waitUntil: 'networkidle2' });
    await sleep(2500);
    const view = async () => api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
    const tap = async at => { if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); await sleep(1200); };
    const button = async re => u.page.evaluate(s => { const b = [...document.querySelectorAll('.st-button')].find(x => new RegExp(s).test(x.textContent.trim())); if (!b) return null; const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }, re);
    const now = () => u.page.evaluate(() => document.querySelector('.mg-now')?.textContent.trim());
    const rot0 = (await view()).attributes.currot;
    await tap(await button('^Rotate'));
    log(`${tag}: Rotate tile at the bottom: the turn ${rot0} -> ${(await view()).attributes.currot}`);
    // a green square: the markers are made anew at every change, so read them now
    // a turn may fit nowhere: Rotate again until the tile has a green spot
    for (let k = 0; k < 3 && !flat((await view()).table).some(i => i.attributes?.marker === '1'); k++) await tap(await button('^Rotate'));
    const mks = flat((await view()).table).filter(i => i.attributes?.marker === '1').map(i => i.id);
    const spots = await u.page.evaluate(ids => ids.map(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); if (!b) return { drawn: false }; const r = b.getBoundingClientRect(), x = r.left + r.width / 2, y = r.top + r.height / 2; const e = document.elementFromPoint(x, y); return { drawn: true, x, y, free: e?.closest('.st-item')?.dataset.id === i, on: e?.closest('.st-item')?.dataset.id }; }), mks);
    log(`: green spots ` + spots.length + `, covered by something else ` + spots.filter(s => s.drawn && !s.free).length);
    const at = spots.find(s => s.free);
    if (at) await tap(at);
    const v = await view();
    log(`${tag}: a green square pressed: tiles on the board ${Object.keys(v.attributes).filter(k => k.startsWith('b:')).length || (v.attributes.board || '').split(';').length}, phase ${v.attributes.phase}; buttons ${JSON.stringify(await u.page.evaluate(() => [...document.querySelectorAll('.st-button')].map(b => b.textContent.trim())))}; now "${await now()}"`);
    await shot(u, 'carc-' + tag + '-1-placed');
    const skip = await button('^Skip');
    if (skip) await tap(skip);
    for (let i = 0; i < 30 && (await view()).currentTurnId !== seats[0].id; i++) await sleep(500);
    await sleep(1000);
    log(`${tag}: after Skip and the bot's turn: my turn ${(await view()).currentTurnId === seats[0].id}; score "${await u.page.evaluate(() => document.querySelector('.mg-score')?.textContent.trim())}"; now "${await now()}"`);
    await shot(u, 'carc-' + tag + '-2-bot');
    await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  }
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
