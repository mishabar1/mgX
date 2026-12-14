// Tic-Tac-Toe on a phone in the stage: me and a bot, a few moves by tapping, then a shot from the seat and from above;
// logs every drawn piece (its picture and its box on the screen).
const { BASE, start, user, shot, stop, sleep } = require('./ui-lib');
async function api(p, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const t = await r.text();
  try { return t ? JSON.parse(t) : null; } catch { return t; }
}
(async () => {
  await start();
  const name = process.env.STAGE_USER || 'Ttt_phone';
  const me = await api('/api/User/Login', 'POST', { name });
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'TIK_TAK_TOE' }, me.token);
  const seats = (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token)).players;
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[1].id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: g.id }, me.token);
  const u = await user(name, 390, 844, true, 0);
  await u.page.evaluate(() => localStorage.setItem('mgx.confirmMoves', '0'));
  await u.page.goto(BASE + '/game-play/' + g.id, { waitUntil: 'networkidle2' });
  await sleep(2500);
  for (let i = 0; i < 2; i++) {
    const at = await u.page.evaluate(() => { const c = [...document.querySelectorAll('.st-click .st-body')]; const b = c[Math.floor(c.length / 2)]; if (!b) return null; const r = b.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; });
    if (at) await u.page.touchscreen.tap(at.x, at.y);
    await sleep(2500);
  }
  const pieces = () => u.page.evaluate(() => [...document.querySelectorAll('.st-item:not(.st-hidden) > .st-body')].map(b => {
    const r = b.getBoundingClientRect(); const img = b.querySelector('img') || b;
    return `${b.className.replace('st-body ', '')} ${(getComputedStyle(img).backgroundImage || img.src || '').slice(-40)} ${[r.left, r.top, r.width, r.height].map(Math.round)}`;
  }).filter(s => !/st-token/.test(s)));
  console.log('seat:\n' + (await pieces()).join('\n'));
  await shot(u, 'ttt-seat');
  await u.page.evaluate(() => [...document.querySelectorAll('button')].find(b => /Above/.test(b.textContent))?.click());
  await sleep(1500);
  console.log('above:\n' + (await pieces()).join('\n'));
  await shot(u, 'ttt-above');
  await u.page.evaluate(() => document.querySelector('.st-gear')?.click());
  await sleep(600);
  const tvBtn = await u.page.evaluate(() => [...document.querySelectorAll('.st-settings.open button')].map(b => b.textContent.trim()).join(' | '));
  console.log('settings: ' + tvBtn);
  await u.page.evaluate(() => document.querySelector('.st-tv')?.click());
  await sleep(900);
  console.log('tv sheet open: ' + await u.page.evaluate(() => !!document.querySelector('app-tv-sheet')));
  await shot(u, 'ttt-tv');
  await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
