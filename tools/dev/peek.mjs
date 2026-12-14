// Read (only) one game on prod and list its pieces: asset, where, who may see it. node peek.mjs <gameId>
const BASE = 'https://mg.mishabar.com';
const api = async (p, method = 'GET', body = null, token = null) => {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  return r.json();
};
const me = await api('/api/User/Login', 'POST', { name: 'E2E_Claude' });
const g = await api('/api/Game/GetGameByID?GameId=' + process.argv[2], 'GET', null, me.token);
console.log('status', g.gameStatus, 'stage', g.stage, 'turn', g.attributes?.turn);
console.log('players', g.players.map(p => `${p.type}:${p.user?.name || ''}:${p.attributes?.type}`).join(' | '));
const walk = (l, d = 0) => { for (const it of l || []) { if (it.attributes?.cell !== '1') console.log(' '.repeat(d) + `${it.asset} ${JSON.stringify(it.attributes)} vis=${JSON.stringify(it.visible)} pos=${it.position.x},${it.position.y},${it.position.z} scale=${it.scale.x}`); walk(it.items, d + 1); } };
walk(g.table?.items);
for (const [k, a] of Object.entries(g.assets || {})) console.log('asset', k, a.type, a.frontURL || a.url || '');
