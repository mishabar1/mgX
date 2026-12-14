// Chess's rules, checked on the built server (bin/Debug/net11.0/MG.Server.dll) in set-up positions - the ones a game
// over the API cannot bring about at will: castling (and not through check), en passant, promotion to the piece chosen,
// stalemate, threefold repetition, fifty moves, a position nobody can win, the score sheet's notation, a resignation,
// and a draw offered to the bot (it accepts when it is not ahead).
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
var asm = Assembly.LoadFrom(Path.Combine(repo, "bin/Debug/net11.0/MG.Server.dll"));
Type T(string n) => asm.GetType(n)!;
var tGame = T("MG.Server.Entities.GameData");
var tPlayer = T("MG.Server.Entities.PlayerData");
var tFlow = T("MG.Server.GameFlows.ChessGameFlow");
var tAct = T("MG.Server.Controllers.ExecuteActionData");
const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}

// a game with two people (or White against the bot), and a position: rows from rank 8 down to rank 1, as one sees a diagram
(object game, object flow, IDictionary<string, string> a, object white, object black) Game(string turn = "white", bool blackBot = false, params string[] rows)
{
    var game = Activator.CreateInstance(tGame)!;
    var flow = Activator.CreateInstance(tFlow, game)!;
    ((Task)tFlow.GetMethod("RunCreateFlow")!.Invoke(flow, null)!).Wait();
    var players = ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().ToList();
    tPlayer.GetProperty("Type")!.SetValue(players[0], "HUMAN");
    tPlayer.GetProperty("Type")!.SetValue(players[1], blackBot ? "AI" : "HUMAN");
    ((Task)tFlow.GetMethod("StartGame", ANY)!.Invoke(flow, null)!).Wait();
    var a = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(game)!;
    if (rows.Length == 8)
    {
        var s = new char[64];
        for (int r = 0; r < 8; r++) for (int c = 0; c < 8; c++) s[c + 8 * r] = rows[7 - r][c];
        a["board"] = new string(s); a["cast"] = ""; a["turn"] = turn;
        a["hist"] = (string)tFlow.GetMethod("Key", ANY)!.Invoke(flow, null)!;
    }
    return (game, flow, a, players[0], players[1]);
}
int Col(char f) => f - 'a';
string Sq(string s) => $"{Col(s[0])},{s[1] - '1'}";
void Act(object flow, object seat, string action, params string[] kv)
{
    var d = Activator.CreateInstance(tAct)!;
    tAct.GetProperty("Player")!.SetValue(d, seat);
    var args = new Dictionary<string, string>();
    for (int i = 0; i + 1 < kv.Length; i += 2) args[kv[i]] = kv[i + 1];
    tAct.GetProperty("args")!.SetValue(d, args);
    ((Task)tFlow.GetMethod(action)!.Invoke(flow, new[] { d })!).Wait();
}
void Move(object flow, object seat, string from, string to, string promo = "") => Act(flow, seat, "Move", "from", Sq(from), "to", Sq(to), "promo", promo);
char At(IDictionary<string, string> a, string sq) => a["board"][Col(sq[0]) + 8 * (sq[1] - '1')];
string V(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v : "";

// ---- castling ----
{
    var (game, flow, a, w, b) = Game("white", false,
        "....k...", "........", "........", "........", "........", "........", "........", "R...K..R");
    a["cast"] = "KQ";
    Move(flow, w, "e1", "g1");
    Ok("O-O: the king two squares, the rook over it; castling is gone for White", At(a, "g1") == 'K' && At(a, "f1") == 'R' && At(a, "h1") == '.' && V(a, "cast") == "" && V(a, "san") == "O-O");
}
{
    var (game, flow, a, w, b) = Game("white", false,
        "....kr..", "........", "........", "........", "........", "........", "........", "R...K..R");
    a["cast"] = "KQ";
    Move(flow, w, "e1", "g1");
    Ok("not through an attacked square (f1)", At(a, "e1") == 'K' && V(a, "turn") == "white");
    Move(flow, w, "e1", "c1");
    Ok("the other way is open: O-O-O", At(a, "c1") == 'K' && At(a, "d1") == 'R' && V(a, "san") == "O-O-O");
}
{
    var (game, flow, a, w, b) = Game("white", false,
        "....k...", "........", "........", "........", "........", "........", "........", "R...K..R");
    a["cast"] = "KQ";
    Move(flow, w, "h1", "h2"); Move(flow, b, "e8", "e7"); Move(flow, w, "h2", "h1"); Move(flow, b, "e7", "e8");
    Move(flow, w, "e1", "g1");
    Ok("a rook that has moved no longer castles", At(a, "e1") == 'K' && V(a, "cast") == "Q");
}

// ---- en passant ----
{
    var (game, flow, a, w, b) = Game("black", false,
        "....k...", "...p....", "........", "....P...", "........", "........", "........", "....K...");
    Move(flow, b, "d7", "d5");
    Ok("a pawn two squares: it may be taken in passing", V(a, "ep") == Sq("d6"));
    Move(flow, w, "e5", "d6");
    Ok("exd6 e.p.: the pawn on d5 is gone", At(a, "d6") == 'P' && At(a, "d5") == '.' && V(a, "san") == "exd6");
}
{
    var (game, flow, a, w, b) = Game("black", false,
        "....k...", "...p....", "........", "....P...", "........", "........", "........", "....K...");
    Move(flow, b, "d7", "d5"); Move(flow, w, "e1", "e2"); Move(flow, b, "e8", "e7");
    Move(flow, w, "e5", "d6");
    Ok("...only on the very next move", At(a, "e5") == 'P' && At(a, "d5") == 'p');
}

// ---- promotion ----
{
    var (game, flow, a, w, b) = Game("white", false,
        ".......k", "P.......", "........", "........", "........", "........", "........", "....K...");
    Move(flow, w, "a7", "a8", "N");
    Ok("a pawn on the last rank becomes the piece chosen (a knight)", At(a, "a8") == 'N' && V(a, "san") == "a8=N");
}
{
    var (game, flow, a, w, b) = Game("white", false,
        ".......k", "P.......", "........", "........", "........", "........", "........", "....K...");
    Move(flow, w, "a7", "a8");
    Ok("...a queen when nothing is chosen, and it gives check", At(a, "a8") == 'Q' && V(a, "san") == "a8=Q+");
}

// ---- the ends ----
{
    var (game, flow, a, w, b) = Game("white", false,
        "k.......", "........", ".K......", "........", "........", "........", "........", "..Q.....");
    Move(flow, w, "c1", "c7");
    Ok("stalemate: no move and no check - a draw", V(a, "over") == "1" && V(a, "end") == "stalemate" && V(a, "winnerColor") == "");
}
{
    var (game, flow, a, w, b) = Game("white", false,
        "....k...", "........", "........", "........", "........", "........", "........", "R...K...");
    for (int i = 0; i < 2; i++) { Move(flow, w, "a1", "a2"); Move(flow, b, "e8", "e7"); Move(flow, w, "a2", "a1"); Move(flow, b, "e7", "e8"); }
    Ok("the same position a third time: a draw", V(a, "over") == "1" && V(a, "end") == "repetition", V(a, "end"));
}
{
    var (game, flow, a, w, b) = Game("white", false,
        "....k...", "........", "........", "........", "........", "........", "R.......", "....K...");
    a["half"] = "99";
    Move(flow, w, "a2", "a3");
    Ok("fifty moves without a capture or a pawn move: a draw", V(a, "over") == "1" && V(a, "end") == "fifty");
}
{
    var (game, flow, a, w, b) = Game("white", false,
        "....k...", "........", "........", "........", "........", "...p....", "....B...", "....K...");
    Move(flow, w, "e2", "d3");
    Ok("king and bishop against king: nobody can mate - a draw", V(a, "over") == "1" && V(a, "end") == "dead");
}
{
    var (game, flow, a, w, b) = Game("white", false,
        "....k...", "........", "........", "........", "........", ".....N..", "........", "RN..K...");
    Move(flow, w, "b1", "d2");
    Ok("the score sheet names the knight that went when two could: Nbd2", V(a, "san") == "Nbd2", V(a, "san"));
}

// ---- resigning, a draw with the bot ----
{
    var (game, flow, a, w, b) = Game();
    Act(flow, b, "Resign");
    Ok("a resignation: the other side wins", V(a, "over") == "1" && V(a, "end") == "resign" && V(a, "winnerColor") == "white");
}
{
    var (game, flow, a, w, b) = Game("white", true);
    Act(flow, w, "OfferDraw");
    Ok("a draw offered to the bot at the start (it is not ahead): accepted", V(a, "end") == "agreed");
}
{
    var (game, flow, a, w, b) = Game("white", true,
        "...qk...", "........", "........", "........", "........", "........", "........", "....K...");
    Act(flow, w, "OfferDraw");
    Ok("...but not when it is a queen up", V(a, "over") == "" && V(a, "drawOffer") == "");
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
