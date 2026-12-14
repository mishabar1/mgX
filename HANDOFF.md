# mgX — where the work stands, and how to work here

This file is the hand-over between work sessions (any account, any machine). Read it first, then
`CLAUDE.md` (the architecture rules). Keep it current: update it in the same commit as the work it describes.

## The project
- Repo: `mishabar1/mgX` (PUBLIC), branch `main`. Usual local path: `C:\projects\my\mgX`.
- Live: https://mg.mishabar.com — a DigitalOcean Droplet (46.101.194.38, Docker + Caddy); every push to `main` deploys.
  The Droplet also hosts TUTTER (tutor.mishabar.com, its own container; a block in `deploy/Caddyfile`).
- Stack: ASP.NET Core (.NET 11) + SignalR + EF Core SQLite on the server; Angular 22 client in `Client/`.
- Prod has no real users: test there freely, but only with your own test user `E2E_Claude` and its games.

## How Misha works (his standing rules)
- Reply in the language of his last message (Hebrew / Russian / English). Short: the answer first, details only when asked.
  When you use an abbreviation, spell it out.
- KISS. Do the narrow thing asked — but what is needed in full; never shrink a change just to keep it small.
- Post a plan and wait for "מאשר" before starting. Once a multi-stage plan is approved, do not stop between stages
  when all checks pass; go on.
- Never answer from assumptions: read the code / search before saying how something works, or say you don't know.
- Bugs are always fixed, without asking first.
- Before changing files, check the machine yourself (`hostname`), and that it is the one he is working on.
- Test in the UI (screenshots on a phone size and a desktop size) before saying something is done; API tests alone don't count.
  A case without data is simulated, not reported as "not seen".
- Tests are part of every change: update them with the feature; every fixed bug gets a test.
- Docs (`CLAUDE.md`, `Client/e2e/README.md`, comments) change in the same commit as the code and describe the current state
  only (no history). Remove stale things — names, comments, docs, test-only code ("no junk").
- Another team pushes to the same `main`: `git fetch` and merge `origin/main` before committing; stay on `main`.
- Push to prod yourself after each stage passes the local checks (build, e2e, UI), then verify prod and tell him the
  version prod shows. The commit hook bumps the version: the commit carries X, prod shows X+1.
- Keep each file's line endings: C# files and `CLAUDE.md` are CRLF; client TS/SCSS/CSS and e2e files are LF.
- Unused asset files are kept, never deleted.
- Secrets: never type, print or commit a password, token or key. The OpenRouter key lives only in the Windows user
  environment `OPENROUTER_API_KEY` (local) and `/opt/mgx/.env` on the Droplet. Purchases, deletions, DNS / account changes: ask first.
- Prod cleanup only with `node tools/dev/prodlist.mjs clean` (deletes only games E2E_Claude created). Reading any game is fine.
- `raw/avalon-big-box-rulebook.pdf` is his copyrighted rulebook: git-ignored; never commit or reproduce it.
- Stop only processes you started. No test-only server endpoints.

## Product decisions (his)
- The server decides everything, in both modes. 3D games: English only, VR-ready, no HTML panels. 2D games: English,
  Russian, Hebrew (RTL), chosen on the games list.
- Phone first: portrait, the whole screen used, no page scroll. A TV shows the table full screen, no scroll, no
  interaction; the host adds TVs like bots, also while a game plays.
- No room codes (log in, join a game), no text chat (voice exists). Only the host adds bots and starts the game.
- AI players can be driven by a language model through OpenRouter (cheap models).
- Each game is reworked for the phone on its own, with its own plan ("כל משחק דורש מחשבה משלו").

## State (2026-12-14)
- Prod shows 0.0.136 (commit `d2f936a`): Durak as a phone-first 2D game (2–10 players, two 36-card decks above 6,
  переводной / подкидной, toasts and flying cards); "Add a TV" during a game; flat pictures lifted apart in the stage view.
- Waiting on Misha: Tic-Tac-Toe X's were invisible on his Android phone in the stage view; the likely fix (`--lift`,
  `mg.stage.ts` + `game-stage.component.scss`) is shipped but he has not confirmed it on his phone.
- On prod there is an old Durak game of "миша" from the 3D version; it will not play under 2D. His — leave it.

## Next: Carcassonne → Splendor → Small World (his order)
For Splendor and Small World: read the current code, post a phone plan with the few real choices, wait for approval.

### NOW — Carcassonne as a 2D phone game (plan approved 2026-12-14; nothing written yet)
His answers: 2D — yes; players up to **6** "like the expansion" (base 72 tiles; a 6th seat in grey).
- Move CARCASSONNE from `GamesWithStage` to `Games2D` (`GameFlows/BaseGameFlow.cs`); `Css => "carcassonne/ui.css"`; 6 seats;
  3 languages; the 3D Render/Assets code goes.
- Screen: top — Back, tiles left, TV; a chip per player in their colour (points, followers left, whose turn).
  Middle — the map fills the space and fits itself; drag + pinch zoom; a "centre" button refits.
  Placing — tap a green spot: the tile appears there half-transparent; tap it to turn it through the rotations that fit
  there; ✓ lays it. Follower — the map zooms to the new tile, dots in my colour on its city / road / field / monastery;
  tap one, or Skip. Bottom — the next tile and the "what now" line with the buttons.
  "+8 city" floats over what scored, a line names who scored; the last tile is marked for everyone; the end shows a
  score breakdown per player (city / road / monastery / farm).
