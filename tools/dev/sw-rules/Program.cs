// Small World's rules, checked on the built server (bin/Debug/net11.0/MG.Server.dll) in set-up positions - the ones a
// game over the API cannot bring about at will: the start, picking a combo (its price and the coins on it), what a
// conquest costs, where a race may enter, defeat and retreat (Elves lose none; nowhere to go back to), the die, readying
// the troops, Amazons, Skeletons, decline (Ghouls, Spirit, Stout), Sorcerers, Halflings, Trolls, the Dragon, Berserk,
// heroes, encampments, fortresses, Diplomat, the score of every race and power that scores, the last round and the tie
// broken by tokens on the board.
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
Directory.SetCurrentDirectory(repo);   // the flow reads GameContent/games/smallworld/regions_N.json from here
var asm = Assembly.LoadFrom(Path.Combine(repo, "bin/Debug/net11.0/MG.Server.dll"));
Type T(string n) => asm.GetType(n)!;
var tGame = T("MG.Server.Entities.GameData");
var tPlayer = T("MG.Server.Entities.PlayerData");
var tFlow = T("MG.Server.GameFlows.SmallWorldGameFlow");
var tAct = T("MG.Server.Controllers.ExecuteActionData");
const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}

// ---- a game, its seats and its board ----
(object game, object flow, List<string> s, IDictionary<string, string> a, List<Rg> map) NewGame(int n)
{
    var game = Activator.CreateInstance(tGame)!;
    var flow = Activator.CreateInstance(tFlow, game)!;
    ((Task)tFlow.GetMethod("RunCreateFlow")!.Invoke(flow, null)!).Wait();
    var players = ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().ToList();
    foreach (var p in players.Take(n)) tPlayer.GetProperty("Type")!.SetValue(p, "HUMAN");
    ((Task)tFlow.GetMethod("StartGame", ANY)!.Invoke(flow, null)!).Wait();
    var a = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(game)!;
    var m = tFlow.GetProperty("Map", ANY)!.GetValue(flow)!;
    var map = ((IEnumerable)m.GetType().GetProperty("regions")!.GetValue(m)!).Cast<object>().Select(r => new Rg(r)).ToList();
    return (game, flow, players.Take(n).Select(p => (string)tPlayer.GetProperty("Id")!.GetValue(p)!).ToList(), a, map);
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
int MaxRounds(object flow) => (int)tFlow.GetProperty("MaxRounds", ANY)!.GetValue(flow)!;
int Cost(object flow, string seat, Rg r) => (int)Call(flow, "Cost", seat, r.raw, false);
int Need(object flow, string seat, Rg r) => (int)Call(flow, "Need", seat, r.raw, false);
bool Can(object flow, string seat, Rg r, bool ghoul = false) => (bool)Call(flow, "CanConquer", seat, r.raw, ghoul);
bool DieHelps(object flow, string seat, Rg r) => (bool)Call(flow, "DieMayHelp", seat, r.raw, false);
int Score(object flow, string seat) => (int)Call(flow, "Score", seat);
int N(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) && int.TryParse(v, out var x) ? x : 0;
string V(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v : "";

// a clean board: no Lost Tribes, no one anywhere
void Clean(IDictionary<string, string> a)
{
    foreach (var k in a.Keys.Where(k => new[] { "lt:", "own:", "tok:", "dwn:", "dtk:", "drc:", "lair:", "fort:", "enc:", "hole:", "hero:" }.Any(k.StartsWith)).ToList()) a.Remove(k);
}
// the seat on turn, with a combo and a hand, in a phase
void Play(object game, IDictionary<string, string> a, string seat, string race, string power, int hand, string phase = "conquer")
{
    a["race:" + seat] = race; a["power:" + seat] = power; a["hand:" + seat] = hand.ToString(); a["phase"] = phase;
    SetTurn(game, seat);
}
void Hold(IDictionary<string, string> a, string seat, Rg r, int tokens) { a["own:" + r.id] = seat; a["tok:" + r.id] = tokens.ToString(); }
bool Plain(Rg r) => r.terrain != "WATER" && r.terrain != "MOUNTAIN" && !r.symbols.Contains("CAVERN");
Rg ById(List<Rg> map, int id) => map.First(m => m.id == id);
// two land regions side by side, the first on the board's edge
(Rg, Rg) Pair(List<Rg> map, Func<Rg, bool> first, Func<Rg, bool> second)
{
    foreach (var x in map.Where(r => r.isBorder && first(r)))
        foreach (var y in x.adj.Select(i => ById(map, i)).Where(second))
            return (x, y);
    throw new Exception("no such pair on the map");
}
// a plain region that is none of these
Rg Other(List<Rg> map, params Rg[] not) => map.First(r => Plain(r) && not.All(n => n.id != r.id) && not.All(n => !n.adj.Contains(r.id)));

// ==================================== the start ====================================
{
    var (game, flow, s, a, map) = NewGame(3);
    Ok("3 players: the 3-player board, round 1 of 10", V(a, "map") == "3" && V(a, "round") == "1" && MaxRounds(flow) == 10);
    Ok("5 coins each, nothing on the board", s.All(x => N(a, "coins:" + x) == 5) && s.All(x => (int)Call(flow, "TokensOnBoard", x) == 0));
    Ok("6 combos in the queue, no coins on them; 8 races and 14 powers left in the decks",
        V(a, "cq").Split(',').Length == 6 && V(a, "cqc") == "0,0,0,0,0,0" && V(a, "rdeck").Split(',').Length == 8 && V(a, "pdeck").Split(',').Length == 14);
    var tribes = map.Where(r => r.symbols.Contains("TRIBE") && r.terrain != "WATER").ToList();
    Ok("a Lost Tribe on every marked land region", tribes.Count > 0 && tribes.All(r => V(a, "lt:" + r.id) == "1"), tribes.Count.ToString());
    Ok("the first player picks", Turn(game) == s[0] && V(a, "phase") == "pick");
    Ok("a 4-player game is 9 rounds, a 5-player game 8", MaxRounds(NewGame(4).flow) == 9 && MaxRounds(NewGame(5).flow) == 8);
}

// ==================================== picking a combo ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    a["cq"] = "humans|alchemist,ratmen|merchant,amazons|forest,elves|hill,orcs|swamp,trolls|wealthy";
    a["cqc"] = "0,0,0,0,0,0";
    a["coins:" + s[0]] = "1";
    Act(game, flow, s[0], "PickCombo", "idx", "2");
    Ok("a combo that costs more than the purse cannot be taken", V(a, "race:" + s[0]) == "" && V(a, "phase") == "pick");
    a["coins:" + s[0]] = "5";
    Act(game, flow, s[0], "PickCombo", "idx", "2");
    Ok("the third combo costs 2: a coin on each one skipped", N(a, "coins:" + s[0]) == 3 && V(a, "cqc").StartsWith("1,1,"), V(a, "cqc"));
    Ok("Amazons + Forest: 6 + 4 tokens, and +4 for conquest", V(a, "race:" + s[0]) == "amazons" && V(a, "power:" + s[0]) == "forest" && N(a, "hand:" + s[0]) == 14, V(a, "hand:" + s[0]));
    Ok("the queue is six again; the player conquers", V(a, "cq").Split(',').Length == 6 && V(a, "phase") == "conquer");
    a["phase"] = "pick"; SetTurn(game, s[1]);
    Act(game, flow, s[1], "PickCombo", "idx", "0");
    Ok("the coins on a combo go to whoever takes it", N(a, "coins:" + s[1]) == 6 && V(a, "race:" + s[1]) == "humans", V(a, "coins:" + s[1]));
    Act(game, flow, s[1], "GoIntoDecline");
    Ok("no decline in the turn the combo was taken", V(a, "race:" + s[1]) == "humans");
}

// ==================================== what a conquest costs; where a race may go ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    Play(game, a, A, "ratmen", "alchemist", 8);
    var plain = map.First(r => r.isBorder && Plain(r));
    Ok("an empty region: 2", Cost(flow, A, plain) == 2);
    a["lt:" + plain.id] = "1";
    Ok("a Lost Tribe: +1", Cost(flow, A, plain) == 3);
    a.Remove("lt:" + plain.id);
    Ok("a mountain: +1", Cost(flow, A, map.First(r => r.terrain == "MOUNTAIN")) == 3);
    a["enc:" + plain.id] = "2"; a["fort:" + plain.id] = "1"; a["lair:" + plain.id] = "1";
    Ok("encampments, a fortress and a lair: +1 each", Cost(flow, A, plain) == 6);
    a.Remove("enc:" + plain.id); a.Remove("fort:" + plain.id); a.Remove("lair:" + plain.id);
    a["power:" + A] = "commando";
    Ok("Commando: -1", Cost(flow, A, plain) == 1);
    a["power:" + A] = "mounted";
    Ok("Mounted: -1 on Farmland and Hills", Cost(flow, A, map.First(r => r.terrain == "FARM" || r.terrain == "HILL")) == 1);
    a["power:" + A] = "alchemist";
    var inland = map.First(r => !r.isBorder && Plain(r));
    Ok("a race enters on the board's edge only", Can(flow, A, plain) && !Can(flow, A, inland));
    a["race:" + A] = "halflings";
    Ok("Halflings enter anywhere", Can(flow, A, inland));
    a["race:" + A] = "ratmen"; a["power:" + A] = "flying";
    Ok("Flying: any land region", Can(flow, A, inland));
    var water = map.FirstOrDefault(r => r.terrain == "WATER" && r.isBorder) ?? map.First(r => r.terrain == "WATER");
    Ok("the water: not for Flying", !Can(flow, A, water));
    a["power:" + A] = "seafaring";
    Ok("Seafaring takes the water", Can(flow, A, water) || !water.isBorder);
    a["power:" + A] = "alchemist";
    Hold(a, A, plain, 2);
    var next = map.First(r => plain.adj.Contains(r.id) && r.terrain != "WATER");
    Ok("next to its own region; never its own", Can(flow, A, next) && !Can(flow, A, plain));
    a["race:" + A] = "tritons";
    var coast = map.First(r => Plain(r) && r.id != plain.id && r.adj.Any(i => ById(map, i).terrain == "WATER"));
    Ok("Tritons: -1 by the water", Cost(flow, A, coast) == 1);
    Clean(a);
    a["race:" + A] = "giants";
    var (m1, m2) = Pair(map, r => r.terrain == "MOUNTAIN", Plain);
    Ok("Giants: no less next to a Mountain of someone else", Cost(flow, A, m2) == 2);
    Hold(a, A, m1, 2);
    Ok("Giants: -1 next to their own Mountain", Cost(flow, A, m2) == 1);
    Clean(a);
    a["race:" + A] = "ratmen"; a["power:" + A] = "underworld";
    var caves = map.Where(r => r.symbols.Contains("CAVERN")).ToList();
    var far = caves.Skip(1).First(c => !caves[0].adj.Contains(c.id));
    Hold(a, A, caves[0], 2);
    Ok("Underworld: a cavern reaches every cavern, for 1 less", Can(flow, A, far) && Cost(flow, A, far) == 1 + (far.terrain == "MOUNTAIN" ? 1 : 0), far.id.ToString());
}

