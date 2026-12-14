# MultiGameX (MGx) — architecture rules

**Start with HANDOFF.md**: where the work stands, Misha's working rules, and the dev tools in 	ools/dev/.

## THE CORE RULE: the client is DUMB. All logic lives on the server. ONE source of truth.

The Angular client is a pure renderer. It contains **no game logic of any kind** — not the
rules, not the buttons, not the texts, not the positions, not the settings, not even the list of
games. Everything is decided by the server and sent as data; the client only shows what it's told
and relays user actions back. If we swapped the client for another framework tomorrow, only the
generic renderer would be rewritten — no game would change.

**When adding or changing a game, edit the SERVER only. Never add game-specific code to the client.**

### What this means concretely
- **Game rules / state / AI** → in the game's `GameFlow` (C#), server-authoritative. State lives in
  `GameData.Attributes` + the item tree; actions are `[GameAction]` methods dispatched over SignalR.
- **The 3D scene** → the server builds `GameData.Table` / `player.Hand` / `player.Table` as `ItemData`
  (asset + position/scale/rotation/attributes). The client renders whatever items it's given.
- **The panel / control UI of a 3D game** → the server builds `PlayerData.Screen` (a `UiNode` tree:
  title/text/image/model/button/select/input/check/checks/banner/log/animpick/row/col). The client
  has ONE generic renderer (`MgPanel3d.build()` in `bl/mg.panel3d.ts`) that draws it and dispatches
  button actions via `executeActionArgs`. The panel is real geometry in the scene, not HTML — a DOM
  overlay is invisible to a headset, so this is what makes every game's UI work in VR unchanged.
  Where each panel sits is the CLIENT's business; the server only names an edge, per panel, with
  `UiNode.Panel(dock, …)` where dock = `right` (default) | `left` | `top` | `bottom`. On an upright
  screen (a phone in portrait) the client turns them into full-width sheets: `top` under the top
  edge, the others above the bottom edge. The optional
  `panelMode` attribute (`full` | `side`) is only a hint to trim the app's own bottom chrome for a
  content-heavy panel — it no longer changes the panel's layout.
  Rebuilt every action via the `BaseGameFlow.RefreshScreens()` hook (override it per game).
- **The new-game shelf** → from the server catalog `BaseGameFlow.GameCatalog()` via
  `GET /api/Game/GameTypes`: type, label, cover, mode, one line `about` in en/ru/he, and `players`
  ("2", "5–10"), read from the game itself (its `MinPlayers` and the seats it creates).
- **Seat zone placement** → where each seat's `player.Hand` / `player.Table` anchors sit is server-set,
  never hard-coded in the client: attributes `handAnchor`/`tableAnchor` ("x,y,z") and `handRot`/`tableRot`
  ("xDeg,yDeg,zDeg"). `BaseGameFlow.RunStartFlow` supplies standard defaults; a game overrides them
  (game-level in `GameData.Attributes`, or per-seat in `PlayerData.Attributes` — per-seat wins). An absent
  attribute is identity on the client (it decides nothing). A game may set them so each
  player's own pieces rest ON the felt, in front of them, facing centre.
- **Labels / any derived UI text** → server sets an attribute (e.g. `now`, `result`, `score`); the client displays it. `score` is a
  3D game's running score at the top of the table, when it keeps one.
