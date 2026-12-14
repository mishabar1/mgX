// Carcassonne's feature model, checked on the built server (bin/Debug/net11.0/MG.Server.dll) - the parts a game
// over the API cannot pin down, because the bag is random:
//   1. every kind of tile: its fields (border segments) and the city sides each field borders, against the
//      official tiles (A..X), and the same turned four ways;
//   2. a small map built by hand: fields join across tiles, a city closes, and the field beside it borders it.
// Run from this folder after building the server: dotnet run. Exit code 1 on any failure.
using System.Collections;
using System.Reflection;

var dll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../bin/Debug/net11.0/MG.Server.dll"));
var flow = Assembly.LoadFrom(dll).GetType("MG.Server.GameFlows.CarcassonneGameFlow")!;
const BindingFlags S = BindingFlags.NonPublic | BindingFlags.Static;
var geo = flow.GetMethod("Geo", S)!;
var types = (IList)flow.GetField("TYPES", S)!.GetValue(null)!;
int failed = 0, passed = 0;
void Ok(string what, bool good, string detail = "")
{
    if (good) passed++; else failed++;
    Console.WriteLine((good ? "PASS  " : "FAIL  ") + what + (good || detail == "" ? "" : "  -> " + detail));
}
T F<T>(object o, string name) => (T)o.GetType().GetField(name)!.GetValue(o)!;

// The fields of a tile turned r times: "segments:city sides" per field, the fields sorted, joined by " | ".
string Fields(int t, int r)
    => string.Join(" | ", ((IList)geo.Invoke(null, new object[] { t, r })!).Cast<object>()
        .Where(f => F<char>(f, "Kind") == 'F')
        .Select(f => string.Join(",", F<int[]>(f, "Keys").OrderBy(k => k)) + ":" + string.Join(",", F<int[]>(f, "Cities").OrderBy(k => k)))
        .OrderBy(s => s, StringComparer.Ordinal));
string Turned(string fields, int r)
    => fields == "" ? "" : string.Join(" | ", fields.Split(" | ").Select(g =>
        {
            var p = g.Split(':');
            string Map(string list, int step, int mod) => list == "" ? "" : string.Join(",", list.Split(',').Select(int.Parse).Select(k => (k + step * r) % mod).OrderBy(k => k));
            return Map(p[0], 3, 12) + ":" + Map(p[1], 1, 4);
        }).OrderBy(s => s, StringComparer.Ordinal));

