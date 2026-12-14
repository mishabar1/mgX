// Splendor's rules, checked on the built server (bin/Debug/net11.0/MG.Server.dll) in set-up positions - the ones a
// game over the API cannot bring about at will: three different gems (or fewer when the bank has fewer colours), two
// of one only from four, giving back over ten, buying with gold, reserving (a row's card with a gold; never a fourth),
// a noble that comes by itself, two nobles and the player's choice, passing only when nothing can be done, the last
// round, and the tie broken by fewer cards.
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var dll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../bin/Debug/net11.0/MG.Server.dll"));
var asm = Assembly.LoadFrom(dll);
Type T(string n) => asm.GetType(n)!;
var tGame = T("MG.Server.Entities.GameData");
var tPlayer = T("MG.Server.Entities.PlayerData");
var tFlow = T("MG.Server.GameFlows.SplendorGameFlow");
var tAct = T("MG.Server.Controllers.ExecuteActionData");
const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}

// a game of n people, started
(object game, object flow, List<object> seats, IDictionary<string, string> a) NewGame(int n)
{
    var game = Activator.CreateInstance(tGame)!;
    var flow = Activator.CreateInstance(tFlow, game)!;
    ((Task)tFlow.GetMethod("RunCreateFlow")!.Invoke(flow, null)!).Wait();
    var players = ((IEnumerable)tGame.GetProperty("Players")!.GetValue(game)!).Cast<object>().ToList();
    var seats = players.Take(n).ToList();
    foreach (var p in seats) tPlayer.GetProperty("Type")!.SetValue(p, "HUMAN");
    ((Task)tFlow.GetMethod("StartGame", ANY)!.Invoke(flow, null)!).Wait();
    var a = (IDictionary<string, string>)tGame.GetProperty("Attributes")!.GetValue(game)!;
    return (game, flow, seats, a);
}
string Id(object seat) => (string)tPlayer.GetProperty("Id")!.GetValue(seat)!;
string Turn(object game) => (string)tGame.GetProperty("CurrentTurnId")!.GetValue(game)!;
void Act(object flow, object seat, string action, params string[] kv)
{
    var d = Activator.CreateInstance(tAct)!;
    tAct.GetProperty("Player")!.SetValue(d, seat);
    var args = new Dictionary<string, string>();
    for (int i = 0; i + 1 < kv.Length; i += 2) args[kv[i]] = kv[i + 1];
    tAct.GetProperty("args")!.SetValue(d, args);
    ((Task)tFlow.GetMethod(action)!.Invoke(flow, new[] { d })!).Wait();
}
void Take(object flow, object seat, params string[] colours)
{
    foreach (var c in colours) Act(flow, seat, "PickGem", "color", c);
    Act(flow, seat, "TakeGems");
}
// a card of a tier that fits (its cost e,s,r,d,o and its points), from the static card list
string CardWith(IDictionary<string, string> a, int tier, Func<int[], int, bool> fits)
    => a.Keys.Where(k => k.StartsWith("card:k" + tier + "_")).Select(k => k.Substring(5))
        .First(id => { var p = a["card:" + id].Split(':'); return fits(p[3].Split('#').Select(int.Parse).ToArray(), int.Parse(p[2])); });
