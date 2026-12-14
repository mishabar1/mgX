using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // Carcassonne - tile-laying for 2..6 players (the base game's 72 tiles; a sixth seat as in the expansion), a 2D game
    // made for a phone held upright: the scores across the top, the map in the middle (it fits itself to the screen; a
    // drag or a pinch moves it - the client's "ui-pan", view state only), the tile to lay and what to do at the bottom.
    // The look is GameContent/games/carcassonne/ui.css. All rules are the base game's: cities, roads, monasteries, fields.
    //
    // State, in GameData.Attributes: order; board ("x,y=type,rot;..." in the order laid); bag (hidden); cur / currot (the
    // tile to lay and its turn); pick ("x,y": where the player tries it); phase (place | meeple); lastX / lastY (the tile
    // just laid); meeples ("x.y.kind.key.seat;..."); pts:<seat>; sc:<seat> ("city,road,monastery,farm" points);
    // meeplesLeft:<seat>; ev (counts the turns that scored) and evs ("seat,pts,kind,cx,cy;..." - what that turn scored);
    // over, winnerIds; aiMeeple (the follower a bot chose with its tile, hidden).
    //
    // FEATURES. A tile type is its edges N,E,S,W (F field, R road, C city) and monastery / shield / split (its city edges
    // are separate caps). The rest is derived per type and rotation (Geo), so the map's features are exact:
    //   cities: the city edges are one city (each its own on a split tile); roads: two road edges are one road, 1 or 3+
    //   end inside the tile; fields: the border is cut into 12 segments, clockwise - side s gives 3s (its left half), 3s+1
    //   (its middle), 3s+2 (its right half); an F side is field all along, an R side on its two halves, a C side not at all.
    //   Inside the tile "connectors" join border middles: a road through it, the arms of a junction, a city of two or
    //   more sides (a lone road arm runs into such a city and joins it). Two field segments are one field unless one
    //   connector reaches the border on both ways round between them. A field borders a city where one of its segments
    //   is next to a city side. Across tiles, a segment meets the neighbour's opposite side on the mirrored half.
    public class CarcassonneGameFlow : BaseGameFlow
    {
        // One entry per PHYSICAL tile of the official base game (new edition) — art extracted from
        // the print-and-play PDF, each copy has its own painting. `e` = edges N,E,S,W as drawn
        // (F=field, R=road, C=city). `split` = the tile's city edges are SEPARATE cities (two caps),
        // not one connected city. `bag` = false keeps it out of the draw bag (start tile / bonus).
        private class TileType
        {
            public string e = "FFFF"; public string art = ""; public bool mon, shield, split, bag;
            public TileType(string e, string art, bool mon = false, bool shield = false, bool split = false, bool bag = true)
            { this.e = e; this.art = art; this.mon = mon; this.shield = shield; this.split = split; this.bag = bag; }
        }

        // 72 physical tiles: 71 in the bag + the labyrinth bonus (excluded) ; index 72 = the start
        // tile (a "city cap + straight road", same as the official start). Distribution verified
        // against the official base game: A2 B4 C1 D4 E5 F/G3 H3 I2 J3 K3 L3 M2 N3 O2 P3 Q1 R3 S2 T1 U8 V9 W4 X1.
        private static readonly List<TileType> TYPES = new()
        {
            new("RCCR", "p00.webp", shield: true),           // 0  city corner + road + shield (O)
            new("CFCC", "p01.webp", shield: true),           // 1  city three sides + shield (Q)
            new("FFCF", "p02.webp"),                          // 2  city cap S (E)
            new("RCRF", "p03.webp"),                          // 3  city cap + straight road (D)
            new("CCRR", "p04.webp", shield: true),           // 4  city corner + road + shield (O)
            new("CCCC", "p05.webp", shield: true),           // 5  full city + shield (C)
            new("CRCC", "p06.webp"),                          // 6  city three + road (T)
            new("RRRR", "p07.webp"),                          // 7  crossroads (X)
            new("RFRF", "p08.webp"),                          // 8  straight road (U)
            new("CFCF", "p09.webp", shield: true),           // 9  city tunnel + shield (F)
            new("CFFF", "p10.webp"),                          // 10 city cap (E)
            new("RRRR", "p11.webp", bag: false),             // 11 labyrinth bonus tile — not base game
            new("FCCC", "p12.webp"),                          // 12 city three (R)
            new("RRCC", "p13.webp"),                          // 13 city corner + road (P)
            new("CRRR", "p14.webp"),                          // 14 city cap + road T (L)
            new("FFRR", "p15.webp"),                          // 15 road curve (V)
            new("CFFF", "p16.webp"),                          // 16 city cap (E)
            new("CCFF", "p17.webp"),                          // 17 city corner (N)
            new("RRFC", "p18.webp"),                          // 18 city cap + road curve (J)
            new("RFFR", "p19.webp"),                          // 19 road curve (V)
            new("FCFC", "p20.webp", split: true),            // 20 two separate city caps (H)
            new("FRRC", "p21.webp"),                          // 21 city cap + road curve (K)
            new("FRFR", "p22.webp"),                          // 22 straight road (U)
            new("FFRR", "p23.webp"),                          // 23 road curve (V)
            new("FCCC", "p24.webp"),                          // 24 city three (R)
            new("RRCC", "p25.webp"),                          // 25 city corner + road (P)
            new("CRRR", "p26.webp"),                          // 26 city cap + road T (L)
            new("FFRR", "p27.webp"),                          // 27 road curve (V)
            new("CFFF", "p28.webp"),                          // 28 city cap (E)
            new("CCFF", "p29.webp"),                          // 29 city corner (N)
            new("RRFC", "p30.webp"),                          // 30 city cap + road curve (J)
            new("RFFR", "p31.webp"),                          // 31 road curve (V)
            new("FCFC", "p32.webp", split: true),            // 32 two separate city caps (H)
            new("FRRC", "p33.webp"),                          // 33 city cap + road curve (K)
            new("FRFR", "p34.webp"),                          // 34 straight road (U)
            new("FFRR", "p35.webp"),                          // 35 road curve (V)
            new("FCCC", "p36.webp"),                          // 36 city three (R)
            new("RRCC", "p37.webp"),                          // 37 city corner + road (P)
            new("CRRR", "p38.webp"),                          // 38 city cap + road T (L)
            new("FFRR", "p39.webp"),                          // 39 road curve (V)
            new("CFFF", "p40.webp"),                          // 40 city cap (E)
            new("CCFF", "p41.webp"),                          // 41 city corner (N)
            new("RRFC", "p42.webp"),                          // 42 city cap + road curve (J)
            new("RFFR", "p43.webp"),                          // 43 road curve (V)
            new("FCFC", "p44.webp", split: true),            // 44 two separate city caps (H)
            new("FRRC", "p45.webp"),                          // 45 city cap + road curve (K)
            new("FRFR", "p46.webp"),                          // 46 straight road (U)
            new("FFRR", "p47.webp"),                          // 47 road curve (V)
            new("CFFC", "p48.webp", split: true),            // 48 two separate adjacent caps (I)
            new("FRFF", "p49.webp", mon: true),              // 49 monastery + road (A)
            new("FRRR", "p50.webp"),                          // 50 road T-junction (W)
            new("FRFR", "p51.webp"),                          // 51 straight road (U)
            new("FFFF", "p52.webp", mon: true),              // 52 monastery (B)
            new("FCCF", "p53.webp", shield: true),           // 53 city corner + shield (M)
            new("RFRC", "p54.webp"),                          // 54 city cap + straight road (D)
            new("FFFF", "p55.webp", mon: true),              // 55 monastery (B)
            new("FCFC", "p56.webp"),                          // 56 city tunnel (G)
            new("CRCC", "p57.webp", shield: true),           // 57 city three + road + shield (S)
            new("RRFR", "p58.webp"),                          // 58 road T-junction (W)
            new("FRFR", "p59.webp"),                          // 59 straight road (U)
            new("CFFC", "p60.webp", split: true),            // 60 two separate adjacent caps (I)
            new("FRFF", "p61.webp", mon: true),              // 61 monastery + road (A)
            new("FRRR", "p62.webp"),                          // 62 road T-junction (W)
            new("FRFR", "p63.webp"),                          // 63 straight road (U)
            new("FFFF", "p64.webp", mon: true),              // 64 monastery (B)
            new("FCCF", "p65.webp", shield: true),           // 65 city corner + shield (M)
            new("RFRC", "p66.webp"),                          // 66 city cap + straight road (D)
            new("FFFF", "p67.webp", mon: true),              // 67 monastery (B)
            new("FCFC", "p68.webp"),                          // 68 city tunnel (G)
            new("CRCC", "p69.webp", shield: true),           // 69 city three + road + shield (S)
            new("RRFR", "p70.webp"),                          // 70 road T-junction (W)
            new("FRFR", "p71.webp"),                          // 71 straight road (U)
            new("RFRC", "p54.webp", bag: false),             // 72 START tile (a 4th D, official start)
        };

        private const int SEATS = 6;        // 2..6
        private const int FOLLOWERS = 7;
        public override int MinPlayers => 2;
        public override string? Css => "carcassonne/ui.css";

        /// <summary>Each seat's colour, in the order of play: the box's meeples, and grey for the sixth.</summary>
        private static readonly string[] COLORS = { "#ff9000", "#2cccc0", "#903078", "#ff768a", "#abcb5c", "#9a9a9a" };
        private static readonly string[] KINDS = { "city", "road", "monastery", "farm" };

        // The order of the bag, and what a bot means to do with its follower, are nobody's to see.
        public override bool HasHiddenInfo => true;
        public override void RedactFor(GameData view, string? userId) => RedactAllKeys(view, new[] { "bag", "aiMeeple" });

        public CarcassonneGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.CARCASSONNE;
        }

        // ============================ lifecycle ============================
        protected override Task Create()
        {
            for (int i = 0; i < SEATS; i++)
                new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "p" + (i + 1));
            return Task.CompletedTask;
        }

        protected override Task Setup() => Task.CompletedTask;

        protected override Task StartGame()
        {
            var a = GameData.Attributes;
            var seats = Occupied();
            foreach (var k in a.Keys.Where(k => k.StartsWith("pts:") || k.StartsWith("sc:") || k.StartsWith("meeplesLeft:")).ToList()) a.Remove(k);
            foreach (var k in new[] { "over", "winnerIds", "pick", "ev", "evs", "aiMeeple", "lastX", "lastY" }) a.Remove(k);
            a["order"] = string.Join(",", seats);
            GameData.CurrentTurnId = seats[0];
            foreach (var s in seats) { a["pts:" + s] = "0"; a["sc:" + s] = "0,0,0,0"; a["meeplesLeft:" + s] = FOLLOWERS.ToString(); }

            var bag = Enumerable.Range(0, TYPES.Count).Where(t => TYPES[t].bag).ToList();   // 71 tiles, the official mix
            Shuffle(bag, new Random());
            SetBag(bag);
            SetTiles(new() { [(0, 0)] = (72, 0) });   // the official start tile
            a["meeples"] = "";
            a["phase"] = "place";
            DrawNext();
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;
        protected override Task<bool> IsEndGame() => Task.FromResult(Over);
        protected override List<PlayerData> GetGameWinners()
        {
            var set = GameData.Attributes.GetValueOrDefault("winnerIds", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            return GameData.Players.Where(p => set.Contains(p.Id)).ToList();
        }

        public override string ResultText(string lang)
        {
            if (!Over) return "";
            var w = GameData.Attributes.GetValueOrDefault("winnerIds", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (w.Count == 0) return "";
            int best = Pts(w[0]);
            if (w.Count == 1) return T(lang, $"{Name(w[0])} wins with {best} points!", $"{Name(w[0])} побеждает: {best} очков!", $"{Name(w[0])} ניצח עם {best} נקודות!");
            string names = string.Join(", ", w.Select(Name));
            return T(lang, $"A tie at {best} points: {names}", $"Ничья, по {best} очков: {names}", $"תיקו ב-{best} נקודות: {names}");
        }

        // ============================ player actions ============================
        private static string Arg(ExecuteActionData d, string key) => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";
        private static int? IntArg(ExecuteActionData d, string key) => int.TryParse(Arg(d, key), out var v) ? v : null;

        /// <summary>Try the tile on a free square (it shows there, half-transparent, turned to fit).</summary>
        [GameAction] public async Task PickCell(ExecuteActionData d) { if (IntArg(d, "x") is int x && IntArg(d, "y") is int y) DoPick(d.Player!.Id, x, y); await Task.CompletedTask; }
        /// <summary>Turn the tile: on the square it is tried on, to the next way that fits there.</summary>
        [GameAction] public async Task RotateTile(ExecuteActionData d) { DoRotate(d.Player!.Id); await Task.CompletedTask; }
        /// <summary>Lay the tile where it is tried (or on args x,y).</summary>
        [GameAction] public async Task PlaceTile(ExecuteActionData d)
        {
            if (IntArg(d, "x") is int x && IntArg(d, "y") is int y) DoPick(d.Player!.Id, x, y);
            DoPlace(d.Player!.Id);
            await Task.CompletedTask;
        }
        /// <summary>A follower on a feature of the tile just laid: args kind (C, R, F, M) and key (a side, a field segment, -1).</summary>
        [GameAction] public async Task PlaceMeeple(ExecuteActionData d) { if (IntArg(d, "key") is int k) DoMeeple(d.Player!.Id, Arg(d, "kind"), k); await Task.CompletedTask; }
        [GameAction] public async Task SkipMeeple(ExecuteActionData d) { if (MyTurn(d.Player!.Id) && Phase() == "meeple") EndTurn(d.Player!.Id); await Task.CompletedTask; }

        private bool Over => GameData.Attributes.ContainsKey("over");
        private bool MyTurn(string seat) => seat == GameData.CurrentTurnId && !Over && Cur() >= 0;

        private void DoPick(string seat, int x, int y)
        {
            if (!MyTurn(seat) || Phase() != "place") return;
            var b = Tiles();
            int cur = Cur(), rot = Rot();
            var fits = Enumerable.Range(0, 4).Where(r => Legal(b, x, y, cur, r)).ToList();
            if (fits.Count == 0) return;
            GameData.Attributes["pick"] = $"{x},{y}";
            if (!fits.Contains(rot)) GameData.Attributes["currot"] = Enumerable.Range(1, 4).Select(i => (rot + i) % 4).First(fits.Contains).ToString();
        }

        private void DoRotate(string seat)
        {
            if (!MyTurn(seat) || Phase() != "place") return;
            int rot = Rot();
            if (Pick() is { } p)
            {
                var b = Tiles();
                rot = Enumerable.Range(1, 4).Select(i => (rot + i) % 4).First(r => Legal(b, p.x, p.y, Cur(), r));   // i = 4 is the turn it has, which fits
            }
            else rot = (rot + 1) % 4;
            GameData.Attributes["currot"] = rot.ToString();
        }

        private void DoPlace(string seat)
        {
            if (!MyTurn(seat) || Phase() != "place" || Pick() is not { } p) return;
            var b = Tiles();
            if (!Legal(b, p.x, p.y, Cur(), Rot())) return;
            b[(p.x, p.y)] = (Cur(), Rot());
            SetTiles(b);
            var a = GameData.Attributes;
            a["lastX"] = p.x.ToString();
            a["lastY"] = p.y.ToString();
            a.Remove("pick");
            a["phase"] = "meeple";
            if (Left(seat) == 0 || MeepleOptions(b, p.x, p.y).Count == 0) EndTurn(seat);   // nothing to put a follower on: the turn ends by itself
        }

        private void DoMeeple(string seat, string kind, int key)
        {
            if (!MyTurn(seat) || Phase() != "meeple" || Left(seat) == 0 || Last() is not { } l) return;
            var f = MeepleOptions(Tiles(), l.x, l.y).FirstOrDefault(o => o.Kind.ToString() == kind && o.Keys.Contains(key));
            if (f == null) return;
            var m = MeepleList();
            m.Add($"{l.x}.{l.y}.{f.Kind}.{f.Key}.{seat}");
            SetMeeples(m);
            GameData.Attributes["meeplesLeft:" + seat] = (Left(seat) - 1).ToString();
            EndTurn(seat);
        }

        private void EndTurn(string seat)
        {
            var a = GameData.Attributes;
            var evs = new List<string>();
            ScoreCompleted(evs);
            a.Remove("aiMeeple");
            if (Bag().Count == 0) { EndGameScore(evs); Events(evs); return; }
            var order = Order();
            GameData.CurrentTurnId = order[(order.IndexOf(seat) + 1) % order.Count];
            a["phase"] = "place";
            DrawNext();
            if (Cur() < 0) EndGameScore(evs);   // nothing left that can be laid
            Events(evs);
        }

        /// <summary>What this turn scored, for the screens: a new count when something did (their animations play again).</summary>
        private void Events(List<string> evs)
        {
            var a = GameData.Attributes;
            if (evs.Count > 0) a["ev"] = (int.TryParse(a.GetValueOrDefault("ev", "0"), out var n) ? n + 1 : 1).ToString();
            a["evs"] = string.Join(";", evs);
        }

        private void DrawNext()
        {
            var bag = Bag();
            var a = GameData.Attributes;
            a.Remove("pick");
            // the first tile that can be laid somewhere; one that fits nowhere is put out of the game (very rare)
            for (int k = 0; k < bag.Count; k++)
                if (AnyLegal(bag[k])) { a["cur"] = bag[k].ToString(); a["currot"] = "0"; bag.RemoveAt(k); SetBag(bag); return; }
            SetBag(new List<int>());
            a["cur"] = "-1";
        }

        // ============================ placement ============================
        private static readonly (int dx, int dy, int side, int opp)[] DIRS =
        { (0, -1, 0, 2), (1, 0, 1, 3), (0, 1, 2, 0), (-1, 0, 3, 1) };   // N,E,S,W: the step, the side, the side facing back

        private static char EdgeAt(int type, int rot, int side) => TYPES[type].e[(side - rot + 4) % 4];

        private static bool Legal(Dictionary<(int x, int y), (int t, int r)> b, int x, int y, int type, int rot)
        {
            if (b.ContainsKey((x, y))) return false;
            bool touches = false;
            foreach (var (dx, dy, side, opp) in DIRS)
                if (b.TryGetValue((x + dx, y + dy), out var n))
                {
                    touches = true;
                    if (EdgeAt(type, rot, side) != EdgeAt(n.t, n.r, opp)) return false;
                }
            return touches;
        }

        private static List<(int x, int y)> Frontier(Dictionary<(int x, int y), (int t, int r)> b)
        {
            var set = new HashSet<(int, int)>();
            foreach (var (x, y) in b.Keys)
                foreach (var (dx, dy, _, _) in DIRS)
                    if (!b.ContainsKey((x + dx, y + dy))) set.Add((x + dx, y + dy));
            return set.Select(c => (c.Item1, c.Item2)).ToList();
        }

        /// <summary>The free squares where the tile to lay fits, turned some way.</summary>
        private List<(int x, int y)> Spots(Dictionary<(int x, int y), (int t, int r)> b)
            => Cur() < 0 ? new() : Frontier(b).Where(c => Enumerable.Range(0, 4).Any(r => Legal(b, c.x, c.y, Cur(), r))).OrderBy(c => c.y).ThenBy(c => c.x).ToList();

        private bool AnyLegal(int type)
        {
            var b = Tiles();
            return Frontier(b).Any(c => Enumerable.Range(0, 4).Any(r => Legal(b, c.x, c.y, type, r)));
        }

        // ============================ the features of a tile ============================
        private sealed class Feature
        {
            public char Kind;                 // C city, R road, F field, M monastery
            public int[] Keys = { -1 };       // sides (C, R), border segments (F); M: -1
            public int Key => Keys[0];        // what a follower on it records
            public double X, Y;               // where a follower stands, % of the tile
            public int[] Cities = { };        // F: the city sides it borders
        }

        private static readonly Dictionary<(int, int), List<Feature>> GEO = new();

        private static List<Feature> Geo(int t, int r)
        {
            lock (GEO)
            {
                if (!GEO.TryGetValue((t, r), out var g)) GEO[(t, r)] = g = BuildGeo(t, r);
                return g;
            }
        }

        // a border point, % of the tile: segment p (side p/3, part p%3), clockwise from the north-west corner
        private static (double x, double y) SegPoint(int p)
        {
            double f = 25 * (p % 3 + 1);
            return (p / 3) switch { 0 => (f, 0), 1 => (100, f), 2 => (100 - f, 100), _ => (0, 100 - f) };
        }
        private static (double x, double y) Toward((double x, double y) p, double k) => (50 + (p.x - 50) * k, 50 + (p.y - 50) * k);
        private static double Dist((double x, double y) a, (double x, double y) b) => Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));

        private static List<Feature> BuildGeo(int t, int r)
        {
            var type = TYPES[t];
            var e = Enumerable.Range(0, 4).Select(s => EdgeAt(t, r, s)).ToArray();
            var roads = Enumerable.Range(0, 4).Where(s => e[s] == 'R').ToArray();
            var cities = Enumerable.Range(0, 4).Where(s => e[s] == 'C').ToArray();
            bool joined = !type.split && cities.Length >= 2;
            var list = new List<Feature>();
            var taken = new List<(double x, double y)>();
            Feature Add(char kind, int[] keys, (double x, double y) at)
            {
                at = (Math.Clamp(at.x, 11, 89), Math.Clamp(at.y, 11, 89));   // a follower stands wholly on its tile
                var f = new Feature { Kind = kind, Keys = keys, X = Math.Round(at.x, 1), Y = Math.Round(at.y, 1) };
                list.Add(f);
                taken.Add(at);
                return f;
            }
            (double x, double y) Mean(IEnumerable<int> segs)
            {
                var pts = segs.Select(SegPoint).ToList();
                return (pts.Average(q => q.x), pts.Average(q => q.y));
            }

            // cities
            if (joined)
            {
                var m = Mean(cities.Select(c => 3 * c + 1));
                Add('C', cities, Dist(m, (50, 50)) < 5 ? (50, 50) : m);
            }
            else foreach (var c in cities) Add('C', new[] { c }, Toward(SegPoint(3 * c + 1), .62));
            // roads
            if (roads.Length == 2)
            {
                bool straight = (roads[0] + 2) % 4 == roads[1];
                Add('R', roads, straight ? (50, 50) : Toward(Mean(roads.Select(s => 3 * s + 1)), .6));
            }
            else foreach (var s in roads) Add('R', new[] { s }, Toward(SegPoint(3 * s + 1), type.mon ? .72 : .6));
            if (type.mon) Add('M', new[] { -1 }, (50, 50));

            // fields: the connectors inside the tile, then the segments that no connector parts
            var conns = new List<int[]>();
            var cityConn = joined ? cities.Select(c => 3 * c + 1).ToList() : null;
            if (roads.Length >= 2) conns.Add(roads.Select(s => 3 * s + 1).ToArray());
            else if (roads.Length == 1 && cityConn != null) cityConn.Add(3 * roads[0] + 1);
            if (cityConn != null) conns.Add(cityConn.ToArray());

            var segs = new List<int>();
            for (int s = 0; s < 4; s++)
            {
                if (e[s] == 'F') segs.AddRange(new[] { 3 * s, 3 * s + 1, 3 * s + 2 });
                else if (e[s] == 'R') segs.AddRange(new[] { 3 * s, 3 * s + 2 });
            }
            bool Between(int from, int to, int p) => (p - from + 12) % 12 < (to - from + 12) % 12;
            bool Parted(int p, int q) => conns.Any(c => c.Any(x => Between(p, q, x)) && c.Any(x => !Between(p, q, x)));
            var groups = new List<List<int>>();
            foreach (var p in segs)
            {
                var g = groups.FirstOrDefault(gr => !Parted(gr[0], p));
                if (g == null) groups.Add(new List<int> { p }); else g.Add(p);
            }
            foreach (var g in groups)
            {
                var at = Toward(Mean(g), .85);
                if (taken.Any(q => Dist(q, at) < 28))   // on another spot: the place by the field's border farthest from the others
                {
                    var near = g.Select(SegPoint).ToList();
                    for (int i = 0; i < g.Count; i++)   // and the corners between two of its segments side by side
                        for (int j = 0; j < g.Count; j++)
                            if (g[j] == (g[i] + 1) % 12) near.Add(((near[i].x + near[j].x) / 2, (near[i].y + near[j].y) / 2));
                    at = near.Select(q => Toward(q, .85)).OrderByDescending(q => taken.Min(o => Dist(o, q))).First();
                }
                var f = Add('F', g.ToArray(), at);
                f.Cities = cities.Where(c => g.Any(p => p == (3 * c + 11) % 12 || p == (3 * c + 3) % 12)).ToArray();
            }
            return list;
        }

        // ============================ the map's features ============================
        /// <summary>Every city / road / field of the map, as the set of its points (x, y, side or segment).</summary>
        private static List<HashSet<(int x, int y, int k)>> Components(Dictionary<(int x, int y), (int t, int r)> b, char kind)
        {
            var parent = new Dictionary<(int, int, int), (int, int, int)>();
            (int, int, int) Find((int, int, int) n) { while (!parent[n].Equals(n)) { parent[n] = parent[parent[n]]; n = parent[n]; } return n; }
            void Union((int, int, int) p, (int, int, int) q) { var a = Find(p); var c = Find(q); if (!a.Equals(c)) parent[a] = c; }

            foreach (var ((x, y), (t, r)) in b)
                foreach (var f in Geo(t, r).Where(f => f.Kind == kind))
                {
                    foreach (var k in f.Keys) parent[(x, y, k)] = (x, y, k);
                    for (int i = 1; i < f.Keys.Length; i++) Union((x, y, f.Keys[0]), (x, y, f.Keys[i]));
                }
            foreach (var ((x, y), (t, r)) in b)
                foreach (var f in Geo(t, r).Where(f => f.Kind == kind))
                    foreach (var k in f.Keys)
                    {
                        int side = kind == 'F' ? k / 3 : k;
                        var (dx, dy, _, opp) = DIRS[side];
                        int nk = kind == 'F' ? 3 * opp + (2 - k % 3) : opp;
                        if (parent.ContainsKey((x + dx, y + dy, nk))) Union((x, y, k), (x + dx, y + dy, nk));
                    }
            var groups = new Dictionary<(int, int, int), HashSet<(int x, int y, int k)>>();
            foreach (var n in parent.Keys.ToList())
            {
                var root = Find(n);
                if (!groups.TryGetValue(root, out var g)) groups[root] = g = new();
                g.Add(n);
            }
            return groups.Values.ToList();
        }

        /// <summary>A city or a road with no open edge.</summary>
        private static bool Complete(Dictionary<(int x, int y), (int t, int r)> b, HashSet<(int x, int y, int k)> comp)
            => comp.All(n => b.ContainsKey((n.x + DIRS[n.k].dx, n.y + DIRS[n.k].dy)));

        private static int OpenEdges(Dictionary<(int x, int y), (int t, int r)> b, HashSet<(int x, int y, int k)> comp)
            => comp.Count(n => !b.ContainsKey((n.x + DIRS[n.k].dx, n.y + DIRS[n.k].dy)));

        private static List<(int x, int y)> TilesOf(HashSet<(int x, int y, int k)> comp) => comp.Select(n => (n.x, n.y)).Distinct().ToList();
        private static (double x, double y) Middle(List<(int x, int y)> tiles) => (tiles.Average(c => c.x), tiles.Average(c => c.y));
        private static int Shields(Dictionary<(int x, int y), (int t, int r)> b, List<(int x, int y)> tiles) => tiles.Count(c => TYPES[b[c].t].shield);

        private static int Neighbours(Dictionary<(int x, int y), (int t, int r)> b, int x, int y)
        {
            int n = 0;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if ((dx != 0 || dy != 0) && b.ContainsKey((x + dx, y + dy))) n++;
            return n;
        }

        private static bool OnFeature((int x, int y, string kind, int key, string seat) m, char kind, HashSet<(int x, int y, int k)> comp)
            => m.kind == kind.ToString() && comp.Contains((m.x, m.y, m.key));

        /// <summary>Is the feature of this tile free of followers (all of the city / road / field it is part of)?</summary>
        private bool FeatureFree(Dictionary<(int x, int y), (int t, int r)> b, int x, int y, Feature f)
        {
            var meeples = MeepleList().Select(Parse).ToList();
            if (f.Kind == 'M') return !meeples.Any(m => m.x == x && m.y == y && m.kind == "M");
            var comp = Components(b, f.Kind).FirstOrDefault(c => c.Contains((x, y, f.Key)));
            return comp == null || !meeples.Any(m => OnFeature(m, f.Kind, comp));
        }

        /// <summary>The features of the tile at (x, y) a follower may go on.</summary>
        private List<Feature> MeepleOptions(Dictionary<(int x, int y), (int t, int r)> b, int x, int y)
            => b.TryGetValue((x, y), out var tile) ? Geo(tile.t, tile.r).Where(f => FeatureFree(b, x, y, f)).ToList() : new();

        // ============================ scoring ============================
        private void ScoreCompleted(List<string> evs)
        {
            var b = Tiles();
            var meeples = MeepleList();
            foreach (var kind in new[] { 'C', 'R' })
                foreach (var comp in Components(b, kind))
                {
                    if (!Complete(b, comp)) continue;
                    var on = meeples.Where(m => OnFeature(Parse(m), kind, comp)).ToList();
                    if (on.Count == 0) continue;   // nobody scores an unclaimed feature
                    var tiles = TilesOf(comp);
                    int pts = kind == 'C' ? 2 * tiles.Count + 2 * Shields(b, tiles) : tiles.Count;
                    Majority(on, pts, kind == 'C' ? 0 : 1, Middle(tiles), evs);
                    meeples = meeples.Except(on).ToList();
                }
            foreach (var m in meeples.ToList())
            {
                var pm = Parse(m);
                if (pm.kind != "M" || Neighbours(b, pm.x, pm.y) < 8) continue;
                Award(pm.seat, 9, 2, (pm.x, pm.y), evs);
                ReturnMeeple(pm.seat);
                meeples.Remove(m);
            }
            SetMeeples(meeples);
        }

        private void EndGameScore(List<string> evs)
        {
            var b = Tiles();
            var meeples = MeepleList();
            // open cities (1 a tile, 1 a shield) and roads (1 a tile)
            foreach (var kind in new[] { 'C', 'R' })
                foreach (var comp in Components(b, kind))
                {
                    var on = meeples.Where(m => OnFeature(Parse(m), kind, comp)).ToList();
                    if (on.Count == 0) continue;
                    var tiles = TilesOf(comp);
                    Majority(on, kind == 'C' ? tiles.Count + Shields(b, tiles) : tiles.Count, kind == 'C' ? 0 : 1, Middle(tiles), evs);
                }
            // open monasteries: 1 for itself and each tile round it
            foreach (var pm in meeples.Select(Parse).Where(m => m.kind == "M"))
                Award(pm.seat, Neighbours(b, pm.x, pm.y) + 1, 2, (pm.x, pm.y), evs);
            // fields: 3 for every completed city a field borders, to the field's majority
            var cities = Components(b, 'C');
            var cityOf = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < cities.Count; i++)
                if (Complete(b, cities[i])) foreach (var n in cities[i]) cityOf[n] = i;
            foreach (var comp in Components(b, 'F'))
            {
                var on = meeples.Where(m => OnFeature(Parse(m), 'F', comp)).ToList();
                if (on.Count == 0) continue;
                int n = CitiesOf(b, comp, cityOf).Count;
                if (n > 0) Majority(on, 3 * n, 3, Middle(TilesOf(comp)), evs);
            }
            SetMeeples(new List<string>());

            var a = GameData.Attributes;
            a["over"] = "1";
            a.Remove("pick");
            var order = Order();
            int best = order.Max(Pts);
            a["winnerIds"] = string.Join(",", order.Where(s => Pts(s) == best));
        }

        /// <summary>The cities (index in cityOf's list) a field borders.</summary>
        private static HashSet<int> CitiesOf(Dictionary<(int x, int y), (int t, int r)> b, HashSet<(int x, int y, int k)> field, Dictionary<(int, int, int), int> cityOf)
        {
            var set = new HashSet<int>();
            foreach (var (x, y, p) in field)
            {
                var (t, r) = b[(x, y)];
                var f = Geo(t, r).First(f => f.Kind == 'F' && f.Keys.Contains(p));
                foreach (var c in f.Cities) if (cityOf.TryGetValue((x, y, c), out var i)) set.Add(i);
            }
            return set;
        }

        private void Majority(List<string> on, int pts, int kind, (double x, double y) at, List<string> evs)
        {
            var byOwner = on.Select(m => Parse(m).seat).GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
            int most = byOwner.Values.Max();
            foreach (var s in Order().Where(s => byOwner.GetValueOrDefault(s) == most)) Award(s, pts, kind, at, evs);
            foreach (var m in on) ReturnMeeple(Parse(m).seat);
        }

        private void Award(string seat, int pts, int kind, (double x, double y) at, List<string> evs)
        {
            var a = GameData.Attributes;
            a["pts:" + seat] = (Pts(seat) + pts).ToString();
            var sc = Breakdown(seat);
            sc[kind] += pts;
            a["sc:" + seat] = string.Join(",", sc);
            evs.Add(string.Join(",", seat, pts, KINDS[kind], Num(at.x), Num(at.y)));
        }

        private void ReturnMeeple(string seat) => GameData.Attributes["meeplesLeft:" + seat] = (Left(seat) + 1).ToString();

        // ============================ the bot ============================
        // It tries every square and turn of its tile, with each follower it could put on it (or none), on the real
        // attributes, and puts them back after each try. The value of a try: what it scores at once, less part of what it
        // gives the others, and - for a follower that stays - what the feature may still be worth, less what a follower costs.
        public override bool IsAITurn(PlayerData player) => MyTurn(player.Id);

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            await Task.CompletedTask;
            string seat = player.Id;
            if (!MyTurn(seat)) return false;
            var a = GameData.Attributes;
            if (Phase() == "place")
            {
                var (x, y, r, plan) = BestMove(seat, rnd);
                a["pick"] = $"{x},{y}";
                a["currot"] = r.ToString();
                DoPlace(seat);
                if (Phase() == "meeple" && GameData.CurrentTurnId == seat) a["aiMeeple"] = plan;   // the follower goes down on the next tick
                return true;
            }
            var p = a.GetValueOrDefault("aiMeeple", "-").Split('.');
            if (p.Length == 2 && int.TryParse(p[1], out var key)) DoMeeple(seat, p[0], key);
            if (Phase() == "meeple" && GameData.CurrentTurnId == seat) EndTurn(seat);
            return true;
        }

        private (int x, int y, int r, string plan) BestMove(string seat, Random rnd)
        {
            var a = GameData.Attributes;
            var snap = new Dictionary<string, string>(a);
            void Restore() { a.Clear(); foreach (var kv in snap) a[kv.Key] = kv.Value; }

            var b0 = Tiles();
            int cur = Cur(), left = Left(seat), bagLeft = Bag().Count;
            var order = Order();
            var before = order.ToDictionary(s => s, Pts);
            (int x, int y, int r, string plan) best = (0, 0, 0, "-");
            double bestV = double.MinValue;
            foreach (var c in Frontier(b0))
                for (int r = 0; r < 4; r++)
                {
                    if (!Legal(b0, c.x, c.y, cur, r)) continue;
                    var b = new Dictionary<(int x, int y), (int t, int r)>(b0) { [(c.x, c.y)] = (cur, r) };
                    var options = new List<Feature?> { null };
                    if (left > 0) options.AddRange(MeepleOptions(b, c.x, c.y));
                    foreach (var o in options)
                    {
                        SetTiles(b);
                        string? entry = null;
                        if (o != null)
                        {
                            entry = $"{c.x}.{c.y}.{o.Kind}.{o.Key}.{seat}";
                            var m = MeepleList(); m.Add(entry); SetMeeples(m);
                            a["meeplesLeft:" + seat] = (left - 1).ToString();
                        }
                        ScoreCompleted(new List<string>());
                        double v = Pts(seat) - before[seat] - 0.6 * order.Where(s => s != seat).Sum(s => Pts(s) - before[s]);
                        if (o != null && entry != null && MeepleList().Contains(entry))
                            v += Potential(b, c.x, c.y, o, bagLeft) - (1.5 + 0.6 * (FOLLOWERS - left));
                        v += rnd.NextDouble() * 0.4;
                        if (v > bestV) { bestV = v; best = (c.x, c.y, r, o == null ? "-" : $"{o.Kind}.{o.Key}"); }
                        Restore();
                    }
                }
            return best;
        }

        /// <summary>What a follower left on this feature may still bring.</summary>
        private static double Potential(Dictionary<(int x, int y), (int t, int r)> b, int x, int y, Feature f, int bagLeft)
        {
            double late = bagLeft > 10 ? 1 : 0.5;
            if (f.Kind == 'M') return (Neighbours(b, x, y) + 1) * late;
            var comp = Components(b, f.Kind).First(c => c.Contains((x, y, f.Key)));
            var tiles = TilesOf(comp);
            if (f.Kind == 'C') return (2 * tiles.Count + 2 * Shields(b, tiles)) * (OpenEdges(b, comp) <= 2 ? 0.8 : 0.5) * late;
            if (f.Kind == 'R') return tiles.Count * 0.7 * late;
            // a field pays only at the end: worth it late, and next to cities
            var cities = Components(b, 'C');
            var cityOf = new Dictionary<(int, int, int), int>();
            for (int i = 0; i < cities.Count; i++) foreach (var n in cities[i]) cityOf[n] = i;
            double v = CitiesOf(b, comp, cityOf).Sum(i => Complete(b, cities[i]) ? 3 : 1.5);
            return bagLeft > 30 ? v * 0.3 - 2 : v;
        }

        // ============================ state helpers ============================
        private List<string> Occupied() => GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList();
        private List<string> Order() => GameData.Attributes.GetValueOrDefault("order", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        private string Phase() => GameData.Attributes.GetValueOrDefault("phase", "place");
        private int Cur() => int.TryParse(GameData.Attributes.GetValueOrDefault("cur", "-1"), out var v) ? v : -1;
        private int Rot() => int.TryParse(GameData.Attributes.GetValueOrDefault("currot", "0"), out var v) ? v : 0;
        private int Pts(string seat) => int.TryParse(GameData.Attributes.GetValueOrDefault("pts:" + seat, "0"), out var v) ? v : 0;
        private int Left(string seat) => int.TryParse(GameData.Attributes.GetValueOrDefault("meeplesLeft:" + seat, "0"), out var v) ? v : 0;
        private int[] Breakdown(string seat)
        {
            var p = GameData.Attributes.GetValueOrDefault("sc:" + seat, "").Split(',');
            return Enumerable.Range(0, 4).Select(i => i < p.Length && int.TryParse(p[i], out var v) ? v : 0).ToArray();
        }
        private (int x, int y)? Cell(string key)
        {
            var p = GameData.Attributes.GetValueOrDefault(key, "").Split(',');
            return p.Length == 2 && int.TryParse(p[0], out var x) && int.TryParse(p[1], out var y) ? (x, y) : null;
        }
        private (int x, int y)? Pick() => Cell("pick");
        private (int x, int y)? Last()
            => int.TryParse(GameData.Attributes.GetValueOrDefault("lastX", ""), out var x) && int.TryParse(GameData.Attributes.GetValueOrDefault("lastY", ""), out var y) ? (x, y) : null;

        private Dictionary<(int x, int y), (int t, int r)> Tiles()
        {
            var d = new Dictionary<(int x, int y), (int t, int r)>();
            foreach (var e in GameData.Attributes.GetValueOrDefault("board", "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = e.Split('=');
                var p = kv[0].Split(',');
                var v = kv[1].Split(',');
                d[(int.Parse(p[0]), int.Parse(p[1]))] = (int.Parse(v[0]), int.Parse(v[1]));
            }
            return d;
        }
        private void SetTiles(Dictionary<(int x, int y), (int t, int r)> b)
            => GameData.Attributes["board"] = string.Join(";", b.Select(kv => $"{kv.Key.x},{kv.Key.y}={kv.Value.t},{kv.Value.r}"));
        private List<int> Bag() => GameData.Attributes.GetValueOrDefault("bag", "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
        private void SetBag(List<int> b) => GameData.Attributes["bag"] = string.Join(",", b);
        private List<string> MeepleList() => GameData.Attributes.GetValueOrDefault("meeples", "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        private void SetMeeples(List<string> m) => GameData.Attributes["meeples"] = string.Join(";", m);
        private static (int x, int y, string kind, int key, string seat) Parse(string m)
        {
            var p = m.Split('.');
            return (int.Parse(p[0]), int.Parse(p[1]), p[2], int.Parse(p[3]), p[4]);
        }
        private string Name(string seat) { var p = GameData.Players.Find(x => x.Id == seat); return p != null ? PlayerDisplayName(p) : "?"; }
        private string Color(string seat) => COLORS[Math.Max(0, Order().IndexOf(seat)) % COLORS.Length];
        private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        private static string TileUrl(int t) => "carcassonne/tiles/" + TYPES[t].art;
        private static void Shuffle<T>(List<T> l, Random r) { for (int i = l.Count - 1; i > 0; i--) { int j = r.Next(i + 1); (l[i], l[j]) = (l[j], l[i]); } }

        // =====================================================================================
        // THE SCREEN. One viewer's whole screen, in their language, for a phone held upright: the scores, the map (it
        // fits itself; the viewer may drag and pinch it), and at the bottom the tile to lay and what to do now.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly CarcassonneGameFlow g;

            public Ui(CarcassonneGameFlow flow, string? userId, string lang) : base(flow, userId, lang, flow.Occupied()) { g = flow; }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Carcassonne", "Каркассон", "קרקסון"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private string KindName(string kind) => kind switch
            {
                "city" => L("city", "город", "עיר"),
                "road" => L("road", "дорога", "דרך"),
                "monastery" => L("monastery", "монастырь", "מנזר"),
                _ => L("farm", "поле", "שדה"),
            };

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui ca", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                return new List<UiNode> { B("ui ca", null, B("ui-frame ca-frame", null, Top(), Scores(), Map(), Act(), Voice())) };
            }

            // the top line: the way back, the tiles left, the TV
            protected override UiNode Top(bool score = true)
            {
                var top = B("ui-top ca-top", null, Back(), Tv());
                if (!score) return top;
                int left = g.Bag().Count;
                return top.Add(B("ca-left", null, B("ca-left-tile"), UiNode.T("ca-left-n", left.ToString()),
                    UiNode.T("ca-left-l", L("tiles left", "тайлов осталось", "אריחים נותרו"))));
            }

            private static UiNode Meeple(string cls, string color) => B(cls, null, B("ca-mp-in")).Var("c", color);

            // ---- a chip for each player: colour, name, points, followers left; whose turn it is ----
            private UiNode Scores()
            {
                var order = g.Order();
                var winners = g.GameData.Attributes.GetValueOrDefault("winnerIds", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                var row = B("ca-scores n" + order.Count);
                foreach (var s in order)
                {
                    bool turn = !g.Over && s == g.GameData.CurrentTurnId;
                    row.Add(B("ca-pl" + (turn ? " turn" : "") + (s == me ? " me" : "") + (g.Over && winners.Contains(s) ? " win" : ""), null,
                        Meeple("ca-mp", g.Color(s)),
                        UiNode.T("ca-pl-n", Name(s)),
                        UiNode.T("ca-pts", g.Pts(s).ToString()),
                        g.Over ? null : UiNode.T("ca-fl", "×" + g.Left(s))).Var("c", g.Color(s)));
                }
                return row;
            }

            private static UiNode At(UiNode n, int x, int y) => n.Var("x", x.ToString()).Var("y", y.ToString());

            // ---- the map: tiles, followers, where the tile may go / the tile tried / the follower spots, what scored ----
            private UiNode Map()
            {
                var b = g.Tiles();
                string turn = g.GameData.CurrentTurnId ?? "";
                bool mine = me != null && me == turn && g.MyTurn(me);
                bool placing = !g.Over && g.Cur() >= 0 && g.Phase() == "place";
                bool following = mine && g.Phase() == "meeple";
                var spots = mine && placing ? g.Spots(b) : new List<(int x, int y)>();
                var pick = placing ? g.Pick() : null;
                var last = g.Last();

                var cells = b.Keys.Concat(spots).ToList();
                if (pick is { } pc) cells.Add(pc);
                if (cells.Count == 0) cells.Add((0, 0));   // no tile yet (a view asked for while the game is being set up)
                int minX = cells.Min(c => c.x), maxX = cells.Max(c => c.x), minY = cells.Min(c => c.y), maxY = cells.Max(c => c.y);
                var board = B("ca-board").Var("w", (maxX - minX + 1).ToString()).Var("h", (maxY - minY + 1).ToString());

                // each layer its own box: the client keeps an element by its place, so only what is new animates
                var tiles = B("ca-tiles");
                foreach (var ((x, y), (t, r)) in b)
                {
                    bool isLast = last is { } l && l.x == x && l.y == y && !g.Over;
                    tiles.Add(At(UiNode.Img("ca-tile" + (isLast ? " last" : "") + (isLast && following ? " ui-focus" : ""), TileUrl(t)), x - minX, y - minY)
                        .Var("r", r * 90 + "deg"));
                }

                var followers = B("ca-followers");
                foreach (var m in g.MeepleList().Select(Parse))
                {
                    if (!b.TryGetValue((m.x, m.y), out var tile)) continue;
                    var f = Geo(tile.t, tile.r).FirstOrDefault(f => f.Kind.ToString() == m.kind && f.Keys.Contains(m.key));
                    if (f == null) continue;
                    followers.Add(At(Meeple("ca-meeple" + (m.kind == "F" ? " farmer" : ""), g.Color(m.seat)), m.x - minX, m.y - minY)
                        .Var("mx", Num(f.X)).Var("my", Num(f.Y)));
                }

                var play = B("ca-play");
                foreach (var (x, y) in spots)
                {
                    if (pick is { } p0 && p0.x == x && p0.y == y) continue;
                    var s = Btn("ca-spot", "", nameof(PickCell), new() { { "x", x.ToString() }, { "y", y.ToString() } });
                    s.Text = null;
                    play.Add(At(s, x - minX, y - minY));
                }
                if (pick is { } p)
                {
                    var gh = Btn("ca-ghost" + (mine ? " mine" : ""), "", mine ? nameof(RotateTile) : null, null, !mine);
                    gh.Text = null;
                    gh.Url = TileUrl(g.Cur());
                    if (mine) gh.Add(UiNode.T("ca-turnmark", "⟳"));
                    play.Add(At(gh, p.x - minX, p.y - minY).Var("r", g.Rot() * 90 + "deg"));
                }
                if (following && last is { } lt && g.Left(me!) > 0)
                    foreach (var f in g.MeepleOptions(b, lt.x, lt.y))
                    {
                        var dot = Btn("ca-dot k" + f.Kind, "", nameof(PlaceMeeple), new() { { "kind", f.Kind.ToString() }, { "key", f.Key.ToString() } });
                        dot.Text = null;
                        play.Add(At(dot.Add(Meeple("ca-mp", g.Color(me!))), lt.x - minX, lt.y - minY).Var("mx", Num(f.X)).Var("my", Num(f.Y)));
                    }

                // what the last turn scored: a number over each feature, a line over the map
                var evs = Events();
                string parity = int.TryParse(g.GameData.Attributes.GetValueOrDefault("ev", "0"), out var ev) && ev % 2 == 0 ? " a" : " b";
                var floats = B("ca-floats");
                var seen = new Dictionary<string, int>();
                foreach (var e in evs)
                {
                    string where = e.x + "," + e.y;
                    int i = seen.GetValueOrDefault(where);
                    seen[where] = i + 1;
                    floats.Add(UiNode.T("ca-float" + parity, "+" + e.pts).Var("x", Num(e.x - minX)).Var("y", Num(e.y - minY))
                        .Var("c", g.Color(e.seat)).Var("i", i.ToString()));
                }
                board.Add(tiles, followers, play, floats);

                var fit = Btn("ca-fit", "⤢", "@fit");
                string line = string.Join(" · ", evs.Select(e => $"{(e.seat == me ? L("You", "Вы", "אתה") : Name(e.seat))} +{e.pts} {KindName(e.kind)}"));
                return B("ca-map ui-pan", null, board, fit, UiNode.T("ca-toast" + (evs.Count > 0 ? parity : ""), line));
            }

            private List<(string seat, int pts, string kind, double x, double y)> Events()
                => g.GameData.Attributes.GetValueOrDefault("evs", "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(e => e.Split(','))
                    .Where(p => p.Length == 5)
                    .Select(p => (p[0], int.Parse(p[1]), p[2], double.Parse(p[3], CultureInfo.InvariantCulture), double.Parse(p[4], CultureInfo.InvariantCulture)))
                    .ToList();

            // ---- the bottom: the tile to lay, what to do now, the buttons; at the end the scores in full ----
            private UiNode Act()
            {
                var box = B("ca-act");
                if (g.Over)
                {
                    bool won = me != null && g.GameData.Attributes.GetValueOrDefault("winnerIds", "").Split(',').Contains(me);
                    box.Add(UiNode.T("ca-result" + (won ? " win" : ""), g.ResultText(lang)));
                    box.Add(Table());
                    box.Add(B("ca-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                string turn = g.GameData.CurrentTurnId ?? "";
                bool mine = me != null && me == turn && g.MyTurn(me);
                bool placing = g.Phase() == "place" && g.Cur() >= 0;
                var pick = g.Pick();

                UiNode next;
                if (placing)
                {
                    next = mine ? Btn("ca-next mine", "", nameof(RotateTile)) : B("ca-next");
                    next.Text = null;
                    next.Add(UiNode.Img("", TileUrl(g.Cur())));
                    if (mine) next.Add(UiNode.T("ca-turnmark", "⟳"));
                    next.Var("r", g.Rot() * 90 + "deg");
                }
                else next = B("ca-next fol", null, Meeple("ca-mp", g.Color(turn)), UiNode.T("ca-fl", "×" + g.Left(turn)));

                var btns = B("ca-btns");
                if (mine && placing)
                    btns.Add(Btn("ui-btn primary", "✓ " + L("Lay the tile", "Положить тайл", "הנח את האריח"), nameof(PlaceTile), null, pick == null));
                if (mine && !placing)
                    btns.Add(Btn("ui-btn", L("No follower", "Без подданного", "בלי חייל"), nameof(SkipMeeple)));
                return box.Add(next, B("ca-side", null, UiNode.T("ca-now" + (mine ? " mine" : ""), Now(mine, placing, pick != null)), btns));
            }

            private string Now(bool mine, bool placing, bool picked)
            {
                string who = Name(g.GameData.CurrentTurnId ?? "");
                if (!mine)
                    return placing ? L($"{who} is laying a tile.", $"{who} кладёт тайл.", $"{who} מניח אריח.")
                                   : L($"{who} may put a follower on the tile.", $"{who} может поставить подданного.", $"{who} יכול להציב חייל על האריח.");
                if (!placing) return L("Tap a spot on your tile to put a follower there.", "Нажмите на точку на тайле, чтобы поставить подданного.", "הקש על נקודה באריח כדי להציב שם חייל.");
                return picked ? L("Tap the tile to turn it, then lay it.", "Нажмите на тайл, чтобы повернуть, и положите его.", "הקש על האריח כדי לסובב אותו, ואז הנח.")
                              : L("Your turn: tap a green square.", "Ваш ход: нажмите на зелёный квадрат.", "תורך: הקש על ריבוע ירוק.");
            }

            // the end: every player's points by city, road, monastery and farm
            private UiNode Table()
            {
                var t = B("ca-tbl");
                t.Add(B("ca-tr head", null, UiNode.T("ca-td n", ""),
                    UiNode.T("ca-td", L("City", "Город", "עיר")), UiNode.T("ca-td", L("Road", "Дорога", "דרך")),
                    UiNode.T("ca-td", L("Mon.", "Мон.", "מנזר")), UiNode.T("ca-td", L("Farm", "Поле", "שדה")),
                    UiNode.T("ca-td sum", L("Total", "Итого", "סה״כ"))));
                foreach (var s in g.Order().OrderByDescending(g.Pts))
                {
                    var sc = g.Breakdown(s);
                    t.Add(B("ca-tr" + (s == me ? " me" : ""), null,
                        B("ca-td n", null, Meeple("ca-mp", g.Color(s)), UiNode.T("", Name(s))),
                        UiNode.T("ca-td", sc[0].ToString()), UiNode.T("ca-td", sc[1].ToString()),
                        UiNode.T("ca-td", sc[2].ToString()), UiNode.T("ca-td", sc[3].ToString()),
                        UiNode.T("ca-td sum", g.Pts(s).ToString())));
                }
                return t;
            }
        }
    }
}
