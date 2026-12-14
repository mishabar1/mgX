// Catan's rules, checked on the built server (bin/Debug/net11.0/MG.Server.dll) in set-up positions - the ones a game
// over the API cannot bring about at will: the board, the setup, what a roll pays (the robber, cities, a bank that runs
// short), a 7 (giving back, the robber, robbing), what may be built where and its price, the pieces' limits, Longest
// Road (cut and tied), Largest Army, the development cards (not the turn they are bought, one a turn, a Knight before
// the roll, Road Building, Year of Plenty, Monopoly), the bank and the harbours, a trade between players, winning,
// what may be undone and what each player may see.
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
Directory.SetCurrentDirectory(repo);
var asm = Assembly.LoadFrom(Path.Combine(repo, "bin/Debug/net11.0/MG.Server.dll"));
Type T(string n) => asm.GetType(n)!;
var tGame = T("MG.Server.Entities.GameData");
var tPlayer = T("MG.Server.Entities.PlayerData");
var tUser = T("MG.Server.Entities.UserData");
var tFlow = T("MG.Server.GameFlows.CatanGameFlow");
var tAct = T("MG.Server.Controllers.ExecuteActionData");
const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
const BindingFlags STATIC = BindingFlags.NonPublic | BindingFlags.Static;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}

// ---- the board's geometry, read off the flow ----
object S(string f) => tFlow.GetField(f, STATIC)!.GetValue(null)!;
var CADJ = ((IDictionary)S("CADJ")).Keys.Cast<string>().ToDictionary(k => k, k => ((IEnumerable)((IDictionary)S("CADJ"))[k]!).Cast<string>().ToList());
var CEDGE = ((IDictionary)S("CEDGE")).Keys.Cast<string>().ToDictionary(k => k, k => ((IEnumerable)((IDictionary)S("CEDGE"))[k]!).Cast<string>().ToList());
var CHEX = ((IDictionary)S("CHEX")).Keys.Cast<string>().ToDictionary(k => k, k => ((IEnumerable)((IDictionary)S("CHEX"))[k]!).Cast<int>().ToList());
var HEXC = ((IEnumerable)S("HEXC")).Cast<string[]>().ToList();
var EDGES = ((IEnumerable)S("EDGES")).Cast<string>().ToList();
var PORTS = ((IEnumerable)S("PORTSPOTS")).Cast<object>().Select(o => ((string)o.GetType().GetField("Item1")!.GetValue(o)!, (string)o.GetType().GetField("Item2")!.GetValue(o)!)).ToList();
(string a, string b) Ends(string e) { var p = e.Split('|'); return (p[0], p[1]); }
string Edge(string a, string b) => CEDGE[a].First(e => CEDGE[b].Contains(e));
var CORNERS = CADJ.Keys.ToList();

