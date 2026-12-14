// Splendor in the stage view: take three gems by pressing them and the TAKE button; then buy or reserve a card.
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
    const name = (process.env.STAGE_USER || 'Spl_' + tag);
    const me = await api('/api/User/Login', 'POST', { name });
    const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'SPLENDOR' }, me.token);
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
    const press = async id => {
      const at = await u.page.evaluate(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); if (!b) return null; const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }, id);
      if (!at) throw new Error('not drawn: ' + id);
      if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y);
      await sleep(900);
    };
    // the items are made anew at every change: find each gem again by its colour
    const colours = flat((await view()).table).filter(i => i.attributes?.gem === '1' && Object.keys(i.clickActions || {}).length).slice(0, 3).map(i => i.attributes.color);
    for (const c of colours) await press(flat((await view()).table).find(i => i.attributes?.gem === '1' && i.attributes.color === c).id);
    const pend = (await view()).attributes['pending:' + seats[0].id];
    const btns = await u.page.evaluate(() => [...document.querySelectorAll('.st-button')].map(b => b.textContent.trim()));
    log(`${tag}: pressed 3 gems: pending "${pend}"; buttons at the bottom ${JSON.stringify(btns)}; now "${await u.page.evaluate(() => document.querySelector('.mg-now')?.textContent.trim())}"`);
    await shot(u, 'spl-' + tag + '-1-picked');
    const take = await u.page.evaluate(() => { const b = [...document.querySelectorAll('.st-button')].find(x => /^TAKE/.test(x.textContent.trim())); if (!b) return null; const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; });
    if (take) { if (mob) await u.page.touchscreen.tap(take.x, take.y); else await u.page.mouse.click(take.x, take.y); }
    await sleep(1500);
    const v2 = await view();
    log(`${tag}: after TAKE: my gems ${v2.attributes['tok:' + seats[0].id]}; whose turn: ${v2.currentTurnId === seats[0].id ? 'mine' : 'the bot'}`);
    for (let i = 0; i < 30 && (await view()).currentTurnId !== seats[0].id; i++) await sleep(500);
    await sleep(800);
    // choose a card: BUY or RESERVE appear
    const card = flat((await view()).table).find(i => i.attributes?.card === '1' && Object.keys(i.clickActions || {}).length);
    const hit = await u.page.evaluate(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); const r = b.getBoundingClientRect(); const e = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2); return { rect: [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)], hit: e?.className, hitId: e?.closest('.st-item')?.dataset.id === i, click: b.parentElement.classList.contains('st-click') }; }, card.id);
    log(`: the card `+ JSON.stringify(hit) + ` turn ` + ((await view()).currentTurnId === seats[0].id));
    await press(card.id);
    log(`: selcard ` + (await view()).attributes['selcard:' + seats[0].id]);
    const btns2 = await u.page.evaluate(() => [...document.querySelectorAll('.st-button')].map(b => b.textContent.trim()));
    log(`${tag}: chose a card: buttons ${JSON.stringify(btns2)}; now "${await u.page.evaluate(() => document.querySelector('.mg-now')?.textContent.trim())}"`);
    await shot(u, 'spl-' + tag + '-2-card');
    const res = await u.page.evaluate(() => { const b = [...document.querySelectorAll('.st-button')].find(x => /^RESERVE/.test(x.textContent.trim())); if (!b) return null; const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; });
    if (res) { if (mob) await u.page.touchscreen.tap(res.x, res.y); else await u.page.mouse.click(res.x, res.y); }
    await sleep(1500);
    const v3 = await view();
    log(`${tag}: after RESERVE: reserved "${v3.attributes['resv:' + seats[0].id]}", my gold ${v3.attributes['tok:' + seats[0].id]}`);
    await shot(u, 'spl-' + tag + '-3-reserved');
    await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  }
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
