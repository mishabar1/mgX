# mgX — where the work stands, and how to work here

This file is the hand-over between work sessions (any account, any machine). Read it first, then
`CLAUDE.md` (the architecture rules). Keep it current: update it in the same commit as the work it describes.

## The project
- Repo: `mishabar1/mgX` (PUBLIC), branch `main`. Usual local path: `C:\projects\my\mgX`.
- Live: https://mg.mishabar.com — a DigitalOcean Droplet (46.101.194.38, Docker + Caddy); every push to `main` deploys.
  The Droplet also hosts TUTTER (tutter.mishabar.com, its own container; a block in `deploy/Caddyfile`).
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
- Durak (prod 0.0.136): a phone-first 2D game (2–10 players, two 36-card decks above 6, переводной / подкидной,
  toasts and flying cards); "Add a TV" during a game; flat pictures lifted apart in the stage view.
- Carcassonne (prod 0.0.138): a phone-first 2D game, 2–6 players (base tiles, a sixth seat in grey). The map is a
  `ui-pan` (the generic moving map of the 2D client: fit, drag, pinch, wheel, `@fit`, `ui-focus`); a tap on a green
  square tries the tile there (ghost), a tap on it turns it through the ways that fit, "Lay the tile"; the follower
  spots on the tile just laid (the map zooms onto it); "+N city" over what scored and a line naming who; the last tile
  marked; the end table by city / road / monastery / farm. Real field rules (12 border segments a tile, connectors;
  see the header of `CarcassonneGameFlow.cs`), checked tile by tile by `tools/dev/carc-fields` (`dotnet run` there,
  after building the server: 33 passed). The bot tries every square, turn and follower on the real attributes and
  restores them. e2e 315 passed; persistence 9 passed; UI checked on a phone (English, Hebrew; 2, 3 and 6 players
  to the end), a desktop (a whole game, drag + wheel + refit) and a TV.
- Splendor (prod 0.0.140): a phone-first 2D game, 2–4 players, the base rules in full: three different gems (fewer only
  when the bank has fewer colours), two of one from four, reserving from a row or face down from a pile (with a gold),
  buying (gold for any colour), over ten gems the player gives back what they choose, of two nobles the player chooses,
  passing only when nothing can be done, the last round at 15, the tie to fewer cards. The others' chips open a sheet; a
  card opens big with what it costs this player; the bank picks; a line says what the last move did; the card that came
  into a row is marked. Wide screens: the rows left, the rest in a column right. Hidden: the piles' order (from everyone)
  and a face-down reserve (from the others: "x<tier>"). A watcher/TV gets pictures, not buttons. The bot aims at a card.
  `tools/dev/spl-rules` checks the rules in set-up positions (25 passed). UI checked: phone (English, Hebrew; 2, 3, 4
  players), desktop (a whole game), TV.
- Waiting on Misha: Tic-Tac-Toe X's were invisible on his Android phone in the stage view; the likely fix (`--lift`)
  is shipped but he has not confirmed it on his phone.
- On prod there is an old Durak game of "миша" from the 3D version; it will not play under 2D. His — leave it.

## NOW — Small World as a 2D phone game (plan APPROVED 2026-12-14; not built yet)
His answers to all four questions: yes. 2D; all 14 races and 20 powers of the base game with their full rules; victory
coins hidden (each player sees only their own; all revealed at the end); the defender redeploys their own tokens at the
end of the attacker's turn (a bot does it by itself).
Current code: `GameFlows/SmallWorldGameFlow.cs` (3D, ~1060 lines): regions from `GameContent/games/smallworld/regions_N.json`
(id, terrain, water, cx/cy in % of `map_N.webp`, symbols MINE/MAGIC/CAVERN/TRIBE…, adj, isBorder); state keys listed in its
"state helpers" block (order, map, round, phase pick|conquer|redeploy|over, cq/cqc combos and their coins, race:/power:,
drace:/dpower:, coins:, hand:, own:/tok:, dwn:/dtk:, lt:, conq:/conqOcc:, died:, firstConq). Pictures: races/<key>.webp
and <key>_declined.webp, powers/<key>.webp (Russian edition art).
Bugs to fix: no "ready troops" (from the 2nd turn the hand is empty); no abandoning a region; the bot ignores both.
Plan:
- 2D like Carcassonne: top (back, "Round 3/9", TV), a chip per player (colour, active race + power, declined race,
  tokens; coins only one's own), the map as a `ui-pan` with a stack on each region (race picture + count; declined grey;
  lost tribe; lairs, fortresses, encampments, holes, heroes, dragon), in my turn each conquerable region shows its cost;
  tap = conquer; in redeploy a tap on my region opens − / +; bottom: my combo (race + power pictures, tokens in hand),
  "what now", buttons: choose a combo (a sheet: the 6 combos with tokens, coins on them, price), Decline, Done
  conquering, End turn, Undo the last step of my turn. Toasts: who conquered what and who lost a token, the die
  rolling, "+N coins" (to the player only). The end: everyone's coins revealed, a table.
