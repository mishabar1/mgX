// Catan in the stage view, played by pressing on the screen: setup (a corner, a side), ROLL, END TURN, and any panel
// that comes up (a 7: the discard; whom to rob). node catan.js [desk|phone] [moves]
const { BASE, start, user, has, shot, stop, sleep } = require('./ui-lib');
const tag = process.argv[2] || 'desk', moves = +(process.argv[3] || 24);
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
  const name = process.env.STAGE_USER || 'Catan_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'CATAN' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  for (const s of seats.slice(1, 3)) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: s.id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: g.id }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, 0);
  await u.page.evaluate(() => localStorage.setItem('mgx.confirmMoves', '0'));
  await u.page.goto(BASE + '/game-play/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(2500);
  const mySeat = seats[0].id;
  const view = () => api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
  const tap = async at => { if (!at) return false; if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); await sleep(1300); return true; };
  const itemAt = id => u.page.evaluate(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); if (!b) return null; const r = b.getBoundingClientRect(); const x = r.left + r.width / 2, y = r.top + r.height / 2; return document.elementFromPoint(x, y)?.closest('.st-item')?.dataset.id === i ? { x, y } : null; }, id);
  const button = re => u.page.evaluate(s => { const b = [...document.querySelectorAll('.st-button, .sp-btn, .sp-panel button')].find(x => new RegExp(s).test(x.textContent.trim()) && !x.disabled); if (!b) return null; const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }, re);
  const done = {};
  let panels = 0;
  for (let k = 0; k < moves; k++) {
    for (let i = 0; i < 40 && (await view()).attributes['act:' + mySeat] !== '1'; i++) await sleep(400);
    const v = await view();
    if (v.attributes.over) { log('game over: ' + v.attributes.result); break; }
    const phase = v.attributes.phase, now = v.attributes['now:' + mySeat];
    const mine = flat(v.table).filter(i => (i.clickActions || {})[mySeat]);
    let did = '';
    if (await u.page.evaluate(() => !!document.querySelector('.sp-panel'))) {
      panels++;
      if (panels === 1) {
        await sleep(600);
        const info = await u.page.evaluate(() => { const p = document.querySelector('.sp-panel'), s = document.querySelector('.st-scene'); const pr = p.getBoundingClientRect(), sr = s.getBoundingClientRect(); return { dock: p.dataset.dock, panel: [pr.left, pr.top, pr.right, pr.bottom].map(Math.round), scene: [sr.left, sr.top, sr.right, sr.bottom].map(Math.round) }; });
        log('the panel: ' + JSON.stringify(info) + '; the scene clear of it: ' + (info.dock === 'sheet' ? info.scene[3] <= info.panel[1] : info.scene[2] <= info.panel[0]));
        await shot(u, 'catan-' + tag + '-panel');
      }
      // the panel: tick what a discard needs, then its button; or the first button (whom to rob, ...)
      const need = await u.page.evaluate(() => { const b = document.querySelector('.sp-checks .sp-btn'); const m = b?.textContent.match(/\/(\d+)\)/); return m ? +m[1] : 0; });
      for (let i = 0; i < need; i++) await u.page.evaluate(n => document.querySelectorAll('.sp-checks input')[n]?.click(), i);
      await sleep(300);
      did = 'panel ' + (await u.page.evaluate(() => document.querySelector('.sp-title')?.textContent)) + (need ? `, ticked ${need}` : '');
      await tap(await button('.'));
    } else if (phase === 'setup') {
      const key = v.attributes.setupstep === 's' ? 'corner' : 'edge';
      for (const it of mine.filter(i => i.attributes?.[key])) { const at = await itemAt(it.id); if (at) { await tap(at); did = 'a ' + key; break; } }
    } else if (phase === 'roll') { did = 'ROLL'; await tap(await button('ROLL')); }
    else if (phase === 'robber') {
      for (const it of mine.filter(i => i.attributes?.hex)) { const at = await itemAt(it.id); if (at) { await tap(at); did = 'the robber'; break; } }
    } else if (phase === 'main') { did = 'END TURN'; await tap(await button('END TURN')); }
    else did = 'nothing for phase ' + phase;
    done[phase] = (done[phase] || 0) + 1;
    const v2 = await view();
    log(`${k}: ${phase} "${now}" -> ${did}; then ${v2.attributes.phase}, my resources ${v2.attributes['res:' + mySeat]}`);
    if (k === 2) await shot(u, 'catan-' + tag + '-setup');
  }
  log('phases I acted in: ' + JSON.stringify(done) + '; panels ' + panels + '; score "' + await u.page.evaluate(() => document.querySelector('.mg-score')?.textContent.trim()) + '"');
  await shot(u, 'catan-' + tag + '-end');
  await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