// ---- a game ----
(object game, object flow, List<string> s, IDictionary<string, string> a) NewGame(int n)
{
    var game = Activator.CreateInstance(tGame)!;
    var flow = Activator.CreateInstance(tFlow, game)!;
    ((Task)tFlow.GetMethod("RunCreateFlow")!.Invoke(flow, null)!).Wait();
    var players = ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().ToList();
    for (int i = 0; i < n; i++)
    {
        tPlayer.GetProperty("Type")!.SetValue(players[i], "HUMAN");
        var u = Activator.CreateInstance(tUser)!;
        tUser.GetProperty("Id")!.SetValue(u, "user" + i);
        tPlayer.GetProperty("User")!.SetValue(players[i], u);
    }
    ((Task)tFlow.GetMethod("StartGame", ANY)!.Invoke(flow, null)!).Wait();
    var a = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(game)!;
    return (game, flow, players.Take(n).Select(p => (string)tPlayer.GetProperty("Id")!.GetValue(p)!).ToList(), a);
}
string Turn(object game) => (string)tGame.GetProperty("CurrentTurnId")!.GetValue(game)!;
void SetTurn(object game, string seat) => tGame.GetProperty("CurrentTurnId")!.SetValue(game, seat);
object PlayerOf(object game, string seat) => ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().First(p => (string)tPlayer.GetProperty("Id")!.GetValue(p)! == seat);
void Act(object game, object flow, string seat, string action, params string[] kv)
{
    var d = Activator.CreateInstance(tAct)!;
    tAct.GetProperty("Player")!.SetValue(d, PlayerOf(game, seat));
    var args = new Dictionary<string, string>();
    for (int i = 0; i + 1 < kv.Length; i += 2) args[kv[i]] = kv[i + 1];
    tAct.GetProperty("args")!.SetValue(d, args);
    ((Task)tFlow.GetMethod(action)!.Invoke(flow, new[] { d })!).Wait();
}
object Call(object flow, string method, params object[] args) => tFlow.GetMethod(method, ANY)!.Invoke(flow, args)!;
string V(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v : "";
int N(IDictionary<string, string> a, string k) => int.TryParse(V(a, k), out var x) ? x : 0;
string R(params int[] v) => string.Join(",", v);
int[] Res(IDictionary<string, string> a, string seat) => V(a, "res:" + seat).Split(',').Select(int.Parse).ToArray();
int VP(object flow, string seat) => (int)Call(flow, "VP", seat, true);

// past the setup: a clean board, everyone's cards empty, the seat on turn in a phase
void Clean(object game, IDictionary<string, string> a, List<string> s, string seat, string phase = "main")
{
    foreach (var k in a.Keys.Where(k => k.StartsWith("b:") || k.StartsWith("r:")).ToList()) a.Remove(k);
    foreach (var x in s) { a["res:" + x] = R(0, 0, 0, 0, 0); a["dev:" + x] = R(0, 0, 0, 0, 0); a["devnew:" + x] = R(0, 0, 0, 0, 0); a["army:" + x] = "0"; }
    foreach (var k in new[] { "lroadOwner", "larmyOwner", "devPlayed", "setupq", "setupstep", "offer", "after" }) a.Remove(k);
    a["phase"] = phase; SetTurn(game, seat);
}
// a corner of land well inside (three hexes), and a land hex with no building near
string Inland(int skip = 0) => CORNERS.Where(c => CHEX[c].Count == 3).Skip(skip).First();
// a simple path of n sides from a corner (each side new, each corner new)
List<string> Walk(string from, int n)
{
    List<string>? Go(string c, List<string> path, HashSet<string> seen)
    {
        if (path.Count == n) return path;
        foreach (var e in CEDGE[c])
        {
            var (x, y) = Ends(e); var next = x == c ? y : x;
            if (seen.Contains(next)) continue;
            var r = Go(next, path.Append(e).ToList(), new HashSet<string>(seen) { next });
            if (r != null) return r;
        }
        return null;
    }
    return Go(from, new List<string>(), new HashSet<string> { from })!;
}
string Other(string e, string c) { var (x, y) = Ends(e); return x == c ? y : x; }

// ==================================== the board and the setup ====================================
{
    var (game, flow, s, a) = NewGame(3);
    var terr = Enumerable.Range(0, 19).Select(i => V(a, "terr:" + i)).ToList();
    Ok("19 land hexes: 4 wood, 4 sheep, 4 wheat, 3 brick, 3 ore, a desert",
        terr.Count(t => t == "wood") == 4 && terr.Count(t => t == "sheep") == 4 && terr.Count(t => t == "wheat") == 4
        && terr.Count(t => t == "brick") == 3 && terr.Count(t => t == "ore") == 3 && terr.Count(t => t == "desert") == 1);
    int desert = terr.IndexOf("desert");
    var nums = Enumerable.Range(0, 19).Where(i => V(a, "num:" + i) != "").Select(i => int.Parse(V(a, "num:" + i))).OrderBy(x => x).ToList();
    Ok("18 numbers (one 2 and one 12, two of the rest, no 7); the desert has none and the robber", nums.Count == 18 && string.Join(",", nums) == "2,3,3,4,4,5,5,6,6,8,8,9,9,10,10,11,11,12"
        && V(a, "num:" + desert) == "" && V(a, "robber") == desert.ToString());
    var ports = Enumerable.Range(0, 9).Select(i => V(a, "port:" + i)).ToList();
    Ok("9 harbours: four 3:1, one 2:1 of each resource; each on two coastal corners side by side",
        ports.Count(p => p == "any") == 4 && new[] { "wood", "sheep", "wheat", "brick", "ore" }.All(r => ports.Count(p => p == r) == 1)
        && PORTS.All(p => CADJ[p.Item1].Contains(p.Item2) && CHEX[p.Item1].Count < 3 && CHEX[p.Item2].Count < 3));
    var deck = V(a, "deck").Split(',').Select(int.Parse).ToList();
    Ok("25 development cards: 14 Knights, 5 points, 2 of each progress card", deck.Count == 25 && deck.Count(x => x == 0) == 14 && deck.Count(x => x == 1) == 5 && deck.Count(x => x == 2) == 2 && deck.Count(x => x == 3) == 2 && deck.Count(x => x == 4) == 2);
    Ok("the setup goes there and back: 1 2 3 3 2 1", V(a, "setupq") == string.Join(",", s.Concat(Enumerable.Reverse(s))) && V(a, "phase") == "setup" && Turn(game) == s[0]);
    string c1 = Inland();
    Act(game, flow, s[0], "BuildSettlement", "corner", c1);
    Ok("a settlement placed; a road next", V(a, "b:" + c1) == s[0] + ":s" && V(a, "setupstep") == "r" && Res(a, s[0]).Sum() == 0);
    string far = Walk(c1, 3).Aggregate(c1, (c, e) => Other(e, c));
    Act(game, flow, s[0], "BuildRoad", "edge", CEDGE[far].First(e => !CEDGE[c1].Contains(e)));
    Ok("the road must touch that settlement", V(a, "setupstep") == "r");
    Act(game, flow, s[0], "BuildRoad", "edge", CEDGE[c1][0]);
    Ok("the road laid, the next player", V(a, "r:" + CEDGE[c1][0]) == s[0] && Turn(game) == s[1]);
    Act(game, flow, s[1], "BuildSettlement", "corner", CADJ[c1][0]);
    Ok("not next to another settlement", V(a, "b:" + CADJ[c1][0]) == "");
    // play the setup through: each settles far from the others
    string Free() => CORNERS.First(c => V(a, "b:" + c) == "" && CADJ[c].All(n => V(a, "b:" + n) == ""));
    for (int k = 0; k < 5; k++)
    {
        string who = Turn(game), c = Free();
        int before = Res(a, who).Sum();
        Act(game, flow, who, "BuildSettlement", "corner", c);
        if (k >= 2) Ok($"the second settlement of {k - 1}: one card of each hex it touches", Res(a, who).Sum() == before + CHEX[c].Count(h => V(a, "terr:" + h) != "desert"), $"{Res(a, who).Sum()} vs {before}+{CHEX[c].Count}");
        Act(game, flow, who, "BuildRoad", "edge", CEDGE[c][0]);
    }
    Ok("the setup over: the first player rolls", V(a, "phase") == "roll" && Turn(game) == s[0]);
}

// ==================================== a roll ====================================
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1];
    Clean(game, a, s, A);
    int hex = Enumerable.Range(0, 19).First(i => V(a, "terr:" + i) is "wood" && i.ToString() != V(a, "robber"));
    string num = V(a, "num:" + hex);
    var cs = HEXC[hex];
    a["b:" + cs[0]] = A + ":s"; a["b:" + cs[2]] = B + ":c";
    // every other hex of that number has no buildings
    Call(flow, "Produce", int.Parse(num));
    Ok("a roll: the hex pays a settlement 1 and a city 2", Res(a, A)[0] == 1 && Res(a, B)[0] == 2, $"{V(a, "res:" + A)} / {V(a, "res:" + B)}");
    a["robber"] = hex.ToString();
    Call(flow, "Produce", int.Parse(num));
    Ok("the robber's hex pays nothing", Res(a, A)[0] == 1 && Res(a, B)[0] == 2);
    a["robber"] = "-1";
    a["res:" + s[2]] = R(16, 0, 0, 0, 0);   // the bank has 19 - 16 - 3 = 0 wood left... make it 1
    a["res:" + s[2]] = R(15, 0, 0, 0, 0);   // 19 - 15 - 1 - 2 = 1 left; 3 owed to two players
    Call(flow, "Produce", int.Parse(num));
    Ok("the bank short, two owed: nobody gets that resource", Res(a, A)[0] == 1 && Res(a, B)[0] == 2);
    a.Remove("b:" + cs[2]); a["res:" + B] = R(0, 0, 0, 0, 0); a["res:" + s[2]] = R(17, 0, 0, 0, 0);   // 19 - 17 - 1 = 1 left
    a["b:" + cs[2]] = A + ":c";
    Call(flow, "Produce", int.Parse(num));
    Ok("the bank short, one player owed: they get what is left", Res(a, A)[0] == 2, V(a, "res:" + A));
}