// ==================================== conquest, defeat, retreat ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    var far = Other(map, x, y);
    Play(game, a, A, "ratmen", "alchemist", 10);
    a["race:" + B] = "humans"; a["power:" + B] = "merchant";
    Hold(a, B, y, 3); Hold(a, B, far, 1);
    Act(game, flow, A, "Conquer", "rid", x.id.ToString());
    Ok("an empty region: 2 tokens in it, 2 out of hand", V(a, "own:" + x.id) == A && N(a, "tok:" + x.id) == 2 && N(a, "hand:" + A) == 8);
    Act(game, flow, A, "Conquer", "rid", y.id.ToString());
    Ok("a region of 3 takes 5; the defender loses one and has two to place back", V(a, "own:" + y.id) == A && N(a, "tok:" + y.id) == 5 && N(a, "ret:" + B) == 2, V(a, "ret:" + B));
    Ok("the defender is one this player attacked", V(a, "attacked:" + A) == B);
    Act(game, flow, A, "DoneConquering");
    Ok("Done conquering: the redeployment", V(a, "phase") == "redeploy");
    Act(game, flow, A, "TakeToken", "rid", y.id.ToString());
    Act(game, flow, A, "DropToken", "rid", x.id.ToString());
    Ok("a token moved from one region to another", N(a, "tok:" + y.id) == 4 && N(a, "tok:" + x.id) == 3);
    Act(game, flow, A, "TakeToken", "rid", x.id.ToString()); Act(game, flow, A, "TakeToken", "rid", x.id.ToString()); Act(game, flow, A, "TakeToken", "rid", x.id.ToString());
    Ok("one token always stays", N(a, "tok:" + x.id) == 1);
    Act(game, flow, A, "EndTurnAction");
    Ok("the hand goes onto the map, the turn is scored: 2 regions + Alchemist 2", N(a, "hand:" + A) == 0 && N(a, "coins:" + A) == 9 && N(a, "gain:" + A) == 4, V(a, "coins:" + A));
    Ok("then the defender places back what they lost", V(a, "phase") == "retreat" && V(a, "retq") == B);
    int before = N(a, "tok:" + x.id);
    Act(game, flow, A, "DropToken", "rid", x.id.ToString());
    Ok("the attacker places nothing now", V(a, "phase") == "retreat" && N(a, "tok:" + x.id) == before);
    Act(game, flow, B, "DropToken", "rid", far.id.ToString());
    Act(game, flow, B, "DropToken", "rid", far.id.ToString());
    Ok("placed back: the defender's turn, troops readied", Turn(game) == B && V(a, "phase") == "conquer" && N(a, "tok:" + far.id) == 1 && N(a, "hand:" + B) == 2, $"{V(a, "phase")} tok {V(a, "tok:" + far.id)} hand {V(a, "hand:" + B)}");
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    Play(game, a, A, "ratmen", "alchemist", 10);
    a["race:" + B] = "elves"; a["power:" + B] = "merchant";
    Hold(a, B, x, 3);
    Act(game, flow, A, "Conquer", "rid", x.id.ToString());
    Ok("Elves lose no token when beaten", N(a, "ret:" + B) == 3);
    Act(game, flow, A, "DoneConquering"); Act(game, flow, A, "EndTurnAction");
    Ok("nowhere to place them back: they come back in hand next turn", Turn(game) == B && V(a, "phase") == "conquer" && N(a, "hand:" + B) == 3, $"{V(a, "phase")} hand {V(a, "hand:" + B)}");
}

