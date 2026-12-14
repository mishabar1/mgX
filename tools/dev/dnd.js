// D&D in the stage view, by pressing on the screen: the DM loads a scene and adds a monster from the panel, takes a
// hero from the tray and drops it on a spot of the map, asks the human player to roll; the player rolls from their
// panel; the roll shows on the hero's card. node dnd.js [desk|phone]
const { BASE, start, user, has, shot, stop, sleep } = require('./ui-lib');
const tag = process.argv[2] || 'desk';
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
  const name = process.env.STAGE_USER || 'DM_' + tag, pname = 'Hero_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const solo = !!process.env.NOPLAYER;
  const pl = solo ? null : await api('/api/User/Login', 'POST', { name: pname });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'DND' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  if (solo) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[1].id, user: null, type: 'AI' }, me.token);
  else await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[1].id, user: pl.user, type: 'HUMAN' }, pl.token);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[2].id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: g.id }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, 0);
  await u.page.evaluate(() => localStorage.setItem('mgx.confirmMoves', '0'));
  await u.page.goto(BASE + '/game-play/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(2500);
  const view = () => api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
  const tap = async at => { if (!at) return false; if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); await sleep(1200); return true; };
  const itemAt = (p, id) => p.evaluate(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); if (!b) return null; const r = b.getBoundingClientRect(); const x = r.left + r.width / 2, y = r.top + r.height / 2; return document.elementsFromPoint(x, y).some(e => e.closest('.st-click')?.dataset.id === i) ? { x, y } : null; }, id);
  const button = async (p, re) => {
    const found = await p.evaluate(s => { const b = [...document.querySelectorAll('.sp-panel button, .st-button')].find(x => new RegExp(s, 'i').test(x.textContent.trim()) && !x.disabled); if (!b) return false; b.scrollIntoView({block: 'center'}); return true; }, re);
    if (!found) return null;
    await sleep(300);
    return p.evaluate(s => { const b = [...document.querySelectorAll('.sp-panel button, .st-button')].find(x => new RegExp(s, 'i').test(x.textContent.trim()) && !x.disabled); const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }, re);
  };
  const fails = [];
  const check = (ok, what) => { log((ok ? 'ok   ' : 'FAIL ') + what); if (!ok) fails.push(what); };

  await tap(await button(u.page, '^Scene 1'));
  let v = await view();
  check(flat(v.table).some(i => i.attributes?.scene === '1'), 'Scene 1 from the panel loads the map');
  await tap(await button(u.page, 'Dragon'));
  v = await view();
  check(flat(v.table).some(i => i.attributes?.monster === '1'), 'Dragon from the panel adds a monster');
  await sleep(1500);
  const drawn = await u.page.evaluate(() => [...document.querySelectorAll('.st-item:not(.st-hidden) > .st-body')].length);
  const cards = await u.page.evaluate(() => [...document.querySelectorAll('.st-charcard')].map(c => c.textContent.trim()));
  check(cards.length >= 3, `character cards ${JSON.stringify(cards)} (drawn ${drawn})`);
  await shot(u, 'dnd-' + tag + '-scene');

  const hero = flat(v.table).find(i => i.attributes?.char === '1' && i.attributes.owner === seats[1].id);
  const at = await itemAt(u.page, hero.id);
  check(!!at, 'the hero in the tray can be pressed');
  await tap(at);
  v = await view();
  check(v.attributes.selectedItem === hero.id, 'pressing the hero selects it');
  check(await u.page.evaluate(() => /Selected/.test(document.querySelector('.sp-panel')?.textContent || '')), 'the panel shows the selected hero');
  // a spot of the map: a third of the way from its middle towards its far-left corner
  const scene = flat(v.table).find(i => i.attributes?.scene === '1');
  const spot = await u.page.evaluate(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); const r = b.getBoundingClientRect(); return { x: r.left + r.width * 0.4, y: r.top + r.height * 0.45 }; }, scene.id);
  await tap(spot);
  v = await view();
  const moved = flat(v.table).find(i => i.id === hero.id);
  check(moved && moved.position.z < 15, `the hero is dropped on the map at (${moved?.position.x.toFixed(1)}, ${moved?.position.z.toFixed(1)})`);
  const back = await u.page.evaluate(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.bottom }; }, hero.id);
  check(Math.hypot(back.x - spot.x, back.y - spot.y) < 40, `it stands where the screen was pressed (feet ${back.x.toFixed(0)},${back.y.toFixed(0)}; pressed ${spot.x.toFixed(0)},${spot.y.toFixed(0)})`);

  // ask the player to roll a d20
  const sel = await u.page.evaluate(() => { const s = [...document.querySelectorAll('.sp-panel select')].find(x => /Roll a die/.test(x.textContent)); if (!s) return false; s.id = 'dnd-die'; return true; });
  check(sel, 'the panel has the roll-a-die list');
  if (sel) { await u.page.select('#dnd-die', '20'); await sleep(1200); }
  v = await view();
  if (solo) {
    const r = flat(v.table).find(i => i.id === hero.id)?.attributes?.rolls || '';
    check(/^d20:\d+$/.test(r), 'the bot rolled a d20 at once: ' + r);
    await sleep(800);
    const c = await u.page.evaluate(i => document.querySelector(`.st-item[data-id="${i}"] .st-charcard`)?.textContent.trim(), hero.id);
    check(c && c.endsWith(r.split(':')[1]), 'the hero card shows it: ' + c);
    await shot(u, 'dnd-' + tag + '-dm');
    await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
    log(fails.length ? fails.length + ' failed' : 'all passed');
    await stop();
    process.exit(0);
  }
  check(v.attributes['roll:' + seats[1].id] === '20', 'the player is asked to roll a d20');

  const p = await user(pname, w, h, mob, 1);
  await p.page.goto(BASE + '/game-play/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(3000);
  check(await p.page.evaluate(() => /DM asks you to roll/.test(document.querySelector('.sp-panel')?.textContent || '')), 'the player sees the roll panel');
  check(await p.page.evaluate(() => document.querySelectorAll('.st-seat').length === 0), 'no names at the seats (a game with no seated figures)');
  await shot(p, 'dnd-' + tag + '-player');
  const rb = await button(p.page, 'Roll d20');
  if (mob) await p.page.touchscreen.tap(rb.x, rb.y); else await p.page.mouse.click(rb.x, rb.y);
  await sleep(1500);
  v = await view();
  const rolled = flat(v.table).find(i => i.id === hero.id)?.attributes?.rolls || '';
  check(/^d20:\d+$/.test(rolled), 'the roll is on the hero: ' + rolled);
  await sleep(800);
  const card = await u.page.evaluate(i => document.querySelector(`.st-item[data-id="${i}"] .st-charcard`)?.textContent.trim(), hero.id);
  check(card && card.endsWith(rolled.split(':')[1]), 'the hero card shows it: ' + card);
  check(await p.page.evaluate(() => !document.querySelector('.sp-panel')), 'the roll panel is gone after the roll');
  await shot(u, 'dnd-' + tag + '-dm');
  await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  log(fails.length ? fails.length + ' failed' : 'all passed');
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