- **"What now"** → one line for each player: what they can do this moment. 3D games: `BaseGameFlow.Now(seat)`
  (by default from the `turn` attribute and the game's `MoveHelp`), written by `RefreshNow()` before every
  update as `now:<seat>` (and `now` for watchers); the stage view and the 3D view show it at the bottom. 2D games
  put it in the screen (`TableUi.NowLine(now, next)`: what to do now, and what moves the game on).
- **Per-game setup options** → generic attributes the server sets, e.g. `noAvatars=1` (no seated
  figures), `usesCardBack=1` (offer card-back chooser). No game type is ever hard-coded in the client.

### Two modes: 3D and 2D
A game is one or the other (`BaseGameFlow.ModeOf`; sent as `GameData.Mode` and in the catalog).
The server decides everything in both.
- **3D** — a scene. Everything in it is 3D, the panels included, because the game also opens in
  VR. English only. Views: `game-setup` (its waiting room: seats and settings, an HTML page in the user's
  language) and `game-play`.
- **2D** — plain HTML, no scene. Each viewer gets ONE screen, `GameData.Screen`: a `UiNode` tree
  the game builds in `Screen2D(userId, lang)` for that viewer, in that viewer's language — the
  waiting room, the game and the end alike. The client has one generic renderer (`view/game-2d`):
  one node becomes one element with the classes `t-<type>`, `s-<style keyword>` and the node's
  own `Class`. The look is the game's own stylesheet (`BaseGameFlow.Css`, a file under
  `GameContent/games/<game>/`); a game without one gets the plain look. `Vars` become CSS custom
  properties; a node with `Toggle` opens and closes the node with that `Id` (view state only; closing
  `x` also closes `x.<anything>`; ids `<group>/<x>` open one of the group at a time - a chess or checkers piece's moves; a move - a
  game action - closes every open one, unless its button has the class `ui-stay`, a + to tap again).
  A button sends its `[GameAction]` like a panel button does; an action that starts with `@` is
  the platform's: `@join` / `@ai` / `@leave` (`Args["seat"]`), `@start`, `@restart`, `@voice`
  (`Args["on"]`), `@back`, `@invite` (the invite sheet), `@tv` (the table on a TV), `@fit` (a moving map, below),
  `@undo` (the last move taken back; the game shows the button when it may be), and `@option` (`Args["name"]`, `Args["value"]`): one of the game's own options, set
  in its waiting room - the flow's `SetOption` decides, and keeps it in an attribute that begins `opt:`
  (those survive the setup). A `voice` node is where the platform's voice-chat controls sit on the screen.
  Every viewer of a 2D game gets a payload of their own (`DataRepository.ViewFor`).
- **The stage view of a 3D game.** A 3D game's scene can be drawn a second way, from the same data: as
  HTML elements in 3D space (`view/game-stage`, `bl/mg.stage.ts`), for a phone or a computer screen. The
  server names the games it can draw (`BaseGameFlow.GamesWithStage`, sent as `GameData.Stage`); such a game
  opens there, and the three.js view stays one button away, for VR (`game-play/:id?view=3d`). The stage
  knows no game either: an item is drawn by its asset's type (TOKEN, CYLINDER, TEXT3D, ARROW, OBJECT, DIE, SOUND)
  and its attributes (`tint`, `selected`, `check`, `moveMarker`, `captureTarget`, `playable`, `owner`; an item
  with `vrText`, the words a game writes on the table for VR (whose turn, scores, hints), is not drawn: the
  page has its own lines for them, "what now" and the score; an item with `decor` (a felt or mat bigger than the
  play) is drawn but not framed: the camera fits what is played on). A 3D
  model is shown as a cardboard cut-out of its picture, which turns to face the camera; a flat model (a
  marker) lies on the table. A holder on the viewer's camera or hand (anchor "camera"/"hand", a hand of
  cards) is drawn for its owner only, as a row across the bottom of the screen (the scene then keeps above it);
  a tap on a card plays it. A clickable item with a `label` attribute is also shown as a
  button at the bottom of the screen.
  A game goes into `GamesWithStage` once the stage draws every kind of item it uses
  and its models have pictures (see Asset formats).
  Round the scene, on the UI kit: the way back, two camera spots (Seat: where the server put this seat's
  camera; Above: straight down on the table, the seat's side at the bottom), undo, the score (if the game
  keeps one), "what now", and a settings sheet (confirm moves, turn alerts, the host's "Add a TV", the 3D view).
  A picture lying flat (a board, a square, a piece drawn from above) is lifted a hair by its place among its
  siblings, so no two are in one plane (a phone's browser drew those in any order). Its games: Tic-Tac-Toe, D&D.
  The camera comes closer than the server's while what is drawn on the table (decor aside) takes only a part of the
  scene's view, and looks at its middle: measured on the screen. It follows the table (a panel comes or goes, the
  things spread much wider or deeper) until the person moves it. A tap sends the point of the table under it
  (a free move, D&D, drops the piece there).
  A seat's panel (`PlayerData.Screen`, the UiNode tree the 3D view draws in its scene) is HTML here
  (`comps/stage-panel`): docked by the edge the server named on a wide screen ("left" / "right" columns, "top" /
  "bottom" bars between them), all of them one sheet across the bottom on a narrow one; the scene keeps clear of it. The "what now" line is green while the server's `act:<seat>` says
  this seat has to act.
  Each seat's own table and hand (`PlayerData.Table` / `Hand`) stand where the 3D view puts them (the seat's
  avatar turned to the middle, then "tableAnchor" / "handAnchor"); a standing TEXT3D faces the camera. Its "Confirm moves" (on by default on a touch screen, kept per device): a tap
  on a move target only marks it, and a second tap or the Confirm button makes the move.
