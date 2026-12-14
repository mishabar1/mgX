// The touch-free TV on screen: a 1920x1080 screen becomes a TV; a host on a phone adds it to a 3D table, starts the
// game (the TV follows), moves it to a 2D table (TV_2D, default CARCASSONNE), starts that, and takes it off.
// Nothing is pressed on the TV.
const { BASE, start, user, shot, stop, sleep } = require('./ui-lib');
async function api(p, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const t = await r.text();
  try { return t ? JSON.parse(t) : null; } catch { return t; }
}
const log = m => console.log(m);
(async () => {
  await start();
  const tv = await user('TV_Screen', +(process.env.TV_W || 1920), +(process.env.TV_H || 1080), false, 0);
  await tv.page.evaluate(() => localStorage.clear());
  await tv.page.goto(BASE + '/home', { waitUntil: 'networkidle2' });
  await sleep(500);
  await tv.page.click('.tv-login');
  await sleep(2500);
  const tvName = await tv.page.evaluate(() => document.querySelector('.tv-name')?.textContent?.trim());
  log(`the TV waits on its own screen: ${tv.page.url().replace(BASE, '')}, named "${tvName}"`);
  await shot(tv, 'tv-waiting');
  // what a TV offers to touch, and whether it scrolls
  const touchable = () => tv.page.evaluate(() => {
    const vis = e => e.offsetParent !== null && getComputedStyle(e).visibility !== 'hidden';
    const n = [...document.querySelectorAll('button, .ui-btn, .ui-tool, a, input')].filter(vis).filter(e => !e.classList.contains('tv-out')).length;
    const p = document.querySelector('.ui-page') || document.scrollingElement;
    return `buttons ${n}, scroll ${Math.max(0, p.scrollHeight - p.clientHeight)}px`;
  });

  const host = await user(process.env.STAGE_USER || 'TV_Host', 390, 844, true, 0);
  const me = await api('/api/User/Login', 'POST', { name: host.name });
  const add = async () => {   // the host's sheet: show this table on that TV
    await host.page.waitForSelector('.tv-row', { timeout: 8000 });
    await sleep(300);
    await shot(host, 'tv-sheet');
    await host.page.evaluate(n => [...document.querySelectorAll('.tv-row')].find(r => r.textContent.includes(n)).querySelector('.tv-show').click(), tvName);
    await sleep(2500);
  };
  const table3d = (await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: 'DND' }, me.token)).id;   // a 3D game with a stage view
  await host.page.goto(BASE + '/game-setup/' + table3d, { waitUntil: 'networkidle2' });
  await sleep(800);
  await host.page.click('.add-tv');
  await add();
  log(`3D room: the TV went to ${tv.page.url().replace(BASE, '').replace(table3d, '<3d>')}; ${await touchable()}`);
  await shot(tv, 'tv-room3d');
  const seats = (await api('/api/Game/GetGameByID?GameId=' + table3d, 'GET', null, me.token)).players;
  await api('/api/Game/JoinGame', 'POST', { gameId: table3d, playerId: seats[0].id, user: me.user, type: 'HUMAN' }, me.token);
  for (const s of seats.slice(1, 3)) await api('/api/Game/JoinGame', 'POST', { gameId: table3d, playerId: s.id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: table3d }, me.token);
  await sleep(4000);
  log(`the game started: the TV followed to ${tv.page.url().replace(BASE, '').replace(table3d, '<3d>')}; ${await touchable()}`);
  await shot(tv, 'tv-stage');

  const type2d = process.env.TV_2D || 'CARCASSONNE';
  const res = (await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType: type2d }, me.token)).id;
  await host.page.goto(BASE + '/game-2d/' + res, { waitUntil: 'networkidle2' });
  await sleep(1200);
  await host.page.evaluate(() => [...document.querySelectorAll('.ui-tool')].find(b => /TV/.test(b.textContent)).click());
  await add();
  log(`2D room: the TV moved to ${tv.page.url().replace(BASE, '').replace(res, '<2d>')}; ${await touchable()}`);
  await shot(tv, 'tv-room2d');
  const rs = (await api('/api/Game/GetGameByID?GameId=' + res, 'GET', null, me.token)).players;
  // bots in the free seats: five for The Resistance, else three (or as many seats as there are) - every 2D game's minimum
  for (const s of rs.filter(p => p.type === 'EMPTY_SEAT').slice(0, type2d === 'RESISTANCE' ? 5 : 3)) await api('/api/Game/JoinGame', 'POST', { gameId: res, playerId: s.id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: res }, me.token);
  await sleep(12000);   // the bots lay some tiles
  const st = (await api('/api/Game/GetGameByID?GameId=' + res, 'GET', null, me.token)).gameStatus;
  log(`the 2D game ${st === 'PLAY' ? 'started' : 'DID NOT START (' + st + ')'}: ${tv.page.url().replace(BASE, '').replace(res, '<2d>')}; ${await touchable()}`);
  await shot(tv, 'tv-2d');
  // the host takes it off
  await host.page.evaluate(() => [...document.querySelectorAll('.ui-tool')].find(b => /TV/.test(b.textContent))?.click());
  await sleep(800);
  if (!(await host.page.$('.tv-row'))) {   // the game runs: the waiting room's tools are gone, so the 3D room's sheet does it
    await host.page.goto(BASE + '/game-setup/' + table3d, { waitUntil: 'networkidle2' }); await sleep(800);
    await host.page.click('.add-tv');
  }
  await host.page.waitForSelector('.tv-row');
  await host.page.evaluate(n => [...document.querySelectorAll('.tv-row')].find(r => r.textContent.includes(n)).querySelector('.tv-show').click(), tvName);
  await sleep(2500);
  log(`taken off: the TV is at ${tv.page.url().replace(BASE, '')}`);
  for (const id of [table3d, res]) await api('/api/Game/DeleteGame', 'POST', { gameId: id }, me.token);
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