- Rules: real fields. Farmer: 3 per completed city bordering the field, majority wins, every farm scores its own cities.
  A smarter bot: try every placement (and follower) on a copy of the attributes, score what it gains minus what it
  gives others, plus a potential for an open feature, minus the cost of a follower.
- Hidden: the bag (`RedactAllKeys`); the screen is built from the redacted copy, so it must use a `left` count, not the bag.
- Tests: e2e for fields and farms (hand-built boards), city/road/monastery scoring, a full game against bots, the bag is
  hidden; UI on phone + desktop; replace the Carcassonne sections of `Client/e2e/e2e.mjs` (the stage-view ones,
  around "Carcassonne in the stage view"); a row in `Client/e2e/README.md`; CLAUDE.md (games lists, a Carcassonne
  paragraph, the pan feature).

Design worked out:
- Field model, per tile type and rotation (cache it): 12 border segments clockwise, side s → 3s (left half), 3s+1
  (middle), 3s+2 (right half); N.L is the west half of the north edge. Art segment a → board segment (a + 3·rot) % 12.
  F side: all three are field; R side: the two halves; C side: none.
  Connectors inside the tile join border middles: a road with 2 arms; a junction's 3–4 arms; a city of 2+ sides that is
  not `split`; a lone road arm joins that city's connector if there is one (otherwise — monastery road — it splits nothing).
  A lone cap and split caps split nothing. Two field segments are one field unless a single connector has points on both
  ways round the border between them.
  Across tiles: side s part k meets the neighbour's opposite side part 2−k. Field borders a city where a field segment
  p == 3c−1 or 3c+3 (mod 12) and side c is a city.
- Features per tile: kind C/R/F/M, members (sides or segments), a representative key (stored with the follower:
  meeples "x.y.kind.key.seat"), a spot in % of the tile: city cap 0.62 from the centre toward its side; a city of
  several sides at the mean of its side middles (the centre when that is ~the centre); straight road the centre, curve its
  corner pulled 0.75, single arm 0.6 toward its side; monastery the centre; field its segments' centroid pulled 0.75,
  moved to the free-est segment point when it lands on another spot.
- State: board "x,y=type,rot;…" (insertion order kept — tiles are drawn in that order so only the new one animates),
  bag (hidden), left, cur, currot, pick ("x,y"), phase place|meeple, lastX/lastY, meeples, pts:<seat>,
  sc:<seat> = "city,road,monastery,farm", meeplesLeft:<seat>, ev (counter) + evs ("seat,pts,kind,cx,cy;…" of the last
  turn; a/b parity class so CSS animations replay), over, winnerIds, aiMeeple. Actions: PickCell(x,y), RotateTile,
  PlaceTile, PlaceMeeple(kind,key), SkipMeeple. After placing with no possible follower, the turn ends by itself.
  The bot lays its tile on one tick and its follower on the next.
- Map nodes in separate layers (tiles / followers / spots+ghost+dots / floats) so the client keeps each element by its place.
- Client pan (generic, `Client/src/app/view/game-2d`): a node with class `ui-pan` is a viewport, its first child the
  content (sized by the server in tile units). Modes: fit (until the user drags, pinches or wheels), user, focus (a
  `.ui-focus` element appearing in the content zooms to it; when it goes, back to fit unless the user moved). Action
  `@fit` refits. A drag over 6 px swallows the click. Styles in `game-2d.component.scss`. View state only.
- Followers: a meeple silhouette drawn with an SVG mask in CSS, the seat colour as background (`meeple.pic.webp` is a 3D
  render, not usable as a mask). Colours: orange #ff9000, turquoise #2cccc0, purple #903078, pink #ff768a, lime #abcb5c, grey #9a9a9a.

## Tools — `tools/dev/` (run `npm install` there once)
- `run.ps1 [-Client] [-Start] [-E2e] [-All] [-Llm] [-NoBuild]`: builds, (re)starts the local server on
  http://127.0.0.1:5199 with a fresh database in `$env:MGX_WORK` (default `%TEMP%\mgx-work`), runs the suites.
  If `-E2e` hangs, start with `-Start` and run `cd Client; npm run e2e` yourself (last: 303 passed).
  Persistence: `cd Client; npm run e2e:persistence` (9 passed).
- UI drivers (puppeteer-core + the installed Chrome; env `MGX_BASE` = site, `MGX_SHOTS` = screenshots folder,
  `CHROME` = Chrome path; on prod set `MGX_BASE=https://mg.mishabar.com` and `STAGE_USER=E2E_Claude`, bots only):
  `dk.js [players] [throw|transfer] [phone|desk] [moves]` (Durak), `look.js <TYPE> [players] [desk,phone]`
  (any 3D stage game: what is drawn, off-screen, console), `ttt.js`, `carc.js` (the old 3D Carcassonne — replace with a
  2D driver), `catan.js`, `splendor.js`, `sw.js` (Small World), `dnd.js`, `tv.js`. Shared helpers in `ui-lib.js`.
- Prod: `node prodlist.mjs` lists the games, `node prodlist.mjs clean` deletes E2E_Claude's; `node peek.mjs <gameId>`
  reads one game (GET only); `powershell -File waitver.ps1 0.0.NNN` waits until prod's bundle carries that version.
- Asset pictures for 3D models: `node tools/model-pictures/make.mjs`.
