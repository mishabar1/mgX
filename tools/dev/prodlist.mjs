// The games on prod, and (with "clean") delete only the test games that E2E_Claude itself created.
const BASE = 'https://mg.mishabar.com';
async function api(p, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const t = await r.text();
  try { return t ? JSON.parse(t) : null; } catch { return t; }
}
const me = await api('/api/User/Login', 'POST', { name: 'E2E_Claude' });
const list = await api('/api/Game/GetGamesList', 'GET', null, me.token);
console.log('games: ' + list.length);
for (const g of list) console.log(`  ${g.gameType} ${g.gameStatus} ${g.creatorId === me.user.id ? 'MINE' : 'not mine'} ${g.id}`);
if (process.argv[2] === 'clean')
  for (const g of list.filter(g => g.creatorId === me.user.id)) {
    await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token);
    console.log('deleted my test game ' + g.id);
  }