// ==================================== the die ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    var mount = map.First(r => r.isBorder && r.terrain == "MOUNTAIN");
    var plain = map.First(r => r.isBorder && Plain(r));
    Play(game, a, A, "ratmen", "alchemist", 1);
    Act(game, flow, A, "Conquer", "rid", mount.id.ToString());
    bool won = V(a, "own:" + mount.id) == A;
    Ok("1 token for a cost of 3: the die decides, and the conquests end", V(a, "died:" + A) == "1" && V(a, "phase") == "redeploy" && won == (N(a, "roll:" + A) >= 2), $"roll {V(a, "roll:" + A)} won {won}");
    Ok("a roll leaves nothing to undo", V(a, "steps:" + A) == "");
    Play(game, a, A, "ratmen", "alchemist", 1);
    a["lt:" + plain.id] = "1";
    Ok("one die a turn", !DieHelps(flow, A, plain));
    a.Remove("died:" + A);
    Ok("the die for one short", DieHelps(flow, A, plain));
    a["hand:" + A] = "0";
    Ok("no die with no token in hand", !DieHelps(flow, A, plain));
    a["hand:" + A] = "1"; a["power:" + A] = "berserk";
    Ok("Berserk has its own die", !DieHelps(flow, A, plain));
}

// ==================================== readying the troops; Amazons; Skeletons ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    var (x, y) = Pair(map, Plain, Plain);
    a["race:" + A] = "amazons"; a["power:" + A] = "alchemist"; a["hand:" + A] = "0";
    Hold(a, A, x, 3); Hold(a, A, y, 4);
    SetTurn(game, A);
    Call(flow, "StartTurn", A);
    Ok("readying: one token stays in each region, the rest come to hand; Amazons +4", N(a, "tok:" + x.id) == 1 && N(a, "tok:" + y.id) == 1 && N(a, "hand:" + A) == 9 && V(a, "phase") == "conquer", V(a, "hand:" + A));
    Act(game, flow, A, "DoneConquering");
    Ok("Amazons give their 4 back when the conquests end", N(a, "hand:" + A) == 5);
    a["race:" + A] = "skeletons"; a["phase"] = "conquer"; a["hand:" + A] = "0"; a["conqOcc:" + A] = "5";
    Act(game, flow, A, "DoneConquering");
    Ok("Skeletons: +1 token for every 2 occupied regions conquered", N(a, "hand:" + A) == 2);
}

