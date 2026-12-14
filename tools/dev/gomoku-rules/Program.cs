// Gomoku's rules, checked on the built server (bin/Debug/net11.0/MG.Server.dll) in set-up positions - the ones a game
// over the API cannot bring about at will: whose turn, a taken point and a point off the paper refused, the paper growing
// round a mark, five in a row across and on a slant, six in a row (freestyle), four that is not yet a win, a
// resignation, and the bot taking its five and stopping the other's.
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
var asm = Assembly.LoadFrom(Path.Combine(repo, "bin/Debug/net11.0/MG.Server.dll"));
Type T(string n) => asm.GetType(n)!;
var tGame = T("MG.Server.Entities.GameData");
var tPlayer = T("MG.Server.Entities.PlayerData");
var tFlow = T("MG.Server.GameFlows.GomokuGameFlow");
var tAct = T("MG.Server.Controllers.ExecuteActionData");
const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}

// a game with two people (or X against the bot), and the marks already on a paper -10..10 each way ("x,y,X;...")
(object game, object flow, IDictionary<string, string> a, object x, object o) Game(string turn = "X", bool oBot = false, string marks = null)
{
    var game = Activator.CreateInstance(tGame)!;
    var flow = Activator.CreateInstance(tFlow, game)!;
    ((Task)tFlow.GetMethod("RunCreateFlow")!.Invoke(flow, null)!).Wait();
    var players = ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().ToList();
    tPlayer.GetProperty("Type")!.SetValue(players[0], "HUMAN");
    tPlayer.GetProperty("Type")!.SetValue(players[1], oBot ? "AI" : "HUMAN");
    ((Task)tFlow.GetMethod("StartGame", ANY)!.Invoke(flow, null)!).Wait();
    var a = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(game)!;
    if (marks != null) { a["marks"] = marks; a["turn"] = turn; a["box"] = "-10,-10,10,10"; }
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
void Place(object flow, object seat, int x, int y) => Act(flow, seat, "Place", "x", x.ToString(), "y", y.ToString());
string V(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v : "";
int Count(IDictionary<string, string> a) => V(a, "marks").Split(';', StringSplitOptions.RemoveEmptyEntries).Length;
string Row(string mark, int y, params int[] xs) => string.Join(";", xs.Select(x => $"{x},{y},{mark}"));

// ---- the paper and the turns ----
{
    var (game, flow, a, x, o) = Game();
    Ok("the start: an empty 7 x 7 paper, X to move", V(a, "box") == "-3,-3,3,3" && Count(a) == 0 && V(a, "turn") == "X");
    Place(flow, o, 0, 0);
    Ok("O cannot place on X's turn", Count(a) == 0);
    Place(flow, x, 0, 0);
    Ok("X in the middle: O's turn", V(a, "marks") == "0,0,X" && V(a, "turn") == "O" && V(a, "last") == "0,0");
    Place(flow, o, 0, 0);
    Ok("a taken point is refused", Count(a) == 1 && V(a, "turn") == "O");
    Place(flow, o, 7, 0);
    Ok("so is a point off the paper", Count(a) == 1);
    Place(flow, o, 3, -3);
    Ok("a mark on the edge: the paper grows two rows round it (right and up), and keeps the rest", V(a, "box") == "-3,-5,5,3", V(a, "box"));
}

// ---- five ----
{
    var (game, flow, a, x, o) = Game("X", false, Row("X", 0, 0, 1, 2, 3) + ";" + Row("O", 1, 0, 1, 2));
    Place(flow, x, 4, 0);
    Ok("five across: X wins, the line from end to end", V(a, "over") == "1" && V(a, "end") == "five" && V(a, "winnerColor") == "X" && V(a, "win") == "0,0,4,0", V(a, "win"));
}
{
    var (game, flow, a, x, o) = Game("X", false, "0,0,X;1,-1,X;2,-2,X;3,-3,X;5,5,O;6,6,O");
    Place(flow, x, -1, 1);
    Ok("five on a slant", V(a, "winnerColor") == "X" && V(a, "win") == "-1,1,3,-3", V(a, "win"));
}
{
    var (game, flow, a, x, o) = Game("O", false, Row("O", 2, 0, 1, 2, 4, 5) + ";" + Row("X", 3, 0, 1, 2, 3, 6));
    Place(flow, o, 3, 2);
    Ok("six in a row wins too (freestyle)", V(a, "winnerColor") == "O" && V(a, "win") == "0,2,5,2", V(a, "win"));
}
{
    var (game, flow, a, x, o) = Game("X", false, Row("X", 0, 0, 1, 2) + ";" + Row("O", 1, 0, 1, 2));
    Place(flow, x, 3, 0);
    Ok("four is not five: O's turn", V(a, "over") == "" && V(a, "turn") == "O");
}
{
    var (game, flow, a, x, o) = Game();
    Act(flow, x, "Resign");
    Ok("a resignation: the other side wins", V(a, "over") == "1" && V(a, "end") == "resign" && V(a, "winnerColor") == "O");
}

// ---- the bot ----
{
    var (game, flow, a, x, o) = Game("O", true, Row("O", 4, 0, 1, 2, 3) + ";" + Row("X", 0, 0, 1, 2) + ";-5,-5,X");
    ((Task<bool>)tFlow.GetMethod("PlayAI")!.Invoke(flow, new object[] { o, new Random(1) })!).Wait();
    Ok("the bot takes its five", V(a, "winnerColor") == "O", V(a, "last"));
}
{
    var (game, flow, a, x, o) = Game("O", true, Row("X", 0, 1, 2, 3, 4) + ";-4,4,O;5,5,O");
    ((Task<bool>)tFlow.GetMethod("PlayAI")!.Invoke(flow, new object[] { o, new Random(1) })!).Wait();
    Ok("the bot stops an open four at one of its ends", V(a, "last") is "0,0" or "5,0" && V(a, "turn") == "X", V(a, "last"));
}
{
    var (game, flow, a, x, o) = Game("X", true);
    Place(flow, x, 1, 1);
    ((Task<bool>)tFlow.GetMethod("PlayAI")!.Invoke(flow, new object[] { o, new Random(1) })!).Wait();
    Ok("the bot answers next to the fight: X's turn again", V(a, "turn") == "X" && Count(a) == 2);
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