// ==================================== a 7 ====================================
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1], C = s[2];
    Clean(game, a, s, A, "roll");
    a["res:" + B] = R(3, 3, 3, 0, 0);   // 9: gives back 4
    a["res:" + C] = R(2, 2, 2, 1, 0);   // 7: keeps them
    // the 7: a seeded roll is not reachable; do what a 7 does
    a["lastRoll"] = "3,4"; a["after"] = "main"; a["discardq"] = B; a["phase"] = "discard";
    Act(game, flow, B, "DiscardStep", "res", "0", "dir", "+");
    Act(game, flow, B, "DiscardCards");
    Ok("giving back: exactly half (rounded down) must be picked", V(a, "phase") == "discard" && Res(a, B).Sum() == 9);
    foreach (var r in new[] { "0", "1", "1", "2", "2" }) Act(game, flow, B, "DiscardStep", "res", r, "dir", "+");
    Ok("no more than half can be picked", V(a, "dsel:" + B) == "2,2,0,0,0", V(a, "dsel:" + B));
    Act(game, flow, B, "DiscardCards");
    Ok("given back; then the robber", Res(a, B).Sum() == 5 && V(a, "phase") == "robber" && V(a, "discardq") == "");
    int hex = Enumerable.Range(0, 19).First(i => i.ToString() != V(a, "robber"));
    Act(game, flow, A, "MoveRobber", "hex", V(a, "robber"));
    Ok("the robber must move", V(a, "phase") == "robber");
    a["b:" + HEXC[hex][0]] = B + ":s"; a["b:" + HEXC[hex][3]] = C + ":s";
    Act(game, flow, A, "MoveRobber", "hex", hex.ToString());
    Ok("two to rob: the player chooses", V(a, "phase") == "steal" && V(a, "stealopts").Split(',').OrderBy(x => x).SequenceEqual(new[] { B, C }.OrderBy(x => x)));
    Act(game, flow, A, "Steal", "victim", C);
    Ok("one card from the robbed, to the robber; then the turn goes on", Res(a, A).Sum() == 1 && Res(a, C).Sum() == 6 && V(a, "phase") == "main");
    int took = Array.IndexOf(Res(a, A), 1);
    Ok("the card is named to the two of them only", V(a, "stole:" + A) == took.ToString() && V(a, "lost:" + C) == took.ToString());
}