// ==================================== decline: plain, Spirit, Ghouls, Stout ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    Play(game, a, A, "humans", "merchant", 3);
    Hold(a, A, x, 3); Hold(a, A, y, 2);
    Act(game, flow, A, "GoIntoDecline");
    Ok("decline: one token a region stays, in decline; no active race", V(a, "dwn:" + x.id) == A && N(a, "dtk:" + x.id) == 1 && V(a, "drc:" + y.id) == "humans" && V(a, "own:" + x.id) == "" && V(a, "race:" + A) == "");
    Ok("the decline turn scores the regions only, no bonus", N(a, "gain:" + A) == 2 && Turn(game) == B, V(a, "gain:" + A));
    var z = Other(map, x, y);
    Play(game, a, A, "orcs", "hill", 0);
    Hold(a, A, z, 2);
    Act(game, flow, A, "GoIntoDecline");
    Ok("a new decline: the race declined before leaves the board", V(a, "dwn:" + x.id) == "" && V(a, "drc:" + z.id) == "orcs" && V(a, "drace:" + A) == "orcs");
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    var (x, y) = Pair(map, Plain, Plain);
    var old = Other(map, x, y);
    Play(game, a, A, "humans", "spirit", 0);
    a["drace:" + A] = "orcs";
    a["dwn:" + old.id] = A; a["dtk:" + old.id] = "1"; a["drc:" + old.id] = "orcs";
    Hold(a, A, x, 2);
    Act(game, flow, A, "GoIntoDecline");
    Ok("Spirit: a second race in decline; the first stays", V(a, "drc:" + x.id) == "humans" && V(a, "drc:" + old.id) == "orcs" && V(a, "srace:" + A) == "humans");
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    Play(game, a, A, "ghouls", "merchant", 2);
    Hold(a, A, x, 3);
    Act(game, flow, A, "GoIntoDecline");
    Ok("Ghouls go into decline whole (their hand too)", N(a, "dtk:" + x.id) == 5 && V(a, "drc:" + x.id) == "ghouls");
    Play(game, a, B, "humans", "merchant", 0);
    Hold(a, B, Other(map, x, y), 1);
    Act(game, flow, B, "GoIntoDecline");
    Ok("next turn the Ghouls conquer first, readied", Turn(game) == A && V(a, "phase") == "ghoul" && N(a, "ghand:" + A) == 4 && N(a, "dtk:" + x.id) == 1, $"{V(a, "phase")} ghand {V(a, "ghand:" + A)}");
    Act(game, flow, A, "Conquer", "rid", y.id.ToString());
    Ok("a Ghoul conquest stays in decline, the Ghouls'", V(a, "dwn:" + y.id) == A && V(a, "drc:" + y.id) == "ghouls" && N(a, "dtk:" + y.id) == 2);
    Act(game, flow, A, "DoneConquering");
    Act(game, flow, A, "EndTurnAction");
    Ok("then the active race's part: with none, a combo to pick", V(a, "phase") == "pick" && N(a, "dtk:" + x.id) + N(a, "dtk:" + y.id) == 5);
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    var (x, y) = Pair(map, Plain, Plain);
    Play(game, a, A, "humans", "stout", 0, "redeploy");
    Hold(a, A, x, 2);
    Act(game, flow, A, "EndTurnAction", "decline", "1");
    Ok("Stout: scored as active, then in decline", N(a, "gain:" + A) == 1 + (x.terrain == "FARM" ? 1 : 0) && V(a, "drc:" + x.id) == "humans" && V(a, "race:" + A) == "");
}