- **Learn by playing.** The new-game sheet's "Practice with bots" opens a table of your own, fills the seats a
  game needs with bots and starts it at once (`games-list.practice`); the "what now" line guides every step.
- **TV mode.** One big screen shows the table to the room; the players hold their phones; nobody touches the TV.
  From the login page ("Use this screen as a TV") a screen signs in as a TV of its own ("TV 123"), which holds no
  seat: it is shown what any watcher may see. It waits on its own screen (`view/tv`) until a host, in a table's
  waiting room or while it plays (the stage's settings; a 2D game's TV button on the top line, `TableUi.Tv`), adds it
  like a bot ("Add a TV", `comps/tv-sheet`; several TVs may show one table); then it goes to
  the table and follows it (the waiting room, the game, the next game) until the host takes it off. The server keeps
  the TVs that are on and the table each shows (`NotificationHub.BeTv`, `GameController.Tvs / ShowOnTv`; the TV
  is told by "TvShow"). On a TV (until it signs out; `bl/tv.service.ts`) the page has the class `tv`: no buttons,
  no scrolling, the screens drawn larger and to the edges; the end of a 3D game is a line at the top (`.mg-result`)
  instead of a box over the table.
- **Turn alerts.** Before every update the server marks each person who has to act now: `act:<seat>` = "1",
  by the same rule that makes a bot move (`IsAITurn`); a viewer is sent only their own (`RedactView`). When it
  becomes true and the user is elsewhere (another tab or app), the page chimes, blinks "Your turn" in the tab's
  title and shows a system notification if allowed (`bl/turn-alert.service.ts`); a phone vibrates. The bell on the
  games list (and the stage view's settings) turns it off and on, per device.
- **The whole width of any screen.** A 2D game's screen and the waiting rooms are three columns
  (`TableUi.Columns`): above them the top line; then what leads up to the middle (the track, a title), the middle (the
  table, a result, the vote, the seats) and what the player does or waits on. From 1100px wide they stand side by side;
  from 900px (or a phone turned sideways) the lead-up stands above the middle and the player's part beside them; a screen
  wider than a phone is used to its edges; narrower, they are one column in the same order (`.ui-cols` in the kit).
  The games list fills the width with as many columns as fit.
- **Bots look like their names.** A bot is "<Colour> <Animal>" (`RandomNamesUtil`), and its seat keeps
  `look` = "<animal>|<hex of that colour>": every screen draws its avatar as that animal (`GameContent/heads/animals/<animal>.face.webp`,
  made with `tools/model-pictures/make.mjs --face`) filled with that colour (`.ui-av.animal` in the kit).
- **The record.** The Resistance and Avalon keep every team proposed and every vote (`hist`); a button on the top
  line, and the end screen, open all of it (`VoteLog`: a row for each player, a column for each team). One Night
  Werewolf's end tells the night step by step (`NightLog`).
- **A screen with nothing to do on it** (a result: the opened vote, a mission's outcome) is a phase of its
  own that ends when every player has confirmed it (`Show(phase)`, the `Seen` action, `seen:<seat>` in
  `ResistanceGameFlow`); bots confirm by themselves. Nothing in a game moves on a timer: a player who looked
  away has missed nothing.

### Before the game: login, games list, waiting rooms
One look for everything that is not a 3D scene: the platform's UI kit, `GameContent/games/common/ui.css`
(classes `ui-*`, the root `ui`). The 2D games' screens use it (a game's stylesheet imports it and adds only its
colours and its own parts), and so do the client's own screens: `index.html` loads the same file. A dark table
and one clear button for the next step.
- **Login** (`view/home-view`): a name and the language. A page opened by somebody not signed in (an
  invitation link) comes here as `?next=<page>` (`AuthGuard`) and goes on to it after the login.
- **Games list** (`view/games-list`): every game on the server in groups: mine (I sit there or made it),
  the open tables of others, what others are playing now, finished (folded, with "Delete finished"). A card says where the game
  stands in words, shows who sits there (`GameSummary`: seats with a bot's name, `MinPlayers`) and offers
  one thing to do. Below, the new-game shelf; a cover opens a sheet that says what the game is, and its
  button makes the table. One waiting table of a kind per person: if mine of that kind has not started yet,
  the server hands it back instead of a new one (`GameBL.CreateGame`); a game that runs or has finished
  does not count.
- **Waiting rooms**: a 2D game's is in its screen (`TableUi.WaitingRoom`); a 3D game's is `view/game-setup`.
  Both offer "Invite friends": `comps/invite-sheet`, the page's link and its QR code, Copy and Send.

### Languages
English, Russian and Hebrew; Hebrew turns the page right-to-left. The language belongs to the
user (`UserData.Lang`, `POST /api/User/SetLang`) and is chosen on the login page or the games list.
- 2D games: the server writes every text for the viewer. In a flow: `T(lang, en, ru, he)`.
- The client's own screens (login, games list, voice controls): `bl/i18n.service.ts`.
- 3D games are English, left to right, whatever the user's language; their waiting room (an HTML page) is in it.

### AI players and the language model
An AI seat is driven by an `AIAgent` timer that calls the flow: `IsAITurn`, then `RunAITurn`. A flow
whose AI should think first overrides `PrepareAI` (read what the seat knows, under the game's lock,
and return the thinking as a function) and `PlayAI(player, rnd, thought)` (apply the result, if the
game is still where it was). The thinking runs outside the lock, so the table stays live.
A game deleted (or a seat changed) while its bot is thinking stops the agent for good: `AIAgent.Stop`
marks it stopped, and the bot does not start its timer again when it wakes up.
`Services/Llm.cs` is the language model, through OpenRouter: `Llm.Ask(task, system, user, schema)`
returns JSON that keeps to the schema, or null (off, late, refused) - the flow always has rules of
its own to fall back on. The key is the environment variable `OPENROUTER_API_KEY` (never in the
repository; on the Droplet in `/opt/mgx/.env`); without it the model is off. The model is the
setting `Llm:Model`. Every call is logged with its time, tokens and cost. The Resistance is the
reference: a bot is told its own role and the public record, and answers with its team, vote or card.
In Avalon a bot is told exactly what its character knows (`RoleBrief`), and the Assassin and the holder
of the Lady of the Lake ask the model whom to choose. In One Night Werewolf a bot is asked what its card
does at night (when the card has a choice) and whom it votes for; it is told the cards of the game, its own
card and what that card showed it, and hears nothing of the day's talk.

### Adding a new game = server only
1. `GameData.cs`: add a `GameTypeEnum` const.
2. `BaseGameFlow.cs`: add a `GameCatalog()` line (button appears) + a `CreateGame()` / `PrettyName()` case;
   a 2D game also goes into `Games2D`.
3. `DataRepository.cs`: add an `AttachGameFlow()` case (so saved games reload).
4. New `GameFlows/<Name>GameFlow.cs : BaseGameFlow`. 3D: build the scene + `RefreshScreens()` panel +
   any generic flags (`noAvatars` / `usesCardBack` / `panelMode`). 2D: `Screen2D()` and,
   for a look of its own, `Css` (`ResistanceGameFlow.cs` is the reference).
   The screens of the 2D table games are built on `GameFlows/TableUi.cs` (the node builders, a player's
   tile, the ring of players, the waiting room, the locked side of a secret, the sheets over the screen, the
   way back to the games list in the top line of every screen)
   and share the stylesheet `resistance/ui.css`, which a game's own stylesheet imports and recolours:
   The Resistance, Avalon, One Night Werewolf.
   Durak is a 2D game made for a phone held upright (`durak/ui.css`, on `common/ui.css`): the others across the
   top (cards held, attacker / defender, a bubble for Take / Pass), the table, the viewer's own cards at the bottom
   (the ones they may play stand up; a card that may both beat and pass the attack on asks which). The last thing
   that happened (`ev`: take, бито, transfer) is a toast over the table and the cards flying off it. The header of
   `DurakGameFlow.cs` lists its rules and state: 2–10 players, one deck of 36 up to six and two above,
   throw-in or transfer (`opt:mode`, the waiting room).
   Carcassonne is a 2D game for a phone held upright too (`carcassonne/ui.css`): the players' chips across the top,
   the map in the middle - a `ui-pan` (below) the size of the laid tiles, which fits itself and moves under the
   viewer's fingers - and the tile to lay with "what now" at the bottom. A tap on a green square tries the tile
   there (`pick`), a tap on it turns it through the ways that fit there, "Lay the tile" lays it; then the tile's
   follower spots (`ui-focus`: the map zooms onto it). What a turn scored (`ev` / `evs`) rises over the map. The
   header of `CarcassonneGameFlow.cs` lists its state and how the features (cities, roads, fields) are derived;
   `tools/dev/carc-fields` checks that model tile by tile.
   Splendor is 2D and phone-first too (`splendor/ui.css`; on a wide screen the rows on the left, the rest in a column
   on the right): the others as chips (a tap opens all they have), the nobles, three rows of cards with their piles
   (a tap opens a card big: what it costs this player, Buy, Reserve; a tap on a pile reserves its top card face down),
   the bank (a tap picks a gem; "Take"), the viewer's own gems, cards and reserved cards. Over ten gems the player gives
   back gems of their choice, and of two nobles chooses one: both are sheets the player must answer (`phase`). The
   piles' order is hidden from everyone; a card reserved face down is hidden from the others (`RedactFor`: to them it is
   "x<tier>"). A watcher (a TV) gets pictures, not buttons. `tools/dev/spl-rules` checks the rules in set-up positions.
   Small World is 2D and phone-first (`smallworld/ui.css`): the players' chips across the top (race, power, races in
   decline, tokens on the board; coins only one's own - `RedactFor` hides the others' until the end), the map in the
   middle - a `ui-pan`; a wide map (2-3 players) stands turned a quarter on a screen held upright - with each region's
   stacks, Lost Tribes and markers, and in the player's turn a badge on each region they may act on: the cost to tap
   and conquer, or a sheet when there is more than one thing to do (the die, the Dragon, a convert, leave it; +/- in
   redeployment). At the bottom the player's combo, "what now", the combos sheet and the phase's buttons, Undo while the
   turn has steps to take back (a pick and a die roll are not). All 14 races and 20 powers; the defender places back
   their retreating tokens after the attacker's turn (`phase` retreat). The header of `SmallWorldGameFlow.cs` lists
   its rules and state; `tools/dev/sw-rules` checks them in set-up positions.
   Catan is 2D and phone-first (`catan/ui.css`): the players' chips (points - another's hidden Victory Point cards not
   counted -, cards, development cards, Knights, Longest Road, Largest Army), the board - a `ui-pan` of the tile art,
   with the numbers, harbours, robber, roads and buildings - and green spots where the player may tap: the setup's
   corners and sides (the board zooms onto the settlement for its road), the robber's hexes, and in a turn the spots of
   the building chosen on the bar below (Road, Settlement, City; Development card buys - each with its cost written out,
   "1 Lumber" a line, green where the player has enough and red where short). At the bottom the player's cards,
   "what now", Roll / Trade / End turn, Undo while the turn has steps (a roll, a card drawn, a trade with a player are
   not undone). Sheets: the development cards, the trade (each resource named, with how many the player has; what is
   given and wanted: the bank at its rates, or an offer
   the others answer yes or no); and the ones a moment forces (giving back on a 7, whom to rob, Year of Plenty, Monopoly,
   an offer). A player's cards and development cards are theirs alone (`RedactFor`), the deck's order nobody's. The
   header of `CatanGameFlow.cs` lists its rules and state; `tools/dev/catan-rules` checks them in set-up positions.
   Chess is 2D (`chess/ui.css`): the opponent's bar, the board from the player's own side, the player's bar (what each
   has taken), "what now" (the last move as on a score sheet), Undo / Offer a draw / Resign. A tap on one's own piece opens
   its legal moves (`pick/<c,r>`, one piece at a time, no server round trip); a pawn reaching the last rank asks what it
   becomes. The board is an attribute (64 characters) and the rules are `ChessRules`; the header of `ChessGameFlow.cs`
   lists the state and the ends (mate, resignation, stalemate, repetition, fifty moves, a dead position, an agreed draw);
   `tools/dev/chess-rules` checks them in set-up positions.
   Checkers is 2D (`checkers/ui.css`) on the same pattern: the bars (pieces left, kings), the board from the player's
   own side (a dark square in each one's left corner), "what now", Undo / Offer a draw / Resign. A tap on one's own
   piece opens its steps (`pick/<c,r>`; a ring on a piece it would take; when a capture is a must only those pieces
   can be tapped, ringed). A move is played a step at a time: a jump that can go on keeps the turn (`jump`), and the
   jumping piece's next jumps are open without a tap. The rules are `CheckersRules` (American); the header of
   `CheckersGameFlow.cs` lists the state and the ends; `tools/dev/checkers-rules` checks them in set-up positions.
   Reversi is 2D (`reversi/ui.css`) on the same pattern: the bars (the disc counts), the board with a dot on each square
   the player may place (one tap places), the disc placed last and the ones it turned marked, "what now" (a pass is
   told), Undo / Resign. The rules are `ReversiRules`; the header of `ReversiGameFlow.cs` lists the state;
   `tools/dev/reversi-rules` checks them in set-up positions.
   Gomoku is 2D (`gomoku/ui.css`): the bars, squared paper as a `ui-pan` (it fits itself; drag and pinch move it) - the
   box round the marks with two free rows on every side, 7 x 7 to start, that only grows - where a tap on an empty
   point places, the last mark and a winning line marked, "what now", Undo / Resign. The rules are `GomokuRules`
   (freestyle: five or more); the header of `GomokuGameFlow.cs` lists the state; `tools/dev/gomoku-rules` checks them.

A game on another game's rules: Avalon (`AvalonGameFlow : ResistanceGameFlow`) is The Resistance's teams,
votes and quests, plus characters who know things (`char:<seat>`), the host's choice of them (`opt:`, one
by one or as a ready set from `Presets`), the
Assassin's last word, the Lady of the Lake, and characters that bend the rules (who must fail, who lies when
checked, who changes sides) and modules that change the quest itself (more kinds of quest card, Excalibur,
the Trapper, the Watch token, the Plot cards). The flow overrides the rule hooks: `AfterRolesDealt`, `QuestBegins`
(what happens before a quest's team is built), `MayVote` (who votes when), `Cards` (what a seat may
play), `TeamNeed` / `TeamReady` (the team's size, and what the leader settles before the vote), `CardsAreIn`
(steps between the last card and the result), `PlayedCards` / `Outcome` (which cards count and what they add up
to), `EndWith`, `AfterMissionResult`, `RoleBrief`, `SeatSecretKeys`; the header of `AvalonGameFlow.cs` lists its state; its screen (`AvalonUi : Ui`) overrides the
story words (`Tx`), what the player is told in secret (`RoleFacts`), the waiting room's options and the
screens of its own phases (`PhaseScreen`); its stylesheet imports The Resistance's.

No client file is touched. See `GameFlows/DemoGameFlow.cs` for a heavily-commented reference of
every capability (adding items to board/hand/table/panel + interactions).

### Generic client capabilities (rendering only — NOT game logic)
These are things the client knows how to *draw*, driven entirely by server data: render 3D models,
thumbnail a model into a picture (`model` node / model-icon buttons), enumerate a loaded model's
animation clips (`animpick` node), render text/images/buttons/inputs. The server decides *what* and
*when*; the client only knows *how to draw*.

- **A map that moves (2D)** - a node with the class `ui-pan` is a window onto its first child, a map the server
  sized: the viewer drags, pinches and wheel-zooms it (view state only, the server is not told). Until moved it
  is fitted to the window after every update; the action `@fit` fits it again; an element with the class
  `ui-focus` that appears in it is zoomed onto. `view/game-2d/game-2d.component.ts`.

- **Server-driven camera (mid-game)** → the server owns the camera. The client applies the seat's
  `Camera` (or `Observer`) position at load, and re-applies it (smooth glide) whenever the
  SERVER-SENT value *changes* between updates; while it's unchanged the user's manual orbit is never
  touched. A game with a growing scene recomputes each seat's camera in its
  `Render()`/`RefreshScreens()` so the view pulls back as the board grows. Games with growing boards
  should also RE-CENTRE the scene on the origin each render (draw everything relative to the board's
  bounding-box centre) — the camera orbits (0,0,0), so the map stays framed no matter where it grows.

### Game assets live with the SERVER
Art/models/sounds + the fallback avatar heads live in `GameContent/` (`/games`, `/heads`), served by
ASP.NET static files (`Program.cs`, with a permissive CORS header for the cross-origin 3D loader).
The client points at them via `GAMES_BASE`/`HEADS_BASE` (`mg.three.ts`) = `environment.serverURL + '/games'|'/heads'`.
Game flows emit **relative** asset paths (e.g. `"common/PNG-cards/ace_of_spades.webp"`, `"monsters/.../Dragon.glb"`);
the client prepends the base. Adding a game's assets = drop files in `GameContent/` (server only) —
no client rebuild. Only generic client render assets stay in the client: `src/assets/fonts` (3D-text
font) and `src/assets/skyboxes`. Angular's build ignores `src/assets/games|heads` (see `angular.json`).

### Narrow and upright screens
All of it is the client's doing; a game flow does nothing for it.
- Panels: on an upright screen they are full-width sheets (see the panel bullet above), and while
  a bottom sheet shows, the 3D view is pushed up so the table sits in the free part of the screen.
- Camera: on an upright screen it backs away from the table along the server's own line of sight,
  so what fits across a square view still fits (`MgGame.framed`).
- Holders hanging off the camera (a hand of cards, a tray) are scaled down while they are wider
  than the view, and back up to the server's size when there is room (`MgGame.fitHeldToView`).
- The game toolbar shows icons only below 640px.

### Live presence
Where the other players' pointers, heads and hands are right now. NOT game state: nothing is
stored and no game flow sees it. A client sends its pose to the hub (`NotificationHub.Presence`),
which only relays it to the others watching that game; `bl/mg.presence.ts` sends mine (ten times
a second, when it changed) and draws theirs in the seat's colour - on a screen the point of the
table under the mouse or finger, in a headset the head and both hands.

### Asset formats
Players download every asset a game uses - on a phone too - so game art ships in web formats only:
- **Images** (cards, tiles, boards, maps): `.webp`. From a PNG: quality 90, or lossless when that
  comes out smaller (flat art). From a JPEG: quality 82. Vector art stays `.svg`. A TOKEN's picture keeps
  its own proportions inside the item's scale (the longer side fills it): a 2.3 x 3.2 card is scale (3.2, 1, 3.2).
- **3D models**: one meshopt-compressed `.glb` per model, textures inside it as WebP. The client's
  GLTF loaders carry the meshopt decoder (`mg.three.ts`, `thumb.service.ts`). Convert with:
  `npx @gltf-transform/cli optimize in.gltf out.glb --compress meshopt --texture-compress webp
  --flatten false --join false --instance false --palette false --simplify false
  --prune-solid-textures false` (the `false` flags keep node names and the scene tree as they are).
- **Pictures of 3D models** (glb, or stl), for the stage view: `node tools/model-pictures/make.mjs chess/king_w.glb ...` writes,
  next to each model, `<name>.pic.webp` (its own colours) and `<name>.clay.webp` (painted white, for the
  item's tint), and lists them in `GameContent/games/model-pictures.json` with the picture's size and where
  the model's origin is in it.
- **Sounds**: `.mp3`.
`npm run e2e` checks that every asset path a game hands out exists on the server.

### Hidden information
A game that keeps secrets sets `HasHiddenInfo`. Each viewer then gets a copy of the game with
`RedactFor` applied to it — on the SignalR push and on the REST fetch alike
(`DataRepository.ViewFor`) — so another seat's role or cards are not on the wire at all.
What a player was told in secret stays one tap away for the whole game: in The Resistance, Avalon and
One Night Werewolf the top line has a "my role" button that opens it again (`RoleFacts`, built for that viewer only). It opens
locked, like at the start: first the warning that nobody else should see the screen, then the role.
In One Night Werewolf nobody is sent a card at all, their own included (a card may have been swapped in
the night): the screen shows a player the card they were dealt and what the night showed them.