// ==================================== building ====================================
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1];
    Clean(game, a, s, A);
    string c0 = Inland();
    a["b:" + c0] = A + ":s";
    var path = Walk(c0, 5);
    a["res:" + A] = R(1, 0, 0, 0, 0);
    Act(game, flow, A, "BuildRoad", "edge", path[0]);
    Ok("a road without the brick: no", V(a, "r:" + path[0]) == "");
    a["res:" + A] = R(1, 0, 0, 1, 0);
    Act(game, flow, A, "BuildRoad", "edge", path[1]);
    Ok("a road not touching one's own: no", V(a, "r:" + path[1]) == "");
    Act(game, flow, A, "BuildRoad", "edge", path[0]);
    Ok("a road from one's settlement: wood + brick", V(a, "r:" + path[0]) == A && Res(a, A).Sum() == 0);
    a["res:" + A] = R(1, 1, 1, 1, 0);
    string c1 = Other(path[0], c0);
    Act(game, flow, A, "BuildSettlement", "corner", c1);
    Ok("a settlement next to another: no", V(a, "b:" + c1) == "");
    a["r:" + path[1]] = A;
    string c2 = Other(path[1], c1);
    Act(game, flow, A, "BuildSettlement", "corner", c2);
    Ok("two sides away on one's road: wood, sheep, wheat, brick", V(a, "b:" + c2) == A + ":s" && Res(a, A).Sum() == 0);
    a["res:" + A] = R(0, 0, 2, 0, 3);
    Act(game, flow, A, "BuildCity", "corner", c2);
    Ok("a city on one's settlement: 2 wheat, 3 ore", V(a, "b:" + c2) == A + ":c" && Res(a, A).Sum() == 0);
    a["b:" + CORNERS.First(c => V(a, "b:" + c) == "" && CADJ[c].All(n => V(a, "b:" + n) == ""))] = B + ":s";
    a["res:" + A] = R(0, 0, 2, 0, 3);
    var bs = CORNERS.First(c => V(a, "b:" + c) == B + ":s");
    Act(game, flow, A, "BuildCity", "corner", bs);
    Ok("not on another's settlement", V(a, "b:" + bs) == B + ":s");
    // the pieces' limits
    foreach (var c in CORNERS.Where(c => CHEX[c].Count == 1).Take(4)) a["b:" + c] = A + ":c";
    a["b:" + c0] = A + ":s";
    a["res:" + A] = R(0, 0, 2, 0, 3);
    Act(game, flow, A, "BuildCity", "corner", c0);
    Ok("no fifth city", V(a, "b:" + c0) == A + ":s");
    foreach (var e in EDGES.Where(e => V(a, "r:" + e) == "").Take(13)) a["r:" + e] = A;
    a["res:" + A] = R(1, 0, 0, 1, 0);
    Ok("no sixteenth road", !(bool)Call(flow, "MayRoad", A));
}

