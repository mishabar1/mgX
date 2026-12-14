# MGx end-to-end suite

Black-box tests over the running server: **broadcast routing**, **per-seat redaction**,
**reconnect re-watch**, plus regression cover for seat authorization and normal gameplay.
No test framework â€” plain node, so there is nothing to install.

It lives under `Client/` on purpose: node then resolves `@microsoft/signalr` from
`Client/node_modules`, which the Angular client already depends on.

## Run

Build and start a server on an isolated port and database so a dev instance is untouched:

```powershell
dotnet build MG.Server.csproj -o C:\temp\mgx-e2e
$env:ASPNETCORE_ENVIRONMENT   = 'Production'      # skips the HTTPS redirect
$env:ConnectionStrings__DefaultConnection = 'Data Source=C:\temp\mgx-e2e-data\e2e.db'
Start-Process C:\temp\mgx-e2e\MG.Server.exe -ArgumentList '--urls','http://127.0.0.1:5199' `
  -WorkingDirectory 'C:\projects\my\mgX'
```

Then:

```bash
cd Client
npm run e2e                      # defaults to http://127.0.0.1:5199
MGX_BASE=http://localhost:5000 npm run e2e   # or point it anywhere
```

Exit code 0 = all green. The suite deletes the games it created; it leaves three
`E2E_*` users behind, which is why an isolated database is worth the two env vars.

## What it asserts

| Group | Covers |
|---|---|
| stale login | a user the server does not know is refused a seat; signing the name in again returns the same id and can sit |
| routing isolation | a watcher of game A gets A and nothing else; a watcher of B gets nothing from A |
| lobby | no list ping on a mid-game move; still pinged on create and delete |
| authorization | a user still cannot act on someone else's seat |
| redaction (Resistance) | own role visible, other seats' roles absent; the viewer gets a 2D screen and no seat carries a panel |
| redaction (REST) | same over `GetGameByID`, as the player / as an outsider / anonymous |
| games list | no item tree, no assets, no secrets in `GetGamesList` |
| redaction (ONW) | card attributes absent from **everyone**, own seat included; the viewer gets a 2D screen |
| reconnect | a fresh connection re-watches and receives updates again |
| gameplay | tic-tac-toe vs AI reaches ENDED; Resistance advances reveal -> team |
| presence | a pose is relayed to the other watchers of that game; not back to the sender, not to anyone else |
| modes + languages | the catalog and the list name each game's mode; the catalog says how many play each game (read from the game) and has a line about it in three languages; a list row has the seats needed to start and the bots' names; a 3D game that the HTML stage view can draw says so; a 3D game tells each seat what it can do now ("Your move, White. â€¦") and the watchers whose move it is; a 2D room seats its creator; host and visitor get different waiting rooms; the same room reads in English, Russian or Hebrew per viewer, on fetch and on push |
| the vote (Resistance) | while the table votes no other seat's vote is sent; the last vote opens them all; the result stays until every player has confirmed it (the bots do by themselves); the record shows the team voted on as a column, a row for each player, every vote |
| seats | two people who press Join on the same free seat, at the same moment or one after the other, both get a seat; nobody is pushed out; the bots at one table have different animals and different plain colours in their names |
| deleting a game while its bots are thinking | four bot games deleted at different moments of the bots' pause; the server still answers afterwards; the games list read while thirty games are deleted and thirty created always comes back whole |
| my role (Resistance) | once a player has seen their role, their screen keeps a button and a sheet that show it again |
| Avalon | only the host sets options, and only the game's own; a ready set replaces them all at once; Morgana comes and goes with Percival; too many Evil characters block the start; each player is sent their own character only; Merlin, Percival, the Evil players and a Loyal Servant are each shown exactly whom they should be; the Lady of the Lake (who holds her, who may use her, on whom, what she shows and to whom, where the token goes); the Assassin's choice ends the game either way; the end shows every character |
| Avalon, the other characters | four games at once, up to ten players: the Lunatic's and the Evil Lancelot's forced Fail, the Brute's limit, the Revealer shown after the second failed quest, what the Cleric is shown, the loyalty card the Troublemaker, the Trickster and an ordinary player pass to the Lady of the Lake, the Assassin's guess at the Untrustworthy Servant (right and wrong) and who strikes after it, the Lancelots' allegiance cards in both variants and who wins after a switch, too many Good characters block the start |
| Avalon, the modules that change the quest | five more games: a Magic card turns the outcome around and two cancel out; the Evil Sorcerer cannot fail and nobody is shown him; Excalibur must go to a member who is not the leader, switches one other card and shows its holder the card that was played; the Trapper's leader sets a card aside and alone sees it; both moves are on the public record; Rogue cards count as ordinary ones and are seen, the Watch token blocks them, a Rogue with his card on the deciding quest and an earlier one wins alone (both sides); a Messenger has two messages, three Good ones take a Fail off the fifth quest; the Assassin naming both Good Messengers |
| Avalon, the Plot cards | ten players, all fifteen cards in five quests: who may hand a card over and to whom; a kept card lies open; the three loyalty checks (the leader's, a neighbour's, the receiver's own); a card changing hands; Charge! (first, openly, and it stands); Lead to Victory before the new leader moves, one per vote; The King Returns on an approved team; We Found You! showing a quest card to all; Ambush showing one to its holder |
| One Night Werewolf | six people play game after game in one room until every card of the six-player deck has been dealt to a player: nobody is sent a card, their own included; each screen holds the dealt card behind a lock; what each card is offered at night and what it cannot do; the Troublemaker's two marks; one decision each; the swaps in wake order; what the Seer, the Robber, the Drunk, the Insomniac and the Werewolves were shown; a vote can be changed, is not sent to others and cannot be for oneself; who dies and who wins; the end screen; a new game in the same room starts clean; Russian and Hebrew |
| One Night Werewolf, the endings | who dies and who wins is worked out in the test from the final cards and the votes, and compared with the server's, game after game: ten players until the Tanner has been killed, the Hunter has taken his target with him, nobody has died, two have tied, the Werewolves have won with their Minion and a Werewolf has been killed; seven players until both Werewolves lie in the centre and the Minion wins alone; what the Minion and the Masons are shown; the end screen tells what the cards did at night, in the order they woke |
| Durak | a 2D game with ten seats; the host chooses transfer in the waiting room; a viewer sees only their own hand, the deck's order is hidden and how many cards are left is not; a card of the same rank passes the attack on (who attacks, who defends, the toast on the new defender's screen); Take is a bubble, the others may throw in, then the taker gets every card and both screens say who took; a beaten bout goes off the table and the defender attacks next; 6 players deal one deck of 36, 7 and 10 deal two (twins have codes of their own); a whole game against three bots ends with a Durak and the screen says it |
| Carcassonne | a 2D game with six seats; the bag's order is hidden from everyone; only the player whose turn it is gets green squares on a map that moves, and each player is told whose turn it is; the tile tried on a square shows to both, only its player turns it and the other cannot move it; it is laid and marked as the last; its follower spots, the zoom onto it and "No follower"; a follower on something the tile does not have is refused; a follower stands on the map, one fewer is left (or, on something the tile closed, it scores at once and comes back), the turn passes; something closed scores to its owner by kind, a line says who scored what and a number rises over it; a whole game against two bots ends when the tiles run out, the winner has the most points, every total is its city, road, monastery and farm points, the end screen has the table. The fields themselves are checked tile by tile by `tools/dev/carc-fields` |
| Chess | a 2D game with a white and a black seat; White sees the files a..h from the left, Black h..a; only the side to move gets pieces to tap (at the start 8 pawns and 2 knights) with their 20 moves; a move out of turn, or a pawn three squares, is refused; 1. f3 is written down and the turn passes; 2. g4 Qh4# is checkmate for Black, both are told and the king is marked; in a new game Undo is offered to the one who just moved (not to the other) and takes the move back; a draw offered must be answered by the other side, and accepted ends the game drawn. Castling, en passant, promotion, stalemate, repetition, fifty moves, dead positions, the notation, resigning and the bot's answer to a draw are checked by `tools/dev/chess-rules` |
| Checkers | a 2D game with a black and a red seat; each sees the other's men at the top; only Black has pieces to tap at the start (its 4 front men, 7 squares); a move out of turn, straight ahead or two squares is refused; after a fixed opening Red must take - one piece ringed, one square, the piece it takes marked, the screen says so - and a plain move is refused; the first jump keeps the turn with the same piece, its next jump open at once and nothing for Black; the second jump lands on Black's back row: two taken, a king, Black is told; Undo is Red's and takes back one step (Red in the middle of its jump again); a draw offered and accepted; a whole game against the bot, Black tapping any of its steps, ends and the end screen says how. Forced captures, jumps that go on, crowning, kings, the ends, the draws, resigning and the bot (its draw answer, a double jump) are checked by `tools/dev/checkers-rules` |
| Reversi | a 2D game with a black and a white seat; four discs to start, a dot on Black's 4 squares and none for White; a disc out of turn, or where nothing turns, is refused; 3,2 turns the disc below it, the bars count 1 and 4, the disc placed and the one turned are marked, White is told and gets its dots; Undo is Black's and takes the disc back; White resigns and Black wins; a whole game against the bot, Black tapping any of its dots, ends when nobody can place, the more discs win and the end screen gives the count. Several lines at once, passing, the count (a win, a draw), resigning and the bot are checked by `tools/dev/reversi-rules` |
| Gomoku | a 2D game with an X and an O seat; a 7 x 7 paper, X may tap any of its 49 points and O none; a mark out of turn is refused; X's mark stands (marked as the last) and O may tap the other 48; a mark near the edge grows the paper two rows past it (9 x 9); Undo is X's after its mark and takes it back; five across wins for X, the five are marked and both are told; a whole game against the bot, X tapping any empty point near the middle, ends with five in a row and the end screen names the winner. Five on a slant, six (freestyle), four that is not five, a taken point, a point off the paper, resigning and the bot (its own five, stopping an open four) are checked by `tools/dev/gomoku-rules` |
| Splendor | a 2D game with four seats; with two players 4 gems a colour and 5 gold; the piles' order reaches nobody; the screen has three rows of four cards that open big, three piles with their counts, the nobles; only the player whose turn it is can pick gems; two picked keep "Take" shut; three taken go to the player, the bank and the turn change, a line says what was taken; a card reserved face down is its owner's (with a gold), to the others the back of its level and nothing names it, the owner's screen shows it; a whole game against two bots ends after the round in which someone reaches 15, the winner has the most points (fewest cards on a tie), the end screen has the table. The rules in set-up positions (fewer than three gems, two of one, giving back over ten, gold, reserving, nobles and the choice, passing only when nothing can be done, the last round, the tie) are checked by `tools/dev/spl-rules` |
| Catan | a 2D game with four seats; each player sees only their own cards and development cards, the deck reaches nobody; the board has 37 hexes (19 of land), 18 numbers, 9 harbours and the robber; green spots for the first settlement go to the player on turn only; the settlement shows to both, then only the sides next to it are offered and the board zooms onto it; the road laid, the next player is told to place; a whole game against two bots (building by mode and spot, development cards, bank trades, the robber, 7s) ends when someone reaches 10 points in their turn with the others' cards hidden till then, my setup settlement is undone, and in the main part the first building or bank trade of mine when the dice gave me one: the board and my cards as they were, the end screen has the table. The rules in set-up positions are checked by `tools/dev/catan-rules` |
| Small World | a 2D game with five seats; 5 coins each and each player sees only their own; the map, its regions and six combos, only the player on turn can take one; a combo taken gives a race, a power and a hand, the regions they may conquer carry their cost, the other player sees a line naming the combo; a region conquered, Undo offered; undone, the region free again and nothing more to undo (a pick is not undone); a whole game against two bots ends after its last round, the others' coins hidden till then, the winner has the most coins, the end screen has the table. Every race and power, costs, decline, retreat, the die and the end are checked in set-up positions by `tools/dev/sw-rules` |
| assets | every game type is started; every asset path in its state, and its cover image, is served |

## Persistence test

`e2e.mjs` talks to a server that is already running, so it cannot see what a restart does.
`persistence.mjs` starts and stops the server itself (port 5198, a database in a temp folder):

```bash
dotnet build MG.Server.csproj      # at the repo root; the test runs bin/Debug/net11.0/MG.Server.dll
cd Client
npm run e2e:persistence
```

It asserts that the store holds one row for the users and one row per game, that after a restart
the user is still known, the games come back in creation order and exactly as they were, a
restored game accepts the next move, and deleted games stay deleted.

## Note on coverage

This drives the **server and the wire protocol**. The Angular reconnect handler
(`SignalrService.reconnected$` -> the views' refetch) is type-checked and built, but its
runtime behaviour needs a browser; the suite covers the server half by reconnecting a raw
client, re-watching, and asserting delivery resumes.

## The language-model test

`npm run e2e:llm` (after `dotnet build MG.Server.csproj`) starts its own server, pointed at a stand-in for
OpenRouter that the test runs and scripts, and lets bots play The Resistance: the model's decisions are
applied; a loyal bot is never told who the spies are; answers that are not JSON, have the wrong shape
or come too late leave the game running on the built-in rules. Then bots play Avalon: each is told what
its character knows and nothing more, and the Assassin and the holder of the Lady of the Lake ask the
model too; a second game of seven bots checks what the Lunatic, the Cleric, the Untrustworthy Servant,
Merlin and a Lancelot are told; a third, with Sorcerers, Messengers, Excalibur and the Trapper, checks
that the model is offered the cards of those characters and asked the two questions of those modules;
a fourth plays with the Plot cards. Then five bots play One Night Werewolf: the model is asked what a card
does at night (only a card that has a choice) and for the vote, is told its own card and what that card showed
it, and what it answers is what happens. It spends nothing.
