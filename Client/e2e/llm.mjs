// MGx language-model test: AI players that ask a model (Services/Llm.cs), without spending anything.
// It starts the server itself, on its own port and database, pointed at a stand-in for OpenRouter
// that this file runs and scripts:
//   cd Client && npm run e2e:llm        (build the server first: dotnet build MG.Server.csproj)
import { spawn } from 'child_process';
import http from 'http';
import fs from 'fs'; import os from 'os'; import path from 'path'; import { fileURLToPath } from 'url';

const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const DLL = process.env.MGX_SERVER_DLL || path.join(repo, 'bin', 'Debug', 'net11.0', 'MG.Server.dll');
const BASE = 'http://127.0.0.1:5197', MODEL_PORT = 5196, KEY = 'test-key-not-a-real-one';
const dbFile = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'mgx-llm-')), 'store.db');
const sleep = ms => new Promise(r => setTimeout(r, ms));

let pass = 0, fail = 0;
function ok(name, cond, detail = '') {
  if (cond) { pass++; console.log(`  PASS  ${name}`); }
  else { fail++; console.log(`  FAIL  ${name}${detail ? '\n          -> ' + detail : ''}`); }
}

// ---- the stand-in model: answers every question the way `mode` says, and keeps what it was asked ----
let mode = 'reject', teams = 0;
const asked = [];
const model = http.createServer((req, res) => {
  let raw = '';
  req.on('data', d => raw += d);
  req.on('end', async () => {
    const body = JSON.parse(raw);
    const user = body.messages[1].content;
    asked.push({ auth: req.headers.authorization, model: body.model, system: body.messages[0].content, user, schema: body.response_format?.json_schema?.schema });
    let content;
    if (mode === 'garbage') content = 'I would rather not say.';
    else if (mode === 'wrong') content = JSON.stringify({ why: 'x', team: ['A'], vote: 'maybe', card: 'both' });
    else {
      if (mode === 'slow') await sleep(4000);
      const size = +(user.match(/Choose exactly (\d+) players/) || [])[1] || 0;
      // 'spread' is 'approve' with teams that move round the table, so that every seat goes on a quest
      const yes = mode === 'approve' || mode === 'spread', from = mode === 'spread' ? 3 * teams++ : 0;
      content = JSON.stringify(size ? { why: 'test', team: Array.from({ length: size }, (_, i) => 'ABCDEFG'[(from + i) % (mode === 'spread' ? 7 : 5)]) }
        : body.response_format?.json_schema?.schema?.properties?.action ? { why: 'test', action: body.response_format.json_schema.schema.properties.action.enum[0] }
        : user.includes('"target"') ? { why: 'test', target: 'B' }
        : user.includes('Vote on it') ? { why: 'test', vote: yes ? 'approve' : 'reject' } : { why: 'test', card: yes ? 'success' : 'sabotage' });
    }
    res.writeHead(200, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ choices: [{ message: { content } }], usage: { prompt_tokens: 1, completion_tokens: 1, cost: 0 } }));
  });
});

let server = null;
async function startServer() {
  server = spawn('dotnet', [DLL, '--urls', BASE], {
    cwd: repo, stdio: 'ignore',
    env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Production', ConnectionStrings__DefaultConnection: `Data Source=${dbFile}`,
           OPENROUTER_API_KEY: KEY, Llm__Url: `http://127.0.0.1:${MODEL_PORT}/chat`, Llm__Model: 'test/model', Llm__DeadlineSeconds: '2' },
  });
  for (let i = 0; i < 60; i++) {
    try { if ((await fetch(BASE + '/api/Game/GameTypes')).ok) return; } catch {}
    await sleep(250);
  }
  throw new Error('server did not start: ' + DLL);
}

async function api(p, method = 'GET', body = null, token = null) {
  const h = { 'Content-Type': 'application/json' };
  if (token) h['Authorization'] = 'Bearer ' + token;
  const r = await fetch(BASE + p, { method, headers: h, body: body ? JSON.stringify(body) : undefined });
  const text = await r.text();
  try { return text ? JSON.parse(text) : null; } catch { return null; }
}