// ==================================== Longest Road, Largest Army ====================================
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1], C = s[2];
    Clean(game, a, s, A);
    string c0 = Inland();
    a["b:" + c0] = A + ":s";
    var path = Walk(c0, 6);
    for (int i = 0; i < 4; i++) a["r:" + path[i]] = A;
    a["res:" + A] = R(1, 0, 0, 1, 0);
    Act(game, flow, A, "BuildRoad", "edge", path[4]);
    Ok("5 roads in a row: Longest Road, 2 points", V(a, "lroadOwner") == A && VP(flow, A) == 3);
    // B builds 5 elsewhere: a tie - A keeps it
    var bc = CORNERS.Where(c => CHEX[c].Count < 3).First(c => Walk(c, 5).All(e => V(a, "r:" + e) == "" && !path.Contains(e)) && Walk(c, 5).All(e => !CEDGE[c0].Contains(e)));
    foreach (var e in Walk(bc, 5)) a["r:" + e] = B;
    Call(flow, "LongestRoad");
    Ok("a tie: the holder keeps it", V(a, "lroadOwner") == A);
    // a settlement of C cuts A's road in the middle: A has 2+2, B 5: B takes it
    string mid = Other(path[1], Other(path[0], c0));
    a["b:" + mid] = C + ":s";
    Call(flow, "LongestRoad");
    Ok("cut: the longest one now takes it", V(a, "lroadOwner") == B, V(a, "lroadOwner"));
    // B's road cut too, to under 5, while A is under 5: nobody
    var bp = Walk(bc, 5);
    a["b:" + Other(bp[1], Other(bp[0], bc))] = C + ":s";
    Call(flow, "LongestRoad");
    Ok("nobody with 5: nobody has it", V(a, "lroadOwner") == "");

    a["army:" + B] = "2"; a["dev:" + B] = R(1, 0, 0, 0, 0); SetTurn(game, B); a["phase"] = "main";
    Act(game, flow, B, "PlayDev", "kind", "0");
    Ok("a third Knight: Largest Army", V(a, "larmyOwner") == B && V(a, "phase") == "robber");
    a["army:" + C] = "2"; a["dev:" + C] = R(1, 0, 0, 0, 0); SetTurn(game, C); a["phase"] = "main"; a.Remove("devPlayed");
    Act(game, flow, C, "PlayDev", "kind", "0");
    Ok("three as many: the holder keeps it", V(a, "larmyOwner") == B);
    a["dev:" + C] = R(1, 0, 0, 0, 0); a["phase"] = "main"; a.Remove("devPlayed");
    Act(game, flow, C, "PlayDev", "kind", "0");
    Ok("more: it changes hands", V(a, "larmyOwner") == C);
}