// edges N,E,S,W as drawn (+ M monastery, s split caps) -> its fields, turned 0
var expected = new Dictionary<string, string>
{
    ["RCCR"] = "0,11: | 2,9:1,2",                     // O: road curve, city corner - the inner corner, and the strip by the city
    ["CFCC"] = "3,4,5:0,2",                           // Q/R: city on three sides
    ["FFCF"] = "0,1,2,3,4,5,9,10,11:2",               // E: one cap
    ["RCRF"] = "0,8,9,10,11: | 2,6:1",                // D: straight road, a cap on one side
    ["CCRR"] = "6,11:0,1 | 8,9:",                     // O
    ["CCCC"] = "",                                    // C: all city
    ["CRCC"] = "3:0 | 5:2",                           // S/T: a road into a city of three sides
    ["RRRR"] = "0,11: | 2,3: | 5,6: | 8,9:",          // X: crossroads
    ["RFRF"] = "0,8,9,10,11: | 2,3,4,5,6:",           // U: straight road
    ["CFCF"] = "3,4,5:0,2 | 9,10,11:0,2",             // F/G: a city across - two fields, both by it
    ["CFFF"] = "3,4,5,6,7,8,9,10,11:0",
    ["FCCC"] = "0,1,2:1,3",
    ["RRCC"] = "0,5:2,3 | 2,3:",                      // P
    ["CRRR"] = "3,11:0 | 5,6: | 8,9:",                // L: a cap over a junction
    ["FFRR"] = "0,1,2,3,4,5,6,11: | 8,9:",            // V: road curve
    ["CCFF"] = "6,7,8,9,10,11:0,1",                   // N
    ["RRFC"] = "0,5,6,7,8:3 | 2,3:",                  // J
    ["RFFR"] = "0,11: | 2,3,4,5,6,7,8,9:",            // V
    ["FCFCs"] = "0,1,2,6,7,8:1,3",                    // H: two separate caps, one field between
    ["FRRC"] = "0,1,2,3,8:3 | 5,6:",                  // K
    ["FRFR"] = "0,1,2,3,11: | 5,6,7,8,9:",            // U
    ["CFFCs"] = "3,4,5,6,7,8:0,3",                    // I: two separate caps on adjacent sides
    ["FRFFM"] = "0,1,2,3,5,6,7,8,9,10,11:",           // A: monastery with a road
    ["FRRR"] = "0,1,2,3,11: | 5,6: | 8,9:",           // W: junction
    ["FFFFM"] = "0,1,2,3,4,5,6,7,8,9,10,11:",         // B: monastery
    ["FCCF"] = "0,1,2,9,10,11:1,2",                   // M
    ["RFRC"] = "0,8:3 | 2,3,4,5,6:",                  // D
    ["FCFC"] = "0,1,2:1,3 | 6,7,8:1,3",               // G
    ["RRFR"] = "0,11: | 2,3: | 5,6,7,8,9:",           // W
};
var done = new HashSet<string>();
for (int t = 0; t < types.Count; t++)
{
    var ty = types[t]!;
    string sig = F<string>(ty, "e") + (F<bool>(ty, "mon") ? "M" : "") + (F<bool>(ty, "split") ? "s" : "");
    if (!done.Add(sig)) continue;
    if (!expected.TryGetValue(sig, out var want)) { Ok($"tile {sig} has an expectation", false, "add it"); continue; }
    string got = Fields(t, 0);
    Ok($"tile {sig}: its fields and the cities they border", got == want, got);
    for (int r = 1; r < 4; r++)
        if (Fields(t, r) != Turned(got, r)) Ok($"tile {sig} turned {r}: the same fields, turned", false, Fields(t, r));
}

// a small map: the start tile (D: road N-S, a cap W) at 0,0; a straight road north of it; a cap east of the cap
var tuple = typeof(ValueTuple<int, int>);
var board = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(tuple, tuple))!;
int IndexOf(string sig) { for (int t = 0; t < types.Count; t++) if (F<string>(types[t]!, "e") == sig) return t; return -1; }
board[(0, 0)] = (72, 0);                        // RFRC
board[(0, -1)] = (IndexOf("RFRF"), 0);          // road on, northwards
board[(-1, 0)] = (IndexOf("FFCF"), 3);          // its cap turned to face east: closes the start tile's city
var comps = (IList)flow.GetMethod("Components", S)!.Invoke(null, new object[] { board, 'F' })!;
bool Has(object comp, (int, int, int) n) => (bool)comp.GetType().GetMethod("Contains")!.Invoke(comp, new object[] { n })!;
var east = comps.Cast<object>().FirstOrDefault(c => Has(c, (0, 0, 4)));
var west = comps.Cast<object>().FirstOrDefault(c => Has(c, (0, 0, 8)));
Ok("fields join across tiles: the field east of the road runs on north", east != null && Has(east, (0, -1, 4)) && !Has(east, (0, 0, 8)));
Ok("the field west of the road runs on north too, on the other side of the road", west != null && Has(west, (0, -1, 10)) && !Has(west, (0, -1, 4)));
var cities = (IList)flow.GetMethod("Components", S)!.Invoke(null, new object[] { board, 'C' })!;
var complete = flow.GetMethod("Complete", S)!;
Ok("the cap and its partner make one closed city", cities.Count == 1 && (bool)complete.Invoke(null, new[] { board, cities[0] })!);
var cityOf = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof((int, int, int)), typeof(int)))!;
foreach (var n in (IEnumerable)cities[0]!) cityOf[n!] = 0;
var citiesOf = flow.GetMethod("CitiesOf", S)!;
int By(object field) => ((IEnumerable<int>)citiesOf.Invoke(null, new[] { board, field, cityOf })!).Count();
Ok("a farmer west of the road would have that city (3 points); east of the road none", west != null && east != null && By(west) == 1 && By(east) == 0,
   $"west {(west == null ? -1 : By(west))}, east {(east == null ? -1 : By(east))}");

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
