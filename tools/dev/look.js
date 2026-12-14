// A 3D game in the stage view, me and bots: what is drawn, what is missing, a shot on a desktop and a phone.
// node look.js SPLENDOR [players] [desk,phone]
const { BASE, start, user, has, shot, stop, sleep } = require('./ui-lib');
const type = process.argv[2], players = +(process.argv[3] || 2), screens = (process.argv[4] || 'desk,phone').split(',');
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
  const name = process.env.STAGE_USER || 'Look_' + type.slice(0, 6);
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: type }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  for (let i = 1; i < players; i++) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[i].id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: g.id }, me.token);
  const sizes = { desk: [1280, 800, false], phone: [390, 844, true], wide: [1920, 1080, false] };
  for (const tag of screens) {
    const [w, h, mob] = sizes[tag];
    const u = await user(name, w, h, mob, 0);
    await u.page.goto(BASE + '/game-play/' + g.id + (process.env.VIEW3D ? '?view=3d' : ''), { waitUntil: 'networkidle2' });
    for (let i = 0; i < 40 && !process.env.VIEW3D && !(await has(u, '.st-world .st-item .st-body')); i++) await sleep(250);
    if (process.env.VIEW3D) await sleep(5000);
    await sleep(2500);
    const info = await u.page.evaluate(() => {
      const items = [...document.querySelectorAll('.st-item')];
      const empty = items.filter(i => !i.classList.contains('st-hidden') && !i.querySelector(':scope > .st-body')).length;
      const vis = [...document.querySelectorAll('.st-item:not(.st-hidden) > .st-body')];
      const off = vis.filter(b => { const r = b.getBoundingClientRect(); return r.width > 0 && (r.right < 0 || r.left > innerWidth || r.bottom < 0 || r.top > innerHeight); }).length;
      return { url: location.pathname, items: items.length, drawn: vis.length, empty, off, click: document.querySelectorAll('.st-click').length,
        now: document.querySelector('.mg-now')?.textContent.trim(), buttons: [...document.querySelectorAll('.st-button')].map(b => b.textContent.trim()) };
    });
    log(`${type}-${tag}: ${info.url.replace(g.id, '<id>')}; items ${info.items}, drawn ${info.drawn}, items with nothing drawn ${info.empty}, off the screen ${info.off}, clickable ${info.click}; buttons ${JSON.stringify(info.buttons)}; now "${info.now}"`);
    await shot(u, 'look-' + type.toLowerCase() + '-' + tag + (process.env.VIEW3D ? '-3d' : ''));
  }
  if (!process.env.KEEP) await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  else log('game ' + g.id);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
