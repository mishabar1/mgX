// Small World (2D) on a phone or a desktop: me and bots, played by tapping the screen - a combo from the sheet, regions
// with a cost badge to conquer, a region's sheet now and then (more than one thing to do there), Done conquering, End
// turn, my tokens back after a loss, the Diplomat's ally, decline now and then - until the end or N of my turns.
// node sw.js [players] [phone|desk] [turns] [lang 0 en|1 ru|2 he]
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
  const name = process.env.STAGE_USER || 'Sw_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'SMALL_WORLD' }, me.token);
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
    e.scrollIntoView({ block: 'nearest' });
    const r = e.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  }, sel, how);
  const tap = async (sel, how) => { const at = await centre(sel, how); if (!at) return false; await tapAt(at); await sleep(700); return true; };
  const state = async () => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token));
  const sheet = '.ui-pop.open .ui-sheet';
  const mineNow = () => u.page.evaluate(() => !!document.querySelector('.sw-now.mine'));
  const btnText = () => u.page.evaluate(() => [...document.querySelectorAll('.sw-btns .ui-btn')].map(b => b.textContent.trim()));

  await shot(u, 'sw-' + tag + '-room');
  log('start tapped ' + await tap('button.ui-btn.primary', 'first'));
  await sleep(2500);
  let v = await state();
  const others = seats.slice(1, players).map(s => s.id);
  log(`status ${v.gameStatus}, others' coins hidden from me: ${others.every(s => v.attributes['coins:' + s] === undefined)}, mine ${v.attributes['coins:' + seats[0].id]}`);
  await shot(u, 'sw-' + tag + '-start');

  const seen = new Set();
  let mine = 0, wasMine = false, conquests = 0, lastEv = '';
  const see = async (k, wait = 0) => { if (seen.has(k)) return; seen.add(k); if (wait) await sleep(wait); await shot(u, 'sw-' + tag + '-' + k); };
  for (let i = 0; i < 2500 && mine <= turns; i++) {
    v = await state();
    if (v.attributes.over) break;
    if (v.attributes.ev !== lastEv) {
      lastEv = v.attributes.ev;
      const kinds = (v.attributes.evs || '').split(';').map(e => e.split('|')[0]).filter(Boolean);
      for (const k of kinds) if (['die', 'dragon', 'convert', 'decline', 'ally'].includes(k)) await see('ev-' + k, 300);
    }
    if (!await mineNow()) { wasMine = false; await sleep(400); continue; }
    const phase = v.attributes.phase;
    if (!wasMine && phase !== 'retreat') { mine++; conquests = 0; }
    wasMine = true;
    if (phase === 'pick') {
      await tap('.sw-btns .ui-btn.primary', 'first');
      await see('combos', 300);
      if (!await tap(sheet + ' .sw-take')) await tap(sheet + ' .ui-close', 'first');
    } else if (phase === 'conquer' || phase === 'ghoul') {
      if (phase === 'ghoul') await see('ghoul');
      const btns = await btnText();
      // now and then: decline (an old race, before the first conquest)
      if (phase === 'conquer' && conquests === 0 && +v.attributes.round >= 4 && Math.random() < 0.25 && btns.length > 1 && await tap('.sw-btns .ui-btn:not(.primary)', 'first')) {
        if (/(Decline|Упадок|דעיכה)/.test(btns.join())) { await see('declined', 400); continue; }
      }
      if (conquests < 6 && await centre('button.sw-rg.act:not(.more)')) {
        await see('conquer');
        await tap('button.sw-rg.act:not(.more)'); conquests++;
      } else if (conquests < 6 && Math.random() < 0.5 && await tap('button.sw-rg.act.more')) {
        await see('region-sheet', 300);
        if (!await tap(sheet + ' .ui-btn.primary')) await tap(sheet + ' .ui-close', 'first');
        conquests++;
      } else await tap('.sw-btns .ui-btn.primary', 'first');
    } else if (phase === 'redeploy' || phase === 'gredeploy') {
      await see('redeploy');
      if (Math.random() < 0.3 && await tap('button.sw-rg.act.more')) { await see('redeploy-sheet', 300); await tap(sheet + ' .ui-btn', 'first'); await tap(sheet + ' .ui-close', 'first'); }
      await tap('.sw-btns .ui-btn.primary', 'first');
    } else if (phase === 'retreat') {
      await see('retreat');
      await tap('button.sw-rg.act');
    } else if (phase === 'diplomat') {
      await see('diplomat');
      await tap('.sw-force .ui-btn.primary', 'first');
    } else await sleep(400);
    await sleep(300);
  }
  v = await state();
  log(`my turns ${mine}; seen: ${[...seen]}; over ${!!v.attributes.over}; round ${v.attributes.round}; coins ${seats.slice(0, players).map(s => v.attributes['coins:' + s.id]).join(',')}`);
  await sleep(800);
  await shot(u, 'sw-' + tag + '-end');
  if (!process.env.KEEP) await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  else log('kept game ' + g.id);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
