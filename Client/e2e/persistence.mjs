// MGx persistence test: what is on disk must survive a server restart.
// Unlike e2e.mjs this one starts and stops the server itself, on its own port and database:
//   cd Client && npm run e2e:persistence        (build the server first: dotnet build MG.Server.csproj)
import { createRequire } from 'module';
import { spawn } from 'child_process';
import { DatabaseSync } from 'node:sqlite';
import fs from 'fs'; import os from 'os'; import path from 'path'; import { fileURLToPath } from 'url';
const require = createRequire(import.meta.url);
const signalR = require('@microsoft/signalr');

const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const DLL = process.env.MGX_SERVER_DLL || path.join(repo, 'bin', 'Debug', 'net11.0', 'MG.Server.dll');
const BASE = 'http://127.0.0.1:5198';
const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'mgx-persist-'));
const dbFile = path.join(dir, 'store.db');
const sleep = ms => new Promise(r => setTimeout(r, ms));

let pass = 0, fail = 0;
function ok(name, cond, detail = '') {
  if (cond) { pass++; console.log(`  PASS  ${name}`); }
  else { fail++; console.log(`  FAIL  ${name}${detail ? '\n          -> ' + detail : ''}`); }
}

async function api(p, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const text = await r.text();
  let json = null; try { json = text ? JSON.parse(text) : null; } catch {}
  return json;
}

let server = null;
async function startServer() {
  server = spawn('dotnet', [DLL, '--urls', BASE], {
    cwd: repo, stdio: 'ignore',
    env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Production', ConnectionStrings__DefaultConnection: `Data Source=${dbFile}` },
  });
  for (let i = 0; i < 60; i++) {
    try { if ((await fetch(BASE + '/api/Game/GameTypes')).ok) return; } catch {}
    await sleep(250);
  }
  throw new Error('server did not start: ' + DLL);
}
async function stopServer() {
  const done = new Promise(r => server.once('exit', r));
  server.kill();
  await done;
}

const login = async name => api('/api/User/Login', 'POST', { name });
const game = (id, token) => api(`/api/Game/GetGameByID?GameId=${id}`, 'GET', null, token);
const list = async () => (await api('/api/Game/GetGamesList')).map(g => g.id);
const create = async (u, gameType) => (await api('/api/Game/CreateGame', 'POST', { userId: u.user.id, gameType }, u.token)).id;
// The first item that offers this seat a click action.
function firstMove(g, seatId) {
  let found = null;
  const walk = it => { if (!it || found) return; const a = (it.clickActions || {})[seatId] ?? (it.clickActions || {})['']; if (a) found = { itemId: it.id, actionId: a }; (it.items || []).forEach(walk); };
  walk(g.table);
  return found;
}
// What a restart must bring back unchanged.
const stateOf = g => JSON.stringify([g.gameStatus, g.currentTurnId, g.attributes, g.table, g.players.map(p => [p.id, p.type, p.user?.id])]);
const storedKeys = () => { const db = new DatabaseSync(dbFile, { readOnly: true }); const keys = db.prepare('SELECT Key FROM Store ORDER BY rowid').all().map(r => r.Key); db.close(); return keys; };

