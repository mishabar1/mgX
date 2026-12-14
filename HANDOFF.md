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
- Chess (prod 0.0.145): a phone-first 2D game: the board from one's own side, a tap on a piece shows its legal moves, a
  tap on one of them moves (promotion: the player chooses); Undo (one's own last move; against the bot with its reply),
  Offer a draw (the bot accepts when it is not ahead), Resign; the ends: mate, stalemate, threefold repetition, fifty
  moves, a dead position, agreement, resignation. The board is an attribute now (no 3D items). `tools/dev/chess-rules`
  (17 passed). e2e 342 passed. UI checked: phone (English as White, Hebrew as Black), desktop, TV.
- Gomoku (prod 0.0.148): a phone-first 2D game (GomokuRules, freestyle): squared paper as a moving map (fits itself,
  drag / pinch, a fit button) that grows two rows past any mark and never shrinks; a tap on an empty point places; the
  last mark and the winning five are marked; Undo, Resign. `tools/dev/gomoku-rules` (14 passed). UI checked: phone
  (English as X, Russian), desktop (Hebrew as O), TV.
- Reversi (prod 0.0.147): a phone-first 2D game (ReversiRules): a dot on each square where a disc may go, one tap
  places; the disc placed last and the ones it turned are marked; the bars count the discs; a side with no move passes
  (and is told); the count decides when nobody can place; Undo (one's own last disc; against the bot with its reply),
  Resign. `tools/dev/reversi-rules` (10 passed). UI checked: phone (English as Black, Russian), desktop (Hebrew as
  White), TV.
- Checkers (prod 0.0.146): a phone-first 2D game, American rules (CheckersRules): the board from one's own side, a tap
  on a piece shows its steps; a capture is a must (the pieces that can take are ringed, the piece taken marked); a
  jump that goes on keeps the turn, step by step; crowning ends a move; Undo (a step; against the bot with its reply),
  Offer a draw (the bot accepts when it is not ahead), Resign; the ends: no pieces, no move, the same position three
  times, forty moves each without a capture or a man moving, agreement, resignation. `tools/dev/checkers-rules`
  (22 passed). UI checked: phone (English as Black, Russian as Red with a double jump), desktop (Hebrew), TV.
- Catan (prod 0.0.145): a phone-first 2D game, 3–4 players, the base rules in full (see the header of
  `CatanGameFlow.cs`): the setup there and back, production with the bank's limits, 7s (half given back by the player's
  choice), the robber and robbing, building by a mode on the bar (each cost written out by name, green where enough, red where short) and a
  green spot on the board; the trade sheet names each resource and shows how many the player has, Longest Road (cut, tied),
  Largest Army, development cards (not the turn bought, one a turn, a Knight before the roll), the bank at 4:1 / 3:1 /
  2:1 harbours, trades offered to the players (the bots answer at once), 10 points in one's own turn. Hidden: a player's
  cards and development cards, the deck. Undo within a turn (not past a roll, a card drawn, a trade with a player).
  `tools/dev/catan-rules` (64 passed). UI checked: phone (English and Russian, 3 players), desktop (Hebrew), TV.
- Small World (prod 0.0.142): a phone-first 2D game, 2–5 players, all 14 races and 20 powers with their full rules (see the
  header of `SmallWorldGameFlow.cs`). Ready troops at the start of a turn, abandoning a region, the die, decline
  (Ghouls whole, Spirit's second race, Stout after scoring), the defender places back their own retreating tokens after
  the attacker's turn (phase retreat; a bot does it itself), coins hidden (each sees only their own; all at the end), a
  tie to most tokens on the board. Screen: chips (race, power, races in decline, tokens, own coins), the map as a
  `ui-pan` - a wide map (2–3 players) is turned a quarter on a screen held upright - with stacks and markers, in the
  player's turn a badge on each region they may act on (the cost: a tap conquers; blue: a sheet - die, Dragon, convert,
  leave; ⤺ leave only; ± in redeployment), the combos sheet, Decline / Roll / Done conquering / End turn (+ decline for
  Stout), the Diplomat's forced sheet, Undo while the turn has steps (a pick and a die roll are not undoable). Toasts by
  name, "+N coins" to the player only. The bot plays every race and power. `tools/dev/sw-rules` checks the rules in
  set-up positions (90 passed). The 2D client: a move closes the open popups unless its button has `ui-stay` (Small
  World's +/−); `@undo`. e2e 329 passed; persistence 9. UI checked: phone (English 3 players, Hebrew 2 players), desktop
  (5 players), TV.
- On prod there is an old Durak game of "миша" from the 3D version; it will not play under 2D. His — leave it.

## NOW - every game to 2D for the phone
His decision (2026-12-14): the 3D is left aside for now; every game that is not 2D yet becomes a 2D phone game, "the most
comfortable in the world" - one after another, without waiting for his approval: after each game its tests, commit, push,
the prod check, then the next. Order: Catan (done), Chess (done), Checkers (done), Reversi (done), Gomoku (done), Tic-Tac-Toe, D&D. Then real people
play and give feedback; the 3D comes after that (one rules engine, more views).

## Tools — `tools/dev/` (run `npm install` there once)
- `run.ps1 [-Client] [-Start] [-E2e] [-All] [-Llm] [-NoBuild]`: builds, (re)starts the local server on
  http://127.0.0.1:5199 with a fresh database in `$env:MGX_WORK` (default `%TEMP%\mgx-work`), runs the suites.
  If `-E2e` hangs, start with `-Start` and run `cd Client; npm run e2e` yourself (last: 366 passed).
  Persistence: `cd Client; npm run e2e:persistence` (9 passed).
- UI drivers (puppeteer-core + the installed Chrome; env `MGX_BASE` = site, `MGX_SHOTS` = screenshots folder,
  `CHROME` = Chrome path; on prod set `MGX_BASE=https://mg.mishabar.com` and `STAGE_USER=E2E_Claude`, bots only):
  `dk.js [players] [throw|transfer] [phone|desk] [moves]` (Durak), `chess.js [white|black] [phone|desk] [moves] [lang]` (Chess 2D, played by tapping), `checkers.js [black|red] [phone|desk] [moves] [lang]` (Checkers 2D, played by tapping), `reversi.js [black|white] [phone|desk] [moves] [lang]` (Reversi 2D, played by tapping), `gomoku.js [X|O] [phone|desk] [moves] [lang]` (Gomoku 2D, played by tapping), `look.js <TYPE> [players] [desk,phone]`
  (any 3D stage game: what is drawn, off-screen, console), `carc.js [players] [phone|desk] [turns] [lang]` (Carcassonne
  2D, played by tapping), `ttt.js`, `catan.js [players] [phone|desk] [turns] [lang]` (Catan 2D, played by tapping), `splendor.js [players] [phone|desk] [turns] [lang]` (Splendor 2D, played by
  tapping), `sw.js [players] [phone|desk] [turns] [lang]` (Small World 2D, played by tapping), `dnd.js`, `tv.js` (a TV follows a
  3D table - D&D -, then a 2D one: TV_2D, default CARCASSONNE, e.g. SPLENDOR, SMALL_WORLD, CATAN). Shared helpers in `ui-lib.js`.
- `carc-fields/`: Carcassonne's feature model checked on the built server (`dotnet run` in that folder).
- `spl-rules/`: Splendor's rules checked in set-up positions on the built server (`dotnet run` in that folder).
- `sw-rules/`: Small World's rules, the same way.
- `catan-rules/`: Catan's rules, the same way.
- `chess-rules/`: Chess's rules, the same way.
- `checkers-rules/`: Checkers' rules, the same way.
- `reversi-rules/`: Reversi's rules, the same way.
- `gomoku-rules/`: Gomoku's rules, the same way.
- `probe.js <gameId> <user> "<js>"`: open a game's 2D screen as that user and print what a bit of JavaScript returns (to look into a layout).
- Prod: `node prodlist.mjs` lists the games, `node prodlist.mjs clean` deletes E2E_Claude's; `node peek.mjs <gameId>`
  reads one game (GET only); `powershell -File waitver.ps1 0.0.NNN` waits until prod's bundle carries that version.
- Asset pictures for 3D models: `node tools/model-pictures/make.mjs`.
