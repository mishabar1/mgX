// Checkers' rules, checked on the built server (bin/Debug/net11.0/MG.Server.dll) in set-up positions - the ones a game
// over the API cannot bring about at will: a capture is a must, a jump that goes on keeps the turn step by step (and
// nobody else may move meanwhile), crowning ends a move, a king moves back and a man does not, the ends (no pieces, no
// move, the same position three times, forty quiet moves each, a resignation), a draw offered to the bot (it accepts
// when it is not ahead), and the bot playing a double jump through to the end.
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
var asm = Assembly.LoadFrom(Path.Combine(repo, "bin/Debug/net11.0/MG.Server.dll"));
Type T(string n) => asm.GetType(n)!;
var tGame = T("MG.Server.Entities.GameData");
var tPlayer = T("MG.Server.Entities.PlayerData");
var tFlow = T("MG.Server.GameFlows.CheckersGameFlow");
var tAct = T("MG.Server.Controllers.ExecuteActionData");
const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}

// a game with two people (or Black against the bot), and a position: rows from row 7 (the top) down to row 0, as one
// sees a diagram from Black's side turned over - column 0 on the left; b / w men (Black / Red), B / W kings
(object game, object flow, IDictionary<string, string> a, object black, object red) Game(string turn = "black", bool redBot = false, params string[] rows)
{
    var game = Activator.CreateInstance(tGame)!;
    var flow = Activator.CreateInstance(tFlow, game)!;
    ((Task)tFlow.GetMethod("RunCreateFlow")!.Invoke(flow, null)!).Wait();
    var players = ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().ToList();
    tPlayer.GetProperty("Type")!.SetValue(players[0], "HUMAN");
    tPlayer.GetProperty("Type")!.SetValue(players[1], redBot ? "AI" : "HUMAN");
    ((Task)tFlow.GetMethod("StartGame", ANY)!.Invoke(flow, null)!).Wait();
    var a = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(game)!;
    if (rows.Length == 8)
    {
        var s = new char[64];
        for (int r = 0; r < 8; r++) for (int c = 0; c < 8; c++) s[c + 8 * r] = rows[7 - r][c];
        a["board"] = new string(s); a["turn"] = turn;
        a["hist"] = (string)tFlow.GetMethod("Key", ANY)!.Invoke(flow, null)!;
    }
    return (game, flow, a, players[0], players[1]);
}
void Act(object flow, object seat, string action, params string[] kv)
{
    var d = Activator.CreateInstance(tAct)!;
    tAct.GetProperty("Player")!.SetValue(d, seat);
    var args = new Dictionary<string, string>();
    for (int i = 0; i + 1 < kv.Length; i += 2) args[kv[i]] = kv[i + 1];
    tAct.GetProperty("args")!.SetValue(d, args);
    ((Task)tFlow.GetMethod(action)!.Invoke(flow, new[] { d })!).Wait();
}
void Move(object flow, object seat, string from, string to) => Act(flow, seat, "Move", "from", from, "to", to);
char At(IDictionary<string, string> a, int c, int r) => a["board"][c + 8 * r];
string V(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v : "";

// ---- the start ----
{
    var (game, flow, a, b, r) = Game();
    Ok("the start: 12 men each on the dark squares (c + r odd), Black to move",
       a["board"].Count(ch => ch == 'b') == 12 && a["board"].Count(ch => ch == 'w') == 12 && V(a, "turn") == "black"
       && Enumerable.Range(0, 64).All(i => a["board"][i] == '.' || (i % 8 + i / 8) % 2 == 1));
    Move(flow, r, "2,5", "3,4");
    Ok("Red cannot move on Black's turn", V(a, "turn") == "black" && At(a, 2, 5) == 'w');
    Move(flow, b, "1,2", "1,3");
    Ok("nor a man straight ahead", At(a, 1, 2) == 'b' && V(a, "turn") == "black");
    Move(flow, b, "1,2", "2,3");
    Ok("a man one square forward diagonally: Red's turn", At(a, 2, 3) == 'b' && At(a, 1, 2) == '.' && V(a, "turn") == "red" && V(a, "path") == "1,2;2,3");
}

// ---- a capture is a must ----
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", ".......w", "........", "...w....", "..b.....", ".....b..", "........", "........");
    Move(flow, b, "5,2", "4,3");
    Ok("a capture is a must: another piece may not make a plain move", At(a, 5, 2) == 'b' && V(a, "turn") == "black");
    Move(flow, b, "2,3", "4,5");
    Ok("the jump: the man jumped is taken, Red's turn; the line says one taken",
       At(a, 4, 5) == 'b' && At(a, 3, 4) == '.' && V(a, "turn") == "red" && V(a, "evs") == "take|black|1|0", V(a, "evs"));
}