- Rules to add/fix: ready troops at turn start (all but one per region to hand), abandon a region, defender's retreat
  by the defender at the end of the attacker's turn, hidden coins (RedactFor), tie → most tokens on the board.
- Banner / badge numbers (read off the pictures): races Amazons 6 (+4 for conquest only), Dwarves 3, Elves 6, Ghouls 5,
  Giants 6, Halflings 6, Humans 5, Orcs 5, Ratmen 8, Skeletons 6, Sorcerers 5, Tritons 6, Trolls 5, Wizards 5; powers
  Alchemist 4, Berserk 4, Bivouacking 5, Commando 4, Diplomat 5, Dragon Master 5, Flying 5, Forest 4, Fortified 3,
  Heroic 5, Hill 4, Merchant 2, Mounted 5, Pillaging 5, Seafaring 5, Spirit 5, Stout 4, Swamp 4, Underworld 5, Wealthy 4.
- New races: Amazons (+4 tokens at the start of each turn for conquest, removed at redeployment); Ghouls (stay whole in
  decline and conquer first in their player's turn); Halflings (first conquest anywhere; a Hole-in-the-Ground on each of
  their first 2 conquests: immune; gone on decline); Sorcerers (once per opponent per turn: replace a lone active enemy
  token in an adjacent region by one of yours; encampments protect it).
- New powers: Berserk (the die before each conquest); Bivouacking (5 encampments placed at redeployment, +1 defence each,
  gone on decline); Diplomat (at turn end name a player you did not attack: they cannot attack your active race until
  your next turn); Dragon Master (once a turn conquer with 1 token whatever defends; the dragon's region is immune;
  gone on decline); Fortified (once a turn a fortress in a region, max 6, +1 defence, +1 coin while active); Heroic (2
  heroes at turn end in 2 regions: immune; gone on decline); Seafaring (seas and the lake can be conquered, as empty
  regions; kept in decline); Spirit (its declined race is a second declined race, not removed by a later decline);
  Stout (may decline at the end of a turn with conquests, after scoring); Wealthy (+7 coins once, end of the first turn).
- Tests: `tools/dev/sw-rules` (like spl-rules) for every race and power, costs, scoring, decline, ready troops,
  retreat, the end; e2e for hidden coins and a whole game against bots; UI on phone, desktop, TV, Hebrew; a 2D driver
  in place of `tools/dev/sw.js`; docs; push; prod check.

## Tools — `tools/dev/` (run `npm install` there once)
- `run.ps1 [-Client] [-Start] [-E2e] [-All] [-Llm] [-NoBuild]`: builds, (re)starts the local server on
  http://127.0.0.1:5199 with a fresh database in `$env:MGX_WORK` (default `%TEMP%\mgx-work`), runs the suites.
  If `-E2e` hangs, start with `-Start` and run `cd Client; npm run e2e` yourself (last: 303 passed).
  Persistence: `cd Client; npm run e2e:persistence` (9 passed).
- UI drivers (puppeteer-core + the installed Chrome; env `MGX_BASE` = site, `MGX_SHOTS` = screenshots folder,
  `CHROME` = Chrome path; on prod set `MGX_BASE=https://mg.mishabar.com` and `STAGE_USER=E2E_Claude`, bots only):
  `dk.js [players] [throw|transfer] [phone|desk] [moves]` (Durak), `look.js <TYPE> [players] [desk,phone]`
  (any 3D stage game: what is drawn, off-screen, console), `carc.js [players] [phone|desk] [turns] [lang]` (Carcassonne
  2D, played by tapping), `ttt.js`, `catan.js`, `splendor.js [players] [phone|desk] [turns] [lang]` (Splendor 2D, played by
  tapping), `sw.js` (Small World), `dnd.js`, `tv.js` (a TV follows a
  3D table, then a 2D one: TV_2D, default CARCASSONNE, e.g. SPLENDOR). Shared helpers in `ui-lib.js`.
- `carc-fields/`: Carcassonne's feature model checked on the built server (`dotnet run` in that folder).
- `spl-rules/`: Splendor's rules checked in set-up positions on the built server (`dotnet run` in that folder).
- Prod: `node prodlist.mjs` lists the games, `node prodlist.mjs clean` deletes E2E_Claude's; `node peek.mjs <gameId>`
  reads one game (GET only); `powershell -File waitver.ps1 0.0.NNN` waits until prod's bundle carries that version.
- Asset pictures for 3D models: `node tools/model-pictures/make.mjs`.