// ==================================== development cards ====================================
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1], C = s[2];
    Clean(game, a, s, A);
    a["deck"] = "0,2,3,4,1";
    a["res:" + A] = R(0, 1, 1, 0, 1);
    Act(game, flow, A, "BuyDev");
    Ok("bought: sheep, wheat, ore; the card is new", V(a, "devnew:" + A) == R(1, 0, 0, 0, 0) && Res(a, A).Sum() == 0 && V(a, "deck") == "2,3,4,1");
    Act(game, flow, A, "PlayDev", "kind", "0");
    Ok("not playable the turn it is bought", V(a, "phase") == "main" && V(a, "devnew:" + A) == R(1, 0, 0, 0, 0));
    Act(game, flow, A, "EndTurn");
    Ok("at the end of the turn it becomes playable", V(a, "dev:" + A) == R(1, 0, 0, 0, 0) && Turn(game) == B);
    SetTurn(game, A); a["phase"] = "roll";
    Act(game, flow, A, "PlayDev", "kind", "0");
    Ok("a Knight before the roll: the robber, then back to the roll", V(a, "phase") == "robber" && V(a, "after") == "roll");
    int hex = Enumerable.Range(0, 19).First(i => i.ToString() != V(a, "robber"));
    Act(game, flow, A, "MoveRobber", "hex", hex.ToString());
    Ok("...and the roll is next", V(a, "phase") == "roll");
    a["phase"] = "main"; a["dev:" + A] = R(0, 0, 1, 1, 1);
    Act(game, flow, A, "PlayDev", "kind", "2");
    Ok("one card a turn", V(a, "phase") == "main" && V(a, "dev:" + A) == R(0, 0, 1, 1, 1));
    a.Remove("devPlayed");
    string c0 = Inland(); a["b:" + c0] = A + ":s";
    Act(game, flow, A, "PlayDev", "kind", "2");
    Ok("Road Building: two roads free", V(a, "phase") == "freeroad" && V(a, "freeroads") == "2");
    var path = Walk(c0, 2);
    Act(game, flow, A, "BuildRoad", "edge", path[0]); Act(game, flow, A, "BuildRoad", "edge", path[1]);
    Ok("...laid, for nothing; the turn goes on", V(a, "r:" + path[0]) == A && V(a, "r:" + path[1]) == A && V(a, "phase") == "main" && Res(a, A).Sum() == 0);
    a.Remove("devPlayed");
    a["res:" + B] = R(0, 0, 0, 0, 19);   // no ore left in the bank
    Act(game, flow, A, "PlayDev", "kind", "3");
    Act(game, flow, A, "PickYop", "res", "4");
    Ok("Year of Plenty: not what the bank does not have", V(a, "phase") == "yop" && Res(a, A)[4] == 0);
    Act(game, flow, A, "PickYop", "res", "1"); Act(game, flow, A, "PickYop", "res", "1");
    Ok("...two cards from the bank", Res(a, A)[1] == 2 && V(a, "phase") == "main");
    a.Remove("devPlayed");
    a["res:" + B] = R(0, 3, 0, 0, 0); a["res:" + C] = R(1, 2, 0, 0, 0);
    Act(game, flow, A, "PlayDev", "kind", "4");
    Act(game, flow, A, "PickMono", "res", "1");
    Ok("Monopoly: everyone's cards of that resource", Res(a, A)[1] == 7 && Res(a, B)[1] == 0 && Res(a, C).SequenceEqual(new[] { 1, 0, 0, 0, 0 }));
}

