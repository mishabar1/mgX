using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // =====================================================================================
    // CATAN - the base game for 3-4 players, a 2D game made for a phone held upright: the players across the top, the
    // board in the middle (a "ui-pan": it fits itself; drag and pinch move it), the player's cards and what to do at the
    // bottom. The look is GameContent/games/catan/ui.css.
    //
    // The board: 19 land hexes (4 wood, 4 sheep, 4 wheat, 3 brick, 3 ore, the desert) shuffled, the number chips laid on
    // the official spiral (the desert skipped; the robber starts there), 9 harbours on the coast (four 3:1, one 2:1 a
    // resource), a ring of sea. Flat-top hexes; a corner or a side is named by its rounded coordinates, so what touches
    // what is plain geometry.
    //
    // A game: the setup (a settlement and a road each, then again in reverse order; the second settlement pays its
    // hexes); then turns: roll (a Knight may come first) - every hex of that number pays its settlements 1 and cities 2
    // (the robber's hex pays nothing; a resource the bank cannot pay to all goes to nobody, or to the one player owed it
    // as far as it goes) - or a 7: whoever holds over 7 cards gives back half, and the robber moves and robs one card;
    // then build (road 1 wood 1 brick, settlement 1 each of wood sheep wheat brick, city 2 wheat 3 ore, development card
    // 1 sheep wheat ore), trade with the bank (4:1, a harbour 3:1 or 2:1) or offer the other players a trade, play one
    // development card (Knight, Road Building, Year of Plenty, Monopoly; not one bought this turn); End turn. Longest
    // Road (5 or more) and Largest Army (3 Knights or more) are worth 2. 10 points in one's own turn wins. Pieces: 15
    // roads, 5 settlements, 4 cities each; 19 cards of each resource in the bank; 25 development cards.
    // A player's cards and development cards are theirs alone (the others see how many); the deck's order is nobody's.
    //
    // State, in GameData.Attributes. The board: terr:<hex>, num:<hex>, robber, port:<i>. The game: order, phase (setup |
    // roll | discard | robber | steal | main | freeroad | yop | mono | over), after (the phase the robber returns to),
    // setupq / setupstep, deck, lastRoll, discardq, stealopts, freeroads, yopleft, devPlayed, lroadOwner, larmyOwner,
    // offer (the seat whose trade offer stands), ev / evs (what the last step did: "kind|seat|a|b;..."), over, winnerIds.
    // A seat: res / dev / devnew (5 numbers), army, mode (road | settle | city: what the taps on the board build), tg / tw
    // (the trade being put together: what is given, what is wanted), tans (an answer to the offer), dsel (the cards picked
    // to give back), stole / lost (the card of the last robbery, to the two who know it), steps (undoable steps), lastSettle.
    // A piece: b:<corner> = "<seat>:s|c", r:<side> = seat.
    // =====================================================================================
    public class CatanGameFlow : BaseGameFlow
    {
        private const double SZ = 3.0;                       // hex circumradius
        private static readonly string[] RES = { "wood", "sheep", "wheat", "brick", "ore" };
        private const int DKNIGHT = 0, DVP = 1, DROAD = 2, DYOP = 3, DMONO = 4;
        private const int SEATS = 4, BANK = 19, ROADS = 15, SETTLEMENTS = 5, CITIES = 4;
        /// <summary>The players' colours, in the order of play.</summary>
        private static readonly string[] COLORS = { "#d94444", "#2b6fd9", "#f2f2f2", "#e8a33d" };

        public override int MinPlayers => 3;
        public override string? Css => "catan/ui.css";
        public CatanGameFlow(GameData gameData) : base(gameData) { gameData.GameType = GameTypeEnum.CATAN; }

        // ============================ the board's geometry (computed once) ============================
        private static readonly List<(int q, int r)> HEXES = new();
        private static readonly List<(double x, double z)> HEXPOS = new();
        private static readonly List<string[]> HEXC = new();                       // hex -> its 6 corners
        private static readonly Dictionary<string, (double x, double z)> CPOS = new();
        private static readonly Dictionary<string, List<int>> CHEX = new();        // corner -> the hexes it touches
        private static readonly Dictionary<string, List<string>> CADJ = new();     // corner -> the corners next to it
        private static readonly Dictionary<string, List<string>> CEDGE = new();    // corner -> its sides
        private static readonly List<string> EDGES = new();
        private static readonly Dictionary<string, (string a, string b)> EC = new();
        private static readonly List<(string a, string b)> PORTSPOTS = new();      // the 9 harbours' coastal corner pairs
        private static readonly List<(double x, double z)> SEA = new();            // the sea ring round the island
        private static readonly List<int> SPIRAL = new();                          // hexes, outside in
        /// <summary>Half the board's width and height (the sea ring included).</summary>
        private static readonly double BX = SZ * 1.5 * 3 + SZ, BZ = SZ * Math.Sqrt(3) * 3 + SZ * Math.Sqrt(3) / 2;

        private static string K(double x, double z)
            => x.ToString("0.0", CultureInfo.InvariantCulture) + "_" + z.ToString("0.0", CultureInfo.InvariantCulture);

        static CatanGameFlow()
        {
            // flat-top hexes (the tile art): corners at 0°, 60°, … 300°
            for (int q = -2; q <= 2; q++) for (int r = -2; r <= 2; r++)
                if (Math.Abs(q + r) <= 2) { HEXES.Add((q, r)); HEXPOS.Add((SZ * 1.5 * q, SZ * Math.Sqrt(3) * (r + q / 2.0))); }

            for (int i = 0; i < HEXES.Count; i++)
            {
                var cs = new string[6];
                for (int k = 0; k < 6; k++)
                {
                    double a = Math.PI / 180 * (60 * k);
                    double x = HEXPOS[i].x + SZ * Math.Cos(a), z = HEXPOS[i].z + SZ * Math.Sin(a);
                    var key = K(x, z); cs[k] = key;
                    if (!CPOS.ContainsKey(key)) { CPOS[key] = (x, z); CHEX[key] = new(); CADJ[key] = new(); CEDGE[key] = new(); }
                    if (!CHEX[key].Contains(i)) CHEX[key].Add(i);
                }
                HEXC.Add(cs);
                for (int k = 0; k < 6; k++)
                {
                    string a = cs[k], b = cs[(k + 1) % 6];
                    string e = string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
                    if (!EC.ContainsKey(e))
                    {
                        EDGES.Add(e); EC[e] = (a, b);
                        CEDGE[a].Add(e); CEDGE[b].Add(e);
                        CADJ[a].Add(b); CADJ[b].Add(a);
                    }
                }
            }

            // the number chips' spiral: the outer ring, the middle ring, the centre - each ring walked by angle
            int Ring((int q, int r) h) { int s = -h.q - h.r; return Math.Max(Math.Abs(h.q), Math.Max(Math.Abs(h.r), Math.Abs(s))); }
            foreach (var ring in new[] { 2, 1, 0 })
                SPIRAL.AddRange(Enumerable.Range(0, HEXES.Count).Where(i => Ring(HEXES[i]) == ring)
                    .OrderBy(i => Math.Atan2(HEXPOS[i].z, HEXPOS[i].x)));

            // 9 harbours on the coast: the coastal corners make a loop of 30; spaced as on the board
            var coast = CPOS.Keys.Where(c => CHEX[c].Count < 3).OrderBy(c => Math.Atan2(CPOS[c].z, CPOS[c].x)).ToList();
            foreach (var s in new[] { 0, 3, 7, 10, 13, 17, 20, 23, 27 })
            {
                int i = s;
                while (!CADJ[coast[i % coast.Count]].Contains(coast[(i + 1) % coast.Count])) i++;   // a pair on one side
                PORTSPOTS.Add((coast[i % coast.Count], coast[(i + 1) % coast.Count]));
            }

            for (int q = -3; q <= 3; q++) for (int r = -3; r <= 3; r++)
            {
                int s = -q - r;
                if (Math.Max(Math.Abs(q), Math.Max(Math.Abs(r), Math.Abs(s))) == 3)
                    SEA.Add((SZ * 1.5 * q, SZ * Math.Sqrt(3) * (r + q / 2.0)));
            }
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
            var rnd = new Random();
            var a = GameData.Attributes;
            var seats = GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList();
            foreach (var k in a.Keys.Where(k => k.Contains(':') && !k.StartsWith("opt:")).ToList()) a.Remove(k);
            foreach (var k in new[] { "over", "winnerIds", "lroadOwner", "larmyOwner", "lastRoll", "ev", "evs", "offer", "discardq",
                                      "stealopts", "freeroads", "yopleft", "devPlayed", "after" }) a.Remove(k);
            Set("order", string.Join(",", seats));

            // the terrain, and the numbers on the official spiral (the desert skipped: the robber starts there)
            var terr = new List<string>();
            terr.AddRange(Enumerable.Repeat("wood", 4)); terr.AddRange(Enumerable.Repeat("sheep", 4));
            terr.AddRange(Enumerable.Repeat("wheat", 4)); terr.AddRange(Enumerable.Repeat("brick", 3));
            terr.AddRange(Enumerable.Repeat("ore", 3)); terr.Add("desert");
            Shuffle(terr, rnd);
            var nums = new Queue<int>(new[] { 5, 2, 6, 3, 8, 10, 9, 12, 11, 4, 8, 10, 9, 4, 5, 6, 3, 11 });
            for (int i = 0; i < HEXES.Count; i++) Set("terr:" + i, terr[i]);
            foreach (var i in SPIRAL)
                if (terr[i] == "desert") Set("robber", i.ToString());
                else Set("num:" + i, nums.Dequeue().ToString());

            // harbours: four 3:1 and one 2:1 of each resource
            var kinds = new List<string> { "any", "any", "any", "any", "wood", "sheep", "wheat", "brick", "ore" };
            Shuffle(kinds, rnd);
            for (int i = 0; i < PORTSPOTS.Count; i++) Set("port:" + i, kinds[i]);

            var deck = new List<int>();
            deck.AddRange(Enumerable.Repeat(DKNIGHT, 14)); deck.AddRange(Enumerable.Repeat(DVP, 5));
            deck.AddRange(Enumerable.Repeat(DROAD, 2)); deck.AddRange(Enumerable.Repeat(DYOP, 2)); deck.AddRange(Enumerable.Repeat(DMONO, 2));
            Shuffle(deck, rnd);
            Set("deck", string.Join(",", deck));

            foreach (var s in seats)
            {
                SetInts("res:" + s, new int[5]); SetInts("dev:" + s, new int[5]); SetInts("devnew:" + s, new int[5]);
                Set("army:" + s, "0");
            }
            Set("phase", "setup"); Set("setupstep", "s");
            var q = seats.Concat(Enumerable.Reverse(seats)).ToList();       // there and back
            Set("setupq", string.Join(",", q));
            GameData.CurrentTurnId = q[0];
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;
        protected override Task<bool> IsEndGame() => Task.FromResult(Over);
        protected override List<PlayerData> GetGameWinners()
        {
            var set = ListAttr("winnerIds").ToHashSet();
            return GameData.Players.Where(p => set.Contains(p.Id)).ToList();
        }

        public override string ResultText(string lang)
        {
            var w = ListAttr("winnerIds");
            if (!Over || w.Count == 0) return "";
            int vp = VP(w[0]);
            return T(lang, $"{Name(w[0])} wins with {vp} points!", $"{Name(w[0])} побеждает: {vp} очков!", $"{Name(w[0])} ניצח עם {vp} נקודות!");
        }

        // A player's cards and development cards are theirs alone (the end shows them all); the deck's order is nobody's.
        public override bool HasHiddenInfo => true;
        public override void RedactFor(GameData view, string? userId)
        {
            RedactAllKeys(view, new[] { "deck" });
            if (view.Attributes.ContainsKey("over")) return;
            var mine = SeatIdsOf(view, userId);
            foreach (var k in view.Attributes.Keys.Where(k => new[] { "res:", "dev:", "devnew:", "dsel:", "stole:", "lost:" }.Any(k.StartsWith)
                                                             && !mine.Contains(k.Substring(k.IndexOf(':') + 1))).ToList())
                view.Attributes.Remove(k);
        }

        // ============================ state helpers ============================
        private static void Shuffle<T>(List<T> list, Random rnd)
        { for (int i = list.Count - 1; i > 0; i--) { int j = rnd.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); } }

        private string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "") ?? "";
        private void Set(string k, string v) => GameData.Attributes[k] = v;
        private void Del(string k) => GameData.Attributes.Remove(k);
        private int Num(string k) => int.TryParse(Attr(k), out var v) ? v : 0;
        private int[] Ints(string k) => Attr(k).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray() is var a && a.Length == 5 ? a : new int[5];
        private void SetInts(string k, int[] v) => Set(k, string.Join(",", v));
        private List<string> ListAttr(string k) => Attr(k).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        private string Phase => Attr("phase");
        private List<string> Order => ListAttr("order");
        private bool Over => GameData.Attributes.ContainsKey("over");
        private string Cur => GameData.CurrentTurnId ?? "";
        private string Name(string id) { var p = GameData.Players.Find(x => x.Id == id); return p != null ? PlayerDisplayName(p) : "?"; }
        private string Color(string seat) => COLORS[Math.Max(0, Order.IndexOf(seat)) % COLORS.Length];
        private bool IsAISeat(string id) => GameData.Players.FirstOrDefault(p => p.Id == id)?.Type == PlayerTypeEnum.AI;
        private static string Arg(ExecuteActionData d, string key) => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";
        private static int IntArg(ExecuteActionData d, string key) => int.TryParse(Arg(d, key), out var v) ? v : -1;

        private (string owner, bool city)? BuildingAt(string corner)
        {
            var v = Attr("b:" + corner);
            if (v == "") return null;
            var p = v.Split(':'); return (p[0], p[1] == "c");
        }
        private string RoadAt(string edge) => Attr("r:" + edge);
        private IEnumerable<string> SeatCorners(string seat) => CPOS.Keys.Where(c => BuildingAt(c)?.owner == seat);
        private IEnumerable<string> SeatRoads(string seat) => EDGES.Where(e => RoadAt(e) == seat);
        private int PieceCount(string seat, bool city) => SeatCorners(seat).Count(c => BuildingAt(c)!.Value.city == city);
        private int Cards(string seat) => Ints("res:" + seat).Sum();
        private int DevCards(string seat) => Ints("dev:" + seat).Sum() + Ints("devnew:" + seat).Sum();
        /// <summary>What is left in the bank of a resource: 19 less what the players hold.</summary>
        private int BankLeft(int res) => BANK - Order.Sum(s => Ints("res:" + s)[res]);

        /// <summary>A player's points; with hidden ones (Victory Point cards) only when they count for the one who asks.</summary>
        private int VP(string seat, bool hidden = true)
        {
            int v = 0;
            foreach (var c in SeatCorners(seat)) v += BuildingAt(c)!.Value.city ? 2 : 1;
            if (Attr("lroadOwner") == seat) v += 2;
            if (Attr("larmyOwner") == seat) v += 2;
            if (hidden) v += Ints("dev:" + seat)[DVP] + Ints("devnew:" + seat)[DVP];
            return v;
        }

        private static readonly int[] COST_ROAD = { 1, 0, 0, 1, 0 };          // wood + brick
        private static readonly int[] COST_SETTLE = { 1, 1, 1, 1, 0 };        // wood + sheep + wheat + brick
        private static readonly int[] COST_CITY = { 0, 0, 2, 0, 3 };          // 2 wheat + 3 ore
        private static readonly int[] COST_DEV = { 0, 1, 1, 0, 1 };           // sheep + wheat + ore
        private bool Has(string seat, int[] cost) => Ints("res:" + seat).Zip(cost, (a, b) => a >= b).All(x => x);
        private void Pay(string seat, int[] cost) { var r = Ints("res:" + seat); for (int i = 0; i < 5; i++) r[i] -= cost[i]; SetInts("res:" + seat, r); }
        private void Gain(string seat, int res, int n = 1) { var r = Ints("res:" + seat); r[res] += n; SetInts("res:" + seat, r); }

        /// <summary>The bank's rate for a resource the player gives: 2 (its own 2:1 harbour), 3 (a 3:1 harbour) or 4.</summary>
        private int Rate(string seat, int res)
        {
            bool any = false, two = false;
            for (int i = 0; i < PORTSPOTS.Count; i++)
            {
                var kind = Attr("port:" + i);
                foreach (var c in new[] { PORTSPOTS[i].a, PORTSPOTS[i].b })
                    if (BuildingAt(c)?.owner == seat) { if (kind == "any") any = true; else if (kind == RES[res]) two = true; }
            }
            return two ? 2 : any ? 3 : 4;
        }

        // ============================ what may be built where ============================
        private bool CanSettle(string corner, string seat, bool setup)
        {
            if (!CPOS.ContainsKey(corner) || BuildingAt(corner) != null) return false;
            if (CADJ[corner].Any(n => BuildingAt(n) != null)) return false;            // two sides from any other building
            return setup || CEDGE[corner].Any(e => RoadAt(e) == seat);                 // on one's own road
        }
        private bool CanRoad(string edge, string seat, string? mustTouchCorner)
        {
            if (!EC.ContainsKey(edge) || RoadAt(edge) != "") return false;
            var (a, b) = EC[edge];
            if (mustTouchCorner != null) return a == mustTouchCorner || b == mustTouchCorner;
            foreach (var c in new[] { a, b })
            {
                var bl = BuildingAt(c);
                if (bl?.owner == seat) return true;                                    // from one's own building
                if (bl != null) continue;                                              // another's building stops the road
                if (CEDGE[c].Any(e2 => e2 != edge && RoadAt(e2) == seat)) return true; // on from one's own road
            }
            return false;
        }
        private bool CanCity(string corner, string seat) { var bl = BuildingAt(corner); return bl?.owner == seat && !bl.Value.city; }

        // what the player may build now with what they hold (the markers on the board, the buttons)
        private bool MayRoad(string seat) => Has(seat, COST_ROAD) && SeatRoads(seat).Count() < ROADS && EDGES.Any(e => CanRoad(e, seat, null));
        private bool MaySettle(string seat) => Has(seat, COST_SETTLE) && PieceCount(seat, false) < SETTLEMENTS && CPOS.Keys.Any(c => CanSettle(c, seat, false));
        private bool MayCity(string seat) => Has(seat, COST_CITY) && PieceCount(seat, true) < CITIES && SeatCorners(seat).Any(c => CanCity(c, seat));
        private bool MayDev(string seat) => Has(seat, COST_DEV) && ListAttr("deck").Count > 0;
        /// <summary>A development card the player may play now: one a turn, not bought this turn; a Knight before the roll too.</summary>
        private bool MayPlay(string seat, int kind)
            => seat == Cur && !Over && kind != DVP && Attr("devPlayed") != "1" && Ints("dev:" + seat)[kind] > 0
               && (Phase == "main" || Phase == "roll" && kind == DKNIGHT);

        // ============================ what a move did; undo ============================
        private List<string> moveEvs = new();
        private void Ev(string kind, string seat, string x = "", string y = "") => moveEvs.Add(string.Join("|", kind, seat, x, y));

        /// <summary>One step of a player: an undo point (an undoable step), the step, then what it did. A step that cannot
        /// be undone (dice, a card drawn, another player's part) leaves nothing to undo before it.</summary>
        private void Step(string seat, Action act, bool undoable)
        {
            if (undoable) SaveUndoPoint();
            moveEvs = new();
            act();
            if (moveEvs.Count > 0) { Set("ev", (Num("ev") + 1).ToString()); Set("evs", string.Join(";", moveEvs)); }
            if (!undoable) Del("steps:" + seat);
            else if (!Over && Cur == seat) Set("steps:" + seat, (Num("steps:" + seat) + 1).ToString());
        }

        // ============================ the moves ============================
        private bool Mine(ExecuteActionData d) => !Over && d.Player!.Id == Cur;

        [GameAction]
        public async Task RollDice(ExecuteActionData d)
        {
            if (Mine(d) && Phase == "roll") Step(Cur, () => DoRoll(Cur, new Random()), false);
            await Task.CompletedTask;
        }

        /// <summary>What a tap on the board builds (args kind road | settle | city; the same again: nothing).</summary>
        [GameAction]
        public async Task SetMode(ExecuteActionData d)
        {
            string kind = Arg(d, "kind");
            if (Mine(d) && Phase == "main" && kind is "road" or "settle" or "city")
                if (Attr("mode:" + Cur) == kind) Del("mode:" + Cur); else Set("mode:" + Cur, kind);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task BuildSettlement(ExecuteActionData d)
        {
            string seat = d.Player!.Id, c = Arg(d, "corner");
            if (!Mine(d)) { }
            else if (Phase == "setup" && Attr("setupstep") == "s" && CanSettle(c, seat, true)) Step(seat, () => SetupSettle(seat, c), true);
            else if (Phase == "main" && MaySettle(seat) && CanSettle(c, seat, false)) Step(seat, () => Settle(seat, c), true);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task BuildRoad(ExecuteActionData d)
        {
            string seat = d.Player!.Id, e = Arg(d, "edge");
            if (!Mine(d)) { }
            else if (Phase == "setup" && Attr("setupstep") == "r" && CanRoad(e, seat, Attr("lastSettle:" + seat))) Step(seat, () => SetupRoad(seat, e), false);
            else if (Phase == "freeroad" && CanRoad(e, seat, null)) Step(seat, () => FreeRoad(seat, e), false);
            else if (Phase == "main" && MayRoad(seat) && CanRoad(e, seat, null)) Step(seat, () => Road(seat, e), true);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task BuildCity(ExecuteActionData d)
        {
            string seat = d.Player!.Id, c = Arg(d, "corner");
            if (Mine(d) && Phase == "main" && MayCity(seat) && CanCity(c, seat)) Step(seat, () => City(seat, c), true);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task BuyDev(ExecuteActionData d)
        {
            if (Mine(d) && Phase == "main" && MayDev(Cur)) Step(Cur, () => DrawDev(Cur), false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task PlayDev(ExecuteActionData d)
        {
            int kind = IntArg(d, "kind");
            if (Mine(d) && kind is >= 0 and <= 4 && MayPlay(Cur, kind)) Step(Cur, () => Play(Cur, kind), false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task MoveRobber(ExecuteActionData d)
        {
            int hex = IntArg(d, "hex");
            if (Mine(d) && Phase == "robber" && hex >= 0 && hex < HEXES.Count && Attr("robber") != hex.ToString())
                Step(Cur, () => Robber(Cur, hex, new Random()), false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task Steal(ExecuteActionData d)
        {
            string v = Arg(d, "victim");
            if (Mine(d) && Phase == "steal" && ListAttr("stealopts").Contains(v))
                Step(Cur, () => { Rob(Cur, v, new Random()); Del("stealopts"); Set("phase", After()); }, false);
            await Task.CompletedTask;
        }

        /// <summary>A card more (dir +) or less (dir -) of a resource among those picked to give back on a 7.</summary>
        [GameAction]
        public async Task DiscardStep(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int r = IntArg(d, "res");
            if (!Over && Phase == "discard" && ListAttr("discardq").Contains(seat) && r is >= 0 and <= 4)
            {
                var sel = Ints("dsel:" + seat);
                if (Arg(d, "dir") == "-") { if (sel[r] > 0) sel[r]--; }
                else if (sel[r] < Ints("res:" + seat)[r] && sel.Sum() < Cards(seat) / 2) sel[r]++;
                SetInts("dsel:" + seat, sel);
            }
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task DiscardCards(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            if (!Over && Phase == "discard" && ListAttr("discardq").Contains(seat) && Ints("dsel:" + seat).Sum() == Cards(seat) / 2)
                Step(seat, () => Discard(seat, Ints("dsel:" + seat)), false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task PickYop(ExecuteActionData d)
        {
            int r = IntArg(d, "res");
            if (Mine(d) && Phase == "yop" && r is >= 0 and <= 4 && BankLeft(r) > 0)
                Step(Cur, () =>
                {
                    Gain(Cur, r);
                    Ev("yop", Cur, r.ToString());
                    int left = Num("yopleft") - 1;
                    if (left > 0 && Enumerable.Range(0, 5).Any(x => BankLeft(x) > 0)) Set("yopleft", left.ToString());
                    else { Del("yopleft"); Set("phase", "main"); }
                }, false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task PickMono(ExecuteActionData d)
        {
            int r = IntArg(d, "res");
            if (Mine(d) && Phase == "mono" && r is >= 0 and <= 4) Step(Cur, () => Monopoly(Cur, r), false);
            await Task.CompletedTask;
        }

        // ---- trading: the player puts a trade together (what they give, what they want), then the bank takes it at its
        // rates, or it is offered to the others: each says yes or no, and the player trades with one who said yes ----
        [GameAction]
        public async Task TradeStep(ExecuteActionData d)
        {
            string side = Arg(d, "side") == "w" ? "tw:" : "tg:";
            int r = IntArg(d, "res");
            if (Mine(d) && Phase == "main" && Attr("offer") == "" && r is >= 0 and <= 4)
            {
                var v = Ints(side + Cur);
                if (Arg(d, "dir") == "-") { if (v[r] > 0) v[r]--; }
                else if (side == "tw:" || v[r] < Ints("res:" + Cur)[r]) v[r]++;
                SetInts(side + Cur, v);
                // one resource is not both given and wanted
                var other = side == "tg:" ? "tw:" : "tg:";
                if (v[r] > 0) { var o = Ints(other + Cur); o[r] = 0; SetInts(other + Cur, o); }
            }
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task BankTrade(ExecuteActionData d)
        {
            if (Mine(d) && Phase == "main" && Attr("offer") == "" && BankOk(Cur, Ints("tg:" + Cur), Ints("tw:" + Cur)))
                Step(Cur, () => Bank(Cur, Ints("tg:" + Cur), Ints("tw:" + Cur)), true);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task OfferTrade(ExecuteActionData d)
        {
            if (Mine(d) && Phase == "main" && Attr("offer") == "" && Ints("tg:" + Cur).Sum() > 0 && Ints("tw:" + Cur).Sum() > 0
                && Has(Cur, Ints("tg:" + Cur)))
                Step(Cur, () => Offer(Cur), false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task AnswerTrade(ExecuteActionData d)
        {
            string seat = d.Player!.Id, o = Attr("offer");
            bool yes = Arg(d, "yes") == "1";
            if (!Over && o != "" && seat != o && Order.Contains(seat) && (!yes || Has(seat, Ints("tw:" + o))))
                Step(seat, () => { Set("tans:" + seat, yes ? "1" : "0"); Ev("answer", seat, yes ? "1" : "0"); }, false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task TradeWith(ExecuteActionData d)
        {
            string w = Arg(d, "seat");
            if (Mine(d) && Attr("offer") == Cur && Attr("tans:" + w) == "1" && Has(Cur, Ints("tg:" + Cur)) && Has(w, Ints("tw:" + Cur)))
                Step(Cur, () => Swap(Cur, w), false);
            await Task.CompletedTask;
        }

        /// <summary>The trade put together, or the offer standing, is dropped.</summary>
        [GameAction]
        public async Task ClearTrade(ExecuteActionData d)
        {
            if (Mine(d)) Step(Cur, () => { if (Attr("offer") != "") Ev("nodeal", Cur); EndOffer(Cur); }, false);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task EndTurn(ExecuteActionData d)
        {
            if (Mine(d) && Phase == "main") Step(Cur, () => NextTurn(Cur), false);
            await Task.CompletedTask;
        }

        // ============================ what the moves do ============================
        private void SetupSettle(string seat, string corner)
        {
            Set("b:" + corner, seat + ":s"); Set("lastSettle:" + seat, corner); Set("setupstep", "r");
            if (ListAttr("setupq").Count <= Order.Count)   // the second settlement pays its hexes
                foreach (var hi in CHEX[corner]) { int res = Array.IndexOf(RES, Attr("terr:" + hi)); if (res >= 0) Gain(seat, res); }
            Ev("settle", seat, corner);
        }

        private void SetupRoad(string seat, string edge)
        {
            Set("r:" + edge, seat);
            Ev("road", seat, edge);
            var q = ListAttr("setupq");
            q.RemoveAt(0); Set("setupq", string.Join(",", q)); Set("setupstep", "s");
            if (q.Count == 0) { Set("phase", "roll"); GameData.CurrentTurnId = Order[0]; Ev("go", Order[0]); }
            else GameData.CurrentTurnId = q[0];
        }

        private void Settle(string seat, string corner)
        {
            Pay(seat, COST_SETTLE);
            Set("b:" + corner, seat + ":s");
            Ev("settle", seat, corner);
            LongestRoad();   // a settlement can cut another's road
            KeepMode(seat);
            CheckWin(seat);
        }

        private void Road(string seat, string edge)
        {
            Pay(seat, COST_ROAD);
            Set("r:" + edge, seat);
            Ev("road", seat, edge);
            LongestRoad();
            KeepMode(seat);
            CheckWin(seat);
        }

        private void FreeRoad(string seat, string edge)
        {
            Set("r:" + edge, seat);
            Ev("road", seat, edge);
            Set("freeroads", (Num("freeroads") - 1).ToString());
            LongestRoad();
            EndFreeRoads(seat);
            CheckWin(seat);
        }

        /// <summary>Road Building ends after two roads, or when no road can be placed (none left, or nowhere).</summary>
        private void EndFreeRoads(string seat)
        {
            if (Num("freeroads") > 0 && SeatRoads(seat).Count() < ROADS && EDGES.Any(e => CanRoad(e, seat, null))) return;
            Del("freeroads");
            Set("phase", "main");
        }

        private void City(string seat, string corner)
        {
            Pay(seat, COST_CITY);
            Set("b:" + corner, seat + ":c");
            Ev("city", seat, corner);
            KeepMode(seat);
            CheckWin(seat);
        }

        /// <summary>The building mode stays while the player can build that again.</summary>
        private void KeepMode(string seat)
        {
            string m = Attr("mode:" + seat);
            if (m == "road" && !MayRoad(seat) || m == "settle" && !MaySettle(seat) || m == "city" && !MayCity(seat)) Del("mode:" + seat);
        }

        private void DrawDev(string seat)
        {
            Pay(seat, COST_DEV);
            var deck = ListAttr("deck");
            int kind = int.Parse(deck[0]); deck.RemoveAt(0); Set("deck", string.Join(",", deck));
            var dn = Ints("devnew:" + seat); dn[kind]++; SetInts("devnew:" + seat, dn);
            Ev("buydev", seat);
            KeepMode(seat);
            CheckWin(seat);   // a Victory Point card can end the game
        }

        private void Play(string seat, int kind)
        {
            var dev = Ints("dev:" + seat); dev[kind]--; SetInts("dev:" + seat, dev);
            Set("devPlayed", "1");
            Ev("dev", seat, kind.ToString());
            switch (kind)
            {
                case DKNIGHT:
                    Set("army:" + seat, (Num("army:" + seat) + 1).ToString());
                    LargestArmy();
                    Set("after", Phase);   // before the roll the turn goes back to the roll
                    Set("phase", "robber");
                    CheckWin(seat);
                    break;
                case DROAD: Set("freeroads", "2"); Set("phase", "freeroad"); EndFreeRoads(seat); break;
                case DYOP:
                    if (Enumerable.Range(0, 5).Any(r => BankLeft(r) > 0)) { Set("yopleft", "2"); Set("phase", "yop"); }
                    break;
                case DMONO: Set("phase", "mono"); break;
            }
        }

        private void Monopoly(string seat, int res)
        {
            int got = 0;
            foreach (var s in Order.Where(s => s != seat)) { var r = Ints("res:" + s); got += r[res]; r[res] = 0; SetInts("res:" + s, r); }
            Gain(seat, res, got);
            Ev("mono", seat, res.ToString(), got.ToString());
            Set("phase", "main");
        }

        private void DoRoll(string seat, Random rnd)
        {
            int a = rnd.Next(1, 7), b = rnd.Next(1, 7);
            Set("lastRoll", $"{a},{b}");
            Ev("roll", seat, a.ToString(), b.ToString());
            if (a + b != 7) { Produce(a + b); Set("phase", "main"); return; }
            // a 7: over 7 cards, half goes back (bots choose at once); then the robber
            var must = new List<string>();
            foreach (var s in Order.Where(s => Cards(s) > 7))
                if (IsAISeat(s)) Discard(s, AIDiscard(s)); else { must.Add(s); Del("dsel:" + s); }
            Set("after", "main");
            if (must.Count > 0) { Set("discardq", string.Join(",", must)); Set("phase", "discard"); }
            else Set("phase", "robber");
        }

        /// <summary>Every hex of the roll pays its buildings (not the robber's); a resource the bank cannot pay in full goes
        /// to nobody - unless one player alone is owed it: they get what is left.</summary>
        private void Produce(int roll)
        {
            int robber = Num("robber");
            var owed = Order.ToDictionary(s => s, _ => new int[5]);
            for (int i = 0; i < HEXES.Count; i++)
            {
                if (i == robber || Attr("num:" + i) != roll.ToString()) continue;
                int res = Array.IndexOf(RES, Attr("terr:" + i));
                if (res < 0) continue;
                foreach (var c in HEXC[i]) { var bl = BuildingAt(c); if (bl != null) owed[bl.Value.owner][res] += bl.Value.city ? 2 : 1; }
            }
            for (int r = 0; r < 5; r++)
            {
                var who = Order.Where(s => owed[s][r] > 0).ToList();
                int want = who.Sum(s => owed[s][r]), left = BankLeft(r);
                if (want <= left) continue;
                if (who.Count == 1) owed[who[0]][r] = left;
                else { foreach (var s in who) owed[s][r] = 0; Ev("short", "", r.ToString()); }
            }
            foreach (var s in Order)
                if (owed[s].Sum() > 0)
                {
                    for (int r = 0; r < 5; r++) if (owed[s][r] > 0) Gain(s, r, owed[s][r]);
                    Ev("gain", s, string.Join(",", owed[s]));
                }
        }

        private void Discard(string seat, int[] drop)
        {
            var res = Ints("res:" + seat);
            for (int i = 0; i < 5; i++) res[i] -= drop[i];
            SetInts("res:" + seat, res);
            Del("dsel:" + seat);
            Ev("discard", seat, drop.Sum().ToString());
            var q = ListAttr("discardq");
            if (!q.Remove(seat)) return;
            if (q.Count > 0) Set("discardq", string.Join(",", q));
            else { Del("discardq"); Set("phase", "robber"); }
        }

        private string After() { string a = Attr("after"); Del("after"); return a == "" ? "main" : a; }

        private void Robber(string seat, int hex, Random rnd)
        {
            Set("robber", hex.ToString());
            Ev("robber", seat, hex.ToString());
            var victims = HEXC[hex].Select(c => BuildingAt(c)?.owner).Where(o => o != null && o != seat && Cards(o!) > 0).Distinct().Cast<string>().ToList();
            if (victims.Count == 0) { Set("phase", After()); return; }
            if (victims.Count == 1) { Rob(seat, victims[0], rnd); Set("phase", After()); return; }
            Set("stealopts", string.Join(",", victims)); Set("phase", "steal");
        }

        private void Rob(string thief, string victim, Random rnd)
        {
            var r = Ints("res:" + victim);
            int pick = rnd.Next(r.Sum()), i = 0;
            while (pick >= r[i]) { pick -= r[i]; i++; }
            r[i]--; SetInts("res:" + victim, r); Gain(thief, i);
            Set("stole:" + thief, i.ToString()); Set("lost:" + victim, i.ToString());   // the card: only these two know it
            Ev("steal", thief, victim);
        }

        /// <summary>The bank takes a trade: each resource given in whole lots of its rate, a card wanted for each lot, none both ways.</summary>
        private bool BankOk(string seat, int[] give, int[] want)
        {
            if (give.Sum() == 0 || want.Sum() == 0 || !Has(seat, give)) return false;
            int lots = 0;
            for (int r = 0; r < 5; r++)
            {
                if (give[r] > 0 && want[r] > 0) return false;
                if (give[r] % Rate(seat, r) != 0) return false;
                lots += give[r] / Rate(seat, r);
                if (want[r] > BankLeft(r)) return false;
            }
            return lots == want.Sum();
        }

        private void Bank(string seat, int[] give, int[] want)
        {
            var r = Ints("res:" + seat);
            for (int i = 0; i < 5; i++) r[i] += want[i] - give[i];
            SetInts("res:" + seat, r);
            Ev("bank", seat, string.Join(",", give), string.Join(",", want));
            Del("tg:" + seat); Del("tw:" + seat);
            KeepMode(seat);
        }

        private void Offer(string seat)
        {
            Set("offer", seat);
            foreach (var s in Order.Where(s => s != seat)) Del("tans:" + s);
            Ev("offer", seat, Attr("tg:" + seat), Attr("tw:" + seat));
            // the bots answer at once: yes when they hold what is asked, get at least as many cards, and need one of them
            var give = Ints("tg:" + seat); var want = Ints("tw:" + seat);
            foreach (var s in Order.Where(s => s != seat && IsAISeat(s)))
            {
                var mine = Ints("res:" + s);
                bool yes = Has(s, want) && give.Sum() >= want.Sum() && Enumerable.Range(0, 5).Any(r => give[r] > 0 && mine[r] < 2);
                Set("tans:" + s, yes ? "1" : "0");
            }
        }

        private void Swap(string seat, string with)
        {
            var give = Ints("tg:" + seat); var want = Ints("tw:" + seat);
            var a = Ints("res:" + seat); var b = Ints("res:" + with);
            for (int i = 0; i < 5; i++) { a[i] += want[i] - give[i]; b[i] += give[i] - want[i]; }
            SetInts("res:" + seat, a); SetInts("res:" + with, b);
            Ev("trade", seat, with, Attr("tg:" + seat) + "/" + Attr("tw:" + seat));
            EndOffer(seat);
            KeepMode(seat);
        }

        private void EndOffer(string seat)
        {
            Del("offer"); Del("tg:" + seat); Del("tw:" + seat);
            foreach (var s in Order) Del("tans:" + s);
        }

        private void NextTurn(string seat)
        {
            // the development cards bought this turn can be played from the next one
            var dev = Ints("dev:" + seat); var dn = Ints("devnew:" + seat);
            for (int i = 0; i < 5; i++) { dev[i] += dn[i]; dn[i] = 0; }
            SetInts("dev:" + seat, dev); SetInts("devnew:" + seat, dn);
            Del("devPlayed"); Del("mode:" + seat);
            EndOffer(seat);
            var o = Order; GameData.CurrentTurnId = o[(o.IndexOf(seat) + 1) % o.Count];
            Set("phase", "roll");
            Ev("turn", Cur);
        }

        // ============================ Longest Road, Largest Army, the end ============================
        private int LongestFor(string seat)
        {
            var mine = SeatRoads(seat).ToHashSet();
            int best = 0;
            foreach (var start in mine)
                foreach (var c0 in new[] { EC[start].a, EC[start].b })
                    best = Math.Max(best, 1 + Walk(c0, new HashSet<string> { start }));
            return best;

            int Walk(string corner, HashSet<string> used)
            {
                var bl = BuildingAt(corner);
                if (bl != null && bl.Value.owner != seat) return 0;       // another's building cuts the road
                int b = 0;
                foreach (var e in CEDGE[corner])
                {
                    if (used.Contains(e) || !mine.Contains(e)) continue;
                    used.Add(e);
                    var (x, y) = EC[e];
                    b = Math.Max(b, 1 + Walk(x == corner ? y : x, used));
                    used.Remove(e);
                }
                return b;
            }
        }

        /// <summary>Longest Road: 5 or more; its holder keeps it on a tie; when the holder's road is cut and others tie for
        /// the longest, nobody has it.</summary>
        private void LongestRoad()
        {
            var len = Order.ToDictionary(s => s, LongestFor);
            string holder = Attr("lroadOwner");
            int best = len.Values.Max();
            string now;
            if (best < 5) now = "";
            else if (holder != "" && len[holder] == best) now = holder;
            else { var top = Order.Where(s => len[s] == best).ToList(); now = top.Count == 1 ? top[0] : ""; }
            if (now == holder) return;
            if (now == "") Del("lroadOwner"); else Set("lroadOwner", now);
            Ev("lroad", now, now == "" ? "" : len[now].ToString());
        }

        /// <summary>Largest Army: 3 Knights or more; taken only by more Knights than its holder's.</summary>
        private void LargestArmy()
        {
            string holder = Attr("larmyOwner");
            int need = holder == "" ? 3 : Num("army:" + holder) + 1;
            var top = Order.Where(s => Num("army:" + s) >= need).OrderByDescending(s => Num("army:" + s)).FirstOrDefault();
            if (top == null) return;
            Set("larmyOwner", top);
            Ev("larmy", top, Num("army:" + top).ToString());
        }

        /// <summary>10 points in the player's own turn win.</summary>
        private void CheckWin(string seat)
        {
            if (Over || seat != Cur || VP(seat) < 10) return;
            Set("over", "1"); Set("winnerIds", seat); Set("phase", "over");
            Ev("win", seat);
        }

        // ============================ the bot ============================
        // It settles on the richest corners, plays a Knight when the robber sits on it, builds a city, a settlement, a
        // development card now and then, a road toward a good corner; trades its surplus with the bank for what it lacks;
        // robs the leader. It answers trade offers when they are made (Offer).
        public override bool IsAITurn(PlayerData player) => !Over && player.Id == Cur;

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            string seat = player.Id;
            if (Over || Cur != seat) return false;
            switch (Phase)
            {
                case "setup":
                    if (Attr("setupstep") == "s")
                    {
                        var c = CPOS.Keys.Where(x => CanSettle(x, seat, true)).OrderByDescending(CornerScore).First();
                        Step(seat, () => SetupSettle(seat, c), false);
                    }
                    else
                    {
                        var last = Attr("lastSettle:" + seat);
                        var e = CEDGE[last].Where(x => CanRoad(x, seat, last)).OrderByDescending(x => CornerScore(EC[x].a == last ? EC[x].b : EC[x].a)).First();
                        Step(seat, () => SetupRoad(seat, e), false);
                    }
                    break;
                case "roll":
                    if (MayPlay(seat, DKNIGHT) && HEXC[Num("robber")].Any(c => BuildingAt(c)?.owner == seat)) Step(seat, () => Play(seat, DKNIGHT), false);
                    else Step(seat, () => DoRoll(seat, rnd), false);
                    break;
                case "discard": return false;   // the people give back their cards
                case "robber": { int h = BestRobberHex(seat); Step(seat, () => Robber(seat, h, rnd), false); break; }
                case "steal":
                    {
                        var v = ListAttr("stealopts").OrderByDescending(Cards).First();
                        Step(seat, () => { Rob(seat, v, rnd); Del("stealopts"); Set("phase", After()); }, false);
                        break;
                    }
                case "freeroad":
                    {
                        var e = EDGES.Where(x => CanRoad(x, seat, null)).OrderByDescending(x => Math.Max(CornerScore(EC[x].a), CornerScore(EC[x].b))).First();
                        Step(seat, () => FreeRoad(seat, e), false);
                        break;
                    }
                case "yop":
                    {
                        int r = Enumerable.Range(0, 5).Where(x => BankLeft(x) > 0).OrderBy(x => Ints("res:" + seat)[x]).First();
                        Step(seat, () => { Gain(seat, r); Ev("yop", seat, r.ToString()); int left = Num("yopleft") - 1; if (left > 0) Set("yopleft", left.ToString()); else { Del("yopleft"); Set("phase", "main"); } }, false);
                        break;
                    }
                case "mono":
                    {
                        int r = Enumerable.Range(0, 5).OrderByDescending(x => Order.Where(s => s != seat).Sum(s => Ints("res:" + s)[x])).First();
                        Step(seat, () => Monopoly(seat, r), false);
                        break;
                    }
                case "main": Step(seat, () => AIMain(seat, rnd), false); break;
                default: return false;
            }
            await Task.CompletedTask;
            return true;
        }

        /// <summary>The bot's half on a 7: always from what it has most of.</summary>
        private int[] AIDiscard(string seat)
        {
            var res = Ints("res:" + seat); var drop = new int[5];
            for (int k = Cards(seat) / 2; k > 0; k--) { int i = Array.IndexOf(res, res.Max()); res[i]--; drop[i]++; }
            return drop;
        }

        private double CornerScore(string c)
        {
            double s = 0; var kinds = new HashSet<string>();
            foreach (var hi in CHEX[c])
                if (int.TryParse(Attr("num:" + hi), out var n)) { s += 6 - Math.Abs(7 - n); kinds.Add(Attr("terr:" + hi)); }
            return s + kinds.Count * 0.6;
        }

        private int BestRobberHex(string seat)
        {
            int robber = Num("robber"), best = -1; double bestScore = -1;
            for (int i = 0; i < HEXES.Count; i++)
            {
                if (i == robber) continue;
                var owners = HEXC[i].Select(c => BuildingAt(c)?.owner).Where(o => o != null).Distinct().ToList();
                if (owners.Contains(seat)) continue;
                double sc = owners.Count == 0 ? 0 : owners.Max(o => VP(o!, false)) + (int.TryParse(Attr("num:" + i), out var n) ? (6 - Math.Abs(7 - n)) * 0.3 : 0);
                if (sc > bestScore) { bestScore = sc; best = i; }
            }
            return best < 0 ? (robber + 1) % HEXES.Count : best;
        }

        private void AIMain(string seat, Random rnd)
        {
            int robber = Num("robber");
            if (MayCity(seat)) { City(seat, SeatCorners(seat).First(c => CanCity(c, seat))); return; }
            if (MaySettle(seat)) { Settle(seat, CPOS.Keys.Where(c => CanSettle(c, seat, false)).OrderByDescending(CornerScore).First()); return; }
            if (MayPlay(seat, DKNIGHT) && HEXC[robber].Any(c => BuildingAt(c)?.owner == seat)) { Play(seat, DKNIGHT); return; }
            if (MayPlay(seat, DROAD)) { Play(seat, DROAD); return; }
            if (MayPlay(seat, DYOP)) { Play(seat, DYOP); return; }
            if (MayPlay(seat, DMONO)) { Play(seat, DMONO); return; }
            if (rnd.Next(3) == 0 && MayDev(seat)) { DrawDev(seat); return; }
            if (MayRoad(seat) && rnd.Next(2) == 0)
            {
                var e = EDGES.Where(x => CanRoad(x, seat, null)).OrderByDescending(x => Math.Max(CornerScore(EC[x].a), CornerScore(EC[x].b))).First();
                Road(seat, e); return;
            }
            // the surplus to the bank, for what it has least of
            var res = Ints("res:" + seat);
            int need = Array.IndexOf(res, res.Min());
            for (int give = 0; give < 5; give++)
            {
                int rate = Rate(seat, give);
                if (give != need && res[give] >= rate + 1 && BankLeft(need) > 0)
                {
                    var g = new int[5]; g[give] = rate; var w = new int[5]; w[need] = 1;
                    Bank(seat, g, w); return;
                }
            }
            NextTurn(seat);
        }

        // =====================================================================================
        // THE SCREEN. One viewer's whole screen, in their language: the players (points, cards, development cards, Knights,
        // Longest Road, Largest Army), the board (a "ui-pan") with green spots where the player may build, put the robber
        // or a road, the player's cards and what to do; sheets for the development cards and the trade; the sheets a
        // moment forces (giving back on a 7, whom to rob, Year of Plenty, Monopoly, answering an offer).
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly CatanGameFlow g;
            private readonly List<UiNode> pops = new();

            public Ui(CatanGameFlow flow, string? userId, string lang)
                : base(flow, userId, lang, flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList()) { g = flow; }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Catan", "Колонизаторы", "קטאן"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private bool Mine => me != null && me == g.Cur && !g.Over;
            private string Phase => g.Phase;

            private string ResName(int r) => r switch
            {
                0 => L("Lumber", "Древесина", "עצים"),
                1 => L("Wool", "Шерсть", "צמר"),
                2 => L("Grain", "Зерно", "חיטה"),
                3 => L("Brick", "Глина", "לבנים"),
                _ => L("Ore", "Руда", "עפרה"),
            };
            private string DevName(int k) => k switch
            {
                DKNIGHT => L("Knight", "Рыцарь", "אביר"),
                DVP => L("Victory Point", "Очко победы", "נקודת ניצחון"),
                DROAD => L("Road Building", "Строительство дорог", "בניית דרכים"),
                DYOP => L("Year of Plenty", "Изобилие", "שנת שפע"),
                _ => L("Monopoly", "Монополия", "מונופול"),
            };
            private string DevText(int k) => k switch
            {
                DKNIGHT => L("Move the robber and rob; counts for the Largest Army", "Передвиньте разбойника и ограбьте; в счёт самого большого войска", "הזיזו את השודד ושדדו; נספר לצבא הגדול"),
                DVP => L("1 point, hidden from the others until the end", "1 очко, скрыто от других до конца", "נקודה אחת, נסתרת מהאחרים עד הסוף"),
                DROAD => L("Build 2 roads for free", "Постройте 2 дороги бесплатно", "בנו 2 דרכים בחינם"),
                DYOP => L("Take any 2 resources from the bank", "Возьмите из банка 2 любых ресурса", "קחו מהבנק 2 משאבים כלשהם"),
                _ => L("Everyone gives you all their cards of one resource", "Все отдают вам все свои карты одного ресурса", "כולם נותנים לכם את כל הקלפים שלהם ממשאב אחד"),
            };

            private static string Pos(double x, double z, out string y)
            {
                y = Pct((z + BZ) / (2 * BZ) * 100);
                return Pct((x + BX) / (2 * BX) * 100);
            }
            private static UiNode At(UiNode n, double x, double z) { var px = Pos(x, z, out var py); return n.Var("x", px).Var("y", py); }
            private static UiNode Art(int r, string cls = "ct-art") => UiNode.Img(cls, $"catan/hex_{RES[r]}.webp");
            /// <summary>Resources as little pictures with counts ("2 wood, 1 ore").</summary>
            private static UiNode Bundle(int[] v)
            {
                var b = B("ct-bundle");
                for (int r = 0; r < 5; r++) if (v[r] > 0) b.Add(B("ct-bit", null, Art(r, "ct-art xs"), UiNode.T("ct-bit-n", v[r].ToString())));
                return b;
            }
            private static int[] Csv(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray() is var a && a.Length == 5 ? a : new int[5];

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui ct", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                var frame = B("ui-frame ct-frame", null, Top(), Players(), Map(), Bottom(), Voice());
                frame.Add(B("ct-pops", null, pops.ToArray()));
                return new List<UiNode> { B("ui ct", null, frame) };
            }

            // the top line: the way back, the dice of the last roll, the TV
            protected override UiNode Top(bool score = true)
            {
                var top = B("ui-top ct-top", null, Back(), Tv());
                var lr = g.Attr("lastRoll").Split(',', StringSplitOptions.RemoveEmptyEntries);
                if (score && lr.Length == 2)
                {
                    bool rolled = Events().Any(e => e[0] == "roll");
                    string parity = rolled ? (g.Num("ev") % 2 == 0 ? " a" : " b") : "";
                    int a = int.Parse(lr[0]), b = int.Parse(lr[1]);
                    top.Add(B("ct-dice" + parity + (a + b == 7 ? " seven" : ""), null,
                        UiNode.T("ct-die", "⚀⚁⚂⚃⚄⚅".Substring(a - 1, 1)), UiNode.T("ct-die", "⚀⚁⚂⚃⚄⚅".Substring(b - 1, 1)),
                        UiNode.T("ct-sum", (a + b).ToString())));
                }
                return top;
            }

            // ---- the players: colour, points (another's hidden points not counted), cards, development cards, Knights ----
            private UiNode Players()
            {
                var row = B("ct-pls n" + occ.Count);
                foreach (var s in g.Order)
                {
                    bool turn = !g.Over && s == g.Cur, all = s == me || g.Over;
                    row.Add(B("ct-pl" + (turn ? " turn" : "") + (s == me ? " me" : ""), null,
                        UiNode.T("ct-pl-n", Name(s)),
                        B("ct-pl-r", null,
                            UiNode.T("ct-vp", g.VP(s, all).ToString()),
                            UiNode.T("ct-cards", g.Cards(s).ToString()),
                            g.DevCards(s) > 0 ? UiNode.T("ct-devs", g.DevCards(s).ToString()) : null,
                            g.Num("army:" + s) > 0 ? UiNode.T("ct-army", g.Num("army:" + s).ToString()) : null),
                        B("ct-pl-b", null,
                            g.Attr("lroadOwner") == s ? UiNode.T("ct-badge road", L("Longest Road", "Самый длинный тракт", "הדרך הארוכה")) : null,
                            g.Attr("larmyOwner") == s ? UiNode.T("ct-badge army", L("Largest Army", "Самое большое войско", "הצבא הגדול")) : null)).Var("c", g.Color(s)));
                }
                return row;
            }

            // ---- the board ----
            private UiNode Map()
            {
                var board = B("ct-board");
                var sea = B("ct-layer");
                foreach (var (x, z) in SEA) sea.Add(At(UiNode.Img("ct-hex", "catan/hex_sea.webp"), x, z));
                board.Add(sea);
                var land = B("ct-layer");
                for (int i = 0; i < HEXES.Count; i++)
                {
                    var (x, z) = HEXPOS[i];
                    land.Add(At(UiNode.Img("ct-hex", $"catan/hex_{g.Attr("terr:" + i)}.webp"), x, z));
                    if (g.Attr("num:" + i) != "")
                    {
                        string n = g.Attr("num:" + i);
                        land.Add(At(UiNode.Img("ct-chip" + (n is "6" or "8" ? " hot" : ""), $"catan/chip_{n}.webp"), x, z + 0.4));
                    }
                }
                board.Add(land);
                // harbours: a badge out at sea, a dock on each of its two corners
                var ports = B("ct-layer");
                for (int i = 0; i < PORTSPOTS.Count; i++)
                {
                    var (a, b) = PORTSPOTS[i];
                    double mx = (CPOS[a].x + CPOS[b].x) / 2, mz = (CPOS[a].z + CPOS[b].z) / 2, len = Math.Sqrt(mx * mx + mz * mz);
                    string kind = g.Attr("port:" + i);
                    int res = Array.IndexOf(RES, kind);
                    ports.Add(At(B("ct-port", null,
                        res >= 0 ? Art(res, "ct-art port") : null,
                        UiNode.T("ct-port-n", res >= 0 ? "2:1" : "3:1")), mx * (len + 1.7) / len, mz * (len + 1.7) / len));
                    ports.Add(At(B("ct-dock"), CPOS[a].x, CPOS[a].z));
                    ports.Add(At(B("ct-dock"), CPOS[b].x, CPOS[b].z));
                }
                board.Add(ports);
                // the robber
                int robber = g.Num("robber");
                board.Add(At(UiNode.Img("ct-robber", "catan/robber.svg"), HEXPOS[robber].x - 1.2, HEXPOS[robber].z));
                // roads, settlements, cities
                var pieces = B("ct-layer");
                var fresh = Events().Where(e => e[0] is "road" or "settle" or "city").Select(e => e[2]).ToHashSet();
                foreach (var e in EDGES)
                {
                    var owner = g.RoadAt(e); if (owner == "") continue;
                    var (a, b) = EC[e];
                    pieces.Add(At(B("ct-road" + (fresh.Contains(e) ? " fresh" : "")), (CPOS[a].x + CPOS[b].x) / 2, (CPOS[a].z + CPOS[b].z) / 2)
                        .Var("a", Angle(a, b)).Var("c", g.Color(owner)));
                }
                foreach (var c in CPOS.Keys)
                {
                    var bl = g.BuildingAt(c); if (bl == null) continue;
                    pieces.Add(At(B("ct-house" + (bl.Value.city ? " city" : "") + (fresh.Contains(c) ? " fresh" : "")), CPOS[c].x, CPOS[c].z).Var("c", g.Color(bl.Value.owner)));
                }
                board.Add(pieces);
                board.Add(Spots());
                return B("ct-map ui-pan", null, board, Btn("ct-fit", "⤢", "@fit"), Toast()).Var("ar", (BX / BZ).ToString("0.####", CultureInfo.InvariantCulture));
            }

            private static string Angle(string a, string b)
                => (Math.Atan2(CPOS[b].z - CPOS[a].z, CPOS[b].x - CPOS[a].x) * 180 / Math.PI).ToString("0.#", CultureInfo.InvariantCulture) + "deg";

            /// <summary>Where the player may tap now: corners, sides or hexes.</summary>
            private UiNode Spots()
            {
                var layer = B("ct-layer spots");
                if (!Mine) return layer;
                string seat = me!, mode = g.Attr("mode:" + seat);
                void Corner(string c, string action, string cls = "") => layer.Add(At(Btn("ct-spot corner" + cls, "", action, new() { { "corner", c } }), CPOS[c].x, CPOS[c].z));
                void Side(string e) { var (a, b) = EC[e]; layer.Add(At(Btn("ct-spot side", "", nameof(BuildRoad), new() { { "edge", e } }), (CPOS[a].x + CPOS[b].x) / 2, (CPOS[a].z + CPOS[b].z) / 2).Var("a", Angle(a, b))); }
                switch (Phase)
                {
                    case "setup":
                        if (g.Attr("setupstep") == "s") foreach (var c in CPOS.Keys.Where(c => g.CanSettle(c, seat, true))) Corner(c, nameof(BuildSettlement));
                        else
                        {
                            string last = g.Attr("lastSettle:" + seat);
                            foreach (var e in CEDGE[last].Where(e => g.CanRoad(e, seat, last))) Side(e);
                            layer.Add(At(B("ct-zoom ui-focus"), CPOS[last].x, CPOS[last].z));   // the board zooms onto the settlement
                        }
                        break;
                    case "freeroad":
                        foreach (var e in EDGES.Where(e => g.CanRoad(e, seat, null))) Side(e);
                        break;
                    case "robber":
                        for (int i = 0; i < HEXES.Count; i++)
                            if (i != g.Num("robber")) layer.Add(At(Btn("ct-spot hexspot", "", nameof(MoveRobber), new() { { "hex", i.ToString() } }), HEXPOS[i].x, HEXPOS[i].z));
                        break;
                    case "main":
                        if (mode == "road" && g.MayRoad(seat)) foreach (var e in EDGES.Where(e => g.CanRoad(e, seat, null))) Side(e);
                        if (mode == "settle" && g.MaySettle(seat)) foreach (var c in CPOS.Keys.Where(c => g.CanSettle(c, seat, false))) Corner(c, nameof(BuildSettlement));
                        if (mode == "city" && g.MayCity(seat)) foreach (var c in g.SeatCorners(seat).Where(c => g.CanCity(c, seat))) Corner(c, nameof(BuildCity), " city");
                        break;
                }
                return layer;
            }

            // ---- what the last step did ----
            private List<string[]> Events() => g.Attr("evs").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('|')).Where(e => e.Length == 4).ToList();

            private UiNode Toast()
            {
                var evs = Events();
                var toast = B("ct-toast" + (evs.Count > 0 ? (g.Num("ev") % 2 == 0 ? " a" : " b") : ""));
                foreach (var e in evs)
                {
                    string kind = e[0], s = e[1], who = s == "" ? "" : Name(s);
                    UiNode? line = kind switch
                    {
                        "roll" => UiNode.T("ct-tl roll", L($"{who} rolls {int.Parse(e[2]) + int.Parse(e[3])}", $"{who}: выпало {int.Parse(e[2]) + int.Parse(e[3])}", $"{who} הטיל {int.Parse(e[2]) + int.Parse(e[3])}")),
                        "gain" => B("ct-tl gain" + (s == me ? " me" : ""), null, UiNode.T("ct-tl-w", s == me ? L("You get", "Вы получаете", "קיבלת") : who), Bundle(Csv(e[2]))),
                        "short" => UiNode.T("ct-tl", L($"The bank is short of {ResName(int.Parse(e[2]))}: nobody gets it", $"В банке не хватает: {ResName(int.Parse(e[2]))} - никто не получает", $"אין מספיק {ResName(int.Parse(e[2]))} בבנק: אף אחד לא מקבל")),
                        "settle" => UiNode.T("ct-tl", L($"{who} builds a settlement", $"{who} строит поселение", $"{who} בונה יישוב")),
                        "city" => UiNode.T("ct-tl", L($"{who} builds a city", $"{who} строит город", $"{who} בונה עיר")),
                        "road" => Phase == "setup" ? null : UiNode.T("ct-tl", L($"{who} builds a road", $"{who} строит дорогу", $"{who} בונה דרך")),
                        "buydev" => UiNode.T("ct-tl", L($"{who} buys a development card", $"{who} покупает карту развития", $"{who} קונה קלף פיתוח")),
                        "dev" => UiNode.T("ct-tl", L($"{who} plays {DevName(int.Parse(e[2]))}", $"{who} играет: {DevName(int.Parse(e[2]))}", $"{who} משחק {DevName(int.Parse(e[2]))}")),
                        "mono" => UiNode.T("ct-tl", L($"{who} takes all the {ResName(int.Parse(e[2]))}: {e[3]}", $"{who} забирает весь ресурс «{ResName(int.Parse(e[2]))}»: {e[3]}", $"{who} לוקח את כל ה{ResName(int.Parse(e[2]))}: {e[3]}")),
                        "yop" => B("ct-tl", null, UiNode.T("ct-tl-w", who), Bundle(One(int.Parse(e[2])))),
                        "discard" => UiNode.T("ct-tl", L($"{who} gives back {e[2]} cards", $"{who} сбрасывает {e[2]} карт", $"{who} מחזיר {e[2]} קלפים")),
                        "robber" => UiNode.T("ct-tl", L($"{who} moves the robber", $"{who} передвигает разбойника", $"{who} מזיז את השודד")),
                        "steal" => Steal(s, e[2]),
                        "bank" => B("ct-tl", null, UiNode.T("ct-tl-w", L($"{who} trades with the bank:", $"{who} меняется с банком:", $"{who} סוחר עם הבנק:")), Bundle(Csv(e[2])), UiNode.T("ct-tl-w", "→"), Bundle(Csv(e[3]))),
                        "offer" => s == me ? null : B("ct-tl", null, UiNode.T("ct-tl-w", L($"{who} offers", $"{who} предлагает", $"{who} מציע")), Bundle(Csv(e[2])), UiNode.T("ct-tl-w", "↔"), Bundle(Csv(e[3]))),
                        "trade" => UiNode.T("ct-tl", L($"{who} trades with {Name(e[2])}", $"{who} меняется с {Name(e[2])}", $"{who} סוחר עם {Name(e[2])}")),
                        "nodeal" => UiNode.T("ct-tl", L($"{who} takes the offer back", $"{who} отзывает предложение", $"{who} מבטל את ההצעה")),
                        "lroad" => s == "" ? UiNode.T("ct-tl", L("Nobody has the Longest Road now", "Самого длинного тракта теперь нет ни у кого", "לאף אחד אין עכשיו את הדרך הארוכה"))
                                           : UiNode.T("ct-tl big", L($"{who}: Longest Road ({e[2]})", $"{who}: самый длинный тракт ({e[2]})", $"{who}: הדרך הארוכה ({e[2]})")),
                        "larmy" => UiNode.T("ct-tl big", L($"{who}: Largest Army ({e[2]})", $"{who}: самое большое войско ({e[2]})", $"{who}: הצבא הגדול ({e[2]})")),
                        "go" => UiNode.T("ct-tl big", L("The game is on!", "Игра началась!", "המשחק התחיל!")),
                        _ => null,
                    };
                    if (line != null) toast.Add(line);
                }
                return toast;
            }

            private static int[] One(int r) { var v = new int[5]; v[r] = 1; return v; }

            /// <summary>A robbery: the card is named to the thief and the robbed one only.</summary>
            private UiNode Steal(string thief, string victim)
            {
                if (me == thief && g.Attr("stole:" + me) != "")
                    return B("ct-tl", null, UiNode.T("ct-tl-w", L($"You rob {Name(victim)}:", $"Вы грабите {Name(victim)}:", $"שדדת את {Name(victim)}:")), Bundle(One(g.Num("stole:" + me))));
                if (me == victim && g.Attr("lost:" + me) != "")
                    return B("ct-tl", null, UiNode.T("ct-tl-w", L($"{Name(thief)} robs you:", $"{Name(thief)} грабит вас:", $"{Name(thief)} שדד אותך:")), Bundle(One(g.Num("lost:" + me))));
                return UiNode.T("ct-tl", L($"{Name(thief)} robs {Name(victim)}", $"{Name(thief)} грабит {Name(victim)}", $"{Name(thief)} שודד את {Name(victim)}"));
            }

            // ---- the bottom: the player's cards, what to do now, the buttons; at the end, the table ----
            private UiNode Bottom()
            {
                var box = B("ct-act");
                if (g.Over)
                {
                    bool won = me != null && g.ListAttr("winnerIds").Contains(me);
                    box.Add(UiNode.T("ct-result" + (won ? " win" : ""), g.ResultText(lang)));
                    var t = B("ct-tbl", null, B("ct-tr head", null, UiNode.T("ct-td n", ""),
                        UiNode.T("ct-td", L("Settl.", "Посел.", "יישובים")), UiNode.T("ct-td", L("Cities", "Города", "ערים")),
                        UiNode.T("ct-td", L("Road", "Тракт", "דרך")), UiNode.T("ct-td", L("Army", "Войско", "צבא")),
                        UiNode.T("ct-td", L("Cards", "Карты", "קלפים")), UiNode.T("ct-td", L("Total", "Всего", "סה\"כ"))));
                    foreach (var s in g.Order.OrderByDescending(s => g.VP(s)))
                    {
                        int vpCards = g.Ints("dev:" + s)[DVP] + g.Ints("devnew:" + s)[DVP];
                        t.Add(B("ct-tr" + (s == me ? " me" : ""), null, UiNode.T("ct-td n", Name(s)),
                            UiNode.T("ct-td", g.PieceCount(s, false).ToString()), UiNode.T("ct-td", (g.PieceCount(s, true) * 2).ToString()),
                            UiNode.T("ct-td", g.Attr("lroadOwner") == s ? "2" : "-"), UiNode.T("ct-td", g.Attr("larmyOwner") == s ? "2" : "-"),
                            UiNode.T("ct-td", vpCards > 0 ? vpCards.ToString() : "-"), UiNode.T("ct-td sum", g.VP(s).ToString())));
                    }
                    box.Add(t);
                    box.Add(B("ct-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                if (me != null) box.Add(Hand());
                box.Add(UiNode.T("ct-now" + (Mine || Forced() ? " mine" : ""), Now()));
                var btns = B("ct-btns");
                if (Mine)
                {
                    if (Phase == "roll")
                    {
                        btns.Add(Btn("ui-btn primary ct-roll", L("Roll the dice", "Бросить кубики", "הטל קוביות"), nameof(RollDice)));
                        if (g.MayPlay(me!, DKNIGHT)) btns.Add(Btn("ui-btn", L("Play a Knight", "Сыграть рыцаря", "שחק אביר"), nameof(PlayDev), new() { { "kind", "0" } }));
                    }
                    if (Phase == "main")
                    {
                        box.Add(BuildBar());
                        btns.Add(Btn("ui-btn", L("Trade", "Торговля", "מסחר"), null).Toggles("trade"));
                        btns.Add(Btn("ui-btn primary", L("End turn", "Конец хода", "סיים תור"), nameof(EndTurn)));
                    }
                    if (g.Num("steps:" + me) > 0) btns.Add(Btn("ui-btn", L("Undo", "Отменить", "בטל"), "@undo"));
                }
                box.Add(btns);
                if (me != null) { pops.Add(DevSheet()); if (Mine && Phase == "main") pops.Add(TradeSheet()); }
                if (Forced() && ForcedSheet() is { } f) pops.Add(f);
                return box;
            }

            /// <summary>The player's own cards: a picture and a number a resource; their development cards open a sheet.</summary>
            private UiNode Hand()
            {
                var res = g.Ints("res:" + me);
                var hand = B("ct-hand");
                for (int r = 0; r < 5; r++)
                    hand.Add(B("ct-card" + (res[r] == 0 ? " none" : ""), null, Art(r), UiNode.T("ct-card-n", res[r].ToString()), UiNode.T("ct-card-l", ResName(r))));
                int devs = g.DevCards(me!);
                hand.Add(Btn("ct-devbtn" + (devs == 0 ? " none" : ""), devs.ToString(), null).Toggles("devs")
                    .Add(UiNode.T("ct-card-l", L("Develop", "Развитие", "פיתוח"))));
                return hand;
            }

            // each kind with its cost: the resource pictures as in my hand with how many it takes, green when I have
            // enough of it, red when I am short
            private UiNode BuildBar()
            {
                string seat = me!, mode = g.Attr("mode:" + seat);
                var res = g.Ints("res:" + seat);
                UiNode Kind(string kind, string label, int[] cost, bool may, string? action = null)
                {
                    var b = Btn("ct-build" + (mode == kind ? " on" : ""), label, action ?? nameof(SetMode), action == null ? new() { { "kind", kind } } : null, !may);
                    var c = B("ct-cost");
                    for (int r = 0; r < 5; r++)
                        if (cost[r] > 0) c.Add(B("ct-bit " + (res[r] >= cost[r] ? "ok" : "miss"), null, Art(r, "ct-art xs"), UiNode.T("ct-bit-n", cost[r].ToString())));
                    return b.Add(c);
                }
                return B("ct-buildbar", null,
                    Kind("road", L("Road", "Дорога", "דרך"), COST_ROAD, g.MayRoad(seat)),
                    Kind("settle", L("Settlement", "Поселение", "יישוב"), COST_SETTLE, g.MaySettle(seat)),
                    Kind("city", L("City", "Город", "עיר"), COST_CITY, g.MayCity(seat)),
                    Kind("dev", L("Dev. card", "Карта развития", "קלף פיתוח"), COST_DEV, g.MayDev(seat), nameof(BuyDev)));
            }

            private UiNode DevSheet()
            {
                var dev = g.Ints("dev:" + me); var dn = g.Ints("devnew:" + me);
                var list = B("ct-devlist");
                for (int k = 0; k < 5; k++)
                {
                    if (dev[k] + dn[k] == 0) continue;
                    list.Add(B("ct-devrow", null,
                        B("ct-devtext", null,
                            UiNode.T("ct-devname", $"{DevName(k)} ×{dev[k] + dn[k]}"),
                            UiNode.T("ct-devdesc", DevText(k)),
                            dn[k] > 0 && k != DVP ? UiNode.T("ct-devnew", L($"{dn[k]} bought this turn: from the next one", $"{dn[k]} куплено в этом ходу: со следующего", $"{dn[k]} נקנו בתור הזה: מהתור הבא")) : null),
                        k == DVP ? null : Btn("ui-btn primary ct-play", L("Play", "Сыграть", "שחק"), nameof(PlayDev), new() { { "kind", k.ToString() } }, !g.MayPlay(me!, k))));
                }
                if (dev.Sum() + dn.Sum() == 0) list.Add(UiNode.T("ui-p", L("No development cards yet.", "Карт развития пока нет.", "עדיין אין קלפי פיתוח.")));
                if (g.Attr("devPlayed") == "1" && Mine) list.Add(UiNode.T("ct-devnew", L("One card a turn: played already.", "Одна карта за ход: уже сыграна.", "קלף אחד בתור: כבר שוחק.")));
                return B("ui-pop ct-sheet", null, B("ui-sheet", null, Close("devs"), UiNode.T("ui-h1", L("Development cards", "Карты развития", "קלפי פיתוח")), list)).SetId("devs");
            }

            // ---- the trade: what I give, what I want; the bank or the players ----
            // each resource: its picture and name (on the give side as in my hand: how many I have on it, faded at 0),
            // the count picked, - +, its bank rate
            private UiNode Stepper(string side, int r, int n, bool locked, string? note = null)
            {
                var args = (string dir) => new Dictionary<string, string> { { "side", side }, { "res", r.ToString() }, { "dir", dir } };
                int have = g.Ints("res:" + me)[r];
                return B("ct-step" + (n > 0 ? " on" : ""), null,
                    B("ct-sc" + (side == "g" && have == 0 ? " none" : ""), null, Art(r),
                        side == "g" ? UiNode.T("ct-card-n", have.ToString()) : null,
                        UiNode.T("ct-card-l", ResName(r))),
                    UiNode.T("ct-step-n", n.ToString()),
                    B("ct-step-b", null,
                        Btn("ct-pm ui-stay", "−", nameof(TradeStep), args("-"), locked || n == 0),
                        Btn("ct-pm ui-stay", "+", nameof(TradeStep), args("+"), locked || side == "g" && n >= have)),
                    note == null ? null : UiNode.T("ct-rate", note));
            }

            private UiNode TradeSheet()
            {
                string seat = me!;
                var give = g.Ints("tg:" + seat); var want = g.Ints("tw:" + seat);
                var gRow = B("ct-steps"); var wRow = B("ct-steps");
                for (int r = 0; r < 5; r++)
                {
                    gRow.Add(Stepper("g", r, give[r], false, $"{g.Rate(seat, r)}:1"));
                    wRow.Add(Stepper("w", r, want[r], false));
                }
                bool any = give.Sum() > 0 && want.Sum() > 0;
                var sheet = B("ui-sheet", null, Close("trade"), UiNode.T("ui-h1", L("Trade", "Торговля", "מסחר")),
                    Label(L("You give", "Вы отдаёте", "אתם נותנים")), gRow,
                    Label(L("You get", "Вы получаете", "אתם מקבלים")), wRow,
                    UiNode.T("ct-hint", L("The bank: each resource given at its rate (under it) for one card.", "Банк: каждый ресурс по своему курсу (под ним) за одну карту.", "הבנק: כל משאב לפי השער שלו (מתחתיו) תמורת קלף אחד.")),
                    B("ct-btns", null,
                        Btn("ui-btn primary", L("Trade with the bank", "Обменять с банком", "סחר עם הבנק"), nameof(BankTrade), null, !g.BankOk(seat, give, want)),
                        Btn("ui-btn primary ui-stay", L("Offer to the players", "Предложить игрокам", "הצע לשחקנים"), nameof(OfferTrade), null, !any),
                        give.Sum() + want.Sum() > 0 ? Btn("ui-btn ui-stay", L("Clear", "Очистить", "נקה"), nameof(ClearTrade)) : null));
                return B("ui-pop ct-sheet", null, sheet).SetId("trade");
            }

            // ---- the moments that wait on the player: a sheet over everything ----
            private bool Forced()
            {
                if (me == null || g.Over) return false;
                string o = g.Attr("offer");
                return Phase == "discard" && g.ListAttr("discardq").Contains(me)
                    || Mine && Phase is "steal" or "yop" or "mono"
                    || o != "" && (o == me || g.Attr("tans:" + me) == "");
            }

            private UiNode? ForcedSheet()
            {
                string seat = me!;
                UiNode Sheet(string title, params UiNode?[] kids) => B("ct-force", null, B("ui-sheet", null, new[] { UiNode.T("ui-h1", title) }.Concat(kids).ToArray()));
                string o = g.Attr("offer");
                if (Phase == "discard" && g.ListAttr("discardq").Contains(seat))
                {
                    int need = g.Cards(seat) / 2;
                    var sel = g.Ints("dsel:" + seat); var res = g.Ints("res:" + seat);
                    var row = B("ct-steps");
                    for (int r = 0; r < 5; r++)
                    {
                        var a = (string dir) => new Dictionary<string, string> { { "res", r.ToString() }, { "dir", dir } };
                        row.Add(B("ct-step" + (sel[r] > 0 ? " on" : ""), null, Art(r), UiNode.T("ct-step-n", $"{sel[r]}/{res[r]}"),
                            B("ct-step-b", null,
                                Btn("ct-pm", "−", nameof(DiscardStep), a("-"), sel[r] == 0),
                                Btn("ct-pm", "+", nameof(DiscardStep), a("+"), sel[r] >= res[r] || sel.Sum() >= need))));
                    }
                    return Sheet(L($"A 7! Give back {need} cards", $"Семёрка! Сбросьте {need} карт", $"7! החזירו {need} קלפים"),
                        UiNode.T("ui-p", L($"You hold {g.Cards(seat)}: pick {need} ({sel.Sum()} picked).", $"У вас {g.Cards(seat)}: выберите {need} (выбрано {sel.Sum()}).", $"יש לכם {g.Cards(seat)}: בחרו {need} (נבחרו {sel.Sum()}).")),
                        row, Btn("ui-btn primary", L("Give back", "Сбросить", "החזר"), nameof(DiscardCards), null, sel.Sum() != need));
                }
                if (o != "" && o != seat)
                    return Sheet(L($"{Name(o)} offers a trade", $"{Name(o)} предлагает обмен", $"{Name(o)} מציע עסקה"),
                        B("ct-deal", null,
                            B("ct-deal-s", null, Label(L("You get", "Вы получаете", "אתם מקבלים")), Bundle(g.Ints("tg:" + o))),
                            B("ct-deal-s", null, Label(L("You give", "Вы отдаёте", "אתם נותנים")), Bundle(g.Ints("tw:" + o)))),
                        B("ct-btns", null,
                            Btn("ui-btn primary", L("Accept", "Согласиться", "קבל"), nameof(AnswerTrade), new() { { "yes", "1" } }, !g.Has(seat, g.Ints("tw:" + o))),
                            Btn("ui-btn", L("No, thanks", "Нет, спасибо", "לא, תודה"), nameof(AnswerTrade), new() { { "yes", "0" } })));
                if (o == seat)
                {
                    var list = B("ct-answers");
                    foreach (var s in g.Order.Where(s => s != seat))
                    {
                        string ans = g.Attr("tans:" + s);
                        list.Add(B("ct-ans", null, UiNode.T("ct-ans-n", Name(s)),
                            ans == "1" ? Btn("ui-btn primary", L("Trade", "Обменяться", "סחר"), nameof(TradeWith), new() { { "seat", s } }, !g.Has(s, g.Ints("tw:" + seat)))
                            : UiNode.T("ct-ans-w", ans == "0" ? L("No", "Нет", "לא") : L("Thinking…", "Думает…", "חושב…"))));
                    }
                    return Sheet(L("Your offer", "Ваше предложение", "ההצעה שלכם"),
                        B("ct-deal", null,
                            B("ct-deal-s", null, Label(L("You give", "Вы отдаёте", "אתם נותנים")), Bundle(g.Ints("tg:" + seat))),
                            B("ct-deal-s", null, Label(L("You get", "Вы получаете", "אתם מקבלים")), Bundle(g.Ints("tw:" + seat)))),
                        list, Btn("ui-btn", L("Take it back", "Отозвать", "בטל הצעה"), nameof(ClearTrade)));
                }
                if (Phase == "steal")
                {
                    var list = B("ct-answers");
                    foreach (var v in g.ListAttr("stealopts"))
                        list.Add(Btn("ui-btn primary", L($"{Name(v)} ({g.Cards(v)} cards)", $"{Name(v)} ({g.Cards(v)} карт)", $"{Name(v)} ({g.Cards(v)} קלפים)"), nameof(Steal), new() { { "victim", v } }));
                    return Sheet(L("Rob whom?", "Кого ограбить?", "את מי לשדוד?"), list);
                }
                if (Phase is "yop" or "mono")
                {
                    var row = B("ct-pick");
                    for (int r = 0; r < 5; r++)
                    {
                        var b = Btn("ct-pickres", ResName(r), Phase == "yop" ? nameof(PickYop) : nameof(PickMono), new() { { "res", r.ToString() } }, Phase == "yop" && g.BankLeft(r) == 0);
                        row.Add(b.Add(Art(r)));
                    }
                    return Phase == "yop"
                        ? Sheet(DevName(DYOP), UiNode.T("ui-p", L($"Take {g.Num("yopleft")} more from the bank.", $"Возьмите из банка ещё {g.Num("yopleft")}.", $"קחו מהבנק עוד {g.Num("yopleft")}.")), row)
                        : Sheet(DevName(DMONO), UiNode.T("ui-p", DevText(DMONO)), row);
                }
                return null;
            }

            private string Now()
            {
                string cur = Name(g.Cur);
                if (Phase == "discard")
                    return me != null && g.ListAttr("discardq").Contains(me)
                        ? L("A 7! Give back half your cards.", "Семёрка! Сбросьте половину карт.", "7! החזירו חצי מהקלפים.")
                        : L("A 7! Waiting for the cards to be given back.", "Семёрка! Ждём, пока сбросят карты.", "7! ממתינים להחזרת הקלפים.");
                if (g.Attr("offer") is var o && o != "" && o != me)
                    return L($"{Name(o)} offers a trade.", $"{Name(o)} предлагает обмен.", $"{Name(o)} מציע עסקה.");
                if (!Mine)
                    return Phase switch
                    {
                        "setup" => L($"{cur} places a {(g.Attr("setupstep") == "s" ? "settlement" : "road")}.", $"{cur} ставит {(g.Attr("setupstep") == "s" ? "поселение" : "дорогу")}.", $"{cur} מציב {(g.Attr("setupstep") == "s" ? "יישוב" : "דרך")}."),
                        "roll" => L($"{cur} rolls the dice.", $"{cur} бросает кубики.", $"{cur} מטיל קוביות."),
                        "robber" or "steal" => L($"{cur} moves the robber.", $"{cur} передвигает разбойника.", $"{cur} מזיז את השודד."),
                        _ => L($"{cur}'s turn.", $"Ход: {cur}.", $"התור של {cur}."),
                    };
                string mode = g.Attr("mode:" + me);
                return Phase switch
                {
                    "setup" => g.Attr("setupstep") == "s"
                        ? L("Place a settlement: tap a green spot.", "Поставьте поселение: нажмите на зелёную точку.", "הציבו יישוב: הקישו על נקודה ירוקה.")
                        : L("Place a road next to it: tap a green side.", "Поставьте рядом дорогу: нажмите на зелёную сторону.", "הציבו דרך לידו: הקישו על צלע ירוקה."),
                    "roll" => L("Your turn: roll the dice.", "Ваш ход: бросьте кубики.", "תורכם: הטילו קוביות."),
                    "robber" => L("Move the robber: tap a hex.", "Передвиньте разбойника: нажмите на гекс.", "הזיזו את השודד: הקישו על משושה."),
                    "steal" => L("Choose whom to rob.", "Выберите, кого ограбить.", "בחרו את מי לשדוד."),
                    "freeroad" => L($"Build a free road: tap a green side ({g.Num("freeroads")} left).", $"Постройте бесплатную дорогу: нажмите на зелёную сторону (осталось {g.Num("freeroads")}).", $"בנו דרך בחינם: הקישו על צלע ירוקה (נשארו {g.Num("freeroads")})."),
                    "yop" => DevText(DYOP),
                    "mono" => DevText(DMONO),
                    _ => mode switch
                    {
                        "road" => L("Tap a green side to build a road.", "Нажмите на зелёную сторону, чтобы построить дорогу.", "הקישו על צלע ירוקה כדי לבנות דרך."),
                        "settle" => L("Tap a green spot to build a settlement.", "Нажмите на зелёную точку, чтобы построить поселение.", "הקישו על נקודה ירוקה כדי לבנות יישוב."),
                        "city" => L("Tap a settlement to make it a city.", "Нажмите на поселение, чтобы сделать его городом.", "הקישו על יישוב כדי להפוך אותו לעיר."),
                        _ => L("Build, trade or play a card - then end your turn.", "Стройте, торгуйте, играйте карту - и закончите ход.", "בנו, סחרו או שחקו קלף - ואז סיימו את התור."),
                    },
                };
            }
        }
    }
}