// ==================================== the races and powers that act ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    var w = map.First(r => Plain(r) && r.id != x.id && r.id != y.id && (x.adj.Contains(r.id) || y.adj.Contains(r.id)));
    Play(game, a, A, "sorcerers", "merchant", 5);
    a["race:" + B] = "humans"; a["power:" + B] = "alchemist";
    Hold(a, A, x, 2); Hold(a, B, y, 1); Hold(a, B, w, 1);
    Act(game, flow, A, "Convert", "rid", y.id.ToString());
    Ok("Sorcerers turn a lone token next to them into theirs, free; the defender loses it", V(a, "own:" + y.id) == A && N(a, "tok:" + y.id) == 1 && N(a, "hand:" + A) == 5 && N(a, "ret:" + B) == 0);
    Act(game, flow, A, "Convert", "rid", w.id.ToString());
    Ok("once a turn for each opponent", V(a, "own:" + w.id) == B);
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    Play(game, a, A, "halflings", "merchant", 12);
    var first = map.First(r => !r.isBorder && Plain(r));
    Act(game, flow, A, "Conquer", "rid", first.id.ToString());
    var second = first.adj.Select(i => ById(map, i)).First(r => r.terrain != "WATER");
    Act(game, flow, A, "Conquer", "rid", second.id.ToString());
    var third = map.First(r => r.terrain != "WATER" && V(a, "own:" + r.id) == "" && (first.adj.Contains(r.id) || second.adj.Contains(r.id)));
    Act(game, flow, A, "Conquer", "rid", third.id.ToString());
    Ok("Halflings: holes in their first two regions only", V(a, "hole:" + first.id) == A && V(a, "hole:" + second.id) == A && V(a, "own:" + third.id) == A && V(a, "hole:" + third.id) == "");
    Play(game, a, B, "ratmen", "flying", 10);
    Ok("a hole makes a region immune", !Can(flow, B, first) && Can(flow, B, third));
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    Play(game, a, A, "trolls", "dragonmaster", 3);
    a["race:" + B] = "humans"; a["power:" + B] = "alchemist";
    Hold(a, B, x, 5);
    Act(game, flow, A, "Dragon", "rid", x.id.ToString());
    Ok("the Dragon takes a region of 5 with 1 token", V(a, "own:" + x.id) == A && N(a, "tok:" + x.id) == 1 && N(a, "hand:" + A) == 2 && V(a, "dragon:" + A) == x.id.ToString());
    Ok("Trolls leave a lair where they conquer", V(a, "lair:" + x.id) == "1");
    Act(game, flow, A, "Dragon", "rid", y.id.ToString());
    Ok("one dragon a turn", V(a, "own:" + y.id) == "");
    Play(game, a, B, "ratmen", "flying", 10);
    Ok("the dragon's region is immune", !Can(flow, B, x));
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    var x = map.First(r => r.isBorder && Plain(r));
    Play(game, a, A, "ratmen", "berserk", 10);
    Act(game, flow, A, "RollBerserk");
    int roll = N(a, "roll:" + A);
    Ok("Berserk: the roll comes off the next conquest", V(a, "bers:" + A) != "" && Need(flow, A, x) == Math.Max(1, 2 - roll));
    Act(game, flow, A, "RollBerserk");
    Ok("one roll until it is used", N(a, "roll:" + A) == roll);
    Act(game, flow, A, "Conquer", "rid", x.id.ToString());
    Ok("used by the conquest", V(a, "bers:" + A) == "" && N(a, "hand:" + A) == 10 - Math.Max(1, 2 - roll));
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    var z = Other(map, x, y);
    Play(game, a, A, "humans", "heroic", 0, "redeploy");
    Hold(a, A, x, 1); Hold(a, A, y, 3); Hold(a, A, z, 2);
    Act(game, flow, A, "Hero", "rid", x.id.ToString());
    Act(game, flow, A, "EndTurnAction");
    Ok("Heroic: two heroes; the one not placed goes to the strongest region", V(a, "hero:" + x.id) == A && V(a, "hero:" + y.id) == A && V(a, "hero:" + z.id) == "");
    Play(game, a, B, "ratmen", "flying", 10);
    Ok("a hero's region is immune", !Can(flow, B, x) && Can(flow, B, z));
}
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    var (x, y) = Pair(map, Plain, Plain);
    Play(game, a, A, "ratmen", "bivouacking", 0, "redeploy");
    Hold(a, A, x, 1); Hold(a, A, y, 1);
    for (int i = 0; i < 6; i++) Act(game, flow, A, "Camp", "rid", x.id.ToString(), "dir", "+");
    Ok("Bivouacking: five encampments in all", N(a, "enc:" + x.id) == 5);
    Act(game, flow, A, "Camp", "rid", x.id.ToString(), "dir", "-");
    Act(game, flow, A, "Camp", "rid", y.id.ToString(), "dir", "+");
    Ok("moved from region to region", N(a, "enc:" + x.id) == 4 && N(a, "enc:" + y.id) == 1);
    a["power:" + A] = "fortified";
    Act(game, flow, A, "Fort", "rid", x.id.ToString());
    Act(game, flow, A, "Fort", "rid", y.id.ToString());
    Ok("Fortified: one fortress a turn", V(a, "fort:" + x.id) == "1" && V(a, "fort:" + y.id) == "");
    Ok("Fortified: +1 coin a fortress", Score(flow, A) == 3);
}
{
    var (game, flow, s, a, map) = NewGame(3);
    Clean(a);
    string A = s[0], B = s[1], C = s[2];
    var (x, y) = Pair(map, Plain, Plain);
    var z = map.First(r => r.isBorder && Plain(r) && r.id != x.id && r.id != y.id);
    Play(game, a, A, "humans", "diplomat", 5);
    a["race:" + B] = "ratmen"; a["power:" + B] = "alchemist";
    Hold(a, A, y, 2); Hold(a, B, x, 1);
    Act(game, flow, A, "Conquer", "rid", x.id.ToString());
    Act(game, flow, A, "DoneConquering");
    Act(game, flow, A, "EndTurnAction");
    Ok("Diplomat: at the end of the turn, an ally to name", V(a, "phase") == "diplomat");
    Act(game, flow, A, "ChooseAlly", "seat", B);
    Ok("not one attacked this turn", V(a, "phase") == "diplomat" && V(a, "ally:" + A) == "");
    Act(game, flow, A, "ChooseAlly", "seat", C);
    Ok("the ally is named; the turn goes on", V(a, "ally:" + A) == C && V(a, "phase") != "diplomat");
    Play(game, a, C, "ratmen", "flying", 10);
    Ok("the ally may not attack the Diplomat's race", !Can(flow, C, y) && Can(flow, C, z));
}

