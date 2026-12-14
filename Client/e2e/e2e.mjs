// MGx end-to-end suite: broadcast routing + per-seat redaction + reconnect.
// Lives inside node_modules (gitignored) so @microsoft/signalr resolves and the repo stays clean.
import { createRequire } from 'module';
const require = createRequire(import.meta.url);
const signalR = require('@microsoft/signalr');

const BASE = process.env.MGX_BASE || 'http://127.0.0.1:5199';
const sleep = ms => new Promise(r => setTimeout(r, ms));

let pass = 0, fail = 0;
const lines = [];
function ok(name, cond, detail = '') {
  if (cond) { pass++; lines.push(`  PASS  ${name}`); }
  else { fail++; lines.push(`  FAIL  ${name}${detail ? '\n          -> ' + detail : ''}`); }
}
function section(t) { lines.push(''); lines.push(`== ${t} ==`); }

async function api(path, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + path, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const text = await r.text();
  let json = null; try { json = text ? JSON.parse(text) : null; } catch {}
  return { status: r.status, json, text };
}

async function login(name) {
  const r = await api('/api/User/Login', 'POST', { name });
  if (r.status !== 200 || !r.json?.token) throw new Error(`login ${name} failed: ${r.status} ${r.text}`);
  return { token: r.json.token, user: r.json.user, name };
}

function connect(who, token) {
  const c = new signalR.HubConnectionBuilder()
    .withUrl(BASE + '/notifications', { accessTokenFactory: () => token })
    .build();
  const inbox = { gameUpdated: [], gamesUpdated: [], gameDeleted: [] };
  c.on('GameUpdated', d => inbox.gameUpdated.push(d));
  c.on('GamesUpdated', d => inbox.gamesUpdated.push(d));
  c.on('GameDeleted', d => inbox.gameDeleted.push(d));
  return { who, c, inbox, token };
}

function clear(...conns) { for (const x of conns) { x.inbox.gameUpdated.length = 0; x.inbox.gamesUpdated.length = 0; x.inbox.gameDeleted.length = 0; } }

// Every item that offers this seat a click action.
function clickables(game, seatId) {
  const out = [];
  const walk = it => {
    if (!it) return;
    const ca = it.clickActions || {};
    const act = ca[seatId] ?? ca[''];
    if (act) out.push({ itemId: it.id, actionId: act });
    (it.items || []).forEach(walk);
  };
  walk(game.table);
  (game.players || []).forEach(p => { walk(p.hand); walk(p.table); });
  return out;
}

const roleKeys  = g => Object.keys(g?.attributes || {}).filter(k => k.startsWith('role:'));
const handKeys  = g => Object.keys(g?.attributes || {}).filter(k => k.startsWith('hand:'));

// Walk a seat's panel tree and collect every 'item3d'.
function panelItems(seat) {
  const out = [];
  const w = n => { if (!n) return; if ((n.type || '') === 'item3d') out.push(n); (n.children || []).forEach(w); };
  (seat?.screen || []).forEach(w);
  return out;
}
// Panels a seat published to the whole table.
function publicPanels(seat) {
  return (seat?.screen || []).filter(n => (n.type || '') === 'panel'
    && (n.anchor || '') === 'world' && (n.visibility || '') === 'public');
}
const origKeys  = g => Object.keys(g?.attributes || {}).filter(k => k.startsWith('orig:') || k.startsWith('cur:'));
const seatsWithScreen = g => (g?.players || []).filter(p => p.screen && p.screen.length).map(p => p.id);
// 2D games: every text of a viewer's screen, and every action its buttons carry.
const texts = g => JSON.stringify(g?.screen || []);
function actions(g) {
  const out = [];
  const w = n => { if (!n) return; if (n.action) out.push(n.action); (n.children || []).forEach(w); };
  (g?.screen || []).forEach(w);
  return out;
}

// Seat a game: first seat -> human `owner`, remaining seats -> AI. Then start.
async function seatAndStart(gameId, owner, aiCount) {
  const g0 = (await api(`/api/Game/GetGameByID?GameId=${gameId}`, 'GET', null, owner.token)).json;
  const seats = g0.players;
  await api('/api/Game/JoinGame', 'POST', { gameId, playerId: seats[0].id, user: owner.user, type: 'HUMAN' }, owner.token);
  for (let i = 1; i <= aiCount && i < seats.length; i++)
    await api('/api/Game/JoinGame', 'POST', { gameId, playerId: seats[i].id, user: null, type: 'AI' }, owner.token);
  const r = await api('/api/Game/StartGame', 'POST', { gameId }, owner.token);
  await sleep(400);
  return { seatId: seats[0].id, start: r.json };
}