// ==================================== the bank, the harbours, a trade between players ====================================
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1], C = s[2];
    Clean(game, a, s, A);
    void Draft(string side, int[] v) => a[side + ":" + A] = R(v);
    a["res:" + A] = R(4, 0, 0, 0, 0);
    Draft("tg", new[] { 3, 0, 0, 0, 0 }); Draft("tw", new[] { 0, 0, 0, 0, 1 });
    Act(game, flow, A, "BankTrade");
    Ok("no harbour: 3 for 1 is refused", Res(a, A)[0] == 4);
    Draft("tg", new[] { 4, 0, 0, 0, 0 });
    Act(game, flow, A, "BankTrade");
    Ok("4 for 1", Res(a, A).SequenceEqual(new[] { 0, 0, 0, 0, 1 }));
    int any = Enumerable.Range(0, 9).First(i => V(a, "port:" + i) == "any");
    a["b:" + PORTS[any].Item1] = A + ":s";
    a["res:" + A] = R(3, 0, 0, 0, 0); Draft("tg", new[] { 3, 0, 0, 0, 0 }); Draft("tw", new[] { 0, 1, 0, 0, 0 });
    Act(game, flow, A, "BankTrade");
    Ok("a 3:1 harbour: 3 for 1", Res(a, A)[1] == 1 && Res(a, A)[0] == 0);
    int two = Enumerable.Range(0, 9).First(i => V(a, "port:" + i) == "brick");
    a["b:" + PORTS[two].Item2] = A + ":s";
    a["res:" + A] = R(0, 0, 0, 4, 0); Draft("tg", new[] { 0, 0, 0, 4, 0 }); Draft("tw", new[] { 1, 0, 1, 0, 0 });
    Act(game, flow, A, "BankTrade");
    Ok("a brick 2:1 harbour: 4 brick for 2 cards", Res(a, A).SequenceEqual(new[] { 1, 0, 1, 0, 0 }), V(a, "res:" + A));
    // between players
    a["res:" + A] = R(2, 0, 0, 0, 0); a["res:" + B] = R(0, 0, 0, 0, 1); a["res:" + C] = R(0, 0, 0, 0, 1);
    Act(game, flow, A, "TradeStep", "side", "g", "res", "0", "dir", "+");
    Act(game, flow, A, "TradeStep", "side", "g", "res", "0", "dir", "+");
    Act(game, flow, A, "TradeStep", "side", "g", "res", "0", "dir", "+");
    Act(game, flow, A, "TradeStep", "side", "w", "res", "4", "dir", "+");
    Ok("putting a trade together: no more given than held", V(a, "tg:" + A) == R(2, 0, 0, 0, 0) && V(a, "tw:" + A) == R(0, 0, 0, 0, 1));
    Act(game, flow, A, "OfferTrade");
    Ok("offered to the others", V(a, "offer") == A);
    Act(game, flow, B, "AnswerTrade", "yes", "0"); Act(game, flow, C, "AnswerTrade", "yes", "1");
    Act(game, flow, A, "TradeWith", "seat", B);
    Ok("not with one who said no", Res(a, A)[0] == 2 && V(a, "offer") == A);
    Act(game, flow, A, "TradeWith", "seat", C);
    Ok("with one who said yes: the cards change hands, the offer is over", Res(a, A).SequenceEqual(new[] { 0, 0, 0, 0, 1 }) && Res(a, C).SequenceEqual(new[] { 2, 0, 0, 0, 0 }) && V(a, "offer") == "");
    a["res:" + A] = R(1, 0, 0, 0, 0); Draft("tg", new[] { 1, 0, 0, 0, 0 }); Draft("tw", new[] { 0, 0, 0, 0, 1 }); a["res:" + B] = R(0, 0, 0, 0, 0);
    Act(game, flow, A, "OfferTrade");
    Act(game, flow, B, "AnswerTrade", "yes", "1");
    Ok("a yes from one who does not hold what is asked: refused", V(a, "tans:" + B) == "");
}

// ==================================== winning; undo; what each sees ====================================
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1];
    Clean(game, a, s, A);
    foreach (var c in CORNERS.Where(c => CHEX[c].Count == 1).Take(4)) a["b:" + c] = A + ":c";   // 8 points
    a["devnew:" + A] = R(0, 1, 0, 0, 0);                                                          // 9
    a["deck"] = "1"; a["res:" + A] = R(0, 1, 1, 0, 1);
    Act(game, flow, A, "BuyDev");
    Ok("10 points in one's own turn (a point card bought): the game is won", V(a, "over") == "1" && V(a, "winnerIds") == A && VP(flow, A) == 10);
}
{
    var (game, flow, s, a) = NewGame(3);
    string A = s[0], B = s[1];
    Clean(game, a, s, A);
    string c0 = Inland(); a["b:" + c0] = A + ":s";
    a["res:" + A] = R(1, 0, 0, 1, 0);
    var e = CEDGE[c0][0];
    Act(game, flow, A, "BuildRoad", "edge", e);
    Ok("a road built: one step to undo (the e2e takes it back)", V(a, "steps:" + A) == "1");
    a["phase"] = "roll";
    Act(game, flow, A, "RollDice");
    Ok("a roll leaves nothing to undo", V(a, "steps:" + A) == "");

    // what each sees
    var view = tGame.GetMethod("DeepCopy")!.Invoke(game, null)!;
    tFlow.GetMethod("RedactFor")!.Invoke(flow, new object[] { view, "user1" });
    var va = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(view)!;
    Ok("B sees their own cards, not A's; nobody sees the deck", va.ContainsKey("res:" + B) && va.ContainsKey("dev:" + B) && !va.ContainsKey("res:" + A) && !va.ContainsKey("dev:" + A) && !va.ContainsKey("devnew:" + A) && !va.ContainsKey("deck"));
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