// ==================================== the score ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0];
    Play(game, a, A, "humans", "merchant", 0);
    var farms = map.Where(r => r.terrain == "FARM").Take(2).ToList();
    var forest = map.First(r => r.terrain == "FOREST");
    foreach (var r in farms.Append(forest)) Hold(a, A, r, 1);
    Ok("Humans: +1 a Farmland; Merchant: +1 a region", Score(flow, A) == 3 + 2 + 3);
    a["race:" + A] = "ratmen"; a["power:" + A] = "forest";
    Ok("Forest: +1 a Forest", Score(flow, A) == 4);
    a["power:" + A] = "alchemist";
    Ok("Alchemist: +2", Score(flow, A) == 5);
    a["power:" + A] = "wealthy";
    bool notPicked = Score(flow, A) == 3;
    a["picked:" + A] = "1";
    Ok("Wealthy: +7 in the turn it was taken only", notPicked && Score(flow, A) == 10);
    Clean(a); a.Remove("picked:" + A);
    var mines = map.Where(r => r.symbols.Contains("MINE")).Take(2).ToList();
    Play(game, a, A, "dwarves", "alchemist", 0);
    Hold(a, A, mines[0], 1);
    a["dwn:" + mines[1].id] = A; a["dtk:" + mines[1].id] = "1"; a["drc:" + mines[1].id] = "dwarves";
    Ok("Dwarves: +1 a Mine, in decline too", Score(flow, A) == 2 + 2 + 2);
    Clean(a);
    var magic = map.First(r => r.symbols.Contains("MAGIC"));
    Play(game, a, A, "wizards", "alchemist", 0);
    Hold(a, A, magic, 1);
    Ok("Wizards: +1 a Magic source", Score(flow, A) == 1 + 1 + 2);
    a["race:" + A] = "orcs"; a["power:" + A] = "pillaging"; a["conqOcc:" + A] = "2";
    Ok("Orcs and Pillaging: +1 each for an occupied region conquered", Score(flow, A) == 1 + 2 + 2);
    a["race:" + A] = "ratmen"; a["power:" + A] = "hill"; Clean(a);
    var hill = map.First(r => r.terrain == "HILL"); Hold(a, A, hill, 1);
    var swamp = map.First(r => r.terrain == "SWAMP"); Hold(a, A, swamp, 1);
    Ok("Hill: +1 a Hill", Score(flow, A) == 3);
    a["power:" + A] = "swamp";
    Ok("Swamp: +1 a Swamp", Score(flow, A) == 3);
}