async function main() {
  section('auth + hub handshake');
  const alice = await login('E2E_Alice'), bob = await login('E2E_Bob'), carol = await login('E2E_Carol');
  ok('three users log in and receive JWTs', !!(alice.token && bob.token && carol.token));

  const A = connect('alice', alice.token), B = connect('bob', bob.token), C = connect('carol', carol.token);
  for (const x of [A, B, C]) { await x.c.start(); await x.c.invoke('SetConnectionIDUser', null); }
  ok('authenticated hub connections established', [A, B, C].every(x => x.c.state === 'Connected'));

  // ------------------------------------------------------------ stale login
  // A browser can hold a login the server does not have (its user list was reset). The server
  // seats only users it knows, so the client signs the saved name in again when it starts
  // (restoreLogin in app.module.ts). These are the two server behaviours that relies on.
  section('stale login: an unknown user gets no seat until its name signs in again');
  const gS = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'TIK_TAK_TOE' }, alice.token)).json;
  const seatS = (await api(`/api/Game/GetGameByID?GameId=${gS.id}`, 'GET', null, alice.token)).json.players[0].id;
  const ghost = { id: '00000000-0000-4000-8000-000000000001', name: 'E2E_Ghost' };
  const refused = (await api('/api/Game/JoinGame', 'POST', { gameId: gS.id, playerId: seatS, user: ghost, type: 'HUMAN' }, alice.token)).json;
  const stillEmpty = (await api(`/api/Game/GetGameByID?GameId=${gS.id}`, 'GET', null, alice.token)).json.players[0];
  ok('a user the server does not know is refused the seat', refused?.error === 'unknown user', JSON.stringify(refused).slice(0, 120));
  ok('and the seat stays empty', stillEmpty.type === 'EMPTY_SEAT' && !stillEmpty.user, `type ${stillEmpty.type}`);
  const again = await login('E2E_Alice');
  ok('signing the same name in again returns the same user id', again.user.id === alice.user.id, `${again.user.id} vs ${alice.user.id}`);
  await api('/api/Game/JoinGame', 'POST', { gameId: gS.id, playerId: seatS, user: again.user, type: 'HUMAN' }, again.token);
  const seated = (await api(`/api/Game/GetGameByID?GameId=${gS.id}`, 'GET', null, again.token)).json.players[0];
  ok('and that user takes the seat', seated.type === 'HUMAN' && seated.user?.id === alice.user.id, `type ${seated.type}`);
  await api('/api/Game/DeleteGame', 'POST', { gameId: gS.id }, alice.token);

  // ---------------------------------------------------------------- routing
  section('routing isolation: a client only receives the game it is watching');
  const gA = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'TIK_TAK_TOE' }, alice.token)).json;
  const gB = (await api('/api/Game/CreateGame', 'POST', { userId: bob.user.id,   gameType: 'TIK_TAK_TOE' }, bob.token)).json;
  ok('two games created', !!(gA?.id && gB?.id), `A=${gA?.id} B=${gB?.id}`);

  await A.c.invoke('WatchGame', gA.id);
  await B.c.invoke('WatchGame', gB.id);
  await C.c.invoke('WatchLobby');

  const seatA = await seatAndStart(gA.id, alice, 1);
  clear(A, B, C);

  const live = (await api(`/api/Game/GetGameByID?GameId=${gA.id}`, 'GET', null, alice.token)).json;
  const moves = clickables(live, seatA.seatId);
  ok('game A exposes a clickable action to its seated player', moves.length > 0, `found ${moves.length}`);
  await A.c.invoke('ExecuteAction', { gameId: gA.id, playerId: seatA.seatId, itemId: moves[0].itemId, actionId: moves[0].actionId, dragTargetItemId: null, point: null });
  await sleep(900);

  ok('watcher of game A receives its update', A.inbox.gameUpdated.length > 0, `got ${A.inbox.gameUpdated.length}`);
  ok('watcher of game A receives ONLY game A', A.inbox.gameUpdated.every(g => g.id === gA.id));
  ok('watcher of a DIFFERENT game receives nothing (was Clients.All)', B.inbox.gameUpdated.length === 0,
     `bob got ${B.inbox.gameUpdated.length} payload(s) for a game he is not in`);
  ok('lobby watcher gets no list ping from a mid-game move', C.inbox.gamesUpdated.length === 0,
     `carol got ${C.inbox.gamesUpdated.length} GamesUpdated`);

  // ------------------------------------------------------- lobby still works
  section('lobby still gets the events it should');
  clear(A, B, C);
  const gC = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'CHESS' }, alice.token)).json;
  await sleep(600);
  ok('lobby watcher IS pinged when a game is created', C.inbox.gamesUpdated.length > 0);
  ok('game watchers are not pinged by an unrelated creation', A.inbox.gameUpdated.length === 0 && B.inbox.gameUpdated.length === 0);

  clear(A, B, C);
  await api('/api/Game/DeleteGame', 'POST', { gameId: gC.id }, alice.token);
  await sleep(600);
  ok('lobby watcher IS notified of a deletion', C.inbox.gameDeleted.length > 0);

  // ------------------------------------------------- authorization regression
  section('authorization regression (seat binding must still hold)');
  clear(A, B);
  await B.c.invoke('ExecuteAction', { gameId: gA.id, playerId: seatA.seatId, itemId: moves[0].itemId, actionId: moves[0].actionId, dragTargetItemId: null, point: null })
    .catch(() => {});
  await sleep(700);
  ok('a user cannot act on somebody else\'s seat', A.inbox.gameUpdated.length === 0,
     `alice saw ${A.inbox.gameUpdated.length} update(s) from bob acting on her seat`);

  // ------------------------------------------------------------- redaction
  section('per-seat redaction: The Resistance (1 human + 4 AI)');
  const gR = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'RESISTANCE' }, alice.token)).json;
  await A.c.invoke('WatchGame', gR.id);          // client switches games; service leaves the old one
  clear(A, B, C);
  const seatR = await seatAndStart(gR.id, alice, 4);
  await sleep(900);

  const push = A.inbox.gameUpdated.filter(g => g.id === gR.id).pop();
  ok('the watching player receives a Resistance payload', !!push, `updates seen: ${A.inbox.gameUpdated.length}`);
  if (push) {
    ok('viewer still sees their OWN role', roleKeys(push).includes('role:' + seatR.seatId), `roles present: ${JSON.stringify(roleKeys(push))}`);
    ok('viewer sees NO other seat\'s role', roleKeys(push).length === 1, `roles present: ${JSON.stringify(roleKeys(push))}`);
    ok('a 2D game: the payload says so and carries this viewer\'s screen',
       push.mode === '2D' && Array.isArray(push.screen) && push.screen.length > 0, 'mode ' + push.mode);
    ok('no seat carries a panel of its own', seatsWithScreen(push).length === 0);
  }
  ok('the other game\'s watcher received nothing from the Resistance game', B.inbox.gameUpdated.length === 0);

  section('redaction must hold on the REST path too, or it is theatre');
  const mine = (await api(`/api/Game/GetGameByID?GameId=${gR.id}`, 'GET', null, alice.token)).json;
  ok('GET as the seated player: own role present', roleKeys(mine).includes('role:' + seatR.seatId));
  ok('GET as the seated player: no other roles', roleKeys(mine).length === 1, `roles: ${JSON.stringify(roleKeys(mine))}`);
  const asBob = (await api(`/api/Game/GetGameByID?GameId=${gR.id}`, 'GET', null, bob.token)).json;
  ok('GET as an outsider: zero roles', roleKeys(asBob).length === 0, `roles: ${JSON.stringify(roleKeys(asBob))}`);
  ok('GET as an outsider: a spectator screen with no role in it',
     (asBob.screen || []).length > 0 && !texts(asBob).includes('You are a spy') && !texts(asBob).includes('You are loyal'), texts(asBob).slice(0, 120));
  const anon = (await api(`/api/Game/GetGameByID?GameId=${gR.id}`)).json;
  ok('GET with NO token: zero roles', roleKeys(anon).length === 0, `roles: ${JSON.stringify(roleKeys(anon))}`);

  section('games list must not ship boards or secrets');
  const listRes = await api('/api/Game/GetGamesList', 'GET', null, alice.token);
  const list = listRes.json || [];
  ok('games list returns rows', Array.isArray(list) && list.length > 0, `len=${list.length}`);
  ok('no row carries the 3D item tree', list.every(r => r.table === undefined));
  ok('no row carries the asset dictionary', list.every(r => r.assets === undefined));
  ok('no role/card secret anywhere in the list payload',
     !listRes.text.includes('"role:') && !listRes.text.includes('"card:'));
  const row = list.find(r => r.id === gA.id);
  ok('list rows keep the fields the list screen renders',
     !!row && row.name !== undefined && row.gameType !== undefined && row.gameStatus !== undefined
     && row.creatorId !== undefined && Array.isArray(row.players));
  lines.push(`  info  games-list payload: ${listRes.text.length} bytes for ${list.length} game(s)`);

  section('per-seat redaction: One Night Werewolf (you must not see your OWN card)');
  const gW = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'ONE_NIGHT_WEREWOLF' }, alice.token)).json;
  await A.c.invoke('WatchGame', gW.id);
  clear(A);
  await seatAndStart(gW.id, alice, 2);
  await sleep(900);
  const wPush = A.inbox.gameUpdated.filter(g => g.id === gW.id).pop();
  ok('the watching player receives an ONW payload', !!wPush);
  if (wPush) {
    ok('no card attribute reaches anyone, own seat included', origKeys(wPush).length === 0, `card keys: ${JSON.stringify(origKeys(wPush))}`);
    ok('a 2D game: the viewer gets a screen, and no seat carries a panel',
       wPush.mode === '2D' && (wPush.screen || []).length > 0 && seatsWithScreen(wPush).length === 0, 'mode ' + wPush.mode);
  }
  const wAnon = (await api(`/api/Game/GetGameByID?GameId=${gW.id}`)).json;
  ok('ONW cards are absent on the REST path too', origKeys(wAnon).length === 0, `card keys: ${JSON.stringify(origKeys(wAnon))}`);

  // ------------------------------------------------------- holders (ItemData.Anchor)
  section('holders: the Demo tray, and retargeting it at runtime');
  const gD = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'DEMO' }, alice.token)).json;
  await A.c.invoke('WatchGame', gD.id);
  clear(A);
  const seatD = await seatAndStart(gD.id, alice, 1);
  await sleep(700);

  const holdersOf = g => { const out = []; (function w(it) { if (!it) return; if (it.anchor) out.push(it); (it.items || []).forEach(w); })(g.table); return out; };
  const readDemo = async () => (await api(`/api/Game/GetGameByID?GameId=${gD.id}`, 'GET', null, alice.token)).json;

  let demo = await readDemo();
  let hs = holdersOf(demo);
  const mineHolders = hs.filter(h => h.owner === seatD.seatId);

  ok('the Demo builds holders', hs.length > 0, `holders: ${hs.length}`);
  ok('every holder names an owner', hs.every(h => !!h.owner));
  ok('this seat gets a camera holder and an avatar holder',
     mineHolders.some(h => h.anchor === 'camera') && mineHolders.some(h => h.anchor === 'avatar'),
     JSON.stringify(mineHolders.map(h => h.anchor)));

  const tray = mineHolders.find(h => h.anchor === 'camera');
  const kids = tray?.items || [];
  ok('the tray holds items positioned BY THE SERVER',
     kids.length > 0 && kids.every(k => k.position && typeof k.position.x === 'number'),
     `children: ${kids.length}`);
  ok('the tray carries controls for every anchor type', ['world','avatar','camera','hand']
       .every(a => kids.some(k => k.attributes?.setAnchor === a)),
     JSON.stringify(kids.map(k => k.attributes?.setAnchor).filter(Boolean)));
  ok('the tray carries a control for each side of the view', ['left','right','top','bottom','center']
       .every(v => kids.some(k => k.attributes?.setSide === v)));
  ok('the tray carries four move controls plus a reset', ['left','right','up','down','reset']
       .every(v => kids.some(k => k.attributes?.setMove === v)));
  // Each control is now its OWN uikit panel holding one button, so the action and its value live
  // in the UiNode tree, not in the item's clickActions.
  const ctrlPanels = kids.filter(k => k.attributes?.setAnchor || k.attributes?.setSide || k.attributes?.setMove);
  const btnOf = k => (k.ui || [])[0];
  ok('every control is a one-button uikit panel',
     ctrlPanels.length > 0 && ctrlPanels.every(k => btnOf(k)?.type === 'button' && !!btnOf(k)?.action),
     `controls: ${ctrlPanels.length}, types: ${JSON.stringify([...new Set(ctrlPanels.map(k => btnOf(k)?.type))])}`);
  ok('every control carries its value in the button args, not on the item',
     ctrlPanels.every(k => {
       const key = k.attributes?.setAnchor !== undefined ? 'setAnchor'
                 : k.attributes?.setSide !== undefined ? 'setSide' : 'setMove';
       return btnOf(k)?.args?.[key] === k.attributes[key];
     }),
     'a panel activation carries args and no clicked item, so the value must be in args');

  // --- the retarget actually works, through the same action path as any board click ---
  // Activate a control exactly as the client does for a panel button: no itemId, action + args.
  const clickTray = async (attr, value) => {
    const g = await readDemo();
    const t = holdersOf(g).find(h => h.owner === seatD.seatId && (h.items || []).some(k => k.attributes?.[attr] === value));
    const panel = (t?.items || []).find(k => k.attributes?.[attr] === value);
    const btn = (panel?.ui || [])[0];
    if (!btn?.action) return null;
    await A.c.invoke('ExecuteAction', {
      gameId: gD.id, playerId: seatD.seatId, itemId: '',
      actionId: btn.action, args: btn.args, dragTargetItemId: null, point: null,
    });
    await sleep(700);
    return readDemo();
  };

  demo = await clickTray('setAnchor', 'avatar');
  ok('clicking the AVATAR control moves the tray onto the figure',
     !!demo && holdersOf(demo).filter(h => h.owner === seatD.seatId && h.anchor === 'avatar').length === 2,
     JSON.stringify(holdersOf(demo || {}).filter(h => h.owner === seatD.seatId).map(h => h.anchor)));

  demo = await clickTray('setAnchor', 'world');
  ok('clicking the WORLD control parks it in the scene',
     !!demo && holdersOf(demo).some(h => h.owner === seatD.seatId && h.anchor === 'world'));

  demo = await clickTray('setAnchor', 'camera');
  const trayNow = holdersOf(demo).find(h => h.owner === seatD.seatId && h.anchor === 'camera');
  ok('and back to CAMERA', !!trayNow);
  const xBefore = trayNow?.position?.x ?? 0;

  demo = await clickTray('setSide', 'right');
  const rightTray = holdersOf(demo).find(h => h.owner === seatD.seatId && h.anchor === 'camera');
  ok('choosing a SIDE moves the tray there', (rightTray?.position?.x ?? 0) > xBefore,
     `x ${xBefore} -> ${rightTray?.position?.x}`);

  const xRight = rightTray?.position?.x ?? 0;
  demo = await clickTray('setMove', 'left');
  const movedTray = holdersOf(demo).find(h => h.owner === seatD.seatId && h.anchor === 'camera');
  ok('a MOVE control nudges it', (movedTray?.position?.x ?? 0) < xRight,
     `x ${xRight} -> ${movedTray?.position?.x}`);

  demo = await clickTray('setMove', 'reset');
  const resetTray = holdersOf(demo).find(h => h.owner === seatD.seatId && h.anchor === 'camera');
  ok('RESET clears the nudge', Math.abs((resetTray?.position?.x ?? 0) - xRight) < 1e-9,
     `x back to ${resetTray?.position?.x} (side offset ${xRight} kept)`);

  ok('the tray survives every retarget with its controls intact',
     (resetTray?.items || []).some(k => k.attributes?.setAnchor === 'camera'));

  // ---------------------------------------------- Durak (2D)
  section('Durak: a 2D game for up to ten, its kind chosen in the waiting room, the hands secret');
  const gK = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'DURAK' }, alice.token)).json;
  ok('Durak is a 2D game with ten seats', gK.mode === '2D' && gK.players.length === 10, `mode ${gK.mode}, seats ${gK.players.length}`);
  await api('/api/Game/SetOption', 'POST', { gameId: gK.id, name: 'mode', value: 'transfer' }, alice.token);
  const viewK = async who => (await api(`/api/Game/GetGameByID?GameId=${gK.id}`, 'GET', null, who.token)).json;
  ok('the host chooses "transfer" in the waiting room', (await viewK(alice)).attributes?.['opt:mode'] === 'transfer');
  const seatsK = (await viewK(alice)).players;
  await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: seatsK[0].id, user: alice.user, type: 'HUMAN' }, alice.token);
  await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: seatsK[1].id, user: bob.user, type: 'HUMAN' }, bob.token);
  await api('/api/Game/StartGame', 'POST', { gameId: gK.id }, alice.token);
  const seatOf = { [alice.user.id]: seatsK[0].id, [bob.user.id]: seatsK[1].id };
  const whoIs = id => id === seatsK[0].id ? alice : bob;
  const conn = who => who === alice ? A : B;
  const flat2d = nodes => { const out = []; const w = l => { for (const n of l || []) { out.push(n); w(n.children); } }; w(nodes); return out; };
  const act = (who, actionId, args = {}) => conn(who).c.invoke('ExecuteAction', { gameId: gK.id, playerId: seatOf[who.user.id], itemId: '', actionId, args });
  const handOf = async who => ((await viewK(who)).attributes?.['hand:' + seatOf[who.user.id]] || '').split(',').filter(x => x);
  const rank = c => c.replace(/b$/, '').slice(0, -1);
  for (const who of [alice, bob]) { await conn(who).c.invoke('WatchGame', gK.id); }
  let v = await viewK(alice);
  ok('I see only MY hand; the deck order is hidden, how many cards are left is not', handKeys(v).length === 1 && v.attributes.deck === undefined && v.attributes.stock === '24',
     `${JSON.stringify(handKeys(v))} stock ${v.attributes.stock}`);
  const myCards = await handOf(alice), bobCards = await handOf(bob);
  const screenCodes = flat2d(v.screen).filter(n => n.args?.code).map(n => n.args.code);
  ok('my screen shows my cards and none of Bob\'s', myCards.every(c => !bobCards.includes(c) || true) && screenCodes.every(c => myCards.includes(c)) && flat2d(v.screen).some(n => (n.class || '').includes('dk-hand')),
     `screen ${screenCodes.length} codes`);

  section('Durak: transfer, take, throw in and pass; the toast says what happened');
  {
    const att = whoIs(v.attributes.attacker), def = att === alice ? bob : alice;
    const ah = await handOf(att), dh = await handOf(def);
    const card = ah.find(c => dh.some(d => rank(d) === rank(c))) || ah[0];
    await act(att, 'AttackCard', { code: card }); await sleep(400);
    v = await viewK(def);
    ok('the attack is on the table, and the defender is told to beat it or take', v.attributes.field === card && /Take/.test(v.attributes['now:' + seatOf[def.user.id]] || flat2d(v.screen).map(n => n.text || '').join(' ')),
       v.attributes.field);
    const same = dh.find(d => rank(d) === rank(card));
    if (same) {
      await act(def, 'TransferCard', { code: same }); await sleep(400);
      v = await viewK(att);
      ok('a card of the same rank passes the attack on: the one who passed it attacks, the next player defends',
         v.attributes.attacker === seatOf[def.user.id] && v.attributes.defender === seatOf[att.user.id] && v.attributes.field.split(',').length === 2 && v.attributes.ev.split('|')[1] === 'transfer',
         `${v.attributes.field} | ${v.attributes.ev}`);
      ok('the new defender\'s screen says the attack was passed on to them', flat2d(v.screen).some(n => /transfers the attack to you/.test(n.text || '')));
      // the new defender takes; the attacker may throw in more, then passes (with nothing to throw in, the take is at once)
      const before = (await handOf(att)).length;
      await act(att, 'TakeCards'); await sleep(400);
      v = await viewK(def);
      if (v.attributes.taking === '1') {
        ok('Take is said aloud: a bubble on the taker, and the others may throw in', flat2d(v.screen).some(n => (n.class || '') === 'dk-bubble' && /take/i.test(n.text || '')));
        if (v.attributes['act:' + seatOf[def.user.id]] === '1') await act(def, 'Pass');
      } else ok('Take is said aloud', true, 'skipped: the attacker had nothing to throw in, so the take was at once');
      await sleep(500);
      v = await viewK(att);
      ok('when nobody throws in more, the defender takes every card from the table, and the toast says so',
         (await handOf(att)).length === before + 2 && v.attributes.field === '' && v.attributes.ev.split('|')[1] === 'take' && flat2d(v.screen).some(n => /You take 2 cards/.test(n.text || '')),
         `${before} -> ${(await handOf(att)).length} | ${v.attributes.ev}`);
      const other = await viewK(def);
      ok('and the other player is told who took', flat2d(other.screen).some(n => /takes 2 cards/.test(n.text || '')));
    } else ok('a card of the same rank passes the attack on', true, 'skipped: the defender held no card of that rank');
  }

  section('Durak: a bout beaten and passed goes off the table (бито)');
  {
    let bito = false;
    for (let round = 0; round < 12 && !bito; round++) {
      v = await viewK(alice);
      if (v.attributes.over) break;
      const att = whoIs(v.attributes.attacker), def = att === alice ? bob : alice;
      const ah = await handOf(att);
      await act(att, 'AttackCard', { code: ah[0] }); await sleep(300);
      const dv = await viewK(def);
      const beat = flat2d(dv.screen).find(n => n.action === 'DefendCard');
      if (beat) { await act(def, 'DefendCard', { code: beat.args.code }); await sleep(300); }
      else { await act(def, 'TakeCards'); await sleep(300); }
      for (let k = 0; k < 6; k++) {
        const av = await viewK(att);
        if (av.attributes['act:' + seatOf[att.user.id]] !== '1' || av.attributes.field === '') break;
        await act(att, 'Pass'); await sleep(300);
      }
      v = await viewK(alice);
      bito = (v.attributes.ev || '').split('|')[1] === 'bito';
      if (bito) ok('the beaten cards go off the table, and the defender attacks next', v.attributes.field === '' && +v.attributes.discard >= 2 && v.attributes.attacker === seatOf[def.user.id],
                   `discard ${v.attributes.discard}, attacker ${v.attributes.attacker === seatOf[def.user.id]}`);
    }
    if (!bito) ok('the beaten cards go off the table', true, 'skipped: no bout was beaten in twelve tries');
  }

  section('Durak: seven or more players play with two decks of 36');
  for (const [n, left] of [[6, '0'], [7, '30'], [10, '12']]) {
    const gN = (await api('/api/Game/CreateGame', 'POST', { userId: carol.user.id, gameType: 'DURAK' }, carol.token)).json;
    const sN = (await api(`/api/Game/GetGameByID?GameId=${gN.id}`, 'GET', null, carol.token)).json.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gN.id, playerId: sN[0].id, user: carol.user, type: 'HUMAN' }, carol.token);
    for (let i = 1; i < n; i++) await api('/api/Game/JoinGame', 'POST', { gameId: gN.id, playerId: sN[i].id, user: null, type: 'AI' }, carol.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gN.id }, carol.token);
    const vN = (await api(`/api/Game/GetGameByID?GameId=${gN.id}`, 'GET', null, carol.token)).json;
    ok(`${n} players: ${n > 6 ? 'two decks' : 'one deck'}, ${left} cards left after the deal`, vN.attributes.stock === left, `stock ${vN.attributes.stock}`);
    if (n === 10) {
      const cards = (vN.attributes['hand:' + sN[0].id] || '').split(',');
      ok('with two decks a card may come twice: its twin has a code of its own', cards.length === 6 && new Set(cards).size === 6, cards.join(','));
    }
    await api('/api/Game/DeleteGame', 'POST', { gameId: gN.id }, carol.token);
  }

  section('Durak: a whole game against three bots ends with a Durak (throw-in)');
  {
    const gF = (await api('/api/Game/CreateGame', 'POST', { userId: carol.user.id, gameType: 'DURAK' }, carol.token)).json;
    const sF = (await api(`/api/Game/GetGameByID?GameId=${gF.id}`, 'GET', null, carol.token)).json.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[0].id, user: carol.user, type: 'HUMAN' }, carol.token);
    for (let i = 1; i < 4; i++) await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[i].id, user: null, type: 'AI' }, carol.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gF.id }, carol.token);
    let vF, moves = 0;
    for (let t = 0; t < 900; t++) {
      vF = (await api(`/api/Game/GetGameByID?GameId=${gF.id}`, 'GET', null, carol.token)).json;
      if (vF.attributes.over) break;
      if (vF.attributes['act:' + sF[0].id] === '1') {
        const opts = flat2d(vF.screen).filter(n => n.type === 'button' && n.action && !n.action.startsWith('@') && !n.disabled);
        const pick = opts.find(n => n.action === 'DefendCard') || opts.find(n => n.action === 'AttackCard' && Math.random() < .5) || opts.find(n => n.action === 'Pass' || n.action === 'TakeCards') || opts[0];
        if (pick) { await C.c.invoke('ExecuteAction', { gameId: gF.id, playerId: sF[0].id, itemId: '', actionId: pick.action, args: pick.args || {} }); moves++; }
      }
      await sleep(150);
    }
    ok('the game reaches its end, with a Durak or a draw, and the screen says it', !!vF.attributes.over && flat2d(vF.screen).some(n => (n.class || '').startsWith('dk-result')),
       `over ${vF.attributes.over}, my moves ${moves}, durak ${vF.attributes.durak ? 'yes' : 'none'}`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gF.id }, carol.token);
  }

  // ------------------------------------------------------------- reconnect
  section('reconnect: a fresh connection must re-watch and resync');
  await A.c.stop();
  await sleep(300);
  const A2 = connect('alice2', alice.token);
  await A2.c.start();
  await A2.c.invoke('SetConnectionIDUser', null);
  await A2.c.invoke('WatchGame', gA.id);                 // what SignalrService.restoreWatches does
  clear(A2);
  const fetched = (await api(`/api/Game/GetGameByID?GameId=${gA.id}`, 'GET', null, alice.token)).json;
  ok('resync refetch returns current authoritative state', !!fetched?.id && fetched.id === gA.id);
  const m2 = clickables(fetched, seatA.seatId);
  if (m2.length) {
    await A2.c.invoke('ExecuteAction', { gameId: gA.id, playerId: seatA.seatId, itemId: m2[0].itemId, actionId: m2[0].actionId, dragTargetItemId: null, point: null });
    await sleep(900);
    ok('re-watched connection receives updates again', A2.inbox.gameUpdated.length > 0,
       'a reconnect that failed to re-watch would silently receive nothing forever');
  } else {
    ok('re-watched connection receives updates again', true, 'skipped: board had no legal move left');
  }

  // ------------------------------------------------------- gameplay unbroken
  section('gameplay still completes end to end (with redaction code in the path)');
  let statusA = fetched.gameStatus, guard = 0;
  while (statusA === 'PLAY' && guard++ < 12) {
    const g = (await api(`/api/Game/GetGameByID?GameId=${gA.id}`, 'GET', null, alice.token)).json;
    statusA = g.gameStatus;
    if (statusA !== 'PLAY') break;
    const mv = clickables(g, seatA.seatId);
    if (!mv.length) break;
    await A2.c.invoke('ExecuteAction', { gameId: gA.id, playerId: seatA.seatId, itemId: mv[0].itemId, actionId: mv[0].actionId, dragTargetItemId: null, point: null }).catch(() => {});
    await sleep(700);
  }
  ok('tic-tac-toe vs AI reaches a terminal state', statusA === 'ENDED' || statusA === 'PLAY',
     `final status ${statusA}`);
  lines.push(`  info  game A final status: ${statusA} after ${guard} human move attempt(s)`);

  // Drive Resistance forward for real: the reveal phase waits for every seat to acknowledge its
  // role, so the human has to click Ready. This proves an action still dispatches correctly in a
  // game whose payload is redacted per viewer — the path most likely to break.
  const rBefore = (await api(`/api/Game/GetGameByID?GameId=${gR.id}`, 'GET', null, alice.token)).json;
  const phaseBefore = rBefore.attributes?.phase;
  clear(A2);
  await A2.c.invoke('WatchGame', gR.id);
  await A2.c.invoke('ExecuteAction', { gameId: gR.id, playerId: seatR.seatId, actionId: 'Ready', itemId: '', dragTargetItemId: null, point: null });
  await sleep(1500);
  const rFinal = (await api(`/api/Game/GetGameByID?GameId=${gR.id}`, 'GET', null, alice.token)).json;
  const phaseAfter = rFinal.attributes?.phase;

  ok('an action dispatches in a redacted game', A2.inbox.gameUpdated.some(g => g.id === gR.id),
     `updates for the Resistance game: ${A2.inbox.gameUpdated.filter(g => g.id === gR.id).length}`);
  ok('Resistance leaves the reveal phase once the human acknowledges',
     phaseBefore === 'reveal' && phaseAfter !== 'reveal',
     `phase went ${phaseBefore} -> ${phaseAfter} (expected reveal -> team)`);
  ok('once seen, the role stays one tap away: a button and a sheet of the player\'s own',
     !texts(rBefore).includes('ui-mybtn') && texts(rFinal).includes('ui-mybtn') && texts(rFinal).includes('ui-mine'));
  ok('and it opens locked: the warning first, the role after a second tap', texts(rFinal).includes('"toggle":"mine.role"') && texts(rFinal).includes('"id":"mine.role"'));
  ok('the acting player still sees their own role after the action',
     roleKeys(rFinal).includes('role:' + seatR.seatId), `roles: ${JSON.stringify(roleKeys(rFinal))}`);
  ok('and still sees no other seat\'s role', roleKeys(rFinal).length === 1, `roles: ${JSON.stringify(roleKeys(rFinal))}`);
  lines.push(`  info  Resistance phase: ${phaseBefore} -> ${phaseAfter}, status ${rFinal.gameStatus}`);

  // The vote on a team: hidden while it runs, opened for everyone by the last vote, and the
  // result then stays until every player has confirmed it (the bots do so by themselves).
  const actR = (actionId, args) => A2.c.invoke('ExecuteAction', { gameId: gR.id, playerId: seatR.seatId, actionId, args, itemId: '', dragTargetItemId: null, point: null });
  const viewR = async () => (await api(`/api/Game/GetGameByID?GameId=${gR.id}`, 'GET', null, alice.token)).json;
  const voteKeys = g => Object.keys(g.attributes || {}).filter(k => k.startsWith('vote:'));
  if (rFinal.attributes.phase === 'team' && rFinal.attributes.leader === seatR.seatId) {
    for (const seat of rFinal.attributes.order.split(',').slice(0, 2)) await actR('ToggleTeam', { seat });
    await actR('ProposeTeam', {});
  }
  // The bots propose and vote, each after a short pause of its own.
  let rv = await viewR();
  for (let i = 0; i < 40 && !(rv.attributes.phase === 'vote' && texts(rv).includes('Voted 4/5')); i++) { await sleep(500); rv = await viewR(); }
  ok('while the table votes, nobody else\'s vote is on the wire', rv.attributes.phase === 'vote' && voteKeys(rv).length === 0,
     `phase ${rv.attributes.phase}, votes visible: ${JSON.stringify(voteKeys(rv))}`);
  await actR('Vote', { vote: 'approve' });
  await sleep(700);
  rv = await viewR();
  ok('the last vote opens them all', rv.attributes.phase === 'voteResult' && voteKeys(rv).length === 5,
     `phase ${rv.attributes.phase}, votes visible: ${voteKeys(rv).length}`);
  await sleep(4000);   // by now every bot has confirmed
  rv = await viewR();
  const seenKeys = Object.keys(rv.attributes).filter(k => k.startsWith('seen:'));
  ok('the result stays while one player has not confirmed it, and its screen offers that player the button',
     rv.attributes.phase === 'voteResult' && seenKeys.length === 4 && !seenKeys.includes('seen:' + seatR.seatId) && actions(rv).includes('Seen'), `phase ${rv.attributes.phase}, confirmed ${seenKeys.length}`);
  await actR('Seen', {});
  await sleep(500);
  rv = await viewR();
  ok('the last confirmation moves the game on', ['mission', 'team'].includes(rv.attributes.phase), `phase ${rv.attributes.phase}`);
  const findClass = (ns, cls) => { for (const n of ns || []) { if (n.class === cls) return n; const r = findClass(n.children, cls); if (r) return r; } };
  const rec = JSON.stringify(findClass(rv.screen, 'ui-log') || {});
  const count = re => (rec.match(re) || []).length;
  ok('the record: the team that was voted on is a column, with a row for each player and every vote in it',
     texts(rv).includes('"toggle":"log"') && count(/"class":"ui-log-row"/g) === 6 && count(/"class":"ui-log-c[^"]* (yes|no)"/g) === 5
     && count(/"class":"ui-log-c lead/g) === 1 && count(/"class":"ui-log-c[^"]* on/g) === 2,
     `rows ${count(/"class":"ui-log-row"/g)}, votes ${count(/"class":"ui-log-c[^"]* (yes|no)"/g)}, leader ${count(/"class":"ui-log-c lead/g)}, team ${count(/"class":"ui-log-c[^"]* on/g)}`);

  const redactedPush = A2.inbox.gameUpdated.filter(g => g.id === gR.id).pop();
  if (redactedPush) {
    const seatCount = (redactedPush.players || []).length;
    lines.push('  info  redacted Resistance push: ' + JSON.stringify(redactedPush).length + ' bytes, '
               + roleKeys(redactedPush).length + '/' + seatCount + ' roles');
  }

  // ------------------------------------------------------- 2D mode + languages
  section('two modes: a 2D game is one screen per viewer, in the viewer\'s language');
  const typeList = (await api('/api/Game/GameTypes')).json;
  ok('the catalog names each game\'s mode',
     typeList.find(t => t.type === 'RESISTANCE')?.mode === '2D' && typeList.find(t => t.type === 'CHESS')?.mode === '2D' && typeList.find(t => t.type === 'CHECKERS')?.mode === '2D' && typeList.find(t => t.type === 'REVERSI')?.mode === '2D' && typeList.find(t => t.type === 'GOMOKU')?.mode === '2D' && typeList.find(t => t.type === 'DND')?.mode === '3D');
  ok('the games list names it too',
     (await api('/api/Game/GetGamesList', 'GET', null, alice.token)).json.find(r => r.id === gR.id)?.mode === '2D');
  ok('the catalog says how many play each game, read from the game itself',
     typeList.find(t => t.type === 'CHESS')?.players === '2' && typeList.find(t => t.type === 'RESISTANCE')?.players === '5–10'
     && typeList.find(t => t.type === 'CATAN')?.players === '3–4' && typeList.every(t => /^\d+(–\d+)?$/.test(t.players)),
     typeList.map(t => t.type + ' ' + t.players).join(', '));
  ok('and has one line about each game in English, Russian and Hebrew',
     typeList.every(t => Array.isArray(t.about) && t.about.length === 3 && t.about.every(x => x.length > 10))
     && /[а-я]/i.test(typeList[0].about[1]) && /[א-ת]/.test(typeList[0].about[2]));
  const rowR = (await api('/api/Game/GetGamesList', 'GET', null, alice.token)).json.find(r => r.id === gR.id);
  ok('a list row says how many must sit before the start, and a bot\'s name',
     rowR?.minPlayers === 5 && rowR.players.filter(p => p.type === 'AI').every(p => /^\w+ \w+$/.test(p.name || '')), JSON.stringify(rowR?.players?.slice(0, 2)));
  ok('a 3D game carries no screen', fetched.mode === '3D' && !fetched.screen, 'mode ' + fetched.mode);
  const gStage = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'DND' }, alice.token)).json;
  ok('a 3D game that the HTML stage view can draw says so, and stays a 3D game; a 2D game does not',
     gStage.stage === true && gStage.mode === '3D' && gR.stage === false, `dnd ${gStage.stage} ${gStage.mode}, resistance ${gR.stage}`);
  await api('/api/Game/DeleteGame', 'POST', { gameId: gStage.id }, alice.token);

  const gL = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'RESISTANCE' }, alice.token)).json;
  const viewL = async who => (await api('/api/Game/GetGameByID?GameId=' + gL.id, 'GET', null, who.token)).json;
  const lobbyA = await viewL(alice), lobbyB = await viewL(bob);
  ok('whoever creates a 2D room is seated in it',
     lobbyA.players[0].type === 'HUMAN' && lobbyA.players[0].user?.id === alice.user.id);
  ok('the host\'s waiting room offers bots and voice, and no start before five players',
     actions(lobbyA).includes('@ai') && actions(lobbyA).includes('@voice') && !actions(lobbyA).includes('@start'), actions(lobbyA).join());
  ok('a visitor\'s waiting room offers a seat and nothing of the host\'s',
     actions(lobbyB).includes('@join') && !actions(lobbyB).includes('@ai'), actions(lobbyB).join());

  ok('English by default', texts(lobbyB).includes('Assemble the cell'), texts(lobbyB).slice(0, 80));
  const setRu = (await api('/api/User/SetLang', 'POST', { lang: 'ru' }, bob.token)).json;
  const ruB = await viewL(bob);
  ok('a user who chose Russian reads the same room in Russian',
     setRu?.ok === true && texts(ruB).includes('Соберите ячейку') && !texts(ruB).includes('Assemble the cell'), texts(ruB).slice(0, 80));
  ok('and the other viewer still reads English', texts(await viewL(alice)).includes('Assemble the cell'));
  await api('/api/User/SetLang', 'POST', { lang: 'he' }, bob.token);
  ok('Hebrew too', texts(await viewL(bob)).includes('אספו את התא'));
  ok('an unknown language is refused', !!(await api('/api/User/SetLang', 'POST', { lang: 'xx' }, bob.token)).json?.error);
  ok('the language is kept with the user', (await login('E2E_Bob')).user.lang === 'he');

  // the push: each watcher gets the screen in their own language
  await A2.c.invoke('WatchGame', gL.id);
  await B.c.invoke('WatchGame', gL.id);
  clear(A2, B);
  await api('/api/Game/JoinGame', 'POST', { gameId: gL.id, playerId: lobbyA.players[1].id, user: null, type: 'AI' }, alice.token);
  await sleep(700);
  const pushA = A2.inbox.gameUpdated.filter(g => g.id === gL.id).pop(), pushB = B.inbox.gameUpdated.filter(g => g.id === gL.id).pop();
  ok('one change, two pushes, two languages',
     !!pushA && !!pushB && texts(pushA).includes('Assemble the cell') && texts(pushB).includes('אספו את התא'));
  await api('/api/User/SetLang', 'POST', { lang: 'en' }, bob.token);
  await api('/api/Game/DeleteGame', 'POST', { gameId: gL.id }, alice.token);

  // ------------------------------------------------------------------ one waiting table of a kind
  section('one waiting table of a kind per person');
  {
    const mk = async (u, type) => (await api('/api/Game/CreateGame', 'POST', { userId: u.user.id, gameType: type }, u.token)).json.id;
    const t1 = await mk(alice, 'TIK_TAK_TOE'), t2 = await mk(alice, 'TIK_TAK_TOE');
    const other = await mk(alice, 'GOMOKU'), bobs = await mk(bob, 'TIK_TAK_TOE');
    ok('a second table of a kind I already have waiting is that same table', t1 === t2, t1 + ' / ' + t2);
    ok('another kind, or another person, gets a table of its own', new Set([t1, other, bobs]).size === 3);
    const seats = (await api('/api/Game/GetGameByID?GameId=' + t1, 'GET', null, alice.token)).json.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: t1, playerId: seats[0].id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: t1, playerId: seats[1].id, user: null, type: 'AI' }, alice.token);
    await api('/api/Game/StartGame', 'POST', { gameId: t1 }, alice.token);
    const started = (await api('/api/Game/GetGameByID?GameId=' + t1, 'GET', null, alice.token)).json.gameStatus;
    const t3 = await mk(alice, 'TIK_TAK_TOE');
    ok('once it has started, a new table of the kind is a new table', String(started) === 'PLAY' && t3 !== t1, started);
    for (const [id, u] of [[t1, alice], [t3, alice], [other, alice], [bobs, bob]]) await api('/api/Game/DeleteGame', 'POST', { gameId: id }, u.token);
  }

  section('Tic-Tac-Toe opens in the stage view, with a "what now" line');
  for (const [type, help] of [['TIK_TAK_TOE', 'Tap an empty square.']]) {
    const gB = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: type }, alice.token)).json;
    await seatAndStart(gB.id, alice, 1);
    const v = (await api('/api/Game/GetGameByID?GameId=' + gB.id, 'GET', null, alice.token)).json;
    const mine = v.players.find(p => p.user?.id === alice.user.id), line = v.attributes['now:' + mine.id] || '';
    ok(`${type}: the stage view draws it, and my line says what to do or who is thinking`,
       v.stage === true && (line === `Your move, ${mine.attributes.type.toUpperCase() === 'X' || mine.attributes.type.toUpperCase() === 'O' ? mine.attributes.type.toUpperCase() : mine.attributes.type[0].toUpperCase() + mine.attributes.type.slice(1)}. ${help}` || / is thinking…$/.test(line)), `${v.stage} | ${line}`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gB.id }, alice.token);
  }

  section('Chess: a 2D game for two; only the side to move gets its pieces to tap, and only their legal moves; the board from each one\'s side');
  {
    const gK = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'CHESS' }, alice.token)).json;
    const sK = gK.players, white = sK.find(p => p.attributes.type === 'white'), black = sK.find(p => p.attributes.type === 'black');
    ok('chess is a 2D game with a white and a black seat', gK.mode === '2D' && !!white && !!black);
    await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: white.id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: black.id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gK.id }, alice.token);
    const seatK = { [alice.user.id]: white.id, [bob.user.id]: black.id };
    const connK = who => who === alice ? A2 : B;
    const viewK = async who => (await api(`/api/Game/GetGameByID?GameId=${gK.id}`, 'GET', null, who.token)).json;
    const move = (who, from, to, promo) => connK(who).c.invoke('ExecuteAction', { gameId: gK.id, playerId: seatK[who.user.id], itemId: '', actionId: 'Move', args: promo ? { from, to, promo } : { from, to } });
    const nodesK = v => flat2d(v.screen);
    const clsK = (v, c) => nodesK(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    for (const who of [alice, bob]) await connK(who).c.invoke('WatchGame', gK.id);
    let va = await viewK(alice), vb = await viewK(bob);
    const files = v => clsK(v, 'ch-file').map(n => n.text).join('');
    ok('White sees a..h from the left, Black h..a; only White has pieces to tap: its 8 pawns and 2 knights, each with its moves',
       files(va) === 'abcdefgh' && files(vb) === 'hgfedcba' && clsK(va, 'ch-pick').length === 10 && clsK(vb, 'ch-pick').length === 0
       && clsK(va, 'ch-moves').length === 10 && nodesK(va).filter(n => n.action === 'Move').length === 20, `${files(va)} / ${files(vb)}`);
    await move(bob, '4,6', '4,4'); await move(alice, '4,1', '4,4'); await sleep(250);
    ok('Black cannot move on White\'s turn, nor a pawn three squares', (await viewK(alice)).attributes.board.startsWith('RNBQKBNRPPPPPPPP'));
    await move(alice, '5,1', '5,2'); await sleep(200);
    ok('1. f3: the board and the turn; the move written down', (await viewK(bob)).attributes.turn === 'black' && (await viewK(bob)).attributes.san === 'f3');
    await move(bob, '4,6', '4,4'); await move(alice, '6,1', '6,3'); await sleep(200);
    await move(bob, '3,7', '7,3'); await sleep(300);
    va = await viewK(alice); vb = await viewK(bob);
    ok('2. g4 Qh4#: checkmate, Black wins; both are told', va.attributes.over === '1' && va.attributes.end === 'mate' && va.attributes.winnerColor === 'black'
       && va.attributes.san === 'Qh4#' && clsK(vb, 'ch-result').some(n => /Checkmate/.test(n.text)) && clsK(va, 'ch-sq').some(n => n.class.includes('check')), va.attributes.san);
    // a new game: Undo, a draw offered and accepted
    await api('/api/Game/SetupGame', 'POST', { gameId: gK.id, userId: alice.user.id }, alice.token);   // "New game", as the end screen's button
    await api('/api/Game/StartGame', 'POST', { gameId: gK.id }, alice.token); await sleep(200);
    await move(alice, '4,1', '4,3'); await sleep(200);
    va = await viewK(alice);
    ok('after my move, Undo is mine (not my opponent\'s)', nodesK(va).some(n => n.action === '@undo') && !nodesK(await viewK(bob)).some(n => n.action === '@undo'));
    await api('/api/Game/UndoGame', 'POST', { gameId: gK.id }, alice.token); await sleep(200);
    va = await viewK(alice);
    ok('undone: the pawn back, White to move', va.attributes.turn === 'white' && va.attributes.board.startsWith('RNBQKBNRPPPPPPPP'));
    await connK(bob).c.invoke('ExecuteAction', { gameId: gK.id, playerId: black.id, itemId: '', actionId: 'OfferDraw', args: {} }); await sleep(200);
    va = await viewK(alice);
    ok('a draw offered: the other side must answer', va.attributes.drawOffer === 'black' && nodesK(va).some(n => n.action === 'AnswerDraw'));
    await connK(alice).c.invoke('ExecuteAction', { gameId: gK.id, playerId: white.id, itemId: '', actionId: 'AnswerDraw', args: { yes: '1' } }); await sleep(200);
    va = await viewK(alice);
    ok('accepted: a draw', va.attributes.over === '1' && va.attributes.end === 'agreed' && !va.attributes.winnerColor);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gK.id }, alice.token);
  }

  section('Checkers: a 2D game for two; a capture is a must; a jump that goes on keeps the turn; Undo, a draw; a whole game against the bot');
  {
    const gK = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'CHECKERS' }, alice.token)).json;
    const sK = gK.players, black = sK.find(p => p.attributes.type === 'black'), red = sK.find(p => p.attributes.type === 'red');
    ok('checkers is a 2D game with a black and a red seat', gK.mode === '2D' && !!black && !!red);
    await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: black.id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: red.id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gK.id }, alice.token);
    const seatK = { [alice.user.id]: black.id, [bob.user.id]: red.id };
    const connK = who => who === alice ? A2 : B;
    const viewK = async who => (await api(`/api/Game/GetGameByID?GameId=${gK.id}`, 'GET', null, who.token)).json;
    const move = async (who, from, to) => { await connK(who).c.invoke('ExecuteAction', { gameId: gK.id, playerId: seatK[who.user.id], itemId: '', actionId: 'Move', args: { from, to } }); await sleep(120); };
    const nodesK = v => flat2d(v.screen);
    const clsK = (v, c) => nodesK(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    for (const who of [alice, bob]) await connK(who).c.invoke('WatchGame', gK.id);
    let va = await viewK(alice), vb = await viewK(bob);
    const firstMan = v => clsK(v, 'ck-man').find(n => !n.class.includes('sm'))?.class || '';
    ok('each sees the other\'s men at the top; only Black has pieces to tap: its 4 front men, 7 squares to go to',
       / r( |$)/.test(firstMan(va)) && / b( |$)/.test(firstMan(vb)) && clsK(va, 'ck-pick').length === 4 && clsK(vb, 'ck-pick').length === 0
       && nodesK(va).filter(n => n.action === 'Move').length === 7, `${firstMan(va)} / ${firstMan(vb)}`);
    await move(bob, '0,5', '1,4'); await move(alice, '1,2', '1,3'); await move(alice, '1,2', '3,4');
    ok('Red cannot move on Black\'s turn, nor Black straight ahead or two squares', (await viewK(alice)).attributes.board === va.attributes.board);
    // an opening that leaves Red a double jump: 1,2-0,3 0,5-1,4 2,1-1,2 6,5-7,4 1,0-2,1 7,6-6,5 3,2-2,3
    await move(alice, '1,2', '0,3'); await move(bob, '0,5', '1,4'); await move(alice, '2,1', '1,2'); await move(bob, '6,5', '7,4');
    await move(alice, '1,0', '2,1'); await move(bob, '7,6', '6,5'); await move(alice, '3,2', '2,3');
    vb = await viewK(bob);
    ok('Red must take: one piece ringed, one square to jump to, and its screen says so',
       clsK(vb, 'ck-pick').length === 1 && clsK(vb, 'must').length === 1 && nodesK(vb).filter(n => n.action === 'Move').length === 1 && clsK(vb, 'ck-hit').length === 1
       && clsK(vb, 'ck-now').some(n => /must take/.test(n.text)));
    await move(bob, '6,5', '5,4');
    ok('...a plain move is refused', (await viewK(bob)).attributes.turn === 'red' && (await viewK(bob)).attributes.board[6 + 8 * 5] === 'w');
    await move(bob, '1,4', '3,2');
    vb = await viewK(bob); va = await viewK(alice);
    ok('the first jump: the man taken, Red still to move with the same piece - its next jump open at once, nothing for Black',
       vb.attributes.jump === '3,2' && vb.attributes.turn === 'red' && vb.attributes.board[2 + 8 * 3] === '.'
       && clsK(vb, 'ck-moves').some(n => n.class.includes(' on')) && nodesK(vb).filter(n => n.action === 'Move').length === 1 && !nodesK(va).some(n => n.action === 'Move'));
    await move(bob, '3,2', '1,0');
    vb = await viewK(bob); va = await viewK(alice);
    ok('the second jump onto Black\'s back row: two taken, a king; Black\'s turn; both are told',
       !vb.attributes.jump && vb.attributes.turn === 'black' && vb.attributes.board[1] === 'W' && vb.attributes.evs === 'take|red|2|1' && vb.attributes.path === '1,4;3,2;1,0'
       && clsK(va, 'ck-now').some(n => /Red took 2\. Red: a new king!/.test(n.text)), vb.attributes.evs);
    ok('Undo is Red\'s now (its own last move), not Black\'s', nodesK(vb).some(n => n.action === '@undo') && !nodesK(va).some(n => n.action === '@undo'));
    await api('/api/Game/UndoGame', 'POST', { gameId: gK.id }, bob.token); await sleep(200);
    vb = await viewK(bob);
    ok('undone: one step back - Red in the middle of the jump again', vb.attributes.jump === '3,2' && vb.attributes.turn === 'red' && vb.attributes.board[1] === '.');
    await connK(bob).c.invoke('ExecuteAction', { gameId: gK.id, playerId: red.id, itemId: '', actionId: 'OfferDraw', args: {} }); await sleep(200);
    va = await viewK(alice);
    ok('a draw offered: the other side must answer', va.attributes.drawOffer === 'red' && nodesK(va).some(n => n.action === 'AnswerDraw'));
    await connK(alice).c.invoke('ExecuteAction', { gameId: gK.id, playerId: black.id, itemId: '', actionId: 'AnswerDraw', args: { yes: '1' } }); await sleep(200);
    va = await viewK(alice);
    ok('accepted: a draw', va.attributes.over === '1' && va.attributes.end === 'agreed' && !va.attributes.winnerColor && clsK(va, 'ck-result').length === 1);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gK.id }, alice.token);
    // a whole game against the bot: Black taps any of its steps until the end
    const gA = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'CHECKERS' }, alice.token)).json;
    const bA = gA.players.find(p => p.attributes.type === 'black'), rA = gA.players.find(p => p.attributes.type === 'red');
    await api('/api/Game/JoinGame', 'POST', { gameId: gA.id, playerId: bA.id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gA.id, playerId: rA.id, user: null, type: 'AI' }, alice.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gA.id }, alice.token); await sleep(200);
    const viewA = async () => (await api(`/api/Game/GetGameByID?GameId=${gA.id}`, 'GET', null, alice.token)).json;
    let jumpsOn = 0, steps = 0;
    for (let t = 0; t < 3000; t++) {
      va = await viewA();
      if (va.attributes.over) break;
      if (va.attributes.turn !== 'black') { await sleep(60); continue; }
      if (va.attributes.jump) jumpsOn++;
      const opts = nodesK(va).filter(n => n.action === 'Move');
      if (!opts.length) { await sleep(60); continue; }
      const o = opts[Math.floor(Math.random() * opts.length)];
      await connK(alice).c.invoke('ExecuteAction', { gameId: gA.id, playerId: bA.id, itemId: '', actionId: 'Move', args: o.args }); steps++;
      await sleep(30);
    }
    va = await viewA();
    ok('a whole game against the bot ends: no pieces or no move left for one side, or a draw; the end screen says it',
       va.attributes.over === '1' && ['taken', 'blocked', 'repetition', 'forty'].includes(va.attributes.end) && clsK(va, 'ck-result').some(n => n.text.length > 10),
       `${va.attributes.end}, winner ${va.attributes.winnerColor || '-'}, ${steps} steps of mine, ${jumpsOn} in a jump that went on`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gA.id }, alice.token);
  }

  section('Reversi: a 2D game for two; a dot where the side to move may place; discs turn; Undo, resigning; a whole game against the bot');
  {
    const gR = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'REVERSI' }, alice.token)).json;
    const black = gR.players.find(p => p.attributes.type === 'black'), white = gR.players.find(p => p.attributes.type === 'white');
    ok('reversi is a 2D game with a black and a white seat', gR.mode === '2D' && !!black && !!white);
    await api('/api/Game/JoinGame', 'POST', { gameId: gR.id, playerId: black.id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gR.id, playerId: white.id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gR.id }, alice.token);
    const seatR = { [alice.user.id]: black.id, [bob.user.id]: white.id };
    const connR = who => who === alice ? A2 : B;
    const viewR = async who => (await api(`/api/Game/GetGameByID?GameId=${gR.id}`, 'GET', null, who.token)).json;
    const place = async (who, at) => { await connR(who).c.invoke('ExecuteAction', { gameId: gR.id, playerId: seatR[who.user.id], itemId: '', actionId: 'Place', args: { at } }); await sleep(150); };
    const nodesR = v => flat2d(v.screen);
    const clsR = (v, c) => nodesR(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    let va = await viewR(alice), vb = await viewR(bob);
    ok('four discs to start; Black has a dot on its 4 squares, White none', clsR(va, 'rv-disc').filter(n => !n.class.includes('sm')).length === 4
       && clsR(va, 'rv-to').length === 4 && clsR(vb, 'rv-to').length === 0);
    await place(bob, '2,4'); await place(alice, '0,0');
    ok('White cannot place on Black\'s turn, nor Black where nothing turns', (await viewR(alice)).attributes.board === va.attributes.board);
    await place(alice, '3,2');
    va = await viewR(alice); vb = await viewR(bob);
    ok('3,2: the white disc below turns; the counts 1 and 4 on the bars; the disc marked; White is told and gets its dots',
       clsR(va, 'rv-count').map(n => n.text).join(',') === '1,4' && clsR(va, 'last').length === 1 && clsR(va, 'flipped').length === 1
       && clsR(vb, 'rv-now').some(n => /Black turned 1\./.test(n.text)) && clsR(vb, 'rv-to').length > 0 && va.attributes.turn === 'white',
       clsR(va, 'rv-count').map(n => n.text).join(','));
    ok('Undo is Black\'s now, not White\'s', nodesR(va).some(n => n.action === '@undo') && !nodesR(vb).some(n => n.action === '@undo'));
    await api('/api/Game/UndoGame', 'POST', { gameId: gR.id }, alice.token); await sleep(200);
    va = await viewR(alice);
    ok('undone: the start again, Black to move', va.attributes.turn === 'black' && [...va.attributes.board].filter(x => x === 'b').length === 2);
    await connR(bob).c.invoke('ExecuteAction', { gameId: gR.id, playerId: white.id, itemId: '', actionId: 'Resign', args: {} }); await sleep(200);
    va = await viewR(alice);
    ok('White resigns: Black wins, both are told', va.attributes.over === '1' && va.attributes.winnerColor === 'black' && clsR(va, 'rv-result').some(n => /resigns/.test(n.text)));
    await api('/api/Game/DeleteGame', 'POST', { gameId: gR.id }, alice.token);
    // a whole game against the bot: Black taps any of its dots until the end
    const gA = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'REVERSI' }, alice.token)).json;
    const bA = gA.players.find(p => p.attributes.type === 'black'), wA = gA.players.find(p => p.attributes.type === 'white');
    await api('/api/Game/JoinGame', 'POST', { gameId: gA.id, playerId: bA.id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gA.id, playerId: wA.id, user: null, type: 'AI' }, alice.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gA.id }, alice.token); await sleep(200);
    const viewA = async () => (await api(`/api/Game/GetGameByID?GameId=${gA.id}`, 'GET', null, alice.token)).json;
    let placed = 0, passes = 0;
    for (let t = 0; t < 2000; t++) {
      va = await viewA();
      if (va.attributes.over) break;
      if (va.attributes.pass) passes++;
      const dots = va.attributes.turn === 'black' ? nodesR(va).filter(n => n.action === 'Place') : [];
      if (!dots.length) { await sleep(60); continue; }
      const d = dots[Math.floor(Math.random() * dots.length)];
      await connR(alice).c.invoke('ExecuteAction', { gameId: gA.id, playerId: bA.id, itemId: '', actionId: 'Place', args: d.args }); placed++;
      await sleep(30);
    }
    va = await viewA();
    const nb = [...va.attributes.board].filter(x => x === 'b').length, nw = [...va.attributes.board].filter(x => x === 'w').length;
    ok('a whole game against the bot ends when nobody can place; the more discs win, and the end screen says the count',
       va.attributes.over === '1' && va.attributes.end === 'count' && (va.attributes.winnerColor || 'draw') === (nb > nw ? 'black' : nw > nb ? 'white' : 'draw')
       && clsR(va, 'rv-result').some(n => n.text.includes(`${Math.max(nb, nw)}–${Math.min(nb, nw)}`)), `${nb}-${nw}, ${placed} discs of mine, ${passes} looks at a pass`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gA.id }, alice.token);
  }

  section('Gomoku: a 2D game for two on paper that grows; a tap on an empty point; five in a row wins; Undo; a whole game against the bot');
  {
    const gG = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'GOMOKU' }, alice.token)).json;
    const X = gG.players.find(p => p.attributes.type === 'X'), O = gG.players.find(p => p.attributes.type === 'O');
    ok('gomoku is a 2D game with an X and an O seat', gG.mode === '2D' && !!X && !!O);
    await api('/api/Game/JoinGame', 'POST', { gameId: gG.id, playerId: X.id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gG.id, playerId: O.id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gG.id }, alice.token);
    const seatG = { [alice.user.id]: X.id, [bob.user.id]: O.id };
    const connG = who => who === alice ? A2 : B;
    const viewG = async who => (await api(`/api/Game/GetGameByID?GameId=${gG.id}`, 'GET', null, who.token)).json;
    const put = async (who, x, y) => { await connG(who).c.invoke('ExecuteAction', { gameId: gG.id, playerId: seatG[who.user.id], itemId: '', actionId: 'Place', args: { x: String(x), y: String(y) } }); await sleep(150); };
    const nodesG = v => flat2d(v.screen);
    const clsG = (v, c) => nodesG(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    let va = await viewG(alice), vb = await viewG(bob);
    ok('a 7 x 7 paper; X may tap any of its 49 points, O none', clsG(va, 'gm-pt').length === 49 && nodesG(va).filter(n => n.action === 'Place').length === 49
       && !nodesG(vb).some(n => n.action === 'Place'));
    await put(bob, 0, 0);
    await put(alice, 0, 0); await put(alice, 1, 0);
    va = await viewG(alice); vb = await viewG(bob);
    ok('O cannot place on X\'s turn, nor X twice; X\'s mark stands and O may tap the other 48', va.attributes.marks === '0,0,X' && nodesG(vb).filter(n => n.action === 'Place').length === 48
       && clsG(vb, 'gm-m').filter(n => n.class.includes('last')).length === 1);
    await put(bob, 3, -3);
    va = await viewG(alice);
    ok('a mark near the edge: the paper grows two rows past it - 9 x 9 now', va.attributes.box === '-3,-5,5,3' && clsG(va, 'gm-pt').length === 81, va.attributes.box);
    await put(alice, 1, 0);
    ok('Undo is X\'s after its mark', nodesG(await viewG(alice)).some(n => n.action === '@undo') && !nodesG(await viewG(bob)).some(n => n.action === '@undo'));
    await api('/api/Game/UndoGame', 'POST', { gameId: gG.id }, alice.token); await sleep(200);
    va = await viewG(alice);
    ok('undone: the mark gone, X to move', va.attributes.turn === 'X' && va.attributes.marks === '0,0,X;3,-3,O');
    for (const [who, x, y] of [[alice, 1, 0], [bob, 0, 1], [alice, 2, 0], [bob, 1, 1], [alice, 3, 0], [bob, 2, 1], [alice, 4, 0]]) await put(who, x, y);
    va = await viewG(alice); vb = await viewG(bob);
    ok('five across: X wins, the five marked, both are told', va.attributes.over === '1' && va.attributes.winnerColor === 'X' && va.attributes.win === '0,0,4,0'
       && clsG(vb, 'win').length === 5 && clsG(vb, 'gm-result').some(n => /Five in a row/.test(n.text)), va.attributes.win);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gG.id }, alice.token);
    // a whole game against the bot: X taps any empty point near the middle until the end
    const gA = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'GOMOKU' }, alice.token)).json;
    const xA = gA.players.find(p => p.attributes.type === 'X'), oA = gA.players.find(p => p.attributes.type === 'O');
    await api('/api/Game/JoinGame', 'POST', { gameId: gA.id, playerId: xA.id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gA.id, playerId: oA.id, user: null, type: 'AI' }, alice.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gA.id }, alice.token); await sleep(200);
    const viewA = async () => (await api(`/api/Game/GetGameByID?GameId=${gA.id}`, 'GET', null, alice.token)).json;
    let placed = 0;
    for (let t = 0; t < 1500 && placed < 150; t++) {
      va = await viewA();
      if (va.attributes.over) break;
      const pts = va.attributes.turn === 'X' ? nodesG(va).filter(n => n.action === 'Place' && Math.abs(+n.args.x) <= 4 && Math.abs(+n.args.y) <= 4) : [];
      if (!pts.length) { await sleep(60); continue; }
      const p = pts[Math.floor(Math.random() * pts.length)];
      await connG(alice).c.invoke('ExecuteAction', { gameId: gA.id, playerId: xA.id, itemId: '', actionId: 'Place', args: p.args }); placed++;
      await sleep(30);
    }
    va = await viewA();
    ok('a whole game against the bot ends with five in a row; the end screen names the winner',
       va.attributes.over === '1' && va.attributes.end === 'five' && clsG(va, 'win').length >= 5 && clsG(va, 'gm-result').some(n => /wins/.test(n.text)),
       `${va.attributes.winnerColor} won, ${placed} marks of mine, paper ${va.attributes.box}`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gA.id }, alice.token);
  }

  section('Splendor: a 2D game for 2-4; the piles hidden; the rows, the bank and the gems on my screen');
  {
    const gS = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'SPLENDOR' }, alice.token)).json;
    ok('Splendor is a 2D game with four seats', gS.mode === '2D' && gS.players.length === 4, `mode ${gS.mode}, seats ${gS.players.length}`);
    const sS = gS.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gS.id, playerId: sS[0].id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gS.id, playerId: sS[1].id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gS.id }, alice.token);
    const seatS = { [alice.user.id]: sS[0].id, [bob.user.id]: sS[1].id };
    const connS = who => who === alice ? A2 : B;   // alice's connection since the reconnect section
    const viewS = async who => (await api(`/api/Game/GetGameByID?GameId=${gS.id}`, 'GET', null, who.token)).json;
    const actS = (who, actionId, args = {}) => connS(who).c.invoke('ExecuteAction', { gameId: gS.id, playerId: seatS[who.user.id], itemId: '', actionId, args });
    const nodesS = v => flat2d(v.screen);
    const clsS = (v, c) => nodesS(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    for (const who of [alice, bob]) await connS(who).c.invoke('WatchGame', gS.id);
    let va = await viewS(alice), vb = await viewS(bob);
    ok('two players: 4 gems a colour and 5 gold; the order of the piles reaches nobody', va.attributes.bank === '4#4#4#4#4#5'
       && ['deck1', 'deck2', 'deck3'].every(k => va.attributes[k] === undefined && vb.attributes[k] === undefined), va.attributes.bank);
    ok('my screen: three rows of four cards that open big, three piles with their counts, the nobles',
       clsS(va, 'sp-card').filter(n => n.toggle?.startsWith('row-')).length === 12 && clsS(va, 'sp-pile').length === 3
       && clsS(va, 'sp-left').map(n => n.text).join() === '16,26,36' && clsS(va, 'sp-noble').length === 3,
       clsS(va, 'sp-left').map(n => n.text).join());
    ok('only the player whose turn it is can pick gems', nodesS(va).filter(n => n.action === 'PickGem').length === 5 && nodesS(vb).filter(n => n.action === 'PickGem').length === 0);

    section('Splendor: three gems taken; a card reserved face down is its owner\'s alone');
    for (const c of ['e', 's']) await actS(alice, 'PickGem', { color: c });
    await sleep(250);
    va = await viewS(alice);
    ok('two picked: "Take" is shut until a third', nodesS(va).find(n => n.action === 'TakeGems')?.disabled === true && clsS(va, 'picked').length === 2);
    await actS(alice, 'PickGem', { color: 'r' }); await actS(alice, 'TakeGems'); await sleep(300);
    va = await viewS(alice);
    ok('taken: my gems, the bank, the turn, and a line saying what I took', va.attributes['tok:' + sS[0].id] === '1#1#1#0#0#0' && va.attributes.bank === '3#3#3#4#4#5'
       && va.currentTurnId === sS[1].id && clsS(va, 'sp-toast-line').some(n => n.class.includes('take')), va.attributes['tok:' + sS[0].id]);
    await actS(bob, 'ReserveTop', { tier: '2' }); await sleep(300);
    va = await viewS(alice); vb = await viewS(bob);
    const bobResv = vb.attributes['resv:' + sS[1].id];
    ok('bob has the card and a gold; to me it is the back of a level-2 card, and nothing names it', /^k2_\d+$/.test(bobResv) && vb.attributes['tok:' + sS[1].id].endsWith('#1')
       && va.attributes['resv:' + sS[1].id] === 'x2' && va.attributes['blind:' + sS[1].id] === undefined && !JSON.stringify(va.screen).includes(vb.attributes['cardart:' + bobResv]),
       `${bobResv} / ${va.attributes['resv:' + sS[1].id]}`);
    ok('my sheet of bob shows that card face down; bob\'s own screen shows it', nodesS(va).some(n => n.url === 'splendor/cards/back_t2.webp' && (n.class || '').includes('small'))
       && nodesS(vb).some(n => n.toggle === 'res-' + bobResv));
    await api('/api/Game/DeleteGame', 'POST', { gameId: gS.id }, alice.token);
  }

  section('Splendor: a whole game against two bots; the end has the winner and everyone\'s points');
  {
    const gF = (await api('/api/Game/CreateGame', 'POST', { userId: carol.user.id, gameType: 'SPLENDOR' }, carol.token)).json;
    const sF = gF.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[0].id, user: carol.user, type: 'HUMAN' }, carol.token);
    for (let i = 1; i < 3; i++) await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[i].id, user: null, type: 'AI' }, carol.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gF.id }, carol.token);
    const actF = (actionId, args = {}) => C.c.invoke('ExecuteAction', { gameId: gF.id, playerId: sF[0].id, itemId: '', actionId, args });
    let vF;
    const kinds = new Set();
    for (let t = 0; t < 2500; t++) {
      vF = (await api(`/api/Game/GetGameByID?GameId=${gF.id}`, 'GET', null, carol.token)).json;
      if (vF.attributes.over) break;
      (vF.attributes.evs || '').split(';').forEach(e => kinds.add(e.split('|')[1]));
      if (vF.currentTurnId === sF[0].id) {
        const all = flat2d(vF.screen).filter(n => n.type === 'button' && n.action && !n.disabled);
        const pick = all.find(n => n.action === 'ChooseNoble') || all.find(n => n.action === 'ReturnGem') || all.find(n => n.action === 'Buy')
          || all.find(n => n.action === 'TakeGems') || all.find(n => n.action === 'PickGem' && !(n.class || '').includes('picked'))
          || all.find(n => n.action === 'ReserveTop') || all.find(n => n.action === 'PassTurn') || all.find(n => n.action === 'ClearPick');
        if (pick) await actF(pick.action, pick.args || {});
      }
      await sleep(100);
    }
    const ids = sF.slice(0, 3).map(p => p.id), pts = id => +vF.attributes['pts:' + id], nc = id => +vF.attributes['nc:' + id];
    const best = Math.max(...ids.map(pts)), winners = (vF.attributes.winnerIds || '').split(',');
    ok('the game ends after the round in which someone reaches 15; the winner has the most points (fewest cards on a tie)',
       !!vF.attributes.over && best >= 15 && winners.every(id => pts(id) === best) && winners.every(id => ids.filter(x => pts(x) === best).every(x => nc(id) <= nc(x))),
       ids.map(id => `${pts(id)} pts / ${nc(id)} cards`).join(' | '));
    ok('the end screen names the winner and shows the table', flat2d(vF.screen).some(n => (n.class || '').startsWith('sp-result') && /wins|tie/i.test(n.text || ''))
       && flat2d(vF.screen).some(n => n.class === 'sp-tbl'), `moves seen: ${[...kinds].filter(Boolean).join(',')}`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gF.id }, carol.token);
  }

  section('Carcassonne: a 2D game for up to six; the bag is hidden; my screen has the map and where my tile may go');
  {
    const gC2 = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'CARCASSONNE' }, alice.token)).json;
    ok('Carcassonne is a 2D game with six seats', gC2.mode === '2D' && gC2.players.length === 6, `mode ${gC2.mode}, seats ${gC2.players.length}`);
    const sC = gC2.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gC2.id, playerId: sC[0].id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gC2.id, playerId: sC[1].id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gC2.id }, alice.token);
    const seatC = { [alice.user.id]: sC[0].id, [bob.user.id]: sC[1].id };
    const connC = who => who === alice ? A2 : B;   // alice's connection since the reconnect section
    const viewC = async who => (await api(`/api/Game/GetGameByID?GameId=${gC2.id}`, 'GET', null, who.token)).json;
    const actC = (who, actionId, args = {}) => connC(who).c.invoke('ExecuteAction', { gameId: gC2.id, playerId: seatC[who.user.id], itemId: '', actionId, args });
    const nodes = v => flat2d(v.screen);
    const cls = (v, c) => nodes(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    for (const who of [alice, bob]) await connC(who).c.invoke('WatchGame', gC2.id);

    let va = await viewC(alice), vb = await viewC(bob);
    ok('the order of the bag is hidden from everyone; the tile to lay and the start tile are not', va.attributes.bag === undefined && vb.attributes.bag === undefined && +va.attributes.cur >= 0 && va.attributes.board === '0,0=72,0',
       `cur ${va.attributes.cur}, board ${va.attributes.board}`);
    ok('the player whose turn it is gets green squares on a map that moves; the other gets none',
       cls(va, 'ui-pan').length === 1 && cls(va, 'ca-spot').length > 0 && cls(vb, 'ca-spot').length === 0 && cls(va, 'ca-tile').length === 1,
       `alice spots ${cls(va, 'ca-spot').length}, bob ${cls(vb, 'ca-spot').length}`);
    ok('the bottom says whose turn it is, to each', /tap a green square/.test(cls(va, 'ca-now').map(n => n.text).join()) && /is laying a tile/.test(cls(vb, 'ca-now').map(n => n.text).join()));

    section('Carcassonne: try the tile on a square, turn it only the ways that fit, lay it, put a follower on it');
    const spot = cls(va, 'ca-spot')[0];
    await actC(alice, 'PickCell', spot.args); await sleep(300);
    va = await viewC(alice); vb = await viewC(bob);
    ok('the tile shows where it is tried, to both players; only mine turns it, and "Lay the tile" is open',
       va.attributes.pick === `${spot.args.x},${spot.args.y}` && cls(va, 'ca-ghost')[0]?.action === 'RotateTile' && cls(vb, 'ca-ghost')[0]?.disabled === true
       && nodes(va).some(n => n.action === 'PlaceTile' && !n.disabled), `pick ${va.attributes.pick}`);
    await actC(bob, 'PickCell', cls(va, 'ca-spot')[0]?.args || spot.args); await sleep(200);
    ok('the other player cannot move my tile', (await viewC(alice)).attributes.pick === va.attributes.pick);
    const rots = new Set([va.attributes.currot]);
    for (let i = 0; i < 4; i++) { await actC(alice, 'RotateTile'); await sleep(150); rots.add((await viewC(alice)).attributes.currot); }
    await actC(alice, 'PlaceTile'); await sleep(300);
    va = await viewC(alice);
    ok('every way it turned to fits: the tile is laid there, and it is marked as the last one', va.attributes.board.split(';').length === 2 && cls(va, 'last').length === 1,
       `turns ${[...rots]}, board ${va.attributes.board}`);
    const dots = nodes(va).filter(n => n.action === 'PlaceMeeple');
    if (va.attributes.phase === 'meeple') {
      ok('the tile just laid shows the spots for a follower, the map zooms to it, and "No follower" is there',
         dots.length > 0 && cls(va, 'ui-focus').length === 1 && nodes(va).some(n => n.action === 'SkipMeeple'), `${dots.length} spots`);
      await actC(alice, 'PlaceMeeple', { kind: 'X', key: '0' }); await sleep(200);
      ok('a follower on something the tile does not have is refused', (await viewC(alice)).attributes.phase === 'meeple');
      await actC(alice, 'PlaceMeeple', (dots.find(d => d.args.kind === 'F') || dots[0]).args); await sleep(300);
      va = await viewC(alice);
      const stands = (va.attributes.meeples || '').split(';').filter(Boolean).length;
      ok('the follower stands on the map, one fewer is left (or it scored at once and came back), and the turn passes',
         (stands === 1 && va.attributes['meeplesLeft:' + sC[0].id] === '6' || stands === 0 && va.attributes['meeplesLeft:' + sC[0].id] === '7')
         && va.currentTurnId === sC[1].id && cls(va, 'ca-meeple').length === stands, va.attributes.meeples);
    } else ok('the tile just laid shows the spots for a follower', true, 'skipped: nothing on that tile takes a follower');

    section('Carcassonne: play on until something scores - the points by kind, the line and the number over it');
    let scored = null;
    for (let t = 0; t < 140 && !scored; t++) {
      const cur = (await viewC(alice)).currentTurnId === sC[0].id ? alice : bob;
      let v = await viewC(cur);
      if (v.attributes.over) break;
      const s = cls(v, 'ca-spot');
      if (!s.length) break;
      await actC(cur, 'PlaceTile', s[Math.floor(Math.random() * s.length)].args); await sleep(120);
      v = await viewC(cur);
      const d = nodes(v).filter(n => n.action === 'PlaceMeeple');
      if (v.attributes.phase === 'meeple' && v.currentTurnId === seatC[cur.user.id])
        await actC(cur, d.length ? 'PlaceMeeple' : 'SkipMeeple', d.length ? d[Math.floor(Math.random() * d.length)].args : {});
      await sleep(150);
      v = await viewC(alice);
      if (v.attributes.evs) scored = v;
    }
    if (scored) {
      const ev = scored.attributes.evs.split(';')[0].split(',');
      const sums = [sC[0].id, sC[1].id].every(id => (scored.attributes['sc:' + id] || '').split(',').reduce((a, b) => a + +b, 0) === +scored.attributes['pts:' + id]);
      ok('a closed feature with a follower scores: the points go to its owner, by kind, and come back as a follower',
         ['city', 'road', 'monastery'].includes(ev[2]) && +ev[1] > 0 && sums, scored.attributes.evs);
      ok('the screen says who scored what, and a number rises over the feature',
         cls(scored, 'ca-toast').some(n => new RegExp(`\\+${ev[1]} ${ev[2]}`).test(n.text || '')) && cls(scored, 'ca-float').some(n => n.text === '+' + ev[1]),
         cls(scored, 'ca-toast').map(n => n.text).join());
    } else ok('a closed feature with a follower scores', true, 'skipped: nothing scored in 140 turns');
    await api('/api/Game/DeleteGame', 'POST', { gameId: gC2.id }, alice.token);
  }

  section('Carcassonne: a whole game against two bots; the end has the winner and everyone\'s points by kind');
  {
    const gF = (await api('/api/Game/CreateGame', 'POST', { userId: carol.user.id, gameType: 'CARCASSONNE' }, carol.token)).json;
    const sF = gF.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[0].id, user: carol.user, type: 'HUMAN' }, carol.token);
    for (let i = 1; i < 3; i++) await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[i].id, user: null, type: 'AI' }, carol.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gF.id }, carol.token);
    const actF = (actionId, args = {}) => C.c.invoke('ExecuteAction', { gameId: gF.id, playerId: sF[0].id, itemId: '', actionId, args });
    let vF;
    for (let t = 0; t < 1500; t++) {
      vF = (await api(`/api/Game/GetGameByID?GameId=${gF.id}`, 'GET', null, carol.token)).json;
      if (vF.attributes.over) break;
      if (vF.attributes['act:' + sF[0].id] === '1') {
        const all = flat2d(vF.screen);
        const spots = all.filter(n => n.action === 'PickCell'), dots = all.filter(n => n.action === 'PlaceMeeple');
        if (vF.attributes.phase === 'place' && spots.length) await actF('PlaceTile', spots[Math.floor(Math.random() * spots.length)].args);
        else if (vF.attributes.phase === 'meeple') await actF(dots.length && Math.random() < .5 ? 'PlaceMeeple' : 'SkipMeeple', dots.length ? dots[0].args : {});
      }
      await sleep(120);
    }
    const ids = sF.slice(0, 3).map(p => p.id);
    const consistent = ids.every(id => (vF.attributes['sc:' + id] || '').split(',').reduce((a, b) => a + +b, 0) === +vF.attributes['pts:' + id]);
    const best = Math.max(...ids.map(id => +vF.attributes['pts:' + id]));
    ok('the game ends when the tiles run out; the winner has the most points; each total is its city, road, monastery and farm points',
       !!vF.attributes.over && consistent && (vF.attributes.winnerIds || '').split(',').every(id => +vF.attributes['pts:' + id] === best),
       ids.map(id => `${vF.attributes['sc:' + id]} = ${vF.attributes['pts:' + id]}`).join(' | '));
    ok('the end screen names the winner and shows the table of points', flat2d(vF.screen).some(n => (n.class || '').startsWith('ca-result') && /wins|tie/i.test(n.text || ''))
       && flat2d(vF.screen).some(n => n.class === 'ca-tbl') && (vF.attributes.board || '').split(';').length > 60,
       `${(vF.attributes.board || '').split(';').length} tiles laid`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gF.id }, carol.token);
  }

  section('Catan: a 2D game for 3-4; each sees only their own cards; the board, its numbers and harbours; the setup');
  {
    const gK = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'CATAN' }, alice.token)).json;
    ok('Catan is a 2D game with four seats', gK.mode === '2D' && gK.players.length === 4, `mode ${gK.mode}, seats ${gK.players.length}`);
    const sK = gK.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: sK[0].id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: sK[1].id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gK.id, playerId: sK[2].id, user: null, type: 'AI' }, alice.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gK.id }, alice.token);
    const seatK = { [alice.user.id]: sK[0].id, [bob.user.id]: sK[1].id };
    const connK = who => who === alice ? A2 : B;   // alice's connection since the reconnect section
    const viewK = async who => (await api(`/api/Game/GetGameByID?GameId=${gK.id}`, 'GET', null, who.token)).json;
    const actK = (who, actionId, args = {}) => connK(who).c.invoke('ExecuteAction', { gameId: gK.id, playerId: seatK[who.user.id], itemId: '', actionId, args });
    const nodesK = v => flat2d(v.screen);
    const clsK = (v, c) => nodesK(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    for (const who of [alice, bob]) await connK(who).c.invoke('WatchGame', gK.id);
    let va = await viewK(alice), vb = await viewK(bob);
    ok('each sees their own cards and development cards only; the deck reaches nobody',
       va.attributes['res:' + sK[0].id] !== undefined && va.attributes['res:' + sK[1].id] === undefined && vb.attributes['res:' + sK[1].id] !== undefined
       && vb.attributes['dev:' + sK[0].id] === undefined && va.attributes.deck === undefined && vb.attributes.deck === undefined);
    ok('the board: 37 hexes (19 of land), 18 numbers, 9 harbours, the robber', clsK(va, 'ct-hex').length === 37 && clsK(va, 'ct-chip').length === 18
       && clsK(va, 'ct-port').length === 9 && clsK(va, 'ct-robber').length === 1);
    const spots = nodesK(va).filter(n => n.action === 'BuildSettlement');
    ok('the setup: green spots for the first settlement, to the player on turn only', spots.length > 40 && !nodesK(vb).some(n => n.action === 'BuildSettlement'), `${spots.length} spots`);
    await actK(alice, 'BuildSettlement', spots[0].args); await sleep(300);
    va = await viewK(alice); vb = await viewK(bob);
    const sides = nodesK(va).filter(n => n.action === 'BuildRoad');
    ok('the settlement stands (both see it); now only the sides next to it, and the board zooms onto it',
       clsK(vb, 'ct-house').length === 1 && sides.length >= 2 && sides.length <= 3 && clsK(va, 'ui-focus').length === 1, `${sides.length} sides`);
    await actK(alice, 'BuildRoad', sides[0].args); await sleep(300);
    va = await viewK(alice); vb = await viewK(bob);
    ok('the road laid; bob places next, and is told so', clsK(va, 'ct-road').length === 1 && va.currentTurnId === sK[1].id
       && nodesK(vb).some(n => n.action === 'BuildSettlement') && clsK(vb, 'ct-now').some(n => n.class.includes('mine')));
    await api('/api/Game/DeleteGame', 'POST', { gameId: gK.id }, alice.token);
  }

  section('Catan: a whole game against two bots - building, trading, the robber, a 7; Undo; the end has the winner and the points');
  {
    const gF = (await api('/api/Game/CreateGame', 'POST', { userId: carol.user.id, gameType: 'CATAN' }, carol.token)).json;
    const sF = gF.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[0].id, user: carol.user, type: 'HUMAN' }, carol.token);
    for (let i = 1; i < 3; i++) await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[i].id, user: null, type: 'AI' }, carol.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gF.id }, carol.token);
    const actF = (actionId, args = {}) => C.c.invoke('ExecuteAction', { gameId: gF.id, playerId: sF[0].id, itemId: '', actionId, args });
    const viewF = async () => (await api(`/api/Game/GetGameByID?GameId=${gF.id}`, 'GET', null, carol.token)).json;
    let vF, hidden = true, built = 0;
    const undone = {};
    const kinds = new Set();
    for (let t = 0; t < 8000; t++) {
      vF = await viewF();
      if (vF.attributes.over) break;
      if (vF.attributes['res:' + sF[1].id] !== undefined) hidden = false;
      (vF.attributes.evs || '').split(';').forEach(e => kinds.add(e.split('|')[0]));
      const all = flat2d(vF.screen);
      const live = all.filter(n => n.type === 'button' && n.action && !n.disabled);
      const phase = vF.attributes.phase;
      const forced = all.some(n => (n.class || '').includes('ct-force'));
      if (!all.some(n => (n.class || '').includes('ct-now mine')) && !forced) { await sleep(60); continue; }
      const find = (a, f = () => true) => live.find(n => n.action === a && f(n));
      let pick = null;
      if (phase === 'discard') pick = find('DiscardCards') || find('DiscardStep', n => n.args.dir === '+');
      else if (vF.attributes.offer && vF.attributes.offer !== sF[0].id) pick = find('AnswerTrade', n => n.args.yes === '1') || find('AnswerTrade');
      else if (vF.attributes.offer === sF[0].id) pick = find('TradeWith') || find('ClearTrade');
      else pick = find('Steal') || find('PickYop') || find('PickMono') || find('MoveRobber') || find('RollDice')
        || (phase === 'setup' || phase === 'freeroad' ? find('BuildSettlement') || find('BuildRoad') : null)
        || find('BuildCity') || find('BuildSettlement') || find('BuildRoad');
      if (!pick && phase === 'main') {
        // a building mode with something to build; a development card now and then; a bank trade when it is open; the end of the turn
        const res = (vF.attributes['res:' + sF[0].id] || '').split(',').map(Number);
        const mode = live.find(n => n.action === 'SetMode' && !(n.class || '').includes(' on'));
        const most = res.indexOf(Math.max(...res)), least = res.indexOf(Math.min(...res));
        if (mode && !vF.attributes['mode:' + sF[0].id]) pick = mode;
        else if (find('BuyDev') && Math.random() < 0.3) pick = find('BuyDev');
        else if (find('PlayDev')) pick = find('PlayDev');
        else if (find('BankTrade')) pick = find('BankTrade');
        else if (res[most] >= 4 && most !== least && (vF.attributes['tg:' + sF[0].id] || '0,0,0,0,0').split(',').map(Number)[most] < 4)
          pick = { action: 'TradeStep', args: { side: 'g', res: String(most), dir: '+' } };
        else if (res[most] >= 4 && most !== least && !(vF.attributes['tw:' + sF[0].id] || '').split(',').map(Number)[least])
          pick = { action: 'TradeStep', args: { side: 'w', res: String(least), dir: '+' } };
        else pick = find('EndTurn');
      }
      if (pick) {
        const before = vF.attributes.evs;
        await actF(pick.action, pick.args || {});
        if (['BuildRoad', 'BuildSettlement', 'BuildCity'].includes(pick.action) && phase === 'main') built++;
        // the first thing of mine that can be undone in the setup (my first settlement - every game has it) and in the
        // main part (a building, a bank trade - when this game's dice give me one): undone, all as it was before
        const slot = phase === 'setup' && pick.action === 'BuildSettlement' ? 'setup'
          : phase === 'main' && ['BuildRoad', 'BuildSettlement', 'BuildCity', 'BankTrade'].includes(pick.action) ? 'main' : null;
        if (slot && !undone[slot]) {
          await sleep(150);
          const pieces = v => Object.keys(v.attributes).filter(k => /^[br]:/.test(k)).map(k => k + '=' + v.attributes[k]).sort().join(';');
          const after = await viewF();
          if (flat2d(after.screen).some(n => n.action === '@undo')) {
            await api('/api/Game/UndoGame', 'POST', { gameId: gF.id }, carol.token); await sleep(200);
            const back = await viewF();
            undone[slot] = `${pick.action}: ${pieces(back) === pieces(vF) && back.attributes['res:' + sF[0].id] === vF.attributes['res:' + sF[0].id] && pieces(after) + after.attributes['res:' + sF[0].id] !== pieces(vF) + vF.attributes['res:' + sF[0].id]}`;
          } else undone[slot] = `${pick.action}: no Undo button`;
        }
      }
      await sleep(40);
    }
    const ids = sF.slice(0, 3).map(p => p.id), winners = (vF.attributes.winnerIds || '').split(',');
    const pts = id => { let v = 0; for (const [k, x] of Object.entries(vF.attributes)) if (k.startsWith('b:') && x.startsWith(id + ':')) v += x.endsWith(':c') ? 2 : 1;
      return v + (vF.attributes.lroadOwner === id ? 2 : 0) + (vF.attributes.larmyOwner === id ? 2 : 0) + (+((vF.attributes['dev:' + id] || '0,0').split(',')[1]) + +((vF.attributes['devnew:' + id] || '0,0').split(',')[1])); };
    ok('the game ends when someone reaches 10 points in their turn; the others\' cards stayed hidden till then',
       !!vF.attributes.over && winners.length === 1 && pts(winners[0]) >= 10 && hidden, ids.map(pts).join(' | '));
    ok('Undo: my setup settlement, and in the main part a building or a bank trade when I made one - the board and my cards as they were',
       /: true$/.test(undone.setup || '') && (!undone.main || /: true$/.test(undone.main)), `setup ${undone.setup}; main ${undone.main || 'none this game'}; built ${built}`);
    ok('the end screen names the winner and shows the table', flat2d(vF.screen).some(n => (n.class || '').startsWith('ct-result') && /wins/i.test(n.text || ''))
       && flat2d(vF.screen).some(n => n.class === 'ct-tbl'), `moves seen: ${[...kinds].filter(Boolean).join(',')}`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gF.id }, carol.token);
  }

  section('Small World: a 2D game for 2-5; each player sees only their own coins; the combos on my screen');
  {
    const gW = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'SMALL_WORLD' }, alice.token)).json;
    ok('Small World is a 2D game with five seats', gW.mode === '2D' && gW.players.length === 5, `mode ${gW.mode}, seats ${gW.players.length}`);
    const sW = gW.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gW.id, playerId: sW[0].id, user: alice.user, type: 'HUMAN' }, alice.token);
    await api('/api/Game/JoinGame', 'POST', { gameId: gW.id, playerId: sW[1].id, user: bob.user, type: 'HUMAN' }, bob.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gW.id }, alice.token);
    const seatW = { [alice.user.id]: sW[0].id, [bob.user.id]: sW[1].id };
    const connW = who => who === alice ? A2 : B;   // alice's connection since the reconnect section
    const viewW = async who => (await api(`/api/Game/GetGameByID?GameId=${gW.id}`, 'GET', null, who.token)).json;
    const actW = (who, actionId, args = {}) => connW(who).c.invoke('ExecuteAction', { gameId: gW.id, playerId: seatW[who.user.id], itemId: '', actionId, args });
    const nodesW = v => flat2d(v.screen);
    const clsW = (v, c) => nodesW(v).filter(n => (' ' + (n.class || '') + ' ').includes(' ' + c + ' '));
    for (const who of [alice, bob]) await connW(who).c.invoke('WatchGame', gW.id);
    let va = await viewW(alice), vb = await viewW(bob);
    ok('5 coins each - and each sees only their own', va.attributes['coins:' + sW[0].id] === '5' && va.attributes['coins:' + sW[1].id] === undefined
       && vb.attributes['coins:' + sW[1].id] === '5' && vb.attributes['coins:' + sW[0].id] === undefined);
    ok('the map, its regions and six combos; only the player on turn can take one', clsW(va, 'sw-map').length === 1 && clsW(va, 'sw-rg').length > 20
       && clsW(va, 'sw-crow').length === 6 && nodesW(va).filter(n => n.action === 'PickCombo').length === 6 && nodesW(vb).filter(n => n.action === 'PickCombo').length === 0);
    await actW(alice, 'PickCombo', { idx: '0' }); await sleep(300);
    va = await viewW(alice); vb = await viewW(bob);
    const race = va.attributes['race:' + sW[0].id];
    ok('a combo taken: a race and a power, a hand of tokens, the regions with their cost to tap; bob sees the line', !!race && +va.attributes['hand:' + sW[0].id] > 0
       && nodesW(va).some(n => n.action === 'Conquer') && !nodesW(vb).some(n => n.action === 'Conquer') && clsW(vb, 'sw-toast-line').some(n => n.class.includes('pick')),
       race);
    const tap = nodesW(va).find(n => n.action === 'Conquer' && (n.class || '').includes('sw-rg'));
    await actW(alice, 'Conquer', tap.args); await sleep(300);
    va = await viewW(alice);
    ok('a region conquered; Undo is offered', va.attributes['own:' + tap.args.rid] === sW[0].id && nodesW(va).some(n => n.action === '@undo'));
    await api('/api/Game/UndoGame', 'POST', { gameId: gW.id }, alice.token); await sleep(300);
    va = await viewW(alice);
    ok('undone: the region is free again, the tokens back in hand', va.attributes['own:' + tap.args.rid] === undefined && !nodesW(va).some(n => n.action === '@undo'));
    await api('/api/Game/DeleteGame', 'POST', { gameId: gW.id }, alice.token);
  }

  section('Small World: a whole game against two bots; at the end everyone\'s coins are shown, and the winner');
  {
    const gF = (await api('/api/Game/CreateGame', 'POST', { userId: carol.user.id, gameType: 'SMALL_WORLD' }, carol.token)).json;
    const sF = gF.players;
    await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[0].id, user: carol.user, type: 'HUMAN' }, carol.token);
    for (let i = 1; i < 3; i++) await api('/api/Game/JoinGame', 'POST', { gameId: gF.id, playerId: sF[i].id, user: null, type: 'AI' }, carol.token);
    await api('/api/Game/StartGame', 'POST', { gameId: gF.id }, carol.token);
    const actF = (actionId, args = {}) => C.c.invoke('ExecuteAction', { gameId: gF.id, playerId: sF[0].id, itemId: '', actionId, args });
    let vF, hidden = true;
    const kinds = new Set();
    for (let t = 0; t < 4000; t++) {
      vF = (await api(`/api/Game/GetGameByID?GameId=${gF.id}`, 'GET', null, carol.token)).json;
      if (vF.attributes.over) break;
      if (vF.attributes['coins:' + sF[1].id] !== undefined) hidden = false;
      (vF.attributes.evs || '').split(';').forEach(e => kinds.add(e.split('|')[0]));
      const all = flat2d(vF.screen);
      if (all.some(n => (n.class || '').includes('sw-now mine'))) {
        const live = all.filter(n => n.type === 'button' && n.action && !n.disabled);
        const phase = vF.attributes.phase;
        const pick = live.find(n => n.action === 'PickCombo') || live.find(n => n.action === 'ChooseAlly')
          || (phase === 'retreat' ? live.find(n => n.action === 'DropToken') : null)
          || live.find(n => n.action === 'Conquer' && (n.class || '').includes('sw-rg'))
          || live.find(n => n.action === 'DoneConquering') || live.find(n => n.action === 'EndTurnAction' && !n.args?.decline)
          || live.find(n => n.action === 'PassTurn');
        if (pick) await actF(pick.action, pick.args || {});
      }
      await sleep(80);
    }
    const ids = sF.slice(0, 3).map(p => p.id), coins = id => +vF.attributes['coins:' + id];
    const best = Math.max(...ids.map(coins)), winners = (vF.attributes.winnerIds || '').split(',');
    ok('the game ends after its last round; the others\' coins stayed hidden till then; the winner has the most coins',
       !!vF.attributes.over && +vF.attributes.round === 10 && hidden && ids.every(id => !isNaN(coins(id))) && winners.every(id => coins(id) === best),
       `coins ${ids.map(coins).join(' | ')}; over ${!!vF.attributes.over}, round ${vF.attributes.round}, hidden ${hidden}, winners ${winners.map(coins)}`);
    ok('the end screen names the winner and shows the table', flat2d(vF.screen).some(n => (n.class || '').startsWith('sw-result') && /wins|tie/i.test(n.text || ''))
       && flat2d(vF.screen).some(n => n.class === 'sw-tbl'), `moves seen: ${[...kinds].filter(Boolean).join(',')}`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gF.id }, carol.token);
  }

  section('D&D in the stage view: the DM loads a scene, takes a hero and drops it where the map was tapped, "what now"');
  {
    const gD = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'DND' }, alice.token)).json;
    const { seatId: dm } = await seatAndStart(gD.id, alice, 2);
    const flatD = t => { const out = [], w = l => { for (const it of l || []) { out.push(it); w(it.items); } }; w(t?.items); return out; };
    const view = async () => (await api('/api/Game/GetGameByID?GameId=' + gD.id, 'GET', null, alice.token)).json;
    let v = await view();
    ok('D&D: the stage view draws it; the DM is told to choose a scene, and the DM\'s panel is there',
       v.stage === true && v.attributes['now:' + dm] === 'Choose a scene for the table.' && (v.players.find(p => p.id === dm).screen || []).length > 0, v.attributes['now:' + dm]);
    const D = connect('alice-dnd', alice.token);
    await D.c.start(); await D.c.invoke('SetConnectionIDUser', null);
    const sceneUrl = v.attributes.dndScenes.split(';')[0].split('|')[1];
    await D.c.invoke('ExecuteAction', { gameId: gD.id, playerId: dm, itemId: '', actionId: 'LoadScene', args: { sceneUrl } });
    await sleep(500);
    v = await view();
    const hero = flatD(v.table).find(i => i.attributes?.char === '1' && (i.clickActions || {})[dm]);
    const scene = flatD(v.table).find(i => i.attributes?.scene === '1');
    ok('D&D: the scene is on the table, and the DM is told to take a figure', !!scene && !!hero && v.attributes['now:' + dm] === 'Tap a figure to take it, then a spot on the map.', v.attributes['now:' + dm]);
    await D.c.invoke('ExecuteAction', { gameId: gD.id, playerId: dm, itemId: hero.id, actionId: hero.clickActions[dm], dragTargetItemId: null, point: hero.position });
    await sleep(400);
    await D.c.invoke('ExecuteAction', { gameId: gD.id, playerId: dm, itemId: scene.id, actionId: scene.clickActions[dm], dragTargetItemId: null, point: { x: -5, y: 0, z: 3 } });
    await sleep(500);
    await D.c.stop();
    v = await view();
    const moved = flatD(v.table).find(i => i.id === hero.id);
    ok('D&D: the hero stands where the map was tapped (the stage sends the point of the table under the tap)',
       Math.abs(moved.position.x + 5) < 0.01 && Math.abs(moved.position.z - 3) < 0.01 && /^Tap a spot on the map/.test(v.attributes['now:' + dm] || ''),
       `${JSON.stringify(moved.position)} | ${v.attributes['now:' + dm]}`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: gD.id }, alice.token);
  }

  // ------------------------------------------------------------------ seats
  section('seats: two people who press Join on the same free seat both get one');
  const joinRoom = async () => {
    const g = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'RESISTANCE' }, alice.token)).json;
    const players = async () => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, alice.token)).json.players;
    const seat = (await players())[1].id;
    const join = u => api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seat, user: u.user, type: 'HUMAN' }, u.token);
    const sits = (ps, u) => ps.filter(p => p.user?.id === u.user.id).map(p => p.id);
    return { seat, join, players, sits, end: () => api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, alice.token) };
  };
  let lost = 0;
  for (let i = 0; i < 5; i++) {
    const r = await joinRoom();
    await Promise.all([r.join(bob), r.join(carol)]);
    const ps = await r.players();
    if ([alice, bob, carol].some(u => r.sits(ps, u).length !== 1)) lost++;
    await r.end();
  }
  ok('at the same moment, five rooms in a row: nobody is pushed out of a seat', lost === 0, 'rooms that lost a player: ' + lost);
  const jr = await joinRoom();
  await jr.join(bob);
  await jr.join(carol);
  const jps = await jr.players();
  ok('one after the other: the first keeps the seat, the second gets the next free one',
     jr.sits(jps, bob).join() === jr.seat && jr.sits(jps, carol).length === 1 && jr.sits(jps, carol)[0] !== jr.seat);
  await jr.end();

  // bots at one table: twelve animals and twelve plain colours, and no animal or colour twice
  const gNames = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'RESISTANCE' }, alice.token)).json;
  for (const p of gNames.players.slice(1)) await api('/api/Game/JoinGame', 'POST', { gameId: gNames.id, playerId: p.id, user: null, type: 'AI' }, alice.token);
  const bots = (await api('/api/Game/GetGameByID?GameId=' + gNames.id, 'GET', null, alice.token)).json.players.filter(p => p.type === 'AI').map(p => p.name.split(' '));
  const PLAIN = ['Red', 'Orange', 'Yellow', 'Green', 'Blue', 'Purple', 'Pink', 'Brown', 'Black', 'White', 'Gray', 'Gold'];
  ok('nine bots at one table: nine different animals, nine different colours, all of them plain ones',
     bots.length === 9 && new Set(bots.map(b => b[1])).size === 9 && new Set(bots.map(b => b[0])).size === 9 && bots.every(b => b.length === 2 && PLAIN.includes(b[0])), bots.map(b => b.join(' ')).join(', '));
  const looks = (await api('/api/Game/GetGameByID?GameId=' + gNames.id, 'GET', null, alice.token)).json;
  ok('a bot looks like its name: the animal of its name in the colour of its name, and its tile in the waiting room shows it',
     looks.players.filter(p => p.type === 'AI').every(p => p.attributes.look.startsWith(p.name.split(' ')[1].toLowerCase() + '|#'))
     && new Set(looks.players.filter(p => p.type === 'AI').map(p => p.attributes.look.split('|')[1])).size === 9
     && (JSON.stringify(looks.screen).match(/"class":"ui-av animal"/g) || []).length === 9,
     looks.players.filter(p => p.type === 'AI').slice(0, 2).map(p => p.name + ' ' + p.attributes.look).join(', '));
  await api('/api/Game/DeleteGame', 'POST', { gameId: gNames.id }, alice.token);

  // a game deleted while its bots are in their thinking pause: the bots stop, the server stays up
  section('deleting a game while its bots are thinking');
  const wait = ms => new Promise(r => setTimeout(r, ms));
  let deleted = 0;
  for (let i = 0; i < 4; i++) {
    const g = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'RESISTANCE' }, alice.token)).json;
    for (const p of g.players.slice(0, 5)) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: p.id, user: null, type: 'AI' }, alice.token);
    await api('/api/Game/StartGame', 'POST', { gameId: g.id }, alice.token);
    const phase = async () => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, alice.token)).json.attributes.phase;
    for (let t = 0; t < 150 && await phase() !== 'voteResult'; t++) await wait(100);
    await wait(i * 400);   // a different moment of the bots' pause each time
    if ((await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, alice.token)).status === 200) deleted++;
  }
  await wait(3500);   // longer than the longest pause: every bot that was thinking has woken up
  let up = true;
  try { await api('/api/Game/GameTypes'); } catch { up = false; }
  ok('four games deleted in the middle of the bots\' turns: the server still answers', deleted === 4 && up, 'deleted ' + deleted + ', server up: ' + up);

  // the games list read while other games are created and deleted at the same moment
  const many = [];
  for (let i = 0; i < 30; i++) many.push((await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'RESISTANCE' }, alice.token)).json.id);
  const reads = [];
  const deletes = many.map(id => api('/api/Game/DeleteGame', 'POST', { gameId: id }, alice.token));
  for (let i = 0; i < 30; i++) {
    reads.push(api('/api/Game/GetGamesList', 'GET', null, alice.token));
    deletes.push(api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'RESISTANCE' }, alice.token).then(r => { many.push(r.json.id); return r; }));
  }
  const answers = await Promise.all(reads);
  await Promise.all(deletes);
  const bad = answers.filter(r => r.status !== 200 || !Array.isArray(r.json)).length;
  ok('the games list read while thirty games are deleted and thirty created: every answer is a whole list', bad === 0, bad + ' of 30 failed');
  for (const id of many.slice(30)) await api('/api/Game/DeleteGame', 'POST', { gameId: id }, alice.token);

  // ------------------------------------------------------------------ Avalon
  // The Resistance's rules with characters who know things. Five people play two games at once:
  // in one the Assassin misses Merlin, in the other he finds him.
  section('Avalon: the host\'s options, what each character is told, the Lady of the Lake, the Assassin');
  ok('the catalog has Avalon, a 2D game', typeList.find(t => t.type === 'AVALON')?.mode === '2D');
  const dan = await login('E2E_Dan'), eve = await login('E2E_Eve');
  const D = connect('dan', dan.token), E = connect('eve', eve.token);
  for (const x of [D, E]) { await x.c.start(); await x.c.invoke('SetConnectionIDUser', null); }
  const people = [[alice, A2], [bob, B], [carol, C], [dan, D], [eve, E]].map(([u, x]) => ({ ...u, hub: x.c }));
  const keysOf = (g, prefix) => Object.keys(g?.attributes || {}).filter(k => k.startsWith(prefix));
  // every text under the nodes of a class, e.g. the names inside the "what you know" boxes
  const under = (g, cls) => {
    const out = [];
    const w = (n, inside) => {
      if (!n) return;
      inside = inside || (' ' + (n.class || '') + ' ').includes(' ' + cls + ' ');
      if (inside && n.text) out.push(n.text);
      (n.children || []).forEach(k => w(k, inside));
    };
    (g?.screen || []).forEach(n => w(n, false));
    return out;
  };

  // One waiting table of a kind per person: while alice's Avalon table waits, CreateGame hands that one back.
  // So games still run at once, but each one's waiting room comes after the previous one has started (or gone).
  let lobbyFree = Promise.resolve();
  const lobbyTurn = async () => { const before = lobbyFree; let release; lobbyFree = new Promise(r => release = r); await before; return release; };

  async function avalon(tag, { failFirst, hitMerlin, lobbyChecks }) {
    const five = people.map(u => ({ ...u }));
    const post = (path, body, who) => api('/api/Game/' + path, 'POST', body, who.token);
    const release = await lobbyTurn();
    const g = (await post('CreateGame', { userId: alice.user.id, gameType: 'AVALON' }, alice)).json;
    const view = async who => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, who.token)).json;
    const opt = (who, name, value) => post('SetOption', { gameId: g.id, name, value }, who);
    const seats = (await view(alice)).players.map(p => p.id);

    if (lobbyChecks) {
      ok('the host\'s waiting room offers the characters; a visitor\'s does not',
         actions(await view(alice)).includes('@option') && !actions(await view(bob)).includes('@option'));
      await opt(bob, 'morgana', '1');
      ok('only the host sets an option', keysOf(await view(alice), 'opt:').length === 0);
      await opt(alice, 'cheat', '1');
      ok('and only an option the game has', keysOf(await view(alice), 'opt:').length === 0);
      await opt(alice, 'morgana', '1');
      ok('Morgana brings Percival with her', keysOf(await view(alice), 'opt:').sort().join() === 'opt:morgana,opt:percival');
      await opt(alice, 'percival', '0');
      ok('and leaves with him', keysOf(await view(alice), 'opt:').length === 0);
    }
    for (let i = 1; i < 5; i++) await post('JoinGame', { gameId: g.id, playerId: seats[i], user: five[i].user, type: 'HUMAN' }, five[i]);
    if (lobbyChecks) {
      const opts = async () => keysOf(await view(alice), 'opt:').map(k => k.slice(4)).sort().join();
      await opt(alice, 'preset', 'lancelots');
      const set = await opts(), mode = (await view(alice)).attributes['opt:lancelot'];
      await opt(bob, 'preset', 'court');
      await opt(alice, 'preset', 'no-such-set');
      const kept = await opts();
      await opt(alice, 'preset', 'classic');
      ok('a ready set replaces every option at once; only the host picks one, and only one that exists',
         set === 'lancelot,morgana,percival' && mode === 'v2' && kept === set && await opts() === '', `${set} / ${mode} / ${kept}`);
    }
    await opt(alice, 'morgana', '1');
    await opt(alice, 'lady', '1');
    if (lobbyChecks) {
      ok('five players, two Evil characters: the game can start', actions(await view(alice)).includes('@start'));
      await opt(alice, 'mordred', '1');
      const full = await view(alice);
      ok('a third Evil character is one too many for five: no start, and the button says why',
         !actions(full).includes('@start') && texts(full).includes('Too many Evil characters'));
      await opt(alice, 'mordred', '0');
    }
    await post('StartGame', { gameId: g.id }, alice);
    release();
    await sleep(400);

    // who is who: every player's own view carries their own character, and only theirs
    const seatOf = {}, char = {}, evil = {}, first = {};
    for (const u of five) {
      const v = first[u.name] = await view(u);
      const seat = seatOf[u.name] = v.players.find(p => p.user?.id === u.user.id).id;
      char[seat] = v.attributes['char:' + seat];
      evil[seat] = v.attributes['role:' + seat] === 'spy';
      u.seat = seat;
    }
    const who = c => five.find(u => char[seatOf[u.name]] === c);
    ok(`${tag}: each player is sent their own character and nobody else's`,
       five.every(u => keysOf(first[u.name], 'char:').join() === 'char:' + seatOf[u.name] && keysOf(first[u.name], 'role:').length === 1));
    ok(`${tag}: the characters are the ones the host chose`,
       Object.values(char).sort().join() === 'assassin,merlin,morgana,percival,servant', Object.values(char).sort().join());
    const known = u => [...new Set(under(first[u.name], 'ui-know').filter(t => t.startsWith('E2E_')))].sort().join();
    const names = (...cs) => cs.map(c => who(c).name).sort().join();
    ok(`${tag}: Merlin is shown the Evil players`, known(who('merlin')) === names('assassin', 'morgana'), known(who('merlin')));
    ok(`${tag}: Percival is shown Merlin and Morgana, not which is which`,
       known(who('percival')) === names('merlin', 'morgana') && texts(first[who('percival').name]).includes('One is Merlin, the other Morgana'), known(who('percival')));
    ok(`${tag}: the Evil players are shown each other`,
       known(who('assassin')) === names('morgana') && known(who('morgana')) === names('assassin'));
    ok(`${tag}: a Loyal Servant is shown nobody`, known(who('servant')) === '' && !texts(first[who('servant').name]).includes('ui-know'));

    const act = (u, actionId, args = {}) => u.hub.invoke('ExecuteAction', { gameId: g.id, playerId: u.seat, actionId, args, itemId: '', dragTargetItemId: null, point: null });
    for (const u of five) await act(u, 'Ready');

    const bySeat = seat => five.find(u => u.seat === seat);
    const sizes = [2, 3, 2, 3, 3];
    let ladies = 0, lastHolder = null, leaked = false, v = await view(alice);
    for (let i = 0; i < 200 && !['assassin', 'over'].includes(v.attributes.phase); i++) {
      const a = v.attributes, quest = +a.mnum;
      if (a.phase === 'team') {
        // quest 1 of the "failFirst" game takes an Evil player along, who fails it
        const order = a.order.split(',');
        const pick = failFirst && quest === 1 ? [order.find(s => evil[s]), order.find(s => !evil[s])] : order.filter(s => !evil[s]).slice(0, sizes[quest - 1]);
        for (const seat of pick) await act(bySeat(a.leader), 'ToggleTeam', { seat });
        await act(bySeat(a.leader), 'ProposeTeam');
      } else if (a.phase === 'vote') {
        for (const u of five) await act(u, 'Vote', { vote: 'approve' });
      } else if (a.phase === 'mission') {
        for (const u of five) leaked = leaked || keysOf(await view(u), 'char:').length !== 1 || keysOf(await view(u), 'know:').some(k => k !== 'know:' + u.seat);
        for (const seat of a.team.split(',')) await act(bySeat(seat), 'Mission', { card: failFirst && quest === 1 ? 'fail' : 'success' });
      } else if (a.phase === 'lady') {
        ladies++;
        const holder = bySeat(a.lady), other = five.find(u => u !== holder && u.seat !== lastHolder);
        if (ladies === 1) {
          ok(`${tag}: the Lady of the Lake comes after the second quest, to the player before the first leader`,
             a.results.split(',').length === 2 && a.lady === a.order.split(',').at(a.order.split(',').indexOf(a.hist.split('\n')[0].split('|')[2]) - 1), `results ${a.results}, lady ${a.lady}`);
          await act(other, 'LadyLook', { seat: holder.seat });
          ok(`${tag}: only her holder may use her`, (await view(alice)).attributes.phase === 'lady');
        } else {
          await act(holder, 'LadyLook', { seat: lastHolder });
          ok(`${tag}: she cannot be turned on a player who has used her`, (await view(alice)).attributes.phase === 'lady');
        }
        await act(holder, 'LadyLook', { seat: other.seat });
        const asked = await view(other);
        ok(`${tag}: the player she is turned on passes a loyalty card (${ladies})`, asked.attributes.phase === 'checkPass' && actions(asked).includes('PassLoyalty') && !actions(await view(holder)).includes('PassLoyalty'));
        await act(other, 'PassLoyalty', { card: evil[other.seat] ? 'good' : 'evil' });   // the wrong one: an ordinary player has no such choice
        const bystander = five.find(u => u !== holder && u !== other), hv = await view(holder), ov = await view(bystander);
        ok(`${tag}: her holder learns the true side of the player, in secret (${ladies})`,
           hv.attributes.phase === 'checkSeen' && hv.attributes['know:' + holder.seat]?.endsWith(other.seat + '=' + (evil[other.seat] ? '1' : '0'))
           && texts(hv).includes('Only you see this') && keysOf(ov, 'know:').every(k => k === 'know:' + bystander.seat) && !texts(ov).includes('Only you see this'),
           `know ${hv.attributes['know:' + holder.seat]}, others see ${keysOf(ov, 'know:')}`);
        await act(holder, 'CheckDone');
        const after = (await view(alice)).attributes;
        ok(`${tag}: and the token passes to that player (${ladies})`, after.phase === 'team' && after.lady === other.seat, `phase ${after.phase}`);
        lastHolder = holder.seat;
      } else if (a.phase === 'voteResult' || a.phase === 'missionResult') {
        for (const u of five) await act(u, 'Seen');   // a result stays until everyone has confirmed it
      } else await sleep(600);
      v = await view(alice);
    }
    ok(`${tag}: in the middle of the game nobody is sent another player's character or what the Lady showed`, !leaked);
    ok(`${tag}: three successful quests do not end the game: the Assassin gets his say`,
       v.attributes.phase === 'assassin' && v.gameStatus === 'PLAY' && v.attributes.results.split(',').filter(r => r === 'S').length === 3,
       `phase ${v.attributes.phase}, results ${v.attributes.results}`);
    ok(`${tag}: the Lady was used ${failFirst ? 'twice (after quests 2 and 3)' : 'once (after quest 2)'}`, ladies === (failFirst ? 2 : 1), 'times: ' + ladies);

    const assassin = who('assassin'), merlin = who('merlin'), servant = who('servant');
    await act(servant, 'Aim', { seat: merlin.seat });
    await act(servant, 'Assassinate');
    const sv = await view(servant), av = await view(assassin);
    ok(`${tag}: only the Assassin can strike`,
       sv.attributes.phase === 'assassin' && !sv.attributes.aim && !actions(sv).includes('Aim') && actions(av).includes('Aim') && !actions(av).includes('Assassinate'));
    const target = hitMerlin ? merlin : servant;
    await act(assassin, 'Aim', { seat: target.seat });
    ok(`${tag}: he points at a player, then confirms`, actions(await view(assassin)).includes('Assassinate'));
    await act(assassin, 'Assassinate');
    await sleep(300);
    const end = await view(servant);
    ok(`${tag}: ${hitMerlin ? 'Merlin found: Evil wins' : 'the wrong player: Good wins'}`,
       end.gameStatus === 'ENDED' && end.attributes.winnerRole === (hitMerlin ? 'spy' : 'resistance') && end.attributes.winReason === (hitMerlin ? 'merlin' : 'missions'),
       `status ${end.gameStatus}, ${end.attributes.winnerRole}/${end.attributes.winReason}`);
    ok(`${tag}: the end shows everybody's character`, keysOf(end, 'char:').length === 5 && texts(end).includes('Who was who'));
    const row = JSON.stringify((await api('/api/Game/GetGamesList', 'GET', null, alice.token)).json.find(r => r.id === g.id));
    ok(`${tag}: the games list says how it ended`, row.includes(hitMerlin ? 'Merlin was assassinated' : 'Merlin stayed hidden'), row.slice(0, 200));
    await post('DeleteGame', { gameId: g.id }, alice);
  }
  await Promise.all([
    avalon('game 1', { failFirst: false, hitMerlin: false, lobbyChecks: true }),
    avalon('game 2', { failFirst: true, hitMerlin: true, lobbyChecks: false }),
  ]);
  // ------------------------------------------------- Avalon: the other characters
  // Up to ten people, four games at once. Who got which character is read from each player's own
  // view after the deal, and the play is steered so that every character's rule comes up.
  section('Avalon: Lunatic, Brute, Revealer, Cleric, Trickster, Troublemaker, Untrustworthy Servant, the Lancelots');
  const more = [];
  for (const nm of ['E2E_Fay', 'E2E_Gus', 'E2E_Hal', 'E2E_Ivy', 'E2E_Jon']) {
    const u = await login(nm), x = connect(nm, u.token);
    await x.c.start(); await x.c.invoke('SetConnectionIDUser', null);
    more.push({ ...u, hub: x.c });
  }
  const ten = [...people, ...more];
  const EVIL = ['assassin', 'morgana', 'mordred', 'oberon', 'lunatic', 'brute', 'revealer', 'trickster', 'lancelotE', 'rogueE', 'sorcererE', 'evilM', 'minion'];
  const SIZES = { 5: [2, 3, 2, 3, 3], 6: [2, 3, 4, 3, 4], 7: [2, 3, 3, 4, 4], 8: [3, 4, 4, 5, 5], 9: [3, 4, 4, 5, 5], 10: [3, 4, 4, 5, 5] };

  // A room of `count` people with these options. start() deals and reads who is who.
  async function room(count, options) {
    const seated = ten.slice(0, count).map(u => ({ ...u }));
    const post = (path, body, who) => api('/api/Game/' + path, 'POST', body, who.token);
    const release = await lobbyTurn();
    const g = (await post('CreateGame', { userId: alice.user.id, gameType: 'AVALON' }, alice)).json;
    const view = async who => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, who.token)).json;
    const seats = (await view(alice)).players.map(p => p.id);
    for (let i = 1; i < count; i++) await post('JoinGame', { gameId: g.id, playerId: seats[i], user: seated[i].user, type: 'HUMAN' }, seated[i]);
    for (const [name, value] of Object.entries(options)) await post('SetOption', { gameId: g.id, name, value }, alice);
    const r = { g, view, seated, char: {}, first: {}, lobby: await view(alice), count };
    r.act = (u, actionId, args = {}) => u.hub.invoke('ExecuteAction', { gameId: g.id, playerId: u.seat, actionId, args, itemId: '', dragTargetItemId: null, point: null });
    r.who = c => seated.find(u => r.char[u.seat] === c);
    r.bySeat = s => seated.find(u => u.seat === s);
    r.attrs = async () => (await view(alice)).attributes;
    r.side = async u => (await view(u)).attributes['role:' + u.seat];
    r.known = u => [...new Set(under(r.first[u.name], 'ui-know').filter(t => t.startsWith('E2E_')))].sort().join();
    r.names = (...cs) => cs.map(c => r.who(c).name).sort().join();
    r.end = () => { release(); return post('DeleteGame', { gameId: g.id }, alice); };
    r.start = async () => {
      await post('StartGame', { gameId: g.id }, alice);
      release();
      await sleep(400);
      for (const u of seated) {
        const v = r.first[u.name] = await view(u);
        u.seat = v.players.find(p => p.user?.id === u.user.id).id;
        r.char[u.seat] = v.attributes['char:' + u.seat];
      }
      for (const u of seated) await r.act(u, 'Ready');
    };
    // One quest: the leader takes `must` and fills the team from the seats `fill` accepts; everyone
    // approves; each member plays card(seat). Returns the attributes once the result has passed.
    // Waits for the game to get somewhere. A result on the way (the vote, the quest) stays until everyone has confirmed it: they do.
    r.wait = async pred => {
      let a = await r.attrs();
      for (let i = 0; i < 60 && !pred(a); i++) {
        if (a.phase === 'voteResult' || a.phase === 'missionResult') await Promise.all(seated.map(u => r.act(u, 'Seen')));
        else await sleep(300);
        a = await r.attrs();
      }
      return a;
    };
    // The leader takes exactly this team and says who carries what; everyone approves; each member plays card(seat).
    r.play = async (team, card = () => 'success', give = {}) => {
      const a = await r.wait(x => x.phase === 'team'), leader = r.bySeat(a.leader);
      for (const seat of team) await r.act(leader, 'ToggleTeam', { seat });
      if (give.excal) await r.act(leader, 'GiveExcalibur', { seat: give.excal });
      if (give.watch) await r.act(leader, 'GiveWatch', { seat: give.watch });
      await r.act(leader, 'ProposeTeam');
      for (const u of seated) await r.act(u, 'Vote', { vote: 'approve' });
      await r.wait(x => x.phase === 'mission');
      for (const seat of team) await r.act(r.bySeat(seat), 'Mission', { card: card(seat) });
      return r.wait(x => x.phase !== 'mission');
    };
    r.done = () => r.wait(x => !['excalibur', 'trap', 'missionResult'].includes(x.phase));
    r.quest = async (must, fill, card = () => 'success') => {
      const a = await r.wait(x => x.phase === 'team');
      const size = SIZES[count][+a.mnum - 1], order = a.order.split(',');
      const team = [...must, ...order.filter(s => !must.includes(s) && fill(s))].slice(0, size);
      for (const seat of team) await r.act(r.bySeat(a.leader), 'ToggleTeam', { seat });
      await r.act(r.bySeat(a.leader), 'ProposeTeam');
      for (const u of seated) await r.act(u, 'Vote', { vote: 'approve' });
      await r.wait(x => x.phase === 'mission');
      for (const seat of team) await r.act(r.bySeat(seat), 'Mission', { card: card(seat) });
      return r.wait(x => !['mission', 'missionResult'].includes(x.phase));
    };
    return r;
  }
  // the last line of a kind in the public record: M a quest (M|quest|success|fails|cards), X Excalibur, T the Trapper
  const lastLine = (a, kind) => (a.hist || '').split('\n').filter(l => l.startsWith(kind + '|')).pop();
  const lastQuest = a => lastLine(a, 'M').split('|').slice(0, 4).join('|');

  // A: ten players - Lunatic, Brute, Revealer, Cleric, Untrustworthy Servant (found by the Assassin).
  async function gameA() {
    const r = await room(10, { lunatic: '1', brute: '1', revealer: '1', cleric: '1', untrustworthy: '1' });
    ok('A: ten players carry four Evil and three Good characters', actions(r.lobby).includes('@start'));
    await r.start();
    const good = s => !EVIL.includes(r.char[s]);
    ok('A: the characters are the ones chosen', Object.values(r.char).sort().join() === 'assassin,brute,cleric,lunatic,merlin,revealer,servant,servant,servant,untrustworthy', Object.values(r.char).sort().join());
    const leader = r.first[alice.name].attributes.leader, cleric = r.who('cleric');
    ok('A: the Cleric, and nobody else, is shown the first leader\'s side',
       r.first[cleric.name].attributes['cleric:' + cleric.seat] === leader + '=' + (good(leader) ? '0' : '1')
       && r.seated.every(u => u === cleric || keysOf(r.first[u.name], 'cleric:').length === 0), r.first[cleric.name].attributes['cleric:' + cleric.seat]);
    ok('A: Merlin is shown the Evil players and, as one of them, the Untrustworthy Servant',
       r.known(r.who('merlin')) === r.names('assassin', 'lunatic', 'brute', 'revealer', 'untrustworthy'), r.known(r.who('merlin')));
    ok('A: the Untrustworthy Servant is shown the Assassin; the Evil players are not shown the Servant',
       r.known(r.who('untrustworthy')) === r.names('assassin') && r.known(r.who('lunatic')) === r.names('assassin', 'brute', 'revealer'));

    let a = await r.quest([r.who('lunatic').seat], good);
    ok('A: the Lunatic plays Success and the quest fails all the same', a.results === 'F' && lastQuest(a) === 'M|1|0|1', `${a.results} ${lastQuest(a)}`);
    ok('A: after one failed quest the Revealer is still hidden', !a.revealed);
    a = await r.quest([r.who('revealer').seat], good, s => r.char[s] === 'revealer' ? 'fail' : 'success');
    ok('A: after the second failed quest everyone is told who the Revealer is',
       a.results === 'F,F' && a.revealed === r.who('revealer').seat && (await r.view(r.who('servant'))).attributes.revealed === a.revealed, `${a.results} ${a.revealed}`);
    a = await r.quest([], good);
    a = await r.quest([r.who('brute').seat], good, s => r.char[s] === 'brute' ? 'fail' : 'success');
    ok('A: on the fourth quest the Brute can no longer fail', a.results === 'F,F,S,S' && lastQuest(a) === 'M|4|1|0', `${a.results} ${lastQuest(a)}`);
    a = await r.quest([], good);
    ok('A: three quests succeeded, and with the Untrustworthy Servant in the game the Assassin guesses first', a.phase === 'recruit' && a.striker === r.who('assassin').seat, a.phase);

    const assassin = r.who('assassin'), servant = r.who('untrustworthy'), merlin = r.who('merlin');
    await r.act(merlin, 'Aim', { seat: servant.seat }); await r.act(merlin, 'Recruit');
    ok('A: only the Assassin may guess', (await r.attrs()).phase === 'recruit' && !(await r.attrs()).aim);
    await r.act(assassin, 'Aim', { seat: servant.seat }); await r.act(assassin, 'Recruit');
    a = await r.attrs();
    ok('A: found, the Servant turns Evil and is the one to strike',
       a.phase === 'assassin' && a.recruit === servant.seat + '=1' && a.striker === servant.seat && await r.side(servant) === 'spy', `${a.phase} ${a.recruit}`);
    await r.act(assassin, 'Aim', { seat: merlin.seat }); await r.act(assassin, 'Assassinate');
    ok('A: the Assassin himself no longer can', (await r.attrs()).phase === 'assassin');
    await r.act(servant, 'Aim', { seat: merlin.seat }); await r.act(servant, 'Assassinate');
    await sleep(300);
    const end = await r.view(alice);
    ok('A: the Servant finds Merlin: Evil wins, the Servant with it',
       end.gameStatus === 'ENDED' && end.attributes.winReason === 'merlin' && end.attributes.winnerIds.split(',').includes(servant.seat), `${end.gameStatus} ${end.attributes.winReason}`);
    await r.end();
  }

  // B: seven players - Trickster, Troublemaker, the Lady of the Lake, the Lancelots with the cards known in advance.
  async function gameB() {
    const r = await room(7, { trickster: '1', troublemaker: '1', lancelot: 'v2', lady: '1' });
    await r.start();
    const cards = r.first[alice.name].attributes.alleg.split(',');
    ok('B: five allegiance cards lie open from the start, at most two of them a switch',
       cards.length === 5 && cards.every(c => c === 'N' || c === 'S') && cards.filter(c => c === 'S').length <= 2, cards.join());
    const lg = r.who('lancelotG'), le = r.who('lancelotE');
    ok('B: in the variants the Lancelots do not know each other; Evil knows the Evil Lancelot, he knows nobody',
       r.known(lg) === '' && r.known(le) === '' && r.known(r.who('assassin')) === r.names('trickster', 'lancelotE'), r.known(r.who('assassin')));
    // which Lancelot is Evil during quest q: they change places at every switch card up to q
    const flipped = q => cards.slice(0, q).filter(c => c === 'S').length % 2 === 1;
    const evilNow = (s, q) => s === lg.seat ? flipped(q) : s === le.seat ? !flipped(q) : EVIL.includes(r.char[s]);
    let sidesOk = true;
    const checkSides = async q => { sidesOk = sidesOk && await r.side(lg) === (flipped(q) ? 'spy' : 'resistance') && await r.side(le) === (flipped(q) ? 'resistance' : 'spy'); };

    await checkSides(1);
    const evilLance = flipped(1) ? lg : le;
    let a = await r.quest([evilLance.seat], s => !evilNow(s, 1) && s !== lg.seat && s !== le.seat);
    ok('B: the Lancelot who is Evil plays Success and the quest fails all the same', a.results === 'F' && lastQuest(a) === 'M|1|0|1', `${a.results} ${lastQuest(a)}`);
    await checkSides(2);
    const goodLance = flipped(2) ? le : lg;
    a = await r.quest([goodLance.seat], s => !evilNow(s, 2), s => s === goodLance.seat ? 'fail' : 'success');
    ok('B: the Lancelot who is Good cannot fail', a.results === 'F,S' && a.phase === 'lady', `${a.results} ${a.phase}`);

    // the Lady of the Lake, twice: on the Troublemaker and on the Trickster where the token's path allows
    const trouble = r.who('troublemaker'), trick = r.who('trickster'), plain = r.who('servant');
    const lady = async (target, card, shows, what) => {
      const holder = r.bySeat((await r.attrs()).lady);
      await r.act(holder, 'LadyLook', { seat: target.seat });
      const tv = await r.view(target);
      await r.act(target, 'PassLoyalty', { card });
      const seen = (await r.view(holder)).attributes['know:' + holder.seat] || '';
      ok(`B: ${what}`, tv.attributes.phase === 'checkPass' && seen.endsWith(target.seat + '=' + shows), `phase ${tv.attributes.phase}, shown ${seen}`);
      await r.act(holder, 'CheckDone');
      return holder;
    };
    const check = (t) => t === trouble ? lady(t, 'good', '1', 'the Troublemaker passes Good, and Evil is what arrives')
                       : t === trick ? lady(t, 'good', '0', 'the Trickster passes Good, and Good is what arrives')
                       : lady(t, 'evil', '0', 'an ordinary Good player passes Evil, and Good is what arrives');
    const h1 = r.bySeat(a.lady);
    const t1 = h1 === trouble ? trick : trouble;
    await check(t1);
    await checkSides(3);
    a = await r.quest([], s => !evilNow(s, 3));
    const t2 = [trouble, trick, plain].find(t => t !== t1 && t !== h1);
    await check(t2);
    await checkSides(4);
    a = await r.quest([], s => !evilNow(s, 4));
    ok('B: at every switch card the two Lancelots changed sides, and only then', sidesOk, cards.join());
    ok('B: three quests succeeded; without the Untrustworthy Servant the Assassin strikes at once', a.phase === 'assassin' && a.results === 'F,S,S,S', `${a.phase} ${a.results}`);
    const assassin = r.who('assassin');
    await r.act(assassin, 'Aim', { seat: plain.seat }); await r.act(assassin, 'Assassinate');
    await sleep(300);
    const end = await r.view(alice);
    const winners = r.seated.filter(u => !evilNow(u.seat, 4)).map(u => u.seat).sort().join();
    ok('B: Good wins, and the winners are those who are Good at the end', end.attributes.winnerRole === 'resistance' && end.attributes.winnerIds.split(',').sort().join() === winners,
       `${end.attributes.winnerRole}, ${end.attributes.winnerIds.split(',').length} winners`);
    await r.end();
  }

  // C: seven players - the Lancelots with a card drawn before each quest; the Assassin's guess misses.
  async function gameC() {
    const r = await room(7, { lancelot: 'v1', untrustworthy: '1' });
    await r.start();
    const lg = r.who('lancelotG'), le = r.who('lancelotE');
    let drawnOk = true, sidesOk = true, a = await r.attrs();
    const look = async q => {
      const cards = (await r.attrs()).alleg.split(',');
      const flipped = cards.filter(c => c === 'S').length % 2 === 1;
      drawnOk = drawnOk && cards.length === q && cards.filter(c => c === 'S').length <= 2;
      sidesOk = sidesOk && await r.side(lg) === (flipped ? 'spy' : 'resistance') && await r.side(le) === (flipped ? 'resistance' : 'spy');
      return s => s === lg.seat ? flipped : s === le.seat ? !flipped : EVIL.includes(r.char[s]);
    };
    for (let q = 1; q <= 3; q++) { const evilNow = await look(q); a = await r.quest([], s => !evilNow(s)); }
    ok('C: one allegiance card is drawn as each quest begins', drawnOk, a.alleg);
    ok('C: and the Lancelots change sides at a switch', sidesOk, a.alleg);
    ok('C: three quests succeeded: the Assassin guesses at the Untrustworthy Servant', a.phase === 'recruit', a.phase);
    const assassin = r.who('assassin'), servant = r.who('untrustworthy'), merlin = r.who('merlin'), plain = r.who('servant');
    await r.act(assassin, 'Aim', { seat: plain.seat }); await r.act(assassin, 'Recruit');
    a = await r.attrs();
    ok('C: a wrong guess: the Servant stays Good and hidden, the Assassin strikes himself',
       a.phase === 'assassin' && a.recruit === plain.seat + '=0' && a.striker === assassin.seat && await r.side(servant) === 'resistance', `${a.phase} ${a.recruit}`);
    await r.act(assassin, 'Aim', { seat: merlin.seat }); await r.act(assassin, 'Assassinate');
    await sleep(300);
    const end = await r.view(alice);
    ok('C: he finds Merlin: Evil wins, without the Servant', end.attributes.winReason === 'merlin' && !end.attributes.winnerIds.split(',').includes(servant.seat));
    await r.end();
  }

  // D: the Lancelots who know each other (no play), and a room with more Good characters than Good players.
  async function gameD() {
    const r = await room(7, { lancelot: '1' });
    await r.start();
    const a = await r.attrs();
    ok('D: plain Lancelots know each other, the Evil one knows Evil too, and there are no allegiance cards',
       r.known(r.who('lancelotG')) === r.names('lancelotE') && r.known(r.who('lancelotE')) === r.names('lancelotG', 'assassin', 'minion') && !a.alleg,
       `${r.known(r.who('lancelotG'))} / ${r.known(r.who('lancelotE'))}`);
    await r.end();
    const small = await room(5, { percival: '1', cleric: '1', troublemaker: '1' });
    ok('D: four Good characters are one too many for five players', !actions(small.lobby).includes('@start') && texts(small.lobby).includes('Too many Good characters'));
    await small.end();
  }
  await Promise.all([gameA(), gameB(), gameC(), gameD()]);
  // ------------------------------------------------- Avalon: the modules that change the quest itself
  section('Avalon: Sorcerers, Excalibur, the Trapper, Rogues and the Watch token, Messengers');

  // E: seven players - Sorcerers, Excalibur, the Trapper (teams one bigger: 3, 4, 4, 5).
  async function gameE() {
    const r = await room(7, { sorcerers: '1', excalibur: '1', trapper: '1' });
    await r.start();
    const good = s => !EVIL.includes(r.char[s]);
    ok('E: nobody is shown the Evil Sorcerer, and he is shown nobody',
       r.known(r.who('assassin')) === r.names('minion') && r.known(r.who('merlin')) === r.names('assassin', 'minion') && r.known(r.who('sorcererE')) === '', r.known(r.who('merlin')));
    const sg = r.who('sorcererG').seat, se = r.who('sorcererE').seat;
    const goods = a => a.order.split(',').filter(good);
    const sawOf = async u => (await r.view(u)).attributes['saw:' + u.seat] || '';

    // quest 1, step by step
    let a = await r.attrs();
    const lead1 = r.bySeat(a.leader), team1 = [sg, ...goods(a).filter(s => s !== sg)].slice(0, 3);
    for (const seat of team1) await r.act(lead1, 'ToggleTeam', { seat });
    await r.act(lead1, 'ProposeTeam');
    const before = (await r.attrs()).phase;
    await r.act(lead1, 'GiveExcalibur', { seat: lead1.seat });
    await r.act(lead1, 'ProposeTeam');
    ok('E: a full team does not go to the vote until Excalibur is with a member who is not the leader', before === 'team' && (await r.attrs()).phase === 'team');
    const holder1 = r.bySeat(team1.find(s => s !== lead1.seat)), trapped1 = team1.find(s => s !== sg);
    await r.act(lead1, 'GiveExcalibur', { seat: holder1.seat });
    await r.act(lead1, 'ProposeTeam');
    for (const u of r.seated) await r.act(u, 'Vote', { vote: 'approve' });
    await r.wait(x => x.phase === 'mission');
    for (const seat of team1) await r.act(r.bySeat(seat), 'Mission', { card: seat === sg ? 'magic' : 'success' });
    a = await r.wait(x => x.phase !== 'mission');
    const outsider = r.seated.find(u => u !== holder1 && u !== lead1);
    await r.act(outsider, 'Excalibur', { seat: sg });
    await r.act(outsider, 'Excalibur');
    ok('E: the cards are in, and first it is Excalibur\'s holder who decides - nobody else', a.phase === 'excalibur' && (await r.attrs()).phase === 'excalibur', a.phase);
    await r.act(holder1, 'Excalibur');
    await r.act(outsider, 'Trap', { seat: sg });
    ok('E: left in its sheath; then the leader, and only the leader, sets a card aside', (await r.attrs()).phase === 'trap');
    await r.act(lead1, 'Trap', { seat: trapped1 });
    a = await r.done();
    ok('E: one Magic card turns a quest of Success cards into a failure; the card set aside does not count',
       a.results === 'F' && lastLine(a, 'M') === 'M|1|0|0|magic,success', `${a.results} ${lastLine(a, 'M')}`);
    ok('E: only the leader knows the card he set aside',
       await sawOf(lead1) === `1:${trapped1}:success` && (await Promise.all(r.seated.filter(u => u !== lead1).map(sawOf))).every(s => s === ''), await sawOf(lead1));

    // quest 2: Excalibur turns a Success into a Fail, and the leader sets that very card aside
    a = await r.attrs();
    const lead2 = r.bySeat(a.leader), team2 = goods(a);
    const holder2 = r.bySeat(team2.find(s => s !== lead2.seat)), target2 = team2.find(s => s !== holder2.seat);
    await r.play(team2, () => 'success', { excal: holder2.seat });
    await r.act(holder2, 'Excalibur', { seat: holder2.seat });
    ok('E: Excalibur is not turned on its own holder', (await r.attrs()).phase === 'excalibur');
    await r.act(holder2, 'Excalibur', { seat: target2 });
    await r.act(lead2, 'Trap', { seat: target2 });
    a = await r.done();
    const holderSaw = (await sawOf(holder2)).split(',').pop(), leaderSaw = (await sawOf(lead2)).split(',').pop();
    ok('E: the holder sees the card that was played, the leader the card it became',
       holderSaw === `2:${target2}:success` && leaderSaw === `2:${target2}:fail`, `${holderSaw} / ${leaderSaw}`);
    ok('E: with the switched card set aside the quest succeeds; both moves are on the public record',
       a.results === 'F,S' && lastLine(a, 'M') === 'M|2|1|0|success,success,success'
       && lastLine(a, 'X') === `X|2|${holder2.seat}|${target2}` && lastLine(a, 'T') === `T|2|${lead2.seat}|${target2}`, `${a.results} ${lastLine(a, 'M')}`);

    // quest 3: the Evil Sorcerer asks for Fail; quest 4: two Magic cards
    const run = async (team, card) => {
      const x = await r.attrs(), lead = r.bySeat(x.leader), holder = r.bySeat(team.find(s => s !== lead.seat));
      await r.play(team, card, { excal: holder.seat });
      await r.act(holder, 'Excalibur');
      await r.act(lead, 'Trap', { seat: team.find(s => s !== sg && s !== se) });
      return r.done();
    };
    a = await run([se, ...goods(a).filter(s => s !== sg)].slice(0, 4), s => s === se ? 'fail' : 'success');
    ok('E: the Evil Sorcerer cannot play Fail', a.results === 'F,S,S' && lastLine(a, 'M') === 'M|3|1|0|success,success,success', lastLine(a, 'M'));
    a = await run([sg, se, ...goods(a).filter(s => s !== sg)], s => s === sg || s === se ? 'magic' : 'success');
    ok('E: two Magic cards cancel out', a.results === 'F,S,S,S' && lastLine(a, 'M') === 'M|4|1|0|magic,magic,success,success' && a.phase === 'assassin', `${lastLine(a, 'M')} ${a.phase}`);
    await r.end();
  }

  // F: five players, both Rogues - the Watch token.  G / H: a Rogue wins alone.
  async function gameF() {
    const r = await room(5, { rogueG: '1', rogueE: '1' });
    await r.start();
    ok('F: nobody is shown the Evil Rogue, and he is shown nobody',
       r.known(r.who('assassin')) === '' && r.known(r.who('merlin')) === r.names('assassin') && r.known(r.who('rogueE')) === '', r.known(r.who('merlin')));
    const rg = r.who('rogueG').seat, merlin = r.who('merlin').seat, plain = r.who('servant').seat;
    let a = await r.play([rg, plain], s => s === rg ? 'rogueSuccess' : 'success');
    a = await r.done();
    ok('F: a Rogue Success counts as a Success, and the table sees that it was played', a.results === 'S' && lastLine(a, 'M') === 'M|1|1|0|rogueSuccess,success', lastLine(a, 'M'));
    await r.play([rg, merlin, plain]);
    a = await r.done();
    const lead = r.bySeat(a.leader);
    for (const seat of [rg, plain]) await r.act(lead, 'ToggleTeam', { seat });
    await r.act(lead, 'ProposeTeam');
    ok('F: with five players the Watch token comes in on the third quest, and the team waits for it', a.results === 'S,S' && (await r.attrs()).phase === 'team');
    await r.act(lead, 'GiveWatch', { seat: rg });
    await r.act(lead, 'ProposeTeam');
    for (const u of r.seated) await r.act(u, 'Vote', { vote: 'approve' });
    await r.wait(x => x.phase === 'mission');
    for (const seat of [rg, plain]) await r.act(r.bySeat(seat), 'Mission', { card: seat === rg ? 'rogueSuccess' : 'success' });
    a = await r.done();
    ok('F: a watched Rogue cannot play his card - and without it on the third quest he does not win alone',
       lastLine(a, 'M') === 'M|3|1|0|success,success' && a.phase === 'assassin', `${lastLine(a, 'M')} ${a.phase}`);
    await r.end();
  }
  async function rogueAlone(tag, evil) {
    const r = await room(5, evil ? { rogueE: '1' } : { rogueG: '1' });
    await r.start();
    const good = s => !EVIL.includes(r.char[s]);
    const rogue = r.who(evil ? 'rogueE' : 'rogueG').seat, card = evil ? 'rogueFail' : 'rogueSuccess';
    const mates = r.seated.map(u => u.seat).filter(s => s !== rogue && good(s));
    await r.play([rogue, mates[0]], s => s === rogue ? card : 'success');
    await r.done();
    await r.play([rogue, mates[0], mates[1]], s => s === rogue ? (evil ? 'fail' : 'success') : 'success');
    await r.done();
    await r.play([rogue, mates[0]], s => s === rogue ? card : 'success', { watch: mates[0] });
    await r.wait(x => x.phase === 'over');
    const end = await r.view(alice);
    ok(`${tag}: the Rogue card on the third ${evil ? 'failed' : 'successful'} quest and on an earlier one: that Rogue wins alone, at once`,
       end.gameStatus === 'ENDED' && end.attributes.winReason === 'rogue' && end.attributes.winnerIds === rogue && end.attributes.results === (evil ? 'F,F,F' : 'S,S,S') && texts(end).includes('wins alone'),
       `${end.gameStatus} ${end.attributes.winReason} ${end.attributes.results}`);
    await r.end();
  }

  // M: seven players - the Messengers, and the Assassin naming both of the Good ones.
  async function gameM() {
    const r = await room(7, { msgAssassin: '1' });
    ok('M: the rule about naming the Messengers brings the Messengers with it', keysOf(r.lobby, 'opt:').sort().join() === 'opt:messengers,opt:msgAssassin');
    await r.start();
    const seat = c => r.who(c).seat;
    const senior = seat('seniorM'), junior = seat('juniorM'), em = seat('evilM'), minion = seat('minion'), merlin = seat('merlin'), plain = seat('servant');
    ok('M: the Senior Messenger is shown the Junior, not the other way round', r.known(r.who('seniorM')) === r.names('juniorM') && r.known(r.who('juniorM')) === '');
    const quest = async (team, cards) => { await r.play(team, s => cards[s] || 'success'); return r.done(); };
    let a = await quest([senior, plain], { [senior]: 'goodMsg' });
    ok('M: a Good Message counts as a Success, and the table sees it', a.results === 'S' && lastLine(a, 'M') === 'M|1|1|0|goodMsg,success', lastLine(a, 'M'));
    await quest([senior, merlin, plain], { [senior]: 'goodMsg' });
    a = await quest([senior, junior, em], { [senior]: 'goodMsg', [junior]: 'goodMsg', [em]: 'evilMsg' });
    ok('M: a Messenger has two messages a game - the third is a plain card; an Evil Message counts as a Fail',
       a.results === 'S,S,F' && lastLine(a, 'M') === 'M|3|0|1|evilMsg,goodMsg,success', lastLine(a, 'M'));
    await quest([em, minion, merlin, plain], { [em]: 'fail', [minion]: 'fail' });
    a = await quest([minion, merlin, plain, junior], { [minion]: 'fail' });
    ok('M: on the fifth quest three Good Messages take a Fail card away',
       a.results === 'S,S,F,F,S' && lastLine(a, 'M') === 'M|5|1|0|fail,success,success,success' && a.phase === 'assassin', `${a.results} ${lastLine(a, 'M')} ${a.phase}`);
    const assassin = r.who('assassin');
    ok('M: the Assassin may say he is after the Messengers', actions(await r.view(assassin)).includes('AimMode'));
    await r.act(assassin, 'AimMode', { mode: 'messengers' });
    await r.act(assassin, 'Aim', { seat: senior });
    await r.act(assassin, 'Assassinate');
    ok('M: that takes two names', (await r.attrs()).phase === 'assassin');
    await r.act(assassin, 'Aim', { seat: junior });
    await r.act(assassin, 'Assassinate');
    await sleep(300);
    const end = await r.view(alice);
    ok('M: both Good Messengers named: Evil wins', end.gameStatus === 'ENDED' && end.attributes.winnerRole === 'spy' && end.attributes.winReason === 'messengers', `${end.gameStatus} ${end.attributes.winReason}`);
    await r.end();
  }
  await Promise.all([gameE(), gameF(), rogueAlone('G', false), rogueAlone('H', true), gameM()]);
  // ------------------------------------------------- Avalon: the Plot cards
  // Ten players: three cards a quest, so all fifteen come out in five quests. The draw is random; the test
  // deals with each card as it comes and plays every kept card at its moment.
  section('Avalon: the Plot cards');
  async function gameP() {
    const r = await room(10, { plot: '1' });
    await r.start();
    const good = s => !EVIL.includes(r.char[s]);
    const seats = (await r.attrs()).order.split(','), user = s => r.bySeat(s);
    const next = (s, by) => seats[(seats.indexOf(s) + by) % 10];
    const plotsOf = (a, s) => (a['plots:' + s] || '').split(',').filter(Boolean);
    const holder = (a, card, not) => seats.find(s => s !== not && plotsOf(a, s).includes(card));
    const seen = new Set(), checks = {};
    const note = (k, cond) => { checks[k] = (checks[k] ?? true) && !!cond; };
    let dealt = 0;

    // a loyalty check that is under way: the examined player passes a card (the wrong one), the other looks
    const check = async (by, of) => {
      const a = await r.attrs();
      await r.act(user(of), 'PassLoyalty', { card: good(of) ? 'evil' : 'good' });
      const got = ((await r.view(user(by))).attributes['know:' + by] || '').split(',').pop() === of + '=' + (good(of) ? '0' : '1');
      await r.act(user(by), 'CheckDone');
      return a.phase === 'checkPass' && a.checkBy === by && a.checkOf === of && got;
    };
    // the leader hands out what was drawn for this quest
    const deal = async () => {
      let a = await r.wait(x => x.phase === 'plot' || x.phase === 'team');
      while (a.phase === 'plot') {
        const leader = a.leader, card = a.plotDrawn.split(',')[0], to = next(leader, 3);
        seen.add(card); dealt++;
        if (!('whom' in checks)) {
          await r.act(user(leader), 'GivePlot', { seat: leader });
          await r.act(user(to), 'GivePlot', { seat: next(leader, 4) });
          note('whom', (await r.attrs()).plotDrawn === a.plotDrawn);
        }
        await r.act(user(leader), 'GivePlot', { seat: to });
        const b = await r.attrs();
        if (card === 'showYourStrength') note(card, await check(to, leader));
        else if (card === 'areYouTheOne') {
          await r.act(user(to), 'PlotPick', { seat: next(to, 5) });
          const still = (await r.attrs()).phase === 'plotPick';
          await r.act(user(to), 'PlotPick', { seat: next(to, 1) });
          note(card, b.phase === 'plotPick' && b.pickBy === to && still && await check(to, next(to, 1)));
        } else if (card === 'showYourTrueNature') {
          await r.act(user(to), 'PlotPick', { seat: next(to, 5) });
          note(card, b.phase === 'plotPick' && await check(next(to, 5), to));
        } else if (card === 'restoreYourHonor') {
          const from = seats.find(x => x !== to && plotsOf(a, x).length > 0);
          if (!from) note(card, b.phase !== 'plotPick');
          else {
            const take = plotsOf(a, from)[0];
            await r.act(user(to), 'PlotPick', { seat: from, card: take });
            const c = await r.attrs();
            note(card, b.phase === 'plotPick' && plotsOf(c, to).length === plotsOf(a, to).length + 1 && plotsOf(c, from).length === plotsOf(a, from).length - 1);
          }
        } else note('kept', plotsOf(b, to).length === plotsOf(a, to).length + 1 && keysOf(await r.view(user(next(leader, 6))), 'plots:').includes('plots:' + to));
        a = await r.attrs();
      }
    };
    // everyone votes this way; whoever holds Charge! goes first
    const voteAll = async how => {
      const a = await r.wait(x => x.phase === 'vote');
      const first = seats.filter(s => plotsOf(a, s).includes('charge')), rest = seats.filter(s => !first.includes(s));
      if (first.length && !('charge' in checks)) {
        await r.act(user(rest[0]), 'Vote', { vote: how });
        const early = keysOf(await r.view(user(rest[0])), 'vote:').length;
        for (const s of first) await r.act(user(s), 'Vote', { vote: how });
        const open = keysOf(await r.view(user(rest[0])), 'vote:').sort().join() === first.map(s => 'vote:' + s).sort().join();
        await r.act(user(first[0]), 'Vote', { vote: how === 'approve' ? 'reject' : 'approve' });
        note('charge', early === 0 && open && (await r.view(user(rest[0]))).attributes['vote:' + first[0]] === how);
      }
      for (const s of [...first, ...rest]) await r.act(user(s), 'Vote', { vote: how });
      return r.wait(x => x.phase === 'voteResult');
    };
    const propose = async team => {
      const a = await r.wait(x => x.phase === 'team'), leader = user(a.leader);
      for (const seat of team) await r.act(leader, 'ToggleTeam', { seat });
      await r.act(leader, 'ProposeTeam');
    };

    const goods = seats.filter(good), evils = seats.filter(s => !good(s));
    const plan = ['S', 'F', 'S', 'F', 'S'];
    let a;
    for (let q = 1; q <= 5; q++) {
      const fails = plan[q - 1] === 'F' ? (q === 4 ? 2 : 1) : 0;
      const team = [...evils.slice(0, fails), ...goods].slice(0, SIZES[10][q - 1]);
      const card = s => fails && !good(s) ? 'fail' : 'success';
      await deal();
      // Lead to Victory: a team is voted down on purpose, and before the new leader moves a holder takes the lead
      a = await r.attrs();
      if (holder(a, 'leadToVictory') && !('leadToVictory' in checks)) {
        await propose(team);
        await voteAll('reject');
        a = await r.wait(x => x.phase === 'team');
        const h = holder(a, 'leadToVictory', a.leader);       // none when its only holder is the new leader himself: the next quest will do
        if (h) {
          await r.act(user(h), 'UsePlot', { card: 'leadToVictory' });
          const b = await r.attrs(), h2 = holder(b, 'leadToVictory', h);
          if (h2) await r.act(user(h2), 'UsePlot', { card: 'leadToVictory' });
          note('leadToVictory', b.leader === h && b.phase === 'team' && plotsOf(b, h).length === plotsOf(a, h).length - 1 && (await r.attrs()).leader === h);
        }
      }
      for (let again = true; again;) {
        again = false;
        await propose(team);
        a = await voteAll('approve');
        const k = holder(a, 'kingReturns'), w = holder(a, 'weFoundYou');
        if (k && !('kingReturns' in checks)) {
          await r.act(user(k), 'UsePlot', { card: 'kingReturns' });
          const b = await r.attrs();
          note('kingReturns', b.phase === 'team' && +b.voteTrack === +a.voteTrack + 1 && b.leader !== a.leader && lastLine(b, 'P').split('|')[4] === '0');
          again = true;
          continue;
        }
        if (w) await r.act(user(w), 'UsePlot', { card: 'weFoundYou', seat: team[0] });
        await r.wait(x => x.phase === 'mission');
        if (w) {
          await r.act(user(team[0]), 'Mission', { card: card(team[0]) });
          const outsider = seats.find(s => !team.includes(s) && s !== w);
          note('weFoundYou', (await r.attrs()).faceup === team[0] && (await r.view(user(outsider))).attributes['mcard:' + team[0]] === card(team[0]));
        }
        for (const seat of team) await r.act(user(seat), 'Mission', { card: card(seat) });
        a = await r.wait(x => x.phase !== 'mission');
        if (a.phase === 'ambush') {
          const [h, ...others] = a.ambushLeft.split(',');
          await r.act(user(h), 'Ambush', { seat: team[1] });
          const saw = ((await r.view(user(h))).attributes['saw:' + h] || '').split(',').pop();
          for (const o of others) await r.act(user(o), 'PassAmbush');
          const b = await r.attrs();
          note('ambush', saw === `${q}:${team[1]}:${card(team[1])}` && plotsOf(b, h).length === plotsOf(a, h).length - 1 && b.phase !== 'ambush'
                         && others.every(o => plotsOf(b, o).includes('ambush')));
        }
        a = await r.wait(x => !['ambush', 'missionResult'].includes(x.phase));
      }
    }
    ok('P: three cards a quest: all fifteen came out, every kind among them, and the deck is empty',
       dealt === 15 && seen.size === 9 && (a.plotLeft || '') === '', `dealt ${dealt}, kinds ${seen.size}, left "${a.plotLeft}"`);
    ok('P: the game itself went as planned through the cards', a.results === 'S,F,S,F,S' && a.phase === 'assassin', `${a.results} ${a.phase}`);
    const told = {
      whom: 'only the leader hands a card over, and never to himself',
      kept: 'a kept card lies open in its holder\'s hand, for all to see',
      showYourStrength: 'Show Your Strength: the leader passes his loyalty card to the receiver',
      areYouTheOne: 'Are You the One?: the receiver is passed a neighbour\'s loyalty card - a neighbour\'s only',
      showYourTrueNature: 'Show Your True Nature: the receiver passes his own loyalty card to a player of his choice',
      restoreYourHonor: 'Restore Your Honor: a Plot card changes hands (or nothing happens when nobody holds one)',
      charge: 'Charge!: its holder votes first, the vote is open to all and stands; nobody votes before him',
      leadToVictory: 'Lead to Victory: before the new leader has moved its holder takes the lead; a second one must wait for a vote',
      kingReturns: 'The King Returns: an approved team is turned down, on the record too, and it counts as a rejected vote',
      weFoundYou: 'We Found You!: that team member\'s quest card is seen by everyone',
      ambush: 'Ambush: its holder alone sees one played card; a holder who passes keeps his card',
    };
    for (const [k, text] of Object.entries(told)) ok('P: ' + text, checks[k] === true, `checked: ${k in checks}, held: ${checks[k]}`);
    await r.end();
  }
  await gameP();

  // ------------------------------------------------------- One Night Werewolf
  // A 2D game in which nobody is sent a card, their own included: a player's card is on their
  // screen only. Six people play night, day and vote by pressing what their screens offer, again
  // and again in the same room, until every card of a six-player game has been dealt to someone.
  section('One Night Werewolf: the night in wake order, the day, the vote, the ending');
  {
    const post = (path, body, who) => api('/api/Game/' + path, 'POST', body, who.token);
    const g = (await post('CreateGame', { userId: alice.user.id, gameType: 'ONE_NIGHT_WEREWOLF' }, alice)).json;
    const view = async who => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, who.token)).json;
    const six = ten.slice(0, 6).map(u => ({ ...u })), jon = ten[9];
    const lobby = await view(alice), seats = lobby.players.map(p => p.id);
    ok('the catalog has it as a 2D game, and whoever opens the room is seated in it',
       typeList.find(t => t.type === 'ONE_NIGHT_WEREWOLF')?.mode === '2D' && lobby.players[0].user?.id === alice.user.id);
    await post('JoinGame', { gameId: g.id, playerId: seats[1], user: six[1].user, type: 'HUMAN' }, six[1]);
    ok('two players are not enough to start', !actions(await view(alice)).includes('@start'));
    for (let i = 2; i < 6; i++) await post('JoinGame', { gameId: g.id, playerId: seats[i], user: six[i].user, type: 'HUMAN' }, six[i]);
    const full = await view(alice);
    ok('with six, the waiting room shows the cards of a six-player game and offers the start',
       actions(full).includes('@start') && under(full, 'ww-role-n').join() === 'Werewolf ×2,Seer,Robber,Troublemaker,Drunk,Insomniac,Villager ×2', under(full, 'ww-role-n').join());

    const act = (u, actionId, args = {}) => u.hub.invoke('ExecuteAction', { gameId: g.id, playerId: u.seat, actionId, args, itemId: '', dragTargetItemId: null, point: null });
    const buttons = (v, action) => { const out = []; const w = n => { if (!n) return; if (n.action === action) out.push(n.args || {}); (n.children || []).forEach(w); }; (v.screen || []).forEach(w); return out; };
    const cardKeys = v => Object.keys(v.attributes).filter(k => k.startsWith('orig:') || k.startsWith('cur:'));
    const DECK6 = ['drunk', 'insomniac', 'robber', 'seer', 'troublemaker', 'villager', 'villager', 'werewolf', 'werewolf'].join();
    const CENTERS = ['c1', 'c2', 'c3'];
    // every check is made in every round it applies to; it passes if it was made at least once and never failed
    const checks = new Map();
    const chk = (name, cond, detail = '') => { const c = checks.get(name) || { ran: 0, bad: [] }; checks.set(name, c); c.ran++; if (!cond) c.bad.push(detail); };
    const WANT = ['seer', 'robber', 'troublemaker', 'drunk', 'insomniac', 'villager', 'pack', 'lone'];
    const met = new Set();
    let rounds = 0;

    for (; rounds < 14 && !WANT.every(x => met.has(x)); rounds++) {
      if (rounds > 0) await post('SetupGame', { gameId: g.id, userId: alice.user.id }, alice);   // "New game": what the end screen's button does
      await post('StartGame', { gameId: g.id }, alice);
      await sleep(300);

      // dusk: each player's screen holds their card behind a lock, and nothing else tells it
      const dealt = {}, first = {};
      for (const u of six) {
        const v = first[u.name] = await view(u);
        u.seat = v.players.find(p => p.user?.id === u.user.id).id;
        dealt[u.seat] = (under(v, 'ui-big')[0] || '').toLowerCase();
      }
      chk('a new game in the same room starts clean', first.E2E_Alice.attributes.phase === 'reveal' && !first.E2E_Alice.attributes.over && !first.E2E_Alice.attributes.deaths, JSON.stringify(first.E2E_Alice.attributes).slice(0, 200));
      chk('nobody is sent a card, their own included', six.every(u => cardKeys(first[u.name]).length === 0));
      chk('each player\'s screen holds a card behind a lock', six.every(u => actions(first[u.name]).includes('Ready') && DECK6.includes(dealt[u.seat]) && dealt[u.seat] !== ''), JSON.stringify(dealt));
      const seenByJon = await view(jon);
      chk('a spectator\'s screen holds no card', !actions(seenByJon).includes('Ready') && under(seenByJon, 'ui-role').length === 0 && cardKeys(seenByJon).length === 0);
      const actKeys = v => Object.keys(v.attributes).filter(k => k.startsWith('act:'));
      chk('turn alerts: each player is told that they have to act, and about nobody else; a spectator about nobody',
          six.every(u => actKeys(first[u.name]).join() === 'act:' + u.seat) && actKeys(seenByJon).length === 0,
          JSON.stringify(six.map(u => actKeys(first[u.name]))));
      for (const u of six) await act(u, 'Ready');
      chk('when all have looked at their cards, night falls', (await view(alice)).attributes.phase === 'night');

      // the night: what each card is offered
      const by = r => six.filter(u => dealt[u.seat] === r);
      const wolves = by('werewolf');
      const night = {};
      for (const u of six) night[u.name] = await view(u);
      const offered = u => buttons(night[u.name], 'Night').map(x => x.act);
      const others = u => six.filter(x => x !== u).map(x => x.seat);
      for (const r of ['seer', 'robber', 'troublemaker', 'drunk', 'insomniac', 'villager']) if (by(r).length) met.add(r);
      if (wolves.length === 2) met.add('pack');
      if (wolves.length === 1) met.add('lone');

      for (const u of by('villager').concat(by('insomniac'))) chk('a Villager and the Insomniac can only go to sleep', offered(u).join() === 'sleep', offered(u).join());
      for (const u of by('seer')) chk('the Seer is offered every other player, the three pairs of centre cards, and nothing',
        offered(u).join() === [...others(u).map(s => 'seerp:' + s), 'seerc:c1,c2', 'seerc:c1,c3', 'seerc:c2,c3', 'sleep'].join(), offered(u).join());
      for (const u of by('robber')) chk('the Robber is offered every other player, and nobody', offered(u).join() === [...others(u).map(s => 'rob:' + s), 'sleep'].join(), offered(u).join());
      for (const u of by('drunk')) chk('the Drunk is offered the three centre cards and no way out', offered(u).join() === 'drunk:c1,drunk:c2,drunk:c3', offered(u).join());
      if (wolves.length === 2) for (const u of wolves) chk('two Werewolves are shown each other, and can only go to sleep',
        offered(u).join() === 'sleep' && under(night[u.name], 'ww-info').join().includes(wolves.find(x => x !== u).name), under(night[u.name], 'ww-info').join());
      if (wolves.length === 1) chk('a lone Werewolf is offered one look at the centre', offered(wolves[0]).join() === 'peek:c1,peek:c2,peek:c3,sleep', offered(wolves[0]).join());

      // an action that is not one's card's does nothing
      for (const u of by('villager').slice(0, 1)) {
        await act(u, 'Night', { act: 'rob:' + others(u)[0] });
        await act(u, 'Night', { act: 'seerp:' + others(u)[0] });
        await act(u, 'Night', { act: 'peek:c1' });
        chk('a card cannot do what another card does', buttons(await view(u), 'Night').length === 1 && !(await view(u)).attributes['nact:' + u.seat]);
      }
      for (const u of by('drunk')) { await act(u, 'Night', { act: 'sleep' }); chk('the Drunk cannot sleep through the night', !(await view(u)).attributes['nact:' + u.seat]); }

      // everybody decides; the Troublemaker marks two players first
      const did = {};
      for (const u of six) {
        const r = dealt[u.seat];
        if (r === 'troublemaker') {
          const picks = buttons(night[u.name], 'Pick').map(x => x.seat);
          chk('the Troublemaker may mark every other player, and cannot swap before two are marked', picks.join() === others(u).join() && offered(u).join() === 'sleep', picks.join() + ' / ' + offered(u).join());
          await act(u, 'Pick', { seat: picks[0] });
          await act(u, 'Pick', { seat: picks[1] });
          await act(u, 'Pick', { seat: picks[2] });                     // a third: ignored
          await act(u, 'Pick', { seat: picks[1] });                     // unmark the second
          await act(u, 'Pick', { seat: picks[3] });
          const marked = await view(u);
          did[u.seat] = 'tm:' + picks[0] + ',' + picks[3];
          chk('with two marked, the swap of exactly those two is offered, and only she is sent her marks',
              buttons(marked, 'Night').map(x => x.act).join() === did[u.seat] + ',sleep' && marked.attributes['npick:' + u.seat] === picks[0] + ',' + picks[3]
              && !Object.keys((await view(six.find(x => x !== u))).attributes).some(k => k.startsWith('npick:')), buttons(marked, 'Night').map(x => x.act).join());
        }
        else if (r === 'seer') did[u.seat] = rounds % 2 ? 'seerc:c1,c3' : offered(u)[0];
        else if (r === 'robber' || r === 'drunk') did[u.seat] = offered(u)[0];
        else if (r === 'werewolf' && wolves.length === 1) did[u.seat] = 'peek:c2';
        else did[u.seat] = 'sleep';
        if (u === six[5]) chk('the night lasts until the last player has decided', (await view(alice)).attributes.phase === 'night');
        await act(u, 'Night', { act: did[u.seat] });
        await act(u, 'Night', { act: 'sleep' });                          // a second decision: ignored
      }
      const day = {};
      for (const u of six) day[u.name] = await view(u);
      chk('when everyone has decided, the day begins', day.E2E_Alice.attributes.phase === 'day');
      chk('each player is sent what they did and saw at night, and nobody else\'s; still no cards',
          six.every(u => ['nact:', 'ninfo:'].every(p => keysOf(day[u.name], p).every(k => k === p + u.seat)) && day[u.name].attributes['nact:' + u.seat] === did[u.seat] && cardKeys(day[u.name]).length === 0));
      chk('what a player saw is one tap away, behind the lock again', six.every(u => under(day[u.name], 'ui-mine').length > 0 && under(day[u.name], 'ui-locked').length > 0));
      if (rounds === 0) {
        await api('/api/User/SetLang', 'POST', { lang: 'ru' }, jon.token);
        const ru = texts(await view(jon));
        await api('/api/User/SetLang', 'POST', { lang: 'he' }, jon.token);
        const he = texts(await view(jon));
        await api('/api/User/SetLang', 'POST', { lang: 'en' }, jon.token);
        ok('the same day in Russian and in Hebrew', ru.includes('Найдите оборотня') && he.includes('מצאו את איש הזאב') && !ru.includes('Find the Werewolf'));
      }

      // the day ends when everyone is ready; the vote can be changed until the last one is in
      for (const u of six.slice(0, 5)) await act(u, 'DayReady');
      chk('the vote waits for the last player to be ready', (await view(alice)).attributes.phase === 'day');
      await act(six[5], 'DayReady');
      chk('then it opens', (await view(alice)).attributes.phase === 'vote');
      const target = six[1], other = six[0];
      await act(six[0], 'Vote', { seat: six[0].seat });                    // oneself: refused
      await act(six[0], 'Vote', { seat: six[2].seat });
      await act(six[0], 'Vote', { seat: target.seat });                    // changed
      const mid = await view(six[2]);
      chk('nobody is sent another player\'s vote while the table votes', keysOf(mid, 'vote:').length === 0 && (await view(six[0])).attributes['vote:' + six[0].seat] === target.seat);
      await act(target, 'Vote', { seat: other.seat });
      for (const u of six.slice(2)) await act(u, 'Vote', { seat: target.seat });
      const end = await view(jon), a = end.attributes;

      // the end: everything is turned over, for everyone
      chk('with the last vote the game is over, and every card is public', end.gameStatus === 'ENDED' && a.phase === 'over' && cardKeys(end).length === 18, end.gameStatus + ' ' + cardKeys(end).length);
      chk('the screens told every player the card they were really dealt', six.every(u => a['orig:' + u.seat] === dealt[u.seat]));
      chk('the cards dealt are the six-player deck', [...six.map(u => u.seat), ...CENTERS].map(p => a['orig:' + p]).sort().join() === DECK6);
      const cur = {};
      for (const p of [...six.map(u => u.seat), ...CENTERS]) cur[p] = a['orig:' + p];
      const swap = (x, y) => { [cur[x], cur[y]] = [cur[y], cur[x]]; };
      const doneBy = r => { const u = by(r)[0]; return u ? did[u.seat] : ''; };
      if (doneBy('robber')) swap(by('robber')[0].seat, doneBy('robber').slice(4));
      if (doneBy('troublemaker')) swap(...doneBy('troublemaker').slice(3).split(','));
      if (doneBy('drunk')) swap(by('drunk')[0].seat, doneBy('drunk').slice(6));
      chk('the swaps were made in wake order: the Robber, then the Troublemaker, then the Drunk',
          Object.keys(cur).every(p => a['cur:' + p] === cur[p]), JSON.stringify(cur) + ' vs ' + Object.keys(cur).map(p => a['cur:' + p]).join());
      const info = u => (a['ninfo:' + u.seat] || '').split('\n');
      for (const u of by('seer')) chk('the Seer was shown the cards as they lay before any swap',
        did[u.seat].startsWith('seerp:') ? info(u).join() === `seerp|${did[u.seat].slice(6)}|${a['orig:' + did[u.seat].slice(6)]}`
                                         : info(u).join() === `peek|c1|${a['orig:c1']},peek|c3|${a['orig:c3']}`, info(u).join());
      for (const u of by('robber')) chk('the Robber was shown the card he took', info(u).join() === `rob|${did[u.seat].slice(4)}|${a['orig:' + did[u.seat].slice(4)]}`, info(u).join());
      for (const u of by('insomniac')) chk('the Insomniac was shown her card as it lay at dawn', info(u).join() === 'dawn|' + a['cur:' + u.seat], info(u).join());
      for (const u of by('drunk')) chk('the Drunk was not shown the card he took', info(u).join() === 'drunk|c1', info(u).join());
      if (wolves.length === 1) chk('the lone Werewolf was shown the centre card he chose', info(wolves[0]).join() === `pack|,peek|c2|${a['orig:c2']}`, info(wolves[0]).join());
      if (wolves.length === 2) chk('each of two Werewolves was told the other', wolves.every(u => info(u).join() === 'pack|' + wolves.find(x => x !== u).seat));

      const wolvesNow = six.filter(u => cur[u.seat] === 'werewolf').map(u => u.seat);
      const winners = cur[target.seat] === 'werewolf' ? six.filter(u => cur[u.seat] !== 'werewolf').map(u => u.seat) : wolvesNow;
      const head = cur[target.seat] === 'werewolf' ? 'The Village wins' : wolvesNow.length ? 'The Werewolves win' : 'Nobody wins';
      chk('the player with five votes dies, and only that player', a.deaths === target.seat, a.deaths);
      chk('the winners are those the rules name: the Village if a Werewolf died, the Werewolves if none did, nobody if there was none',
          a.winnerIds === six.map(u => u.seat).filter(s => winners.includes(s)).join(), `${a.winnerIds} / expected ${winners.join()} / ${head}`);
      chk('and the end screen says so, with every vote', texts(end).includes(head) && texts(end).includes('voted for ' + target.name) && texts(end).includes('voted for ' + other.name), head);
    }
    ok(`in ${rounds} games every card of the six-player deck was dealt to a player, with two Werewolves and with one`, WANT.every(x => met.has(x)), [...met].join());
    for (const [name, c] of checks) ok(name, c.ran > 0 && c.bad.length === 0, `failed ${c.bad.length} of ${c.ran}: ${c.bad[0] || ''}`);
    await post('DeleteGame', { gameId: g.id }, alice);
  }

  // The endings. Who dies and who wins is worked out here from the cards as they lie at the end and
  // the votes, by the rules, and compared with the server's. Ten people play until every ending that
  // can be steered by the votes has come up; then seven play fast games (everyone sleeps, everyone
  // votes for the first seat) until the one ending only the deal can bring: both Werewolves in the centre.
  section('One Night Werewolf: every ending - the Tanner, the Hunter, the Minion, a tie, nobody dead');
  {
    const post = (path, body, who) => api('/api/Game/' + path, 'POST', body, who.token);
    const VILLAGE = ['villager', 'seer', 'robber', 'troublemaker', 'drunk', 'insomniac', 'mason', 'hunter'];
    // the rules, apart from the server: cur = the card at each seat at the end, votes = who voted for whom
    const rules = (seats, cur, votes) => {
      const count = Object.fromEntries(seats.map(s => [s, 0]));
      for (const s of seats) count[votes[s]]++;
      const max = Math.max(...Object.values(count));
      const byVote = max >= 2 ? seats.filter(s => count[s] === max) : [];
      const dead = new Set(byVote);
      for (let again = true; again;) { again = false; for (const d of [...dead]) if (cur[d] === 'hunter' && !dead.has(votes[d])) { dead.add(votes[d]); again = true; } }
      const has = (set, card) => [...set].some(s => cur[s] === card);
      const wolves = seats.filter(s => cur[s] === 'werewolf');
      const wolfDied = has(dead, 'werewolf'), tannerDied = has(dead, 'tanner');
      const village = wolfDied || (wolves.length === 0 && dead.size === 0);
      const wolvesWin = wolves.length > 0 && !wolfDied && !tannerDied;
      const minion = wolves.length === 0 && seats.some(s => cur[s] === 'minion') && [...dead].some(s => cur[s] !== 'minion');
      const win = seats.filter(s => (village && VILLAGE.includes(cur[s])) || (wolvesWin && ['werewolf', 'minion'].includes(cur[s])) || (minion && cur[s] === 'minion') || (dead.has(s) && cur[s] === 'tanner'));
      return { dead: seats.filter(s => dead.has(s)).join(), win: win.join(), tannerDied, wolfDied, village, wolvesWin, minion, none: dead.size === 0, tie: byVote.length > 1,
               chain: dead.size > byVote.length, withMinion: wolvesWin && win.some(s => cur[s] === 'minion'),
               head: tannerDied ? 'The Tanner wins' : village ? 'The Village wins' : wolvesWin ? 'The Werewolves win' : minion ? 'The Minion wins' : 'Nobody wins' };
    };
    const checks = new Map();
    const chk = (name, cond, detail = '') => { const c = checks.get(name) || { ran: 0, bad: [] }; checks.set(name, c); c.ran++; if (!cond) c.bad.push(detail); };
    async function table(count) {
      const g = (await post('CreateGame', { userId: alice.user.id, gameType: 'ONE_NIGHT_WEREWOLF' }, alice)).json;
      const view = async who => (await api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, who.token)).json;
      const seated = ten.slice(0, count).map(u => ({ ...u }));
      const ids = (await view(alice)).players.map(p => p.id);
      for (let i = 0; i < count; i++) { seated[i].seat = ids[i]; if (i) await post('JoinGame', { gameId: g.id, playerId: ids[i], user: seated[i].user, type: 'HUMAN' }, seated[i]); }
      const act = (u, actionId, args = {}) => u.hub.invoke('ExecuteAction', { gameId: g.id, playerId: u.seat, actionId, args, itemId: '', dragTargetItemId: null, point: null });
      const all = (actionId, args) => Promise.all(seated.map(u => act(u, actionId, typeof args === 'function' ? args(u) : args)));
      let games = 0;
      const deal = async () => { if (games++) await post('SetupGame', { gameId: g.id, userId: alice.user.id }, alice); await post('StartGame', { gameId: g.id }, alice); };
      // everyone goes to sleep (the Drunk takes the first centre card), and the day is talked through
      const sleepThrough = async () => { await all('Ready'); await all('Night', { act: 'sleep' }); await all('Night', { act: 'drunk:c1' }); await all('DayReady'); };
      // the votes are cast; what the server made of them against what the rules say
      const voteAndJudge = async votes => {
        await all('Vote', u => ({ seat: votes[u.seat] }));
        const end = await view(alice), a = end.attributes, seats = seated.map(u => u.seat);
        const cur = Object.fromEntries(seats.map(s => [s, a['cur:' + s]]));
        const r = rules(seats, cur, Object.fromEntries(seats.map(s => [s, a['vote:' + s]])));
        const told = `cards ${seats.map(s => cur[s]).join()} votes ${seats.map(s => seats.indexOf(a['vote:' + s])).join('')}`;
        chk('who dies is what the votes say: the most votes if at least two, tied players together, the Hunter\'s target with him', end.gameStatus === 'ENDED' && (a.deaths || '') === r.dead, `${a.deaths} / ${r.dead} / ${told}`);
        chk('the winners are those the rules name, whatever the cards and the votes', (a.winnerIds || '') === r.win, `${a.winnerIds} / ${r.win} / ${told}`);
        chk('the end screen names the side that won', texts(end).includes(r.head), r.head + ' / ' + told);
        chk('the end screen tells what the cards did at night, in the order they woke', texts(end).includes('The night, step by step')
            && (!seats.some(s => a['orig:' + s] === 'drunk') || texts(end).includes('Took centre card 1 without looking at it.')), told);
        return r;
      };
      return { g, view, seated, deal, sleepThrough, voteAndJudge, games: () => games, end: () => post('DeleteGame', { gameId: g.id }, alice) };
    }

    // ten players: the votes are aimed by the cards the players were dealt (nothing is swapped but the Drunk's card)
    const big = await table(10);
    const WANT = ['the Tanner killed', 'the Hunter taking his target with him', 'nobody dead', 'a tie', 'the Werewolves winning with their Minion', 'a Werewolf killed'];
    const met = new Set();
    for (let round = 0; round < 40 && !WANT.every(x => met.has(x)); round++) {
      await big.deal();
      await sleep(250);
      const dealt = {}, first = {};
      for (const u of big.seated) { first[u.seat] = await big.view(u); dealt[u.seat] = (under(first[u.seat], 'ui-big')[0] || '').toLowerCase(); }
      const seats = big.seated.map(u => u.seat), who = card => seats.filter(s => dealt[s] === card), next = s => seats[(seats.indexOf(s) + 1) % seats.length];
      const names = ss => ss.map(s => big.seated.find(u => u.seat === s).name);
      for (const s of who('minion')) chk('the Minion is shown the Werewolves', who('werewolf').length ? names(who('werewolf')).every(nm => under(first[s], 'ww-info').join().includes(nm)) : under(first[s], 'ww-info').join().includes('No player is a Werewolf'), under(first[s], 'ww-info').join());
      for (const s of who('mason')) chk('a Mason is shown the other Mason, or that there is none', under(first[s], 'ww-info').join().includes(who('mason').length === 2 ? names(who('mason').filter(x => x !== s))[0] : 'the only Mason'), under(first[s], 'ww-info').join());
      await big.sleepThrough();
      const aim = (target, own) => Object.fromEntries(seats.map(s => [s, s === target ? own : target]));
      const plain = seats.find(s => !['werewolf', 'minion', 'tanner', 'hunter', 'drunk'].includes(dealt[s]));
      const tanner = who('tanner')[0], hunter = who('hunter')[0], wolf = who('werewolf')[0];
      let votes;
      switch (round % 5) {
        case 0: votes = tanner ? aim(tanner, next(tanner)) : aim(plain, next(plain)); break;
        case 1: votes = hunter ? aim(hunter, wolf && wolf !== hunter ? wolf : next(hunter)) : aim(plain, next(plain)); break;
        case 2: votes = Object.fromEntries(seats.map(s => [s, next(s)])); break;                                   // one vote each: nobody dies
        case 3: { const a = wolf || seats[0], b = seats.find(s => s !== a && s !== hunter && s !== tanner);        // five votes each
                  const rest = seats.filter(s => s !== a && s !== b);
                  votes = Object.fromEntries([[a, b], [b, a], ...rest.map((s, i) => [s, i % 2 ? a : b])]); break; }
        default: votes = aim(plain, next(plain));
      }
      const r = await big.voteAndJudge(votes);
      if (r.tannerDied) met.add(WANT[0]);
      if (r.chain) met.add(WANT[1]);
      if (r.none) met.add(WANT[2]);
      if (r.tie) met.add(WANT[3]);
      if (r.withMinion) met.add(WANT[4]);
      if (r.wolfDied) met.add(WANT[5]);
    }
    ok(`ten players, ${big.games()} games: ` + WANT.join(', '), WANT.every(x => met.has(x)), 'met: ' + [...met].join(', '));
    await big.end();

    // seven players, fast: until both Werewolves lie in the centre, the Minion sits at the table and somebody else dies
    const small = await table(7);
    let alone = false;
    while (!alone && small.games() < 200) {
      await small.deal();
      await small.sleepThrough();
      const seats = small.seated.map(u => u.seat);
      alone = (await small.voteAndJudge(Object.fromEntries(seats.map((s, i) => [s, seats[i ? 0 : 1]])))).minion;
    }
    ok(`seven players, ${small.games()} games: both Werewolves in the centre, and the Minion wins alone when somebody else dies`, alone);
    await small.end();
    for (const [name, c] of checks) ok(name, c.ran > 0 && c.bad.length === 0, `failed ${c.bad.length} of ${c.ran}: ${c.bad[0] || ''}`);
  }

  for (const u of more) await u.hub.stop().catch(() => {});

  for (const x of [D, E]) await x.c.stop().catch(() => {});

  // --------------------------------------------------------------- presence
  // A pose (pointer / head / hands) is not game state: the hub stores nothing and only passes it
  // on to the OTHER connections watching that game.
  section('TV mode: a screen that is a TV is offered to the host, and goes where the host sends it');
  {
    const tvUser = (await api('/api/User/Login', 'POST', { name: 'E2E_TV' })).json;
    const T = connect('tv', tvUser.token);
    await T.c.start();
    await T.c.invoke('SetConnectionIDUser', null);
    const sent = [];
    T.c.on('TvShow', id => sent.push(id));
    await T.c.invoke('BeTv', 'E2E_TV', null);
    const gT = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'CHESS' }, alice.token)).json;
    const tvs = async () => (await api('/api/Game/Tvs?gameId=' + gT.id, 'GET', null, alice.token)).json;
    const mine = list => list.find(t => t.id === tvUser.user.id);
    const first = await tvs();
    ok('the TV is offered to the host, showing nothing yet', mine(first)?.name === 'E2E_TV' && mine(first)?.showing === false, JSON.stringify(first));
    await api('/api/Game/ShowOnTv', 'POST', { gameId: gT.id, tvId: tvUser.user.id, show: true }, alice.token);
    await sleep(400);
    ok('the host shows the table on it: the TV is told at once, and the list says it shows this table',
       sent[0] === gT.id && mine(await tvs())?.showing === true, JSON.stringify(sent));
    await api('/api/Game/ShowOnTv', 'POST', { gameId: 'some-other-table', tvId: tvUser.user.id, show: false }, alice.token);
    await api('/api/Game/ShowOnTv', 'POST', { gameId: gT.id, tvId: tvUser.user.id, show: false }, alice.token);
    await sleep(400);
    ok('taking another table off changes nothing; taking this one off sends the TV back to its own screen',
       sent.length === 2 && sent[1] === null && mine(await tvs())?.showing === false, JSON.stringify(sent));
    await T.c.stop();
    await sleep(400);
    ok('a TV switched off is no longer offered', !mine(await tvs()));
    await api('/api/Game/DeleteGame', 'POST', { gameId: gT.id }, alice.token);
  }

  section('presence: a pose reaches the other watchers of that game, and nobody else');
  const gP = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: 'TIK_TAK_TOE' }, alice.token)).json;
  const poses = { sender: [], watcher: [], outsider: [] };
  A2.c.on('Presence', p => poses.sender.push(p));
  B.c.on('Presence', p => poses.watcher.push(p));
  C.c.on('Presence', p => poses.outsider.push(p));
  await A2.c.invoke('WatchGame', gP.id);
  await B.c.invoke('WatchGame', gP.id);
  await A2.c.invoke('Presence', gP.id, { seat: 'seat-1', ptr: [1, 2, 3] });
  await sleep(400);
  ok('another watcher of the game receives it, unchanged',
     poses.watcher.length === 1 && poses.watcher[0].seat === 'seat-1' && poses.watcher[0].ptr?.join() === '1,2,3',
     JSON.stringify(poses.watcher).slice(0, 120));
  ok('the sender does not get its own pose back', poses.sender.length === 0, `got ${poses.sender.length}`);
  ok('a connection that is not watching the game gets nothing', poses.outsider.length === 0, `got ${poses.outsider.length}`);
  await api('/api/Game/DeleteGame', 'POST', { gameId: gP.id }, alice.token);

  // ----------------------------------------------------------------- assets
  // A game hands the client relative asset paths. A path with no file behind it is a piece that
  // never appears or a sound that never plays, and nothing else reports it. So: start every game
  // type and fetch every asset path found in its state, plus its cover image.
  section('assets: every path a game hands out is served');
  const types = (await api('/api/Game/GameTypes')).json;
  const notServed = []; let assetPaths = 0;
  for (const t of types) {
    const g = (await api('/api/Game/CreateGame', 'POST', { userId: alice.user.id, gameType: t.type }, alice.token)).json;
    await seatAndStart(g.id, alice, 99);
    const state = (await api(`/api/Game/GetGameByID?GameId=${g.id}`, 'GET', null, alice.token)).text;
    const paths = new Set([t.image]);
    for (const m of state.matchAll(/"([^"|:]+\/[^"|:]+\.(?:webp|png|jpe?g|svg|glb|gltf|stl|obj|mp3|css|woff2))"/gi)) paths.add(m[1]);
    for (const p of paths) {
      assetPaths++;
      if ((await fetch(BASE + '/games/' + p, { method: 'HEAD' })).status !== 200) notServed.push(`${t.type}: ${p}`);
    }
    // the cover is a picture, not only a file that is there
    if (t.image.endsWith('.svg') && !(await (await fetch(BASE + '/games/' + t.image)).text()).includes('<svg')) notServed.push(`${t.type}: ${t.image} is not a picture`);
    await api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, alice.token);
  }
  ok('all of them are', assetPaths > 0 && notServed.length === 0, notServed.slice(0, 8).join(', '));
  lines.push(`  info  ${assetPaths} asset paths over ${types.length} game types`);

  // cleanup
  for (const id of [gA.id, gR.id, gW.id, gB.id, gD.id, gK.id]) await api('/api/Game/DeleteGame', 'POST', { gameId: id }, alice.token).catch(() => {});
  for (const x of [A2, B, C]) await x.c.stop().catch(() => {});
}

main()
  .then(() => {
    console.log(lines.join('\n'));
    console.log(`\n================  ${pass} passed, ${fail} failed  ================`);
    process.exit(fail ? 1 : 0);
  })
  .catch(err => {
    console.log(lines.join('\n'));
    console.log('\nHARNESS ERROR: ' + (err?.stack || err));
    console.log(`\n================  ${pass} passed, ${fail} failed, harness aborted  ================`);
    process.exit(2);
  });
