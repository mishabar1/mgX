using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // =====================================================================================
    // SMALL WORLD - the base game for 2..5 players: all 14 races and 20 special powers, a 2D game made for a phone held
    // upright (the players across the top, the map in the middle - a "ui-pan" - and the player's combo and what to do at
    // the bottom). The look is GameContent/games/smallworld/ui.css.
    //
    // The board is the scanned map (smallworld/map_N.webp); its regions are server data from regions_N.json (id, terrain,
    // water, centre cx/cy in % of the picture, symbols MINE/MAGIC/CAVERN/TRIBE, adj, isBorder), N = the players.
    //
    // A turn: Ghouls in decline conquer first (phase ghoul, then gredeploy); with no active race the player picks a combo
    // (phase pick: 1 coin onto each combo skipped; the coins on the combo taken are theirs) - or with one they ready their
    // troops (all but one token of each region back in hand; Amazons +4), may abandon regions or go into decline (the turn
    // ends, scored), then conquer (phase conquer: 2 + 1 a defending token, mountain, lair, fortress, encampment; less for
    // the powers; the last conquest may use the reinforcement die 0,0,0,1,2,3), then redeploy (phase redeploy: tokens,
    // encampments, a fortress, heroes), a Diplomat names an ally (phase diplomat), the turn is scored (1 coin a region +
    // race and power), a Stout race may then decline, and every player who lost tokens places them back (phase retreat).
    // Coins are secret until the end: each player sees only their own. Most coins wins; a tie, most tokens on the board.
    //
    // State, in GameData.Attributes. The game: order, map, round, phase, cq / cqc (the combos "race|power", the coins on
    // each), rdeck / pdeck, retq (the players still to place their retreating tokens), ev / evs (what the last step did:
    // "kind|seat|a|b;..."), over, winnerIds. A seat: race / power (active), drace / dpower (in decline), srace (a Spirit race
    // in decline), coins, gain (the last turn's score), hand, ghand (Ghouls' hand), ret (tokens to place back), conq /
    // conqOcc (regions conquered this turn / of them occupied), attacked (seats attacked this turn), died, roll (the die),
    // bers (a Berserk roll not yet used), sorc (opponents converted this turn), fortNow, dragonNow, holes, picked (the combo
    // was taken this turn: Wealthy), ally (a seat that may not attack this one until its next turn), steps (undoable steps).
    // A region: own / tok (active), dwn / dtk / drc (in decline: seat, tokens, race), lt (Lost Tribe), lair, fort, enc
    // (encampments), hole, hero (seat), and dragon:<seat> = the dragon's region.
    // =====================================================================================
    public class SmallWorldGameFlow : BaseGameFlow
    {
        public override int MinPlayers => 2;
        public override string? Css => "smallworld/ui.css";

        public SmallWorldGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.SMALL_WORLD;
        }

        private const int SEATS = 5, COMBOS = 6, CAMPS = 5, FORTS = 6;
        /// <summary>The players' colours, in the order of play.</summary>
        private static readonly string[] COLORS = { "#d94444", "#2b6fd9", "#e9e9e9", "#e8a33d", "#8b5cf6" };

        // ============================== races & powers (the numbers are read off the banners) ==============================
        internal record Race(string Key, int Tokens);
        internal record Power(string Key, int Tokens);

        private static readonly List<Race> RACES = new()
        {
            new("amazons", 6), new("dwarves", 3), new("elves", 6), new("ghouls", 5), new("giants", 6), new("halflings", 6), new("humans", 5),
            new("orcs", 5), new("ratmen", 8), new("skeletons", 6), new("sorcerers", 5), new("tritons", 6), new("trolls", 5), new("wizards", 5),
        };
        private static readonly List<Power> POWERS = new()
        {
            new("alchemist", 4), new("berserk", 4), new("bivouacking", 5), new("commando", 4), new("diplomat", 5), new("dragonmaster", 5),
            new("flying", 5), new("forest", 4), new("fortified", 3), new("heroic", 5), new("hill", 4), new("merchant", 2), new("mounted", 5),
            new("pillaging", 5), new("seafaring", 5), new("spirit", 5), new("stout", 4), new("swamp", 4), new("underworld", 5), new("wealthy", 4),
        };
        private static Race R(string k) => RACES.First(r => r.Key == k);
        private static Power P(string k) => POWERS.First(p => p.Key == k);

        // ============================== the board ==============================
        internal class Region
        {
            public int id { get; set; }
            public string terrain { get; set; } = "";
            public string water { get; set; } = "";
            public double cx { get; set; }
            public double cy { get; set; }
            public List<string> symbols { get; set; } = new();
            public List<int> adj { get; set; } = new();
            public bool isBorder { get; set; }
            public int area { get; set; }
        }
        internal class MapData
        {
            public int players { get; set; }
            public int w { get; set; }
            public int h { get; set; }
            public List<Region> regions { get; set; } = new();
        }

        private MapData? _map;
        private Dictionary<int, Region>? _byId;
        private static readonly JsonSerializerOptions JOPT = new() { PropertyNameCaseInsensitive = true };

        private MapData Map
        {
            get
            {
                if (_map == null)
                {
                    var file = ResolveContent($"games/smallworld/regions_{MapPlayers}.json");
                    _map = JsonSerializer.Deserialize<MapData>(File.ReadAllText(file), JOPT) ?? throw new InvalidOperationException("smallworld: bad regions json");
                    _byId = _map.regions.ToDictionary(r => r.id);
                }
                return _map!;
            }
        }
        private Dictionary<int, Region> ById { get { _ = Map; return _byId!; } }
        private static bool Water(Region r) => r.terrain == "WATER";

        // GameContent lives next to the server binary at run time and in the project root during development.
        private static string ResolveContent(string rel)
        {
            foreach (var root in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var p = Path.Combine(root, "GameContent", rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(p)) return p;
            }
            return Path.Combine(Directory.GetCurrentDirectory(), "GameContent", rel);
        }

        /// <summary>The board in play: the one for the number of players (2..5).</summary>
        private int MapPlayers
        {
            get
            {
                var v = Attr("map");
                if (v != "") return int.Parse(v);
                return Math.Clamp(Order.Count == 0 ? 2 : Order.Count, 2, 5);
            }
        }
        private int MaxRounds => MapPlayers switch { 2 => 10, 3 => 10, 4 => 9, _ => 8 };

        // ============================== state helpers ==============================
        private string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "") ?? "";
        private void Set(string k, string v) => GameData.Attributes[k] = v;
        private void Set(string k, int v) => GameData.Attributes[k] = v.ToString();
        private void Del(string k) => GameData.Attributes.Remove(k);
        private int Num(string k) => int.TryParse(Attr(k), out var v) ? v : 0;
        private List<string> List(string k) => Attr(k).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        private void SetList(string k, IEnumerable<string> v) => Set(k, string.Join(",", v));
        private List<string> Order => List("order");
        private string Phase => Attr("phase");
        private bool Over => GameData.Attributes.ContainsKey("over");
        private static string Arg(ExecuteActionData d, string key) => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";
        private static int IntArg(ExecuteActionData d, string key) => int.TryParse(Arg(d, key), out var v) ? v : -1;
        private string Name(string seat) { var p = GameData.Players.Find(x => x.Id == seat); return p != null ? PlayerDisplayName(p) : "?"; }
        private string Color(string seat) => COLORS[Math.Max(0, Order.IndexOf(seat)) % COLORS.Length];

        private List<string> Combos => List("cq");
        private List<int> ComboCoins => List("cqc").Select(int.Parse).ToList();
        private string RaceOf(string seat) => Attr("race:" + seat);
        private string PowerOf(string seat) => Attr("power:" + seat);
        private bool HasActive(string seat) => RaceOf(seat) != "";

        private string OwnerOf(int rid) => Attr("own:" + rid);
        private int TokensOn(int rid) => Num("tok:" + rid);
        private string DeclOwnerOf(int rid) => Attr("dwn:" + rid);
        private int DeclTokensOn(int rid) => Num("dtk:" + rid);
        private string DeclRaceOn(int rid) => Attr("drc:" + rid);
        private bool HasLostTribe(int rid) => Attr("lt:" + rid) == "1";

        private IEnumerable<Region> ActiveRegions(string seat) => Map.regions.Where(r => OwnerOf(r.id) == seat);
        private IEnumerable<Region> DeclinedRegions(string seat) => Map.regions.Where(r => DeclOwnerOf(r.id) == seat);
        private IEnumerable<Region> GhoulRegions(string seat) => DeclinedRegions(seat).Where(r => DeclRaceOn(r.id) == "ghouls");
        private int TokensOnBoard(string seat) => ActiveRegions(seat).Sum(r => TokensOn(r.id)) + DeclinedRegions(seat).Sum(r => DeclTokensOn(r.id));

        /// <summary>The player who acts now: whose turn it is, or the first still placing retreating tokens.</summary>
        private string Actor => Phase == "retreat" ? List("retq").FirstOrDefault() ?? "" : GameData.CurrentTurnId ?? "";
        private bool Acts(string seat) => !Over && seat == Actor;
        /// <summary>The phase is the Ghouls' (in decline, they conquer with their own tokens).</summary>
        private bool GhoulTurn => Phase == "ghoul" || Phase == "gredeploy";

        // ============================== lifecycle ==============================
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
            foreach (var k in new[] { "over", "winnerIds", "retq", "ev", "evs" }) a.Remove(k);
            Set("order", string.Join(",", seats));
            Set("map", Math.Clamp(seats.Count, 2, 5));
            _map = null;
            Set("round", 1);
            foreach (var s in seats) { Set("coins:" + s, 5); Set("hand:" + s, 0); }   // the official starting purse
            foreach (var r in Map.regions)
                if (r.symbols.Contains("TRIBE") && !Water(r)) Set("lt:" + r.id, "1");   // a Lost Tribe on every marked region

            var races = RACES.Select(r => r.Key).ToList();
            var powers = POWERS.Select(p => p.Key).ToList();
            Shuffle(races, rnd); Shuffle(powers, rnd);
            SetList("cq", Enumerable.Range(0, COMBOS).Select(i => races[i] + "|" + powers[i]));
            SetList("cqc", Enumerable.Repeat("0", COMBOS));
            SetList("rdeck", races.Skip(COMBOS));
            SetList("pdeck", powers.Skip(COMBOS));
            GameData.CurrentTurnId = seats[0];
            StartTurn(seats[0]);
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;
        protected override Task<bool> IsEndGame() => Task.FromResult(Over);
        protected override List<PlayerData> GetGameWinners()
        {
            var set = List("winnerIds").ToHashSet();
            return GameData.Players.Where(p => set.Contains(p.Id)).ToList();
        }

        public override string ResultText(string lang)
        {
            if (!Over) return "";
            var w = List("winnerIds");
            if (w.Count == 0) return "";
            int best = Num("coins:" + w[0]);
            if (w.Count == 1) return T(lang, $"{Name(w[0])} wins with {best} coins!", $"{Name(w[0])} побеждает: {best} монет!", $"{Name(w[0])} ניצח עם {best} מטבעות!");
            string names = string.Join(", ", w.Select(Name));
            return T(lang, $"A tie at {best} coins: {names}", $"Ничья, по {best} монет: {names}", $"תיקו ב-{best} מטבעות: {names}");
        }

        // Coins are secret: each viewer keeps only their own (the end shows all).
        public override bool HasHiddenInfo => true;
        public override void RedactFor(GameData view, string? userId)
        {
            if (view.Attributes.ContainsKey("over")) return;
            var mine = SeatIdsOf(view, userId);
            foreach (var k in view.Attributes.Keys.Where(k => (k.StartsWith("coins:") || k.StartsWith("gain:")) && !mine.Contains(k.Substring(k.IndexOf(':') + 1))).ToList())
                view.Attributes.Remove(k);
        }

        private static void Shuffle<T>(IList<T> list, Random rnd)
        {
            for (int i = list.Count - 1; i > 0; i--) { int j = rnd.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
        }

        // ============================== what a move did ==============================
        private List<string> moveEvs = new();
        private void Ev(string kind, string seat, string x = "", string y = "") => moveEvs.Add(string.Join("|", kind, seat, x, y));

        /// <summary>One step of a player: an undo point (while it is their turn), the step itself, then what it did.</summary>
        private void Step(string seat, Action act, bool undoable = true)
        {
            if (undoable) SaveUndoPoint();
            moveEvs = new();
            act();
            if (moveEvs.Count > 0)
            {
                Set("ev", Num("ev") + 1);
                SetList("evs", moveEvs);
            }
            if (undoable && !Over && GameData.CurrentTurnId == seat && Phase != "retreat") Set("steps:" + seat, Num("steps:" + seat) + 1);
        }

        // ============================== the start of a turn ==============================
        private void StartTurn(string seat)
        {
            foreach (var k in new[] { "conq", "conqOcc", "attacked", "died", "roll", "bers", "sorc", "fortNow", "dragonNow", "picked", "steps", "ally" })
                Del(k + ":" + seat);
            if (GhoulRegions(seat).Any())
            {
                // Ghouls in decline go first: their troops are readied like an active race's
                int g = 0;
                foreach (var r in GhoulRegions(seat).ToList()) { g += DeclTokensOn(r.id) - 1; Set("dtk:" + r.id, 1); }
                Set("ghand:" + seat, g);
                Set("phase", "ghoul");
                return;
            }
            StartActive(seat);
        }

        /// <summary>The active race's part of the turn: ready the troops (Amazons +4), else pick a combo.</summary>
        private void StartActive(string seat)
        {
            if (!HasActive(seat)) { Set("phase", "pick"); return; }
            int hand = Num("hand:" + seat);
            foreach (var r in ActiveRegions(seat).ToList())
                if (TokensOn(r.id) > 1) { hand += TokensOn(r.id) - 1; Set("tok:" + r.id, 1); }
            if (RaceOf(seat) == "amazons") hand += 4;
            Set("hand:" + seat, hand);
            Set("phase", "conquer");
        }

        // ============================== picking a combo ==============================
        [GameAction]
        public async Task PickCombo(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int idx = IntArg(d, "idx");
            if (Acts(seat) && Phase == "pick" && idx >= 0 && idx < Combos.Count && Num("coins:" + seat) >= idx)
                Step(seat, () => DoPick(seat, idx), false);   // not undone: it shows the next combo of the deck
            await Task.CompletedTask;
        }

        private void DoPick(string seat, int idx)
        {
            var combos = Combos; var coins = ComboCoins;
            for (int i = 0; i < idx; i++) coins[i] += 1;
            var parts = combos[idx].Split('|');
            Set("coins:" + seat, Num("coins:" + seat) - idx + coins[idx]);
            Set("race:" + seat, parts[0]); Set("power:" + seat, parts[1]);
            Set("hand:" + seat, Num("hand:" + seat) + R(parts[0]).Tokens + P(parts[1]).Tokens + (parts[0] == "amazons" ? 4 : 0));
            Set("picked:" + seat, "1");
            combos.RemoveAt(idx); coins.RemoveAt(idx);
            RefillQueue(combos, coins);
            SetList("cq", combos);
            SetList("cqc", coins.Select(c => c.ToString()));
            Del("holes:" + seat);
            Set("phase", "conquer");
            Ev("pick", seat, parts[0], parts[1]);
        }

        // Top the queue up to six from the decks; a deck that runs dry is rebuilt from what is neither on the queue nor
        // anyone's (active or in decline). If even that is empty the queue stays short.
        private void RefillQueue(List<string> combos, List<int> coins)
        {
            var rdeck = List("rdeck"); var pdeck = List("pdeck");
            var rnd = new Random();
            while (combos.Count < COMBOS)
            {
                if (rdeck.Count == 0) rdeck = Recycle(RACES.Select(r => r.Key), combos, 0, rnd);
                if (pdeck.Count == 0) pdeck = Recycle(POWERS.Select(x => x.Key), combos, 1, rnd);
                if (rdeck.Count == 0 || pdeck.Count == 0) break;
                combos.Add(rdeck[0] + "|" + pdeck[0]);
                coins.Add(0);
                rdeck.RemoveAt(0); pdeck.RemoveAt(0);
            }
            SetList("rdeck", rdeck); SetList("pdeck", pdeck);
        }

        private List<string> Recycle(IEnumerable<string> all, List<string> combos, int part, Random rnd)
        {
            var used = combos.Select(c => c.Split('|')[part]).ToHashSet();
            foreach (var s in Order)
                foreach (var k in part == 0 ? new[] { "race:", "drace:", "srace:" } : new[] { "power:", "dpower:" })
                    used.Add(Attr(k + s));
            var free = all.Where(k => !used.Contains(k)).ToList();
            Shuffle(free, rnd);
            return free;
        }

        /// <summary>No combo left to pick: the turn passes.</summary>
        [GameAction]
        public async Task PassTurn(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            if (Acts(seat) && Phase == "pick" && Combos.Count == 0) Step(seat, () => EndTurn(seat, false), false);
            await Task.CompletedTask;
        }

        // ============================== conquest: what may be taken, and for how much ==============================
        private IEnumerable<Region> Mine(string seat, bool ghoul) => ghoul ? GhoulRegions(seat) : ActiveRegions(seat);
        private string HandKey(string seat, bool ghoul) => (ghoul ? "ghand:" : "hand:") + seat;
        private int Defenders(int rid) => TokensOn(rid) + DeclTokensOn(rid) + (HasLostTribe(rid) ? 1 : 0);

        /// <summary>Next to a region of the force (Underworld: every cavern next to every cavern; Flying: anywhere); a force
        /// with no region enters on the board's edge (Halflings anywhere).</summary>
        private bool Reachable(string seat, Region t, bool ghoul)
        {
            string power = ghoul ? "" : PowerOf(seat);
            if (power == "flying") return true;
            var mine = Mine(seat, ghoul).ToList();
            if (mine.Count == 0) return t.isBorder || !ghoul && RaceOf(seat) == "halflings";
            if (mine.Any(m => m.adj.Contains(t.id))) return true;
            return power == "underworld" && t.symbols.Contains("CAVERN") && mine.Any(m => m.symbols.Contains("CAVERN"));
        }

        /// <summary>A hole, a hero or a dragon of someone else; or its owner made peace with this player (Diplomat).</summary>
        private bool Immune(string seat, Region t)
        {
            var hole = Attr("hole:" + t.id); if (hole != "" && hole != seat) return true;
            var hero = Attr("hero:" + t.id); if (hero != "" && hero != seat) return true;
            if (Order.Any(s => s != seat && Attr("dragon:" + s) == t.id.ToString())) return true;
            var owner = OwnerOf(t.id);
            return owner != "" && Attr("ally:" + owner) == seat;
        }

        private bool CanConquer(string seat, Region t, bool ghoul)
        {
            if (Water(t) && (ghoul || PowerOf(seat) != "seafaring")) return false;
            if (ghoul ? DeclOwnerOf(t.id) == seat && DeclRaceOn(t.id) == "ghouls" || OwnerOf(t.id) == seat : OwnerOf(t.id) == seat) return false;
            return !Immune(seat, t) && Reachable(seat, t, ghoul);
        }

        /// <summary>Tokens to take a region: 2, +1 a defending token, a mountain, a lair, a fortress, an encampment; less for
        /// the race and the power (never under 1).</summary>
        private int Cost(string seat, Region t, bool ghoul)
        {
            int c = 2 + Defenders(t.id) + (t.terrain == "MOUNTAIN" ? 1 : 0) + (Attr("lair:" + t.id) == "1" ? 1 : 0)
                  + (Attr("fort:" + t.id) == "1" ? 1 : 0) + Num("enc:" + t.id);
            if (!ghoul)
            {
                string race = RaceOf(seat), power = PowerOf(seat);
                if (power == "commando") c--;
                if (power == "mounted" && (t.terrain == "FARM" || t.terrain == "HILL")) c--;
                if (power == "underworld" && t.symbols.Contains("CAVERN")) c--;
                if (race == "giants" && t.adj.Any(a => OwnerOf(a) == seat && ById.TryGetValue(a, out var n) && n.terrain == "MOUNTAIN")) c--;
                if (race == "tritons" && t.adj.Any(a => ById.TryGetValue(a, out var n) && Water(n))) c--;
            }
            return Math.Max(1, c);
        }

        /// <summary>What the player must pay now: the cost, less a Berserk roll waiting to be used.</summary>
        private int Need(string seat, Region t, bool ghoul) => Math.Max(1, Cost(seat, t, ghoul) - (!ghoul && Attr("bers:" + seat) != "" ? Num("bers:" + seat) : 0));

        /// <summary>The reinforcement die may still help this conquest: the last one, one token at least, 3 short at most.</summary>
        private bool DieMayHelp(string seat, Region t, bool ghoul)
        {
            int hand = Num(HandKey(seat, ghoul)), need = Need(seat, t, ghoul);
            return hand >= 1 && hand < need && need - hand <= 3 && Attr("died:" + seat) != "1" && (ghoul || PowerOf(seat) != "berserk");
        }

        private static int RollDie() => new[] { 0, 0, 0, 1, 2, 3 }[new Random().Next(6)];

        // ============================== conquest: the moves ==============================
        [GameAction]
        public async Task Conquer(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            bool ghoul = Phase == "ghoul";
            if (Acts(seat) && (Phase == "conquer" || ghoul) && ById.TryGetValue(IntArg(d, "rid"), out var t) && CanConquer(seat, t, ghoul)
                && (Num(HandKey(seat, ghoul)) >= Need(seat, t, ghoul) || DieMayHelp(seat, t, ghoul)))
                Step(seat, () => DoConquer(seat, t, ghoul), Num(HandKey(seat, ghoul)) >= Need(seat, t, ghoul));
            await Task.CompletedTask;
        }

        private void DoConquer(string seat, Region t, bool ghoul)
        {
            int hand = Num(HandKey(seat, ghoul)), need = Need(seat, t, ghoul);
            if (hand >= need)
            {
                Del("bers:" + seat);
                Take(seat, t, need, ghoul);
                return;
            }
            // the last conquest, helped by the die: win or lose, conquests end
            int roll = RollDie();
            Set("died:" + seat, "1"); Set("roll:" + seat, roll); Del("steps:" + seat);   // no undo past a roll
            bool won = hand + roll >= need;
            Ev("die", seat, roll.ToString(), won ? "1" : "0");
            if (won) Take(seat, t, hand, ghoul);
            if (ghoul) Set("phase", "gredeploy"); else EndConquest(seat);
        }

        /// <summary>The region changes hands: its defenders go (the active ones retreat), the conqueror's tokens come in.</summary>
        private void Take(string seat, Region t, int spend, bool ghoul)
        {
            bool occupied = Defenders(t.id) > 0;
            string loser = Defeat(seat, t);
            if (ghoul) { Set("dwn:" + t.id, seat); Set("dtk:" + t.id, spend); Set("drc:" + t.id, "ghouls"); }
            else { Set("own:" + t.id, seat); Set("tok:" + t.id, spend); }
            Set(HandKey(seat, ghoul), Num(HandKey(seat, ghoul)) - spend);
            Set("conq:" + seat, Num("conq:" + seat) + 1);
            if (occupied) Set("conqOcc:" + seat, Num("conqOcc:" + seat) + 1);
            if (!ghoul && RaceOf(seat) == "trolls") Set("lair:" + t.id, "1");
            if (!ghoul && RaceOf(seat) == "halflings" && Num("holes:" + seat) < 2) { Set("hole:" + t.id, seat); Set("holes:" + seat, Num("holes:" + seat) + 1); }
            Ev("conquer", seat, t.id.ToString(), loser);
        }

        /// <summary>Clear a region for its conqueror; returns who held it. An active defender loses one token (Elves none)
        /// and places the rest back at the end of the turn; a race in decline, and a Lost Tribe, just go.</summary>
        private string Defeat(string attacker, Region t)
        {
            Del("lt:" + t.id); Del("fort:" + t.id); Del("lair:" + t.id); Del("enc:" + t.id);
            string loser = "";
            var prev = OwnerOf(t.id);
            if (prev != "")
            {
                int n = TokensOn(t.id), back = RaceOf(prev) == "elves" ? n : Math.Max(0, n - 1);
                Del("own:" + t.id); Del("tok:" + t.id);
                Set("ret:" + prev, Num("ret:" + prev) + back);
                var hit = List("attacked:" + attacker); if (!hit.Contains(prev)) { hit.Add(prev); SetList("attacked:" + attacker, hit); }
                loser = prev;
            }
            var dprev = DeclOwnerOf(t.id);
            if (dprev != "") { Del("dwn:" + t.id); Del("dtk:" + t.id); Del("drc:" + t.id); if (loser == "") loser = dprev; }
            return loser;
        }

        /// <summary>Dragon Master: once a turn, a region for a single token, whatever defends it; the dragon's region is immune.</summary>
        [GameAction]
        public async Task Dragon(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            if (Acts(seat) && Phase == "conquer" && PowerOf(seat) == "dragonmaster" && Attr("dragonNow:" + seat) != "1" && Num("hand:" + seat) >= 1
                && ById.TryGetValue(IntArg(d, "rid"), out var t) && CanConquer(seat, t, false))
                Step(seat, () => { Take(seat, t, 1, false); Set("dragon:" + seat, t.id); Set("dragonNow:" + seat, "1"); Ev("dragon", seat, t.id.ToString()); });
            await Task.CompletedTask;
        }

        /// <summary>Sorcerers: once a turn for each opponent, a lone active enemy token next to them (no encampment) becomes theirs.</summary>
        [GameAction]
        public async Task Convert(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            if (Acts(seat) && Phase == "conquer" && ById.TryGetValue(IntArg(d, "rid"), out var t) && CanConvert(seat, t))
                Step(seat, () => ConvertNow(seat, t));
            await Task.CompletedTask;
        }

        private bool CanConvert(string seat, Region t)
        {
            string x = OwnerOf(t.id);
            return RaceOf(seat) == "sorcerers" && x != "" && x != seat && TokensOn(t.id) == 1 && Num("enc:" + t.id) == 0
                && !List("sorc:" + seat).Contains(x) && !Immune(seat, t) && Reachable(seat, t, false);
        }

        /// <summary>Berserk: roll the die before a conquest; the roll comes off its cost.</summary>
        [GameAction]
        public async Task RollBerserk(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            if (Acts(seat) && Phase == "conquer" && PowerOf(seat) == "berserk" && Attr("bers:" + seat) == "")
                Step(seat, () => { int r = RollDie(); Set("bers:" + seat, r); Set("roll:" + seat, r); Del("steps:" + seat); Ev("die", seat, r.ToString(), "b"); }, false);
            await Task.CompletedTask;
        }

        /// <summary>Before the first conquest: leave a region; its tokens come back to hand.</summary>
        [GameAction]
        public async Task Abandon(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int rid = IntArg(d, "rid");
            if (Acts(seat) && Phase == "conquer" && Num("conq:" + seat) == 0 && OwnerOf(rid) == seat)
                Step(seat, () =>
                {
                    Set("hand:" + seat, Num("hand:" + seat) + TokensOn(rid));
                    Del("own:" + rid); Del("tok:" + rid); Del("enc:" + rid); Del("fort:" + rid); Del("lair:" + rid); Del("hero:" + rid); Del("hole:" + rid);
                    Ev("abandon", seat, rid.ToString());
                });
            await Task.CompletedTask;
        }

        /// <summary>Instead of conquering: the active race goes into decline, and the turn ends (scored).</summary>
        [GameAction]
        public async Task GoIntoDecline(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            if (Acts(seat) && Phase == "conquer" && HasActive(seat) && Num("conq:" + seat) == 0 && Attr("picked:" + seat) != "1")
                Step(seat, () => { Decline(seat); EndTurn(seat, false); }, false);
            await Task.CompletedTask;
        }

        private void Decline(string seat)
        {
            string race = RaceOf(seat), power = PowerOf(seat);
            bool spirit = power == "spirit";
            string gone = spirit ? Attr("srace:" + seat) : Attr("drace:" + seat);   // the race in decline before it leaves the board
            if (gone != "")
                foreach (var r in DeclinedRegions(seat).Where(r => DeclRaceOn(r.id) == gone).ToList())
                { Del("dwn:" + r.id); Del("dtk:" + r.id); Del("drc:" + r.id); Del("lair:" + r.id); }
            if (race == "ghouls") Spread(seat, Num("hand:" + seat), false);   // Ghouls stay on the map whole
            foreach (var r in ActiveRegions(seat).ToList())
            {
                Set("dwn:" + r.id, seat); Set("dtk:" + r.id, race == "ghouls" ? TokensOn(r.id) : 1); Set("drc:" + r.id, race);
                Del("own:" + r.id); Del("tok:" + r.id); Del("enc:" + r.id); Del("hero:" + r.id); Del("hole:" + r.id);
            }
            Del("dragon:" + seat);
            if (spirit) Set("srace:" + seat, race);
            else { Set("drace:" + seat, race); Set("dpower:" + seat, power); }
            Set("race:" + seat, ""); Set("power:" + seat, ""); Set("hand:" + seat, 0);
            Ev("decline", seat, race);
        }

        [GameAction]
        public async Task DoneConquering(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            if (Acts(seat) && (Phase == "conquer" || Phase == "ghoul"))
                Step(seat, () => { if (Phase == "ghoul") Set("phase", "gredeploy"); else EndConquest(seat); });
            await Task.CompletedTask;
        }

        /// <summary>Conquests over: Skeletons gain, Amazons give back their 4, the redeployment begins.</summary>
        private void EndConquest(string seat)
        {
            Del("bers:" + seat);
            if (RaceOf(seat) == "skeletons") Set("hand:" + seat, Num("hand:" + seat) + Num("conqOcc:" + seat) / 2);
            if (RaceOf(seat) == "amazons")
            {
                int give = 4, hand = Num("hand:" + seat);
                int fromHand = Math.Min(give, hand);
                Set("hand:" + seat, hand - fromHand); give -= fromHand;
                foreach (var r in ActiveRegions(seat).OrderByDescending(r => TokensOn(r.id)).ToList())
                    while (give > 0 && TokensOn(r.id) > 1) { Set("tok:" + r.id, TokensOn(r.id) - 1); give--; }
            }
            Set("phase", "redeploy");
        }

        // ============================== redeployment ==============================
        /// <summary>+1 token on a region of the player's (from hand; while retreating, from the tokens to place back).</summary>
        [GameAction]
        public async Task DropToken(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int rid = IntArg(d, "rid");
            if (!Acts(seat)) { await Task.CompletedTask; return; }
            if (Phase == "retreat" && OwnerOf(rid) == seat && Num("ret:" + seat) > 0)
                Step(seat, () => { Set("tok:" + rid, TokensOn(rid) + 1); Set("ret:" + seat, Num("ret:" + seat) - 1); if (Num("ret:" + seat) == 0) NextRetreat(); }, false);
            else if (Phase == "redeploy" && OwnerOf(rid) == seat && Num("hand:" + seat) > 0)
                Step(seat, () => { Set("tok:" + rid, TokensOn(rid) + 1); Set("hand:" + seat, Num("hand:" + seat) - 1); });
            else if (Phase == "gredeploy" && DeclOwnerOf(rid) == seat && DeclRaceOn(rid) == "ghouls" && Num("ghand:" + seat) > 0)
                Step(seat, () => { Set("dtk:" + rid, DeclTokensOn(rid) + 1); Set("ghand:" + seat, Num("ghand:" + seat) - 1); });
            await Task.CompletedTask;
        }

        /// <summary>-1 token from a region of the player's back to hand (one stays).</summary>
        [GameAction]
        public async Task TakeToken(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int rid = IntArg(d, "rid");
            if (Acts(seat) && Phase == "redeploy" && OwnerOf(rid) == seat && TokensOn(rid) > 1)
                Step(seat, () => { Set("tok:" + rid, TokensOn(rid) - 1); Set("hand:" + seat, Num("hand:" + seat) + 1); });
            else if (Acts(seat) && Phase == "gredeploy" && DeclOwnerOf(rid) == seat && DeclRaceOn(rid) == "ghouls" && DeclTokensOn(rid) > 1)
                Step(seat, () => { Set("dtk:" + rid, DeclTokensOn(rid) - 1); Set("ghand:" + seat, Num("ghand:" + seat) + 1); });
            await Task.CompletedTask;
        }

        private int CampsPlaced(string seat) => ActiveRegions(seat).Sum(r => Num("enc:" + r.id));
        private int HeroesPlaced(string seat) => Map.regions.Count(r => Attr("hero:" + r.id) == seat);

        /// <summary>Bivouacking: an encampment more (args dir "+") or less ("-") on a region; five in all.</summary>
        [GameAction]
        public async Task Camp(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int rid = IntArg(d, "rid");
            bool add = Arg(d, "dir") != "-";
            if (Acts(seat) && Phase == "redeploy" && PowerOf(seat) == "bivouacking" && OwnerOf(rid) == seat
                && (add ? CampsPlaced(seat) < CAMPS : Num("enc:" + rid) > 0))
                Step(seat, () => Set("enc:" + rid, Num("enc:" + rid) + (add ? 1 : -1)));
            await Task.CompletedTask;
        }

        /// <summary>Fortified: one fortress a turn on a region of the player's; six on the map at most.</summary>
        [GameAction]
        public async Task Fort(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int rid = IntArg(d, "rid");
            if (Acts(seat) && Phase == "redeploy" && PowerOf(seat) == "fortified" && OwnerOf(rid) == seat && Attr("fortNow:" + seat) != "1"
                && Attr("fort:" + rid) == "" && Map.regions.Count(r => Attr("fort:" + r.id) == "1") < FORTS)
                Step(seat, () => { Set("fort:" + rid, "1"); Set("fortNow:" + seat, "1"); });
            await Task.CompletedTask;
        }

        /// <summary>Heroic: a hero on (or off) a region of the player's; two, in two regions.</summary>
        [GameAction]
        public async Task Hero(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            int rid = IntArg(d, "rid");
            if (Acts(seat) && Phase == "redeploy" && PowerOf(seat) == "heroic" && OwnerOf(rid) == seat
                && (Attr("hero:" + rid) == seat || HeroesPlaced(seat) < 2))
                Step(seat, () => { if (Attr("hero:" + rid) == seat) Del("hero:" + rid); else Set("hero:" + rid, seat); });
            await Task.CompletedTask;
        }

        /// <summary>Spread n tokens over a force's regions, the thinnest (and the border) first.</summary>
        private void Spread(string seat, int n, bool ghoul)
        {
            var mine = Mine(seat, ghoul).ToList();
            if (mine.Count == 0) return;
            string k = ghoul ? "dtk:" : "tok:";
            for (int i = 0; i < n; i++)
            {
                var r = mine.OrderBy(x => Num(k + x.id)).ThenByDescending(x => x.isBorder ? 1 : 0).First();
                Set(k + r.id, Num(k + r.id) + 1);
            }
        }

        /// <summary>The end of the Ghouls' part, or of the turn (args decline "1": Stout goes into decline after scoring).</summary>
        [GameAction]
        public async Task EndTurnAction(ExecuteActionData d)
        {
            string seat = d.Player!.Id;
            bool stout = Arg(d, "decline") == "1";
            if (Acts(seat) && Phase == "gredeploy") Step(seat, () => { Spread(seat, Num("ghand:" + seat), true); Del("ghand:" + seat); StartActive(seat); });
            else if (Acts(seat) && Phase == "redeploy" && (!stout || PowerOf(seat) == "stout")) Step(seat, () => FinishTurn(seat, stout), false);
            await Task.CompletedTask;
        }

        private void FinishTurn(string seat, bool stout)
        {
            if (Num("hand:" + seat) > 0 && ActiveRegions(seat).Any()) { Spread(seat, Num("hand:" + seat), false); Set("hand:" + seat, 0); }
            if (PowerOf(seat) == "heroic")   // heroes not placed go to the regions with the most tokens
                foreach (var r in ActiveRegions(seat).Where(r => Attr("hero:" + r.id) == "").OrderByDescending(r => TokensOn(r.id)).Take(2 - HeroesPlaced(seat)).ToList())
                    Set("hero:" + r.id, seat);
            if (PowerOf(seat) == "diplomat" && Order.Any(s => s != seat && !List("attacked:" + seat).Contains(s)))
            {
                Set("stoutNow:" + seat, stout ? "1" : "");
                Set("phase", "diplomat");
                return;
            }
            EndTurn(seat, stout);
        }

        /// <summary>Diplomat: an opponent not attacked this turn may not attack the player's active race until their next turn (args seat; none: no ally).</summary>
        [GameAction]
        public async Task ChooseAlly(ExecuteActionData d)
        {
            string seat = d.Player!.Id, ally = Arg(d, "seat");
            if (Acts(seat) && Phase == "diplomat" && (ally == "" || Order.Contains(ally) && ally != seat && !List("attacked:" + seat).Contains(ally)))
                Step(seat, () =>
                {
                    if (ally != "") { Set("ally:" + seat, ally); Ev("ally", seat, ally); }
                    bool stout = Attr("stoutNow:" + seat) == "1";
                    Del("stoutNow:" + seat);
                    EndTurn(seat, stout);
                }, false);
            await Task.CompletedTask;
        }

        // ============================== scoring, retreats, the next turn ==============================
        private int Score(string seat)
        {
            var act = ActiveRegions(seat).ToList();
            var dec = DeclinedRegions(seat).ToList();
            int pts = act.Count + dec.Count;
            string race = RaceOf(seat), power = PowerOf(seat);
            if (race == "dwarves") pts += act.Count(r => r.symbols.Contains("MINE"));
            pts += dec.Count(r => DeclRaceOn(r.id) == "dwarves" && r.symbols.Contains("MINE"));   // Dwarves keep their mines in decline
            if (race == "humans") pts += act.Count(r => r.terrain == "FARM");
            if (race == "wizards") pts += act.Count(r => r.symbols.Contains("MAGIC"));
            if (race == "orcs") pts += Num("conqOcc:" + seat);
            switch (power)
            {
                case "alchemist": pts += 2; break;
                case "forest": pts += act.Count(r => r.terrain == "FOREST"); break;
                case "hill": pts += act.Count(r => r.terrain == "HILL"); break;
                case "swamp": pts += act.Count(r => r.terrain == "SWAMP"); break;
                case "merchant": pts += act.Count; break;
                case "pillaging": pts += Num("conqOcc:" + seat); break;
                case "fortified": pts += act.Count(r => Attr("fort:" + r.id) == "1"); break;
                case "wealthy": if (Attr("picked:" + seat) == "1") pts += 7; break;
            }
            return pts;
        }

        /// <summary>Score the turn; a Stout race may then go into decline; then those who lost tokens place them back.</summary>
        private void EndTurn(string seat, bool stoutDecline)
        {
            if (HasActive(seat) || DeclinedRegions(seat).Any())
            {
                int gain = Score(seat);
                Set("coins:" + seat, Num("coins:" + seat) + gain);
                Set("gain:" + seat, gain);
                Ev("score", seat);
            }
            if (stoutDecline && HasActive(seat)) Decline(seat);
            Del("picked:" + seat); Del("steps:" + seat);
            foreach (var s in Order.Where(s => Num("ret:" + s) > 0 && !ActiveRegions(s).Any()).ToList())
            { Set("hand:" + s, Num("hand:" + s) + Num("ret:" + s)); Del("ret:" + s); }   // nowhere to go back to: they come back in next turn
            var q = Order.Where(s => Num("ret:" + s) > 0).ToList();
            if (q.Count > 0) { SetList("retq", q); Set("phase", "retreat"); return; }
            NextTurn();
        }

        private void NextRetreat()
        {
            var q = List("retq");
            if (q.Count > 0) q.RemoveAt(0);
            if (q.Count > 0) { SetList("retq", q); return; }
            Del("retq");
            NextTurn();
        }

        private void NextTurn()
        {
            var order = Order;
            int idx = order.IndexOf(GameData.CurrentTurnId ?? "");
            if (idx == order.Count - 1)
            {
                int round = Num("round") + 1;
                if (round > MaxRounds) { Finish(); return; }
                Set("round", round);
                Ev("round", "", round.ToString());
            }
            string next = order[(idx + 1) % order.Count];
            GameData.CurrentTurnId = next;
            StartTurn(next);
        }

        private void Finish()
        {
            Set("over", "1");
            Set("phase", "over");
            var order = Order;
            int best = order.Max(s => Num("coins:" + s));
            var top = order.Where(s => Num("coins:" + s) == best).ToList();
            if (top.Count > 1) { int most = top.Max(TokensOnBoard); top = top.Where(s => TokensOnBoard(s) == most).ToList(); }   // a tie: most tokens on the board
            SetList("winnerIds", top);
        }

        // ============================== the bot ==============================
        // It takes the combo with the most tokens (and coins) it can afford; conquers the cheapest regions first, the most
        // valuable among them; uses its race's and power's moves (convert, the dragon, the Berserk roll); tries the die on
        // the last; goes into decline when fewer than two regions are within reach; spreads its tokens, camps, a fortress
        // and heroes on its border; makes peace with the strongest neighbour it did not attack; places its retreating tokens.
        public override bool IsAITurn(PlayerData player) => Acts(player.Id);

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            await Task.CompletedTask;
            string seat = player.Id;
            if (!Acts(seat)) return false;
            switch (Phase)
            {
                case "pick":
                    if (Combos.Count == 0) { Step(seat, () => EndTurn(seat, false), false); return true; }
                    int purse = Num("coins:" + seat), best = 0, bestVal = int.MinValue;
                    var combos = Combos; var coins = ComboCoins;
                    for (int i = 0; i < combos.Count && i <= purse; i++)
                    {
                        var p = combos[i].Split('|');
                        int val = R(p[0]).Tokens + P(p[1]).Tokens + coins[i] - i;
                        if (val > bestVal) { bestVal = val; best = i; }
                    }
                    Step(seat, () => DoPick(seat, best), false);
                    return true;
                case "ghoul":
                case "conquer":
                    BotConquer(seat, Phase == "ghoul");
                    return true;
                case "gredeploy":
                    Step(seat, () => { Spread(seat, Num("ghand:" + seat), true); Del("ghand:" + seat); StartActive(seat); }, false);
                    return true;
                case "redeploy":
                    Step(seat, () =>
                    {
                        var border = ActiveRegions(seat).OrderByDescending(r => r.isBorder ? 1 : 0).ThenByDescending(r => TokensOn(r.id)).ToList();
                        if (PowerOf(seat) == "bivouacking") foreach (var r in border.Take(CAMPS - CampsPlaced(seat))) Set("enc:" + r.id, Num("enc:" + r.id) + 1);
                        if (PowerOf(seat) == "fortified" && Attr("fortNow:" + seat) != "1" && Map.regions.Count(r => Attr("fort:" + r.id) == "1") < FORTS)
                        {
                            var f = border.FirstOrDefault(r => Attr("fort:" + r.id) == "");
                            if (f != null) { Set("fort:" + f.id, "1"); Set("fortNow:" + seat, "1"); }
                        }
                        FinishTurn(seat, false);
                    }, false);
                    return true;
                case "diplomat":
                    var peace = Order.Where(s => s != seat && !List("attacked:" + seat).Contains(s))
                        .OrderByDescending(s => ActiveRegions(s).Count(r => r.adj.Any(a => OwnerOf(a) == seat))).FirstOrDefault() ?? "";
                    Step(seat, () =>
                    {
                        if (peace != "") { Set("ally:" + seat, peace); Ev("ally", seat, peace); }
                        bool stout = Attr("stoutNow:" + seat) == "1";
                        Del("stoutNow:" + seat);
                        EndTurn(seat, stout);
                    }, false);
                    return true;
                case "retreat":
                    Step(seat, () => { Spread(seat, Num("ret:" + seat), false); Del("ret:" + seat); NextRetreat(); }, false);
                    return true;
            }
            return false;
        }

        private void BotConquer(string seat, bool ghoul)
        {
            var targets = Map.regions.Where(r => CanConquer(seat, r, ghoul)).ToList();
            int hand = Num(HandKey(seat, ghoul));
            if (!ghoul)
            {
                var convert = Map.regions.FirstOrDefault(r => CanConvert(seat, r));
                if (convert != null) { Step(seat, () => ConvertNow(seat, convert), false); return; }
                if (PowerOf(seat) == "dragonmaster" && Attr("dragonNow:" + seat) != "1" && hand >= 1)
                {
                    var big = targets.Where(r => Cost(seat, r, false) >= 4).OrderByDescending(r => Cost(seat, r, false)).FirstOrDefault();
                    if (big != null) { Step(seat, () => { Take(seat, big, 1, false); Set("dragon:" + seat, big.id); Set("dragonNow:" + seat, "1"); Ev("dragon", seat, big.id.ToString()); }, false); return; }
                }
                if (PowerOf(seat) == "berserk" && Attr("bers:" + seat) == "" && targets.Count > 0)
                { Step(seat, () => { int r = RollDie(); Set("bers:" + seat, r); Set("roll:" + seat, r); Ev("die", seat, r.ToString(), "b"); }, false); return; }
            }
            var affordable = targets.Where(r => Need(seat, r, ghoul) <= hand).ToList();
            if (!ghoul && HasActive(seat) && Num("conq:" + seat) == 0 && Attr("picked:" + seat) != "1" && affordable.Count < 2)
            { Step(seat, () => { Decline(seat); EndTurn(seat, false); }, false); return; }
            var pick = affordable.OrderBy(r => Need(seat, r, ghoul)).ThenByDescending(r => RegionValue(seat, r)).FirstOrDefault()
                    ?? targets.Where(r => DieMayHelp(seat, r, ghoul)).OrderBy(r => Need(seat, r, ghoul)).FirstOrDefault();
            if (pick != null) { Step(seat, () => DoConquer(seat, pick, ghoul), false); return; }
            Step(seat, () => { if (ghoul) Set("phase", "gredeploy"); else EndConquest(seat); }, false);
        }

        private void ConvertNow(string seat, Region t)
        {
            string x = OwnerOf(t.id);
            Set("own:" + t.id, seat); Set("tok:" + t.id, 1);
            var s = List("sorc:" + seat); s.Add(x); SetList("sorc:" + seat, s);
            var hit = List("attacked:" + seat); if (!hit.Contains(x)) { hit.Add(x); SetList("attacked:" + seat, hit); }
            Ev("convert", seat, t.id.ToString(), x);
        }

        /// <summary>How much a region is worth to this seat: 1, more where its race or power scores.</summary>
        private int RegionValue(string seat, Region r)
        {
            int v = 1;
            string race = RaceOf(seat), power = PowerOf(seat);
            if (race == "dwarves" && r.symbols.Contains("MINE")) v += 2;
            if (race == "wizards" && r.symbols.Contains("MAGIC")) v += 2;
            if (race == "humans" && r.terrain == "FARM") v += 2;
            if (power == "forest" && r.terrain == "FOREST") v += 2;
            if (power == "hill" && r.terrain == "HILL") v += 2;
            if (power == "swamp" && r.terrain == "SWAMP") v += 2;
            if (power == "underworld" && r.symbols.Contains("CAVERN")) v += 2;
            if (r.terrain == "MOUNTAIN") v += 1;
            if (!r.isBorder) v += 1;
            return v;
        }

        // =====================================================================================
        // THE SCREEN. One viewer's whole screen, in their language, for a phone held upright: the players (coins: one's own),
        // the map (a "ui-pan"; on each region its stack and what lies there; in this player's turn what each region costs, a
        // tap to conquer - or a sheet when there is more than one thing to do there), the player's combo and what to do now.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly SmallWorldGameFlow g;
            private readonly List<UiNode> pops = new();

            public Ui(SmallWorldGameFlow flow, string? userId, string lang)
                : base(flow, userId, lang, flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList()) { g = flow; }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Small World", "Маленький мир", "עולם קטן"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private bool Mine => me != null && g.Acts(me);

            // ---- names, in the viewer's language ----
            private string RaceName(string k) => k switch
            {
                "amazons" => L("Amazons", "Амазонки", "אמזונות"), "dwarves" => L("Dwarves", "Гномы", "גמדים"), "elves" => L("Elves", "Эльфы", "אלפים"),
                "ghouls" => L("Ghouls", "Упыри", "גולים"), "giants" => L("Giants", "Великаны", "ענקים"), "halflings" => L("Halflings", "Полурослики", "בני-מחצית"),
                "humans" => L("Humans", "Люди", "בני אדם"), "orcs" => L("Orcs", "Орки", "אורקים"), "ratmen" => L("Ratmen", "Крысолюды", "אנשי-חולדה"),
                "skeletons" => L("Skeletons", "Скелеты", "שלדים"), "sorcerers" => L("Sorcerers", "Колдуны", "מכשפים"), "tritons" => L("Tritons", "Тритоны", "טריטונים"),
                "trolls" => L("Trolls", "Тролли", "טרולים"), "wizards" => L("Wizards", "Чародеи", "קוסמים"), _ => k,
            };
            private string PowerName(string k) => k switch
            {
                "alchemist" => L("Alchemist", "Алхимические", "אלכימאים"), "berserk" => L("Berserk", "Лютые", "משתוללים"), "bivouacking" => L("Bivouacking", "Кочевые", "מחנאים"),
                "commando" => L("Commando", "Диверсионные", "קומנדו"), "diplomat" => L("Diplomat", "Дипломатичные", "דיפלומטים"), "dragonmaster" => L("Dragon Master", "Драконовластные", "אדוני הדרקון"),
                "flying" => L("Flying", "Летучие", "מעופפים"), "forest" => L("Forest", "Лесные", "יערניים"), "fortified" => L("Fortified", "Бастионные", "מבוצרים"),
                "heroic" => L("Heroic", "Героические", "גיבורים"), "hill" => L("Hill", "Холмовые", "גבעתיים"), "merchant" => L("Merchant", "Торговые", "סוחרים"),
                "mounted" => L("Mounted", "Конные", "רכובים"), "pillaging" => L("Pillaging", "Мародёрские", "בוזזים"), "seafaring" => L("Seafaring", "Мореходные", "יורדי ים"),
                "spirit" => L("Spirit", "Призрачные", "רוחניים"), "stout" => L("Stout", "Стойкие", "עיקשים"), "swamp" => L("Swamp", "Болотные", "ביצתיים"),
                "underworld" => L("Underworld", "Подземные", "תת-קרקעיים"), "wealthy" => L("Wealthy", "Богатые", "עשירים"), _ => k,
            };
            private string RaceText(string k) => k switch
            {
                "amazons" => L("+4 tokens for conquest only", "+4 жетона только для захвата", "+4 אסימונים לכיבוש בלבד"),
                "dwarves" => L("+1 coin a Mine, also in decline", "+1 монета за шахту, и в упадке", "+1 מטבע לכל מכרה, גם בדעיכה"),
                "elves" => L("Lose no token when beaten", "Не теряют жетон при поражении", "לא מאבדים אסימון בתבוסה"),
                "ghouls" => L("Stay whole in decline and still conquer", "В упадке остаются целиком и захватывают", "נשארים שלמים בדעיכה וממשיכים לכבוש"),
                "giants" => L("-1 to conquer next to their Mountain", "−1 к захвату рядом со своей горой", "1- לכיבוש ליד הר שלהם"),
                "halflings" => L("Enter anywhere; 2 holes make regions immune", "Входят где угодно; 2 норы неуязвимы", "נכנסים בכל מקום; 2 מחילות חסינות"),
                "humans" => L("+1 coin a Farmland", "+1 монета за пашню", "+1 מטבע לכל שדה"),
                "orcs" => L("+1 coin an occupied region conquered", "+1 монета за захваченный занятый регион", "+1 מטבע לכל אזור תפוס שנכבש"),
                "ratmen" => L("Many tokens, no power", "Много жетонов, без особенностей", "הרבה אסימונים, בלי כוח"),
                "skeletons" => L("+1 token per 2 occupied regions conquered", "+1 жетон за 2 захваченных занятых региона", "+1 אסימון לכל 2 אזורים תפוסים שנכבשו"),
                "sorcerers" => L("Turn a lone enemy token into theirs", "Обращают одинокий вражеский жетон", "הופכים אסימון אויב בודד לשלהם"),
                "tritons" => L("-1 to conquer by the water", "−1 к захвату у воды", "1- לכיבוש ליד המים"),
                "trolls" => L("Lairs: +1 defence, also in decline", "Логова: +1 к защите, и в упадке", "מאורות: +1 להגנה, גם בדעיכה"),
                "wizards" => L("+1 coin a Magic source", "+1 монета за источник магии", "+1 מטבע לכל מקור קסם"), _ => "",
            };
            private string PowerText(string k) => k switch
            {
                "alchemist" => L("+2 coins a turn", "+2 монеты за ход", "+2 מטבעות בכל תור"),
                "berserk" => L("The die before each conquest", "Кубик перед каждым захватом", "קובייה לפני כל כיבוש"),
                "bivouacking" => L("5 camps: +1 defence each", "5 лагерей: +1 к защите", "5 מחנות: +1 להגנה כל אחד"),
                "commando" => L("-1 to conquer anywhere", "−1 к любому захвату", "1- לכל כיבוש"),
                "diplomat" => L("One player may not attack you", "Один игрок не может напасть", "שחקן אחד לא יכול לתקוף אותך"),
                "dragonmaster" => L("Once a turn: conquer with 1 token", "Раз в ход: захват одним жетоном", "פעם בתור: כיבוש באסימון אחד"),
                "flying" => L("Conquer any region", "Захват любого региона", "כיבוש כל אזור"),
                "forest" => L("+1 coin a Forest", "+1 монета за лес", "+1 מטבע לכל יער"),
                "fortified" => L("A fortress a turn: +1 defence, +1 coin", "Крепость за ход: +1 защита, +1 монета", "מבצר בכל תור: +1 הגנה, +1 מטבע"),
                "heroic" => L("2 heroes make 2 regions immune", "2 героя: 2 региона неуязвимы", "2 גיבורים: 2 אזורים חסינים"),
                "hill" => L("+1 coin a Hill", "+1 монета за холм", "+1 מטבע לכל גבעה"),
                "merchant" => L("+1 coin a region", "+1 монета за регион", "+1 מטבע לכל אזור"),
                "mounted" => L("-1 to conquer Hills and Farmland", "−1 к захвату холмов и пашни", "1- לכיבוש גבעות ושדות"),
                "pillaging" => L("+1 coin an occupied region conquered", "+1 монета за захваченный занятый регион", "+1 מטבע לכל אזור תפוס שנכבש"),
                "seafaring" => L("Conquer the waters", "Захват водоёмов", "כיבוש המים"),
                "spirit" => L("A second race in decline", "Вторая раса в упадке", "גזע שני בדעיכה"),
                "stout" => L("Decline at the end of a turn", "Упадок в конце хода", "דעיכה בסוף התור"),
                "swamp" => L("+1 coin a Swamp", "+1 монета за болото", "+1 מטבע לכל ביצה"),
                "underworld" => L("Caverns touch; -1 to conquer them", "Пещеры соседствуют; −1 к их захвату", "המערות סמוכות; 1- לכיבושן"),
                "wealthy" => L("+7 coins once", "+7 монет один раз", "+7 מטבעות פעם אחת"), _ => "",
            };
            private string Terrain(Region r) => r.terrain switch
            {
                "FARM" => L("Farmland", "Пашня", "שדה"), "HILL" => L("Hill", "Холм", "גבעה"), "MOUNTAIN" => L("Mountain", "Гора", "הר"),
                "FOREST" => L("Forest", "Лес", "יער"), "SWAMP" => L("Swamp", "Болото", "ביצה"), _ => L("Water", "Вода", "מים"),
            };

            private static string RacePic(string k, bool declined = false) => $"smallworld/races/{k}{(declined ? "_declined" : "")}.webp";
            private static string PowerPic(string k) => $"smallworld/powers/{k}.webp";

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui sw", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                var frame = B("ui-frame sw-frame", null, Top(), Players(), Map(), Bottom(), Voice());
                frame.Add(B("sw-pops", null, pops.ToArray()));
                return new List<UiNode> { B("ui sw", null, frame) };
            }

            protected override UiNode Top(bool score = true)
            {
                var top = B("ui-top sw-top", null, Back(), Tv());
                if (!score) return top;
                return top.Add(UiNode.T("sw-round", L($"Round {g.Num("round")}/{g.MaxRounds}", $"Круг {g.Num("round")}/{g.MaxRounds}", $"סיבוב {g.Num("round")}/{g.MaxRounds}")));
            }

            // ---- the players: colour, race and power, races in decline, tokens on the board, coins (one's own) ----
            private UiNode Players()
            {
                var row = B("sw-pls n" + occ.Count);
                foreach (var s in g.Order)
                {
                    bool turn = !g.Over && s == g.Actor;
                    string race = g.RaceOf(s), power = g.PowerOf(s);
                    var chip = B("sw-pl" + (turn ? " turn" : "") + (s == me ? " me" : ""), null,
                        UiNode.T("sw-pl-n", Name(s)),
                        B("sw-pl-r", null,
                            race != "" ? UiNode.Img("sw-face", RacePic(race)) : null,
                            power != "" ? UiNode.Img("sw-badge", PowerPic(power)) : null,
                            g.Attr("drace:" + s) != "" ? UiNode.Img("sw-face dec", RacePic(g.Attr("drace:" + s), true)) : null,
                            g.Attr("srace:" + s) != "" ? UiNode.Img("sw-face dec", RacePic(g.Attr("srace:" + s), true)) : null),
                        B("sw-pl-n2", null,
                            UiNode.T("sw-tk", "♟" + g.TokensOnBoard(s)),
                            UiNode.T("sw-coin", "🪙" + (s == me || g.Over ? g.Num("coins:" + s).ToString() : "?")))).Var("c", g.Color(s));
                    row.Add(chip);
                }
                return row;
            }

            // ---- the map ----
            private UiNode Map()
            {
                var m = g.Map;
                var board = B("sw-board");
                board.Add(UiNode.Img("sw-mapimg", $"smallworld/map_{g.MapPlayers}.webp"));
                var layer = B("sw-regions");
                foreach (var r in m.regions) layer.Add(RegionNode(r));
                board.Add(layer);
                // a wide map stands upright on a phone held upright (ui.css turns it), in a box of its turned size
                bool wide = m.w > m.h * 1.3;
                var content = wide ? B("sw-turn", null, board) : board;
                return B("sw-map ui-pan" + (wide ? " wide" : ""), null, content, Btn("sw-fit", "⤢", "@fit"), Toast(Events()))
                    .Var("ar", (m.w / (double)m.h).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
            }

            private UiNode RegionNode(Region r)
            {
                string own = g.OwnerOf(r.id), dwn = g.DeclOwnerOf(r.id);
                var stack = B("sw-stack");
                if (own != "") stack.Add(B("sw-tok", null, UiNode.Img("sw-face", RacePic(g.RaceOf(own))), UiNode.T("sw-n", g.TokensOn(r.id).ToString())).Var("c", g.Color(own)));
                if (dwn != "") stack.Add(B("sw-tok dec", null, UiNode.Img("sw-face", RacePic(g.DeclRaceOn(r.id), true)), UiNode.T("sw-n", g.DeclTokensOn(r.id).ToString())).Var("c", g.Color(dwn)));
                if (g.HasLostTribe(r.id)) stack.Add(UiNode.T("sw-lt", "⚑"));
                var marks = new List<string>();
                if (g.Attr("lair:" + r.id) == "1") marks.Add("🪨");
                if (g.Attr("fort:" + r.id) == "1") marks.Add("🏰");
                if (g.Num("enc:" + r.id) > 0) marks.Add("⛺" + (g.Num("enc:" + r.id) > 1 ? g.Num("enc:" + r.id).ToString() : ""));
                if (g.Attr("hole:" + r.id) != "") marks.Add("🕳");
                if (g.Attr("hero:" + r.id) != "") marks.Add("🛡");
                if (g.Order.Any(s => g.Attr("dragon:" + s) == r.id.ToString())) marks.Add("🐉");
                if (marks.Count > 0) stack.Add(UiNode.T("sw-marks", string.Join("", marks)));

                var acts = Actions(r);
                UiNode node;
                if (acts.Count == 1 && acts[0].quick)
                {
                    node = Btn("sw-rg act", acts[0].label, acts[0].action, acts[0].args);
                    node.Add(stack);
                }
                else if (acts.Count > 0)
                {
                    string id = "rg-" + r.id;
                    bool leave = acts.All(a => a.action == nameof(Abandon));
                    node = Btn("sw-rg act more" + (leave ? " leave" : ""), leave ? "⤺" : Badge(r), null).Toggles(id);
                    node.Add(stack);
                    pops.Add(RegionSheet(id, r, acts));
                }
                else node = B("sw-rg", null, stack);
                return node.Var("x", Pct(r.cx)).Var("y", Pct(r.cy));
            }

            /// <summary>What the badge of a region in this player's turn says: its cost in a conquest ("•" when only the
            /// Dragon or a convert can take it), "±" in redeployment.</summary>
            private string Badge(Region r)
            {
                if (g.Phase == "conquer" || g.Phase == "ghoul")
                    return g.CanConquer(me!, r, g.Phase == "ghoul") ? g.Need(me!, r, g.Phase == "ghoul").ToString() : "•";
                return "±";
            }

            private record Act(string label, string action, Dictionary<string, string> args, bool quick = false, string style = "", bool off = false);

            /// <summary>What this player may do with a region now.</summary>
            private List<Act> Actions(Region r)
            {
                var list = new List<Act>();
                if (!Mine) return list;
                string seat = me!;
                var rid = new Dictionary<string, string> { { "rid", r.id.ToString() } };
                switch (g.Phase)
                {
                    case "conquer":
                    case "ghoul":
                        bool ghoul = g.Phase == "ghoul";
                        if (g.CanConquer(seat, r, ghoul))
                        {
                            int need = g.Need(seat, r, ghoul), hand = g.Num(g.HandKey(seat, ghoul));
                            if (hand >= need) list.Add(new Act(need.ToString(), nameof(Conquer), rid, true));
                            else if (g.DieMayHelp(seat, r, ghoul)) list.Add(new Act(L($"Conquer with the die ({need}, you have {hand})", $"Захватить с кубиком ({need}, у вас {hand})", $"כבוש עם הקובייה ({need}, יש לך {hand})"), nameof(Conquer), rid));
                            if (!ghoul && g.PowerOf(seat) == "dragonmaster" && g.Attr("dragonNow:" + seat) != "1" && hand >= 1)
                                list.Add(new Act(L("The dragon: conquer with 1 token", "Дракон: захват одним жетоном", "הדרקון: כבוש באסימון אחד"), nameof(Dragon), rid));
                        }
                        if (!ghoul && g.CanConvert(seat, r)) list.Add(new Act(L("Turn their token into yours", "Обратить их жетон", "הפוך את האסימון שלהם לשלך"), nameof(Convert), rid));
                        if (!ghoul && g.OwnerOf(r.id) == seat && g.Num("conq:" + seat) == 0)
                            list.Add(new Act(L("Leave this region", "Покинуть регион", "עזוב את האזור"), nameof(Abandon), rid, false, "ghost"));
                        // one plain conquest and nothing else: a tap does it
                        if (list.Count > 1) list = list.Select(a => a with { quick = false, label = a.action == nameof(Conquer) && a.quick ? L($"Conquer ({a.label})", $"Захватить ({a.label})", $"כבוש ({a.label})") : a.label }).ToList();
                        break;
                    case "redeploy":
                    case "gredeploy":
                    {
                        bool gr = g.Phase == "gredeploy";
                        bool own = gr ? g.DeclOwnerOf(r.id) == seat && g.DeclRaceOn(r.id) == "ghouls" : g.OwnerOf(r.id) == seat;
                        if (!own) break;
                        int hand = g.Num(gr ? "ghand:" + seat : "hand:" + seat), here = gr ? g.DeclTokensOn(r.id) : g.TokensOn(r.id);
                        list.Add(new Act("+1", nameof(DropToken), rid, false, "", hand == 0));
                        list.Add(new Act("−1", nameof(TakeToken), rid, false, "ghost", here <= 1));
                        if (gr) break;
                        string p = g.PowerOf(seat);
                        if (p == "bivouacking")
                        {
                            list.Add(new Act("⛺ +1", nameof(Camp), new() { { "rid", r.id.ToString() }, { "dir", "+" } }, false, "", g.CampsPlaced(seat) >= CAMPS));
                            if (g.Num("enc:" + r.id) > 0) list.Add(new Act("⛺ −1", nameof(Camp), new() { { "rid", r.id.ToString() }, { "dir", "-" } }, false, "ghost"));
                        }
                        if (p == "fortified" && g.Attr("fortNow:" + seat) != "1" && g.Attr("fort:" + r.id) == "")
                            list.Add(new Act(L("🏰 Build a fortress", "🏰 Построить крепость", "🏰 בנה מבצר"), nameof(Fort), rid));
                        if (p == "heroic")
                            list.Add(new Act(g.Attr("hero:" + r.id) == seat ? L("🛡 Take the hero away", "🛡 Убрать героя", "🛡 הסר את הגיבור") : L("🛡 Put a hero here", "🛡 Поставить героя", "🛡 שים כאן גיבור"), nameof(Hero), rid));
                        break;
                    }
                    case "retreat":
                        if (g.OwnerOf(r.id) == seat) list.Add(new Act("+1", nameof(DropToken), rid, true));
                        break;
                }
                return list;
            }

            private UiNode RegionSheet(string id, Region r, List<Act> acts)
            {
                var info = new List<string> { Terrain(r) };
                if (r.symbols.Contains("MINE")) info.Add(L("mine", "шахта", "מכרה"));
                if (r.symbols.Contains("MAGIC")) info.Add(L("magic source", "источник магии", "מקור קסם"));
                if (r.symbols.Contains("CAVERN")) info.Add(L("cavern", "пещера", "מערה"));
                string own = g.OwnerOf(r.id);
                string held = own != "" ? $"{Name(own)} · {RaceName(g.RaceOf(own))} ×{g.TokensOn(r.id)}"
                            : g.DeclOwnerOf(r.id) != "" ? $"{Name(g.DeclOwnerOf(r.id))} · {RaceName(g.DeclRaceOn(r.id))} ({L("in decline", "в упадке", "בדעיכה")}) ×{g.DeclTokensOn(r.id)}"
                            : g.HasLostTribe(r.id) ? L("A lost tribe", "Затерянное племя", "שבט אבוד") : L("Empty", "Пусто", "ריק");
                var sheet = B("ui-sheet", null, Close(id), UiNode.T("ui-h1", string.Join(" · ", info)), UiNode.T("ui-p", held),
                    g.Phase is "redeploy" or "gredeploy" ? UiNode.T("sw-hand", L("In hand: ", "В руке: ", "ביד: ") + Hand(me!)) : null);
                var row = B("sw-acts");
                // the +, − and the camps keep the sheet open, to tap again
                foreach (var a in acts)
                    row.Add(Btn("ui-btn " + (a.style == "ghost" ? "" : "primary") + (a.action is nameof(DropToken) or nameof(TakeToken) or nameof(Camp) ? " ui-stay" : ""), a.label, a.action, a.args, a.off));
                sheet.Add(row);
                return B("ui-pop sw-sheet", null, sheet).SetId(id);
            }

            // ---- what the last step did ----
            private List<string[]> Events() => g.Attr("evs").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('|')).Where(e => e.Length == 4).ToList();

            private UiNode Toast(List<string[]> evs)
            {
                string parity = g.Num("ev") % 2 == 0 ? " a" : " b";
                var toast = B("sw-toast" + (evs.Count > 0 ? parity : ""));
                foreach (var e in evs)
                {
                    string kind = e[0], who = e[1] == "" ? "" : Name(e[1]);
                    string? text = kind switch
                    {
                        "pick" => L($"{who}: {RaceName(e[2])} · {PowerName(e[3])}", $"{who}: {RaceName(e[2])} · {PowerName(e[3])}", $"{who}: {RaceName(e[2])} · {PowerName(e[3])}"),
                        "conquer" => e[3] != "" && e[3] != e[1]
                            ? L($"{who} conquers a region of {Name(e[3])}", $"{who} захватывает регион у {Name(e[3])}", $"{who} כובש אזור של {Name(e[3])}")
                            : L($"{who} conquers a region", $"{who} захватывает регион", $"{who} כובש אזור"),
                        "die" => e[3] == "b" ? L($"{who} rolls {e[2]} for the next conquest", $"{who}: на кубике {e[2]} для следующего захвата", $"{who} הטיל {e[2]} לכיבוש הבא")
                               : e[3] == "1" ? L($"{who} rolls {e[2]}: enough!", $"{who}: на кубике {e[2]} - хватило!", $"{who} הטיל {e[2]}: מספיק!")
                               : L($"{who} rolls {e[2]}: not enough", $"{who}: на кубике {e[2]} - не хватило", $"{who} הטיל {e[2]}: לא מספיק"),
                        "dragon" => L($"{who}'s dragon takes a region", $"Дракон {who} захватывает регион", $"הדרקון של {who} כובש אזור"),
                        "convert" => L($"{who} turns a token of {Name(e[3])}", $"{who} обращает жетон {Name(e[3])}", $"{who} הופך אסימון של {Name(e[3])}"),
                        "abandon" => L($"{who} leaves a region", $"{who} покидает регион", $"{who} עוזב אזור"),
                        "decline" => L($"{who}: the {RaceName(e[2])} go into decline", $"{who}: {RaceName(e[2])} приходят в упадок", $"{who}: ה{RaceName(e[2])} יוצאים לדעיכה"),
                        "score" => e[1] == me ? L($"+{g.Num("gain:" + me)} coins", $"+{g.Num("gain:" + me)} монет", $"+{g.Num("gain:" + me)} מטבעות") : null,
                        "ally" => L($"{who} makes peace with {Name(e[2])}", $"{who} заключает мир с {Name(e[2])}", $"{who} עושה שלום עם {Name(e[2])}"),
                        "round" => L($"Round {e[2]}", $"Круг {e[2]}", $"סיבוב {e[2]}"),
                        _ => null,
                    };
                    if (text != null) toast.Add(UiNode.T("sw-toast-line " + kind, text));
                }
                return toast;
            }

            // ---- the bottom: the player's combo, what to do now, the buttons; the combos; at the end, the table ----
            private UiNode Bottom()
            {
                var box = B("sw-act");
                if (g.Over)
                {
                    bool won = me != null && g.List("winnerIds").Contains(me);
                    box.Add(UiNode.T("sw-result" + (won ? " win" : ""), g.ResultText(lang)));
                    var t = B("sw-tbl", null, B("sw-tr head", null, UiNode.T("sw-td n", ""), UiNode.T("sw-td", L("Coins", "Монеты", "מטבעות")), UiNode.T("sw-td", L("Tokens", "Жетоны", "אסימונים"))));
                    foreach (var s in g.Order.OrderByDescending(s => g.Num("coins:" + s)).ThenByDescending(g.TokensOnBoard))
                        t.Add(B("sw-tr" + (s == me ? " me" : ""), null, UiNode.T("sw-td n", Name(s)), UiNode.T("sw-td sum", g.Num("coins:" + s).ToString()), UiNode.T("sw-td", g.TokensOnBoard(s).ToString())));
                    box.Add(t);
                    box.Add(B("sw-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                string seat = me ?? g.Actor;
                string race = g.RaceOf(seat), power = g.PowerOf(seat);
                var combo = B("sw-combo", null,
                    race != "" ? UiNode.Img("sw-banner", RacePic(race)) : null,
                    power != "" ? UiNode.Img("sw-badge big", PowerPic(power)) : null,
                    UiNode.T("sw-hand", Hand(seat)));
                var comboBtn = Btn("sw-combosbtn", L("Combos", "Комбинации", "צירופים"), null).Toggles("combos");
                pops.Add(CombosSheet());
                box.Add(B("sw-me", null, combo, comboBtn));
                box.Add(UiNode.T("sw-now" + (Mine ? " mine" : ""), Now()));
                var btns = B("sw-btns");
                if (Mine)
                {
                    switch (g.Phase)
                    {
                        case "pick":
                            if (g.Combos.Count > 0) btns.Add(Btn("ui-btn primary", L("Choose a combo", "Выбрать комбинацию", "בחר צירוף"), null).Toggles("combos"));
                            else btns.Add(Btn("ui-btn primary", L("Pass", "Пропустить ход", "דלג"), nameof(PassTurn)));
                            break;
                        case "conquer":
                            if (g.PowerOf(me!) == "berserk" && g.Attr("bers:" + me) == "") btns.Add(Btn("ui-btn", L("🎲 Roll", "🎲 Бросить", "🎲 הטל"), nameof(RollBerserk)));
                            if (g.HasActive(me!) && g.Num("conq:" + me) == 0 && g.Attr("picked:" + me) != "1")
                                btns.Add(Btn("ui-btn", L("Decline", "Упадок", "דעיכה"), nameof(GoIntoDecline)));
                            btns.Add(Btn("ui-btn primary", L("Done conquering", "Захваты окончены", "סיימתי לכבוש"), nameof(DoneConquering)));
                            break;
                        case "ghoul":
                            btns.Add(Btn("ui-btn primary", L("Ghouls done", "Упыри закончили", "הגולים סיימו"), nameof(DoneConquering)));
                            break;
                        case "gredeploy":
                            btns.Add(Btn("ui-btn primary", L("Now the active race", "Теперь активная раса", "עכשיו הגזע הפעיל"), nameof(EndTurnAction)));
                            break;
                        case "redeploy":
                            btns.Add(Btn("ui-btn primary", L("End turn", "Закончить ход", "סיים תור"), nameof(EndTurnAction)));
                            if (g.PowerOf(me!) == "stout") btns.Add(Btn("ui-btn", L("End turn + decline", "Ход и упадок", "סיים + דעיכה"), nameof(EndTurnAction), new() { { "decline", "1" } }));
                            break;
                        case "diplomat":
                            pops.Add(Diplomat());
                            break;
                    }
                    if (g.Num("steps:" + me) > 0 && g.Phase != "retreat") btns.Add(Btn("ui-btn", L("Undo", "Отменить", "בטל"), "@undo"));
                }
                box.Add(btns);
                return box;
            }

            private string Hand(string seat) => g.Phase switch
            {
                "ghoul" or "gredeploy" => "✋" + g.Num("ghand:" + seat),
                "retreat" => "✋" + g.Num("ret:" + seat),
                _ => "✋" + g.Num("hand:" + seat),
            };

            private string Now()
            {
                string actor = g.Actor, who = Name(actor);
                if (!Mine)
                    return g.Phase switch
                    {
                        "pick" => L($"{who} chooses a combo.", $"{who} выбирает комбинацию.", $"{who} בוחר צירוף."),
                        "retreat" => L($"{who} places the tokens they lost back.", $"{who} расставляет отступившие жетоны.", $"{who} מציב את האסימונים שנסוגו."),
                        "diplomat" => L($"{who} chooses an ally.", $"{who} выбирает союзника.", $"{who} בוחר בעל ברית."),
                        "redeploy" or "gredeploy" => L($"{who} redeploys.", $"{who} перераспределяет войска.", $"{who} פורס מחדש."),
                        _ => L($"{who} conquers.", $"{who} захватывает.", $"{who} כובש."),
                    };
                return g.Phase switch
                {
                    "pick" => L("Your turn: choose a race and a power.", "Ваш ход: выберите расу и способность.", "תורך: בחר גזע וכוח."),
                    "ghoul" => L("Your Ghouls conquer first: tap a region.", "Ваши упыри захватывают первыми: нажмите на регион.", "הגולים שלך כובשים קודם: הקש על אזור."),
                    "gredeploy" => L("Place your Ghouls: tap a region for + and −.", "Расставьте упырей: нажмите на регион.", "הצב את הגולים: הקש על אזור."),
                    "conquer" => L("Tap a region to conquer it (the number is its cost).", "Нажмите на регион, чтобы захватить (число - цена).", "הקש על אזור כדי לכבוש (המספר הוא המחיר)."),
                    "redeploy" => L("Place your tokens: tap your regions; then End turn.", "Расставьте жетоны по своим регионам, затем закончите ход.", "הצב את האסימונים באזורים שלך; ואז סיים תור."),
                    "retreat" => L("You lost a region: place your tokens back on your regions.", "Вы потеряли регион: верните жетоны в свои регионы.", "איבדת אזור: החזר את האסימונים לאזורים שלך."),
                    "diplomat" => L("Choose a player who may not attack you.", "Выберите игрока, который не сможет напасть.", "בחר שחקן שלא יוכל לתקוף אותך."),
                    _ => "",
                };
            }

            private UiNode CombosSheet()
            {
                var list = B("sw-combos");
                var combos = g.Combos; var coins = g.ComboCoins;
                bool pick = Mine && g.Phase == "pick";
                int purse = me != null ? g.Num("coins:" + me) : 0;
                for (int i = 0; i < combos.Count; i++)
                {
                    var p = combos[i].Split('|');
                    int tokens = R(p[0]).Tokens + P(p[1]).Tokens;
                    var row = B("sw-crow", null,
                        UiNode.Img("sw-banner", RacePic(p[0])),
                        UiNode.Img("sw-badge", PowerPic(p[1])),
                        B("sw-ctext", null,
                            UiNode.T("sw-cname", $"{RaceName(p[0])} · {PowerName(p[1])}"),
                            UiNode.T("sw-cdesc", RaceText(p[0]) + " · " + PowerText(p[1])),
                            UiNode.T("sw-cnums", $"♟{tokens}" + (p[0] == "amazons" ? "+4" : "") + (coins[i] > 0 ? $"  🪙+{coins[i]}" : "") + (i > 0 ? "  " + L($"costs {i}", $"цена {i}", $"עולה {i}") : ""))),
                        pick ? Btn("ui-btn primary sw-take", L("Take", "Взять", "קח"), nameof(PickCombo), new() { { "idx", i.ToString() } }, purse < i) : null);
                    list.Add(row);
                }
                return B("ui-pop sw-sheet", null, B("ui-sheet", null, Close("combos"), UiNode.T("ui-h1", L("Combos", "Комбинации", "צירופים")), list)).SetId("combos");
            }

            private UiNode Diplomat()
            {
                var row = B("sw-acts");
                foreach (var s in g.Order.Where(s => s != me && !g.List("attacked:" + me).Contains(s)))
                    row.Add(Btn("ui-btn primary", Name(s), nameof(ChooseAlly), new() { { "seat", s } }));
                row.Add(Btn("ui-btn", L("No one", "Никого", "אף אחד"), nameof(ChooseAlly), new() { { "seat", "" } }));
                return B("sw-force", null, B("ui-sheet", null, UiNode.T("ui-h1", L("Make peace", "Заключить мир", "עשה שלום")),
                    UiNode.T("ui-p", L("That player may not attack your active race until your next turn.", "Этот игрок не сможет нападать на вашу активную расу до вашего следующего хода.", "השחקן הזה לא יוכל לתקוף את הגזע הפעיל שלך עד התור הבא שלך.")), row));
            }
        }
    }
}