// A game with five bots and nobody else. Returns a function that reads it.
async function botGame(me, gameType = 'RESISTANCE', options = [], bots = 5) {
  const g = await api('/api/Game/CreateGame', 'POST', { userId: me.user.id, gameType }, me.token);
  for (const o of options) await api('/api/Game/SetOption', 'POST', { gameId: g.id, name: o.split('=')[0], value: o.split('=')[1] || '1' }, me.token);
  const view = () => api('/api/Game/GetGameByID?GameId=' + g.id, 'GET', null, me.token);
  const seats = (await view()).players;
  for (let i = 0; i < bots; i++) await api('/api/Game/JoinGame', 'POST', { gameId: g.id, playerId: seats[i].id, user: null, type: 'AI' }, me.token);
  await api('/api/Game/StartGame', 'POST', { gameId: g.id }, me.token);
  return { view, end: () => api('/api/Game/DeleteGame', 'POST', { gameId: g.id }, me.token) };
}
const proposals = v => (v.attributes.hist || '').split('\n').filter(r => r.startsWith('P|')).map(r => r.split('|'));
async function until(game, cond, seconds) {
  let v = await game.view();
  for (let i = 0; i < seconds * 2 && !cond(v); i++) { await sleep(500); v = await game.view(); }
  return v;
}

