// Open a game's 2D screen as one user and run a bit of JavaScript in it (for looking into a layout).
// node probe.js <gameId> <user name> "<js expression>" [phone|desk]
const { BASE, start, user, stop, sleep } = require('./ui-lib');
const [gameId, name, js, tag = 'phone'] = process.argv.slice(2);
(async () => {
  await start();
  const [w, h, mob] = tag === 'phone' ? [390, 844, true] : [1280, 800, false];
  const u = await user(name, w, h, mob, 0);
  await u.page.goto(BASE + '/game-2d/' + gameId, { waitUntil: 'networkidle2' });
  await sleep(1500);
  console.log(JSON.stringify(await u.page.evaluate(js), null, 1));
  await stop();
  process.exit(0);
})().catch(e => { console.log('ERR ' + (e.stack || e)); process.exit(1); });