// ==================================== the end ====================================
{
    var (game, flow, s, a, map) = NewGame(2);
    Clean(a);
    string A = s[0], B = s[1];
    var (x, y) = Pair(map, Plain, Plain);
    a["round"] = "10";
    a["coins:" + A] = "41"; a["coins:" + B] = "41";
    a["race:" + A] = "humans"; a["power:" + A] = "alchemist";
    Hold(a, A, x, 3);
    Play(game, a, B, "ratmen", "merchant", 0, "redeploy");
    Act(game, flow, B, "EndTurnAction");
    Ok("the last player of the last round: the game is over", V(a, "over") == "1" && V(a, "phase") == "over");
    Ok("a tie on coins goes to most tokens on the board", V(a, "winnerIds") == A, $"coins {V(a, "coins:" + A)}/{V(a, "coins:" + B)} winners {V(a, "winnerIds")}");
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

record Rg(object raw)
{
    static T G<T>(object o, string p) => (T)o.GetType().GetProperty(p)!.GetValue(o)!;
    public int id => G<int>(raw, "id");
    public string terrain => G<string>(raw, "terrain");
    public List<string> symbols => G<List<string>>(raw, "symbols");
    public List<int> adj => G<List<int>>(raw, "adj");
    public bool isBorder => G<bool>(raw, "isBorder");
}