async function main() {
  await new Promise(r => model.listen(MODEL_PORT, '127.0.0.1', r));
  await startServer();
  const me = await api('/api/User/Login', 'POST', { name: 'LLM_Tester' });

  console.log('\n== the model decides: told to reject every team, the bots reject five in a row ==');
  mode = 'reject';
  let game = await botGame(me);
  let v = await until(game, x => x.gameStatus === 'ENDED', 110);
  ok('the game ends with five rejected teams (the built-in rules never let that happen)',
     v.gameStatus === 'ENDED' && v.attributes.winReason === 'rejects', `status ${v.gameStatus}, reason ${v.attributes.winReason}, phase ${v.attributes.phase}`);
  ok('every vote on record is the model\'s', proposals(v).length === 5 && proposals(v).every(p => p[4] === '0' && p[5] === '0'),
     JSON.stringify(proposals(v).map(p => p[5] + '-' + p[6])));
  ok('every team is the one the model named', proposals(v).every(p => p[3].split(',').length === 2));
  await game.end();

  console.log('\n== what the model is asked ==');
  const votes = asked.filter(a => a.user.includes('Vote on it')), teams = asked.filter(a => a.user.includes('Choose exactly'));
  ok('it is asked for teams and for votes', teams.length === 5 && votes.length === 25, `teams ${teams.length}, votes ${votes.length}`);
  ok('with the key from the environment and the model from the settings', asked.every(a => a.auth === 'Bearer ' + KEY && a.model === 'test/model'));
  ok('and a schema for the answer', asked.every(a => a.schema?.required?.includes('why')));
  const loyal = asked.filter(a => a.user.includes('Your secret role: LOYAL')), spies = asked.filter(a => a.user.includes('Your secret role: SPY'));
  ok('a loyal bot is never told who the spies are', loyal.length > 0 && loyal.every(a => !a.user.includes('The spies are')), `loyal questions ${loyal.length}`);
  ok('a spy is', spies.length > 0 && spies.every(a => a.user.includes('The spies are')), `spy questions ${spies.length}`);
  ok('the record of earlier rounds is in the question', votes[votes.length - 1].user.includes('rejected 0-5'));

  // In each of these the game must simply go on, by the bots' own rules.
  for (const [name, m, wait] of [['answers that are not JSON', 'garbage', 25], ['answers of the wrong shape', 'wrong', 25], ['a model that is too slow (deadline 2s)', 'slow', 45]]) {
    console.log(`\n== ${name}: the built-in rules decide ==`);
    mode = m; asked.length = 0;
    game = await botGame(me);
    v = await until(game, x => proposals(x).length > 0, wait);
    const p = proposals(v)[0];
    ok('a team is proposed and voted on all the same', !!p && p[3].split(',').length === 2 && +p[5] + +p[6] === 5, `first proposal: ${p}`);
    ok('the model was asked', asked.length > 0, `questions: ${asked.length}`);
    await game.end();
  }

  // Avalon: the same players, but each character knows something else, and two more moments ask the model.
  console.log('\n== Avalon: each bot is told what its character knows; the Lady and the Assassin ask too ==');
  mode = 'approve'; asked.length = 0;
  game = await botGame(me, 'AVALON', ['morgana', 'lady']);
  v = await until(game, x => x.gameStatus === 'ENDED', 120);
  const at = v.attributes, order = (at.order || '').split(',');
  const letter = c => 'ABCDE'[order.findIndex(s => at['char:' + s] === c)];
  const letters = (...cs) => cs.map(letter).sort().join(', ');
  const told = c => asked.filter(a => a.user.includes(`You are ${letter(c)}. `));
  const all = (c, ...parts) => told(c).length > 0 && told(c).every(a => parts.every(p => a.user.includes(p)));
  ok('told to approve and to succeed, the bots bring three quests home and the game ends with the Assassin',
     v.gameStatus === 'ENDED' && at.results === 'S,S,S' && !!at.aim, `status ${v.gameStatus}, phase ${at.phase}, results ${at.results}`);
  ok('the rules the model is given are Avalon\'s', asked.length > 0 && asked.every(a => a.system.includes('Avalon')));
  ok('Merlin is told who is Evil', all('merlin', 'Your character: Merlin. ', `You know these players are Evil: ${letters('assassin', 'morgana')}.`), told('merlin')[0]?.user.slice(0, 300));
  ok('Percival is told the two who may be Merlin', all('percival', `You were shown: ${letters('merlin', 'morgana')}. One of them is Merlin`), told('percival')[0]?.user.slice(0, 300));
  ok('the Evil players are told each other',
     all('assassin', `The Evil players you know: ${letter('morgana')}.`) && all('morgana', `The Evil players you know: ${letter('assassin')}.`));
  ok('a Loyal Servant is told nobody',
     all('servant', 'a Loyal Servant of Arthur', 'you do not know which') && told('servant').every(a => !/You know these players|The Evil players you know|You were shown/.test(a.user)));
  const strike = asked.filter(a => a.user.includes('name the one player you believe is Merlin'));
  ok('the Assassin, and only he, is asked who Merlin is', strike.length === 1 && strike[0].user.includes('Your character: the Assassin'), 'questions: ' + strike.length);
  ok('and the player the model names is the one he strikes',
     ['assassin', 'morgana'].includes(at['char:' + order[1]]) ? !!at.aim : at.aim === order[1],
     `aim ${at.aim}, B is ${order[1]} (${at['char:' + order[1]]})`);
  ok('the holder of the Lady of the Lake is asked whom to examine', asked.some(a => a.user.includes('You hold the Lady of the Lake')));
  ok('and is told afterwards what she showed', asked.some(a => a.user.includes('Loyalty cards you were passed: ')));
  await game.end();

  console.log('\n== Avalon, seven bots with the Lunatic, the Cleric, the Untrustworthy Servant and Lancelots who change sides ==');
  asked.length = 0;
  game = await botGame(me, 'AVALON', ['lunatic', 'cleric', 'untrustworthy', 'lancelot=v2'], 7);
  v = await until(game, x => x.gameStatus === 'ENDED', 150);
  const b = v.attributes, seats7 = (b.order || '').split(',');
  const L7 = c => 'ABCDEFG'[seats7.findIndex(s => b['char:' + s] === c)];
  const told7 = (c, ...parts) => { const q = asked.filter(a => a.user.includes(`You are ${L7(c)}. `)); return q.length > 0 && q.every(a => parts.every(p => a.user.includes(p))); };
  ok('the game is played to its end', v.gameStatus === 'ENDED', `status ${v.gameStatus}, phase ${b.phase}, results ${b.results}`);
  ok('the Lunatic is told he must fail', told7('lunatic', 'Your character: the Lunatic', 'You must play the fail card on every quest'));
  ok('the Cleric is told the first leader\'s side', told7('cleric', 'You were shown at the start that the first leader, '));
  ok('the Untrustworthy Servant is told who the Assassin is', told7('untrustworthy', `You know the Assassin is ${L7('assassin')}.`, 'Merlin takes you for Evil'));
  ok('Merlin is told the Servant is among those he sees', told7('merlin', L7('untrustworthy'), 'one of them is the Untrustworthy Servant'));
  ok('a Lancelot is told that he may change sides, and the cards are in the question', told7('lancelotG', 'change sides whenever a Switch allegiance card comes up', 'Allegiance cards so far'));
  const guess = asked.filter(a => a.user.includes('name the player you believe is the Untrustworthy Servant'));
  ok('if three quests succeeded, the Assassin was asked for his guess first; if not, he was not',
     guess.length === ((b.results || '').split(',').filter(x => x === 'S').length === 3 ? 1 : 0) && (guess.length === 0 || !!b.recruit), `results ${b.results}, guesses ${guess.length}, recruit ${b.recruit}`);
  await game.end();

  console.log('\n== Avalon, seven bots with Sorcerers, Messengers, Excalibur and the Trapper ==');
  mode = 'spread'; asked.length = 0;
  game = await botGame(me, 'AVALON', ['sorcerers', 'messengers', 'excalibur', 'trapper'], 7);
  v = await until(game, x => x.gameStatus === 'ENDED', 170);
  ok('the game is played to its end', v.gameStatus === 'ENDED', `status ${v.gameStatus}, phase ${v.attributes.phase}, results ${v.attributes.results}`);
  ok('a Sorcerer is offered the Magic card, and no Fail', asked.some(a => a.user.includes('As a Sorcerer') && a.user.includes('"card": "success" or "magic"')));
  ok('a Messenger is offered the message card', asked.some(a => /"card": "success"( or "sabotage")? or "(goodMsg|evilMsg)"/.test(a.user)));
  ok('the holder of Excalibur is asked whose card to switch, or nobody\'s', asked.some(a => a.user.includes('You hold Excalibur') && a.schema?.properties?.target?.enum?.includes('none')));
  ok('the leader is asked which card to set aside', asked.some(a => a.user.includes('set one played card aside')));
  ok('the record tells every bot what was done with the cards', asked.some(a => a.user.includes('Cards turned over, by quest: 1: ')));
  await game.end();

  console.log('\n== Avalon, seven bots with the Plot cards ==');
  mode = 'approve'; asked.length = 0;
  game = await botGame(me, 'AVALON', ['plot'], 7);
  v = await until(game, x => x.gameStatus === 'ENDED', 170);
  ok('the bots hand the cards out, deal with them and play the game to its end', v.gameStatus === 'ENDED', `status ${v.gameStatus}, phase ${v.attributes.phase}, results ${v.attributes.results}`);
  ok('a leader is asked whom to give a drawn card to, and told what the card does', asked.some(a => a.user.includes('drew this plot card: "') && a.user.includes('Name that player.')));
  ok('who holds which card is in every later question', asked.some(a => a.user.includes('Plot cards held: ')));
  await game.end();

  // One Night Werewolf: the model is asked what a card does at night (only a card with a choice) and for the vote.
  // The stand-in takes the first thing it is offered at night, and votes for B.
  console.log('\n== One Night Werewolf, five bots: the model chooses what a card does at night, and the vote ==');
  mode = 'approve'; asked.length = 0;
  game = await botGame(me, 'ONE_NIGHT_WEREWOLF');
  v = await until(game, x => x.gameStatus === 'ENDED', 60);
  const w = v.attributes, ws = (w.order || '').split(',');
  const dealtW = s => w['orig:' + s], loneW = ws.filter(s => dealtW(s) === 'werewolf').length === 1;
  const nightQ = asked.filter(a => a.user.includes('It is the night')), voteQ = asked.filter(a => a.user.includes('Name the player you vote to kill'));
  const choosers = ws.filter(s => ['seer', 'robber', 'troublemaker'].includes(dealtW(s)) || (dealtW(s) === 'werewolf' && loneW));
  ok('the game is played to its end', v.gameStatus === 'ENDED' && w.phase === 'over', `status ${v.gameStatus}, phase ${w.phase}`);
  ok('the rules the model is given are this game\'s', asked.length > 0 && asked.every(a => a.system.includes('One Night Ultimate Werewolf')));
  ok('every bot is asked for its vote; only a card with a choice is asked about the night', voteQ.length === 5 && nightQ.length === choosers.length, `votes ${voteQ.length}, night ${nightQ.length} of ${choosers.length}`);
  ok('each bot is told the card it was dealt',
     asked.every(a => { const m = a.user.match(/You are ([A-E])\. The card you were dealt: (\w+)\./); return !!m && dealtW(ws['ABCDE'.indexOf(m[1])]) === m[2].toLowerCase(); }));
  ok('and the cards of the game, but nobody else\'s card', asked.every(a => a.user.includes('2 x Werewolf') && (a.user.match(/The card you were dealt/g) || []).length === 1));
  const rest = s => ws.filter(x => x !== s);
  const chosen = s => ({ seer: 'seerp:' + rest(s)[0], robber: 'rob:' + rest(s)[0], troublemaker: `tm:${rest(s)[0]},${rest(s)[1]}` })[dealtW(s)] || (dealtW(s) === 'werewolf' && loneW ? 'peek:c1' : 'sleep');
  ok('what the model chose at night is what the card did', ws.every(s => w['nact:' + s] === chosen(s)), ws.map(s => `${dealtW(s)}: ${w['nact:' + s]}`).join(', '));
  ok('the player the model named is the one each bot voted for, and that player died',
     rest(ws[1]).every(s => w['vote:' + s] === ws[1]) && (w.deaths || '').split(',').includes(ws[1]), ws.map(s => w['vote:' + s]).join());
  ok('by the vote a bot is told what its card showed it at night', choosers.length === 0 || voteQ.some(a => /You looked at|You swapped/.test(a.user)));
  await game.end();
}

main()
  .catch(err => { fail++; console.log('\nHARNESS ERROR: ' + (err?.stack || err)); })
  .finally(() => {
    try { server?.kill(); } catch {}
    model.close();
    console.log(`\n================  ${pass} passed, ${fail} failed  ================`);
    process.exit(fail ? 1 : 0);
  });