async function main() {
  await startServer();
  const alice = await login('P_Alice');
  const ttt = await create(alice, 'TIK_TAK_TOE'), chess = await create(alice, 'CHESS'), durak = await create(alice, 'DURAK');

  // Two human seats (both alice), so nothing moves by itself while the server is down.
  const seats = (await game(ttt, alice.token)).players.map(p => p.id);
  for (const s of seats) await api('/api/Game/JoinGame', 'POST', { gameId: ttt, playerId: s, user: alice.user, type: 'HUMAN' }, alice.token);
  await api('/api/Game/StartGame', 'POST', { gameId: ttt }, alice.token);

  const hub = new signalR.HubConnectionBuilder().withUrl(BASE + '/notifications', { accessTokenFactory: () => alice.token }).configureLogging(signalR.LogLevel.None).build();
  await hub.start();
  const started = await game(ttt, alice.token);
  const mover = started.currentTurnId || seats[0];
  const move = firstMove(started, mover);
  await hub.invoke('ExecuteAction', { gameId: ttt, playerId: mover, itemId: move.itemId, actionId: move.actionId, dragTargetItemId: null, point: null });
  await sleep(500);
  await hub.stop();

  await api('/api/Game/DeleteGame', 'POST', { gameId: chess }, alice.token);

  const before = await game(ttt, alice.token);
  ok('a move changed the game before the restart', stateOf(before) !== stateOf(started));
  ok('the store has one row for the users and one per game', JSON.stringify(storedKeys()) === JSON.stringify(['users', 'game:' + ttt, 'game:' + durak]), storedKeys().join(', '));

  await stopServer();
  await startServer();

  const again = await login('P_Alice');
  ok('the user is still known after the restart', again.user.id === alice.user.id);
  ok('the games come back in the order they were created, without the deleted one',
     JSON.stringify(await list()) === JSON.stringify([ttt, durak]), (await list()).join(', '));
  const after = await game(ttt, again.token);
  ok('the game in play comes back exactly as it was', stateOf(after) === stateOf(before));

  // A game that came back from disk must still be playable, and its new state stored.
  const hub2 = new signalR.HubConnectionBuilder().withUrl(BASE + '/notifications', { accessTokenFactory: () => again.token }).configureLogging(signalR.LogLevel.None).build();
  await hub2.start();
  const mover2 = after.currentTurnId || seats[1];
  const move2 = firstMove(after, mover2);
  await hub2.invoke('ExecuteAction', { gameId: ttt, playerId: mover2, itemId: move2.itemId, actionId: move2.actionId, dragTargetItemId: null, point: null });
  await sleep(500);
  await hub2.stop();
  const moved = await game(ttt, again.token);
  ok('the restored game accepts the next move', stateOf(moved) !== stateOf(after));

  // play Tic-Tac-Toe to its end, then "delete finished" takes it and leaves the Durak table that has not started
  const hub3 = new signalR.HubConnectionBuilder().withUrl(BASE + '/notifications', { accessTokenFactory: () => again.token }).configureLogging(signalR.LogLevel.None).build();
  await hub3.start();
  for (let i = 0; i < 9; i++) {
    const g = await game(ttt, again.token);
    if (String(g.gameStatus) === 'ENDED') break;
    const m = firstMove(g, g.currentTurnId);
    await hub3.invoke('ExecuteAction', { gameId: ttt, playerId: g.currentTurnId, itemId: m.itemId, actionId: m.actionId, dragTargetItemId: null, point: null });
    await sleep(400);
  }
  await hub3.stop();
  ok('Tic-Tac-Toe was played to its end', String((await game(ttt, again.token)).gameStatus) === 'ENDED');
  await api('/api/Game/DeleteFinishedGames', 'POST', {}, again.token);
  ok('"delete finished" removes the finished game and its row, and keeps the table that has not started',
     JSON.stringify(await list()) === JSON.stringify([durak]) && JSON.stringify(storedKeys()) === JSON.stringify(['users', 'game:' + durak]), storedKeys().join(', '));
  await api('/api/Game/DeleteGame', 'POST', { gameId: durak }, again.token);

  await stopServer();
  await startServer();
  ok('and they stay deleted after a restart', (await list()).length === 0);
  await stopServer();
}

main().catch(async e => { fail++; console.log('  FAIL  harness: ' + (e?.stack || e)); try { await stopServer(); } catch {} })
  .finally(() => {
    try { fs.rmSync(dir, { recursive: true, force: true }); } catch {}
    console.log(`\n================  ${pass} passed, ${fail} failed  ================`);
    process.exit(fail ? 1 : 0);
  });