string[] L(IDictionary<string, string> a, string k) => a.TryGetValue(k, out var v) ? v.Split(',', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
// put a card in a slot of its row - taken out of wherever else it was (its pile, another slot): it is one card
void Slot(IDictionary<string, string> a, int tier, int slot, string card)
{
    a["deck" + tier] = string.Join(",", L(a, "deck" + tier).Where(x => x != card));
    var r = L(a, "row" + tier);
    for (int i = 0; i < r.Length; i++) if (r[i] == card) r[i] = L(a, "deck" + tier).Last();
    r[slot] = card;
    a["row" + tier] = string.Join(",", r);
}

// ---- taking gems ----
{
    var (game, flow, s, a) = NewGame(2);
    string A = Id(s[0]), B = Id(s[1]);
    Ok("two players: 4 gems of each colour and 5 gold in the bank", a["bank"] == "4#4#4#4#4#5", a["bank"]);
    Take(flow, s[0], "e", "s");
    Ok("two different gems cannot be taken while the bank has three colours", Turn(game) == A && a["tok:" + A] == "0#0#0#0#0#0");
    Take(flow, s[0], "r");
    Ok("three different: taken, the turn passes", a["tok:" + A] == "1#1#1#0#0#0" && a["bank"] == "3#3#3#4#4#5" && Turn(game) == B, a["tok:" + A]);
    Act(flow, s[1], "PickGem", "color", "e"); Act(flow, s[1], "PickGem", "color", "e");
    Ok("the same colour again from a pile of three puts it back", L(a, "pending:" + B).Length == 0);
    Take(flow, s[1], "d", "d");
    Ok("two of one colour from a pile of four", a["tok:" + B] == "0#0#0#2#0#0" && Turn(game) == A, a["tok:" + B]);
    a["bank"] = "0#0#2#3#0#5";
    Take(flow, s[0], "r");
    Ok("with two colours left, one is not enough", Turn(game) == A);
    Take(flow, s[0], "d");
    Ok("with two colours left, two different are", a["tok:" + A] == "1#1#2#1#0#0" && Turn(game) == B, a["tok:" + A]);
}

// ---- over ten ----
{
    var (game, flow, s, a) = NewGame(2);
    string A = Id(s[0]);
    a["tok:" + A] = "3#3#3#0#0#1";
    Take(flow, s[0], "d", "o", "e");
    Ok("over ten gems: the player gives back before the turn passes", a["phase"] == "discard" && Turn(game) == A, a["phase"]);
    Act(flow, s[0], "ReturnGem", "color", "s"); Act(flow, s[0], "ReturnGem", "color", "s");
    Ok("still eleven: still giving back", a["phase"] == "discard" && Turn(game) == A);
    Act(flow, s[0], "ReturnGem", "color", "g");
    Ok("down to ten, gems of their choice (gold too): the turn passes", a["phase"] == "play" && Turn(game) != A && a["tok:" + A] == "4#1#3#1#1#0", a["tok:" + A]);
}

// ---- buying, reserving ----
{
    var (game, flow, s, a) = NewGame(2);
    string A = Id(s[0]), B = Id(s[1]);
    string card = CardWith(a, 1, (c, p) => c.Sum() == 3 && c.Count(x => x > 0) == 1);
    Slot(a, 1, 0, card);
    string next = L(a, "deck1")[0];
    a["tok:" + A] = "0#0#0#0#0#3";
    Act(flow, s[0], "Buy", "card", card);
    Ok("gold pays for any colour: the card is bought, its colour counts, the gold goes back", a["bon:" + A].Split('#').Select(int.Parse).Sum() == 1
       && a["tok:" + A] == "0#0#0#0#0#0" && a["bank"].EndsWith("#8") && a["nc:" + A] == "1" && Turn(game) == B, $"{a["bon:" + A]} {a["tok:" + A]} {a["bank"]}");
    Ok("the top card of the pile takes the bought card's place, in the same slot, and is marked new", L(a, "row1")[0] == next && L(a, "fresh").Contains(next));
    string dear = CardWith(a, 3, (c, p) => c.Sum() >= 12);
    Slot(a, 3, 1, dear);
    Act(flow, s[1], "Buy", "card", dear);
    Ok("a card the player cannot pay for is not bought", Turn(game) == B && L(a, "row3")[1] == dear);
    Act(flow, s[1], "Reserve", "card", dear);
    Ok("reserving a row's card: it is the player's, with a gold", L(a, "resv:" + B).Contains(dear) && a["tok:" + B].EndsWith("#1") && L(a, "row3")[1] != dear);
    for (int i = 0; i < 2; i++) { Take(flow, s[0], "e", "s", "r"); Act(flow, s[1], "ReserveTop", "tier", "2"); }
    Ok("a card from the top of a pile, face down: the owner's, and marked as hidden", L(a, "resv:" + B).Length == 3 && L(a, "blind:" + B).Length == 2);
    a["tok:" + A] = "0#0#0#0#0#0";
    Take(flow, s[0], "d", "o", "e");
    Act(flow, s[1], "Reserve", "card", L(a, "row3")[0]);
    Ok("never a fourth reserved card", L(a, "resv:" + B).Length == 3 && Turn(game) == B);
}

// ---- nobles ----
{
    var (game, flow, s, a) = NewGame(2);
    string A = Id(s[0]), B = Id(s[1]);
    a["noble:n0"] = "3:3#3#3#0#0"; a["noble:n1"] = "3:0#0#3#3#3"; a["noble:n2"] = "3:4#4#0#0#0"; a["nobles"] = "n0,n1,n2";
    a["bon:" + A] = "3#3#3#3#3";
    Take(flow, s[0], "e", "s", "r");
    Ok("two nobles would come: the player chooses, the turn waits", a["phase"] == "noble" && Turn(game) == A);
    Act(flow, s[0], "ChooseNoble", "noble", "n2");
    Ok("a noble the player has not earned cannot be chosen", a["phase"] == "noble");
    Act(flow, s[0], "ChooseNoble", "noble", "n1");
    Ok("the chosen noble comes (+3); the other stays in play", a["nobs:" + A] == "n1" && a["pts:" + A] == "3" && a["nobles"] == "n0,n2" && Turn(game) == B, $"{a["nobs:" + A]} {a["nobles"]}");
    Take(flow, s[1], "e", "s", "r");
    Take(flow, s[0], "d", "o", "e");
    Ok("next turn the other comes by itself", a["nobs:" + A] == "n1,n0" && a["pts:" + A] == "6" && Turn(game) == B, a["nobs:" + A]);
}

// ---- nothing to do ----
{
    var (game, flow, s, a) = NewGame(2);
    string A = Id(s[0]);
    Act(flow, s[0], "PassTurn");
    Ok("a player who can do something cannot pass", Turn(game) == A);
    a["bank"] = "0#0#0#0#0#0"; a["tok:" + A] = "0#0#0#0#0#0"; a["resv:" + A] = string.Join(",", L(a, "deck1").Take(3));
    Act(flow, s[0], "PassTurn");
    Ok("no gem, no card to pay for, nothing more to reserve: the turn passes", Turn(game) != A && a["evs"].EndsWith("|pass||"), a.TryGetValue("evs", out var e) ? e : "");
}

// ---- the last round, the tie ----
{
    var (game, flow, s, a) = NewGame(3);
    string A = Id(s[0]), B = Id(s[1]), C = Id(s[2]);
    string one = CardWith(a, 1, (c, p) => p == 1);
    Slot(a, 1, 0, one);
    a["pts:" + A] = "14"; a["nc:" + A] = "5"; a["tok:" + A] = a["card:" + one].Split(':')[3] + "#0";   // just what it costs
    Act(flow, s[0], "Buy", "card", one);
    Ok("15 points: the last round begins, the others still play", a.ContainsKey("final") && !a.ContainsKey("over") && Turn(game) == B && a["pts:" + A] == "15",
       $"card {a["card:" + one]}, pts {a["pts:" + A]}, tok {a["tok:" + A]}, turn {(Turn(game) == A ? "A" : Turn(game) == B ? "B" : "C")}, phase {a["phase"]}");
    a["pts:" + B] = "15"; a["nc:" + B] = "3";
    Take(flow, s[1], "e", "s", "r");
    Ok("the round goes on to the last player", !a.ContainsKey("over") && Turn(game) == C);
    Take(flow, s[2], "e", "s", "r");
    Ok("the round over, the game ends; of two with 15, the one with fewer cards wins", a.ContainsKey("over") && a["winnerIds"] == B, a.TryGetValue("winnerIds", out var w) ? w : "");
}

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
