// Small World in the stage view, played by pressing on the screen: take a combo in the panel, conquer green markers,
// Done conquering, End turn; the bot plays between. node sw.js [desk|phone] [turns]
const { BASE, start, user, has, shot, stop, sleep } = require('./ui-lib');
const tag = process.argv[2] || 'desk', turns = +(process.argv[3] || 3);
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
  const name = process.env.STAGE_USER || 'SW_' + tag;
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'SMALL_WORLD' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[1].id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: g.id }, me.token);
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, 0);
  await u.page.evaluate(() => localStorage.setItem('mgx.confirmMoves', '0'));
  await u.page.goto(BASE + '/game-play/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(2500);
  const mySeat = seats[0].id;
  const view = () => api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
  const tap = async at => { if (!at) return false; if (mob) await u.page.touchscreen.tap(at.x, at.y); else await u.page.mouse.click(at.x, at.y); await sleep(1200); return true; };
  const itemAt = id => u.page.evaluate(i => { const b = document.querySelector(`.st-item[data-id="${i}"] > .st-body`); if (!b) return null; const r = b.getBoundingClientRect(); const x = r.left + r.width / 2, y = r.top + r.height / 2; return document.elementsFromPoint(x, y).some(e => e.closest('.st-click')?.dataset.id === i) ? { x, y } : null; }, id);   // a stack on it does not stop the press: the stage looks through what is not clickable
  // a panel button: scrolled into view first (the panel scrolls), then pressed where it is
  const button = async re => {
    const found = await u.page.evaluate(s => { const b = [...document.querySelectorAll('.sp-panel button, .st-button')].find(x => new RegExp(s, 'i').test(x.textContent.trim()) && !x.disabled); if (!b) return false; b.scrollIntoView({block: 'center'}); return true; }, re);
    if (!found) return null;
    await sleep(300);
    return u.page.evaluate(s => { const b = [...document.querySelectorAll('.sp-panel button, .st-button')].find(x => new RegExp(s, 'i').test(x.textContent.trim()) && !x.disabled); const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }, re);
  };
  let shots = 0;
  for (let t = 0; t < turns; t++) {
    for (let i = 0; i < 60 && (await view()).attributes['act:' + mySeat] !== '1'; i++) await sleep(500);
    let v = await view();
    if (v.attributes.over) { log('game over'); break; }
    const steps = [];
    for (let k = 0; k < 14 && v.attributes['act:' + mySeat] === '1'; k++) {
      const phase = v.attributes.phase;
      if (phase === 'pick') { steps.push('take a combo'); await tap(await button('^Take \\(free\\)')); }
      else if (phase === 'conquer') {
        const mk = flat(v.table).filter(i => i.attributes?.marker === '1' && i.attributes.tint === '0x22c55e' && (i.clickActions || {})[mySeat]);
        let at = null;
        for (const m of mk) { at = await itemAt(m.id); if (at) break; }
        if (at && steps.filter(s => s === 'conquer').length < 4) { steps.push('conquer'); await tap(at); }
        else { steps.push('done conquering'); await tap(await button('^Done conquering')); }
      } else if (phase === 'redeploy') { steps.push('end turn'); await tap(await button('^End turn')); }
      else { steps.push('phase ' + phase); break; }
      if (shots++ === 1) await shot(u, 'sw-' + tag + '-play');
      v = await view();
    }
    log(`turn ${t}: ${steps.join(', ')}; my coins ${v.attributes['coins:' + mySeat]}; now "${await u.page.evaluate(() => document.querySelector('.mg-now')?.textContent.trim())}"`);
  }
  log('score "' + await u.page.evaluate(() => document.querySelector('.mg-score')?.textContent.trim()) + '"');
  await shot(u, 'sw-' + tag + '-end');
  await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