// ---- a jump that goes on ----
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", ".......w", "........", "........", "....w...", "........", "..w.....", ".b......");
    Move(flow, b, "1,0", "3,2");
    Ok("the first jump: the turn stays, the piece is in the middle of its jump", At(a, 3, 2) == 'b' && At(a, 2, 1) == '.' && V(a, "turn") == "black" && V(a, "jump") == "3,2");
    Move(flow, r, "7,6", "6,5");
    Ok("nobody else moves meanwhile", At(a, 7, 6) == 'w');
    Move(flow, b, "3,2", "2,3");
    Ok("nor a plain step by the jumping piece", At(a, 3, 2) == 'b' && V(a, "jump") == "3,2");
    Move(flow, b, "3,2", "5,4");
    Ok("the second jump ends the move: two taken, the path through both, Red's turn",
       At(a, 5, 4) == 'b' && At(a, 4, 3) == '.' && V(a, "jump") == "" && V(a, "turn") == "red" && V(a, "path") == "1,0;3,2;5,4" && V(a, "evs") == "take|black|2|0", V(a, "path"));
}

// ---- crowning ----
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", "...w.w..", "..b.....", "........", "........", "........", "........", "........");
    Move(flow, b, "2,5", "4,7");
    Ok("a man that jumps onto the far row becomes a king, and that ends the move (no jump on as a king)",
       At(a, 4, 7) == 'B' && At(a, 5, 6) == 'w' && V(a, "jump") == "" && V(a, "turn") == "red" && V(a, "evs") == "take|black|1|1", V(a, "evs"));
}
{
    var (game, flow, a, b, r) = Game("black", false,
        "w.......", "........", "........", "........", "....B...", "........", "........", "........");
    Move(flow, b, "4,3", "3,2");
    Ok("a king moves back", At(a, 3, 2) == 'B');
}
{
    var (game, flow, a, b, r) = Game("black", false,
        "w.......", "........", "........", "........", "....b...", "........", "........", "........");
    Move(flow, b, "4,3", "3,2");
    Ok("a man does not", At(a, 4, 3) == 'b' && V(a, "turn") == "black");
}

// ---- the ends ----
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", "........", "........", "...w....", "..b.....", "........", "........", "........");
    Move(flow, b, "2,3", "4,5");
    Ok("the last piece taken: Black wins", V(a, "over") == "1" && V(a, "end") == "taken" && V(a, "winnerColor") == "black");
}
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", "........", "........", "........", "........", "........", "w.....b.", ".b......");
    Move(flow, b, "6,1", "7,2");
    Ok("Red has a piece but no move: Black wins", V(a, "over") == "1" && V(a, "end") == "blocked" && V(a, "winnerColor") == "black", V(a, "end"));
}
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", ".....W..", "........", "........", "........", "........", "..B.....", "........");
    for (int i = 0; i < 2; i++) { Move(flow, b, "2,1", "3,2"); Move(flow, r, "5,6", "4,5"); Move(flow, b, "3,2", "2,1"); Move(flow, r, "4,5", "5,6"); }
    Ok("the same position a third time: a draw", V(a, "over") == "1" && V(a, "end") == "repetition" && V(a, "winnerColor") == "", V(a, "end"));
}
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", ".....W..", "........", "........", "........", "........", "..B.....", "........");
    a["quiet"] = "79";
    Move(flow, b, "2,1", "3,2");
    Ok("forty moves each without a capture or a man moving: a draw", V(a, "over") == "1" && V(a, "end") == "forty");
}
{
    var (game, flow, a, b, r) = Game("black", false,
        "........", ".....W..", "........", "........", "........", "........", "..b.....", "........");
    a["quiet"] = "79";
    Move(flow, b, "2,1", "3,2");
    Ok("...a man moving starts the count again", V(a, "over") == "" && V(a, "quiet") == "0");
}
{
    var (game, flow, a, b, r) = Game();
    Act(flow, r, "Resign");
    Ok("a resignation: the other side wins", V(a, "over") == "1" && V(a, "end") == "resign" && V(a, "winnerColor") == "black");
}

// ---- the bot ----
{
    var (game, flow, a, b, r) = Game("black", true);
    Act(flow, b, "OfferDraw");
    Ok("a draw offered to the bot at the start (it is not ahead): accepted", V(a, "end") == "agreed");
}
{
    var (game, flow, a, b, r) = Game("black", true,
        "........", "...w.w..", "........", "........", "........", "........", "..b.....", "........");
    Act(flow, b, "OfferDraw");
    Ok("...but not when it is a man up", V(a, "over") == "" && V(a, "drawOffer") == "");
}
{
    var (game, flow, a, b, r) = Game("red", true,
        "........", "........", "......w.", ".....b..", "........", "...b....", "........", ".......b");
    var ok = ((Task<bool>)tFlow.GetMethod("PlayAI")!.Invoke(flow, new object[] { r, new Random(1) })!).Result;
    Ok("the bot plays its double jump through to the end: both men taken, Black's turn",
       ok && At(a, 2, 1) == 'w' && At(a, 5, 4) == '.' && At(a, 3, 2) == '.' && V(a, "jump") == "" && V(a, "turn") == "black", a["board"]);
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
