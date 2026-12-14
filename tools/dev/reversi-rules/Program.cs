// Reversi's rules, checked on the built server (bin/Debug/net11.0/MG.Server.dll) in set-up positions - the ones a game
// over the API cannot bring about at will: the opening's moves, a disc turning lines in several directions at once, a
// square that turns nothing is refused, a side with no move passes, the count at the end (a win, a draw), a resignation,
// and the bot placing a disc.
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
var asm = Assembly.LoadFrom(Path.Combine(repo, "bin/Debug/net11.0/MG.Server.dll"));
Type T(string n) => asm.GetType(n)!;
var tGame = T("MG.Server.Entities.GameData");
var tPlayer = T("MG.Server.Entities.PlayerData");
var tFlow = T("MG.Server.GameFlows.ReversiGameFlow");
var tAct = T("MG.Server.Controllers.ExecuteActionData");
const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}

// a game with two people (or Black against the bot), and a position: rows 0..7 from the top, as the screen shows them;
// b Black, w White
(object game, object flow, IDictionary<string, string> a, object black, object white) Game(string turn = "black", bool whiteBot = false, params string[] rows)
{
    var game = Activator.CreateInstance(tGame)!;
    var flow = Activator.CreateInstance(tFlow, game)!;
    ((Task)tFlow.GetMethod("RunCreateFlow")!.Invoke(flow, null)!).Wait();
    var players = ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().ToList();
    tPlayer.GetProperty("Type")!.SetValue(players[0], "HUMAN");
    tPlayer.GetProperty("Type")!.SetValue(players[1], whiteBot ? "AI" : "HUMAN");
    ((Task)tFlow.GetMethod("StartGame", ANY)!.Invoke(flow, null)!).Wait();
    var a = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(game)!;
    if (rows.Length == 8)
    {
        var s = new char[64];
        for (int r = 0; r < 8; r++) for (int c = 0; c < 8; c++) s[c + 8 * r] = rows[r][c];
        a["board"] = new string(s); a["turn"] = turn;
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
void Place(object flow, object seat, string at) => Act(flow, seat, "Place", "at", at);
char At(IDictionary<string, string> a, int c, int r) => a["board"][c + 8 * r];
string V(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v : "";
int N(IDictionary<string, string> a, char ch) => a["board"].Count(x => x == ch);

// ---- the opening ----
{
    var (game, flow, a, b, w) = Game();
    Ok("the start: two discs each in the middle, Black to move", N(a, 'b') == 2 && N(a, 'w') == 2 && At(a, 3, 3) == 'w' && At(a, 4, 3) == 'b' && V(a, "turn") == "black");
    Place(flow, w, "2,4");
    Ok("White cannot place on Black's turn", N(a, 'w') == 2 && V(a, "turn") == "black");
    Place(flow, b, "0,0");
    Ok("a square that turns nothing is refused", At(a, 0, 0) == '.' && V(a, "turn") == "black");
    Place(flow, b, "3,2");
    Ok("3,2 turns the white disc below it: 4 to 1, White's turn; the line says one turned",
       At(a, 3, 2) == 'b' && At(a, 3, 3) == 'b' && N(a, 'b') == 4 && N(a, 'w') == 1 && V(a, "turn") == "white" && V(a, "evs") == "place|black|1" && V(a, "last") == "3,2");
}

// ---- several lines at once ----
{
    var (game, flow, a, b, w) = Game("black", false,
        "...b....", "...w....", "...w....", "bww.....", "....w...", ".....w..", "......b.", ".......w");
    Place(flow, b, "3,3");
    Ok("a disc turns every line it flanks: up, left and on the diagonal - six", V(a, "evs") == "place|black|6" && N(a, 'w') == 1 && At(a, 1, 3) == 'b' && At(a, 5, 5) == 'b' && At(a, 3, 1) == 'b',
       V(a, "evs"));
}

// ---- passing and the end ----
{
    var (game, flow, a, b, w) = Game("black", false,
        "bw......", "........", "........", "........", "........", "........", "........", "......wb");
    Place(flow, b, "2,0");
    Ok("White has no move: it passes, Black places again", V(a, "pass") == "white" && V(a, "turn") == "black" && V(a, "over") == "");
    Place(flow, b, "5,7");
    Ok("nobody can place: the count - Black 6, White 0 - Black wins", V(a, "over") == "1" && V(a, "end") == "count" && V(a, "winnerColor") == "black" && V(a, "pass") == "");
}
{
    var (game, flow, a, b, w) = Game("black", false,
        "bw......", "........", "........", "........", "........", "........", "........", "www.....");
    Place(flow, b, "2,0");
    Ok("three against three when nobody can place: a draw", V(a, "over") == "1" && V(a, "winnerColor") == "");
}
{
    var (game, flow, a, b, w) = Game();
    Act(flow, b, "Resign");
    Ok("a resignation: the other side wins", V(a, "over") == "1" && V(a, "end") == "resign" && V(a, "winnerColor") == "white");
}

// ---- the bot ----
{
    var (game, flow, a, b, w) = Game("black", true);
    Place(flow, b, "3,2");
    var ok = ((Task<bool>)tFlow.GetMethod("PlayAI")!.Invoke(flow, new object[] { w, new Random(1) })!).Result;
    Ok("the bot places a disc that turns some of Black's: Black's turn again", ok && V(a, "turn") == "black" && V(a, "moves") == "2" && N(a, 'w') >= 2, a["board"]);
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
